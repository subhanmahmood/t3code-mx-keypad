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
            foreach (var hold in this._holds.Values)
            {
                hold.Timer.Cancel();
            }
            return true;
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
        // Sign-in and the pull request screen act on the press, as before.
        protected override Boolean ProcessButtonEvent2(String actionParameter, DeviceButtonEvent2 buttonEvent)
        {
            if (!Int32.TryParse(actionParameter, out var key))
            {
                return false;
            }
            PluginLog.Verbose($"Key {key}: {buttonEvent.EventType} after {buttonEvent.PressDuration} ms");
            var holding = this.T3.Monitor.Connection != Connection.SignedOut && this._screen == null;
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

        // Runs for presses that ProcessButtonEvent2 passes on, and when the service runs the action without a key event.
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
