using Gate;
using Gate.Rendering;
using Gate.Sim;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

if (args.Contains("--selftest"))
    return SelfTest.Run() | SelfTest.TileTest();
if (args.Contains("--seed-solutions"))
    return SelfTest.SeedSolutions(args.SkipWhile(a => a != "--seed-solutions").Skip(1).FirstOrDefault());

bool validation = args.Contains("--validate") || Environment.GetEnvironmentVariable("GATE_VULKAN_VALIDATION") == "1";

var options = WindowOptions.DefaultVulkan;
options.Size = new Vector2D<int>(1600, 920);
options.Title = "GATE - a logic puzzle";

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

/// <summary>Builds a reference solution for every level and checks that it passes, to validate levels and the simulator.</summary>
static class SelfTest
{
    static readonly Dictionary<string, string[]> Solutions = new()
    {
        ["not"] = ["0: A=i0 W=1", "o0=g0"],
        ["and"] = ["0: A=i0 B=i1 Z=1", "o0=g0"],
        ["xor"] = ["0: A=i0 B=i1 X=1 Y=1", "o0=g0"],
        ["and3"] = ["0: A=i0 B=i1 Z=i2", "o0=g0"],
        ["mux2"] = ["0: A=i0 W=i1 Y=i2", "o0=g0"],
        ["maj"] = ["0: A=i0 B=i1 X=i2 Y=i2 Z=1", "o0=g0"],
        ["half"] = ["0: A=i0 B=i1 X=1 Y=1", "1: A=i0 B=i1 Z=1", "o0=g0", "o1=g1"],
        ["par3"] = ["0: A=i2 W=1", "1: A=i0 B=i1 W=i2 X=g0 Y=g0 Z=i2", "o0=g1"],
        ["full"] = ["0: A=i2 W=1", "1: A=i0 B=i1 W=i2 X=g0 Y=g0 Z=i2", "2: A=i0 B=i1 X=i2 Y=i2 Z=1", "o0=g1", "o1=g2"],
        ["mux4"] = ["0: A=i0 B=i1 W=i2 X=i3 Y=i4 Z=i5", "o0=g0"],
        ["par4"] = ["0: A=i0 B=i1 X=1 Y=1", "1: A=i3 W=1", "2: A=g0 B=i2 W=i3 X=g1 Y=g1 Z=i3", "o0=g2"],
        ["cmp"] = ["0: A=i1 B=i3 Y=1", "1: A=i0 B=i2 W=g0 Y=1 Z=g0", "2: A=i1 B=i3 W=1 Z=1", "3: A=i0 B=i2 W=g2 Z=g2", "o0=g1", "o1=g3"],
        ["add2"] = ["0: A=i1 B=i3 X=1 Y=1", "1: A=i1 B=i3 Z=1", "2: A=i1 B=i3 W=1 X=1 Y=1", "3: A=i0 B=i2 W=g1 X=g2 Y=g2 Z=g1",
                    "4: A=i0 B=i2 X=g1 Y=g1 Z=1", "o0=g4", "o1=g3", "o2=g0"],
        ["latch"] = ["0: A=i1 W=g0 Y=i0", "o0=g0"],
        ["toggle"] = ["0: A=i0 B=g1 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "o0=g1"],
        ["counter"] = ["0: A=i0 B=g1 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "2: A=g1 B=g3 W=g2 X=g2 Y=1", "3: A=g1 W=g2 Y=g3", "o0=g3", "o1=g1"],
    };

    public static int Run()
    {
        int failed = 0;
        foreach (var level in Levels.All())
        {
            if (level.Tests.Count == 0) continue;
            if (!Solutions.TryGetValue(level.Id, out var spec))
            {
                Console.WriteLine($"{level.Id,-8} no reference solution");
                failed++;
                continue;
            }
            var c = Build(level, spec);
            var results = Verifier.Run(c, level, out int failures);
            int used = c.UsedCount();
            bool ok = failures == 0 && used <= level.Par;
            Console.WriteLine($"{level.Id,-8} {(ok ? "OK  " : "FAIL")} {results.Length - failures}/{results.Length} rows, {used} gates (par {level.Par})" +
                              (failures > 0 ? "  results: " + string.Join(",", results) : ""));
            if (!ok) failed++;
        }
        Console.WriteLine(failed == 0 ? "All reference solutions pass." : $"{failed} level(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// Dev aid: writes every reference solution into the save file (set GATE_SAVE_PATH to keep your own save
    /// untouched), optionally opening on the given level id.
    /// </summary>
    public static int SeedSolutions(string? startLevel)
    {
        var save = SaveData.Load();
        foreach (var level in Levels.All())
            if (Solutions.TryGetValue(level.Id, out var spec))
                save.Circuits[level.Id] = CircuitDto.From(Build(level, spec));
        if (startLevel is not null) save.LastLevel = startLevel;
        save.Write();
        Console.WriteLine($"Wrote reference solutions to {SaveData.FilePath}");
        return 0;
    }

    /// <summary>Checks tile wiring: an AND gate wired with tiles, where the two input wires cross.</summary>
    public static int TileTest()
    {
        var level = Levels.All().First(l => l.Id == "and");
        int failed = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}");
            if (!ok) failed++;
        }

        foreach (bool cross in new[] { true, false })
        {
            var c = new Circuit(level.Cols, level.Rows, level.Inputs.Length, level.Outputs.Length);
            var t = new TileBoard(level.Cols, level.Rows, level.Gap, level.Inputs.Length, level.Outputs.Length);
            c.Gates[0].Fixed[GateCell.Z] = true; // AND

            var inA = t.PinTile(new PinRef(PinKind.LevelIn, 0));
            var inB = t.PinTile(new PinRef(PinKind.LevelIn, 1));
            var pinA = t.PinTile(new PinRef(PinKind.GateIn, 0, GateCell.A));
            var pinB = t.PinTile(new PinRef(PinKind.GateIn, 0, GateCell.B));
            var gOut = t.PinTile(new PinRef(PinKind.GateOut, 0));
            var lOut = t.PinTile(new PinRef(PinKind.LevelOut, 0));

            // input A: right to column pinA.X-1, up to pin A's row, right into pin A
            t.Link(inA.X, inA.Y, inA.Side);
            Paint(t, (inA.X, inA.Y), (pinA.X - 1, inA.Y), (pinA.X - 1, pinA.Y), (pinA.X, pinA.Y));
            t.Link(pinA.X, pinA.Y, pinA.Side);
            // input B: right to column pinB.X-2, up to pin B's row, right into pin B.
            // This crosses wire A twice: once on A's horizontal run, once on A's vertical run.
            t.Link(inB.X, inB.Y, inB.Side);
            Paint(t, (inB.X, inB.Y), (pinB.X - 2, inB.Y), (pinB.X - 2, pinB.Y), (pinB.X, pinB.Y));
            t.Link(pinB.X, pinB.Y, pinB.Side);
            t.Cross[t.Index(pinB.X - 2, inA.Y)] = cross;
            t.Cross[t.Index(pinA.X - 1, pinB.Y)] = cross;
            // output: down from the gate output, then right to the output terminal
            t.Link(gOut.X, gOut.Y, gOut.Side);
            Paint(t, (gOut.X, gOut.Y), (gOut.X, lOut.Y), (lOut.X, lOut.Y));
            t.Link(lOut.X, lOut.Y, lOut.Side);

            int shorts = t.Compile(c);
            var results = Verifier.Run(c, level, out int failures);
            if (cross)
            {
                Check(shorts == 0, "crossing: no shorts");
                Check(failures == 0, $"crossing: AND passes ({results.Length - failures}/{results.Length})");
                var copy = new TileBoard(level.Cols, level.Rows, level.Gap, level.Inputs.Length, level.Outputs.Length);
                Check(copy.Load(t.Serialize()) && copy.Serialize() == t.Serialize(), "serialize round trip");
            }
            else
            {
                Check(shorts == 1, $"junction: inputs shorted ({shorts} short)");
                Check(c.Gates[0].Drivers[GateCell.A].IsNone && c.Gates[0].Drivers[GateCell.B].IsNone, "junction: shorted pins undriven");
            }
        }
        Console.WriteLine(failed == 0 ? "Tile tests pass." : $"{failed} tile check(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Links tiles along straight segments between the given corner points.</summary>
    static void Paint(TileBoard t, params (int X, int Y)[] corners)
    {
        for (int i = 0; i + 1 < corners.Length; i++)
        {
            var (x, y) = corners[i];
            var to = corners[i + 1];
            while ((x, y) != to)
            {
                byte side = to.X > x ? TileBoard.E : to.X < x ? TileBoard.W : to.Y > y ? TileBoard.S : TileBoard.N;
                t.Link(x, y, side);
                var (dx, dy) = TileBoard.Step(side);
                x += dx;
                y += dy;
            }
        }
    }

    static Circuit Build(Level level, string[] spec)
    {
        var c = new Circuit(level.Cols, level.Rows, level.Inputs.Length, level.Outputs.Length);
        foreach (var line in spec)
        {
            if (line.StartsWith('o'))
            {
                var parts = line.Split('=');
                c.OutputDrivers[int.Parse(parts[0][1..])] = ParseNode(parts[1]);
                continue;
            }
            var head = line.Split(':');
            var gate = c.Gates[int.Parse(head[0])];
            foreach (var token in head[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = token.Split('=');
                int pin = "ABWXYZ".IndexOf(kv[0][0]);
                if (kv[1] is "0" or "1") gate.Fixed[pin] = kv[1] == "1";
                else gate.Drivers[pin] = ParseNode(kv[1]);
            }
        }
        return c;
    }

    static Node ParseNode(string s) => s[0] == 'g' ? Node.Gate(int.Parse(s[1..])) : Node.Input(int.Parse(s[1..]));
}
