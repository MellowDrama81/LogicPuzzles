namespace Not;

/// <summary>A box of cells, W wide (X), H tall (Y) and D deep (Z), holding cubes.</summary>
public sealed class Board
{
    public readonly int W, H, D;
    public readonly Dictionary<Int3, Cube> Cubes = new();

    public Board(int w, int h, int d) { W = w; H = h; D = d; }

    public bool InBounds(Int3 p) => p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < W && p.Y < H && p.Z < D;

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
    /// The board as nets. Every connector belongs to a node: a wiring channel is one node for all its faces, a NOT has
    /// separate input and output nodes. Neighbouring cubes join when both have a connector on the faces that touch.
    /// </summary>
    public sealed class Compiled
    {
        public required Netlist Netlist;
        /// <summary>Per cube: the nets of its channels (wiring), [in, out] (NOT) or [node] (source, destination).</summary>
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
                    var chans = c.WorldChannels().ToArray();
                    var ids = new int[chans.Length];
                    for (int k = 0; k < chans.Length; k++)
                    {
                        ids[k] = NewNode();
                        for (int f = 0; f < 6; f++) if ((chans[k] >> f & 1) != 0) faceNode[(p, f)] = ids[k];
                    }
                    nodes[p] = ids;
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
