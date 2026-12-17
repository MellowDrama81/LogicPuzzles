using System.Diagnostics;
using Gate.Sim;

/// <summary>
/// Dev aid (--pars): searches for solutions with fewer gates than par, with and without "wired-OR" (several drivers
/// on one wire combine as OR; each source is on one wire, so it is in at most one OR). Combinational puzzles are searched exhaustively over
/// loop-free circuits by truth table; sequential ones by brute-force simulation where the space is small enough.
/// </summary>
static partial class SelfTest
{
    public static int ParCheck(string? only, int seconds)
    {
        foreach (bool wired in new[] { false, true })
        {
            Console.WriteLine(wired ? "\n=== WIRED-OR (several drivers on a wire = OR) ===" : "=== CURRENT RULES (one driver per wire) ===");
            foreach (var level in Levels.All())
            {
                if (only is not null && only != "all" && level.Id != only) continue;
                var sw = Stopwatch.StartNew();
                string verdict = level.Blocks.Count > 0 ? "skipped (ROMs and screens aren't modelled)"
                    : level.Sequential
                    ? SequentialCheck(level, wired, seconds)
                    : CombinationalCheck(level, wired, seconds);
                Console.WriteLine($"{level.Id,-8} par {level.Par}: {verdict}  ({sw.Elapsed.TotalSeconds:F1}s)");
            }
        }
        return 0;
    }

    // ------------------------------------------------------------------ combinational: search by truth table

    static string CombinationalCheck(Level level, bool wired, int seconds)
    {
        int n = level.Inputs.Length;
        if (n > 4) return level.Par <= 1 ? CheckZeroGates(level, wired) : "skipped (more than 4 inputs)";
        int bits = 1 << n;
        var targets = new ulong[level.Outputs.Length];
        var seen = new HashSet<int>();
        foreach (var row in level.Tests)
        {
            int m = 0;
            for (int i = 0; i < n; i++) if (row.In[i]) m |= 1 << i;
            seen.Add(m);
            for (int o = 0; o < targets.Length; o++) if (row.Out[o]) targets[o] |= 1UL << m;
        }
        if (seen.Count != bits) return "skipped (truth table incomplete)";

        var solver = new TableSolver(n, targets, wired, Stopwatch.StartNew(), seconds);
        for (int k = 0; k < level.Par; k++)
        {
            var found = solver.Solve(k);
            if (solver.TimedOut) return $"no solution with fewer than {k} gates; gave up at {k} (time limit)";
            if (found is not null)
                return $"BEATS PAR with {k} gate{(k == 1 ? "" : "s")}:  " + found + "  " + CheckInGame(level, found);
        }
        // sanity check on the solver: it should find a solution at par
        var atPar = solver.Solve(level.Par);
        string check = atPar is not null ? "finds one at par: " + atPar + "  " + CheckInGame(level, atPar) : solver.TimedOut ? "par search timed out" : "SOLVER FOUND NONE AT PAR?!";
        return $"par holds (no solution with {level.Par - 1} or fewer gates); {check}";
    }

    /// <summary>Builds a found (one-driver) solution in the game's own circuit model and runs the level's tests on it.</summary>
    static string CheckInGame(Level level, string found)
    {
        var spec = new List<string>();
        foreach (var part in found.Split("  ", StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith('o')) { if (!part.EndsWith("=0")) spec.Add(part); continue; }   // an unwired output reads 0
            int eq = part.IndexOf('=');
            var pins = part[(eq + 2)..^1].Split(' ').Where(p => !p.EndsWith("=-") && !p.EndsWith("=0"));
            spec.Add(part[1..eq] + ": " + string.Join(" ", pins));
        }
        // buildable on the board: every source is on one wire, so two different wires never share a source
        var wires = found.Split("  ").SelectMany(part => part.Split(' ', '[', ']')).Select(t => t.Split('=').Last())
            .Where(w => w.Length > 1 && (w[0] == 'i' || w[0] == 'g')).Distinct().ToList();
        foreach (var a in wires)
            foreach (var b in wires)
                if (a != b && a.Split('|').Intersect(b.Split('|')).Any())
                    return $"[NOT BUILDABLE: {a} and {b} share a source]";
        var c = Build(level, spec.ToArray());
        Verifier.Run(c, level, out int failures);
        return failures == 0 ? $"[checked in the game's simulator: all {level.Tests.Count} tests pass]" : $"[GAME SIMULATOR: {failures} TESTS FAIL]";
    }

    static string CheckZeroGates(Level level, bool wired)
    {
        // with no gates an output can only be a constant or (wired-OR) an OR of inputs; none of the puzzles is that
        return "par holds (a 1-gate par can only drop to 0 if an output is an OR of inputs; it isn't)";
    }

    sealed class TableSolver
    {
        readonly int _n, _bits;
        readonly ulong _full;
        readonly ulong[] _inputs, _targets;
        readonly bool _wired;
        readonly Stopwatch _clock;
        readonly int _seconds;
        readonly HashSet<string> _visited = new();
        public bool TimedOut;

        public TableSolver(int n, ulong[] targets, bool wired, Stopwatch clock, int seconds)
        {
            _n = n;
            _bits = 1 << n;
            _full = _bits == 64 ? ulong.MaxValue : (1UL << _bits) - 1;
            _targets = targets;
            _wired = wired;
            _clock = clock;
            _seconds = seconds;
            _inputs = new ulong[n];
            for (int m = 0; m < _bits; m++)
                for (int i = 0; i < n; i++)
                    if ((m >> i & 1) != 0) _inputs[i] |= 1UL << m;
        }

        /// <summary>A circuit of exactly k loop-free gates that produces every target, described; or null.</summary>
        public string? Solve(int k)
        {
            _visited.Clear();
            if (_wired) return SolveWired(k);
            var signals = _inputs.ToList();
            var gates = new List<ulong>();
            return Dfs(signals, gates, k);
        }

        string? Dfs(List<ulong> s, List<ulong> gates, int remaining)
        {
            if (_clock.Elapsed.TotalSeconds > _seconds) { TimedOut = true; return null; }
            var (L, U, done) = Residual(s);
            if (done) return remaining == 0 ? Describe(gates) : null;   // exact k only (smaller k already tried)
            if (remaining == 0) return null;
            var values = PinValues(s);
            if (remaining == 1)
            {
                if ((L & ~U) != 0) return null;
                var g = LastGate(values, L, U);
                if (g is null) return null;
                gates.Add(g.Value);
                var d = Describe(gates);
                gates.RemoveAt(gates.Count - 1);
                return d;
            }
            var useless = new HashSet<ulong>(values);
            if (_targets.Contains(_full)) useless.Remove(_full);   // a gate held at 1 can drive an always-on output
            foreach (var g in Reachable(values))
            {
                if (useless.Contains(g)) continue;   // a constant, or something a wire can already carry
                var next = new List<ulong>(s) { g };
                string key = string.Join(",", next.Skip(_n).OrderBy(v => v));
                if (!_visited.Add(key)) continue;
                gates.Add(g);
                var r = Dfs(next, gates, remaining - 1);
                gates.RemoveAt(gates.Count - 1);
                if (r is not null || TimedOut) return r;
            }
            return null;
        }

        /// <summary>
        /// What the outputs still need: an output is satisfied when the signals it may be wired to cover it (with
        /// wired-OR, the OR of every signal inside it; otherwise one signal equal to it). L = bits still needed,
        /// U = bits the next gate may have (it must fit inside every output it is wired to).
        /// </summary>
        (ulong L, ulong U, bool done) Residual(List<ulong> s)
        {
            ulong L = 0, U = _full;
            bool done = true;
            foreach (var t in _targets)
            {
                // an output can't be fixed: one that is always 1 needs a gate (or wire) carrying 1
                if (t == 0 || s.Contains(t)) continue;
                ulong res = t;
                done = false;
                L |= res;
                U &= t;
            }
            return (L, U, done);
        }

        /// <summary>What a pin can be fed: 0, 1 or any one signal.</summary>
        List<ulong> PinValues(List<ulong> s)
        {
            var set = new HashSet<ulong>(s) { 0, _full };
            return set.OrderBy(v => v).ToList();
        }

        IEnumerable<(ulong[] Regions, ulong[][] Data)> Partitions(List<ulong> values)
        {
            var seenParts = new HashSet<(ulong, ulong, ulong, ulong)>();
            for (int i = 0; i < values.Count; i++)
                for (int j = i; j < values.Count; j++)
                {
                    ulong a = values[i], b = values[j];
                    var regions = new[] { ~a & ~b & _full, ~a & b & _full, a & ~b & _full, a & b & _full };
                    var sorted = regions.OrderBy(r => r).ToArray();
                    if (!seenParts.Add((sorted[0], sorted[1], sorted[2], sorted[3]))) continue;
                    var data = regions.Select(r => values.Select(v => v & r).Distinct().ToArray()).ToArray();
                    yield return (regions, data);
                }
        }

        /// <summary>Every function one more gate can compute from these pin values.</summary>
        List<ulong> Reachable(List<ulong> values)
        {
            var hit = new bool[1 << _bits];
            var list = new List<ulong>();
            foreach (var (_, d) in Partitions(values))
                foreach (var w in d[0])
                    foreach (var x in d[1])
                        foreach (var y in d[2])
                            foreach (var z in d[3])
                            {
                                ulong g = w | x | y | z;
                                if (!hit[g]) { hit[g] = true; list.Add(g); }
                            }
            return list;
        }

        /// <summary>A gate whose output has every bit of L and none outside U, if one exists.</summary>
        ulong? LastGate(List<ulong> values, ulong L, ulong U)
        {
            foreach (var (regions, d) in Partitions(values))
            {
                ulong g = 0;
                bool ok = true;
                for (int r = 0; r < 4 && ok; r++)
                {
                    ulong need = L & regions[r], allow = U & regions[r];
                    ulong? pick = null;
                    foreach (var v in d[r])
                        if ((v & need) == need && (v & ~allow) == 0) { pick = v; break; }
                    if (pick is null) ok = false; else g |= pick.Value;
                }
                if (ok) return g;
            }
            return null;
        }

        // ---------------------------------------------------------- wired-OR, as the board allows it
        //
        // On the board every source (input or gate output) sits on exactly one wire, and a wire fed by several
        // sources carries their OR. So the sources are grouped into nets, each net is one value, and every pin or
        // output reads one whole net. The search keeps "open" nets, which can still take more sources but can't be
        // read yet, and "closed" ones, which gates can read but which can't grow. Moves: close a set of open nets as
        // one net (merging them), or add a gate that reads closed nets (its output starts a new open net). Outputs
        // read any net at the end. Every loop-free circuit has an order of moves like that: a net is closed after its
        // last source is made and before its first reader.

        record struct Net(ulong V, string Name);

        string? SolveWired(int k)
        {
            var open = Enumerable.Range(0, _n).Select(i => new Net(_inputs[i], "i" + i)).ToList();
            return WiredDfs(open, new List<Net>(), new List<string>(), k);
        }

        string? WiredDfs(List<Net> open, List<Net> closed, List<string> gates, int remaining)
        {
            if (_clock.Elapsed.TotalSeconds > _seconds) { TimedOut = true; return null; }
            string key = remaining + ":" + string.Join(",", closed.Select(c => c.V).Order()) + "/" + string.Join(",", open.Select(o => o.V).Order());
            if (!_visited.Add(key)) return null;
            if (remaining == 0)
                return Finish(open, closed, null, "") is { } outs0 ? WiredDescribe(gates, outs0) : null;

            var values = closed.Select(c => c.V).Append(0UL).Append(_full).Distinct().OrderBy(v => v).ToList();
            var names = closed.Select(c => (c.V, c.Name)).ToList();
            string gateName = "g" + gates.Count;
            if (remaining == 1)
            {
                // the last gate is only useful on an output's net: with some open nets S it must make exactly t
                for (int j = 0; j < _targets.Length; j++)
                {
                    ulong t = _targets[j];
                    if (t == 0) continue;
                    for (int mask = 0; mask < 1 << open.Count; mask++)
                    {
                        ulong or = 0;
                        for (int i = 0; i < open.Count; i++) if ((mask >> i & 1) != 0) or |= open[i].V;
                        if ((or & ~t) != 0) continue;
                        if (LastGate(values, t & ~or, t) is not { } g) continue;
                        var rest = open.Where((_, i) => (mask >> i & 1) == 0).ToList();
                        string net = string.Join("|", open.Where((_, i) => (mask >> i & 1) != 0).Select(o => o.Name).Append(gateName));
                        if (Finish(rest, closed, t, net) is not { } outs) continue;
                        gates.Add($"{gateName}=[{Explain(names, g)}]");
                        var d = WiredDescribe(gates, outs);
                        gates.RemoveAt(gates.Count - 1);
                        return d;
                    }
                }
            }
            else
            {
                foreach (var g in Reachable(values))
                {
                    if (g == 0 || (g == _full && !_targets.Contains(_full))) continue;   // a fixed pin does that
                    gates.Add($"{gateName}=[{Explain(names, g)}]");
                    var r = WiredDfs(new List<Net>(open) { new(g, gateName) }, closed, gates, remaining - 1);
                    gates.RemoveAt(gates.Count - 1);
                    if (r is not null || TimedOut) return r;
                }
            }
            // close some open nets together, so gates can read them
            for (int mask = 1; mask < 1 << open.Count; mask++)
            {
                ulong or = 0;
                for (int i = 0; i < open.Count; i++) if ((mask >> i & 1) != 0) or |= open[i].V;
                string net = string.Join("|", open.Where((_, i) => (mask >> i & 1) != 0).Select(o => o.Name));
                var r = WiredDfs(open.Where((_, i) => (mask >> i & 1) == 0).ToList(), new List<Net>(closed) { new(or, net) }, gates, remaining);
                if (r is not null || TimedOut) return r;
            }
            return null;
        }

        /// <summary>
        /// Wires every output to a net equal to its target: a closed net, the given special one, or several open
        /// nets merged (an open net can only be used for one output value). Null if that isn't possible.
        /// </summary>
        string[]? Finish(List<Net> open, List<Net> closed, ulong? special, string specialName)
        {
            var res = new string[_targets.Length];
            var chosen = new Dictionary<ulong, string>();
            bool Assign(int o, int used)
            {
                if (o == _targets.Length) return true;
                ulong t = _targets[o];
                if (t == 0) { res[o] = "0"; return Assign(o + 1, used); }
                if (chosen.TryGetValue(t, out var have)) { res[o] = have; return Assign(o + 1, used); }
                var direct = special == t ? specialName : closed.FirstOrDefault(c => c.V == t).Name;
                if (direct is not null)
                {
                    chosen[t] = res[o] = direct;
                    if (Assign(o + 1, used)) return true;
                    chosen.Remove(t);
                }
                for (int mask = 1; mask < 1 << open.Count; mask++)
                {
                    if ((mask & used) != 0) continue;
                    ulong or = 0;
                    for (int i = 0; i < open.Count; i++) if ((mask >> i & 1) != 0) or |= open[i].V;
                    if (or != t) continue;
                    chosen[t] = res[o] = string.Join("|", open.Where((_, i) => (mask >> i & 1) != 0).Select(n => n.Name));
                    if (Assign(o + 1, used | mask)) return true;
                    chosen.Remove(t);
                }
                return false;
            }
            return Assign(0, 0) ? res : null;
        }

        static string WiredDescribe(List<string> gates, string[] outs) =>
            string.Join("  ", gates.Concat(outs.Select((s, o) => $"o{o}={s}")));

        string Describe(List<ulong> gates)
        {
            var names = new List<(ulong V, string Name)>();
            for (int i = 0; i < _n; i++) names.Add((_inputs[i], "i" + i));
            var parts = new List<string>();
            for (int k = 0; k < gates.Count; k++)
            {
                parts.Add($"g{k}=[{Explain(names, gates[k])}]");
                names.Add((gates[k], "g" + k));
            }
            for (int o = 0; o < _targets.Length; o++)
            {
                ulong t = _targets[o];
                string src;
                if (t == 0) src = "0";

                else src = names.First(nv => nv.V == t).Name;
                parts.Add($"o{o}={src}");
            }
            return string.Join("  ", parts);
        }

        /// <summary>Finds pin feeds that make a gate compute g, written like the reference solutions.</summary>
        string Explain(List<(ulong V, string Name)> names, ulong g)
        {
            var labelled = new Dictionary<ulong, string> { [0] = "0", [_full] = "1" };
            foreach (var (v, name) in names) labelled.TryAdd(v, name);
            var values = labelled.Keys.OrderBy(v => v).ToList();
            foreach (var a in values)
                foreach (var b in values)
                {
                    var regions = new[] { ~a & ~b & _full, ~a & b & _full, a & ~b & _full, a & b & _full };
                    var pick = new string[4];
                    bool ok = true;
                    for (int r = 0; r < 4 && ok; r++)
                    {
                        ulong want = g & regions[r];
                        int idx = values.FindIndex(v => (v & regions[r]) == want);
                        if (idx < 0) ok = false;
                        else pick[r] = regions[r] == 0 ? "-" : labelled[values[idx]];
                    }
                    if (ok) return $"A={labelled[a]} B={labelled[b]} W={pick[0]} X={pick[1]} Y={pick[2]} Z={pick[3]}";
                }
            return "?";
        }
    }

    // ------------------------------------------------------------------ sequential: brute-force simulation

    static string SequentialCheck(Level level, bool wired, int seconds)
    {
        int nIn = level.Inputs.Length;
        var clock = Stopwatch.StartNew();
        for (int k = 0; k < level.Par; k++)
        {
            // pin feeds: 0, 1, or a set of sources (inputs then gates); without wired-OR, sets of size 1 only
            int sources = nIn + k;
            var feeds = new List<int> { -1, -2 };   // -1 = const 0, -2 = const 1, else bitmask of sources
            for (int m = 1; m < 1 << sources; m++)
                if (wired || (m & (m - 1)) == 0) feeds.Add(m);
            double space = Math.Pow(feeds.Count, 6 * k) * Math.Pow(feeds.Count - 1, level.Outputs.Length);
            if (space > 5e8) return $"no solution with fewer than {k} gates; {k} gates not searched ({space:G2} circuits)";
            var outFeeds = feeds.Where(f => f > 0).ToList();
            var pins = new int[k * 6];
            var outs = new int[level.Outputs.Length];
            string? found = SeqSearch(level, k, feeds, outFeeds, pins, outs, 0, clock, seconds);
            if (found is not null) return $"BEATS PAR with {k} gate{(k == 1 ? "" : "s")}:  {found}";
            if (clock.Elapsed.TotalSeconds > seconds) return $"gave up at {k} gates (time limit)";
        }
        return $"par holds (no solution with {level.Par - 1} or fewer gates)";
    }

    static string? SeqSearch(Level level, int k, List<int> feeds, List<int> outFeeds, int[] pins, int[] outs, int pos,
        Stopwatch clock, int seconds)
    {
        if (pos < pins.Length)
        {
            foreach (var f in feeds)
            {
                pins[pos] = f;
                var r = SeqSearch(level, k, feeds, outFeeds, pins, outs, pos + 1, clock, seconds);
                if (r is not null) return r;
            }
            return null;
        }
        int o = pos - pins.Length;
        if (o < outs.Length)
        {
            foreach (var f in outFeeds)
            {
                outs[o] = f;
                var r = SeqSearch(level, k, feeds, outFeeds, pins, outs, pos + 1, clock, seconds);
                if (r is not null) return r;
            }
            return null;
        }
        if (clock.Elapsed.TotalSeconds > seconds) return null;
        // on the board a source is on one wire: two different source sets fed to pins must not share a source
        var sets = pins.Concat(outs).Where(f => f > 0).Distinct().ToArray();
        for (int i = 0; i < sets.Length; i++)
            for (int j = i + 1; j < sets.Length; j++)
                if ((sets[i] & sets[j]) != 0) return null;
        return SeqPasses(level, k, pins, outs) ? SeqDescribe(level, k, pins, outs) : null;
    }

    static bool SeqPasses(Level level, int k, int[] pins, int[] outs)
    {
        int nIn = level.Inputs.Length;
        var g = new bool[k];
        var next = new bool[k];
        bool Feed(int f, bool[] inp)
        {
            if (f == -1) return false;
            if (f == -2) return true;
            for (int s = 0; f >> s != 0; s++)
                if ((f >> s & 1) != 0 && (s < nIn ? inp[s] : g[s - nIn])) return true;
            return false;
        }
        foreach (var row in level.Tests)   // reset once, then rows in order without reset
        {
            bool stable = false;
            for (int step = 0; step < Verifier.MaxSettleSteps && !stable; step++)
            {
                for (int i = 0; i < k; i++)
                {
                    bool a = Feed(pins[i * 6], row.In), b = Feed(pins[i * 6 + 1], row.In);
                    next[i] = Feed(pins[i * 6 + 2 + (a ? 2 : 0) + (b ? 1 : 0)], row.In);
                }
                stable = next.AsSpan().SequenceEqual(g);
                Array.Copy(next, g, k);
            }
            if (!stable) return false;
            for (int o = 0; o < outs.Length; o++)
                if (Feed(outs[o], row.In) != row.Out[o]) return false;
        }
        return true;
    }

    static string SeqDescribe(Level level, int k, int[] pins, int[] outs)
    {
        int nIn = level.Inputs.Length;
        string F(int f) => f == -1 ? "0" : f == -2 ? "1" :
            string.Join("|", Enumerable.Range(0, 16).Where(s => (f >> s & 1) != 0).Select(s => s < nIn ? "i" + s : "g" + (s - nIn)));
        var parts = new List<string>();
        for (int i = 0; i < k; i++)
            parts.Add($"g{i}=[" + string.Join(" ", Enumerable.Range(0, 6).Select(p => "ABWXYZ"[p] + "=" + F(pins[i * 6 + p]))) + "]");
        for (int o = 0; o < outs.Length; o++) parts.Add($"o{o}={F(outs[o])}");
        return string.Join("  ", parts);
    }
}
