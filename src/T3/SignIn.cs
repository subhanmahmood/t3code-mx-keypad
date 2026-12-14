namespace Loupedeck.T3CodePlugin.T3
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    // Authorization code + PKCE against T3 Code's own MCP OAuth endpoints.
    public static class SignIn
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

        // The port can change when T3 Code restarts, so it is read every time.
        public static String Origin()
        {
            var home = Environment.GetEnvironmentVariable("T3CODE_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".t3");
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(home, "userdata", "server-runtime.json")));
            return $"http://localhost:{doc.RootElement.GetProperty("port").GetInt32()}";
        }

        public static async Task<String> Run(String origin, Action<String> openBrowser, CancellationToken ct)
        {
            var port = FreePort();
            var redirect = $"http://127.0.0.1:{port}/callback";
            using var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            using var stop = ct.Register(() => listener.Abort());

            var registration = await PostJson(origin + "/oauth/mcp/register", new StringContent(JsonSerializer.Serialize(new
            {
                client_name = "Logi MX Keypad",
                redirect_uris = new[] { redirect },
                grant_types = new[] { "authorization_code" },
                response_types = new[] { "code" },
                token_endpoint_auth_method = "none",
            }), Encoding.UTF8, "application/json"), ct);
            var clientId = registration.GetProperty("client_id").GetString();

            var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(24));
            openBrowser($"{origin}/oauth/mcp/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
                $"&redirect_uri={Uri.EscapeDataString(redirect)}&code_challenge={challenge}&code_challenge_method=S256" +
                $"&state={state}&scope=orchestration%3Aread&resource={Uri.EscapeDataString(origin + "/mcp")}");

            while (true)
            {
                var context = await listener.GetContextAsync();
                var query = context.Request.QueryString;
                if (context.Request.Url.AbsolutePath != "/callback" || query["state"] != state)
                {
                    Reply(context, 400, "This sign-in link is not valid.");
                    continue;
                }
                var code = query["code"];
                if (code == null)
                {
                    Reply(context, 200, "Sign-in was cancelled. You can close this tab.");
                    throw new InvalidOperationException("Sign-in refused: " + query["error"]);
                }
                var token = await PostJson(origin + "/oauth/mcp/token", new FormUrlEncodedContent(new Dictionary<String, String>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = redirect,
                    ["client_id"] = clientId,
                    ["code_verifier"] = verifier,
                    ["resource"] = origin + "/mcp",
                }), ct);
                Reply(context, 200, "The MX Keypad is connected to T3 Code. You can close this tab.");
                return token.GetProperty("access_token").GetString();
            }
        }

        public static void Open(String url)
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(url);
            Process.Start(start)?.Dispose();
        }

        private static async Task<JsonElement> PostJson(String url, HttpContent content, CancellationToken ct)
        {
            using var response = await Http.PostAsync(url, content, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"{new Uri(url).AbsolutePath}: HTTP {(Int32)response.StatusCode} {text}");
            }
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        private static void Reply(HttpListenerContext context, Int32 status, String message)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            context.Response.StatusCode = status;
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.OutputStream.Write(bytes);
            context.Response.Close();
        }

        private static Int32 FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private static String Base64Url(Byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
