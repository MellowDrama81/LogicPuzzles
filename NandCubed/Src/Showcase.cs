using System.Diagnostics;

namespace NandCubed;

/// <summary>
/// Dev aid (--showcase level savePath [seconds]): lays a level's reference solution out on its board (parts
/// placed, wires drawn, crossings where wires cross) and writes it into the save at savePath, opening on that
/// level. Used to make the screenshots in the README. The layout is checked like a player's: compiled from its
/// cells and run through the level's tests (both power-on orders for memory), so a router mistake can only make it
/// give up, never write a broken board.
/// <para>
/// Parts go on hexes at least two apart, placed by annealing to keep each net short, then each net is routed from
/// every sink back to what's already wired, cheapest path first (Dijkstra), crossing other wires only straight
/// through a crossing. The hex beside each pin is kept for that pin's net. Placement and routing are retried from
/// new random starts until one routes every net and passes, or the time runs out.
/// </para>
/// </summary>
static class Showcase
{
    public static int Run(string? id, string? path, int seconds)
    {
        var level = Levels.All().FirstOrDefault(l => l.Id == id);
        if (level is null || path is null) { Console.WriteLine("usage: --showcase <levelId> <savePath> [seconds]"); return 1; }
        var net = SelfTest.Build(level, SelfTest.SolutionFor(level.Id));
        var sw = Stopwatch.StartNew();
        var rng = new Random(1);
        var hard = new Dictionary<int, int>();   // net -> how often it couldn't be routed: such nets go first
        for (int attempt = 1; sw.Elapsed.TotalSeconds < seconds; attempt++)
        {
            var board = Layout(level, net, rng, hard);
            if (board is null) continue;
            var compiled = board.Compile(level.Inputs.Length, level.Outputs.Length).Netlist;
            Verifier.Run(compiled, level, out int fails);
            int failsRev = 0;
            if (level.Sequential) Verifier.Run(compiled, level, out failsRev, reverse: true);
            if (fails + failsRev > 0 || compiled.Shorts() > 0) { Console.WriteLine($"attempt {attempt}: laid out, but {fails + failsRev} rows fail"); continue; }

            var save = File.Exists(path) ? SaveData.FromJson(File.ReadAllText(path)) : new SaveData();
            var s = save.For(level.Id);
            save.Store(s, board);
            s.Solved = true;
            s.Best = board.GateCount;
            save.Current = level.Id;
            File.WriteAllText(path, save.ToJson());
            Console.WriteLine($"{level.Id}: {board.GateCount} parts on {level.Width}x{level.Height}, {board.Cells.Count(c => c.Value.Kind is CellKind.Wire)} wire cells, " +
                              $"{board.Cells.Count(c => c.Value.Kind is CellKind.Cross)} crossings, attempt {attempt}, {sw.Elapsed.TotalSeconds:F1}s -> {path}");
            return 0;
        }
        Console.WriteLine($"{level.Id}: no layout found in {seconds}s ({string.Join(", ", Why.Select(kv => $"{kv.Key} {kv.Value}"))})");
        return 1;
    }

    /// <summary>Why attempts gave up, counted, for the message when none succeeds.</summary>
    static readonly Dictionary<string, int> Why = new();
    static Board? Fail(string why) { Why[why] = Why.GetValueOrDefault(why) + 1; return null; }

    // ------------------------------------------------------------------ this game's parts

    static int KindOf(int[] gate) => gate[0];
    static int PinCount(int[] gate) => Parts.Pins(gate[0]);
    static bool IsOutput(int[] gate, int pin) => Parts.IsOutput(gate[0], pin);
    static int PinNet(int[] gate, int pin) => gate[1 + pin];
    static int SideOf(int kind, int pin, int rot) => Parts.Side(kind, pin, rot);
    static Cell PartCell(int kind, int rot) => new(CellKind.Gate, rot, kind);

    // ------------------------------------------------------------------ the circuit as pins and nets

    sealed record Pin(int Part, int Index, int Net, bool Output);

    sealed class Circuit
    {
        public required int[] Kinds;                       // per part
        public required List<Pin>[] Pins;                  // per part
        public required Dictionary<int, int> InputOf;      // net -> level input driving it
        public required Dictionary<int, List<int>> OutputsOf;  // net -> level outputs it feeds
        public required List<int> Nets;                    // nets with a driver and at least one sink
    }

    static Circuit Read(Netlist nl, Level level)
    {
        int n = nl.Gates.Count;
        var kinds = new int[n];
        var pins = new List<Pin>[n];
        var drivers = new Dictionary<int, int>();
        var sinks = new Dictionary<int, int>();
        void Count(Dictionary<int, int> d, int net) => d[net] = d.GetValueOrDefault(net) + 1;
        for (int g = 0; g < n; g++)
        {
            var gate = nl.Gates[g];
            kinds[g] = KindOf(gate);
            pins[g] = new();
            for (int p = 0; p < PinCount(gate); p++)
            {
                bool output = IsOutput(gate, p);
                pins[g].Add(new Pin(g, p, PinNet(gate, p), output));
                Count(output ? drivers : sinks, PinNet(gate, p));
            }
        }
        var inputOf = new Dictionary<int, int>();
        for (int i = 0; i < nl.InputNets.Length; i++) { inputOf[nl.InputNets[i]] = i; Count(drivers, nl.InputNets[i]); }
        var outputsOf = new Dictionary<int, List<int>>();
        for (int o = 0; o < nl.OutputNets.Length; o++)
        {
            int net = nl.OutputNets[o];
            if (net < 0) continue;
            if (!outputsOf.TryGetValue(net, out var l)) outputsOf[net] = l = new();
            l.Add(o);
            Count(sinks, net);
        }
        var nets = drivers.Keys.Where(k => sinks.ContainsKey(k)).ToList();
        // a pin on a net with nothing to connect to is left unwired
        foreach (var list in pins) list.RemoveAll(p => !nets.Contains(p.Net));
        return new Circuit { Kinds = kinds, Pins = pins, InputOf = inputOf, OutputsOf = outputsOf, Nets = nets };
    }

    // ------------------------------------------------------------------ placement

    static int Distance(Hex a, Hex b) => (Math.Abs(a.Q - b.Q) + Math.Abs(a.R - b.R) + Math.Abs(a.Q + a.R - b.Q - b.R)) / 2;

    /// <summary>Where each part goes and how it's turned, annealed to keep nets short.</summary>
    static (Hex[] At, int[] Rot)? Place(Level level, Circuit c, Board empty, Random rng)
    {
        int n = c.Kinds.Length;
        var terminals = empty.Cells.Keys.ToList();
        var slots = empty.AllHexes().Where(h =>
            h.Col >= 2 && h.Col <= level.Width - 3 && h.Row >= 1 && h.Row <= level.Height - 2 && terminals.All(t => Distance(t, h) >= 3)).ToList();
        if (slots.Count < n) return null;
        var at = new Hex[n];
        var rot = new int[n];
        var taken = new HashSet<Hex>();
        bool Free(Hex h, int except) => !Enumerable.Range(0, n).Any(g => g != except && taken.Contains(at[g]) && Distance(at[g], h) < 2);
        for (int g = 0; g < n; g++)
        {
            Hex h = default;
            bool ok = false;
            for (int t = 0; t < 200 && !ok; t++) { h = slots[rng.Next(slots.Count)]; ok = Free(h, g); }
            if (!ok) return null;
            at[g] = h;
            rot[g] = rng.Next(6);
            taken.Add(h);
        }

        // where each net's pins are: the hex just outside each part pin, and the terminals
        Hex PinHex(Pin p) => at[p.Part].Neighbor(SideOf(c.Kinds[p.Part], p.Index, rot[p.Part]));
        var netPins = c.Nets.ToDictionary(k => k, _ => new List<Pin>());
        foreach (var list in c.Pins) foreach (var p in list) netPins[p.Net].Add(p);
        double NetCost(int net)
        {
            var pts = netPins[net].Select(PinHex).ToList();
            if (c.InputOf.TryGetValue(net, out int i)) pts.Add(level.InputPos(i));
            if (c.OutputsOf.TryGetValue(net, out var outs)) pts.AddRange(outs.Select(level.OutputPos));
            // a star from the first point (the driver comes first when it's a part, else the input)
            var hub = pts[0];
            return pts.Skip(1).Sum(p => Distance(hub, p));
        }
        // a pin whose outside hex is off the board, on a part, or wanted by another net's pin can't be wired
        double Clashes()
        {
            var want = new Dictionary<Hex, int>();
            var parts = new HashSet<Hex>(at);
            int bad = 0;
            foreach (var list in c.Pins)
                foreach (var pin in list)
                {
                    var h = PinHex(pin);
                    if (!empty.InBounds(h) || parts.Contains(h) || terminals.Contains(h)) bad++;
                    else if (want.TryGetValue(h, out int other)) { if (other != pin.Net) bad++; }
                    else want[h] = pin.Net;
                }
            return bad;
        }
        double Cost() => c.Nets.Sum(NetCost) + 40 * Clashes();

        double cost = Cost(), temp = 6;
        int steps = 4000 + 400 * n;
        for (int s = 0; s < steps; s++, temp *= 0.999)
        {
            int g = rng.Next(n);
            var (oldAt, oldRot) = (at[g], rot[g]);
            int move = rng.Next(3);
            if (move == 0) rot[g] = rng.Next(6);
            else
            {
                var h = move == 1 ? slots[rng.Next(slots.Count)] : at[g].Neighbor(rng.Next(6));
                if (!slots.Contains(h) || !Free(h, g)) continue;
                at[g] = h;
            }
            double next = Cost();
            if (next <= cost || rng.NextDouble() < Math.Exp((cost - next) / Math.Max(temp, 0.01))) cost = next;
            else (at[g], rot[g]) = (oldAt, oldRot);
        }
        return Clashes() > 0 ? null : (at, rot);
    }

    // ------------------------------------------------------------------ routing

    static Board? Layout(Level level, Netlist nl, Random rng, Dictionary<int, int> hard)
    {
        var c = Read(nl, level);
        var board = level.NewBoard();
        var placed = Place(level, c, board, rng);
        if (placed is not { } p) return Fail("no placement");
        var (at, rot) = p;
        for (int g = 0; g < at.Length; g++) board.Cells[at[g]] = PartCell(c.Kinds[g], rot[g]);

        // the hex outside each pin is kept for that pin's net
        var reserved = new Dictionary<Hex, int>();
        foreach (var list in c.Pins)
            foreach (var pin in list)
            {
                var h = at[pin.Part].Neighbor(SideOf(c.Kinds[pin.Part], pin.Index, rot[pin.Part]));
                if (!board.InBounds(h) || board.Cells.ContainsKey(h)) continue;
                if (reserved.TryGetValue(h, out int other) && other != pin.Net) return Fail("pins share a hex");
                reserved[h] = pin.Net;
            }
        // the hexes beside each terminal are kept for its net
        foreach (var (net, i) in c.InputOf) Reserve(level.InputPos(i), net);
        foreach (var (net, outs) in c.OutputsOf) foreach (var o in outs) Reserve(level.OutputPos(o), net);
        void Reserve(Hex t, int net)
        {
            for (int s = 0; s < 6; s++)
            {
                var h = t.Neighbor(s);
                if (board.InBounds(h) && !board.Cells.ContainsKey(h) && !reserved.ContainsKey(h)) reserved[h] = net;
            }
        }

        var wireNet = new Dictionary<Hex, int>();                 // wire hexes and the net on them
        var crossNet = new Dictionary<(Hex, int), int>();         // crossing hex, axis -> net

        // shorter nets first, in a shuffled order among similar ones, but nets that failed before go first
        var order = c.Nets.OrderBy(n => Spread(n) + rng.NextDouble() * 4 - 6 * hard.GetValueOrDefault(n)).ToList();
        int Spread(int net)
        {
            var pts = new List<Hex>();
            foreach (var list in c.Pins) foreach (var pin in list) if (pin.Net == net) pts.Add(at[pin.Part]);
            if (c.InputOf.TryGetValue(net, out int i)) pts.Add(level.InputPos(i));
            if (c.OutputsOf.TryGetValue(net, out var outs)) pts.AddRange(outs.Select(level.OutputPos));
            return pts.Max(a => pts.Max(b => Distance(a, b)));
        }

        foreach (int net in order)
        {
            // the tree starts at the driver: a part's output pin or a level input
            var tree = new HashSet<(Hex H, int Side)>();   // a part pin (hex, side) or a hex already on the net (side -1)
            var driver = c.Pins.SelectMany(l => l).FirstOrDefault(pin => pin.Output && pin.Net == net);
            if (driver is not null) tree.Add((at[driver.Part], SideOf(c.Kinds[driver.Part], driver.Index, rot[driver.Part])));
            else tree.Add((level.InputPos(c.InputOf[net]), -1));

            var sinks = new List<(Hex H, int Side)>();
            foreach (var list in c.Pins) foreach (var pin in list)
                    if (!pin.Output && pin.Net == net) sinks.Add((at[pin.Part], SideOf(c.Kinds[pin.Part], pin.Index, rot[pin.Part])));
            if (c.OutputsOf.TryGetValue(net, out var outs)) foreach (var o in outs) sinks.Add((level.OutputPos(o), -1));

            foreach (var sink in sinks.OrderBy(_ => rng.Next()))
                if (!Route(board, net, sink, tree, reserved, wireNet, crossNet)) { hard[net] = hard.GetValueOrDefault(net) + 1; return Fail("unroutable net"); }
        }
        return board;
    }

    /// <summary>
    /// Wires one sink (a part pin, or a terminal: side -1) to the net's tree, cheapest path first. A step goes into an
    /// empty hex (a new wire), along to a hex already on the net (done), or straight through another net's wire
    /// (which becomes a crossing) or crossing, on an axis that's free.
    /// </summary>
    static bool Route(Board b, int net, (Hex H, int Side) sink, HashSet<(Hex H, int Side)> tree, Dictionary<Hex, int> reserved,
                      Dictionary<Hex, int> wireNet, Dictionary<(Hex, int), int> crossNet)
    {
        // a state is a hex the path has reached and the side it went out of the hex before (the direction it moves in)
        var dist = new Dictionary<(Hex, int), int>();
        var prev = new Dictionary<(Hex, int), (Hex, int)>();
        var queue = new PriorityQueue<(Hex H, int Dir), int>();
        var startDirs = sink.Side >= 0 ? [sink.Side] : Enumerable.Range(0, 6).ToArray();
        foreach (int s in startDirs)
        {
            var n = sink.H.Neighbor(s);
            if (Enter(n, s, out _) is int cost) { dist[(n, s)] = cost; prev[(n, s)] = (sink.H, -1); queue.Enqueue((n, s), cost); }
        }

        // what stepping into h moving in direction d costs, or null if it can't; done = h joins the tree there
        int? Enter(Hex h, int d, out bool done)
        {
            done = false;
            if (!b.InBounds(h)) return null;
            int back = Hex.Opposite(d);
            if (tree.Contains((h, back)) || (wireNet.TryGetValue(h, out int wn) && wn == net) || tree.Contains((h, -1))) { done = true; return 1; }
            if (b.Cells.TryGetValue(h, out var cell))
            {
                if (cell.Kind == CellKind.Wire && wireNet.TryGetValue(h, out int other) && other != net)
                {
                    // another net's wire, straight through on another axis: it becomes a crossing
                    int links = cell.Links;
                    bool straight = Enumerable.Range(0, 3).Any(a => a != d % 3 && links == (1 << a | 1 << (a + 3)));
                    return straight ? 6 : null;
                }
                if (cell.Kind == CellKind.Cross) return crossNet.ContainsKey((h, d % 3)) ? null : 4;
                return null;   // a part or terminal that isn't this net's
            }
            if (reserved.TryGetValue(h, out int r) && r != net) return null;
            // a wire running beside a part looks as if it touched it: go round when it's cheap to
            for (int s = 0; s < 6; s++) if (b.Get(h.Neighbor(s)) is { Kind: CellKind.Gate }) return 3;
            return 1;
        }

        (Hex, int)? found = null;
        while (queue.TryDequeue(out var st, out int d0))
        {
            if (d0 > dist[st]) continue;
            var (h, dir) = st;
            if (Enter(h, dir, out bool done) is null) continue;
            if (done) { found = st; break; }
            bool passing = b.Cells.ContainsKey(h);   // a crossing (or a wire to become one): straight on only
            for (int s = 0; s < 6; s++)
            {
                if (passing ? s != dir : s == Hex.Opposite(dir)) continue;
                var n = h.Neighbor(s);
                if (Enter(n, s, out _) is not int step) continue;
                // a wire can't be crossed right where the path turns, and a new hex beside a crossing's ends is fine
                int nd = d0 + step + (passing || s == dir ? 0 : 2);
                if (dist.TryGetValue((n, s), out int old) && old <= nd) continue;
                dist[(n, s)] = nd;
                prev[(n, s)] = st;
                queue.Enqueue((n, s), nd);
            }
        }
        if (found is not { } end) return false;

        // walk back from where it joined the tree to the sink, laying wire and links
        var path = new List<(Hex H, int Dir)>();
        for (var st = end; st.Item2 >= 0; st = prev[st]) path.Add(st);
        path.Reverse();
        // path[0] is next to the sink; path[^1] is on the tree. Each step moved in direction Dir into H.
        for (int i = 0; i < path.Count; i++)
        {
            var (h, dir) = path[i];
            bool last = i == path.Count - 1;
            if (!b.Cells.TryGetValue(h, out var cell))
            {
                b.Cells[h] = new Cell(CellKind.Wire);
                wireNet[h] = net;
                tree.Add((h, -1));
            }
            else if (cell.Kind == CellKind.Wire && wireNet[h] != net)
            {
                // the other net's wire becomes a crossing: its axis keeps its net, ours goes straight through
                int a = Enumerable.Range(0, 3).First(x => cell.Links == (1 << x | 1 << (x + 3)));
                b.Cells[h] = cell with { Kind = CellKind.Cross };
                crossNet[(h, a)] = wireNet[h];
                wireNet.Remove(h);
            }
            if (b.Cells[h].Kind == CellKind.Cross && !last) crossNet[(h, dir % 3)] = net;
            // link back towards where the step came from
            var from = i == 0 ? sink.H : path[i - 1].H;
            Link(b, from, h, dir);
        }
        return true;
    }

    /// <summary>Sets the link bits on both sides of the step from a into its neighbour in direction d.</summary>
    static void Link(Board b, Hex a, Hex n, int d)
    {
        b.Cells[a] = b.Cells[a].Link(d, true);
        b.Cells[n] = b.Cells[n].Link(Hex.Opposite(d), true);
    }
}
