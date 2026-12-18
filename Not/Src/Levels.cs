namespace Not;

public sealed record TestRow(bool[] In, bool[] Out);

/// <summary>
/// A source or destination fixed in a level: its cell, the face it drives (source) or reads (destination), and a
/// destination's colour, which the player can't change.
/// </summary>
public sealed record Terminal(string Name, Int3 Pos, int Face, int Tint = 0);

public sealed class Level
{
    public required string Id;
    public required string Name;
    public string Description = "";
    /// <summary>The area the puzzle is laid out in, for placing the camera; cubes may go anywhere.</summary>
    public int W = 7, H = 3, D = 7;
    public Terminal[] Inputs = [];
    public Terminal[] Outputs = [];
    public List<TestRow> Tests = new();
    public int Par;
    public bool Sequential;
    public bool Sandbox;

    /// <summary>A fresh board with this level's sources and destinations locked in place.</summary>
    public Board NewBoard()
    {
        var b = new Board();
        for (int i = 0; i < Inputs.Length; i++)
            b.Cubes[Inputs[i].Pos] = new Cube(CubeKind.Source, Orient.Facing(Kinds.SourceOut, Inputs[i].Face), i, Locked: true);
        for (int i = 0; i < Outputs.Length; i++)
            b.Cubes[Outputs[i].Pos] = new Cube(CubeKind.Dest, Orient.Facing(Kinds.DestIn, Outputs[i].Face), i, Locked: true, Tint: Outputs[i].Tint);
        return b;
    }
}

public static class Levels
{
    public const int PerChapter = 8;
    public static readonly string[] Chapters =
        ["FIRST CUBES", "LOGIC", "SEVERAL OUTPUTS", "THREE INPUTS", "FOUR INPUTS", "MEMORY", "ARITHMETIC", "CLOCKWORK"];

    public static int ChapterOf(int li) => Math.Clamp(li, 0, Chapters.Length * PerChapter - 1) / PerChapter;

    static bool[] Bits(int v, int n) => Enumerable.Range(0, n).Select(i => ((v >> (n - 1 - i)) & 1) == 1).ToArray();

    /// <summary>Every combination of the inputs (first input is the most significant bit).</summary>
    static List<TestRow> Table(int inputs, Func<bool[], bool[]> f) =>
        Enumerable.Range(0, 1 << inputs).Select(v => { var i = Bits(v, inputs); return new TestRow(i, f(i)); }).ToList();

    static TestRow Row(string ins, string outs) => new(ins.Select(c => c == '1').ToArray(), outs.Select(c => c == '1').ToArray());

    // Terminals on the edges of the puzzle's area, each facing into it.
    static Terminal Front(string n, int x, int y) => new(n, new(x, y, 0), Face.PZ);                  // sources usually: z = 0, facing +Z
    static Terminal Back(string n, int x, int y, int d) => new(n, new(x, y, d - 1), Face.NZ);       // destinations usually: z = D-1, facing -Z
    static Terminal Left(string n, int y, int z) => new(n, new(0, y, z), Face.PX);
    static Terminal Right(string n, int y, int z, int w) => new(n, new(w - 1, y, z), Face.NX);
    static Terminal Top(string n, int x, int z, int h) => new(n, new(x, h - 1, z), Face.NY);

    /// <summary>Sources along the front edge on floor y, two cells apart and centred in a puzzle w wide.</summary>
    static Terminal[] FrontRow(int w, int y, params string[] names) =>
        names.Select((n, i) => Front(n, (w - (2 * names.Length - 1)) / 2 + 2 * i, y)).ToArray();

    /// <summary>Destinations along the back edge on floor y, two cells apart and centred.</summary>
    static Terminal[] BackRow(int w, int d, int y, params string[] names) =>
        names.Select((n, i) => Back(n, (w - (2 * names.Length - 1)) / 2 + 2 * i, y, d)).ToArray();

    /// <summary>The number some inputs make, the first the most significant.</summary>
    static int Num(bool[] x, int from, int count) => Enumerable.Range(from, count).Aggregate(0, (v, i) => v * 2 + (x[i] ? 1 : 0));

    /// <summary>
    /// Rows for a clocked machine whose inputs are its data bits, then CLK, then CLR. CLR is on for the first row, so
    /// everything starts settled; then each data value is set with CLK off and clocked in, and every other time the data
    /// changes again while CLK is still on, which must do nothing. Halfway through, CLR clears it once more.
    /// </summary>
    static List<TestRow> Clocked(int dataBits, int outBits, int[] data, Func<int, int, int> next, Func<int, int>? show = null)
    {
        show ??= s => s;
        var rows = new List<TestRow>();
        void Add(int d, bool clk, bool clr, int st) => rows.Add(new([.. Bits(d, dataBits), clk, clr], Bits(show(st), outBits)));
        int s = 0;
        Add(0, false, true, 0);
        Add(0, false, false, 0);
        for (int i = 0; i < data.Length; i++)
        {
            if (i == data.Length / 2 + 1) { Add(0, false, true, s = 0); Add(0, false, false, 0); }
            Add(data[i], false, false, s);
            s = next(s, data[i]);
            Add(data[i], true, false, s);
            if (dataBits > 0 && i % 2 == 1) Add(data[i] ^ ((1 << dataBits) - 1), true, false, s);
        }
        return rows;
    }

    public static Level Sandbox() => new()
    {
        Id = "sandbox", Name = "SANDBOX", Sandbox = true, W = 15, H = 9, D = 15,
        Description = "Build anything. Place sources and destinations from the palette; Ctrl+click a source to switch it.",
    };

    public static List<Level> All() =>
    [
        // ---- 1. FIRST CUBES
        new()
        {
            Id = "wire", Name = "WIRE", Par = 0, W = 5, H = 1, D = 5,
            Inputs = [Front("A", 2, 0)], Outputs = [Back("Q", 2, 0, 5)],
            Description = "Q is on when A is on.\n\nDrag from A to Q to draw a WIRE (1). Each cube you pass through links to the one before it. Drag back to undo a step.",
            Tests = Table(1, x => [x[0]]),
        },
        new()
        {
            Id = "turn", Name = "TURN", Par = 0, W = 5, H = 1, D = 5,
            Inputs = [Front("A", 1, 0)], Outputs = [Right("Q", 0, 3, 5)],
            Description = "Q is on when A is on.\n\nWires turn wherever you turn: drag along the path and the cubes bend to follow it.",
            Tests = Table(1, x => [x[0]]),
        },
        new()
        {
            Id = "climb", Name = "CLIMB", Par = 0, W = 5, H = 4, D = 5,
            Inputs = [Front("A", 2, 0)], Outputs = [Back("Q", 2, 3, 5)],
            Description = "Q is on when A is on.\n\nQ is three floors up. While dragging, scroll the wheel up to take the wire up a floor, or down to take it down (E and Q do the same).",
            Tests = Table(1, x => [x[0]]),
        },
        new()
        {
            Id = "split", Name = "SPLIT", Par = 0, W = 7, H = 3, D = 5,
            Inputs = [Front("A", 3, 1)], Outputs = [Left("Q0", 0, 2), Back("Q1", 3, 2, 5), Right("Q2", 0, 2, 7)],
            Description = "Every Q is on when A is on.\n\nA signal can go to as many places as you like: start a new drag from a wire cube to branch off it.",
            Tests = Table(1, x => [x[0], x[0], x[0]]),
        },
        new()
        {
            Id = "not", Name = "NOT", Par = 1, W = 5, H = 2, D = 5,
            Inputs = [Front("A", 2, 0)], Outputs = [Back("Q", 2, 1, 5)],
            Description = "Q is on when A is off.\n\nA NOT cube (2) reads its back face and drives its front face with the opposite. The arrow on it points from input to output. Draw a straight wire, then click it with NOT to drop one in.",
            Tests = Table(1, x => [!x[0]]),
        },
        new()
        {
            Id = "or", Name = "OR", Par = 0, W = 5, H = 2, D = 5,
            Inputs = [Front("A", 1, 0), Front("B", 3, 1)], Outputs = [Back("Q", 2, 0, 5)],
            Description = "Q is on when A or B is on.\n\nWhere two signals meet, the wire is on when either is: joining wires makes an OR.",
            Tests = Table(2, x => [x[0] || x[1]]),
        },
        new()
        {
            Id = "swap", Name = "SWAP", Par = 0, W = 5, H = 2, D = 5,
            Inputs = [Front("A", 1, 0), Front("B", 3, 0)], Outputs = [Back("Q0", 1, 0, 5), Back("Q1", 3, 0, 5)],
            Description = "Q0 = B and Q1 = A.\n\nThe paths must cross, but a cube joins all its links. Take one path up a floor (scroll while dragging) and pass it over the other.",
            Tests = Table(2, x => [x[1], x[0]]),
        },
        new()
        {
            Id = "nor", Name = "NOR", Par = 1, W = 5, H = 2, D = 5,
            Inputs = [Front("A", 1, 0), Front("B", 3, 0)], Outputs = [Back("Q", 2, 1, 5)],
            Description = "Q is on when neither A nor B is on.",
            Tests = Table(2, x => [!(x[0] || x[1])]),
        },

        // ---- 2. LOGIC
        new()
        {
            Id = "nand", Name = "NAND", Par = 2, W = 7, H = 2, D = 7,
            Inputs = [Front("A", 2, 0), Front("B", 4, 0)], Outputs = [Back("Q", 3, 0, 7)],
            Description = "Q is off only when A and B are both on.",
            Tests = Table(2, x => [!(x[0] && x[1])]),
        },
        new()
        {
            Id = "and", Name = "AND", Par = 3, W = 7, H = 2, D = 7,
            Inputs = [Front("A", 2, 0), Front("B", 4, 0)], Outputs = [Back("Q", 3, 0, 7)],
            Description = "Q is on when A and B are both on.",
            Tests = Table(2, x => [x[0] && x[1]]),
        },
        new()
        {
            Id = "imply", Name = "IMPLY", Par = 1, W = 7, H = 2, D = 7,
            Inputs = [Front("A", 2, 0), Front("B", 4, 1)], Outputs = [Back("Q", 3, 0, 7)],
            Description = "Q is off only when A is on and B is off.",
            Tests = Table(2, x => [!x[0] || x[1]]),
        },
        new()
        {
            Id = "both", Name = "BOTH WAYS", Par = 1, W = 5, H = 2, D = 5,
            Inputs = [Front("A", 2, 0)], Outputs = [Back("Q0", 1, 0, 5), Back("Q1", 3, 0, 5)],
            Description = "Q0 = A and Q1 = not A.",
            Tests = Table(1, x => [x[0], !x[0]]),
        },
        new()
        {
            Id = "copy", Name = "COPY", Par = 2, W = 7, H = 2, D = 7,
            Inputs = [Front("A", 2, 0), Front("B", 4, 0)], Outputs = [Back("Q0", 2, 0, 7), Back("Q1", 4, 0, 7)],
            Description = "Q0 = A or B, and Q1 = A.\n\nJoining A to B makes all of A's wire A or B, Q1 included. Two NOTs in a row give a copy of A that can join B on its own.",
            Tests = Table(2, x => [x[0] || x[1], x[0]]),
        },
        new()
        {
            Id = "inhibit", Name = "INHIBIT", Par = 2, W = 7, H = 2, D = 7,
            Inputs = [Front("A", 2, 0), Front("B", 4, 0)], Outputs = [Back("Q", 3, 1, 7)],
            Description = "Q is on when A is on and B is off.",
            Tests = Table(2, x => [x[0] && !x[1]]),
        },
        new()
        {
            Id = "and3", Name = "AND3", Par = 4, W = 7, H = 3, D = 7,
            Inputs = [Front("A", 1, 0), Front("B", 3, 1), Front("C", 5, 2)], Outputs = [Back("Q", 3, 1, 7)],
            Description = "Q is on when A, B and C are all on.",
            Tests = Table(3, x => [x[0] && x[1] && x[2]]),
        },
        new()
        {
            Id = "trio", Name = "TRIO", Par = 1, W = 7, H = 5, D = 7,
            Inputs = [Left("A", 2, 3), Top("B", 3, 3, 5), Right("C", 0, 3, 7)], Outputs = [Back("Q", 3, 2, 7)],
            Description = "Q is on when none of A, B and C is on.\n\nThey come from three sides.",
            Tests = Table(3, x => [!(x[0] || x[1] || x[2])]),
        },

        // ---- 3. SEVERAL OUTPUTS
        new()
        {
            Id = "nots", Name = "TWO NOTS", Par = 2, W = 7, H = 2, D = 5,
            Inputs = FrontRow(7, 0, "A", "B"), Outputs = BackRow(7, 5, 0, "Q0", "Q1"),
            Description = "Q0 = not A, and Q1 = not B.\n\nThis chapter's puzzles have more than one output to drive at once.",
            Tests = Table(2, x => [!x[0], !x[1]]),
        },
        new()
        {
            Id = "andor", Name = "AND & OR", Par = 7, W = 9, H = 3, D = 9,
            Inputs = [Front("A", 3, 0), Front("B", 5, 0)], Outputs = [Back("AND", 3, 0, 9), Back("OR", 5, 0, 9)],
            Description = "AND = A and B, OR = A or B.",
            Tests = Table(2, x => [x[0] && x[1], x[0] || x[1]]),
        },
        new()
        {
            Id = "apart", Name = "APART", Par = 8, W = 9, H = 3, D = 9,
            Inputs = [Front("A", 3, 0), Front("B", 5, 0)], Outputs = [Back("Q0", 3, 0, 9), Back("Q1", 5, 0, 9)],
            Description = "Q0 = A and not B; Q1 = B and not A.",
            Tests = Table(2, x => [x[0] && !x[1], !x[0] && x[1]]),
        },
        new()
        {
            Id = "xor", Name = "XOR", Par = 8, W = 9, H = 3, D = 9,
            Inputs = [Front("A", 3, 0), Front("B", 5, 0)], Outputs = [Back("Q", 4, 1, 9)],
            Description = "Q is on when A and B differ.",
            Tests = Table(2, x => [x[0] ^ x[1]]),
        },
        new()
        {
            Id = "xnor", Name = "SAME", Par = 8, W = 9, H = 3, D = 9,
            Inputs = [Front("A", 3, 0), Front("B", 5, 0)], Outputs = [Back("Q", 4, 1, 9)],
            Description = "Q is on when A and B are the same.",
            Tests = Table(2, x => [x[0] == x[1]]),
        },
        new()
        {
            Id = "half", Name = "HALF ADDER", Par = 9, W = 11, H = 4, D = 11,
            Inputs = [Front("A", 4, 0), Front("B", 6, 0)], Outputs = [Back("SUM", 4, 0, 11), Back("CARRY", 6, 0, 11)],
            Description = "SUM = A xor B, CARRY = A and B: one-bit addition.",
            Tests = Table(2, x => [x[0] ^ x[1], x[0] && x[1]]),
        },
        new()
        {
            Id = "hsub", Name = "HALF SUBTRACTOR", Par = 9, W = 9, H = 3, D = 9,
            Inputs = FrontRow(9, 0, "A", "B"), Outputs = BackRow(9, 9, 0, "DIFF", "BORROW"),
            Description = "DIFF = A xor B, and BORROW = B and not A: one bit of A minus B.",
            Tests = Table(2, x => [x[0] ^ x[1], !x[0] && x[1]]),
        },
        new()
        {
            Id = "cmp1", Name = "COMPARE", Par = 11, W = 9, H = 3, D = 9,
            Inputs = FrontRow(9, 0, "A", "B"), Outputs = BackRow(9, 9, 0, "LESS", "SAME", "MORE"),
            Description = "LESS is on when A is off and B is on, MORE when A is on and B is off, and SAME when they match.\n\nA net can feed as many NOTs as you like, so build each piece once and read it everywhere.",
            Tests = Table(2, x => [!x[0] && x[1], x[0] == x[1], x[0] && !x[1]]),
        },

        // ---- 4. THREE INPUTS
        new()
        {
            Id = "aorc", Name = "EITHER WAY", Par = 3, W = 7, H = 3, D = 7,
            Inputs = [Front("A", 2, 0), Front("B", 4, 0), Left("C", 1, 3)], Outputs = [Back("Q", 3, 0, 7)],
            Description = "Q is on when A and B are both on, or when C is on.",
            Tests = Table(3, x => [(x[0] && x[1]) || x[2]]),
        },
        new()
        {
            Id = "mux", Name = "SELECT", Par = 6, W = 9, H = 3, D = 9,
            Inputs = [Front("A", 2, 0), Front("B", 6, 0), Front("S", 4, 2)], Outputs = [Back("Q", 4, 0, 9)],
            Description = "Q = A when S is off, and B when S is on.",
            Tests = Table(3, x => [x[2] ? x[1] : x[0]]),
        },
        new()
        {
            Id = "major", Name = "MAJORITY", Par = 9, W = 9, H = 3, D = 9,
            Inputs = FrontRow(9, 0, "A", "B", "C"), Outputs = [Back("Q", 4, 0, 9)],
            Description = "Q is on when at least two of A, B and C are on.",
            Tests = Table(3, x => [x.Count(b => b) >= 2]),
        },
        new()
        {
            Id = "alike", Name = "ALL ALIKE", Par = 11, W = 9, H = 3, D = 9,
            Inputs = FrontRow(9, 0, "A", "B", "C"), Outputs = [Back("Q", 4, 0, 9)],
            Description = "Q is on when A, B and C are all on, or all off.",
            Tests = Table(3, x => [x[0] == x[1] && x[1] == x[2]]),
        },
        new()
        {
            Id = "decode", Name = "DECODER", Par = 13, W = 11, H = 3, D = 9,
            Inputs = FrontRow(11, 0, "A", "B"), Outputs = BackRow(11, 9, 0, "Y0", "Y1", "Y2", "Y3"),
            Description = "A and B make a number from 0 to 3 (A is worth 2, B is worth 1). Only the Y with that number is on.",
            Tests = Table(2, x => Enumerable.Range(0, 4).Select(k => (x[0] ? 2 : 0) + (x[1] ? 1 : 0) == k).ToArray()),
        },
        new()
        {
            Id = "onehot", Name = "ONLY ONE", Par = 15, W = 9, H = 3, D = 9,
            Inputs = FrontRow(9, 0, "A", "B", "C"), Outputs = [Back("Q", 4, 1, 9)],
            Description = "Q is on when exactly one of A, B and C is on.",
            Tests = Table(3, x => [x.Count(b => b) == 1]),
        },
        new()
        {
            Id = "xor3", Name = "PARITY", Par = 16, W = 9, H = 3, D = 9,
            Inputs = FrontRow(9, 0, "A", "B", "C"), Outputs = [Back("Q", 4, 1, 9)],
            Description = "Q is on when an odd number of A, B and C are on.",
            Tests = Table(3, x => [x[0] ^ x[1] ^ x[2]]),
        },
        new()
        {
            Id = "full", Name = "FULL ADDER", Par = 18, W = 11, H = 4, D = 11,
            Inputs = FrontRow(11, 0, "A", "B", "CIN"), Outputs = BackRow(11, 11, 0, "SUM", "COUT"),
            Description = "Add three bits: SUM is on when an odd number of A, B and CIN are on, COUT when two or more are.\n\nTwo half adders and an OR make one, and their pieces can share.",
            Tests = Table(3, x => [x[0] ^ x[1] ^ x[2], x.Count(b => b) >= 2]),
        },

        // ---- 5. FOUR INPUTS
        new()
        {
            Id = "and4", Name = "AND4", Par = 5, W = 9, H = 3, D = 7,
            Inputs = FrontRow(9, 0, "A", "B", "C", "D"), Outputs = [Back("Q", 4, 1, 7)],
            Description = "Q is on when A, B, C and D are all on.",
            Tests = Table(4, x => [x.All(b => b)]),
        },
        new()
        {
            Id = "gt2", Name = "GREATER", Par = 10, W = 11, H = 3, D = 9,
            Inputs = FrontRow(11, 0, "A1", "A0", "B1", "B0"), Outputs = [Back("GT", 5, 0, 9)],
            Description = "A1 A0 and B1 B0 are two-bit numbers (the 1 bit is worth 2). GT is on when A is greater than B.",
            Tests = Table(4, x => [Num(x, 0, 2) > Num(x, 2, 2)]),
        },
        new()
        {
            Id = "eq2", Name = "EQUAL", Par = 17, W = 11, H = 3, D = 9,
            Inputs = FrontRow(11, 0, "A1", "A0", "B1", "B0"), Outputs = [Back("EQ", 5, 1, 9)],
            Description = "EQ is on when the two-bit numbers A1 A0 and B1 B0 are equal.",
            Tests = Table(4, x => [Num(x, 0, 2) == Num(x, 2, 2)]),
        },
        new()
        {
            Id = "mux4", Name = "FOUR-WAY SELECT", Par = 18, W = 13, H = 4, D = 11,
            Inputs = [Left("S1", 0, 4), Left("S0", 0, 6), .. FrontRow(13, 0, "D0", "D1", "D2", "D3")], Outputs = [Back("Q", 6, 0, 11)],
            Description = "S1 S0 make a number from 0 to 3, and Q shows the D with that number.",
            Tests = Table(6, x => [x[2 + Num(x, 0, 2)]]),
        },
        new()
        {
            Id = "inc3", Name = "INCREMENT", Par = 18, W = 9, H = 3, D = 9,
            Inputs = FrontRow(9, 0, "A2", "A1", "A0"), Outputs = BackRow(9, 9, 0, "Y2", "Y1", "Y0"),
            Description = "Y2 Y1 Y0 is one more than the number A2 A1 A0. After 7 comes 0.",
            Tests = Table(3, x => Bits((Num(x, 0, 3) + 1) % 8, 3)),
        },
        new()
        {
            Id = "prime", Name = "PRIME", Par = 19, W = 11, H = 3, D = 9,
            Inputs = FrontRow(11, 0, "A3", "A2", "A1", "A0"), Outputs = [Back("PRIME", 5, 0, 9)],
            Description = "A3 A2 A1 A0 is a number from 0 to 15. PRIME is on when it's prime: 2, 3, 5, 7, 11 or 13.",
            Tests = Table(4, x => [Num(x, 0, 4) is 2 or 3 or 5 or 7 or 11 or 13]),
        },
        new()
        {
            Id = "xor4", Name = "PARITY 4", Par = 24, W = 11, H = 3, D = 9,
            Inputs = FrontRow(11, 0, "A", "B", "C", "D"), Outputs = [Back("Q", 5, 1, 9)],
            Description = "Q is on when an odd number of A, B, C and D are on.",
            Tests = Table(4, x => [x.Count(b => b) % 2 == 1]),
        },
        new()
        {
            Id = "add2", Name = "TWO-BIT ADDER", Par = 27, W = 11, H = 4, D = 11,
            Inputs = FrontRow(11, 0, "A1", "A0", "B1", "B0"), Outputs = BackRow(11, 11, 0, "S2", "S1", "S0"),
            Description = "S2 S1 S0 = A1 A0 + B1 B0.\n\nA half adder for the low bits, then a full adder that takes its carry. Blueprints (Ctrl+B) save one to place again.",
            Tests = Table(4, x => Bits(Num(x, 0, 2) + Num(x, 2, 2), 3)),
        },

        // ---- 6. MEMORY
        new()
        {
            Id = "latch", Name = "LATCH", Par = 2, W = 7, H = 3, D = 7, Sequential = true,
            Inputs = [Front("S", 2, 0), Front("R", 4, 0)], Outputs = [Back("Q", 3, 0, 7)],
            Description = "S turns Q on and R turns it off; with both off, Q keeps its value.\n\nThe rows run in order without a reset. Feed a NOT's output back to where it comes from.",
            Tests = [Row("10", "1"), Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "1"), Row("00", "1"), Row("01", "0")],
        },
        new()
        {
            Id = "rlatch", Name = "RESET WINS", Par = 5, W = 7, H = 3, D = 7, Sequential = true,
            Inputs = FrontRow(7, 0, "S", "R"), Outputs = [Back("Q", 3, 0, 7)],
            Description = "S turns Q on and R turns it off; with both off, Q keeps its value. With both on, Q is off, and stays off when they let go together.\n\nThe rows run in order without a reset.",
            Tests = [Row("10", "1"), Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "1"), Row("11", "0"), Row("00", "0"),
                     Row("10", "1"), Row("11", "0"), Row("01", "0"), Row("10", "1"), Row("11", "0"), Row("10", "1")],
        },
        new()
        {
            Id = "dlatch", Name = "HOLD", Par = 8, W = 9, H = 3, D = 9, Sequential = true,
            Inputs = [Front("D", 3, 0), Front("E", 5, 0)], Outputs = [Back("Q", 4, 0, 9)],
            Description = "While E is on, Q follows D. While E is off, Q keeps the value it had.\n\nThe rows run in order without a reset.",
            Tests = [Row("11", "1"), Row("01", "0"), Row("11", "1"), Row("10", "1"), Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "0"), Row("11", "1")],
        },
        new()
        {
            Id = "rw", Name = "READ / WRITE", Par = 11, W = 9, H = 3, D = 9, Sequential = true,
            Inputs = FrontRow(9, 0, "D", "WRITE", "READ"), Outputs = [Back("OUT", 4, 0, 9)],
            Description = "While WRITE is on, the stored bit copies D. OUT shows the stored bit, but only while READ is on.\n\nThe rows run in order without a reset.",
            Tests = [Row("010", "0"), Row("000", "0"), Row("001", "0"), Row("110", "0"), Row("100", "0"), Row("001", "1"), Row("101", "1"),
                     Row("000", "0"), Row("011", "0"), Row("001", "0"), Row("111", "1"), Row("001", "1")],
        },
        new()
        {
            Id = "reg2", Name = "REGISTER", Par = 16, W = 11, H = 3, D = 9, Sequential = true,
            Inputs = FrontRow(11, 0, "D1", "D0", "EN"), Outputs = BackRow(11, 9, 0, "Q1", "Q0"),
            Description = "Two bits of memory. While EN is on, Q1 and Q0 copy D1 and D0; while it's off, they keep their values.\n\nThe rows run in order without a reset.",
            Tests = [Row("001", "00"), Row("000", "00"), Row("101", "10"), Row("100", "10"), Row("010", "10"), Row("011", "01"), Row("111", "11"),
                     Row("000", "11"), Row("001", "00"), Row("110", "00"), Row("011", "01")],
        },
        new()
        {
            Id = "order", Name = "IN ORDER", Par = 12, W = 9, H = 3, D = 9, Sequential = true,
            Inputs = FrontRow(9, 0, "A", "B", "RESET"), Outputs = [Back("OPEN", 4, 0, 9)],
            Description = "OPEN turns on, and stays on, when B is pressed after A has been. Pressing B first does nothing. RESET turns it all off.\n\nThe rows run in order without a reset of their own: they start with RESET on.",
            Tests = [Row("001", "0"), Row("000", "0"), Row("010", "0"), Row("000", "0"), Row("100", "0"), Row("000", "0"), Row("010", "1"),
                     Row("000", "1"), Row("100", "1"), Row("001", "0"), Row("000", "0"), Row("010", "0"), Row("100", "0"), Row("010", "1")],
        },
        new()
        {
            Id = "dff", Name = "FLIP-FLOP", Par = 13, W = 9, H = 3, D = 9, Sequential = true,
            Inputs = [Front("D", 4, 0), Left("CLK", 0, 4), Right("CLR", 0, 4, 9)], Outputs = [Back("Q", 4, 0, 9)],
            Description = "Q takes D's value at the moment CLK turns on, and keeps it until CLK turns on again: D changing at any other time does nothing. CLR turns Q off.\n\nEvery NOT starts on, so a loop nothing forces can flicker forever. The rows start with CLR on: let it settle every loop you build.",
            Tests = Clocked(1, 1, [1, 0, 1, 1, 0, 0, 1], (s, d) => d),
        },
        new()
        {
            Id = "toggle", Name = "TOGGLE", Par = 13, W = 9, H = 3, D = 9, Sequential = true,
            Inputs = [Left("CLK", 0, 4), Right("CLR", 0, 4, 9)], Outputs = [Back("Q", 4, 0, 9)],
            Description = "Q flips each time CLK turns on. CLR turns it off.",
            Tests = Clocked(0, 1, [0, 0, 0, 0, 0, 0, 0], (s, _) => 1 - s),
        },

        // ---- 7. ARITHMETIC
        new()
        {
            Id = "max2", Name = "BIGGER ONE", Par = 15, W = 13, H = 4, D = 11,
            Inputs = FrontRow(13, 0, "A1", "A0", "B1", "B0"), Outputs = BackRow(13, 11, 0, "M1", "M0"),
            Description = "M1 M0 is the bigger of the two-bit numbers A1 A0 and B1 B0.",
            Tests = Table(4, x => Bits(Math.Max(Num(x, 0, 2), Num(x, 2, 2)), 2)),
        },
        new()
        {
            Id = "fsub", Name = "FULL SUBTRACTOR", Par = 20, W = 11, H = 4, D = 11,
            Inputs = FrontRow(11, 0, "A", "B", "BIN"), Outputs = BackRow(11, 11, 0, "DIFF", "BOUT"),
            Description = "A minus B minus BIN, one bit of it: DIFF is on when an odd number of A, B and BIN are on, and BOUT when B and BIN add up to more than A.",
            Tests = Table(3, x => [x[0] ^ x[1] ^ x[2], (x[0] ? 1 : 0) - (x[1] ? 1 : 0) - (x[2] ? 1 : 0) < 0]),
        },
        new()
        {
            Id = "neg3", Name = "NEGATE", Par = 20, W = 9, H = 3, D = 9,
            Inputs = FrontRow(9, 0, "A2", "A1", "A0"), Outputs = BackRow(9, 9, 0, "Y2", "Y1", "Y0"),
            Description = "Y2 Y1 Y0 = 8 minus A2 A1 A0, in three bits (so 0 gives 0): the number that adds to A to make 0.",
            Tests = Table(3, x => Bits((8 - Num(x, 0, 3)) % 8, 3)),
        },
        new()
        {
            Id = "mul2", Name = "MULTIPLY", Par = 24, W = 13, H = 4, D = 13,
            Inputs = FrontRow(13, 0, "A1", "A0", "B1", "B0"), Outputs = BackRow(13, 13, 0, "P3", "P2", "P1", "P0"),
            Description = "P3 P2 P1 P0 = A1 A0 times B1 B0.",
            Tests = Table(4, x => Bits(Num(x, 0, 2) * Num(x, 2, 2), 4)),
        },
        new()
        {
            Id = "cmp2", Name = "COMPARE TWO BITS", Par = 27, W = 13, H = 4, D = 13,
            Inputs = FrontRow(13, 0, "A1", "A0", "B1", "B0"), Outputs = BackRow(13, 13, 0, "LESS", "SAME", "MORE"),
            Description = "Compare the two-bit numbers A1 A0 and B1 B0: one of LESS, SAME and MORE is on.",
            Tests = Table(4, x => [Num(x, 0, 2) < Num(x, 2, 2), Num(x, 0, 2) == Num(x, 2, 2), Num(x, 0, 2) > Num(x, 2, 2)]),
        },
        new()
        {
            Id = "sub2", Name = "TWO-BIT SUBTRACTOR", Par = 29, W = 13, H = 4, D = 13,
            Inputs = FrontRow(13, 0, "A1", "A0", "B1", "B0"), Outputs = BackRow(13, 13, 0, "D1", "D0", "BORROW"),
            Description = "D1 D0 = A1 A0 minus B1 B0, wrapping round in two bits. BORROW is on when B is the bigger one.",
            Tests = Table(4, x => [.. Bits((Num(x, 0, 2) - Num(x, 2, 2) + 4) % 4, 2), Num(x, 0, 2) < Num(x, 2, 2)]),
        },
        new()
        {
            Id = "count4", Name = "COUNT ONES", Par = 36, W = 13, H = 4, D = 13,
            Inputs = FrontRow(13, 0, "A", "B", "C", "D"), Outputs = BackRow(13, 13, 0, "N2", "N1", "N0"),
            Description = "N2 N1 N0 is how many of A, B, C and D are on.",
            Tests = Table(4, x => Bits(x.Count(b => b), 3)),
        },
        new()
        {
            Id = "add3", Name = "THREE-BIT ADDER", Par = 45, W = 15, H = 5, D = 15,
            Inputs = FrontRow(15, 0, "A2", "A1", "A0", "B2", "B1", "B0"), Outputs = BackRow(15, 15, 0, "S3", "S2", "S1", "S0"),
            Description = "S3 S2 S1 S0 = A2 A1 A0 + B2 B1 B0.",
            Tests = Table(6, x => Bits(Num(x, 0, 3) + Num(x, 3, 3), 4)),
        },

        // ---- 8. CLOCKWORK: each starts with CLR on, so every loop in it settles
        new()
        {
            Id = "pstream", Name = "RUNNING PARITY", Par = 21, W = 11, H = 3, D = 11, Sequential = true,
            Inputs = [Front("D", 5, 0), Left("CLK", 0, 5), Right("CLR", 0, 5, 11)], Outputs = [Back("Q", 5, 0, 11)],
            Description = "Each time CLK turns on, Q flips if D is on. So Q tells whether D has been on an odd number of times. CLR turns Q off.",
            Tests = Clocked(1, 1, [1, 0, 1, 1, 0, 1, 0, 0, 1], (s, d) => s ^ d),
        },
        new()
        {
            Id = "shift2", Name = "SHIFT", Par = 29, W = 11, H = 3, D = 11, Sequential = true,
            Inputs = [Front("D", 5, 0), Left("CLK", 0, 5), Right("CLR", 0, 5, 11)], Outputs = BackRow(11, 11, 0, "Q1", "Q2"),
            Description = "Each time CLK turns on, Q1 takes D's value and Q2 takes the value Q1 had. CLR turns both off.",
            Tests = Clocked(1, 2, [1, 0, 1, 1, 0, 0, 1, 0], (s, d) => d << 1 | s >> 1),
        },
        new()
        {
            Id = "gray", Name = "GRAY COUNTER", Par = 29, W = 11, H = 3, D = 11, Sequential = true,
            Inputs = [Left("CLK", 0, 5), Right("CLR", 0, 5, 11)], Outputs = BackRow(11, 11, 0, "G1", "G0"),
            Description = "Each time CLK turns on, G1 G0 steps through 00, 01, 11, 10 and round again: only one bit changes at a time. CLR goes back to 00.",
            Tests = Clocked(0, 2, [0, 0, 0, 0, 0, 0, 0], (s, _) => (s + 1) % 4, s => s ^ s >> 1),
        },
        new()
        {
            Id = "count2", Name = "COUNTER", Par = 37, W = 11, H = 4, D = 11, Sequential = true,
            Inputs = [Left("CLK", 0, 5), Right("CLR", 0, 5, 11)], Outputs = BackRow(11, 11, 0, "Q1", "Q0"),
            Description = "Q1 Q0 counts up by one each time CLK turns on: 0, 1, 2, 3, then back to 0. CLR goes back to 0.",
            Tests = Clocked(0, 2, [0, 0, 0, 0, 0, 0, 0], (s, _) => (s + 1) % 4),
        },
        new()
        {
            Id = "down2", Name = "COUNTDOWN", Par = 37, W = 11, H = 4, D = 11, Sequential = true,
            Inputs = [Left("CLK", 0, 5), Right("CLR", 0, 5, 11)], Outputs = BackRow(11, 11, 0, "Q1", "Q0"),
            Description = "Q1 Q0 counts down by one each time CLK turns on: 0, 3, 2, 1, then 0 again. CLR goes back to 0.",
            Tests = Clocked(0, 2, [0, 0, 0, 0, 0, 0, 0], (s, _) => (s + 3) % 4),
        },
        new()
        {
            Id = "pause", Name = "PAUSE", Par = 46, W = 13, H = 4, D = 13, Sequential = true,
            Inputs = [Front("EN", 6, 0), Left("CLK", 0, 6), Right("CLR", 0, 6, 13)], Outputs = BackRow(13, 13, 0, "Q1", "Q0"),
            Description = "Q1 Q0 counts up by one each time CLK turns on, but only while EN is on. CLR goes back to 0.",
            Tests = Clocked(1, 2, [1, 1, 0, 1, 0, 0, 1, 1, 1], (s, d) => (s + d) % 4),
        },
        new()
        {
            Id = "count3", Name = "THREE-BIT COUNTER", Par = 60, W = 13, H = 4, D = 13, Sequential = true,
            Inputs = [Left("CLK", 0, 6), Right("CLR", 0, 6, 13)], Outputs = BackRow(13, 13, 0, "Q2", "Q1", "Q0"),
            Description = "Q2 Q1 Q0 counts up by one each time CLK turns on, from 0 to 7 and round again. CLR goes back to 0.",
            Tests = Clocked(0, 3, [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], (s, _) => (s + 1) % 8),
        },
        new()
        {
            Id = "acc2", Name = "ACCUMULATOR", Par = 54, W = 13, H = 4, D = 13, Sequential = true,
            Inputs = [.. FrontRow(13, 0, "D1", "D0"), Left("CLK", 0, 6), Right("CLR", 0, 6, 13)], Outputs = BackRow(13, 13, 0, "Q1", "Q0"),
            Description = "Each time CLK turns on, D1 D0 is added to Q1 Q0, wrapping round in two bits. CLR goes back to 0.\n\nThe last machine: an adder and memory together.",
            Tests = Clocked(2, 2, [1, 2, 3, 1, 0, 3, 3, 2], (s, d) => (s + d) % 4),
        },
    ];
}
