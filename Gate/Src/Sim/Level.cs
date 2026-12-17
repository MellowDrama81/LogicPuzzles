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
    /// Runs every test row on a copy of the circuit. Combinational levels reset all gates to 0
    /// before each row; sequential levels reset once and then play the rows in order.
    /// </summary>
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
            bool ok = true;
            for (int o = 0; o < row.Out.Length; o++)
                if (c.OutputValue(o) != row.Out[o]) ok = false;
            if (row.Screens is { } screens)
            {
                var shown = c.Blocks.Where(b => !b.IsRom).ToArray();
                for (int s = 0; s < screens.Length; s++)
                    if (screens[s] is { } want && (s >= shown.Length || !ScreenShows(shown[s], want))) ok = false;
            }
            results[r] = ok ? RowResult.Pass : RowResult.Fail;
            if (!ok) failures++;
        }
        return results;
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

    /// <summary>Segments a..g lit for each digit 0-9 (bit 6 = a ... bit 0 = g).</summary>
    static readonly int[] Digits = [0b1111110, 0b0110000, 0b1101101, 0b1111001, 0b0110011, 0b1011011, 0b1011111, 0b1110000, 0b1111111, 0b1111011];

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
            sb.Append(bits == 0 ? ' ' : digit >= 0 ? (char)('0' + digit) : '?');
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

    public static List<Level> All() => new()
    {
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
            Id = "xor", Name = "XOR",
            Description = "OUT is 1 when exactly one of A and B is 1.",
            Inputs = ["A", "B"], Outputs = ["OUT"], Cols = 2, Rows = 2, Par = 1, Width = 20, Height = 14,
            Tests = Truth(2, i => [i[0] ^ i[1]]),
        },
        new Level
        {
            Id = "and3", Name = "TRIPLE AND",
            Description = "OUT is 1 only when A, B and C are all 1.\n\nHint: W, X, Y and Z do not have to be fixed. They can be wired to signals too.",
            Inputs = ["A", "B", "C"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 1, Width = 22, Height = 17,
            Tests = Truth(3, i => [i[0] && i[1] && i[2]]),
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
            Tests = Truth(3, i => [(i[0] ? 1 : 0) + (i[1] ? 1 : 0) + (i[2] ? 1 : 0) >= 2]),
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
            Id = "par3", Name = "PARITY 3",
            Description = "OUT is 1 when an odd number of A, B, C are 1.",
            Inputs = ["A", "B", "C"], Outputs = ["OUT"], Cols = 3, Rows = 2, Par = 2, Width = 25, Height = 17,
            Tests = Truth(3, i => [i[0] ^ i[1] ^ i[2]]),
        },
        new Level
        {
            Id = "digit", Name = "DIGIT DISPLAY",
            Description = "B1 B0 form a 2-bit number from 0 to 3. Show it on the display.\n\nEach segment is an output: A on top, then clockwise B, C, D, E, F, and G across the middle. DP is the decimal point; keep it off. The upper segments' pins (F A G B) are above the display, the others (E D C DP) below.\n\nA gate with no wired inputs outputs W, so it can hold a segment on.",
            Inputs = ["B1", "B0"], Outputs = ["A", "B", "C", "D", "E", "F", "G", "DP"], Display = true,
            Cols = 3, Rows = 2, Par = 5, Width = 44, Height = 27,
            Tests = Truth(2, i => Segments(Num(i[0], i[1]))),
        },
        new Level
        {
            Id = "full", Name = "FULL ADDER",
            Description = "Add three bits A + B + CIN. SUM is the low bit, COUT the high bit.\n\nTip: a wire fed by more than one output carries their OR (wired-OR).",
            Inputs = ["A", "B", "CIN"], Outputs = ["SUM", "COUT"], Cols = 3, Rows = 3, Par = 3, Width = 30, Height = 21,
            Tests = Truth(3, i =>
            {
                int s = (i[0] ? 1 : 0) + (i[1] ? 1 : 0) + (i[2] ? 1 : 0);
                return [(s & 1) != 0, s >= 2];
            }),
        },
        new Level
        {
            Id = "mux4", Name = "4:1 MUX",
            Description = "S1 S0 form a 2-bit number n. OUT copies input Dn.\n(Scroll the table with the mouse wheel.)",
            Inputs = ["S1", "S0", "D0", "D1", "D2", "D3"], Outputs = ["OUT"], Cols = 3, Rows = 3, Par = 1, Width = 25, Height = 21,
            Tests = Truth(6, i => [i[2 + Num(i[0], i[1])]]),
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
            Id = "latch", Name = "D LATCH",
            Description = "Memory! While EN is 1, Q copies D. While EN is 0, Q keeps its last value.\n\nThe tests run in order without resetting. A gate's output may be wired back into its own inputs.",
            Inputs = ["D", "EN"], Outputs = ["Q"], Cols = 3, Rows = 2, Par = 1, Width = 22, Height = 16, Sequential = true,
            Tests = Sequence("00>0", "10>0", "11>1", "01>0", "11>1", "10>1", "00>1", "01>0", "00>0", "10>0"),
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
            Id = "counter", Name = "COUNTER",
            Description = "Q1 Q0 is a 2-bit number that goes up by one on every rising edge of CLK, wrapping from 3 back to 0.",
            Inputs = ["CLK"], Outputs = ["Q1", "Q0"], Cols = 4, Rows = 3, Par = 4, Width = 32, Height = 23, Sequential = true,
            Tests = Sequence("0>00", "1>01", "0>01", "1>10", "0>10", "1>11", "0>11", "1>00", "0>00", "1>01"),
        },
        new Level
        {
            Id = "count20", Name = "TWO-DIGIT COUNTER",
            Description = "Count CLK's rising edges on the two displays: 00, 01, 02 ... 19, then back to 00. Show the tens digit as 0 or 1 on the left display, the ones digit on the right; keep both decimal points off.\n\nThe displays start at 00 with CLK at 0, and every gate starts at 0.\n\nThe outputs are T.. for the tens display and U.. for the ones; the test table shows the number each row wants.",
            Inputs = ["CLK"],
            Outputs = ["TA", "TB", "TC", "TD", "TE", "TF", "TG", "TDP", "UA", "UB", "UC", "UD", "UE", "UF", "UG", "UDP"],
            Display = true, Sequential = true,
            Cols = 6, Rows = 4, Par = 21, Width = 76, Height = 46,
            Tests = CountRows(20, 21, n => Segments(n / 10).Concat(Segments(n % 10)).ToArray()),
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
    };

    /// <summary>The sandbox: its own mode, not one of the puzzles. An endless board with no goals or tests.</summary>
    public static Level Sandbox() => new Level
    {
        Id = "sandbox", Name = "SANDBOX",
        Description = "No goals, no tests. An endless board to build whatever you like: oscillators, counters, adders...\n\nA wire fed by several outputs is on when any of them is (wired-OR).\n\nPan with the middle mouse button or the arrow keys, zoom with the mouse wheel, Home to recenter.",
        Inputs = ["I0", "I1", "I2", "I3"], Outputs = ["O0", "O1", "O2", "O3"], Cols = 8, Rows = 8, Par = 0, Width = 40, Height = 28, UnlimitedGates = true, FreeTerminals = true,
    };
}
