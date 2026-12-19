using Mux.Sim;

namespace Mux;

/// <summary>
/// Converts saves made when gates were 3x3 (pins on the corners) to 5x5 gates (pins one cell in from the corners).
/// <para>
/// Free-form boards (the sandbox, named saves, blueprints) are stretched: one extra column is inserted just left and
/// just right of every gate's old body, and one extra row just above and below, which grows each body to 5x5 and
/// puts the old pin cells exactly where the new pins are. An inserted cell continues a wire that crossed the
/// insertion line and copies the kind of cell it was stretched from, so connections are kept. The result is checked
/// by working out which pins share a net before and after.
/// </para>
/// <para>
/// Puzzle boards have fixed sizes and terminal positions, so a puzzle's circuit is read from its old layout and laid
/// out again on the new board by the route checker's router, which must reproduce every connection exactly.
/// Puzzles it can't lay out are cleared (solved status and best scores are kept).
/// </para>
/// </summary>
public static class LayoutConvert
{
    // ------------------------------------------------------------------ geometry

    const byte Empty = TileBoard.Empty, Wire = TileBoard.Wire, Crossing = TileBoard.Crossing;
    const byte N = TileBoard.N, E = TileBoard.E, S = TileBoard.S, W = TileBoard.W;

    sealed record Geometry(int Body, (int DX, int DY, byte Side)[] In, (int DX, int DY, byte Side) Out);

    static readonly Geometry Old = new(3,
        [(-1, 0, E), (-1, 2, E), (0, -1, S), (2, -1, S), (0, 3, N), (2, 3, N)], (3, 1, W));
    static readonly Geometry New = new(5,
        [(-1, 1, E), (-1, 3, E), (1, -1, S), (3, -1, S), (1, 5, N), (3, 5, N)], (5, 2, W));

    /// <summary>Puzzle board sizes from before the change; the tiles of a saved puzzle are one of these sizes.</summary>
    static readonly Dictionary<string, (int W, int H)[]> OldSizes = new()
    {
        ["not"] = [(14, 9)], ["and"] = [(16, 11)], ["xor"] = [(16, 11)], ["and3"] = [(18, 13)], ["mux2"] = [(18, 13)],
        ["maj"] = [(18, 13)], ["half"] = [(20, 13)], ["par3"] = [(20, 13)], ["full"] = [(24, 16)], ["mux4"] = [(20, 16)],
        ["par4"] = [(24, 16)], ["cmp"] = [(28, 18)], ["add2"] = [(36, 24), (30, 20)], ["latch"] = [(18, 12)],
        ["toggle"] = [(20, 13)], ["counter"] = [(26, 18)],
    };

    /// <summary>
    /// A board in world coordinates: cells (row by row) from (X0, Y0), gate bodies' top-left cells, and terminal
    /// pin cells with the side facing their box.
    /// </summary>
    sealed record Layout(int X0, int Y0, int W, int H, byte[] Cells, (int X, int Y)?[] Gates,
        (int X, int Y)?[] In, (int X, int Y)?[] Out)
    {
        public byte At(int x, int y) => x < X0 || y < Y0 || x >= X0 + W || y >= Y0 + H ? Empty : Cells[(y - Y0) * W + x - X0];
    }

    // ------------------------------------------------------------------ the whole save

    public sealed class Report
    {
        public int PuzzlesConverted, PuzzlesCleared, BoardsStretched, Blueprints, Mismatches;
        public string? Backup;
        public override string ToString() =>
            $"{PuzzlesConverted} puzzle board(s) laid out again, {PuzzlesCleared} cleared; {BoardsStretched} sandbox board(s) and " +
            $"{Blueprints} blueprint(s) stretched" + (Mismatches > 0 ? $", {Mismatches} with connections that changed" : "");
    }

    /// <summary>Converts every circuit, named save and blueprint in the save, after copying the file to a backup.</summary>
    public static Report Migrate(SaveData save)
    {
        var report = new Report();
        try
        {
            string path = SaveData.FilePath;
            if (File.Exists(path))
            {
                string backup = Path.ChangeExtension(path, null) + ".before-5x5-gates.json";
                if (!File.Exists(backup)) File.Copy(path, backup);
                report.Backup = backup;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"Could not back up the save before converting it: {e.Message}");
        }

        var levels = Levels.All().ToDictionary(l => l.Id);
        var sandbox = Levels.Sandbox();
        foreach (var id in save.Circuits.Keys.ToList())
        {
            var dto = save.Circuits[id];
            if (id == sandbox.Id)
            {
                if (ConvertFree(dto, report) is { } done) save.Circuits[id] = done;
            }
            else if (levels.TryGetValue(id, out var level))
            {
                var done = ConvertPuzzle(level, dto);
                if (done is null) { save.Circuits.Remove(id); report.PuzzlesCleared++; }
                else { save.Circuits[id] = done; report.PuzzlesConverted++; }
            }
        }
        foreach (var named in save.SandboxSaves)
            if (ConvertFree(named.Circuit, report) is { } done) named.Circuit = done;
        foreach (var bp in save.Blueprints)
        {
            ConvertBlueprint(bp, report);
            report.Blueprints++;
        }
        save.Layout = SaveData.CurrentLayout;
        return report;
    }

    // ------------------------------------------------------------------ free-form boards: stretch

    /// <summary>A sandbox board (infinite, free terminals). Null when there is nothing to convert.</summary>
    static CircuitDto? ConvertFree(CircuitDto dto, Report report)
    {
        if (dto.Tiles is null || dto.TilesW <= 0 || dto.TilesH <= 0 || dto.Tiles.Length != dto.TilesW * dto.TilesH) return null;
        var gates = new List<(int X, int Y)?>();
        if (dto.GatePos is { } gp)
            for (int i = 0; i + 1 < gp.Count; i += 2)
                gates.Add(gp[i] < 0 ? null : (gp[i] + dto.TilesX, gp[i + 1] + dto.TilesY));
        var old = new Layout(dto.TilesX, dto.TilesY, dto.TilesW, dto.TilesH, Parse(dto.Tiles), gates.ToArray(),
            Terminals(dto.TermIn), Terminals(dto.TermOut));
        var stretched = Pad(Stretch(old), includePins: true);
        if (!SameNets(Nets(old, Old), Nets(stretched, New))) report.Mismatches++;
        report.BoardsStretched++;

        dto.Tiles = Format(stretched.Cells);
        (dto.TilesX, dto.TilesY, dto.TilesW, dto.TilesH) = (stretched.X0, stretched.Y0, stretched.W, stretched.H);
        if (dto.GatePos is not null)
            dto.GatePos = stretched.Gates.SelectMany(g => g is { } q ? new[] { q.X - stretched.X0, q.Y - stretched.Y0 } : new[] { -1, -1 }).ToList();
        if (dto.TermIn is not null) dto.TermIn = Serialize(stretched.In);
        if (dto.TermOut is not null) dto.TermOut = Serialize(stretched.Out);
        return dto;
    }

    static void ConvertBlueprint(Blueprint bp, Report report)
    {
        if (bp.Cells.Length != bp.W * bp.H) return;
        var gates = new List<(int X, int Y)?>();
        for (int k = 0; k + 2 < bp.Gates.Count; k += 3) gates.Add((bp.Gates[k], bp.Gates[k + 1]));
        var old = new Layout(0, 0, bp.W, bp.H, Parse(bp.Cells), gates.ToArray(), [], []);
        var s = Pad(Stretch(old), includePins: false);
        if (!SameNets(Nets(old, Old), Nets(s, New))) report.Mismatches++;
        bp.W = s.W;
        bp.H = s.H;
        bp.Cells = Format(s.Cells);
        for (int k = 0; k < gates.Count; k++)
        {
            var (gx, gy) = s.Gates[k]!.Value;
            bp.Gates[3 * k] = gx - s.X0;
            bp.Gates[3 * k + 1] = gy - s.Y0;
        }
    }

    /// <summary>Inserts the extra columns and rows that grow every gate to 5x5 (see the class summary).</summary>
    static Layout Stretch(Layout old)
    {
        var placed = old.Gates.Where(g => g is not null).Select(g => g!.Value).ToList();
        int[] bx = placed.SelectMany(g => new[] { g.X, g.X + Old.Body }).Distinct().Order().ToArray();
        int[] by = placed.SelectMany(g => new[] { g.Y, g.Y + Old.Body }).Distinct().Order().ToArray();
        // an extra column goes in just before each boundary column
        int MapX(int x) => x + bx.Count(b => b <= x);
        int MapY(int y) => y + by.Count(b => b <= y);

        // columns
        int x0 = MapX(old.X0), w1 = MapX(old.X0 + old.W - 1) - x0 + 1;
        var c1 = new byte[w1 * old.H];
        for (int j = 0; j < old.H; j++)
        {
            int y = old.Y0 + j;
            for (int i = 0; i < old.W; i++) c1[j * w1 + MapX(old.X0 + i) - x0] = old.Cells[j * old.W + i];
            foreach (int b in bx)
            {
                if (b <= old.X0 || b > old.X0 + old.W - 1) continue;
                byte p = old.At(b - 1, y), q = old.At(b, y);
                if (p != Empty && q != Empty) c1[j * w1 + MapX(b) - 1 - x0] = p;
            }
        }
        // rows
        int y0 = MapY(old.Y0), h2 = MapY(old.Y0 + old.H - 1) - y0 + 1;
        var c2 = new byte[w1 * h2];
        for (int j = 0; j < old.H; j++)
            Array.Copy(c1, j * w1, c2, (MapY(old.Y0 + j) - y0) * w1, w1);
        foreach (int b in by)
        {
            if (b <= old.Y0 || b > old.Y0 + old.H - 1) continue;
            int pj = b - 1 - old.Y0, qj = b - old.Y0, row = MapY(b) - 1 - y0;
            for (int i = 0; i < w1; i++)
            {
                byte p = c1[pj * w1 + i], q = c1[qj * w1 + i];
                if (p != Empty && q != Empty) c2[row * w1 + i] = p;
            }
        }
        // a gate's old body column gx now sits at offset 1 of its new body, so the body starts one cell earlier
        var gates = old.Gates.Select(g => g is { } q ? ((int, int)?)(MapX(q.X) - 1, MapY(q.Y) - 1) : null).ToArray();
        var ins = old.In.Select(p => p is { } q ? ((int, int)?)(MapX(q.X), MapY(q.Y)) : null).ToArray();
        var outs = old.Out.Select(p => p is { } q ? ((int, int)?)(MapX(q.X), MapY(q.Y)) : null).ToArray();
        return new Layout(x0, y0, w1, h2, c2, gates, ins, outs);
    }

    /// <summary>Grows the cell rectangle to hold every gate body (and, for boards, pin cells and terminal boxes).</summary>
    static Layout Pad(Layout l, bool includePins)
    {
        int ax0 = l.X0, ay0 = l.Y0, ax1 = l.X0 + l.W - 1, ay1 = l.Y0 + l.H - 1;
        void Add(int x0, int y0, int x1, int y1)
        {
            ax0 = Math.Min(ax0, x0); ay0 = Math.Min(ay0, y0);
            ax1 = Math.Max(ax1, x1); ay1 = Math.Max(ay1, y1);
        }
        int m = includePins ? 2 : 0;
        foreach (var g in l.Gates)
            if (g is { } q) Add(q.X - m, q.Y - m, q.X + New.Body - 1 + m, q.Y + New.Body - 1 + m);
        if (includePins)
        {
            foreach (var p in l.In) if (p is { } q) Add(q.X - TileBoard.TermCells - 1, q.Y - 2, q.X + 1, q.Y + 2);
            foreach (var p in l.Out) if (p is { } q) Add(q.X - 1, q.Y - 2, q.X + TileBoard.TermCells + 1, q.Y + 2);
        }
        if (ax0 == l.X0 && ay0 == l.Y0 && ax1 == l.X0 + l.W - 1 && ay1 == l.Y0 + l.H - 1) return l;
        int w = ax1 - ax0 + 1, h = ay1 - ay0 + 1;
        var cells = new byte[w * h];
        for (int j = 0; j < l.H; j++)
            Array.Copy(l.Cells, j * l.W, cells, (l.Y0 - ay0 + j) * w + (l.X0 - ax0), l.W);
        return l with { X0 = ax0, Y0 = ay0, W = w, H = h, Cells = cells };
    }

    // ------------------------------------------------------------------ puzzle boards: lay out again

    static CircuitDto? ConvertPuzzle(Level level, CircuitDto dto)
    {
        int nIn = level.Inputs.Length, nOut = level.Outputs.Length;
        var want = new Circuit(level.Cols, level.Rows, nIn, nOut);
        // very old saves list each pin's driver instead of cells: lay those out directly
        if (dto.Tiles is null && dto.Drivers is not null) return dto.ApplyTo(want) ? Relayout(level, want) : null;
        if (dto.Tiles is null || dto.GatePos is null) return null;
        if (!OldSizes.TryGetValue(level.Id, out var sizes)) return null;
        // sizes from before levels set their own (computed from the gate grid), then the ones listed
        int fw = 2 * level.Gap + level.Cols * (Old.Body + level.Gap) - level.Gap;
        int fh = 2 * Math.Max(2, level.Gap) + level.Rows * (Old.Body + level.Gap) - level.Gap;
        var size = sizes.Append((W: fw, H: fh)).FirstOrDefault(s => s.W * s.H == dto.Tiles.Length);
        if (size.W == 0) return null;

        var gates = new List<(int X, int Y)?>();
        for (int i = 0; i + 1 < dto.GatePos.Count; i += 2) gates.Add(dto.GatePos[i] < 0 ? null : (dto.GatePos[i], dto.GatePos[i + 1]));
        var inRows = TileBoard.TerminalRows(nIn, size.H);
        var outRows = TileBoard.TerminalRows(nOut, size.H);
        var old = new Layout(0, 0, size.W, size.H, Parse(dto.Tiles), gates.ToArray(),
            Enumerable.Range(0, nIn).Select(i => ((int, int)?)(0, inRows[i])).ToArray(),
            Enumerable.Range(0, nOut).Select(o => ((int, int)?)(size.W - 1, outRows[o])).ToArray());

        // the circuit the old cells described (a net with several drivers was a short: its pins were undriven)
        if (!dto.ApplyTo(want)) return null;
        var nets = Nets(old, Old);
        var drivers = new Dictionary<int, List<Node>>();
        foreach (var (pin, net) in nets)
        {
            Node? src = pin.K switch { 1 => Node.Gate(pin.I), 2 => Node.Input(pin.I), _ => null };
            if (src is { } s) { if (!drivers.TryGetValue(net, out var l)) drivers[net] = l = new(); l.Add(s); }
        }
        Node DriverOf(int net) => drivers.TryGetValue(net, out var l) && l.Count == 1 ? l[0] : Node.None;
        foreach (var (pin, net) in nets)
        {
            if (pin.K == 0 && pin.I < want.Gates.Length) want.Gates[pin.I].Drivers[pin.P] = DriverOf(net);
            else if (pin.K == 3 && pin.I < want.OutputDrivers.Length) want.OutputDrivers[pin.I] = DriverOf(net);
        }
        return Relayout(level, want);
    }

    /// <summary>Lays a circuit out on the level's new board; null if the router can't reproduce its wiring.</summary>
    internal static CircuitDto? Relayout(Level level, Circuit want)
    {
        bool anything = want.Gates.Any(g => g.Drivers.Any(d => !d.IsNone) || g.Fixed.Any(f => f)) || want.OutputDrivers.Any(d => !d.IsNone);
        if (!anything) return new CircuitDto { Cols = level.Cols, Rows = level.Rows }.Compact();

        // lay it out again on the new board; the compiled layout must have exactly the same wiring
        var result = SelfTest.Router.Solve(level, want, 400, level.Width, level.Height, (c, shorts) =>
        {
            if (shorts > 0) return false;
            for (int g = 0; g < want.Gates.Length; g++)
                if (!c.Gates[g].Drivers.AsSpan().SequenceEqual(want.Gates[g].Drivers)) return false;
            return c.OutputDrivers.AsSpan().SequenceEqual(want.OutputDrivers);
        });
        if (result is null) return null;
        var board = result.Value.Board;
        var outDto = CircuitDto.From(want);
        outDto.Tiles = board.Serialize();
        outDto.GatePos = board.SerializeGates();
        return outDto.Compact();
    }

    // ------------------------------------------------------------------ nets

    /// <summary>Pin -> net id: K = 0 gate input (I gate, P pin), 1 gate output, 2 level input, 3 level output.</summary>
    static Dictionary<(int K, int I, int P), int> Nets(Layout l, Geometry geo)
    {
        int n = l.W * l.H;
        var root = new int[n * 2];
        for (int i = 0; i < root.Length; i++) root[i] = i;
        int Find(int a) { while (root[a] != a) a = root[a] = root[root[a]]; return a; }
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) root[a] = b; }
        int NodeOf(int t, byte side) => l.Cells[t] == Crossing && (side == N || side == S) ? t * 2 + 1 : t * 2;
        for (int y = 0; y < l.H; y++)
            for (int x = 0; x < l.W; x++)
            {
                int t = y * l.W + x;
                if (l.Cells[t] == Empty) continue;
                if (x + 1 < l.W && l.Cells[t + 1] != Empty) Union(NodeOf(t, E), NodeOf(t + 1, W));
                if (y + 1 < l.H && l.Cells[t + l.W] != Empty) Union(NodeOf(t, S), NodeOf(t + l.W, N));
            }

        var nets = new Dictionary<(int, int, int), int>();
        void Pin((int, int, int) key, int x, int y, byte side)
        {
            int ax = x - l.X0, ay = y - l.Y0;
            if (ax < 0 || ay < 0 || ax >= l.W || ay >= l.H) return;
            int t = ay * l.W + ax;
            if (l.Cells[t] != Empty) nets[key] = Find(NodeOf(t, side));
        }
        for (int g = 0; g < l.Gates.Length; g++)
        {
            if (l.Gates[g] is not { } q) continue;
            for (int p = 0; p < geo.In.Length; p++) Pin((0, g, p), q.X + geo.In[p].DX, q.Y + geo.In[p].DY, geo.In[p].Side);
            Pin((1, g, 0), q.X + geo.Out.DX, q.Y + geo.Out.DY, geo.Out.Side);
        }
        for (int i = 0; i < l.In.Length; i++) if (l.In[i] is { } p) Pin((2, i, 0), p.X, p.Y, W);
        for (int o = 0; o < l.Out.Length; o++) if (l.Out[o] is { } p) Pin((3, o, 0), p.X, p.Y, E);
        return nets;
    }

    /// <summary>The same pins are on nets, and pins share a net before exactly when they share one after.</summary>
    static bool SameNets(Dictionary<(int K, int I, int P), int> a, Dictionary<(int K, int I, int P), int> b)
    {
        if (a.Count != b.Count) return false;
        var ab = new Dictionary<int, int>();
        var ba = new Dictionary<int, int>();
        foreach (var (pin, na) in a)
        {
            if (!b.TryGetValue(pin, out int nb)) return false;
            if (ab.TryGetValue(na, out int x) && x != nb) return false;
            if (ba.TryGetValue(nb, out int y) && y != na) return false;
            ab[na] = nb;
            ba[nb] = na;
        }
        return true;
    }

    // ------------------------------------------------------------------ formats

    static byte[] Parse(string s) => s.Select(ch => ch switch { '1' => Wire, 'x' => Crossing, _ => Empty }).ToArray();
    static string Format(byte[] cells) => new(cells.Select(c => c switch { Wire => '1', Crossing => 'x', _ => '0' }).ToArray());

    static (int X, int Y)?[] Terminals(List<int?>? data)
    {
        if (data is null) return [];
        var list = new List<(int X, int Y)?>();
        for (int i = 0; i + 1 < data.Count; i += 2)
            list.Add(data[i] is { } x && data[i + 1] is { } y ? (x, y) : null);
        return list.ToArray();
    }

    static List<int?> Serialize((int X, int Y)?[] terms) =>
        terms.SelectMany(p => p is { } q ? new int?[] { q.X, q.Y } : new int?[] { null, null }).ToList();

    // ------------------------------------------------------------------ self-test support

    /// <summary>For the self-tests: stretches an old (3x3-gate) blueprint and reports whether its nets survived.</summary>
    public static bool StretchBlueprintForTest(Blueprint bp)
    {
        var report = new Report();
        ConvertBlueprint(bp, report);
        return report.Mismatches == 0;
    }
}
