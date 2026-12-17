namespace Gates;

public sealed record TestRow(bool[] In, bool[] Out);

public sealed class Level
{
    public required string Id;
    public required string Name;
    public string Description = "";
    public int Width = 14, Height = 11;
    public string[] Inputs = [];
    public string[] Outputs = [];
    public List<TestRow> Tests = new();
    public int Par;
    public bool Sequential;
    public bool Sandbox;

    /// <summary>Inputs down the left edge and outputs down the right, two rows apart, centred.</summary>
    public Hex InputPos(int i) => Hex.FromOffset(0, Top(Inputs.Length) + 2 * i);
    public Hex OutputPos(int i) => Hex.FromOffset(Width - 1, Top(Outputs.Length) + 2 * i);
    int Top(int n) => Math.Max(0, (Height - (2 * n - 1)) / 2);

    /// <summary>A fresh board with this level's terminals locked in place.</summary>
    public Board NewBoard()
    {
        var b = new Board(Width, Height, Sandbox);
        if (!Sandbox)
        {
            for (int i = 0; i < Inputs.Length; i++) b.Cells[InputPos(i)] = new Cell(CellKind.In, Index: i, Locked: true);
            for (int i = 0; i < Outputs.Length; i++) b.Cells[OutputPos(i)] = new Cell(CellKind.Out, Index: i, Locked: true);
        }
        return b;
    }
}

public static class Levels
{
    static bool[] Bits(int v, int n) => Enumerable.Range(0, n).Select(i => ((v >> (n - 1 - i)) & 1) == 1).ToArray();

    /// <summary>Every combination of the inputs (first input is the most significant bit).</summary>
    static List<TestRow> Table(int inputs, Func<bool[], bool[]> f) =>
        Enumerable.Range(0, 1 << inputs).Select(v => { var i = Bits(v, inputs); return new TestRow(i, f(i)); }).ToList();

    static TestRow Row(string ins, string outs) => new(ins.Select(c => c == '1').ToArray(), outs.Select(c => c == '1').ToArray());

    public static Level Sandbox() => new()
    {
        Id = "sandbox", Name = "SANDBOX", Sandbox = true, Width = 0, Height = 0,
        Description = "Build anything. Place inputs and outputs with the IN and OUT tools; click an input to toggle it.",
    };

    public static List<Level> All() =>
    [
        new()
        {
            Id = "not", Name = "NOT", Par = 1, Inputs = ["A"], Outputs = ["OUT"],
            Description = "OUT is on when A is off.\n\nA gate's inputs read 0 when nothing reaches them, so with only A wired, the 00 output is \"not A\".",
            Tests = Table(1, x => [!x[0]]),
        },
        new()
        {
            Id = "and", Name = "AND", Par = 1, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when A and B are both on.",
            Tests = Table(2, x => [x[0] && x[1]]),
        },
        new()
        {
            Id = "nor", Name = "NOR", Par = 1, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when neither A nor B is on.",
            Tests = Table(2, x => [!x[0] && !x[1]]),
        },
        new()
        {
            Id = "or", Name = "OR", Par = 1, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when A or B (or both) is on.\n\nA wire fed by several outputs is on when any of them is: join the outputs you need.",
            Tests = Table(2, x => [x[0] || x[1]]),
        },
        new()
        {
            Id = "xor", Name = "XOR", Par = 1, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when exactly one of A and B is on.",
            Tests = Table(2, x => [x[0] != x[1]]),
        },
        new()
        {
            Id = "nand", Name = "NAND", Par = 1, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is off only when A and B are both on.",
            Tests = Table(2, x => [!(x[0] && x[1])]),
        },
        new()
        {
            Id = "half", Name = "HALF ADDER", Par = 1, Inputs = ["A", "B"], Outputs = ["SUM", "CARRY"],
            Description = "Add two bits: SUM is the low bit of A + B, CARRY the high bit.\n\nWires that must cross without joining need a crossing.",
            Tests = Table(2, x => [x[0] != x[1], x[0] && x[1]]),
        },
        new()
        {
            Id = "and3", Name = "AND3", Par = 2, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is on when A, B and C are all on.",
            Tests = Table(3, x => [x[0] && x[1] && x[2]]),
        },
        new()
        {
            Id = "mux", Name = "SELECTOR", Par = 2, Inputs = ["S", "D0", "D1"], Outputs = ["OUT"],
            Description = "OUT copies D0 when S is off and D1 when S is on.",
            Tests = Table(3, x => [x[0] ? x[2] : x[1]]),
        },
        new()
        {
            Id = "xor3", Name = "PARITY", Par = 2, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is on when an odd number of A, B and C are on.",
            Tests = Table(3, x => [x[0] ^ x[1] ^ x[2]]),
        },
        new()
        {
            Id = "full", Name = "FULL ADDER", Par = 2, Width = 16, Height = 11, Inputs = ["A", "B", "CIN"], Outputs = ["SUM", "COUT"],
            Description = "Add three bits: SUM is the low bit of A + B + CIN, COUT the high bit.",
            Tests = Table(3, x => { int s = (x[0] ? 1 : 0) + (x[1] ? 1 : 0) + (x[2] ? 1 : 0); return [(s & 1) == 1, s >= 2]; }),
        },
        new()
        {
            Id = "eq2", Name = "EQUAL", Par = 3, Width = 16, Height = 11, Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["EQ"],
            Description = "EQ is on when the two-bit numbers A1 A0 and B1 B0 are equal.",
            Tests = Table(4, x => [x[0] == x[2] && x[1] == x[3]]),
        },
        new()
        {
            Id = "decode", Name = "DECODER", Par = 1, Width = 12, Height = 11, Inputs = ["A", "B"], Outputs = ["Y0", "Y1", "Y2", "Y3"],
            Description = "Turn on output Yn, where n is the number B A in binary (A is the low bit). Only one output may be on.",
            Tests = Table(2, x => { int n = (x[1] ? 2 : 0) + (x[0] ? 1 : 0); return Enumerable.Range(0, 4).Select(i => i == n).ToArray(); }),
        },
        new()
        {
            Id = "latch", Name = "LATCH", Par = 2, Sequential = true, Inputs = ["SET", "RESET"], Outputs = ["Q"],
            Description = "SET turns Q on and RESET turns it off; with both off, Q keeps its value. Rows are tested in order.\n\nA gate's output can loop back to its own inputs.",
            Tests = [Row("00", "0"), Row("10", "1"), Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "1"), Row("11", "0"), Row("00", "0")],
        },
    ];
}
