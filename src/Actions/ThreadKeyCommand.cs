namespace Loupedeck.T3CodePlugin
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    using Loupedeck.T3CodePlugin.Render;
    using Loupedeck.T3CodePlugin.T3;

    using ThreadState = Loupedeck.T3CodePlugin.T3.ThreadState;

    // Three keypad pages of keys. Key 1 shows the thread that most needs attention.
    public class ThreadKeyCommand : PluginDynamicCommand
    {
        private const Int32 Slots = 27;
        private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(66); // 15 frames a second
        private static readonly TimeSpan Rest = TimeSpan.FromMilliseconds(200);
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        private readonly ConcurrentDictionary<Int32, String> _shown = new();
        private readonly ConcurrentDictionary<Int32, Double> _pressed = new();
        private readonly ConcurrentDictionary<PluginImageSize, Int32> _pixels = new();
        private readonly FrameSchedule _schedule = new(KeyRenderer.Continuous ? 60 : 20);
        private readonly Object _refresh = new();

        // Thread id -> its state and when the plugin saw it change. Drives the one-time animations.
        private Dictionary<String, (ThreadState State, Double At)> _states = new();
        private CancellationTokenSource _animation;
        private Boolean _drawFailed;

        public ThreadKeyCommand()
        {
            // The plugin draws the whole key. Otherwise the service shrinks the image and draws the name over it.
            this.IsWidget = true;
            for (var i = 1; i <= Slots; i++)
            {
                this.AddParameter(i.ToString(), $"Thread {i}", "Threads");
            }
        }

        // The thread whose pull requests the keys show, or null for the thread list.
        private sealed record PullRequestScreen(Int32 BackKey, ThreadView Thread, List<PullRequestView> Items);

        private volatile PullRequestScreen _screen;
        private CancellationTokenSource _loading;

        private T3CodePlugin T3 => (T3CodePlugin)this.Plugin;

        protected override Boolean OnLoad()
        {
            this.T3.Monitor.Changed += this.OnChanged;
            var animation = this._animation = new CancellationTokenSource();
            _ = Task.Run(() => this.Animate(animation.Token));
            return true;
        }

        protected override Boolean OnUnload()
        {
            this.T3.Monitor.Changed -= this.OnChanged;
            this._animation?.Cancel();
            this._loading?.Cancel();
            return true;
        }

        protected override void RunCommand(String actionParameter)
        {
            if (this.T3.Monitor.Connection == Connection.SignedOut)
            {
                this.T3.BeginSignIn();
                return;
            }
            if (!Int32.TryParse(actionParameter, out var key))
            {
                return;
            }
            var screen = this._screen;
            if (screen != null)
            {
                if (key == screen.BackKey)
                {
                    this.CloseScreen();
                }
                else if (ItemFor(screen, key)?.Url is String url)
                {
                    this.Flash(key);
                    ThreadOpener.OpenWeb(url);
                }
                return;
            }
            var thread = this.Find(key);
            if (thread?.DeepLink == null)
            {
                return;
            }
            this.Flash(key);
            ThreadOpener.Open(thread.DeepLink);
            this._loading?.Cancel();
            if (thread.PullRequestCount > 0)
            {
                var loading = this._loading = new CancellationTokenSource();
                _ = Task.Run(() => this.ShowPullRequests(key, thread, loading.Token));
            }
        }

        // Loads the pull requests, then keeps them current until the screen closes.
        private async Task ShowPullRequests(Int32 key, ThreadView thread, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var items = await this.T3.Monitor.ReadPullRequests(thread, ct);
                    ct.ThrowIfCancellationRequested();
                    if (items.Count == 0)
                    {
                        this.CloseScreen();
                        return;
                    }
                    this._screen = new PullRequestScreen(PullRequestLayout.BackKey(key), thread, items);
                    this.Refresh();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    PluginLog.Warning(ex, "Could not read the linked pull requests");
                    if (this._screen == null)
                    {
                        return;
                    }
                }
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { }
            }
        }

        private void CloseScreen()
        {
            this._loading?.Cancel();
            this._screen = null;
            this.Refresh();
        }

        // A short flash confirms that a press was received.
        private void Flash(Int32 key)
        {
            this._pressed[key] = Clock.Elapsed.TotalSeconds;
            this.Refresh();
        }

        private void OnChanged() => this.Refresh();

        // Moving keys are redrawn up to 15 times a second. With nothing moving, the loop only checks for the next burst.
        private async Task Animate(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var moving = this.Refresh();
                try
                {
                    await Task.Delay(moving ? Frame : Rest, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        // Redraws the keys that are moving or whose content changed. Returns true while any key is moving.
        private Boolean Refresh()
        {
            lock (this._refresh)
            {
                if (this.T3.Monitor.Connection is Connection.SignedOut or Connection.Offline)
                {
                    this._loading?.Cancel();
                    this._screen = null;
                }
                var now = Clock.Elapsed.TotalSeconds;
                var threads = this.T3.Monitor.Threads;
                var states = new Dictionary<String, (ThreadState State, Double At)>();
                foreach (var t in threads)
                {
                    // A thread seen for the first time gets no animation. Only a change the plugin saw does.
                    states[t.Id] = !this._states.TryGetValue(t.Id, out var before) ? (t.State, -1e9)
                        : before.State == t.State ? before : (t.State, now);
                }
                this._states = states;

                var screen = this._screen;
                var rates = new Dictionary<Int32, Int32>();
                var changed = new List<Int32>();
                for (var key = 1; key <= Slots; key++)
                {
                    var t = threads.ElementAtOrDefault(key - 1);
                    String content;
                    var rate = this.MotionFor(key, null, now).SincePress < 0.35 ? 15 : 0;
                    if (screen != null)
                    {
                        content = key == screen.BackKey ? $"back|{screen.Thread.Title}" : $"pr|{ItemFor(screen, key)}";
                    }
                    else if (t != null)
                    {
                        content = $"{t.Id}|{t.Title}|{t.Project}|{t.State}|{t.PullRequestCount}";
                        rate = KeyRenderer.FramesPerSecond(t.State, this.MotionFor(key, t, now));
                    }
                    else
                    {
                        content = key == 1 ? this.T3.Monitor.Connection.ToString() : "";
                        rate = key == 1 && this.T3.Monitor.Connection == Connection.Connecting ? 10 : rate;
                    }
                    if (rate > 0)
                    {
                        rates[key] = rate;
                    }
                    // The change from moving to resting counts as new content, so the key ends on its resting picture.
                    content += rate > 0 ? "|moving" : "";
                    if (!this._shown.TryGetValue(key, out var shown) || shown != content)
                    {
                        this._shown[key] = content;
                        changed.Add(key);
                    }
                }
                foreach (var key in this._schedule.Due(rates, now).Union(changed))
                {
                    this.ActionImageChanged(key.ToString());
                }
                return rates.Count > 0;
            }
        }

        // Each thread gets its own offset, so several working threads do not all sweep at the same moment.
        private static Double Offset(ThreadView thread) =>
            thread == null ? 0 : (UInt32)thread.Id.Aggregate(17, (h, ch) => unchecked(h * 31 + ch)) % 5000 / 1000.0;

        private Motion MotionFor(Int32 key, ThreadView thread, Double now) => new(
            now + Offset(thread),
            thread != null && this._states.TryGetValue(thread.Id, out var state) ? now - state.At : 1e9,
            this._pressed.TryGetValue(key, out var pressed) ? now - pressed : 1e9);

        private static PullRequestView ItemFor(PullRequestScreen screen, Int32 key) =>
            screen.Items.ElementAtOrDefault(PullRequestLayout.IndexFor(key, screen.BackKey));

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize)
        {
            if (!Int32.TryParse(actionParameter, out var key))
            {
                return null;
            }
            try
            {
                var pixels = this._pixels.GetOrAdd(imageSize, size =>
                {
                    using var probe = new BitmapBuilder(size);
                    PluginLog.Info($"Drawing keys at {probe.Width} pixels");
                    return probe.Width;
                });
                var now = Clock.Elapsed.TotalSeconds;
                var screen = this._screen;
                var thread = this.Find(key);
                var motion = this.MotionFor(key, screen == null ? thread : null, now);
                var png = screen != null
                    ? key == screen.BackKey ? KeyRenderer.Back(pixels, screen.Thread.Title, motion)
                        : ItemFor(screen, key) is PullRequestView pr ? KeyRenderer.PullRequest(pixels, pr, motion) : KeyRenderer.Blank(pixels)
                    : thread != null ? KeyRenderer.Thread(pixels, thread, motion)
                    : key == 1 ? KeyRenderer.Status(pixels, this.T3.Monitor.Connection, motion) : KeyRenderer.Blank(pixels);

                return BitmapImage.FromArray(png);
            }
            catch (Exception ex)
            {
                // The drawing library comes from the Logi service. If an update changes it, show plain text instead of nothing.
                if (!this._drawFailed)
                {
                    this._drawFailed = true;
                    PluginLog.Error(ex, "Could not draw a key, so plain text is shown");
                }
                using var plain = new BitmapBuilder(imageSize);
                plain.Clear(BitmapColor.Black);
                plain.DrawText(this.Find(key)?.Title ?? "", BitmapColor.White);
                return plain.ToImage();
            }
        }

        private ThreadView Find(Int32 key) => this.T3.Monitor.Threads.ElementAtOrDefault(key - 1);
    }
}
