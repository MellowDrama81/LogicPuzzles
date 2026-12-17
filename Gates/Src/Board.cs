namespace Gates;

public enum CellKind { Wire, Cross, Gate, In, Out, Clock }

/// <summary>
/// A clock cell drives its net on and off by itself. Its Index picks the rate: it stays off, then on, for
/// <see cref="HalfPeriod"/> steps each, counting steps from the last reset.
/// </summary>
public static class ClockRate
{
    public const int Count = 7, Default = 4;
    public static int HalfPeriod(int index) => 1 << Math.Clamp(index, 0, Count - 1);
    public static int Period(int index) => 2 * HalfPeriod(index);
}

/// <summary>
/// What sits on one hex. Empty hexes have no cell. Links has bit d set when the cell is linked across side d;
/// two neighbouring cells connect only when both have the link between them (painting a wire sets both).
/// </summary>
public sealed record Cell(CellKind Kind, int Rot = 0, int Index = 0, bool Locked = false, int Links = 0)
{
    public bool Linked(int side) => (Links >> side & 1) != 0;
    public Cell Link(int side, bool on) => this with { Links = on ? Links | 1 << side : Links & ~(1 << side) };
}

/// <summary>
/// The gate: two inputs (A, B) and four outputs, exactly one of which is on.
/// Pin 0 = A, 1 = B, 2 = not A and not B, 3 = not A and B, 4 = A and not B, 5 = A and B.
/// Unrotated, A is on the NW side, B on the SW side, and the outputs run clockwise N, NE, SE, S.
/// </summary>
public static class GatePins
{
    public const int A = 0, B = 1;
    static readonly int[] BaseSide = [3, 2, 4, 5, 0, 1];
    public static readonly string[] Labels = ["A", "B", "00", "01", "10", "11"];
    public static readonly string[] LongNames = ["input A", "input B", "not A and not B", "not A and B", "A and not B", "A and B"];

    public static int Side(int pin, int rot) => (BaseSide[pin] + rot) % 6;

    public static int PinOnSide(int side, int rot)
    {
        for (int p = 0; p < 6; p++) if (Side(p, rot) == side) return p;
        return -1;
    }

    public static bool IsOutput(int pin) => pin >= 2;

    /// <summary>Which output (0..3) is on for inputs a and b.</summary>
    public static int Selected(bool a, bool b) => (a ? 2 : 0) + (b ? 1 : 0);
}

/// <summary>
/// The circuit board: a set of hexes, each empty or holding a wire, a crossing, a gate or a terminal.
/// Cells connect only through links (see <see cref="Cell"/>), so neighbours that aren't linked stay apart.
/// A wire joins all its links. A crossing passes three separate signals straight through, one per pair of
/// opposite sides. A gate has a pin on each of its six sides; a terminal joins all its links.
/// </summary>
public sealed class Board
{
    public readonly int Width, Height;
    public readonly bool Infinite;
    public readonly Dictionary<Hex, Cell> Cells = new();

    public Board(int width, int height, bool infinite = false)
    {
        Width = width;
        Height = height;
        Infinite = infinite;
    }

    public bool InBounds(Hex h) => Infinite
        ? Math.Abs(h.Col) <= 500 && Math.Abs(h.Row) <= 500
        : h.Col >= 0 && h.Col < Width && h.Row >= 0 && h.Row < Height;

    public Cell? Get(Hex h) => Cells.TryGetValue(h, out var c) ? c : null;

    public IEnumerable<Hex> AllHexes()
    {
        for (int c = 0; c < Width; c++)
            for (int r = 0; r < Height; r++)
                yield return Hex.FromOffset(c, r);
    }

    public int GateCount => Cells.Values.Count(c => c.Kind == CellKind.Gate);

    public Dictionary<Hex, Cell> Snapshot() => new(Cells);

    public void Restore(Dictionary<Hex, Cell> snap)
    {
        Cells.Clear();
        foreach (var kv in snap) Cells[kv.Key] = kv.Value;
    }

    /// <summary>Whether the cell on hex h connects across side d: both it and its neighbour have that link.</summary>
    public bool Connects(Hex h, int side) =>
        Get(h) is { } c && c.Linked(side) && Get(h.Neighbor(side)) is { } n && n.Linked(Hex.Opposite(side));

    /// <summary>Links (or unlinks) two neighbouring cells. Returns false if either hex is empty.</summary>
    public bool SetLink(Hex h, int side, bool on)
    {
        var n = h.Neighbor(side);
        if (Get(h) is not { } c || Get(n) is not { } d) return false;
        Cells[h] = c.Link(side, on);
        Cells[n] = d.Link(Hex.Opposite(side), on);
        return true;
    }

    /// <summary>Empties a hex and removes its neighbours' links to it.</summary>
    public void Remove(Hex h)
    {
        if (!Cells.Remove(h)) return;
        for (int s = 0; s < 6; s++)
            if (Get(h.Neighbor(s)) is { } n) Cells[h.Neighbor(s)] = n.Link(Hex.Opposite(s), false);
    }

    /// <summary>The side of a that faces b, or -1 if they aren't neighbours.</summary>
    public static int SideTo(Hex a, Hex b)
    {
        for (int s = 0; s < 6; s++) if (a.Neighbor(s) == b) return s;
        return -1;
    }

    // ------------------------------------------------------------------ compile

    /// <summary>The net each part of the board belongs to, after <see cref="Compile"/>.</summary>
    public sealed class Compiled
    {
        public required Netlist Netlist;
        public required Dictionary<Hex, int> CellNet;          // wire and terminal hexes
        public required Dictionary<(Hex, int), int> CrossNet;  // crossing hex, axis 0..2
        public required Dictionary<Hex, int> GateIndex;        // gate hex -> gate number in the netlist
    }

    /// <summary>Turns the cells into a netlist. Inputs and outputs are numbered by their cells' Index.</summary>
    public Compiled Compile(int inputCount, int outputCount)
    {
        var uf = new UnionFind();
        var cellNode = new Dictionary<Hex, int>();
        var crossNode = new Dictionary<(Hex, int), int>();
        var pinNode = new Dictionary<(Hex, int), int>();      // gate hex, side

        foreach (var (h, c) in Cells)
        {
            switch (c.Kind)
            {
                case CellKind.Wire or CellKind.In or CellKind.Out or CellKind.Clock: cellNode[h] = uf.Add(); break;
                case CellKind.Cross: for (int a = 0; a < 3; a++) crossNode[(h, a)] = uf.Add(); break;
                case CellKind.Gate: for (int s = 0; s < 6; s++) pinNode[(h, s)] = uf.Add(); break;
            }
        }

        int NodeAt(Hex h, int side) => Cells[h].Kind switch
        {
            CellKind.Cross => crossNode[(h, side % 3)],
            CellKind.Gate => pinNode[(h, side)],
            _ => cellNode[h],
        };

        foreach (var h in Cells.Keys)
            for (int s = 0; s < 3; s++)          // each pair of neighbours once: sides 0..2 cover all six directions
            {
                var n = h.Neighbor(s);
                if (!Connects(h, s)) continue;
                uf.Union(NodeAt(h, s), NodeAt(n, Hex.Opposite(s)));
            }

        var netOf = new Dictionary<int, int>();
        int Net(int node)
        {
            int root = uf.Find(node);
            if (!netOf.TryGetValue(root, out int id)) netOf[root] = id = netOf.Count;
            return id;
        }

        var nl = new Netlist { InputNets = Enumerable.Repeat(-1, inputCount).ToArray(), OutputNets = Enumerable.Repeat(-1, outputCount).ToArray() };
        var gateIndex = new Dictionary<Hex, int>();
        foreach (var (h, c) in Cells.OrderBy(kv => kv.Key.Row).ThenBy(kv => kv.Key.Col))
        {
            if (c.Kind != CellKind.Gate) continue;
            var pins = new int[6];
            for (int p = 0; p < 6; p++) pins[p] = Net(pinNode[(h, GatePins.Side(p, c.Rot))]);
            gateIndex[h] = nl.Gates.Count;
            nl.Gates.Add(pins);
        }
        var cellNet = new Dictionary<Hex, int>();
        var crossNet = new Dictionary<(Hex, int), int>();
        foreach (var (h, c) in Cells)
        {
            if (c.Kind == CellKind.Cross)
                for (int a = 0; a < 3; a++) crossNet[(h, a)] = Net(crossNode[(h, a)]);
            else if (c.Kind != CellKind.Gate)
            {
                int net = Net(cellNode[h]);
                cellNet[h] = net;
                if (c.Kind == CellKind.In && c.Index < inputCount) nl.InputNets[c.Index] = net;
                if (c.Kind == CellKind.Out && c.Index < outputCount) nl.OutputNets[c.Index] = net;
                if (c.Kind == CellKind.Clock) nl.Clocks.Add((net, ClockRate.HalfPeriod(c.Index)));
            }
        }
        nl.NetCount = netOf.Count;
        return new Compiled { Netlist = nl, CellNet = cellNet, CrossNet = crossNet, GateIndex = gateIndex };
    }

    sealed class UnionFind
    {
        readonly List<int> _p = new();
        public int Add() { _p.Add(_p.Count); return _p.Count - 1; }
        public int Find(int x)
        {
            while (_p[x] != x) { _p[x] = _p[_p[x]]; x = _p[x]; }
            return x;
        }
        public void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) _p[a] = b; }
    }
}
