using System.Diagnostics;

namespace Demux;

/// <summary>
/// Dev aid (--pars [level|all] [seconds]): finds the fewest gates each puzzle needs, with one driver per wire (two
/// drivers on a wire are a short circuit, which the board refuses). A gate reads two signals (or nothing, which is
/// 0) and drives four: NOR, "B and not A", "A and not B", AND. Each of those can feed any number of pins.
/// Combinational puzzles with up to 6 inputs are searched exhaustively over loop-free circuits by truth table, one
/// gate count at a time, so the first circuit found is the smallest; sequential ones by simulating every circuit,
/// while there are few enough. Each search stops at the time limit. A found circuit is printed in the reference
/// solutions' syntax and run through the game's simulator.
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
        for (int k = 0; k <= 24; k++)
        {
            var found = solver.Solve(k);
            if (found is not null)
            {
                var check = InGame(level, found);
                return $"NEEDS {k}{(k < level.Par ? " (beats par)" : k > level.Par ? " (above par)" : "")}  {Format(found)}  {check}";
            }
            if (solver.TimedOut) return $"none with {k - 1} or fewer gates; gave up at {k} (time limit)";
        }
        return "none with 24 or fewer gates";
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
        // the circuit so far: every signal (inputs, then four per gate) and each gate's two sources (-1 = nothing)
        readonly List<ulong> _sig = new();
        readonly List<(int A, int B)> _gates = new();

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
            foreach (var t in targets)
                if (t != 0 && !_sig.Contains(t)) m++;
            return m;
        }

        static (ulong, ulong, ulong, ulong) Outs(ulong a, ulong b, ulong full) => (~a & ~b & full, ~a & b & full, a & ~b & full, a & b);

        ulong Val(int s) => s < 0 ? 0 : _sig[s];

        /// <summary>
        /// Gates are added in a canonical order: a gate that doesn't read the gate just before it must come after it
        /// by its sources' truth tables. Two neighbouring gates that don't read each other can be swapped without
        /// changing any signal, so every circuit has an order like that.
        /// </summary>
        static bool After((ulong, ulong) key, (ulong, ulong) prev) => key.Item1 > prev.Item1 || (key.Item1 == prev.Item1 && key.Item2 > prev.Item2);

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
            if (remaining == 0 || missing > 4 * remaining) return false;
            // dangling gates (no output read yet, none a target) must all be read by the gates still to come
            if (Dangling() > 2 * remaining) return false;
            ulong h1 = 1469598103934665603UL, h2 = 0;
            foreach (var v in _sig.Skip(inputs.Length).Distinct().OrderBy(v => v)) { h1 = (h1 ^ v) * 1099511628211UL; h2 = h2 * 31 + v; }
            if (_visited.Count > 20_000_000) _visited.Clear();   // a memo, not needed for correctness: keep it in bounds
            if (!_visited.Add((h1, h2, remaining))) return false;

            int count = _sig.Count, prevGate = _gates.Count - 1;
            int prevFirst = inputs.Length + 4 * prevGate;
            var prevKey = prevGate >= 0 ? Key(_gates[prevGate].A, _gates[prevGate].B) : (0UL, 0UL);
            for (int a = -1; a < count; a++)
                for (int b = a + 1; b < count; b++)
                {
                    if (a >= 0 && _sig[a] == 0) continue;
                    if (_sig[b] == 0 || (a >= 0 && _sig[a] == _sig[b])) continue;
                    if (a >= 0 && IndexOf(_sig[a]) != a) continue;   // use the first copy of each signal
                    if (IndexOf(_sig[b]) != b) continue;
                    bool readsPrev = prevGate >= 0 && ((a >= prevFirst && a < prevFirst + 4) || (b >= prevFirst && b < prevFirst + 4));
                    if (prevGate >= 0 && !readsPrev && !After(Key(a, b), prevKey)) continue;
                    var (o0, o1, o2, o3) = Outs(Val(a), Val(b), full);
                    if (_sig.Contains(o0) && _sig.Contains(o1) && _sig.Contains(o2) && _sig.Contains(o3)) continue;   // nothing new
                    _gates.Add((a, b));
                    _sig.Add(o0); _sig.Add(o1); _sig.Add(o2); _sig.Add(o3);
                    if (Dfs(remaining - 1)) return true;
                    _sig.RemoveRange(count, 4);
                    _gates.RemoveAt(_gates.Count - 1);
                    if (TimedOut) return false;
                }
            // a gate reading nothing at all: a constant 1 on its 00 pin
            if (prevGate < 0 || readsNothingAllowed())
            {
                if (!_sig.Contains(full) && targets.Contains(full))
                {
                    _gates.Add((-1, -1));
                    _sig.Add(full); _sig.Add(0); _sig.Add(0); _sig.Add(0);
                    if (Dfs(remaining - 1)) return true;
                    _sig.RemoveRange(count, 4);
                    _gates.RemoveAt(_gates.Count - 1);
                }
            }
            return false;

            bool readsNothingAllowed() => true;
        }

        int IndexOf(ulong v) => _sig.IndexOf(v);

        /// <summary>The first copy of each signal is the one read, so a gate counts as read when one of its first copies is.</summary>
        bool Used(int g)
        {
            int first = inputs.Length + 4 * g;
            for (int o = 0; o < 4; o++)
            {
                ulong v = _sig[first + o];
                if (v == 0 || IndexOf(v) != first + o) continue;
                if (targets.Contains(v)) return true;
                foreach (var (a, b) in _gates)
                    if (a == first + o || b == first + o) return true;
            }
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

        string Name(int s)
        {
            if (s < inputs.Length) return "i" + s;
            int g = (s - inputs.Length) / 4, o = (s - inputs.Length) % 4;
            if (_gates[g].A < 0 && _gates[g].B >= 0 && o is 1 or 2) o = 3 - o;   // written with its one source on A
            return $"g{g}.{(o >> 1) & 1}{o & 1}";
        }

        string[] Describe()
        {
            var spec = new List<string>();
            for (int g = 0; g < _gates.Count; g++)
            {
                var (a, b) = _gates[g];
                if (a < 0) (a, b) = (b, a);
                string line = "g" + g;
                if (a >= 0) line += " A=" + Name(a);
                if (b >= 0) line += " B=" + Name(b);
                spec.Add(line);
            }
            for (int o = 0; o < targets.Length; o++)
                if (targets[o] != 0) spec.Add($"o{o}={Name(IndexOf(targets[o]))}");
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
        for (int r = 0; r < level.Tests.Count; r++)
            for (int o = 0; o < want.Length; o++)
                if (level.Tests[r].Out[o]) want[o] |= 1UL << r;
        for (int k = 0; k <= 12; k++)
        {
            int sources = nIn + 4 * k;   // pin feeds: -1 = nothing, else a source (inputs, then four per gate)
            double space = Math.Pow((sources + 1) * (sources + 2) / 2.0, k);
            if (space > 4e9) return $"none with {k - 1} or fewer gates; {k} not searched ({space:G2} circuits)";
            var s = new SeqSearch(level, k, want, clock, seconds);
            var found = s.Run();
            if (found is not null) return $"NEEDS {k}{(k < level.Par ? " (beats par)" : k > level.Par ? " (above par)" : "")}  {Format(found)}  {InGame(level, found)}";
            if (s.TimedOut) return $"none with {k - 1} or fewer gates; gave up at {k} (time limit)";
        }
        return $"none with {level.Par} or fewer gates";
    }

    sealed class SeqSearch(Level level, int k, ulong[] want, Stopwatch clock, int seconds)
    {
        readonly int _nIn = level.Inputs.Length;
        readonly int[] _pins = new int[2 * k];
        readonly bool[] _g = new bool[4 * k], _next = new bool[4 * k];
        readonly ulong[] _seen = new ulong[level.Inputs.Length + 4 * k];
        readonly int[] _outs = new int[want.Length];
        long _count;
        public bool TimedOut;

        public string[]? Run() => Pick(0) ? Describe() : null;

        bool Pick(int pos)
        {
            int sources = _nIn + 4 * k;
            if (pos == _pins.Length) return Test();
            // swapping a gate's A and B only swaps its 01 and 10 outputs, so B is either nothing or a source after A's;
            // a gate with one source has it on A, and B = A is the same as B unwired
            if (pos % 2 == 0)
            {
                for (int f = -1; f < sources; f++)
                {
                    _pins[pos] = f;
                    if (Pick(pos + 1)) return true;
                    if (TimedOut) return false;
                }
                return false;
            }
            int a = _pins[pos - 1];
            _pins[pos] = -1;
            if (Pick(pos + 1)) return true;
            if (a < 0 || TimedOut) return false;
            for (int f = a + 1; f < sources; f++)
            {
                _pins[pos] = f;
                if (Pick(pos + 1)) return true;
                if (TimedOut) return false;
            }
            return false;
        }

        bool Test()
        {
            if ((++_count & 0xFFFF) == 0 && clock.Elapsed.TotalSeconds > seconds) { TimedOut = true; return false; }
            Array.Clear(_g);
            for (int i = 0; i < k; i++) _g[4 * i] = true;   // reset: every gate's 00 is on
            Array.Clear(_seen);
            for (int r = 0; r < level.Tests.Count; r++)
            {
                var row = level.Tests[r];
                if (!level.Sequential) { Array.Clear(_g); for (int i = 0; i < k; i++) _g[4 * i] = true; }
                bool stable = false;
                for (int step = 0; step < 64 && !stable; step++)
                {
                    stable = true;
                    for (int i = 0; i < k; i++)
                    {
                        bool a = Src(_pins[2 * i], row.In), b = Src(_pins[2 * i + 1], row.In);
                        int sel = (a ? 2 : 0) | (b ? 1 : 0);
                        for (int q = 0; q < 4; q++) _next[4 * i + q] = q == sel;
                    }
                    for (int j = 0; j < _g.Length; j++) if (_g[j] != _next[j]) { stable = false; _g[j] = _next[j]; }
                }
                if (!stable) return false;
                for (int src = 0; src < _seen.Length; src++)
                    if (Src(src, row.In)) _seen[src] |= 1UL << r;
            }
            for (int o = 0; o < want.Length; o++)
            {
                _outs[o] = want[o] == 0 ? -1 : Array.IndexOf(_seen, want[o]);
                if (want[o] != 0 && _outs[o] < 0) return false;
            }
            return true;
        }

        bool Src(int f, bool[] inp) => f >= 0 && (f < _nIn ? inp[f] : _g[f - _nIn]);

        string N(int f) => f < _nIn ? "i" + f : $"g{(f - _nIn) / 4}.{((f - _nIn) % 4 >> 1) & 1}{(f - _nIn) % 2}";

        string[] Describe()
        {
            var spec = new List<string>();
            for (int i = 0; i < k; i++)
            {
                int a = _pins[2 * i], b = _pins[2 * i + 1];
                string line = "g" + i;
                if (a >= 0) line += " A=" + N(a);
                if (b >= 0) line += " B=" + N(b);
                spec.Add(line);
            }
            for (int o = 0; o < _outs.Length; o++)
                if (_outs[o] >= 0) spec.Add($"o{o}={N(_outs[o])}");
            return spec.ToArray();
        }
    }
}
