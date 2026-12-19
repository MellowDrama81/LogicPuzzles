namespace Gate.Sim;

public sealed record TestRow(bool[] In, bool[] Out)
{
    /// <summary>
    /// What each of the level's screens (in the order of <see cref="Level.Blocks"/>) must show once the row
    /// settles, as one '0'/'1' string per pixel row. Null, or a null entry, means that screen isn't checked.
    /// </summary>
    public string[]?[]? Screens { get; init; }
}

/// <summary>
/// A ROM or screen fixed on a puzzle's board: the player can wire to it but not move, resize or edit it. Size is
/// 2^LogW x 2^LogH; (X, Y) is its box's top-left cell. A ROM's contents are rows of '0'/'1' (top row first).
/// </summary>
public sealed record LevelBlock(BlockKind Kind, int LogW, int LogH, int X, int Y, string[]? Rom = null);

public enum RowResult : byte { Pending, Pass, Fail, Unstable }

public sealed class Level
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string[] Inputs { get; init; }
    public required string[] Outputs { get; init; }
    /// <summary>Cols x Rows is how many gates the player may place (the board starts empty).</summary>
    public required int Cols { get; init; }
    public required int Rows { get; init; }
    public int Par { get; init; }
    /// <summary>
    /// Starting board size in cells, with the terminals on its left and right edges. Every board has no edges
    /// beyond that: it grows as the player pans around. 0 = size it to fit Cols x Rows gates with <see cref="Gap"/>
    /// cells between them.
    /// </summary>
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Free cells between gates, used only to size a board whose Width/Height aren't set.</summary>
    public int Gap { get; init; } = 4;
    public int MaxGates => Cols * Rows;
    /// <summary>No gate limit: Cols x Rows is only the starting number of slots, and more are added as needed.</summary>
    public bool UnlimitedGates { get; init; }
    /// <summary>The player places, moves and adds inputs and outputs (infinite boards only). Inputs/Outputs are then just the starting set.</summary>
    public bool FreeTerminals { get; init; }
    /// <summary>Sequential levels keep state between test rows (no reset), so memory matters.</summary>
    public bool Sequential { get; init; }
    /// <summary>The level's eight outputs are the segments of an 8-segment display (a b c d e f g dp), fixed at the top right of the starting board.</summary>
    public bool Display { get; init; }
    /// <summary>ROMs (read-only inputs) and screens (write-only outputs) locked on the board.</summary>
    public List<LevelBlock> Blocks { get; init; } = new();
    public List<TestRow> Tests { get; init; } = new();
}

public static class Verifier
{
    public const int MaxSettleSteps = 256;

    /// <summary>
    /// Plays a sequence of input rows on a copy of the circuit and records what every output shows once each row
    /// settles. Like a sequential level, the circuit is reset once and keeps its state between rows, unless
    /// <paramref name="resetEachRow"/> is set. Rows shorter than the circuit's inputs leave the rest at 0.
    /// </summary>
    public static (bool[] Out, bool Stable)[] Record(Circuit live, IReadOnlyList<bool[]> rows, bool resetEachRow)
    {
        var c = live.Clone();
        c.ResetState();
        var result = new (bool[] Out, bool Stable)[rows.Count];
        for (int r = 0; r < rows.Count; r++)
        {
            if (resetEachRow) c.ResetState();
            Array.Clear(c.Inputs);
            Array.Copy(rows[r], c.Inputs, Math.Min(rows[r].Length, c.Inputs.Length));
            bool stable = c.Settle(MaxSettleSteps);
            var outs = new bool[c.OutputDrivers.Length];
            for (int o = 0; o < outs.Length; o++) outs[o] = c.OutputValue(o);
            result[r] = (outs, stable);
        }
        return result;
    }

    /// <summary>
    /// Runs every test row on a copy of the circuit. Combinational levels reset all gates to 0
    /// before each row; sequential levels reset once and then play the rows in order.
    /// </summary>
    public static RowResult[] Run(Circuit live, Level level, out int failures)
    {
        var c = live.Clone();
        c.ResetState();
        var results = new RowResult[level.Tests.Count];
        failures = 0;
        for (int r = 0; r < level.Tests.Count; r++)
        {
            var row = level.Tests[r];
            if (!level.Sequential) c.ResetState();
            Array.Copy(row.In, c.Inputs, row.In.Length);
            if (!c.Settle(MaxSettleSteps))
            {
                results[r] = RowResult.Unstable;
                failures++;
                continue;
            }
            results[r] = Judge(c, row);
            if (results[r] != RowResult.Pass) failures++;
        }
        return results;
    }

    /// <summary>Whether a settled circuit shows what a test row wants on its outputs and screens.</summary>
    public static RowResult Judge(Circuit c, TestRow row)
    {
        for (int o = 0; o < row.Out.Length; o++)
            if (c.OutputValue(o) != row.Out[o]) return RowResult.Fail;
        if (row.Screens is { } screens)
        {
            var shown = c.Blocks.Where(b => !b.IsRom).ToArray();
            for (int s = 0; s < screens.Length; s++)
                if (screens[s] is { } want && (s >= shown.Length || !ScreenShows(shown[s], want))) return RowResult.Fail;
        }
        return RowResult.Pass;
    }

    /// <summary>Whether a screen shows exactly this picture (rows of '0'/'1'; missing cells are off).</summary>
    public static bool ScreenShows(MemBlock screen, IReadOnlyList<string> want)
    {
        for (int r = 0; r < screen.H; r++)
            for (int col = 0; col < screen.W; col++)
            {
                bool w = r < want.Count && col < want[r].Length && want[r][col] == '1';
                if (screen.Bits[r * screen.W + col] != w) return false;
            }
        return true;
    }
}

public static class Levels
{
    static bool[] Bits(int value, int count)
    {
        var b = new bool[count];
        for (int i = 0; i < count; i++) b[i] = ((value >> (count - 1 - i)) & 1) != 0;
        return b;
    }

    /// <summary>Segments a..g lit for each hex digit 0-9, A b C d E F (bit 6 = a ... bit 0 = g).</summary>
    static readonly int[] Digits = [0b1111110, 0b0110000, 0b1101101, 0b1111001, 0b0110011, 0b1011011, 0b1011111, 0b1110000, 0b1111111, 0b1111011,
                                    0b1110111, 0b0011111, 0b1001110, 0b0111101, 0b1001111, 0b1000111];

    /// <summary>The eight display outputs (a..g, then dp) for a digit.</summary>
    static bool[] Segments(int digit, bool dp = false) =>
        Enumerable.Range(0, 7).Select(s => (Digits[digit] >> (6 - s) & 1) != 0).Append(dp).ToArray();

    /// <summary>What a row of display outputs (8 per display) shows, one character per display ('?' for no digit).</summary>
    public static string ShownNumber(bool[] outs)
    {
        var sb = new System.Text.StringBuilder();
        for (int o = 0; o + 8 <= outs.Length; o += 8)
        {
            int bits = 0;
            for (int s = 0; s < 7; s++) bits = (bits << 1) | (outs[o + s] ? 1 : 0);
            int digit = Array.IndexOf(Digits, bits);
            sb.Append(bits == 0 ? ' ' : digit >= 0 ? "0123456789AbCdEF"[digit] : '?');
            if (outs[o + 7]) sb.Append('.');
        }
        return sb.ToString();
    }

    /// <summary>Clock rows for a counter shown on displays: starts at 0 with CLK low, then each rising edge counts up.</summary>
    static List<TestRow> CountRows(int modulo, int edges, Func<int, bool[]> show)
    {
        var rows = new List<TestRow> { new([false], show(0)) };
        for (int k = 1; k <= edges; k++)
        {
            rows.Add(new TestRow([true], show(k % modulo)));
            if (k < edges) rows.Add(new TestRow([false], show(k % modulo)));
        }
        return rows;
    }

    /// <summary>The picture in the MIRROR puzzle's ROM: an F, so flipping it shows.</summary>
    static readonly string[] MirrorPicture = ["1110", "1000", "1100", "1000"];

    /// <summary>
    /// Rows that copy a ROM picture onto a screen pixel by pixel, flipped left to right: for each address in turn,
    /// one row with WE at 0 (set the address) and one with WE at 1 (write). Inputs are the row bits, the column
    /// bits, then WE; every row checks the whole screen.
    /// </summary>
    static List<TestRow> MirrorRows(string[] pic)
    {
        int h = pic.Length, w = pic[0].Length;
        int lh = System.Numerics.BitOperations.Log2((uint)h), lw = System.Numerics.BitOperations.Log2((uint)w);
        var screen = Enumerable.Range(0, h).Select(_ => Enumerable.Repeat('0', w).ToArray()).ToArray();
        string[] Shown() => screen.Select(r => new string(r)).ToArray();
        var rows = new List<TestRow>();
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
            {
                var addr = Bits(r, lh).Concat(Bits(c, lw));
                rows.Add(new TestRow(addr.Append(false).ToArray(), []) { Screens = [Shown()] });
                screen[r][w - 1 - c] = pic[r][c];
                rows.Add(new TestRow(addr.Append(true).ToArray(), []) { Screens = [Shown()] });
            }
        return rows;
    }

    static int Num(params bool[] bits)
    {
        int v = 0;
        foreach (var b in bits) v = (v << 1) | (b ? 1 : 0);
        return v;
    }

    /// <summary>Every combination of the inputs (first input is the most significant bit).</summary>
    static List<TestRow> Truth(int inputs, Func<bool[], bool[]> f)
    {
        var rows = new List<TestRow>();
        for (int m = 0; m < (1 << inputs); m++)
        {
            var i = Bits(m, inputs);
            rows.Add(new TestRow(i, f(i)));
        }
        return rows;
    }

    /// <summary>Rows written as "inputs>outputs", e.g. "10>1".</summary>
    static List<TestRow> Sequence(params string[] rows) =>
        rows.Select(r =>
        {
            var parts = r.Split('>');
            return new TestRow(parts[0].Select(ch => ch == '1').ToArray(), parts[1].Select(ch => ch == '1').ToArray());
        }).ToList();

    /// <summary>
    /// Rows that write a picture onto a screen pixel by pixel: for each address (r, c) in turn, one row with WE at 0
    /// (set the address) and one with WE at 1 (write). <paramref name="write"/> says which screen pixel that address
    /// writes and its value. Inputs are the row bits, the column bits, then WE; every row checks the whole screen.
    /// </summary>
    static List<TestRow> WriteRows(int h, int w, Func<int, int, (int R, int C, bool On)> write)
    {
        int lh = System.Numerics.BitOperations.Log2((uint)h), lw = System.Numerics.BitOperations.Log2((uint)w);
        var screen = Enumerable.Range(0, h).Select(_ => Enumerable.Repeat('0', w).ToArray()).ToArray();
        string[] Shown() => screen.Select(r => new string(r)).ToArray();
        var rows = new List<TestRow>();
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
            {
                var addr = Bits(r, lh).Concat(Bits(c, lw));
                rows.Add(new TestRow(addr.Append(false).ToArray(), []) { Screens = [Shown()] });
                var (sr, sc, on) = write(r, c);
                screen[sr][sc] = on ? '1' : '0';
                rows.Add(new TestRow(addr.Append(true).ToArray(), []) { Screens = [Shown()] });
            }
        return rows;
    }

    /// <summary>
    /// Rows for the serial adder: each pair of numbers goes in lowest bit first, one row with CLK at 0 and one with
    /// CLK at 1 per bit, plus a final 0 + 0 bit that shows the last carry. SUM is A xor B xor the stored carry.
    /// </summary>
    static List<TestRow> SerialAddRows(int bits, params (int A, int B)[] sums)
    {
        var rows = new List<TestRow>();
        bool carry = false;
        foreach (var (x, y) in sums)
            for (int k = 0; k <= bits; k++)
            {
                bool a = (x >> k & 1) != 0 && k < bits, b = (y >> k & 1) != 0 && k < bits;
                rows.Add(new TestRow([a, b, false], [a ^ b ^ carry]));
                carry = (a && b) || (a && carry) || (b && carry);
                rows.Add(new TestRow([a, b, true], [a ^ b ^ carry]));
            }
        return rows;
    }

    /// <summary>The chapters of the level list, in order: a name and how many puzzles each holds.</summary>
    public static readonly (string Name, int Count)[] Chapters =
    [
        ("FIRST GATES", 8), ("THREE INPUTS", 8), ("SEVERAL OUTPUTS", 8), ("ARITHMETIC", 8),
        ("MEMORY", 8), ("SEQUENCES", 8), ("ROM AND SCREEN", 8), ("DISPLAYS", 8),
    ];

    /// <summary>Which chapter a level (by its index in <see cref="All"/>) is in.</summary>
    public static int ChapterOf(int index)
    {
        for (int ch = 0, start = 0; ch < Chapters.Length; start += Chapters[ch++].Count)
            if (index < start + Chapters[ch].Count) return ch;
        return Chapters.Length - 1;
    }

    /// <summary>The index in <see cref="All"/> of a chapter's first level.</summary>
    public static int ChapterStart(int chapter) => Chapters.Take(chapter).Sum(c => c.Count);

    static int Ones(bool[] i) => i.Count(b => b);

    static readonly string[] RotatePicture = MirrorPicture;
    static readonly string[] CopyPicture = ["0110", "1111", "1111", "0110"];
    static readonly string[] InvertPicture = ["1001", "0000", "1001", "1111"];
    static readonly string[] DiffLeft = ["1110", "1001", "1110", "1001"];
    static readonly string[] DiffRight = ["1110", "1001", "1101", "1001"];

    public static List<Level> All() => new()
    {
        // ------------------------------------------------------------------ 1. FIRST GATES: one gate, two inputs
        new Level
        {
            Id = "not", Name = "INVERTER",
            Description = "A gate has selector pins A, B on the left, data pins W, X on top and Y, Z below, and its output on the right. A and B pick which data pin reaches the output:\nA=0 B=0 -> W (top left)\nA=0 B=1 -> X (top right)\nA=1 B=0 -> Y (bottom left)\nA=1 B=1 -> Z (bottom right)\n\nDrag a gate from ADD GATE onto the grid. A hollow pin is unwired: click it to toggle between 0 (grey) and 1 (green). Drag across cells to paint wire between pins.\n\nGoal: OUT is the opposite of IN.",
            Inputs = ["IN"], Outputs = ["OUT"], Cols = 2, Rows = 1, Par = 1, Width = 18, Height = 12,
            Tests = Truth(1, i => [!i[0]]),
        },
        new Level
        {
            Id = "and", Name = "AND",
            Description = "OUT is 1 only when both A and B are 1.",
            Inputs = ["A", "B"], Outputs = ["OUT"], Cols = 2, Rows = 2, Par = 1, Width = 20, Height = 14,
            Tests = Truth(2, i => [i[0] && i[1]]),
        },
        new Level
        {
            Id = "or", Name = "OR",
            Description = "OUT is 1 when A is 1, or B is 1, or both.\n\nJoining the two input wires won't do it: a wire can carry only one signal, and two outputs on one wire are a short circuit, which the board won't let you make.",
            Inputs = ["A", "B"], Outputs = ["OUT"], Cols = 2, Rows = 2, Par = 1, Width = 20, Height = 14,
            Tests = Truth(2, i => [i[0] || i[1]]),
        },
        new Level
        {
            Id = "nand", Name = "NAND",
            Description = "OUT is 0 only when both A and B are 1: the opposite of AND.",
            Inputs = ["A", "B"], Outputs = ["OUT"], Cols = 2, Rows = 2, Par = 1, Width = 20, Height = 14,
            Tests = Truth(2, i => [!(i[0] && i[1])]),
        },
        new Level
        {
            Id = "nor", Name = "NOR",
            Description = "OUT is 1 only when both A and B are 0: the opposite of OR.",
            Inputs = ["A", "B"], Outputs = ["OUT"], Cols = 2, Rows = 2, Par = 1, Width = 20, Height = 14,
            Tests = Truth(2, i => [!(i[0] || i[1])]),
        },
        new Level
        {
            Id = "xor", Name = "XOR",
            Description = "OUT is 1 when exactly one of A and B is 1.",
            Inputs = ["A", "B"], Outputs = ["OUT"], Cols = 2, Rows = 2, Par = 1, Width = 20, Height = 14,
            Tests = Truth(2, i => [i[0] ^ i[1]]),
        },
        new Level
        {
            Id = "xnor", Name = "EQUAL",
            Description = "OUT is 1 when A and B are the same.",
            Inputs = ["A", "B"], Outputs = ["OUT"], Cols = 2, Rows = 2, Par = 1, Width = 20, Height = 14,
            Tests = Truth(2, i => [i[0] == i[1]]),
        },
        new Level
        {
            Id = "inhibit", Name = "A BUT NOT B",
            Description = "OUT is 1 when A is 1 and B is 0.",
            Inputs = ["A", "B"], Outputs = ["OUT"], Cols = 2, Rows = 2, Par = 1, Width = 20, Height = 14,
            Tests = Truth(2, i => [i[0] && !i[1]]),
        },

        // ------------------------------------------------------------------ 2. THREE INPUTS: wired data pins, chained gates
        new Level
        {
            Id = "and3", Name = "TRIPLE AND",
            Description = "OUT is 1 only when A, B and C are all 1.\n\nHint: W, X, Y and Z do not have to be fixed. They can be wired to signals too.",
            Inputs = ["A", "B", "C"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 1, Width = 22, Height = 17,
            Tests = Truth(3, i => [i[0] && i[1] && i[2]]),
        },
        new Level
        {
            Id = "andor", Name = "EITHER, AND C",
            Description = "OUT is 1 when C is 1 and at least one of A and B is 1.",
            Inputs = ["A", "B", "C"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 1, Width = 22, Height = 17,
            Tests = Truth(3, i => [(i[0] || i[1]) && i[2]]),
        },
        new Level
        {
            Id = "mux2", Name = "SELECTOR",
            Description = "When SEL is 0, OUT copies D0. When SEL is 1, OUT copies D1.",
            Inputs = ["SEL", "D0", "D1"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 1, Width = 22, Height = 17,
            Tests = Truth(3, i => [i[0] ? i[2] : i[1]]),
        },
        new Level
        {
            Id = "maj", Name = "MAJORITY",
            Description = "OUT is 1 when at least two of A, B and C are 1.",
            Inputs = ["A", "B", "C"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 1, Width = 22, Height = 17,
            Tests = Truth(3, i => [Ones(i) >= 2]),
        },
        new Level
        {
            Id = "nand3", Name = "TRIPLE NAND",
            Description = "OUT is 0 only when A, B and C are all 1.\n\nThis one takes two gates. A gate's output can be wired into another gate's input.",
            Inputs = ["A", "B", "C"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(3, i => [!(i[0] && i[1] && i[2])]),
        },
        new Level
        {
            Id = "onehot", Name = "EXACTLY ONE",
            Description = "OUT is 1 when exactly one of A, B and C is 1.",
            Inputs = ["A", "B", "C"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(3, i => [Ones(i) == 1]),
        },
        new Level
        {
            Id = "par3", Name = "PARITY 3",
            Description = "OUT is 1 when an odd number of A, B, C are 1.",
            Inputs = ["A", "B", "C"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(3, i => [i[0] ^ i[1] ^ i[2]]),
        },
        new Level
        {
            Id = "mux4", Name = "4:1 MUX",
            Description = "S1 S0 form a 2-bit number n. OUT copies input Dn.\n(Scroll the table with the mouse wheel.)",
            Inputs = ["S1", "S0", "D0", "D1", "D2", "D3"], Outputs = ["OUT"], Cols = 3, Rows = 3, Par = 1, Width = 25, Height = 21,
            Tests = Truth(6, i => [i[2 + Num(i[0], i[1])]]),
        },

        // ------------------------------------------------------------------ 3. SEVERAL OUTPUTS
        new Level
        {
            Id = "sort2", Name = "SORT 2",
            Description = "Sort the bits A and B: HI gets the larger, LO the smaller.\n\nEach output needs its own wire, so expect one gate per output.",
            Inputs = ["A", "B"], Outputs = ["HI", "LO"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(2, i => [i[0] || i[1], i[0] && i[1]]),
        },
        new Level
        {
            Id = "half", Name = "HALF ADDER",
            Description = "Add the bits A and B. SUM is the low bit of the result, CARRY the high bit.\nA gate output can feed as many inputs as you like.",
            Inputs = ["A", "B"], Outputs = ["SUM", "CARRY"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(2, i => [i[0] ^ i[1], i[0] && i[1]]),
        },
        new Level
        {
            Id = "swap", Name = "CROSSOVER",
            Description = "When SWAP is 0, P copies A and Q copies B. When SWAP is 1, they trade: P copies B and Q copies A.",
            Inputs = ["SWAP", "A", "B"], Outputs = ["P", "Q"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(3, i => i[0] ? [i[2], i[1]] : [i[1], i[2]]),
        },
        new Level
        {
            Id = "halfsub", Name = "HALF SUBTRACTOR",
            Description = "Subtract B from A. DIFF is the low bit of A - B. BORROW is 1 when A - B goes below zero.",
            Inputs = ["A", "B"], Outputs = ["DIFF", "BORROW"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(2, i => [i[0] ^ i[1], !i[0] && i[1]]),
        },
        new Level
        {
            Id = "sort3", Name = "SORT 3",
            Description = "Sort the bits A, B and C from largest to smallest: TOP, MID, BOT.\n\nSo TOP is 1 when any input is 1, and BOT only when all are.",
            Inputs = ["A", "B", "C"], Outputs = ["TOP", "MID", "BOT"], Cols = 3, Rows = 3, Par = 3, Width = 30, Height = 21,
            Tests = Truth(3, i => [Ones(i) >= 1, Ones(i) >= 2, Ones(i) >= 3]),
        },
        new Level
        {
            Id = "decoder", Name = "DECODER",
            Description = "A1 A0 form a 2-bit number n. Output Dn is 1 and the other three are 0.",
            Inputs = ["A1", "A0"], Outputs = ["D0", "D1", "D2", "D3"], Cols = 3, Rows = 3, Par = 4, Width = 30, Height = 21,
            Tests = Truth(2, i => Enumerable.Range(0, 4).Select(k => k == Num(i[0], i[1])).ToArray()),
        },
        new Level
        {
            Id = "demux", Name = "DEMUX",
            Description = "S1 S0 form a 2-bit number n. Output On copies IN; the other three are 0.",
            Inputs = ["S1", "S0", "IN"], Outputs = ["O0", "O1", "O2", "O3"], Cols = 3, Rows = 3, Par = 4, Width = 30, Height = 21,
            Tests = Truth(3, i => Enumerable.Range(0, 4).Select(k => i[2] && k == Num(i[0], i[1])).ToArray()),
        },
        new Level
        {
            Id = "gray", Name = "GRAY CODE",
            Description = "Turn the binary number B2 B1 B0 into Gray code G2 G1 G0, where counting up changes only one bit at a time:\nG2 = B2, and each lower bit G is 1 when its B differs from the B above it.\n\nAn output can be wired straight to an input.",
            Inputs = ["B2", "B1", "B0"], Outputs = ["G2", "G1", "G0"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(3, i => [i[0], i[0] ^ i[1], i[1] ^ i[2]]),
        },

        // ------------------------------------------------------------------ 4. ARITHMETIC
        new Level
        {
            Id = "ungray", Name = "FROM GRAY CODE",
            Description = "The reverse of GRAY CODE: turn G2 G1 G0 back into the binary number B2 B1 B0.\nB2 = G2, and each lower bit B is its G XOR the B above it.",
            Inputs = ["G2", "G1", "G0"], Outputs = ["B2", "B1", "B0"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(3, i => [i[0], i[0] ^ i[1], i[0] ^ i[1] ^ i[2]]),
        },
        new Level
        {
            Id = "full", Name = "FULL ADDER",
            Description = "Add three bits A + B + CIN. SUM is the low bit, COUT the high bit.\n\nTip: one gate's output can feed several pins.",
            Inputs = ["A", "B", "CIN"], Outputs = ["SUM", "COUT"], Cols = 3, Rows = 3, Par = 3, Width = 30, Height = 21,
            Tests = Truth(3, i => [(Ones(i) & 1) != 0, Ones(i) >= 2]),
        },
        new Level
        {
            Id = "fullsub", Name = "FULL SUBTRACTOR",
            Description = "Work out A - B - BIN. DIFF is the low bit of the result. BOUT is 1 when it goes below zero.",
            Inputs = ["A", "B", "BIN"], Outputs = ["DIFF", "BOUT"], Cols = 3, Rows = 3, Par = 2, Width = 30, Height = 21,
            Tests = Truth(3, i =>
            {
                int d = (i[0] ? 1 : 0) - (i[1] ? 1 : 0) - (i[2] ? 1 : 0);
                return [(d & 1) != 0, d < 0];
            }),
        },
        new Level
        {
            Id = "par4", Name = "PARITY 4",
            Description = "OUT is 1 when an odd number of A, B, C, D are 1.",
            Inputs = ["A", "B", "C", "D"], Outputs = ["OUT"], Cols = 3, Rows = 3, Par = 3, Width = 30, Height = 21,
            Tests = Truth(4, i => [i[0] ^ i[1] ^ i[2] ^ i[3]]),
        },
        new Level
        {
            Id = "inc3", Name = "PLUS ONE",
            Description = "A2 A1 A0 is a 3-bit number. Output it plus one as B2 B1 B0, wrapping from 7 back to 0.",
            Inputs = ["A2", "A1", "A0"], Outputs = ["B2", "B1", "B0"], Cols = 3, Rows = 3, Par = 3, Width = 30, Height = 21,
            Tests = Truth(3, i => Bits((Num(i) + 1) & 7, 3)),
        },
        new Level
        {
            Id = "cmp", Name = "COMPARATOR",
            Description = "A1 A0 and B1 B0 are 2-bit numbers. GT is 1 when A > B. EQ is 1 when A = B.",
            Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["GT", "EQ"], Cols = 4, Rows = 3, Par = 3, Width = 35, Height = 23,
            Tests = Truth(4, i =>
            {
                int a = Num(i[0], i[1]), b = Num(i[2], i[3]);
                return [a > b, a == b];
            }),
        },
        new Level
        {
            Id = "add2", Name = "2-BIT ADDER",
            Description = "Add the 2-bit numbers A1 A0 and B1 B0. The 3-bit result is S2 S1 S0.",
            Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["S2", "S1", "S0"], Cols = 4, Rows = 3, Par = 5, Width = 45, Height = 31,
            Tests = Truth(4, i =>
            {
                int s = Num(i[0], i[1]) + Num(i[2], i[3]);
                return Bits(s, 3);
            }),
        },
        new Level
        {
            Id = "mul2", Name = "MULTIPLIER",
            Description = "Multiply the 2-bit numbers A1 A0 and B1 B0. The 4-bit product is P3 P2 P1 P0.",
            Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["P3", "P2", "P1", "P0"], Cols = 4, Rows = 3, Par = 6, Width = 45, Height = 31,
            Tests = Truth(4, i => Bits(Num(i[0], i[1]) * Num(i[2], i[3]), 4)),
        },

        // ------------------------------------------------------------------ 5. MEMORY
        new Level
        {
            Id = "srlatch", Name = "SET AND RESET",
            Description = "Memory! S sets Q to 1 and R resets it to 0. While both are 0, Q keeps its last value. If both are 1, R wins.\n\nThe tests run in order without resetting. A gate's output may be wired back into its own inputs.",
            Inputs = ["S", "R"], Outputs = ["Q"], Cols = 3, Rows = 2, Par = 1, Width = 22, Height = 16, Sequential = true,
            Tests = Sequence("00>0", "10>1", "00>1", "01>0", "00>0", "10>1", "00>1", "11>0", "00>0", "01>0", "10>1", "11>0", "10>1"),
        },
        new Level
        {
            Id = "latch", Name = "D LATCH",
            Description = "While EN is 1, Q copies D. While EN is 0, Q keeps its last value.",
            Inputs = ["D", "EN"], Outputs = ["Q"], Cols = 3, Rows = 2, Par = 1, Width = 22, Height = 16, Sequential = true,
            Tests = Sequence("00>0", "10>0", "11>1", "01>0", "11>1", "10>1", "00>1", "01>0", "00>0", "10>0"),
        },
        new Level
        {
            Id = "reg2", Name = "2-BIT REGISTER",
            Description = "While WE is 1, Q1 Q0 copy D1 D0. While WE is 0, they keep their last values.",
            Inputs = ["D1", "D0", "WE"], Outputs = ["Q1", "Q0"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17, Sequential = true,
            Tests = Sequence("000>00", "101>10", "000>10", "010>10", "011>01", "110>01", "111>11", "000>11", "001>00", "110>00"),
        },
        new Level
        {
            Id = "dff", Name = "FLIP-FLOP",
            Description = "Q takes the value of D at the moment CLK goes from 0 to 1, and holds it the rest of the time, even while CLK stays 1.\n\nTry two latches in a row: one that is open while CLK is 0, and one that is open while CLK is 1.",
            Inputs = ["D", "CLK"], Outputs = ["Q"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17, Sequential = true,
            Tests = Sequence("00>0", "10>0", "11>1", "01>1", "00>1", "10>1", "00>1", "01>0", "11>0", "10>0", "11>1", "10>1", "00>1", "01>0"),
        },
        new Level
        {
            Id = "toggle", Name = "TOGGLE",
            Description = "Q flips every time CLK goes from 0 to 1, and holds otherwise. Q starts at 0.\n\nEvery gate takes one step to react, so think about which signals change first.",
            Inputs = ["CLK"], Outputs = ["Q"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17, Sequential = true,
            Tests = Sequence("0>0", "1>1", "0>1", "1>0", "0>0", "1>1", "0>1", "1>0", "0>0"),
        },
        new Level
        {
            Id = "tff", Name = "TOGGLE ENABLE",
            Description = "When CLK goes from 0 to 1, Q flips if T is 1 and holds if T is 0. Q starts at 0.",
            Inputs = ["T", "CLK"], Outputs = ["Q"], Cols = 3, Rows = 2, Par = 3, Width = 30, Height = 17, Sequential = true,
            Tests = Sequence("00>0", "01>0", "00>0", "10>0", "11>1", "10>1", "11>0", "01>0", "00>0", "01>0", "00>0",
                             "10>0", "11>1", "01>1", "00>1", "10>1", "11>0", "10>0"),
        },
        new Level
        {
            Id = "counter", Name = "COUNTER",
            Description = "Q1 Q0 is a 2-bit number that goes up by one on every rising edge of CLK, wrapping from 3 back to 0.",
            Inputs = ["CLK"], Outputs = ["Q1", "Q0"], Cols = 4, Rows = 3, Par = 4, Width = 32, Height = 23, Sequential = true,
            Tests = Sequence("0>00", "1>01", "0>01", "1>10", "0>10", "1>11", "0>11", "1>00", "0>00", "1>01"),
        },
        new Level
        {
            Id = "downcount", Name = "COUNTDOWN",
            Description = "Q1 Q0 is a 2-bit number that goes down by one on every rising edge of CLK, wrapping from 0 to 3.",
            Inputs = ["CLK"], Outputs = ["Q1", "Q0"], Cols = 4, Rows = 3, Par = 4, Width = 32, Height = 23, Sequential = true,
            Tests = Sequence("0>00", "1>11", "0>11", "1>10", "0>10", "1>01", "0>01", "1>00", "0>00", "1>11"),
        },

        // ------------------------------------------------------------------ 6. SEQUENCES: clocked circuits
        new Level
        {
            Id = "graycount", Name = "GRAY COUNTER",
            Description = "On every rising edge of CLK, Q1 Q0 steps through 00, 01, 11, 10 and back to 00: only one bit changes at a time.",
            Inputs = ["CLK"], Outputs = ["Q1", "Q0"], Cols = 4, Rows = 3, Par = 4, Width = 32, Height = 23, Sequential = true,
            Tests = Sequence("0>00", "1>01", "0>01", "1>11", "0>11", "1>10", "0>10", "1>00", "0>00", "1>01"),
        },
        new Level
        {
            Id = "twoinrow", Name = "TWO IN A ROW",
            Description = "D is read on every rising edge of CLK. OUT is 1 when the last two bits read were both 1, and changes only on a rising edge.",
            Inputs = ["D", "CLK"], Outputs = ["OUT"], Cols = 4, Rows = 3, Par = 4, Width = 32, Height = 23, Sequential = true,
            Tests = Sequence("00>0", "10>0", "11>0", "10>0", "11>1", "01>1", "00>1", "01>0", "10>0", "11>0", "10>0",
                             "11>1", "10>1", "11>1", "01>1", "00>1", "01>0", "00>0"),
        },
        new Level
        {
            Id = "mod3", Name = "COUNT TO THREE",
            Description = "On every rising edge of CLK, Q1 Q0 steps through 00, 01, 10 and back to 00. It never shows 11.",
            Inputs = ["CLK"], Outputs = ["Q1", "Q0"], Cols = 4, Rows = 3, Par = 5, Width = 40, Height = 27, Sequential = true,
            Tests = Sequence("0>00", "1>01", "0>01", "1>10", "0>10", "1>00", "0>00", "1>01", "0>01", "1>10", "0>10", "1>00"),
        },
        new Level
        {
            Id = "serialadd", Name = "SERIAL ADDER",
            Description = "Two numbers arrive one bit at a time on A and B, lowest bit first, with a clock pulse for each bit.\n\nSUM is A + B + the carry kept from the bits before it (its low bit). On each rising edge of CLK, keep this bit's carry for the next one. The carry starts at 0.",
            Inputs = ["A", "B", "CLK"], Outputs = ["SUM"], Cols = 4, Rows = 3, Par = 5, Width = 40, Height = 27, Sequential = true,
            Tests = SerialAddRows(4, (5, 3), (6, 7), (11, 13)),
        },
        new Level
        {
            Id = "shift3", Name = "SHIFT REGISTER",
            Description = "On every rising edge of CLK, Q0 takes D, Q1 takes the old Q0 and Q2 takes the old Q1. Between edges nothing changes.",
            Inputs = ["D", "CLK"], Outputs = ["Q0", "Q1", "Q2"], Cols = 4, Rows = 3, Par = 6, Width = 45, Height = 27, Sequential = true,
            Tests = Sequence("00>000", "10>000", "11>100", "01>100", "00>100", "01>010", "00>010", "10>010", "11>101",
                             "10>101", "11>110", "01>110", "00>110", "01>011", "00>011", "01>001", "00>001", "01>000"),
        },
        new Level
        {
            Id = "count3", Name = "3-BIT COUNTER",
            Description = "Q2 Q1 Q0 is a 3-bit number that goes up by one on every rising edge of CLK, wrapping from 7 back to 0.",
            Inputs = ["CLK"], Outputs = ["Q2", "Q1", "Q0"], Cols = 4, Rows = 3, Par = 6, Width = 45, Height = 27, Sequential = true,
            Tests = CountRows(8, 9, n => Bits(n, 3)),
        },
        new Level
        {
            Id = "countrst", Name = "RESET BUTTON",
            Description = "A 2-bit counter: Q1 Q0 goes up by one on every rising edge of CLK, wrapping from 3 to 0.\n\nWhile RST is 1, the count goes straight to 00 and stays there, whatever CLK does.",
            Inputs = ["CLK", "RST"], Outputs = ["Q1", "Q0"], Cols = 4, Rows = 3, Par = 6, Width = 45, Height = 27, Sequential = true,
            Tests = Sequence("00>00", "10>01", "00>01", "10>10", "00>10", "01>00", "00>00", "10>01", "00>01", "10>10",
                             "11>00", "10>00", "00>00", "10>01", "00>01", "10>10", "00>10", "10>11", "00>11", "10>00"),
        },
        new Level
        {
            Id = "updown", Name = "UP AND DOWN",
            Description = "A 2-bit counter that changes on every rising edge of CLK: Q1 Q0 goes up by one while UP is 1, and down by one while UP is 0, wrapping around either way.",
            Inputs = ["CLK", "UP"], Outputs = ["Q1", "Q0"], Cols = 4, Rows = 3, Par = 6, Width = 45, Height = 27, Sequential = true,
            Tests = Sequence("01>00", "11>01", "01>01", "11>10", "01>10", "00>10", "10>01", "00>01", "10>00", "00>00",
                             "10>11", "00>11", "01>11", "11>00", "01>00", "11>01"),
        },

        // ------------------------------------------------------------------ 7. ROM AND SCREEN
        new Level
        {
            Id = "checker", Name = "CHECKERBOARD",
            Description = "Draw a checkerboard on the 4x4 screen, with its top left pixel lit.\n\n" +
                          "R1 R0 pick a row and C1 C0 a column of the screen. While WE is 1, the screen's pixel at its address takes D. The screen is write only, so it can't remember anything for you.\n\n" +
                          "The tests visit every address in turn: first with WE at 0 to set the address, then with WE at 1 to write. Every row checks the whole screen.",
            Inputs = ["R1", "R0", "C1", "C0", "WE"], Outputs = [], Sequential = true,
            Cols = 3, Rows = 2, Par = 1, Width = 40, Height = 30,
            Blocks = [new LevelBlock(BlockKind.Screen, 2, 2, 26, 11)],
            Tests = WriteRows(4, 4, (r, c) => (r, c, (r + c) % 2 == 0)),
        },
        new Level
        {
            Id = "copy", Name = "COPY",
            Description = "The ROM on the left holds a 4x4 picture. Copy it onto the screen on the right.\n\n" +
                          "The ROM's output Q is the bit at its address, one step later. It is read only, so you can't change it.\n\n" +
                          "This one needs no gates at all.",
            Inputs = ["R1", "R0", "C1", "C0", "WE"], Outputs = [], Sequential = true,
            Cols = 3, Rows = 2, Par = 0, Width = 50, Height = 30,
            Blocks = [new LevelBlock(BlockKind.Rom, 2, 2, 12, 11, CopyPicture), new LevelBlock(BlockKind.Screen, 2, 2, 34, 11)],
            Tests = WriteRows(4, 4, (r, c) => (r, c, CopyPicture[r][c] == '1')),
        },
        new Level
        {
            Id = "invert", Name = "NEGATIVE",
            Description = "Copy the ROM's picture onto the screen with every pixel the other way round: lit where the ROM is dark, dark where it is lit.",
            Inputs = ["R1", "R0", "C1", "C0", "WE"], Outputs = [], Sequential = true,
            Cols = 3, Rows = 2, Par = 1, Width = 50, Height = 30,
            Blocks = [new LevelBlock(BlockKind.Rom, 2, 2, 12, 11, InvertPicture), new LevelBlock(BlockKind.Screen, 2, 2, 34, 11)],
            Tests = WriteRows(4, 4, (r, c) => (r, c, InvertPicture[r][c] == '0')),
        },
        new Level
        {
            Id = "frame", Name = "FRAME",
            Description = "Light the 12 pixels around the edge of the screen and leave the 4 in the middle dark.",
            Inputs = ["R1", "R0", "C1", "C0", "WE"], Outputs = [], Sequential = true,
            Cols = 3, Rows = 2, Par = 2, Width = 40, Height = 30,
            Blocks = [new LevelBlock(BlockKind.Screen, 2, 2, 26, 11)],
            Tests = WriteRows(4, 4, (r, c) => (r, c, r is 0 or 3 || c is 0 or 3)),
        },
        new Level
        {
            Id = "diff", Name = "SPOT THE DIFFERENCE",
            Description = "The two ROMs hold nearly the same picture. Light a pixel on the screen where they differ, and leave the rest dark.",
            Inputs = ["R1", "R0", "C1", "C0", "WE"], Outputs = [], Sequential = true,
            Cols = 3, Rows = 2, Par = 1, Width = 50, Height = 30,
            Blocks = [new LevelBlock(BlockKind.Rom, 2, 2, 12, 4, DiffLeft), new LevelBlock(BlockKind.Rom, 2, 2, 12, 19, DiffRight),
                      new LevelBlock(BlockKind.Screen, 2, 2, 34, 11)],
            Tests = WriteRows(4, 4, (r, c) => (r, c, DiffLeft[r][c] != DiffRight[r][c])),
        },
        new Level
        {
            Id = "mirror", Name = "MIRROR",
            Description = "The ROM on the left holds a 4x4 picture. Copy it onto the screen on the right, flipped left to right.\n\n" +
                          "R1 R0 pick a row and C1 C0 a column. The ROM's output Q is the bit at its address, one step later. While WE is 1, the screen's pixel at its address takes D. The ROM is read only and the screen write only, so neither can remember anything for you.\n\n" +
                          "The tests visit every address in turn: first with WE at 0 to set the address, then with WE at 1 to write. Every row checks the whole screen.",
            Inputs = ["R1", "R0", "C1", "C0", "WE"], Outputs = [], Sequential = true,
            Cols = 3, Rows = 2, Par = 2, Width = 50, Height = 30,
            Blocks = [new LevelBlock(BlockKind.Rom, 2, 2, 12, 11, MirrorPicture), new LevelBlock(BlockKind.Screen, 2, 2, 34, 11)],
            Tests = MirrorRows(MirrorPicture),
        },
        new Level
        {
            Id = "rot90", Name = "QUARTER TURN",
            Description = "Copy the ROM's picture onto the screen turned a quarter turn clockwise: the ROM's top row becomes the screen's right column.",
            Inputs = ["R1", "R0", "C1", "C0", "WE"], Outputs = [], Sequential = true,
            Cols = 3, Rows = 2, Par = 2, Width = 50, Height = 30,
            Blocks = [new LevelBlock(BlockKind.Rom, 2, 2, 12, 11, RotatePicture), new LevelBlock(BlockKind.Screen, 2, 2, 34, 11)],
            Tests = WriteRows(4, 4, (r, c) => (c, 3 - r, RotatePicture[r][c] == '1')),
        },
        new Level
        {
            Id = "rot180", Name = "UPSIDE DOWN",
            Description = "Copy the ROM's picture onto the screen turned half way round: the top left pixel goes to the bottom right.",
            Inputs = ["R1", "R0", "C1", "C0", "WE"], Outputs = [], Sequential = true,
            Cols = 4, Rows = 2, Par = 4, Width = 56, Height = 30,
            Blocks = [new LevelBlock(BlockKind.Rom, 2, 2, 12, 11, RotatePicture), new LevelBlock(BlockKind.Screen, 2, 2, 40, 11)],
            Tests = WriteRows(4, 4, (r, c) => (3 - r, 3 - c, RotatePicture[r][c] == '1')),
        },

        // ------------------------------------------------------------------ 8. DISPLAYS
        new Level
        {
            Id = "digit", Name = "DIGIT DISPLAY",
            Description = "B1 B0 form a 2-bit number from 0 to 3. Show it on the display.\n\nEach segment is an output: A on top, then clockwise B, C, D, E, F, and G across the middle. DP is the decimal point; keep it off. The upper segments' pins (F A G B) are above the display, the others (E D C DP) below.\n\nA gate with no wired inputs outputs W, so it can hold a segment on.",
            Inputs = ["B1", "B0"], Outputs = ["A", "B", "C", "D", "E", "F", "G", "DP"], Display = true,
            Cols = 3, Rows = 2, Par = 5, Width = 44, Height = 41,
            Tests = Truth(2, i => Segments(Num(i[0], i[1]))),
        },
        new Level
        {
            Id = "octal", Name = "OCTAL DIGIT",
            Description = "B2 B1 B0 form a 3-bit number from 0 to 7. Show it on the display, with the decimal point off.",
            Inputs = ["B2", "B1", "B0"], Outputs = ["A", "B", "C", "D", "E", "F", "G", "DP"], Display = true,
            Cols = 4, Rows = 3, Par = 8, Width = 54, Height = 45,
            Tests = Truth(3, i => Segments(Num(i))),
        },
        new Level
        {
            Id = "bcd", Name = "DECIMAL DIGIT",
            Description = "B3 B2 B1 B0 form a number from 0 to 9. Show it on the display, with the decimal point off.\n\nThe inputs never go above 9, so the display can show anything for 10 to 15.",
            Inputs = ["B3", "B2", "B1", "B0"], Outputs = ["A", "B", "C", "D", "E", "F", "G", "DP"], Display = true,
            Cols = 4, Rows = 3, Par = 8, Width = 54, Height = 45,
            Tests = Truth(4, i => Segments(Math.Min(Num(i), 9))).Take(10).ToList(),
        },
        new Level
        {
            Id = "dispcount", Name = "SCOREBOARD",
            Description = "Count CLK's rising edges on the display: 0, 1, 2, 3, then back to 0. Keep the decimal point off.\n\nThe display starts at 0 with CLK at 0, and every gate starts at 0.",
            Inputs = ["CLK"], Outputs = ["A", "B", "C", "D", "E", "F", "G", "DP"], Display = true, Sequential = true,
            Cols = 4, Rows = 3, Par = 9, Width = 54, Height = 45,
            Tests = CountRows(4, 9, n => Segments(n)),
        },
        new Level
        {
            Id = "calc", Name = "CALCULATOR",
            Description = "Add the 2-bit numbers A1 A0 and B1 B0, and show the sum (0 to 6) on the display, with the decimal point off.",
            Inputs = ["A1", "A0", "B1", "B0"], Outputs = ["A", "B", "C", "D", "E", "F", "G", "DP"], Display = true,
            Cols = 4, Rows = 4, Par = 9, Width = 56, Height = 50,
            Tests = Truth(4, i => Segments(Num(i[0], i[1]) + Num(i[2], i[3]))),
        },
        new Level
        {
            Id = "hex", Name = "HEX DIGIT",
            Description = "B3 B2 B1 B0 form a number from 0 to 15. Show it as one hexadecimal digit: 0 to 9, then A, b, C, d, E, F for 10 to 15. Keep the decimal point off.",
            Inputs = ["B3", "B2", "B1", "B0"], Outputs = ["A", "B", "C", "D", "E", "F", "G", "DP"], Display = true,
            Cols = 5, Rows = 4, Par = 13, Width = 64, Height = 52,
            Tests = Truth(4, i => Segments(Num(i))),
        },
        new Level
        {
            Id = "count10", Name = "ONE-DIGIT COUNTER",
            Description = "Count CLK's rising edges on the display: 0, 1, 2 ... 9, then back to 0. Keep the decimal point off.\n\nThe display starts at 0 with CLK at 0, and every gate starts at 0.",
            Inputs = ["CLK"], Outputs = ["A", "B", "C", "D", "E", "F", "G", "DP"], Display = true, Sequential = true,
            Cols = 6, Rows = 4, Par = 18, Width = 70, Height = 56,
            Tests = CountRows(10, 11, n => Segments(n)),
        },
        new Level
        {
            Id = "count20", Name = "TWO-DIGIT COUNTER",
            Description = "Count CLK's rising edges on the two displays: 00, 01, 02 ... 19, then back to 00. Show the tens digit as 0 or 1 on the left display, the ones digit on the right; keep both decimal points off.\n\nThe displays start at 00 with CLK at 0, and every gate starts at 0.\n\nThe outputs are T.. for the tens display and U.. for the ones; the test table shows the number each row wants.",
            Inputs = ["CLK"],
            Outputs = ["TA", "TB", "TC", "TD", "TE", "TF", "TG", "TDP", "UA", "UB", "UC", "UD", "UE", "UF", "UG", "UDP"],
            Display = true, Sequential = true,
            Cols = 6, Rows = 4, Par = 21, Width = 76, Height = 60,
            Tests = CountRows(20, 21, n => Segments(n / 10).Concat(Segments(n % 10)).ToArray()),
        },
    };

    /// <summary>The sandbox: its own mode, not one of the puzzles. An endless board with no goals or tests.</summary>
    public static Level Sandbox() => new Level
    {
        Id = "sandbox", Name = "SANDBOX",
        Description = "No goals, no tests. An endless board to build whatever you like: oscillators, counters, adders...\n\nA wire can have only one output driving it: the board won't let you short two together.\n\nPan with the middle mouse button or the arrow keys, zoom with the mouse wheel, Home to recenter.",
        Inputs = ["I0", "I1", "I2", "I3"], Outputs = ["O0", "O1", "O2", "O3"], Cols = 8, Rows = 8, Par = 0, Width = 40, Height = 28, UnlimitedGates = true, FreeTerminals = true,
    };
}
