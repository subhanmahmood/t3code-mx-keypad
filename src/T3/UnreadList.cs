namespace Loupedeck.T3CodePlugin.T3
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;

    // Stands in for T3's read state while t3_thread_list leaves lastVisitedAt out.
    // A finished thread is Done if it changed after the plugin last counted it as read, and Idle otherwise.
    // It counts as read when the plugin first sees it, and again each time it is opened from the keypad.
    // Opening a thread in T3 itself does not count, because T3 does not report it.
    public sealed class UnreadList
    {
        private const Int32 MaxEntries = 500;

        private readonly Object _lock = new();
        private readonly Action<String> _save;
        private Dictionary<String, DateTimeOffset> _readAt = new(); // environment/thread id -> read up to

        public UnreadList(Action<String> save) => this._save = save;

        public void Load(String json)
        {
            if (String.IsNullOrEmpty(json))
            {
                return;
            }
            try
            {
                var stored = JsonSerializer.Deserialize<Dictionary<String, DateTimeOffset>>(json);
                if (stored != null)
                {
                    lock (this._lock)
                    {
                        this._readAt = stored;
                    }
                }
            }
            catch (JsonException)
            {
                // A damaged list starts over: every thread counts as read.
            }
        }

        // Threads whose read state T3 reported are left as they are.
        public List<ThreadView> Apply(IEnumerable<ThreadView> threads)
        {
            var result = new List<ThreadView>();
            var changed = false;
            lock (this._lock)
            {
                foreach (var t in threads)
                {
                    if (t.ReadState)
                    {
                        result.Add(t);
                        continue;
                    }
                    // Recorded whatever its state, so a thread first seen running is unread when it finishes.
                    var key = Key(t);
                    if (!this._readAt.TryGetValue(key, out var readAt))
                    {
                        this._readAt[key] = readAt = t.UpdatedAt;
                        changed = true;
                    }
                    result.Add(t.State != ThreadState.Done || t.UpdatedAt > readAt ? t : t with { State = ThreadState.Idle });
                }
            }
            if (changed)
            {
                this.Save();
            }
            return result;
        }

        public void MarkRead(ThreadView thread)
        {
            lock (this._lock)
            {
                var now = DateTimeOffset.UtcNow;
                this._readAt[Key(thread)] = thread.UpdatedAt > now ? thread.UpdatedAt : now;
            }
            this.Save();
        }

        private void Save()
        {
            String json;
            lock (this._lock)
            {
                if (this._readAt.Count > MaxEntries)
                {
                    this._readAt = this._readAt.OrderByDescending(e => e.Value).Take(MaxEntries).ToDictionary(e => e.Key, e => e.Value);
                }
                json = JsonSerializer.Serialize(this._readAt);
            }
            this._save(json);
        }

        private static String Key(ThreadView t) => $"{t.Environment ?? "local"}/{t.Id}";
    }
}
