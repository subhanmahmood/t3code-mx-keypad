namespace Loupedeck.T3CodePlugin.T3
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;

    public static class ThreadOpener
    {
        public static String Home => Environment.GetEnvironmentVariable("T3CODE_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".t3");

        // T3 gives threads on this machine as "https://app.t3.codes/threads/<environment>/<thread>" and threads on
        // linked machines as "[title](t3-thread://v2/<environment>/<thread>)". Both become the link the desktop app opens.
        // The title can hold any text, so the last match is used and the thread id is checked.
        public static String DeepLink(String link, String threadId)
        {
            foreach (var marker in new[] { "t3-thread://v2/", "/threads/" })
            {
                var start = link?.LastIndexOf(marker, StringComparison.Ordinal) ?? -1;
                if (start < 0)
                {
                    continue;
                }
                var parts = link.Substring(start + marker.Length).TrimEnd(')').Split('/');
                if (parts.Length == 2 && Guid.TryParse(parts[0], out _) && Uri.UnescapeDataString(parts[1]) == threadId)
                {
                    return $"t3code://threads/{parts[0]}/{Uri.EscapeDataString(threadId)}";
                }
            }
            return null;
        }

        public static void Open(String deepLink)
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            // Alpha and Nightly share the URL scheme, so name the app that runs the server.
            var app = RunningApp();
            if (app != null)
            {
                start.ArgumentList.Add("-a");
                start.ArgumentList.Add(app);
            }
            start.ArgumentList.Add(deepLink);
            Process.Start(start)?.Dispose();
        }

        // Returns true once T3 Code is the front app, so a shortcut sent next goes to it and to nothing else.
        // If T3 Code is not running, this starts it and returns false, because it can't take a shortcut yet.
        public static async Task<Boolean> BringToFront()
        {
            var app = RunningApp();
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(app == null ? "-b" : "-a");
            start.ArgumentList.Add(app ?? "com.t3tools.t3code");
            Process.Start(start)?.Dispose();
            if (app == null)
            {
                PluginLog.Info("T3 Code was not running, so it was opened without a new thread");
                return false;
            }
            for (var wait = Stopwatch.StartNew(); wait.Elapsed < TimeSpan.FromSeconds(3); await Task.Delay(50))
            {
                if (await FrontApp() == app)
                {
                    await Task.Delay(100); // Lets the window take keyboard focus.
                    return true;
                }
            }
            PluginLog.Warning("T3 Code did not come to the front, so no new thread was started");
            return false;
        }

        // The path of the front app, such as "/Applications/T3 Code (Nightly).app".
        public static async Task<String> FrontApp()
        {
            var id = (await Read("/usr/bin/lsappinfo", "front")).Trim();
            var info = await Read("/usr/bin/lsappinfo", "info", "-only", "bundlepath", id);
            // The line is bundle path="/Applications/…" or "LSBundlePath"="/Applications/…", depending on the macOS version.
            var match = Regex.Match(info, "bundle ?path\"?=\"(?<path>[^\"]+)\"", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups["path"].Value : null;
        }

        private static async Task<String> Read(String command, params String[] arguments)
        {
            using var process = Process.Start(new ProcessStartInfo(command, arguments) { UseShellExecute = false, RedirectStandardOutput = true });
            var text = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return text;
        }

        public static void OpenWeb(String url)
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(url);
            Process.Start(start)?.Dispose();
        }

        private static String RunningApp()
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Home, "userdata", "server-runtime.json")));
                using var process = Process.GetProcessById(doc.RootElement.GetProperty("pid").GetInt32());
                var path = process.MainModule?.FileName ?? "";
                var end = path.IndexOf(".app/", StringComparison.Ordinal);
                return end < 0 ? null : path.Substring(0, end + 4);
            }
            catch (Exception)
            {
                return null; // Use the default app for the link.
            }
        }
    }
}
