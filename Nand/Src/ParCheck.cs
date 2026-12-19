using System.Diagnostics;

namespace Nand;

/// <summary>
/// Dev aid (--pars [level|all] [seconds]): finds the fewest NAND gates each puzzle needs. A gate reads two signals
/// (the same one twice makes a NOT) and drives one, which can feed any number of pins. Combinational puzzles with
/// up to 6 inputs are searched exhaustively over loop-free circuits by truth table, one gate count at a time, so
/// the first circuit found is the smallest; sequential ones by simulating every circuit, while there are few
/// enough. Each search stops at the time limit. A found circuit is printed in the reference solutions' syntax and
/// run through the game's simulator.
/// </summary>
static class ParCheck
{
    public static int Run(string? only, int seconds)
    {
        foreach (var level in Levels.All())
        {
            if (only is not null && only != "all" && level.Id != only) continue;
            var sw = Stopwatch.StartNew();
            string verdict = level.Sequential ? Sequential(level, seconds) : Combinational(level, seconds);
            Console.WriteLine($"{level.Id,-8} par {level.Par,2}: {verdict}  ({sw.Elapsed.TotalSeconds:F1}s)");
        }
        return 0;
    }

    static string Verdict(Level level, int k) => $"NEEDS {k}{(k < level.Par ? " (beats par)" : k > level.Par ? " (above par)" : "")}";

    // ------------------------------------------------------------------ combinational: search by truth table

    static string Combinational(Level level, int seconds)
    {
        int n = level.Inputs.Length;
        if (n > 6) return "skipped (more than 6 inputs)";
        int bits = 1 << n;
        ulong full = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
        var inputs = new ulong[n];
        for (int m = 0; m < bits; m++)
            for (int i = 0; i < n; i++)
                if ((m >> (n - 1 - i) & 1) != 0) inputs[i] |= 1UL << m;   // input 0 is the most significant bit
        var targets = new ulong[level.Outputs.Length];
        foreach (var row in level.Tests)
        {
            int m = 0;
            for (int i = 0; i < n; i++) if (row.In[i]) m |= 1 << (n - 1 - i);
            for (int o = 0; o < targets.Length; o++) if (row.Out[o]) targets[o] |= 1UL << m;
        }
        var solver = new TableSolver(inputs, targets, full, Stopwatch.StartNew(), seconds);
        for (int k = 0; k <= 40; k++)
        {
            var found = solver.Solve(k);
            if (found is not null) return $"{Verdict(level, k)}  {Format(found)}  {InGame(level, found)}";
            if (solver.TimedOut) return $"none with {k - 1} or fewer gates; gave up at {k} (time limit)";
        }
        return "none with 40 or fewer gates";
    }

    static string Format(string[] spec) => string.Join(", ", spec.Select(s => "\"" + s + "\""));

    static string InGame(Level level, string[] spec)
    {
        var net = SelfTest.Build(level, spec);
        Verifier.Run(net, level, out int failures);
        return failures == 0 ? "[game simulator: all tests pass]" : $"[GAME SIMULATOR: {failures} TESTS FAIL]";
    }

    sealed class TableSolver(ulong[] inputs, ulong[] targets, ulong full, Stopwatch clock, int seconds)
    {
        readonly HashSet<(ulong, ulong, int)> _visited = new();
        public bool TimedOut;
        // the circuit so far: every signal (inputs, then one per gate) and each gate's two sources (-1 = nothing)
        readonly List<ulong> _sig = new();
        readonly List<(int A, int B)> _gates = new();
        readonly ulong[] _goals = targets.Where(t => !inputs.Contains(t)).Distinct().ToArray();

        public string[]? Solve(int k)
        {
            _visited.Clear();
            _sig.Clear();
            _sig.AddRange(inputs);
            _gates.Clear();
            return Dfs(k) ? Describe() : null;
        }

        int Missing()
        {
            int m = 0;
            foreach (var t in _goals)
                if (!_sig.Contains(t)) m++;
            return m;
        }

        /// <summary>
        /// Gates are added in a canonical order: a gate that doesn't read the gate just before it must come after it
        /// by its sources' truth tables. Two neighbouring gates that don't read each other can be swapped without
        /// changing any signal, so every circuit has an order like that.
        /// </summary>
        static bool After((ulong, ulong) key, (ulong, ulong) prev) => key.Item1 > prev.Item1 || (key.Item1 == prev.Item1 && key.Item2 > prev.Item2);

        ulong Val(int s) => s < 0 ? 0 : _sig[s];

        (ulong, ulong) Key(int a, int b)
        {
            ulong x = Val(a), y = Val(b);
            return x <= y ? (x, y) : (y, x);
        }

        bool Dfs(int remaining)
        {
            if (clock.Elapsed.TotalSeconds > seconds) { TimedOut = true; return false; }
            int missing = Missing();
            if (missing == 0) return remaining == 0 && AllUsed();
            if (missing > remaining) return false;
            // dangling gates (output read by nothing, not a target) must all be read by the gates still to come
            if (Dangling() > 2 * remaining) return false;
            ulong h1 = 1469598103934665603UL, h2 = 0;
            foreach (var v in _sig.Skip(inputs.Length).OrderBy(v => v)) { h1 = (h1 ^ v) * 1099511628211UL; h2 = h2 * 31 + v; }
            if (_visited.Count > 20_000_000) _visited.Clear();   // a memo, not needed for correctness: keep it in bounds
            if (!_visited.Add((h1, h2, remaining))) return false;

            int count = _sig.Count, prevGate = _gates.Count - 1;
            int prev = inputs.Length + prevGate;
            var prevKey = prevGate >= 0 ? Key(_gates[prevGate].A, _gates[prevGate].B) : (0UL, 0UL);
            bool mustHit = missing == remaining;   // every gate left has to make one of the missing targets
            for (int a = 0; a < count; a++)
                for (int b = a; b < count; b++)
                {
                    bool readsPrev = prevGate >= 0 && (a == prev || b == prev);
                    if (prevGate >= 0 && !readsPrev && !After(Key(a, b), prevKey)) continue;
                    ulong v = ~(_sig[a] & _sig[b]) & full;
                    if (_sig.Contains(v)) continue;     // nothing new
                    if (mustHit && !_goals.Contains(v)) continue;
                    _gates.Add((a, b));
                    _sig.Add(v);
                    if (Dfs(remaining - 1)) return true;
                    _sig.RemoveAt(count);
                    _gates.RemoveAt(_gates.Count - 1);
                    if (TimedOut) return false;
                }
            // a gate reading nothing: a constant 1
            if (!_sig.Contains(full) && _goals.Contains(full))
            {
                _gates.Add((-1, -1));
                _sig.Add(full);
                if (Dfs(remaining - 1)) return true;
                _sig.RemoveAt(count);
                _gates.RemoveAt(_gates.Count - 1);
            }
            return false;
        }

        bool Used(int g)
        {
            int s = inputs.Length + g;
            if (targets.Contains(_sig[s])) return true;
            foreach (var (a, b) in _gates)
                if (a == s || b == s) return true;
            return false;
        }

        int Dangling()
        {
            int d = 0;
            for (int g = 0; g < _gates.Count; g++)
                if (!Used(g)) d++;
            return d;
        }

        bool AllUsed()
        {
            for (int g = 0; g < _gates.Count; g++)
                if (!Used(g)) return false;
            return true;
        }

        string Name(int s) => s < inputs.Length ? "i" + s : "g" + (s - inputs.Length);

        string[] Describe()
        {
            var spec = new List<string>();
            for (int g = 0; g < _gates.Count; g++)
            {
                var (a, b) = _gates[g];
                string line = "g" + g;
                if (a >= 0) line += " A=" + Name(a);
                if (b >= 0) line += " B=" + Name(b);
                spec.Add(line);
            }
            for (int o = 0; o < targets.Length; o++)
                if (targets[o] != 0) spec.Add($"o{o}={Name(_sig.IndexOf(targets[o]))}");
            return spec.ToArray();
        }
    }

    // ------------------------------------------------------------------ sequential: simulate every circuit

    static string Sequential(Level level, int seconds)
    {
        int nIn = level.Inputs.Length;
        if (level.Tests.Count > 64) return "skipped (more than 64 rows)";
        var clock = Stopwatch.StartNew();
        // what each output must show, one bit per row
        var want = new ulong[level.Outputs.Length];
        var care = new ulong[level.Outputs.Length];
        for (int r = 0; r < level.Tests.Count; r++)
            for (int o = 0; o < want.Length; o++)
            {
                if (level.Tests[r].Out[o] && level.Tests[r].Checks(o)) want[o] |= 1UL << r;
                if (level.Tests[r].Checks(o)) care[o] |= 1UL << r;
            }
        for (int k = 0; k <= 16; k++)
        {
            int sources = nIn + k;
            double space = Math.Pow(1 + sources * (sources + 1) / 2.0, k);
            if (space > 2e10) return $"none with {k - 1} or fewer gates; {k} not searched ({space:G2} circuits)";
            var s = new SeqSearch(level, k, want, care, clock, seconds);
            var found = s.Run();
            if (found is not null) return $"{Verdict(level, k)}  {Format(found)}  {InGame(level, found)}";
            if (s.TimedOut) return $"none with {k - 1} or fewer gates; gave up at {k} (time limit)";
        }
        return "none with 16 or fewer gates";
    }

    sealed class SeqSearch(Level level, int k, ulong[] want, ulong[] care, Stopwatch clock, int seconds)
    {
        readonly int _nIn = level.Inputs.Length;
        readonly int[] _a = new int[k], _b = new int[k];
        readonly bool[] _g = new bool[k], _next = new bool[k];
        readonly ulong[] _seen = new ulong[level.Inputs.Length + k], _seenRev = new ulong[level.Inputs.Length + k];
        readonly bool[] _zero = new bool[level.Inputs.Length];
        readonly int[] _outs = new int[want.Length];
        long _count;
        public bool TimedOut;

        public string[]? Run() => Pick(0) ? Describe() : null;

        /// <summary>Each gate reads nothing (a constant 1), or two sources A ≤ B: NAND doesn't care which pin is which.</summary>
        bool Pick(int g)
        {
            if (g == k) return Test();
            int sources = _nIn + k;
            _a[g] = _b[g] = -1;
            if (Pick(g + 1)) return true;
            for (int a = 0; a < sources; a++)
                for (int b = a; b < sources; b++)
                {
                    _a[g] = a;
                    _b[g] = b;
                    if (Pick(g + 1)) return true;
                    if (TimedOut) return false;
                }
            return false;
        }

        /// <summary>
        /// Runs the test as <see cref="Verifier"/> does: power on (gates settling one at a time, in order or in
        /// reverse), then each row held until the circuit settles. Records each source's value row by row.
        /// </summary>
        bool Play(bool reverse, ulong[] seen)
        {
            PowerOn(reverse);
            Array.Clear(seen);
            for (int r = 0; r < level.Tests.Count; r++)
            {
                var row = level.Tests[r];
                if (!level.Sequential) PowerOn(reverse);
                bool stable = false;
                for (int step = 0; step < 64 && !stable; step++)
                {
                    stable = true;
                    for (int i = 0; i < k; i++) _next[i] = !(Src(_a[i], row.In) && Src(_b[i], row.In));
                    for (int j = 0; j < k; j++) if (_g[j] != _next[j]) { stable = false; _g[j] = _next[j]; }
                }
                if (!stable) return false;
                for (int src = 0; src < seen.Length; src++)
                    if (Src(src, row.In)) seen[src] |= 1UL << r;
            }
            return true;
        }

        void PowerOn(bool reverse)
        {
            Array.Fill(_g, true);
            for (int sweep = 0; sweep < 64; sweep++)
            {
                bool changed = false;
                for (int i = 0; i < k; i++)
                {
                    int j = reverse ? k - 1 - i : i;
                    bool v = !(Src(_a[j], _zero) && Src(_b[j], _zero));
                    if (_g[j] != v) { _g[j] = v; changed = true; }
                }
                if (!changed) break;
            }
        }

        bool Test()
        {
            if ((++_count & 0xFFFF) == 0 && clock.Elapsed.TotalSeconds > seconds) { TimedOut = true; return false; }
            if (!Play(false, _seen)) return false;
            for (int o = 0; o < want.Length; o++)
            {
                _outs[o] = want[o] == 0 ? -1 : Array.FindIndex(_seen, v => (v & care[o]) == want[o]);
                if (want[o] != 0 && _outs[o] < 0) return false;
            }
            if (!Play(true, _seenRev)) return false;
            for (int o = 0; o < want.Length; o++)
            {
                if (_outs[o] < 0) continue;
                // the same source must pass however the gates powered on; try the others that passed going forward
                if ((_seenRev[_outs[o]] & care[o]) == want[o]) continue;
                _outs[o] = Enumerable.Range(0, _seen.Length).FirstOrDefault(f => (_seen[f] & care[o]) == want[o] && (_seenRev[f] & care[o]) == want[o], -1);
                if (_outs[o] < 0) return false;
            }
            return true;
        }

        bool Src(int f, bool[] inp) => f >= 0 && (f < _nIn ? inp[f] : _g[f - _nIn]);

        string N(int f) => f < _nIn ? "i" + f : "g" + (f - _nIn);

        string[] Describe()
        {
            var spec = new List<string>();
            for (int i = 0; i < k; i++)
            {
                string line = "g" + i;
                if (_a[i] >= 0) line += " A=" + N(_a[i]);
                if (_b[i] >= 0) line += " B=" + N(_b[i]);
                spec.Add(line);
            }
            for (int o = 0; o < _outs.Length; o++)
                if (_outs[o] >= 0) spec.Add($"o{o}={N(_outs[o])}");
            return spec.ToArray();
        }
    }
}
