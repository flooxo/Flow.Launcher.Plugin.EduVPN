# Flow Launcher eduVPN Plugin

Connect, switch or disconnect [eduVPN](https://www.eduvpn.org/) profiles from [Flow Launcher](https://www.flowlauncher.com/).

## Prerequisites

- [Flow Launcher](https://www.flowlauncher.com/)
- [eduVPN client for Windows](https://www.eduvpn.org/client-apps/) 4.x, with your institution added and connected at least once

## Installation

Unzip [the latest release](https://github.com/flooxo/Flow.Launcher.Plugin.EduVPN/releases) into your plugin directory (default: `%appdata%\FlowLauncher\Plugins`, or run `userdata` in Flow Launcher) and restart Flow Launcher.

## Usage

| Command      | Action                                                    |
|--------------|-----------------------------------------------------------|
| `edu`        | Shows all profiles, and disconnect while connected        |
| `edu up`     | Connects the profile used last                            |
| `edu down`   | Disconnects                                               |
| `edu <text>` | Filters profiles by name; selecting one connects or switches to it |

## How it works

The eduVPN client has no command line, so the plugin operates its window through Windows UI Automation. This happens in the background: the window stays off-screen and is hidden again afterwards. It may take the keyboard focus for a moment, and it is shown if something goes wrong. If eduVPN needs a new login, your browser opens as usual.

Profiles and connection state are read from the client's `state.json` and `log` in `%localappdata%\eduVPN`. The plugin does not change these files. No admin rights are needed.

If you added several servers and a different one is open in eduVPN, go back to its start page first.

## License

MIT, see [LICENSE](LICENSE).
