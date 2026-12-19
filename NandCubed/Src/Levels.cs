namespace NandCubed;

/// <summary>
/// One row of a level's test: a colour (0 to 7) for each input and output. Outputs left out of <see cref="Checked"/>
/// (shown as -) aren't tested.
/// </summary>
public sealed record TestRow(int[] In, int[] Out, bool[]? Checked = null)
{
    public bool Checks(int o) => Checked is null || Checked[o];
}

public sealed class Level
{
    public required string Id;
    public required string Name;
    public string Description = "";
    /// <summary>The board's size in hexes; 0 (the default) sizes it from the par, see <see cref="Levels.All"/>.</summary>
    public int Width, Height;
    public string[] Inputs = [];
    public string[] Outputs = [];
    /// <summary>Which inputs and outputs are colours ('c'); the rest are bits, black or white.</summary>
    public string InKinds = "", OutKinds = "";
    public List<TestRow> Tests = new();
    public int Par;
    public bool Sequential;
    public bool Sandbox;

    public bool IsColourIn(int i) => i < InKinds.Length && InKinds[i] == 'c';
    public bool IsColourOut(int o) => o < OutKinds.Length && OutKinds[o] == 'c';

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
            for (int i = 0; i < Inputs.Length; i++) b.Cells[InputPos(i)] = new Cell(CellKind.In, Rot: IsColourIn(i) ? 1 : 0, Index: i, Locked: true);
            for (int i = 0; i < Outputs.Length; i++) b.Cells[OutputPos(i)] = new Cell(CellKind.Out, Rot: IsColourOut(i) ? 1 : 0, Index: i, Locked: true);
        }
        return b;
    }
}

public static class Levels
{
    // ------------------------------------------------------------------ helpers for writing tests

    /// <summary>A bit as a signal: white for on, black for off.</summary>
    static int B(bool on) => on ? 7 : 0;
    static bool On(int v) => v == 7;
    static int R(int c) => c >> 2 & 1;
    static int G(int c) => c >> 1 & 1;
    static int Bl(int c) => c & 1;
    static int Lights(int c) => R(c) + G(c) + Bl(c);

    /// <summary>n bits, the first the most significant, as black and white signals.</summary>
    static int[] Bits(int v, int n) => Enumerable.Range(0, n).Select(i => B((v >> (n - 1 - i) & 1) == 1)).ToArray();

    /// <summary>
    /// Every combination of the inputs, the first input changing slowest: a bit input ('b') is black or white, a
    /// colour input ('c') each of the eight colours in number order (black 0 to white 7).
    /// </summary>
    static List<TestRow> Table(string kinds, Func<int[], int[]> f)
    {
        var rows = new List<TestRow>();
        void Go(int i, int[] cur)
        {
            if (i == kinds.Length) { rows.Add(new TestRow((int[])cur.Clone(), f(cur))); return; }
            foreach (int v in kinds[i] == 'c' ? Enumerable.Range(0, 8) : [0, 7]) { cur[i] = v; Go(i + 1, cur); }
        }
        Go(0, new int[kinds.Length]);
        return rows;
    }

    /// <summary>
    /// A row from strings, a letter per terminal: 0 and 1 for black and white bits, or a colour's letter (k black,
    /// r g b, y m c, w white). A - among the outputs isn't checked.
    /// </summary>
    static TestRow Row(string ins, string outs) => new(ins.Select(Val).ToArray(), outs.Select(Val).ToArray(),
        outs.Contains('-') ? outs.Select(c => c != '-').ToArray() : null);

    static int Val(char c) => c switch { '0' or '-' => 0, '1' => 7, _ => Array.IndexOf(Colours.Letters, c) };

    /// <summary>
    /// Adds a RESET input after the others, and starts the test with a CLK pulse while RESET is on, which must set
    /// every output to 0 (black), or to resetTo. Before it nothing is checked: what memory holds at power-on is anyone's guess. The
    /// last input before RESET is the CLK.
    /// </summary>
    static List<TestRow> WithReset(List<TestRow> rows, int[]? resetTo = null)
    {
        int nIn = rows[0].In.Length, nOut = rows[0].Out.Length;
        int[] In(bool clk) { var a = new int[nIn + 1]; a[nIn - 1] = B(clk); a[nIn] = 7; return a; }
        var list = new List<TestRow> { new(In(false), new int[nOut], new bool[nOut]), new(In(true), resetTo ?? new int[nOut]) };
        list.AddRange(rows.Select(r => r with { In = [.. r.In, 0] }));
        return list;
    }

    /// <summary>A counter's rows: CLK on and off, the outputs after each rise given by f(count).</summary>
    static List<TestRow> Counting(int rises, Func<int, int[]> f)
    {
        var rows = new List<TestRow> { new([0], f(0)) };
        for (int n = 1; n <= rises; n++) { rows.Add(new([7], f(n))); rows.Add(new([0], f(n))); }
        return rows;
    }

    const string ResetNote = " RESET, held while CLK turns on, sets every output to black instead.";

    public static Level Sandbox() => new()
    {
        Id = "sandbox", Name = "SANDBOX", Sandbox = true,
        Description = "Build anything. Place inputs and outputs with the IN and OUT tools; click an input to change it, and press C over one to make it a colour or a bit.",
    };

    /// <summary>The level list comes in chapters of this many puzzles, each a little harder than the last.</summary>
    public const int PerChapter = 8;

    public static readonly string[] Chapters =
        ["BLACK AND WHITE", "COLOUR", "SPOTTING COLOURS", "COLOURS AS NUMBERS", "MEMORY", "ARITHMETIC", "CLOCKWORK", "MACHINES"];

    public static int ChapterOf(int li) => Math.Clamp(li, 0, Chapters.Length * PerChapter - 1) / PerChapter;
    public static int ChapterStart(int chapter) => chapter * PerChapter;

    /// <summary>
    /// Every puzzle, with boards sized from their pars: room for about 14 hexes a part, a little wider than tall,
    /// and tall enough for the terminals two rows apart down each side.
    /// </summary>
    public static List<Level> All()
    {
        var list = List();
        foreach (var lv in list)
        {
            if (lv.Width > 0 && lv.Height > 0) continue;
            double area = 70 + 14 * lv.Par;
            int w = Math.Max(10, (int)Math.Round(Math.Sqrt(area * 1.4)));
            int h = Math.Max((int)Math.Ceiling(area / w), 2 * Math.Max(lv.Inputs.Length, lv.Outputs.Length) + 3);
            lv.Width = w;
            lv.Height = h;
        }
        return list;
    }

    static List<Level> List() =>
    [
        // ---- 1. BLACK AND WHITE: bits only, NAND and MIX
        new()
        {
            Id = "wire", Name = "WIRE", Par = 0, Inputs = ["A"], Outputs = ["OUT"],
            Description = "OUT is on (white) when A is on.\n\nDrag with the WIRE tool from A to OUT. No parts needed.",
            Tests = Table("b", x => [x[0]]),
        },
        new()
        {
            Id = "not", Name = "NOT", Par = 1, Inputs = ["A"], Outputs = ["OUT"],
            Description = "OUT is on when A is off.\n\nA NAND's output is black when its input is white, and white for any other input.",
            Tests = Table("b", x => [B(!On(x[0]))]),
        },
        new()
        {
            Id = "nand", Name = "NAND", Par = 2, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is off only when A and B are both on.\n\nA MIX builds a colour: its red from the R input, its green from G and its blue from B. Fed A, B and B, it makes white only when both are on.",
            Tests = Table("bb", x => [B(!(On(x[0]) && On(x[1])))]),
        },
        new()
        {
            Id = "and", Name = "AND", Par = 3, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when A and B are both on.",
            Tests = Table("bb", x => [B(On(x[0]) && On(x[1]))]),
        },
        new()
        {
            Id = "notall", Name = "NOT ALL", Par = 2, Inputs = ["A", "B", "C"], Outputs = ["OUT"],
            Description = "OUT is off only when A, B and C are all on.",
            Tests = Table("bbb", x => [B(!x.All(On))]),
        },
        new()
        {
            Id = "or", Name = "OR", Par = 4, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when A or B (or both) is on.\n\nA wire can carry only one output: two on one wire are a short circuit, which the board won't let you make.",
            Tests = Table("bb", x => [B(On(x[0]) || On(x[1]))]),
        },
        new()
        {
            Id = "nor", Name = "NOR", Par = 5, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when neither A nor B is on.",
            Tests = Table("bb", x => [B(!On(x[0]) && !On(x[1]))]),
        },
        new()
        {
            Id = "xor", Name = "XOR", Par = 8, Inputs = ["A", "B"], Outputs = ["OUT"],
            Description = "OUT is on when exactly one of A and B is on.",
            Tests = Table("bb", x => [B(On(x[0]) != On(x[1]))]),
        },

        // ---- 2. COLOUR: SPLIT, and colours in and out
        new()
        {
            Id = "split", Name = "SPLIT", Par = 1, Inputs = ["X"], InKinds = "c", Outputs = ["R", "G", "B"],
            Description = "X is a colour. Turn on R when it has red in it, G when it has green, B when it has blue.\n\nA SPLIT takes a colour apart: each of its outputs is white when its colour is in the input.",
            Tests = Table("c", x => [B(R(x[0]) == 1), B(G(x[0]) == 1), B(Bl(x[0]) == 1)]),
        },
        new()
        {
            Id = "mix", Name = "MIX", Par = 1, Inputs = ["R", "G", "B"], Outputs = ["OUT"], OutKinds = "c",
            Description = "Make the colour with red in it when R is on, green when G is on and blue when B is on.",
            Tests = Table("bbb", x => [(x[0] & 4) | (x[1] & 2) | (x[2] & 1)]),
        },
        new()
        {
            Id = "red", Name = "RED ONLY", Par = 1, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is X with only its red kept: red if X has red in it, black if not.\n\nEach MIX input lets only its own colour through.",
            Tests = Table("c", x => [x[0] & 4]),
        },
        new()
        {
            Id = "swap", Name = "SWAP", Par = 2, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is X with red and blue swapped: red becomes blue, blue becomes red, and green stays.",
            Tests = Table("c", x => [(x[0] & 2) | (R(x[0]) == 1 ? 1 : 0) | (Bl(x[0]) == 1 ? 4 : 0)]),
        },
        new()
        {
            Id = "turn", Name = "TURN", Par = 2, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "Turn the colours round: red becomes green, green becomes blue and blue becomes red. So yellow becomes cyan.",
            Tests = Table("c", x => [(R(x[0]) == 1 ? 2 : 0) | (G(x[0]) == 1 ? 1 : 0) | (Bl(x[0]) == 1 ? 4 : 0)]),
        },
        new()
        {
            Id = "white", Name = "IS IT WHITE", Par = 2, Inputs = ["X"], InKinds = "c", Outputs = ["WHITE"],
            Description = "WHITE is on when X is white.",
            Tests = Table("c", x => [B(x[0] == 7)]),
        },
        new()
        {
            Id = "opposite", Name = "OPPOSITE", Par = 5, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT has every colour X doesn't, and none that it does: red becomes cyan, white becomes black.",
            Tests = Table("c", x => [7 - x[0]]),
        },
        new()
        {
            Id = "any", Name = "ANY LIGHT", Par = 6, Inputs = ["X"], InKinds = "c", Outputs = ["LIT"],
            Description = "LIT is on when X is any colour but black.",
            Tests = Table("c", x => [B(x[0] != 0)]),
        },

        // ---- 3. SPOTTING COLOURS: a colour in, answers about it out
        new()
        {
            Id = "yellow", Name = "SPOT YELLOW", Par = 4, Inputs = ["X"], InKinds = "c", Outputs = ["YELLOW"],
            Description = "YELLOW is on when X is yellow: red and green, without blue.",
            Tests = Table("c", x => [B(x[0] == 6)]),
        },
        new()
        {
            Id = "primary", Name = "PRIMARY", Par = 12, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"],
            Description = "OUT is on when X is red, green or blue: exactly one colour of light.",
            Tests = Table("c", x => [B(Lights(x[0]) == 1)]),
        },
        new()
        {
            Id = "grey", Name = "GREY", Par = 9, Inputs = ["X"], InKinds = "c", Outputs = ["GREY"],
            Description = "GREY is on when X is black or white.",
            Tests = Table("c", x => [B(x[0] is 0 or 7)]),
        },
        new()
        {
            Id = "most", Name = "MOSTLY ON", Par = 9, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"],
            Description = "OUT is on when X has at least two colours of light in it: yellow, magenta, cyan or white.",
            Tests = Table("c", x => [B(Lights(x[0]) >= 2)]),
        },
        new()
        {
            Id = "mixed", Name = "TWO LIGHTS", Par = 12, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"],
            Description = "OUT is on when X is yellow, magenta or cyan: exactly two colours of light.",
            Tests = Table("c", x => [B(Lights(x[0]) == 2)]),
        },
        new()
        {
            Id = "odd", Name = "ODD", Par = 16, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"],
            Description = "OUT is on when X has an odd number of colours of light: one (red, green, blue) or three (white).",
            Tests = Table("c", x => [B(Lights(x[0]) % 2 == 1)]),
        },
        new()
        {
            Id = "bright", Name = "BRIGHTNESS", Par = 19, Inputs = ["X"], InKinds = "c", Outputs = ["N1", "N0"],
            Description = "N1 N0 is how many colours of light X has, as a two-bit number: 0 for black up to 3 for white.",
            Tests = Table("c", x => Bits(Lights(x[0]), 2)),
        },
        new()
        {
            Id = "sort", Name = "SORT THE LIGHTS", Par = 18, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT has as many colours of light as X, gathered at the red end: black stays black, one light makes red, two make yellow and three white.",
            Tests = Table("c", x => [Lights(x[0]) switch { 0 => 0, 1 => 4, 2 => 6, _ => 7 }]),
        },

        // ---- 4. COLOURS AS NUMBERS: red is 4, green 2 and blue 1
        new()
        {
            Id = "double", Name = "DOUBLE", Par = 2, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "A colour is a number from 0 to 7: red is worth 4, green 2 and blue 1, so yellow is 6 and white 7.\n\nOUT is X times two, wrapping round past 7: blue (1) gives green (2), cyan (3) gives yellow (6), red (4) gives black (0).",
            Tests = Table("c", x => [x[0] * 2 % 8]),
        },
        new()
        {
            Id = "half", Name = "HALF", Par = 2, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is X halved, rounding down: white (7) gives cyan (3), blue (1) gives black (0).",
            Tests = Table("c", x => [x[0] / 2]),
        },
        new()
        {
            Id = "next", Name = "NEXT", Par = 20, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is X plus one, and 7 plus one wraps round to 0: black gives blue, cyan gives red, white gives black.",
            Tests = Table("c", x => [(x[0] + 1) % 8]),
        },
        new()
        {
            Id = "prev", Name = "PREVIOUS", Par = 24, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is X minus one, and 0 minus one wraps round to 7: blue gives black, black gives white.",
            Tests = Table("c", x => [(x[0] + 7) % 8]),
        },
        new()
        {
            Id = "neg", Name = "NEGATE", Par = 20, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is zero minus X, wrapping round: blue (1) gives white (7), green (2) gives yellow (6), red (4) stays red.",
            Tests = Table("c", x => [(8 - x[0]) % 8]),
        },
        new()
        {
            Id = "lamps", Name = "EIGHT LAMPS", Par = 27, Inputs = ["X"], InKinds = "c", Outputs = ["Y0", "Y1", "Y2", "Y3", "Y4", "Y5", "Y6", "Y7"],
            Description = "Turn on output Yn, where n is X's number. Only one lamp may be on.",
            Tests = Table("c", x => Enumerable.Range(0, 8).Select(i => B(i == x[0])).ToArray()),
        },
        new()
        {
            Id = "pick", Name = "PICK", Par = 20, Inputs = ["S", "A", "B"], InKinds = "bcc", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is A while S is off, and B while S is on.",
            Tests = Table("bcc", x => [On(x[0]) ? x[2] : x[1]]),
        },
        new()
        {
            Id = "add", Name = "ADD", Par = 46, Inputs = ["A", "B"], InKinds = "cc", Outputs = ["SUM"], OutKinds = "c",
            Description = "SUM is A plus B, wrapping round past 7: blue plus green is cyan (1 + 2 = 3), red plus red is black (4 + 4 = 8, which wraps to 0).",
            Tests = Table("cc", x => [(x[0] + x[1]) % 8]),
        },

        // ---- 5. MEMORY: outputs that loop back; rows are tested in order
        new()
        {
            Id = "sticky", Name = "STICKY", Par = 6, Sequential = true, Inputs = ["A", "CLEAR"], Outputs = ["OUT"],
            Description = "OUT turns on when A does, and stays on until CLEAR turns it off. Rows are tested in order.\n\nA part's output can loop back to its own inputs. When the power comes on, a loop like that may start either way, so nothing is checked (-) until CLEAR has set it.",
            Tests = [Row("00", "-"), Row("01", "0"), Row("00", "0"), Row("10", "1"), Row("00", "1"), Row("10", "1"), Row("00", "1"),
                     Row("01", "0"), Row("00", "0"), Row("10", "1"), Row("00", "1")],
        },
        new()
        {
            Id = "latch", Name = "LATCH", Par = 7, Sequential = true, Inputs = ["SET", "RESET"], Outputs = ["Q"],
            Description = "SET turns Q on and RESET turns it off; with both off, Q keeps its value. RESET wins if both are on.",
            Tests = [Row("00", "-"), Row("01", "0"), Row("00", "0"), Row("10", "1"), Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "1"),
                     Row("11", "0"), Row("00", "0")],
        },
        new()
        {
            Id = "hold", Name = "HOLD", Par = 8, Sequential = true, Inputs = ["D", "EN"], Outputs = ["Q"],
            Description = "While EN is on, Q copies D. While EN is off, Q keeps the last value it had.",
            Tests = [Row("00", "-"), Row("10", "-"), Row("11", "1"), Row("01", "0"), Row("11", "1"), Row("10", "1"),
                     Row("00", "1"), Row("01", "0"), Row("00", "0"), Row("10", "0")],
        },
        new()
        {
            Id = "rw", Name = "READ / WRITE", Par = 11, Sequential = true, Inputs = ["D", "WRITE", "READ"], Outputs = ["OUT"],
            Description = "WRITE stores D: while it's on, the stored bit copies D. OUT shows the stored bit, but only while READ is on.",
            Tests = [Row("000", "0"), Row("110", "0"), Row("001", "1"), Row("101", "1"), Row("000", "0"), Row("010", "0"),
                     Row("001", "0"), Row("111", "1"), Row("000", "0"), Row("001", "1")],
        },
        new()
        {
            Id = "holdc", Name = "HOLD A COLOUR", Par = 25, Sequential = true, Inputs = ["D", "EN"], InKinds = "cb", Outputs = ["Q"], OutKinds = "c",
            Description = "While EN is on, Q copies the colour D. While EN is off, Q keeps the last colour it had.",
            Tests = [Row("k0", "-"), Row("r0", "-"), Row("r1", "r"), Row("r0", "r"), Row("g0", "r"), Row("g1", "g"), Row("g0", "g"),
                     Row("w0", "g"), Row("c0", "g"), Row("c1", "c"), Row("m1", "m"), Row("m0", "m"), Row("y0", "m"), Row("k0", "m"),
                     Row("k1", "k"), Row("k0", "k"), Row("w0", "k")],
        },
        new()
        {
            Id = "order", Name = "IN ORDER", Par = 12, Sequential = true, Inputs = ["A", "B", "LOCK"], Outputs = ["OPEN"],
            Description = "OPEN turns on, and stays on, when B is pressed after A has been. Pressing B first does nothing. LOCK turns OPEN off and forgets A.",
            Tests = [Row("000", "-"), Row("001", "0"), Row("000", "0"), Row("010", "0"), Row("000", "0"), Row("100", "0"), Row("000", "0"),
                     Row("010", "1"), Row("000", "1"), Row("100", "1"), Row("000", "1"), Row("001", "0"), Row("000", "0"), Row("010", "0"),
                     Row("000", "0")],
        },
        new()
        {
            Id = "dff", Name = "FLIP-FLOP", Par = 17, Sequential = true, Inputs = ["D", "CLK"], Outputs = ["Q"],
            Description = "Q takes D's value at the moment CLK turns on, and keeps it until CLK turns on again: D changing at any other time does nothing.\n\nTry two HOLD circuits, one open while CLK is off and one while it's on.",
            Tests = [Row("00", "-"), Row("10", "-"), Row("11", "1"), Row("01", "1"), Row("00", "1"), Row("01", "0"),
                     Row("11", "0"), Row("10", "0"), Row("11", "1"), Row("00", "1"), Row("10", "1"), Row("11", "1"), Row("01", "1")],
        },
        new()
        {
            Id = "toggle", Name = "TOGGLE", Par = 20, Sequential = true, Inputs = ["CLK", "RESET"], Outputs = ["Q"],
            Description = "Q flips each time CLK turns on." + ResetNote,
            Tests = WithReset([Row("0", "0"), Row("1", "1"), Row("0", "1"), Row("1", "0"), Row("0", "0"), Row("1", "1"), Row("0", "1")]),
        },

        // ---- 6. ARITHMETIC
        new()
        {
            Id = "halfadd", Name = "HALF ADDER", Par = 9, Inputs = ["A", "B"], Outputs = ["SUM", "CARRY"],
            Description = "Add two bits: SUM is the low bit of A + B, CARRY the high bit.",
            Tests = Table("bb", x => Bits((On(x[0]) ? 1 : 0) + (On(x[1]) ? 1 : 0), 2).Reverse().ToArray()),
        },
        new()
        {
            Id = "full", Name = "FULL ADDER", Par = 18, Inputs = ["A", "B", "CIN"], Outputs = ["SUM", "COUT"],
            Description = "Add three bits: SUM is the low bit of A + B + CIN, COUT the high bit.",
            Tests = Table("bbb", x => Bits(x.Count(On), 2).Reverse().ToArray()),
        },
        new()
        {
            Id = "switch", Name = "LIGHT SWITCH", Par = 10, Inputs = ["S", "X"], InKinds = "bc", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is the colour X while S is on, and black while it's off.",
            Tests = Table("bc", x => [On(x[0]) ? x[1] : 0]),
        },
        new()
        {
            Id = "cmp", Name = "COMPARE", Par = 11, Inputs = ["A", "B"], Outputs = ["LESS", "SAME", "MORE"],
            Description = "LESS is on when A is less than B, SAME when they're equal, MORE when A is greater.",
            Tests = Table("bb", x => [B(!On(x[0]) && On(x[1])), B(x[0] == x[1]), B(On(x[0]) && !On(x[1]))]),
        },
        new()
        {
            Id = "prime", Name = "PRIME", Par = 8, Inputs = ["X"], InKinds = "c", Outputs = ["PRIME"],
            Description = "PRIME is on when X's number is a prime: green (2), cyan (3), magenta (5) or white (7).",
            Tests = Table("c", x => [B(x[0] is 2 or 3 or 5 or 7)]),
        },
        new()
        {
            Id = "times3", Name = "TIMES THREE", Par = 22, Inputs = ["X"], InKinds = "c", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is X times three, wrapping round past 7: blue (1) gives cyan (3), green (2) gives yellow (6), cyan (3) gives blue (9, which wraps to 1).",
            Tests = Table("c", x => [x[0] * 3 % 8]),
        },
        new()
        {
            Id = "fsub", Name = "FULL SUBTRACTOR", Par = 18, Inputs = ["A", "B", "BIN"], Outputs = ["DIFF", "BOUT"],
            Description = "Work out A - B - BIN: DIFF is the low bit, and BOUT is on when the answer is below zero.",
            Tests = Table("bbb", x => { int d = (On(x[0]) ? 1 : 0) - (On(x[1]) ? 1 : 0) - (On(x[2]) ? 1 : 0); return [B((d & 1) == 1), B(d < 0)]; }),
        },
        new()
        {
            Id = "sub", Name = "SUBTRACT", Par = 48, Inputs = ["A", "B"], InKinds = "cc", Outputs = ["DIFF", "BORROW"], OutKinds = "cb",
            Description = "DIFF is A minus B, wrapping round below 0: green minus blue is blue (2 - 1 = 1), black minus blue is white (0 - 1 = -1, which wraps to 7). BORROW is on when B is bigger than A.",
            Tests = Table("cc", x => [(x[0] - x[1] + 8) % 8, B(x[1] > x[0])]),
        },

        // ---- 7. CLOCKWORK: things that happen when CLK turns on
        new()
        {
            Id = "pstream", Name = "RUNNING PARITY", Par = 28, Sequential = true, Inputs = ["D", "CLK", "RESET"], Outputs = ["Q"],
            Description = "Each time CLK turns on, Q flips if D is on. So Q tells whether D has been on an odd number of times." + ResetNote,
            Tests = WithReset([Row("00", "0"), Row("10", "0"), Row("11", "1"), Row("01", "1"), Row("00", "1"), Row("01", "1"),
                     Row("00", "1"), Row("10", "1"), Row("11", "0"), Row("10", "0"), Row("11", "1"), Row("00", "1")]),
        },
        new()
        {
            Id = "count2", Name = "COUNTER", Par = 46, Sequential = true, Inputs = ["CLK", "RESET"], Outputs = ["Q1", "Q0"],
            Description = "Q1 Q0 counts up by one each time CLK turns on: 0, 1, 2, 3, then back to 0." + ResetNote,
            Tests = WithReset(Counting(5, n => Bits(n % 4, 2))),
        },
        new()
        {
            Id = "lights", Name = "TRAFFIC LIGHTS", Par = 51, Sequential = true, Inputs = ["CLK", "RESET"], Outputs = ["LIGHT"], OutKinds = "c",
            Description = "Each time CLK turns on, LIGHT steps on through red, yellow, green, yellow and back to red." + ResetNote.Replace("every output to black", "LIGHT to red"),
            Tests = WithReset(Counting(9, n => [(n % 4) switch { 0 => 4, 2 => 2, _ => 6 }]), resetTo: [4]),
        },
        new()
        {
            Id = "down2", Name = "COUNTDOWN", Par = 46, Sequential = true, Inputs = ["CLK", "RESET"], Outputs = ["Q1", "Q0"],
            Description = "Q1 Q0 counts down by one each time CLK turns on: 0, 3, 2, 1, then 0 again." + ResetNote,
            Tests = WithReset(Counting(5, n => Bits((4 - n % 4) % 4, 2))),
        },
        new()
        {
            Id = "snapc", Name = "SNAPSHOT", Par = 50, Sequential = true, Inputs = ["D", "CLK"], InKinds = "cb", Outputs = ["Q"], OutKinds = "c",
            Description = "Each time CLK turns on, Q takes the colour D has, and keeps it until CLK turns on again.",
            Tests = [Row("k0", "-"), Row("r0", "-"), Row("r1", "r"), Row("g1", "r"), Row("g0", "r"), Row("g1", "g"), Row("w1", "g"),
                     Row("w0", "g"), Row("w1", "w"), Row("c0", "w"), Row("c1", "c"), Row("y0", "c"), Row("k0", "c"), Row("k1", "k")],
        },
        new()
        {
            Id = "shift2", Name = "SHIFT", Par = 33, Sequential = true, Inputs = ["D", "CLK"], Outputs = ["Q1", "Q2"],
            Description = "Each time CLK turns on, Q1 takes D's value and Q2 takes the value Q1 had.",
            Tests = [Row("00", "--"), Row("10", "--"), Row("11", "1-"), Row("10", "1-"), Row("00", "1-"), Row("01", "01"),
                     Row("11", "01"), Row("10", "01"), Row("11", "10"), Row("00", "10"), Row("01", "01"), Row("00", "01"), Row("01", "00")],
        },
        new()
        {
            Id = "pause", Name = "PAUSE", Par = 55, Sequential = true, Inputs = ["EN", "CLK", "RESET"], Outputs = ["Q1", "Q0"],
            Description = "Q1 Q0 counts up by one each time CLK turns on, but only while EN is on." + ResetNote,
            Tests = WithReset([Row("10", "00"), Row("11", "01"), Row("10", "01"), Row("11", "10"), Row("01", "10"), Row("00", "10"),
                     Row("01", "10"), Row("10", "10"), Row("11", "11"), Row("10", "11"), Row("11", "00")]),
        },
        new()
        {
            Id = "count3", Name = "COLOUR COUNTER", Par = 74, Sequential = true, Inputs = ["CLK", "RESET"], Outputs = ["Q"], OutKinds = "c",
            Description = "Q counts up by one each time CLK turns on, from black (0) to white (7) and round again." + ResetNote,
            Tests = WithReset(Counting(9, n => [n % 8])),
        },

        // ---- 8. MACHINES: everything together
        new()
        {
            Id = "eq", Name = "SAME COLOUR", Par = 32, Inputs = ["A", "B"], InKinds = "cc", Outputs = ["SAME"],
            Description = "SAME is on when A and B are the same colour.",
            Tests = Table("cc", x => [B(x[0] == x[1])]),
        },
        new()
        {
            Id = "gt", Name = "BIGGER", Par = 27, Inputs = ["A", "B"], InKinds = "cc", Outputs = ["MORE"],
            Description = "MORE is on when A's number is bigger than B's.",
            Tests = Table("cc", x => [B(x[0] > x[1])]),
        },
        new()
        {
            Id = "addsub", Name = "ADD OR SUBTRACT", Par = 79, Inputs = ["SUB", "A", "B"], InKinds = "bcc", Outputs = ["OUT"], OutKinds = "c",
            Description = "OUT is A plus B while SUB is off, and A minus B while it's on, wrapping round in both.",
            Tests = Table("bcc", x => [((On(x[0]) ? x[1] - x[2] : x[1] + x[2]) + 8) % 8]),
        },
        new()
        {
            Id = "add6", Name = "BIG ADDER", Par = 105, Inputs = ["AH", "AL", "BH", "BL"], InKinds = "cccc", Outputs = ["CARRY", "SH", "SL"], OutKinds = "bcc",
            Description = "Two colours make a number from 0 to 63: the high one is worth eight times as much. CARRY SH SL is AH AL plus BH BL.",
            Tests = Table("cccc", x => { int s = x[0] * 8 + x[1] + x[2] * 8 + x[3]; return [B(s >= 64), s / 8 % 8, s % 8]; }),
        },
        new()
        {
            Id = "gray", Name = "GRAY COUNTER", Par = 54, Sequential = true, Inputs = ["CLK", "RESET"], Outputs = ["G1", "G0"],
            Description = "Each time CLK turns on, G1 G0 steps through 00, 01, 11, 10 and round again: only one bit changes at a time." + ResetNote,
            Tests = WithReset(Counting(5, n => [B((n % 4) is 2 or 3), B((n % 4) is 1 or 2)])),
        },
        new()
        {
            Id = "mux8", Name = "EIGHT-WAY SELECTOR", Par = 46, Inputs = ["S", "D0", "D1", "D2", "D3", "D4", "D5", "D6", "D7"], InKinds = "c",
            Outputs = ["OUT"],
            Description = "OUT copies Dn, where n is S's number.",
            Tests = Table("cbbbbbbbb", x => [x[1 + x[0]]]),
        },
        new()
        {
            Id = "count4", Name = "FOUR-BIT COUNTER", Par = 100, Sequential = true, Inputs = ["CLK", "RESET"], Outputs = ["Q3", "Q2", "Q1", "Q0"],
            Description = "Q3 Q2 Q1 Q0 counts up by one each time CLK turns on, from 0 to 15 and round again." + ResetNote,
            Tests = WithReset(Counting(17, n => Bits(n % 16, 4))),
        },
        new()
        {
            Id = "acc", Name = "ACCUMULATOR", Par = 101, Sequential = true, Inputs = ["D", "CLK", "RESET"], InKinds = "cbb", Outputs = ["Q"], OutKinds = "c",
            Description = "Each time CLK turns on, D's number is added to Q's, wrapping round past 7. The last machine: an adder and memory together." + ResetNote,
            Tests = WithReset([Row("k0", "k"), Row("b0", "k"), Row("b1", "b"), Row("g0", "b"), Row("g1", "c"), Row("r0", "c"), Row("r1", "w"),
                               Row("b0", "w"), Row("b1", "k"), Row("y0", "k"), Row("y1", "y"), Row("m0", "y"), Row("m1", "c"), Row("w0", "c"),
                               Row("w1", "g"), Row("k0", "g"), Row("k1", "g"), Row("c0", "g"), Row("c1", "m")]),
        },
    ];
}
