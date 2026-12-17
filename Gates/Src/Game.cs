using System.Numerics;
using Gate.Rendering;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Gates;

static class Theme
{
    public static readonly Color4 Bg = Color4.Hex(0x0E1016);
    public static readonly Color4 Board = Color4.Hex(0x161B25);
    public static readonly Color4 Hole = Color4.Hex(0x1B2130);
    public static readonly Color4 Panel = Color4.Hex(0x1A1F2A);
    public static readonly Color4 PanelEdge = Color4.Hex(0x2B3242);
    public static readonly Color4 GateBody = Color4.Hex(0x2A3245);
    public static readonly Color4 GateEdge = Color4.Hex(0x56627D);
    public static readonly Color4 Text = Color4.Hex(0xE5E9F0);
    public static readonly Color4 Dim = Color4.Hex(0x6F7A8F);
    public static readonly Color4 Dim2 = Color4.Hex(0xA3ACBF);
    public static readonly Color4 Accent = Color4.Hex(0x7AA2F7);
    public static readonly Color4 AccentHi = Color4.Hex(0x9BB9FA);
    public static readonly Color4 On = Color4.Hex(0x4ADE80);
    public static readonly Color4 WireOff = Color4.Hex(0x4A5570);
    public static readonly Color4 PinOff = Color4.Hex(0x3A4459);
    public static readonly Color4 Pass = Color4.Hex(0x4ADE80);
    public static readonly Color4 Fail = Color4.Hex(0xF87171);
    public static readonly Color4 Warn = Color4.Hex(0xFBBF24);
    public static readonly Color4 RowHi = Color4.Hex(0x26304A);
    public static readonly Color4 RowHover = Color4.Hex(0x212838);
    public static readonly Color4 Button = Color4.Hex(0x283044);
    public static readonly Color4 ButtonHi = Color4.Hex(0x35405A);
    public static readonly Color4 ButtonSel = Color4.Hex(0x3B5190);
}

readonly record struct RectF(float X, float Y, float W, float H)
{
    public bool Contains(Vector2 p) => p.X >= X && p.X < X + W && p.Y >= Y && p.Y < Y + H;
}

enum Tool { Wire, Cross, Gate, Erase, In, Out, Clock }

public sealed class Game
{
    const float TopH = 56, SideW = 380, BottomH = 36;
    static readonly string[] ToolNames = ["WIRE", "CROSS", "GATE", "ERASE", "IN", "OUT", "CLOCK"];
    static readonly float[] Speeds = [1, 2, 5, 10, 30, 60, 240, 1000];

    readonly IWindow _win;
    readonly VulkanRenderer _gfx;
    readonly Batch2D _b = new();
    IKeyboard? _kb;
    float _W, _H;

    readonly SaveData _save = SaveData.Load();
    readonly List<Level> _levels = Levels.All();
    readonly Level _sandbox = Levels.Sandbox();
    int _li;                                  // level index, -1 = sandbox
    Level Level => _li < 0 ? _sandbox : _levels[_li];

    Board _board = null!;
    Board.Compiled _comp = null!;
    Simulator _sim = null!;
    bool _dirty = true;
    bool[] _inputs = [];
    int _outputCount;
    RowResult[]? _results;
    int _selRow = -1;

    Tool _tool = Tool.Wire;
    int _rot;
    int _speedIdx = 5;
    bool _paused;
    double _simAcc;

    Vector2 _cam;
    float _zoom = 40;

    Vector2 _mouse;
    bool _painting, _erasing, _panning;
    Hex _lastHex, _pressHex;
    bool _dragged;
    Dictionary<Hex, Cell>? _strokeSnap;
    bool _strokeChanged;
    readonly Stack<Dictionary<Hex, Cell>> _undo = new(), _redo = new();

    readonly List<(RectF R, Action A)> _buttons = new();
    readonly List<(RectF R, int Row)> _rowRects = new();
    bool _showLevels;
    bool _onMenu = true;                      // the title screen, shown on start and by M / MENU
    int _menuSel;                             // the highlighted menu choice (arrow keys, hover)
    readonly List<(RectF R, Action A)> _menuItems = new();
    double _time;                             // seconds since start, for the title screen's animation
    string _toast = "";
    double _toastT;
    Color4 _toastColor = Theme.Text;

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
            _kb ??= kb;
            kb.KeyDown += OnKeyDown;
        }
        int start = _save.Current == "sandbox" ? -1 : Math.Max(0, _levels.FindIndex(l => l.Id == _save.Current));
        if (_save.Current == "") start = Math.Max(0, _levels.FindIndex(l => !_save.For(l.Id).Solved));
        LoadLevel(start);
    }

    // ------------------------------------------------------------------ level state

    void LoadLevel(int li)
    {
        _li = li;
        _board = Level.NewBoard();
        SaveData.LoadInto(_save.For(Level.Id), _board);
        _undo.Clear();
        _redo.Clear();
        _results = null;
        _selRow = -1;
        _inputs = new bool[Level.Inputs.Length];
        _save.Current = Level.Id;
        if (!Level.Sandbox && _tool is Tool.In or Tool.Out or Tool.Clock) _tool = Tool.Wire;
        _dirty = true;
        _layoutValid = false;
        FitView();
    }

    void SaveBoard()
    {
        SaveData.Store(_save.For(Level.Id), _board);
        _save.Write();
    }

    public void SaveAll() => SaveBoard();

    void Recompile()
    {
        int nIn = Level.Inputs.Length, nOut = Level.Outputs.Length;
        if (Level.Sandbox)
        {
            nIn = _board.Cells.Values.Where(c => c.Kind == CellKind.In).Select(c => c.Index + 1).DefaultIfEmpty(0).Max();
            nOut = _board.Cells.Values.Where(c => c.Kind == CellKind.Out).Select(c => c.Index + 1).DefaultIfEmpty(0).Max();
        }
        if (_inputs.Length != nIn)
        {
            var old = _inputs;
            _inputs = new bool[nIn];
            Array.Copy(old, _inputs, Math.Min(old.Length, nIn));
        }
        _outputCount = nOut;
        _comp = _board.Compile(nIn, nOut);
        _sim = new Simulator(_comp.Netlist);
        _dirty = false;
    }

    void Changed()
    {
        _dirty = true;
        _results = null;
    }

    void PushUndo(Dictionary<Hex, Cell> snap)
    {
        _undo.Push(snap);
        _redo.Clear();
        Changed();
        SaveBoard();
    }

    void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(_board.Snapshot());
        _board.Restore(_undo.Pop());
        Changed();
        SaveBoard();
    }

    void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(_board.Snapshot());
        _board.Restore(_redo.Pop());
        Changed();
        SaveBoard();
    }

    void ClearBoard()
    {
        var snap = _board.Snapshot();
        foreach (var h in _board.Cells.Where(kv => !kv.Value.Locked).Select(kv => kv.Key).ToList()) _board.Remove(h);
        foreach (var h in _board.Cells.Keys.ToList()) _board.Cells[h] = _board.Cells[h] with { Links = 0 };
        PushUndo(snap);
        Toast("Board cleared (Ctrl+Z to undo).", Theme.Dim2);
    }

    void RunTests()
    {
        if (Level.Sandbox) return;
        if (_dirty) Recompile();
        _results = Verifier.Run(_comp.Netlist, Level, out int failures);
        int gates = _board.GateCount;
        if (failures == 0)
        {
            var s = _save.For(Level.Id);
            bool first = !s.Solved;
            s.Solved = true;
            if (s.Best == 0 || gates < s.Best) s.Best = gates;
            SaveBoard();
            Toast(first ? $"SOLVED with {gates} gate{(gates == 1 ? "" : "s")}! (par {Level.Par})" : $"All rows pass: {gates} gates (best {s.Best}, par {Level.Par}).", Theme.Pass);
        }
        else Toast($"{failures} of {_results.Length} rows fail.", Theme.Fail);
    }

    void Toast(string s, Color4 c)
    {
        _toast = s;
        _toastT = 3.5;
        _toastColor = c;
    }

    // ------------------------------------------------------------------ view

    RectF Area => new(SideW, TopH, _W - SideW, _H - TopH - BottomH);
    bool _layoutValid;

    Vector2 ToScreen(Vector2 boardPt)
    {
        var a = Area;
        return new Vector2(a.X + a.W / 2, a.Y + a.H / 2) + (boardPt - _cam) * _zoom;
    }

    Vector2 ToBoard(Vector2 screen)
    {
        var a = Area;
        return (screen - new Vector2(a.X + a.W / 2, a.Y + a.H / 2)) / _zoom + _cam;
    }

    void FitView()
    {
        if (_W <= 0) return;
        IEnumerable<Hex> hexes = Level.Sandbox ? _board.Cells.Keys : _board.AllHexes();
        if (!hexes.Any()) { _cam = Vector2.Zero; _zoom = 40; _layoutValid = true; return; }
        var pts = hexes.Select(h => h.Center).ToList();
        var min = new Vector2(pts.Min(p => p.X) - 1.2f, pts.Min(p => p.Y) - 1.2f);
        var max = new Vector2(pts.Max(p => p.X) + 1.2f, pts.Max(p => p.Y) + 1.2f);
        if (Level.Sandbox) { min -= new Vector2(4); max += new Vector2(4); }
        _cam = (min + max) / 2;
        var a = Area;
        _zoom = Math.Clamp(MathF.Min(a.W / (max.X - min.X), a.H / (max.Y - min.Y)), 10, 90);
        _layoutValid = true;
    }

    bool OverBoard(out Hex h)
    {
        h = Hex.FromPoint(ToBoard(_mouse));
        return Area.Contains(_mouse) && !_showLevels && !_onMenu;
    }

    // ------------------------------------------------------------------ editing

    bool CanPlace(Hex h) => _board.InBounds(h) && _board.Get(h) is not { Locked: true };

    void SetCell(Hex h, Cell? c)
    {
        if (!CanPlace(h)) return;
        var old = _board.Get(h);
        if (old == c) return;
        if (c is null) _board.Remove(h);
        else _board.Cells[h] = c with { Links = old?.Links ?? 0 };    // a gate or crossing dropped on a wire keeps its links
        _strokeChanged = true;
        Changed();
    }

    void BeginStroke()
    {
        _strokeSnap = _board.Snapshot();
        _strokeChanged = false;
    }

    void EndStroke()
    {
        if (_strokeSnap is not null && _strokeChanged) PushUndo(_strokeSnap);
        _strokeSnap = null;
        _strokeChanged = false;
    }

    /// <summary>
    /// Erases a hex, or paints a wire on it (if it's empty) and links it to the hex the drag came from.
    /// Only the hexes a drag passes through are linked, one after the other.
    /// </summary>
    void PaintAt(Hex h, Hex? from)
    {
        if (_erasing) { SetCell(h, null); return; }
        if (_board.Get(h) is null) SetCell(h, new Cell(CellKind.Wire));
        if (from is { } f && Board.SideTo(f, h) is int side and >= 0 && _board.Get(f) is not null && _board.Get(h) is not null
            && !_board.Connects(f, side))
        {
            _board.SetLink(f, side, true);
            _strokeChanged = true;
            Changed();
        }
    }

    /// <summary>Paints every hex on the straight line between two hexes, so a fast drag leaves no gaps.</summary>
    void PaintLine(Hex from, Hex to)
    {
        var a = from.Center;
        var b = to.Center;
        int n = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / 0.4f));
        var prev = from;
        for (int i = 1; i <= n; i++)
        {
            var h = Hex.FromPoint(Vector2.Lerp(a, b, (float)i / n));
            if (h == prev) continue;
            PaintAt(h, prev);
            prev = h;
        }
    }

    int NextIndex(CellKind kind)
    {
        var used = _board.Cells.Values.Where(c => c.Kind == kind).Select(c => c.Index).ToHashSet();
        int i = 0;
        while (used.Contains(i)) i++;
        return i;
    }

    void ClickTool(Hex h)
    {
        var c = _board.Get(h);
        BeginStroke();
        switch (_tool)
        {
            case Tool.Cross:
                if (c is null || c.Kind == CellKind.Wire) SetCell(h, new Cell(CellKind.Cross));
                else if (c.Kind == CellKind.Cross) SetCell(h, new Cell(CellKind.Wire));
                break;
            case Tool.Gate:
                if (c?.Kind == CellKind.Gate) SetCell(h, c with { Rot = (c.Rot + 1) % 6 });
                else if (c is null || c.Kind is CellKind.Wire or CellKind.Cross) SetCell(h, new Cell(CellKind.Gate, _rot));
                break;
            case Tool.In or Tool.Out:
                var kind = _tool == Tool.In ? CellKind.In : CellKind.Out;
                if (c is null || c.Kind is CellKind.Wire or CellKind.Cross) SetCell(h, new Cell(kind, Index: NextIndex(kind)));
                break;
            case Tool.Clock:
                if (c is null || c.Kind is CellKind.Wire or CellKind.Cross) SetCell(h, new Cell(CellKind.Clock, Index: ClockRate.Default));
                break;
        }
        EndStroke();
    }

    void Rotate(int by)
    {
        if (OverBoard(out var h) && _board.Get(h) is { Kind: CellKind.Gate, Locked: false } g)
        {
            BeginStroke();
            SetCell(h, g with { Rot = ((g.Rot + by) % 6 + 6) % 6 });
            EndStroke();
        }
        else _rot = ((_rot + by) % 6 + 6) % 6;
    }

    // ------------------------------------------------------------------ input

    bool Down(Key k) => _kb?.IsKeyPressed(k) == true;
    bool Ctrl => Down(Key.ControlLeft) || Down(Key.ControlRight);
    bool Shift => Down(Key.ShiftLeft) || Down(Key.ShiftRight);

    void OnMouseDown(IMouse mouse, MouseButton button)
    {
        _mouse = mouse.Position;
        if (button == MouseButton.Left)
        {
            foreach (var (r, a) in _buttons)
                if (r.Contains(_mouse)) { a(); return; }
            if (_onMenu) return;
            if (_showLevels) { _showLevels = false; return; }
            foreach (var (r, row) in _rowRects)
                if (r.Contains(_mouse))
                {
                    _selRow = row;
                    _inputs = (bool[])Level.Tests[row].In.Clone();
                    _sim.Reset();
                    return;
                }
        }
        if (button == MouseButton.Middle) { _panning = true; return; }
        if (!OverBoard(out var h)) return;

        if (button == MouseButton.Right)
        {
            _erasing = true;
            _lastHex = h;
            BeginStroke();
            PaintAt(h, null);
            return;
        }
        if (button != MouseButton.Left) return;

        _pressHex = h;
        _dragged = false;
        if (_board.Get(h) is { Kind: CellKind.In or CellKind.Clock } && _tool != Tool.Erase)
        {
            // a click toggles the input (or changes the clock's rate); a drag paints a wire out of it
            _painting = true;
            _lastHex = h;
            BeginStroke();
            return;
        }
        switch (_tool)
        {
            case Tool.Wire:
                _painting = true;
                _lastHex = h;
                BeginStroke();
                PaintAt(h, null);
                break;
            case Tool.Erase:
                _erasing = true;
                _lastHex = h;
                BeginStroke();
                PaintAt(h, null);
                break;
            default:
                ClickTool(h);
                break;
        }
    }

    void OnMouseMove(Vector2 p)
    {
        var d = p - _mouse;
        _mouse = p;
        if (_onMenu)
        {
            // the pointer takes the highlight when it moves onto a choice; the arrow keys move it otherwise
            int i = _menuItems.FindIndex(m => m.R.Contains(p));
            if (i >= 0) _menuSel = i;
            return;
        }
        if (_panning) { _cam -= d / _zoom; return; }
        if (_painting || _erasing)
        {
            var h = Hex.FromPoint(ToBoard(p));
            if (h != _lastHex)
            {
                _dragged = true;
                PaintLine(_lastHex, h);
                _lastHex = h;
            }
        }
    }

    void OnMouseUp(IMouse mouse, MouseButton button)
    {
        if (button == MouseButton.Middle) _panning = false;
        if ((button == MouseButton.Left && _painting) || (button == MouseButton.Right && _erasing) || (button == MouseButton.Left && _erasing && _tool == Tool.Erase))
        {
            if (button == MouseButton.Left && _painting && !_dragged && _board.Get(_pressHex) is { Kind: CellKind.In } input)
            {
                if (input.Index < _inputs.Length) _inputs[input.Index] = !_inputs[input.Index];
                _selRow = -1;
            }
            // a click on a clock makes it slower, a shift-click faster, wrapping round
            if (button == MouseButton.Left && _painting && !_dragged && _board.Get(_pressHex) is { Kind: CellKind.Clock, Locked: false } clock)
                SetCell(_pressHex, clock with { Index = (clock.Index + (Shift ? -1 : 1) + ClockRate.Count) % ClockRate.Count });
            _painting = _erasing = false;
            EndStroke();
        }
    }

    void OnScroll(float dy)
    {
        if (!Area.Contains(_mouse) || _showLevels || _onMenu) return;
        var before = ToBoard(_mouse);
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.15f, dy), 8, 160);
        _cam += before - ToBoard(_mouse);
    }

    void OnKeyDown(IKeyboard kb, Key key, int scancode)
    {
        if (_onMenu)
        {
            MenuKey(key);
            return;
        }
        switch (key)
        {
            case Key.M: ToMenu(); break;
            case Key.Escape: if (_showLevels) _showLevels = false; else _tool = Tool.Wire; break;
            case Key.Number1: _tool = Tool.Wire; break;
            case Key.Number2: _tool = Tool.Cross; break;
            case Key.Number3: _tool = Tool.Gate; break;
            case Key.Number4: _tool = Tool.Erase; break;
            case Key.Number5 when Level.Sandbox: _tool = Tool.In; break;
            case Key.Number6 when Level.Sandbox: _tool = Tool.Out; break;
            case Key.Number7 when Level.Sandbox: _tool = Tool.Clock; break;
            case Key.R: Rotate(Shift ? -1 : 1); break;
            case Key.Z when Ctrl: if (Shift) Redo(); else Undo(); break;
            case Key.Y when Ctrl: Redo(); break;
            case Key.Space: _paused = !_paused; break;
            case Key.Period: if (_paused) { if (_dirty) Recompile(); _sim.Step(_inputs); } break;
            case Key.LeftBracket: _speedIdx = Math.Max(0, _speedIdx - 1); break;
            case Key.RightBracket: _speedIdx = Math.Min(Speeds.Length - 1, _speedIdx + 1); break;
            case Key.T: RunTests(); break;
            case Key.L: _showLevels = !_showLevels; break;
            case Key.Home: FitView(); break;
            case Key.PageUp: PrevLevel(); break;
            case Key.PageDown: NextLevel(); break;
        }
    }

    void SwitchTo(int li)
    {
        SaveBoard();
        LoadLevel(li);
        _showLevels = false;
    }

    void PrevLevel() => SwitchTo(_li < 0 ? _levels.Count - 1 : Math.Max(0, _li - 1));
    void NextLevel() => SwitchTo(_li < 0 ? 0 : Math.Min(_levels.Count - 1, _li + 1));

    // ------------------------------------------------------------------ update

    public void Update(double dt)
    {
        if (_dirty) Recompile();
        if (_toastT > 0) _toastT -= dt;
        _time += dt;
        if (_onMenu) return;   // the arrow keys move the menu's highlight, and the board waits

        float pan = 600 * (float)dt / _zoom;
        if (Down(Key.Left)) _cam.X -= pan;
        if (Down(Key.Right)) _cam.X += pan;
        if (Down(Key.Up)) _cam.Y -= pan;
        if (Down(Key.Down)) _cam.Y += pan;

        if (_paused) return;
        _simAcc += dt * Speeds[_speedIdx];
        int steps = (int)Math.Min(_simAcc, 2000);
        _simAcc -= steps;
        if (_simAcc > 1) _simAcc = 0;
        bool clocked = _comp.Netlist.Clocks.Count > 0;   // a clock keeps time even while the rest is settled
        for (int i = 0; i < steps; i++)
            if (!_sim.Step(_inputs) && !clocked) break;   // settled: nothing more will change
    }

    // ------------------------------------------------------------------ drawing

    public void Render()
    {
        var size = _win.Size;
        if (size.X <= 0 || size.Y <= 0) return;
        _W = size.X;
        _H = size.Y;
        if (!_layoutValid) FitView();
        if (_dirty) Recompile();

        _b.Clear();
        _buttons.Clear();
        _rowRects.Clear();

        if (_onMenu)
        {
            DrawMainMenu();
            DrawToast();
            var mbg = Theme.Bg;
            _gfx.Draw(_b.Vertices, _b.Count, mbg.R, mbg.G, mbg.B, _W, _H);
            return;
        }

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

    void HexFill(Vector2 c, float r, Color4 col)
    {
        for (int i = 0; i < 6; i++)
            _b.Triangle(c, c + Hex.Corner(i) * r, c + Hex.Corner(i + 1) * r, col);
    }

    void HexOutline(Vector2 c, float r, float t, Color4 col)
    {
        float ri = r - t / Hex.Apothem;
        for (int i = 0; i < 6; i++)
            _b.Quad(c + Hex.Corner(i) * r, c + Hex.Corner(i + 1) * r, c + Hex.Corner(i + 1) * ri, c + Hex.Corner(i) * ri, col);
    }

    float LabelScale => _zoom >= 80 ? 2 : 1;

    bool NetOn(int net) => net >= 0 && net < _sim.NetVal.Length && _sim.NetVal[net];

    void DrawBoard()
    {
        var a = Area;
        _b.Rect(a.X, a.Y, a.W, a.H, Theme.Bg);

        // the empty board
        var tl = ToBoard(new Vector2(a.X, a.Y));
        var br = ToBoard(new Vector2(a.X + a.W, a.Y + a.H));
        int c0 = (int)MathF.Floor(tl.X / 1.5f) - 1, c1 = (int)MathF.Ceiling(br.X / 1.5f) + 1;
        int r0 = (int)MathF.Floor(tl.Y / MathF.Sqrt(3)) - 2, r1 = (int)MathF.Ceiling(br.Y / MathF.Sqrt(3)) + 2;
        if (!Level.Sandbox)
        {
            c0 = Math.Max(c0, 0); c1 = Math.Min(c1, _board.Width - 1);
            r0 = Math.Max(r0, 0); r1 = Math.Min(r1, _board.Height - 1);
        }
        if ((long)(c1 - c0 + 1) * (r1 - r0 + 1) < 40000)
            for (int col = c0; col <= c1; col++)
                for (int row = r0; row <= r1; row++)
                {
                    var h = Hex.FromOffset(col, row);
                    if (!_board.InBounds(h)) continue;
                    var p = ToScreen(h.Center);
                    HexFill(p, _zoom * 0.96f, Theme.Board);
                    if (_zoom >= 14) _b.Circle(p.X, p.Y, MathF.Max(1, _zoom * 0.05f), Theme.Hole, 6);
                }

        foreach (var (h, c) in _board.Cells)
        {
            var p = ToScreen(h.Center);
            if (p.X < a.X - _zoom * 2 || p.X > a.X + a.W + _zoom * 2 || p.Y < a.Y - _zoom * 2 || p.Y > a.Y + a.H + _zoom * 2) continue;
            switch (c.Kind)
            {
                case CellKind.Wire: DrawWire(h, p); break;
                case CellKind.Cross: DrawCross(h, p); break;
                case CellKind.Gate: DrawGate(h, p, c.Rot, _comp.GateIndex.GetValueOrDefault(h, -1), 1); break;
                case CellKind.In or CellKind.Out: DrawTerminal(h, p, c); break;
                case CellKind.Clock: DrawClock(h, p, c); break;
            }
        }

        // what the current tool would do
        if (OverBoard(out var hh) && !_painting && !_erasing && !_panning)
        {
            var p = ToScreen(hh.Center);
            var cell = _board.Get(hh);
            bool ok = CanPlace(hh);
            if (_tool == Tool.Gate && ok && cell?.Kind != CellKind.Gate && cell?.Kind is not (CellKind.In or CellKind.Out or CellKind.Clock))
                DrawGate(hh, p, _rot, -1, 0.45f);
            else if (cell?.Kind != CellKind.Gate || _tool == Tool.Erase)
                HexOutline(p, _zoom * 0.96f, MathF.Max(1.5f, _zoom * 0.05f),
                    (ok ? (_tool == Tool.Erase ? Theme.Fail : Theme.Accent) : Theme.Dim).WithAlpha(0.7f));
        }
    }

    void DrawWire(Hex h, Vector2 p)
    {
        bool on = NetOn(_comp.CellNet.GetValueOrDefault(h, -1));
        var col = Signal(on);
        float t = _zoom * 0.3f;
        int links = 0;
        for (int s = 0; s < 6; s++)
        {
            if (!_board.Connects(h, s)) continue;
            links++;
            _b.Line(p, p + Hex.SideDir(s) * Hex.Apothem * _zoom * 1.01f, t, col);
        }
        _b.Circle(p.X, p.Y, links == 0 ? _zoom * 0.3f : t * 0.5f, col, 14);
    }

    void DrawCross(Hex h, Vector2 p)
    {
        // Only the wires that really pass through are drawn. Each one after the first is a bridge: a gap in the
        // background colour is cut around it before it is drawn, so the wires under it look broken where it passes.
        float t = _zoom * 0.3f;
        var axes = Enumerable.Range(0, 3).Where(a => _board.Connects(h, a) || _board.Connects(h, a + 3)).ToList();
        if (axes.Count == 0)
        {
            // an unused crossing: a small hollow mark, so the cell can still be seen and erased
            _b.Ring(p.X, p.Y, _zoom * 0.22f, MathF.Max(1.5f, _zoom * 0.05f), Theme.WireOff, 18);
            return;
        }
        for (int i = 0; i < axes.Count; i++)
        {
            int axis = axes[i];
            var col = Signal(NetOn(_comp.CrossNet.GetValueOrDefault((h, axis), -1)));
            var d = Hex.SideDir(axis) * Hex.Apothem * _zoom;
            if (i > 0)
            {
                // the gap: as long as the wires under it are wide, with rounded ends
                var g = d * 0.42f;
                float gw = t + _zoom * 0.2f;
                _b.Line(p - g, p + g, gw, Theme.Board);
                _b.Circle(p.X - g.X, p.Y - g.Y, gw / 2, Theme.Board, 12);
                _b.Circle(p.X + g.X, p.Y + g.Y, gw / 2, Theme.Board, 12);
            }
            bool fwd = _board.Connects(h, axis), back = _board.Connects(h, axis + 3);
            // a wire linked on one side only stops at the centre, like a wire that ends there
            _b.Line(back ? p - d * 1.01f : p, fwd ? p + d * 1.01f : p, t, col);
            if (!fwd || !back) _b.Circle(p.X, p.Y, t / 2, col, 12);
        }
    }

    void DrawGate(Hex h, Vector2 p, int rot, int gi, float alpha)
    {
        HexFill(p, _zoom * 0.95f, Theme.GateBody.WithAlpha(alpha));
        HexOutline(p, _zoom * 0.95f, MathF.Max(1.5f, _zoom * 0.06f), Theme.GateEdge.WithAlpha(alpha));
        var pins = gi >= 0 ? _comp.Netlist.Gates[gi] : null;
        int sel = gi >= 0 ? Enumerable.Range(0, 4).FirstOrDefault(o => _sim.GateOut[gi * 4 + o]) : 0;

        float pr = _zoom * 0.2f;
        // stubs from each connected pin to the edge, in the colour of its net
        for (int pin = 0; pin < 6; pin++)
        {
            int side = GatePins.Side(pin, rot);
            if (gi < 0 || !_board.Connects(h, side)) continue;
            var pp = p + Hex.SideDir(side) * Hex.Apothem * _zoom * 0.62f;
            _b.Line(pp, p + Hex.SideDir(side) * Hex.Apothem * _zoom * 1.01f, _zoom * 0.3f, Signal(NetOn(pins![pin])));
        }
        // the selector: a line from the centre to the output that is on
        {
            var sp = p + Hex.SideDir(GatePins.Side(2 + sel, rot)) * Hex.Apothem * _zoom * 0.62f;
            _b.Line(p, sp, MathF.Max(2, _zoom * 0.08f), (gi >= 0 ? Theme.On : Theme.Dim).WithAlpha(alpha));
            _b.Circle(p.X, p.Y, MathF.Max(2, _zoom * 0.08f), (gi >= 0 ? Theme.On : Theme.Dim).WithAlpha(alpha), 10);
        }
        for (int pin = 0; pin < 6; pin++)
        {
            int side = GatePins.Side(pin, rot);
            var pp = p + Hex.SideDir(side) * Hex.Apothem * _zoom * 0.62f;
            bool on = gi >= 0 && (GatePins.IsOutput(pin) ? _sim.GateOut[gi * 4 + pin - 2] : NetOn(pins![pin]));
            bool input = !GatePins.IsOutput(pin);
            var fill = on ? Theme.On : (input ? Theme.Accent.WithAlpha(0.35f) : Theme.PinOff);
            _b.Circle(pp.X, pp.Y, pr, fill.WithAlpha(alpha), 16);
            if (input) _b.Ring(pp.X, pp.Y, pr, MathF.Max(1, _zoom * 0.03f), Theme.Accent.WithAlpha(alpha), 16);
            if (_zoom >= 34)
                _b.TextCentered(GatePins.Labels[pin], pp.X, pp.Y, LabelScale, (on ? Theme.Bg : Theme.Text).WithAlpha(alpha));
        }
    }

    void DrawTerminal(Hex h, Vector2 p, Cell c)
    {
        bool input = c.Kind == CellKind.In;
        bool on = input ? c.Index < _inputs.Length && _inputs[c.Index] : NetOn(_comp.CellNet.GetValueOrDefault(h, -1));
        var edge = Theme.Accent;
        if (!input && _selRow >= 0 && c.Index < Level.Tests[_selRow].Out.Length)
            edge = Level.Tests[_selRow].Out[c.Index] == on ? Theme.Pass : Theme.Fail;
        for (int s = 0; s < 6; s++)
            if (_board.Connects(h, s))
                _b.Line(p, p + Hex.SideDir(s) * Hex.Apothem * _zoom * 1.01f, _zoom * 0.3f, Signal(on));
        HexFill(p, _zoom * 0.8f, Theme.Panel);
        HexOutline(p, _zoom * 0.8f, MathF.Max(2, _zoom * 0.06f), edge);
        string name = TerminalName(c);
        float lampY = p.Y + (_zoom >= 24 ? _zoom * 0.22f : 0);
        if (input)
        {
            _b.RoundRect(p.X - _zoom * 0.32f, lampY - _zoom * 0.18f, _zoom * 0.64f, _zoom * 0.36f, _zoom * 0.18f, on ? Theme.On : Theme.PinOff);
            _b.Circle(p.X + (on ? 1 : -1) * _zoom * 0.14f, lampY, _zoom * 0.14f, Theme.Text, 12);
        }
        else
        {
            _b.Circle(p.X, lampY, _zoom * 0.22f, on ? Theme.On : Theme.PinOff, 18);
            if (!input && _selRow >= 0 && c.Index < Level.Tests[_selRow].Out.Length && _zoom >= 24)
                _b.TextCentered(Level.Tests[_selRow].Out[c.Index] ? "1" : "0", p.X, lampY, 1, on ? Theme.Bg : Theme.Text);
        }
        if (_zoom >= 24) _b.TextCentered(name, p.X, p.Y - _zoom * 0.3f, LabelScale, Theme.Text);
    }

    /// <summary>A clock: a hex with a square wave on it, lit while the clock is on, and its period in steps.</summary>
    void DrawClock(Hex h, Vector2 p, Cell c)
    {
        bool on = NetOn(_comp.CellNet.GetValueOrDefault(h, -1));
        for (int s = 0; s < 6; s++)
            if (_board.Connects(h, s))
                _b.Line(p, p + Hex.SideDir(s) * Hex.Apothem * _zoom * 1.01f, _zoom * 0.3f, Signal(on));
        HexFill(p, _zoom * 0.8f, Theme.Panel);
        HexOutline(p, _zoom * 0.8f, MathF.Max(2, _zoom * 0.06f), on ? Theme.On : Theme.Accent);

        // the wave: low, up, high, down, low
        float w = _zoom * 0.27f, hgt = _zoom * 0.14f, t = MathF.Max(1.5f, _zoom * 0.06f);
        float cy = p.Y + (_zoom >= 24 ? _zoom * 0.05f : 0);
        var col = on ? Theme.On : Theme.Accent;
        Vector2[] pts =
        [
            new(p.X - w * 1.5f, cy + hgt), new(p.X - w * 0.5f, cy + hgt), new(p.X - w * 0.5f, cy - hgt),
            new(p.X + w * 0.5f, cy - hgt), new(p.X + w * 0.5f, cy + hgt), new(p.X + w * 1.5f, cy + hgt),
        ];
        for (int i = 0; i + 1 < pts.Length; i++)
        {
            _b.Line(pts[i], pts[i + 1], t, col);
            _b.Circle(pts[i + 1].X, pts[i + 1].Y, t / 2, col, 8);
        }
        if (_zoom >= 24)
        {
            _b.TextCentered("CLK", p.X, p.Y - _zoom * 0.36f, LabelScale, Theme.Text);
            _b.TextCentered(ClockRate.Period(c.Index).ToString(), p.X, p.Y + _zoom * 0.42f, LabelScale, Theme.Dim2);
        }
    }

    string TerminalName(Cell c)
    {
        var names = c.Kind == CellKind.In ? Level.Inputs : Level.Outputs;
        if (c.Index < names.Length) return names[c.Index];
        return (c.Kind == CellKind.In ? "I" : "O") + c.Index;
    }

    // ------------------------------------------------------------------ panels

    bool Button(RectF r, string label, Action a, bool selected = false, bool enabled = true, float scale = 2)
    {
        bool hover = r.Contains(_mouse) && enabled;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 5, selected ? Theme.ButtonSel : hover ? Theme.ButtonHi : Theme.Button);
        _b.TextCentered(label, r.X + r.W / 2, r.Y + r.H / 2, scale, enabled ? Theme.Text : Theme.Dim);
        if (enabled) _buttons.Add((r, a));
        return hover;
    }

    void DrawTopBar()
    {
        _b.Rect(0, 0, _W, TopH, Theme.Panel);
        _b.Rect(0, TopH - 1, _W, 1, Theme.PanelEdge);
        _b.Text("GATES", 18, 18, 3, Theme.Accent);
        Button(new RectF(130, 12, 90, 32), "MENU", ToMenu);

        float x = SideW;
        Button(new RectF(x, 12, 40, 32), "<", PrevLevel, enabled: _li != 0);
        x += 46;
        string title = Level.Sandbox ? "SANDBOX" : $"{_li + 1}. {Level.Name}";
        var tr = new RectF(x, 12, 300, 32);
        Button(tr, title, () => _showLevels = true);
        x += 306;
        Button(new RectF(x, 12, 40, 32), ">", NextLevel, enabled: _li < _levels.Count - 1);

        float rx = _W - 16;
        if (!Level.Sandbox)
        {
            rx -= 100;
            Button(new RectF(rx, 12, 100, 32), "TEST", RunTests);
        }
        rx -= 106;
        Button(new RectF(rx, 12, 100, 32), "CLEAR", ClearBoard);
        rx -= 106;
        Button(new RectF(rx, 12, 100, 32), "REDO", Redo, enabled: _redo.Count > 0);
        rx -= 106;
        Button(new RectF(rx, 12, 100, 32), "UNDO", Undo, enabled: _undo.Count > 0);
        rx -= 136;
        Button(new RectF(rx, 12, 130, 32), _paused ? "RUN" : "PAUSE", () => _paused = !_paused, selected: _paused);
    }

    void DrawSidebar()
    {
        float y = TopH;
        _b.Rect(0, y, SideW, _H - TopH - BottomH, Theme.Panel);
        _b.Rect(SideW - 1, y, 1, _H - TopH - BottomH, Theme.PanelEdge);
        float x = 18, w = SideW - 36;
        y += 14;

        // tools
        int nTools = Level.Sandbox ? 7 : 4;
        float bw = (w - 6 * 2) / 3;
        for (int i = 0; i < nTools; i++)
        {
            var t = (Tool)i;
            var r = new RectF(x + i % 3 * (bw + 6), y + i / 3 * 38, bw, 32);
            Button(r, ToolNames[i], () => _tool = t, selected: _tool == t);
            _b.Text((i + 1).ToString(), r.X + 5, r.Y + 4, Small, Theme.Dim);
        }
        y += (nTools + 2) / 3 * 38 + 10;

        // the gate legend: a small gate and what each output means
        {
            float gz = 34;
            var gp = new Vector2(x + gz, y + gz * 0.95f);
            float savedZoom = _zoom;
            _zoom = gz;
            DrawGate(default, gp, _rot, -1, 1);
            _zoom = savedZoom;
            float tx = x + gz * 2 + 14;
            _b.Text($"THE GATE (R: rotate, now {_rot * 60})", tx, y - 2, Small, Theme.Dim2);
            string[] lines = ["00 = not A and not B", "01 = not A and B", "10 = A and not B", "11 = A and B"];
            for (int i = 0; i < 4; i++) _b.Text(lines[i], tx, y + 18 + i * LineH, Small, Theme.Text);
            y += gz * 2 + 24;
        }

        // the level
        var save = _save.For(Level.Id);
        string head = Level.Sandbox ? "SANDBOX" : Level.Name;
        _b.Text(head, x, y, 2.5f, save.Solved ? Theme.Pass : Theme.Text);
        y += 26;
        string stats = Level.Sandbox
            ? $"GATES: {_board.GateCount}"
            : $"GATES: {_board.GateCount}  PAR: {Level.Par}  BEST: {(save.Best > 0 ? save.Best.ToString() : "-")}";
        _b.Text(stats, x, y, Small, Theme.Dim2);
        y += LineH + 8;
        foreach (var line in Batch2D.Wrap(Level.Description, w, Small))
        {
            _b.Text(line, x, y, Small, Theme.Text);
            y += LineH;
        }
        y += 10;

        if (Level.Sandbox) { DrawSandboxIo(x, y, w); return; }

        // the truth table: names small, values big, a column as wide as its name
        var lv = Level;
        const float rowH = 26, vs = 2;
        int nIn = lv.Inputs.Length, nOut = lv.Outputs.Length;
        var colX = new float[nIn + nOut];
        var colW = new float[nIn + nOut];
        float cx0 = x + 6;
        for (int k = 0; k < nIn + nOut; k++)
        {
            if (k == nIn) cx0 += 12;   // a gap between inputs and outputs
            string name = Fit(k < nIn ? lv.Inputs[k] : lv.Outputs[k - nIn]);
            colW[k] = MathF.Max(Batch2D.TextWidth(name, Small), Batch2D.TextWidth("0", vs));
            colX[k] = cx0;
            cx0 += colW[k] + 14;
        }
        float bottom = _H - BottomH - 10;
        _b.Text(lv.Sequential ? "TESTS (in order, state kept)" : "TESTS (click a row to try it)", x, y, Small, Theme.Dim2);
        y += LineH + 4;
        for (int k = 0; k < nIn + nOut; k++)
            _b.Text(Fit(k < nIn ? lv.Inputs[k] : lv.Outputs[k - nIn]), colX[k], y, Small, k < nIn ? Theme.Accent : Theme.Warn);
        y += LineH + 2;
        for (int r = 0; r < lv.Tests.Count && y + rowH <= bottom; r++)
        {
            var row = new RectF(x, y, w, rowH - 2);
            bool hover = row.Contains(_mouse);
            if (r == _selRow || hover) _b.Rect(row.X, row.Y, row.W, row.H, r == _selRow ? Theme.RowHi : Theme.RowHover);
            var t = lv.Tests[r];
            float ty = y + (rowH - 2 - 7 * vs) / 2;
            for (int k = 0; k < nIn + nOut; k++)
            {
                bool v = k < nIn ? t.In[k] : t.Out[k - nIn];
                _b.Text(v ? "1" : "0", colX[k] + (colW[k] - Batch2D.TextWidth("0", vs)) / 2, ty, vs, v ? Theme.Text : Theme.Dim2);
            }
            if (_results is not null)
            {
                var res = _results[r];
                var (label, col) = res switch
                {
                    RowResult.Pass => ("PASS", Theme.Pass),
                    RowResult.Unstable => ("UNSTABLE", Theme.Warn),
                    _ => ("FAIL", Theme.Fail),
                };
                _b.Text(label, x + w - Batch2D.TextWidth(label, Small) - 6, y + (rowH - 2 - 7 * Small) / 2, Small, col);
            }
            _rowRects.Add((row, r));
            y += rowH;
        }
    }

    /// <summary>The sidebar's and status bar's text size (the font's 5x7 dots at 1.5x) and its line height.</summary>
    const float Small = 1.5f, LineH = 16;

    static string Fit(string s) => s.Length > 5 ? s[..5] : s;

    void DrawSandboxIo(float x, float y, float w)
    {
        // five buttons to a row, 64 x 32
        _b.Text("INPUTS (click to toggle)", x, y, Small, Theme.Dim2);
        y += LineH + 4;
        for (int i = 0; i < _inputs.Length; i++)
        {
            int k = i;
            var r = new RectF(x + i % 5 * 69, y + i / 5 * 37, 64, 32);
            Button(r, $"I{i}:{(_inputs[i] ? 1 : 0)}", () => _inputs[k] = !_inputs[k], selected: _inputs[i], scale: Small);
        }
        y += (_inputs.Length + 4) / 5 * 37 + 10;
        _b.Text("OUTPUTS", x, y, Small, Theme.Dim2);
        y += LineH + 4;
        for (int o = 0; o < _outputCount; o++)
        {
            bool on = _comp.Netlist.OutputNets[o] >= 0 && _sim.NetVal[_comp.Netlist.OutputNets[o]];
            float bx = x + o % 5 * 69, by = y + o / 5 * 37;
            _b.RoundRect(bx, by, 64, 32, 5, on ? Theme.On : Theme.Button);
            _b.TextCentered($"O{o}:{(on ? 1 : 0)}", bx + 32, by + 16, Small, on ? Theme.Bg : Theme.Text);
        }
    }

    void DrawStatusBar()
    {
        float y = _H - BottomH;
        _b.Rect(0, y, _W, BottomH, Theme.Panel);
        _b.Rect(0, y, _W, 1, Theme.PanelEdge);
        float ty = y + (BottomH - 7 * Small) / 2;
        string speed = $"{(_paused ? "PAUSED" : "RUNNING")}  {Speeds[_speedIdx]} STEPS/S";
        _b.Text(speed, _W - Batch2D.TextWidth(speed, Small) - 14, ty, Small, Theme.Dim);
        _b.Text(HoverInfo(), 14, ty, Small, Theme.Dim2);
    }

    string HoverInfo()
    {
        if (!OverBoard(out var h)) return "Drag: wire  Right drag: erase  Middle drag: pan  Wheel: zoom  Space: pause  [ ]: speed  T: test  L: levels  M: menu";
        var c = _board.Get(h);
        if (c is null) return _board.InBounds(h) ? "Empty" : "Off the board";
        switch (c.Kind)
        {
            case CellKind.Wire: return $"Wire: {(NetOn(_comp.CellNet[h]) ? "ON" : "off")}";
            case CellKind.Cross: return "Crossing: links on opposite sides pass straight through, apart from the others (click with CROSS to make it a wire)";
            case CellKind.In: return $"Input {TerminalName(c)}: click to toggle";
            case CellKind.Out: return $"Output {TerminalName(c)}: {(NetOn(_comp.CellNet[h]) ? "ON" : "off")}";
            case CellKind.Clock:
                return $"Clock: {ClockRate.HalfPeriod(c.Index)} steps off, {ClockRate.HalfPeriod(c.Index)} on, now {(NetOn(_comp.CellNet[h]) ? "ON" : "off")}   Click: slower  Shift+click: faster";
            case CellKind.Gate:
            {
                int side = Hex.SideToward(ToBoard(_mouse) - h.Center);
                int pin = GatePins.PinOnSide(side, c.Rot);
                int gi = _comp.GateIndex[h];
                bool on = GatePins.IsOutput(pin) ? _sim.GateOut[gi * 4 + pin - 2] : NetOn(_comp.Netlist.Gates[gi][pin]);
                return $"Gate pin {GatePins.Labels[pin]} ({GatePins.LongNames[pin]}): {(on ? "ON" : "off")}   R: rotate";
            }
        }
        return "";
    }

    void DrawLevelMenu()
    {
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.65f));
        float pw = 560, rowH = 40;
        float ph = 80 + (_levels.Count + 1) * (rowH + 6);
        float px = (_W - pw) / 2, py = MathF.Max(20, (_H - ph) / 2);
        _b.RoundRect(px, py, pw, ph, 10, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 10, 1, Theme.PanelEdge);
        _b.Text("LEVELS", px + 24, py + 22, 3, Theme.Accent);
        float y = py + 66;
        for (int i = 0; i < _levels.Count; i++)
        {
            int k = i;
            var lv = _levels[i];
            var s = _save.For(lv.Id);
            var r = new RectF(px + 24, y, pw - 48, rowH);
            bool hover = r.Contains(_mouse);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 5, i == _li ? Theme.ButtonSel : hover ? Theme.ButtonHi : Theme.Button);
            _b.Text($"{i + 1}. {lv.Name}", r.X + 14, r.Y + 13, 2, s.Solved ? Theme.Pass : Theme.Text);
            string right = s.Solved ? $"BEST {s.Best} / PAR {lv.Par}" : $"PAR {lv.Par}";
            _b.Text(right, r.X + r.W - Batch2D.TextWidth(right, Small) - 14, r.Y + (r.H - 7 * Small) / 2, Small, Theme.Dim2);
            _buttons.Add((r, () => SwitchTo(k)));
            y += rowH + 6;
        }
        var sr = new RectF(px + 24, y, pw - 48, rowH);
        Button(sr, "SANDBOX", () => SwitchTo(-1), selected: _li < 0);
    }

    // ------------------------------------------------------------------ title screen

    /// <summary>The puzzle CONTINUE opens: the one on the board, or (from the sandbox) the first unsolved one.</summary>
    int ContinueIndex => _li >= 0 ? _li : Math.Max(0, _levels.FindIndex(l => !_save.For(l.Id).Solved));

    void ToMenu()
    {
        SaveBoard();
        _showLevels = false;
        _painting = _erasing = _panning = false;
        _onMenu = true;
        _menuSel = 0;
    }

    /// <summary>Leaves the title screen for a puzzle (-1: the sandbox), keeping the board and its undo if it's already open.</summary>
    void OpenFromMenu(int li, bool showLevels = false)
    {
        if (li != _li) SwitchTo(li);
        _onMenu = false;
        _showLevels = showLevels;
    }

    void MenuKey(Key key)
    {
        int n = Math.Max(1, _menuItems.Count);
        switch (key)
        {
            case Key.Up: _menuSel = (_menuSel + n - 1) % n; break;
            case Key.Down: _menuSel = (_menuSel + 1) % n; break;
            case Key.Enter or Key.KeypadEnter or Key.Space:
                if (_menuSel < _menuItems.Count) _menuItems[_menuSel].A();
                break;
            case Key.L: OpenFromMenu(ContinueIndex, showLevels: true); break;
            case Key.S: OpenFromMenu(-1); break;
        }
    }

    void DrawMainMenu()
    {
        _b.Rect(0, 0, _W, _H, Theme.Bg);
        _menuItems.Clear();
        float cx = _W / 2;

        // a faint hex board behind everything
        const float hz = 30;
        for (int col = -1; col * 1.5f * hz < _W + hz; col++)
            for (int row = -1; row * MathF.Sqrt(3) * hz < _H + hz; row++)
            {
                var p = Hex.FromOffset(col, row).Center * hz;
                HexFill(p, hz * 0.94f, Theme.Board.WithAlpha(0.45f));
                _b.Circle(p.X, p.Y, 1.5f, Theme.Hole, 6);
            }

        // the title: a gate stepping through its four outputs, and the name
        float titleY = MathF.Max(36, _H * 0.13f);
        const float hr = 12, gz = 62;
        var (tw, th) = HexTextSize("GATES", hr);
        float total = gz * 2 + 48 + tw;
        var gp = new Vector2(cx - total / 2 + gz, titleY + th / 2);
        DrawTitleGate(gp, gz);
        DrawHexText("GATES", cx - total / 2 + gz * 2 + 48, titleY, hr, Theme.Accent);
        float y = titleY + th + 30;
        _b.TextCentered("LOGIC ON A HEX BOARD", cx, y, 2.5f, Theme.Dim2);
        y += 46;

        // the choices
        int solved = _levels.Count(l => _save.For(l.Id).Solved);
        int ci = ContinueIndex;
        bool started = solved > 0 || _save.Levels.Values.Any(s => s.Cells.Count > 0);
        float bw = 460, bh = 62;
        MenuChoice(new RectF(cx - bw / 2, y, bw, bh), started ? "CONTINUE" : "PLAY",
            $"{ci + 1}. {_levels[ci].Name}  -  {solved} OF {_levels.Count} SOLVED", () => OpenFromMenu(ci), primary: true);
        y += bh + 12;
        MenuChoice(new RectF(cx - bw / 2, y, bw, bh), "SELECT LEVEL", $"{_levels.Count} PUZZLES, FROM NOT TO A LATCH",
            () => OpenFromMenu(ci, showLevels: true));
        y += bh + 12;
        MenuChoice(new RectF(cx - bw / 2, y, bw, bh), "SANDBOX", "AN OPEN BOARD WITH NO EDGES AND NO GOALS", () => OpenFromMenu(-1));
        y += bh + 12;
        MenuChoice(new RectF(cx - bw / 2, y, bw, bh), "QUIT", "", () => _win.Close());
        y += bh + 34;

        // progress: a hex per puzzle, lit once it's solved; click one to open it
        _b.TextCentered($"PROGRESS  {solved} / {_levels.Count}", cx, y, 1.5f, Theme.Dim2);
        y += 30;
        const float pr = 17, step = pr * 2.1f;
        float px0 = cx - (_levels.Count - 1) * step / 2;
        string? tip = null;
        for (int i = 0; i < _levels.Count; i++)
        {
            int k = i;
            var lv = _levels[i];
            var s = _save.For(lv.Id);
            var c = new Vector2(px0 + i * step, y + (i % 2 == 0 ? 0 : pr * 0.9f));   // staggered like a hex row
            var r = new RectF(c.X - pr, c.Y - pr, pr * 2, pr * 2);
            bool hover = r.Contains(_mouse);
            HexFill(c, pr, s.Solved ? Theme.On : hover ? Theme.ButtonHi : Theme.Panel);
            HexOutline(c, pr, 2, i == ci ? Theme.Accent : s.Solved ? Theme.On : Theme.PanelEdge);
            _b.TextCentered((i + 1).ToString(), c.X, c.Y, 1, s.Solved ? Theme.Bg : Theme.Dim2);
            _buttons.Add((r, () => OpenFromMenu(k)));
            if (hover)
                tip = $"{i + 1}. {lv.Name}  -  PAR {lv.Par}" + (s.Solved ? $"  BEST {s.Best}" : "  NOT SOLVED");
        }
        y += pr * 2 + 26;
        if (tip is not null) _b.TextCentered(tip, cx, y, 1.5f, Theme.Text);

        _b.TextCentered("UP/DOWN AND ENTER CHOOSE    L LEVELS    S SANDBOX    M RETURNS HERE FROM A BOARD", cx, _H - 26, 1.5f, Theme.Dim);
    }

    /// <summary>
    /// Letters made for the honeycomb rather than copied from a square font. Each is 3 columns of flat-topped hexes:
    /// the outer columns hold four hexes (half-rows 1, 3, 5, 7), the middle column sits half a row off them (half-rows
    /// 0, 2, 4, 6, 8). So a bar is two corner hexes with the middle one raised (a top) or lowered (a bottom), and
    /// every stroke is a chain of hexes that share a side: nothing joins only at a corner, so nothing looks broken.
    /// Entries are (column, half-row).
    /// </summary>
    static readonly Dictionary<char, (int C, int H)[]> HexGlyphs = new()
    {
        ['G'] = [(0, 1), (0, 3), (0, 5), (0, 7), (1, 0), (2, 1), (1, 8), (2, 7), (2, 5)],
        ['A'] = [(0, 1), (0, 3), (0, 5), (0, 7), (2, 1), (2, 3), (2, 5), (2, 7), (1, 0), (1, 4)],
        ['T'] = [(0, 1), (1, 0), (2, 1), (1, 2), (1, 4), (1, 6), (1, 8)],
        ['E'] = [(0, 1), (0, 3), (0, 5), (0, 7), (1, 0), (2, 1), (1, 4), (1, 8), (2, 7)],
        ['S'] = [(0, 1), (1, 0), (2, 1), (0, 3), (1, 4), (2, 5), (2, 7), (1, 8), (0, 7)],
    };

    /// <summary>
    /// Width and height of text drawn by <see cref="DrawHexText"/> with hexes of circumradius r: letters 3 columns
    /// wide (1.5r apart) with a column's gap, 9 half-rows tall.
    /// </summary>
    static (float W, float H) HexTextSize(string s, float r)
    {
        int cols = Math.Max(1, s.Length * 4 - 1);
        return ((cols - 1) * 1.5f * r + 2 * r, 5 * MathF.Sqrt(3) * r);
    }

    /// <summary>Draws text in <see cref="HexGlyphs"/> letters (other characters leave a gap).</summary>
    void DrawHexText(string s, float x, float y, float r, Color4 c)
    {
        float rowH = MathF.Sqrt(3) * r;
        for (int i = 0; i < s.Length; i++)
        {
            if (!HexGlyphs.TryGetValue(s[i], out var glyph)) continue;
            foreach (var (gc, gh) in glyph)
            {
                var p = new Vector2(x + r + (i * 4 + gc) * 1.5f * r, y + rowH / 2 + gh * rowH / 2);
                HexFill(p, r * 1.16f, c.WithAlpha(0.13f));   // a soft halo, so the letters glow a little
                HexFill(p, r * 0.93f, c);
            }
        }
    }

    void MenuChoice(RectF r, string label, string detail, Action action, bool primary = false)
    {
        int index = _menuItems.Count;
        _menuItems.Add((r, action));
        _buttons.Add((r, action));
        bool sel = _menuSel == index;
        var bg = primary ? (sel ? Theme.AccentHi : Theme.Accent) : sel ? Theme.ButtonHi : Theme.Panel;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 10, bg);
        if (!primary) _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 10, 1.5f, sel ? Theme.Accent : Theme.PanelEdge);
        else if (sel) _b.RoundRectOutline(r.X - 3, r.Y - 3, r.W + 6, r.H + 6, 12, 2, Theme.AccentHi.WithAlpha(0.6f));
        var fg = primary ? Theme.Bg : Theme.Text;
        if (detail.Length == 0) _b.TextCentered(label, r.X + r.W / 2, r.Y + r.H / 2, 3, fg);
        else
        {
            _b.TextCentered(label, r.X + r.W / 2, r.Y + 22, 3, fg);
            _b.TextCentered(detail, r.X + r.W / 2, r.Y + 46, 1.5f, primary ? Theme.Bg.WithAlpha(0.75f) : Theme.Dim2);
        }
    }

    /// <summary>
    /// The title's gate: every 0.9 s its inputs step through 00, 01, 10, 11, the pins light to match and the
    /// selector swings to the output that is on, with a lit wire leaving it.
    /// </summary>
    void DrawTitleGate(Vector2 p, float z)
    {
        int o = (int)(_time / 0.9) % 4;
        bool a = o >= 2, bIn = (o & 1) == 1;
        // wires: into A and B, out of the output that is on
        for (int pin = 0; pin < 6; pin++)
        {
            var dir = Hex.SideDir(GatePins.Side(pin, 0));
            bool input = !GatePins.IsOutput(pin);
            bool on = input ? (pin == 0 ? a : bIn) : pin - 2 == o;
            if (!input && !on) continue;
            _b.Line(p + dir * Hex.Apothem * z, p + dir * Hex.Apothem * z * 1.9f, z * 0.22f, Signal(on));
            _b.Circle(p.X + dir.X * Hex.Apothem * z * 1.9f, p.Y + dir.Y * Hex.Apothem * z * 1.9f, z * 0.11f, Signal(on), 12);
        }
        HexFill(p, z, Theme.GateBody);
        HexOutline(p, z, 3, Theme.GateEdge);
        var sp = p + Hex.SideDir(GatePins.Side(2 + o, 0)) * Hex.Apothem * z * 0.62f;
        _b.Line(p, sp, 5, Theme.On);
        _b.Circle(p.X, p.Y, 5, Theme.On, 12);
        for (int pin = 0; pin < 6; pin++)
        {
            var pp = p + Hex.SideDir(GatePins.Side(pin, 0)) * Hex.Apothem * z * 0.62f;
            bool input = !GatePins.IsOutput(pin);
            bool on = input ? (pin == 0 ? a : bIn) : pin - 2 == o;
            var fill = on ? Theme.On : input ? Theme.Accent.WithAlpha(0.35f) : Theme.PinOff;
            _b.Circle(pp.X, pp.Y, z * 0.2f, fill, 16);
            if (input) _b.Ring(pp.X, pp.Y, z * 0.2f, 2, Theme.Accent, 16);
            _b.TextCentered(GatePins.Labels[pin], pp.X, pp.Y, 1, on ? Theme.Bg : Theme.Text);
        }
    }

    void DrawToast()
    {
        if (_toastT <= 0 || _toast == "") return;
        float a = (float)Math.Min(1, _toastT * 2);
        float tw = Batch2D.TextWidth(_toast, 2) + 40;
        var area = Area;
        float x = area.X + (area.W - tw) / 2, y = area.Y + 16;
        _b.RoundRect(x, y, tw, 40, 8, Theme.Panel.WithAlpha(0.95f * a));
        _b.RoundRectOutline(x, y, tw, 40, 8, 2, _toastColor.WithAlpha(a));
        _b.TextCentered(_toast, x + tw / 2, y + 20, 2, _toastColor.WithAlpha(a));
    }
}
