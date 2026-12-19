using Gate.Rendering;
using Nor;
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
options.Title = "NOR - one gate, painted hexes";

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
    // Reference circuits are written for NAND (the same ones as the NAND game) and turned into NOR circuits by
    // Dual below. In them, "gK A=x B=y" is a NAND gate named gK (any name starting with g); "oN=x" ties output N to x. x is iN (an input)
    // or a gate's name (its output). A pin left out reads 0. A net has one driver: there is no way to join two
    // outputs, because on the board that would be a short circuit.
    static readonly Dictionary<string, string[]> NandSolutions = new()
    {
        ["wire"] = ["o0=i0"],
        ["nand"] = [N("g0", "i0", "i1"), "o0=g0"],
        ["not"] = [Not("g0", "i0"), "o0=g0"],
        ["and"] = [N("g0", "i0", "i1"), Not("g1", "g0"), "o0=g1"],
        ["or"] = [Not("ga", "i0"), Not("gb", "i1"), N("g", "ga", "gb"), "o0=g"],
        ["nor"] = [Not("ga", "i0"), Not("gb", "i1"), N("g", "ga", "gb"), Not("gn", "g"), "o0=gn"],
        ["xor"] = [.. Xor("g", "i0", "i1"), "o0=g"],
        ["xnor"] = [.. Xor("g", "i0", "i1"), Not("gn", "g"), "o0=gn"],

        ["swap"] = ["o0=i1", "o1=i0"],
        ["half"] = [.. Half("g", "i0", "i1"), "o0=g", "o1=g_c"],
        // g_x = not (A and not B), g_y = not (B and not A)
        ["cmp1"] = [.. Xor("g", "i0", "i1"), Not("gl", "g_y"), Not("gs", "g"), Not("gm", "g_x"), "o0=gl", "o1=gs", "o2=gm"],
        ["decode"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=g0 B=g1", "g3 A=i0 B=i1", "g4 A=g3 B=g3", "g5 A=i0 B=g3", "g6 A=g5 B=g5", "g7 A=g1 B=g1", "g8 A=g2 B=g2", "o0=g8", "o1=g6", "o2=g7", "o3=g4"],  // found by --pars
        ["nots"] = [Not("ga", "i0"), Not("gb", "i1"), "o0=ga", "o1=gb"],
        ["hsub"] = [.. Xor("g", "i0", "i1"), Not("gb", "g_y"), "o0=g", "o1=gb"],
        ["andor"] = [N("gn", "i0", "i1"), Not("ga", "gn"), Not("gp", "i0"), Not("gq", "i1"), N("go", "gp", "gq"), "o0=ga", "o1=go"],
        ["four"] = [.. Xor("g", "i0", "i1"), Not("ga", "g_n"), Not("ge", "g"), N("go", "ge", "g_n"), "o0=ga", "o1=go", "o2=g", "o3=g_n"],

        ["and3"] = [N("g0", "i0", "i1"), Not("g1", "g0"), N("g2", "g1", "i2"), Not("g3", "g2"), "o0=g3"],
        ["nor3"] = [Not("ga", "i0"), Not("gb", "i1"), Not("gc", "i2"), N("g0", "ga", "gb"), Not("g1", "g0"), N("g2", "g1", "gc"), Not("g3", "g2"), "o0=g3"],
        ["major"] = [N("gx", "i0", "i1"), N("gy", "i1", "i2"), N("gz", "i0", "i2"), N("gt", "gx", "gy"), Not("gu", "gt"), N("g", "gu", "gz"), "o0=g"],
        ["mux"] = [Not("gs", "i0"), .. Mux("g", "i0", "gs", "i1", "i2"), "o0=g"],
        ["xor3"] = [.. Xor("ga", "i0", "i1"), .. Xor("gb", "ga", "i2"), "o0=gb"],
        ["full"] = [.. Full("g", "i0", "i1", "i2"), "o0=g_s", "o1=g_c"],
        ["alike"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=i1 B=i2", "g3 A=i2 B=g1", "g4 A=g0 B=g3", "g5 A=g2 B=g4", "g6 A=g1 B=g5", "g7 A=g6 B=g6", "o0=g7"],  // found by --pars
        ["onehot"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=i0 B=i2", "g3 A=i1 B=g2", "g4 A=i0 B=g3", "g5 A=g1 B=g4", "g6 A=i2 B=g5", "g7 A=i2 B=g6", "g8 A=g5 B=g6", "g9 A=g7 B=g8", "o0=g9"],  // found by --pars
        ["and4"] = [N("g0", "i0", "i1"), Not("g1", "g0"), N("g2", "g1", "i2"), Not("g3", "g2"), N("g4", "g3", "i3"), Not("g5", "g4"), "o0=g5"],
        ["xor4"] = [.. Xor("ga", "i0", "i1"), .. Xor("gb", "i2", "i3"), .. Xor("gc", "ga", "gb"), "o0=gc"],
        ["eq2"] = [.. Xor("ga", "i0", "i2"), .. Xor("gb", "i1", "i3"), Not("gp", "ga"), Not("gq", "gb"), N("gr", "gp", "gq"), Not("g", "gr"), "o0=g"],
        // A1 and not B1, or A0 and not B0 unless B1 and not A1
        ["gt2"] = [N("gan", "i0", "i2"), N("gax", "i0", "gan"), N("gay", "i2", "gan"), N("gbn", "i1", "i3"), N("gbx", "i1", "gbn"), Not("gt", "gbx"),
                   N("gu", "gay", "gt"), N("g", "gax", "gu"), "o0=g"],
        ["inc3"] = [Not("g0", "i2"), .. Xor("ga", "i1", "i2"), .. Xor("gb", "i0", "ga_n"), Not("g2", "gb"), "o0=g2", "o1=ga", "o2=g0"],
        ["add2"] = [.. Half("gh", "i1", "i3"), .. Full("gf", "i0", "i2", "gh_c"), "o0=gf_c", "o1=gf_s", "o2=gh"],
        // a FULL ADDER on A B C, then a half adder of D onto its sum, and the two carries added
        ["count4"] = [.. Full("ga", "i0", "i1", "i2"), .. Half("gb", "ga_s", "i3"), .. Xor("gc", "ga_c", "gb_c"), Not("gd", "gc_n"),
                      "o0=gd", "o1=gc", "o2=gb"],
        ["mux4"] = [Not("gs1", "i0"), Not("gs0", "i1"), .. Mux("ga", "i1", "gs0", "i2", "i3"), .. Mux("gb", "i1", "gs0", "i4", "i5"),
                    .. Mux("gc", "i0", "gs1", "ga", "gb"), "o0=gc"],

        // memory: see the blocks below
        ["sticky"] = [Not("gna", "i0"), Not("gnc", "i1"), N("gq", "gna", "gb"), N("gb", "gq", "gnc"), "o0=gq"],
        ["latch"] = [Not("gnr", "i1"), N("gs", "i0", "gnr"), N("gq", "gs", "gb"), N("gb", "gq", "gnr"), "o0=gq"],
        ["hold"] = [.. Latch("g", "i0", "i1"), "o0=g"],
        ["rw"] = [.. Latch("g", "i0", "i1"), N("gr", "g", "i2"), Not("go", "gr"), "o0=go"],
        ["reg2"] = [.. Latch("ga", "i0", "i2"), .. Latch("gb", "i1", "i2"), "o0=ga", "o1=gb"],
        ["order"] = [Not("gna", "i0"), Not("gnl", "i2"), N("ga", "gna", "gab"), N("gab", "ga", "gnl"), N("gc", "i1", "ga"), N("gq", "gc", "gqb"), N("gqb", "gq", "gnl"),
                    "o0=gq"],
        ["dff"] = [Not("gk", "i1"), .. Dff("g", "i0", "i1", "gk"), "o0=g_s"],
        ["toggle"] = [Not("gk", "i0"), Not("gr", "i1"), .. Bit("gq", "gq_s_b", "i0", "gk", "gr"), "o0=gq_s"],
        // arithmetic
        ["neg3"] = ["g0 A=i1 B=i1", "g1 A=i2 B=g0", "g2 A=i2 B=i2", "g3 A=i1 B=g2", "g4 A=g2 B=g3", "g5 A=i0 B=g4", "g6 A=g4 B=g5", "g7 A=i0 B=g5", "g8 A=g1 B=g3", "g9 A=g6 B=g7", "o0=g9", "o1=g8", "o2=i2"],  // found by --pars
        // DIFF = A xor B xor BIN; BOUT = (B and not A) or (BIN and not (A xor B)), both already inside the two XORs
        ["fsub"] = [.. Xor("ga", "i0", "i1"), .. Xor("gb", "ga", "i2"), N("gc", "ga_y", "gb_y"), "o0=gb", "o1=gc"],
        ["cmp2"] = [N("gan", "i0", "i2"), N("gax", "i0", "gan"), N("gay", "i2", "gan"), N("gbn", "i1", "i3"), N("gbx", "i1", "gbn"), N("gby", "i3", "gbn"),
                    Not("gp", "gbx"), Not("gq", "gby"), N("gu", "gay", "gp"), N("gm", "gax", "gu"), N("gv", "gax", "gq"), N("gl", "gay", "gv"),
                    Not("gmn", "gm"), Not("gln", "gl"), N("gr", "gmn", "gln"), Not("gs", "gr"), "o0=gl", "o1=gs", "o2=gm"],
        // a half subtractor, then a FULL SUBTRACTOR taking its borrow
        ["sub2"] = [.. Xor("gh", "i1", "i3"), Not("ghb", "gh_y"), .. Xor("ga", "i0", "i2"), .. Xor("gb", "ga", "ghb"), N("gc", "ga_y", "gb_y"),
                    "o0=gb", "o1=gh", "o2=gc"],
        ["add3"] = [.. Half("gh", "i2", "i5"), .. Full("ga", "i1", "i4", "gh_c"), .. Full("gb", "i0", "i3", "ga_c"), "o0=gb_c", "o1=gb_s", "o2=ga_s", "o3=gh"],
        // odd: A2 xor A1, or A2 and A1 without A3; even: only 2
        ["prime"] = ["g0 A=i1 B=i2", "g1 A=i3 B=g0", "g2 A=i2 B=g0", "g3 A=i1 B=i3", "g4 A=g2 B=g3", "g5 A=i0 B=g1", "g6 A=g4 B=g5", "g7 A=g6 B=g6", "o0=g7"],  // found by --pars
        ["max2"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0", "g2 A=i0 B=g1", "g3 A=i3 B=g2", "g4 A=g1 B=g2", "g5 A=i1 B=g1", "g6 A=g3 B=g5", "o0=g4", "o1=g6"],  // found by --pars
        ["mul2"] = [N("g00", "i1", "i3"), N("g10", "i0", "i3"), N("g01", "i1", "i2"), N("g11", "i0", "i2"), Not("gp0", "g00"), Not("gt10", "g10"),
                    Not("gt01", "g01"), Not("gt11", "g11"), .. Xor("gp1", "gt10", "gt01"), N("gp3n", "gp0", "gt11"), Not("gp3", "gp3n"),
                    N("gp2n", "gt11", "g00"), Not("gp2", "gp2n"), "o0=gp3", "o1=gp2", "o2=gp1", "o3=gp0"],
        // clockwork
        ["pstream"] = [Not("gk", "i1"), Not("gr", "i2"), .. Xor("gx", "i0", "gq_s"), .. Bit("gq", "gx", "i1", "gk", "gr"), "o0=gq_s"],
        // all the bits share the clock, so RESET reaches each; bit n flips when the bits below it are all on
        ["count2"] = [Not("gk", "i0"), Not("gr", "i1"), .. Bit("gq0", "gq0_s_b", "i0", "gk", "gr"), .. Xor("gx1", "gq1_s", "gq0_s"), .. Bit("gq1", "gx1", "i0", "gk", "gr"),
                      "o0=gq1_s", "o1=gq0_s"],
        ["down2"] = [Not("gk", "i0"), Not("gr", "i1"), .. Bit("gq0", "gq0_s_b", "i0", "gk", "gr"), .. Xor("gx1", "gq1_s", "gq0_s_b"), .. Bit("gq1", "gx1", "i0", "gk", "gr"),
                     "o0=gq1_s", "o1=gq0_s"],
        ["snap"] = [Not("gk", "i2"), .. Dff("ga", "i0", "i2", "gk"), .. Dff("gb", "i1", "i2", "gk"), "o0=ga_s", "o1=gb_s"],
        ["shift2"] = [Not("gk", "i1"), .. Dff("ga", "i0", "i1", "gk"), .. Dff("gb", "ga_s", "i1", "gk"), "o0=ga_s", "o1=gb_s"],
        ["pause"] = [Not("gk", "i1"), Not("gr", "i2"), .. Xor("gx0", "gq0_s", "i0"), .. Bit("gq0", "gx0", "i1", "gk", "gr"), Not("gc", "gx0_n"),
                     .. Xor("gx1", "gq1_s", "gc"), .. Bit("gq1", "gx1", "i1", "gk", "gr"), "o0=gq1_s", "o1=gq0_s"],
        ["twice"] = [Not("gk", "i1"), .. Dff("ga", "i0", "i1", "gk"), N("gn", "i0", "ga_s"), Not("gd", "gn"), .. Dff("gb", "gd", "i1", "gk"), "o0=gb_s"],
        ["count3"] = [Not("gk", "i0"), Not("gr", "i1"), .. Bit("gq0", "gq0_s_b", "i0", "gk", "gr"), .. Xor("gx1", "gq1_s", "gq0_s"), .. Bit("gq1", "gx1", "i0", "gk", "gr"),
                      Not("gc2", "gx1_n"), .. Xor("gx2", "gq2_s", "gc2"), .. Bit("gq2", "gx2", "i0", "gk", "gr"), "o0=gq2_s", "o1=gq1_s", "o2=gq0_s"],
        // machines
        ["decode8"] = [Not("gn2", "i0"), Not("gn1", "i1"), Not("gn0", "i2"),
                       .. And3("gy0", "gn2", "gn1", "gn0"), .. And3("gy1", "gn2", "gn1", "i2"), .. And3("gy2", "gn2", "i1", "gn0"), .. And3("gy3", "gn2", "i1", "i2"),
                       .. And3("gy4", "i0", "gn1", "gn0"), .. And3("gy5", "i0", "gn1", "i2"), .. And3("gy6", "i0", "i1", "gn0"), .. And3("gy7", "i0", "i1", "i2"),
                       "o0=gy0", "o1=gy1", "o2=gy2", "o3=gy3", "o4=gy4", "o5=gy5", "o6=gy6", "o7=gy7"],
        // R0 = A0 xor B0; R1 = A1 xor B1 xor c, where c (carry or borrow) = B0 and (A0 xor SUB)
        ["addsub"] = [.. Xor("ga", "i2", "i4"), .. Xor("gs", "i2", "i0"), N("gc", "gs", "i4"), .. Xor("gb", "i1", "i3"), .. Xor("gr", "gb", "gc"),
                      Not("gr1", "gr"), "o0=gr1", "o1=ga"],
        ["eq4"] = [.. Xor("ga", "i0", "i4"), .. Xor("gb", "i1", "i5"), .. Xor("gc", "i2", "i6"), .. Xor("gd", "i3", "i7"),
                   Not("gp", "ga"), Not("gq", "gb"), N("gpq", "gp", "gq"), Not("gr", "gc"), Not("gs", "gd"), N("grs", "gr", "gs"),
                   Not("gx", "gpq"), Not("gy", "grs"), N("gz", "gx", "gy"), Not("g", "gz"), "o0=g"],
        ["add4"] = [.. Half("gh", "i3", "i7"), .. Full("ga", "i2", "i6", "gh_c"), .. Full("gb", "i1", "i5", "ga_c"), .. Full("gc", "i0", "i4", "gb_c"),
                    "o0=gc_c", "o1=gc_s", "o2=gb_s", "o3=ga_s", "o4=gh"],
        ["gray"] = [Not("gk", "i0"), Not("gr", "i1"), .. Bit("gq0", "gq0_s_b", "i0", "gk", "gr"), .. Xor("gx1", "gq1_s", "gq0_s"), .. Bit("gq1", "gx1", "i0", "gk", "gr"),
                    .. Xor("gg", "gq1_s", "gq0_s"), "o0=gq1_s", "o1=gg"],
        ["mux8"] = [Not("gs2", "i0"), Not("gs1", "i1"), Not("gs0", "i2"),
                    .. Mux("ga", "i2", "gs0", "i3", "i4"), .. Mux("gb", "i2", "gs0", "i5", "i6"), .. Mux("gc", "i2", "gs0", "i7", "i8"), .. Mux("gd", "i2", "gs0", "i9", "i10"),
                    .. Mux("ge", "i1", "gs1", "ga", "gb"), .. Mux("gf", "i1", "gs1", "gc", "gd"), .. Mux("gg", "i0", "gs2", "ge", "gf"), "o0=gg"],
        ["count4b"] = [Not("gk", "i0"), Not("gr", "i1"), .. Bit("gq0", "gq0_s_b", "i0", "gk", "gr"), .. Xor("gx1", "gq1_s", "gq0_s"), .. Bit("gq1", "gx1", "i0", "gk", "gr"),
                       Not("gc2", "gx1_n"), .. Xor("gx2", "gq2_s", "gc2"), .. Bit("gq2", "gx2", "i0", "gk", "gr"),
                       Not("gc3", "gx2_n"), .. Xor("gx3", "gq3_s", "gc3"), .. Bit("gq3", "gx3", "i0", "gk", "gr"), "o0=gq3_s", "o1=gq2_s", "o2=gq1_s", "o3=gq0_s"],
        // Q0 takes Q0 xor D0; Q1 takes Q1 xor D1 xor (Q0 and D0)
        ["acc2"] = [Not("gk", "i2"), Not("gr", "i3"), .. Xor("gx0", "gq0_s", "i1"), .. Bit("gq0", "gx0", "i2", "gk", "gr"), Not("gc", "gx0_n"),
                    .. Xor("gy", "gq1_s", "i0"), .. Xor("gx1", "gy", "gc"), .. Bit("gq1", "gx1", "i2", "gk", "gr"), "o0=gq1_s", "o1=gq0_s"],
    };

    /// <summary>NOR circuits found by --pars, smaller than their NAND circuit turned round. Written for NOR.</summary>
    static readonly Dictionary<string, string[]> Found = new()
    {
        ["alike"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=i1 B=i2", "g3 A=i2 B=g2", "g4 A=g0 B=g3", "g5 A=g2 B=g4", "g6 A=g1 B=g5", "o0=g6"],
        ["and"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=g0 B=g1", "o0=g2"],
        ["and3"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=i2 B=i2", "g3 A=g0 B=g2", "g4 A=g1 B=g3", "g5 A=g1 B=g4", "o0=g5"],
        ["and4"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=i2 B=i2", "g3 A=i3 B=g2", "g4 A=g0 B=g3", "g5 A=g1 B=g2", "g6 A=g0 B=g5", "g7 A=g1 B=g4", "g8 A=g6 B=g7", "o0=g8"],
        ["andor"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=i0 B=i1", "g3 A=g2 B=g2", "g4 A=g0 B=g1", "o0=g4", "o1=g3"],
        ["cmp1"] = ["g0 A=i0 B=i1", "g1 A=i1 B=g0", "g2 A=i0 B=g0", "g3 A=g1 B=g2", "o0=g2", "o1=g3", "o2=g1"],
        ["cmp2"] = ["g0 A=i0 B=i2", "g1 A=i2 B=g0", "g2 A=i0 B=g0", "g3 A=i1 B=g1", "g4 A=g2 B=g3", "g5 A=i3 B=g2", "g6 A=g1 B=g5", "g7 A=g3 B=g6", "g8 A=g4 B=g5", "g9 A=g7 B=g8", "o0=g8", "o1=g9", "o2=g7"],
        ["decode"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=i0 B=i1", "g3 A=i0 B=g2", "g4 A=g0 B=g1", "o0=g2", "o1=g1", "o2=g3", "o3=g4"],
        ["decode8"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0", "g2 A=i2 B=g1", "g3 A=i0 B=g2", "g4 A=g0 B=g1", "g5 A=i1 B=g3", "g6 A=g3 B=g5", "g7 A=i1 B=g5", "g8 A=g1 B=g6", "g9 A=i0 B=g8", "g10 A=g4 B=g6", "g11 A=i2 B=g10", "g12 A=i1 B=g10", "g13 A=i0 B=g10", "g14 A=g1 B=g8", "g15 A=i1 B=g8", "o0=g2", "o1=g7", "o2=g9", "o3=g13", "o4=g15", "o5=g12", "o6=g11", "o7=g14"],
        ["four"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=i0 B=i1", "g3 A=g2 B=g2", "g4 A=g0 B=g1", "g5 A=g2 B=g4", "g6 A=g4 B=g4", "o0=g4", "o1=g3", "o2=g5", "o3=g6"],
        ["fsub"] = ["g0 A=i0 B=i1", "g1 A=i1 B=g0", "g2 A=i0 B=g0", "g3 A=g1 B=g2", "g4 A=i2 B=g3", "g5 A=i2 B=g4", "g6 A=g3 B=g4", "g7 A=g5 B=g6", "g8 A=g1 B=g5", "o0=g7", "o1=g8"],
        ["full"] = ["g0 A=i0 B=i1", "g1 A=i1 B=g0", "g2 A=i0 B=g0", "g3 A=g1 B=g2", "g4 A=i2 B=g3", "g5 A=g0 B=g4", "g6 A=i2 B=g4", "g7 A=g3 B=g4", "g8 A=g6 B=g7", "o0=g8", "o1=g5"],
        ["gt2"] = ["g0 A=i0 B=i2", "g1 A=i2 B=g0", "g2 A=i0 B=g0", "g3 A=i1 B=i1", "g4 A=i3 B=g3", "g5 A=g1 B=g4", "g6 A=g2 B=g5", "o0=g6"],
        ["half"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=g0 B=g1", "g3 A=i0 B=i1", "g4 A=g2 B=g3", "o0=g4", "o1=g2"],
        ["hold"] = ["g0 A=i0 B=g1", "g1 A=i1 B=i1", "g2 A=i1 B=g3", "g3 A=g0 B=g2", "o0=g3"],
        ["hsub"] = ["g0 A=i0 B=i1", "g1 A=i0 B=g0", "g2 A=i1 B=i1", "g3 A=g1 B=g2", "g4 A=g0 B=g3", "o0=g4", "o1=g1"],
        ["inc3"] = ["g0 A=i1 B=i1", "g1 A=i0 B=g0", "g2 A=i2 B=i2", "g3 A=g0 B=g2", "g4 A=i0 B=g3", "g5 A=i1 B=i2", "g6 A=g3 B=g5", "g7 A=g3 B=g3", "g8 A=g1 B=g7", "g9 A=g4 B=g8", "o0=g9", "o1=g6", "o2=g2"],
        ["latch"] = ["g0 A=i0 B=g1", "g1 A=g0 B=g2", "g2 A=g0 B=g3", "g3 A=i1 B=i1", "o0=g1"],
        ["major"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=g0 B=g1", "g3 A=i2 B=g2", "g4 A=i0 B=i1", "g5 A=g3 B=g4", "o0=g5"],
        ["max2"] = ["g0 A=i0 B=i2", "g1 A=g0 B=g0", "g2 A=i0 B=i3", "g3 A=i1 B=i2", "g4 A=g2 B=g3", "g5 A=g0 B=g4", "g6 A=i1 B=i3", "g7 A=g5 B=g6", "o0=g1", "o1=g7"],
        ["mux"] = ["g0 A=i0 B=i0", "g1 A=i2 B=g0", "g2 A=i0 B=i1", "g3 A=g1 B=g2", "o0=g3"],
        ["neg3"] = ["g0 A=i1 B=i1", "g1 A=i2 B=g0", "g2 A=i1 B=i2", "g3 A=i0 B=g2", "g4 A=g2 B=g3", "g5 A=i0 B=g3", "g6 A=g4 B=g5", "g7 A=g0 B=g1", "g8 A=g2 B=g7", "o0=g6", "o1=g8", "o2=i2"],
        ["nor"] = ["g0 A=i0 B=i1", "o0=g0"],
        ["nor3"] = ["g0 A=i0 B=i1", "g1 A=i2 B=g0", "g2 A=i2 B=g1", "o0=g2"],
        ["not"] = ["g0 A=i0 B=i0", "o0=g0"],
        ["nots"] = ["g0 A=i1 B=i1", "g1 A=i0 B=i0", "o0=g1", "o1=g0"],
        ["onehot"] = ["g0 A=i0 B=i1", "g1 A=i0 B=g0", "g2 A=i0 B=i2", "g3 A=i1 B=g2", "g4 A=i2 B=i2", "g5 A=g0 B=g4", "g6 A=g1 B=g3", "g7 A=g5 B=g6", "o0=g7"],
        ["or"] = ["g0 A=i0 B=i1", "g1 A=g0 B=g0", "o0=g1"],
        ["order"] = ["g0 A=i0 B=g1", "g1 A=i2 B=g0", "g2 A=i1 B=g3", "g3 A=g0 B=g2", "o0=g3"],
        ["sticky"] = ["g0 A=i0 B=g1", "g1 A=i1 B=g0", "o0=g1"],
        ["xnor"] = ["g0 A=i0 B=i1", "g1 A=i1 B=g0", "g2 A=i0 B=g0", "g3 A=g1 B=g2", "o0=g3"],
        ["xor"] = ["g0 A=i0 B=i0", "g1 A=i1 B=g0", "g2 A=g0 B=g1", "g3 A=i0 B=i1", "g4 A=g2 B=g3", "o0=g4"],
        ["xor3"] = ["g0 A=i0 B=i1", "g1 A=i1 B=g0", "g2 A=i0 B=g0", "g3 A=g1 B=g2", "g4 A=i2 B=g3", "g5 A=i2 B=g4", "g6 A=g3 B=g4", "g7 A=g5 B=g6", "o0=g7"],
    };

    /// <summary>
    /// NOR circuits a level might be solved with, for the self-test to try, smallest first: one found by --pars or
    /// written for NOR, the NAND circuit's gates read as NORs as it stands (which computes not f(not x): right for a
    /// self-dual f such as a full adder), and the NAND circuit turned round by <see cref="Dual"/>.
    /// </summary>
    static IEnumerable<string[]> Candidates(string id)
    {
        var list = new List<string[]>();
        if (Found.TryGetValue(id, out var f)) list.Add(f);
        if (Written.TryGetValue(id, out var w)) list.Add(Optimize(w));
        if (NandSolutions.TryGetValue(id, out var n)) { list.Add(Optimize(n)); list.Add(Optimize(Dual(n))); }
        return list.OrderBy(c => c.Count(l => l.StartsWith('g')));
    }

    /// <summary>
    /// Tidies a NOR circuit: a NOT of a NOT is the signal itself, and a gate nothing reads goes. A gate whose pins
    /// both read a NOT gate's output is that NOT's input.
    /// </summary>
    static string[] Optimize(string[] spec)
    {
        var gates = new Dictionary<string, (string? A, string? B)>();
        var order = new List<string>();
        var outs = new List<(string O, string X)>();
        foreach (var line in spec)
        {
            if (line.StartsWith('g'))
            {
                var words = line.Split(' ');
                string? a = null, b = null;
                foreach (var w in words.Skip(1))
                    if (w.StartsWith("A=")) a = w[2..]; else if (w.StartsWith("B=")) b = w[2..];
                gates[words[0]] = (a, b);
                order.Add(words[0]);
            }
            else outs.Add((line[..line.IndexOf('=')], line[(line.IndexOf('=') + 1)..]));
        }
        var alias = new Dictionary<string, string>();
        string Res(string x) { while (alias.TryGetValue(x, out var y)) x = y; return x; }
        bool IsNot(string g, out string input)
        {
            input = "";
            if (!gates.TryGetValue(g, out var p) || p.A is null || p.B is null || Res(p.A) != Res(p.B)) return false;
            input = Res(p.A);
            return true;
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var g in order)
                if (!alias.ContainsKey(g) && IsNot(g, out var x) && IsNot(x, out var y) && y != g) { alias[g] = y; changed = true; }
        }
        // keep what the outputs need
        var keep = new HashSet<string>();
        var stack = new Stack<string>(outs.Select(o => Res(o.X)).Where(gates.ContainsKey));
        while (stack.Count > 0)
        {
            var g = stack.Pop();
            if (!keep.Add(g)) continue;
            var (a, b) = gates[g];
            foreach (var x in new[] { a, b })
                if (x is not null && gates.ContainsKey(Res(x))) stack.Push(Res(x));
        }
        var result = new List<string>();
        foreach (var g in order)
        {
            if (!keep.Contains(g)) continue;
            var (a, b) = gates[g];
            result.Add(g + (a is null ? "" : " A=" + Res(a)) + (b is null ? "" : " B=" + Res(b)));
        }
        foreach (var (o, x) in outs) result.Add($"{o}={Res(x)}");
        return [.. result];
    }

    /// <summary>NOR circuits written for NOR, for levels where turning a NAND one round costs too much.</summary>
    static readonly Dictionary<string, string[]> Written = new()
    {
        // ---- sums: the full adder and full subtractor are self-dual, so NAND's circuits work as NOR circuits
        ["xor4"] = [.. RXnor("ga", "i0", "i1"), .. RXnor("gb", "ga", "i2"), .. RXnor("gc", "gb", "i3"), Not("g", "gc"), "o0=g"],
        ["eq2"] = [.. RXnor("ga", "i0", "i2"), .. RXnor("gb", "i1", "i3"), Not("gna", "ga"), Not("gnb", "gb"), N("g", "gna", "gnb"), "o0=g"],
        ["eq4"] = [.. RXnor("ga", "i0", "i4"), .. RXnor("gb", "i1", "i5"), .. RXnor("gc", "i2", "i6"), .. RXnor("gd", "i3", "i7"),
                   Not("gna", "ga"), Not("gnb", "gb"), Not("gnc", "gc"), Not("gnd", "gd"), N("gab", "gna", "gnb"), N("gcd", "gnc", "gnd"),
                   Not("gnab", "gab"), Not("gncd", "gcd"), N("g", "gnab", "gncd"), "o0=g"],
        ["add2"] = [.. RHalf("gh", "i1", "i3"), .. Full("gf", "i0", "i2", "gh_c"), "o0=gf_c", "o1=gf_s", "o2=gh"],
        ["add3"] = [.. RHalf("gh", "i2", "i5"), .. Full("ga", "i1", "i4", "gh_c"), .. Full("gb", "i0", "i3", "ga_c"), "o0=gb_c", "o1=gb_s", "o2=ga_s", "o3=gh"],
        ["add4"] = [.. RHalf("gh", "i3", "i7"), .. Full("ga", "i2", "i6", "gh_c"), .. Full("gb", "i1", "i5", "ga_c"), .. Full("gc", "i0", "i4", "gb_c"),
                    "o0=gc_c", "o1=gc_s", "o2=gb_s", "o3=ga_s", "o4=gh"],
        ["count4"] = [.. Full("ga", "i0", "i1", "i2"), .. RHalf("gb", "ga_s", "i3"), .. RHalf("gc", "ga_c", "gb_c"), "o0=gc_c", "o1=gc", "o2=gb"],
        ["sub2"] = [.. RHsub("gh", "i1", "i3"), .. Xor("ga", "i0", "i2"), .. Xor("gb", "ga", "gh_b"), N("gc", "ga_y", "gb_y"), "o0=gb", "o1=gh", "o2=gc"],
        // R0 = A0 xnor (not B0); the carry or borrow is B0 and (A0 xor SUB)
        ["addsub"] = [Not("gnb", "i4"), .. RXnor("gr0", "i2", "gnb"), .. RXnor("gs", "i2", "i0"), N("gc", "gnb", "gs"), .. RXnor("gb", "i1", "i3"),
                      .. RXnor("gr", "gb", "gc"), "o0=gr", "o1=gr0"],
        ["mux4"] = [Not("gs1", "i0"), Not("gs0", "i1"), .. RMux("ga", "i1", "gs0", "i2", "i3"), .. RMux("gb", "i1", "gs0", "i4", "i5"),
                    .. RMux("gc", "i0", "gs1", "ga", "gb"), "o0=gc"],
        ["mux8"] = [Not("gs2", "i0"), Not("gs1", "i1"), Not("gs0", "i2"),
                    .. RMux("ga", "i2", "gs0", "i3", "i4"), .. RMux("gb", "i2", "gs0", "i5", "i6"), .. RMux("gc", "i2", "gs0", "i7", "i8"), .. RMux("gd", "i2", "gs0", "i9", "i10"),
                    .. RMux("ge", "i1", "gs1", "ga", "gb"), .. RMux("gf", "i1", "gs1", "gc", "gd"), .. RMux("gg", "i0", "gs2", "ge", "gf"), "o0=gg"],
        // AND is a NOR of the complements; P2 and P3 split A1 B1 by A0 B0
        ["mul2"] = [Not("gna1", "i0"), Not("gna0", "i1"), Not("gnb1", "i2"), Not("gnb0", "i3"), N("g00", "gna0", "gnb0"), N("g10", "gna1", "gnb0"),
                    N("g01", "gna0", "gnb1"), N("g11", "gna1", "gnb1"), .. RXnor("gx", "g10", "g01"), Not("gp1", "gx"), Not("gn11", "g11"),
                    Not("gn00", "g00"), N("gp3", "gn11", "gn00"), N("gp2", "gn11", "g00"), "o0=gp3", "o1=gp2", "o2=gp1", "o3=g00"],

        // ---- memory: a NOR latch is open while its enable is off, and gives both a bit and its complement
        ["rw"] = [Not("gnw", "i1"), .. RLatchI("gq", "i0", "gnw"), Not("gnr", "i2"), N("go", "gq_b", "gnr"), "o0=go"],
        ["reg2"] = [Not("gne", "i2"), .. RLatchI("ga", "i0", "gne"), .. RLatchI("gb", "i1", "gne"), "o0=ga", "o1=gb"],
        ["dff"] = [Not("gk", "i1"), .. RDff("gq", "i0", "i1", "gk"), "o0=gq_s"],
        ["snap"] = [Not("gk", "i2"), .. RDff("ga", "i0", "i2", "gk"), .. RDff("gb", "i1", "i2", "gk"), "o0=ga_s", "o1=gb_s"],
        ["shift2"] = [Not("gk", "i1"), .. RDff("ga", "i0", "i1", "gk"), .. RDff("gb", "ga_s", "i1", "gk"), "o0=ga_s", "o1=gb_s"],
        ["twice"] = [Not("gk", "i1"), .. RDff("ga", "i0", "i1", "gk"), .. RDff("gb", "ga_s", "i1", "gk"), N("go", "ga_s_b", "gb_s_b"), "o0=go"],
        // counters: each bit is fed the complement of its next value
        ["toggle"] = [Not("gk", "i0"), .. RBit("gq", "gq_s", "i0", "gk", "i1"), "o0=gq_s"],
        ["pstream"] = [Not("gk", "i1"), .. RXnor("gx", "gq_s", "i0"), .. RBit("gq", "gx", "i1", "gk", "i2"), "o0=gq_s"],
        ["count2"] = [Not("gk", "i0"), .. RBit("gq0", "gq0_s", "i0", "gk", "i1"), .. RXnorC("gx1", "gq1_s", "gq1_s_b", "gq0_s", "gq0_s_b"),
                      .. RBit("gq1", "gx1", "i0", "gk", "i1"), "o0=gq1_s", "o1=gq0_s"],
        ["down2"] = [Not("gk", "i0"), .. RBit("gq0", "gq0_s", "i0", "gk", "i1"), .. RXorC("gx1", "gq1_s", "gq1_s_b", "gq0_s", "gq0_s_b"),
                     .. RBit("gq1", "gx1", "i0", "gk", "i1"), "o0=gq1_s", "o1=gq0_s"],
        ["gray"] = [Not("gk", "i0"), .. RBit("gq0", "gq0_s", "i0", "gk", "i1"), .. RXnorC("gx1", "gq1_s", "gq1_s_b", "gq0_s", "gq0_s_b"),
                    .. RBit("gq1", "gx1", "i0", "gk", "i1"), Not("gg", "gx1"), "o0=gq1_s", "o1=gg"],
        ["count3"] = [Not("gk", "i0"), .. RBit("gq0", "gq0_s", "i0", "gk", "i1"), .. RXnorC("gx1", "gq1_s", "gq1_s_b", "gq0_s", "gq0_s_b"),
                      .. RBit("gq1", "gx1", "i0", "gk", "i1"), N("gc2", "gq1_s_b", "gq0_s_b"), Not("gnc2", "gc2"),
                      .. RXnorC("gx2", "gq2_s", "gq2_s_b", "gc2", "gnc2"), .. RBit("gq2", "gx2", "i0", "gk", "i1"), "o0=gq2_s", "o1=gq1_s", "o2=gq0_s"],
        ["count4b"] = [Not("gk", "i0"), .. RBit("gq0", "gq0_s", "i0", "gk", "i1"), .. RXnorC("gx1", "gq1_s", "gq1_s_b", "gq0_s", "gq0_s_b"),
                       .. RBit("gq1", "gx1", "i0", "gk", "i1"), N("gc2", "gq1_s_b", "gq0_s_b"), Not("gnc2", "gc2"),
                       .. RXnorC("gx2", "gq2_s", "gq2_s_b", "gc2", "gnc2"), .. RBit("gq2", "gx2", "i0", "gk", "i1"),
                       N("gc3", "gnc2", "gq2_s_b"), Not("gnc3", "gc3"), .. RXnorC("gx3", "gq3_s", "gq3_s_b", "gc3", "gnc3"),
                       .. RBit("gq3", "gx3", "i0", "gk", "i1"), "o0=gq3_s", "o1=gq2_s", "o2=gq1_s", "o3=gq0_s"],
        ["pause"] = [Not("gk", "i1"), Not("gne", "i0"), .. RXnorC("gx0", "gq0_s", "gq0_s_b", "i0", "gne"), .. RBit("gq0", "gx0", "i1", "gk", "i2"),
                     N("gc", "gq0_s_b", "gne"), .. RXnor("gx1", "gq1_s", "gc"), .. RBit("gq1", "gx1", "i1", "gk", "i2"), "o0=gq1_s", "o1=gq0_s"],
        ["acc2"] = [Not("gk", "i2"), Not("gn0", "i1"), .. RXnorC("gx0", "gq0_s", "gq0_s_b", "i1", "gn0"), .. RBit("gq0", "gx0", "i2", "gk", "i3"),
                    N("gc", "gq0_s_b", "gn0"), Not("gn1", "i0"), .. RXorC("gy", "gq1_s", "gq1_s_b", "i0", "gn1"), .. RXnor("gx1", "gy", "gc"),
                    .. RBit("gq1", "gx1", "i2", "gk", "i3"), "o0=gq1_s", "o1=gq0_s"],
    };

    // ------------------------------------------------------------------ building blocks for NOR

    /// <summary>XNOR on p in four NORs: p_n = NOR(a, b), p_x = b and not a, p_y = a and not b.</summary>
    static string[] RXnor(string p, string a, string b) => [N(p + "_n", a, b), N(p + "_x", a, p + "_n"), N(p + "_y", b, p + "_n"), N(p, p + "_x", p + "_y")];

    /// <summary>XNOR in three, when both signals' complements are at hand (na is not a, nb not b).</summary>
    static string[] RXnorC(string p, string a, string na, string b, string nb) => [N(p + "_u", a, nb), N(p + "_v", na, b), N(p, p + "_u", p + "_v")];

    /// <summary>XOR in three, likewise.</summary>
    static string[] RXorC(string p, string a, string na, string b, string nb) => [N(p + "_u", a, b), N(p + "_v", na, nb), N(p, p + "_u", p + "_v")];

    /// <summary>HALF ADDER (found by --pars): the sum on p, the carry on p_c.</summary>
    static string[] RHalf(string p, string a, string b) =>
        [Not(p + "_na", a), N(p + "_y", b, p + "_na"), N(p + "_c", p + "_na", p + "_y"), N(p + "_n", a, b), N(p, p + "_c", p + "_n")];

    /// <summary>HALF SUBTRACTOR (found by --pars): a - b on p, the borrow on p_b.</summary>
    static string[] RHsub(string p, string a, string b) =>
        [N(p + "_n", a, b), N(p + "_b", a, p + "_n"), Not(p + "_nb", b), N(p + "_a", p + "_b", p + "_nb"), N(p, p + "_n", p + "_a")];

    /// <summary>SELECTOR: d0 while s is off, d1 while it's on, on p. ns is not s.</summary>
    static string[] RMux(string p, string s, string ns, string d0, string d1) => [N(p + "_x", d0, s), N(p + "_y", d1, ns), N(p, p + "_x", p + "_y")];

    /// <summary>A NOR latch: while enn is off, p copies u (p_b is its complement); while enn is on, it keeps its value.</summary>
    static string[] RLatch(string p, string u, string enn) => [N(p + "_x", u, enn), N(p + "_y", p + "_x", enn), N(p, p + "_x", p + "_b"), N(p + "_b", p + "_y", p)];

    /// <summary>
    /// The same latch for data that can change just as the enable turns off: the data goes through a NOT too, so it
    /// reaches the latch no sooner than the enable does.
    /// </summary>
    static string[] RLatchI(string p, string u, string enn) =>
        [Not(p + "_nu", u), N(p + "_x", p + "_nu", enn), N(p + "_y", p + "_x", enn), N(p, p + "_y", p + "_b"), N(p + "_b", p + "_x", p)];

    /// <summary>A flip-flop: Q on p_s (its complement on p_s_b) takes d when clk turns on. nclk is not clk.</summary>
    static string[] RDff(string p, string d, string clk, string nclk) => [.. RLatch(p + "_m", d, clk), .. RLatch(p + "_s", p + "_m", nclk)];

    /// <summary>A counter bit: takes the bit whose complement is nnext when clk turns on, or 0 if reset is on.</summary>
    static string[] RBit(string p, string nnext, string clk, string nclk, string reset) => [N(p + "_r", nnext, reset), .. RDff(p, p + "_r", clk, nclk)];

    /// <summary>
    /// Turns a NAND circuit into a NOR one with the same outputs. The same gates as NORs, fed each input's
    /// complement, give the complement of every signal (NOR of not a and not b is a and b, the complement of NAND),
    /// so each input a gate reads goes through a NOT first, and each output that comes from a gate gets a NOT after.
    /// A pin left out read 0 in the NAND circuit, so here it reads a gate with no inputs: a constant 1.
    /// </summary>
    static string[] Dual(string[] spec)
    {
        var gates = new List<string>();
        var outs = new List<string>();
        var nots = new Dictionary<string, string>();   // a signal, the gate that is its NOT
        string NotOf(string x, string name)
        {
            if (!nots.TryGetValue(x, out var g)) { nots[x] = g = name; gates.Add($"{g} A={x} B={x}"); }
            return g;
        }
        bool one = false;
        foreach (var line in spec)
        {
            if (line.StartsWith('g'))
            {
                var words = line.Split(' ');
                var pins = new Dictionary<string, string>();
                foreach (var w in words.Skip(1)) pins[w[..w.IndexOf('=')]] = w[(w.IndexOf('=') + 1)..];
                string Src(string pin)
                {
                    if (!pins.TryGetValue(pin, out var x)) { one = true; return "gone"; }
                    return x.StartsWith('i') ? NotOf(x, "gnot_" + x) : x;
                }
                gates.Add($"{words[0]} A={Src("A")} B={Src("B")}");
            }
            else
            {
                int eq = line.IndexOf('=');
                string x = line[(eq + 1)..];
                outs.Add(x.StartsWith('i') ? line : $"{line[..eq]}={NotOf(x, "gnot_" + x)}");
            }
        }
        if (one) gates.Add("gone");
        return [.. gates, .. outs];
    }

    // ------------------------------------------------------------------ building blocks (for NAND)

    static string N(string g, string a, string b) => $"{g} A={a} B={b}";

    /// <summary>NOT: both pins on the same signal.</summary>
    static string Not(string g, string a) => $"{g} A={a} B={a}";

    /// <summary>XOR on p. On the way: p_n = NAND(a, b), p_x = not (a and not b), p_y = not (b and not a).</summary>
    static string[] Xor(string p, string a, string b) => [N(p + "_n", a, b), N(p + "_x", a, p + "_n"), N(p + "_y", b, p + "_n"), N(p, p + "_x", p + "_y")];

    /// <summary>HALF ADDER: the sum (a xor b) on p, the carry on p_c.</summary>
    static string[] Half(string p, string a, string b) => [.. Xor(p, a, b), Not(p + "_c", p + "_n")];

    /// <summary>FULL ADDER: the sum of a, b and c on p_s, the carry on p_c.</summary>
    static string[] Full(string p, string a, string b, string c) =>
        [N(p + "_1", a, b), N(p + "_2", a, p + "_1"), N(p + "_3", b, p + "_1"), N(p + "_4", p + "_2", p + "_3"),
         N(p + "_5", p + "_4", c), N(p + "_6", p + "_4", p + "_5"), N(p + "_7", c, p + "_5"), N(p + "_s", p + "_6", p + "_7"), N(p + "_c", p + "_1", p + "_5")];

    /// <summary>SELECTOR: d0 while s is off, d1 while it's on, on p. ns is not s.</summary>
    static string[] Mux(string p, string s, string ns, string d0, string d1) => [N(p + "_x", d1, s), N(p + "_y", d0, ns), N(p, p + "_x", p + "_y")];

    static string[] And3(string p, string a, string b, string c) => [N(p + "_n", a, b), Not(p + "_a", p + "_n"), N(p + "_m", p + "_a", c), Not(p, p + "_m")];

    /// <summary>HOLD: a latch whose Q (on p, its complement on p_b) copies d while en is on and keeps its value while en is off.</summary>
    static string[] Latch(string p, string d, string en) => [N(p + "_x", d, en), N(p + "_y", p + "_x", en), N(p, p + "_x", p + "_b"), N(p + "_b", p + "_y", p)];

    /// <summary>
    /// A D flip-flop: Q (on p_s, its complement on p_s_b) takes d when clk turns on. nclk is not clk. A latch open
    /// while clk is off (the master) feeds one open while it's on (the slave).
    /// </summary>
    static string[] Dff(string p, string d, string clk, string nclk) => [.. Latch(p + "_m", d, nclk), .. Latch(p + "_s", p + "_m", clk)];

    /// <summary>A bit of a counter: a flip-flop that takes d when clk turns on, or 0 if RESET is on (nr is not RESET). Q on p_s, its complement on p_s_b.</summary>
    static string[] Bit(string p, string d, string clk, string nclk, string nr) =>
        [N(p + "_r", d, nr), .. LatchN(p + "_m", p + "_r", nclk), .. Latch(p + "_s", p + "_m", clk)];

    /// <summary>HOLD fed the complement of the bit to keep: the same four gates, the first two swapped.</summary>
    static string[] LatchN(string p, string dn, string en) => [N(p + "_y", dn, en), N(p + "_x", p + "_y", en), N(p, p + "_x", p + "_b"), N(p + "_b", p + "_y", p)];

    // ------------------------------------------------------------------ the checks

    /// <summary>A level's reference solution (for <see cref="Showcase"/>): the smallest candidate that passes, either power-on order.</summary>
    internal static string[] SolutionFor(string id)
    {
        var level = Levels.All().First(l => l.Id == id);
        foreach (var spec in Candidates(id))
        {
            var n = Build(level, spec);
            Verifier.Run(n, level, out int f);
            if (level.Sequential && f == 0) Verifier.Run(n, level, out f, reverse: true);
            if (f == 0) return spec;
        }
        throw new InvalidOperationException($"{id}: no reference solution passes");
    }

    public static int Run()
    {
        int failed = 0;
        foreach (var level in Levels.All())
        {
            Netlist? net = null;
            RowResult[] results = [];
            int failures = -1;
            foreach (var spec in Candidates(level.Id))
            {
                // the smallest candidate that passes, with the gates powering on either way round
                var n = Build(level, spec);
                var r = Verifier.Run(n, level, out int f);
                if (level.Sequential && f == 0) r = Verifier.Run(n, level, out f, reverse: true);
                if (net is null || (f == 0 && failures != 0)) (net, results, failures) = (n, r, f);
                if (f == 0) break;
            }
            if (net is null)
            {
                Console.WriteLine($"{level.Id,-8} FAIL no reference solution");
                failed++;
                continue;
            }
            bool ok = failures == 0 && net.Gates.Count <= level.Par;
            Console.WriteLine($"{level.Id,-8} {(ok ? "OK  " : "FAIL")} {results.Length - failures}/{results.Length} rows, {net.Gates.Count} gates (par {level.Par}, board {level.Width}x{level.Height})" +
                              (failures > 0 ? "  " + string.Join(",", results) : ""));
            if (!ok) failed++;

            var b = level.NewBoard();
            for (int i = 0; i < level.Inputs.Length; i++)
                if (!b.InBounds(level.InputPos(i))) { Console.WriteLine($"{level.Id,-8} FAIL input {i} off the board"); failed++; }
            for (int o = 0; o < level.Outputs.Length; o++)
                if (!b.InBounds(level.OutputPos(o))) { Console.WriteLine($"{level.Id,-8} FAIL output {o} off the board"); failed++; }
            if (b.Cells.Count != level.Inputs.Length + level.Outputs.Length) { Console.WriteLine($"{level.Id,-8} FAIL terminals overlap"); failed++; }
            if (b.Compile(level.Inputs.Length, level.Outputs.Length).Netlist.Shorts() > 0) { Console.WriteLine($"{level.Id,-8} FAIL terminals touch"); failed++; }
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

        var gates = new List<string[]>();        // node names on pins A, B, OUT
        var names = new HashSet<string>();
        var outputs = new string?[level.Outputs.Length];
        foreach (var line in spec)
        {
            if (line.StartsWith('g'))
            {
                var words = line.Split(' ');
                string g = words[0];
                if (!names.Add(g)) throw new ArgumentException($"{level.Id}: gate {g} named twice");
                var pins = new[] { $"{g}.A", $"{g}.B", g };
                foreach (var w in words.Skip(1))
                {
                    var (pin, expr) = (w[..w.IndexOf('=')], w[(w.IndexOf('=') + 1)..]);
                    parent[Find(pins[pin == "A" ? 0 : 1])] = Find(expr);
                }
                gates.Add(pins);
            }
            else
            {
                int eq = line.IndexOf('=');
                outputs[int.Parse(line[1..eq])] = line[(eq + 1)..];
            }
        }
        // every name read must be an input or a gate
        foreach (var x in parent.Keys.Concat(outputs.OfType<string>()))
            if (!x.Contains('.') && !names.Contains(x) && !(x.StartsWith('i') && int.TryParse(x[1..], out int i) && i < level.Inputs.Length))
                throw new ArgumentException($"{level.Id}: {x} is neither an input nor a gate");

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

    static void Paint(Board b, params Hex[] hexes)
    {
        foreach (var h in hexes) b.Cells[h] = new Cell(CellKind.Paint);
    }

    // axial directions, for laying out test boards: side 0 SE, 1 S, 2 SW, 3 NW, 4 N, 5 NE
    static Hex At(Hex h, params int[] sides)
    {
        foreach (int s in sides) h = h.Neighbor(s);
        return h;
    }

    static int BoardTests()
    {
        int failed = 0;

        // a NOR gate with its pins touching terminals directly: A on its N side, B on SW, Q on SE
        {
            var b = new Board(0, 0, infinite: true);
            var g = new Hex(0, 0);
            b.Cells[g] = new Cell(CellKind.Gate);
            b.Cells[At(g, 4)] = new Cell(CellKind.In, Index: 0);
            b.Cells[At(g, 2)] = new Cell(CellKind.In, Index: 1);
            b.Cells[At(g, 0)] = new Cell(CellKind.Out, Index: 0);
            failed += Check("a gate is a NOR",
                Run(b, 2, 1, false, false)[0] && !Run(b, 2, 1, true, false)[0] && !Run(b, 2, 1, false, true)[0] && !Run(b, 2, 1, true, true)[0]);

            // a terminal on a side with no pin touches nothing
            b.Remove(At(g, 0));
            b.Cells[At(g, 5)] = new Cell(CellKind.Out, Index: 0);
            var nl = b.Compile(2, 1).Netlist;
            failed += Check("a side with no pin connects to nothing", nl.OutputNets[0] != nl.Gates[0][GatePins.Out] && !Run(b, 2, 1, false, false)[0]);

            // turned one step clockwise, A moves to NE, B to NW and Q from SE to S
            b.Cells.Clear();
            b.Cells[g] = new Cell(CellKind.Gate, Rot: 1);
            b.Cells[At(g, 5)] = new Cell(CellKind.In, Index: 0);
            b.Cells[At(g, 3)] = new Cell(CellKind.In, Index: 1);
            b.Cells[At(g, 1)] = new Cell(CellKind.Out, Index: 0);
            failed += Check("rotation moves the pins", Table(b, 2, 1, Gate));
        }

        // NOT: one painted area touching both inputs; a path of paint to the output
        {
            var b = NotBoard();
            failed += Check("paint joins what it touches, and one area can feed both pins", Table(b, 1, 1, NotF));
        }

        // paint touching two inputs joins them: a short circuit, which reads 0
        {
            var b = new Board(0, 0, infinite: true);
            var h = new Hex(0, 0);
            b.Cells[h] = new Cell(CellKind.In, Index: 0);
            b.Cells[At(h, 0, 0)] = new Cell(CellKind.In, Index: 1);
            b.Cells[At(h, 1, 1)] = new Cell(CellKind.Out, Index: 0);
            Paint(b, At(h, 1));
            failed += Check("paint apart from a terminal leaves it alone", b.Compile(2, 1).Netlist.Shorts() == 0 && Run(b, 2, 1, true, false)[0]);
            Paint(b, At(h, 0));
            var nl = b.Compile(2, 1).Netlist;
            failed += Check("paint touching two inputs' areas is a short circuit, which reads 0", nl.Shorts() == 1 && !Run(b, 2, 1, true, false)[0]);
        }

        // a bridge: one signal passes straight through the hex it spans, the other goes over it
        {
            var b = new Board(0, 0, infinite: true);
            var m = new Hex(0, 0);
            b.PlaceBridge(m, 1);                             // ends N and S of m
            b.Cells[At(m, 4, 4)] = new Cell(CellKind.In, Index: 1);
            b.Cells[At(m, 1, 1)] = new Cell(CellKind.Out, Index: 1);
            Paint(b, m);
            b.Cells[At(m, 3)] = new Cell(CellKind.In, Index: 0);
            b.Cells[At(m, 0)] = new Cell(CellKind.Out, Index: 0);
            var o = Run(b, 2, 2, true, false);
            var p = Run(b, 2, 2, false, true);
            var q = Run(b, 2, 2, true, true);
            failed += Check("a bridge keeps the signal over it apart from the one under it", o[0] && !o[1] && !p[0] && p[1] && q[0] && q[1]);
            failed += Check("a bridge end touches nothing on its other sides", b.Compile(2, 2).Netlist.Shorts() == 0 && !b.Connects(At(m, 4), 3));
            failed += Check("a bridge doesn't fit where its ends would cover a terminal", !b.CanPlaceBridge(At(m, 4, 4, 4), 1) && b.CanPlaceBridge(At(m, 0, 0, 0), 1));
            b.Remove(At(m, 1));
            failed += Check("removing one end of a bridge removes both", b.Cells.Values.All(c => c.Kind != CellKind.Bridge));
        }

        // a clock: off for a half period, then on for one, and a NOT one step behind it
        {
            var b = new Board(0, 0, infinite: true);
            var g = new Hex(0, 0);
            b.Cells[g] = new Cell(CellKind.Gate);
            b.Cells[At(g, 3)] = new Cell(CellKind.Clock, Index: 1);   // half period 2, touching paint on A and B
            Paint(b, At(g, 4), At(g, 2));
            b.Cells[At(g, 0)] = new Cell(CellKind.Out, Index: 0);
            b.Cells[At(g, 3, 3, 3)] = new Cell(CellKind.Out, Index: 1);
            Paint(b, At(g, 3, 3));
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

        // a gate's pins, and a chip's, face hexes that don't touch each other, so paint can reach each on its own
        {
            bool ok = true;
            for (int rot = 0; rot < 6; rot++)
                for (int p = 0; p < 3; p++)
                    for (int q = p + 1; q < 3; q++)
                        ok &= Distance(At(new Hex(0, 0), GatePins.Side(p, rot)), At(new Hex(0, 0), GatePins.Side(q, rot))) == 2;
            failed += Check("a gate's pins are a side apart", ok);
        }
        return failed;
    }

    static int Distance(Hex a, Hex b) => (Math.Abs(a.Q - b.Q) + Math.Abs(a.R - b.R) + Math.Abs(a.Q + a.R - b.Q - b.R)) / 2;

    // ------------------------------------------------------------------ blueprints and chips

    /// <summary>Whether the circuit on b gives f(inputs) for every combination of its n inputs, each from reset.</summary>
    static bool Table(Board b, int nIn, int nOut, Func<bool[], bool[]> f, int firstIn = 0, int firstOut = 0)
    {
        var nl = b.Compile(firstIn + nIn, firstOut + nOut).Netlist;
        if (nl.Shorts() > 0) return false;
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

    /// <summary>NOT: the input touches paint on the gate's A and B sides; Q touches the output.</summary>
    static Board NotBoard()
    {
        var b = new Board(0, 0, infinite: true);
        var g = new Hex(0, 0);
        b.Cells[g] = new Cell(CellKind.Gate);
        Paint(b, At(g, 4), At(g, 2));
        b.Cells[At(g, 3)] = new Cell(CellKind.In, Index: 0);
        b.Cells[At(g, 0)] = new Cell(CellKind.Out, Index: 0);
        return b;
    }

    /// <summary>
    /// Two gates, pin to pin: g0 = NOR(I0, I1) and O0 = NOR(g0, I2), so O0 is (I0 or I1) and not I2. g0's Q
    /// touches g1's A directly.
    /// </summary>
    static Board PairBoard()
    {
        var b = new Board(0, 0, infinite: true);
        var g0 = new Hex(0, 0);
        var g1 = At(g0, 0);
        b.Cells[g0] = new Cell(CellKind.Gate);
        b.Cells[g1] = new Cell(CellKind.Gate, Rot: 5);           // A on its NW side, facing g0's Q; B on S; Q on NE
        b.Cells[At(g0, 4)] = new Cell(CellKind.In, Index: 0);
        b.Cells[At(g0, 2)] = new Cell(CellKind.In, Index: 1);
        b.Cells[At(g1, 1)] = new Cell(CellKind.In, Index: 2);
        b.Cells[At(g1, 5)] = new Cell(CellKind.Out, Index: 0);
        return b;
    }

    /// <summary>A board with just the chip (turned rot) and a terminal in front of each of its pins.</summary>
    static Board ChipBoard(ChipDef d, int rot, out bool pinsApart)
    {
        var b = new Board(0, 0, infinite: true);
        var at = new Hex(2, -1);
        b.PlaceChip(at, d, rot);
        for (int i = 0; i < d.Inputs.Count; i++)
        {
            var (j, s) = ChipLayout.InputPin(d, rot, i);
            b.Cells[ChipLayout.Part(at, rot, j).Neighbor(s)] = new Cell(CellKind.In, Index: i);
        }
        for (int o = 0; o < d.Outputs.Count; o++)
        {
            var (j, s) = ChipLayout.OutputPin(d, rot, o);
            b.Cells[ChipLayout.Part(at, rot, j).Neighbor(s)] = new Cell(CellKind.Out, Index: o);
        }
        // every pin faces a hex of its own, off the chip, and no two of those touch
        var fronts = b.Cells.Where(kv => kv.Value.Kind is CellKind.In or CellKind.Out).Select(kv => kv.Key).ToList();
        pinsApart = b.Cells.Count == ChipLayout.Parts(d) + d.Inputs.Count + d.Outputs.Count
                    && fronts.All(x => fronts.All(y => x == y || Distance(x, y) >= 2));
        return b;
    }

    static string Name(Cell c) => (c.Kind == CellKind.In ? "I" : "O") + c.Index;

    static readonly Func<bool[], bool[]> NotF = x => [!x[0]];
    static readonly Func<bool[], bool[]> Gate = x => [!(x[0] || x[1])];
    static readonly Func<bool[], bool[]> Pair = x => [(x[0] || x[1]) && !x[2]];

    /// <summary>One gate with its pins on terminals: O0 = NOR(I0, I1).</summary>
    static Board GateBoard()
    {
        var b = new Board(0, 0, infinite: true);
        var g = new Hex(0, 0);
        b.Cells[g] = new Cell(CellKind.Gate);
        b.Cells[At(g, 4)] = new Cell(CellKind.In, Index: 0);
        b.Cells[At(g, 2)] = new Cell(CellKind.In, Index: 1);
        b.Cells[At(g, 0)] = new Cell(CellKind.Out, Index: 0);
        return b;
    }

    static int BlueprintTests()
    {
        int failed = 0;

        // copy a NOT and paste it beside itself: both work, and the copy's terminals get numbers of their own
        {
            var b = NotBoard();
            var bp = Blueprint.Capture(b, b.Cells.Keys)!;
            failed += Check("a blueprint copies cells", bp.Cells.Count == 5 && bp.GateCount == 1 && Table(Pasted(bp), 1, 1, NotF));
            var at = new Hex(6, -3);
            failed += Check("a paste over cells it can't replace is blocked", bp.FitAt(b, new Hex(0, 0), sandbox: true) == Blueprint.Fit.Blocked);
            bool fits = bp.FitAt(b, at, sandbox: true) == Blueprint.Fit.Fits;
            bp.PasteInto(b, at, sandbox: true);
            failed += Check("a pasted copy works, its terminals numbered after the board's",
                fits && b.Cells.Count == 10 && Table(b, 1, 1, NotF) && Table(b, 1, 1, NotF, firstIn: 1, firstOut: 1));

            // paint under the paste is replaced
            var c = new Board(0, 0, infinite: true);
            var bp0 = Blueprint.Capture(NotBoard(), NotBoard().Cells.Keys)!;
            var rel = bp0.Cells.Keys.First(h => bp0.Cells[h].Kind == CellKind.Gate);
            Paint(c, new Hex(0, 0));
            bool warn = bp0.FitAt(c, new Hex(0, 0) - rel, sandbox: true) == Blueprint.Fit.ReplacesPaint;
            bp0.PasteInto(c, new Hex(0, 0) - rel, sandbox: true);
            failed += Check("pasting over paint replaces it", warn && c.Get(new Hex(0, 0))!.Kind == CellKind.Gate && Table(c, 1, 1, NotF));
        }

        // turned by each of the six steps, a blueprint still works
        {
            var bp = Blueprint.Capture(PairBoard(), PairBoard().Cells.Keys)!;
            bool ok = true;
            for (int r = 0; r < 6; r++) ok &= Table(Pasted(bp.Rotated(r)), 3, 1, Pair);
            ok &= bp.Rotated(6).Cells.All(kv => bp.Cells.TryGetValue(kv.Key, out var c) && c == kv.Value);
            failed += Check("a blueprint works turned any way, and six turns bring it back", ok);
        }

        // a bridge turns with its blueprint
        {
            var src = new Board(0, 0, infinite: true);
            src.PlaceBridge(new Hex(0, 0), 0);
            src.Cells[At(new Hex(0, 0), 3, 3)] = new Cell(CellKind.In, Index: 0);
            src.Cells[At(new Hex(0, 0), 0, 0)] = new Cell(CellKind.Out, Index: 0);
            var bp = Blueprint.Capture(src, src.Cells.Keys)!;
            bool ok = true;
            for (int r = 0; r < 6; r++) ok &= Table(Pasted(bp.Rotated(r)), 1, 1, x => [x[0]]);
            var half = Blueprint.Capture(src, [At(new Hex(0, 0), 3)]);
            failed += Check("a bridge is copied only whole, and works turned any way", ok && half is null);
        }

        // in a level, terminals are left out and chips refused
        {
            var lvl = new Board(14, 11);
            var bp = Blueprint.Capture(GateBoard(), GateBoard().Cells.Keys)!;
            var at = Hex.FromOffset(6, 5);
            bool fits = bp.FitAt(lvl, at, sandbox: false) == Blueprint.Fit.Fits;
            bp.PasteInto(lvl, at, sandbox: false);
            bool gateOnly = lvl.Cells.Count == 1 && lvl.Cells.Values.Single() is { Kind: CellKind.Gate };
            var (def, _) = Blueprint.Package(GateBoard(), GateBoard().Cells.Keys, Name);
            var withChip = Blueprint.Capture(ChipBoard(def!, 0, out _), ChipBoard(def!, 0, out _).Cells.Keys)!;
            failed += Check("in a level, a paste leaves out terminals and can't hold chips",
                fits && gateOnly && withChip.FitAt(lvl, at, sandbox: false) == Blueprint.Fit.Blocked);
        }

        // a level's locked terminals are never copied, and a selection without a whole chip leaves the chip out
        {
            var lv = Levels.All()[0];
            var b = lv.NewBoard();
            failed += Check("a level's terminals aren't copied", Blueprint.Capture(b, b.Cells.Keys) is null);
            var (def, _) = Blueprint.Package(PairBoard(), PairBoard().Cells.Keys, Name);
            var cb = ChipBoard(def!, 0, out _);
            var part1 = cb.Cells.First(kv => kv.Value is { Kind: CellKind.Chip, Index: 1 }).Key;
            Paint(cb, At(part1, 2));
            var bp = Blueprint.Capture(cb, [part1, At(part1, 2)]);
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
        failed += Check("the one-gate and pair boards work", Table(GateBoard(), 2, 1, Gate) && Table(PairBoard(), 3, 1, Pair));

        var (nand, err) = Blueprint.Package(GateBoard(), GateBoard().Cells.Keys, Name);
        failed += Check("a selection with terminals packages into a chip",
            nand is not null && err is null && nand.Inputs.SequenceEqual(["I0", "I1"]) && nand.Outputs.SequenceEqual(["O0"]) && nand.GateCount == 1);
        if (nand is null) return failed + 1;
        nand.Name = "NOR";

        var noOut = new Board(0, 0, infinite: true);
        noOut.Cells[new Hex(0, 0)] = new Cell(CellKind.Gate);
        failed += Check("a chip needs output terminals", Blueprint.Package(noOut, noOut.Cells.Keys, Name).Def is null);

        {
            bool ok = true, apart = true;
            for (int r = 0; r < 6; r++)
            {
                var b = ChipBoard(nand, r, out bool a);
                apart &= a;
                ok &= Table(b, 2, 1, Gate);
            }
            failed += Check("a chip works like its circuit turned any way, its pins a side apart", ok && apart && ChipLayout.Parts(nand) == 3);
        }

        var (pair, _) = Blueprint.Package(PairBoard(), PairBoard().Cells.Keys, Name);
        pair!.Name = "PAIR";
        {
            bool ok = true, apart = true;
            for (int r = 0; r < 6; r++)
            {
                var b = ChipBoard(pair, r, out bool a);
                apart &= a;
                ok &= Table(b, 3, 1, Pair);
            }
            failed += Check("a five-hex chip works, each pin facing a hex of its own", ok && apart && ChipLayout.Parts(pair) == 5);
        }

        // a chip touches the board only at its pins, and goes only on bare hexes or paint
        {
            var b = new Board(0, 0, infinite: true);
            var at = new Hex(0, 0);
            b.PlaceChip(at, nand, 0);
            b.Cells[At(at, 4)] = new Cell(CellKind.In, Index: 0);     // N of part 0: no pin
            b.Cells[At(at, 3)] = new Cell(CellKind.In, Index: 1);     // NW of part 0: input 0
            failed += Check("a chip connects only on its pins", !b.Connects(at, 4) && b.Connects(at, 3));
            b.Remove(ChipLayout.Part(at, 0, 1));
            failed += Check("erasing any part of a chip erases all of it", b.Cells.Values.All(c => c.Kind == CellKind.In));
            failed += Check("a chip can't go on a gate", !NotBoard().CanPlaceChip(new Hex(0, 0), nand, 0));
        }

        // a chip made from a board with a chip on it: the inner one is flattened in
        ChipDef? nested;
        {
            var b = ChipBoard(nand, 1, out _);
            (nested, _) = Blueprint.Package(b, b.Cells.Keys, Name);
            failed += Check("a chip of a chip works", nested is not null && nested.GateCount == 1 && Table(ChipBoard(nested, 3, out _), 2, 1, Gate));
        }

        // a blueprint of a placed chip pastes a working chip
        {
            var src = ChipBoard(pair, 4, out _);
            var bp = Blueprint.Capture(src, src.Cells.Keys)!;
            var b = Pasted(bp.Rotated(2));
            failed += Check("a blueprint with a chip in it pastes a working chip", bp.ChipCount == 1 && Table(b, 3, 1, Pair));
        }

        // a clock inside a chip keeps running
        {
            var b = new Board(0, 0, infinite: true);
            var clk = new Hex(0, 0);
            b.Cells[clk] = new Cell(CellKind.Clock, Index: 1);
            b.Cells[At(clk, 0)] = new Cell(CellKind.Out, Index: 0);
            var (def, e) = Blueprint.Package(b, b.Cells.Keys, Name);
            failed += Check("a chip with no gates is refused", def is null && e is not null);
            b.Cells[At(clk, 4, 4)] = new Cell(CellKind.Gate);   // a gate nearby, so there's something to package
            (def, _) = Blueprint.Package(b, b.Cells.Keys, Name);
            var sim = new Simulator(ChipBoard(def!, 0, out _).Compile(0, 1).Netlist);
            string wave = "";
            for (int i = 0; i < 8; i++) { sim.Step([]); wave += sim.Output(0) ? "1" : "0"; }
            failed += Check("a clock inside a chip keeps time", wave == "01100110");
        }

        // save and reload: boards, blueprints and the chips menu keep their chips
        {
            var save = new SaveData();
            save.AddChip(nand);
            save.AddChip(pair);
            var unused = new ChipDef { Name = "GONE" };
            save.Register(unused);
            var board = ChipBoard(nand, 2, out _);
            save.Store(save.For("sandbox"), board);
            var src = ChipBoard(nested!, 5, out _);
            save.AddBlueprint(new Blueprint { Name = "BP", Cells = Blueprint.Capture(src, src.Cells.Keys)!.Cells });
            save.Chips.Remove(pair.Id);   // dropped from the menu, used nowhere
            var back = SaveData.FromJson(save.ToJson());

            var b = new Board(0, 0, infinite: true);
            back.LoadInto(back.For("sandbox"), b);
            var bp = back.LoadBlueprint(back.Blueprints.Single());
            failed += Check("chips survive saving and loading",
                back.ChipMenu.Select(d => d.Name).SequenceEqual(["NOR"]) && b.ChipCount == 1 && Table(b, 2, 1, Gate)
                && bp.ChipCount == 1 && Table(Pasted(bp), 2, 1, Gate));
            failed += Check("unused chip definitions aren't kept", back.ChipDefs.Count == 2 && back.Def(unused.Id) is null && back.Def(pair.Id) is null);
            failed += Check("replacing a chip by name keeps one menu entry", !back.AddChip(new ChipDef { Name = "X" }) && back.AddChip(new ChipDef { Name = "X" }) && back.ChipMenu.Count == 2);
        }
        return failed;
    }

    static int SandboxSaveTests()
    {
        int failed = 0;
        var (nand, _) = Blueprint.Package(GateBoard(), GateBoard().Cells.Keys, Name);
        nand!.Name = "NOR";

        // a sandbox board with a chip, a clock, a gate, paint, a bridge and terminals
        var b = ChipBoard(nand, 3, out _);
        var clk = new Hex(-6, 6);
        b.Cells[clk] = new Cell(CellKind.Clock, Index: 2);
        Paint(b, At(clk, 0));
        b.Cells[At(clk, 0, 0)] = new Cell(CellKind.Gate, Rot: 4);
        b.PlaceBridge(At(clk, 1, 1, 1), 2);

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
            && c.Chip?.Id == kv.Value.Chip?.Id);
        failed += Check("a named save keeps every cell, clocks, bridges and chips included",
            same && entry.Saved == when && entry.ChipCount == 1 && back.ChipDefs.Count == 1 && Table(loaded, 2, 1, Gate));
        var parts = loaded.Cells.Values.Where(c => c.Kind == CellKind.Chip).Select(c => c.Chip).Distinct().Count();
        failed += Check("a loaded chip's parts share one definition", parts == 1);

        back.SandboxSaves.RemoveAt(0);
        failed += Check("deleting the last save that uses a chip drops its definition", SaveData.FromJson(back.ToJson()).ChipDefs.Count == 0);
        return failed;
    }

    static bool Vector2Near(System.Numerics.Vector2 a, System.Numerics.Vector2 b) => (a - b).Length() < 1e-4f;
}
