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

    // A set of keys that shows threads: what each key shows, what a press does, and when it is redrawn.
    // ThreadKeyCommand and ThreadFolder each own one and pass the service's calls on to it.
    public sealed class ThreadBoard
    {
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

        private readonly Action<String> _imageChanged;

        public ThreadBoard(T3CodePlugin plugin, KeyLayout layout, Action<String> imageChanged)
        {
            this.T3 = plugin;
            this.Layout = layout;
            this._imageChanged = imageChanged;
        }

        public KeyLayout Layout { get; }

        // False while the folder is closed, so nothing is animated for its keys.
        private volatile Boolean _visible = true;

        // Every key counts as changed, because the service may hold pictures from the last time.
        public void Show()
        {
            this._shown.Clear();
            this._visible = true;
        }

        public void Hide()
        {
            this._visible = false;
            this._moving = false;
            this._loading?.Cancel();
            this._screen = null;
        }

        public Boolean ShowsPullRequests => this._screen != null;

        // Set by the folder: leaves the folder, and remembers where the New thread key goes.
        public Action Close { get; init; }

        public Action<Int32> NewThreadMoved { get; init; }

        // Called before each redraw check, a few times a second.
        public Action Tick { get; init; }

        // True while the user picks a place for the New thread key.
        private volatile Boolean _moving;

        // The thread whose pull requests the keys show, or null for the thread list.
        private sealed record PullRequestScreen(Int32 BackKey, ThreadView Thread, List<PullRequestView> Items);

        private volatile PullRequestScreen _screen;
        private CancellationTokenSource _loading;

        private T3CodePlugin T3 { get; }

        public void Start()
        {
            this.T3.Monitor.Changed += this.OnChanged;
            var animation = this._animation = new CancellationTokenSource();
            _ = Task.Run(() => this.Animate(animation.Token));
        }

        public void Stop()
        {
            this.T3.Monitor.Changed -= this.OnChanged;
            this._animation?.Cancel();
            this._loading?.Cancel();
            foreach (var hold in this._holds.Values)
            {
                hold.Timer.Cancel();
            }
        }

        // How long a thread key must be held to count as a long press.
        private static readonly TimeSpan LongPress = TimeSpan.FromMilliseconds(500);

        // A thread key that is held down. Done is set once the press has been acted on, so it acts only once.
        private sealed class Hold
        {
            public ThreadView Thread;
            public CancellationTokenSource Timer;
            public Int32 Done;
        }

        private readonly ConcurrentDictionary<Int32, Hold> _holds = new();

        // Thread keys: a short press opens the thread, a long press shows its pull requests.
        // The long press fires once the key has been held for LongPress, without waiting for the release.
        // Sign-in, the pull request screen and picking a place for New thread act on the press.
        // New thread and the folder's Back key act on the release, because either can change what the key is.
        public Boolean ProcessButtonEvent(String actionParameter, DeviceButtonEvent2 buttonEvent)
        {
            if (!Int32.TryParse(actionParameter, out var key))
            {
                return false;
            }
            PluginLog.Verbose($"Key {key}: {buttonEvent.EventType} after {buttonEvent.PressDuration} ms");
            var holding = !this._moving && (this.Layout.IsNewThread(key) || (this._screen == null
                && (this.Layout.IsClose(key) || this.T3.Monitor.Connection != Connection.SignedOut)));
            switch (buttonEvent.EventType)
            {
                case DeviceButtonEventType.Press when !holding:
                    this.RunCommand(actionParameter);
                    break;
                case DeviceButtonEventType.Press:
                    var hold = new Hold { Thread = this.Find(key), Timer = new CancellationTokenSource() };
                    if (this._holds.TryRemove(key, out var stale))
                    {
                        stale.Timer.Cancel();
                    }
                    this._holds[key] = hold;
                    _ = this.FireLongPressAfter(key, hold);
                    break;
                case DeviceButtonEventType.LongPress:
                    if (this._holds.TryGetValue(key, out var held))
                    {
                        this.Act(key, held, longPress: true);
                    }
                    break;
                case DeviceButtonEventType.Release:
                    if (this._holds.TryRemove(key, out var released))
                    {
                        released.Timer.Cancel();
                        this.Act(key, released, longPress: buttonEvent.PressDuration >= LongPress.TotalMilliseconds);
                    }
                    break;
            }
            // Handled here, so the service does not also run RunCommand.
            return true;
        }

        private async Task FireLongPressAfter(Int32 key, Hold hold)
        {
            try
            {
                await Task.Delay(LongPress, hold.Timer.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            this.Act(key, hold, longPress: true);
        }

        private void Act(Int32 key, Hold hold, Boolean longPress)
        {
            if (Interlocked.Exchange(ref hold.Done, 1) == 1)
            {
                return;
            }
            if (this.Layout.IsNewThread(key))
            {
                if (longPress)
                {
                    this._moving = true;
                    this.Refresh();
                }
                else
                {
                    this.Flash(key);
                    this.T3.NewThread();
                }
                return;
            }
            if (this.Layout.IsClose(key))
            {
                this.Close?.Invoke();
                return;
            }
            var thread = hold.Thread;
            if (thread == null)
            {
                return;
            }
            // A long press on a thread without pull requests opens it, so the key never does nothing.
            if (longPress && thread.PullRequestCount > 0)
            {
                this.Flash(key);
                this._loading?.Cancel();
                var loading = this._loading = new CancellationTokenSource();
                _ = Task.Run(() => this.ShowPullRequests(key, thread, loading.Token));
            }
            else
            {
                this.OpenThread(key, thread);
            }
        }

        private void OpenThread(Int32 key, ThreadView thread)
        {
            if (thread?.DeepLink == null)
            {
                return;
            }
            this.Flash(key);
            ThreadOpener.Open(thread.DeepLink);
            this.T3.Monitor.MarkRead(thread);
        }

        // Runs for presses that ProcessButtonEvent passes on, and when the service runs the action without a key event.
        public void RunCommand(String actionParameter)
        {
            if (!Int32.TryParse(actionParameter, out var key))
            {
                return;
            }
            if (this._moving)
            {
                this.Layout.NewThreadCell = KeyLayout.CellOf(key);
                this._moving = false;
                this.NewThreadMoved?.Invoke(this.Layout.NewThreadCell);
                this.CloseScreen(); // Its Back key may be where New thread is now.
                return;
            }
            var screen = this._screen;
            if (this.Layout.IsNewThread(key) || (screen == null && this.Layout.IsClose(key)))
            {
                this.Act(key, new Hold(), longPress: false);
                return;
            }
            if (this.T3.Monitor.Connection == Connection.SignedOut)
            {
                this.T3.BeginSignIn();
                return;
            }
            if (screen != null)
            {
                if (key == screen.BackKey)
                {
                    this.CloseScreen();
                }
                else if (this.ItemFor(screen, key)?.Url is String url)
                {
                    this.Flash(key);
                    ThreadOpener.OpenWeb(url);
                }
                return;
            }
            this.OpenThread(key, this.Find(key));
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
                    this._screen = new PullRequestScreen(this.Layout.FirstOnPage(key), thread, items);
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
                this.Tick?.Invoke();
                var moving = this._visible && this.Refresh();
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
                for (var key = 1; key <= this.Layout.Keys; key++)
                {
                    var index = this.Layout.ThreadIndex(key);
                    var t = index < 0 ? null : threads.ElementAtOrDefault(index);
                    String content;
                    var rate = this.MotionFor(key, null, now).SincePress < 0.35 ? 15 : 0;
                    if (this._moving)
                    {
                        content = this.Layout.IsNewThread(key) ? "keep" : "move";
                    }
                    else if (this.Layout.IsNewThread(key))
                    {
                        content = "new";
                    }
                    else if (screen != null)
                    {
                        content = key == screen.BackKey ? $"back|{screen.Thread.Title}" : $"pr|{this.ItemFor(screen, key)}";
                    }
                    else if (this.Layout.IsClose(key))
                    {
                        content = "close";
                    }
                    else if (t != null)
                    {
                        content = $"{t.Id}|{t.Title}|{t.Project}|{t.State}|{t.PullRequestCount}";
                        rate = KeyRenderer.FramesPerSecond(t.State, this.MotionFor(key, t, now));
                    }
                    else
                    {
                        content = index == 0 ? this.T3.Monitor.Connection.ToString() : "";
                        rate = index == 0 && this.T3.Monitor.Connection == Connection.Connecting ? 10 : rate;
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
                    this._imageChanged(key.ToString());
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

        private PullRequestView ItemFor(PullRequestScreen screen, Int32 key) =>
            screen.Items.ElementAtOrDefault(this.Layout.PullRequestIndex(key, screen.BackKey));

        public BitmapImage Draw(String actionParameter, PluginImageSize imageSize)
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
                var png = this._moving ? KeyRenderer.MoveHere(pixels, this.Layout.IsNewThread(key))
                    : this.Layout.IsNewThread(key) ? KeyRenderer.NewThread(pixels, "Hold to move", motion)
                    : screen != null ? key == screen.BackKey ? KeyRenderer.Back(pixels, screen.Thread.Title, motion)
                        : this.ItemFor(screen, key) is PullRequestView pr ? KeyRenderer.PullRequest(pixels, pr, motion) : KeyRenderer.Blank(pixels)
                    : this.Layout.IsClose(key) ? KeyRenderer.Back(pixels, "Close threads", motion)
                    : thread != null ? KeyRenderer.Thread(pixels, thread, motion)
                    : this.Layout.ThreadIndex(key) == 0 ? KeyRenderer.Status(pixels, this.T3.Monitor.Connection, motion) : KeyRenderer.Blank(pixels);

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

        private ThreadView Find(Int32 key)
        {
            var index = this.Layout.ThreadIndex(key);
            return index < 0 ? null : this.T3.Monitor.Threads.ElementAtOrDefault(index);
        }
    }
}
