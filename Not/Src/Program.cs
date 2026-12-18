using Not;
using Not.Render;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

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
        ["mux"] = ["n0=i0", "n1=i2", "n2=n1", "n3=n0+n2", "n4=i1", "n5=i2", "n6=n4+n5", "o0=n3+n6"],
        ["dlatch"] = ["n0=i0", "n1=i1", "n2=n0+n1", "n3=i0", "n4=n3", "n5=i1", "n6=n4+n5", "n7=n6+n8", "n8=n2+n7", "o0=n7"],
        ["half"] = [.. Apart, "o0=n3+n7", "n8=i0", "n9=i1", "n10=n8+n9", "o1=n10"],
    };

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
            if (!Solutions.TryGetValue(level.Id, out var spec))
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
