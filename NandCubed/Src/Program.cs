using Gate.Rendering;
using NandCubed;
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
options.Title = "NAND\u00b3 - logic in colour";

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
    // A solution is a list of parts and outputs:
    //   "NAME nand X"     a NAND fed X ("NAME nand" alone: nothing on its input, so it's always white); its output is NAME
    //   "NAME mix R G B"  a MIX fed R, G and B (- for nothing); its output is NAME
    //   "NAME split X"    a SPLIT fed X; its outputs are NAME.r, NAME.g and NAME.b
    //   "oN=X"            output N is X
    // X is iN (an input) or a part's output. A net has one driver: there's no way to join two outputs, because on the
    // board that would be a short circuit. The building blocks below write the common circuits.
    static readonly Dictionary<string, string[]> Solutions = new()
    {
        // ---- black and white
        ["wire"] = ["o0=i0"],
        ["not"] = [.. Not("g", "i0"), "o0=g"],
        ["nand"] = [.. N("g", "i0", "i1"), "o0=g"],
        ["and"] = [.. N("g", "i0", "i1"), .. Not("h", "g"), "o0=h"],
        ["notall"] = [.. N3("g", "i0", "i1", "i2"), "o0=g"],
        ["or"] = [.. Not("ga", "i0"), .. Not("gb", "i1"), .. N("g", "ga", "gb"), "o0=g"],
        ["nor"] = [.. Not("ga", "i0"), .. Not("gb", "i1"), .. N("g", "ga", "gb"), .. Not("h", "g"), "o0=h"],
        ["xor"] = [.. Xor("g", "i0", "i1"), "o0=g"],

        // ---- colour
        ["split"] = ["s split i0", "o0=s.r", "o1=s.g", "o2=s.b"],
        ["mix"] = ["m mix i0 i1 i2", "o0=m"],
        // each MIX input lets only its own colour through
        ["red"] = ["m mix i0 - -", "o0=m"],
        ["swap"] = ["s split i0", "m mix s.b i0 s.r", "o0=m"],
        ["turn"] = ["s split i0", "m mix s.b s.r s.g", "o0=m"],
        ["white"] = [.. Not("n", "i0"), .. Not("w", "n"), "o0=w"],
        ["opposite"] = [.. Opposite("x", "i0"), "o0=x"],
        // NAND of the opposite is black only when the opposite is white
        ["any"] = [.. Opposite("x", "i0"), .. Not("a", "x"), "o0=a"],

        // ---- spotting colours
        // red and green from X itself, blue from NOT X: that's white only when X is yellow (NOT X is then white)
        ["yellow"] = [.. Not("n", "i0"), "m mix i0 i0 n", .. Not("a", "m"), .. Not("y", "a"), "o0=y"],
        // each light alone, from X for its own colour and NOT the others, then OR of the three
        ["primary"] = [.. Nots("x", "i0"), "tr_m mix i0 x.ng x.nb", "tg_m mix x.nr i0 x.nb", "tb_m mix x.nr x.ng i0",
                       .. Not("tr", "tr_m"), .. Not("tg", "tg_m"), .. Not("tb", "tb_m"), .. N3("o", "tr", "tg", "tb"), "o0=o"],
        // not white, and not black (NAND of the three NOTs), then NAND of those
        ["grey"] = [.. Not("nw", "i0"), .. Nots("x", "i0"), .. N3("nk", "x.nr", "x.ng", "x.nb"), "g_m mix nw nk nk", .. Not("g", "g_m"), "o0=g"],
        // a white constant fills the third MIX input: NOT (red and green), NOT (green and blue), NOT (red and blue), then OR
        ["most"] = [.. Most("m", "i0"), "o0=m"],
        ["mixed"] = [.. Nots("x", "i0"), "ty_m mix i0 i0 x.nb", "tm_m mix i0 x.ng i0", "tc_m mix x.nr i0 i0",
                     .. Not("ty", "ty_m"), .. Not("tm", "tm_m"), .. Not("tc", "tc_m"), .. N3("o", "ty", "tm", "tc"), "o0=o"],
        // one light alone, or white
        ["odd"] = [.. Nots("x", "i0"), "tr_m mix i0 x.ng x.nb", "tg_m mix x.nr i0 x.nb", "tb_m mix x.nr x.ng i0",
                   .. Not("tr", "tr_m"), .. Not("tg", "tg_m"), .. Not("tb", "tb_m"), .. N3("u", "tr", "tg", "tb"),
                   .. Not("nu", "u"), .. Not("nw", "i0"), .. N("o", "nu", "nw"), "o0=o"],
        // a FULL ADDER on the three lights
        ["bright"] = ["s split i0", .. Full("f", "s.r", "s.g", "s.b"), "o0=f_c", "o1=f_s"],
        ["sort"] = [.. Nots("x", "i0"), .. N3("any", "x.nr", "x.ng", "x.nb"), .. Most("m", "i0"), .. Not("nw", "i0"), .. Not("w", "nw"),
                    "o mix any m w", "o0=o"],

        // ---- colours as numbers
        ["double"] = ["s split i0", "m mix s.g s.b -", "o0=m"],
        ["half"] = ["s split i0", "m mix - s.r s.g", "o0=m"],
        // NAND's INCREMENT on the three bits
        ["next"] = ["s split i0", .. Not("g0", "s.b"), .. Xor("ga", "s.g", "s.b"), .. Xor("gb", "s.r", "ga_n"), .. Not("g2", "gb"),
                    "o mix g2 ga g0", "o0=o"],
        // blue flips; green is NOT (green XOR blue); red flips unless green or blue is on
        ["prev"] = ["s split i0", .. Not("nb", "s.b"), .. Xor("x1", "s.g", "s.b"), .. Not("g1", "x1"), .. Not("ng", "s.g"),
                    .. N("gb", "ng", "nb"), .. Xor("x2", "s.r", "gb"), .. Not("g2", "x2"), "o mix g2 g1 nb", "o0=o"],
        // NAND's NEGATE (found by its --pars); blue stays as it is, straight from X
        ["neg"] = ["s split i0", .. FromNand(["g0 A=i1 B=i1", "g1 A=i2 B=g0", "g2 A=i2 B=i2", "g3 A=i1 B=g2", "g4 A=g2 B=g3", "g5 A=i0 B=g4",
                                              "g6 A=g4 B=g5", "g7 A=i0 B=g5", "g8 A=g1 B=g3", "g9 A=g6 B=g7"], "s.r", "s.g", "s.b"),
                   "o mix g9 g8 i0", "o0=o"],
        // each lamp: a MIX taking each colour from X (on) or its opposite (off), white only for its own number
        ["lamps"] = [.. Opposite("x", "i0"), .. Lamp("y0", "x", "x", "x"), .. Lamp("y1", "x", "x", "i0"), .. Lamp("y2", "x", "i0", "x"),
                     .. Lamp("y3", "x", "i0", "i0"), .. Lamp("y4", "i0", "x", "x"), .. Lamp("y5", "i0", "x", "i0"), .. Lamp("y6", "i0", "i0", "x"),
                     .. Lamp("y7", "i0", "i0", "i0"), "o0=y0", "o1=y1", "o2=y2", "o3=y3", "o4=y4", "o5=y5", "o6=y6", "o7=y7"],
        // NOT (A's colour and not S), NOT (B's colour and S), then NAND of those, for each colour
        ["pick"] = [.. Not("ns", "i0"),
                    "xr_m mix i1 ns ns", "xg_m mix ns i1 ns", "xb_m mix ns ns i1", .. Not("xr", "xr_m"), .. Not("xg", "xg_m"), .. Not("xb", "xb_m"),
                    "yr_m mix i2 i0 i0", "yg_m mix i0 i2 i0", "yb_m mix i0 i0 i2", .. Not("yr", "yr_m"), .. Not("yg", "yg_m"), .. Not("yb", "yb_m"),
                    .. N("r", "xr", "yr"), .. N("g", "xg", "yg"), .. N("b", "xb", "yb"), "o mix r g b", "o0=o"],
        // a half adder, a FULL ADDER, and the top bit's XORs
        ["add"] = ["a split i0", "b split i1", .. Half("h", "a.b", "b.b"), .. Full("f", "a.g", "b.g", "h_c"),
                   .. Xor("x", "a.r", "b.r"), .. Xor("y", "x", "f_c"), "o mix y f_s h", "o0=o"],

        // ---- memory: NAND's circuits, each two-input NAND a MIX and a NAND
        ["sticky"] = [.. Not("gna", "i0"), .. Not("gnc", "i1"), .. N("gq", "gna", "gb"), .. N("gb", "gq", "gnc"), "o0=gq"],
        ["latch"] = [.. Not("gnr", "i1"), .. N("gs", "i0", "gnr"), .. N("gq", "gs", "gb"), .. N("gb", "gq", "gnr"), "o0=gq"],
        ["hold"] = [.. Latch("g", "i0", "i1"), "o0=g"],
        ["rw"] = [.. Latch("g", "i0", "i1"), .. N("gr", "g", "i2"), .. Not("go", "gr"), "o0=go"],
        // a HOLD for each colour, its first MIX taking that colour straight from D
        ["holdc"] = [.. LatchC("r", "i0", "i1", 0), .. LatchC("g", "i0", "i1", 1), .. LatchC("b", "i0", "i1", 2), "o mix r g b", "o0=o"],
        ["order"] = [.. Not("gna", "i0"), .. Not("gnl", "i2"), .. N("ga", "gna", "gab"), .. N("gab", "ga", "gnl"), .. N("gc", "i1", "ga"),
                     .. N("gq", "gc", "gqb"), .. N("gqb", "gq", "gnl"), "o0=gq"],
        ["dff"] = [.. Not("gk", "i1"), .. Dff("g", "i0", "i1", "gk"), "o0=g_s"],
        ["toggle"] = [.. Not("gk", "i0"), .. Not("gr", "i1"), .. Bit("gq", "gq_s_b", "i0", "gk", "gr"), "o0=gq_s"],

        // ---- arithmetic
        ["halfadd"] = [.. Half("g", "i0", "i1"), "o0=g", "o1=g_c"],
        ["full"] = [.. Full("g", "i0", "i1", "i2"), "o0=g_s", "o1=g_c"],
        // NOT (colour and S) for each colour, then NOT
        ["switch"] = ["r_m mix i1 i0 i0", "g_m mix i0 i1 i0", "b_m mix i0 i0 i1", .. Not("nr", "r_m"), .. Not("ng", "g_m"), .. Not("nb", "b_m"),
                      .. Not("r", "nr"), .. Not("g", "ng"), .. Not("b", "nb"), "o mix r g b", "o0=o"],
        ["cmp"] = [.. Xor("g", "i0", "i1"), .. Not("gl", "g_y"), .. Not("gs", "g"), .. Not("gm", "g_x"), "o0=gl", "o1=gs", "o2=gm"],
        // green without red (2, 3) or red with blue (5, 7)
        ["prime"] = ["s split i0", .. Not("nr", "s.r"), "t_m mix nr i0 s.g", .. Not("t", "t_m"), "u_m mix i0 s.b i0", .. Not("u", "u_m"),
                     .. N("p", "t", "u"), "o0=p"],
        // blue stays; green is green XOR blue; red flips when green is on without blue
        ["times3"] = ["s split i0", .. Xor("x", "s.g", "s.b"), .. Not("nb", "s.b"), "t_m mix s.g i0 nb", .. Not("t", "t_m"),
                      .. Xor("y", "s.r", "t"), .. Not("r", "y"), "o mix r x i0", "o0=o"],
        ["fsub"] = [.. FSub("g", "i0", "i1", "i2"), "o0=gb", "o1=gc"],
        // a half subtractor, then two FULL SUBTRACTORs, each taking the borrow from the one before
        ["sub"] = ["a split i0", "b split i1", .. Xor("h", "a.b", "b.b"), .. Not("hb", "h_y"), .. FSub("f", "a.g", "b.g", "hb"),
                   .. FSub("e", "a.r", "b.r", "fc"), "o mix eb fb h", "o0=o", "o1=ec"],

        // ---- clockwork
        ["pstream"] = [.. Not("gk", "i1"), .. Not("gr", "i2"), .. Xor("gx", "i0", "gq_s"), .. Bit("gq", "gx", "i1", "gk", "gr"), "o0=gq_s"],
        // all the bits share the clock, so RESET reaches each; bit n flips when the bits below it are all on
        ["count2"] = [.. Counter("q", 2, "i0", "i1"), "o0=q1_s", "o1=q0_s"],
        // a COUNTER through 0 red, 1 yellow, 2 green, 3 yellow: red unless Q1 is on without Q0, green unless both are off
        ["lights"] = [.. Counter("q", 2, "i0", "i1"), .. N("r", "q1_s", "q0_s_b"), .. N("g", "q1_s_b", "q0_s_b"), "o mix r g -", "o0=o"],
        ["down2"] = [.. Not("gk", "i0"), .. Not("gr", "i1"), .. Bit("q0", "q0_s_b", "i0", "gk", "gr"), .. Xor("x1", "q1_s", "q0_s_b"),
                     .. Bit("q1", "x1", "i0", "gk", "gr"), "o0=q1_s", "o1=q0_s"],
        // a FLIP-FLOP for each colour, its first MIX taking that colour straight from D
        ["snapc"] = [.. Not("gk", "i1"), .. LatchC("rm", "i0", "gk", 0), .. Latch("rs", "rm", "i1"), .. LatchC("gm", "i0", "gk", 1), .. Latch("gs", "gm", "i1"),
                     .. LatchC("bm", "i0", "gk", 2), .. Latch("bs", "bm", "i1"), "o mix rs gs bs", "o0=o"],
        ["shift2"] = [.. Not("gk", "i1"), .. Dff("ga", "i0", "i1", "gk"), .. Dff("gb", "ga_s", "i1", "gk"), "o0=ga_s", "o1=gb_s"],
        ["pause"] = [.. Not("gk", "i1"), .. Not("gr", "i2"), .. Xor("x0", "q0_s", "i0"), .. Bit("q0", "x0", "i1", "gk", "gr"), .. Not("c", "x0_n"),
                     .. Xor("x1", "q1_s", "c"), .. Bit("q1", "x1", "i1", "gk", "gr"), "o0=q1_s", "o1=q0_s"],
        ["count3"] = [.. Counter("q", 3, "i0", "i1"), "o mix q2_s q1_s q0_s", "o0=o"],

        // ---- machines
        // an XOR for each colour; SAME when none of them is on
        ["eq"] = ["a split i0", "b split i1", .. Xor("xr", "a.r", "b.r"), .. Xor("xg", "a.g", "b.g"), .. Xor("xb", "a.b", "b.b"),
                  .. Not("nr", "xr"), .. Not("ng", "xg"), .. Not("nb", "xb"), .. N3("n", "nr", "ng", "nb"), .. Not("e", "n"), "o0=e"],
        // NAND's GREATER on the low two bits, then the top bit in front of it
        ["gt"] = ["a split i0", "b split i1",
                  .. N("gan", "a.g", "b.g"), .. N("gax", "a.g", "gan"), .. N("gay", "b.g", "gan"), .. N("gbn", "a.b", "b.b"), .. N("gbx", "a.b", "gbn"),
                  .. Not("gt", "gbx"), .. N("gu", "gay", "gt"), .. N("g", "gax", "gu"),
                  .. N("c1", "a.r", "b.r"), .. N("cx", "a.r", "c1"), .. N("cy", "b.r", "c1"), .. N("cu", "cy", "g"), .. N("o", "cx", "cu"), "o0=o"],
        // B XOR SUB, added to A with SUB as the carry in
        ["addsub"] = ["a split i1", "b split i2", .. Xor("br", "b.r", "i0"), .. Xor("bg", "b.g", "i0"), .. Xor("bb", "b.b", "i0"),
                      .. Full("f0", "a.b", "bb", "i0"), .. Full("f1", "a.g", "bg", "f0_c"), .. Xor("x", "a.r", "br"), .. Xor("y", "x", "f1_c"),
                      "o mix y f1_s f0_s", "o0=o"],
        // a half adder, then five FULL ADDERs, each taking the carry from the one before
        ["add6"] = ["ah split i0", "al split i1", "bh split i2", "bl split i3", .. Half("h", "al.b", "bl.b"), .. Full("f1", "al.g", "bl.g", "h_c"),
                    .. Full("f2", "al.r", "bl.r", "f1_c"), .. Full("f3", "ah.b", "bh.b", "f2_c"), .. Full("f4", "ah.g", "bh.g", "f3_c"),
                    .. Full("f5", "ah.r", "bh.r", "f4_c"), "sl mix f2_s f1_s h", "sh mix f5_s f4_s f3_s", "o0=f5_c", "o1=sh", "o2=sl"],
        // a COUNTER, with G0 = Q1 XOR Q0
        ["gray"] = [.. Counter("q", 2, "i0", "i1"), .. Xor("x", "q1_s", "q0_s"), "o0=q1_s", "o1=x"],
        // SELECTORs: blue picks from each pair, green between pairs of pairs, red between the halves
        ["mux8"] = ["s split i0", .. Not("nr", "s.r"), .. Not("ng", "s.g"), .. Not("nb", "s.b"),
                    .. Mux("ma", "s.b", "nb", "i1", "i2"), .. Mux("mb", "s.b", "nb", "i3", "i4"), .. Mux("mc", "s.b", "nb", "i5", "i6"),
                    .. Mux("md", "s.b", "nb", "i7", "i8"), .. Mux("me", "s.g", "ng", "ma", "mb"), .. Mux("mf", "s.g", "ng", "mc", "md"),
                    .. Mux("mg", "s.r", "nr", "me", "mf"), "o0=mg"],
        ["count4"] = [.. Counter("q", 4, "i0", "i1"), "o0=q3_s", "o1=q2_s", "o2=q1_s", "o3=q0_s"],
        // Q takes Q + D: bit 0 is Q0 XOR D0, and each bit above adds the carry from the one below
        ["acc"] = ["d split i0", .. Not("gk", "i1"), .. Not("gr", "i2"),
                   .. Xor("x0", "q0_s", "d.b"), .. Bit("q0", "x0", "i1", "gk", "gr"), .. Not("c0", "x0_n"),
                   .. Xor("y1", "q1_s", "d.g"), .. Xor("x1", "y1", "c0"), .. Bit("q1", "x1", "i1", "gk", "gr"), .. N("c1", "y1_n", "x1_n"),
                   .. Xor("y2", "q2_s", "d.r"), .. Xor("x2", "y2", "c1"), .. Bit("q2", "x2", "i1", "gk", "gr"), "o mix q2_s q1_s q0_s", "o0=o"],
    };

    /// <summary>A level's reference solution (for <see cref="Showcase"/>).</summary>
    internal static string[] SolutionFor(string id) => Solutions[id];

    // ------------------------------------------------------------------ building blocks

    static string[] Not(string g, string a) => [$"{g} nand {a}"];

    /// <summary>NAND of two signals: a MIX (a on red, b on green and blue) and a NAND. On one signal, just a NAND.</summary>
    static string[] N(string g, string a, string b) => a == b ? Not(g, a) : [$"{g}_m mix {a} {b} {b}", $"{g} nand {g}_m"];

    static string[] N3(string g, string a, string b, string c) => [$"{g}_m mix {a} {b} {c}", $"{g} nand {g}_m"];

    /// <summary>A NAND-game circuit ("gK A=x B=y" lines, iN its inputs), each NAND made from a MIX and a NAND.</summary>
    static string[] FromNand(string[] lines, params string[] inputs)
    {
        string Map(string x) => x.StartsWith('i') && int.TryParse(x[1..], out int i) ? inputs[i] : x;
        var list = new List<string>();
        foreach (var line in lines)
        {
            var w = line.Split(' ');
            string? a = w.FirstOrDefault(x => x.StartsWith("A="))?[2..], b = w.FirstOrDefault(x => x.StartsWith("B="))?[2..];
            if (a is null || b is null) list.Add($"{w[0]} nand");   // an input with nothing on it reads 0: always white
            else list.AddRange(N(w[0], Map(a), Map(b)));
        }
        return [.. list];
    }

    /// <summary>The colour x split into p.nr, p.ng and p.nb, NOT each of its lights (white when that light is off).</summary>
    static string[] Nots(string p, string x) => [$"{p}_s split {x}", .. Not(p + ".nr", p + "_s.r"), .. Not(p + ".ng", p + "_s.g"), .. Not(p + ".nb", p + "_s.b")];

    /// <summary>OPPOSITE: the colour with every light x hasn't, on p.</summary>
    static string[] Opposite(string p, string x) => [.. Nots(p, x), $"{p} mix {p}.nr {p}.ng {p}.nb"];

    /// <summary>MOSTLY ON: white when x has at least two lights, on p. A white constant fills each MIX's third input.</summary>
    static string[] Most(string p, string x) =>
        [$"{p}_w nand", $"{p}_rg mix {x} {x} {p}_w", $"{p}_gb mix {p}_w {x} {x}", $"{p}_rb mix {x} {p}_w {x}",
         .. Not(p + "_a", p + "_rg"), .. Not(p + "_b", p + "_gb"), .. Not(p + "_c", p + "_rb"), .. N3(p, p + "_a", p + "_b", p + "_c")];

    /// <summary>A lamp: white when a MIX of r, g and b (each the colour or its opposite) is white, on p.</summary>
    static string[] Lamp(string p, string r, string g, string b) =>
        r == g && g == b ? [.. Not(p + "_n", r), .. Not(p, p + "_n")] : [$"{p}_m mix {r} {g} {b}", .. Not(p + "_n", p + "_m"), .. Not(p, p + "_n")];

    /// <summary>XOR on p. On the way: p_n = NAND(a, b), p_x = not (a and not b), p_y = not (b and not a).</summary>
    static string[] Xor(string p, string a, string b) => [.. N(p + "_n", a, b), .. N(p + "_x", a, p + "_n"), .. N(p + "_y", b, p + "_n"), .. N(p, p + "_x", p + "_y")];

    /// <summary>HALF ADDER: the sum (a xor b) on p, the carry on p_c.</summary>
    static string[] Half(string p, string a, string b) => [.. Xor(p, a, b), .. Not(p + "_c", p + "_n")];

    /// <summary>FULL ADDER: the sum of a, b and c on p_s, the carry on p_c.</summary>
    static string[] Full(string p, string a, string b, string c) =>
        [.. N(p + "_1", a, b), .. N(p + "_2", a, p + "_1"), .. N(p + "_3", b, p + "_1"), .. N(p + "_4", p + "_2", p + "_3"),
         .. N(p + "_5", p + "_4", c), .. N(p + "_6", p + "_4", p + "_5"), .. N(p + "_7", c, p + "_5"), .. N(p + "_s", p + "_6", p + "_7"),
         .. N(p + "_c", p + "_1", p + "_5")];

    /// <summary>FULL SUBTRACTOR: a - b - bin, the difference on pb and the borrow on pc.</summary>
    static string[] FSub(string p, string a, string b, string bin) => [.. Xor(p + "a", a, b), .. Xor(p + "b", p + "a", bin), .. N(p + "c", p + "a_y", p + "b_y")];

    /// <summary>SELECTOR: d0 while s is off, d1 while it's on, on p. ns is not s.</summary>
    static string[] Mux(string p, string s, string ns, string d0, string d1) => [.. N(p + "_x", d1, s), .. N(p + "_y", d0, ns), .. N(p, p + "_x", p + "_y")];

    /// <summary>HOLD: a latch whose Q (on p, its complement on p_b) copies d while en is on and keeps its value while en is off.</summary>
    static string[] Latch(string p, string d, string en) => [.. N(p + "_x", d, en), .. N(p + "_y", p + "_x", en), .. N(p + "_q", p + "_x", p + "_b"), .. N(p + "_b", p + "_y", p + "_q"), .. Alias(p, p + "_q")];

    /// <summary>
    /// <see cref="Latch"/> for one colour of the colour d (channel 0 red, 1 green, 2 blue): its first MIX takes that
    /// colour straight from d and en on the other two inputs, so d needs no SPLIT. Q is white while the colour is kept.
    /// </summary>
    static string[] LatchC(string p, string d, string en, int channel)
    {
        var ins = new[] { en, en, en };
        ins[channel] = d;
        return [$"{p}_x_m mix {ins[0]} {ins[1]} {ins[2]}", $"{p}_x nand {p}_x_m", .. N(p + "_y", p + "_x", en), .. N(p + "_q", p + "_x", p + "_b"),
                .. N(p + "_b", p + "_y", p + "_q"), .. Alias(p, p + "_q")];
    }

    /// <summary>
    /// A D flip-flop: Q (on p_s, its complement on p_s_b) takes d when clk turns on. nclk is not clk. A latch open
    /// while clk is off (the master) feeds one open while it's on (the slave).
    /// </summary>
    static string[] Dff(string p, string d, string clk, string nclk) => [.. Latch(p + "_m", d, nclk), .. Latch(p + "_s", p + "_m", clk)];

    /// <summary>A bit of a counter: a flip-flop that takes d when clk turns on, or 0 if RESET is on (nr is not RESET). Q on p_s, its complement on p_s_b.</summary>
    static string[] Bit(string p, string d, string clk, string nclk, string nr) =>
        [.. N(p + "_r", d, nr), .. LatchN(p + "_m", p + "_r", nclk), .. Latch(p + "_s", p + "_m", clk)];

    /// <summary>HOLD fed the complement of the bit to keep: the same four NANDs, the first two swapped.</summary>
    static string[] LatchN(string p, string dn, string en) =>
        [.. N(p + "_y", dn, en), .. N(p + "_x", p + "_y", en), .. N(p + "_q", p + "_x", p + "_b"), .. N(p + "_b", p + "_y", p + "_q"), .. Alias(p, p + "_q")];

    /// <summary>
    /// An n-bit counter on clk with RESET: bit k's Q on pk_s (and its complement on pk_s_b). Bit 0 flips each time;
    /// each bit above flips when the bits below it are all on.
    /// </summary>
    static string[] Counter(string p, int n, string clk, string reset)
    {
        var list = new List<string>();
        list.AddRange(Not(p + "k", clk));
        list.AddRange(Not(p + "r", reset));
        list.AddRange(Bit(p + "0", p + "0_s_b", clk, p + "k", p + "r"));
        string? carryN = null;   // NOT (the bits below are all on), for bits 2 and up
        for (int k = 1; k < n; k++)
        {
            string c = k == 1 ? p + "0_s" : p + "c" + k;
            if (k > 1) list.AddRange(Not(c, carryN!));
            list.AddRange(Xor(p + "x" + k, $"{p}{k}_s", c));
            carryN = p + "x" + k + "_n";
            list.AddRange(Bit(p + k, p + "x" + k, clk, p + "k", p + "r"));
        }
        return [.. list];
    }

    /// <summary>Another name for a signal (no part): "p = q".</summary>
    static string[] Alias(string p, string q) => [$"{p} = {q}"];

    // ------------------------------------------------------------------ the checks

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
            Netlist net;
            try { net = Build(level, spec); }
            catch (Exception e) { Console.WriteLine($"{level.Id,-8} FAIL {e.Message}"); failed++; continue; }
            var results = Verifier.Run(net, level, out int failures);
            int failsReversed = 0;
            if (level.Sequential) Verifier.Run(net, level, out failsReversed, reverse: true);
            bool ok = failures == 0 && failsReversed == 0 && net.Gates.Count <= level.Par;
            Console.WriteLine($"{level.Id,-8} {(ok ? "OK  " : "FAIL")} {results.Length - failures}/{results.Length} rows" +
                              (level.Sequential ? $" ({level.Tests.Count - failsReversed} settling the other way)" : "") +
                              $", {net.Gates.Count} parts (par {level.Par})" +
                              (failures > 0 ? "  " + string.Join(",", results.Select((r, i) => r == RowResult.Pass ? "" : $"row {i + 1} {r}").Where(x => x != "")) : ""));
            if (!ok) failed++;

            var b = level.NewBoard();
            for (int i = 0; i < level.Inputs.Length; i++)
                if (!b.InBounds(level.InputPos(i))) { Console.WriteLine($"{level.Id,-8} FAIL input {i} off the board"); failed++; }
            for (int o = 0; o < level.Outputs.Length; o++)
                if (!b.InBounds(level.OutputPos(o))) { Console.WriteLine($"{level.Id,-8} FAIL output {o} off the board"); failed++; }
            if (b.Cells.Count != level.Inputs.Length + level.Outputs.Length) { Console.WriteLine($"{level.Id,-8} FAIL terminals overlap"); failed++; }
            // a bit terminal only ever carries black or white
            bool bitsOk = level.Tests.All(t =>
                t.In.Select((v, i) => level.IsColourIn(i) || v is 0 or 7).All(x => x) &&
                t.Out.Select((v, o) => level.IsColourOut(o) || !t.Checks(o) || v is 0 or 7).All(x => x));
            if (!bitsOk) { Console.WriteLine($"{level.Id,-8} FAIL a bit terminal's test value is a colour"); failed++; }
        }
        failed += PartTests();
        failed += BoardTests();
        failed += BlueprintTests();
        failed += ChipTests();
        failed += SandboxSaveTests();
        Console.WriteLine(failed == 0 ? "All self-tests passed." : $"{failed} self-test(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Builds a netlist from a solution (see <see cref="Solutions"/>).</summary>
    internal static Netlist Build(Level level, string[] spec)
    {
        var alias = new Dictionary<string, string>();
        var parts = new List<(int Kind, string Name, string?[] Ins)>();
        var outputs = new string?[level.Outputs.Length];
        var defined = new HashSet<string>(Enumerable.Range(0, level.Inputs.Length).Select(i => $"i{i}"));
        foreach (var line in spec)
        {
            var w = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (w.Length == 3 && w[1] == "=") { alias[w[0]] = w[2]; continue; }
            if (w.Length == 1 && line.StartsWith('o') && line.Contains('='))
            {
                int eq = line.IndexOf('=');
                outputs[int.Parse(line[1..eq])] = line[(eq + 1)..];
                continue;
            }
            int kind = w[1] switch { "nand" => 0, "mix" => 1, "split" => 2, _ => throw new ArgumentException($"{line}: unknown part") };
            int nIn = Parts.Inputs(kind);
            var ins = new string?[nIn];
            for (int p = 0; p < nIn; p++) ins[p] = p + 2 < w.Length && w[p + 2] != "-" ? w[p + 2] : null;
            if (w.Length > 2 + nIn) throw new ArgumentException($"{line}: too many inputs");
            parts.Add((kind, w[0], ins));
            if (kind == 2) { defined.Add(w[0] + ".r"); defined.Add(w[0] + ".g"); defined.Add(w[0] + ".b"); }
            else defined.Add(w[0]);
        }

        string Resolve(string x)
        {
            for (int i = 0; i < 20 && alias.TryGetValue(x, out var y); i++) x = y;
            if (!defined.Contains(x)) throw new ArgumentException($"{x}: nothing drives it");
            return x;
        }
        var ids = new Dictionary<string, int>();
        int Id(string node)
        {
            if (!ids.TryGetValue(node, out int id)) ids[node] = id = ids.Count;
            return id;
        }
        var nl = new Netlist { InputNets = Enumerable.Range(0, level.Inputs.Length).Select(i => Id($"i{i}")).ToArray() };
        int unused = 0;
        foreach (var (kind, name, ins) in parts)
        {
            var pins = new List<int> { kind };
            foreach (var x in ins) pins.Add(x is null ? Id($"#none{unused++}") : Id(Resolve(x)));
            if (kind == 2) { pins.Add(Id(name + ".r")); pins.Add(Id(name + ".g")); pins.Add(Id(name + ".b")); }
            else pins.Add(Id(name));
            nl.Gates.Add([.. pins]);
        }
        nl.OutputNets = outputs.Select(o => o is null ? -1 : Id(Resolve(o))).ToArray();
        nl.NetCount = ids.Count;
        if (nl.Shorts() > 0) throw new ArgumentException("two parts drive one net");
        return nl;
    }

    static int Check(string name, bool ok)
    {
        Console.WriteLine($"board    {(ok ? "OK  " : "FAIL")} {name}");
        return ok ? 0 : 1;
    }

    static int[] Run(Board b, int nIn, int nOut, params int[] inputs)
    {
        var sim = new Simulator(b.Compile(nIn, nOut).Netlist);
        sim.Settle(inputs);
        return sim.Outputs();
    }

    /// <summary>What each part does, on every colour.</summary>
    static int PartTests()
    {
        int failed = 0;
        bool nand = true, mix = true, split = true;
        Span<int> o = stackalloc int[3];
        for (int x = 0; x < 8; x++)
        {
            Parts.Eval(0, [x, 0, 0], o);
            nand &= o[0] == (x == 7 ? 0 : 7);
            Parts.Eval(2, [x, 0, 0], o);
            split &= o[0] == ((x & 4) != 0 ? 7 : 0) && o[1] == ((x & 2) != 0 ? 7 : 0) && o[2] == ((x & 1) != 0 ? 7 : 0);
            for (int y = 0; y < 8; y++)
                for (int z = 0; z < 8; z++)
                {
                    Parts.Eval(1, [x, y, z], o);
                    mix &= o[0] == ((x & 4) | (y & 2) | (z & 1));
                }
        }
        failed += Check("NAND: black only for white", nand);
        failed += Check("MIX: each input passes only its own colour", mix);
        failed += Check("SPLIT: a white output for each colour in the input", split);
        failed += Check("pins on separate sides, inputs first",
            Enumerable.Range(0, 3).All(k => Enumerable.Range(0, 6).All(r => System.Numerics.BitOperations.PopCount((uint)Parts.PinSides(k, r)) == Parts.Pins(k))));
        failed += Check("a colour input steps through all eight colours", Enumerable.Range(0, 8).Select(i => Colours.Cycle[i]).Distinct().Count() == 8
            && Colours.Next(7, 1) == 0 && Colours.Next(0, -1) == 7);
        return failed;
    }

    static int BoardTests()
    {
        int failed = 0;

        // NOT: a NAND with its input (S side) linked to an input and its output (N side) linked to an output
        {
            var b = new Board(10, 10);
            var gate = Hex.FromOffset(4, 4);
            b.Cells[gate.Neighbor(1)] = new Cell(CellKind.In, Index: 0);
            b.Cells[gate] = new Cell(CellKind.Gate, 0, (int)PartKind.Nand);
            b.Cells[gate.Neighbor(4)] = new Cell(CellKind.Out, Index: 0);
            failed += Check("unlinked neighbours stay apart", Run(b, 1, 1, 0)[0] == 0);
            b.SetLink(gate, 1, true);
            b.SetLink(gate, 4, true);
            failed += Check("linked pins face their neighbours", Run(b, 1, 1, 0)[0] == 7 && Run(b, 1, 1, 7)[0] == 0 && Run(b, 1, 1, 6)[0] == 7);
            failed += Check("a part's sides without pins can't be linked", !b.CanLink(gate, 0) && !b.CanLink(gate, 3) && b.CanLink(gate, 1));

            // turned one step clockwise, the input faces SW and the output NE
            b.Remove(gate.Neighbor(1));
            b.Remove(gate.Neighbor(4));
            b.Put(gate, b.Cells[gate] with { Rot = 1 });
            b.Cells[gate.Neighbor(2)] = new Cell(CellKind.In, Index: 0);
            b.Cells[gate.Neighbor(5)] = new Cell(CellKind.Out, Index: 0);
            b.SetLink(gate, 2, true);
            b.SetLink(gate, 5, true);
            failed += Check("rotation moves the pins", Run(b, 1, 1, 7)[0] == 0 && Run(b, 1, 1, 0)[0] == 7);

            // a part put on a wire keeps the wire's links on its pins only
            var w = new Board(10, 10);
            var at = Hex.FromOffset(4, 4);
            w.Cells[at] = new Cell(CellKind.Wire);
            foreach (int s in new[] { 0, 1, 4 }) { w.Cells[at.Neighbor(s)] = new Cell(CellKind.Wire); w.SetLink(at, s, true); }
            w.Put(at, new Cell(CellKind.Gate, 0, (int)PartKind.Nand, Links: w.Cells[at].Links));
            failed += Check("a part dropped on a wire keeps only the links on its pins",
                w.Connects(at, 1) && w.Connects(at, 4) && !w.Get(at)!.Linked(0) && !w.Get(at.Neighbor(0))!.Linked(3));
        }

        // MIX and SPLIT on colours
        {
            var b = new Board(12, 12);
            var m = Hex.FromOffset(5, 6);
            b.Cells[m] = new Cell(CellKind.Gate, 0, (int)PartKind.Mix);
            b.Cells[m.Neighbor(2)] = new Cell(CellKind.In, Index: 0);   // R
            b.Cells[m.Neighbor(1)] = new Cell(CellKind.In, Index: 1);   // G
            b.Cells[m.Neighbor(0)] = new Cell(CellKind.In, Index: 2);   // B
            var sp = m.Neighbor(4);
            b.Cells[sp] = new Cell(CellKind.Gate, 0, (int)PartKind.Split);
            b.Cells[sp.Neighbor(3)] = new Cell(CellKind.Out, Index: 0);
            b.Cells[sp.Neighbor(4)] = new Cell(CellKind.Out, Index: 1);
            b.Cells[sp.Neighbor(5)] = new Cell(CellKind.Out, Index: 2);
            foreach (int s in new[] { 0, 1, 2, 4 }) b.SetLink(m, s, true);
            foreach (int s in new[] { 3, 4, 5 }) b.SetLink(sp, s, true);
            var o = Run(b, 3, 3, 3, 4, 7);   // cyan on R (no red), red on G (no green), white on B
            failed += Check("MIX takes each colour from its own input, and SPLIT takes it apart", o[0] == 0 && o[1] == 0 && o[2] == 7);
            o = Run(b, 3, 3, 4, 2, 1);
            failed += Check("red, green and blue make white", o.All(v => v == 7));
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
            var o = Run(b, 2, 2, 5, 2);
            failed += Check("crossing keeps signals apart", o[0] == 5 && o[1] == 2);

            b.Cells[x] = b.Cells[x] with { Kind = CellKind.Wire };
            o = Run(b, 2, 2, 5, 2);
            var joined = b.Compile(2, 2).Netlist;
            failed += Check("a wire joins all its links: two inputs on it are a short circuit, which reads black",
                o[0] == 0 && o[1] == 0 && joined.Shorts() == 1 && joined.InputNets[0] == joined.InputNets[1]);

            b.Remove(x.Neighbor(4));
            o = Run(b, 2, 2, 5, 2);
            failed += Check("removing a cell drops the links to it", o[0] == 5 && o[1] == 5 && !b.Cells[x].Linked(4));
        }

        // a clock: off for a half period, then on for one, and a NAND one step behind it
        {
            var b = new Board(10, 10);
            var gate = Hex.FromOffset(4, 4);
            var clk = gate.Neighbor(1);
            b.Cells[clk] = new Cell(CellKind.Clock, Index: 1);   // half period 2
            b.Cells[gate] = new Cell(CellKind.Gate, 0, (int)PartKind.Nand);
            b.Cells[gate.Neighbor(4)] = new Cell(CellKind.Out, Index: 0);
            b.Cells[clk.Neighbor(1)] = new Cell(CellKind.Out, Index: 1);
            b.SetLink(gate, 1, true);
            b.SetLink(gate, 4, true);
            b.SetLink(clk, 1, true);
            var sim = new Simulator(b.Compile(0, 2).Netlist);
            string clock = "", not = "";
            for (int i = 0; i < 8; i++)
            {
                sim.Step([]);
                clock += sim.Output(1) == 7 ? "1" : "0";
                not += sim.Output(0) == 7 ? "1" : "0";
            }
            failed += Check("a clock toggles every half period", clock == "01100110");
            failed += Check("a NAND follows a clock a step behind", not == "11001100");
            failed += Check("a clock is never settled", !sim.Settle([], 50));
            sim.Reset();
            failed += Check("reset restarts a clock", sim.Tick == 0 && !sim.ClockOn(2));
        }

        // two NANDs holding each other settle one way or the other at power-on, whichever order they settle in
        {
            var lv = new Level { Id = "t", Name = "t", Inputs = [], Outputs = ["Q", "QB"] };
            var net = Build(lv, ["a nand bm", "am mix a a a", "b nand am", "bm mix b b b", "o0=a", "o1=b"]);
            bool ok = true;
            foreach (bool rev in new[] { false, true })
            {
                var sim = new Simulator(net);
                sim.Reset(rev);
                ok &= sim.Settle([], 50) && sim.Output(0) + sim.Output(1) == 7;
            }
            failed += Check("a loop of two NANDs settles at power-on", ok);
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

    /// <summary>
    /// Whether the circuit on b gives f(inputs) for every combination of its inputs, each from reset. kinds has a
    /// letter per input: 'c' for a colour (all eight), anything else for a bit (black or white).
    /// </summary>
    static bool Table(Board b, string kinds, int nOut, Func<int[], int[]> f, int firstIn = 0, int firstOut = 0)
    {
        int nIn = kinds.Length;
        var nl = b.Compile(firstIn + nIn, firstOut + nOut).Netlist;
        var combos = new List<int[]> { new int[nIn] };
        for (int i = 0; i < nIn; i++)
            combos = combos.SelectMany(c => (kinds[i] == 'c' ? Enumerable.Range(0, 8) : [0, 7]).Select(v => { var d = (int[])c.Clone(); d[i] = v; return d; })).ToList();
        foreach (var combo in combos)
        {
            var ins = new int[firstIn + nIn];
            Array.Copy(combo, 0, ins, firstIn, nIn);
            var sim = new Simulator(nl);
            if (!sim.Settle(ins)) return false;
            var want = f(combo);
            for (int o = 0; o < nOut; o++) if (sim.Output(firstOut + o) != want[o]) return false;
        }
        return true;
    }

    static Cell Part(PartKind k, int rot = 0) => new(CellKind.Gate, rot, (int)k);

    /// <summary>NOT: input, NAND, output, linked.</summary>
    static Board NotBoard()
    {
        var b = new Board(0, 0, infinite: true);
        var g = new Hex(0, 0);
        b.Cells[g.Neighbor(1)] = new Cell(CellKind.In, Index: 0);
        b.Cells[g] = Part(PartKind.Nand);
        b.Cells[g.Neighbor(4)] = new Cell(CellKind.Out, Index: 0);
        Link(b, g, g.Neighbor(1));
        Link(b, g, g.Neighbor(4));
        return b;
    }

    /// <summary>A SPLIT with a colour input and its three outputs on terminals: one input, three outputs.</summary>
    static Board SplitBoard()
    {
        var b = new Board(0, 0, infinite: true);
        var g = new Hex(0, 0);
        b.Cells[g] = Part(PartKind.Split);
        b.Cells[g.Neighbor(1)] = new Cell(CellKind.In, 1, Index: 0);
        b.Cells[g.Neighbor(3)] = new Cell(CellKind.Out, Index: 0);
        b.Cells[g.Neighbor(4)] = new Cell(CellKind.Out, Index: 1);
        b.Cells[g.Neighbor(5)] = new Cell(CellKind.Out, Index: 2);
        foreach (int s in new[] { 1, 3, 4, 5 }) Link(b, g, g.Neighbor(s));
        return b;
    }

    /// <summary>NOT ALL: a MIX of three inputs wired up to a NAND, two hexes away.</summary>
    static Board NotAllBoard()
    {
        var b = new Board(0, 0, infinite: true);
        var m = new Hex(0, 0);
        var w = m.Neighbor(4);
        var n = w.Neighbor(4);
        b.Cells[m] = Part(PartKind.Mix);
        b.Cells[m.Neighbor(2)] = new Cell(CellKind.In, Index: 0);
        b.Cells[m.Neighbor(1)] = new Cell(CellKind.In, Index: 1);
        b.Cells[m.Neighbor(0)] = new Cell(CellKind.In, Index: 2);
        b.Cells[w] = new Cell(CellKind.Wire);
        b.Cells[n] = Part(PartKind.Nand);
        b.Cells[n.Neighbor(4)] = new Cell(CellKind.Out, Index: 0);
        foreach (int s in new[] { 0, 1, 2 }) Link(b, m, m.Neighbor(s));
        Link(b, m, w);
        Link(b, w, n);
        Link(b, n, n.Neighbor(4));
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

    static readonly Func<int[], int[]> Not1 = x => [x[0] == 7 ? 0 : 7];
    static readonly Func<int[], int[]> Split3 = x => [(x[0] & 4) != 0 ? 7 : 0, (x[0] & 2) != 0 ? 7 : 0, (x[0] & 1) != 0 ? 7 : 0];
    static readonly Func<int[], int[]> NotAll = x => [(x[0] & 4) != 0 && (x[1] & 2) != 0 && (x[2] & 1) != 0 ? 0 : 7];

    static int BlueprintTests()
    {
        int failed = 0;

        // copy a NOT and paste it beside itself: both work, and the copy's terminals get numbers of their own
        {
            var b = NotBoard();
            var bp = Blueprint.Capture(b, b.Cells.Keys)!;
            failed += Check("a blueprint copies cells and the links between them", bp.Cells.Count == 3 && bp.GateCount == 1 && Table(Pasted(bp), "c", 1, Not1));
            var at = new Hex(6, -3);
            failed += Check("a paste over cells it can't replace is blocked", bp.FitAt(b, new Hex(0, 0), sandbox: true) == Blueprint.Fit.Blocked);
            bool fits = bp.FitAt(b, at, sandbox: true) == Blueprint.Fit.Fits;
            bp.PasteInto(b, at, sandbox: true);
            failed += Check("a pasted copy works, its terminals numbered after the board's",
                fits && b.Cells.Count == 6 && Table(b, "c", 1, Not1) && Table(b, "c", 1, Not1, firstIn: 1, firstOut: 1));
        }

        // turned by each of the six steps, a blueprint still works
        {
            var bp = Blueprint.Capture(NotAllBoard(), NotAllBoard().Cells.Keys)!;
            bool ok = true;
            for (int r = 0; r < 6; r++) ok &= Table(Pasted(bp.Rotated(r)), "ccc", 1, NotAll);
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
        failed += Check("the split and NOT ALL boards work", Table(SplitBoard(), "c", 3, Split3) && Table(NotAllBoard(), "ccc", 1, NotAll));

        var (split, err) = Blueprint.Package(SplitBoard(), SplitBoard().Cells.Keys, Name);
        failed += Check("a selection with terminals packages into a chip",
            split is not null && err is null && split.Inputs.SequenceEqual(["I0"]) && split.Outputs.SequenceEqual(["O0", "O1", "O2"]) && split.GateCount == 1);
        if (split is null) return failed + 1;
        split.Name = "SPLIT";

        {
            bool ok = true, apart = true;
            for (int r = 0; r < 6; r++)
            {
                var b = ChipBoard(split, r, out bool a);
                apart &= a;
                ok &= Table(b, "c", 3, Split3);
            }
            failed += Check("a two-hex chip works like its circuit, turned any way, each pin facing a hex of its own", ok && apart && ChipLayout.Parts(split) == 2);
        }

        var (notAll, _) = Blueprint.Package(NotAllBoard(), NotAllBoard().Cells.Keys, Name);
        notAll!.Name = "NOT ALL";
        failed += Check("a chip of two parts works", Table(ChipBoard(notAll, 3, out _), "ccc", 1, NotAll) && notAll.GateCount == 2);

        // a chip made from a board with a chip on it: the inner one is flattened in
        {
            var b = ChipBoard(split, 1, out _);
            var (nested, _) = Blueprint.Package(b, b.Cells.Keys, Name);
            failed += Check("a chip of a chip works", nested is not null && nested.GateCount == 1 && Table(ChipBoard(nested, 3, out _), "c", 3, Split3));
        }

        // save and reload: boards, blueprints and the chips menu keep their chips
        {
            var save = new SaveData();
            save.AddChip(split);
            save.AddChip(notAll);
            var board = ChipBoard(split, 2, out _);
            save.Store(save.For("sandbox"), board);
            save.Chips.Remove(notAll.Id);   // dropped from the menu, used nowhere
            var back = SaveData.FromJson(save.ToJson());
            var b = new Board(0, 0, infinite: true);
            back.LoadInto(back.For("sandbox"), b);
            failed += Check("chips survive saving and loading",
                back.ChipMenu.Select(d => d.Name).SequenceEqual(["SPLIT"]) && b.ChipCount == 1 && Table(b, "c", 3, Split3) && back.Def(notAll.Id) is null);
        }
        return failed;
    }

    static int SandboxSaveTests()
    {
        int failed = 0;
        var b = NotAllBoard();
        b.Cells[new Hex(-4, 4)] = new Cell(CellKind.Clock, Index: 2);
        b.Cells[new Hex(-4, 6)] = new Cell(CellKind.In, Rot: 1, Index: 3);   // a colour input
        var save = new SaveData();
        var when = new DateTime(2026, 12, 19, 10, 30, 0);
        save.AddSandboxSave("NOT ALL", b, when);
        var back = SaveData.FromJson(save.ToJson());
        var loaded = new Board(0, 0, infinite: true);
        back.LoadSandboxSave(back.SandboxSaves[0], loaded);
        bool same = loaded.Cells.Count == b.Cells.Count && b.Cells.All(kv =>
            loaded.Get(kv.Key) is { } c && c.Kind == kv.Value.Kind && c.Rot == kv.Value.Rot && c.Index == kv.Value.Index && c.Links == kv.Value.Links);
        failed += Check("a named save keeps every cell: parts, clocks and colour inputs", same && Table(loaded, "ccc", 1, NotAll));
        return failed;
    }

    static bool Vector2Near(System.Numerics.Vector2 a, System.Numerics.Vector2 b) => (a - b).Length() < 1e-4f;
}
