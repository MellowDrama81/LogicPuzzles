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

        Router(TileBoard t)
        {
            _t = t;
            _w = t.Width;
            _h = t.Height;
            _netH = new int[_w * _h];
            _netV = new int[_w * _h];
            _cross = new bool[_w * _h];
            _pinOwner = new int[_w * _h];
            Array.Fill(_netH, -1);
            Array.Fill(_netV, -1);
            Array.Fill(_pinOwner, -1);
        }

        record Net(PinRef Source, List<PinRef> Sinks);

        /// <summary>Tries placements and net orders until one routes and the compiled board passes every test.</summary>
        /// <param name="accept">
        /// Judges a compiled layout (circuit, wired-OR nets); by default it must pass the level's tests within par.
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
                if (!PlaceGates(t, gates, depth, nIn, nOut, attempt == 1 ? null : rng)) continue;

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
        static bool PlaceGates(TileBoard t, List<int> gates, Dictionary<int, int> depth, int nIn, int nOut, Random? rng)
        {
            int cols = depth.Values.DefaultIfEmpty(0).Max() + 1;
            int xMin = 3, xMax = t.Width - 1 - 3 - TileBoard.Body;
            int yMin = 2, yMax = t.Height - 2 - TileBoard.Body;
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

        public static readonly Dictionary<string, int> Stuck = new();
        public static string? LastStuck;   // the first board where the second net got stuck, drawn

        /// <summary>Routes the nets in order. Returns -1 when all are routed, otherwise the index of the net that got stuck.</summary>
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

            for (int k = 0; k < nets.Count; k++)
            {
                var net = nets[k];
                int src = CellOf(net.Source);
                if (!Valid(src, k, -1)) return k;
                SetWire(src, k);
                var sinks = net.Sinks.Select(CellOf).Distinct()
                    .OrderBy(s => Math.Abs(s % _w - src % _w) + Math.Abs(s / _w - src / _w)).ToList();
                foreach (int sink in sinks)
                    if (_netH[sink] != k && !Connect(k, sink))
                    {
                        string key = $"{net.Source.Kind}{net.Source.Index} -> sink cell ({sink % _w},{sink / _w}) after {k} nets";
                        Stuck[key] = Stuck.GetValueOrDefault(key) + 1;
                        if (k == 1 && LastStuck is null)
                        {
                            var sb = new StringBuilder();
                            for (int y = 0; y < _h; y++)
                            {
                                sb.Append("    ");
                                for (int x = 0; x < _w; x++)
                                {
                                    int i = y * _w + x;
                                    sb.Append(i == sink ? '*' : _cross[i] ? 'x' : _netH[i] >= 0 ? (char)('a' + _netH[i]) :
                                        _pinOwner[i] >= 0 ? (char)('A' + _pinOwner[i]) : _pinOwner[i] == -2 ? 'p' : !_t.Paintable(x, y) ? '#' : '.');
                                }
                                sb.AppendLine();
                            }
                            LastStuck = key + "\n" + sb;
                        }
                        return k;
                    }
            }
            return -1;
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
        bool Valid(int i, int k, int except)
        {
            int x = i % _w, y = i / _w;
            if (!_t.Paintable(x, y) || _netH[i] != -1) return false;
            if (_pinOwner[i] != -1 && _pinOwner[i] != k) return false;
            foreach (var (dx, dy) in Dirs)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= _w || ny >= _h) continue;
                int m = ny * _w + nx;
                if (m == except) continue;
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
            Array.Fill(dist, int.MaxValue);
            Array.Fill(via, -1);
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
                    int a = ay * _w + ax, sa = a * 5 + d, ca = ds + 1 + turn;
                    if (Valid(a, k, -1) && ca < dist[sa])
                    {
                        dist[sa] = ca; prev[sa] = s; via[sa] = -1;
                        pq.Enqueue(sa, ca);
                    }
                    // jump: a (ours) -> b (crossing) -> e (ours)
                    int bx = ax + dx, by = ay + dy, ex = bx + dx, ey = by + dy;
                    if (ex < 0 || ey < 0 || ex >= _w || ey >= _h) continue;
                    int b = by * _w + bx, e = ey * _w + ex, se = e * 5 + d, ce = ds + 3 + turn + CrossCost;
                    if (Crossable(b, dx, dy, k) && Valid(a, k, b) && Valid(e, k, b) && ce < dist[se])
                    {
                        dist[se] = ce; prev[se] = s; via[se] = b;
                        pq.Enqueue(se, ce);
                    }
                }
            }
            if (goal < 0) return false;

            for (int s = goal; prev[s] != -1; s = prev[s])
            {
                int c = s / 5;
                if (via[s] >= 0)
                {
                    int b = via[s], a = (prev[s] / 5 + b) / 2;   // prev, a, b, c lie on one straight line
                    SetWire(a, k);
                    _cross[b] = true;
                    if (Math.Abs(b - a) == 1) _netH[b] = k; else _netV[b] = k;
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
