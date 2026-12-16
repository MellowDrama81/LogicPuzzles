using System.Text;
using Gate.Sim;

namespace Gate;

/// <summary>
/// Cell-based wiring. The board is a grid of cells; the player places gates (3x3 blocks) on it. Each cell not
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
    public const int Body = 3;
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
    int[] _owner; // gate index occupying a cell, Blocked under a terminal box, or Free

    const int Free = -1, Blocked = -2;
    /// <summary>On an infinite board terminals sit on the grid: their box covers this many cells beside the pin.</summary>
    public const int TermCells = 5;
    /// <summary>An infinite board never grows beyond this many cells on a side.</summary>
    public const int MaxSide = 1000;

    // terminal positions in world coordinates: pin cell column, and one row per terminal
    readonly int _inX, _outX;
    readonly int[] _inRowsW, _outRowsW;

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
        public Node Driver;
        public int DriverCount;
        public bool Short => DriverCount > 1;
    }

    /// <summary>Input pins relative to the gate body's top-left cell: the outside cell and its side facing the pin.</summary>
    static readonly (int DX, int DY, byte Side)[] InPinCells =
    {
        (-1, 0, E), (-1, 2, E),   // A, B on the left
        (0, -1, S), (2, -1, S),   // W, X on top
        (0, 3, N), (2, 3, N),     // Y, Z on the bottom
    };
    static readonly (int DX, int DY, byte Side) OutPinCell = (3, 1, W);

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
    public TileBoard(int cols, int rows, int gap, int inputs, int outputs, int width = 0, int height = 0, bool infinite = false)
    {
        Cols = cols;
        Rows = rows;
        Gap = gap;
        Pitch = Body + gap;
        MarginX = gap;
        MarginY = Math.Max(2, gap);
        Infinite = infinite;
        int w = width > 0 ? Math.Max(width, MinSide) : 2 * MarginX + cols * Pitch - gap;
        int h = height > 0 ? Math.Max(height, MinSide) : 2 * MarginY + rows * Pitch - gap;

        _inX = 0;
        _outX = w - 1;
        _inRowsW = TerminalRows(inputs, h);
        _outRowsW = TerminalRows(outputs, h);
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
        InRows = new int[inputs];
        OutRows = new int[outputs];
        GatePos = new (int X, int Y)[cols * rows];
        Array.Fill(GatePos, Unplaced);
        UpdateTerminalRows();
        RebuildOwners();
    }

    void UpdateTerminalRows()
    {
        for (int i = 0; i < InRows.Length; i++) InRows[i] = _inRowsW[i] - OY;
        for (int o = 0; o < OutRows.Length; o++) OutRows[o] = _outRowsW[o] - OY;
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
            // terminal boxes: TermCells wide, three rows tall, on the far side of each terminal's pin cell
            for (int i = 0; i < InRows.Length; i++) BlockRect(_inX - OX - TermCells, InRows[i] - 1, TermCells, 3);
            for (int o = 0; o < OutRows.Length; o++) BlockRect(_outX - OX + 1, OutRows[o] - 1, TermCells, 3);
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

    void BlockRect(int x0, int y0, int w, int h)
    {
        for (int y = y0; y < y0 + h; y++)
            for (int x = x0; x < x0 + w; x++)
                if (InBounds(x, y)) _owner[Index(x, y)] = Blocked;
    }

    static int[] TerminalRows(int count, int height)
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
            case PinKind.LevelIn: return (_inX - OX, InRows[p.Index], W);
            case PinKind.LevelOut: return (_outX - OX, OutRows[p.Index], E);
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
        for (int i = 0; i < inputs; i++) yield return new PinRef(PinKind.LevelIn, i);
        for (int o = 0; o < outputs; o++) yield return new PinRef(PinKind.LevelOut, o);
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
    /// exactly one driver (gate output or level input) is driven by it. Nets with several drivers are shorts:
    /// their inputs are left undriven. Returns the number of shorted nets.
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
            {
                var n = Net(root);
                n.Driver = Node.Gate(g);
                n.DriverCount++;
            }
        for (int i = 0; i < c.Inputs.Length; i++)
            if (PinNet(new PinRef(PinKind.LevelIn, i)) is { } root)
            {
                var n = Net(root);
                n.Driver = Node.Input(i);
                n.DriverCount++;
            }

        Node DriverFor(PinRef p) =>
            PinNet(p) is { } root && _nets.TryGetValue(root, out var n) && n.DriverCount == 1 ? n.Driver : Node.None;

        for (int g = 0; g < c.Gates.Length; g++)
            for (int p = 0; p < GateCell.PinCount; p++)
                c.Gates[g].Drivers[p] = DriverFor(new PinRef(PinKind.GateIn, g, p));
        for (int o = 0; o < c.OutputDrivers.Length; o++)
            c.OutputDrivers[o] = DriverFor(new PinRef(PinKind.LevelOut, o));

        c.SetActive(Enumerable.Range(0, c.Gates.Length).Where(g => g < GatePos.Length && IsPlaced(g)));
        return _nets.Values.Count(n => n.Short);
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
        foreach (int r in InRows) Add(_inX - OX - termW, r - 1, _inX - OX, r + 1);
        foreach (int r in OutRows) Add(_outX - OX, r - 1, _outX - OX + termW, r + 1);
        foreach (var (gx, gy) in GatePos)
            if (gx >= 0) Add(gx - 1, gy - 1, gx + Body, gy + Body);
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
