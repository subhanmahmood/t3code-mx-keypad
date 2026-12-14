namespace Loupedeck.T3CodePlugin.T3
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;

    public sealed record PullRequestView(Int32 Number, String Title, String State, String Url);

    public static class PullRequests
    {
        public static IEnumerable<PullRequestView> Parse(JsonElement page)
        {
            foreach (var p in page.GetProperty("pullRequests").EnumerateArray())
            {
                var state = ThreadModel.Str(p, "state");
                yield return new PullRequestView(
                    p.GetProperty("number").GetInt32(),
                    ThreadModel.Str(p, "title") ?? "",
                    state is "open" or null && ThreadModel.Bool(p, "isDraft") ? "draft" : state ?? "unknown",
                    WebLink(ThreadModel.Str(p, "url")));
            }
        }

        // Open ones first, then newest.
        public static List<PullRequestView> Sort(IEnumerable<PullRequestView> all) =>
            all.OrderBy(p => p.State switch { "open" => 0, "draft" => 1, "unknown" => 2, _ => 3 }).ThenByDescending(p => p.Number).ToList();

        private static String WebLink(String url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? u.AbsoluteUri : null;
    }

    // Back is the top left key of the keypad page that was pressed. Pull requests follow it.
    public static class PullRequestLayout
    {
        private const Int32 PageSize = 9;

        public static Int32 BackKey(Int32 pressed) => (pressed - 1) / PageSize * PageSize + 1;

        // Returns the pull request index for a 1-based key, or -1.
        public static Int32 IndexFor(Int32 key, Int32 backKey) => key > backKey ? key - backKey - 1 : -1;
    }
}
