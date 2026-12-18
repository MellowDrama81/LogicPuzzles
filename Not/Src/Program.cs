using Not;
using Not.Render;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

Gate.Rendering.ParentConsole.Attach();

if (args.Contains("--selftest"))
    return SelfTest.Run();

bool validation = args.Contains("--validate");

var options = WindowOptions.DefaultVulkan;
options.Size = new Vector2D<int>(1600, 920);
options.Title = "NOT - logic in cubes";

using var window = Window.Create(options);
Renderer3D? renderer = null;
Game? game = null;

window.Load += () =>
{
    Gate.Rendering.WindowIcon.Apply(window);
    renderer = new Renderer3D(window, validation);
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

/// <summary>Checks a reference netlist for every level, and that cubes on a board turn into the right nets.</summary>
static class SelfTest
{
    // "nK=x" is NOT K reading x; "oN=x" ties output N to x. x is iN (an input), nK (a NOT's output), or several joined
    // with + (a wired-OR net). Joining is for good: every reader of any part reads the whole net.
    static readonly Dictionary<string, string[]> Solutions = new()
    {
        ["wire"] = ["o0=i0"],
        ["turn"] = ["o0=i0"],
        ["climb"] = ["o0=i0"],
        ["split"] = ["o0=i0", "o1=i0", "o2=i0"],
        ["not"] = ["n0=i0", "o0=n0"],
        ["or"] = ["o0=i0+i1"],
        ["swap"] = ["o0=i1", "o1=i0"],
        ["nor"] = ["n0=i0+i1", "o0=n0"],

        ["nand"] = ["n0=i0", "n1=i1", "o0=n0+n1"],
        ["and"] = ["n0=i0", "n1=i1", "n2=n0+n1", "o0=n2"],
        ["imply"] = ["n0=i0", "o0=n0+i1"],
        ["both"] = ["n0=i0", "o0=i0", "o1=n0"],
        ["copy"] = ["n0=i0", "n1=n0", "o0=n1+i1", "o1=i0"],
        ["inhibit"] = ["n0=i0", "n1=n0+i1", "o0=n1"],
        ["and3"] = ["n0=i0", "n1=i1", "n2=i2", "n3=n0+n1+n2", "o0=n3"],
        ["trio"] = ["n0=i0+i1+i2", "o0=n0"],

        ["latch"] = ["n0=i1+n1", "n1=i0+n0", "o0=n0"],
        ["andor"] = ["n0=i0", "n1=i1", "n2=n0+n1", "o0=n2", "n3=i0", "n4=i1", "n5=n3", "n6=n4", "o1=n5+n6"],
        ["apart"] = [.. Apart, "o0=n3", "o1=n7"],
        ["xor"] = [.. Apart, "o0=n3+n7"],
        ["xnor"] = ["n0=i0", "n1=i1", "n2=n0+n1", "n3=i0", "n4=i1", "n5=n3", "n6=n4", "n7=n5+n6", "o0=n2+n7"],
        ["mux"] = ["n0=i2", "n1=i2", "n2=n1", "n3=i1+n0", "n4=i0+n2", "n5=n3+n4", "o0=n5"],
        ["half"] = ["n0=i1", "n1=i0", "n2=n0+n1", "n3=i1", "n4=n0+n1", "n5=i0", "n6=n0+n1", "n7=n3+n4", "n8=n5+n6", "o0=n7+n8", "o1=n2"],

        // found by an exhaustive search for the fewest NOTs
        ["nots"] = ["n0=i1", "n1=i0", "o0=n1", "o1=n0"],
        ["hsub"] = ["n0=i1", "n1=i0", "n2=i1", "n3=n1", "n4=n2+n3", "n5=n0", "n6=i0", "n7=n2+n3", "n8=n5+n6", "o0=n7+n8", "o1=n4"],
        ["cmp1"] = ["n0=i1", "n1=i0", "n2=i1", "n3=n1", "n4=n2+n3", "n5=n0", "n6=i0", "n7=n5+n6", "n8=n2+n3", "n9=n5+n6", "n10=n8+n9", "o0=n4", "o1=n10", "o2=n7"],
        ["aorc"] = ["n0=i1", "n1=i0", "n2=n0+n1", "o0=i2+n2"],
        ["major"] = ["n0=i2", "n1=i1", "n2=n0+n1", "n3=i2", "n4=i0+n2", "n5=i1", "n6=i0+n2", "n7=n3+n4", "n8=n5+n6", "o0=n7+n8"],
        ["alike"] = ["n0=i2", "n1=i1", "n2=i0", "n3=i2", "n4=i1", "n5=i0", "n6=n0", "n7=n1", "n8=n2", "n9=n3+n4+n5", "n10=n6+n7+n8", "o0=n9+n10"],
        ["decode"] = ["n0=i1", "n1=i1", "n2=i0", "n3=n1+n2", "n4=i1", "n5=n1+n2", "n6=n4+n5", "n7=n0", "n8=i0", "n9=n7+n8", "n10=n0", "n11=n7+n8", "n12=n10+n11",
                      "o0=n12", "o1=n6", "o2=n9", "o3=n3"],
        ["and4"] = ["n0=i3", "n1=i2", "n2=i1", "n3=i0", "n4=n0+n1+n2+n3", "o0=n4"],
        ["gt2"] = ["n0=i2", "n1=i0", "n2=i2", "n3=n1", "n4=n0", "n5=i0", "n6=i1", "n7=n2+n3", "n8=n4+n5", "n9=i3+n6+n7", "o0=n8+n9"],
    };

    /// <summary>Reference solutions too big to write out by hand, built as NAND networks (see <see cref="Ckt"/>).</summary>
    static readonly Dictionary<string, Func<string[]>> Built = new()
    {
        ["dlatch"] = () => { var c = new Ckt(); c.Out(0, c.DLatch("i0", "i1").Q); return c.Spec; },
        ["onehot"] = () =>
        {
            // a term per input: it on, the other two off
            var c = new Ckt();
            string[] x = ["i0", "i1", "i2"];
            var inv = x.Select(c.Inv).ToArray();
            c.Out(0, Ckt.Join([.. Enumerable.Range(0, 3).Select(k => c.Not(Ckt.Join([.. Enumerable.Range(0, 3).Select(j => j == k ? c.Not(x[j]) : c.Not(inv[j]))])))]));
            return c.Spec;
        },
        ["xor3"] = () => { var c = new Ckt(); c.Out(0, c.Xor(c.Xor("i0", "i1"), "i2")); return c.Spec; },
        ["full"] = () => { var c = new Ckt(); var (s, co) = c.Full("i0", "i1", "i2"); c.Out(0, s); c.Out(1, co); return c.Spec; },
        ["eq2"] = () =>
        {
            // a NOT reading both XORs' halves at once: on only when neither XOR is
            var c = new Ckt();
            var (u1, v1, _) = c.XorParts("i0", "i2");
            var (u0, v0, _) = c.XorParts("i1", "i3");
            c.Out(0, c.Not(c.Nand(u1, v1, u0, v0)));
            return c.Spec;
        },
        ["mux4"] = () =>
        {
            var c = new Ckt();
            string[] s = ["i0", "i1"];
            var inv = s.Select(c.Inv).ToArray();
            // term k: D k on, and S1 S0 = k; a NOT reading "not D, or a select bit wrong"
            c.Out(0, Ckt.Join([.. Enumerable.Range(0, 4).Select(k => c.Not(Ckt.Join(c.Not($"i{2 + k}"),
                (k & 2) != 0 ? c.Not(s[0]) : c.Not(inv[0]), (k & 1) != 0 ? c.Not(s[1]) : c.Not(inv[1]))))]));
            return c.Spec;
        },
        ["inc3"] = () =>
        {
            var c = new Ckt();
            c.Out(2, c.Inv("i2"));
            var (u, v, t) = c.XorParts("i1", "i2");
            c.Out(1, Ckt.Join(c.Not(u), c.Not(v)));
            c.Out(0, c.Xor("i0", c.Inv(t)));
            return c.Spec;
        },
        ["prime"] = () =>
        {
            // four terms: not A3, not A2, A1 (2, 3); not A3, A2, A0 (5, 7); not A2, A1, A0 (3, 11); A2, not A1, A0 (5, 13)
            var c = new Ckt();
            var inv = new Dictionary<string, string>();
            string Term(params string[] lits) => c.Not(Ckt.Join([.. lits.Select(l => l[0] == '!'
                ? c.Not(inv.TryGetValue(l[1..], out var n) ? n : inv[l[1..]] = c.Inv(l[1..]))
                : c.Not(l))]));
            c.Out(0, Ckt.Join(Term("!i0", "!i1", "i2"), Term("!i0", "i1", "i3"), Term("!i1", "i2", "i3"), Term("i1", "!i2", "i3")));
            return c.Spec;
        },
        ["xor4"] = () => { var c = new Ckt(); c.Out(0, c.Xor(c.Xor("i0", "i1"), c.Xor("i2", "i3"))); return c.Spec; },
        ["add2"] = () =>
        {
            var c = new Ckt();
            var (s0, c0) = c.Half("i1", "i3");
            var (s1, c1) = c.Full("i0", "i2", c0);
            c.Out(0, c1); c.Out(1, s1); c.Out(2, s0);
            return c.Spec;
        },

        ["rlatch"] = () =>
        {
            // Q = not R and (S or Q). R comes through two NOTs, so that when S and R let go together, R's side
            // falls no sooner than S's and the loop doesn't race
            var c = new Ckt();
            c.Out(0, c.ResetLatch("i0", c.Not(c.Inv("i1"))));
            return c.Spec;
        },
        ["rw"] = () => { var c = new Ckt(); c.Out(0, c.And(c.DLatch("i0", "i1").Q, "i2")); return c.Spec; },
        ["reg2"] = () =>
        {
            var c = new Ckt();
            c.Out(0, c.DLatch("i0", "i2").Q);
            c.Out(1, c.DLatch("i1", "i2").Q);
            return c.Spec;
        },
        ["order"] = () =>
        {
            // two reset-first latches: ARMED set by A, OPEN set by B and ARMED; RESET clears both
            var c = new Ckt();
            string rInv = c.Inv("i2");
            string armed = c.ResetLatch("i0", c.Not(rInv));
            c.Out(0, c.ResetLatch(c.And("i1", armed), c.Not(rInv)));
            return c.Spec;
        },
        ["dff"] = () => { var c = new Ckt(); var f = c.Dff("i1", "i2"); c.Def(f.D, "i0"); c.Out(0, f.Q); return c.Spec; },
        ["toggle"] = () => { var c = new Ckt(); var f = c.Dff("i0", "i1"); c.Def(f.D, f.Qb); c.Out(0, f.Q); return c.Spec; },

        ["fsub"] = () =>
        {
            // a full adder on not A, B and BIN: its carry is the borrow, and its sum the opposite of DIFF
            var c = new Ckt();
            var (y2, y3, co) = c.FullParts(c.Inv("i0"), "i1", "i2");
            c.Out(0, c.Not(c.Nand(y2, y3)));
            c.Out(1, co);
            return c.Spec;
        },
        ["neg3"] = () =>
        {
            var c = new Ckt();
            c.Out(2, "i2");
            c.Out(1, c.Xor("i1", "i2"));
            c.Out(0, c.Xor("i0", c.Nand(c.Inv("i1"), c.Inv("i2"))));
            return c.Spec;
        },
        ["cmp2"] = () =>
        {
            // u: not (a and not b), v: not (b and not a), per bit; MORE = a1 > b1, or neither top bit wins and a0 > b0
            var c = new Ckt();
            var (u1, v1, _) = c.XorParts("i0", "i2");
            var (u0, v0, _) = c.XorParts("i1", "i3");
            c.Out(0, Ckt.Join(c.Not(v1), c.Not(Ckt.Join(c.Not(u1), c.NotsOf(v0)))));
            c.Out(1, c.Not(c.Nand(u1, v1, u0, v0)));
            c.Out(2, Ckt.Join(c.Not(u1), c.Not(Ckt.Join(c.Not(v1), c.NotsOf(u0)))));
            return c.Spec;
        },
        ["count4"] = () =>
        {
            var c = new Ckt();
            var (s1, c1) = c.Half("i0", "i1");
            var (s2, c2) = c.Half("i2", "i3");
            var (u, v, t) = c.XorParts(s1, s2);
            c.Out(2, Ckt.Join(c.Not(u), c.Not(v)));
            var (uc, vc, tc) = c.XorParts(c1, c2);
            c.Out(1, Ckt.Join(c.Not(uc), c.Not(vc), c.Not(t)));
            c.Out(0, c.Inv(tc));
            return c.Spec;
        },
        ["sub2"] = () =>
        {
            var c = new Ckt();
            var (u0, v0, _) = c.XorParts("i1", "i3");
            c.Out(1, Ckt.Join(c.Not(u0), c.Not(v0)));
            var (y2, y3, bo) = c.FullParts(c.Inv("i0"), "i2", c.Inv(v0));
            c.Out(0, c.Not(c.Nand(y2, y3)));
            c.Out(2, bo);
            return c.Spec;
        },
        ["max2"] = () =>
        {
            // M1 = A1 or B1; M0 = A0 unless B1 beats A1, or B0 unless A1 beats B1
            var c = new Ckt();
            var (u1, v1, t1) = c.XorParts("i0", "i2");
            c.Out(0, Ckt.Join(c.Not(t1), c.Not(u1), c.Not(v1)));
            c.Out(1, Ckt.Join(c.Not(c.Nand("i1", v1)), c.Not(c.Nand("i3", u1))));
            return c.Spec;
        },
        ["mul2"] = () =>
        {
            // i0 A1, i1 A0, i2 B1, i3 B0
            var c = new Ckt();
            string n00 = c.Nand("i1", "i3"), n10 = c.Nand("i0", "i3"), n01 = c.Nand("i1", "i2");
            c.Out(3, c.Inv(n00));
            c.Out(0, c.Not(c.Nand("i0", "i1", "i2", "i3")));
            c.Out(1, c.Not(Ckt.Join(c.Not("i0"), c.Not("i2"), c.Not(n00))));
            c.Out(2, Ckt.Join(c.Not(Ckt.Join(c.Not("i0"), c.Not("i3"), c.Not(n01))), c.Not(Ckt.Join(c.Not("i1"), c.Not("i2"), c.Not(n10)))));
            return c.Spec;
        },
        ["add3"] = () =>
        {
            var c = new Ckt();
            var (s0, c0) = c.Half("i2", "i5");
            var (s1, c1) = c.Full("i1", "i4", c0);
            var (s2, c2) = c.Full("i0", "i3", c1);
            c.Out(0, c2); c.Out(1, s2); c.Out(2, s1); c.Out(3, s0);
            return c.Spec;
        },

        // clocked: the inputs are the data, then CLK, then CLR
        ["pstream"] = () => { var c = new Ckt(); var f = c.Dff("i1", "i2"); c.Def(f.D, c.Xor(f.Q, "i0")); c.Out(0, f.Q); return c.Spec; },
        ["shift2"] = () =>
        {
            var c = new Ckt();
            var clr = c.Clears("i2", 2);
            var a = c.Dff("i1", clr[0]); var b = c.Dff("i1", clr[1]);
            c.Def(a.D, "i0"); c.Def(b.D, a.Q);
            c.Out(0, a.Q); c.Out(1, b.Q);
            return c.Spec;
        },
        ["gray"] = () =>
        {
            var c = new Ckt();
            var clr = c.Clears("i1", 2);
            var g1 = c.Dff("i0", clr[0]); var g0 = c.Dff("i0", clr[1]);
            c.Def(g0.D, g1.Qb); c.Def(g1.D, g0.Q);
            c.Out(0, g1.Q); c.Out(1, g0.Q);
            return c.Spec;
        },
        ["count2"] = () => Counter(2, up: true),
        ["down2"] = () => Counter(2, up: false),
        ["pause"] = () =>
        {
            var c = new Ckt();
            var clr = c.Clears("i2", 2);
            var q1 = c.Dff("i1", clr[0]); var q0 = c.Dff("i1", clr[1]);
            var (u, v, t) = c.XorParts(q0.Q, "i0");
            c.Def(q0.D, Ckt.Join(c.Not(u), c.Not(v)));
            c.Def(q1.D, c.Xor(q1.Q, c.Inv(t)));
            c.Out(0, q1.Q); c.Out(1, q0.Q);
            return c.Spec;
        },
        ["count3"] = () => Counter(3, up: true),
        ["acc2"] = () =>
        {
            var c = new Ckt();
            var clr = c.Clears("i3", 2);
            var q1 = c.Dff("i2", clr[0]); var q0 = c.Dff("i2", clr[1]);
            var (s0, c0) = c.Half(q0.Q, "i1");
            c.Def(q0.D, s0);
            c.Def(q1.D, c.Xor(c.Xor(q1.Q, "i0"), c0));
            c.Out(0, q1.Q); c.Out(1, q0.Q);
            return c.Spec;
        },
    };

    /// <summary>A counter of flip-flops on one clock: bit k flips when every bit below it is on (counting up) or off (down).</summary>
    static string[] Counter(int bits, bool up)
    {
        var c = new Ckt();
        var clr = c.Clears("i1", bits);
        var ff = Enumerable.Range(0, bits).Select(k => c.Dff("i0", clr[k])).ToArray();   // ff[0] is the top bit
        string? flip = null;                                                              // every lower bit on (off)
        for (int k = bits - 1; k >= 0; k--)
        {
            var f = ff[k];
            if (flip is null) { c.Def(f.D, f.Qb); flip = up ? f.Q : f.Qb; continue; }
            var (u, v, t) = c.XorParts(f.Q, flip);
            c.Def(f.D, Ckt.Join(c.Not(u), c.Not(v)));
            if (k > 0) flip = up ? c.Inv(t) : c.And(flip, f.Qb);
        }
        for (int k = 0; k < bits; k++) c.Out(k, ff[k].Q);
        return c.Spec;
    }

    /// <summary>A and not B on n3, B and not A on n7, from copies of both inputs so nothing joins a source.</summary>
    static string[] Apart => ["n0=i0", "n1=i1", "n2=n1", "n3=n0+n2", "n4=i0", "n5=n4", "n6=i1", "n7=n5+n6"];

    public static int Run()
    {
        int failed = 0;
        var levels = Levels.All();
        failed += Check("level ids are unique", levels.Select(l => l.Id).Distinct().Count() == levels.Count);
        failed += Check("levels fill the chapters", levels.Count == Levels.Chapters.Length * Levels.PerChapter);
        foreach (var level in levels)
        {
            if (!Solutions.TryGetValue(level.Id, out var spec) && Built.TryGetValue(level.Id, out var build)) spec = build();
            if (spec is null)
            {
                Console.WriteLine($"{level.Id,-8} FAIL no reference solution");
                failed++;
                continue;
            }
            var net = Build(level, spec);
            var results = Verifier.Run(net, level, out int failures);
            bool ok = failures == 0 && net.Nots.Count <= level.Par;
            Console.WriteLine($"{level.Id,-8} {(ok ? "OK  " : "FAIL")} {results.Length - failures}/{results.Length} rows, {net.Nots.Count} NOT (par {level.Par})");
            if (!ok) failed++;

            var b = level.NewBoard();
            bool placed = b.Cubes.Count == level.Inputs.Length + level.Outputs.Length;
            bool InArea(Int3 p) => p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < level.W && p.Y < level.H && p.Z < level.D && b.InBounds(p);
            bool facing = level.Inputs.Concat(level.Outputs).All(t => InArea(t.Pos) && InArea(t.Pos.Step(t.Face)));
            bool turned = level.Inputs.All(t => b.Cubes[t.Pos].OutFace == t.Face) && level.Outputs.All(t => b.Cubes[t.Pos].InFace == t.Face);
            if (!placed || !facing || !turned)
            {
                Console.WriteLine($"{level.Id,-8} FAIL terminals: apart {placed}, facing into the puzzle's area {facing}, turned {turned}");
                failed++;
            }
        }
        failed += CubeTests();
        failed += BoardTests();
        failed += SaveTests();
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

        var nots = new List<string>();
        var outputs = new string?[level.Outputs.Length];
        foreach (var line in spec)
        {
            int eq = line.IndexOf('=');
            string lhs = line[..eq], rhs = line[(eq + 1)..];
            if (lhs.StartsWith('n'))
            {
                nots.Add(lhs);
                parent[Find(lhs + ".in")] = Find(Join(rhs));
            }
            else outputs[int.Parse(lhs[1..])] = Join(rhs);
        }

        var ids = new Dictionary<string, int>();
        int Id(string node)
        {
            var root = Find(node);
            if (!ids.TryGetValue(root, out int id)) ids[root] = id = ids.Count;
            return id;
        }
        var nl = new Netlist { InputNets = Enumerable.Range(0, level.Inputs.Length).Select(i => Id($"i{i}")).ToArray() };
        foreach (var n in nots) nl.Nots.Add((Id(n + ".in"), Id(n)));
        nl.OutputNets = outputs.Select(o => o is null ? -1 : Id(o)).ToArray();
        nl.NetCount = ids.Count;
        return nl;
    }

    static int Check(string name, bool ok)
    {
        Console.WriteLine($"check    {(ok ? "OK  " : "FAIL")} {name}");
        return ok ? 0 : 1;
    }

    static int CubeTests()
    {
        int failed = 0;
        bool group = true;
        for (int o = 0; o < Orient.Count; o++)
        {
            var faces = Enumerable.Range(0, 6).Select(f => Orient.Map(o, f)).ToArray();
            group &= faces.Distinct().Count() == 6 && Enumerable.Range(0, 6).All(f => faces[Face.Opposite(f)] == Face.Opposite(faces[f]));
            for (int axis = 0; axis < 3; axis++)
                group &= Orient.Rotate(Orient.Rotate(o, axis, false), axis, true) == o
                         && Enumerable.Range(0, 4).Aggregate(o, (x, _) => Orient.Rotate(x, axis, false)) == o;
        }
        failed += Check("24 orientations, opposite faces stay opposite, four quarter turns go round", group
            && Enumerable.Range(0, Orient.Count).Select(o => string.Join(",", Enumerable.Range(0, 6).Select(f => Orient.Map(o, f)))).Distinct().Count() == 24);

        var expect = new Dictionary<CubeKind, int>
        {
            [CubeKind.Not] = 6, [CubeKind.Source] = 6, [CubeKind.Dest] = 6, [CubeKind.Wire] = 1,
        };
        failed += Check("each kind has the right number of distinct turns", expect.All(kv => Kinds.DistinctOrientations(kv.Key) == kv.Value));
        return failed;
    }

    /// <summary>Puts a wire at p linking exactly the given world faces.</summary>
    static void Put(Board b, Int3 p, params int[] faces) => b.Cubes[p] = Cube.Wire(Face.Mask(faces));

    static void PutNot(Board b, Int3 p, int inFace, int outFace)
    {
        for (int o = 0; o < Orient.Count; o++)
            if (Orient.Map(o, Kinds.NotIn) == inFace && Orient.Map(o, Kinds.NotOut) == outFace) { b.Cubes[p] = new Cube(CubeKind.Not, o); return; }
        throw new InvalidOperationException("NOT faces");
    }

    static bool Passes(Board b, Level level) => Verifier.Run(b.Compile(level.Inputs.Length, level.Outputs.Length).Netlist, level, out int f).Length > 0 && f == 0;

    static int BoardTests()
    {
        int failed = 0;
        var levels = Levels.All().ToDictionary(l => l.Id);

        // WIRE: straights from A to Q
        {
            var lv = levels["wire"];
            var b = lv.NewBoard();
            failed += Check("an empty board fails", !Passes(b, lv));
            for (int z = 1; z < 4; z++) Put(b, new(2, 0, z), Face.PZ, Face.NZ);
            failed += Check("a line of straights carries a signal", Passes(b, lv));
            Put(b, new(2, 0, 2), Face.PX, Face.NX);
            failed += Check("a straight turned sideways breaks the line", !Passes(b, lv));
            Put(b, new(2, 0, 2), Face.PX, Face.NX, Face.PZ, Face.NZ);
            failed += Check("a plus carries a signal straight through", Passes(b, lv));
            Put(b, new(2, 0, 2), 0, 1, 2, 3, 4, 5);
            failed += Check("a hub joins everything", Passes(b, lv));
        }

        // NOT: a NOT in the line; turned around, it reads the wrong side
        {
            var lv = levels["not"];
            var b = lv.NewBoard();
            Put(b, new(2, 0, 1), Face.PZ, Face.NZ);
            PutNot(b, new(2, 0, 2), Face.NZ, Face.PZ);
            Put(b, new(2, 0, 3), Face.NZ, Face.PY);
            Put(b, new(2, 1, 3), Face.NY, Face.PZ);
            failed += Check("a NOT inverts, a climb of bends reaches the upper floor", Passes(b, lv));
            PutNot(b, new(2, 0, 2), Face.PZ, Face.NZ);
            failed += Check("a NOT the wrong way round doesn't pass", !Passes(b, lv));
        }

        // SWAP: B's path runs straight on the ground; A's climbs and bridges over it
        {
            var lv = levels["swap"];
            var b = lv.NewBoard();       // A (1,0,0), B (3,0,0) facing +Z; Q0 (1,0,4), Q1 (3,0,4) reading -Z
            Put(b, new(1, 0, 1), Face.NZ, Face.PY);
            Put(b, new(1, 1, 1), Face.NY, Face.PZ);
            Put(b, new(1, 1, 2), Face.NZ, Face.PX);
            Put(b, new(2, 1, 2), Face.NX, Face.PX);
            Put(b, new(3, 1, 2), Face.NX, Face.NY);
            Put(b, new(3, 0, 2), Face.PY, Face.PZ);
            Put(b, new(3, 0, 3), Face.NZ, Face.PZ);
            Put(b, new(3, 0, 1), Face.NZ, Face.NX);
            Put(b, new(2, 0, 1), Face.PX, Face.PZ);
            Put(b, new(2, 0, 2), Face.NZ, Face.PZ);
            Put(b, new(2, 0, 3), Face.NZ, Face.NX);
            Put(b, new(1, 0, 3), Face.PX, Face.PZ);
            failed += Check("a path bridging over another keeps two signals apart", Passes(b, lv));
            Put(b, new(2, 0, 2), Face.NZ, Face.PZ, Face.PY);
            failed += Check("a cube joins only where both faces have connectors", Passes(b, lv));
            Put(b, new(2, 1, 2), Face.NX, Face.PX, Face.NY);
            failed += Check("tees reaching each other join the two paths", !Passes(b, lv));
        }

        // OR: two sources joined by a tee; wired-OR
        {
            var lv = levels["or"];
            var b = lv.NewBoard();       // A (1,0,0) and B (3,1,0) facing +Z; Q (2,0,4) reading -Z
            Put(b, new(1, 0, 1), Face.PZ, Face.NZ);
            Put(b, new(1, 0, 2), Face.NZ, Face.PX);
            Put(b, new(2, 0, 2), Face.NX, Face.PX, Face.PZ);
            Put(b, new(3, 1, 1), Face.NZ, Face.NY);
            Put(b, new(3, 0, 1), Face.PY, Face.PZ);
            Put(b, new(3, 0, 2), Face.NZ, Face.NX);
            Put(b, new(2, 0, 3), Face.PZ, Face.NZ);
            failed += Check("joined signals make an OR", Passes(b, lv));
        }

        // a NOT feeding its own input never settles
        {
            var b = new Board();
            PutNot(b, new(1, 0, 0), Face.NX, Face.PX);
            Put(b, new(2, 0, 0), Face.NX, Face.PZ);
            Put(b, new(2, 0, 1), Face.NZ, Face.NX);
            Put(b, new(1, 0, 1), Face.PX, Face.NX);
            Put(b, new(0, 0, 1), Face.PX, Face.NZ);
            Put(b, new(0, 0, 0), Face.PZ, Face.PX);
            var sim = new Simulator(b.Compile(0, 0).Netlist);
            failed += Check("a NOT feeding itself never settles", b.Compile(0, 0).Netlist.NetCount == 1 && !sim.Settle([], 100));
        }

        // drawing: links made one step at a time, as a drag does
        {
            var lv = levels["not"];
            var b = lv.NewBoard();       // A (2,0,0) facing +Z; Q (2,1,4) reading -Z
            var at = new Int3(2, 0, 0);
            bool ok = true;
            foreach (int f in new[] { Face.PZ, Face.PZ, Face.PZ, Face.PY, Face.PZ })
            {
                ok &= b.Link(at, f);
                at = at.Step(f);
            }
            failed += Check("a drawn path of links makes wires from source to destination", ok && at == new Int3(2, 1, 4)
                && b.Get(new(2, 0, 3)) is { Kind: CubeKind.Wire } w && w.Links == Face.Mask(Face.NZ, Face.PY));
            failed += Check("a destination can't be linked through its side", !b.Link(new(1, 1, 4), Face.PX) && b.Get(new(1, 1, 4)) is null);
            b.Cubes[new(2, 0, 2)] = new Cube(CubeKind.Not, Orient.Facing(Kinds.NotOut, Face.PZ));
            failed += Check("a NOT dropped into a drawn wire inverts it", Passes(b, lv));
            b.Unlink(new(2, 0, 3), Face.PY);
            failed += Check("cutting a link breaks the path on both sides", !Passes(b, lv)
                && b.Get(new(2, 0, 3)) is { Links: var l3 } && l3 == 1 << Face.NZ && b.Get(new(2, 1, 3)) is { Links: var l4 } && l4 == 1 << Face.PZ);
            b.Unlink(new(2, 1, 3), Face.PZ);
            b.Prune();
            failed += Check("a wire left with no links goes", b.Get(new(2, 1, 3)) is null && b.Get(new(2, 0, 3)) is not null);
            b.Remove(new(2, 0, 3));
            failed += Check("removing a cube drops its neighbours' links to it", b.Get(new(2, 0, 3)) is null && b.Get(new(2, 0, 2))?.Kind == CubeKind.Not);
        }

        // a wire drawn from beside a pin, not from the pin's cube, joins the pin at its ends
        {
            var lv = levels["wire"];
            var b = lv.NewBoard();       // A (2,0,0) facing +Z; Q (2,0,4) reading -Z
            b.Link(new(2, 0, 1), Face.PZ);
            b.Link(new(2, 0, 2), Face.PZ);
            failed += Check("a wire beside a pin doesn't join it by itself", !Passes(b, lv));
            b.JoinPins(new(2, 0, 1));
            b.JoinPins(new(2, 0, 3));
            failed += Check("joining pins at a wire's ends links it to the pins facing them", Passes(b, lv));
            b.Cubes[new(1, 0, 1)] = Cube.Wire(0);
            b.Cubes[new(1, 0, 0)] = new Cube(CubeKind.Not, Orient.Facing(Kinds.NotOut, Face.PX));
            b.JoinPins(new(1, 0, 1));
            failed += Check("a pin facing elsewhere isn't joined", b.Get(new(1, 0, 1))?.Links == 0);
            failed += Check("ten floors high and endless across", b.Link(new(-50, Board.Height - 2, 300), Face.PY)
                && !b.Link(new(-50, Board.Height - 1, 300), Face.PY) && !b.Link(new(-50, 0, 300), Face.NY));
        }

        // copy and paste: a working circuit pasted onto a fresh board still works; turning goes round; pastes don't overlap
        {
            var lv = levels["not"];
            var b = lv.NewBoard();       // A (2,0,0) facing +Z; Q (2,1,4) reading -Z
            Put(b, new(2, 0, 1), Face.NZ, Face.PZ);
            PutNot(b, new(2, 0, 2), Face.NZ, Face.PZ);
            Put(b, new(2, 0, 3), Face.NZ, Face.PY);
            Put(b, new(2, 1, 3), Face.NY, Face.PZ);
            var clip = Clip.Copy(b, new(0, 0, 0), new(4, 1, 4))!;
            failed += Check("copying leaves a puzzle's terminals behind", clip.Cubes.Count == 4 && clip.Size == new Int3(5, 2, 5));
            var fresh = lv.NewBoard();
            bool fits = clip.Fits(fresh, new(0, 0, 0), false);
            clip.PasteInto(fresh, new(0, 0, 0), false);
            failed += Check("a pasted circuit works", fits && Passes(fresh, lv) && !clip.Fits(fresh, new(0, 0, 0), false));
            int quarter = Orient.Rotate(0, 1, false);
            var once = clip.Turned(quarter);
            var round = once.Turned(quarter).Turned(quarter).Turned(quarter);
            failed += Check("four quarter turns bring a clip back", round.Size == clip.Size
                && round.Cubes.OrderBy(e => e.Off.X).ThenBy(e => e.Off.Y).ThenBy(e => e.Off.Z)
                    .SequenceEqual(clip.Cubes.OrderBy(e => e.Off.X).ThenBy(e => e.Off.Y).ThenBy(e => e.Off.Z)));
            var not = once.Cubes.Single(e => e.Cube.Kind == CubeKind.Not).Cube;
            var wire = once.Cubes.Single(e => e.Cube.Kind == CubeKind.Wire && e.Cube.Links == Face.Mask(Orient.Map(quarter, Face.NZ), Orient.Map(quarter, Face.PZ)));
            failed += Check("a turned clip turns its cubes and wires with it", once.Size == new Int3(5, 2, 5)
                && not.InFace == Orient.Map(quarter, Face.NZ) && not.OutFace == Orient.Map(quarter, Face.PZ) && wire.Off.Y == 0
                && once.Cubes.All(e => e.Off.X >= 0 && e.Off.Z >= 0 && e.Off.X < 5 && e.Off.Z < 5));
            failed += Check("a paste past the top floor doesn't fit", !clip.Fits(new Board(), new(0, Board.Height - 1, 0), false));

            var sb = new Board();
            sb.Cubes[new(0, 0, 0)] = new Cube(CubeKind.Source, Index: 0);
            sb.Cubes[new(1, 0, 0)] = new Cube(CubeKind.Dest, Index: 0);
            var sclip = Clip.Copy(sb, new(0, 0, 0), new(1, 0, 0))!;
            sclip.PasteInto(sb, new(0, 0, 3), sandbox: true);
            var puzzle = new Board();
            sclip.PasteInto(puzzle, new(0, 0, 0), sandbox: false);
            failed += Check("pasted sources and destinations take new numbers; puzzles leave them out",
                sb.Get(new(0, 0, 3))?.Index == 1 && sb.Get(new(1, 0, 3))?.Index == 1 && puzzle.Cubes.Count == 0);
        }

        // a click joins a cell to the wires directly above and below it
        {
            var lv = levels["climb"];
            var b = lv.NewBoard();       // A (2,0,0) facing +Z; Q (2,3,4) reading -Z
            b.Link(new(2, 0, 0), Face.PZ);                    // A to (2,0,1), then on to (2,0,2) on the ground
            b.Link(new(2, 0, 1), Face.PZ);
            b.Link(new(2, 3, 2), Face.PZ);                    // (2,3,2) to (2,3,3), then into Q
            b.Link(new(2, 3, 3), Face.PZ);
            b.Cubes[new(2, 2, 2)] = Cube.Wire(0);
            failed += Check("wires stacked on floors don't join by themselves", !Passes(b, lv));
            bool ok = b.JoinVertical(new(2, 1, 2)) && b.JoinVertical(new(2, 2, 2));   // (2,1,2) is empty: a click makes a riser
            failed += Check("clicking joins up and down into the wires above and below", ok && Passes(b, lv)
                && b.Get(new(2, 1, 2))?.Links == Face.Mask(Face.PY, Face.NY));
            failed += Check("a cell with nothing above or below joins nothing", !b.JoinVertical(new(0, 0, 0)) && b.Get(new(0, 0, 0)) is null);
            b.Cubes[new(1, 1, 0)] = new Cube(CubeKind.Not, Orient.Facing(Kinds.NotOut, Face.PX));
            failed += Check("a NOT's side isn't joined from above", b.VerticalJoins(new(1, 2, 0)) == 0);
        }
        return failed;
    }

    static int SaveTests()
    {
        int failed = 0;
        var lv = Levels.All()[0];
        var b = lv.NewBoard();
        Put(b, new(2, 0, 2), Face.PX, Face.PY, Face.NZ);
        PutNot(b, new(1, 0, 1), Face.PX, Face.NX);
        var save = new SaveData();
        SaveData.Store(save.For(lv.Id), b, sandbox: false);
        save.For(lv.Id).Solved = true;
        var back = SaveData.FromJson(save.ToJson());
        var b2 = lv.NewBoard();
        SaveData.LoadInto(back.For(lv.Id), b2, sandbox: false);
        // a sandbox destination keeps its colour through a save; a puzzle's outputs take theirs from the level
        {
            var sb = Levels.Sandbox();
            var bs = sb.NewBoard();
            bs.Cubes[new(4, 0, 4)] = new Cube(CubeKind.Dest, 0, 0, Tint: 5);
            var ss = new SaveData();
            SaveData.Store(ss.For(sb.Id), bs, sandbox: true);
            var bs2 = sb.NewBoard();
            SaveData.LoadInto(SaveData.FromJson(ss.ToJson()).For(sb.Id), bs2, sandbox: true);
            var lvl = Levels.All().First(l => l.Outputs.Length > 0);
            failed += Check("a destination's colour survives saving; puzzle outputs get the level's", bs2.Get(new(4, 0, 4))?.Tint == 5
                && lvl.NewBoard().Cubes.Values.Where(c => c.Kind == CubeKind.Dest).All(c => c.Locked && c.Tint == 0));
        }
        // named sandbox designs, in a folder of their own for the test
        {
            var dir = Path.Combine(Path.GetTempPath(), "not-selftest-designs-" + Guid.NewGuid().ToString("N"));
            try
            {
                var sb = new Board();
                sb.Cubes[new(0, 0, 0)] = new Cube(CubeKind.Source, Orient.Facing(Kinds.SourceOut, Face.PX), 0);
                sb.Link(new(0, 0, 0), Face.PX);
                sb.Cubes[new(2, 0, 0)] = new Cube(CubeKind.Dest, Orient.Facing(Kinds.DestIn, Face.NX), 0, Tint: 3);
                bool saved = Designs.Save("my adder!", sb, dir) is null && Designs.Save("  ", sb, dir) is not null;
                var read = Designs.Read("MY ADDER", dir);
                failed += Check("a design saves under a cleaned name and reads back the same", saved
                    && Designs.List(dir).SequenceEqual(["MY ADDER"]) && read is not null && read.Cubes.Count == sb.Cubes.Count
                    && sb.Cubes.All(kv => read.Get(kv.Key) == kv.Value));
                var clip = Designs.ToClip("MY ADDER", dir);
                Designs.Save("MY ADDER", new Board { Cubes = { [new(5, 5, 5)] = Cube.Wire(1) } }, dir);
                bool replaced = Designs.Read("MY ADDER", dir)?.Cubes.Count == 1;
                Designs.Delete("MY ADDER", dir);
                // a blueprint: a clip saved, read back as the same clip
                var piece = new Board();
                piece.Cubes[new(10, 2, 10)] = Cube.Wire(Face.Mask(Face.PX, Face.NY));
                piece.Cubes[new(11, 3, 10)] = new Cube(CubeKind.Not, Orient.Facing(Kinds.NotOut, Face.PZ));
                var pc = Clip.Copy(piece, new(10, 2, 10), new(11, 3, 11))!;
                bool bpSaved = Designs.SaveClip("half adder", pc, dir) is null;
                var pc2 = Designs.ToClip("HALF ADDER", dir);
                failed += Check("a blueprint saves and reads back as the same piece", bpSaved && pc2 is not null && pc2.Size == new Int3(2, 2, 1)
                    && pc2.Cubes.OrderBy(e => e.Off.X).SequenceEqual(pc.Cubes.OrderBy(e => e.Off.X)));
                Designs.Delete("HALF ADDER", dir);
                failed += Check("a design copies as a clip, saving again replaces it, and it can be deleted",
                    clip is { Size: var sz } && sz == new Int3(3, 1, 1) && replaced && Designs.List(dir).Count == 0 && Designs.Read("MY ADDER", dir) is null);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }
        failed += Check("a board survives saving and loading", back.For(lv.Id).Solved && b2.Cubes.Count == b.Cubes.Count
            && b.Cubes.All(kv => b2.Get(kv.Key) == kv.Value) && back.For(lv.Id).Cubes.Count == 2);

        // a save from before wires were drawn: fixed-shape cubes become wires with the same links, crossings go
        int bendTurned = Enumerable.Range(0, Orient.Count).First(o => Orient.Map(o, Face.NZ) == Face.NX && Orient.Map(o, Face.PX) == Face.PZ);
        var old = SaveData.FromJson("""{"Levels":{"wire":{"Cubes":[{"X":2,"Y":0,"Z":2,"Kind":"Cross","Rot":0},{"X":2,"Y":0,"Z":1,"Kind":"Straight","Rot":0},{"X":3,"Y":0,"Z":1,"Kind":"Bend","Rot":"""
            + bendTurned + """}]}}}""");
        var b3 = lv.NewBoard();
        int before = b3.Cubes.Count;
        SaveData.LoadInto(old.For("wire"), b3, sandbox: false);
        failed += Check("an old save's cubes load as wires with the same links, without the crossings", b3.Cubes.Count == before + 2
            && b3.Get(new(2, 0, 2)) is null
            && b3.Get(new(2, 0, 1)) is { Kind: CubeKind.Wire } s1 && s1.Links == Face.Mask(Face.PZ, Face.NZ)
            && b3.Get(new(3, 0, 1)) is { Kind: CubeKind.Wire } s2 && s2.Links == Face.Mask(Face.NX, Face.PZ));
        return failed;
    }
}

/// <summary>
/// Writes a reference solution as SelfTest spec lines. A NOT reads a net and drives a net, and a net of NOTs reading
/// nets a, b, ... is on unless all of them are: NAND(a, b, ...), at one NOT per input. Nets are named by the drivers
/// joined in them ("n3+n4"); a source on its own is a net too, and any number of NOTs may read one net.
/// </summary>
sealed class Ckt
{
    readonly List<string> _lines = new();
    int _n;

    public string[] Spec => [.. _lines];

    public static string Join(params string[] drivers) => string.Join("+", drivers.Where(d => d.Length > 0));

    /// <summary>A NOT reading net x; returns its output, a driver to join into a net.</summary>
    public string Not(string x) { string n = Reserve(); Def(n, x); return n; }

    /// <summary>A NOT whose input is set later with <see cref="Def"/>, for loops.</summary>
    public string Reserve() => $"n{_n++}";
    public void Def(string not, string net) => _lines.Add($"{not}={net}");
    public void Out(int k, string net) => _lines.Add($"o{k}={net}");

    /// <summary>New NOTs reading each net a driver-joined net is made of: for a net "n3+n4", NOTs reading n3's and n4's nets.</summary>
    public string NotsOf(string net) => Join([.. _lines.Where(l => net.Split('+').Contains(l[..l.IndexOf('=')])).Select(l => Not(l[(l.IndexOf('=') + 1)..]))]);

    public string Nand(params string[] nets) => Join([.. nets.Select(Not)]);
    public string Inv(string x) => Not(x);
    public string And(string a, string b) => Not(Nand(a, b));

    /// <summary>XOR's pieces: t = NAND(a, b), u = NAND(a, t) = not (a and not b), v = NAND(b, t).</summary>
    public (string U, string V, string T) XorParts(string a, string b)
    {
        string t = Nand(a, b);
        return (Nand(a, t), Nand(b, t), t);
    }

    public string Xor(string a, string b) { var (u, v, _) = XorParts(a, b); return Nand(u, v); }

    /// <summary>Sum and carry; the carry net is NOT of the XOR's t.</summary>
    public (string Sum, string Carry) Half(string a, string b)
    {
        var (u, v, t) = XorParts(a, b);
        return (Nand(u, v), Inv(t));
    }

    /// <summary>The nine-NAND full adder, giving the last two NANDs before the sum (sum = NAND of them) and the carry.</summary>
    public (string Y2, string Y3, string Carry) FullParts(string a, string b, string cin)
    {
        var (x2, x3, x1) = XorParts(a, b);
        string s1 = Nand(x2, x3);
        var (y2, y3, y1) = XorParts(s1, cin);
        return (y2, y3, Nand(x1, y1));
    }

    public (string Sum, string Carry) Full(string a, string b, string cin)
    {
        var (y2, y3, co) = FullParts(a, b, cin);
        return (Nand(y2, y3), co);
    }

    /// <summary>Four NANDs: while e is on, Q follows d; while it's off, Q keeps its value.</summary>
    public (string Q, string Qb) DLatch(string d, string e)
    {
        string s = Nand(d, e), r = Nand(s, e);
        string q1 = Reserve(), q2 = Reserve(), b1 = Reserve(), b2 = Reserve();
        string q = Join(q1, q2), qb = Join(b1, b2);
        Def(q1, s); Def(q2, qb); Def(b1, r); Def(b2, q);
        return (q, qb);
    }

    /// <summary>A latch where reset wins: Q = not r and (s or Q). s and r are drivers; returns Q's net.</summary>
    public string ResetLatch(string s, string r)
    {
        string loop = Reserve(), q = Reserve();
        string w = Join(r, Not(Join(s, loop)));
        Def(loop, w); Def(q, w);
        return q;
    }

    /// <summary>Drivers carrying CLR for k flip-flops: CLR itself when there's one, else copies from its opposite.</summary>
    public string[] Clears(string clr, int k)
    {
        if (k == 1) return [clr];
        string inv = Inv(clr);
        return [.. Enumerable.Range(0, k).Select(_ => Not(inv))];
    }

    /// <summary>
    /// The six-NAND edge-triggered flip-flop: Q takes D when clk turns on. clr is a driver (or a source) joined into Qb's
    /// net, which turns Q off while clk is off. D is a NOT to <see cref="Def"/> afterwards, so it can come from a loop.
    /// </summary>
    public (string Q, string Qb, string D) Dff(string clk, string clr)
    {
        string g1a = Reserve(), g1b = Reserve(), g2a = Reserve(), g2b = Reserve(), g3a = Reserve(), g3b = Reserve(), g3c = Reserve(),
               g4a = Reserve(), g4b = Reserve(), qa = Reserve(), qb = Reserve(), ra = Reserve(), rb = Reserve();
        string g1 = Join(g1a, g1b), g2 = Join(g2a, g2b), g3 = Join(g3a, g3b, g3c), g4 = Join(g4a, g4b);
        string q = Join(qa, qb), qbar = Join(ra, rb, clr);
        Def(g1a, g4); Def(g1b, g2);
        Def(g2a, g1); Def(g2b, clk);
        Def(g3a, g2); Def(g3b, clk); Def(g3c, g4);
        Def(g4a, g3);
        Def(qa, g2); Def(qb, qbar);
        Def(ra, g3); Def(rb, q);
        return (q, qbar, g4b);
    }
}
