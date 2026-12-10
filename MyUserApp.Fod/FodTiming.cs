using System.Diagnostics;

namespace MyUserApp.Fod
{
    /// <summary>
    /// Wall-clock time of each step of one detection, in milliseconds, in the order the steps first ran.
    /// A step that runs many times (the tiles) adds up. Not thread-safe: one detection fills one instance.
    /// </summary>
    internal sealed class FodTiming
    {
        private readonly List<string> _order = new();
        private readonly Dictionary<string, double> _ms = new();

        /// <summary>A start mark for <see cref="Since"/>.</summary>
        public static long Now => Stopwatch.GetTimestamp();

        /// <summary>Adds the time from <paramref name="start"/> (a <see cref="Now"/> mark) until now to the step.</summary>
        public void Since(string step, long start) => Add(step, Stopwatch.GetElapsedTime(start).TotalMilliseconds);

        public void Add(string step, double ms)
        {
            if (_ms.TryGetValue(step, out double had)) _ms[step] = had + ms;
            else { _order.Add(step); _ms[step] = ms; }
        }

        public bool Contains(string step) => _ms.ContainsKey(step);

        public double this[string step] => _ms.TryGetValue(step, out double v) ? v : 0;

        /// <summary>(step, ms) in the order the steps first ran.</summary>
        public IReadOnlyList<(string Step, double Ms)> Steps => _order.Select(s => (s, _ms[s])).ToList();
    }
}
