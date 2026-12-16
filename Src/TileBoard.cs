using System.Text;
using Gate.Sim;

namespace Gate;

/// <summary>
/// Tile-based wiring. The board is a grid of tiles; gates occupy 3x3 blocks laid out in a fixed array with
/// <see cref="Gap"/> free tiles between them. Each free tile stores which of its four sides carry wire.
/// Two neighbouring tiles are connected when both have the side facing the other.
///
/// A tile with all four sides is either a junction (everything connected) or, when <see cref="Cross"/> is set,
/// a crossing where left-right and top-bottom are separate signals.
///
/// <see cref="Compile"/> turns the tiles into nets and writes the result into the circuit's drivers, so the
/// simulator never sees tiles.
/// </summary>
sealed class TileBoard
{
    public const byte N = 1, E = 2, S = 4, W = 8, All = 15;
    public const int Body = 3;

    public readonly int Cols, Rows, Gap, Pitch, MarginX, MarginY, Width, Height;
    public readonly byte[] Mask;
    public readonly bool[] Cross;
    public readonly int[] InRows, OutRows;
    readonly int[] _owner; // gate index occupying a tile, or -1

    // Compile results, indexed by node = tile * 2 + (0 = main / horizontal half of a crossing, 1 = vertical half)
    int[] _root = [];
    readonly Dictionary<int, NetInfo> _nets = new();

    public sealed class NetInfo
    {
        public Node Driver;
        public int DriverCount;
        public bool Short => DriverCount > 1;
    }

    /// <summary>Input pins relative to the gate body's top-left tile: the outside tile and its side facing the pin.</summary>
    static readonly (int DX, int DY, byte Side)[] InPinTiles =
    {
        (-1, 0, E), (-1, 2, E),   // A, B on the left
        (0, -1, S), (2, -1, S),   // W, X on top
        (0, 3, N), (2, 3, N),     // Y, Z on the bottom
    };
    static readonly (int DX, int DY, byte Side) OutPinTile = (3, 1, W);

    public TileBoard(int cols, int rows, int gap, int inputs, int outputs)
    {
        Cols = cols;
        Rows = rows;
        Gap = gap;
        Pitch = Body + gap;
        MarginX = gap;
        MarginY = Math.Max(2, gap);
        Width = 2 * MarginX + cols * Pitch - gap;
        Height = 2 * MarginY + rows * Pitch - gap;
        Mask = new byte[Width * Height];
        Cross = new bool[Width * Height];
        InRows = TerminalRows(inputs, Height);
        OutRows = TerminalRows(outputs, Height);

        _owner = new int[Width * Height];
        Array.Fill(_owner, -1);
        for (int g = 0; g < cols * rows; g++)
        {
            var (bx, by) = BodyOrigin(g);
            for (int y = 0; y < Body; y++)
                for (int x = 0; x < Body; x++)
                    _owner[Index(bx + x, by + y)] = g;
        }
    }

    static int[] TerminalRows(int count, int height)
    {
        int spacing = Math.Clamp(height / Math.Max(count, 1), 2, 4);
        int start = (height - spacing * count) / 2;
        var rows = new int[count];
        for (int i = 0; i < count; i++) rows[i] = Math.Clamp(start + spacing * i + spacing / 2, 0, height - 1);
        return rows;
    }

    public int Index(int x, int y) => y * Width + x;
    public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
    public int GateAt(int x, int y) => InBounds(x, y) ? _owner[Index(x, y)] : -1;
    public bool Paintable(int x, int y) => InBounds(x, y) && _owner[Index(x, y)] < 0;

    public (int X, int Y) BodyOrigin(int g) => (MarginX + g % Cols * Pitch, MarginY + g / Cols * Pitch);

    public static (int DX, int DY) Step(byte side) => side switch
    {
        N => (0, -1),
        E => (1, 0),
        S => (0, 1),
        _ => (-1, 0),
    };

    public static byte Opposite(byte side) => side switch { N => S, S => N, E => W, _ => E };

    public static int BitCount(byte m) => System.Numerics.BitOperations.PopCount(m);

    /// <summary>The tile a pin attaches to, and the side of that tile facing the pin.</summary>
    public (int X, int Y, byte Side) PinTile(PinRef p)
    {
        switch (p.Kind)
        {
            case PinKind.GateIn:
            {
                var (bx, by) = BodyOrigin(p.Index);
                var t = InPinTiles[p.Pin];
                return (bx + t.DX, by + t.DY, t.Side);
            }
            case PinKind.GateOut:
            {
                var (bx, by) = BodyOrigin(p.Index);
                return (bx + OutPinTile.DX, by + OutPinTile.DY, OutPinTile.Side);
            }
            case PinKind.LevelIn: return (0, InRows[p.Index], W);
            case PinKind.LevelOut: return (Width - 1, OutRows[p.Index], E);
            default: return (-1, -1, 0);
        }
    }

    public IEnumerable<PinRef> AllPins(int inputs, int outputs)
    {
        for (int g = 0; g < Cols * Rows; g++)
        {
            for (int p = 0; p < GateCell.PinCount; p++) yield return new PinRef(PinKind.GateIn, g, p);
            yield return new PinRef(PinKind.GateOut, g);
        }
        for (int i = 0; i < inputs; i++) yield return new PinRef(PinKind.LevelIn, i);
        for (int o = 0; o < outputs; o++) yield return new PinRef(PinKind.LevelOut, o);
    }

    /// <summary>True when side <paramref name="side"/> of tile (x,y) faces a pin (gate edge or terminal).</summary>
    public bool FacesPin(int x, int y, byte side, int inputs, int outputs, out PinRef pin)
    {
        foreach (var p in AllPins(inputs, outputs))
        {
            var t = PinTile(p);
            if (t.X == x && t.Y == y && t.Side == side) { pin = p; return true; }
        }
        pin = PinRef.None;
        return false;
    }

    // ------------------------------------------------------------------ editing

    /// <summary>Connects tile (x,y) through <paramref name="side"/> to its neighbour (or to the pin there).</summary>
    public void Link(int x, int y, byte side)
    {
        if (!Paintable(x, y)) return;
        var (dx, dy) = Step(side);
        int nx = x + dx, ny = y + dy;
        if (Paintable(nx, ny))
        {
            Mask[Index(x, y)] |= side;
            Mask[Index(nx, ny)] |= Opposite(side);
        }
        else
        {
            // only a pin may sit beyond a non-paintable edge
            Mask[Index(x, y)] |= side;
        }
    }

    public void Unlink(int x, int y, byte side)
    {
        if (!InBounds(x, y)) return;
        int i = Index(x, y);
        Mask[i] &= (byte)~side;
        if (Mask[i] != All) Cross[i] = false;
        var (dx, dy) = Step(side);
        if (Paintable(x + dx, y + dy))
        {
            int n = Index(x + dx, y + dy);
            Mask[n] &= (byte)~Opposite(side);
            if (Mask[n] != All) Cross[n] = false;
        }
    }

    public void Erase(int x, int y)
    {
        if (!Paintable(x, y)) return;
        foreach (byte side in new[] { N, E, S, W })
            if ((Mask[Index(x, y)] & side) != 0) Unlink(x, y, side);
        Mask[Index(x, y)] = 0;
        Cross[Index(x, y)] = false;
    }

    public void Clear()
    {
        Array.Clear(Mask);
        Array.Clear(Cross);
    }

    // ------------------------------------------------------------------ nets

    int NodeOf(int tile, byte side) => Cross[tile] && (side == N || side == S) ? tile * 2 + 1 : tile * 2;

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
    /// Works out which tiles form one net and writes the wiring into the circuit: every input pin on a net with
    /// exactly one driver (gate output or level input) is driven by it. Nets with several drivers are shorts:
    /// their inputs are left undriven. Returns the number of shorted nets.
    /// </summary>
    public int Compile(Circuit c)
    {
        int tiles = Width * Height;
        if (_root.Length != tiles * 2) _root = new int[tiles * 2];
        for (int i = 0; i < _root.Length; i++) _root[i] = i;
        for (int t = 0; t < tiles; t++)
            if (Mask[t] != All) Cross[t] = false;

        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int t = Index(x, y);
                if (Mask[t] == 0) continue;
                if (x + 1 < Width && (Mask[t] & E) != 0 && (Mask[t + 1] & W) != 0)
                    Union(NodeOf(t, E), NodeOf(t + 1, W));
                if (y + 1 < Height && (Mask[t] & S) != 0 && (Mask[t + Width] & N) != 0)
                    Union(NodeOf(t, S), NodeOf(t + Width, N));
            }

        _nets.Clear();
        NetInfo Net(int root)
        {
            if (!_nets.TryGetValue(root, out var info)) _nets[root] = info = new NetInfo();
            return info;
        }

        // drivers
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

        // sinks
        Node DriverFor(PinRef p) =>
            PinNet(p) is { } root && _nets.TryGetValue(root, out var n) && n.DriverCount == 1 ? n.Driver : Node.None;

        for (int g = 0; g < c.Gates.Length; g++)
            for (int p = 0; p < GateCell.PinCount; p++)
                c.Gates[g].Drivers[p] = DriverFor(new PinRef(PinKind.GateIn, g, p));
        for (int o = 0; o < c.OutputDrivers.Length; o++)
            c.OutputDrivers[o] = DriverFor(new PinRef(PinKind.LevelOut, o));

        return _nets.Values.Count(n => n.Short);
    }

    /// <summary>The net root a pin is attached to, or null if no wire reaches it.</summary>
    public int? PinNet(PinRef p)
    {
        var (x, y, side) = PinTile(p);
        if (!InBounds(x, y)) return null;
        int t = Index(x, y);
        if ((Mask[t] & side) == 0) return null;
        return Find(NodeOf(t, side));
    }

    /// <summary>Net info for one half of a tile (vertical = the N/S half of a crossing).</summary>
    public NetInfo? NetAt(int tile, bool vertical)
    {
        if (_root.Length == 0) return null;
        int node = Cross[tile] && vertical ? tile * 2 + 1 : tile * 2;
        return _nets.TryGetValue(Find(node), out var n) ? n : null;
    }

    // ------------------------------------------------------------------ save format

    /// <summary>One character per tile: hex mask 0-f, or 'x' for a crossing.</summary>
    public string Serialize()
    {
        var sb = new StringBuilder(Mask.Length);
        for (int i = 0; i < Mask.Length; i++)
            sb.Append(Cross[i] && Mask[i] == All ? 'x' : "0123456789abcdef"[Mask[i] & 15]);
        return sb.ToString();
    }

    public bool Load(string? data)
    {
        Clear();
        if (data is null || data.Length != Mask.Length) return false;
        for (int i = 0; i < data.Length; i++)
        {
            char ch = data[i];
            if (ch == 'x') { Mask[i] = All; Cross[i] = true; }
            else Mask[i] = (byte)Convert.ToInt32(ch.ToString(), 16);
            if (_owner[i] >= 0) { Mask[i] = 0; Cross[i] = false; }
        }
        return true;
    }
}
