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

    /// <summary>The value of n bits of x starting at from (the first is the most significant).</summary>
    static int Num(bool[] x, int from, int n) => Enumerable.Range(from, n).Aggregate(0, (v, i) => v * 2 + (x[i] ? 1 : 0));

    /// <summary>The level list comes in chapters of this many puzzles, each a little harder than the last.</summary>
    public const int PerChapter = 8;

    public static readonly string[] Chapters =
        ["FIRST GATES", "SEVERAL OUTPUTS", "THREE INPUTS", "FOUR INPUTS", "MEMORY", "ARITHMETIC", "CLOCKWORK", "MACHINES"];

    public static int ChapterOf(int li) => Math.Clamp(li, 0, Chapters.Length * PerChapter - 1) / PerChapter;
    public static int ChapterStart(int chapter) => chapter * PerChapter;

    public static List<Level> All() =>
    [
        // ---- 1. FIRST GATES: one gate, two inputs, one output
        new()
        {
            Id = "wire", Name = "WIRE", Par = 0, Inputs = ["A"], Outputs = ["OUT"],
            Description = "OUT is on when A is on.\n\nDrag with the WIRE tool from A to OUT. No gate needed.",
            Tests = Table(1, x => [x[0]]),
        },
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
            Id = "or", Name = "OR", Par = 2, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when A or B (or both) is on.\n\nA wire can carry only one output: two outputs on one wire are a short circuit, which the board won't let you make. But one gate's output can feed the next gate.",
            Tests = Table(2, x => [x[0] || x[1]]),
        },
        new()
        {
            Id = "xor", Name = "XOR", Par = 2, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when exactly one of A and B is on.",
            Tests = Table(2, x => [x[0] != x[1]]),
        },
        new()
        {
            Id = "nand", Name = "NAND", Par = 2, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is off only when A and B are both on.",
            Tests = Table(2, x => [!(x[0] && x[1])]),
        },
        new()
        {
            Id = "xnor", Name = "SAME", Par = 2, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when A and B are the same: both on or both off.",
            Tests = Table(2, x => [x[0] == x[1]]),
        },

        // ---- 2. SEVERAL OUTPUTS: crossings, and an output pin can feed only one wire
        new()
        {
            Id = "swap", Name = "CROSSOVER", Par = 0, Inputs = ["A", "B"], Outputs = ["B", "A"],
            Description = "Bring A to the lower output and B to the upper one.\n\nWires that must cross without joining need a crossing: click a wire with the CROSS tool.",
            Tests = Table(2, x => [x[1], x[0]]),
        },
        new()
        {
            Id = "half", Name = "HALF ADDER", Par = 2, Inputs = ["A", "B"], Outputs = ["SUM", "CARRY"],
            Description = "Add two bits: SUM is the low bit of A + B, CARRY the high bit.",
            Tests = Table(2, x => [x[0] != x[1], x[0] && x[1]]),
        },
        new()
        {
            Id = "cmp1", Name = "COMPARE", Par = 2, Inputs = ["A", "B"], Outputs = ["LESS", "SAME", "MORE"],
            Description = "LESS is on when A is less than B, SAME when they're equal, MORE when A is greater.",
            Tests = Table(2, x => [!x[0] && x[1], x[0] == x[1], x[0] && !x[1]]),
        },
        new()
        {
            Id = "decode", Name = "DECODER", Par = 1, Width = 12, Height = 11, Inputs = ["A", "B"], Outputs = ["Y0", "Y1", "Y2", "Y3"],
            Description = "Turn on output Yn, where n is the number B A in binary (A is the low bit). Only one output may be on.",
            Tests = Table(2, x => { int n = (x[1] ? 2 : 0) + (x[0] ? 1 : 0); return Enumerable.Range(0, 4).Select(i => i == n).ToArray(); }),
        },
        new()
        {
            Id = "nots", Name = "TWO NOTS", Par = 2, Inputs = ["A", "B"], Outputs = ["NOT A", "NOT B"],
            Description = "Each output is the opposite of its input.\n\nAn output pin can feed only one wire, so two answers that need the same pin need two gates.",
            Tests = Table(2, x => [!x[0], !x[1]]),
        },
        new()
        {
            Id = "hsub", Name = "HALF SUBTRACTOR", Par = 2, Inputs = ["A", "B"], Outputs = ["DIFF", "BORROW"],
            Description = "Work out A - B: DIFF is the low bit of the answer, and BORROW is on when B is bigger than A.",
            Tests = Table(2, x => [x[0] != x[1], !x[0] && x[1]]),
        },
        new()
        {
            Id = "andor", Name = "BOTH OR EITHER", Par = 2, Inputs = ["A", "B"], Outputs = ["BOTH", "EITHER"],
            Description = "BOTH is on when A and B are both on, EITHER when at least one of them is.",
            Tests = Table(2, x => [x[0] && x[1], x[0] || x[1]]),
        },
        new()
        {
            Id = "four", Name = "FOUR AT ONCE", Par = 4, Width = 14, Height = 11, Inputs = ["A", "B"], Outputs = ["AND", "OR", "XOR", "NAND"],
            Description = "Four answers about the same two inputs: A and B, A or B, exactly one of them, and not both.",
            Tests = Table(2, x => [x[0] && x[1], x[0] || x[1], x[0] != x[1], !(x[0] && x[1])]),
        },

        // ---- 3. THREE INPUTS: gates feeding gates
        new()
        {
            Id = "and3", Name = "AND3", Par = 2, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is on when A, B and C are all on.\n\nA gate's output can drive another gate's input.",
            Tests = Table(3, x => [x[0] && x[1] && x[2]]),
        },
        new()
        {
            Id = "nor3", Name = "NONE", Par = 2, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is on when none of A, B and C is on.",
            Tests = Table(3, x => [!x[0] && !x[1] && !x[2]]),
        },
        new()
        {
            Id = "major", Name = "MAJORITY", Par = 3, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is on when at least two of A, B and C are on.",
            Tests = Table(3, x => [(x[0] ? 1 : 0) + (x[1] ? 1 : 0) + (x[2] ? 1 : 0) >= 2]),
        },
        new()
        {
            Id = "mux", Name = "SELECTOR", Par = 3, Inputs = ["S", "D0", "D1"], Outputs = ["OUT"],
            Description = "OUT copies D0 when S is off and D1 when S is on.",
            Tests = Table(3, x => [x[0] ? x[2] : x[1]]),
        },
        new()
        {
            Id = "xor3", Name = "PARITY", Par = 4, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is on when an odd number of A, B and C are on.",
            Tests = Table(3, x => [x[0] ^ x[1] ^ x[2]]),
        },
        new()
        {
            Id = "full", Name = "FULL ADDER", Par = 5, Width = 16, Height = 11, Inputs = ["A", "B", "CIN"], Outputs = ["SUM", "COUT"],
            Description = "Add three bits: SUM is the low bit of A + B + CIN, COUT the high bit.",
            Tests = Table(3, x => { int s = (x[0] ? 1 : 0) + (x[1] ? 1 : 0) + (x[2] ? 1 : 0); return [(s & 1) == 1, s >= 2]; }),
        },
        new()
        {
            Id = "alike", Name = "ALL ALIKE", Par = 4, Width = 16, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is on when A, B and C are all on or all off.",
            Tests = Table(3, x => [x[0] == x[1] && x[1] == x[2]]),
        },
        new()
        {
            Id = "onehot", Name = "ONLY ONE", Par = 4, Width = 16, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is on when exactly one of A, B and C is on.",
            Tests = Table(3, x => [(x[0] ? 1 : 0) + (x[1] ? 1 : 0) + (x[2] ? 1 : 0) == 1]),
        },

        // ---- 4. FOUR INPUTS: two-bit numbers
        new()
        {
            Id = "and4", Name = "AND4", Par = 3, Width = 16, Inputs = ["A", "B", "C", "D"], Outputs = ["OUT"],
            Description = "OUT is on when A, B, C and D are all on.",
            Tests = Table(4, x => [x.All(b => b)]),
        },
        new()
        {
            Id = "xor4", Name = "PARITY 4", Par = 6, Width = 16, Inputs = ["A", "B", "C", "D"], Outputs = ["OUT"],
            Description = "OUT is on when an odd number of A, B, C and D are on.",
            Tests = Table(4, x => [x.Count(b => b) % 2 == 1]),
        },
        new()
        {
            Id = "eq2", Name = "EQUAL", Par = 5, Width = 16, Height = 11, Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["EQ"],
            Description = "EQ is on when the two-bit numbers A1 A0 and B1 B0 are equal.",
            Tests = Table(4, x => [x[0] == x[2] && x[1] == x[3]]),
        },
        new()
        {
            Id = "gt2", Name = "GREATER", Par = 4, Width = 16, Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["GT"],
            Description = "GT is on when the two-bit number A1 A0 is greater than B1 B0.",
            Tests = Table(4, x => [Num(x, 0, 2) > Num(x, 2, 2)]),
        },
        new()
        {
            Id = "inc3", Name = "INCREMENT", Par = 5, Width = 16, Inputs = ["A2", "A1", "A0"], Outputs = ["Y2", "Y1", "Y0"],
            Description = "Y2 Y1 Y0 is the three-bit number A2 A1 A0 plus one. Seven plus one wraps round to zero.",
            Tests = Table(3, x => Bits((Num(x, 0, 3) + 1) % 8, 3)),
        },
        new()
        {
            Id = "add2", Name = "TWO-BIT ADDER", Par = 7, Width = 16, Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["S2", "S1", "S0"],
            Description = "S2 S1 S0 is the sum of the two-bit numbers A1 A0 and B1 B0.",
            Tests = Table(4, x => Bits(Num(x, 0, 2) + Num(x, 2, 2), 3)),
        },
        new()
        {
            Id = "count4", Name = "COUNT ONES", Par = 9, Width = 18, Inputs = ["A", "B", "C", "D"], Outputs = ["N2", "N1", "N0"],
            Description = "N2 N1 N0 is how many of A, B, C and D are on, from 0 to 4.",
            Tests = Table(4, x => Bits(x.Count(b => b), 3)),
        },
        new()
        {
            Id = "mux4", Name = "FOUR-WAY SELECTOR", Par = 9, Width = 18, Inputs = ["S1", "S0", "D0", "D1", "D2", "D3"], Outputs = ["OUT"],
            Description = "OUT copies Dn, where n is the two-bit number S1 S0.",
            Tests = Table(6, x => [x[2 + Num(x, 0, 2)]]),
        },

        // ---- 5. MEMORY: outputs that loop back; rows are tested in order
        new()
        {
            Id = "sticky", Name = "STICKY", Par = 3, Sequential = true, Inputs = ["A"], Outputs = ["OUT"],
            Description = "OUT turns on when A does, and stays on for good. Rows are tested in order.\n\nA gate's output can loop back to its own inputs.",
            Tests = [Row("0", "0"), Row("0", "0"), Row("1", "1"), Row("0", "1"), Row("1", "1"), Row("0", "1")],
        },
        new()
        {
            Id = "latch", Name = "LATCH", Par = 3, Sequential = true, Inputs = ["SET", "RESET"], Outputs = ["Q"],
            Description = "SET turns Q on and RESET turns it off; with both off, Q keeps its value. RESET wins if both are on.",
            Tests = [Row("00", "0"), Row("10", "1"), Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "1"), Row("11", "0"), Row("00", "0")],
        },
        new()
        {
            Id = "hold", Name = "HOLD", Par = 3, Sequential = true, Inputs = ["D", "EN"], Outputs = ["Q"],
            Description = "While EN is on, Q copies D. While EN is off, Q keeps the last value it had.",
            Tests = [Row("00", "0"), Row("10", "0"), Row("11", "1"), Row("01", "0"), Row("11", "1"), Row("10", "1"),
                     Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "0")],
        },
        new()
        {
            Id = "rw", Name = "READ / WRITE", Par = 4, Sequential = true, Width = 16, Inputs = ["D", "WRITE", "READ"], Outputs = ["OUT"],
            Description = "WRITE stores D: while it's on, the stored bit copies D. OUT shows the stored bit, but only while READ is on.",
            Tests = [Row("000", "0"), Row("110", "0"), Row("001", "1"), Row("101", "1"), Row("000", "0"), Row("010", "0"),
                     Row("001", "0"), Row("111", "1"), Row("000", "0"), Row("001", "1")],
        },
        new()
        {
            Id = "reg2", Name = "REGISTER", Par = 8, Sequential = true, Width = 16, Inputs = ["D1", "D0", "EN"], Outputs = ["Q1", "Q0"],
            Description = "Two bits of memory. While EN is on, Q1 and Q0 copy D1 and D0; while it's off, they keep their values.",
            Tests = [Row("000", "00"), Row("101", "10"), Row("100", "10"), Row("010", "10"), Row("011", "01"), Row("111", "11"),
                     Row("000", "11"), Row("001", "00"), Row("010", "00")],
        },
        new()
        {
            Id = "order", Name = "IN ORDER", Par = 4, Sequential = true, Width = 16, Inputs = ["A", "B"], Outputs = ["OPEN"],
            Description = "OPEN turns on, and stays on, when B is pressed after A has been. Pressing B first does nothing.",
            Tests = [Row("00", "0"), Row("01", "0"), Row("00", "0"), Row("10", "0"), Row("00", "0"), Row("01", "1"),
                     Row("00", "1"), Row("10", "1"), Row("00", "1")],
        },
        new()
        {
            Id = "dff", Name = "FLIP-FLOP", Par = 6, Sequential = true, Width = 16, Inputs = ["D", "CLK"], Outputs = ["Q"],
            Description = "Q takes D's value at the moment CLK turns on, and keeps it until CLK turns on again: D changing at any other time does nothing.\n\nTry two HOLD circuits, one open while CLK is off and one while it's on.",
            Tests = [Row("00", "0"), Row("10", "0"), Row("11", "1"), Row("01", "1"), Row("00", "1"), Row("01", "0"),
                     Row("11", "0"), Row("10", "0"), Row("11", "1"), Row("00", "1"), Row("10", "1"), Row("11", "1"), Row("01", "1")],
        },
        new()
        {
            Id = "toggle", Name = "TOGGLE", Par = 4, Sequential = true, Width = 16, Inputs = ["CLK"], Outputs = ["Q"],
            Description = "Q flips each time CLK turns on.",
            Tests = [Row("0", "0"), Row("1", "1"), Row("0", "1"), Row("1", "0"), Row("0", "0"), Row("1", "1"), Row("0", "1")],
        },

        // ---- 6. ARITHMETIC: bigger sums
        new()
        {
            Id = "neg3", Name = "NEGATE", Par = 4, Width = 16, Inputs = ["A2", "A1", "A0"], Outputs = ["Y2", "Y1", "Y0"],
            Description = "Y2 Y1 Y0 is zero minus A2 A1 A0, wrapping round in three bits: 1 gives 7, 2 gives 6.",
            Tests = Table(3, x => Bits((8 - Num(x, 0, 3)) % 8, 3)),
        },
        new()
        {
            Id = "fsub", Name = "FULL SUBTRACTOR", Par = 5, Width = 16, Inputs = ["A", "B", "BIN"], Outputs = ["DIFF", "BOUT"],
            Description = "Work out A - B - BIN: DIFF is the low bit, and BOUT is on when the answer is below zero.",
            Tests = Table(3, x => { int d = (x[0] ? 1 : 0) - (x[1] ? 1 : 0) - (x[2] ? 1 : 0); return [(d & 1) == 1, d < 0]; }),
        },
        new()
        {
            Id = "cmp2", Name = "COMPARE TWO BITS", Par = 6, Width = 18, Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["LESS", "SAME", "MORE"],
            Description = "Compare the two-bit numbers A1 A0 and B1 B0: LESS, SAME or MORE, for A against B.",
            Tests = Table(4, x => { int a = Num(x, 0, 2), b = Num(x, 2, 2); return [a < b, a == b, a > b]; }),
        },
        new()
        {
            Id = "sub2", Name = "TWO-BIT SUBTRACTOR", Par = 7, Width = 18, Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["D1", "D0", "BORROW"],
            Description = "D1 D0 is A1 A0 minus B1 B0, wrapping round in two bits. BORROW is on when B is bigger than A.",
            Tests = Table(4, x => { int d = Num(x, 0, 2) - Num(x, 2, 2); return [.. Bits((d + 4) % 4, 2), d < 0]; }),
        },
        new()
        {
            Id = "add3", Name = "THREE-BIT ADDER", Par = 12, Width = 20, Inputs = ["A2", "A1", "A0", "B2", "B1", "B0"], Outputs = ["S3", "S2", "S1", "S0"],
            Description = "S3 S2 S1 S0 is the sum of the three-bit numbers A2 A1 A0 and B2 B1 B0.",
            Tests = Table(6, x => Bits(Num(x, 0, 3) + Num(x, 3, 3), 4)),
        },
        new()
        {
            Id = "prime", Name = "PRIME", Par = 6, Width = 18, Inputs = ["A3", "A2", "A1", "A0"], Outputs = ["PRIME"],
            Description = "PRIME is on when the four-bit number A3 A2 A1 A0 is a prime: 2, 3, 5, 7, 11 or 13.",
            Tests = Table(4, x => [Num(x, 0, 4) is 2 or 3 or 5 or 7 or 11 or 13]),
        },
        new()
        {
            Id = "max2", Name = "BIGGER ONE", Par = 6, Width = 18, Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["M1", "M0"],
            Description = "M1 M0 is whichever of the two-bit numbers A1 A0 and B1 B0 is bigger.",
            Tests = Table(4, x => Bits(Math.Max(Num(x, 0, 2), Num(x, 2, 2)), 2)),
        },
        new()
        {
            Id = "mul2", Name = "MULTIPLY", Par = 7, Width = 20, Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["P3", "P2", "P1", "P0"],
            Description = "P3 P2 P1 P0 is the two-bit number A1 A0 times B1 B0.",
            Tests = Table(4, x => Bits(Num(x, 0, 2) * Num(x, 2, 2), 4)),
        },

        // ---- 7. CLOCKWORK: things that happen when CLK turns on
        new()
        {
            Id = "pstream", Name = "RUNNING PARITY", Par = 5, Sequential = true, Width = 18, Inputs = ["D", "CLK"], Outputs = ["Q"],
            Description = "Each time CLK turns on, Q flips if D is on. So Q tells whether D has been on an odd number of times.",
            Tests = [Row("00", "0"), Row("10", "0"), Row("11", "1"), Row("01", "1"), Row("00", "1"), Row("01", "1"),
                     Row("00", "1"), Row("10", "1"), Row("11", "0"), Row("10", "0"), Row("11", "1"), Row("00", "1")],
        },
        new()
        {
            Id = "count2", Name = "COUNTER", Par = 8, Sequential = true, Width = 18, Inputs = ["CLK"], Outputs = ["Q1", "Q0"],
            Description = "Q1 Q0 counts up by one each time CLK turns on: 0, 1, 2, 3, then back to 0.",
            Tests = [Row("0", "00"), Row("1", "01"), Row("0", "01"), Row("1", "10"), Row("0", "10"), Row("1", "11"),
                     Row("0", "11"), Row("1", "00"), Row("0", "00"), Row("1", "01")],
        },
        new()
        {
            Id = "down2", Name = "COUNTDOWN", Par = 8, Sequential = true, Width = 18, Inputs = ["CLK"], Outputs = ["Q1", "Q0"],
            Description = "Q1 Q0 counts down by one each time CLK turns on: 0, 3, 2, 1, then 0 again.",
            Tests = [Row("0", "00"), Row("1", "11"), Row("0", "11"), Row("1", "10"), Row("0", "10"), Row("1", "01"),
                     Row("0", "01"), Row("1", "00"), Row("0", "00"), Row("1", "11")],
        },
        new()
        {
            Id = "snap", Name = "SNAPSHOT", Par = 12, Sequential = true, Width = 20, Inputs = ["D1", "D0", "CLK"], Outputs = ["Q1", "Q0"],
            Description = "Each time CLK turns on, Q1 and Q0 take the values of D1 and D0, and keep them until CLK turns on again.",
            Tests = [Row("000", "00"), Row("100", "00"), Row("101", "10"), Row("011", "10"), Row("010", "10"), Row("011", "01"),
                     Row("111", "01"), Row("110", "01"), Row("111", "11"), Row("000", "11"), Row("001", "00")],
        },
        new()
        {
            Id = "shift2", Name = "SHIFT", Par = 12, Sequential = true, Width = 20, Inputs = ["D", "CLK"], Outputs = ["Q1", "Q2"],
            Description = "Each time CLK turns on, Q1 takes D's value and Q2 takes the value Q1 had.",
            Tests = [Row("00", "00"), Row("10", "00"), Row("11", "10"), Row("10", "10"), Row("00", "10"), Row("01", "01"),
                     Row("11", "01"), Row("10", "01"), Row("11", "10"), Row("00", "10"), Row("01", "01"), Row("00", "01"), Row("01", "00")],
        },
        new()
        {
            Id = "pause", Name = "PAUSE", Par = 9, Sequential = true, Width = 20, Inputs = ["EN", "CLK"], Outputs = ["Q1", "Q0"],
            Description = "Q1 Q0 counts up by one each time CLK turns on, but only while EN is on.",
            Tests = [Row("10", "00"), Row("11", "01"), Row("10", "01"), Row("11", "10"), Row("01", "10"), Row("00", "10"),
                     Row("01", "10"), Row("10", "10"), Row("11", "11"), Row("10", "11"), Row("11", "00")],
        },
        new()
        {
            Id = "twice", Name = "TWICE IN A ROW", Par = 13, Sequential = true, Width = 20, Inputs = ["D", "CLK"], Outputs = ["OUT"],
            Description = "OUT is on when D was on the last two times CLK turned on.",
            Tests = [Row("00", "0"), Row("10", "0"), Row("11", "0"), Row("10", "0"), Row("11", "1"), Row("10", "1"),
                     Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "0"), Row("11", "0"), Row("00", "0"), Row("01", "0")],
        },
        new()
        {
            Id = "count3", Name = "THREE-BIT COUNTER", Par = 12, Sequential = true, Width = 22, Inputs = ["CLK"], Outputs = ["Q2", "Q1", "Q0"],
            Description = "Q2 Q1 Q0 counts up by one each time CLK turns on, from 0 to 7 and round again.",
            Tests = [Row("0", "000"), Row("1", "001"), Row("0", "001"), Row("1", "010"), Row("0", "010"), Row("1", "011"), Row("0", "011"),
                     Row("1", "100"), Row("0", "100"), Row("1", "101"), Row("0", "101"), Row("1", "110"), Row("0", "110"),
                     Row("1", "111"), Row("0", "111"), Row("1", "000"), Row("0", "000")],
        },

        // ---- 8. MACHINES: everything together
        new()
        {
            Id = "decode8", Name = "BIG DECODER", Par = 5, Width = 18, Height = 15, Inputs = ["A2", "A1", "A0"],
            Outputs = ["Y0", "Y1", "Y2", "Y3", "Y4", "Y5", "Y6", "Y7"],
            Description = "Turn on output Yn, where n is the three-bit number A2 A1 A0. Only one output may be on.",
            Tests = Table(3, x => { int n = Num(x, 0, 3); return Enumerable.Range(0, 8).Select(i => i == n).ToArray(); }),
        },
        new()
        {
            Id = "addsub", Name = "ADD OR SUBTRACT", Par = 9, Width = 20, Inputs = ["SUB", "A1", "A0", "B1", "B0"], Outputs = ["R1", "R0"],
            Description = "R1 R0 is A1 A0 plus B1 B0 while SUB is off, and A1 A0 minus B1 B0 while it's on, wrapping round in two bits.",
            Tests = Table(5, x => { int a = Num(x, 1, 2), b = Num(x, 3, 2); return Bits(((x[0] ? a - b : a + b) + 4) % 4, 2); }),
        },
        new()
        {
            Id = "eq4", Name = "FOUR-BIT EQUAL", Par = 11, Width = 20, Height = 15, Inputs = ["A3", "A2", "A1", "A0", "B3", "B2", "B1", "B0"], Outputs = ["EQ"],
            Description = "EQ is on when the four-bit numbers A3 A2 A1 A0 and B3 B2 B1 B0 are equal.",
            Tests = Table(8, x => [Num(x, 0, 4) == Num(x, 4, 4)]),
        },
        new()
        {
            Id = "add4", Name = "FOUR-BIT ADDER", Par = 17, Width = 22, Height = 15, Inputs = ["A3", "A2", "A1", "A0", "B3", "B2", "B1", "B0"],
            Outputs = ["S4", "S3", "S2", "S1", "S0"],
            Description = "S4 S3 S2 S1 S0 is the sum of the four-bit numbers A3 A2 A1 A0 and B3 B2 B1 B0.",
            Tests = Table(8, x => Bits(Num(x, 0, 4) + Num(x, 4, 4), 5)),
        },
        new()
        {
            Id = "gray", Name = "GRAY COUNTER", Par = 10, Sequential = true, Width = 20, Inputs = ["CLK"], Outputs = ["G1", "G0"],
            Description = "Each time CLK turns on, G1 G0 steps through 00, 01, 11, 10 and round again: only one bit changes at a time.",
            Tests = [Row("0", "00"), Row("1", "01"), Row("0", "01"), Row("1", "11"), Row("0", "11"), Row("1", "10"),
                     Row("0", "10"), Row("1", "00"), Row("0", "00"), Row("1", "01")],
        },
        new()
        {
            Id = "mux8", Name = "EIGHT-WAY SELECTOR", Par = 21, Width = 24, Height = 21,
            Inputs = ["S2", "S1", "S0", "D0", "D1", "D2", "D3", "D4", "D5", "D6", "D7"], Outputs = ["OUT"],
            Description = "OUT copies Dn, where n is the three-bit number S2 S1 S0.",
            Tests = Table(11, x => [x[3 + Num(x, 0, 3)]]),
        },
        new()
        {
            Id = "count4b", Name = "FOUR-BIT COUNTER", Par = 16, Sequential = true, Width = 24, Inputs = ["CLK"], Outputs = ["Q3", "Q2", "Q1", "Q0"],
            Description = "Q3 Q2 Q1 Q0 counts up by one each time CLK turns on, from 0 to 15 and round again.",
            Tests = Enumerable.Range(0, 17).SelectMany(n => n == 0 ? new[] { new TestRow([false], Bits(0, 4)) }
                : new[] { new TestRow([true], Bits(n % 16, 4)), new TestRow([false], Bits(n % 16, 4)) }).ToList(),
        },
        new()
        {
            Id = "acc2", Name = "ACCUMULATOR", Par = 17, Sequential = true, Width = 24, Inputs = ["D1", "D0", "CLK"], Outputs = ["Q1", "Q0"],
            Description = "Each time CLK turns on, D1 D0 is added to Q1 Q0, wrapping round in two bits. The last machine: an adder and memory together.",
            Tests = [Row("000", "00"), Row("010", "00"), Row("011", "01"), Row("010", "01"), Row("011", "10"), Row("100", "10"),
                     Row("101", "00"), Row("100", "00"), Row("101", "10"), Row("110", "10"), Row("111", "01"), Row("000", "01"),
                     Row("001", "01"), Row("110", "01"), Row("111", "00"), Row("010", "00"), Row("011", "01")],
        },
    ];
}
