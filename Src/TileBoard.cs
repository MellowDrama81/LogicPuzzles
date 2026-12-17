using System.Text;
using Gate.Sim;

namespace Gate;

/// <summary>
/// Cell-based wiring. The board is a grid of cells; the player places gates (5x5 blocks) on it. Each cell not
/// under a gate is either empty (non-conductive), conductive, or a crossing. A board is either a fixed size or
/// infinite (it grows as the player explores it).
///
/// Conductive cells connect to every conductive edge-neighbour. A crossing carries two separate signals:
/// its left/right neighbours connect to each other, and so do its top/bottom neighbours, but not across.
/// A pin (gate edge or terminal) connects to the cell next to it when that cell is conductive.
///
/// <see cref="Compile"/> turns the cells into nets and writes the result into the circuit's drivers, so the
/// simulator never sees cells.
/// </summary>
sealed class TileBoard
{
    public const byte Empty = 0, Wire = 1, Crossing = 2;
    public const byte N = 1, E = 2, S = 4, W = 8;
    public const int Body = 5;
    static readonly byte[] Sides = { N, E, S, W };

    public readonly int Cols, Rows, Gap, Pitch, MarginX, MarginY;

    /// <summary>
    /// Size of the cell arrays. Cells are addressed by array coordinates (0..Width-1, 0..Height-1); the world
    /// coordinate of array cell (x,y) is (x + OX, y + OY). A finite board never changes size and has OX = OY = 0.
    /// An infinite board grows (see <see cref="EnsureCovers"/>) and shifts its origin when it grows left or up.
    /// </summary>
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int OX { get; private set; }
    public int OY { get; private set; }
    public readonly bool Infinite;
    public byte[] Cell;
    /// <summary>Terminal rows in array coordinates.</summary>
    public int[] InRows, OutRows;
    int[] _owner; // gate index occupying a cell, a terminal's owner code under its box (InOwner/OutOwner), or Free

    const int Free = -1;
    static int InOwner(int i) => -1000 - i;
    static int OutOwner(int o) => -1_000_000 - o;
    static int DispOwner(int d) => -2_000_000 - d;
    static int BlockOwner(int b) => -3_000_000 - b;

    /// <summary>
    /// An 8-segment display (7 segments and a decimal point): a box DispW x DispH cells. Its eight pins are on its
    /// top and bottom edges, two cells apart, so displays can stand side by side to show a number of several
    /// digits. Top, left to right: F A G B (the upper segments); bottom: E D C DP. On a puzzle it is the level's 8
    /// outputs, fixed on the board (see <see cref="DisplayOutputs"/>); in the sandbox the player places displays.
    /// </summary>
    public const int DispW = 9, DispH = 13, DispPins = 8;
    public static readonly string[] SegmentNames = ["A", "B", "C", "D", "E", "F", "G", "DP"];
    /// <summary>Where segment k's pin is: on the top edge or the bottom one, and which of the four pin columns.</summary>
    public static readonly (bool Top, int Col)[] SegmentPin =
        [(true, 1), (true, 3), (false, 2), (false, 1), (false, 0), (true, 0), (true, 2), (false, 3)];
    /// <summary>Segment k's pin cell for a display box whose top-left is (x,y), and the side facing the box.</summary>
    public static (int X, int Y, byte Side) DisplayPinCell(int x, int y, int k)
    {
        var (top, col) = SegmentPin[k];
        return (x + 1 + 2 * col, top ? y - 1 : y + DispH, top ? S : N);
    }
    /// <summary>The level's outputs are one display's segments, at a fixed place on the board (<see cref="PuzzleDisplay"/>).</summary>
    public readonly bool DisplayOutputs;
    /// <summary>A puzzle display's box top-left cell: near the board's right edge, centred vertically.</summary>
    public (int X, int Y) PuzzleDisplay { get; }
    /// <summary>Each placed display's box top-left cell in world coordinates, or null when it isn't on the board.</summary>
    (int X, int Y)?[] _dispPos = [];
    /// <summary>What each display pin reads after <see cref="Compile"/>: [display][segment].</summary>
    public Node[][] DisplayDrivers { get; private set; } = [];
    /// <summary>On an infinite board terminals sit on the grid: their box covers this many cells beside the pin.</summary>
    public const int TermCells = 5;
    /// <summary>An infinite board never grows beyond this many cells on a side.</summary>
    public const int MaxSide = 1000;

    /// <summary>
    /// Each terminal's pin cell in world coordinates, or null when it isn't on the board. On a level with fixed
    /// terminals they sit on the board's left and right edges; with <see cref="FreeTerminals"/> the player places
    /// and moves them, and adds as many as they like.
    /// </summary>
    (int X, int Y)?[] _inPos, _outPos;
    public readonly bool FreeTerminals;
    public int InputSlots => _inPos.Length;
    readonly (int X, int Y)[] _defaultIn, _defaultOut;
    public int OutputSlots => _outPos.Length;

    /// <summary>
    /// Top-left cell of each gate's 3x3 body, or <see cref="Unplaced"/>. The circuit has a fixed number of gate
    /// slots (the level's Cols x Rows); the player places as many of them as they like, wherever they fit.
    /// </summary>
    public (int X, int Y)[] GatePos { get; private set; }
    public static readonly (int X, int Y) Unplaced = (-1, -1);

    // Compile results, indexed by node = cell * 2 + (0 = main / horizontal half of a crossing, 1 = vertical half)
    int[] _root = [];
    readonly Dictionary<int, NetInfo> _nets = new();

    public sealed class NetInfo
    {
        /// <summary>Everything feeding the net: gate outputs and level inputs.</summary>
        public readonly List<Node> Drivers = new();
        /// <summary>What a pin on the net reads: its one driver, or the wired-OR node when there are several.</summary>
        public Node Source;
        public int DriverCount => Drivers.Count;
        public bool IsWiredOr => Drivers.Count > 1;
    }

    /// <summary>Input pins relative to the gate body's top-left cell: the outside cell and its side facing the pin.</summary>
    static readonly (int DX, int DY, byte Side)[] InPinCells =
    {
        (-1, 1, E), (-1, 3, E),   // A, B on the left, one cell in from the corners
        (1, -1, S), (3, -1, S),   // W, X on top
        (1, 5, N), (3, 5, N),     // Y, Z on the bottom
    };
    static readonly (int DX, int DY, byte Side) OutPinCell = (5, 2, W);   // output in the middle of the right side

    /// <summary>Smallest board side: a gate (3 cells) plus a pin cell and a free cell on each side.</summary>
    public const int MinSide = Body + 4;

    /// <summary>
    /// A board for cols x rows gate slots. Its size is <paramref name="width"/> x <paramref name="height"/> cells
    /// when given (&gt; 0), otherwise it is sized to hold the old fixed gate array with <paramref name="gap"/>
    /// free cells between gates.
    /// </summary>
    /// <param name="infinite">
    /// The board starts at the given size (terminals on its left and right edges) and grows in every direction
    /// as needed. Terminals then occupy cells, so wires can run around them.
    /// </param>
    /// <param name="freeTerminals">Terminals start off the board and the player places them (infinite boards only).</param>
    /// <param name="blocks">A puzzle's ROMs and screens, locked where the level puts them.</param>
    public TileBoard(int cols, int rows, int gap, int inputs, int outputs, int width = 0, int height = 0, bool infinite = false,
        bool freeTerminals = false, bool displayOutputs = false, IReadOnlyList<LevelBlock>? blocks = null)
    {
        foreach (var lb in blocks ?? [])
        {
            var mem = new MemBlock(lb.Kind, lb.LogW, lb.LogH);
            if (lb.Kind == BlockKind.Rom) mem.SetRows(lb.Rom);
            _blocks.Add(new BoardBlock { Mem = mem, Pos = (lb.X, lb.Y), Locked = true });
        }
        FreeTerminals = freeTerminals && infinite;
        DisplayOutputs = displayOutputs && outputs == DispPins && !infinite;
        Cols = cols;
        Rows = rows;
        Gap = gap;
        Pitch = Body + gap;
        MarginX = gap;
        MarginY = Math.Max(2, gap);
        Infinite = infinite;
        int w = width > 0 ? Math.Max(width, MinSide) : 2 * MarginX + cols * Pitch - gap;
        int h = height > 0 ? Math.Max(height, MinSide) : 2 * MarginY + rows * Pitch - gap;

        _inPos = new (int X, int Y)?[inputs];
        _outPos = new (int X, int Y)?[outputs];
        var inRows = TerminalRows(inputs, h);
        var outRows = TerminalRows(outputs, h);
        _defaultIn = Enumerable.Range(0, inputs).Select(i => (0, inRows[i])).ToArray();
        _defaultOut = Enumerable.Range(0, outputs).Select(o => (w - 1, outRows[o])).ToArray();
        if (DisplayOutputs)
        {
            // the outputs are the pin cells of a display on the board, two cells in from the right edge
            PuzzleDisplay = (w - 2 - DispW, (h - DispH) / 2);
            _defaultOut = Enumerable.Range(0, outputs).Select(o =>
            {
                var (x, y, _) = DisplayPinCell(PuzzleDisplay.X, PuzzleDisplay.Y, o);
                return (x, y);
            }).ToArray();
        }
        if (!FreeTerminals)
        {
            for (int i = 0; i < inputs; i++) _inPos[i] = _defaultIn[i];
            for (int o = 0; o < outputs; o++) _outPos[o] = _defaultOut[o];
        }
        if (infinite)
        {
            // leave room for the terminal boxes on both sides and a little space above and below
            OX = -(TermCells + 2);
            OY = -2;
            w += 2 * (TermCells + 2);
            h += 4;
        }
        Width = w;
        Height = h;
        Cell = new byte[w * h];
        _owner = new int[w * h];
        InRows = [];
        OutRows = [];
        GatePos = new (int X, int Y)[cols * rows];
        Array.Fill(GatePos, Unplaced);
        UpdateTerminalRows();
        RebuildOwners();
    }

    /// <summary>Terminal rows in array coordinates (-1 for a terminal not on the board).</summary>
    void UpdateTerminalRows()
    {
        InRows = _inPos.Select(p => p is { } q ? q.Y - OY : -1).ToArray();
        OutRows = _outPos.Select(p => p is { } q ? q.Y - OY : -1).ToArray();
    }

    // ------------------------------------------------------------------ terminals

    /// <summary>Adds terminal slots (off the board) until there are at least this many inputs and outputs.</summary>
    public void EnsureTerminalSlots(int inputs, int outputs)
    {
        if (inputs > _inPos.Length) Array.Resize(ref _inPos, inputs);
        if (outputs > _outPos.Length) Array.Resize(ref _outPos, outputs);
        UpdateTerminalRows();
    }

    /// <summary>Puts the level's starting terminals on the board's left and right edges, as on a fixed board.</summary>
    public void PlaceDefaultTerminals()
    {
        for (int i = 0; i < _defaultIn.Length && i < _inPos.Length; i++) _inPos[i] = _defaultIn[i];
        for (int o = 0; o < _defaultOut.Length && o < _outPos.Length; o++) _outPos[o] = _defaultOut[o];
        UpdateTerminalRows();
        RebuildOwners();
    }

    public int PlacedTerminals(bool output) => (output ? _outPos : _inPos).Count(p => p is not null);

    public bool IsTerminalPlaced(bool output, int i)
    {
        var arr = output ? _outPos : _inPos;
        return i < arr.Length && arr[i] is not null;
    }

    /// <summary>First input or output slot not on the board, or -1.</summary>
    public int FreeTerminalSlot(bool output) => Array.FindIndex(output ? _outPos : _inPos, p => p is null);

    /// <summary>
    /// Array cells covered by a terminal box whose pin cell is (px,py): TermCells wide and three rows tall,
    /// to the left of the pin cell for an input and to the right for an output.
    /// </summary>
    public static (int X, int Y, int W, int H) TerminalBox(bool output, int px, int py) =>
        (output ? px + 1 : px - TermCells, py - 1, TermCells, 3);

    /// <summary>
    /// Whether terminal i can have its pin cell at array cell (px,py): its pin cell must be free, and its box must
    /// be on the board, clear of gates, other terminals and every other pin cell. Wires under the box are cleared.
    /// </summary>
    public bool CanPlaceTerminal(bool output, int i, int px, int py, int inputs, int outputs)
    {
        if (!FreeTerminals) return false;
        int self = output ? OutOwner(i) : InOwner(i);
        if (!InBounds(px, py) || (_owner[Index(px, py)] != Free && _owner[Index(px, py)] != self)) return false;

        var pins = new HashSet<int>();
        foreach (var p in AllPins(inputs, outputs))
        {
            if (p.Kind == (output ? PinKind.LevelOut : PinKind.LevelIn) && p.Index == i) continue;
            var (qx, qy, _) = PinCell(p);
            if (InBounds(qx, qy)) pins.Add(Index(qx, qy));
        }
        if (pins.Contains(Index(px, py))) return false;
        var (bx, by, bw, bh) = TerminalBox(output, px, py);
        for (int y = by; y < by + bh; y++)
            for (int x = bx; x < bx + bw; x++)
            {
                if (!InBounds(x, y)) return false;
                int k = Index(x, y);
                if (pins.Contains(k) || (_owner[k] != Free && _owner[k] != self)) return false;
            }
        return true;
    }

    /// <summary>Puts terminal i's pin cell at array cell (px,py), clearing wire cells under its box.</summary>
    public void PlaceTerminal(bool output, int i, int px, int py)
    {
        (output ? _outPos : _inPos)[i] = (px + OX, py + OY);
        UpdateTerminalRows();
        RebuildOwners();
        var (bx, by, bw, bh) = TerminalBox(output, px, py);
        for (int y = by; y < by + bh; y++)
            for (int x = bx; x < bx + bw; x++)
                if (InBounds(x, y)) Cell[Index(x, y)] = Empty;
    }

    public void RemoveTerminal(bool output, int i)
    {
        (output ? _outPos : _inPos)[i] = null;
        UpdateTerminalRows();
        RebuildOwners();
    }

    // ------------------------------------------------------------------ displays (free placement)

    public int DisplaySlots => _dispPos.Length;
    public int PlacedDisplays => _dispPos.Count(p => p is not null);
    public bool IsDisplayPlaced(int d) => d < _dispPos.Length && _dispPos[d] is not null;

    /// <summary>A free display slot, adding one if they are all on the board.</summary>
    public int FreeDisplaySlot()
    {
        int d = Array.FindIndex(_dispPos, p => p is null);
        if (d >= 0) return d;
        Array.Resize(ref _dispPos, _dispPos.Length + 1);
        return _dispPos.Length - 1;
    }

    /// <summary>Display d's box top-left in array coordinates (check <see cref="IsDisplayPlaced"/> first).</summary>
    public (int X, int Y) DisplayOrigin(int d) => (_dispPos[d]!.Value.X - OX, _dispPos[d]!.Value.Y - OY);

    /// <summary>
    /// Whether display d can have its box's top-left at array cell (x,y): the box and its pin cells must be on the
    /// board, the box clear of gates, terminals, other displays and every pin cell, and its pin cells free.
    /// Wires under the box are cleared when it is placed.
    /// </summary>
    public bool CanPlaceDisplay(int d, int x, int y, int inputs, int outputs)
    {
        if (!FreeTerminals) return false;
        int self = DispOwner(d);
        var pins = new HashSet<int>();
        foreach (var p in AllPins(inputs, outputs))
        {
            if (p.Kind == PinKind.DisplayIn && p.Index == d) continue;
            var (qx, qy, _) = PinCell(p);
            if (InBounds(qx, qy)) pins.Add(Index(qx, qy));
        }
        bool Open(int cx, int cy) => InBounds(cx, cy) && !pins.Contains(Index(cx, cy)) &&
                                     (_owner[Index(cx, cy)] == Free || _owner[Index(cx, cy)] == self);
        for (int j = 0; j < DispH; j++)
            for (int i = 0; i < DispW; i++)
                if (!Open(x + i, y + j)) return false;
        for (int k = 0; k < DispPins; k++)
        {
            var (px, py, _) = DisplayPinCell(x, y, k);
            if (!Open(px, py)) return false;
        }
        return true;
    }

    /// <summary>Puts display d's box at array cell (x,y), clearing wire cells under it.</summary>
    public void PlaceDisplay(int d, int x, int y)
    {
        if (d >= _dispPos.Length) Array.Resize(ref _dispPos, d + 1);
        _dispPos[d] = (x + OX, y + OY);
        RebuildOwners();
        for (int j = 0; j < DispH; j++)
            for (int i = 0; i < DispW; i++)
                if (InBounds(x + i, y + j)) Cell[Index(x + i, y + j)] = Empty;
    }

    public void RemoveDisplay(int d)
    {
        if (d < _dispPos.Length) _dispPos[d] = null;
        RebuildOwners();
    }

    /// <summary>Display boxes' top-left cells in world coordinates as [x0, y0, ...], null pairs for displays off the board.</summary>
    public List<int?> SerializeDisplays() =>
        _dispPos.SelectMany(p => p is { } q ? new int?[] { q.X, q.Y } : new int?[] { null, null }).ToList();

    /// <summary>Restores display positions (call after gates and terminals, before cells).</summary>
    public void LoadDisplays(List<int?>? data)
    {
        if (!FreeTerminals) return;
        _dispPos = new (int X, int Y)?[(data?.Count ?? 0) / 2];
        for (int d = 0; d < _dispPos.Length; d++)
            if (data![2 * d] is { } x && data[2 * d + 1] is { } y) _dispPos[d] = (x, y);
        RebuildOwners();
    }

    // ------------------------------------------------------------------ ROMs and screens

    /// <summary>
    /// A ROM or screen slot: its block and its box's top-left world cell (null when not on the board). Locked
    /// blocks belong to a puzzle: they can't be moved, resized, edited or removed.
    /// </summary>
    public sealed class BoardBlock
    {
        public required MemBlock Mem;
        public (int X, int Y)? Pos;
        public bool Locked;
    }

    readonly List<BoardBlock> _blocks = new();
    public int BlockSlots => _blocks.Count;
    public BoardBlock Block(int b) => _blocks[b];
    public bool IsBlockPlaced(int b) => b >= 0 && b < _blocks.Count && _blocks[b].Pos is not null;
    public int PlacedBlocks(BlockKind kind) => _blocks.Count(b => b.Pos is not null && b.Mem.Kind == kind);
    /// <summary>Block b's box top-left in array coordinates (check <see cref="IsBlockPlaced"/> first).</summary>
    public (int X, int Y) BlockOrigin(int b) => (_blocks[b].Pos!.Value.X - OX, _blocks[b].Pos!.Value.Y - OY);

    /// <summary>Cells per bit inside a block's box: one up to 16 bits a side, less beyond, so a box stays at most 18 cells.</summary>
    public static float BlockScale(int logW, int logH) => Math.Min(1f, 16f / (1 << Math.Max(logW, logH)));

    /// <summary>
    /// A block's box in cells: its bit grid with a one-cell border, and room for its pins two cells apart (row
    /// address down the left side, column address along the top, a screen's D and WE along the bottom).
    /// </summary>
    public static (int W, int H) BlockBox(int logW, int logH)
    {
        float s = BlockScale(logW, logH);
        int gw = (int)MathF.Ceiling((1 << logW) * s), gh = (int)MathF.Ceiling((1 << logH) * s);
        return (Math.Max(Math.Max(gw + 2, 2 * logW + 1), 5), Math.Max(Math.Max(gh + 2, 2 * logH + 1), 5));
    }

    /// <summary>
    /// Pin k's cell for a block whose box's top-left is (x,y), and the side facing the box. Pins 0..logH-1 are the
    /// row address (R msb..R0) down the left side, then the column address (C msb..C0) along the top, then a
    /// screen's D and WE along the bottom. k == -1 is a ROM's output Q, in the middle of its right side.
    /// </summary>
    public static (int X, int Y, byte Side) BlockPinCell(int logW, int logH, int x, int y, int k)
    {
        var (bw, bh) = BlockBox(logW, logH);
        if (k < 0) return (x + bw, y + bh / 2, W);
        if (k < logH) return (x - 1, y + 1 + 2 * k, E);
        if (k < logH + logW) return (x + 1 + 2 * (k - logH), y - 1, S);
        return (x + 1 + 2 * (k - logH - logW), y + bh, N);
    }

    static IEnumerable<(int X, int Y)> BlockPinCells(MemBlock m, int x, int y)
    {
        for (int k = m.IsRom ? -1 : 0; k < m.PinCount; k++)
        {
            var (px, py, _) = BlockPinCell(m.LogW, m.LogH, x, y, k);
            yield return (px, py);
        }
    }

    /// <summary>
    /// Whether a block of this kind and size can have its box's top-left at array cell (x,y): the box and its pin
    /// cells must be on the board, the box clear of gates, terminals, displays, other blocks and every pin cell,
    /// and its pin cells free. self is the block being moved or resized (-1 for a new one). Wires under the box
    /// are cleared when it is placed.
    /// </summary>
    public bool CanPlaceBlock(int self, BlockKind kind, int logW, int logH, int x, int y, int inputs, int outputs)
    {
        if (self >= 0 && _blocks[self].Locked) return false;
        int me = self >= 0 ? BlockOwner(self) : int.MinValue;
        var pins = new HashSet<int>();
        foreach (var p in AllPins(inputs, outputs))
        {
            if (p.Kind is PinKind.BlockIn or PinKind.BlockOut && p.Index == self) continue;
            var (qx, qy, _) = PinCell(p);
            if (InBounds(qx, qy)) pins.Add(Index(qx, qy));
        }
        bool Open(int cx, int cy) => InBounds(cx, cy) && !pins.Contains(Index(cx, cy)) &&
                                     (_owner[Index(cx, cy)] == Free || _owner[Index(cx, cy)] == me);
        var (bw, bh) = BlockBox(logW, logH);
        for (int j = 0; j < bh; j++)
            for (int i = 0; i < bw; i++)
                if (!Open(x + i, y + j)) return false;
        foreach (var (px, py) in BlockPinCells(new MemBlock(kind, logW, logH), x, y))
            if (!Open(px, py)) return false;
        return true;
    }

    /// <summary>Adds a block slot (off the board), reusing a free one. Returns its index.</summary>
    public int AddBlock(MemBlock mem)
    {
        int b = _blocks.FindIndex(s => s.Pos is null && !s.Locked);
        if (b >= 0) { _blocks[b].Mem = mem; return b; }
        _blocks.Add(new BoardBlock { Mem = mem });
        return _blocks.Count - 1;
    }

    /// <summary>Puts block b's box at array cell (x,y), clearing wire cells under it.</summary>
    public void PlaceBlock(int b, int x, int y)
    {
        _blocks[b].Pos = (x + OX, y + OY);
        RebuildOwners();
        var (bw, bh) = BlockBox(_blocks[b].Mem.LogW, _blocks[b].Mem.LogH);
        for (int j = 0; j < bh; j++)
            for (int i = 0; i < bw; i++)
                if (InBounds(x + i, y + j)) Cell[Index(x + i, y + j)] = Empty;
    }

    public void RemoveBlock(int b)
    {
        if (_blocks[b].Locked) return;
        _blocks[b].Pos = null;
        RebuildOwners();
    }

    /// <summary>
    /// Gives block b a new size, keeping its top-left cell and the bits that still fit. Returns false (and changes
    /// nothing) if it is locked or the new box or pins don't fit.
    /// </summary>
    public bool ResizeBlock(int b, int logW, int logH, int inputs, int outputs)
    {
        var s = _blocks[b];
        if (s.Locked || s.Pos is null || logW < 0 || logH < 0 || logW > MemBlock.MaxLog || logH > MemBlock.MaxLog) return false;
        var (x, y) = BlockOrigin(b);
        if (!CanPlaceBlock(b, s.Mem.Kind, logW, logH, x, y, inputs, outputs)) return false;
        s.Mem = s.Mem.Resized(logW, logH);
        PlaceBlock(b, x, y);
        return true;
    }

    /// <summary>The player's blocks on the board (not a puzzle's locked ones), for saving.</summary>
    public List<BlockDto>? SerializeBlocks()
    {
        var list = _blocks.Where(s => s.Pos is not null && !s.Locked).Select(s => new BlockDto
        {
            Kind = s.Mem.IsRom ? "rom" : "screen",
            W = s.Mem.W, H = s.Mem.H,
            X = s.Pos!.Value.X, Y = s.Pos!.Value.Y,
            Bits = s.Mem.IsRom ? s.Mem.Rows().ToList() : null,   // a screen's pixels are simulation state
        }).ToList();
        return list.Count == 0 ? null : list;
    }

    /// <summary>Replaces the player's blocks with saved ones (a puzzle's locked blocks stay). Call before cells.</summary>
    public void LoadBlocks(List<BlockDto>? data)
    {
        _blocks.RemoveAll(s => !s.Locked);
        foreach (var d in data ?? [])
        {
            if (d.W <= 0 || d.H <= 0 || (d.W & (d.W - 1)) != 0 || (d.H & (d.H - 1)) != 0) continue;
            var mem = new MemBlock(d.Kind == "rom" ? BlockKind.Rom : BlockKind.Screen,
                System.Numerics.BitOperations.Log2((uint)d.W), System.Numerics.BitOperations.Log2((uint)d.H));
            if (mem.IsRom) mem.SetRows(d.Bits);
            _blocks.Add(new BoardBlock { Mem = mem, Pos = (d.X, d.Y) });
        }
        RebuildOwners();
    }

    /// <summary>Terminal pin cells in world coordinates as [x0, y0, x1, y1, ...], null pairs for terminals off the board.</summary>
    public List<int?> SerializeTerminals(bool output) =>
        (output ? _outPos : _inPos).SelectMany(p => p is { } q ? new int?[] { q.X, q.Y } : new int?[] { null, null }).ToList();

    /// <summary>Restores free terminal positions (call after gates, before cells).</summary>
    public void LoadTerminals(List<int?>? inputs, List<int?>? outputs)
    {
        if (!FreeTerminals) return;
        void Fill((int X, int Y)?[] arr, List<int?>? data)
        {
            Array.Fill(arr, null);
            if (data is null) return;
            for (int i = 0; i < arr.Length && 2 * i + 1 < data.Count; i++)
                if (data[2 * i] is { } x && data[2 * i + 1] is { } y) arr[i] = (x, y);
        }
        Fill(_inPos, inputs);
        Fill(_outPos, outputs);
        UpdateTerminalRows();
        RebuildOwners();
    }

    /// <summary>
    /// Resizes an infinite board to cover world cells [x0, x0+w) x [y0, y0+h), keeping every cell, gate and
    /// terminal at the same world position. Anything outside the new bounds is dropped.
    /// </summary>
    public void SetBounds(int x0, int y0, int w, int h)
    {
        if (!Infinite || w <= 0 || h <= 0) return;
        if (x0 == OX && y0 == OY && w == Width && h == Height) return;
        var cells = new byte[w * h];
        int dx = OX - x0, dy = OY - y0; // add to an old array coordinate to get the new one
        for (int y = 0; y < Height; y++)
        {
            int ny = y + dy;
            if (ny < 0 || ny >= h) continue;
            for (int x = 0; x < Width; x++)
            {
                int nx = x + dx;
                if (nx >= 0 && nx < w) cells[ny * w + nx] = Cell[y * Width + x];
            }
        }
        for (int g = 0; g < GatePos.Length; g++)
        {
            if (!IsPlaced(g)) continue;
            var (gx, gy) = (GatePos[g].X + dx, GatePos[g].Y + dy);
            GatePos[g] = gx >= 1 && gy >= 1 && gx + Body <= w - 1 && gy + Body <= h - 1 ? (gx, gy) : Unplaced;
        }
        OX = x0;
        OY = y0;
        Width = w;
        Height = h;
        Cell = cells;
        _owner = new int[w * h];
        _root = [];
        UpdateTerminalRows();
        RebuildOwners();
    }

    /// <summary>
    /// Grows an infinite board (never shrinks it) so it covers world cells [x0..x1] x [y0..y1]. Returns true if
    /// it grew: array coordinates then change, so anything holding them must be refreshed.
    /// </summary>
    public bool EnsureCovers(int x0, int y0, int x1, int y1)
    {
        if (!Infinite) return false;
        int nx0 = Math.Min(OX, x0), ny0 = Math.Min(OY, y0);
        int nx1 = Math.Max(OX + Width - 1, x1), ny1 = Math.Max(OY + Height - 1, y1);
        int w = Math.Min(nx1 - nx0 + 1, MaxSide), h = Math.Min(ny1 - ny0 + 1, MaxSide);
        if (w < Width || h < Height) return false; // already at the size limit in that direction
        if (nx0 == OX && ny0 == OY && w == Width && h == Height) return false;
        SetBounds(nx0, ny0, w, h);
        return true;
    }

    void RebuildOwners()
    {
        Array.Fill(_owner, Free);
        if (Infinite)
        {
            // terminal boxes sit on the grid, beside each terminal's pin cell
            for (int i = 0; i < _inPos.Length; i++)
                if (_inPos[i] is { } p) BlockRect(TerminalBox(false, p.X - OX, p.Y - OY), InOwner(i));
            for (int o = 0; o < _outPos.Length; o++)
                if (_outPos[o] is { } p) BlockRect(TerminalBox(true, p.X - OX, p.Y - OY), OutOwner(o));
            for (int d = 0; d < _dispPos.Length; d++)
                if (_dispPos[d] is { } p) BlockRect((p.X - OX, p.Y - OY, DispW, DispH), DispOwner(d));
        }
        if (DisplayOutputs) BlockRect((PuzzleDisplay.X, PuzzleDisplay.Y, DispW, DispH), OutOwner(0));
        for (int b = 0; b < _blocks.Count; b++)
            if (_blocks[b].Pos is { } p)
            {
                var (bw, bh) = BlockBox(_blocks[b].Mem.LogW, _blocks[b].Mem.LogH);
                BlockRect((p.X - OX, p.Y - OY, bw, bh), BlockOwner(b));
            }
        for (int g = 0; g < GatePos.Length; g++)
        {
            if (!IsPlaced(g)) continue;
            var (bx, by) = GatePos[g];
            for (int y = 0; y < Body; y++)
                for (int x = 0; x < Body; x++)
                    _owner[Index(bx + x, by + y)] = g;
        }
    }

    void BlockRect((int X, int Y, int W, int H) r, int owner)
    {
        for (int y = r.Y; y < r.Y + r.H; y++)
            for (int x = r.X; x < r.X + r.W; x++)
                if (InBounds(x, y)) _owner[Index(x, y)] = owner;
    }


    internal static int[] TerminalRows(int count, int height)
    {
        // terminals at least 2 cells apart, so their wires don't touch where they leave the edge
        int spacing = Math.Clamp(height / Math.Max(count, 1), 2, 4);
        int start = (height - spacing * count) / 2;
        var rows = new int[count];
        for (int i = 0; i < count; i++) rows[i] = Math.Clamp(start + spacing * i + spacing / 2, 0, height - 1);
        return rows;
    }

    public int Index(int x, int y) => y * Width + x;
    public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
    public bool Paintable(int x, int y) => InBounds(x, y) && _owner[Index(x, y)] == Free;
    public bool Conductive(int x, int y) => InBounds(x, y) && Cell[Index(x, y)] != Empty;

    public (int X, int Y) BodyOrigin(int g) => GatePos[g];
    public bool IsPlaced(int g) => GatePos[g].X >= 0;
    public int GateCapacity => GatePos.Length;
    public int PlacedCount => GatePos.Count(p => p.X >= 0);

    /// <summary>Adds gate slots (off the board) until there are at least <paramref name="count"/>.</summary>
    public void EnsureGateSlots(int count)
    {
        if (count <= GatePos.Length) return;
        int old = GatePos.Length;
        var pos = GatePos;
        Array.Resize(ref pos, count);
        for (int i = old; i < count; i++) pos[i] = Unplaced;
        GatePos = pos;
    }

    /// <summary>First gate slot that isn't on the board, or -1 when all are placed.</summary>
    public int FreeSlot() => Array.FindIndex(GatePos, p => p.X < 0);

    /// <summary>Where gate g sat in the old fixed array layout (used for older saves and tests).</summary>
    public (int X, int Y) GridOrigin(int g) => (MarginX + g % Cols * Pitch, MarginY + g / Cols * Pitch);

    public void PlaceDefaultGrid()
    {
        for (int g = 0; g < GatePos.Length; g++)
        {
            // a level's own board size may not hold the whole old array: leave off any gate that doesn't fit
            var (x, y) = GridOrigin(g);
            GatePos[g] = x + Body <= Width - 1 && y + Body <= Height - 1 ? (x, y) : Unplaced;
        }
        RebuildOwners();
        for (int i = 0; i < Cell.Length; i++)
            if (_owner[i] != Free) Cell[i] = Empty;
    }

    /// <summary>
    /// Whether gate g can have its body's top-left cell at (x,y): the body and its pin cells must be on the board,
    /// the body may not cover another gate's body or a pin cell of another gate or a terminal, and its own pin
    /// cells must not be inside another gate's body. Wire cells under the body are fine: <see cref="Place"/>
    /// clears them.
    /// </summary>
    public bool CanPlace(int g, int x, int y, int inputs, int outputs)
    {
        if (x < 1 || y < 1 || x + Body > Width - 1 || y + Body > Height - 1) return false;

        var blocked = new HashSet<int>();
        foreach (var p in AllPins(inputs, outputs))
        {
            if (p.Kind is PinKind.GateIn or PinKind.GateOut && p.Index == g) continue;
            var (px, py, _) = PinCell(p);
            if (InBounds(px, py)) blocked.Add(Index(px, py));
        }

        for (int dy = 0; dy < Body; dy++)
            for (int dx = 0; dx < Body; dx++)
            {
                int i = Index(x + dx, y + dy);
                if (blocked.Contains(i) || (_owner[i] != Free && _owner[i] != g)) return false;
            }
        foreach (var (dx, dy, _) in InPinCells.Append(OutPinCell))
        {
            int owner = _owner[Index(x + dx, y + dy)];
            if (owner != Free && owner != g) return false;
        }
        return true;
    }

    /// <summary>Puts gate g's body at (x,y), clearing any wire cells it lands on.</summary>
    public void Place(int g, int x, int y)
    {
        GatePos[g] = (x, y);
        RebuildOwners();
        for (int dy = 0; dy < Body; dy++)
            for (int dx = 0; dx < Body; dx++)
                Cell[Index(x + dx, y + dy)] = Empty;
    }

    // ------------------------------------------------------------------ copy, paste and blueprints

    static char CellChar(byte c) => c == Crossing ? 'x' : c == Wire ? '1' : '0';
    static byte CharCell(char ch) => ch == 'x' ? Crossing : ch == '1' ? Wire : Empty;

    bool BodyInside(int g, int x0, int y0, int x1, int y1)
    {
        var (bx, by) = GatePos[g];
        return IsPlaced(g) && bx >= x0 && by >= y0 && bx + Body - 1 <= x1 && by + Body - 1 <= y1;
    }

    /// <summary>
    /// Copies the cells in [x0..x1] x [y0..y1] and the gates whose bodies lie wholly inside, trimmed to what is
    /// there. Returns null when there's nothing to copy.
    /// </summary>
    public Blueprint? Capture(Circuit c, int x0, int y0, int x1, int y1)
    {
        x0 = Math.Max(x0, 0); y0 = Math.Max(y0, 0);
        x1 = Math.Min(x1, Width - 1); y1 = Math.Min(y1, Height - 1);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        void Grow(int ax, int ay, int bx, int by)
        {
            minX = Math.Min(minX, ax); minY = Math.Min(minY, ay);
            maxX = Math.Max(maxX, bx); maxY = Math.Max(maxY, by);
        }
        var gates = new List<int>();
        for (int g = 0; g < GatePos.Length; g++)
            if (BodyInside(g, x0, y0, x1, y1))
            {
                gates.Add(g);
                Grow(GatePos[g].X, GatePos[g].Y, GatePos[g].X + Body - 1, GatePos[g].Y + Body - 1);
            }
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if (Paintable(x, y) && Conductive(x, y)) Grow(x, y, x, y);
        if (minX > maxX) return null;

        var bp = new Blueprint { W = maxX - minX + 1, H = maxY - minY + 1 };
        var sb = new System.Text.StringBuilder(bp.W * bp.H);
        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
                sb.Append(Paintable(x, y) ? CellChar(Cell[Index(x, y)]) : '0');
        bp.Cells = sb.ToString();
        foreach (int g in gates)
        {
            int mask = 0;
            for (int p = 0; p < GateCell.PinCount; p++)
                if (c.Gates[g].Fixed[p]) mask |= 1 << p;
            bp.Gates.AddRange([GatePos[g].X - minX, GatePos[g].Y - minY, mask]);
        }
        return bp;
    }

    /// <summary>Clears the cells in [x0..x1] x [y0..y1] and removes the gates wholly inside. Returns the removed gates.</summary>
    public List<int> DeleteRegion(int x0, int y0, int x1, int y1)
    {
        var removed = new List<int>();
        for (int g = 0; g < GatePos.Length; g++)
            if (BodyInside(g, x0, y0, x1, y1)) { GatePos[g] = Unplaced; removed.Add(g); }
        RebuildOwners();
        for (int y = Math.Max(y0, 0); y <= Math.Min(y1, Height - 1); y++)
            for (int x = Math.Max(x0, 0); x <= Math.Min(x1, Width - 1); x++)
                if (Paintable(x, y)) Cell[Index(x, y)] = Empty;
        return removed;
    }

    public enum PasteFit { Fits, ClearsWires, Blocked }

    /// <summary>
    /// Whether the blueprint can be pasted with its top-left at (x,y): its gates must fit like placed gates (and
    /// not on each other), and its conductive cells must land on free cells. ClearsWires: it fits, but existing
    /// wires are under its gates or touch its cells, so it may connect to them.
    /// </summary>
    public PasteFit CheckPaste(Blueprint bp, int x, int y, int inputs, int outputs)
    {
        if (bp.GateCount > GatePos.Length - PlacedCount) return PasteFit.Blocked;
        bool warn = false;
        var temp = new List<int>();
        try
        {
            for (int k = 0; k < bp.GateCount; k++)
            {
                int g = FreeSlot();
                int gx = x + bp.Gates[3 * k], gy = y + bp.Gates[3 * k + 1];
                if (!CanPlace(g, gx, gy, inputs, outputs)) return PasteFit.Blocked;
                if (WiresUnder(gx, gy) > 0) warn = true;
                GatePos[g] = (gx, gy);      // held while checking the rest, without clearing anything
                temp.Add(g);
                RebuildOwners();
            }
            for (int j = 0; j < bp.H; j++)
                for (int i = 0; i < bp.W; i++)
                {
                    if (bp.Cells[j * bp.W + i] == '0') continue;
                    int cx = x + i, cy = y + j;
                    if (!Paintable(cx, cy)) return PasteFit.Blocked;
                    if (Conductive(cx, cy) || ConductiveNeighbours(cx, cy) != 0) warn = true;
                }
        }
        finally
        {
            foreach (int g in temp) GatePos[g] = Unplaced;
            if (temp.Count > 0) RebuildOwners();
        }
        return warn ? PasteFit.ClearsWires : PasteFit.Fits;
    }

    /// <summary>Pastes the blueprint with its top-left at (x,y) (check with <see cref="CheckPaste"/> first). Returns the new gates.</summary>
    public List<int> Paste(Blueprint bp, Circuit c, int x, int y)
    {
        var placed = new List<int>();
        for (int k = 0; k < bp.GateCount; k++)
        {
            int g = FreeSlot();
            Place(g, x + bp.Gates[3 * k], y + bp.Gates[3 * k + 1]);
            int mask = bp.Gates[3 * k + 2];
            for (int p = 0; p < GateCell.PinCount; p++)
            {
                c.Gates[g].Fixed[p] = (mask & (1 << p)) != 0;
                c.Gates[g].Drivers[p] = Node.None;
            }
            c.Gates[g].Output = false;
            placed.Add(g);
        }
        for (int j = 0; j < bp.H; j++)
            for (int i = 0; i < bp.W; i++)
                if (bp.Cells[j * bp.W + i] != '0' && Paintable(x + i, y + j))
                    Cell[Index(x + i, y + j)] = CharCell(bp.Cells[j * bp.W + i]);
        return placed;
    }

    /// <summary>How many wire cells a gate body at (x,y) would clear.</summary>
    public int WiresUnder(int x, int y)
    {
        int n = 0;
        for (int dy = 0; dy < Body; dy++)
            for (int dx = 0; dx < Body; dx++)
                if (InBounds(x + dx, y + dy) && Cell[Index(x + dx, y + dy)] != Empty) n++;
        return n;
    }

    public void Remove(int g)
    {
        GatePos[g] = Unplaced;
        RebuildOwners();
    }

    public static (int DX, int DY) Step(byte side) => side switch
    {
        N => (0, -1),
        E => (1, 0),
        S => (0, 1),
        _ => (-1, 0),
    };

    public static byte Opposite(byte side) => side switch { N => S, S => N, E => W, _ => E };

    /// <summary>The cell a pin attaches to, and the side of that cell facing the pin.</summary>
    public (int X, int Y, byte Side) PinCell(PinRef p)
    {
        switch (p.Kind)
        {
            case PinKind.GateIn:
            {
                if (!IsPlaced(p.Index)) return (-1, -1, 0);
                var (bx, by) = BodyOrigin(p.Index);
                var t = InPinCells[p.Pin];
                return (bx + t.DX, by + t.DY, t.Side);
            }
            case PinKind.GateOut:
            {
                if (!IsPlaced(p.Index)) return (-1, -1, 0);
                var (bx, by) = BodyOrigin(p.Index);
                return (bx + OutPinCell.DX, by + OutPinCell.DY, OutPinCell.Side);
            }
            case PinKind.LevelIn:
                return p.Index < _inPos.Length && _inPos[p.Index] is { } i ? (i.X - OX, i.Y - OY, W) : (-1, -1, (byte)0);
            case PinKind.LevelOut:
                if (DisplayOutputs) return DisplayPinCell(PuzzleDisplay.X, PuzzleDisplay.Y, p.Index);
                return p.Index < _outPos.Length && _outPos[p.Index] is { } o ? (o.X - OX, o.Y - OY, E) : (-1, -1, (byte)0);
            case PinKind.DisplayIn:
                return p.Index < _dispPos.Length && _dispPos[p.Index] is { } dp ? DisplayPinCell(dp.X - OX, dp.Y - OY, p.Pin) : (-1, -1, (byte)0);
            case PinKind.BlockIn:
            case PinKind.BlockOut:
            {
                if (!IsBlockPlaced(p.Index)) return (-1, -1, 0);
                var m = _blocks[p.Index].Mem;
                var (bx, by) = BlockOrigin(p.Index);
                return BlockPinCell(m.LogW, m.LogH, bx, by, p.Kind == PinKind.BlockOut ? -1 : p.Pin);
            }
            default: return (-1, -1, 0);
        }
    }

    public IEnumerable<PinRef> AllPins(int inputs, int outputs)
    {
        for (int g = 0; g < GatePos.Length; g++)
        {
            if (!IsPlaced(g)) continue;
            for (int p = 0; p < GateCell.PinCount; p++) yield return new PinRef(PinKind.GateIn, g, p);
            yield return new PinRef(PinKind.GateOut, g);
        }
        for (int i = 0; i < inputs; i++)
            if (IsTerminalPlaced(false, i)) yield return new PinRef(PinKind.LevelIn, i);
        for (int o = 0; o < outputs; o++)
            if (IsTerminalPlaced(true, o)) yield return new PinRef(PinKind.LevelOut, o);
        for (int d = 0; d < _dispPos.Length; d++)
            if (_dispPos[d] is not null)
                for (int k = 0; k < DispPins; k++) yield return new PinRef(PinKind.DisplayIn, d, k);
        for (int b = 0; b < _blocks.Count; b++)
        {
            if (_blocks[b].Pos is null) continue;
            var m = _blocks[b].Mem;
            for (int k = 0; k < m.PinCount; k++) yield return new PinRef(PinKind.BlockIn, b, k);
            if (m.IsRom) yield return new PinRef(PinKind.BlockOut, b);
        }
    }

    /// <summary>Sides of cell (x,y) whose neighbour is conductive.</summary>
    public byte ConductiveNeighbours(int x, int y, Func<int, bool>? ignore = null)
    {
        byte m = 0;
        foreach (byte side in Sides)
        {
            var (dx, dy) = Step(side);
            int nx = x + dx, ny = y + dy;
            if (Conductive(nx, ny) && (ignore is null || !ignore(Index(nx, ny)))) m |= side;
        }
        return m;
    }

    // ------------------------------------------------------------------ editing

    public void Set(int x, int y, byte state)
    {
        if (Paintable(x, y)) Cell[Index(x, y)] = state;
    }

    /// <summary>Clears every cell and takes every gate off the board.</summary>
    public void Clear()
    {
        Array.Clear(Cell);
        Array.Fill(GatePos, Unplaced);
        if (FreeTerminals)
        {
            Array.Fill(_inPos, null);
            Array.Fill(_outPos, null);
            _dispPos = [];
            UpdateTerminalRows();
        }
        _blocks.RemoveAll(s => !s.Locked);
        RebuildOwners();
    }

    /// <summary>Gate positions as [x0, y0, x1, y1, ...], -1 for gates not on the board.</summary>
    public List<int> SerializeGates() => GatePos.SelectMany(p => new[] { p.X, p.Y }).ToList();

    /// <summary>Restores gate positions (call before loading cells); entries that don't fit stay off the board.</summary>
    public void LoadGates(List<int>? data, int inputs, int outputs)
    {
        Array.Fill(GatePos, Unplaced);
        Array.Clear(Cell);
        RebuildOwners();
        if (data is null) return;
        for (int g = 0; g < GatePos.Length && 2 * g + 1 < data.Count; g++)
        {
            int x = data[2 * g], y = data[2 * g + 1];
            if (x >= 0 && CanPlace(g, x, y, inputs, outputs)) Place(g, x, y);
        }
    }

    // ------------------------------------------------------------------ nets

    int NodeOf(int cell, byte side) => Cell[cell] == Crossing && (side == N || side == S) ? cell * 2 + 1 : cell * 2;

    int Find(int a)
    {
        while (_root[a] != a) a = _root[a] = _root[_root[a]];
        return a;
    }

    void Union(int a, int b)
    {
        a = Find(a);
        b = Find(b);
        if (a != b) _root[a] = b;
    }

    /// <summary>
    /// Works out which cells form one net and writes the wiring into the circuit: every input pin on a net with
    /// a driver (gate output or level input) reads it. A net with several drivers is a wired-OR: its pins read the
    /// OR of all of them. Returns the number of wired-OR nets.
    /// </summary>
    public int Compile(Circuit c)
    {
        int cells = Width * Height;
        if (_root.Length != cells * 2) _root = new int[cells * 2];
        for (int i = 0; i < _root.Length; i++) _root[i] = i;

        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int t = Index(x, y);
                if (Cell[t] == Empty) continue;
                if (x + 1 < Width && Cell[t + 1] != Empty) Union(NodeOf(t, E), NodeOf(t + 1, W));
                if (y + 1 < Height && Cell[t + Width] != Empty) Union(NodeOf(t, S), NodeOf(t + Width, N));
            }

        _nets.Clear();
        NetInfo Net(int root)
        {
            if (!_nets.TryGetValue(root, out var info)) _nets[root] = info = new NetInfo();
            return info;
        }

        for (int g = 0; g < c.Gates.Length; g++)
            if (PinNet(new PinRef(PinKind.GateOut, g)) is { } root)
                Net(root).Drivers.Add(Node.Gate(g));
        for (int i = 0; i < c.Inputs.Length; i++)
            if (PinNet(new PinRef(PinKind.LevelIn, i)) is { } root)
                Net(root).Drivers.Add(Node.Input(i));
        // the circuit simulates the placed blocks; a ROM's output is Node.Rom(its index among them)
        var placed = Enumerable.Range(0, _blocks.Count).Where(IsBlockPlaced).ToArray();
        c.SetBlocks(placed.Select(b => _blocks[b].Mem));
        for (int k = 0; k < placed.Length; k++)
            if (_blocks[placed[k]].Mem.IsRom && PinNet(new PinRef(PinKind.BlockOut, placed[k])) is { } root)
                Net(root).Drivers.Add(Node.Rom(k));

        var orNets = new List<Node[]>();
        foreach (var n in _nets.Values)
        {
            if (n.Drivers.Count == 1) n.Source = n.Drivers[0];
            else if (n.Drivers.Count > 1)
            {
                n.Source = Node.Or(orNets.Count);
                orNets.Add(n.Drivers.ToArray());
            }
        }
        c.SetOrNets(orNets);

        Node DriverFor(PinRef p) =>
            PinNet(p) is { } root && _nets.TryGetValue(root, out var n) ? n.Source : Node.None;

        for (int g = 0; g < c.Gates.Length; g++)
            for (int p = 0; p < GateCell.PinCount; p++)
                c.Gates[g].Drivers[p] = DriverFor(new PinRef(PinKind.GateIn, g, p));
        for (int o = 0; o < c.OutputDrivers.Length; o++)
            c.OutputDrivers[o] = DriverFor(new PinRef(PinKind.LevelOut, o));
        foreach (int b in placed)
        {
            var m = _blocks[b].Mem;
            for (int k = 0; k < m.PinCount; k++) m.Drivers[k] = DriverFor(new PinRef(PinKind.BlockIn, b, k));
        }
        DisplayDrivers = Enumerable.Range(0, _dispPos.Length)
            .Select(d => Enumerable.Range(0, DispPins).Select(k => DriverFor(new PinRef(PinKind.DisplayIn, d, k))).ToArray()).ToArray();

        c.SetActive(Enumerable.Range(0, c.Gates.Length).Where(g => g < GatePos.Length && IsPlaced(g)));
        return orNets.Count;
    }

    /// <summary>The net root a pin is attached to, or null if the cell next to it isn't conductive.</summary>
    public int? PinNet(PinRef p)
    {
        var (x, y, side) = PinCell(p);
        if (!Conductive(x, y) || _root.Length == 0) return null;
        return Find(NodeOf(Index(x, y), side));
    }

    /// <summary>Net info for a cell (vertical = the top/bottom half of a crossing).</summary>
    public NetInfo? NetAt(int cell, bool vertical)
    {
        if (_root.Length == 0 || Cell[cell] == Empty) return null;
        int node = Cell[cell] == Crossing && vertical ? cell * 2 + 1 : cell * 2;
        return _nets.TryGetValue(Find(node), out var n) ? n : null;
    }

    // ------------------------------------------------------------------ save format

    /// <summary>
    /// The smallest world rectangle holding everything on the board: terminals with their boxes, gates with their
    /// pin cells, and every non-empty cell, plus a one-cell margin. Saving just this keeps an infinite board's
    /// save small however far the player has panned.
    /// </summary>
    public (int X, int Y, int W, int H) ContentBounds()
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        void Add(int ax0, int ay0, int ax1, int ay1) // array coordinates, inclusive
        {
            x0 = Math.Min(x0, ax0); y0 = Math.Min(y0, ay0);
            x1 = Math.Max(x1, ax1); y1 = Math.Max(y1, ay1);
        }

        int termW = Infinite ? TermCells : 0;
        foreach (var p in _inPos)
            if (p is { } q) Add(q.X - OX - termW, q.Y - OY - 1, q.X - OX, q.Y - OY + 1);
        foreach (var p in _outPos)
            if (p is { } q) Add(q.X - OX, q.Y - OY - 1, q.X - OX + termW, q.Y - OY + 1);
        foreach (var (gx, gy) in GatePos)
            if (gx >= 0) Add(gx - 1, gy - 1, gx + Body, gy + Body);
        foreach (var p in _dispPos)
            if (p is { } q) Add(q.X - OX, q.Y - OY - 1, q.X - OX + DispW - 1, q.Y - OY + DispH);
        foreach (var blk in _blocks)
            if (blk.Pos is { } q)
            {
                var (bw, bh) = BlockBox(blk.Mem.LogW, blk.Mem.LogH);
                Add(q.X - OX - 1, q.Y - OY - 1, q.X - OX + bw, q.Y - OY + bh);
            }
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (Cell[y * Width + x] != Empty) Add(x, y, x, y);

        if (x0 == int.MaxValue) return (OX, OY, Width, Height);
        x0 = Math.Max(0, x0 - 1); y0 = Math.Max(0, y0 - 1);
        x1 = Math.Min(Width - 1, x1 + 1); y1 = Math.Min(Height - 1, y1 + 1);
        return (x0 + OX, y0 + OY, x1 - x0 + 1, y1 - y0 + 1);
    }

    /// <summary>Cells of the world rectangle (x0,y0,w,h), in the format of <see cref="Serialize"/>.</summary>
    public string SerializeRegion(int x0, int y0, int w, int h)
    {
        var sb = new StringBuilder(w * h);
        for (int y = y0 - OY; y < y0 - OY + h; y++)
            for (int x = x0 - OX; x < x0 - OX + w; x++)
                sb.Append(!InBounds(x, y) ? '0' : Cell[Index(x, y)] switch { Wire => '1', Crossing => 'x', _ => '0' });
        return sb.ToString();
    }

    /// <summary>Gate positions relative to a region whose top-left world cell is (x0,y0), as in <see cref="SerializeGates"/>.</summary>
    public List<int> SerializeGatesRegion(int x0, int y0) =>
        GatePos.SelectMany(p => p.X < 0 ? new[] { -1, -1 } : new[] { p.X + OX - x0, p.Y + OY - y0 }).ToList();

    /// <summary>One character per cell: '0' empty, '1' conductive, 'x' crossing.</summary>
    public string Serialize()
    {
        var sb = new StringBuilder(Cell.Length);
        foreach (byte c in Cell) sb.Append(c switch { Wire => '1', Crossing => 'x', _ => '0' });
        return sb.ToString();
    }

    /// <summary>Loads cell states (gates must already be placed: cells under gate bodies stay empty).</summary>
    public bool Load(string? data)
    {
        Array.Clear(Cell);
        if (data is null || data.Length != Cell.Length) return false;
        for (int i = 0; i < data.Length; i++)
        {
            if (_owner[i] != Free) continue;
            Cell[i] = data[i] switch { 'x' => Crossing, '0' => Empty, _ => Wire };
        }
        return true;
    }
}
