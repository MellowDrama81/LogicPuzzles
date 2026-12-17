namespace Gates;

public enum CellKind { Wire, Cross, Gate, In, Out, Clock, Chip }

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
/// A chip covers several hexes, one cell each: Chip is its definition, Index the part (0 is the anchor) and Rot
/// its turn (see <see cref="ChipLayout"/>).
/// </summary>
public sealed record Cell(CellKind Kind, int Rot = 0, int Index = 0, bool Locked = false, int Links = 0, ChipDef? Chip = null)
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
    public int ChipCount => Cells.Values.Count(c => c.Kind == CellKind.Chip && c.Index == 0);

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

    /// <summary>Empties a hex and removes its neighbours' links to it. Removing any part of a chip removes all of it.</summary>
    public void Remove(Hex h)
    {
        if (Get(h) is { Kind: CellKind.Chip } c)
            foreach (var p in ChipHexes(h, c)) RemoveOne(p);
        else RemoveOne(h);
    }

    void RemoveOne(Hex h)
    {
        if (!Cells.Remove(h)) return;
        for (int s = 0; s < 6; s++)
            if (Get(h.Neighbor(s)) is { } n) Cells[h.Neighbor(s)] = n.Link(Hex.Opposite(s), false);
    }

    // ------------------------------------------------------------------ chips

    /// <summary>The anchor (part 0) of the chip that the cell c on hex h is part of.</summary>
    public static Hex ChipAnchor(Hex h, Cell c)
    {
        int back = Hex.Opposite(ChipLayout.Axis(c.Rot));
        for (int j = 0; j < c.Index; j++) h = h.Neighbor(back);
        return h;
    }

    /// <summary>The hexes of the chip that the cell c on hex h is part of (only the parts really there).</summary>
    public List<Hex> ChipHexes(Hex h, Cell c)
    {
        var anchor = ChipAnchor(h, c);
        var list = new List<Hex>();
        if (c.Chip is null) { list.Add(h); return list; }
        for (int j = 0; j < ChipLayout.Parts(c.Chip); j++)
        {
            var p = ChipLayout.Part(anchor, c.Rot, j);
            if (Get(p) is { Kind: CellKind.Chip } q && ReferenceEquals(q.Chip, c.Chip) && q.Index == j && q.Rot == c.Rot) list.Add(p);
        }
        if (!list.Contains(h)) list.Add(h);
        return list;
    }

    /// <summary>Whether a link may be made across side d of hex h: anything but a chip's sides that have no pin.</summary>
    public bool CanLink(Hex h, int side) =>
        Get(h) is not { Kind: CellKind.Chip } c || c.Chip is null || ChipLayout.PinAt(c.Chip, c.Rot, c.Index, side) is not null;

    /// <summary>Whether a chip fits with its anchor on h: every part on the board, on an empty hex or a wire or crossing.</summary>
    public bool CanPlaceChip(Hex anchor, ChipDef def, int rot)
    {
        for (int j = 0; j < ChipLayout.Parts(def); j++)
        {
            var p = ChipLayout.Part(anchor, rot, j);
            if (!InBounds(p)) return false;
            if (Get(p) is { } c && (c.Locked || c.Kind is not (CellKind.Wire or CellKind.Cross))) return false;
        }
        return true;
    }

    /// <summary>
    /// Puts a chip down (check <see cref="CanPlaceChip"/> first). Wires under it keep their links on its pin sides,
    /// like a gate dropped on a wire; their other links are dropped.
    /// </summary>
    public void PlaceChip(Hex anchor, ChipDef def, int rot)
    {
        for (int j = 0; j < ChipLayout.Parts(def); j++)
        {
            var p = ChipLayout.Part(anchor, rot, j);
            int old = Get(p)?.Links ?? 0;
            int keep = 0;
            for (int s = 0; s < 6; s++)
                if (ChipLayout.PinAt(def, rot, j, s) is not null) keep |= 1 << s;
            for (int s = 0; s < 6; s++)
                if ((old >> s & 1) != 0 && (keep >> s & 1) == 0 && Get(p.Neighbor(s)) is { } n)
                    Cells[p.Neighbor(s)] = n.Link(Hex.Opposite(s), false);
            Cells[p] = new Cell(CellKind.Chip, rot, j, Links: old & keep, Chip: def);
        }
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
        public required Dictionary<(Hex, int), int> ChipPinNet; // chip part hex, side of one of its pins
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
                case CellKind.Gate or CellKind.Chip: for (int s = 0; s < 6; s++) pinNode[(h, s)] = uf.Add(); break;
            }
        }

        int NodeAt(Hex h, int side) => Cells[h].Kind switch
        {
            CellKind.Cross => crossNode[(h, side % 3)],
            CellKind.Gate or CellKind.Chip => pinNode[(h, side)],
            _ => cellNode[h],
        };

        foreach (var h in Cells.Keys)
            for (int s = 0; s < 3; s++)          // each pair of neighbours once: sides 0..2 cover all six directions
            {
                var n = h.Neighbor(s);
                if (!Connects(h, s)) continue;
                uf.Union(NodeAt(h, s), NodeAt(n, Hex.Opposite(s)));
            }

        // a chip's insides: a node for each of its nets, its input and output nets joined to the nets on its pins,
        // so it behaves just like the circuit it was made from with its terminals wired to whatever its pins touch
        var chips = new List<(ChipDef Def, int Base)>();
        var chipPins = new List<(Hex, int)>();
        foreach (var (h, c) in Cells.OrderBy(kv => kv.Key.Row).ThenBy(kv => kv.Key.Col))
        {
            if (c.Kind != CellKind.Chip || c.Index != 0 || c.Chip is not { } def) continue;
            int first = -1;
            for (int n = 0; n < def.NetCount; n++) { int id = uf.Add(); if (n == 0) first = id; }
            void Join(int part, int side, int net)
            {
                var ph = ChipLayout.Part(h, c.Rot, part);
                if (Get(ph) is not { Kind: CellKind.Chip } q || !ReferenceEquals(q.Chip, def) || q.Index != part) return;
                chipPins.Add((ph, side));
                if (net >= 0) uf.Union(pinNode[(ph, side)], first + net);
            }
            for (int i = 0; i < def.Inputs.Count; i++) { var (part, side) = ChipLayout.InputPin(def, c.Rot, i); Join(part, side, def.InputNets[i]); }
            for (int o = 0; o < def.Outputs.Count; o++) { var (part, side) = ChipLayout.OutputPin(def, c.Rot, o); Join(part, side, def.OutputNets[o]); }
            chips.Add((def, first));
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
        foreach (var (def, first) in chips)
        {
            foreach (var pins in def.Gates) nl.Gates.Add(pins.Select(n => Net(first + n)).ToArray());
            foreach (var clk in def.Clocks) nl.Clocks.Add((Net(first + clk[0]), clk[1]));
        }
        var chipPinNet = chipPins.ToDictionary(p => p, p => Net(pinNode[p]));
        var cellNet = new Dictionary<Hex, int>();
        var crossNet = new Dictionary<(Hex, int), int>();
        foreach (var (h, c) in Cells)
        {
            if (c.Kind == CellKind.Cross)
                for (int a = 0; a < 3; a++) crossNet[(h, a)] = Net(crossNode[(h, a)]);
            else if (c.Kind is not (CellKind.Gate or CellKind.Chip))
            {
                int net = Net(cellNode[h]);
                cellNet[h] = net;
                if (c.Kind == CellKind.In && c.Index < inputCount) nl.InputNets[c.Index] = net;
                if (c.Kind == CellKind.Out && c.Index < outputCount) nl.OutputNets[c.Index] = net;
                if (c.Kind == CellKind.Clock) nl.Clocks.Add((net, ClockRate.HalfPeriod(c.Index)));
            }
        }
        nl.NetCount = netOf.Count;
        return new Compiled { Netlist = nl, CellNet = cellNet, CrossNet = crossNet, GateIndex = gateIndex, ChipPinNet = chipPinNet };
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
