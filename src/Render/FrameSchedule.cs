namespace Loupedeck.T3CodePlugin.Render
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    // Decides which moving keys to redraw on each tick. Each redraw costs the Logi service about 20 ms of CPU,
    // so the total across all keys is capped. With many keys moving at once, each one moves less smoothly.
    public sealed class FrameSchedule
    {
        private readonly Double _budget; // redraws a second across all keys
        private readonly Dictionary<Int32, Double> _due = new();

        public FrameSchedule(Double budget = 20) => this._budget = budget;

        // rates: key -> redraws a second it wants now. Keys at rest are left out.
        public List<Int32> Due(IReadOnlyDictionary<Int32, Int32> rates, Double now)
        {
            foreach (var gone in this._due.Keys.Where(k => !rates.ContainsKey(k)).ToList())
            {
                this._due.Remove(gone);
            }
            var slowdown = Math.Max(1, rates.Values.Sum() / this._budget);
            var due = new List<Int32>();
            foreach (var (key, rate) in rates)
            {
                if (!this._due.TryGetValue(key, out var at) || now >= at)
                {
                    due.Add(key);
                    this._due[key] = now + slowdown / rate;
                }
            }
            return due;
        }
    }
}
