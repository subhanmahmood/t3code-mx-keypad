namespace Loupedeck.T3CodePlugin.T3
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    public enum Connection { Connecting, SignedOut, Offline, Online }

    // Polls T3 Code and publishes a sorted list of threads.
    public sealed class ThreadMonitor
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
        private const Int32 ProjectRefreshTicks = 30;

        private readonly McpClient _mcp = new();
        private readonly Func<String> _origin;
        private readonly Func<String> _token;
        private readonly Action<String> _log;
        private readonly Dictionary<String, String> _pending = new(); // requestId -> threadId
        private Dictionary<String, String> _projects = new();
        private String _needsCursor;
        private String _resolvedCursor;
        private readonly ConcurrentDictionary<String, List<ThreadView>> _remote = new(); // environmentId -> rows
        private readonly ConcurrentDictionary<String, String> _remoteErrors = new();
        private readonly Dictionary<String, Dictionary<String, String>> _remoteProjects = new();
        private List<String> _links = new();
        private Int32 _remoteTick;
        private Int32 _generation;
        private String _lastError;
        private Int32 _tick;
        private CancellationTokenSource _stop;

        public ThreadMonitor(Func<String> origin, Func<String> token, Action<String> log, UnreadList unread)
        {
            this._origin = origin;
            this._token = token;
            this._log = log;
            this._unread = unread;
        }

        private readonly UnreadList _unread;
        private List<ThreadView> _rows = new(); // The last thread list as T3 reported it, before the unread list.

        // A thread opened from the keypad counts as read until it changes again.
        public void MarkRead(ThreadView thread)
        {
            this._unread.MarkRead(thread);
            if (this.Connection == Connection.Online)
            {
                this.Publish(Connection.Online, ThreadModel.Sort(this._unread.Apply(this._rows)));
            }
        }

        public event Action Changed;

        public event Action SignedOut;

        public Connection Connection { get; private set; } = Connection.Connecting;

        public IReadOnlyList<ThreadView> Threads { get; private set; } = Array.Empty<ThreadView>();

        public void Start()
        {
            this._stop = new CancellationTokenSource();
            var ct = this._stop.Token;
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    await this.Tick(ct);
                    try { await Task.Delay(Interval, ct); } catch (OperationCanceledException) { }
                }
            });
        }

        // The current read of linked machines. It runs beside the local poll so a slow machine cannot delay it.
        public Task RemoteRefresh { get; private set; } = Task.CompletedTask;

        public void Stop() => this._stop?.Cancel();

        public async Task Tick(CancellationToken ct)
        {
            var token = this._token();
            if (String.IsNullOrEmpty(token))
            {
                this.Publish(Connection.SignedOut, Array.Empty<ThreadView>());
                return;
            }
            try
            {
                var origin = this._origin();
                if (this._tick++ % ProjectRefreshTicks == 0)
                {
                    this._projects = await this.ReadProjects(origin, token, ct);
                }
                await this.ReadRequests(origin, token, ct);
                var needs = this._pending.Values.ToHashSet();
                var rows = new List<ThreadView>();
                foreach (var page in await this.ReadThreads(origin, token, null, ct))
                {
                    rows.AddRange(ThreadModel.Parse(page, this._projects, needs));
                }
                if (this.RemoteRefresh.IsCompleted)
                {
                    this.RemoteRefresh = this.RefreshRemotes(origin, token, this._generation, ct);
                }
                rows.AddRange(this._remote.Values.SelectMany(r => r));
                this._lastError = null;
                this._rows = rows;
                this.Publish(Connection.Online, ThreadModel.Sort(this._unread.Apply(rows)));
            }
            catch (SignedOutException)
            {
                this.Reset();
                this.SignedOut?.Invoke();
                this.Publish(Connection.SignedOut, Array.Empty<ThreadView>());
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                // Log once per distinct failure, since this repeats every two seconds.
                if (this._lastError != ex.Message)
                {
                    this._lastError = ex.Message;
                    this._log(ex.Message);
                }
                this._tick = 0;
                this.Publish(Connection.Offline, Array.Empty<ThreadView>());
            }
        }

        private void Reset()
        {
            this._pending.Clear();
            this._needsCursor = this._resolvedCursor = null;
            this._tick = 0;
            this._generation++;
            this._links = new();
            this._remoteTick = 0;
            this._remote.Clear();
        }

        private async Task RefreshRemotes(String origin, String token, Int32 generation, CancellationToken ct)
        {
            try
            {
                var full = this._remoteTick++ % ProjectRefreshTicks == 0;
                if (full)
                {
                    this._links = await this.ReadLinks(origin, token, ct);
                }
                var links = this._links;
                foreach (var gone in this._remote.Keys.Except(links).ToList())
                {
                    this._remote.TryRemove(gone, out _);
                }
                foreach (var env in links)
                {
                    if (!this._remoteProjects.ContainsKey(env))
                    {
                        this._remoteProjects[env] = new();
                    }
                }
                await Task.WhenAll(links.Select(env => this.RefreshRemote(origin, token, env, full, generation, ct)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                // Retry at the next full refresh. The links tool does not exist while Linked environments is off.
                this._links = new();
                this._remote.Clear();
                this.LogRemote("links", ex.Message);
            }
        }

        private async Task RefreshRemote(String origin, String token, String env, Boolean full, Int32 generation, CancellationToken ct)
        {
            try
            {
                var projects = this._remoteProjects[env];
                if (full || projects.Count == 0)
                {
                    foreach (var (id, title) in await this.ReadProjects(origin, token, ct, env))
                    {
                        projects[id] = title;
                    }
                }
                var pages = await this.ReadThreads(origin, token, null, ct, env);
                var needs = new HashSet<String>();
                foreach (var t in pages.SelectMany(p => p.EnumerateArray()))
                {
                    if (ThreadModel.Str(t, "status") is not ("running" or "waiting") || ThreadModel.Bool(t, "settled") || ThreadModel.Bool(t, "snoozed"))
                    {
                        continue;
                    }
                    try
                    {
                        // Request events are not forwarded between machines, so open questions are read per thread.
                        var id = ThreadModel.Str(t, "threadId");
                        var result = await this._mcp.CallTool(origin, token, "t3_pending_request", new { action = "list", environmentId = env, threadId = id }, ct);
                        if (result.GetProperty("requestIds").GetArrayLength() > 0)
                        {
                            needs.Add(id);
                        }
                    }
                    catch (InvalidOperationException ex)
                    {
                        this.LogRemote(env + " requests", ex.Message);
                    }
                }
                var rows = pages.SelectMany(p => ThreadModel.Parse(p, projects, needs, env)).ToList();
                if (generation == this._generation)
                {
                    if (!this._remote.TryGetValue(env, out var before) || before.Count != rows.Count)
                    {
                        this._log($"Linked machine {env}: {rows.Count} threads");
                    }
                    this._remote[env] = rows;
                    this._remoteErrors.TryRemove(env, out _);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                // Old statuses would be misleading, so an unreachable machine's threads are removed.
                this._remote.TryRemove(env, out _);
                this.LogRemote(env, ex.Message);
            }
        }

        private async Task<List<String>> ReadLinks(String origin, String token, CancellationToken ct)
        {
            var result = await this._mcp.CallTool(origin, token, "t3_environment_links", new { }, ct);
            this._remoteErrors.TryRemove("links", out _);
            return result.GetProperty("links").EnumerateArray()
                .Where(l => ThreadModel.Str(l, "status") == "reachable")
                .Select(l => ThreadModel.Str(l, "environmentId")).ToList();
        }

        private void LogRemote(String key, String message)
        {
            if (!this._remoteErrors.TryGetValue(key, out var before) || before != message)
            {
                this._remoteErrors[key] = message;
                this._log($"Linked machines ({key}): {message}");
            }
        }

        private async Task ReadRequests(String origin, String token, CancellationToken ct)
        {
            var first = this._needsCursor == null;
            var needs = await this.Drain(origin, token, "thread.needs_input", this._needsCursor, ct);
            var resolved = await this.Drain(origin, token, "thread.input_resolved", this._resolvedCursor, ct);

            // The server restarted or dropped events, so this history is incomplete. Rebuild it.
            if (!first && (needs.Truncated || resolved.Truncated))
            {
                this._pending.Clear();
                first = true;
                needs = await this.Drain(origin, token, "thread.needs_input", null, ct);
                resolved = await this.Drain(origin, token, "thread.input_resolved", null, ct);
            }

            // Questions older than the server's buffer. T3 does not list old approvals.
            if (first)
            {
                foreach (var page in await this.ReadThreads(origin, token, new[] { "running", "waiting" }, ct))
                {
                    foreach (var t in page.EnumerateArray())
                    {
                        var id = ThreadModel.Str(t, "threadId");
                        var result = await this._mcp.CallTool(origin, token, "t3_pending_request", new { action = "list", threadId = id }, ct);
                        foreach (var request in result.GetProperty("requestIds").EnumerateArray())
                        {
                            this._pending[request.GetString()] = id;
                        }
                    }
                }
            }

            foreach (var e in needs.Events)
            {
                this._pending[ThreadModel.Str(e, "requestId")] = ThreadModel.Str(e, "threadId");
            }
            foreach (var e in resolved.Events)
            {
                this._pending.Remove(ThreadModel.Str(e, "requestId"));
            }
            this._needsCursor = needs.Cursor;
            this._resolvedCursor = resolved.Cursor;
        }

        private async Task<(List<JsonElement> Events, String Cursor, Boolean Truncated)> Drain(String origin, String token, String name, String cursor, CancellationToken ct)
        {
            var events = new List<JsonElement>();
            var truncated = false;
            while (true)
            {
                var page = await this._mcp.PollEvents(origin, token, name, cursor, ct);
                events.AddRange(page.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("data")));
                cursor = ThreadModel.Str(page, "cursor");
                truncated |= ThreadModel.Bool(page, "truncated");
                if (!ThreadModel.Bool(page, "hasMore"))
                {
                    return (events, cursor, truncated);
                }
            }
        }

        private async Task<List<JsonElement>> ReadThreads(String origin, String token, String[] statuses, CancellationToken ct, String env = null)
        {
            var pages = new List<JsonElement>();
            Int32? cursor = 0;
            while (cursor != null)
            {
                var args = new Dictionary<String, Object> { ["allProjects"] = true, ["includeSubagents"] = false, ["settled"] = false, ["snoozed"] = false, ["limit"] = 100, ["cursor"] = cursor };
                if (env != null)
                {
                    args["environmentId"] = env;
                }
                if (statuses != null)
                {
                    args["statuses"] = statuses;
                }
                var page = await this._mcp.CallTool(origin, token, "t3_thread_list", args, ct);
                pages.Add(page.GetProperty("threads"));
                cursor = Next(page);
            }
            return pages;
        }

        private async Task<Dictionary<String, String>> ReadProjects(String origin, String token, CancellationToken ct, String env = null)
        {
            var projects = new Dictionary<String, String>();
            Int32? cursor = 0;
            while (cursor != null)
            {
                var args = new Dictionary<String, Object> { ["limit"] = 100, ["cursor"] = cursor };
                if (env != null)
                {
                    args["environmentId"] = env;
                }
                var page = await this._mcp.CallTool(origin, token, "t3_project_list", args, ct);
                foreach (var p in page.GetProperty("projects").EnumerateArray())
                {
                    projects[ThreadModel.Str(p, "id")] = ThreadModel.Str(p, "title");
                }
                cursor = Next(page);
            }
            return projects;
        }

        public async Task<List<PullRequestView>> ReadPullRequests(ThreadView thread, CancellationToken ct)
        {
            var all = new List<PullRequestView>();
            String cursor = null;
            do
            {
                var args = new Dictionary<String, Object> { ["threadId"] = thread.Id };
                if (thread.Environment != null)
                {
                    args["environmentId"] = thread.Environment;
                }
                if (cursor != null)
                {
                    args["cursor"] = cursor;
                }
                var page = await this._mcp.CallTool(this._origin(), this._token(), "list_thread_pull_requests", args, ct);
                all.AddRange(PullRequests.Parse(page));
                cursor = ThreadModel.Str(page, "nextCursor");
            }
            while (cursor != null);
            return PullRequests.Sort(all);
        }

        private static Int32? Next(JsonElement page) =>
            page.TryGetProperty("nextCursor", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : null;

        private void Publish(Connection connection, IReadOnlyList<ThreadView> threads)
        {
            if (this.Connection == connection && this.Threads.SequenceEqual(threads))
            {
                return;
            }
            this.Connection = connection;
            this.Threads = threads;
            this.Changed?.Invoke();
        }
    }
}
