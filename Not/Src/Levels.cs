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
    public static readonly string[] Chapters = ["FIRST CUBES", "LOGIC", "MACHINES"];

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

        // ---- 3. MACHINES
        new()
        {
            Id = "latch", Name = "LATCH", Par = 2, W = 7, H = 3, D = 7, Sequential = true,
            Inputs = [Front("S", 2, 0), Front("R", 4, 0)], Outputs = [Back("Q", 3, 0, 7)],
            Description = "S turns Q on and R turns it off; with both off, Q keeps its value.\n\nThe rows run in order without a reset. Feed a NOT's output back to where it comes from.",
            Tests = [Row("10", "1"), Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "1"), Row("00", "1"), Row("01", "0")],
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
            Id = "mux", Name = "SELECT", Par = 7, W = 9, H = 3, D = 9,
            Inputs = [Front("A", 2, 0), Front("B", 6, 0), Front("S", 4, 2)], Outputs = [Back("Q", 4, 0, 9)],
            Description = "Q = A when S is off, and B when S is on.",
            Tests = Table(3, x => [x[2] ? x[1] : x[0]]),
        },
        new()
        {
            Id = "dlatch", Name = "HOLD", Par = 9, W = 9, H = 3, D = 9, Sequential = true,
            Inputs = [Front("D", 3, 0), Front("E", 5, 0)], Outputs = [Back("Q", 4, 0, 9)],
            Description = "While E is on, Q follows D. While E is off, Q keeps the value it had.\n\nThe rows run in order without a reset.",
            Tests = [Row("11", "1"), Row("01", "0"), Row("11", "1"), Row("10", "1"), Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "0"), Row("11", "1")],
        },
        new()
        {
            Id = "half", Name = "HALF ADDER", Par = 11, W = 11, H = 4, D = 11,
            Inputs = [Front("A", 4, 0), Front("B", 6, 0)], Outputs = [Back("SUM", 4, 0, 11), Back("CARRY", 6, 0, 11)],
            Description = "SUM = A xor B, CARRY = A and B: one-bit addition.",
            Tests = Table(2, x => [x[0] ^ x[1], x[0] && x[1]]),
        },
    ];
}
