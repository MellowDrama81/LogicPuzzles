using System.Numerics;
using Gate.Rendering;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Nor;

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
    public static readonly Color4 PaintOff = Color4.Hex(0x37415A);
    public static readonly Color4 PaintEdge = Color4.Hex(0x56627D);
    public static readonly Color4 PaintOn = Color4.Hex(0x2E8B57);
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

enum Tool { Paint, Bridge, Gate, Erase, In, Out, Clock }

public sealed class Game
{
    const float TopH = 56, SideW = 380, BottomH = 36;
    static readonly string[] ToolNames = ["PAINT", "BRIDGE", "GATE", "ERASE", "IN", "OUT", "CLOCK"];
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
    int _tableTop;              // the first test row shown in the sidebar
    int _tableRows = 1;         // how many rows it showed when last drawn

    // test playback: TEST plays the rows on the board one simulation step at a time, at the chosen speed
    int _playRow = -1;          // the row being played, -1 when the tests aren't running
    int _playSteps;             // steps taken on that row so far
    bool _playJudged;           // the row has settled and its result is showing
    double _playHold;           // seconds left showing the result before the next row
    int _playFailures;
    bool Playing => _playRow >= 0;

    Tool _tool = Tool.Paint;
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
    /// <summary>The chapter the level menu shows, or -1 to open it on the current puzzle's chapter.</summary>
    int _levelPage = -1;
    bool _onMenu = true;                      // the title screen, shown on start and by M / MENU
    int _menuSel;                             // the highlighted menu choice (arrow keys, hover)
    readonly List<(RectF R, Action A)> _menuItems = new();
    double _time;                             // seconds since start, for the title screen's animation
    // selection, clipboard, blueprints and chips
    bool _selecting, _hasSel;
    Vector2 _selA, _selB;                     // corners of the selection box, in board units
    Blueprint? _clipboard;
    Blueprint? _pasting;                      // follows the mouse until it is placed; R turns it
    ChipDef? _placingChip;                    // a chip from the menu, following the mouse; R turns it
    int _chipRot;
    bool _showBlueprints, _showChips;
    float _listScroll;
    SavedBlueprint? _confirmDeleteBp;         // the blueprint whose DEL was clicked, waiting for YES or NO
    string? _confirmDeleteChip;               // likewise for a chip, by Id
    string? _naming;                          // the name being typed for a new blueprint or chip
    Blueprint? _toSave;
    ChipDef? _toChip;
    bool _namingSave;                         // the name prompt is for a sandbox save
    bool _showSaves;                          // the sandbox's named-saves menu
    NamedSave? _confirmDeleteSave;
    bool Overlay => _showLevels || _showBlueprints || _showChips || _showSaves || _naming is not null;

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
            kb.KeyChar += OnKeyChar;
        }
        int start = _save.Current == "sandbox" ? -1 : Math.Max(0, _levels.FindIndex(l => l.Id == _save.Current));
        if (_save.Current == "" || !Unlocked(start)) start = FirstUnsolved;
        LoadLevel(start);
        // dev aid for the README's screenshots: NOR_SHOWCASE_ROW opens straight on the board. "test" runs the tests
        // (twice: the second run skips to the end, so every row shows its result); a row number, alone or after
        // "test:", then loads that row's inputs.
        var showcase = Environment.GetEnvironmentVariable("NOR_SHOWCASE_ROW");
        if (showcase is not null && _li >= 0)
        {
            _onMenu = false;
            if (showcase.StartsWith("test")) { RunTests(); RunTests(); }
            if (int.TryParse(showcase.Split(':')[^1], out int showRow) && showRow >= 0 && showRow < Level.Tests.Count)
            {
                _selRow = showRow;
                _inputs = (bool[])Level.Tests[showRow].In.Clone();
            }
        }
    }

    // ------------------------------------------------------------------ level state

    void LoadLevel(int li)
    {
        _li = li;
        _board = Level.NewBoard();
        _save.LoadInto(_save.For(Level.Id), _board);
        _hasSel = _selecting = false;
        _pasting = null;
        _placingChip = null;
        _showSaves = false;
        _undo.Clear();
        _redo.Clear();
        _results = null;
        _selRow = -1;
        _playRow = -1;
        _tableTop = 0;
        _inputs = new bool[Level.Inputs.Length];
        _save.Current = Level.Id;
        if (!Level.Sandbox && _tool is Tool.In or Tool.Out or Tool.Clock) _tool = Tool.Paint;
        _dirty = true;
        _layoutValid = false;
        FitView();
        AcceptShorts();
    }

    void SaveBoard()
    {
        _save.Store(_save.For(Level.Id), _board);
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
        _playRow = -1;
    }

    /// <summary>Short circuits on the board as last kept (see <see cref="Netlist.Shorts"/>).</summary>
    int _shorts;

    /// <summary>Takes the board's short circuits as they are now: after loading, undo and redo.</summary>
    void AcceptShorts()
    {
        Recompile();
        _shorts = _comp.Netlist.Shorts();
    }

    /// <summary>
    /// Keeps an edit, with the board as it was before it for undo. An edit that puts a second driver on a net (a
    /// short circuit) is refused instead, and the board goes back to how it was. Loading a save isn't refused
    /// (<paramref name="check"/> false): if it has shorts, they show red.
    /// </summary>
    void PushUndo(Dictionary<Hex, Cell> snap, bool check = true)
    {
        Recompile();
        int shorts = _comp.Netlist.Shorts();
        if (check && shorts > _shorts)
        {
            _board.Restore(snap);
            Changed();
            Toast(ShortMessage, Theme.Warn);
            return;
        }
        _shorts = shorts;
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
        AcceptShorts();
        SaveBoard();
    }

    void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(_board.Snapshot());
        _board.Restore(_redo.Pop());
        Changed();
        AcceptShorts();
        SaveBoard();
    }

    void ClearBoard()
    {
        var snap = _board.Snapshot();
        foreach (var h in _board.Cells.Where(kv => !kv.Value.Locked).Select(kv => kv.Key).ToList()) _board.Remove(h);
        PushUndo(snap);
        Toast("Board cleared (Ctrl+Z to undo).", Theme.Dim2);
    }

    /// <summary>
    /// Starts playing the tests on the board: each row's inputs go on, the circuit steps at the chosen speed until it
    /// settles, and the row is marked before the next one starts. Pressed again while playing, it skips to the end.
    /// </summary>
    void RunTests()
    {
        if (Level.Sandbox) return;
        if (_dirty) Recompile();
        if (Playing) { SkipTests(); return; }
        _results = new RowResult[Level.Tests.Count];
        _playFailures = 0;
        _simAcc = 0;
        _sim.Reset();
        BeginTestRow(0);
    }

    /// <summary>Like <see cref="Verifier.Run"/>, row by row: combinational levels reset before each row.</summary>
    void BeginTestRow(int r)
    {
        _playRow = r;
        _playSteps = 0;
        _playJudged = false;
        _selRow = r;
        if (!Level.Sequential) _sim.Reset();
        _inputs = (bool[])Level.Tests[r].In.Clone();
    }

    /// <summary>One step of the row being played; marks the row once nothing changes (or it never settles).</summary>
    void PlayStep()
    {
        bool changed = _sim.Step(_inputs);
        _playSteps++;
        if (changed && _playSteps < Verifier.MaxSettleSteps) return;
        var res = changed ? RowResult.Unstable : Verifier.Judge(_sim, Level.Tests[_playRow]);
        _results![_playRow] = res;
        if (res != RowResult.Pass) _playFailures++;
        _playJudged = true;
        // long enough to see the result at slow speeds; at full speed the rows go by a frame each
        _playHold = Math.Min(3.0 / Speeds[_speedIdx], 0.6);
    }

    void NextTestRow()
    {
        if (_playRow + 1 < Level.Tests.Count) BeginTestRow(_playRow + 1);
        else
        {
            _playRow = -1;
            ReportTests(_playFailures);
        }
    }

    /// <summary>Finishes the tests at once, on a fresh simulator; the board keeps the state it has.</summary>
    void SkipTests()
    {
        _playRow = -1;
        _results = Verifier.Run(_comp.Netlist, Level, out int failures);
        ReportTests(failures);
    }

    /// <summary>Stops playing the tests, as when a row is clicked; the results so far go.</summary>
    void StopTests()
    {
        if (!Playing) return;
        _playRow = -1;
        _results = null;
    }

    /// <summary>One step while paused (the . key): of the row being played, if the tests are running.</summary>
    void StepOnce()
    {
        if (_dirty) Recompile();
        if (!Playing) _sim.Step(_inputs);
        else if (_playJudged) NextTestRow();
        else PlayStep();
    }

    void ReportTests(int failures)
    {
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
        else if (_sim.Shorted.Any(s => s)) Toast($"{failures} of {Level.Tests.Count} rows fail - fix the short circuit (red hexes).", Theme.Fail);
        else Toast($"{failures} of {Level.Tests.Count} rows fail.", Theme.Fail);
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
        return Area.Contains(_mouse) && !Overlay && !_onMenu;
    }

    // ------------------------------------------------------------------ editing

    bool CanPlace(Hex h) => _board.InBounds(h) && _board.Get(h) is not { Locked: true };

    void SetCell(Hex h, Cell? c)
    {
        if (!CanPlace(h)) return;
        var old = _board.Get(h);
        if (old == c) return;
        if (c is null) _board.Remove(h);
        else _board.Cells[h] = c;
        _strokeChanged = true;
        Changed();
    }

    void BeginStroke()
    {
        _strokeSnap = _board.Snapshot();
        _strokeChanged = false;
        _strokeRefused = false;
    }

    void EndStroke()
    {
        if (_strokeSnap is not null && _strokeChanged) PushUndo(_strokeSnap);
        _strokeSnap = null;
        _strokeChanged = false;
    }

    const string ShortMessage = "Short circuit: that would join two signals (inputs, gate outputs or clocks). Keep a bare hex between them, or take one over the other with a bridge.";

    /// <summary>
    /// Erases a hex, or paints it if it's bare. Paint that would join two outputs (a short circuit) isn't put
    /// down: the stroke goes on without that hex.
    /// </summary>
    void PaintAt(Hex h)
    {
        if (_erasing) { SetCell(h, null); return; }
        if (_board.Get(h) is not null || !CanPlace(h)) return;
        _board.Cells[h] = new Cell(CellKind.Paint);
        Recompile();
        if (_comp.Netlist.Shorts() > _shorts)
        {
            _board.Cells.Remove(h);
            Changed();
            if (!_strokeRefused) Toast(ShortMessage, Theme.Warn);
            _strokeRefused = true;
            return;
        }
        _strokeChanged = true;
        Changed();
    }

    bool _strokeRefused;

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
            PaintAt(h);
            prev = h;
        }
    }

    /// <summary>Puts a bridge over the hex mid, turned rot, if it fits. Returns whether it did.</summary>
    bool PlaceBridge(Hex mid, int rot)
    {
        if (!_board.CanPlaceBridge(mid, rot)) return false;
        _board.PlaceBridge(mid, rot);
        _strokeChanged = true;
        Changed();
        return true;
    }

    /// <summary>Turns the bridge with an end on hex h about the hex it spans, to the next way that fits.</summary>
    /// <summary>The first end of the bridge that spans h, if one does.</summary>
    Hex? BridgeOver(Hex h)
    {
        for (int rot = 0; rot < 3; rot++)
        {
            var end = BridgeLayout.End(h, 0, rot);
            if (_board.Get(end) is { Kind: CellKind.Bridge, Index: 0 } c && c.Rot == rot) return end;
        }
        return null;
    }

    void TurnBridge(Hex h, Cell c, int by)
    {
        var mid = BridgeLayout.Middle(h, c.Index, c.Rot);
        var snap = _board.Snapshot();
        _board.Remove(h);
        for (int k = 1; k < 3; k++)
        {
            int rot = ((c.Rot + by * k) % 3 + 3) % 3;
            if (_board.CanPlaceBridge(mid, rot)) { _board.PlaceBridge(mid, rot); PushUndo(snap); return; }
        }
        _board.Restore(snap);
        Toast("The bridge can't turn: something is in the way of its ends", Theme.Warn);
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
            case Tool.Bridge:
                if (c?.Kind == CellKind.Bridge) { _strokeSnap = null; TurnBridge(h, c, 1); return; }
                if (BridgeOver(h) is { } over) { _strokeSnap = null; TurnBridge(over, _board.Get(over)!, 1); return; }
                if (!PlaceBridge(h, _rot % 3)) Toast("A bridge needs bare or painted hexes on both sides of the hex it spans", Theme.Warn);
                break;
            case Tool.Gate:
                if (c?.Kind == CellKind.Gate) SetCell(h, c with { Rot = (c.Rot + 1) % 6 });
                else if (c is null || c.Kind == CellKind.Paint) SetCell(h, new Cell(CellKind.Gate, _rot));
                break;
            case Tool.In or Tool.Out:
                var kind = _tool == Tool.In ? CellKind.In : CellKind.Out;
                if (c is null || c.Kind == CellKind.Paint) SetCell(h, new Cell(kind, Index: NextIndex(kind)));
                break;
            case Tool.Clock:
                if (c is null || c.Kind == CellKind.Paint) SetCell(h, new Cell(CellKind.Clock, Index: ClockRate.Default));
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
        else if (OverBoard(out h) && _board.Get(h) is { Kind: CellKind.Bridge } br) TurnBridge(h, br, by);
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
            if (_onMenu || _naming is not null) return;
            if (_showLevels || _showBlueprints || _showChips || _showSaves) { _showLevels = _showBlueprints = _showChips = _showSaves = false; return; }
            foreach (var (r, row) in _rowRects)
                if (r.Contains(_mouse))
                {
                    StopTests();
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
            if (_pasting is not null || _placingChip is not null) { _pasting = null; _placingChip = null; return; }
            _erasing = true;
            _lastHex = h;
            BeginStroke();
            PaintAt(h);
            return;
        }
        if (button != MouseButton.Left) return;

        if (_pasting is not null) { PasteAt(h); return; }
        if (_placingChip is not null) { PlaceChipAt(h); return; }
        _pressHex = h;
        _dragged = false;
        if (Shift && _board.Get(h) is not { Kind: CellKind.In or CellKind.Clock })
        {
            // Shift+drag selects (Shift+click on a clock still makes it faster)
            _selecting = _hasSel = true;
            _selA = _selB = ToBoard(_mouse);
            return;
        }
        _hasSel = false;
        if (_board.Get(h) is { Kind: CellKind.In or CellKind.Clock } && _tool != Tool.Erase)
        {
            // a click toggles the input (or changes the clock's rate); a drag paints out of it
            _painting = true;
            _lastHex = h;
            BeginStroke();
            return;
        }
        switch (_tool)
        {
            case Tool.Paint:
                _painting = true;
                _lastHex = h;
                BeginStroke();
                PaintAt(h);
                break;
            case Tool.Erase:
                _erasing = true;
                _lastHex = h;
                BeginStroke();
                PaintAt(h);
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
        if (_selecting) { _selB = ToBoard(p); return; }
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
        if (button == MouseButton.Left && _selecting)
        {
            _selecting = false;
            _hasSel = SelectedHexes().Count > 0;
        }
        if ((button == MouseButton.Left && _painting) || (button == MouseButton.Right && _erasing) || (button == MouseButton.Left && _erasing && _tool == Tool.Erase))
        {
            if (button == MouseButton.Left && _painting && !_dragged && _board.Get(_pressHex) is { Kind: CellKind.In } input)
            {
                StopTests();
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
        if (_showBlueprints || _showChips || _showSaves) { _listScroll = MathF.Max(0, _listScroll - dy * 40); return; }
        if (_mouse.X < SideW && _mouse.Y > TopH && !Overlay && !_onMenu && !Level.Sandbox)
        {
            _tableTop = Math.Clamp(_tableTop - (int)MathF.Round(dy) * 2, 0, Math.Max(0, Level.Tests.Count - _tableRows));
            return;
        }
        if (!Area.Contains(_mouse) || Overlay || _onMenu) return;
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
        if (_naming is not null)
        {
            // the name prompt takes the keyboard; letters arrive through OnKeyChar
            if (key == Key.Backspace && _naming.Length > 0) _naming = _naming[..^1];
            else if (key is Key.Enter or Key.KeypadEnter) FinishNaming();
            else if (key == Key.Escape) CancelNaming();
            return;
        }
        if (_showBlueprints && key is not (Key.Escape or Key.B)) return;
        if (_showChips && key is not (Key.Escape or Key.K)) return;
        if (_showSaves && key is not (Key.Escape or Key.O)) return;
        switch (key)
        {
            case Key.M: ToMenu(); break;
            case Key.Escape when Playing && !Overlay: StopTests(); Toast("Tests stopped.", Theme.Dim2); break;
            case Key.Escape:
                if (_showBlueprints && _confirmDeleteBp is not null) _confirmDeleteBp = null;
                else if (_showChips && _confirmDeleteChip is not null) _confirmDeleteChip = null;
                else if (_showSaves && _confirmDeleteSave is not null) _confirmDeleteSave = null;
                else if (_showLevels || _showBlueprints || _showChips || _showSaves) _showLevels = _showBlueprints = _showChips = _showSaves = false;
                else if (_pasting is not null) _pasting = null;
                else if (_placingChip is not null) _placingChip = null;
                else if (_hasSel) _hasSel = false;
                else _tool = Tool.Paint;
                break;
            case Key.C when Ctrl: CopySelection(cut: false); break;
            case Key.X when Ctrl: CopySelection(cut: true); break;
            case Key.V when Ctrl:
                if (_clipboard is null) Toast("Nothing copied yet: Shift+drag to select, then Ctrl+C", Theme.Dim2);
                else BeginPaste(_clipboard);
                break;
            case Key.S when Ctrl: SaveSelectionAsBlueprint(); break;
            case Key.P when Ctrl: PackageSelection(); break;
            case Key.A when Ctrl: SelectAll(); break;
            case Key.Delete or Key.Backspace: DeleteSelection(); break;
            case Key.B when !Ctrl: OpenList(blueprints: !_showBlueprints, chips: false); break;
            case Key.O when !Ctrl:
                if (Level.Sandbox) OpenSaves(!_showSaves);
                else Toast("Named saves are for the sandbox: puzzle boards save themselves", Theme.Dim2);
                break;
            case Key.K when !Ctrl:
                if (Level.Sandbox) OpenList(blueprints: false, chips: !_showChips);
                else Toast("Chips are made and used in the sandbox", Theme.Dim2);
                break;
            case Key.Number1: _tool = Tool.Paint; break;
            case Key.Number2: _tool = Tool.Bridge; break;
            case Key.Number3: _tool = Tool.Gate; break;
            case Key.Number4: _tool = Tool.Erase; break;
            case Key.Number5 when Level.Sandbox: _tool = Tool.In; break;
            case Key.Number6 when Level.Sandbox: _tool = Tool.Out; break;
            case Key.Number7 when Level.Sandbox: _tool = Tool.Clock; break;
            case Key.R:
                if (_pasting is not null) _pasting = _pasting.Rotated(Shift ? -1 : 1);
                else if (_placingChip is not null) _chipRot = (_chipRot + (Shift ? 5 : 1)) % 6;
                else Rotate(Shift ? -1 : 1);
                break;
            case Key.Z when Ctrl: if (Shift) Redo(); else Undo(); break;
            case Key.Y when Ctrl: Redo(); break;
            case Key.Space: _paused = !_paused; break;
            case Key.Period: if (_paused) StepOnce(); break;
            case Key.LeftBracket: _speedIdx = Math.Max(0, _speedIdx - 1); break;
            case Key.RightBracket: _speedIdx = Math.Min(Speeds.Length - 1, _speedIdx + 1); break;
            case Key.T: RunTests(); break;
            case Key.L when !Ctrl: _showLevels = !_showLevels; break;
            case Key.Left when _showLevels: PageLevels(-1); break;
            case Key.Right when _showLevels: PageLevels(1); break;
            case Key.Home: FitView(); break;
            case Key.PageUp: PrevLevel(); break;
            case Key.PageDown: NextLevel(); break;
        }
    }

    void OnKeyChar(IKeyboard kb, char ch)
    {
        if (_naming is null || ch < ' ' || ch > '~' || _naming.Length >= 20) return;
        _naming += char.ToUpperInvariant(ch);
    }

    /// <summary>
    /// Whether a puzzle can be opened: the first always, each later one once the one before it is solved, and any one
    /// already solved (so a puzzle added before it later doesn't lock it again). The sandbox is always open.
    /// </summary>
    bool Unlocked(int li) => li <= 0 || _save.For(_levels[li - 1].Id).Solved || _save.For(_levels[li].Id).Solved;

    /// <summary>The last puzzle that can be opened.</summary>
    int LastUnlocked
    {
        get
        {
            int i = 0;
            while (i + 1 < _levels.Count && Unlocked(i + 1)) i++;
            return i;
        }
    }

    void SwitchTo(int li)
    {
        if (!Unlocked(li)) { Toast($"Solve {li}. {_levels[li - 1].Name} first", Theme.Dim2); return; }
        SaveBoard();
        LoadLevel(li);
        _showLevels = false;
    }

    void PrevLevel() => SwitchTo(_li < 0 ? LastUnlocked : Math.Max(0, _li - 1));
    void NextLevel() => SwitchTo(_li < 0 ? 0 : Math.Min(_levels.Count - 1, _li + 1));

    // ------------------------------------------------------------------ update

    public void Update(double dt)
    {
        if (_dirty) Recompile();
        if (_toastT > 0) _toastT -= dt;
        _time += dt;
        if (_onMenu || _showLevels) return;   // the arrow keys move the menu's highlight (or chapter), and the board waits

        float pan = 600 * (float)dt / _zoom;
        if (Down(Key.Left)) _cam.X -= pan;
        if (Down(Key.Right)) _cam.X += pan;
        if (Down(Key.Up)) _cam.Y -= pan;
        if (Down(Key.Down)) _cam.Y += pan;

        if (_paused) return;
        if (Playing && _playJudged)
        {
            _playHold -= dt;
            if (_playHold <= 0) NextTestRow();
            return;
        }
        _simAcc += dt * Speeds[_speedIdx];
        int steps = (int)Math.Min(_simAcc, 2000);
        _simAcc -= steps;
        if (_simAcc > 1) _simAcc = 0;
        if (Playing)
        {
            for (int i = 0; i < steps && Playing && !_playJudged; i++) PlayStep();
            return;
        }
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
        if (!_showLevels) _levelPage = -1;
        if (_showLevels || _showBlueprints || _showChips || _showSaves || _naming is not null)
        {
            _buttons.Clear();
            _rowRects.Clear();
            if (_showLevels) DrawLevelMenu();
            else if (_showSaves) DrawSavesMenu();
            else if (_showBlueprints) DrawBlueprintMenu();
            else if (_showChips) DrawChipMenu();
            if (_naming is not null) DrawNamePrompt();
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
    bool NetShorted(int net) => net >= 0 && net < _sim.Shorted.Length && _sim.Shorted[net];
    Color4 NetColor(int net) => NetShorted(net) ? Theme.Fail : Signal(NetOn(net));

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

        // paint first, so gates, terminals and bridges sit on top of it
        foreach (var (h, c) in _board.Cells)
            if (c.Kind == CellKind.Paint && OnScreen(h, out var pp)) DrawPaint(h, pp);
        foreach (var (h, c) in _board.Cells)
        {
            if (!OnScreen(h, out var p)) continue;
            switch (c.Kind)
            {
                case CellKind.Bridge: DrawBridgeEnd(h, p, c); break;
                case CellKind.Gate: DrawGate(h, p, c.Rot, _comp.GateIndex.GetValueOrDefault(h, -1), 1); break;
                case CellKind.In or CellKind.Out: DrawTerminal(h, p, c); break;
                case CellKind.Clock: DrawClock(h, p, c); break;
                case CellKind.Chip when c.Index == 0 && c.Chip is not null:
                    DrawChip(h, c.Chip, c.Rot, Theme.GateBody, Theme.GateEdge, live: true);
                    break;
            }
        }
        // the bridges' arches, over whatever runs under them
        foreach (var (h, c) in _board.Cells)
            if (c is { Kind: CellKind.Bridge, Index: 0 } && _board.BridgeHexes(h, c).Count == 2)
                DrawArch(h, c.Rot, NetColor(_comp.CellNet.GetValueOrDefault(h, -1)), 1);

        DrawSelection();
        if (OverBoard(out var gh) && !_panning)
        {
            if (_pasting is not null) { DrawPasteGhost(gh); return; }
            if (_placingChip is { } pc)
            {
                var at = ChipLayout.CentredAnchor(pc, _chipRot, gh);
                var col = !_board.CanPlaceChip(at, pc, _chipRot) ? Theme.Fail
                    : Enumerable.Range(0, ChipLayout.Parts(pc)).Any(j => _board.Get(ChipLayout.Part(at, _chipRot, j)) is not null) ? Theme.Warn : Theme.Accent;
                DrawChip(at, pc, _chipRot, col.WithAlpha(0.25f), col, live: false);
                return;
            }
        }

        // what the current tool would do
        if (OverBoard(out var hh) && !_painting && !_erasing && !_panning && !_selecting)
        {
            var p = ToScreen(hh.Center);
            var cell = _board.Get(hh);
            bool ok = CanPlace(hh);
            if (_tool == Tool.Gate && ok && cell?.Kind != CellKind.Gate && cell?.Kind is not (CellKind.In or CellKind.Out or CellKind.Clock))
                DrawGate(hh, p, _rot, -1, 0.45f);
            else if (_tool == Tool.Bridge && cell?.Kind != CellKind.Bridge && BridgeOver(hh) is null)
            {
                bool fits = _board.CanPlaceBridge(hh, _rot % 3);
                var col = fits ? Theme.Accent : Theme.Fail;
                for (int i = 0; i < 2; i++)
                    HexOutline(ToScreen(BridgeLayout.End(hh, i, _rot % 3).Center), _zoom * 0.96f, MathF.Max(1.5f, _zoom * 0.05f), col.WithAlpha(0.7f));
                DrawArch(BridgeLayout.End(hh, 0, _rot % 3), _rot % 3, col, 0.5f);
            }
            else if (cell?.Kind is not (CellKind.Gate or CellKind.Chip) || _tool == Tool.Erase)
                HexOutline(p, _zoom * 0.96f, MathF.Max(1.5f, _zoom * 0.05f),
                    (ok ? (_tool == Tool.Erase ? Theme.Fail : Theme.Accent) : Theme.Dim).WithAlpha(0.7f));
        }
    }

    bool OnScreen(Hex h, out Vector2 p)
    {
        var a = Area;
        p = ToScreen(h.Center);
        return !(p.X < a.X - _zoom * 2 || p.X > a.X + a.W + _zoom * 2 || p.Y < a.Y - _zoom * 2 || p.Y > a.Y + a.H + _zoom * 2);
    }

    /// <summary>
    /// A painted hex, filled edge to edge in its net's colour, so touching paint reads as one area. A thin line is
    /// drawn where it meets bare board, so the area's shape is clear.
    /// </summary>
    void DrawPaint(Hex h, Vector2 p)
    {
        int net = _comp.CellNet.GetValueOrDefault(h, -1);
        var col = NetShorted(net) ? Theme.Fail : NetOn(net) ? Theme.PaintOn : Theme.PaintOff;
        HexFill(p, _zoom * 1.005f, col);
        float t = MathF.Max(1, _zoom * 0.05f);
        var edge = NetShorted(net) ? Theme.Fail : NetOn(net) ? Theme.On : Theme.PaintEdge;
        for (int s = 0; s < 6; s++)
        {
            if (_board.Get(h.Neighbor(s)) is not null) continue;
            var c0 = p + Hex.Corner(s) * _zoom;
            var c1 = p + Hex.Corner(s + 1) * _zoom;
            _b.Line(c0 + (p - c0) * 0.06f, c1 + (p - c1) * 0.06f, t, edge);
        }
    }

    /// <summary>A bridge end: a pad in its net's colour, with a stub out of the one side it conducts on.</summary>
    void DrawBridgeEnd(Hex h, Vector2 p, Cell c)
    {
        var col = NetColor(_comp.CellNet.GetValueOrDefault(h, -1));
        int side = BridgeLayout.ContactSide(c.Index, c.Rot);
        HexFill(p, _zoom * 0.9f, Theme.GateBody);
        HexOutline(p, _zoom * 0.9f, MathF.Max(1.5f, _zoom * 0.05f), Theme.GateEdge);
        _b.Line(p, p + Hex.SideDir(side) * Hex.Apothem * _zoom * 1.01f, _zoom * 0.34f, col);
        _b.Circle(p.X, p.Y, _zoom * 0.3f, col, 18);
    }

    /// <summary>A bridge's arch, from end 0 (on hex e0) over the hex it spans to end 1: a band with a dark edge.</summary>
    void DrawArch(Hex e0, int rot, Color4 col, float alpha)
    {
        var a = ToScreen(e0.Center);
        var b = ToScreen(BridgeLayout.End(BridgeLayout.Middle(e0, 0, rot), 1, rot).Center);
        float w = _zoom * 0.34f;
        _b.Line(a, b, w + _zoom * 0.16f, Theme.Bg.WithAlpha(0.85f * alpha));
        _b.Line(a, b, w, col.WithAlpha(alpha));
        _b.Circle(a.X, a.Y, w / 2, col.WithAlpha(alpha), 14);
        _b.Circle(b.X, b.Y, w / 2, col.WithAlpha(alpha), 14);
    }

    /// <summary>
    /// A NOR gate: a hex with a pin on every other side, A and B ringed, OUT lit while the gate's output is on.
    /// Lines join the pins inside the body, in their signals' colours, and a stub reaches out of each pin that
    /// touches something.
    /// </summary>
    void DrawGate(Hex h, Vector2 p, int rot, int gi, float alpha)
    {
        HexFill(p, _zoom * 0.95f, Theme.GateBody.WithAlpha(alpha));
        HexOutline(p, _zoom * 0.95f, MathF.Max(1.5f, _zoom * 0.06f), Theme.GateEdge.WithAlpha(alpha));
        var pins = gi >= 0 ? _comp.Netlist.Gates[gi] : null;
        bool PinOn(int pin) => gi >= 0 && (pin == GatePins.Out ? _sim.GateOut[gi] : NetOn(pins![pin]));

        float pr = _zoom * 0.2f;
        for (int pin = 0; pin < 3; pin++)
        {
            int side = GatePins.Side(pin, rot);
            var d = Hex.SideDir(side) * Hex.Apothem * _zoom;
            if (gi >= 0 && _board.Connects(h, side)) _b.Line(p + d * 0.62f, p + d * 1.01f, _zoom * 0.3f, Signal(PinOn(pin)));
            _b.Line(p, p + d * 0.62f, MathF.Max(2, _zoom * 0.07f), (gi >= 0 ? Signal(PinOn(pin)) : Theme.Dim).WithAlpha(alpha));
        }
        _b.Circle(p.X, p.Y, MathF.Max(3, _zoom * 0.14f), Theme.GateEdge.WithAlpha(alpha), 12);
        for (int pin = 0; pin < 3; pin++)
        {
            var pp = p + Hex.SideDir(GatePins.Side(pin, rot)) * Hex.Apothem * _zoom * 0.62f;
            bool on = PinOn(pin), input = pin != GatePins.Out;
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
        if (!input && _selRow >= 0 && c.Index < Level.Tests[_selRow].Out.Length && Level.Tests[_selRow].Checks(c.Index))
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
                _b.TextCentered(!Level.Tests[_selRow].Checks(c.Index) ? "-" : Level.Tests[_selRow].Out[c.Index] ? "1" : "0", p.X, lampY, 1, on ? Theme.Bg : Theme.Text);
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
        _b.Text("NOR", 18, 18, 3, Theme.Accent);
        Button(new RectF(130, 12, 90, 32), "MENU", ToMenu);

        float x = SideW;
        Button(new RectF(x, 12, 40, 32), "<", PrevLevel, enabled: _li != 0);
        x += 46;
        string title = Level.Sandbox ? "SANDBOX" : $"{_li + 1}. {Level.Name}";
        var tr = new RectF(x, 12, 300, 32);
        Button(tr, title, () => _showLevels = true);
        x += 306;
        Button(new RectF(x, 12, 40, 32), ">", NextLevel, enabled: _li < _levels.Count - 1 && Unlocked(_li + 1));

        float rx = _W - 16;
        if (!Level.Sandbox)
        {
            rx -= 100;
            Button(new RectF(rx, 12, 100, 32), Playing ? "SKIP" : "TEST", RunTests, selected: Playing);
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
        y += (nTools + 2) / 3 * 38;

        // blueprints, and chips in the sandbox
        {
            float hw = Level.Sandbox ? (w - 6) / 2 : w;
            var r = new RectF(x, y, hw, 32);
            Button(r, $"BLUEPRINTS {_save.Blueprints.Count}", () => OpenList(blueprints: true, chips: false), selected: _pasting is not null, scale: Small);
            _b.Text("B", r.X + 5, r.Y + 4, Small, Theme.Dim);
            if (Level.Sandbox)
            {
                r = new RectF(x + hw + 6, y, hw, 32);
                Button(r, $"CHIPS {_save.Chips.Count}", () => OpenList(blueprints: false, chips: true), selected: _placingChip is not null, scale: Small);
                _b.Text("K", r.X + 5, r.Y + 4, Small, Theme.Dim);
            }
            y += 38;
            if (Level.Sandbox)
            {
                r = new RectF(x, y, w, 32);
                Button(r, $"SAVES {_save.SandboxSaves.Count}", () => OpenSaves(true), scale: Small);
                _b.Text("O", r.X + 5, r.Y + 4, Small, Theme.Dim);
                y += 38;
            }
            y += 10;
        }

        // the gate legend: a small gate and what it does
        {
            float gz = 34;
            var gp = new Vector2(x + gz, y + gz * 0.95f);
            float savedZoom = _zoom;
            _zoom = gz;
            DrawGate(default, gp, _rot, -1, 1);
            _zoom = savedZoom;
            float tx = x + gz * 2 + 14;
            _b.Text($"THE NOR GATE (R: rotate, now {_rot * 60})", tx, y - 2, Small, Theme.Dim2);
            string[] lines = ["Q is on only when", "A and B are both off.", "A pin with nothing on", "it reads 0."];
            for (int i = 0; i < 4; i++) _b.Text(lines[i], tx, y + 18 + i * LineH, Small, Theme.Text);
            y += gz * 2 + 24;
        }

        // the level
        var save = _save.For(Level.Id);
        string head = Level.Sandbox ? "SANDBOX" : Level.Name;
        _b.Text(head, x, y, 2.5f, save.Solved ? Theme.Pass : Theme.Text);
        y += 26;
        string stats = Level.Sandbox
            ? $"GATES: {_board.GateCount}" + (_board.ChipCount > 0 ? $"  CHIPS: {_board.ChipCount}" : "")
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
        // the speed the tests (and the board) step at
        Button(new RectF(x, y, 32, 26), "-", () => _speedIdx = Math.Max(0, _speedIdx - 1), enabled: _speedIdx > 0, scale: Small);
        Button(new RectF(x + w - 32, y, 32, 26), "+", () => _speedIdx = Math.Min(Speeds.Length - 1, _speedIdx + 1), enabled: _speedIdx < Speeds.Length - 1, scale: Small);
        string spd = $"SPEED {Speeds[_speedIdx]} STEPS/S" + (_paused ? " (PAUSED)" : "");
        _b.TextCentered(spd, x + w / 2, y + 13, Small, _paused ? Theme.Warn : Theme.Dim2);
        y += 34;
        if (Playing)
        {
            int failed = _results!.Count(r => r is RowResult.Fail or RowResult.Unstable);
            _b.Text($"TESTING ROW {_playRow + 1} OF {lv.Tests.Count}" + (failed > 0 ? $", {failed} FAILED" : ""), x, y, Small, failed > 0 ? Theme.Fail : Theme.Accent);
            y += LineH;
            _b.Text("T: skip to the end. Esc: stop. Space: pause, .: step.", x, y, Small, Theme.Dim);
            y += LineH + 6;
        }
        _b.Text(lv.Sequential ? "TESTS (in order, state kept)" : "TESTS (click a row to try it)", x, y, Small, Theme.Dim2);
        y += LineH + 4;
        for (int k = 0; k < nIn + nOut; k++)
            _b.Text(Fit(k < nIn ? lv.Inputs[k] : lv.Outputs[k - nIn]), colX[k], y, Small, k < nIn ? Theme.Accent : Theme.Warn);
        y += LineH + 2;
        _tableRows = Math.Max(1, (int)((bottom - y) / rowH));
        if (Playing)
        {
            if (_playRow < _tableTop) _tableTop = _playRow;
            else if (_playRow >= _tableTop + _tableRows) _tableTop = _playRow - _tableRows + 1;
        }
        _tableTop = Math.Clamp(_tableTop, 0, Math.Max(0, lv.Tests.Count - _tableRows));
        if (_tableTop > 0 || _tableTop + _tableRows < lv.Tests.Count)
        {
            string more = $"ROWS {_tableTop + 1}-{Math.Min(lv.Tests.Count, _tableTop + _tableRows)} OF {lv.Tests.Count} (SCROLL)";
            _b.Text(more, x + w - Batch2D.TextWidth(more, 1) - 4, y - LineH - 2, 1, Theme.Dim);
        }
        for (int r = _tableTop; r < lv.Tests.Count && y + rowH <= bottom; r++)
        {
            var row = new RectF(x, y, w, rowH - 2);
            bool hover = row.Contains(_mouse);
            if (r == _selRow || hover) _b.Rect(row.X, row.Y, row.W, row.H, r == _selRow ? Theme.RowHi : Theme.RowHover);
            var t = lv.Tests[r];
            float ty = y + (rowH - 2 - 7 * vs) / 2;
            for (int k = 0; k < nIn + nOut; k++)
            {
                bool v = k < nIn ? t.In[k] : t.Out[k - nIn];
                bool care = k < nIn || t.Checks(k - nIn);
                _b.Text(!care ? "-" : v ? "1" : "0", colX[k] + (colW[k] - Batch2D.TextWidth("0", vs)) / 2, ty, vs, v && care ? Theme.Text : Theme.Dim2);
            }
            if (r == _playRow && !_playJudged)
            {
                string st = $"STEP {_playSteps}";
                _b.Text(st, x + w - Batch2D.TextWidth(st, Small) - 6, y + (rowH - 2 - 7 * Small) / 2, Small, Theme.Accent);
            }
            else if (_results is not null && _results[r] != RowResult.NotRun)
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
        if (_naming is not null) return $"Type a name for the {(_namingSave ? "save" : _toChip is not null ? "chip" : "blueprint")}. Enter saves, Esc cancels.";
        if (_showSaves) return "Click a save to load it (Ctrl+Z puts back the board you had). SAVE BOARD saves this one; a name in use is replaced. Esc closes.";
        if (_showBlueprints) return "Click a blueprint to place it. Save new ones by Shift+dragging over part of a circuit and pressing Ctrl+S. Esc closes.";
        if (_showChips) return "Click a chip to place it. Make new ones by Shift+dragging over a circuit with its IN and OUT terminals and pressing Ctrl+P. Esc closes.";
        if (_pasting is not null)
            return "Click to place" + (_pasting.Name.Length > 0 ? " " + _pasting.Name : "") + $" ({_pasting.Describe()}). R turns it. Keep clicking to place more. Right-click or Esc stops.";
        if (_placingChip is { } placing)
            return $"Click to place {placing.Name} ({placing.Describe()}). R turns it. Keep clicking to place more. Right-click or Esc stops.";
        if (_selecting) return "Selecting: every cell whose middle is inside the box. Chips count when all of them is inside.";
        if (_hasSel)
            return "Ctrl+C copy  Ctrl+X cut  Del delete  Ctrl+S save as blueprint" + (Level.Sandbox ? "  Ctrl+P package as chip" : "") + "  Esc deselect";
        if (!OverBoard(out var h)) return "Drag: paint  Right drag: erase  Middle drag: pan  Wheel: zoom  Space: pause  [ ]: speed  T: test  L: levels  M: menu";
        var c = _board.Get(h);
        if (c is null) return _board.InBounds(h) ? "Empty" : "Off the board";
        switch (c.Kind)
        {
            case CellKind.Paint:
                return NetShorted(_comp.CellNet[h])
                    ? "SHORT CIRCUIT: more than one output drives this painted area. It can have only one; right-drag to erase."
                    : $"Paint: {(NetOn(_comp.CellNet[h]) ? "ON" : "off")}. It joins everything it touches";
            case CellKind.Bridge:
                return $"Bridge: {(NetOn(_comp.CellNet[h]) ? "ON" : "off")}. It carries a signal over the hex between its ends, reaching each end from its outer side. R or a click with BRIDGE turns it";
            case CellKind.In: return $"Input {TerminalName(c)}: click to toggle";
            case CellKind.Out: return $"Output {TerminalName(c)}: {(NetOn(_comp.CellNet[h]) ? "ON" : "off")}";
            case CellKind.Clock:
                return $"Clock: {ClockRate.HalfPeriod(c.Index)} steps off, {ClockRate.HalfPeriod(c.Index)} on, now {(NetOn(_comp.CellNet[h]) ? "ON" : "off")}   Click: slower  Shift+click: faster";
            case CellKind.Chip when c.Chip is { } def:
            {
                int side = Hex.SideToward(ToBoard(_mouse) - h.Center);
                if (ChipLayout.PinAt(def, c.Rot, c.Index, side) is { } pin)
                {
                    bool on = NetOn(_comp.PinNet.GetValueOrDefault((h, side), -1));
                    return $"Chip {def.Name} {(pin.Output ? "output" : "input")} {(pin.Output ? def.Outputs : def.Inputs)[pin.Index]}: {(on ? "ON" : "off")}";
                }
                return $"Chip {def.Name}: {def.Describe()}. Its gates take a step each, as on the board. Right-drag erases it.";
            }
            case CellKind.Gate:
            {
                int side = Hex.SideToward(ToBoard(_mouse) - h.Center);
                int pin = GatePins.PinOnSide(side, c.Rot);
                int gi = _comp.GateIndex[h];
                if (pin < 0) return "NOR gate: this side has no pin, so nothing touches it here   R: rotate";
                bool on = pin == GatePins.Out ? _sim.GateOut[gi] : NetOn(_comp.Netlist.Gates[gi][pin]);
                return $"NOR gate pin {GatePins.Labels[pin]} ({GatePins.LongNames[pin]}): {(on ? "ON" : "off")}   R: rotate";
            }
        }
        return "";
    }

    // ------------------------------------------------------------------ selection, clipboard, blueprints, chips

    /// <summary>The occupied hexes whose middles are inside the selection box (half a hex of slack, so Shift+click takes one).</summary>
    List<Hex> SelectedHexes()
    {
        var lo = Vector2.Min(_selA, _selB) - new Vector2(0.5f);
        var hi = Vector2.Max(_selA, _selB) + new Vector2(0.5f);
        return _board.Cells.Keys.Where(h =>
        {
            var c = h.Center;
            return c.X >= lo.X && c.X <= hi.X && c.Y >= lo.Y && c.Y <= hi.Y;
        }).ToList();
    }

    void SelectAll()
    {
        var pts = _board.Cells.Where(kv => !kv.Value.Locked).Select(kv => kv.Key.Center).ToList();
        if (pts.Count == 0) { Toast("There's nothing on the board to select", Theme.Dim2); return; }
        _selA = new Vector2(pts.Min(p => p.X), pts.Min(p => p.Y));
        _selB = new Vector2(pts.Max(p => p.X), pts.Max(p => p.Y));
        _hasSel = true;
    }

    Blueprint? CaptureSelection()
    {
        if (!_hasSel) { Toast("Nothing selected: Shift+drag over part of the circuit first", Theme.Dim2); return null; }
        var bp = Blueprint.Capture(_board, SelectedHexes());
        if (bp is null) Toast("The selection has nothing in it that can be copied", Theme.Dim2);
        return bp;
    }

    void CopySelection(bool cut)
    {
        if (CaptureSelection() is not { } bp) return;
        _clipboard = bp;
        if (cut) DeleteSelection(toast: false);
        Toast($"{(cut ? "Cut" : "Copied")} {bp.Describe()}. Ctrl+V to paste", Theme.Accent);
    }

    /// <summary>Empties the selection: what a copy would take (not a level's terminals, nor a chip that's only partly inside).</summary>
    void DeleteSelection(bool toast = true)
    {
        if (!_hasSel) return;
        var sel = SelectedHexes();
        var set = sel.ToHashSet();
        var snap = _board.Snapshot();
        bool any = false;
        foreach (var h in sel)
        {
            if (_board.Get(h) is not { Locked: false } c) continue;
            if (c.Kind == CellKind.Chip && !_board.ChipHexes(h, c).All(set.Contains)) continue;
            _board.Remove(h);
            any = true;
        }
        _hasSel = false;
        if (!any) return;
        PushUndo(snap);
        if (toast) Toast("Deleted the selection (Ctrl+Z to undo)", Theme.Dim2);
    }

    void BeginPaste(Blueprint bp)
    {
        if (bp.ChipCount > 0 && !Level.Sandbox)
        {
            Toast("This has chips in it, and chips work only in the sandbox", Theme.Warn);
            return;
        }
        _placingChip = null;
        _pasting = bp;
        _hasSel = false;
        _showBlueprints = false;
    }

    void PasteAt(Hex h)
    {
        var bp = _pasting!;
        if (bp.FitAt(_board, h, Level.Sandbox) == Blueprint.Fit.Blocked)
        {
            Toast("It doesn't fit there: it needs bare hexes, or paint it can replace", Theme.Warn);
            return;
        }
        var snap = _board.Snapshot();
        bp.PasteInto(_board, h, Level.Sandbox);
        PushUndo(snap);
        if (!Level.Sandbox && bp.HasTerminals) Toast("Its inputs, outputs and clocks were left out: those are for the sandbox", Theme.Dim2);
    }

    void SaveSelectionAsBlueprint()
    {
        if (CaptureSelection() is not { } bp) return;
        _toSave = bp;
        _namingSave = false;
        _toChip = null;
        _naming = "";
    }

    /// <summary>Ctrl+P: packages the selection into a chip, then asks for its name.</summary>
    void PackageSelection()
    {
        if (!Level.Sandbox) { Toast("Chips are made and used in the sandbox", Theme.Dim2); return; }
        if (!_hasSel) { Toast("Shift+drag over a circuit with its IN and OUT terminals first, then Ctrl+P", Theme.Dim2); return; }
        var (def, error) = Blueprint.Package(_board, SelectedHexes(), TerminalName);
        if (def is null) { Toast(error!, Theme.Warn); return; }
        _toChip = def;
        _namingSave = false;
        _toSave = null;
        _naming = "";
    }

    void CancelNaming()
    {
        _naming = null;
        _toSave = null;
        _toChip = null;
        _namingSave = false;
    }

    void FinishNaming()
    {
        string name = (_naming ?? "").Trim();
        if (_namingSave)
        {
            if (name.Length == 0) name = DefaultSaveName;
            SaveBoard();
            bool replaced = _save.AddSandboxSave(name, _board, DateTime.Now);
            _save.Write();
            Toast($"{(replaced ? "Replaced" : "Saved")} {name}. O opens your saves", Theme.Pass);
            CancelNaming();
            return;
        }
        if (_toChip is { } def)
        {
            def.Name = name.Length > 0 ? name : $"CHIP {_save.Chips.Count + 1}";
            bool replaced = _save.AddChip(def);
            _save.Write();
            Toast($"{(replaced ? "Replaced" : "Saved")} chip {def.Name} ({def.Describe()}). K to place it", Theme.Pass);
        }
        else if (_toSave is { } bp)
        {
            bp.Name = name.Length > 0 ? name : $"BLUEPRINT {_save.Blueprints.Count + 1}";
            bool replaced = _save.AddBlueprint(bp);
            _save.Write();
            Toast($"{(replaced ? "Replaced" : "Saved")} blueprint {bp.Name} ({bp.Describe()}). B to place it", Theme.Pass);
        }
        CancelNaming();
        _hasSel = false;
    }

    // ------------------------------------------------------------------ named sandbox saves

    string DefaultSaveName => $"SAVE {_save.SandboxSaves.Count + 1}";

    void OpenSaves(bool open)
    {
        _showSaves = open && Level.Sandbox;
        if (_showSaves) _showLevels = _showBlueprints = _showChips = false;
        _listScroll = 0;
        _confirmDeleteSave = null;
    }

    void BeginNamingSave()
    {
        CancelNaming();
        _namingSave = true;
        _naming = "";
    }

    void LoadNamedSave(NamedSave entry)
    {
        var snap = _board.Snapshot();
        _save.LoadSandboxSave(entry, _board);
        PushUndo(snap, check: false);
        _inputs = [];
        _hasSel = _selecting = false;
        _pasting = null;
        _placingChip = null;
        _showSaves = false;
        FitView();
        Toast($"Loaded {entry.Name}. Ctrl+Z puts back the board you had", Theme.Pass);
    }

    void DrawSavesMenu()
    {
        var list = _save.SandboxSaves;
        if (_confirmDeleteSave is not null && !list.Contains(_confirmDeleteSave)) _confirmDeleteSave = null;
        int n = list.Count;
        // newest first
        DrawList("SANDBOX SAVES", "CLICK A SAVE TO LOAD IT. CTRL+Z UNDOES A LOAD. SAVING UNDER A NAME IN USE REPLACES IT.", "NOTHING SAVED YET.", n,
            k =>
            {
                var e = list[n - 1 - k];
                string chips = e.ChipCount > 0 ? $"{e.ChipCount} CHIP{(e.ChipCount == 1 ? "" : "S")}, " : "";
                return (e.Name, $"{chips}{e.GateCount} GATE{(e.GateCount == 1 ? "" : "S")}  -  {e.Saved:yyyy-MM-dd HH:mm}",
                    e.Cells.Select(c => (new Hex(c.Q, c.R), MiniColor(c.Kind))).ToList());
            },
            k => LoadNamedSave(list[n - 1 - k]),
            k => ReferenceEquals(_confirmDeleteSave, list[n - 1 - k]),
            k => _confirmDeleteSave = list[n - 1 - k],
            k =>
            {
                var e = list[n - 1 - k];
                Toast($"Deleted {e.Name}", Theme.Dim2);
                list.Remove(e);
                _confirmDeleteSave = null;
                _save.Write();
            },
            () => _confirmDeleteSave = null,
            () => _showSaves = false,
            ("SAVE BOARD", BeginNamingSave));
    }

    void OpenList(bool blueprints, bool chips)
    {
        _showBlueprints = blueprints;
        _showChips = chips && Level.Sandbox;
        if (_showBlueprints || _showChips) _showLevels = false;
        _listScroll = 0;
        _confirmDeleteBp = null;
        _confirmDeleteChip = null;
    }

    void PlaceChipAt(Hex h)
    {
        var def = _placingChip!;
        var at = ChipLayout.CentredAnchor(def, _chipRot, h);
        if (!_board.CanPlaceChip(at, def, _chipRot))
        {
            Toast("It doesn't fit there: a chip needs bare hexes, or paint", Theme.Warn);
            return;
        }
        var snap = _board.Snapshot();
        _board.PlaceChip(at, def, _chipRot);
        PushUndo(snap);
    }

    void DrawSelection()
    {
        if (!_hasSel) return;
        var a = ToScreen(Vector2.Min(_selA, _selB));
        var b = ToScreen(Vector2.Max(_selA, _selB));
        _b.Rect(a.X, a.Y, b.X - a.X, b.Y - a.Y, Theme.Accent.WithAlpha(0.06f));
        _b.RectOutline(a.X, a.Y, b.X - a.X, b.Y - a.Y, 1.5f, Theme.Accent.WithAlpha(0.8f));
        foreach (var h in SelectedHexes())
            HexOutline(ToScreen(h.Center), _zoom * 0.96f, MathF.Max(1.5f, _zoom * 0.06f), Theme.Accent);
    }

    void DrawPasteGhost(Hex at)
    {
        var bp = _pasting!;
        var col = bp.FitAt(_board, at, Level.Sandbox) switch
        {
            Blueprint.Fit.Fits => Theme.Accent,
            Blueprint.Fit.ReplacesPaint => Theme.Warn,
            _ => Theme.Fail,
        };
        foreach (var (rel, c) in bp.Cells)
        {
            var p = ToScreen((at + rel).Center);
            bool left = !Level.Sandbox && c.Kind is CellKind.In or CellKind.Out or CellKind.Clock;
            HexFill(p, _zoom * 0.92f, col.WithAlpha(left ? 0.06f : c.Kind == CellKind.Paint ? 0.2f : 0.3f));
            if (c.Kind != CellKind.Paint)
                HexOutline(p, _zoom * 0.9f, MathF.Max(1.5f, _zoom * 0.05f), col.WithAlpha(left ? 0.25f : 0.8f));
        }
    }

    /// <summary>
    /// A chip: its parts joined into one body, a pin on each pin side (inputs ringed like a gate's), and its name.
    /// Live chips light their pins and show what touches them; a ghost (live: false) is just the shape.
    /// </summary>
    void DrawChip(Hex anchor, ChipDef def, int rot, Color4 fill, Color4 edge, bool live)
    {
        int n = ChipLayout.Parts(def);
        var parts = Enumerable.Range(0, n).Select(j => ChipLayout.Part(anchor, rot, j)).ToList();
        var set = parts.ToHashSet();
        float r = _zoom * 0.95f, t = MathF.Max(1.5f, _zoom * 0.06f);
        var pins = new List<(Hex H, int Side, bool Output, int Index)>();
        for (int i = 0; i < def.Inputs.Count; i++) { var (j, s) = ChipLayout.InputPin(def, rot, i); pins.Add((parts[j], s, false, i)); }
        for (int o = 0; o < def.Outputs.Count; o++) { var (j, s) = ChipLayout.OutputPin(def, rot, o); pins.Add((parts[j], s, true, o)); }
        bool PinOn((Hex H, int Side, bool, int) pin) => live && NetOn(_comp.PinNet.GetValueOrDefault((pin.H, pin.Side), -1));

        foreach (var pin in pins)
            if (live && _board.Connects(pin.H, pin.Side))
            {
                var p = ToScreen(pin.H.Center);
                var d = Hex.SideDir(pin.Side) * Hex.Apothem * _zoom;
                _b.Line(p + d * 0.62f, p + d * 1.01f, _zoom * 0.3f, Signal(PinOn(pin)));
            }

        int ax = ChipLayout.Axis(rot);
        foreach (var h in parts) HexFill(ToScreen(h.Center), r, fill);
        for (int j = 0; j + 1 < n; j++)
        {
            // close the seam between neighbouring parts
            var a = ToScreen(parts[j].Center);
            var b = ToScreen(parts[j + 1].Center);
            _b.Quad(a + Hex.Corner(ax) * r, a + Hex.Corner(ax + 1) * r, b + Hex.Corner(ax + 3) * r, b + Hex.Corner(ax + 4) * r, fill);
        }
        foreach (var h in parts)
        {
            var p = ToScreen(h.Center);
            for (int s = 0; s < 6; s++)
            {
                if (set.Contains(h.Neighbor(s))) continue;
                var c0 = p + Hex.Corner(s) * r;
                var c1 = p + Hex.Corner(s + 1) * r;
                _b.Line(c0, c1, t, edge);
                _b.Circle(c0.X, c0.Y, t / 2, edge, 8);
                _b.Circle(c1.X, c1.Y, t / 2, edge, 8);
            }
        }

        float pr = _zoom * 0.2f;
        foreach (var pin in pins)
        {
            var pp = ToScreen(pin.H.Center) + Hex.SideDir(pin.Side) * Hex.Apothem * _zoom * 0.62f;
            bool on = PinOn(pin);
            var pf = on ? Theme.On : pin.Output ? Theme.PinOff : Theme.Accent.WithAlpha(0.35f);
            _b.Circle(pp.X, pp.Y, pr, live ? pf : edge.WithAlpha(0.4f), 16);
            if (!pin.Output) _b.Ring(pp.X, pp.Y, pr, MathF.Max(1, _zoom * 0.03f), live ? Theme.Accent : edge, 16);
            if (live && _zoom >= 34)
                _b.TextCentered((pin.Output ? def.Outputs : def.Inputs)[pin.Index], pp.X, pp.Y, 1, on ? Theme.Bg : Theme.Text);
        }

        if (_zoom >= 16 && def.Name.Length > 0)
        {
            var mid = parts.Aggregate(Vector2.Zero, (acc, h) => acc + h.Center) / n;
            var m = ToScreen(mid);
            float scale = Math.Clamp(MathF.Min(_zoom * 0.9f / Batch2D.TextWidth(def.Name, 1), _zoom * 0.03f), 0.5f, 2.5f);
            _b.TextCentered(def.Name, m.X, m.Y, scale, live ? Theme.Text : edge);
        }
    }

    /// <summary>Hexes at offsets, drawn small and fitted into a box: a blueprint's or chip's picture in a menu.</summary>
    void DrawMiniHexes(IReadOnlyList<(Hex H, Color4 C)> cells, RectF box)
    {
        if (cells.Count == 0) return;
        var pts = cells.Select(c => c.H.Center).ToList();
        float x0 = pts.Min(p => p.X) - 1, x1 = pts.Max(p => p.X) + 1, y0 = pts.Min(p => p.Y) - 1, y1 = pts.Max(p => p.Y) + 1;
        float s = MathF.Min(box.W / (x1 - x0), box.H / (y1 - y0));
        var off = new Vector2(box.X + (box.W - (x1 - x0) * s) / 2 - x0 * s, box.Y + (box.H - (y1 - y0) * s) / 2 - y0 * s);
        for (int i = 0; i < cells.Count; i++) HexFill(off + pts[i] * s, s * 0.92f, cells[i].C);
    }

    static Color4 MiniColor(CellKind k) => k switch
    {
        CellKind.Gate => Theme.GateEdge,
        CellKind.Chip => Theme.Accent,
        CellKind.In or CellKind.Out or CellKind.Clock => Theme.Warn,
        CellKind.Bridge => Theme.Dim2,
        _ => Theme.PaintOff,
    };

    /// <summary>
    /// A menu of saved things: click a row to use it, DEL (then YES) to delete it. Rows are info(k) = name, detail
    /// and picture; confirming(k) says whether row k is waiting for YES or NO.
    /// </summary>
    void DrawList(string title, string help, string empty, int count, Func<int, (string Name, string Detail, List<(Hex, Color4)> Picture)> info,
                  Action<int> pick, Func<int, bool> confirming, Action<int> askDelete, Action<int> delete, Action cancelDelete, Action close,
                  (string Label, Action Act)? extra = null)
    {
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.65f));
        const float rh = 56, gap = 8;
        float pw = MathF.Min(760, _W - 40);
        float ph = MathF.Min(Math.Max(1, count) * (rh + gap) - gap + 150, _H - 20);
        float px = (_W - pw) / 2, py = MathF.Max(10, (_H - ph) / 2);
        _b.RoundRect(px, py, pw, ph, 10, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 10, 1, Theme.PanelEdge);
        _b.Text(title, px + 24, py + 22, 3, Theme.Accent);
        _b.Text(help, px + 24, py + 56, Small, Theme.Dim2);
        Button(new RectF(px + pw - 24 - 44, py + 16, 44, 34), "X", close);
        if (extra is { } ex) Button(new RectF(px + pw - 24 - 44 - 12 - 160, py + 16, 160, 34), ex.Label, ex.Act);
        if (count == 0)
        {
            _b.Text(empty, px + 24, py + 96, 2, Theme.Dim);
            return;
        }
        float top = py + 84, bottom = py + ph - 16;
        float maxScroll = MathF.Max(0, count * (rh + gap) - gap - (bottom - top));
        _listScroll = MathF.Min(_listScroll, maxScroll);
        for (int k = 0; k < count; k++)
        {
            int i = k;
            var r = new RectF(px + 24, top + k * (rh + gap) - _listScroll, pw - 48, rh);
            if (r.Y < top - 1 || r.Y + r.H > bottom + 1) continue;   // whole rows only
            var (name, detail, picture) = info(k);
            bool hover = r.Contains(_mouse);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 8, hover ? Theme.ButtonHi : Theme.Button);
            DrawMiniHexes(picture, new RectF(r.X + 8, r.Y + 6, 80, rh - 12));
            _b.Text(name, r.X + 100, r.Y + 12, 2, Theme.Text);
            _b.Text(detail, r.X + 100, r.Y + 34, Small, Theme.Dim2);
            float right = r.X + r.W, by = r.Y + (rh - 26) / 2;
            if (confirming(k))
            {
                // deleting can't be undone, so it takes a second click
                _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 8, 2, Theme.Fail);
                const string q = "DELETE FOR GOOD?";
                _b.Text(q, right - 56 - 56 - 16 - Batch2D.TextWidth(q, Small) - 10, by + 8, Small, Theme.Fail);
                Button(new RectF(right - 56 - 56 - 10, by, 56, 26), "YES", () => delete(i), scale: Small);
                Button(new RectF(right - 56, by, 46, 26), "NO", cancelDelete, scale: Small);
                _buttons.Add((r, cancelDelete));
                continue;
            }
            Button(new RectF(right - 56, by, 46, 26), "DEL", () => askDelete(i), scale: Small);
            _buttons.Add((r, () => pick(i)));
        }
    }

    void DrawBlueprintMenu()
    {
        var list = _save.Blueprints;
        if (_confirmDeleteBp is not null && !list.Contains(_confirmDeleteBp)) _confirmDeleteBp = null;
        DrawList("BLUEPRINTS", "CLICK ONE TO PLACE IT (R TURNS IT). SHIFT+DRAG AND CTRL+S SAVES A NEW ONE.", "NOTHING SAVED YET.", list.Count,
            k =>
            {
                var bp = list[k];
                int cells = bp.Cells.Count;
                string chips = bp.ChipCount > 0 ? $"{bp.ChipCount} CHIP{(bp.ChipCount == 1 ? "" : "S")}, " : "";
                return (bp.Name, $"{chips}{bp.GateCount} GATE{(bp.GateCount == 1 ? "" : "S")}, {cells} CELL{(cells == 1 ? "" : "S")}",
                    bp.Cells.Select(c => (new Hex(c.Q, c.R), MiniColor(c.Kind))).ToList());
            },
            k => BeginPaste(_save.LoadBlueprint(list[k])),
            k => ReferenceEquals(_confirmDeleteBp, list[k]),
            k => _confirmDeleteBp = list[k],
            k =>
            {
                Toast($"Deleted blueprint {list[k].Name}", Theme.Dim2);
                list.RemoveAt(k);
                _confirmDeleteBp = null;
                _save.Write();
            },
            () => _confirmDeleteBp = null,
            () => _showBlueprints = false);
    }

    void DrawChipMenu()
    {
        var list = _save.ChipMenu;
        DrawList("CHIPS", "CLICK ONE TO PLACE IT (R TURNS IT). SHIFT+DRAG OVER A CIRCUIT AND CTRL+P MAKES A NEW ONE.", "NO CHIPS MADE YET.", list.Count,
            k =>
            {
                var d = list[k];
                var pic = Enumerable.Range(0, ChipLayout.Parts(d)).Select(j => (ChipLayout.Part(default, 0, j), Theme.Accent)).ToList();
                return (d.Name, d.Describe().ToUpperInvariant() + "  -  IN: " + string.Join(" ", d.Inputs) + "  OUT: " + string.Join(" ", d.Outputs), pic);
            },
            k =>
            {
                _placingChip = list[k];
                _pasting = null;
                _hasSel = false;
                _showChips = false;
            },
            k => _confirmDeleteChip == list[k].Id,
            k => _confirmDeleteChip = list[k].Id,
            k =>
            {
                Toast($"Deleted chip {list[k].Name} from the menu (ones on the board stay)", Theme.Dim2);
                _save.Chips.Remove(list[k].Id);
                _confirmDeleteChip = null;
                _save.Write();
            },
            () => _confirmDeleteChip = null,
            () => _showChips = false);
    }

    void DrawNamePrompt()
    {
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.55f));
        bool chip = _toChip is not null, save = _namingSave;
        float pw = MathF.Min(620, _W - 40), ph = 190;
        float px = (_W - pw) / 2, py = (_H - ph) / 2;
        _b.RoundRect(px, py, pw, ph, 10, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 10, 1, Theme.PanelEdge);
        _b.Text(save ? "NAME THE SAVE" : chip ? "NAME THE CHIP" : "NAME THE BLUEPRINT", px + 24, py + 22, 3, Theme.Accent);
        string what = save ? $"{_board.GateCount} gates, {_board.ChipCount} chips" : chip ? _toChip!.Describe() : _toSave?.Describe() ?? "";
        _b.Text(what.ToUpperInvariant(), px + 24, py + 56, Small, Theme.Dim2);
        var box = new RectF(px + 24, py + 80, pw - 48, 40);
        _b.RoundRect(box.X, box.Y, box.W, box.H, 6, Theme.Bg);
        _b.RoundRectOutline(box.X, box.Y, box.W, box.H, 6, 1.5f, Theme.Accent);
        string text = _naming ?? "";
        string shown = text + ((int)(_time * 2) % 2 == 0 ? "_" : " ");
        _b.Text(shown, box.X + 12, box.Y + (box.H - 14) / 2, 2, Theme.Text);
        string fallback = save ? DefaultSaveName : chip ? $"CHIP {_save.Chips.Count + 1}" : $"BLUEPRINT {_save.Blueprints.Count + 1}";
        _b.Text($"ENTER SAVES, ESC CANCELS. LEFT EMPTY, IT'S {fallback}. A NAME IN USE IS REPLACED.", px + 24, py + 132, Small, Theme.Dim);
        Button(new RectF(px + pw - 24 - 100, py + ph - 44, 100, 30), "SAVE", FinishNaming, scale: Small);
        Button(new RectF(px + pw - 24 - 100 - 10 - 100, py + ph - 44, 100, 30), "CANCEL", CancelNaming, scale: Small);
    }

    /// <summary>Shows the next (+1) or previous (-1) chapter in the level menu, if it's open to play.</summary>
    void PageLevels(int d)
    {
        int page = (_levelPage < 0 ? Levels.ChapterOf(_li) : _levelPage) + d;
        if (page >= 0 && page < Levels.Chapters.Length && Unlocked(Levels.ChapterStart(page))) _levelPage = page;
    }

    /// <summary>The level menu: one chapter at a time, picked with the tabs (or Left / Right), opening on the current puzzle's.</summary>
    void DrawLevelMenu()
    {
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.65f));
        if (_levelPage < 0) _levelPage = Levels.ChapterOf(Math.Max(0, _li));
        int chapters = Levels.Chapters.Length;
        int first = Levels.ChapterStart(_levelPage), count = Math.Min(Levels.PerChapter, _levels.Count - first);
        float pw = 640, rowH = 40, tabH = 40;
        float ph = 66 + tabH + 50 + (count + 1) * (rowH + 6) + 14;
        float px = (_W - pw) / 2, py = MathF.Max(20, (_H - ph) / 2);
        _b.RoundRect(px, py, pw, ph, 10, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 10, 1, Theme.PanelEdge);
        _b.Text("LEVELS", px + 24, py + 22, 3, Theme.Accent);

        // a tab per chapter: its number and how many of its puzzles are solved
        float tw = (pw - 48 - (chapters - 1) * 6) / chapters;
        for (int ch = 0; ch < chapters; ch++)
        {
            int start = Levels.ChapterStart(ch), page = ch;
            int n = Math.Min(Levels.PerChapter, _levels.Count - start);
            int solved = _levels.Skip(start).Take(n).Count(l => _save.For(l.Id).Solved);
            bool open = Unlocked(start);
            var r = new RectF(px + 24 + ch * (tw + 6), py + 66, tw, tabH);
            bool hover = open && r.Contains(_mouse);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 5, ch == _levelPage ? Theme.ButtonSel : hover ? Theme.ButtonHi : open ? Theme.Button : Theme.Panel);
            _b.Text($"{ch + 1}", r.X + 10, r.Y + 13, 2, open ? Theme.Text : Theme.Dim);
            string right = open ? $"{solved}/{n}" : "-";
            _b.Text(right, r.X + r.W - Batch2D.TextWidth(right, Small) - 8, r.Y + (r.H - 7 * Small) / 2, Small,
                solved == n ? Theme.Pass : Theme.Dim2);
            _buttons.Add((r, () => { if (open) _levelPage = page; }));
        }
        float y = py + 66 + tabH + 16;
        _b.Text($"CHAPTER {_levelPage + 1}: {Levels.Chapters[_levelPage]}", px + 24, y, 2, Theme.Text);
        string keys = "LEFT / RIGHT: CHAPTER";
        _b.Text(keys, px + pw - 24 - Batch2D.TextWidth(keys, Small), y + 2, Small, Theme.Dim);
        y += 34;

        for (int i = first; i < first + count; i++)
        {
            int k = i;
            var lv = _levels[i];
            var s = _save.For(lv.Id);
            var r = new RectF(px + 24, y, pw - 48, rowH);
            bool open = Unlocked(i);
            bool hover = open && r.Contains(_mouse);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 5, i == _li ? Theme.ButtonSel : hover ? Theme.ButtonHi : open ? Theme.Button : Theme.Panel);
            _b.Text($"{i + 1}. {lv.Name}", r.X + 14, r.Y + 13, 2, s.Solved ? Theme.Pass : open ? Theme.Text : Theme.Dim);
            string right = s.Solved ? $"BEST {s.Best} / PAR {lv.Par}" : open ? $"PAR {lv.Par}" : "LOCKED";
            _b.Text(right, r.X + r.W - Batch2D.TextWidth(right, Small) - 14, r.Y + (r.H - 7 * Small) / 2, Small, Theme.Dim2);
            _buttons.Add((r, () => SwitchTo(k)));
            y += rowH + 6;
        }
        var sr = new RectF(px + 24, y, pw - 48, rowH);
        Button(sr, "SANDBOX", () => SwitchTo(-1), selected: _li < 0);
    }

    // ------------------------------------------------------------------ title screen

    /// <summary>The puzzle CONTINUE opens: the one on the board, or (from the sandbox) the first unsolved one.</summary>
    int ContinueIndex => _li >= 0 ? _li : FirstUnsolved;

    /// <summary>The first puzzle not yet solved (always unlocked), or the last one once every puzzle is.</summary>
    int FirstUnsolved => _levels.FindIndex(l => !_save.For(l.Id).Solved) is var u and >= 0 ? u : LastUnlocked;

    void ToMenu()
    {
        SaveBoard();
        _showLevels = _showBlueprints = _showChips = _showSaves = false;
        _naming = null;
        _painting = _erasing = _panning = _selecting = false;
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
        const float hr = 15, gz = 62;
        var (tw, th) = WireTextSize("NOR", hr);
        float total = gz * 2 + 48 + tw;
        var gp = new Vector2(cx - total / 2 + gz, titleY + th / 2);
        DrawTitleGate(gp, gz);
        DrawWireText("NOR", cx - total / 2 + gz * 2 + 48, titleY, hr, Theme.On);
        float y = titleY + th + 30;
        _b.TextCentered("ONE GATE, PAINTED HEXES", cx, y, 2.5f, Theme.Dim2);
        y += 46;

        // the choices
        int solved = _levels.Count(l => _save.For(l.Id).Solved);
        int ci = ContinueIndex;
        bool started = solved > 0 || _save.Levels.Values.Any(s => s.Cells.Count > 0);
        float bw = 460, bh = 62;
        MenuChoice(new RectF(cx - bw / 2, y, bw, bh), started ? "CONTINUE" : "PLAY",
            $"{ci + 1}. {_levels[ci].Name}  -  {solved} OF {_levels.Count} SOLVED", () => OpenFromMenu(ci), primary: true);
        y += bh + 12;
        MenuChoice(new RectF(cx - bw / 2, y, bw, bh), "SELECT LEVEL", $"{_levels.Count} PUZZLES IN {Levels.Chapters.Length} CHAPTERS, ALL FROM ONE KIND OF GATE",
            () => OpenFromMenu(ci, showLevels: true));
        y += bh + 12;
        MenuChoice(new RectF(cx - bw / 2, y, bw, bh), "SANDBOX", "AN OPEN BOARD WITH NO EDGES AND NO GOALS", () => OpenFromMenu(-1));
        y += bh + 12;
        MenuChoice(new RectF(cx - bw / 2, y, bw, bh), "QUIT", "", () => _win.Close());
        y += bh + 34;

        // progress: a hex per puzzle, lit once it's solved; click one to open it
        _b.TextCentered($"PROGRESS  {solved} / {_levels.Count}", cx, y, 1.5f, Theme.Dim2);
        y += 30;
        // rows of whole chapters, as many as fit across, with a gap between chapters
        const float pr = 12, step = pr * 2.1f, chapGap = 12;
        int perRow = Levels.PerChapter;
        while (perRow * 2 <= _levels.Count && (perRow * 2) * step + (perRow * 2 / Levels.PerChapter - 1) * chapGap < _W - 80) perRow *= 2;
        int rowsN = (_levels.Count + perRow - 1) / perRow;
        float rowW = (perRow - 1) * step + (perRow / Levels.PerChapter - 1) * chapGap;
        float rowStep = pr * 2 + pr * 0.9f + 8;
        string? tip = null;
        for (int i = 0; i < _levels.Count; i++)
        {
            int k = i, col = i % perRow, row = i / perRow;
            var lv = _levels[i];
            var s = _save.For(lv.Id);
            var c = new Vector2(cx - rowW / 2 + col * step + col / Levels.PerChapter * chapGap,
                                y + row * rowStep + (col % 2 == 0 ? 0 : pr * 0.9f));   // staggered like a hex row
            var r = new RectF(c.X - pr, c.Y - pr, pr * 2, pr * 2);
            bool open = Unlocked(i);
            bool hover = r.Contains(_mouse);
            HexFill(c, pr, s.Solved ? Theme.On : hover && open ? Theme.ButtonHi : open ? Theme.Panel : Theme.Bg);
            HexOutline(c, pr, 2, i == ci ? Theme.Accent : s.Solved ? Theme.On : Theme.PanelEdge);
            _b.TextCentered((i + 1).ToString(), c.X, c.Y, 1, s.Solved ? Theme.Bg : open ? Theme.Dim2 : Theme.Dim);
            if (open) _buttons.Add((r, () => OpenFromMenu(k)));
            if (hover)
                tip = open ? $"{i + 1}. {lv.Name}  -  PAR {lv.Par}" + (s.Solved ? $"  BEST {s.Best}" : "  NOT SOLVED")
                           : $"{i + 1}. LOCKED  -  SOLVE {i}. {_levels[i - 1].Name} FIRST";
        }
        y += (rowsN - 1) * rowStep;
        y += pr * 2 + 26;
        if (tip is not null) _b.TextCentered(tip, cx, y, 1.5f, Theme.Text);

        _b.TextCentered("UP/DOWN AND ENTER CHOOSE    L LEVELS    S SANDBOX    M RETURNS HERE FROM A BOARD", cx, _H - 26, 1.5f, Theme.Dim);
    }

    /// <summary>
    /// The title's letters, wired on a patch of board: each is W columns of flat-topped hexes, and a letter is a few
    /// wires, each a chain of neighbouring cells. Even columns hold half-rows 1, 3, 5, 7, odd columns half-rows 0, 2,
    /// 4, 6, 8, so a wire runs straight up and down or at 30 degrees, as wires on the board do. Cells are (column, half-row).
    /// </summary>
    static readonly Dictionary<char, (int W, (int C, int H)[][] Wires)> WireGlyphs = new()
    {
        ['G'] = (3, [[(2, 1), (1, 0), (0, 1), (0, 3), (0, 5), (0, 7), (1, 8), (2, 7), (2, 5), (1, 4)]]),
        ['A'] = (4, [[(0, 7), (0, 5), (0, 3), (0, 1), (1, 0), (2, 1), (3, 2), (3, 4), (3, 6), (3, 8)], [(0, 5), (1, 4), (2, 5), (3, 4)]]),
        ['T'] = (3, [[(0, 1), (1, 0), (2, 1)], [(1, 0), (1, 2), (1, 4), (1, 6), (1, 8)]]),
        ['E'] = (3, [[(2, 1), (1, 0), (0, 1), (0, 3), (0, 5), (0, 7), (1, 8), (2, 7)], [(0, 5), (1, 4)]]),
        ['S'] = (3, [[(2, 1), (1, 0), (0, 1), (0, 3), (1, 4), (2, 5), (2, 7), (1, 8), (0, 7)]]),
        ['N'] = (4, [[(0, 7), (0, 5), (0, 3), (0, 1), (1, 2), (1, 4), (2, 5), (2, 7), (3, 8), (3, 6), (3, 4), (3, 2), (3, 0)]]),
        ['O'] = (5, [[(0, 1), (0, 3), (0, 5), (0, 7), (1, 8), (2, 9), (3, 8), (4, 7), (4, 5), (4, 3), (4, 1), (3, 0), (2, -1), (1, 0), (0, 1)]]),
        ['R'] = (4, [[(0, 7), (0, 5), (0, 3), (0, 1), (1, 0), (2, 1), (3, 2), (2, 3), (1, 4), (0, 5)], [(1, 4), (2, 5), (3, 6), (3, 8)]]),
        ['D'] = (4, [[(0, 1), (0, 3), (0, 5), (0, 7), (1, 8), (2, 7), (3, 6), (3, 4), (3, 2), (2, 1), (1, 0), (0, 1)]]),
    };

    const int WireTextHalfRows = 9;

    /// <summary>Columns a character takes in <see cref="WireGlyphs"/> letters, without the gap after it.</summary>
    static int WireGlyphWidth(char ch) => WireGlyphs.TryGetValue(ch, out var g) ? g.W : 3;

    /// <summary>
    /// Width and height of text drawn by <see cref="DrawWireText"/> with hexes of circumradius r: columns 1.5r apart,
    /// a column's gap between letters, 9 half-rows tall.
    /// </summary>
    static (float W, float H) WireTextSize(string s, float r)
    {
        int cols = -1;
        foreach (char ch in s) cols += WireGlyphWidth(ch) + 1;
        cols = Math.Max(1, cols);
        return ((cols - 1) * 1.5f * r + 2 * r, (WireTextHalfRows + 1) / 2f * MathF.Sqrt(3) * r);
    }

    /// <summary>Draws text in <see cref="WireGlyphs"/> letters, lit wires on board tiles (other characters leave a gap).</summary>
    void DrawWireText(string s, float x, float y, float r, Color4 c)
    {
        float rowH = MathF.Sqrt(3) * r, t = r * 0.4f;
        int col = 0;
        foreach (char ch in s)
        {
            if (WireGlyphs.TryGetValue(ch, out var glyph))
            {
                int at = col;
                Vector2 P((int C, int H) q) => new(x + r + (at + q.C) * 1.5f * r, y + rowH / 2 + q.H * rowH / 2);
                // the tiles the letter is wired on
                for (int gc = 0; gc < glyph.W; gc++)
                    for (int gh = 0; gh < WireTextHalfRows; gh++)
                        if ((gc + gh) % 2 == 1)
                        {
                            var p = P((gc, gh));
                            HexFill(p, r * 0.96f, Theme.Board);
                            _b.Circle(p.X, p.Y, MathF.Max(1, r * 0.06f), Theme.Hole, 6);
                        }
                // the wires: a soft glow, then the wire, with round joints and ends
                foreach (var (width, wc) in new[] { (t * 2.2f, c.WithAlpha(0.12f)), (t, c) })
                    foreach (var wire in glyph.Wires)
                        for (int i = 0; i < wire.Length; i++)
                        {
                            var p = P(wire[i]);
                            if (i > 0) _b.Line(P(wire[i - 1]), p, width, wc);
                            _b.Circle(p.X, p.Y, width / 2, wc, 14);
                        }
            }
            col += WireGlyphWidth(ch) + 1;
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
    /// The title's gate: every 0.9 s its inputs step through 00, 01, 10, 11, the pins light to match, and its
    /// output, lit only in the first, sends a lit stub out.
    /// </summary>
    void DrawTitleGate(Vector2 p, float z)
    {
        int o = (int)(_time / 0.9) % 4;
        bool a = o >= 2, bIn = (o & 1) == 1, q = GatePins.Nor(a, bIn);
        bool[] on = [a, bIn, q];
        for (int pin = 0; pin < 3; pin++)
        {
            var dir = Hex.SideDir(GatePins.Side(pin, 0));
            _b.Line(p + dir * Hex.Apothem * z, p + dir * Hex.Apothem * z * 1.9f, z * 0.22f, Signal(on[pin]));
            _b.Circle(p.X + dir.X * Hex.Apothem * z * 1.9f, p.Y + dir.Y * Hex.Apothem * z * 1.9f, z * 0.11f, Signal(on[pin]), 12);
        }
        HexFill(p, z, Theme.GateBody);
        HexOutline(p, z, 3, Theme.GateEdge);
        for (int pin = 0; pin < 3; pin++)
            _b.Line(p, p + Hex.SideDir(GatePins.Side(pin, 0)) * Hex.Apothem * z * 0.62f, 4, Signal(on[pin]));
        _b.Circle(p.X, p.Y, z * 0.14f, Theme.GateEdge, 12);
        for (int pin = 0; pin < 3; pin++)
        {
            var pp = p + Hex.SideDir(GatePins.Side(pin, 0)) * Hex.Apothem * z * 0.62f;
            bool input = pin != GatePins.Out;
            var fill = on[pin] ? Theme.On : input ? Theme.Accent.WithAlpha(0.35f) : Theme.PinOff;
            _b.Circle(pp.X, pp.Y, z * 0.2f, fill, 16);
            if (input) _b.Ring(pp.X, pp.Y, z * 0.2f, 2, Theme.Accent, 16);
            _b.TextCentered(GatePins.Labels[pin], pp.X, pp.Y, 1, on[pin] ? Theme.Bg : Theme.Text);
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
