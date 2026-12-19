using System.Diagnostics;

namespace NandCubed;

/// <summary>
/// Dev aid (--pars [level|all] [seconds]): looks for the fewest parts each combinational puzzle needs. A signal is
/// held as three bit planes (red, green, blue) over every row of the truth table, up to 64 rows. Circuits are searched
/// exhaustively, loop-free, one part count at a time, so the first found is the smallest; a MIX's inputs are chosen
/// only among signals that differ in the colour that input takes. Memory puzzles aren't searched. Each search stops at
/// the time limit, and a found circuit is printed in the reference solutions' syntax and run through the game's
/// simulator.
/// </summary>
static class ParCheck
{
    public static int Run(string? only, int seconds)
    {
        foreach (var level in Levels.All())
        {
            if (only is not null && only != "all" && level.Id != only) continue;
            var sw = Stopwatch.StartNew();
            string verdict = level.Sequential ? "skipped (memory)" : Search(level, seconds);
            Console.WriteLine($"{level.Id,-8} par {level.Par,3}: {verdict}  ({sw.Elapsed.TotalSeconds:F1}s)");
        }
        return 0;
    }

    /// <summary>Three bit planes: bit m of each is that colour on row m.</summary>
    readonly record struct Sig(ulong R, ulong G, ulong B);

    static string Search(Level level, int seconds)
    {
        int rows = level.Tests.Count;
        if (rows > 64) return "skipped (more than 64 rows)";
        ulong full = rows == 64 ? ulong.MaxValue : (1UL << rows) - 1;
        Sig Of(Func<TestRow, int> v)
        {
            ulong r = 0, g = 0, b = 0;
            for (int m = 0; m < rows; m++)
            {
                int c = v(level.Tests[m]);
                if ((c & 4) != 0) r |= 1UL << m;
                if ((c & 2) != 0) g |= 1UL << m;
                if ((c & 1) != 0) b |= 1UL << m;
            }
            return new(r, g, b);
        }
        var inputs = Enumerable.Range(0, level.Inputs.Length).Select(i => Of(t => t.In[i])).ToList();
        var targets = Enumerable.Range(0, level.Outputs.Length).Select(o => Of(t => t.Out[o])).ToArray();
        var solver = new Solver(inputs, targets, full, Stopwatch.StartNew(), seconds);
        for (int k = 0; k <= 12; k++)
        {
            var found = solver.Solve(k);
            if (found is not null)
            {
                var check = InGame(level, found);
                return $"NEEDS {k}{(k < level.Par ? " (beats par)" : k > level.Par ? " (above par)" : "")}  {string.Join(", ", found.Select(s => "\"" + s + "\""))}  {check}";
            }
            if (solver.TimedOut) return $"none with {k - 1} or fewer parts; gave up at {k} (time limit)";
        }
        return "none with 12 or fewer parts";
    }

    static string InGame(Level level, string[] spec)
    {
        var net = SelfTest.Build(level, spec);
        Verifier.Run(net, level, out int failures);
        return failures == 0 ? "[game simulator: all tests pass]" : $"[GAME SIMULATOR: {failures} TESTS FAIL]";
    }

    sealed class Solver(List<Sig> inputs, Sig[] targets, ulong full, Stopwatch clock, int seconds)
    {
        public bool TimedOut;
        readonly HashSet<(ulong, int)> _visited = new();
        // every signal so far (inputs, then each part's outputs) and its name; each part's kind and sources (-1 = nothing)
        readonly List<Sig> _sig = new();
        readonly List<string> _name = new();
        readonly List<(int Kind, int[] Src)> _parts = new();

        public string[]? Solve(int k)
        {
            _visited.Clear();
            _sig.Clear();
            _name.Clear();
            _parts.Clear();
            for (int i = 0; i < inputs.Count; i++) { _sig.Add(inputs[i]); _name.Add($"i{i}"); }
            return Go(k) ? Spec() : null;
        }

        bool Done() => targets.All(t => _sig.Contains(t) || t == default);

        ulong Hash()
        {
            ulong h = 1469598103934665603UL;
            foreach (var s in _sig.OrderBy(s => s.R).ThenBy(s => s.G).ThenBy(s => s.B))
                foreach (var x in new[] { s.R, s.G, s.B }) { h ^= x; h *= 1099511628211UL; }
            return h;
        }

        bool Go(int left)
        {
            if (Done()) return true;
            if (left == 0) return false;
            if (clock.Elapsed.TotalSeconds > seconds) { TimedOut = true; return false; }
            if (!_visited.Add((Hash(), left))) return false;
            int n = _sig.Count;

            // NAND and SPLIT read one signal (or nothing: a NAND on nothing is white)
            for (int a = -1; a < n; a++)
            {
                var x = a < 0 ? default : _sig[a];
                ulong all = x.R & x.G & x.B;
                var nand = new Sig(~all & full, ~all & full, ~all & full);
                if (Try(0, [a], [nand], left)) return true;
                if (a >= 0 && Try(2, [a], [new(x.R, x.R, x.R), new(x.G, x.G, x.G), new(x.B, x.B, x.B)], left)) return true;
            }
            // MIX: for each input, one signal per different plane of its colour
            var rs = Choices(s => s.R);
            var gs = Choices(s => s.G);
            var bs = Choices(s => s.B);
            foreach (int r in rs)
                foreach (int g in gs)
                    foreach (int b in bs)
                    {
                        var m = new Sig(r < 0 ? 0 : _sig[r].R, g < 0 ? 0 : _sig[g].G, b < 0 ? 0 : _sig[b].B);
                        if (Try(1, [r, g, b], [m], left)) return true;
                    }
            return false;
        }

        List<int> Choices(Func<Sig, ulong> plane)
        {
            var seen = new HashSet<ulong> { 0 };
            var list = new List<int> { -1 };
            for (int i = 0; i < _sig.Count; i++)
                if (seen.Add(plane(_sig[i]))) list.Add(i);
            return list;
        }

        bool Try(int kind, int[] src, Sig[] outs, int left)
        {
            // a part is only worth adding if it makes a signal that isn't there yet
            if (outs.All(_sig.Contains)) return false;
            int at = _sig.Count, p = _parts.Count;
            foreach (var o in outs) { _sig.Add(o); _name.Add(""); }
            _parts.Add((kind, src));
            if (kind == 2) { _name[at] = $"p{p}.r"; _name[at + 1] = $"p{p}.g"; _name[at + 2] = $"p{p}.b"; }
            else _name[at] = $"p{p}";
            if (Go(left - 1)) return true;
            _parts.RemoveAt(p);
            _sig.RemoveRange(at, outs.Length);
            _name.RemoveRange(at, outs.Length);
            return false;
        }

        string[] Spec()
        {
            var lines = new List<string>();
            for (int p = 0; p < _parts.Count; p++)
            {
                var (kind, src) = _parts[p];
                string S(int i) => i < 0 ? "-" : _name[i];
                lines.Add(kind switch
                {
                    0 => src[0] < 0 ? $"p{p} nand" : $"p{p} nand {S(src[0])}",
                    1 => $"p{p} mix {S(src[0])} {S(src[1])} {S(src[2])}",
                    _ => $"p{p} split {S(src[0])}",
                });
            }
            for (int o = 0; o < targets.Length; o++)
            {
                int i = _sig.IndexOf(targets[o]);
                if (i >= 0) lines.Add($"o{o}={_name[i]}");
            }
            return [.. lines];
        }
    }
}
