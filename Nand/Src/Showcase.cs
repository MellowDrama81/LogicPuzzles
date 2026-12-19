using System.Diagnostics;

namespace Nand;

/// <summary>
/// Dev aid (--showcase level savePath [seconds]): lays a level's reference solution out on its board (gates
/// placed, paths painted, bridges where paths cross) and writes it into the save at savePath, opening on that
/// level. Used to make the screenshots in the README. The layout is checked like a player's: compiled from its
/// cells and run through the level's tests in both power-on orders, so a router mistake can only make it give up,
/// never write a broken board.
/// <para>
/// Paint joins whatever it touches, so a path may only touch its own net: paint, pins, terminals and bridge ends
/// that are on it. Gates go on hexes placed by annealing to keep nets short, with each pin's outside hex kept for
/// its net and apart from other nets' pin hexes. Then each net is painted from every sink back to what's already
/// on the net, cheapest path first (Dijkstra), jumping another path with a bridge where it must. Placement and
/// painting are retried from new random starts until one paints every net and passes, or the time runs out.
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
        var hard = new Dictionary<int, int>();   // net -> how often it couldn't be painted: such nets go first
        for (int attempt = 1; sw.Elapsed.TotalSeconds < seconds; attempt++)
        {
            var board = Layout(level, net, rng, hard);
            if (board is null) continue;
            var compiled = board.Compile(level.Inputs.Length, level.Outputs.Length).Netlist;
            Verifier.Run(compiled, level, out int fails);
            int failsRev = 0;
            if (level.Sequential) Verifier.Run(compiled, level, out failsRev, reverse: true);
            if (fails + failsRev > 0 || compiled.Shorts() > 0) { Fail("laid out, but tests fail"); continue; }

            var save = File.Exists(path) ? SaveData.FromJson(File.ReadAllText(path)) : new SaveData();
            var s = save.For(level.Id);
            save.Store(s, board);
            s.Solved = true;
            s.Best = board.GateCount;
            save.Current = level.Id;
            File.WriteAllText(path, save.ToJson());
            Console.WriteLine($"{level.Id}: {board.GateCount} gates on {level.Width}x{level.Height}, {board.Cells.Count(c => c.Value.Kind is CellKind.Paint)} painted hexes, " +
                              $"{board.Cells.Count(c => c.Value.Kind is CellKind.Bridge) / 2} bridges, attempt {attempt}, {sw.Elapsed.TotalSeconds:F1}s -> {path}");
            return 0;
        }
        Console.WriteLine($"{level.Id}: no layout found in {seconds}s ({string.Join(", ", Why.Select(kv => $"{kv.Key} {kv.Value}"))})");
        return 1;
    }

    /// <summary>Why attempts gave up, counted, for the message when none succeeds.</summary>
    static readonly Dictionary<string, int> Why = new();
    static Board? Fail(string why) { Why[why] = Why.GetValueOrDefault(why) + 1; return null; }

    static int Distance(Hex a, Hex b) => (Math.Abs(a.Q - b.Q) + Math.Abs(a.R - b.R) + Math.Abs(a.Q + a.R - b.Q - b.R)) / 2;

    // ------------------------------------------------------------------ the circuit as pins and nets

    sealed record Pin(int Gate, int Index, int Net, bool Output);

    sealed class Circuit
    {
        public required List<Pin>[] Pins;                  // per gate
        public required Dictionary<int, int> InputOf;      // net -> level input driving it
        public required Dictionary<int, List<int>> OutputsOf;  // net -> level outputs it feeds
        public required List<int> Nets;                    // nets with a driver and at least one sink
    }

    static Circuit Read(Netlist nl)
    {
        int n = nl.Gates.Count;
        var pins = new List<Pin>[n];
        var drivers = new HashSet<int>();
        var sinks = new HashSet<int>();
        for (int g = 0; g < n; g++)
        {
            pins[g] = new();
            for (int p = 0; p < 3; p++)
            {
                int net = nl.Gates[g][p];
                pins[g].Add(new Pin(g, p, net, p == GatePins.Out));
                (p == GatePins.Out ? drivers : sinks).Add(net);
            }
        }
        var inputOf = new Dictionary<int, int>();
        for (int i = 0; i < nl.InputNets.Length; i++) { inputOf[nl.InputNets[i]] = i; drivers.Add(nl.InputNets[i]); }
        var outputsOf = new Dictionary<int, List<int>>();
        for (int o = 0; o < nl.OutputNets.Length; o++)
        {
            int net = nl.OutputNets[o];
            if (net < 0) continue;
            if (!outputsOf.TryGetValue(net, out var l)) outputsOf[net] = l = new();
            l.Add(o);
            sinks.Add(net);
        }
        var nets = drivers.Where(sinks.Contains).ToList();
        foreach (var list in pins) list.RemoveAll(p => !nets.Contains(p.Net));
        return new Circuit { Pins = pins, InputOf = inputOf, OutputsOf = outputsOf, Nets = nets };
    }

    // ------------------------------------------------------------------ placement

    /// <summary>Where each gate goes and how it's turned, annealed to keep nets short and pins apart.</summary>
    static (Hex[] At, int[] Rot)? Place(Level level, Circuit c, Board empty, Random rng)
    {
        int n = c.Pins.Length;
        var terminals = empty.Cells.Keys.ToList();
        var slots = empty.AllHexes().Where(h =>
            h.Col >= 2 && h.Col <= level.Width - 3 && h.Row >= 1 && h.Row <= level.Height - 2 && terminals.All(t => Distance(t, h) >= 3)).ToList();
        if (slots.Count < n) return null;
        var at = new Hex[n];
        var rot = new int[n];
        var placed = new HashSet<int>();
        bool Free(Hex h, int except) => !placed.Any(g => g != except && Distance(at[g], h) < 2);
        for (int g = 0; g < n; g++)
        {
            Hex h = default;
            bool ok = false;
            for (int t = 0; t < 200 && !ok; t++) { h = slots[rng.Next(slots.Count)]; ok = Free(h, g); }
            if (!ok) return null;
            at[g] = h;
            rot[g] = rng.Next(6);
            placed.Add(g);
        }

        Hex PinHex(Pin p) => at[p.Gate].Neighbor(GatePins.Side(p.Index, rot[p.Gate]));
        var netPins = c.Nets.ToDictionary(k => k, _ => new List<Pin>());
        foreach (var list in c.Pins) foreach (var p in list) netPins[p.Net].Add(p);
        double NetCost(int net)
        {
            var pts = netPins[net].Select(PinHex).ToList();
            if (c.InputOf.TryGetValue(net, out int i)) pts.Add(level.InputPos(i));
            if (c.OutputsOf.TryGetValue(net, out var outs)) pts.AddRange(outs.Select(level.OutputPos));
            var hub = pts[0];
            return pts.Skip(1).Sum(p => Distance(hub, p));
        }
        // a pin hex off the board or on a gate, or touching another net's pin hex, terminal or pin, can't be painted
        double Clashes()
        {
            var want = new Dictionary<Hex, int>();
            var gates = new Dictionary<Hex, int>();
            for (int g = 0; g < n; g++) gates[at[g]] = g;
            int bad = 0;
            foreach (var list in c.Pins)
                foreach (var pin in list)
                {
                    var h = PinHex(pin);
                    if (!empty.InBounds(h) || gates.ContainsKey(h) || terminals.Contains(h)) { bad++; continue; }
                    if (want.TryGetValue(h, out int other)) { if (other != pin.Net) bad++; continue; }
                    want[h] = pin.Net;
                }
            foreach (var (h, net) in want)
                for (int s = 0; s < 6; s++)
                {
                    var m = h.Neighbor(s);
                    if (want.TryGetValue(m, out int other) && other != net) bad++;
                    // a gate beside the pin hex touches it on the pin side facing it, if there is one
                    if (gates.TryGetValue(m, out int g) && GatePins.PinOnSide(Hex.Opposite(s), rot[g]) is int p and >= 0 &&
                        c.Pins[g].FirstOrDefault(q => q.Index == p) is { } q && q.Net != net) bad++;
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

    // ------------------------------------------------------------------ painting

    /// <summary>The board being painted, and the net on everything that conducts.</summary>
    sealed class Work
    {
        public required Board B;
        public readonly Dictionary<Hex, int> PaintNet = new();
        public readonly Dictionary<(Hex, int), int> PinNet = new();       // gate hex, side -> net on that pin
        public readonly Dictionary<Hex, int> TermNet = new();
        public readonly Dictionary<Hex, int> BridgeNet = new();           // bridge end -> net it carries
        public readonly Dictionary<Hex, int> PinHexNet = new();           // hexes kept for a pin's paint
        public readonly HashSet<(Hex, int)> Joined = new();               // conductors on the net being painted, by hex and the side they face

        /// <summary>The net a conductor on hex m shows across its side facing back (side d from the hex beside it), or -1 if none.</summary>
        public int NetFacing(Hex m, int d)
        {
            if (B.Get(m) is not { } cell) return -1;
            int back = Hex.Opposite(d);
            return cell.Kind switch
            {
                CellKind.Paint => PaintNet[m],
                CellKind.Gate => PinNet.TryGetValue((m, back), out int pn) ? pn : (GatePins.PinOnSide(back, cell.Rot) >= 0 ? -2 : -1),
                CellKind.In or CellKind.Out or CellKind.Clock => TermNet.GetValueOrDefault(m, -2),
                CellKind.Bridge => BridgeLayout.ContactSide(cell.Index, cell.Rot) == back ? BridgeNet[m] : -1,
                _ => -2,
            };
        }

        /// <summary>Whether hex h could be painted for net: empty, and touching nothing of another net (-2: something unwired).</summary>
        public bool CanPaint(Hex h, int net)
        {
            if (!B.InBounds(h) || B.Cells.ContainsKey(h)) return false;
            if (PinHexNet.TryGetValue(h, out int kept) && kept != net) return false;
            for (int s = 0; s < 6; s++)
            {
                var m = h.Neighbor(s);
                int other = NetFacing(m, s);
                if (other != -1 && other != net) return false;
                // a pin hex of another net will be painted later, and would touch this
                if (!B.Cells.ContainsKey(m) && PinHexNet.TryGetValue(m, out int k) && k != net) return false;
            }
            return true;
        }

        /// <summary>Whether paint on h would join the net's painted part (something already joined touches it).</summary>
        public bool Joins(Hex h)
        {
            for (int s = 0; s < 6; s++)
                if (Joined.Contains((h.Neighbor(s), Hex.Opposite(s)))) return true;
            return false;
        }

        public void JoinCell(Hex h)
        {
            for (int s = 0; s < 6; s++) Joined.Add((h, s));
        }
    }

    static Board? Layout(Level level, Netlist nl, Random rng, Dictionary<int, int> hard)
    {
        var c = Read(nl);
        var board = level.NewBoard();
        if (Place(level, c, board, rng) is not { } placed) return Fail("no placement");
        var (at, rot) = placed;
        var w = new Work { B = board };
        for (int g = 0; g < at.Length; g++)
        {
            board.Cells[at[g]] = new Cell(CellKind.Gate, rot[g]);
            foreach (var pin in c.Pins[g])
            {
                int side = GatePins.Side(pin.Index, rot[g]);
                w.PinNet[(at[g], side)] = pin.Net;
                w.PinHexNet[at[g].Neighbor(side)] = pin.Net;
            }
        }
        foreach (var (net, i) in c.InputOf) w.TermNet[level.InputPos(i)] = net;
        foreach (var (net, outs) in c.OutputsOf) foreach (var o in outs) w.TermNet[level.OutputPos(o)] = net;

        var order = c.Nets.OrderBy(n => Spread(n) + rng.NextDouble() * 4 - 6 * hard.GetValueOrDefault(n)).ToList();
        int Spread(int net)
        {
            var pts = new List<Hex>();
            foreach (var list in c.Pins) foreach (var pin in list) if (pin.Net == net) pts.Add(at[pin.Gate]);
            if (c.InputOf.TryGetValue(net, out int i)) pts.Add(level.InputPos(i));
            if (c.OutputsOf.TryGetValue(net, out var outs)) pts.AddRange(outs.Select(level.OutputPos));
            return pts.Max(a => pts.Max(b => Distance(a, b)));
        }

        foreach (int net in order)
        {
            w.Joined.Clear();
            var driver = c.Pins.SelectMany(l => l).FirstOrDefault(pin => pin.Output && pin.Net == net);
            if (driver is not null) w.Joined.Add((at[driver.Gate], GatePins.Side(driver.Index, rot[driver.Gate])));
            else w.JoinCell(level.InputPos(c.InputOf[net]));

            // each sink is where a path starts: the hex outside a gate's input pin, or (for an output) any hex beside it
            var sinks = new List<(Hex At, Hex[] Starts)>();
            foreach (var list in c.Pins) foreach (var pin in list)
                    if (!pin.Output && pin.Net == net)
                    {
                        int side = GatePins.Side(pin.Index, rot[pin.Gate]);
                        sinks.Add((at[pin.Gate], [at[pin.Gate].Neighbor(side)]));
                    }
            if (c.OutputsOf.TryGetValue(net, out var outs))
                foreach (var o in outs) sinks.Add((level.OutputPos(o), Enumerable.Range(0, 6).Select(s => level.OutputPos(o).Neighbor(s)).ToArray()));

            foreach (var sink in sinks.OrderBy(_ => rng.Next()))
            {
                if (!Paint(w, net, sink.Starts))
                {
                    hard[net] = hard.GetValueOrDefault(net) + 1;
                    return Fail("unpaintable net");
                }
                // the sink is on the net now
                if (board.Get(sink.At) is { Kind: CellKind.Out }) w.JoinCell(sink.At);
                else for (int s = 0; s < 6; s++) if (w.PinNet.TryGetValue((sink.At, s), out int pn) && pn == net) w.Joined.Add((sink.At, s));
            }
        }
        return board;
    }

    /// <summary>
    /// Paints a path from one of the start hexes until it touches the net's painted part. A step paints the next
    /// hex, or jumps three hexes with a bridge (its two ends on empty hexes, anything in the middle) to paint the
    /// hex beyond.
    /// </summary>
    static bool Paint(Work w, int net, Hex[] starts)
    {
        // a start already painted for this net and joined: nothing to do
        foreach (var s0 in starts)
            if (w.PaintNet.TryGetValue(s0, out int pn) && pn == net && w.Joins(s0)) return true;

        var dist = new Dictionary<Hex, int>();
        var prev = new Dictionary<Hex, (Hex From, int BridgeDir)>();   // BridgeDir >= 0: reached by a bridge in that direction
        var queue = new PriorityQueue<Hex, int>();
        foreach (var s0 in starts)
        {
            bool own = w.PaintNet.TryGetValue(s0, out int pn) && pn == net;
            if (!own && !w.CanPaint(s0, net)) continue;
            dist[s0] = 1;
            prev[s0] = (s0, -2);
            queue.Enqueue(s0, 1);
        }

        // a hex beside a gate on a side with no pin looks as if it touched the gate: go round when it's cheap to
        int Crowd(Hex h)
        {
            for (int s = 0; s < 6; s++) if (w.B.Get(h.Neighbor(s)) is { Kind: CellKind.Gate }) return 2;
            return 0;
        }

        Hex? end = null;
        while (queue.TryDequeue(out var h, out int d0))
        {
            if (d0 > dist[h]) continue;
            if (w.Joins(h)) { end = h; break; }
            for (int s = 0; s < 6; s++)
            {
                var n = h.Neighbor(s);
                if (w.CanPaint(n, net) && !(w.PaintNet.ContainsKey(n)))
                {
                    int nd = d0 + 1 + Crowd(n);
                    if (!dist.TryGetValue(n, out int old) || nd < old) { dist[n] = nd; prev[n] = (h, -1); queue.Enqueue(n, nd); }
                }
                // a bridge: ends on the next hex and the one after the middle
                var e0 = n;
                var mid = e0.Neighbor(s);
                var e1 = mid.Neighbor(s);
                var land = e1.Neighbor(s);
                if (EmptyForBridge(w, e0, net) && w.B.InBounds(mid) && EmptyForBridge(w, e1, net) && w.CanPaint(land, net))
                {
                    int nd = d0 + 8;
                    if (!dist.TryGetValue(land, out int old) || nd < old) { dist[land] = nd; prev[land] = (h, s); queue.Enqueue(land, nd); }
                }
            }
        }
        if (end is not { } last) return false;

        // walk back, painting, and placing bridges
        var cells = new List<Hex>();
        var bridges = new List<(Hex E0, Hex E1, int Dir)>();
        for (var h = last; ; )
        {
            cells.Add(h);
            var (from, dir) = prev[h];
            if (dir == -2) break;
            if (dir >= 0) bridges.Add((from.Neighbor(dir), from.Neighbor(dir).Neighbor(dir).Neighbor(dir), dir));
            h = from;
        }
        // a path can't use a hex for a bridge end that it also paints (or two bridges on one hex)
        var used = new HashSet<Hex>(cells);
        foreach (var (e0, e1, _) in bridges) if (!used.Add(e0) || !used.Add(e1)) return false;
        foreach (var h in cells)
        {
            if (!w.B.Cells.ContainsKey(h)) w.B.Cells[h] = new Cell(CellKind.Paint);
            w.PaintNet[h] = net;
            w.JoinCell(h);
        }
        foreach (var (e0, e1, dir) in bridges)
        {
            w.B.Cells[e0] = new Cell(CellKind.Bridge, dir, 0);
            w.B.Cells[e1] = new Cell(CellKind.Bridge, dir, 1);
            w.BridgeNet[e0] = w.BridgeNet[e1] = net;
            w.Joined.Add((e0, Hex.Opposite(dir)));
            w.Joined.Add((e1, dir));
        }
        return true;
    }

    /// <summary>A bridge end touches only the hex beyond it, so it needs only an empty hex not kept for a pin.</summary>
    static bool EmptyForBridge(Work w, Hex h, int net) =>
        w.B.InBounds(h) && !w.B.Cells.ContainsKey(h) && !w.PinHexNet.ContainsKey(h);
}
