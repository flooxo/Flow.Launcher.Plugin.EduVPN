using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Flow.Launcher.Plugin.EduVPN
{
    public class EduVpnPlugin : IPlugin
    {
        private const string Icon = @"Images\eduvpn.png";

        private PluginInitContext context;
        private EduVpnState client;
        private int busy;

        public void Init(PluginInitContext context)
        {
            this.context = context;
            client = new EduVpnState();
            EduVpnWindow.RevealMainWindow();
        }

        public List<Result> Query(Query query)
        {
            if (EduVpnWindow.ClientPath == null)
                return Message("eduVPN client not found", "Install the eduVPN client for Windows");

            var profiles = client.GetProfiles();
            if (profiles.Count == 0)
                return Message("No eduVPN profiles found", "Add your institution in the eduVPN client and connect once");

            var state = client.GetState();
            var isUp = state == EduVpnState.Connected;
            var current = profiles.FirstOrDefault(p => p.IsCurrent);
            var search = query.Search.Trim();
            var results = new List<Result>();

            if (!EduVpnState.IsIdle(state) && Matches(search, "disconnect", "down"))
            {
                results.Add(new Result
                {
                    Title = "eduVPN disconnect",
                    SubTitle = isUp ? $"Connected: {current?.Name ?? "unknown profile"}" : $"Currently: {state}",
                    IcoPath = Icon,
                    Score = 100,
                    Action = _ => Run(Disconnect)
                });
            }

            foreach (var profile in profiles)
            {
                var isActive = isUp && profile.IsCurrent;
                var isCommand = profile.IsCurrent && Matches(search, "connect", "up");
                if (!isCommand && !profile.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                    continue;

                results.Add(new Result
                {
                    Title = profile.Name,
                    SubTitle = isActive ? "Already connected" :
                        isUp ? $"Switch to this profile ({profile.ServerName})" :
                        profile.IsCurrent ? $"Connect, last used ({profile.ServerName})" :
                        $"Connect ({profile.ServerName})",
                    IcoPath = Icon,
                    Score = isActive ? 0 : profile.IsCurrent ? 90 : 50,
                    Action = _ => isActive || Run(() => Connect(profile))
                });
            }

            return results;
        }

        private static bool Matches(string search, params string[] commands) =>
            commands.Any(c => c.StartsWith(search, StringComparison.OrdinalIgnoreCase));

        private static List<Result> Message(string title, string subTitle) =>
            new() { new Result { Title = title, SubTitle = subTitle, IcoPath = Icon } };

        /// <summary>
        /// Runs an operation in the background, one at a time, and reports the outcome.
        /// </summary>
        private bool Run(Func<string> operation)
        {
            if (Interlocked.Exchange(ref busy, 1) == 1)
            {
                context.API.ShowMsg("eduVPN", "Another operation is still running", Icon);
                return true;
            }

            Task.Run(() =>
            {
                try
                {
                    context.API.ShowMsg("eduVPN", operation(), Icon);
                }
                catch (Exception e)
                {
                    context.API.ShowMsg("eduVPN failed", e.Message, Icon);
                }
                finally
                {
                    Interlocked.Exchange(ref busy, 0);
                }
            });
            return true;
        }

        private string Connect(EduVpnProfile profile)
        {
            UseWindow(TimeSpan.FromSeconds(60), "Could not connect. Check the eduVPN window.", (window, finished) =>
            {
                var requested = false;
                var started = false;
                var watch = Stopwatch.StartNew();
                return () =>
                {
                    var state = client.GetState();
                    if (state == EduVpnState.WaitingForLogin)
                        return true;

                    if (state == EduVpnState.Connected)
                    {
                        if (IsCurrent(profile))
                            return true;

                        // Connected with another profile, so disconnect first. The next round connects.
                        window.TrySwitch(false);
                        return false;
                    }

                    if (!EduVpnState.IsIdle(state))
                    {
                        started |= requested;
                        watch.Restart();
                        return false;
                    }

                    // Give up early instead of holding the window, and with it the focus.
                    if (!requested && watch.Elapsed > TimeSpan.FromSeconds(8))
                        throw new InvalidOperationException("Could not operate the eduVPN window. Connect there yourself.");

                    if (started)
                        throw new InvalidOperationException("The connection failed. Check the eduVPN window.");
                    if (requested)
                        return false;

                    if (window.FindSwitch() == null)
                    {
                        // On the start page. Opening the server connects with the profile used last.
                        if (window.TryOpenServer(profile.ServerNames))
                            Thread.Sleep(1000);
                        return false;
                    }

                    if (!window.ShowsText(profile.ServerNames))
                        throw new InvalidOperationException($"Another server is open in eduVPN. Go back and choose {profile.ServerName}.");

                    requested = window.TrySelectProfile(profile.Names) && window.TrySwitch(true);
                    if (requested)
                        finished();
                    return false;
                };
            });

            return client.GetState() == EduVpnState.WaitingForLogin
                ? "Finish the login in your browser"
                : $"Connected: {profile.Name}";
        }

        private string Disconnect()
        {
            UseWindow(TimeSpan.FromSeconds(30), "Could not disconnect. Check the eduVPN window.", (window, finished) =>
            {
                var requested = false;
                return () =>
                {
                    if (EduVpnState.IsIdle(client.GetState()))
                        return true;
                    if (!requested && window.TrySwitch(false))
                    {
                        requested = true;
                        finished();
                    }
                    return false;
                };
            });
            return "Disconnected";
        }

        /// <summary>
        /// Opens the eduVPN window and repeats a step until it returns true. If the window was in the tray, it
        /// stays invisible and goes back there as soon as the step reports that it no longer needs it. It is
        /// only shown if something fails.
        /// </summary>
        private static void UseWindow(TimeSpan timeout, string timeoutMessage, Func<EduVpnWindow, Action, Func<bool>> createStep)
        {
            var wasHidden = EduVpnWindow.Find() == null;
            var window = EduVpnWindow.Open(TimeSpan.FromSeconds(20), conceal: wasHidden);
            void Finished()
            {
                if (wasHidden)
                    window.Hide();
            }

            try
            {
                Poll(timeout, createStep(window, Finished), timeoutMessage);
                Finished();
            }
            catch (Exception)
            {
                window.Show();
                throw;
            }
        }

        private bool IsCurrent(EduVpnProfile profile) => client.GetProfiles()
            .Any(p => p.IsCurrent && p.Id == profile.Id && p.ServerName == profile.ServerName);

        /// <summary>
        /// Repeats a step until it returns true.
        /// </summary>
        private static void Poll(TimeSpan timeout, Func<bool> step, string timeoutMessage)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                try
                {
                    if (step())
                        return;
                }
                catch (Exception e) when (e is ElementNotAvailableException or ElementNotEnabledException)
                {
                    // The page changed while it was being read.
                }
                Thread.Sleep(250);
            }
            throw new TimeoutException(timeoutMessage);
        }
    }
}
