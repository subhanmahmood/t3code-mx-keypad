# T3 Code for MX Keypad

A Logi Options+ plugin that shows your [T3 Code](https://github.com/pingdotgg/t3code) threads on the Logitech MX Creative Console keypad. Each key is one thread. It shows the thread's title, project and state, and it turns orange when the agent needs you.

![Key states](design/thread-states.png)

- **Needs you**: the agent is waiting for an approval or an answer. Key 1 always shows the thread that most needs attention.
- **Working, Starting, Waiting**: the agent is running.
- **Done**: the agent finished and you haven't opened the thread since.
- **Failed, Stopped, Idle**: the agent has finished. Idle means you've already seen the result.
- The pull request icon shows how many pull requests are linked to the thread.

Pressing a key opens that thread in T3 Code. Holding it for half a second shows the thread's linked pull requests on the keys instead. Press one to open it in your browser, or press the first key on that page to go back to the thread list.

T3 Code's thread list doesn't yet say when you last opened a thread, so the plugin keeps its own record. A thread counts as read when you open it from the keypad, but not when you open it in T3 Code. If T3 Code starts reporting it, the plugin uses T3 Code's record instead. Threads on other machines linked to your T3 Code also appear.

The plugin only reads from T3 Code. It signs in with a read-only token and can't send messages, approve requests or change anything.

## Requirements

- macOS
- [Logi Options+](https://www.logitech.com/software/logi-options-plus.html)
- An MX Creative Console. Loupedeck CT, Live and Live S also work.
- The T3 Code desktop app, v0.1.16 or later, running on the same Mac

## Install

1. Download `T3Code.lplug4` from the [latest release](https://github.com/subhanmahmood/t3code-mx-keypad/releases/latest).
2. Double-click it. Logi Options+ asks you to confirm the install.
3. In Options+, select your keypad, find **T3 Code** in the list of plugins, and drag **Thread 1**, **Thread 2** and so on onto the keys. The keypad has three pages of nine keys, so there are 27 thread keys to place.
4. Sign in (below).

## Sign in

1. Open T3 Code.
2. In Options+, open the T3 Code plugin's settings and click **Sign in**. Pressing any thread key while signed out does the same.
3. The plugin creates a one-time code, copies it to your clipboard, and shows it in the plugin status. A T3 Code page opens in your browser.
4. Paste the code on that page and choose **Read only**. The code expires after 5 minutes.

The token is stored in Options+'s encrypted plugin settings on your Mac. Click **Sign out** in the plugin settings to remove it.

## Build from source

You need the [.NET SDK](https://dotnet.microsoft.com/download) 10 or later and Logi Options+.

```sh
git clone https://github.com/subhanmahmood/t3code-mx-keypad.git
cd t3code-mx-keypad
dotnet build src -c Release
```

The build links `bin/Release` into Logi Plugin Service and asks the service to reload the plugin, so it appears in Options+ straight away. Rebuild after a change and the plugin reloads.

To make an installable package, install Logitech's packaging tool and pack the build:

```sh
dotnet tool install -g LogiPluginTool
logiplugintool pack ./bin/Release ./T3Code.lplug4
logiplugintool verify ./T3Code.lplug4
```

If `logiplugintool` says it can't find a .NET runtime, set `DOTNET_ROOT` to your .NET install (for Homebrew: `export DOTNET_ROOT=/opt/homebrew/opt/dotnet/libexec`) and `DOTNET_ROLL_FORWARD=Major`.

To remove the development build, run `dotnet clean src -c Release`. This deletes the link from Logi Plugin Service.

### Code layout

| Path | What it does |
| --- | --- |
| `src/T3CodePlugin.cs` | Plugin entry point and sign-in |
| `src/Actions/ThreadKeyCommand.cs` | The 27 thread keys and the pull request screen |
| `src/Render/KeyRenderer.cs` | Draws each key with SkiaSharp |
| `src/T3/SignIn.cs`, `src/T3/ApprovalCode.cs` | OAuth sign-in against the local T3 Code server |
| `src/T3/UnreadList.cs` | Decides Done or Idle while T3 Code doesn't report when you last opened a thread |
| `src/T3/ThreadMonitor.cs`, `src/T3/McpClient.cs` | Reads threads, approval requests and pull requests from T3 Code's MCP endpoint |
| `src/package/metadata/LoupedeckPackage.yaml` | Plugin name, version and supported devices |

## Troubleshooting

- **Keys say signed out or offline**: check that T3 Code is open, then sign in again. The plugin finds T3 Code's local server through `~/.t3/userdata/server-runtime.json`. If you set `T3CODE_HOME`, it uses that folder.
- **No code appears when signing in**: the plugin runs `~/.t3/bin/t3` to create the code, and the T3 Code app installs that command the first time it opens. If it's missing, follow the steps on the T3 Code page to create a code from the app.
- **Logs**: Logi Plugin Service writes them to `~/Library/Application Support/Logi/LogiPluginService/Logs/plugin_logs/`.

## License

MIT. See [LICENSE](LICENSE).
