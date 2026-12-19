using System.Numerics;
using System.Text.Json.Serialization;

namespace NandCubed;

/// <summary>
/// A packaged circuit (sandbox): the netlist of the selection it was made from, with nested chips already
/// flattened into it. Its pins are the IN and OUT terminals that were in the selection, in index order.
/// </summary>
public sealed class ChipDef
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<string> Inputs { get; set; } = new();     // pin names, from the terminals
    public List<string> Outputs { get; set; } = new();
    public int NetCount { get; set; }
    public List<int[]> Gates { get; set; } = new();       // per part: its kind, then the net on each pin (see Netlist)
    public int[] InputNets { get; set; } = [];
    public int[] OutputNets { get; set; } = [];           // -1 for an output nothing reaches
    public List<int[]> Clocks { get; set; } = new();      // [net, half period]

    [JsonIgnore] public int GateCount => Gates.Count;

    public string Describe() => $"{Inputs.Count} in, {Outputs.Count} out, {GateCount} part{(GateCount == 1 ? "" : "s")}" +
                                (Clocks.Count > 0 ? $", {Clocks.Count} clock{(Clocks.Count == 1 ? "" : "s")}" : "");
}

/// <summary>
/// Where a chip's parts and pins go. A chip is a line of hexes, part 0 (the anchor) first, each part on the
/// <see cref="Axis"/> side of the one before (unturned: straight down). Inputs are down its left: on the NW side
/// of each part and then the SW side of the last; outputs likewise down its right, on NE sides and then the last
/// SE. Each pin so faces a hex of its own, and nothing faces two pins. A chip with n parts has room for n + 1
/// inputs and n + 1 outputs. Rot turns the whole chip clockwise in 60° steps.
/// </summary>
public static class ChipLayout
{
    const int Nw = 3, Sw = 2, Ne = 5, Se = 0;

    public static int Parts(ChipDef d) => Math.Max(1, Math.Max(d.Inputs.Count, d.Outputs.Count) - 1);

    public static int Axis(int rot) => (1 + rot) % 6;

    public static Hex Part(Hex anchor, int rot, int j)
    {
        for (int i = 0; i < j; i++) anchor = anchor.Neighbor(Axis(rot));
        return anchor;
    }

    public static (int Part, int Side) InputPin(ChipDef d, int rot, int i)
    {
        int n = Parts(d);
        return i < n ? (i, (Nw + rot) % 6) : (n - 1, (Sw + rot) % 6);
    }

    public static (int Part, int Side) OutputPin(ChipDef d, int rot, int o)
    {
        int n = Parts(d);
        return o < n ? (o, (Ne + rot) % 6) : (n - 1, (Se + rot) % 6);
    }

    /// <summary>The pin on a side of a part, if there is one.</summary>
    public static (bool Output, int Index)? PinAt(ChipDef d, int rot, int part, int side)
    {
        for (int i = 0; i < d.Inputs.Count; i++) if (InputPin(d, rot, i) == (part, side)) return (false, i);
        for (int o = 0; o < d.Outputs.Count; o++) if (OutputPin(d, rot, o) == (part, side)) return (true, o);
        return null;
    }

    /// <summary>The anchor that puts a chip's middle on the hex h.</summary>
    public static Hex CentredAnchor(ChipDef d, int rot, Hex h)
    {
        int back = Hex.Opposite(Axis(rot));
        for (int i = 0; i < (Parts(d) - 1) / 2; i++) h = h.Neighbor(back);
        return h;
    }
}

/// <summary>
/// Part of a circuit, cut out of a board: cells at offsets from (0, 0), with only the links between them.
/// Locked cells (a level's terminals) are left out, and so is any chip not wholly inside.
/// </summary>
public sealed class Blueprint
{
    public string Name = "";
    public Dictionary<Hex, Cell> Cells = new();

    public int GateCount => Cells.Values.Count(c => c.Kind == CellKind.Gate);
    public int ChipCount => Cells.Values.Count(c => c.Kind == CellKind.Chip && c.Index == 0);
    public bool HasTerminals => Cells.Values.Any(c => c.Kind is CellKind.In or CellKind.Out or CellKind.Clock);

    public string Describe()
    {
        int cells = Cells.Count;
        string chips = ChipCount > 0 ? $"{ChipCount} chip{(ChipCount == 1 ? "" : "s")}, " : "";
        return $"{chips}{GateCount} part{(GateCount == 1 ? "" : "s")}, {cells} cell{(cells == 1 ? "" : "s")}";
    }

    /// <summary>Copies the cells on the given hexes. Null if none of them can be copied.</summary>
    public static Blueprint? Capture(Board b, IEnumerable<Hex> hexes)
    {
        var set = hexes.ToHashSet();
        var take = new Dictionary<Hex, Cell>();
        foreach (var h in set)
        {
            if (b.Get(h) is not { Locked: false } c) continue;
            if (c.Kind == CellKind.Chip && !b.ChipHexes(h, c).All(set.Contains)) continue;
            take[h] = c;
        }
        if (take.Count == 0) return null;

        var bp = new Blueprint();
        var mid = take.Keys.Aggregate(Vector2.Zero, (a, h) => a + h.Center) / take.Count;
        var anchor = Hex.FromPoint(mid);
        foreach (var (h, c) in take)
        {
            int links = 0;
            for (int s = 0; s < 6; s++)
                if (take.ContainsKey(h.Neighbor(s)) && b.Connects(h, s)) links |= 1 << s;
            bp.Cells[h - anchor] = c with { Links = links };
        }
        return bp;
    }

    /// <summary>A copy turned clockwise by steps × 60° about its (0, 0).</summary>
    public Blueprint Rotated(int steps)
    {
        var r = new Blueprint { Name = Name };
        foreach (var (h, c) in Cells)
            r.Cells[h.Rotated(steps)] = c with
            {
                Links = Hex.RotateSides(c.Links, steps),
                Rot = c.Kind is CellKind.Gate or CellKind.Chip ? ((c.Rot + steps) % 6 + 6) % 6 : c.Rot,
            };
        return r;
    }

    public enum Fit { Fits, ReplacesWires, Blocked }

    /// <summary>
    /// Whether it can be pasted with its (0, 0) on hex at. Every cell needs an empty hex, or a wire or crossing
    /// that it then replaces. Outside the sandbox, terminals and clocks are left out and chips can't go at all.
    /// </summary>
    public Fit FitAt(Board b, Hex at, bool sandbox)
    {
        var fit = Fit.Fits;
        foreach (var (rel, c) in Cells)
        {
            if (!sandbox && c.Kind is CellKind.In or CellKind.Out or CellKind.Clock) continue;
            if (!sandbox && c.Kind == CellKind.Chip) return Fit.Blocked;
            var h = at + rel;
            if (!b.InBounds(h)) return Fit.Blocked;
            if (b.Get(h) is not { } old) continue;
            if (old.Locked || old.Kind is not (CellKind.Wire or CellKind.Cross)) return Fit.Blocked;
            fit = Fit.ReplacesWires;
        }
        return fit;
    }

    /// <summary>
    /// Pastes it with its (0, 0) on hex at (check <see cref="FitAt"/> first). In the sandbox, inputs and outputs get
    /// numbers of their own, after those already on the board, in the order they had.
    /// </summary>
    public void PasteInto(Board b, Hex at, bool sandbox)
    {
        var cells = Cells.Where(kv => sandbox || kv.Value.Kind is not (CellKind.In or CellKind.Out or CellKind.Clock))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var rel in cells.Keys) b.Remove(at + rel);

        foreach (var kind in new[] { CellKind.In, CellKind.Out })
        {
            var used = b.Cells.Values.Where(c => c.Kind == kind).Select(c => c.Index).ToHashSet();
            int next = 0;
            foreach (var rel in cells.Where(kv => kv.Value.Kind == kind).OrderBy(kv => kv.Value.Index).ThenBy(kv => kv.Key.Q).ThenBy(kv => kv.Key.R).Select(kv => kv.Key).ToList())
            {
                while (used.Contains(next)) next++;
                cells[rel] = cells[rel] with { Index = next++ };
            }
        }

        foreach (var (rel, c) in cells)
        {
            int links = c.Links;
            for (int s = 0; s < 6; s++)
                if (!cells.ContainsKey(rel.Neighbor(s))) links &= ~(1 << s);   // its neighbour was left out
            b.Cells[at + rel] = c with { Links = links };
        }
    }

    /// <summary>
    /// Packages the cells on the given hexes as a chip: the IN terminals among them become its inputs and the OUT
    /// terminals its outputs, both in index order. Returns an error message instead if that can't be done.
    /// </summary>
    public static (ChipDef? Def, string? Error) Package(Board b, IEnumerable<Hex> hexes, Func<Cell, string> terminalName)
    {
        if (Capture(b, hexes) is not { } bp) return (null, "The selection is empty");
        List<KeyValuePair<Hex, Cell>> Terminals(CellKind k) =>
            bp.Cells.Where(kv => kv.Value.Kind == k).OrderBy(kv => kv.Value.Index).ThenBy(kv => kv.Key.Q).ThenBy(kv => kv.Key.R).ToList();
        var ins = Terminals(CellKind.In);
        var outs = Terminals(CellKind.Out);
        if (outs.Count == 0)
            return (null, "Select OUT terminals too: they become the chip's outputs (and IN terminals its inputs)");

        // a board of just the selection, its terminals numbered 0, 1, 2 ... in order
        var tmp = new Board(0, 0, infinite: true);
        foreach (var (h, c) in bp.Cells) tmp.Cells[h] = c;
        for (int i = 0; i < ins.Count; i++) tmp.Cells[ins[i].Key] = ins[i].Value with { Index = i };
        for (int o = 0; o < outs.Count; o++) tmp.Cells[outs[o].Key] = outs[o].Value with { Index = o };
        var nl = tmp.Compile(ins.Count, outs.Count).Netlist;
        if (nl.Gates.Count == 0) return (null, "The selection has no parts or chips in it");

        var def = new ChipDef
        {
            Inputs = ins.Select(kv => terminalName(kv.Value)).ToList(),
            Outputs = outs.Select(kv => terminalName(kv.Value)).ToList(),
            NetCount = nl.NetCount,
            Gates = nl.Gates.Select(g => (int[])g.Clone()).ToList(),
            InputNets = (int[])nl.InputNets.Clone(),
            OutputNets = (int[])nl.OutputNets.Clone(),
            Clocks = nl.Clocks.Select(c => new[] { c.Net, c.HalfPeriod }).ToList(),
        };
        return (def, null);
    }
}
