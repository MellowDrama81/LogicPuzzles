namespace Not;

/// <summary>Cells holding cubes: <see cref="Height"/> floors tall (Y from 0), and endless in length and width.</summary>
public sealed class Board
{
    /// <summary>How many floors there are to build on.</summary>
    public const int Height = 10;

    /// <summary>How far from the origin a cube may go across (X, Z): far beyond any puzzle, near enough to keep numbers sane.</summary>
    public const int Limit = 1000;

    public readonly Dictionary<Int3, Cube> Cubes = new();

    public bool InBounds(Int3 p) => p.Y >= 0 && p.Y < Height && Math.Abs(p.X) <= Limit && Math.Abs(p.Z) <= Limit;

    public Cube? Get(Int3 p) => Cubes.TryGetValue(p, out var c) ? c : null;

    public Dictionary<Int3, Cube> Snapshot() => new(Cubes);

    public void Restore(Dictionary<Int3, Cube> snap)
    {
        Cubes.Clear();
        foreach (var kv in snap) Cubes[kv.Key] = kv.Value;
    }

    public int NotCount => Cubes.Values.Count(c => c.Kind == CubeKind.Not);
    public int PlacedCount => Cubes.Values.Count(c => !c.Locked);

    /// <summary>Whether two neighbouring cells join across the face of <paramref name="p"/> that points at the other.</summary>
    public bool Joins(Int3 p, int face) =>
        Get(p) is { } a && Get(p.Step(face)) is { } b && (a.ConnectorMask >> face & 1) != 0 && (b.ConnectorMask >> Face.Opposite(face) & 1) != 0;

    /// <summary>
    /// Whether a link can run from p out through <paramref name="face"/>: a wire (or an empty cell, which becomes one)
    /// can link any face; any other cube only through a pin on that face.
    /// </summary>
    bool CanLinkFrom(Int3 p, int face) =>
        InBounds(p) && (Get(p) is not { } c || c.Kind == CubeKind.Wire || (c.ConnectorMask >> face & 1) != 0);

    /// <summary>
    /// Links the cell at p to its neighbour through <paramref name="face"/>, making wire cubes in empty cells. A pin
    /// cube (NOT, source, destination) isn't changed: the link only works if it has a pin on the touching face.
    /// Returns false, changing nothing, if the link can't be made.
    /// </summary>
    public bool Link(Int3 p, int face)
    {
        var q = p.Step(face);
        int back = Face.Opposite(face);
        if (!InBounds(p) || !InBounds(q) || !CanLinkFrom(p, face) || !CanLinkFrom(q, back)) return false;
        AddLink(p, face);
        AddLink(q, back);
        return true;
    }

    void AddLink(Int3 p, int face)
    {
        var c = Get(p);
        if (c is null) Cubes[p] = Cube.Wire(1 << face);
        else if (c.Value.Kind == CubeKind.Wire) Cubes[p] = c.Value with { Links = c.Value.Links | 1 << face };
    }

    /// <summary>Cuts the link between p and its neighbour through <paramref name="face"/>, on whichever sides are wires.</summary>
    public void Unlink(Int3 p, int face)
    {
        RemoveLink(p, face);
        RemoveLink(p.Step(face), Face.Opposite(face));
    }

    void RemoveLink(Int3 p, int face)
    {
        if (Get(p) is { Kind: CubeKind.Wire } c) Cubes[p] = c with { Links = c.Links & ~(1 << face) };
    }

    /// <summary>Removes the cube at p. Neighbouring wires drop their links to it, and go if that leaves them none.</summary>
    public void Remove(Int3 p)
    {
        if (!Cubes.Remove(p)) return;
        for (int f = 0; f < 6; f++)
        {
            var q = p.Step(f);
            if (Get(q) is not { Kind: CubeKind.Wire } w || (w.Links >> Face.Opposite(f) & 1) == 0) continue;
            int left = w.Links & ~(1 << Face.Opposite(f));
            if (left == 0) Cubes.Remove(q);
            else Cubes[q] = w with { Links = left };
        }
    }

    /// <summary>Links a wire at p to every neighbouring NOT, source or destination whose pin faces it.</summary>
    public void JoinPins(Int3 p)
    {
        if (Get(p) is not { Kind: CubeKind.Wire } w) return;
        int links = w.Links;
        for (int f = 0; f < 6; f++)
            if (Get(p.Step(f)) is { } n && n.Kind != CubeKind.Wire && (n.ConnectorMask >> Face.Opposite(f) & 1) != 0) links |= 1 << f;
        Cubes[p] = w with { Links = links };
    }

    /// <summary>The faces (up, down) through which p could join the cube beside it: a wire, or a pin facing p.</summary>
    public int VerticalJoins(Int3 p)
    {
        int mask = 0;
        foreach (int f in new[] { Face.PY, Face.NY })
        {
            var q = p.Step(f);
            if (Get(q) is not { } n || (n.ConnectorMask >> Face.Opposite(f) & 1) == 0 && n.Kind != CubeKind.Wire) continue;
            if (CanLinkFrom(p, f) && CanLinkFrom(q, Face.Opposite(f))) mask |= 1 << f;
        }
        return mask;
    }

    /// <summary>Links p to the cubes directly above and below it that it can join (making a wire at p if it's empty).</summary>
    public bool JoinVertical(Int3 p)
    {
        int mask = VerticalJoins(p);
        foreach (int f in new[] { Face.PY, Face.NY }) if ((mask >> f & 1) != 0) Link(p, f);
        return mask != 0;
    }

    /// <summary>Removes wire cubes with no links.</summary>
    public void Prune()
    {
        foreach (var p in Cubes.Where(kv => kv.Value is { Kind: CubeKind.Wire, Links: 0 }).Select(kv => kv.Key).ToList()) Cubes.Remove(p);
    }

    /// <summary>
    /// The board as nets. Every connector belongs to a node: a wiring cube is one node for all its faces, a NOT has
    /// separate input and output nodes. Neighbouring cubes join when both have a connector on the faces that touch.
    /// </summary>
    public sealed class Compiled
    {
        public required Netlist Netlist;
        /// <summary>Per cube: [net] (wiring), [in, out] (NOT) or [node] (source, destination).</summary>
        public required Dictionary<Int3, int[]> Nets;
        /// <summary>Per cube: the index of each NOT in <see cref="Netlist.Nots"/>.</summary>
        public required Dictionary<Int3, int> NotIndex;
    }

    public Compiled Compile(int nIn, int nOut)
    {
        var parent = new List<int>();
        int NewNode() { parent.Add(parent.Count); return parent.Count - 1; }
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }

        var nodes = new Dictionary<Int3, int[]>();
        var faceNode = new Dictionary<(Int3, int), int>();
        foreach (var (p, c) in Cubes)
        {
            switch (c.Kind)
            {
                case CubeKind.Not:
                {
                    int i = NewNode(), o = NewNode();
                    nodes[p] = [i, o];
                    faceNode[(p, c.InFace)] = i;
                    faceNode[(p, c.OutFace)] = o;
                    break;
                }
                case CubeKind.Source:
                    nodes[p] = [NewNode()];
                    faceNode[(p, c.OutFace)] = nodes[p][0];
                    break;
                case CubeKind.Dest:
                    nodes[p] = [NewNode()];
                    faceNode[(p, c.InFace)] = nodes[p][0];
                    break;
                default:
                {
                    int id = NewNode(), mask = c.Links;
                    for (int f = 0; f < 6; f++) if ((mask >> f & 1) != 0) faceNode[(p, f)] = id;
                    nodes[p] = [id];
                    break;
                }
            }
        }

        foreach (var ((p, f), n) in faceNode)
            if ((f & 1) == 0 && faceNode.TryGetValue((p.Step(f), Face.Opposite(f)), out int m))
                parent[Find(n)] = Find(m);

        var netOf = new Dictionary<int, int>();
        int Net(int node)
        {
            int r = Find(node);
            if (!netOf.TryGetValue(r, out int id)) netOf[r] = id = netOf.Count;
            return id;
        }

        var nets = nodes.ToDictionary(kv => kv.Key, kv => kv.Value.Select(Net).ToArray());
        var nl = new Netlist { InputNets = Enumerable.Repeat(-1, nIn).ToArray(), OutputNets = Enumerable.Repeat(-1, nOut).ToArray() };
        var notIndex = new Dictionary<Int3, int>();
        foreach (var (p, c) in Cubes.OrderBy(kv => kv.Key.Y).ThenBy(kv => kv.Key.Z).ThenBy(kv => kv.Key.X))
        {
            var n = nets[p];
            switch (c.Kind)
            {
                case CubeKind.Not:
                    notIndex[p] = nl.Nots.Count;
                    nl.Nots.Add((n[0], n[1]));
                    break;
                case CubeKind.Source when c.Index < nIn:
                    // two sources with one number would be one input; the first one wins, the other drives nothing
                    if (nl.InputNets[c.Index] < 0) nl.InputNets[c.Index] = n[0];
                    break;
                case CubeKind.Dest when c.Index < nOut:
                    if (nl.OutputNets[c.Index] < 0) nl.OutputNets[c.Index] = n[0];
                    break;
            }
        }
        nl.NetCount = netOf.Count;
        return new Compiled { Netlist = nl, Nets = nets, NotIndex = notIndex };
    }
}
