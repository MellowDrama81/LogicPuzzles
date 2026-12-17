using Gate.Rendering;
using Gates;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

if (args.Contains("--selftest"))
    return SelfTest.Run();

bool validation = args.Contains("--validate");

var options = WindowOptions.DefaultVulkan;
options.Size = new Vector2D<int>(1600, 920);
options.Title = "GATES - logic on a hex board";

using var window = Window.Create(options);
VulkanRenderer? renderer = null;
Game? game = null;

window.Load += () =>
{
    renderer = new VulkanRenderer(window, validation);
    Console.WriteLine($"Vulkan device: {renderer.DeviceName}{(renderer.Msaa ? " (4x MSAA)" : "")}");
    game = new Game(window, window.CreateInput(), renderer);
};
window.Update += dt => game?.Update(dt);
window.Render += _ => game?.Render();
window.Closing += () =>
{
    game?.SaveAll();
    renderer?.WaitIdle();
};

window.Run();
renderer?.Dispose();
return 0;

/// <summary>Checks a reference solution for every level, and that the board turns cells into the right nets.</summary>
static class SelfTest
{
    // "gK A=x B=y" is gate K; "oN=x" ties output N to x. x is iN (an input), gK.00 .. gK.11 (a gate output),
    // or several of those joined with + (a wired-OR net).
    static readonly Dictionary<string, string[]> Solutions = new()
    {
        ["not"] = ["g0 A=i0", "o0=g0.00"],
        ["and"] = ["g0 A=i0 B=i1", "o0=g0.11"],
        ["nor"] = ["g0 A=i0 B=i1", "o0=g0.00"],
        ["or"] = ["g0 A=i0 B=i1", "o0=g0.01+g0.10+g0.11"],
        ["xor"] = ["g0 A=i0 B=i1", "o0=g0.01+g0.10"],
        ["nand"] = ["g0 A=i0 B=i1", "o0=g0.00+g0.01+g0.10"],
        ["half"] = ["g0 A=i0 B=i1", "o0=g0.01+g0.10", "o1=g0.11"],
        ["and3"] = ["g0 A=i0 B=i1", "g1 A=g0.11 B=i2", "o0=g1.11"],
        ["mux"] = ["g0 A=i0 B=i1", "g1 A=i0 B=i2", "o0=g0.01+g1.11"],
        ["xor3"] = ["g0 A=i0 B=i1", "g1 A=g0.01+g0.10 B=i2", "o0=g1.01+g1.10"],
        ["full"] = ["g0 A=i0 B=i1", "g1 A=g0.01+g0.10 B=i2", "o0=g1.01+g1.10", "o1=g0.11+g1.11"],
        ["eq2"] = ["g0 A=i0 B=i2", "g1 A=i1 B=i3", "g2 A=g0.00+g0.11 B=g1.00+g1.11", "o0=g2.11"],
        ["decode"] = ["g0 A=i0 B=i1", "o0=g0.00", "o1=g0.10", "o2=g0.01", "o3=g0.11"],
        ["latch"] = ["g0 A=i1 B=i0", "g1 A=i1 B=g0.01+g1.01", "o0=g0.01+g1.01"],
    };

    public static int Run()
    {
        int failed = 0;
        foreach (var level in Levels.All())
        {
            if (!Solutions.TryGetValue(level.Id, out var spec))
            {
                Console.WriteLine($"{level.Id,-8} FAIL no reference solution");
                failed++;
                continue;
            }
            var net = Build(level, spec);
            var results = Verifier.Run(net, level, out int failures);
            bool ok = failures == 0 && net.Gates.Count <= level.Par;
            Console.WriteLine($"{level.Id,-8} {(ok ? "OK  " : "FAIL")} {results.Length - failures}/{results.Length} rows, {net.Gates.Count} gates (par {level.Par})" +
                              (failures > 0 ? "  " + string.Join(",", results) : ""));
            if (!ok) failed++;

            var b = level.NewBoard();
            for (int i = 0; i < level.Inputs.Length; i++)
                if (!b.InBounds(level.InputPos(i))) { Console.WriteLine($"{level.Id,-8} FAIL input {i} off the board"); failed++; }
            for (int o = 0; o < level.Outputs.Length; o++)
                if (!b.InBounds(level.OutputPos(o))) { Console.WriteLine($"{level.Id,-8} FAIL output {o} off the board"); failed++; }
            if (b.Cells.Count != level.Inputs.Length + level.Outputs.Length) { Console.WriteLine($"{level.Id,-8} FAIL terminals overlap"); failed++; }
        }
        failed += BoardTests();
        Console.WriteLine(failed == 0 ? "All self-tests passed." : $"{failed} self-test(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    static Netlist Build(Level level, string[] spec)
    {
        var parent = new Dictionary<string, string>();
        string Find(string x)
        {
            if (!parent.TryGetValue(x, out var p)) { parent[x] = x; return x; }
            return p == x ? x : parent[x] = Find(p);
        }
        string Join(string expr)
        {
            var parts = expr.Split('+');
            foreach (var p in parts.Skip(1)) parent[Find(p)] = Find(parts[0]);
            return parts[0];
        }

        var gates = new List<string[]>();        // node names on pins A, B, 00, 01, 10, 11
        var outputs = new string?[level.Outputs.Length];
        foreach (var line in spec)
        {
            if (line.StartsWith('g'))
            {
                var words = line.Split(' ');
                string g = words[0];
                var pins = new[] { $"{g}.A", $"{g}.B", $"{g}.00", $"{g}.01", $"{g}.10", $"{g}.11" };
                foreach (var w in words.Skip(1))
                {
                    var (pin, expr) = (w[..w.IndexOf('=')], w[(w.IndexOf('=') + 1)..]);
                    int p = pin == "A" ? 0 : 1;
                    parent[Find(pins[p])] = Find(Join(expr));
                }
                gates.Add(pins);
            }
            else
            {
                int eq = line.IndexOf('=');
                outputs[int.Parse(line[1..eq])] = Join(line[(eq + 1)..]);
            }
        }

        var ids = new Dictionary<string, int>();
        int Id(string node)
        {
            var root = Find(node);
            if (!ids.TryGetValue(root, out int id)) ids[root] = id = ids.Count;
            return id;
        }
        var nl = new Netlist
        {
            InputNets = Enumerable.Range(0, level.Inputs.Length).Select(i => Id($"i{i}")).ToArray(),
        };
        foreach (var pins in gates) nl.Gates.Add(pins.Select(Id).ToArray());
        nl.OutputNets = outputs.Select(o => o is null ? -1 : Id(o)).ToArray();
        nl.NetCount = ids.Count;
        return nl;
    }

    static int Check(string name, bool ok)
    {
        Console.WriteLine($"board    {(ok ? "OK  " : "FAIL")} {name}");
        return ok ? 0 : 1;
    }

    static bool[] Run(Board b, int nIn, int nOut, params bool[] inputs)
    {
        var sim = new Simulator(b.Compile(nIn, nOut).Netlist);
        sim.Settle(inputs);
        return sim.Outputs();
    }

    static int BoardTests()
    {
        int failed = 0;

        // NOT: a gate with its A pin linked to an input and its 00 pin linked to an output
        {
            var b = new Board(10, 10);
            var input = Hex.FromOffset(3, 4);
            var gate = input.Neighbor(0);                   // input is on the gate's NW side, where A is unrotated
            b.Cells[input] = new Cell(CellKind.In, Index: 0);
            b.Cells[gate] = new Cell(CellKind.Gate, 0);
            b.Cells[gate.Neighbor(4)] = new Cell(CellKind.Out, Index: 0);   // the 00 output is on the N side
            failed += Check("unlinked neighbours stay apart", Run(b, 1, 1, false)[0] == false);
            b.SetLink(gate, 3, true);
            b.SetLink(gate, 4, true);
            failed += Check("linked gate pins face their neighbours", Run(b, 1, 1, false)[0] && !Run(b, 1, 1, true)[0]);

            // rotated one step clockwise, B faces the input (NW) and "not A and B" moves to SE
            b.Cells[gate] = b.Cells[gate] with { Rot = 1 };
            b.Remove(gate.Neighbor(4));
            b.Cells[gate.Neighbor(0)] = new Cell(CellKind.Out, Index: 0);
            b.SetLink(gate, 0, true);
            failed += Check("rotation moves the pins", Run(b, 1, 1, true)[0] && !Run(b, 1, 1, false)[0]);
        }

        // two wires through a crossing stay apart; through a plain wire they join
        {
            var b = new Board(12, 12);
            var x = Hex.FromOffset(5, 5);
            b.Cells[x] = new Cell(CellKind.Cross);
            b.Cells[x.Neighbor(3)] = new Cell(CellKind.In, Index: 0);
            b.Cells[x.Neighbor(0)] = new Cell(CellKind.Out, Index: 0);
            b.Cells[x.Neighbor(4)] = new Cell(CellKind.In, Index: 1);
            b.Cells[x.Neighbor(1)] = new Cell(CellKind.Out, Index: 1);
            foreach (int s in new[] { 0, 1, 3, 4 }) b.SetLink(x, s, true);
            var o = Run(b, 2, 2, true, false);
            var p = Run(b, 2, 2, false, true);
            failed += Check("crossing keeps signals apart", o[0] && !o[1] && !p[0] && p[1]);

            b.Cells[x] = b.Cells[x] with { Kind = CellKind.Wire };
            o = Run(b, 2, 2, true, false);
            failed += Check("a wire joins all its links", o[0] && o[1]);

            b.Remove(x.Neighbor(4));
            o = Run(b, 2, 2, true, false);
            failed += Check("removing a cell drops the links to it", o[0] && o[1] && !b.Cells[x].Linked(4));
        }

        // a clock: off for a half period, then on for one, and a gate one step behind it
        {
            var b = new Board(10, 10);
            var clk = Hex.FromOffset(3, 4);
            var gate = clk.Neighbor(0);                     // the clock on the gate's A side, so 00 is NOT clock
            b.Cells[clk] = new Cell(CellKind.Clock, Index: 1);   // half period 2
            b.Cells[gate] = new Cell(CellKind.Gate, 0);
            b.Cells[gate.Neighbor(4)] = new Cell(CellKind.Out, Index: 0);
            b.Cells[clk.Neighbor(3)] = new Cell(CellKind.Out, Index: 1);
            b.SetLink(gate, 3, true);
            b.SetLink(gate, 4, true);
            b.SetLink(clk, 3, true);
            var sim = new Simulator(b.Compile(0, 2).Netlist);
            string clock = "", not = "";
            for (int i = 0; i < 8; i++)
            {
                sim.Step([]);
                clock += sim.Output(1) ? "1" : "0";
                not += sim.Output(0) ? "1" : "0";
            }
            failed += Check("a clock toggles every half period", clock == "01100110");
            failed += Check("a gate follows a clock a step behind", not == "11001100");
            failed += Check("a clock is never settled", !sim.Settle([], 50));
            sim.Reset();
            failed += Check("reset restarts a clock", sim.Tick == 0 && !sim.ClockOn(2));
        }

        // hex maths
        {
            bool ok = true;
            for (int c = -3; c < 4; c++)
                for (int r = -3; r < 4; r++)
                {
                    var h = Hex.FromOffset(c, r);
                    ok &= h.Col == c && h.Row == r && Hex.FromPoint(h.Center) == h;
                    for (int s = 0; s < 6; s++)
                    {
                        var n = h.Neighbor(s);
                        ok &= Hex.SideToward(n.Center - h.Center) == s && n.Neighbor(Hex.Opposite(s)) == h;
                        ok &= Vector2Near((n.Center - h.Center) / 2, Hex.SideDir(s) * Hex.Apothem);
                    }
                }
            failed += Check("hex coordinates and sides agree", ok);
        }
        return failed;
    }

    static bool Vector2Near(System.Numerics.Vector2 a, System.Numerics.Vector2 b) => (a - b).Length() < 1e-4f;
}
