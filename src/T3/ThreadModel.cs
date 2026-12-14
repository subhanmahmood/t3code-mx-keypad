namespace Loupedeck.T3CodePlugin.T3
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;

    public enum ThreadState { NeedsYou, Running, Starting, Waiting, Failed, Done, Stopped, Idle }

    public sealed record ThreadView(String Id, String Title, String Project, ThreadState State, DateTimeOffset UpdatedAt, String DeepLink = null,
        Int32 PullRequestCount = 0, String Environment = null); // Environment is null on this machine.

    public static class ThreadModel
    {
        // Converts one page of t3_thread_list into display rows.
        public static IEnumerable<ThreadView> Parse(JsonElement threads, IReadOnlyDictionary<String, String> projects, IReadOnlySet<String> needsInput, String environment = null)
        {
            foreach (var t in threads.EnumerateArray())
            {
                // Subagents and side chats report through their parent.
                if (Str(t, "parentThreadId") != null && Str(t, "relationshipToParent") != "fork")
                {
                    continue;
                }

                if (Bool(t, "settled") || Bool(t, "snoozed"))
                {
                    continue;
                }
                var id = Str(t, "threadId");
                var state = StateOf(Str(t, "status"), needsInput.Contains(id));

                var projectId = Str(t, "projectId") ?? "";
                yield return new ThreadView(
                    id,
                    Str(t, "title") ?? "Untitled",
                    projects.TryGetValue(projectId, out var name) ? name : "",
                    state,
                    DateTimeOffset.TryParse(Str(t, "updatedAt"), out var at) ? at : DateTimeOffset.MinValue,
                    ThreadOpener.DeepLink(Str(t, "link"), id),
                    t.TryGetProperty("pullRequestCount", out var count) && count.ValueKind == JsonValueKind.Number ? count.GetInt32() : 0,
                    environment);
            }
        }

        // "waiting" means waiting on background work or another thread. Only a pending request means the user is needed.
        public static ThreadState StateOf(String status, Boolean needsInput) => needsInput
            ? ThreadState.NeedsYou
            : status switch
            {
                "running" => ThreadState.Running,
                "starting" or "preparing" or "queued" => ThreadState.Starting,
                "waiting" => ThreadState.Waiting,
                "failed" => ThreadState.Failed,
                "completed" => ThreadState.Done,
                "interrupted" or "cancelled" or "rolled_back" => ThreadState.Stopped,
                _ => ThreadState.Idle,
            };

        // Threads the user must act on come first, then active ones, failures, finished ones and the rest.
        private static Int32 Rank(ThreadState state) => state switch
        {
            ThreadState.NeedsYou => 0,
            ThreadState.Running or ThreadState.Starting or ThreadState.Waiting => 1,
            ThreadState.Failed => 2,
            ThreadState.Done => 3,
            _ => 4,
        };

        public static List<ThreadView> Sort(IEnumerable<ThreadView> threads) =>
            threads.OrderBy(t => Rank(t.State)).ThenByDescending(t => t.UpdatedAt).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();

        public static String Str(JsonElement e, String name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        public static Boolean Bool(JsonElement e, String name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }
}
