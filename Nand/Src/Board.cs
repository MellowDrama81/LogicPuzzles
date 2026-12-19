namespace Nand;

/// <summary>
/// What can sit on a hex. A hex with no cell is bare board, which conducts nothing. <see cref="Paint"/> is a
/// conductive hex: it joins every conductive thing it touches.
/// </summary>
public enum CellKind { Paint, Bridge, Gate, In, Out, Clock, Chip }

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
/// What sits on one hex. A gate's Rot turns it clockwise in 60° steps. A bridge takes two hexes, its two ends:
/// Index 0 and 1, with Rot the side of end 0 that faces the hex between them (see <see cref="BridgeLayout"/>).
/// A chip covers several hexes, one cell each: Chip is its definition, Index the part (0 is the anchor) and Rot
/// its turn (see <see cref="ChipLayout"/>).
/// </summary>
public sealed record Cell(CellKind Kind, int Rot = 0, int Index = 0, bool Locked = false, ChipDef? Chip = null);

/// <summary>
/// The gate: a NAND. Its output is off only when both inputs are on. Its three pins sit on every other side, so
/// a side with no pin lies between each two of them. Unrotated, A is on the N side, B on the SW side and the
/// output Q on the SE side.
/// </summary>
public static class GatePins
{
    public const int A = 0, B = 1, Out = 2;
    static readonly int[] BaseSide = [4, 2, 0];
    public static readonly string[] Labels = ["A", "B", "Q"];
    public static readonly string[] LongNames = ["input A", "input B", "output (off only when A and B are both on)"];

    public static int Side(int pin, int rot) => (BaseSide[pin] + rot) % 6;

    /// <summary>The pin on a side, or -1 for a side with no pin.</summary>
    public static int PinOnSide(int side, int rot)
    {
        for (int p = 0; p < 3; p++) if (Side(p, rot) == side) return p;
        return -1;
    }

    public static bool Nand(bool a, bool b) => !(a && b);
}

/// <summary>
/// A bridge carries a signal over one hex. Its two ends sit on either side of that hex, in a straight line, and
/// each touches the board only on its outer side, the one facing away from the hex it spans. So whatever runs
/// through the middle hex stays apart from the signal on the bridge. End 0's side Rot faces the middle hex.
/// </summary>
public static class BridgeLayout
{
    public static Hex Middle(Hex end, int index, int rot) => end.Neighbor(index == 0 ? rot : Hex.Opposite(rot));

    public static Hex End(Hex middle, int index, int rot) => middle.Neighbor(index == 0 ? Hex.Opposite(rot) : rot);

    /// <summary>The one side of an end that conducts: away from the middle.</summary>
    public static int ContactSide(int index, int rot) => index == 0 ? Hex.Opposite(rot) : rot;
}

/// <summary>
/// The circuit board: a set of hexes, each bare or holding paint, a bridge end, a gate, a chip part or a terminal.
/// Two neighbours connect when both conduct on the side between them: paint and terminals conduct on every side,
/// a gate only on its pin sides, a chip only on its pin sides, and a bridge end only on its outer side.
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

    /// <summary>Whether a cell conducts across one of its sides.</summary>
    public static bool Conducts(Cell c, int side) => c.Kind switch
    {
        CellKind.Gate => GatePins.PinOnSide(side, c.Rot) >= 0,
        CellKind.Bridge => side == BridgeLayout.ContactSide(c.Index, c.Rot),
        CellKind.Chip => c.Chip is not null && ChipLayout.PinAt(c.Chip, c.Rot, c.Index, side) is not null,
        _ => true,
    };

    /// <summary>Whether the cell on hex h connects across side d: it and its neighbour both conduct there.</summary>
    public bool Connects(Hex h, int side) =>
        Get(h) is { } c && Conducts(c, side) && Get(h.Neighbor(side)) is { } n && Conducts(n, Hex.Opposite(side));

    /// <summary>Empties a hex. Removing either end of a bridge, or any part of a chip, removes all of it.</summary>
    public void Remove(Hex h)
    {
        switch (Get(h))
        {
            case { Kind: CellKind.Chip } c:
                foreach (var p in ChipHexes(h, c)) Cells.Remove(p);
                break;
            case { Kind: CellKind.Bridge } c:
                foreach (var p in BridgeHexes(h, c)) Cells.Remove(p);
                break;
            default:
                Cells.Remove(h);
                break;
        }
    }

    // ------------------------------------------------------------------ bridges

    /// <summary>The hexes of the bridge that the cell c on hex h is an end of (only the ends really there).</summary>
    public List<Hex> BridgeHexes(Hex h, Cell c)
    {
        var list = new List<Hex> { h };
        var mid = BridgeLayout.Middle(h, c.Index, c.Rot);
        var other = BridgeLayout.End(mid, 1 - c.Index, c.Rot);
        if (Get(other) is { Kind: CellKind.Bridge } o && o.Index == 1 - c.Index && o.Rot == c.Rot) list.Add(other);
        return list;
    }

    /// <summary>Whether a bridge fits over the hex mid: both ends on the board, on bare hexes or paint.</summary>
    public bool CanPlaceBridge(Hex mid, int rot)
    {
        for (int i = 0; i < 2; i++)
        {
            var e = BridgeLayout.End(mid, i, rot);
            if (!InBounds(e)) return false;
            if (Get(e) is { } c && (c.Locked || c.Kind != CellKind.Paint)) return false;
        }
        return true;
    }

    /// <summary>Puts a bridge over the hex mid (check <see cref="CanPlaceBridge"/> first). Paint under its ends goes.</summary>
    public void PlaceBridge(Hex mid, int rot)
    {
        for (int i = 0; i < 2; i++) Cells[BridgeLayout.End(mid, i, rot)] = new Cell(CellKind.Bridge, rot, i);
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

    /// <summary>Whether a chip fits with its anchor on h: every part on the board, on a bare hex or paint.</summary>
    public bool CanPlaceChip(Hex anchor, ChipDef def, int rot)
    {
        for (int j = 0; j < ChipLayout.Parts(def); j++)
        {
            var p = ChipLayout.Part(anchor, rot, j);
            if (!InBounds(p)) return false;
            if (Get(p) is { } c && (c.Locked || c.Kind != CellKind.Paint)) return false;
        }
        return true;
    }

    /// <summary>Puts a chip down (check <see cref="CanPlaceChip"/> first). Paint under it goes.</summary>
    public void PlaceChip(Hex anchor, ChipDef def, int rot)
    {
        for (int j = 0; j < ChipLayout.Parts(def); j++)
            Cells[ChipLayout.Part(anchor, rot, j)] = new Cell(CellKind.Chip, rot, j, Chip: def);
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
        public required Dictionary<Hex, int> CellNet;          // paint, terminal and bridge-end hexes
        public required Dictionary<Hex, int> GateIndex;        // gate hex -> gate number in the netlist
        public required Dictionary<(Hex, int), int> PinNet;    // gate or chip hex, side of one of its pins
    }

    /// <summary>Turns the cells into a netlist. Inputs and outputs are numbered by their cells' Index.</summary>
    public Compiled Compile(int inputCount, int outputCount)
    {
        var uf = new UnionFind();
        var cellNode = new Dictionary<Hex, int>();
        var pinNode = new Dictionary<(Hex, int), int>();      // gate or chip hex, side

        foreach (var (h, c) in Cells)
        {
            switch (c.Kind)
            {
                case CellKind.Gate or CellKind.Chip:
                    for (int s = 0; s < 6; s++) if (Conducts(c, s)) pinNode[(h, s)] = uf.Add();
                    break;
                default: cellNode[h] = uf.Add(); break;
            }
        }
        // a bridge's two ends are one conductor
        foreach (var (h, c) in Cells)
            if (c is { Kind: CellKind.Bridge, Index: 0 })
                foreach (var e in BridgeHexes(h, c)) uf.Union(cellNode[h], cellNode[e]);

        int NodeAt(Hex h, int side) => Cells[h].Kind is CellKind.Gate or CellKind.Chip ? pinNode[(h, side)] : cellNode[h];

        foreach (var h in Cells.Keys)
            for (int s = 0; s < 3; s++)          // each pair of neighbours once: sides 0..2 cover all six directions
                if (Connects(h, s)) uf.Union(NodeAt(h, s), NodeAt(h.Neighbor(s), Hex.Opposite(s)));

        // a chip's insides: a node for each of its nets, its input and output nets joined to the nets on its pins,
        // so it behaves just like the circuit it was made from with its terminals wired to whatever its pins touch
        var chips = new List<(ChipDef Def, int Base)>();
        foreach (var (h, c) in Cells.OrderBy(kv => kv.Key.Row).ThenBy(kv => kv.Key.Col))
        {
            if (c.Kind != CellKind.Chip || c.Index != 0 || c.Chip is not { } def) continue;
            int first = -1;
            for (int n = 0; n < def.NetCount; n++) { int id = uf.Add(); if (n == 0) first = id; }
            void Join(int part, int side, int net)
            {
                var ph = ChipLayout.Part(h, c.Rot, part);
                if (Get(ph) is not { Kind: CellKind.Chip } q || !ReferenceEquals(q.Chip, def) || q.Index != part) return;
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
            var pins = new int[3];
            for (int p = 0; p < 3; p++) pins[p] = Net(pinNode[(h, GatePins.Side(p, c.Rot))]);
            gateIndex[h] = nl.Gates.Count;
            nl.Gates.Add(pins);
        }
        foreach (var (def, first) in chips)
        {
            foreach (var pins in def.Gates) nl.Gates.Add(pins.Select(n => Net(first + n)).ToArray());
            foreach (var clk in def.Clocks) nl.Clocks.Add((Net(first + clk[0]), clk[1]));
        }
        var pinNet = pinNode.ToDictionary(kv => kv.Key, kv => Net(kv.Value));
        var cellNet = new Dictionary<Hex, int>();
        foreach (var (h, c) in Cells)
        {
            if (c.Kind is CellKind.Gate or CellKind.Chip) continue;
            int net = Net(cellNode[h]);
            cellNet[h] = net;
            if (c.Kind == CellKind.In && c.Index < inputCount) nl.InputNets[c.Index] = net;
            if (c.Kind == CellKind.Out && c.Index < outputCount) nl.OutputNets[c.Index] = net;
            if (c.Kind == CellKind.Clock) nl.Clocks.Add((net, ClockRate.HalfPeriod(c.Index)));
        }
        nl.NetCount = netOf.Count;
        return new Compiled { Netlist = nl, CellNet = cellNet, GateIndex = gateIndex, PinNet = pinNet };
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
