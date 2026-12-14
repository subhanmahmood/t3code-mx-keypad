namespace Loupedeck.T3CodePlugin.T3
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    public sealed class SignedOutException : Exception { }

    // Minimal client for T3 Code's stateless MCP protocol.
    public sealed class McpClient
    {
        private const String Version = "2026-07-28";
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
        private Int32 _id;

        public async Task<JsonElement> CallTool(String origin, String token, String name, Object arguments, CancellationToken ct)
        {
            var result = await this.Send(origin, token, "tools/call", name, new Dictionary<String, Object> { ["name"] = name, ["arguments"] = arguments }, ct);
            if (ThreadModel.Bool(result, "isError"))
            {
                throw new InvalidOperationException($"{name}: {Trim(result.GetRawText())}");
            }
            if (result.TryGetProperty("structuredContent", out var structured))
            {
                return structured;
            }
            var text = result.GetProperty("content").EnumerateArray().First(c => ThreadModel.Str(c, "type") == "text").GetProperty("text").GetString();
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        public Task<JsonElement> PollEvents(String origin, String token, String name, String cursor, CancellationToken ct)
        {
            var p = new Dictionary<String, Object> { ["name"] = name, ["cursor"] = cursor, ["maxEvents"] = 1000 };
            if (cursor == null)
            {
                p["maxAgeMs"] = 7L * 24 * 3600 * 1000; // Replay what the server still keeps.
            }
            return this.Send(origin, token, "events/poll", name, p, ct);
        }

        private async Task<JsonElement> Send(String origin, String token, String method, String name, Dictionary<String, Object> parameters, CancellationToken ct)
        {
            parameters["_meta"] = new Dictionary<String, Object>
            {
                ["io.modelcontextprotocol/protocolVersion"] = Version,
                ["io.modelcontextprotocol/clientInfo"] = new { name = "logi-keypad", version = "1.0.0" },
                ["io.modelcontextprotocol/clientCapabilities"] = new Dictionary<String, Object>
                {
                    ["extensions"] = new Dictionary<String, Object> { ["io.modelcontextprotocol/events"] = new Dictionary<String, Object>() },
                },
            };
            var body = JsonSerializer.Serialize(new Dictionary<String, Object>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = Interlocked.Increment(ref this._id),
                ["method"] = method,
                ["params"] = parameters,
            });
            using var request = new HttpRequestMessage(HttpMethod.Post, origin + "/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", Version);
            request.Headers.TryAddWithoutValidation("Mcp-Method", method);
            request.Headers.TryAddWithoutValidation("Mcp-Name", name);

            using var response = await Http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new SignedOutException();
            }
            var text = await response.Content.ReadAsStringAsync(ct);
            foreach (var message in Messages(text, response.Content.Headers.ContentType?.MediaType))
            {
                if (message.TryGetProperty("error", out var error))
                {
                    throw new InvalidOperationException($"{method} {name}: {Trim(error.GetRawText())}");
                }
                if (message.TryGetProperty("result", out var result))
                {
                    return result;
                }
            }
            throw new InvalidOperationException($"{method} {name}: HTTP {(Int32)response.StatusCode} {Trim(text)}");
        }

        private static IEnumerable<JsonElement> Messages(String text, String mediaType)
        {
            if (mediaType == "text/event-stream")
            {
                foreach (var line in text.Split('\n').Where(l => l.StartsWith("data:")))
                {
                    yield return JsonDocument.Parse(line.Substring(5)).RootElement.Clone();
                }
            }
            else if (text.TrimStart().StartsWith("{"))
            {
                yield return JsonDocument.Parse(text).RootElement.Clone();
            }
        }

        private static String Trim(String s) => s.Length > 300 ? s.Substring(0, 300) : s;
    }
}
