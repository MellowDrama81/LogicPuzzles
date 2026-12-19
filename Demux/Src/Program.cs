using Gate.Rendering;
using Demux;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

ParentConsole.Attach();

if (args.Contains("--selftest"))
    return SelfTest.Run();
if (args.Contains("--showcase"))
    return Showcase.Run(args.SkipWhile(a => a != "--showcase").Skip(1).FirstOrDefault(), args.SkipWhile(a => a != "--showcase").Skip(2).FirstOrDefault(),
        int.TryParse(args.SkipWhile(a => a != "--showcase").Skip(3).FirstOrDefault(), out int showSecs) ? showSecs : 60);
if (args.Contains("--pars"))
    return ParCheck.Run(args.SkipWhile(a => a != "--pars").Skip(1).FirstOrDefault(),
        int.TryParse(args.SkipWhile(a => a != "--pars").Skip(2).FirstOrDefault(), out int secs) ? secs : 120);

bool validation = args.Contains("--validate");

var options = WindowOptions.DefaultVulkan;
options.Size = new Vector2D<int>(1600, 920);
options.Title = "DEMUX - logic on a hex board";

using var window = Window.Create(options);
VulkanRenderer? renderer = null;
Game? game = null;

window.Load += () =>
{
    WindowIcon.Apply(window);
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
    // "gK A=x B=y" is gate K; "oN=x" ties output N to x. x is iN (an input) or gK.00 .. gK.11 (a gate output). A net
    // has one driver: there is no way to join two outputs, because on the board that would be a short circuit.
    // The combinational ones were found by --pars, which searches every smaller circuit first, so they are minimal.
    static readonly Dictionary<string, string[]> Solutions = new()
    {
        ["wire"] = ["o0=i0"],
        ["not"] = ["g0 A=i0", "o0=g0.00"],
        ["and"] = ["g0 A=i0 B=i1", "o0=g0.11"],
        ["nor"] = ["g0 A=i0 B=i1", "o0=g0.00"],
        ["or"] = ["g0 A=i0 B=i1", "g1 A=g0.00", "o0=g1.00"],
        ["xor"] = ["g0 A=i0 B=i1", "g1 A=g0.00 B=g0.11", "o0=g1.00"],
        ["nand"] = ["g0 A=i0 B=i1", "g1 A=g0.11", "o0=g1.00"],
        ["xnor"] = ["g0 A=i0 B=i1", "g1 A=g0.01 B=g0.10", "o0=g1.00"],

        ["swap"] = ["o0=i1", "o1=i0"],
        ["half"] = ["g0 A=i0 B=i1", "g1 A=g0.00 B=g0.11", "o0=g1.00", "o1=g0.11"],
        ["cmp1"] = ["g0 A=i0 B=i1", "g1 A=g0.01 B=g0.10", "o0=g0.01", "o1=g1.00", "o2=g0.10"],
        ["decode"] = ["g0 A=i0 B=i1", "o0=g0.00", "o1=g0.10", "o2=g0.01", "o3=g0.11"],
        ["nots"] = ["g0 A=i0", "g1 A=i1", "o0=g0.00", "o1=g1.00"],
        ["hsub"] = ["g0 A=i0 B=i1", "g1 A=g0.00 B=g0.11", "o0=g1.00", "o1=g0.01"],
        ["andor"] = ["g0 A=i0 B=i1", "g1 A=g0.00", "o0=g0.11", "o1=g1.00"],
        ["four"] = ["g0 A=i0 B=i1", "g1 A=g0.00", "g2 A=g0.11", "g3 A=g0.00 B=g0.11", "o0=g0.11", "o1=g1.00", "o2=g3.00", "o3=g2.00"],

        ["and3"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.11", "o0=g1.11"],
        ["nor3"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.00", "o0=g1.01"],
        ["major"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.11", "g2 A=g0.00 B=g1.00", "o0=g2.00"],
        ["mux"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.01", "g2 A=g0.00 B=g1.00", "o0=g2.00"],
        ["xor3"] = ["g0 A=i0 B=i1", "g1 A=g0.00 B=g0.11", "g2 A=i2 B=g1.00", "g3 A=g2.00 B=g2.11", "o0=g3.00"],
        ["full"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.11", "g2 A=g0.00 B=g1.00", "g3 A=g1.11 B=g2.00", "g4 A=g2.11 B=g3.01", "o0=g4.00", "o1=g2.00"],
        ["alike"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.00", "g2 A=i2 B=g0.11", "g3 A=g1.00 B=g2.10", "o0=g3.00"],
        ["onehot"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.00", "g2 A=g0.11 B=g1.01", "g3 A=g1.10 B=g2.00", "o0=g3.01"],

        ["and4"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.11", "g2 A=i3 B=g1.11", "o0=g2.11"],
        ["xor4"] = ["g0 A=i0 B=i1", "g1 A=g0.00 B=g0.11", "g2 A=i2 B=i3", "g3 A=g2.00 B=g2.11", "g4 A=g1.00 B=g3.00", "g5 A=g4.00 B=g4.11", "o0=g5.00"],
        ["eq2"] = ["g0 A=i0 B=i2", "g1 A=g0.00 B=g0.11", "g2 A=i1 B=i3", "g3 A=g1.00 B=g2.01", "g4 A=g2.10 B=g3.00", "o0=g4.01"],
        ["gt2"] = ["g0 A=i1 B=i3", "g1 A=i0 B=i2", "g2 A=g0.10 B=g1.10", "g3 A=g1.01 B=g2.00", "o0=g3.00"],
        // a half adder, then a FULL ADDER taking its carry
        ["add2"] = ["g0 A=i1 B=i3", "g1 A=g0.00 B=g0.11", .. Full("ga", "i0", "i2", "g0.11"), "o0=ga2.00", "o1=ga4.00", "o2=g1.00"],
        // a FULL ADDER on A B C, then two half adders: D onto its sum, and that carry onto its carry
        ["count4"] = [.. Full("ga", "i0", "i1", "i2"), "g0 A=ga4.00 B=i3", "g1 A=g0.00 B=g0.11", "g2 A=ga2.00 B=g0.11", "g3 A=g2.00 B=g2.11",
                      "o0=g2.11", "o1=g3.00", "o2=g1.00"],
        // three SELECTORs: S0 picks from each pair, S1 between the two
        ["mux4"] = [.. Mux("ga", "i1", "i2", "i3"), .. Mux("gb", "i1", "i4", "i5"), .. Mux("gc", "i0", "ga2.00", "gb2.00"), "o0=gc2.00"],
        ["inc3"] = ["g0 A=i2", "g1 A=i1 B=i2", "g2 A=i0 B=g1.11", "g3 A=g2.00 B=g2.11", "g4 A=g1.00 B=g1.11", "o0=g3.00", "o1=g4.00", "o2=g0.00"],

        // memory: the smallest circuits, found by --pars
        ["sticky"] = ["g0", "g1 A=i0 B=g2.10", "g2 A=g0.00 B=g1.00", "o0=g2.10"],
        ["latch"] = ["g0 A=i0 B=g1.01", "g1 A=g0.00 B=g2.00", "g2 A=i1", "o0=g1.01"],
        ["hold"] = [.. Latch("g0", "g1", "g2", "i0", "i1"), "o0=g2.00"],
        ["rw"] = ["g0 A=i0", "g1 A=i1 B=g2.10", "g2 A=g0.00 B=g1.00", "g3 A=i2 B=g1.01", "o0=g3.10"],
        // HOLD's latch can slip when D and EN change in the same step, as they do here; this one decodes EN and D first
        ["reg2"] = [.. SrLatch("ga", "i0", "i2"), .. SrLatch("gb", "i1", "i2"), "o0=ga2.01", "o1=gb2.01"],
        ["order"] = ["g0 A=i0 B=g1.00", "g1 A=g0.00 B=g2.01", "g2 A=i1 B=g3.00", "g3 A=g1.10 B=g2.00", "o0=g3.00"],
        ["dff"] = [.. Dff("g", "i0", "i1"), "o0=gf.00"],
        ["toggle"] = [.. Toggle("g", "i0"), "o0=gb.00"],
        // arithmetic
        ["neg3"] = ["g0 A=i1 B=i2", "g1 A=i0 B=g0.00", "g2 A=g1.01 B=g1.10", "g3 A=g0.00 B=g0.11", "o0=g2.00", "o1=g3.00", "o2=i2"],
        ["fsub"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.01", "g2 A=g0.10 B=g1.00", "g3 A=g1.11 B=g2.01", "g4 A=g2.10 B=g3.00", "o0=g4.01", "o1=g2.00"],
        ["cmp2"] = ["g0 A=i1 B=i3", "g1 A=i0 B=i2", "g2 A=g0.01 B=g1.01", "g3 A=g0.10 B=g1.10", "g4 A=g1.01 B=g3.00", "g5 A=g2.00 B=g4.00",
                    "o0=g5.00", "o1=g5.10", "o2=g4.00"],
        ["prime"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.01", "g2 A=i1 B=g1.10", "g3 A=i3 B=g2.11", "g4 A=g0.00 B=g3.10", "g5 A=g2.00 B=g4.00", "o0=g5.00"],
        ["max2"] = ["g0 A=i0 B=i2", "g1 A=g0.00", "g2 A=i1 B=g0.01", "g3 A=i1 B=g0.10", "g4 A=i3 B=g2.10", "g5 A=g3.01 B=g4.00", "o0=g1.00", "o1=g5.00"],
        // a half subtractor, then a FULL SUBTRACTOR taking its borrow
        ["sub2"] = ["g0 A=i1 B=i3", "g1 A=g0.00 B=g0.11", "g2 A=i0 B=i2", "g3 A=g0.01 B=g2.01", "g4 A=g2.10 B=g3.00", "g5 A=g3.11 B=g4.01",
                    "g6 A=g4.10 B=g5.00", "o0=g6.01", "o1=g1.00", "o2=g4.00"],
        ["add3"] = ["g0 A=i2 B=i5", "g1 A=g0.00 B=g0.11", .. Full("ga", "i1", "i4", "g0.11"), .. Full("gb", "i0", "i3", "ga2.00"),
                    "o0=gb2.00", "o1=gb4.00", "o2=ga4.00", "o3=g1.00"],
        // P0 = A0 B0, P1 = A1 B0 XOR A0 B1, and the last gate splits A1 B1 by A0 B0 into P2 and P3
        ["mul2"] = ["g0 A=i1 B=i3", "g1 A=i0 B=i2", "g2 A=i0 B=i3", "g3 A=i1 B=i2", "g4 A=g2.11 B=g3.11", "g5 A=g4.00 B=g4.11",
                    "g6 A=g1.11 B=g0.11", "o0=g6.11", "o1=g6.10", "o2=g5.00", "o3=g0.11"],
        // clockwork: Q flips when a toggle's clock turns on; a counter's next bit flips when the one before turns off
        ["pstream"] = ["g0 A=i0 B=i1", .. Toggle("gt", "g0.11"), "o0=gtb.00"],
        ["count2"] = [.. Toggle("gt", "i0"), .. FallToggle("gu", "gtb.00"), "o0=gub.00", "o1=gtb.00"],
        ["down2"] = [.. Toggle("gt", "i0"), .. Toggle("gu", "gtb.00"), "o0=gub.00", "o1=gtb.00"],
        ["snap"] = [.. Dff("ga", "i0", "i2"), .. Dff("gb", "i1", "i2"), "o0=gaf.00", "o1=gbf.00"],
        ["shift2"] = [.. Dff("ga", "i0", "i1"), .. Dff("gb", "gaf.00", "i1"), "o0=gaf.00", "o1=gbf.00"],
        ["pause"] = ["g0 A=i0 B=i1", .. Toggle("gt", "g0.11"), .. FallToggle("gu", "gtb.00"), "o0=gub.00", "o1=gtb.00"],
        // the second flip-flop takes "D now and D last time"
        ["twice"] = [.. Dff("ga", "i0", "i1"), "g0 A=i0 B=gaf.00", .. Dff("gb", "g0.11", "i1"), "o0=gbf.00"],
        ["count3"] = [.. Toggle("gt", "i0"), .. FallToggle("gu", "gtb.00"), .. FallToggle("gv", "gub.00"), "o0=gvb.00", "o1=gub.00", "o2=gtb.00"],
        ["decode8"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0.00", "g2 A=i0 B=g1.00", "g3 A=g0.11 B=g1.10", "g4 A=g0.10 B=g3.01",
                       "o0=g1.01", "o1=g1.11", "o2=g2.01", "o3=g4.01", "o4=g4.10", "o5=g4.11", "o6=g3.10", "o7=g3.11"],
        // R0 = A0 XOR B0; R1 = A1 XOR B1 XOR c, where c (carry or borrow) = B0 AND (A0 XOR SUB)
        ["addsub"] = ["g0 A=i2 B=i4", "g1 A=g0.00 B=g0.11", "g2 A=i2 B=i0", "g3 A=g2.00 B=i4", "g4 A=g3.01 B=g2.11",
                      "g5 A=i1 B=i3", "g6 A=g5.00 B=g5.11", "g7 A=g4.10 B=g6.00", "g8 A=g7.00 B=g7.11", "o0=g8.00", "o1=g1.00"],
        // two FOUR-WAY SELECTORs, and a SELECTOR between them
        ["mux8"] = [.. Mux("ga", "i2", "i3", "i4"), .. Mux("gb", "i2", "i5", "i6"), .. Mux("gc", "i1", "ga2.00", "gb2.00"),
                    .. Mux("gd", "i2", "i7", "i8"), .. Mux("ge", "i2", "i9", "i10"), .. Mux("gf", "i1", "gd2.00", "ge2.00"),
                    .. Mux("gg", "i0", "gc2.00", "gf2.00"), "o0=gg2.00"],
        // machines: the inputs are too many for --pars to search, so these are built from the smaller solutions
        // EQUAL's two halves (each bit pair is equal when its gate's 01 and 10 are both off), then AND
        ["eq4"] = ["g0 A=i0 B=i4", "g1 A=g0.01 B=g0.10", "g2 A=i1 B=i5", "g3 A=g2.01 B=g2.10", "g4 A=g1.00 B=g3.00",
                   "g5 A=i2 B=i6", "g6 A=g5.01 B=g5.10", "g7 A=i3 B=i7", "g8 A=g7.01 B=g7.10", "g9 A=g6.00 B=g8.00",
                   "g10 A=g4.11 B=g9.11", "o0=g10.11"],
        // a half adder, then three FULL ADDERs, each taking the carry from the one before
        ["add4"] = ["g0 A=i3 B=i7", "g1 A=g0.00 B=g0.11", .. Full("ga", "i2", "i6", "g0.11"), .. Full("gb", "i1", "i5", "ga2.00"),
                    .. Full("gc", "i0", "i4", "gb2.00"), "o0=gc2.00", "o1=gc4.00", "o2=gb4.00", "o3=ga4.00", "o4=g1.00"],
        // COUNTER, with G0 = Q1 XOR Q0
        ["gray"] = [.. Toggle("gt", "i0"), .. FallToggle("gu", "gtb.00"), "g0 A=gub.00 B=gtb.00", "g1 A=g0.00 B=g0.11", "o0=gub.00", "o1=g1.00"],
        ["count4b"] = [.. Toggle("gt", "i0"), .. FallToggle("gu", "gtb.00"), .. FallToggle("gv", "gub.00"), .. FallToggle("gw", "gvb.00"),
                       "o0=gwb.00", "o1=gvb.00", "o2=gub.00", "o3=gtb.00"],
        // Q0 flips when CLK turns on while D0 is on; Q1 is a flip-flop taking Q1 XOR D1 XOR (Q0 AND D0), the carry
        ["acc2"] = ["g0 A=i1 B=i2", .. Toggle("gt", "g0.11"), "g1 A=gtb.00 B=i1",
                    "g2 A=gdf.00 B=i0", "g3 A=g2.00 B=g2.11", "g4 A=g1.11 B=g3.00", "g5 A=g4.00 B=g4.11",
                    .. SrLatchLow("gm", "g5.00", "i2"), .. Latch("gdd", "gde", "gdf", "gm2.01", "i2"),
                    "o0=gdf.00", "o1=gtb.00"],
    };

    // Building blocks for the memory and clocked levels, each found by --pars as the smallest circuit for its level.

    /// <summary>FULL ADDER: the sum of a, b and c on p4.00, and the carry on p2.00.</summary>
    static string[] Full(string p, string a, string b, string c) =>
        [$"{p}0 A={a} B={b}", $"{p}1 A={c} B={p}0.11", $"{p}2 A={p}0.00 B={p}1.00", $"{p}3 A={p}1.11 B={p}2.00", $"{p}4 A={p}2.11 B={p}3.01"];

    /// <summary>SELECTOR: s picks d0 (off) or d1 (on), on p2.00.</summary>
    static string[] Mux(string p, string sel, string d0, string d1) =>
        [$"{p}0 A={sel} B={d0}", $"{p}1 A={d1} B={p}0.01", $"{p}2 A={p}0.00 B={p}1.00"];

    /// <summary>HOLD: a latch whose Q (on z.00) copies D while EN is on and keeps its value while EN is off.</summary>
    static string[] Latch(string x, string y, string z, string d, string en) =>
        [$"{x} A={d} B={y}.01", $"{y} A={en} B={z}.00", $"{z} A={x}.00 B={y}.00"];

    /// <summary><see cref="Latch"/> open while EN is off instead: y's outputs for EN on are used in place of those for EN off.</summary>
    static string[] LatchLow(string x, string y, string z, string d, string en) =>
        [$"{x} A={d} B={y}.11", $"{y} A={en} B={z}.00", $"{z} A={x}.00 B={y}.10"];

    /// <summary>
    /// A latch whose Q (on p2.01) copies D while EN is on: p0 decodes EN and D into "set" (p0.11) and "reset"
    /// (p0.10), which drive LATCH's circuit. It holds even when D and EN change in the same step.
    /// </summary>
    static string[] SrLatch(string p, string d, string en) =>
        [$"{p}0 A={en} B={d}", $"{p}1 A={p}0.11 B={p}2.01", $"{p}2 A={p}1.00 B={p}3.00", $"{p}3 A={p}0.10"];

    /// <summary><see cref="SrLatch"/> open while EN is off: set is p0.01, reset p0.00.</summary>
    static string[] SrLatchLow(string p, string d, string en) =>
        [$"{p}0 A={en} B={d}", $"{p}1 A={p}0.01 B={p}2.01", $"{p}2 A={p}1.00 B={p}3.00", $"{p}3 A={p}0.00"];

    /// <summary>
    /// A D flip-flop: Q (on the last name's .00) takes D when CLK turns on. A latch open while CLK is off (the
    /// master) feeds one open while it's on (the slave).
    /// </summary>
    static string[] Dff(string p, string d, string clk) =>
        [.. LatchLow(p + "a", p + "b", p + "c", d, clk), .. Latch(p + "d", p + "e", p + "f", p + "c.00", clk)];

    /// <summary>TOGGLE: Q (on b.00) flips each time CLK turns on.</summary>
    static string[] Toggle(string p, string clk) =>
        [$"{p}a A={clk} B={p}b.00", $"{p}b A={p}a.00 B={p}c.01", $"{p}c A={p}a.01 B={p}d.00", $"{p}d A={p}a.00 B={p}c.00"];

    /// <summary>
    /// Q (on b.00) flips each time CLK turns off: <see cref="Toggle"/> with a's outputs for CLK on used in place of
    /// those for CLK off.
    /// </summary>
    static string[] FallToggle(string p, string clk) =>
        [$"{p}a A={clk} B={p}b.00", $"{p}b A={p}a.10 B={p}c.01", $"{p}c A={p}a.11 B={p}d.00", $"{p}d A={p}a.10 B={p}c.00"];

    /// <summary>A level's reference solution (for <see cref="Showcase"/>).</summary>
    internal static string[] SolutionFor(string id) => Solutions[id];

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
        failed += BlueprintTests();
        failed += ChipTests();
        failed += SandboxSaveTests();
        Console.WriteLine(failed == 0 ? "All self-tests passed." : $"{failed} self-test(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    internal static Netlist Build(Level level, string[] spec)
    {
        var parent = new Dictionary<string, string>();
        string Find(string x)
        {
            if (!parent.TryGetValue(x, out var p)) { parent[x] = x; return x; }
            return p == x ? x : parent[x] = Find(p);
        }
        // one name per pin: a net has a single driver, so there's nothing to join
        static string Join(string expr) =>
            expr.Contains('+') ? throw new ArgumentException($"{expr}: two drivers on one net would be a short circuit") : expr;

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
            var joined = b.Compile(2, 2).Netlist;
            failed += Check("a wire joins all its links: two inputs on it are a short circuit, which reads 0",
                !o[0] && !o[1] && joined.Shorts() == 1 && joined.InputNets[0] == joined.InputNets[1]);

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

    // ------------------------------------------------------------------ blueprints and chips

    static void Link(Board b, Hex a, Hex c)
    {
        int s = Board.SideTo(a, c);
        if (s < 0 || !b.SetLink(a, s, true)) throw new InvalidOperationException($"can't link {a} and {c}");
    }

    /// <summary>Whether the circuit on b gives f(inputs) for every combination of its n inputs, each from reset.</summary>
    static bool Table(Board b, int nIn, int nOut, Func<bool[], bool[]> f, int firstIn = 0, int firstOut = 0)
    {
        var nl = b.Compile(firstIn + nIn, firstOut + nOut).Netlist;
        for (int v = 0; v < 1 << nIn; v++)
        {
            var ins = new bool[firstIn + nIn];
            for (int i = 0; i < nIn; i++) ins[firstIn + i] = (v >> (nIn - 1 - i) & 1) == 1;
            var sim = new Simulator(nl);
            if (!sim.Settle(ins)) return false;
            var want = f(ins[firstIn..]);
            for (int o = 0; o < nOut; o++) if (sim.Output(firstOut + o) != want[o]) return false;
        }
        return true;
    }

    /// <summary>NOT: input, gate, output, linked.</summary>
    static Board NotBoard()
    {
        var b = new Board(0, 0, infinite: true);
        var g = new Hex(0, 0);
        b.Cells[g.Neighbor(3)] = new Cell(CellKind.In, Index: 0);
        b.Cells[g] = new Cell(CellKind.Gate);
        b.Cells[g.Neighbor(4)] = new Cell(CellKind.Out, Index: 0);
        Link(b, g, g.Neighbor(3));
        Link(b, g, g.Neighbor(4));
        return b;
    }

    /// <summary>One gate with two of its outputs on terminals: O0 = B and not A (01), O1 = A and B (11).</summary>
    static Board SplitBoard()
    {
        var b = new Board(0, 0, infinite: true);
        var g = new Hex(0, 0);
        b.Cells[g] = new Cell(CellKind.Gate);
        b.Cells[g.Neighbor(3)] = new Cell(CellKind.In, Index: 0);
        b.Cells[g.Neighbor(2)] = new Cell(CellKind.In, Index: 1);
        b.Cells[g.Neighbor(5)] = new Cell(CellKind.Out, Index: 0);
        b.Cells[g.Neighbor(1)] = new Cell(CellKind.Out, Index: 1);
        foreach (int s in new[] { 3, 2, 5, 1 }) Link(b, g, g.Neighbor(s));
        return b;
    }

    /// <summary>A three-input AND from two gates, the first one's 11 output wired down to the second's B.</summary>
    static Board And3Board()
    {
        var b = new Board(0, 0, infinite: true);
        var g0 = new Hex(0, 0);
        var w1 = new Hex(0, 1);
        var w2 = new Hex(0, 2);
        var g1 = new Hex(0, 3);
        b.Cells[g0] = new Cell(CellKind.Gate);
        b.Cells[g0.Neighbor(3)] = new Cell(CellKind.In, Index: 0);
        b.Cells[g0.Neighbor(2)] = new Cell(CellKind.In, Index: 1);
        b.Cells[w1] = new Cell(CellKind.Wire);
        b.Cells[w2] = new Cell(CellKind.Wire);
        b.Cells[g1] = new Cell(CellKind.Gate, Rot: 2);           // B on its N side, A on NE, 11 on NW
        b.Cells[g1.Neighbor(5)] = new Cell(CellKind.In, Index: 2);
        b.Cells[g1.Neighbor(3)] = new Cell(CellKind.Out, Index: 0);
        Link(b, g0, g0.Neighbor(3));
        Link(b, g0, g0.Neighbor(2));
        Link(b, g0, w1);
        Link(b, w1, w2);
        Link(b, w2, g1);
        Link(b, g1, g1.Neighbor(5));
        Link(b, g1, g1.Neighbor(3));
        return b;
    }

    /// <summary>A board with just the chip (turned rot) and a terminal linked to each of its pins.</summary>
    static Board ChipBoard(ChipDef d, int rot, out bool pinsApart)
    {
        var b = new Board(0, 0, infinite: true);
        var at = new Hex(2, -1);
        b.PlaceChip(at, d, rot);
        for (int i = 0; i < d.Inputs.Count; i++)
        {
            var (j, s) = ChipLayout.InputPin(d, rot, i);
            var ph = ChipLayout.Part(at, rot, j);
            b.Cells[ph.Neighbor(s)] = new Cell(CellKind.In, Index: i);
            b.SetLink(ph, s, true);
        }
        for (int o = 0; o < d.Outputs.Count; o++)
        {
            var (j, s) = ChipLayout.OutputPin(d, rot, o);
            var ph = ChipLayout.Part(at, rot, j);
            b.Cells[ph.Neighbor(s)] = new Cell(CellKind.Out, Index: o);
            b.SetLink(ph, s, true);
        }
        // every pin faces a hex of its own, off the chip
        pinsApart = b.Cells.Count == ChipLayout.Parts(d) + d.Inputs.Count + d.Outputs.Count;
        return b;
    }

    static string Name(Cell c) => (c.Kind == CellKind.In ? "I" : "O") + c.Index;

    static readonly Func<bool[], bool[]> Not = x => [!x[0]];
    static readonly Func<bool[], bool[]> Split = x => [!x[0] && x[1], x[0] && x[1]];
    static readonly Func<bool[], bool[]> And3 = x => [x[0] && x[1] && x[2]];

    static int BlueprintTests()
    {
        int failed = 0;

        // copy a NOT and paste it beside itself: both work, and the copy's terminals get numbers of their own
        {
            var b = NotBoard();
            var bp = Blueprint.Capture(b, b.Cells.Keys)!;
            failed += Check("a blueprint copies cells and the links between them", bp.Cells.Count == 3 && bp.GateCount == 1 && Table(Pasted(bp), 1, 1, Not));
            var at = new Hex(6, -3);
            failed += Check("a paste over cells it can't replace is blocked", bp.FitAt(b, new Hex(0, 0), sandbox: true) == Blueprint.Fit.Blocked);
            bool fits = bp.FitAt(b, at, sandbox: true) == Blueprint.Fit.Fits;
            bp.PasteInto(b, at, sandbox: true);
            failed += Check("a pasted copy works, its terminals numbered after the board's",
                fits && b.Cells.Count == 6 && Table(b, 1, 1, Not) && Table(b, 1, 1, Not, firstIn: 1, firstOut: 1));

            // a wire under the paste is replaced, and the wire's other links go with it
            var c = new Board(0, 0, infinite: true);
            var w = new Hex(0, 0) + new Hex(0, -1);
            c.Cells[w] = new Cell(CellKind.Wire);
            c.Cells[w.Neighbor(4)] = new Cell(CellKind.Wire);
            Link(c, w, w.Neighbor(4));
            var bp0 = Blueprint.Capture(NotBoard(), NotBoard().Cells.Keys)!;
            var rel = bp0.Cells.Keys.First(h => bp0.Cells[h].Kind == CellKind.Out);
            var at2 = w - rel;
            bool warn = bp0.FitAt(c, at2, sandbox: true) == Blueprint.Fit.ReplacesWires;
            bp0.PasteInto(c, at2, sandbox: true);
            failed += Check("pasting over a wire replaces it and unlinks its neighbours", warn && c.Get(w)!.Kind == CellKind.Out && c.Get(w.Neighbor(4))!.Links == 0 && Table(c, 1, 1, Not));
        }

        // turned by each of the six steps, a blueprint still works
        {
            var bp = Blueprint.Capture(And3Board(), And3Board().Cells.Keys)!;
            bool ok = true;
            for (int r = 0; r < 6; r++) ok &= Table(Pasted(bp.Rotated(r)), 3, 1, And3);
            ok &= bp.Rotated(6).Cells.All(kv => bp.Cells.TryGetValue(kv.Key, out var c) && c == kv.Value);
            failed += Check("a blueprint works turned any way, and six turns bring it back", ok);
        }

        // in a level, terminals are left out and chips refused
        {
            var lvl = new Board(14, 11);
            var bp = Blueprint.Capture(NotBoard(), NotBoard().Cells.Keys)!;
            var at = Hex.FromOffset(6, 5);
            bool fits = bp.FitAt(lvl, at, sandbox: false) == Blueprint.Fit.Fits;
            bp.PasteInto(lvl, at, sandbox: false);
            bool gateOnly = lvl.Cells.Count == 1 && lvl.Cells.Values.Single() is { Kind: CellKind.Gate, Links: 0 };
            var (def, _) = Blueprint.Package(SplitBoard(), SplitBoard().Cells.Keys, Name);
            var withChip = Blueprint.Capture(ChipBoard(def!, 0, out _), ChipBoard(def!, 0, out _).Cells.Keys)!;
            failed += Check("in a level, a paste leaves out terminals and can't hold chips",
                fits && gateOnly && withChip.FitAt(lvl, at, sandbox: false) == Blueprint.Fit.Blocked);
        }

        // a level's locked terminals are never copied, and a selection without a whole chip leaves the chip out
        {
            var lv = Levels.All()[0];
            var b = lv.NewBoard();
            failed += Check("a level's terminals aren't copied", Blueprint.Capture(b, b.Cells.Keys) is null);
            var (def, _) = Blueprint.Package(And3Board(), And3Board().Cells.Keys, Name);
            var cb = ChipBoard(def!, 0, out _);
            var part1 = cb.Cells.First(kv => kv.Value is { Kind: CellKind.Chip, Index: 1 }).Key;
            var bp = Blueprint.Capture(cb, [part1, part1.Neighbor(2)]);
            failed += Check("a chip is copied only whole", bp is not null && bp.ChipCount == 0 && bp.Cells.Count == 1);
        }
        return failed;
    }

    /// <summary>A board holding a blueprint pasted at (0, 0).</summary>
    static Board Pasted(Blueprint bp)
    {
        var b = new Board(0, 0, infinite: true);
        bp.PasteInto(b, new Hex(0, 0), sandbox: true);
        return b;
    }

    static int ChipTests()
    {
        int failed = 0;
        failed += Check("the split and AND3 boards work", Table(SplitBoard(), 2, 2, Split) && Table(And3Board(), 3, 1, And3));

        var (half, err) = Blueprint.Package(SplitBoard(), SplitBoard().Cells.Keys, Name);
        failed += Check("a selection with terminals packages into a chip",
            half is not null && err is null && half.Inputs.SequenceEqual(["I0", "I1"]) && half.Outputs.SequenceEqual(["O0", "O1"]) && half.GateCount == 1);
        if (half is null) return failed + 1;
        half.Name = "SPLIT";

        var noOut = new Board(0, 0, infinite: true);
        noOut.Cells[new Hex(0, 0)] = new Cell(CellKind.Gate);
        failed += Check("a chip needs output terminals", Blueprint.Package(noOut, noOut.Cells.Keys, Name).Def is null);

        {
            bool ok = true, apart = true;
            for (int r = 0; r < 6; r++)
            {
                var b = ChipBoard(half, r, out bool a);
                apart &= a;
                ok &= Table(b, 2, 2, Split);
            }
            failed += Check("a one-hex chip works like its circuit, turned any way", ok && apart && ChipLayout.Parts(half) == 1);
        }

        var (and3, _) = Blueprint.Package(And3Board(), And3Board().Cells.Keys, Name);
        and3!.Name = "AND3";
        {
            bool ok = true, apart = true;
            for (int r = 0; r < 6; r++)
            {
                var b = ChipBoard(and3, r, out bool a);
                apart &= a;
                ok &= Table(b, 3, 1, And3);
            }
            failed += Check("a two-hex chip works, each pin facing a hex of its own", ok && apart && ChipLayout.Parts(and3) == 2);
        }

        // links only on pins: a wire can't link to a chip side with no pin, and placing drops a wire's other links
        {
            var b = new Board(0, 0, infinite: true);
            var at = new Hex(0, 0);
            b.Cells[at] = new Cell(CellKind.Wire);
            b.Cells[at.Neighbor(4)] = new Cell(CellKind.Wire);   // N: no pin on an unturned chip
            b.Cells[at.Neighbor(3)] = new Cell(CellKind.Wire);   // NW: input 0
            Link(b, at, at.Neighbor(4));
            Link(b, at, at.Neighbor(3));
            b.PlaceChip(at, and3, 0);
            failed += Check("a chip keeps a wire's links on its pins only",
                b.Connects(at, 3) && !b.Get(at)!.Linked(4) && !b.Get(at.Neighbor(4))!.Linked(1) && !b.CanLink(at, 4) && b.CanLink(at, 3));
            b.Remove(ChipLayout.Part(at, 0, 1));
            failed += Check("erasing any part of a chip erases all of it", b.Cells.Values.All(c => c.Kind == CellKind.Wire) && !b.Get(at.Neighbor(3))!.Linked(0));
            failed += Check("a chip can't go on a gate", !NotBoard().CanPlaceChip(new Hex(0, 0), half, 0));
        }

        // a chip made from a board with a chip on it: the inner one is flattened in
        ChipDef? nested;
        {
            var b = ChipBoard(half, 1, out _);
            (nested, _) = Blueprint.Package(b, b.Cells.Keys, Name);
            failed += Check("a chip of a chip works", nested is not null && nested.GateCount == 1 && Table(ChipBoard(nested, 3, out _), 2, 2, Split));
        }

        // a blueprint of a placed chip pastes a working chip
        {
            var src = ChipBoard(and3, 4, out _);
            var bp = Blueprint.Capture(src, src.Cells.Keys)!;
            var b = Pasted(bp.Rotated(2));
            failed += Check("a blueprint with a chip in it pastes a working chip", bp.ChipCount == 1 && Table(b, 3, 1, And3));
        }

        // a clock inside a chip keeps running
        {
            var b = new Board(0, 0, infinite: true);
            var clk = new Hex(0, 0);
            b.Cells[clk] = new Cell(CellKind.Clock, Index: 1);
            b.Cells[clk.Neighbor(0)] = new Cell(CellKind.Out, Index: 0);
            Link(b, clk, clk.Neighbor(0));
            var (def, e) = Blueprint.Package(b, b.Cells.Keys, Name);
            failed += Check("a chip with no gates is refused", def is null && e is not null);
            b.Cells[clk.Neighbor(4)] = new Cell(CellKind.Gate);   // a gate on the side, so there's something to package
            (def, _) = Blueprint.Package(b, b.Cells.Keys, Name);
            var sim = new Simulator(ChipBoard(def!, 0, out _).Compile(0, 1).Netlist);
            string wave = "";
            for (int i = 0; i < 8; i++) { sim.Step([]); wave += sim.Output(0) ? "1" : "0"; }
            failed += Check("a clock inside a chip keeps time", wave == "01100110");
        }

        // save and reload: boards, blueprints and the chips menu keep their chips
        {
            var save = new SaveData();
            save.AddChip(half);
            save.AddChip(and3);
            var unused = new ChipDef { Name = "GONE" };
            save.Register(unused);
            var board = ChipBoard(half, 2, out _);
            save.Store(save.For("sandbox"), board);
            var src = ChipBoard(nested!, 5, out _);
            save.AddBlueprint(new Blueprint { Name = "BP", Cells = Blueprint.Capture(src, src.Cells.Keys)!.Cells });
            save.Chips.Remove(and3.Id);   // dropped from the menu, used nowhere
            var back = SaveData.FromJson(save.ToJson());

            var b = new Board(0, 0, infinite: true);
            back.LoadInto(back.For("sandbox"), b);
            var bp = back.LoadBlueprint(back.Blueprints.Single());
            failed += Check("chips survive saving and loading",
                back.ChipMenu.Select(d => d.Name).SequenceEqual(["SPLIT"]) && b.ChipCount == 1 && Table(b, 2, 2, Split)
                && bp.ChipCount == 1 && Table(Pasted(bp), 2, 2, Split));
            failed += Check("unused chip definitions aren't kept", back.ChipDefs.Count == 2 && back.Def(unused.Id) is null && back.Def(and3.Id) is null);
            failed += Check("replacing a chip by name keeps one menu entry", !back.AddChip(new ChipDef { Name = "X" }) && back.AddChip(new ChipDef { Name = "X" }) && back.ChipMenu.Count == 2);
        }
        return failed;
    }


    static int SandboxSaveTests()
    {
        int failed = 0;
        var (half, _) = Blueprint.Package(SplitBoard(), SplitBoard().Cells.Keys, Name);
        half!.Name = "SPLIT";

        // a sandbox board with a chip, a clock, a gate, wires and terminals
        var b = ChipBoard(half, 3, out _);
        var clk = new Hex(-4, 4);
        b.Cells[clk] = new Cell(CellKind.Clock, Index: 2);
        b.Cells[clk.Neighbor(0)] = new Cell(CellKind.Wire);
        b.Cells[clk.Neighbor(0).Neighbor(0)] = new Cell(CellKind.Gate, Rot: 4);
        b.Cells[clk.Neighbor(1)] = new Cell(CellKind.Cross);
        Link(b, clk, clk.Neighbor(0));
        Link(b, clk.Neighbor(0), clk.Neighbor(0).Neighbor(0));
        Link(b, clk, clk.Neighbor(1));

        var save = new SaveData();
        var when = new DateTime(2026, 12, 17, 10, 30, 0);
        bool first = save.AddSandboxSave("ADDER", b, when);
        bool again = save.AddSandboxSave("ADDER", b, when);
        save.AddSandboxSave("EMPTY", new Board(0, 0, infinite: true), when);
        // the chip is used only by the save: nothing else may keep its definition
        var back = SaveData.FromJson(save.ToJson());
        failed += Check("saving under a name in use replaces it", !first && again && back.SandboxSaves.Select(s => s.Name).SequenceEqual(["ADDER", "EMPTY"]));

        var loaded = new Board(0, 0, infinite: true);
        loaded.Cells[new Hex(9, 9)] = new Cell(CellKind.Gate);      // whatever was there goes
        var entry = back.SandboxSaves[0];
        back.LoadSandboxSave(entry, loaded);
        bool same = loaded.Cells.Count == b.Cells.Count && b.Cells.All(kv =>
            loaded.Get(kv.Key) is { } c && c.Kind == kv.Value.Kind && c.Rot == kv.Value.Rot && c.Index == kv.Value.Index
            && c.Links == kv.Value.Links && c.Chip?.Id == kv.Value.Chip?.Id);
        failed += Check("a named save keeps every cell, clocks and chips included",
            same && entry.Saved == when && entry.ChipCount == 1 && back.ChipDefs.Count == 1 && Table(loaded, 2, 2, Split));
        var parts = loaded.Cells.Values.Where(c => c.Kind == CellKind.Chip).Select(c => c.Chip).Distinct().Count();
        failed += Check("a loaded chip's parts share one definition", parts == 1);

        back.SandboxSaves.RemoveAt(0);
        failed += Check("deleting the last save that uses a chip drops its definition", SaveData.FromJson(back.ToJson()).ChipDefs.Count == 0);
        return failed;
    }

    static bool Vector2Near(System.Numerics.Vector2 a, System.Numerics.Vector2 b) => (a - b).Length() < 1e-4f;
}
