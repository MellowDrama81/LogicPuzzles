using System.Numerics;
using Gate.Rendering;
using Gate.Sim;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Gate;

public readonly record struct RectF(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public Vector2 Center => new(X + W / 2, Y + H / 2);
    public bool Contains(Vector2 p) => p.X >= X && p.X < X + W && p.Y >= Y && p.Y < Y + H;
}

enum PinKind { None, GateIn, GateOut, LevelIn, LevelOut }

/// <summary>A connection point on the board. Sources drive wires (gate outputs, level inputs); sinks receive them.</summary>
readonly record struct PinRef(PinKind Kind, int Index, int Pin = 0)
{
    public static readonly PinRef None = new(PinKind.None, 0);
    public bool IsSource => Kind is PinKind.GateOut or PinKind.LevelIn;
    public bool IsSink => Kind is PinKind.GateIn or PinKind.LevelOut;
    public Node AsNode => Kind == PinKind.GateOut ? Node.Gate(Index) : Node.Input(Index);
}

static class Theme
{
    public static readonly Color4 Bg = Color4.Hex(0x0E1016);
    public static readonly Color4 Board = Color4.Hex(0x141821);
    public static readonly Color4 Slot = Color4.Hex(0x191E29);
    public static readonly Color4 Panel = Color4.Hex(0x1A1F2A);
    public static readonly Color4 PanelEdge = Color4.Hex(0x2B3242);
    public static readonly Color4 GateBody = Color4.Hex(0x252C3B);
    public static readonly Color4 GateIdle = Color4.Hex(0x1D2230);
    public static readonly Color4 GateEdge = Color4.Hex(0x3A4459);
    public static readonly Color4 Text = Color4.Hex(0xE5E9F0);
    public static readonly Color4 Dim = Color4.Hex(0x6F7A8F);
    public static readonly Color4 Dim2 = Color4.Hex(0xA3ACBF);
    public static readonly Color4 Accent = Color4.Hex(0x7AA2F7);
    public static readonly Color4 AccentHi = Color4.Hex(0x9BB9FF);
    public static readonly Color4 On = Color4.Hex(0x4ADE80);
    public static readonly Color4 WireOff = Color4.Hex(0x3D475C);
    public static readonly Color4 PinOff = Color4.Hex(0x5A657B);
    public static readonly Color4 Pass = Color4.Hex(0x4ADE80);
    public static readonly Color4 Fail = Color4.Hex(0xF87171);
    public static readonly Color4 Warn = Color4.Hex(0xFBBF24);
    public static readonly Color4 RowHi = Color4.Hex(0x26304A);
    public static readonly Color4 RowHover = Color4.Hex(0x212838);
    public static readonly Color4 Button = Color4.Hex(0x283044);
    public static readonly Color4 ButtonHi = Color4.Hex(0x35405A);
    public static readonly Color4 ButtonDisabled = Color4.Hex(0x1F2433);
}

public sealed class Game
{
    const float TopH = 60, SideW = 400, BottomH = 32, TermW = 104;
    static readonly int[] Speeds = { 4, 15, 60, 1000 };
    static readonly string[] PinNames = { "A", "B", "W", "X", "Y", "Z" };
    static readonly string[] PinWhere = { "left, upper", "left, lower", "top left", "top right", "bottom left", "bottom right" };

    // The board is laid out on a grid of "units" (wires are routed on it). Each cell is CellU x CellU units;
    // the square gate body covers units 3..9 of its cell, with a free channel between neighbouring bodies.
    const int CellU = 12, BodyLo = 3, BodyHi = 9, MarginU = 4;

    /// <summary>
    /// Gate input pins relative to the cell: the pin on the body edge, the approach point one unit
    /// outside it, and the travel direction from the approach point into the pin.
    /// A, B on the left; W, X on top; Y, Z on the bottom.
    /// </summary>
    static readonly (int X, int Y, int EX, int EY, int Dir)[] InPins =
    {
        (3, 5, 2, 5, Router.PX), (3, 7, 2, 7, Router.PX),
        (5, 3, 5, 2, Router.PY), (7, 3, 7, 2, Router.PY),
        (5, 9, 5, 10, Router.NY), (7, 9, 7, 10, Router.NY),
    };
    static readonly (int X, int Y, int EX, int EY) OutPin = (9, 6, 10, 6);

    /// <summary>Names of the 16 two-input functions, indexed by the fixed W X Y Z bits (W is the high bit).</summary>
    static readonly string[] FuncNames =
    {
        "CONST 0", "AND", "A AND !B", "A", "!A AND B", "B", "XOR", "OR",
        "NOR", "XNOR", "NOT B", "A OR !B", "NOT A", "!A OR B", "NAND", "CONST 1",
    };

    readonly IWindow _win;
    readonly VulkanRenderer _gfx;
    readonly Batch2D _b = new();
    readonly List<Level> _levels = Levels.All();
    readonly SaveData _save = SaveData.Load();
    readonly Stack<CircuitDto> _undo = new();
    readonly List<(RectF R, Action A)> _buttons = new();
    readonly List<(int Row, RectF R)> _rowRects = new();
    readonly List<Wire> _wires = new();
    IKeyboard? _keyboard;

    int _li;
    Circuit _c = null!;
    RowResult[] _results = [];
    bool _solvedNow;
    int _selectedRow = -1;
    float _scroll;

    bool _paused;
    int _speed = 2;
    double _simAcc;
    long _steps;

    float _W, _H;
    RectF _board, _side;
    float _u, _gx, _gy, _pr, _termH;
    int _ux0, _uy0, _ux1, _uy1;      // routing grid bounds in units
    int[] _inY = [], _outY = [];     // terminal rows in units
    int _routeKey = int.MinValue;
    readonly List<(GridPt P, Node Net)> _junctions = new();

    Vector2 _mouse, _pressPos;
    bool _leftDown, _dragging, _detached;
    PinRef _press = PinRef.None;
    Node _dragSrc;
    PinRef _dragSink = PinRef.None;

    bool _showLevels;
    string _toast = "";
    double _toastT;
    Color4 _toastColor = Theme.Text;

    /// <summary>A routed wire: its polyline in grid units, from the source pin to the sink pin.</summary>
    readonly record struct Wire(PinRef Sink, Node Src, GridPt[] Pts);

    Level Level => _levels[_li];

    public Game(IWindow win, IInputContext input, VulkanRenderer gfx)
    {
        _win = win;
        _gfx = gfx;

        foreach (var mouse in input.Mice)
        {
            mouse.MouseDown += OnMouseDown;
            mouse.MouseUp += OnMouseUp;
            mouse.MouseMove += (_, p) => OnMouseMove(p);
            mouse.Scroll += (_, w) => OnScroll(w.Y);
        }
        foreach (var kb in input.Keyboards)
        {
            _keyboard ??= kb;
            kb.KeyDown += OnKeyDown;
        }

        int start = _levels.FindIndex(l => l.Id == _save.LastLevel);
        LoadLevel(start < 0 ? 0 : start);
    }

    // ================================================================== level & state

    void LoadLevel(int index)
    {
        if (_c is not null) StoreCircuit();
        _li = Math.Clamp(index, 0, _levels.Count - 1);
        var lv = Level;
        _c = new Circuit(lv.Cols, lv.Rows, lv.Inputs.Length, lv.Outputs.Length);
        if (_save.Circuits.TryGetValue(lv.Id, out var dto)) dto.ApplyTo(_c);
        _c.ResetState();
        _undo.Clear();
        _results = new RowResult[lv.Tests.Count];
        _solvedNow = false;
        _selectedRow = -1;
        _scroll = 0;
        _steps = 0;
        CancelDrag();
        _save.LastLevel = lv.Id;
        _save.Write();
    }

    void StoreCircuit() => _save.Circuits[Level.Id] = CircuitDto.From(_c);

    public void SaveAll()
    {
        StoreCircuit();
        _save.Write();
    }

    void Changed()
    {
        Array.Clear(_results);
        _solvedNow = false;
    }

    void PushUndo()
    {
        _undo.Push(CircuitDto.From(_c));
    }

    void Undo()
    {
        if (_undo.Count == 0) { Toast("Nothing to undo", Theme.Dim2); return; }
        _undo.Pop().ApplyTo(_c);
        Changed();
    }

    void ClearBoard()
    {
        PushUndo();
        _c.ClearAll();
        Changed();
        Toast("Board cleared (Ctrl+Z to undo)", Theme.Dim2);
    }

    void ResetSim()
    {
        _c.ResetState();
        _steps = 0;
    }

    void RunTests()
    {
        var lv = Level;
        if (lv.Tests.Count == 0) { Toast("The sandbox has no tests", Theme.Dim2); return; }
        _results = Verifier.Run(_c, lv, out int failures);
        if (failures == 0)
        {
            int used = _c.UsedCount();
            _solvedNow = true;
            if (!_save.Best.TryGetValue(lv.Id, out int best) || used < best) _save.Best[lv.Id] = used;
            SaveAll();
            if (used <= lv.Par) Toast($"Solved with {used} gate{(used == 1 ? "" : "s")} - par reached!", Theme.Pass);
            else Toast($"Solved with {used} gates. Par is {lv.Par}, can you do better?", Theme.Pass);
        }
        else
        {
            Toast($"{failures} of {lv.Tests.Count} tests failed", Theme.Fail);
        }
    }

    void SelectRow(int row)
    {
        _selectedRow = row;
        Array.Copy(Level.Tests[row].In, _c.Inputs, _c.Inputs.Length);
    }

    void Toast(string text, Color4 color)
    {
        _toast = text;
        _toastColor = color;
        _toastT = 2.5;
    }

    public void Update(double dt)
    {
        if (_toastT > 0) _toastT -= dt;
        if (_paused) return;
        _simAcc += dt * Speeds[_speed];
        int n = (int)Math.Min(_simAcc, 5000);
        _simAcc -= n;
        if (_simAcc > 1) _simAcc = 0;
        for (int i = 0; i < n; i++) _c.Step();
        _steps += n;
    }

    // ================================================================== geometry

    void Layout()
    {
        var lv = Level;
        _board = new RectF(0, TopH, _W - SideW, _H - TopH - BottomH);
        _side = new RectF(_W - SideW, TopH, SideW, _H - TopH - BottomH);

        // terminal rows (in units), spread over the height of the gate grid
        int gridH = lv.Rows * CellU;
        _inY = TermRows(lv.Inputs.Length, gridH, out int inSpacing);
        _outY = TermRows(lv.Outputs.Length, gridH, out int outSpacing);
        _ux0 = -MarginU;
        _ux1 = lv.Cols * CellU + MarginU;
        _uy0 = -MarginU;
        _uy1 = gridH + MarginU;
        foreach (int y in _inY.Concat(_outY))
        {
            _uy0 = Math.Min(_uy0, y - 2);
            _uy1 = Math.Max(_uy1, y + 2);
        }

        float availW = _board.W - 2 * (TermW + 24);
        float availH = _board.H - 24;
        _u = Math.Clamp(MathF.Min(availW / (_ux1 - _ux0), availH / (_uy1 - _uy0)), 5, 17);
        _gx = _board.X + _board.W / 2 - (_ux0 + _ux1) / 2f * _u;
        _gy = _board.Y + _board.H / 2 - (_uy0 + _uy1) / 2f * _u;
        _pr = Math.Clamp(_u * 0.42f, 3.5f, 7f);
        _termH = MathF.Min(34, Math.Min(inSpacing, outSpacing) * _u - 6);
    }

    static int[] TermRows(int count, int gridH, out int spacing)
    {
        spacing = Math.Clamp(gridH / Math.Max(count, 1), 4, 8);
        var rows = new int[count];
        float start = gridH / 2f - spacing * count / 2f;
        for (int i = 0; i < count; i++) rows[i] = (int)MathF.Round(start + spacing * (i + 0.5f));
        return rows;
    }

    Vector2 U(float x, float y) => new(_gx + x * _u, _gy + y * _u);
    Vector2 U(GridPt p) => U(p.X, p.Y);

    GridPt CellOrigin(int g) => new(g % Level.Cols * CellU, g / Level.Cols * CellU);

    RectF GateBody(int g)
    {
        var o = CellOrigin(g);
        var p = U(o.X + BodyLo, o.Y + BodyLo);
        float size = (BodyHi - BodyLo) * _u;
        return new RectF(p.X, p.Y, size, size);
    }

    /// <summary>Grid position of a pin (on the gate edge, or at the terminal).</summary>
    GridPt PinUnit(PinRef p)
    {
        switch (p.Kind)
        {
            case PinKind.GateIn:
            {
                var o = CellOrigin(p.Index);
                return new GridPt(o.X + InPins[p.Pin].X, o.Y + InPins[p.Pin].Y);
            }
            case PinKind.GateOut:
            {
                var o = CellOrigin(p.Index);
                return new GridPt(o.X + OutPin.X, o.Y + OutPin.Y);
            }
            case PinKind.LevelIn: return new GridPt(-MarginU, _inY[p.Index]);
            case PinKind.LevelOut: return new GridPt(Level.Cols * CellU + MarginU, _outY[p.Index]);
            default: return default;
        }
    }

    /// <summary>Where a wire starts/ends on the routing grid, and the direction it should travel there.</summary>
    (GridPt Pt, int Dir) Approach(PinRef p)
    {
        switch (p.Kind)
        {
            case PinKind.GateIn:
            {
                var o = CellOrigin(p.Index);
                var pin = InPins[p.Pin];
                return (new GridPt(o.X + pin.EX, o.Y + pin.EY), pin.Dir);
            }
            case PinKind.GateOut:
            {
                var o = CellOrigin(p.Index);
                return (new GridPt(o.X + OutPin.EX, o.Y + OutPin.EY), Router.PX);
            }
            default:
                return (PinUnit(p), Router.PX);
        }
    }

    Vector2 GateInPos(int g, int pin) => U(PinUnit(new PinRef(PinKind.GateIn, g, pin)));
    Vector2 GateOutPos(int g) => U(PinUnit(new PinRef(PinKind.GateOut, g)));

    RectF InTerm(int i)
    {
        var pin = U(PinUnit(new PinRef(PinKind.LevelIn, i)));
        return new RectF(pin.X - TermW, pin.Y - _termH / 2, TermW, _termH);
    }

    RectF OutTerm(int o)
    {
        var pin = U(PinUnit(new PinRef(PinKind.LevelOut, o)));
        return new RectF(pin.X, pin.Y - _termH / 2, TermW, _termH);
    }

    Vector2 PinPos(PinRef p) => p.Kind == PinKind.None ? Vector2.Zero : U(PinUnit(p));

    static PinRef SourcePin(Node n) => n.Kind == NodeKind.Gate
        ? new PinRef(PinKind.GateOut, n.Index)
        : new PinRef(PinKind.LevelIn, n.Index);

    Vector2 SourcePos(Node n) => PinPos(SourcePin(n));

    PinRef HitPin(Vector2 m, bool sources, bool sinks)
    {
        var best = PinRef.None;
        float bestD = MathF.Max(_pr + 5, 10);
        bestD *= bestD;

        void Try(PinRef p)
        {
            float d = Vector2.DistanceSquared(PinPos(p), m);
            if (d < bestD) { bestD = d; best = p; }
        }

        for (int g = 0; g < _c.Gates.Length; g++)
        {
            if (sinks) for (int p = 0; p < GateCell.PinCount; p++) Try(new PinRef(PinKind.GateIn, g, p));
            if (sources) Try(new PinRef(PinKind.GateOut, g));
        }
        if (sources) for (int i = 0; i < _c.Inputs.Length; i++) Try(new PinRef(PinKind.LevelIn, i));
        if (sinks) for (int o = 0; o < _c.OutputDrivers.Length; o++) Try(new PinRef(PinKind.LevelOut, o));

        if (best.Kind == PinKind.None)
        {
            // terminal boxes are generous targets too
            if (sources)
                for (int i = 0; i < _c.Inputs.Length; i++)
                    if (InTerm(i).Contains(m)) return new PinRef(PinKind.LevelIn, i);
            if (sinks)
                for (int o = 0; o < _c.OutputDrivers.Length; o++)
                    if (OutTerm(o).Contains(m)) return new PinRef(PinKind.LevelOut, o);
        }
        return best;
    }

    int GateAt(Vector2 m)
    {
        for (int g = 0; g < _c.Gates.Length; g++)
            if (GateBody(g).Contains(m)) return g;
        return -1;
    }

    // ------------------------------------------------------------------ wire routing

    int WiringKey()
    {
        var h = new HashCode();
        h.Add(_li);
        foreach (var g in _c.Gates)
            foreach (var d in g.Drivers)
                h.Add(d);
        foreach (var d in _c.OutputDrivers) h.Add(d);
        return h.ToHashCode();
    }

    void RouteWiresIfChanged()
    {
        int key = WiringKey();
        if (key == _routeKey) return;
        _routeKey = key;
        RouteWires();
    }

    void RouteWires()
    {
        _wires.Clear();
        _junctions.Clear();
        var router = new Router(_ux0, _uy0, _ux1, _uy1);

        for (int g = 0; g < _c.Gates.Length; g++)
        {
            var o = CellOrigin(g);
            for (int y = BodyLo; y <= BodyHi; y++)
                for (int x = BodyLo; x <= BodyHi; x++)
                    router.Block(o.X + x, o.Y + y);
            foreach (var pin in InPins) router.Reserve(o.X + pin.EX, o.Y + pin.EY);
            router.Reserve(o.X + OutPin.EX, o.Y + OutPin.EY);
        }
        for (int i = 0; i < _c.Inputs.Length; i++) { var p = PinUnit(new PinRef(PinKind.LevelIn, i)); router.Reserve(p.X, p.Y); }
        for (int o = 0; o < _c.OutputDrivers.Length; o++) { var p = PinUnit(new PinRef(PinKind.LevelOut, o)); router.Reserve(p.X, p.Y); }

        var connections = new List<(PinRef Sink, Node Src)>();
        for (int g = 0; g < _c.Gates.Length; g++)
            for (int p = 0; p < GateCell.PinCount; p++)
                if (!_c.Gates[g].Drivers[p].IsNone)
                    connections.Add((new PinRef(PinKind.GateIn, g, p), _c.Gates[g].Drivers[p]));
        for (int o = 0; o < _c.OutputDrivers.Length; o++)
            if (!_c.OutputDrivers[o].IsNone)
                connections.Add((new PinRef(PinKind.LevelOut, o), _c.OutputDrivers[o]));

        // nets with many sinks first; within a net, nearest sinks first so later ones can branch off
        var ordered = connections
            .GroupBy(c => c.Src)
            .OrderByDescending(gr => gr.Count())
            .SelectMany(gr => gr.OrderBy(c => Manhattan(PinUnit(SourcePin(c.Src)), PinUnit(c.Sink))));

        var netEdges = new Dictionary<Node, HashSet<(GridPt, GridPt)>>();
        foreach (var (sink, src) in ordered)
        {
            var srcPin = SourcePin(src);
            var (s, sDir) = Approach(srcPin);
            var (t, tDir) = Approach(sink);
            int netId = src.Kind == NodeKind.Gate ? src.Index : 100_000 + src.Index;
            var path = router.Route(netId, s, sDir, t, tDir) ?? StraightPath(s, t);

            var full = new List<GridPt>();
            var sp = PinUnit(srcPin);
            if (sp != s) full.Add(sp);
            full.AddRange(path);
            var tp = PinUnit(sink);
            if (tp != t) full.Add(tp);

            if (!netEdges.TryGetValue(src, out var edges)) netEdges[src] = edges = new HashSet<(GridPt, GridPt)>();
            for (int i = 0; i + 1 < full.Count; i++) edges.Add(Edge(full[i], full[i + 1]));

            _wires.Add(new Wire(sink, src, Simplify(full)));
        }

        // a node of a net touched by three or more segments is a branch point: mark it with a dot
        foreach (var (net, edges) in netEdges)
        {
            var degree = new Dictionary<GridPt, int>();
            foreach (var (a, b) in edges)
            {
                degree[a] = degree.GetValueOrDefault(a) + 1;
                degree[b] = degree.GetValueOrDefault(b) + 1;
            }
            foreach (var (p, d) in degree)
                if (d >= 3) _junctions.Add((p, net));
        }
    }

    static int Manhattan(GridPt a, GridPt b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

    static (GridPt, GridPt) Edge(GridPt a, GridPt b) =>
        a.X < b.X || (a.X == b.X && a.Y < b.Y) ? (a, b) : (b, a);

    /// <summary>Fallback when no route exists: an L shape in unit steps.</summary>
    static List<GridPt> StraightPath(GridPt s, GridPt t)
    {
        var path = new List<GridPt> { s };
        var p = s;
        while (p.X != t.X) { p = new GridPt(p.X + Math.Sign(t.X - p.X), p.Y); path.Add(p); }
        while (p.Y != t.Y) { p = new GridPt(p.X, p.Y + Math.Sign(t.Y - p.Y)); path.Add(p); }
        return path;
    }

    /// <summary>Keeps only the corner points of a unit-step path.</summary>
    static GridPt[] Simplify(List<GridPt> pts)
    {
        var result = new List<GridPt>();
        for (int i = 0; i < pts.Count; i++)
        {
            if (i > 0 && pts[i] == pts[i - 1]) continue;
            if (result.Count >= 2)
            {
                var a = result[^2];
                var b = result[^1];
                if ((a.X == b.X && b.X == pts[i].X) || (a.Y == b.Y && b.Y == pts[i].Y))
                {
                    result[^1] = pts[i];
                    continue;
                }
            }
            result.Add(pts[i]);
        }
        return result.ToArray();
    }

    Wire? WireAt(Vector2 m)
    {
        Wire? best = null;
        float bestD = 6;
        foreach (var w in _wires)
            for (int i = 0; i + 1 < w.Pts.Length; i++)
            {
                float d = DistToSegment(m, U(w.Pts[i]), U(w.Pts[i + 1]));
                if (d < bestD) { bestD = d; best = w; }
            }
        return best;
    }

    static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        float t = len2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    Node GetDriver(PinRef sink) => sink.Kind switch
    {
        PinKind.GateIn => _c.Gates[sink.Index].Drivers[sink.Pin],
        PinKind.LevelOut => _c.OutputDrivers[sink.Index],
        _ => Node.None,
    };

    void SetDriver(PinRef sink, Node n)
    {
        if (sink.Kind == PinKind.GateIn) _c.Gates[sink.Index].Drivers[sink.Pin] = n;
        else if (sink.Kind == PinKind.LevelOut) _c.OutputDrivers[sink.Index] = n;
        Changed();
    }

    string FuncName(int g)
    {
        var gate = _c.Gates[g];
        for (int p = GateCell.W; p <= GateCell.Z; p++)
            if (!gate.Drivers[p].IsNone) return "MUX";
        bool[] f = gate.Fixed;
        bool aWired = !gate.Drivers[GateCell.A].IsNone, bWired = !gate.Drivers[GateCell.B].IsNone;
        if (aWired == bWired)
        {
            int code = (f[GateCell.W] ? 8 : 0) | (f[GateCell.X] ? 4 : 0) | (f[GateCell.Y] ? 2 : 0) | (f[GateCell.Z] ? 1 : 0);
            return FuncNames[code];
        }
        // only one selector is wired: the other is a constant, so the gate is a function of one signal
        bool lo, hi; string v;
        if (aWired)
        {
            bool b = f[GateCell.B];
            lo = b ? f[GateCell.X] : f[GateCell.W];
            hi = b ? f[GateCell.Z] : f[GateCell.Y];
            v = "A";
        }
        else
        {
            bool a = f[GateCell.A];
            lo = a ? f[GateCell.Y] : f[GateCell.W];
            hi = a ? f[GateCell.Z] : f[GateCell.X];
            v = "B";
        }
        return (lo, hi) switch
        {
            (false, false) => "CONST 0",
            (true, true) => "CONST 1",
            (false, true) => "BUFFER " + v,
            _ => "NOT " + v,
        };
    }

    int MatchingRow()
    {
        var lv = Level;
        if (lv.Sequential) return _selectedRow;
        for (int r = 0; r < lv.Tests.Count; r++)
            if (lv.Tests[r].In.AsSpan().SequenceEqual(_c.Inputs)) return r;
        return -1;
    }

    // ================================================================== input

    void OnMouseDown(IMouse mouse, MouseButton button)
    {
        _mouse = mouse.Position;
        if (button == MouseButton.Left)
        {
            foreach (var (r, action) in _buttons)
                if (r.Contains(_mouse)) { action(); return; }
            if (_showLevels) { _showLevels = false; return; }

            if (_side.Contains(_mouse))
            {
                foreach (var (row, r) in _rowRects)
                    if (r.Contains(_mouse)) { SelectRow(row); return; }
                return;
            }

            _press = HitPin(_mouse, true, true);
            _pressPos = _mouse;
            _leftDown = true;
            _dragging = false;
            _detached = false;
        }
        else if (button == MouseButton.Right)
        {
            if (_dragging) { CancelDrag(); return; }
            if (_showLevels) { _showLevels = false; return; }
            RightClick(_mouse);
        }
    }

    void OnMouseMove(Vector2 p)
    {
        _mouse = p;
        if (_leftDown && !_dragging && Vector2.Distance(_mouse, _pressPos) > 5) BeginDrag();
    }

    void BeginDrag()
    {
        if (_press.Kind == PinKind.None) { _leftDown = false; return; }
        _dragging = true;
        if (_press.IsSource)
        {
            _dragSrc = _press.AsNode;
            _dragSink = PinRef.None;
        }
        else
        {
            var driver = GetDriver(_press);
            if (!driver.IsNone)
            {
                // pick up the existing wire by its end
                PushUndo();
                SetDriver(_press, Node.None);
                _detached = true;
                _dragSrc = driver;
                _dragSink = PinRef.None;
            }
            else
            {
                _dragSink = _press;
            }
        }
    }

    void CancelDrag()
    {
        if (_dragging && _detached && _undo.Count > 0) _undo.Pop().ApplyTo(_c);
        _dragging = false;
        _detached = false;
        _leftDown = false;
        _dragSink = PinRef.None;
    }

    void OnMouseUp(IMouse mouse, MouseButton button)
    {
        _mouse = mouse.Position;
        if (button != MouseButton.Left || !_leftDown) return;
        _leftDown = false;

        if (_dragging)
        {
            _dragging = false;
            if (_dragSink.Kind == PinKind.None)
            {
                var target = HitPin(_mouse, false, true);
                if (target.Kind != PinKind.None)
                {
                    if (!_detached) PushUndo();
                    SetDriver(target, _dragSrc);
                }
            }
            else
            {
                var target = HitPin(_mouse, true, false);
                if (target.Kind != PinKind.None)
                {
                    PushUndo();
                    SetDriver(_dragSink, target.AsNode);
                }
            }
            _detached = false;
            _dragSink = PinRef.None;
            return;
        }

        // a click without dragging
        if (_press.Kind == PinKind.GateIn && GetDriver(_press).IsNone)
        {
            PushUndo();
            var fixedPins = _c.Gates[_press.Index].Fixed;
            fixedPins[_press.Pin] = !fixedPins[_press.Pin];
            Changed();
        }
        else if (_press.Kind == PinKind.LevelIn)
        {
            _c.Inputs[_press.Index] = !_c.Inputs[_press.Index];
            _selectedRow = -1;
        }
    }

    void RightClick(Vector2 m)
    {
        var p = HitPin(m, true, true);
        if (p.IsSink && !GetDriver(p).IsNone)
        {
            PushUndo();
            SetDriver(p, Node.None);
            return;
        }
        if (p.IsSource)
        {
            var n = p.AsNode;
            if (_c.HasFanout(n))
            {
                PushUndo();
                _c.DisconnectAllFrom(n);
                Changed();
            }
            return;
        }
        if (WireAt(m) is { } w)
        {
            PushUndo();
            SetDriver(w.Sink, Node.None);
            return;
        }
        int g = GateAt(m);
        if (g >= 0)
        {
            PushUndo();
            _c.ClearGate(g);
            Changed();
        }
    }

    void OnScroll(float dy)
    {
        if (_side.Contains(_mouse)) _scroll -= dy * 3;
    }

    void OnKeyDown(IKeyboard kb, Key key, int scancode)
    {
        bool ctrl = kb.IsKeyPressed(Key.ControlLeft) || kb.IsKeyPressed(Key.ControlRight);
        switch (key)
        {
            case Key.Z when ctrl: Undo(); break;
            case Key.T:
            case Key.Enter: RunTests(); break;
            case Key.Space: _paused = !_paused; break;
            case Key.S when _paused: _c.Step(); _steps++; break;
            case Key.R: ResetSim(); break;
            case Key.Escape:
                if (_dragging) CancelDrag();
                else _showLevels = !_showLevels;
                break;
            case Key.L: _showLevels = !_showLevels; break;
            case Key.N:
            case Key.PageDown: LoadLevel(_li + 1); break;
            case Key.P:
            case Key.PageUp: LoadLevel(_li - 1); break;
            case Key.Number1: _speed = 0; break;
            case Key.Number2: _speed = 1; break;
            case Key.Number3: _speed = 2; break;
            case Key.Number4: _speed = 3; break;
        }
    }

    // ================================================================== drawing

    public void Render()
    {
        var size = _win.Size;
        if (size.X <= 0 || size.Y <= 0) return;
        _W = size.X;
        _H = size.Y;

        _b.Clear();
        _buttons.Clear();
        _rowRects.Clear();
        Layout();

        DrawBoard();
        DrawTopBar();
        DrawSidebar();
        DrawStatusBar();
        if (_showLevels)
        {
            _buttons.Clear();
            _rowRects.Clear();
            DrawLevelMenu();
        }
        DrawToast();

        var bg = Theme.Bg;
        _gfx.Draw(_b.Vertices, _b.Count, bg.R, bg.G, bg.B, _W, _H);
    }

    Color4 Signal(bool on) => on ? Theme.On : Theme.WireOff;

    void DrawBoard()
    {
        var lv = Level;
        _b.Rect(_board.X, _board.Y, _board.W, _board.H, Theme.Board);

        // faint dots at the cell corners give the board some structure
        for (int y = 0; y <= lv.Rows; y++)
            for (int x = 0; x <= lv.Cols; x++)
            {
                var p = U(x * CellU, y * CellU);
                _b.Circle(p.X, p.Y, 1.5f, Theme.PanelEdge, 6);
            }

        RouteWiresIfChanged();

        float thick = Math.Clamp(_u * 0.22f, 2f, 3.5f);
        Wire? hoverWire = !_dragging && !_showLevels && HitPin(_mouse, true, true).Kind == PinKind.None ? WireAt(_mouse) : null;
        // draw "off" wires first so lit ones are on top
        foreach (bool pass in new[] { false, true })
            foreach (var w in _wires)
            {
                bool on = _c.Value(w.Src);
                if (on != pass) continue;
                bool hovered = hoverWire is { } hw && hw.Sink == w.Sink;
                DrawPolyline(w.Pts, hovered ? thick + 1.5f : thick, hovered ? Theme.Warn : Signal(on));
            }
        foreach (var (p, net) in _junctions)
        {
            var c = U(p);
            _b.Circle(c.X, c.Y, thick * 1.7f, Signal(_c.Value(net)), 12);
        }

        for (int g = 0; g < _c.Gates.Length; g++) DrawGate(g);
        for (int i = 0; i < lv.Inputs.Length; i++) DrawInputTerminal(i);
        int match = MatchingRow();
        for (int o = 0; o < lv.Outputs.Length; o++) DrawOutputTerminal(o, match);

        // rubber band while dragging a new wire
        if (_dragging)
        {
            Vector2 a, b;
            if (_dragSink.Kind == PinKind.None) { a = SourcePos(_dragSrc); b = _mouse; }
            else { a = _mouse; b = PinPos(_dragSink); }
            float mid = (a.X + b.X) / 2;
            Span<Vector2> band = stackalloc Vector2[4] { a, new(mid, a.Y), new(mid, b.Y), b };
            _b.Polyline(band, thick, Theme.Accent.WithAlpha(0.85f));
        }

        // pins on top of everything
        var hoverPin = _showLevels ? PinRef.None : _dragging
            ? HitPin(_mouse, _dragSink.Kind != PinKind.None, _dragSink.Kind == PinKind.None)
            : HitPin(_mouse, true, true);
        for (int g = 0; g < _c.Gates.Length; g++)
        {
            for (int p = 0; p < GateCell.PinCount; p++)
            {
                var gate = _c.Gates[g];
                DrawPin(GateInPos(g, p), _c.PinValue(g, p), !gate.Drivers[p].IsNone, hoverPin == new PinRef(PinKind.GateIn, g, p));
            }
            DrawPin(GateOutPos(g), _c.Gates[g].Output, true, hoverPin == new PinRef(PinKind.GateOut, g));
        }
        for (int i = 0; i < lv.Inputs.Length; i++)
            DrawPin(PinPos(new PinRef(PinKind.LevelIn, i)), _c.Inputs[i], true, hoverPin == new PinRef(PinKind.LevelIn, i));
        for (int o = 0; o < lv.Outputs.Length; o++)
            DrawPin(PinPos(new PinRef(PinKind.LevelOut, o)), _c.OutputValue(o), !_c.OutputDrivers[o].IsNone,
                hoverPin == new PinRef(PinKind.LevelOut, o));
    }

    Vector2[] _polyScratch = new Vector2[64];

    void DrawPolyline(GridPt[] pts, float thickness, Color4 color)
    {
        if (_polyScratch.Length < pts.Length) _polyScratch = new Vector2[pts.Length * 2];
        for (int i = 0; i < pts.Length; i++) _polyScratch[i] = U(pts[i]);
        _b.Polyline(_polyScratch.AsSpan(0, pts.Length), thickness, color);
    }

    /// <summary>Wired pins are solid; an unwired pin is a ring showing its fixed value (green = 1, grey = 0).</summary>
    void DrawPin(Vector2 p, bool on, bool solid, bool hover)
    {
        if (hover) _b.Circle(p.X, p.Y, _pr + 5, Theme.Accent.WithAlpha(0.35f));
        if (solid)
        {
            _b.Circle(p.X, p.Y, _pr, on ? Theme.On : Theme.PinOff);
        }
        else
        {
            _b.Circle(p.X, p.Y, _pr, Theme.Board);
            _b.Ring(p.X, p.Y, _pr, MathF.Max(1.5f, _pr * 0.4f), on ? Theme.On : Theme.PinOff);
        }
    }

    void DrawGate(int g)
    {
        var r = GateBody(g);
        var gate = _c.Gates[g];
        bool used = _c.IsUsed(g);
        bool active = used || _c.HasAnyInputWire(g);
        float radius = _u * 0.7f;

        _b.RoundRect(r.X, r.Y, r.W, r.H, radius, active ? Theme.GateBody : Theme.GateIdle);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, radius, 2, gate.Output ? Theme.On : (used ? Theme.GateEdge : Theme.PanelEdge));

        // the path the signal takes through the gate: the data pin selected by A,B -> output
        var o = CellOrigin(g);
        var pin = InPins[GateCell.W + gate.Selected];
        int midY = o.Y + OutPin.Y;
        Span<Vector2> path = stackalloc Vector2[3]
        {
            U(o.X + pin.X, o.Y + pin.Y),
            U(o.X + pin.X, midY),
            U(o.X + OutPin.X, midY),
        };
        bool pathOn = _c.PinValue(g, GateCell.W + gate.Selected);
        _b.Polyline(path, MathF.Max(1.5f, _u * 0.16f), pathOn ? Theme.On : (active ? Theme.WireOff : Theme.PanelEdge));
    }

    void DrawInputTerminal(int i)
    {
        var r = InTerm(i);
        bool on = _c.Inputs[i];
        bool hover = r.Contains(_mouse) && !_dragging && !_showLevels;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 2, on ? Theme.On : Theme.PanelEdge);
        _b.Text(Level.Inputs[i], r.X + 10, r.Center.Y - 7, 2, Theme.Accent);
        string v = on ? "1" : "0";
        _b.Text(v, r.Right - 26, r.Center.Y - 7, 2, on ? Theme.On : Theme.Dim);
    }

    void DrawOutputTerminal(int o, int matchRow)
    {
        var r = OutTerm(o);
        bool value = _c.OutputValue(o);
        bool? want = matchRow >= 0 && matchRow < Level.Tests.Count ? Level.Tests[matchRow].Out[o] : null;
        var edge = want is null ? (value ? Theme.On : Theme.PanelEdge) : (want == value ? Theme.Pass : Theme.Fail);
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 2, edge);
        _b.Text(value ? "1" : "0", r.X + 14, r.Center.Y - 7, 2, value ? Theme.On : Theme.Dim);
        string name = Level.Outputs[o];
        _b.Text(name, r.Right - 10 - Batch2D.TextWidth(name, 2), r.Center.Y - 7, 2, Theme.Warn);
        if (want is { } w)
            _b.Text("WANT " + (w ? "1" : "0"), r.X, r.Bottom + 4, 1.5f, w == value ? Theme.Pass : Theme.Fail);
    }

    bool Button(RectF r, string label, Action action, bool primary = false, bool enabled = true, float scale = 2)
    {
        bool hover = enabled && r.Contains(_mouse);
        var bg = !enabled ? Theme.ButtonDisabled
            : primary ? (hover ? Theme.AccentHi : Theme.Accent)
            : hover ? Theme.ButtonHi : Theme.Button;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, bg);
        _b.TextCentered(label, r.Center.X, r.Center.Y, scale, primary ? Theme.Bg : enabled ? Theme.Text : Theme.Dim);
        if (enabled) _buttons.Add((r, action));
        return hover;
    }

    void DrawTopBar()
    {
        _b.Rect(0, 0, _W, TopH, Theme.Panel);
        _b.Rect(0, TopH - 1, _W, 1, Theme.PanelEdge);
        _b.Text("GATE", 20, (TopH - 28) / 2, 4, Theme.Accent);

        var lv = Level;
        string title = $"{_li + 1}/{_levels.Count}  {lv.Name}";
        _b.Text(title, 150, (TopH - 21) / 2, 3, Theme.Text);
        float tx = 150 + Batch2D.TextWidth(title, 3) + 16;
        if (_save.Best.TryGetValue(lv.Id, out int best))
            _b.Text($"SOLVED ({best})", tx, (TopH - 14) / 2, 2, Theme.Pass);

        // right-aligned buttons, laid out right to left
        var items = new List<(string Label, Action Action, bool Enabled)>
        {
            ("LEVELS", () => _showLevels = true, true),
            ("<", () => LoadLevel(_li - 1), _li > 0),
            (">", () => LoadLevel(_li + 1), _li < _levels.Count - 1),
            ("UNDO", Undo, _undo.Count > 0),
            ("CLEAR", ClearBoard, true),
            ("RESET", ResetSim, true),
            (_paused ? "PLAY" : "PAUSE", () => _paused = !_paused, true),
            ("STEP", () => { _c.Step(); _steps++; }, _paused),
            ($"SPEED {Speeds[_speed]}/S", () => _speed = (_speed + 1) % Speeds.Length, true),
        };
        float x = _W - 16;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var (label, action, enabled) = items[i];
            float w = Batch2D.TextWidth(label, 2) + 26;
            x -= w;
            Button(new RectF(x, 12, w, TopH - 24), label, action, enabled: enabled);
            x -= 8;
        }
    }

    void DrawSidebar()
    {
        var lv = Level;
        _b.Rect(_side.X, _side.Y, _side.W, _side.H, Theme.Panel);
        _b.Rect(_side.X, _side.Y, 1, _side.H, Theme.PanelEdge);

        float x = _side.X + 18, w = _side.W - 36, y = _side.Y + 16;
        foreach (var line in Batch2D.Wrap(lv.Description, w, 2))
        {
            _b.Text(line, x, y, 2, Theme.Dim2);
            y += 18;
        }
        y += 10;

        int used = _c.UsedCount();
        _b.Text($"GATES USED: {used}", x, y, 2, Theme.Text);
        if (lv.Tests.Count > 0)
        {
            string par = $"PAR: {lv.Par}";
            _b.Text(par, x + w - Batch2D.TextWidth(par, 2), y, 2, used <= lv.Par ? Theme.Pass : Theme.Warn);
        }
        y += 20;
        if (_save.Best.TryGetValue(lv.Id, out int best))
        {
            _b.Text($"BEST: {best}", x, y, 2, Theme.Pass);
            y += 20;
        }
        y += 8;

        if (lv.Tests.Count == 0)
        {
            foreach (var line in Batch2D.Wrap("Free play: inputs can be toggled by clicking them. Use PAUSE and STEP to watch signals move one gate at a time.", w, 2))
            {
                _b.Text(line, x, y, 2, Theme.Dim);
                y += 18;
            }
            return;
        }

        Button(new RectF(x, y, w, 38), "RUN TESTS  (T)", RunTests, primary: true);
        y += 48;

        int pass = 0, fail = 0;
        foreach (var r in _results)
        {
            if (r == RowResult.Pass) pass++;
            else if (r != RowResult.Pending) fail++;
        }
        if (pass + fail == 0)
            _b.Text("Not tested yet", x, y, 2, Theme.Dim);
        else if (fail == 0)
            _b.Text($"ALL {pass} TESTS PASS!", x, y, 2, Theme.Pass);
        else
            _b.Text($"{pass} PASS, {fail} FAIL", x, y, 2, Theme.Fail);
        y += 26;

        if (_solvedNow && _li < _levels.Count - 1)
        {
            Button(new RectF(x, y, w, 36), "NEXT LEVEL  >", () => LoadLevel(_li + 1), primary: true);
            y += 46;
        }

        DrawTruthTable(x, y, w, _side.Bottom - 10 - y);
    }

    void DrawTruthTable(float x, float y, float w, float h)
    {
        var lv = Level;
        const float s = 2, rowH = 20;
        if (h < rowH * 3) return;

        var cols = new List<(string Name, float X, float W, bool IsOut)>();
        float cx = x + (lv.Sequential ? 30 : 0);
        foreach (var name in lv.Inputs)
        {
            float cw = MathF.Max(Batch2D.TextWidth(name, s), 12) + 12;
            cols.Add((name, cx, cw, false));
            cx += cw;
        }
        float sepX = cx + 2;
        cx += 14;
        foreach (var name in lv.Outputs)
        {
            float cw = MathF.Max(Batch2D.TextWidth(name, s), 12) + 12;
            cols.Add((name, cx, cw, true));
            cx += cw;
        }
        float resultX = cx + 8;

        if (lv.Sequential) _b.Text("#", x, y, s, Theme.Dim);
        foreach (var col in cols)
            _b.Text(col.Name, col.X, y, s, col.IsOut ? Theme.Warn : Theme.Accent);
        y += rowH;
        _b.Rect(x - 6, y - 5, w + 12, 1, Theme.PanelEdge);

        int n = lv.Tests.Count;
        int visible = Math.Max(1, (int)((h - rowH - 22) / rowH));
        int maxScroll = Math.Max(0, n - visible);
        _scroll = Math.Clamp(_scroll, 0, maxScroll);
        int first = (int)_scroll;
        int last = Math.Min(n, first + visible);
        int match = MatchingRow();

        for (int r = first; r < last; r++)
        {
            var row = lv.Tests[r];
            var rect = new RectF(x - 6, y - 3, w + 12, rowH);
            if (r == match) _b.Rect(rect.X, rect.Y, rect.W, rect.H, Theme.RowHi);
            else if (rect.Contains(_mouse) && !_showLevels) _b.Rect(rect.X, rect.Y, rect.W, rect.H, Theme.RowHover);
            _rowRects.Add((r, rect));

            if (lv.Sequential) _b.Text((r + 1).ToString(), x, y, s, Theme.Dim);
            int ii = 0, oi = 0;
            foreach (var col in cols)
            {
                bool v = col.IsOut ? row.Out[oi++] : row.In[ii++];
                float dx = col.X + (Batch2D.TextWidth(col.Name, s) - Batch2D.TextWidth("0", s)) / 2;
                _b.Text(v ? "1" : "0", dx, y, s, v ? Theme.Text : Theme.Dim);
            }
            _b.Rect(sepX, y - 3, 1, rowH, Theme.PanelEdge);

            var res = r < _results.Length ? _results[r] : RowResult.Pending;
            var dot = res switch
            {
                RowResult.Pass => Theme.Pass,
                RowResult.Fail => Theme.Fail,
                RowResult.Unstable => Theme.Warn,
                _ => Theme.PanelEdge,
            };
            _b.Circle(resultX + 5, y + 6, 5, dot, 14);
            if (res == RowResult.Unstable) _b.Text("OSCILLATES", resultX + 16, y, 1.5f, Theme.Warn);
            else if (res == RowResult.Fail) _b.Text("WRONG", resultX + 16, y, 1.5f, Theme.Fail);
            y += rowH;
        }

        y += 4;
        string footer = lv.Sequential
            ? "Tests run top to bottom without reset."
            : "Click a row to load its inputs.";
        if (maxScroll > 0) footer = $"ROWS {first + 1}-{last} OF {n} (SCROLL)";
        _b.Text(footer, x, y, 1.5f, Theme.Dim);
    }

    void DrawStatusBar()
    {
        float y = _H - BottomH;
        _b.Rect(0, y, _W, BottomH, Theme.Panel);
        _b.Rect(0, y, _W, 1, Theme.PanelEdge);

        string right = (_paused ? "PAUSED" : $"{Speeds[_speed]} STEPS/S") + $"   STEP {_steps}";
        float rw = Batch2D.TextWidth(right, 2);
        _b.Text(right, _W - rw - 16, y + 9, 2, _paused ? Theme.Warn : Theme.Dim);

        string hint = Hint();
        float avail = _W - rw - 60;
        float s = Batch2D.TextWidth(hint, 2) <= avail ? 2 : 1.5f;
        _b.Text(hint, 16, y + (BottomH - 7 * s) / 2, s, Theme.Dim2);
    }

    string Hint()
    {
        if (_showLevels) return "Pick a level. Esc closes this menu.";
        if (_dragging)
            return _dragSink.Kind == PinKind.None
                ? "Drop on a gate input (A,B,W,X,Y,Z) or an output terminal. Esc or right-click cancels."
                : "Drop on a gate output or an input terminal. Esc or right-click cancels.";

        var p = HitPin(_mouse, true, true);
        switch (p.Kind)
        {
            case PinKind.GateIn:
                return GetDriver(p).IsNone
                    ? $"Pin {PinNames[p.Pin]} ({PinWhere[p.Pin]}) is unwired, fixed at {(_c.Gates[p.Index].Fixed[p.Pin] ? 1 : 0)}. Click to toggle, drag to wire."
                    : $"Pin {PinNames[p.Pin]} ({PinWhere[p.Pin]}) is wired. Drag to move the wire, right-click to remove it.";
            case PinKind.GateOut:
                return "Gate output. Drag onto inputs to connect. Right-click removes all its wires.";
            case PinKind.LevelIn:
                return $"Input {Level.Inputs[p.Index]} = {(_c.Inputs[p.Index] ? 1 : 0)}. Click to toggle, drag to wire.";
            case PinKind.LevelOut:
                return $"Output {Level.Outputs[p.Index]}. Drag a gate output here. Right-click disconnects.";
        }

        int g = GateAt(_mouse);
        if (g >= 0)
        {
            bool a = _c.PinValue(g, GateCell.A), b = _c.PinValue(g, GateCell.B);
            int sel = Circuit.SelectIndex(a, b);
            return $"{FuncName(g)}: A={(a ? 1 : 0)} B={(b ? 1 : 0)} selects {PinNames[2 + sel]}, output {(_c.Gates[g].Output ? 1 : 0)}. Right-click clears the gate.";
        }
        if (WireAt(_mouse) is not null) return "Right-click to delete this wire.";
        return "Drag from outputs to inputs to wire. Click unwired pins to toggle. T test, Space pause, Ctrl+Z undo, Esc levels.";
    }

    void DrawLevelMenu()
    {
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.65f));
        const float bw = 250, bh = 66, gap = 12;
        int cols = Math.Clamp((int)((_W - 80 + gap) / (bw + gap)), 1, 4);
        int rows = (_levels.Count + cols - 1) / cols;
        float pw = cols * bw + (cols - 1) * gap + 48;
        float ph = rows * (bh + gap) - gap + 110;
        float px = (_W - pw) / 2, py = MathF.Max(10, (_H - ph) / 2);

        _b.RoundRect(px, py, pw, ph, 12, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 12, 2, Theme.PanelEdge);
        _b.Text("SELECT LEVEL", px + 24, py + 22, 3, Theme.Text);
        Button(new RectF(px + pw - 24 - 44, py + 16, 44, 34), "X", () => _showLevels = false);

        for (int i = 0; i < _levels.Count; i++)
        {
            var lv = _levels[i];
            var r = new RectF(px + 24 + i % cols * (bw + gap), py + 70 + i / cols * (bh + gap), bw, bh);
            bool hover = r.Contains(_mouse);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 8, hover ? Theme.ButtonHi : Theme.Button);
            if (i == _li) _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 8, 2, Theme.Accent);
            _b.Text($"{i + 1}. {lv.Name}", r.X + 14, r.Y + 14, 2, Theme.Text);
            string status;
            Color4 color;
            if (_save.Best.TryGetValue(lv.Id, out int best))
            {
                status = lv.Tests.Count == 0 ? "" : $"SOLVED - {best} GATE{(best == 1 ? "" : "S")}";
                color = best <= lv.Par ? Theme.Pass : Theme.Warn;
            }
            else
            {
                status = lv.Tests.Count == 0 ? "FREE PLAY" : $"PAR {lv.Par}";
                color = Theme.Dim;
            }
            _b.Text(status, r.X + 14, r.Y + 40, 2, color);
            int index = i;
            _buttons.Add((r, () => { _showLevels = false; LoadLevel(index); }));
        }
    }

    void DrawToast()
    {
        if (_toastT <= 0 || _toast.Length == 0) return;
        float a = (float)Math.Min(1, _toastT * 2);
        float w = Batch2D.TextWidth(_toast, 2) + 40, h = 40;
        float x = _board.X + (_board.W - w) / 2, y = _board.Y + 14;
        _b.RoundRect(x, y, w, h, 8, Theme.Panel.WithAlpha(0.95f * a));
        _b.RoundRectOutline(x, y, w, h, 8, 2, _toastColor.WithAlpha(a));
        _b.TextCentered(_toast, x + w / 2, y + h / 2, 2, _toastColor.WithAlpha(a));
    }
}
