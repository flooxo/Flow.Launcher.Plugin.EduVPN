using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Flow.Launcher.Plugin.EduVPN
{
    /// <summary>
    /// A profile of a server that was added to the eduVPN client.
    /// </summary>
    /// <param name="Id">Profile id, unique per server.</param>
    /// <param name="Name">Name to show.</param>
    /// <param name="Names">The name in all languages, to find it in the translated eduVPN window.</param>
    /// <param name="ServerNames">The server name in all languages.</param>
    /// <param name="ServerName">Server name to show.</param>
    /// <param name="IsCurrent">Whether the client is using, or used last, this profile.</param>
    public record EduVpnProfile(
        string Id, string Name, IReadOnlyList<string> Names,
        string ServerName, IReadOnlyList<string> ServerNames, bool IsCurrent);

    /// <summary>
    /// Reads profiles and connection state from the files the eduVPN client writes. Nothing is modified.
    /// </summary>
    public class EduVpnState
    {
        public const string Connected = "Connected";
        public const string Disconnected = "Disconnected";
        public const string WaitingForLogin = "OAuthStarted";

        private static readonly string[] IdleStates = { Disconnected, "Main", "AskProfile", "Deregistered" };
        private static readonly Regex Transition = new(@"msg=""FSM transition"" old=\w+ new=(\w+)", RegexOptions.Compiled);

        private readonly object sync = new();
        private readonly string baseDirectory;

        private string logPath;
        private long logOffset;
        private string lastState;

        private string profilesPath;
        private DateTime profilesTime;
        private List<EduVpnProfile> profiles = new();

        public EduVpnState() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eduVPN"))
        {
        }

        public EduVpnState(string baseDirectory)
        {
            this.baseDirectory = baseDirectory;
        }

        public static bool IsIdle(string state) => IdleStates.Contains(state);

        /// <summary>
        /// Returns the state of the client ("Connected", "Disconnected", "Connecting", ...).
        /// </summary>
        public string GetState()
        {
            // The log survives the client, so it means nothing while the client is not running.
            return IsClientRunning() ? ReadLoggedState() ?? Disconnected : Disconnected;
        }

        /// <summary>
        /// Returns the last state in the client's log or null. Only reads what was added since the last call.
        /// </summary>
        public string ReadLoggedState()
        {
            lock (sync)
            {
                var path = FindFile("log");
                if (path == null)
                    return null;

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (path != logPath || stream.Length < logOffset)
                {
                    logPath = path;
                    logOffset = 0;
                    lastState = null;
                }

                stream.Seek(logOffset, SeekOrigin.Begin);
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                var bytes = buffer.ToArray();

                // Leave a line that is still being written for the next call.
                var complete = Array.LastIndexOf(bytes, (byte)'\n') + 1;
                logOffset += complete;

                var match = Transition.Matches(Encoding.UTF8.GetString(bytes, 0, complete)).LastOrDefault();
                if (match != null)
                    lastState = match.Groups[1].Value;
                return lastState;
            }
        }

        /// <summary>
        /// Returns the profiles of all added servers in the order the client shows them.
        /// </summary>
        public List<EduVpnProfile> GetProfiles()
        {
            lock (sync)
            {
                var path = FindFile("state.json");
                if (path == null)
                    return new List<EduVpnProfile>();

                var time = File.GetLastWriteTimeUtc(path);
                if (path != profilesPath || time != profilesTime)
                {
                    try
                    {
                        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var json = JsonDocument.Parse(stream);
                        profiles = ParseProfiles(json.RootElement);
                        profilesPath = path;
                        profilesTime = time;
                    }
                    catch (Exception e) when (e is JsonException or IOException)
                    {
                        // The client is writing the file. Keep the previous list and retry next time.
                    }
                }

                return profiles;
            }
        }

        private static List<EduVpnProfile> ParseProfiles(JsonElement root)
        {
            var result = new List<EduVpnProfile>();
            if (!TryGet(root, out var servers, "v2", "server_list"))
                return result;

            var lastServer = TryGet(root, out var last, "v2", "last_chosen_id") ? last.GetString() : null;

            foreach (var server in servers.EnumerateObject())
            {
                if (!TryGet(server.Value, out var map, "profiles", "map"))
                    continue;

                // The key is "<type>,<url>".
                var url = server.Name[(server.Name.IndexOf(',') + 1)..];
                var serverNames = GetServerNames(root, url);
                var current = TryGet(server.Value, out var c, "profiles", "current") ? c.GetString() : null;

                result.AddRange(map.EnumerateObject()
                    .OrderByDescending(p => TryGet(p.Value, out var priority, "priority") ? priority.GetInt32() : 0)
                    .Select(p =>
                    {
                        var names = TryGet(p.Value, out var n, "display_name") ? GetNames(n) : new List<string>();
                        if (names.Count == 0)
                            names.Add(p.Name);
                        return new EduVpnProfile(p.Name, names[0], names, serverNames[0], serverNames,
                            server.Name == lastServer && p.Name == current);
                    }));
            }

            return result;
        }

        private static List<string> GetServerNames(JsonElement root, string url)
        {
            if (TryGet(root, out var list, "v2", "discovery", "servers", "server_list") && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var server in list.EnumerateArray())
                {
                    if (TryGet(server, out var baseUrl, "base_url") && baseUrl.GetString() == url &&
                        TryGet(server, out var name, "display_name"))
                    {
                        var names = GetNames(name);
                        if (names.Count > 0)
                            return names;
                    }
                }
            }

            return new List<string> { Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url };
        }

        /// <summary>
        /// Returns all translations, starting with the user's language, then English.
        /// </summary>
        private static List<string> GetNames(JsonElement names)
        {
            if (names.ValueKind == JsonValueKind.String)
                return new List<string> { names.GetString() };
            if (names.ValueKind != JsonValueKind.Object)
                return new List<string>();

            var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return names.EnumerateObject()
                .OrderByDescending(n => n.Name.StartsWith(language, StringComparison.OrdinalIgnoreCase) ? 2 :
                    n.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .Select(n => n.Value.GetString())
                .ToList();
        }

        private static bool TryGet(JsonElement element, out JsonElement value, params string[] path)
        {
            value = element;
            foreach (var name in path)
            {
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value))
                    return false;
            }
            return value.ValueKind != JsonValueKind.Null;
        }

        /// <summary>
        /// The client stores its files in a folder with a generated name, e.g. eduVPN.Client.exe_Url_abc.
        /// </summary>
        private string FindFile(string name)
        {
            if (!Directory.Exists(baseDirectory))
                return null;

            return Directory.GetDirectories(baseDirectory, "eduVPN.Client*")
                .Select(directory => Path.Combine(directory, name))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }

        private static bool IsClientRunning()
        {
            var processes = Process.GetProcessesByName("eduVPN.Client");
            foreach (var process in processes)
                process.Dispose();
            return processes.Length > 0;
        }
    }
}
