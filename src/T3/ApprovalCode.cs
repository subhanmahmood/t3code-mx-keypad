namespace Loupedeck.T3CodePlugin.T3
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    // Gets the one-time code that T3 Code's approval page asks for. The code must never be logged.
    public static class ApprovalCode
    {
        public static async Task<String> Create(CancellationToken ct)
        {
            var home = Environment.GetEnvironmentVariable("T3CODE_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".t3");
            var start = new ProcessStartInfo(Path.Combine(home, "bin", "t3")) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            // Read access only, so the code cannot approve anything broader.
            foreach (var arg in new[] { "auth", "pairing", "create", "--scope", "orchestration:read", "--ttl", "5m", "--label", "Logi MX Keypad", "--json" })
            {
                start.ArgumentList.Add(arg);
            }
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            using var process = Process.Start(start);
            using var kill = limit.Token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await Task.WhenAll(output, errors);
            await process.WaitForExitAsync(limit.Token);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"t3 auth pairing create exited with {process.ExitCode}");
            }
            using var doc = JsonDocument.Parse(output.Result);
            return doc.RootElement.GetProperty("credential").GetString();
        }

        public static async Task Copy(String code)
        {
            var start = new ProcessStartInfo("/usr/bin/pbcopy") { UseShellExecute = false, RedirectStandardInput = true };
            using var process = Process.Start(start);
            await process.StandardInput.WriteAsync(code);
            process.StandardInput.Close();
            await process.WaitForExitAsync();
        }
    }
}
