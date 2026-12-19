using System.Diagnostics;
using System.Text;
using Gate;
using Gate.Sim;

/// <summary>
/// Checks that every puzzle can be built on its own board: lays its reference solution out (gates placed, wires
/// painted, crossings where wires cross), compiles the painted cells like the game does, and runs the level's tests
/// on the result. The router only has to find one layout; the verdict comes from the compiled board, so a router
/// mistake can make a level look unroutable but never makes a broken board pass.
/// </summary>
static partial class SelfTest
{
    public static int RouteTest(bool show = false, string? only = null, int attempts = 3000)
    {
        int failed = 0;
        foreach (var level in Levels.All())
        {
            if (level.Tests.Count == 0 || !Solutions.TryGetValue(level.Id, out var spec)) continue;
            if (only is not null && level.Id != only) continue;
            var sw = Stopwatch.StartNew();
            Router.Stuck.Clear();
            Router.LastStuck = null;
            var solution = Build(level, spec);
            // GATE_ROUTE_SIZE=WxH tries another board size (for sizing levels)
            int w = level.Width, h = level.Height;
            if (Environment.GetEnvironmentVariable("GATE_ROUTE_SIZE")?.Split('x') is [var ws, var hs]) (w, h) = (int.Parse(ws), int.Parse(hs));
            var result = Router.Solve(level, solution, attempts, w, h);
            if (result is null)
            {
                Console.WriteLine($"{level.Id,-8} FAIL no routing found on {w}x{h} ({sw.ElapsedMilliseconds} ms)");
                if (show)
                {
                    // where it most often got stuck, and one board where it did
                    if (Router.LastStuck is { } ls) Console.WriteLine(ls);
                    foreach (var (k, v) in Router.Stuck.OrderByDescending(kv => kv.Value).Take(8)) Console.WriteLine($"    stuck {v,5}x  {k}");
                }
                failed++;
                continue;
            }
            var (board, tries, crossings) = result.Value;
            Console.WriteLine($"{level.Id,-8} OK   routed on {board.Width}x{board.Height}, attempt {tries}, " +
                              $"{crossings} crossing(s), {sw.ElapsedMilliseconds} ms");
            if (show) Console.WriteLine(Router.Draw(board));
        }
        Console.WriteLine(failed == 0 ? "Every puzzle routes on its board." : $"{failed} level(s) don't route.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Lays a circuit out on a board: places its gates and paints wires (also used to convert old saves).</summary>
    internal sealed class Router
    {
        static readonly (int DX, int DY)[] Dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

        readonly TileBoard _t;
        readonly int _w, _h;
        readonly int[] _netH, _netV;    // net on the left/right and top/bottom axis of each cell, -1 = empty
        readonly bool[] _cross;
        readonly int[] _pinOwner;       // net whose pin sits on this cell; -2 = a pin with no wire; -1 = none
        readonly int[] _hist;           // extra cost of a cell that nets have fought over (rip-up and reroute)

        Router(TileBoard t)
        {
            _t = t;
            _w = t.Width;
            _h = t.Height;
            _netH = new int[_w * _h];
            _netV = new int[_w * _h];
            _cross = new bool[_w * _h];
            _pinOwner = new int[_w * _h];
            _hist = new int[_w * _h];
            Array.Fill(_netH, -1);
            Array.Fill(_netV, -1);
            Array.Fill(_pinOwner, -1);
        }

        record Net(PinRef Source, List<PinRef> Sinks);

        /// <summary>Tries placements and net orders until one routes and the compiled board passes every test.</summary>
        /// <param name="accept">
        /// Judges a compiled layout (circuit, short-circuit count); by default it must pass the level's tests within par.
        /// </param>
        public static (TileBoard Board, int Attempt, int Crossings)? Solve(Level level, Circuit solution, int attempts, int width, int height,
            Func<Circuit, int, bool>? accept = null)
        {
            int nIn = level.Inputs.Length, nOut = level.Outputs.Length;
            var gates = Enumerable.Range(0, solution.Gates.Length)
                .Where(g => solution.HasAnyInputWire(g) || solution.IsUsed(g) || solution.Gates[g].Fixed.Any(f => f))
                .ToList();
            var nets = NetsOf(solution, gates, nIn);
            var depth = Depths(solution, gates, nIn);
            var rng = new Random(1234);

            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                var t = new TileBoard(level.Cols, level.Rows, level.Gap, nIn, nOut, width, height, displayOutputs: level.Display, blocks: level.Blocks);
                if (!PlaceGates(t, gates, depth, nIn, nOut, attempt == 1 ? null : rng, nets)) continue;

                var order = nets.ToList();
                if (attempt == 1) order.Sort((a, b) => b.Sinks.Count.CompareTo(a.Sinks.Count));
                else order = order.OrderBy(_ => rng.Next()).ToList();

                // rip up and retry: the net that got stuck goes first next time
                Router? r = null;
                for (int round = 0; round < Math.Max(1, 2 * order.Count) && r is null; round++)
                {
                    var tryR = new Router(t);
                    int stuck = tryR.RouteAll(order, nIn, nOut);
                    if (stuck < 0) r = tryR;
                    else if (stuck == 0) break;
                    else { var n = order[stuck]; order.RemoveAt(stuck); order.Insert(0, n); }
                }
                if (r is null) continue;
                r.Paint();

                // the verdict: compile the painted cells and run the level's tests
                var c = new Circuit(level.Cols, level.Rows, nIn, nOut);
                for (int g = 0; g < c.Gates.Length; g++)
                    Array.Copy(solution.Gates[g].Fixed, c.Gates[g].Fixed, GateCell.PinCount);
                int shorts = t.Compile(c);
                bool ok;
                if (accept is not null) ok = accept(c, shorts);
                else
                {
                    Verifier.Run(c, level, out int failures);
                    ok = shorts == 0 && failures == 0 && c.UsedCount() <= level.Par;
                    if (!ok && Environment.GetEnvironmentVariable("GATE_ROUTE_DEBUG") is not null)
                        Console.WriteLine($"DEBUG attempt {attempt}: routed, but shorts={shorts} failures={failures} used={c.UsedCount()}");
                }
                if (ok) return (t, attempt, r._cross.Count(x => x));
            }
            return null;
        }

        static List<Net> NetsOf(Circuit c, List<int> gates, int nIn)
        {
            var nets = new List<Net>();
            void Add(Node src, PinRef srcPin)
            {
                var sinks = new List<PinRef>();
                foreach (int g in gates)
                    for (int p = 0; p < GateCell.PinCount; p++)
                        if (c.Gates[g].Drivers[p] == src) sinks.Add(new PinRef(PinKind.GateIn, g, p));
                for (int o = 0; o < c.OutputDrivers.Length; o++)
                    if (c.OutputDrivers[o] == src) sinks.Add(new PinRef(PinKind.LevelOut, o));
                // a level's blocks are its board's first block slots, in the same order
                for (int b = 0; b < c.Blocks.Length; b++)
                    for (int k = 0; k < c.Blocks[b].PinCount; k++)
                        if (c.Blocks[b].Drivers[k] == src) sinks.Add(new PinRef(PinKind.BlockIn, b, k));
                if (sinks.Count > 0) nets.Add(new Net(srcPin, sinks));
            }
            for (int i = 0; i < nIn; i++) Add(Node.Input(i), new PinRef(PinKind.LevelIn, i));
            foreach (int g in gates) Add(Node.Gate(g), new PinRef(PinKind.GateOut, g));
            for (int b = 0; b < c.Blocks.Length; b++)
                if (c.Blocks[b].IsRom) Add(Node.Rom(b), new PinRef(PinKind.BlockOut, b));
            return nets;
        }

        /// <summary>Longest chain of gates from the inputs to each gate (feedback ignored), for left-to-right placement.</summary>
        static Dictionary<int, int> Depths(Circuit c, List<int> gates, int nIn)
        {
            var d = gates.ToDictionary(g => g, _ => 0);
            for (int round = 0; round < gates.Count; round++)
                foreach (int g in gates)
                    foreach (var src in c.Gates[g].Drivers)
                        if (src.Kind == NodeKind.Gate && d.TryGetValue(src.Index, out int sd) && sd + 1 > d[g] && sd + 1 < gates.Count)
                            d[g] = sd + 1;
            return d;
        }

        /// <summary>Gates in columns by depth, spread over the board; with rng, jittered (or placed anywhere).</summary>
        static bool PlaceGates(TileBoard t, List<int> gates, Dictionary<int, int> depth, int nIn, int nOut, Random? rng, List<Net> nets)
        {
            int cols = depth.Values.DefaultIfEmpty(0).Max() + 1;
            int xMin = 3, xMax = t.Width - 1 - 3 - TileBoard.Body;
            int yMin = 2, yMax = t.Height - 2 - TileBoard.Body;
            if (gates.Count > 12) return PlaceLattice(t, gates, nets, nIn, nOut, rng ?? new Random(99), xMin + 1, xMax, yMin + 1, yMax);
            // keep gates a few cells clear of puzzle displays, so wires can reach their pins from below
            if (t.DisplayOutputs) xMax = Math.Min(xMax, t.PuzzleDisplays[0].X - 4 - TileBoard.Body);
            if (xMax < xMin || yMax < yMin) return false;
            bool scatter = rng is not null && rng.Next(4) == 0;

            foreach (var col in gates.GroupBy(g => depth[g]).OrderBy(gr => gr.Key))
            {
                var list = col.ToList();
                int cx = cols == 1 ? (xMin + xMax) / 2 : xMin + (xMax - xMin) * col.Key / (cols - 1);
                for (int k = 0; k < list.Count; k++)
                {
                    int cy = list.Count == 1 ? (yMin + yMax) / 2 : yMin + (yMax - yMin) * k / (list.Count - 1);
                    bool placed = false;
                    for (int tryN = 0; tryN < 60 && !placed; tryN++)
                    {
                        int x = cx, y = cy;
                        if (scatter) (x, y) = (rng!.Next(xMin, xMax + 1), rng.Next(yMin, yMax + 1));
                        else if (rng is not null || tryN > 0)
                        {
                            var r = rng ?? new Random(tryN);
                            int spread = 2 + tryN / 6;
                            x += r.Next(-spread, spread + 1);
                            y += r.Next(-spread, spread + 1);
                        }
                        x = Math.Clamp(x, xMin, xMax);
                        y = Math.Clamp(y, yMin, yMax);
                        if (t.CanPlace(list[k], x, y, nIn, nOut))
                        {
                            t.Place(list[k], x, y);
                            placed = true;
                        }
                    }
                    if (!placed) return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Big circuits: gates on an evenly spaced lattice with wide channels between them. Which gate goes in which
        /// slot is annealed to keep every net's bounding box small, so wires stay local and don't wall off pins.
        /// </summary>
        static bool PlaceLattice(TileBoard t, List<int> gates, List<Net> nets, int nIn, int nOut, Random rng,
            int xMin, int xMax, int yMin, int yMax)
        {
            int n = gates.Count;
            // slots as far apart as the board allows (up to 12 cells: a 7 cell channel between gates, down to 7), each
            // axis on its own, keeping a quarter spare so the annealing has room to move gates; none within 3 cells of
            // a puzzle display
            List<(int X, int Y)> Slots(int px, int py)
            {
                var list = new List<(int X, int Y)>();
                for (int x = xMin; x <= xMax; x += px)
                    for (int y = yMin; y <= yMax; y += py)
                    {
                        bool clear = true;
                        foreach (var (dx, dy) in t.PuzzleDisplays)
                            if (x + TileBoard.Body + 3 > dx && x - 3 < dx + TileBoard.DispW &&
                                y + TileBoard.Body + 4 > dy && y - 4 < dy + TileBoard.DispH) clear = false;
                        if (clear) list.Add((x, y));
                    }
                return list;
            }
            // widest spacing first: the pair with the largest smaller pitch, then the largest sum; a little jitter
            var pitches = (from px in Enumerable.Range(7, 6) from py in Enumerable.Range(7, 6) select (px, py))
                .OrderByDescending(p => Math.Min(p.px, p.py)).ThenByDescending(p => p.px + p.py).ThenBy(_ => rng.Next());
            List<(int X, int Y)>? slots = null;
            foreach (var (px, py) in pitches)
            {
                var list = Slots(px, py);
                if (list.Count >= n + n / 4) { slots = list; break; }
            }
            slots ??= Slots(7, 7);
            if (slots.Count < n) return false;

            // nets as points: a gate pin is its slot's centre, a terminal or display pin its own cell
            var gi = gates.Select((g, k) => (g, k)).ToDictionary(p => p.g, p => p.k);
            var netPts = nets.Select(nt => nt.Sinks.Prepend(nt.Source).Select(p =>
                p.Kind is PinKind.GateIn or PinKind.GateOut ? (Gate: gi[p.Index], X: 0, Y: 0)
                                                            : (Gate: -1, X: t.PinCell(p).X, Y: t.PinCell(p).Y)).ToArray()).ToArray();
            var slotOf = Enumerable.Range(0, slots.Count).OrderBy(_ => rng.Next()).Take(n).ToArray();   // gate k -> slot
            var used = new int[slots.Count];
            Array.Fill(used, -1);
            for (int k = 0; k < n; k++) used[slotOf[k]] = k;

            int NetCost((int Gate, int X, int Y)[] pts)
            {
                int x0 = int.MaxValue, x1 = int.MinValue, y0 = int.MaxValue, y1 = int.MinValue;
                foreach (var p in pts)
                {
                    var (x, y) = p.Gate >= 0 ? (slots[slotOf[p.Gate]].X + 2, slots[slotOf[p.Gate]].Y + 2) : (p.X, p.Y);
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                }
                return x1 - x0 + y1 - y0;
            }
            int Total() => netPts.Sum(NetCost);
            int cost = Total();
            double temp = 30;
            for (int it = 0; it < 40000; it++, temp *= 0.99985)
            {
                int a = rng.Next(n), sb = rng.Next(slots.Count), sa = slotOf[a], b = used[sb];
                if (sa == sb) continue;
                slotOf[a] = sb; used[sb] = a; used[sa] = b;
                if (b >= 0) slotOf[b] = sa;
                int nc = Total();
                if (nc <= cost || rng.NextDouble() < Math.Exp((cost - nc) / temp)) { cost = nc; continue; }
                slotOf[a] = sa; used[sa] = a; used[sb] = b;
                if (b >= 0) slotOf[b] = sb;
            }

            for (int k = 0; k < n; k++)
            {
                var (x, y) = slots[slotOf[k]];
                if (!t.CanPlace(gates[k], x, y, nIn, nOut)) return false;
                t.Place(gates[k], x, y);
            }
            return true;
        }
        public static readonly Dictionary<string, int> Stuck = new();
        public static string? LastStuck;   // the first board where the second net got stuck, drawn

        /// <summary>
        /// Routes the nets in order. When a net can't reach a sink, the nets in its way are ripped up and queued to
        /// route again, and the contested cells get dearer (negotiated congestion), up to a limit. Returns -1 when
        /// every net is routed, otherwise the index of the net that got stuck.
        /// </summary>
        int RouteAll(List<Net> nets, int nIn, int nOut)
        {
            // every pin cell is reserved for its own net; pins without a wire are kept clear
            foreach (var p in _t.AllPins(nIn, nOut))
            {
                var (x, y, _) = _t.PinCell(p);
                if (_t.InBounds(x, y)) _pinOwner[_t.Index(x, y)] = -2;
            }
            for (int k = 0; k < nets.Count; k++)
                foreach (var p in nets[k].Sinks.Prepend(nets[k].Source))
                {
                    var (x, y, _) = _t.PinCell(p);
                    if (!_t.InBounds(x, y)) return 0;
                    _pinOwner[_t.Index(x, y)] = k;
                }

            var queue = new List<int>(Enumerable.Range(0, nets.Count));
            int ripups = 0, maxRipups = nets.Count <= 8 ? 0 : 40 * nets.Count;
            while (queue.Count > 0)
            {
                int k = queue[0];
                queue.RemoveAt(0);
                var net = nets[k];
                int src = CellOf(net.Source);
                if (_netH[src] != k)
                {
                    if (!Valid(src, k, -1))
                    {
                        if (Environment.GetEnvironmentVariable("GATE_ROUTE_DEBUG") is not null)
                            Console.WriteLine($"DEBUG source of net {k} ({src % _w},{src / _w}) blocked: H={_netH[src]} V={_netV[src]} owner={_pinOwner[src]}");
                        NoteStuck(net, k, src);
                        return k;
                    }
                    SetWire(src, k);
                }
                var sinks = net.Sinks.Select(CellOf).Distinct()
                    .OrderBy(s => Math.Abs(s % _w - src % _w) + Math.Abs(s / _w - src / _w)).ToList();
                foreach (int sink in sinks)
                {
                    while (_netH[sink] != k && !Connect(k, sink))
                    {
                        // rip up whatever blocks the cheapest path that ignores other nets' wires, then try again
                        var blockers = ripups < maxRipups ? Blockers(k, sink) : [];
                        if (blockers.Count == 0)
                        {
                            NoteStuck(net, k, sink);
                            return k;
                        }
                        ripups++;
                        foreach (int b in blockers)
                        {
                            RipUp(b);
                            if (!queue.Contains(b)) queue.Add(b);
                        }
                    }
                }
            }
            return -1;
        }

        void NoteStuck(Net net, int k, int sink)
        {
            string key = $"{net.Source.Kind}{net.Source.Index} -> sink cell ({sink % _w},{sink / _w})";
            Stuck[key] = Stuck.GetValueOrDefault(key) + 1;
            if (LastStuck is not null) return;
            var sb = new StringBuilder();
            for (int y = 0; y < _h; y++)
            {
                sb.Append("    ");
                for (int x = 0; x < _w; x++)
                {
                    int i = y * _w + x;
                    sb.Append(i == sink ? '*' : _cross[i] ? 'x' : _netH[i] >= 0 ? (char)('a' + _netH[i] % 26) :
                        _pinOwner[i] >= 0 ? (char)('A' + _pinOwner[i] % 26) : _pinOwner[i] == -2 ? 'p' : !_t.Paintable(x, y) ? '#' : '.');
                }
                sb.AppendLine();
            }
            LastStuck = key + "\n" + sb;
        }

        /// <summary>Takes net j's wires off the board; a crossing it shared becomes the other net's plain straight wire.</summary>
        void RipUp(int j)
        {
            for (int i = 0; i < _netH.Length; i++)
            {
                if (_netH[i] != j && _netV[i] != j) continue;
                if (_cross[i])
                {
                    int other = _netH[i] == j ? _netV[i] : _netH[i];
                    _cross[i] = false;
                    _netH[i] = _netV[i] = other;
                }
                else _netH[i] = _netV[i] = -1;
            }
        }

        /// <summary>
        /// The nets lying on (or beside) the cheapest path from net k to the sink when other nets' wires are ignored;
        /// the path's cells get dearer for later routes.
        /// </summary>
        List<int> Blockers(int k, int sink)
        {
            int n = _w * _h;
            var dist = new int[n];
            var prev = new int[n];
            Array.Fill(dist, int.MaxValue);
            var pq = new PriorityQueue<int, int>();
            for (int i = 0; i < n; i++)
                if (_netH[i] == k || _netV[i] == k) { dist[i] = 0; prev[i] = -1; pq.Enqueue(i, 0); }
            bool Foreign(int i) => (_netH[i] >= 0 && _netH[i] != k) || (_netV[i] >= 0 && _netV[i] != k);
            bool Open(int i)
            {
                int x = i % _w, y = i / _w;
                if (!_t.Paintable(x, y) || (_pinOwner[i] != -1 && _pinOwner[i] != k)) return false;
                foreach (var (dx, dy) in Dirs)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= _w || ny >= _h) continue;
                    int m = ny * _w + nx;
                    if (_pinOwner[m] >= 0 && _pinOwner[m] != k) return false;
                }
                return true;
            }
            while (pq.TryDequeue(out int c, out int dc))
            {
                if (dc != dist[c]) continue;
                if (c == sink) break;
                int x = c % _w, y = c / _w;
                foreach (var (dx, dy) in Dirs)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= _w || ny >= _h) continue;
                    int a = ny * _w + nx;
                    if (!Open(a)) continue;
                    int ca = dc + 1 + _hist[a] + (Foreign(a) ? 8 : 0);
                    if (ca < dist[a]) { dist[a] = ca; prev[a] = c; pq.Enqueue(a, ca); }
                }
            }
            var found = new HashSet<int>();
            if (dist[sink] == int.MaxValue) return [];
            for (int c = sink; c >= 0 && dist[c] > 0; c = prev[c])
            {
                _hist[c] += 2;
                int x = c % _w, y = c / _w;
                foreach (var (dx, dy) in Dirs.Append((0, 0)))
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= _w || ny >= _h) continue;
                    int m = ny * _w + nx;
                    if (_netH[m] >= 0 && _netH[m] != k) found.Add(_netH[m]);
                    if (_netV[m] >= 0 && _netV[m] != k) found.Add(_netV[m]);
                }
            }
            return found.ToList();
        }
        int CellOf(PinRef p)
        {
            var (x, y, _) = _t.PinCell(p);
            return _t.Index(x, y);
        }

        void SetWire(int i, int k) => _netH[i] = _netV[i] = k;

        /// <summary>
        /// Whether net k can paint empty cell i: it must be free, not another pin's cell, and every conductive
        /// neighbour (or pin cell) next to it must belong to net k, except <paramref name="except"/>, a cell that
        /// is about to become a crossing.
        /// </summary>
        bool Valid(int i, int k, int except, int except2 = -1)
        {
            int x = i % _w, y = i / _w;
            if (!_t.Paintable(x, y) || _netH[i] != -1) return false;
            if (_pinOwner[i] != -1 && _pinOwner[i] != k) return false;
            foreach (var (dx, dy) in Dirs)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= _w || ny >= _h) continue;
                int m = ny * _w + nx;
                if (m == except || m == except2) continue;
                int net = dx != 0 ? _netH[m] : _netV[m];
                if (net != -1 && net != k) return false;
                if (_pinOwner[m] >= 0 && _pinOwner[m] != k) return false;
            }
            return true;
        }

        /// <summary>Cell b is a straight wire of another net running across direction (dx,dy), so it can become a crossing.</summary>
        bool Crossable(int b, int dx, int dy, int k)
        {
            int j = _netH[b];
            if (j < 0 || j == k || _netV[b] != j || _cross[b] || _pinOwner[b] != -1) return false;
            int x = b % _w, y = b / _w;
            bool On(int px, int py) => px >= 0 && py >= 0 && px < _w && py < _h && _netH[py * _w + px] != -1;
            // conductive on both sides across our path, nothing along it
            int px1 = x + dy, py1 = y + dx, px2 = x - dy, py2 = y - dx;
            return On(px1, py1) && On(px2, py2) && !On(x + dx, y + dy) && !On(x - dx, y - dy);
        }

        /// <summary>
        /// Cheapest path (Dijkstra) from any plain cell of net k to the sink cell, crossing other nets' straight runs.
        /// A state is a cell plus the direction it was entered in; turning costs extra, which keeps wires straight so
        /// that later nets can cross them.
        /// </summary>
        bool Connect(int k, int sink)
        {
            const int TurnCost = 3, CrossCost = 4, None = 4;
            int n = _w * _h;
            var dist = new int[n * 5];
            var prev = new int[n * 5];
            var via = new int[n * 5];            // for a jump: the crossed cell (prev -> a -> via -> this)
            var via2 = new int[n * 5];           // for a double jump, the second crossed cell (prev -> a -> b1 -> m -> via2 -> this)
            Array.Fill(dist, int.MaxValue);
            Array.Fill(via, -1);
            Array.Fill(via2, -1);
            var pq = new PriorityQueue<int, int>();
            for (int i = 0; i < n; i++)
                if (_netH[i] == k && _netV[i] == k && !_cross[i])
                {
                    dist[i * 5 + None] = 0;
                    prev[i * 5 + None] = -1;
                    pq.Enqueue(i * 5 + None, 0);
                }

            int goal = -1;
            while (pq.TryDequeue(out int s, out int ds))
            {
                if (ds != dist[s]) continue;
                int c = s / 5, dir = s % 5;
                if (c == sink) { goal = s; break; }
                int x = c % _w, y = c / _w;
                for (int d = 0; d < 4; d++)
                {
                    var (dx, dy) = Dirs[d];
                    int turn = dir == None || dir == d ? 0 : TurnCost;
                    int ax = x + dx, ay = y + dy;
                    if (ax < 0 || ay < 0 || ax >= _w || ay >= _h) continue;
                    int a = ay * _w + ax, sa = a * 5 + d, ca = ds + 1 + turn + _hist[a];
                    if (Valid(a, k, -1) && ca < dist[sa])
                    {
                        dist[sa] = ca; prev[sa] = s; via[sa] = -1;
                        pq.Enqueue(sa, ca);
                    }
                    // jump: a (ours) -> b (crossing) -> e (ours)
                    int bx = ax + dx, by = ay + dy, ex = bx + dx, ey = by + dy;
                    if (ex < 0 || ey < 0 || ex >= _w || ey >= _h) continue;
                    int b = by * _w + bx, e = ey * _w + ex, se = e * 5 + d, ce = ds + 3 + turn + CrossCost;
                    if (!Crossable(b, dx, dy, k) || !Valid(a, k, b)) continue;
                    if (Valid(e, k, b))
                    {
                        if (ce < dist[se])
                        {
                            dist[se] = ce; prev[se] = s; via[se] = b; via2[se] = -1;
                            pq.Enqueue(se, ce);
                        }
                        continue;
                    }
                    // double jump over two parallel wires two cells apart: a, b1 (cross), e, b2 (cross), f
                    int b2x = ex + dx, b2y = ey + dy, fx = b2x + dx, fy = b2y + dy;
                    if (fx < 0 || fy < 0 || fx >= _w || fy >= _h) continue;
                    int b2 = b2y * _w + b2x, f = fy * _w + fx, sf = f * 5 + d, cf = ds + 5 + turn + 2 * CrossCost;
                    if (Crossable(b2, dx, dy, k) && Valid(e, k, b, b2) && Valid(f, k, b2) && cf < dist[sf])
                    {
                        dist[sf] = cf; prev[sf] = s; via[sf] = b; via2[sf] = b2;
                        pq.Enqueue(sf, cf);
                    }
                }
            }
            if (goal < 0)
            {
                if (Environment.GetEnvironmentVariable("GATE_ROUTE_DEBUG") is not null)
                {
                    int sx = sink % _w, sy = sink / _w, reached = 0;
                    for (int i = 0; i < n * 5; i++) if (dist[i] != int.MaxValue) reached++;
                    Console.WriteLine($"DEBUG net {k} sink ({sx},{sy}) valid={Valid(sink, k, -1)} paintable={_t.Paintable(sx, sy)} owner={_pinOwner[sink]} reached={reached} " +
                        string.Join(" ", Dirs.Select(dd => $"({sx + dd.DX},{sy + dd.DY}):v={Valid((sy + dd.DY) * _w + sx + dd.DX, k, -1)},p={_t.Paintable(sx + dd.DX, sy + dd.DY)},o={_pinOwner[(sy + dd.DY) * _w + sx + dd.DX]},r={Enumerable.Range(0, 5).Any(q => dist[((sy + dd.DY) * _w + sx + dd.DX) * 5 + q] != int.MaxValue)}")));
                }
                return false;
            }

            for (int s = goal; prev[s] != -1; s = prev[s])
            {
                int c = s / 5;
                if (via[s] >= 0)
                {
                    int b = via[s], a = (prev[s] / 5 + b) / 2;   // prev, a, b, c lie on one straight line
                    SetWire(a, k);
                    _cross[b] = true;
                    if (Math.Abs(b - a) == 1) _netH[b] = k; else _netV[b] = k;
                    if (via2[s] >= 0)
                    {
                        int b2 = via2[s], m = (b + b2) / 2;        // ... b, m, b2, c
                        SetWire(m, k);
                        _cross[b2] = true;
                        if (Math.Abs(b2 - m) == 1) _netH[b2] = k; else _netV[b2] = k;
                    }
                }
                SetWire(c, k);
            }
            return true;
        }
        /// <summary>Writes the routed nets into the board's cells.</summary>
        void Paint()
        {
            for (int i = 0; i < _w * _h; i++)
                if (_netH[i] != -1 || _netV[i] != -1)
                    _t.Set(i % _w, i / _w, _cross[i] ? TileBoard.Crossing : TileBoard.Wire);
        }

        /// <summary>The board as text: # gate, I/O pin cells of terminals, + wire, x crossing.</summary>
        public static string Draw(TileBoard t)
        {
            var sb = new StringBuilder();
            for (int y = 0; y < t.Height; y++)
            {
                sb.Append("    ");
                for (int x = 0; x < t.Width; x++)
                {
                    byte c = t.Cell[t.Index(x, y)];
                    sb.Append(c == TileBoard.Crossing ? 'x' : c == TileBoard.Wire ? '+' : !t.Paintable(x, y) ? '#' : '.');
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }
    }
}
