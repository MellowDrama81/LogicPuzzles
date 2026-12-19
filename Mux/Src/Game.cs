using System.Numerics;
using Gate.Rendering;
using Mux.Sim;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Mux;

public readonly record struct RectF(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public Vector2 Center => new(X + W / 2, Y + H / 2);
    public bool Contains(Vector2 p) => p.X >= X && p.X < X + W && p.Y >= Y && p.Y < Y + H;
}

enum PinKind { None, GateIn, GateOut, LevelIn, LevelOut, DisplayIn, BlockIn, BlockOut, ChipIn, ChipOut }

/// <summary>A connection point on the board. Sources drive wires (gate outputs, level inputs); sinks receive them.</summary>
readonly record struct PinRef(PinKind Kind, int Index, int Pin = 0)
{
    public static readonly PinRef None = new(PinKind.None, 0);
    public bool IsSource => Kind is PinKind.GateOut or PinKind.LevelIn or PinKind.BlockOut or PinKind.ChipOut;
    public bool IsSink => Kind is PinKind.GateIn or PinKind.LevelOut or PinKind.DisplayIn or PinKind.BlockIn or PinKind.ChipIn;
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
    const float TopH = 60, SideW = 400, BottomH = 32, TermW = 104, PaletteH = 58;
    static readonly int[] Speeds = { 1, 4, 15, 60, 250, 1000 };
    static readonly string[] PinNames = { "A", "B", "W", "X", "Y", "Z" };
    static readonly string[] PinWhere = { "left, upper", "left, lower", "top left", "top right", "bottom left", "bottom right" };
    static readonly string[] PinRole =
    {
        "select, first bit", "select, second bit",
        "data, picked when A=0 B=0", "data, picked when A=0 B=1", "data, picked when A=1 B=0", "data, picked when A=1 B=1",
    };

    /// <summary>Names of the 16 two-input functions, indexed by the fixed W X Y Z bits (W is the high bit).</summary>
    static readonly string[] FuncNames =
    {
        "CONST 0", "AND", "A AND !B", "A", "!A AND B", "B", "XOR", "OR",
        "NOR", "XNOR", "NOT B", "A OR !B", "NOT A", "!A OR B", "NAND", "CONST 1",
    };

    readonly IWindow _win;
    readonly VulkanRenderer _gfx;
    readonly Batch2D _b = new();
    readonly List<Level> _levels = Levels.All();          // the puzzles
    readonly Level _sandbox = Levels.Sandbox();
    readonly SaveData _save = SaveData.Load();
    readonly Stack<CircuitDto> _undo = new();
    readonly List<(RectF R, Action A)> _buttons = new();
    readonly List<(int Row, RectF R)> _rowRects = new();
    IKeyboard? _keyboard;

    int _li;                // current (or last) puzzle
    bool _inSandbox;        // playing the sandbox rather than a puzzle
    bool _onMenu = true;    // the main menu screen is showing
    Circuit _c = null!;
    RowResult[] _results = [];
    bool _solvedNow;
    int _selectedRow = -1;
    // sandbox input sequence: rows of input values (index = input slot), played in order by RUN
    readonly List<bool[]> _seq = new();
    bool _seqReset;                                  // reset the circuit before every row instead of keeping state
    (bool[] Out, bool Stable)[]? _seqOut;            // what each output showed on each row in the last run
    float _scroll;
    int _scrollToRow = -1;      // a test row to bring into view when the table is next drawn

    bool _paused;
    int _speed = 3;

    // test playback: RUN TESTS plays the rows on the board one simulation step at a time, at the chosen speed
    int _playRow = -1;          // the row being played, -1 when the tests aren't running
    int _playSteps;             // steps taken on that row so far
    bool _playJudged;           // the row has settled and its result is showing
    double _playHold;           // seconds left showing the result before the next row
    int _playFailures;
    bool Playing => _playRow >= 0;
    double _simAcc;
    long _steps;

    float _W, _H;
    bool _fitPending;
    RectF _board, _side;
    float _t, _gx, _gy, _pr, _termH;   // tile size (px), board origin, pin radius, terminal height
    TileBoard _tiles = null!;
    // short circuits (two or more drivers on one wire): drivers too many, summed over the shorted wires. An edit
    // that raises it is undone. A save from when such wires carried an OR can still hold some; they show red.
    int _shorts, _shortsAtEdit;
    bool _editOpen;         // an undo step was pushed for an edit that hasn't been checked for shorts yet

    Vector2 _mouse, _pressPos;
    bool _leftDown, _painting, _rightDown, _erasedAny;
    PinRef _press = PinRef.None;
    (int X, int Y) _pressTile, _cur, _lastErase;
    byte _enteredFrom;      // side of the current paint cell the stroke came in through (0 = it started here)
    bool _crossCandidate;   // the current cell was a straight wire across the stroke before it got here
    readonly HashSet<int> _stroke = new();   // cells this stroke made conductive

    // gate placement: dragging a new gate out of the palette, or an existing gate around the board
    RectF _palette;
    bool _pressPalette, _gateDragging;
    RectF _paletteIn, _paletteOut;           // ADD INPUT / ADD OUTPUT, on levels where the player places terminals
    bool _pressPalIn, _pressPalOut, _termDragging, _dragOut;
    // sandbox clocks: input terminals that set themselves. Per input slot, 0 = a plain input, else 1 + its rate
    readonly List<int> _clock = new();
    RectF _paletteClock;                     // ADD CLOCK
    bool _pressPalClock, _dragClock;
    // sandbox push buttons: input terminals that are 1 only while the mouse holds them down
    readonly HashSet<int> _button = new();   // input slots that are buttons
    RectF _paletteButton;                    // ADD BUTTON
    bool _pressPalButton, _dragButton;
    int _held = -1;                          // the button the mouse is holding down
    (bool Out, int I)? _pressTerm;           // terminal box under the press
    int _dragTerm = -1;                      // terminal being moved (-1 = a new one)
    (int X, int Y) _termGrab;                // pin cell minus the cell under the mouse
    RectF _paletteDisp;                      // ADD DISPLAY, in the sandbox
    bool _pressPalDisp, _dispDragging, _dispNew;
    int _pressDisp = -1, _dragDisp = -1;     // display box under the press; display being dragged (a fresh slot when _dispNew)
    (int X, int Y) _dispGrab;                // grabbed cell relative to the display box's top-left cell
    RectF _paletteRom, _paletteScreen;       // ADD ROM / ADD SCREEN, in the sandbox
    bool _pressPalRom, _pressPalScreen, _blockDragging, _blockNew;
    int _pressBlock = -1, _dragBlock = -1;   // block whose box (a ROM's border) is under the press; block being moved
    BlockKind _newKind;                      // what a drag from the palette places
    readonly int[] _newLogW = [3, 3], _newLogH = [3, 3];   // size of the next ROM / screen from the palette, as log2
    (int X, int Y) _blockGrab;               // grabbed cell relative to the block box's top-left cell
    int _resizing = -1;                      // block whose corner grip is being dragged, its size then (log2) and where the drag began
    (int W, int H) _resizeLog0;
    Vector2 _resizeFrom;
    float _sizeWheel;                        // wheel movement over the ROM / SCREEN palette not yet a whole step
    int _romPaint = -1;                      // ROM whose bits the press is setting, and the value it sets them to
    // packaged chips (sandbox): the chips menu, packaging a selection, placing and moving chips
    bool _showChips;
    float _chipScroll;
    ChipDef? _toChip;                        // a packaged selection waiting for its name
    ChipDef? _confirmDeleteChip;             // the chip whose DEL was clicked, waiting for YES or NO
    ChipDef? _placingChip;                   // what follows the mouse after picking a chip from the menu
    RectF _chipButton;
    int _pressChip = -1, _dragChip = -1;     // chip whose box is under the press; chip being moved
    bool _chipDragging;
    (int X, int Y) _chipGrab;                // grabbed cell relative to the chip box's top-left cell
    bool _romPaintValue;
    int _pressGate = -1, _dragGate = -1;      // gate under the press; gate being moved (-1 = a new one)
    (int X, int Y) _grab;                      // grabbed cell relative to the gate body's top-left cell

    // camera for infinite boards: the world cell at the board's centre, and cell size in pixels
    float _camX, _camY, _zoom = 22, _ts = 2;   // _ts = terminal text scale
    bool _panning;
    Vector2 _panLast;
    const float MinZoom = 6, MaxZoom = 48;
    bool _showLevels;
    /// <summary>The chapter the level menu shows, or -1 to open it on the current puzzle's chapter.</summary>
    int _levelPage = -1;

    // selection (world cells, inclusive), clipboard, pasting and blueprints
    (int X, int Y) _selA, _selB;
    bool _hasSel, _selecting;
    Blueprint? _clipboard;
    Blueprint? _pasting;                      // what follows the mouse in paste mode
    (int X, int Y, int OX, int OY, int Ver) _fitKey = (int.MinValue, 0, 0, 0, 0);
    TileBoard.PasteFit _fit;
    int _version;                             // bumps on every board change, for caching the paste check
    bool _showBlueprints;
    string? _naming;                          // the name being typed for a new blueprint
    Blueprint? _toSave;
    RectF _bpButton;
    float _bpScroll;

    bool _showSaves;                          // the sandbox's named-saves menu
    bool _namingSave;                         // the name prompt is for a sandbox save, not a blueprint
    float _savesScroll;
    Blueprint? _confirmDeleteBp;              // the blueprint whose DEL was clicked, waiting for YES or NO
    NamedCircuit? _confirmDelete;             // the save whose DEL was clicked, waiting for YES or NO
    bool Overlay => _showLevels || _showBlueprints || _showSaves || _showChips || _naming is not null;    string _toast = "";
    double _toastT;
    Color4 _toastColor = Theme.Text;

    Level Level => _inSandbox ? _sandbox : _levels[_li];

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
            kb.KeyChar += OnKeyChar;
        }

        // saves from when gates were 3x3 are converted once (the old file is kept as a backup)
        if (_save.Layout < SaveData.CurrentLayout)
        {
            var report = LayoutConvert.Migrate(_save);
            _save.Write();
            Console.WriteLine($"Converted the save to 5x5 gates: {report}. Backup: {report.Backup}");
            if (report.PuzzlesConverted + report.PuzzlesCleared + report.BoardsStretched + report.Blueprints > 0)
                _pendingToast = "GATES ARE NOW 5X5. BOARDS CONVERTED" +
                                (report.PuzzlesCleared > 0 ? $", {report.PuzzlesCleared} PUZZLE(S) CLEARED" : "") +
                                (report.Backup is null ? "." : ", OLD SAVE BACKED UP.");
        }

        // load the last puzzle (or the first unsolved one) behind the menu, so Continue picks up there
        int start = _levels.FindIndex(l => l.Id == _save.LastLevel);
        if (start < 0) start = Math.Max(0, _levels.FindIndex(l => !_save.Best.ContainsKey(l.Id)));
        LoadLevel(start);
        _onMenu = true;
        // dev aid for the README's screenshots: MUX_SHOWCASE_ROW opens straight on the board. "test" runs the tests
        // (twice: the second run skips to the end, so every row shows its result); a row number, alone or after
        // "test:", then loads that row's inputs.
        var showcase = Environment.GetEnvironmentVariable("MUX_SHOWCASE_ROW");
        if (showcase is not null)
        {
            _onMenu = false;
            if (showcase.StartsWith("test")) { RunTests(); RunTests(); }
            if (int.TryParse(showcase.Split(':')[^1], out int showRow) && showRow >= 0 && showRow < Level.Tests.Count)
            {
                SelectRow(showRow);
            }
        }
        if (_pendingToast is not null) { Toast(_pendingToast, Theme.Warn); _toastT = 8; }
    }

    string? _pendingToast;

    // ================================================================== level & state

    void LoadLevel(int index) => Open(sandbox: false, index);

    /// <summary>The last puzzle the player may open: puzzles unlock in order, each once every one before it is solved.</summary>
    int LastUnlocked
    {
        get
        {
            int first = _levels.FindIndex(l => !_save.Best.ContainsKey(l.Id));
            return first < 0 ? _levels.Count - 1 : first;
        }
    }

    /// <summary>
    /// Whether a puzzle can be opened: every one up to the first unsolved puzzle, and any puzzle already solved (so a
    /// puzzle added earlier in the list doesn't lock the ones after it that were solved before it existed).
    /// </summary>
    bool IsUnlocked(int index) => index >= 0 && index < _levels.Count && (index <= LastUnlocked || _save.Best.ContainsKey(_levels[index].Id));
    void OpenSandbox() => Open(sandbox: true, _li);

    void ShowMenu()
    {
        StoreCircuit();
        _save.Write();
        _onMenu = true;
        _showLevels = _showBlueprints = _showSaves = _showChips = false;
        _naming = null;
        _pasting = null;
        _hasSel = false;
    }

    /// <summary>Opens a puzzle (by index) or the sandbox, saving the circuit being left.</summary>
    void Open(bool sandbox, int index)
    {
        if (_c is not null) StoreCircuit();
        _inSandbox = sandbox;
        _li = IsUnlocked(index) ? index : Math.Clamp(index, 0, LastUnlocked);
        _onMenu = false;
        _showLevels = _showBlueprints = _showSaves = _showChips = false;
        var lv = Level;
        _c = new Circuit(lv.Cols, lv.Rows, lv.Inputs.Length, lv.Outputs.Length);
        // every board is infinite: it starts at the level's size and grows as the view pans around
        _tiles = new TileBoard(lv.Cols, lv.Rows, lv.Gap, lv.Inputs.Length, lv.Outputs.Length, lv.Width, lv.Height, infinite: true, lv.FreeTerminals, lv.Display, lv.Blocks);
        _clock.Clear();
        _button.Clear();
        _held = -1;
        if (_save.Circuits.TryGetValue(lv.Id, out var dto))
        {
            EnsureSlotsFor(dto);
            dto.ApplyTo(_c);
            LoadBoard(dto);
        }
        LoadSequence(sandbox ? dto : null);
        Recompile();
        _c.ResetState();
        _undo.Clear();
        _editOpen = false;
        _results = new RowResult[lv.Tests.Count];
        _playRow = -1;
        _solvedNow = false;
        _selectedRow = -1;
        _scroll = 0;
        _steps = 0;
        _painting = _leftDown = _rightDown = _gateDragging = _termDragging = _dispDragging = _blockDragging = _panning = false;
        _romPaint = _resizing = -1;
        _chipDragging = false;
        _placingChip = null;
        _hasSel = _selecting = false;
        _pasting = null;
        RecenterCamera();
        if (!sandbox) _save.LastLevel = lv.Id;
        _save.Write();
    }

    CircuitDto Snapshot()
    {
        var dto = CircuitDto.From(_c);
        dto.Blocks = _tiles.SerializeBlocks();
        dto.Chips = _tiles.SerializeChips();
        if (_tiles.FreeTerminals)
        {
            dto.TermIn = _tiles.SerializeTerminals(false);
            dto.TermOut = _tiles.SerializeTerminals(true);
            dto.Displays = _tiles.SerializeDisplays();
            int nc = _clock.FindLastIndex(c => c > 0) + 1;
            dto.Clocks = nc > 0 ? _clock.Take(nc).ToList() : null;
            dto.Buttons = _button.Count > 0 ? _button.Order().ToList() : null;
        }
        if (_tiles.Infinite)
        {
            // only the part of the board that has something on it; the rest grows back as the view needs it
            var (x, y, w, h) = _tiles.ContentBounds();
            dto.Tiles = _tiles.SerializeRegion(x, y, w, h);
            dto.GatePos = _tiles.SerializeGatesRegion(x, y);
            (dto.TilesX, dto.TilesY, dto.TilesW, dto.TilesH) = (x, y, w, h);
            if (_inSandbox) StoreSequence(dto);
            return dto.Compact();
        }
        if (_inSandbox) StoreSequence(dto);
        dto.Tiles = _tiles.Serialize();
        dto.GatePos = _tiles.SerializeGates();
        // the cells define the wiring, so the per-gate driver lists aren't saved
        return dto.Compact();
    }

    void Restore(CircuitDto dto)
    {
        EnsureSlotsFor(dto);
        dto.ApplyTo(_c);
        LoadBoard(dto);
        if (_inSandbox) LoadSequence(dto);
        Recompile();
    }

    void StoreSequence(CircuitDto dto)
    {
        dto.Seq = _seq.Count == 0 ? null : _seq.Select(row => new string(row.Select(v => v ? '1' : '0').ToArray())).ToList();
        dto.SeqReset = _seqReset ? true : null;
    }

    void LoadSequence(CircuitDto? dto)
    {
        _seq.Clear();
        if (dto?.Seq is { } rows)
            foreach (var row in rows) _seq.Add(row.Select(ch => ch == '1').ToArray());
        _seqReset = dto?.SeqReset == true;
        _seqOut = null;
    }

    /// <summary>On a level without a gate limit, makes sure there are gate slots for everything in a save.</summary>
    void EnsureSlotsFor(CircuitDto dto)
    {
        if (Level.FreeTerminals)
            GrowTerminals((dto.TermIn?.Count ?? 0) / 2, Math.Max((dto.TermOut?.Count ?? 0) / 2, dto.Outputs?.Count ?? 0));
        if (!Level.UnlimitedGates) return;
        GrowGates(Math.Max(dto.Fixed.Count, Math.Max(dto.Drivers?.Count ?? 0, (dto.GatePos?.Count ?? 0) / 2)));
    }

    /// <summary>Adds gate slots to both the circuit and the board, which must always have the same number.</summary>
    void GrowGates(int count)
    {
        _c.EnsureGateCount(count);
        _tiles.EnsureGateSlots(count);
    }

    /// <summary>Adds input and output slots to both the circuit and the board, which must always match.</summary>
    void GrowTerminals(int inputs, int outputs)
    {
        _c.EnsureTerminalCount(inputs, outputs);
        _tiles.EnsureTerminalSlots(_c.Inputs.Length, _c.OutputDrivers.Length);
    }

    string InName(int i) => i < Level.Inputs.Length ? Level.Inputs[i] : "I" + i;

    /// <summary>Input slot i's clock rate, or -1 when it's a plain input.</summary>
    int ClockOf(int i) => i < _clock.Count ? _clock[i] - 1 : -1;

    void SetClock(int i, int rate)
    {
        while (_clock.Count <= i) _clock.Add(0);
        _clock[i] = rate + 1;
    }

    bool IsButton(int i) => _button.Contains(i);

    /// <summary>The mouse presses button i: its input is 1 until <see cref="ReleaseButton"/>.</summary>
    void HoldButton(int i)
    {
        StopTests();
        _held = i;
        _c.Inputs[i] = true;
        _selectedRow = -1;
    }

    void ReleaseButton()
    {
        if (_held < 0) return;
        if (_held < _c.Inputs.Length) _c.Inputs[_held] = false;
        _held = -1;
    }

    /// <summary>Steps the circuit n times. Before each step, every clock sets its input from the step count.</summary>
    void StepSim(int n)
    {
        for (int k = 0; k < n; k++)
        {
            if (Playing)
            {
                if (_playJudged) { if (_paused) NextTestRow(); break; }   // STEP while paused on a result: on to the next row
                PlayStep();
                continue;
            }
            for (int i = 0; i < _clock.Count && i < _c.Inputs.Length; i++)
                if (_clock[i] > 0) _c.Inputs[i] = ClockRate.On(_clock[i] - 1, _steps);
            _c.Step();
            _steps++;
        }
    }
    string OutName(int o) => o < Level.Outputs.Length ? Level.Outputs[o] : "O" + o;

    /// <summary>Terminals, then gates, then cells. Saves from before free placement get the old fixed gate layout.</summary>
    void LoadBoard(CircuitDto dto)
    {
        if (_tiles.Infinite && dto.TilesW > 0 && dto.TilesH > 0) _tiles.SetBounds(dto.TilesX, dto.TilesY, dto.TilesW, dto.TilesH);
        // a save from when puzzle boards had edges: its cells and gates cover the level's board from world (0,0)
        else if (_tiles.Infinite && dto.Tiles is not null) _tiles.SetBounds(0, 0, _tiles.BaseWidth, _tiles.BaseHeight);
        if (_tiles.FreeTerminals)
        {
            // saves from before terminals could be moved keep them where they were
            if (dto.TermIn is null && dto.TermOut is null) _tiles.PlaceDefaultTerminals();
            else _tiles.LoadTerminals(dto.TermIn, dto.TermOut);
            _tiles.LoadDisplays(dto.Displays);
            _clock.Clear();
            if (dto.Clocks is { } clocks) _clock.AddRange(clocks.Select(c => Math.Clamp(c, 0, ClockRate.Count)));
            _button.Clear();
            _held = -1;
            if (dto.Buttons is { } buttons) _button.UnionWith(buttons.Where(i => i >= 0 && i < _c.Inputs.Length && ClockOf(i) < 0));
        }
        _tiles.LoadBlocks(dto.Blocks);
        _tiles.LoadChips(dto.Chips);
        if (dto.GatePos is null && dto.Tiles is not null) _tiles.PlaceDefaultGrid();
        else _tiles.LoadGates(dto.GatePos, _c.Inputs.Length, _c.OutputDrivers.Length);
        _tiles.Load(dto.Tiles);
    }

    void StoreCircuit() => _save.Circuits[Level.Id] = Snapshot();

    public void SaveAll()
    {
        StoreCircuit();
        _save.Write();
    }

    /// <summary>Re-derives the circuit's wiring from the tiles.</summary>
    void Recompile() => _shorts = _tiles.Compile(_c);

    void Changed()
    {
        Recompile();
        if (_editOpen && !_painting) RefuseShorts();
        ContentChanged();
    }

    /// <summary>
    /// Checks the edit since the last undo step: if it put a second driver on a wire (a short circuit), the board
    /// goes back to how it was before it.
    /// </summary>
    void RefuseShorts()
    {
        _editOpen = false;
        if (_shorts <= _shortsAtEdit || _undo.Count == 0) return;
        Restore(_undo.Pop());
        Toast("Short circuit: that would put two outputs on one wire. Use a crossing to pass a wire over another.", Theme.Warn);
    }

    /// <summary>Something changed that doesn't touch the wiring (a ROM's contents): forget test results.</summary>
    void ContentChanged()
    {
        StopTests();
        _version++;
        Array.Clear(_results);
        _seqOut = null;
        _solvedNow = false;
    }

    void PushUndo() => PushUndo(Snapshot());

    /// <summary>Pushes the board as it was before an edit; the next <see cref="Changed"/> checks the edit for shorts.</summary>
    void PushUndo(CircuitDto before)
    {
        _undo.Push(before);
        _editOpen = true;
        _shortsAtEdit = _shorts;
    }

    void Undo()
    {
        if (_undo.Count == 0) { Toast("Nothing to undo", Theme.Dim2); return; }
        _editOpen = false;
        Restore(_undo.Pop());
        Changed();
    }

    void ClearBoard()
    {
        PushUndo();
        _c.ClearAll();
        _tiles.Clear();
        Changed();
        Toast("Board cleared (Ctrl+Z to undo)", Theme.Dim2);
    }

    void ResetSim()
    {
        StopTests();
        _c.ResetState();
        _steps = 0;
    }

    /// <summary>
    /// Starts playing the tests on the board: each row's inputs go on, the circuit steps at the chosen speed until it
    /// settles, and the row is marked before the next one starts. Pressed again while playing, it skips to the end.
    /// </summary>
    void RunTests()
    {
        var lv = Level;
        if (_inSandbox) { RunSequence(); return; }
        if (lv.Tests.Count == 0) return;
        if (Playing) { SkipTests(); return; }
        _results = new RowResult[lv.Tests.Count];
        _solvedNow = false;
        _playFailures = 0;
        ReleaseButton();
        _c.ResetState();
        _steps = 0;
        _simAcc = 0;
        BeginTestRow(0);
    }

    /// <summary>Like <see cref="Verifier.Run"/>, row by row: combinational levels reset before each row.</summary>
    void BeginTestRow(int r)
    {
        var row = Level.Tests[r];
        _playRow = r;
        _playSteps = 0;
        _playJudged = false;
        _selectedRow = r;
        _scrollToRow = r;
        if (!Level.Sequential) _c.ResetState();
        Array.Copy(row.In, _c.Inputs, row.In.Length);
    }

    /// <summary>One step of the row being played; marks the row once nothing changes (or it never settles).</summary>
    void PlayStep()
    {
        bool changed = _c.Step();
        _steps++;
        _playSteps++;
        if (changed && _playSteps < Verifier.MaxSettleSteps) return;
        var res = changed ? RowResult.Unstable : Verifier.Judge(_c, Level.Tests[_playRow]);
        _results[_playRow] = res;
        if (res != RowResult.Pass) _playFailures++;
        _playJudged = true;
        // long enough to see the result at slow speeds; at full speed the rows go by a frame each
        _playHold = Math.Min(3.0 / Speeds[_speed], 0.6);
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

    /// <summary>Finishes the tests at once, on a copy of the circuit; the board keeps the state it has.</summary>
    void SkipTests()
    {
        _playRow = -1;
        _results = Verifier.Run(_c, Level, out int failures);
        ReportTests(failures);
    }

    /// <summary>Stops playing the tests, as when the board changes or an input is set by hand.</summary>
    void StopTests()
    {
        if (!Playing) return;
        _playRow = -1;
        Array.Clear(_results);
    }

    void ReportTests(int failures)
    {
        var lv = Level;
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
            Toast(_shorts > 0
                ? $"{failures} of {lv.Tests.Count} tests failed - fix the short circuit{(_shorts == 1 ? "" : "s")} (red wires)"
                : $"{failures} of {lv.Tests.Count} tests failed", Theme.Fail);
        }
    }

    void SelectRow(int row)
    {
        StopTests();
        _selectedRow = row;
        if (_inSandbox)
        {
            // load a sequence row onto the board's inputs
            Array.Clear(_c.Inputs);
            Array.Copy(_seq[row], _c.Inputs, Math.Min(_seq[row].Length, _c.Inputs.Length));
            return;
        }
        Array.Copy(Level.Tests[row].In, _c.Inputs, _c.Inputs.Length);
    }

    // ================================================================== sandbox sequence

    void RunSequence()
    {
        if (_seq.Count == 0) { Toast("Add rows to the sequence first: set the inputs, then + ROW", Theme.Dim2); return; }
        _seqOut = Verifier.Record(_c, _seq, _seqReset);
        int bad = Array.FindIndex(_seqOut, r => !r.Stable);
        if (bad >= 0) Toast($"Recorded {_seq.Count} rows; row {bad + 1} never settles (it oscillates)", Theme.Warn);
        else Toast($"Recorded the outputs for {_seq.Count} row{(_seq.Count == 1 ? "" : "s")}", Theme.Pass);
    }

    /// <summary>Adds a row holding the inputs as they are on the board now, after the selected row or at the end.</summary>
    void AddSeqRow()
    {
        PushUndo();
        int at = _selectedRow >= 0 && _selectedRow < _seq.Count ? _selectedRow + 1 : _seq.Count;
        _seq.Insert(at, (bool[])_c.Inputs.Clone());
        _selectedRow = at;
        _seqOut = null;
        if (at == _seq.Count - 1) _scroll = float.MaxValue;   // clamped when drawn
    }

    /// <summary>Removes the selected row, or the last one.</summary>
    void RemoveSeqRow()
    {
        if (_seq.Count == 0) return;
        PushUndo();
        int at = _selectedRow >= 0 && _selectedRow < _seq.Count ? _selectedRow : _seq.Count - 1;
        _seq.RemoveAt(at);
        _selectedRow = -1;
        _seqOut = null;
    }

    void ToggleSeqCell(int row, int input)
    {
        PushUndo();
        var r = _seq[row];
        if (input >= r.Length) { Array.Resize(ref r, _c.Inputs.Length); _seq[row] = r; }
        r[input] = !r[input];
        _seqOut = null;
        if (row == _selectedRow && input < _c.Inputs.Length) _c.Inputs[input] = r[input];
    }

    void DrawSequence(float x, float y, float w, float h)
    {
        const float s = 2, rowH = 20;
        _b.Text("SEQUENCE", x, y, 2, Theme.Text);
        Button(new RectF(x + w - 180, y - 7, 180, 26), _seqReset ? "RESET EACH ROW" : "KEEP STATE", () =>
        {
            PushUndo();
            _seqReset = !_seqReset;
            _seqOut = null;
        }, scale: 1.5f);
        y += 28;
        Button(new RectF(x, y, 150, 34), "RUN  (T)", RunSequence, primary: true, enabled: _seq.Count > 0);
        Button(new RectF(x + 158, y, (w - 166) / 2, 34), "+ ROW", AddSeqRow);
        Button(new RectF(x + 166 + (w - 166) / 2, y, (w - 166) / 2, 34), "- ROW", RemoveSeqRow, enabled: _seq.Count > 0);
        y += 44;

        if (_seq.Count == 0)
        {
            foreach (var line in Batch2D.Wrap("Set the inputs on the board, then + ROW to add them as a row. RUN plays the rows in order and records what each output shows.", w, 2))
            {
                _b.Text(line, x, y, 2, Theme.Dim);
                y += 18;
            }
            return;
        }
        if (_seqOut is null) _b.Text("Not run yet", x, y, 2, Theme.Dim);
        else if (_seqOut.Any(r => !r.Stable)) _b.Text("SOME ROWS OSCILLATE", x, y, 2, Theme.Warn);
        else _b.Text($"RECORDED {_seqOut.Length} ROW{(_seqOut.Length == 1 ? "" : "S")}", x, y, 2, Theme.Pass);
        y += 26;
        h = _side.Bottom - 10 - y;
        if (h < rowH * 3) return;

        // columns: row number, the placed inputs, then the placed outputs
        var cols = new List<(int Index, string Name, float X, bool IsOut)>();
        float cx = x + 34, right = x + w - 4;
        bool clipped = false;
        foreach (bool isOut in new[] { false, true })
        {
            int count = isOut ? _c.OutputDrivers.Length : _c.Inputs.Length;
            for (int i = 0; i < count; i++)
            {
                if (!_tiles.IsTerminalPlaced(isOut, i)) continue;
                string name = isOut ? OutName(i) : InName(i);
                float cw = MathF.Max(Batch2D.TextWidth(name, s), 12) + 12;
                if (cx + cw > right) { clipped = true; continue; }
                cols.Add((i, name, cx, isOut));
                cx += cw;
            }
            if (!isOut) cx += 14;
        }
        float sepX = cols.FirstOrDefault(c => c.IsOut).X - 9;

        _b.Text("#", x, y, s, Theme.Dim);
        foreach (var col in cols) _b.Text(col.Name, col.X, y, s, col.IsOut ? Theme.Warn : Theme.Accent);
        y += rowH;
        _b.Rect(x - 6, y - 5, w + 12, 1, Theme.PanelEdge);

        int n = _seq.Count;
        int visible = Math.Max(1, (int)((h - rowH - 22) / rowH));
        int maxScroll = Math.Max(0, n - visible);
        _scroll = Math.Clamp(_scroll, 0, maxScroll);
        int first = (int)_scroll, last = Math.Min(n, first + visible);
        for (int r = first; r < last; r++)
        {
            var row = _seq[r];
            var rect = new RectF(x - 6, y - 3, w + 12, rowH);
            if (r == _selectedRow) _b.Rect(rect.X, rect.Y, rect.W, rect.H, Theme.RowHi);
            else if (rect.Contains(_mouse) && !Overlay) _b.Rect(rect.X, rect.Y, rect.W, rect.H, Theme.RowHover);
            _b.Text((r + 1).ToString(), x, y, s, Theme.Dim);
            var rec = _seqOut is not null && r < _seqOut.Length ? _seqOut[r] : default;
            foreach (var col in cols)
            {
                float dx = col.X + (Batch2D.TextWidth(col.Name, s) - Batch2D.TextWidth("0", s)) / 2;
                if (col.IsOut)
                {
                    if (rec.Out is null) { _b.Text("-", dx, y, s, Theme.Dim); continue; }
                    bool v = col.Index < rec.Out.Length && rec.Out[col.Index];
                    _b.Text(v ? "1" : "0", dx, y, s, !rec.Stable ? Theme.Warn : v ? Theme.Pass : Theme.Dim2);
                }
                else
                {
                    bool v = col.Index < row.Length && row[col.Index];
                    var cell = new RectF(col.X - 4, y - 3, Batch2D.TextWidth(col.Name, s) + 8, rowH);
                    if (cell.Contains(_mouse) && !Overlay) _b.RoundRect(cell.X, cell.Y + 1, cell.W, cell.H - 2, 4, Theme.ButtonHi);
                    _b.Text(v ? "1" : "0", dx, y, s, v ? Theme.Text : Theme.Dim);
                    int ri = r, ii = col.Index;
                    _buttons.Add((cell, () => ToggleSeqCell(ri, ii)));
                }
            }
            if (cols.Any(c => c.IsOut)) _b.Rect(sepX, y - 3, 1, rowH, Theme.PanelEdge);
            if (rec.Out is not null && !rec.Stable) _b.Text("OSC", right - Batch2D.TextWidth("OSC", 1.5f), y + 2, 1.5f, Theme.Warn);
            _rowRects.Add((r, rect));
            y += rowH;
        }

        y += 4;
        string footer = maxScroll > 0 ? $"ROWS {first + 1}-{last} OF {n} (SCROLL)" : "Click a 0/1 to flip it, a row to load it.";
        if (clipped) footer += "  SOME COLUMNS HIDDEN";
        _b.Text(footer, x, y, 1.5f, Theme.Dim);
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
        if (_onMenu) return;
        if (_tiles.Infinite) UpdateCamera(dt);
        if (_paused) return;
        if (Playing && _playJudged)
        {
            _playHold -= dt;
            if (_playHold <= 0) NextTestRow();
            return;
        }
        _simAcc += dt * Speeds[_speed];
        int n = (int)Math.Min(_simAcc, 5000);
        _simAcc -= n;
        if (_simAcc > 1) _simAcc = 0;
        StepSim(n);
    }

    // ================================================================== camera (infinite boards)

    void RecenterCamera()
    {
        _camX = _tiles.BaseWidth / 2f;
        _camY = _tiles.BaseHeight / 2f;
        _zoom = 22;
        _fitPending = _W <= 0;   // the window's size isn't known yet: fit on the first layout
        if (_inSandbox || _W <= 0) return;
        // a puzzle: zoom so its starting board and the terminal boxes on both sides fit below the palette
        float bw = _W - SideW, bh = _H - TopH - BottomH - PaletteH;
        float cellsW = _tiles.BaseWidth + 2 * (TileBoard.TermCells + 2), cellsH = _tiles.BaseHeight + 2;
        _zoom = Math.Clamp(MathF.Min(bw / cellsW, bh / cellsH), MinZoom, MaxZoom);
        _camY -= PaletteH / 2 / _zoom;
    }

    void UpdateCamera(double dt)
    {
        if (_keyboard is { } kb && !Overlay)
        {
            float step = (float)(700 * dt) / _zoom;
            if (kb.IsKeyPressed(Key.Left)) _camX -= step;
            if (kb.IsKeyPressed(Key.Right)) _camX += step;
            if (kb.IsKeyPressed(Key.Up)) _camY -= step;
            if (kb.IsKeyPressed(Key.Down)) _camY += step;
        }

        // grow the board to cover the view (plus a margin), but never in the middle of a stroke or drag:
        // growing to the left or up shifts every array coordinate the input code may be holding
        if (_leftDown || _rightDown || _painting || _gateDragging || _termDragging || _dispDragging || _blockDragging || _romPaint >= 0 || _resizing >= 0 || _chipDragging || _board.W <= 0) return;
        int pad = _pasting is { } bp ? Math.Max(bp.W, bp.H) : 0;   // room for a paste ghost at the edge of the view
        int margin = 6 + pad;
        float halfW = _board.W / 2 / _zoom, halfH = _board.H / 2 / _zoom;
        if (_tiles.EnsureCovers((int)MathF.Floor(_camX - halfW) - margin, (int)MathF.Floor(_camY - halfH) - margin,
                                (int)MathF.Ceiling(_camX + halfW) + margin, (int)MathF.Ceiling(_camY + halfH) + margin))
            Recompile();
    }

    /// <summary>Zooms around the mouse, keeping the world point under it fixed.</summary>
    void ZoomAt(Vector2 m, float factor)
    {
        float cx = _board.X + _board.W / 2, cy = _board.Y + _board.H / 2;
        float wx = _camX + (m.X - cx) / _zoom, wy = _camY + (m.Y - cy) / _zoom;
        _zoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        _camX = wx - (m.X - cx) / _zoom;
        _camY = wy - (m.Y - cy) / _zoom;
    }

    // ================================================================== geometry

    void Layout()
    {
        _board = new RectF(0, TopH, _W - SideW, _H - TopH - BottomH);
        if (_fitPending && _W > 0) RecenterCamera();
        _side = new RectF(_W - SideW, TopH, SideW, _H - TopH - BottomH);
        _palette = new RectF(_board.X + 14, _board.Y + 10, 190, PaletteH - 16);
        _paletteIn = _paletteOut = _paletteDisp = _paletteRom = _paletteScreen = _paletteClock = _paletteButton = default;
        _bpButton = new RectF(_board.Right - 14 - 180, _palette.Y, 180, _palette.H);
        _chipButton = _inSandbox ? new RectF(_bpButton.X, _bpButton.Bottom + 8, _bpButton.W, _palette.H) : default;
        if (Level.FreeTerminals)
        {
            // wide enough for the icon (about 46px) and the label
            float W(string label) => 58 + Batch2D.TextWidth(label, 2);
            // ROM and SCREEN: a small icon, the name and the size the next one will have
            float WB(string label) => 40 + MathF.Max(Batch2D.TextWidth(label, 2), Batch2D.TextWidth("64X64", 2));
            // left to right after the gate palette, wrapping onto another row rather than running under the
            // BLUEPRINTS (and CHIPS) buttons on the right
            float x0 = _palette.Right + 10, limit = _bpButton.X - 10, x = x0, y = _palette.Y;
            RectF Next(float w)
            {
                if (x > x0 && x + w > limit) { x = x0; y += _palette.H + 8; }
                var r = new RectF(x, y, w, _palette.H);
                x += w + 10;
                return r;
            }
            _paletteIn = Next(W("ADD INPUT"));
            _paletteOut = Next(W("ADD OUTPUT"));
            _paletteClock = Next(W("ADD CLOCK"));
            _paletteButton = Next(W("ADD BUTTON"));
            _paletteDisp = Next(W("ADD DISPLAY"));
            _paletteRom = Next(WB("ROM"));
            _paletteScreen = Next(WB("SCREEN"));
        }
        if (_tiles.Infinite)
        {
            // the camera decides where array cell (0,0) lands; the palette floats over the board
            _t = _zoom;
            _gx = _board.X + _board.W / 2 + (_tiles.OX - _camX) * _t;
            _gy = _board.Y + _board.H / 2 + (_tiles.OY - _camY) * _t;
            _pr = Math.Clamp(_t * 0.24f, 2f, 7f);
            _termH = _t;   // a terminal box is one cell tall, its pin cell's row
            _ts = Math.Clamp(_termH / 12, 1, 2);
            return;
        }
        _ts = 2;
        float availH = _board.H - 20 - PaletteH;
        float availW = _board.W - 2 * (TermW + 20);
        _t = Math.Clamp(MathF.Min(availW / _tiles.Width, availH / _tiles.Height), 8, 40);
        _gx = _board.X + (_board.W - _t * _tiles.Width) / 2;
        _gy = _board.Y + PaletteH + (_board.H - PaletteH - _t * _tiles.Height) / 2;
        _pr = Math.Clamp(_t * 0.24f, 3f, 7f);
        _termH = MathF.Min(34, MinTerminalSpacing() * _t - 4);
    }

    int MinTerminalSpacing()
    {
        if (_tiles.FreeTerminals) return 1; // boxes are one cell tall and can't overlap
        int min = 4;
        foreach (var rows in _tiles.DisplayOutputs ? new[] { _tiles.InRows } : new[] { _tiles.InRows, _tiles.OutRows })
            for (int i = 1; i < rows.Length; i++)
                min = Math.Min(min, rows[i] - rows[i - 1]);
        return Math.Max(min, 1);
    }

    Vector2 TileCenter(int x, int y) => new(_gx + (x + 0.5f) * _t, _gy + (y + 0.5f) * _t);

    (int X, int Y) TileAt(Vector2 m) => ((int)MathF.Floor((m.X - _gx) / _t), (int)MathF.Floor((m.Y - _gy) / _t));

    static Vector2 SideDir(byte side)
    {
        var (dx, dy) = TileBoard.Step(side);
        return new Vector2(dx, dy);
    }

    RectF GateBody(int g)
    {
        var (bx, by) = _tiles.BodyOrigin(g);
        return new RectF(_gx + bx * _t, _gy + by * _t, TileBoard.Body * _t, TileBoard.Body * _t);
    }

    /// <summary>A pin sits on the edge between its wire tile and the gate body / terminal.</summary>
    Vector2 PinPos(PinRef p)
    {
        if (p.Kind == PinKind.None) return Vector2.Zero;
        var (x, y, side) = _tiles.PinCell(p);
        return TileCenter(x, y) + SideDir(side) * (_t / 2);
    }

    Vector2 GateInPos(int g, int pin) => PinPos(new PinRef(PinKind.GateIn, g, pin));
    Vector2 GateOutPos(int g) => PinPos(new PinRef(PinKind.GateOut, g));

    RectF InTerm(int i)
    {
        var pin = PinPos(new PinRef(PinKind.LevelIn, i));
        float w = _tiles.Infinite ? TileBoard.TermCells * _t : TermW;
        return new RectF(pin.X - w, pin.Y - _termH / 2, w, _termH);
    }

    RectF OutTerm(int o)
    {
        var pin = PinPos(new PinRef(PinKind.LevelOut, o));
        float w = _tiles.Infinite ? TileBoard.TermCells * _t : TermW;
        return new RectF(pin.X, pin.Y - _termH / 2, w, _termH);
    }

    /// <summary>A sandbox display's box on screen.</summary>
    RectF DisplayRect(int d)
    {
        var (x, y) = _tiles.DisplayOrigin(d);
        return new RectF(_gx + x * _t, _gy + y * _t, TileBoard.DispW * _t, TileBoard.DispH * _t);
    }

    /// <summary>A puzzle's display k: a fixed box on the board, with its outputs' pins below it.</summary>
    RectF PuzzleDisplayRect(int k)
    {
        var (x, y) = _tiles.PuzzleDisplays[k];
        return new RectF(_gx + x * _t, _gy + y * _t, TileBoard.DispW * _t, TileBoard.DispH * _t);
    }

    int DisplayAt(Vector2 m)
    {
        for (int d = 0; d < _tiles.DisplaySlots; d++)
            if (_tiles.IsDisplayPlaced(d) && DisplayRect(d).Contains(m)) return d;
        return -1;
    }

    bool DisplaySegment(int d, int k) => d < _tiles.DisplayDrivers.Length && _c.Value(_tiles.DisplayDrivers[d][k]);

    /// <summary>A ROM's or screen's box on screen.</summary>
    RectF BlockRect(int b)
    {
        var (x, y) = _tiles.BlockOrigin(b);
        var m = _tiles.Block(b).Mem;
        var (bw, bh) = TileBoard.BlockBox(m.LogW, m.LogH);
        return new RectF(_gx + x * _t, _gy + y * _t, bw * _t, bh * _t);
    }

    /// <summary>The bit grid inside a block's box, centred.</summary>
    RectF BlockGrid(int b)
    {
        var r = BlockRect(b);
        var m = _tiles.Block(b).Mem;
        float s = TileBoard.BlockScale(m.LogW, m.LogH) * _t, w = m.W * s, h = m.H * s;
        return new RectF(r.X + (r.W - w) / 2, r.Y + (r.H - h) / 2, w, h);
    }

    int BlockAt(Vector2 m)
    {
        for (int b = 0; b < _tiles.BlockSlots; b++)
            if (_tiles.IsBlockPlaced(b) && BlockRect(b).Contains(m)) return b;
        return -1;
    }

    /// <summary>The resize grip in an editable block's bottom-right corner (a border cell, clear of its bits and pins).</summary>
    RectF GripRect(int b)
    {
        var r = BlockRect(b);
        float s = MathF.Max(_t, 12);
        return new RectF(r.Right - s, r.Bottom - s, s, s);
    }

    /// <summary>The editable block whose resize grip is under the mouse, or -1.</summary>
    int GripAt(Vector2 m)
    {
        for (int b = 0; b < _tiles.BlockSlots; b++)
            if (_tiles.IsBlockPlaced(b) && !_tiles.Block(b).Locked && GripRect(b).Contains(m)) return b;
        return -1;
    }

    /// <summary>Cells of drag per doubling or halving when resizing a block by its grip.</summary>
    const float ResizeStep = 3;

    /// <summary>The size (log2) the grip drag asks for, and whether the block fits at that size where it is.</summary>
    (int LogW, int LogH, bool Ok) ResizeTarget()
    {
        int lw = Math.Clamp(_resizeLog0.W + (int)MathF.Round((_mouse.X - _resizeFrom.X) / _t / ResizeStep), 0, MemBlock.MaxLog);
        int lh = Math.Clamp(_resizeLog0.H + (int)MathF.Round((_mouse.Y - _resizeFrom.Y) / _t / ResizeStep), 0, MemBlock.MaxLog);
        var (x, y) = _tiles.BlockOrigin(_resizing);
        bool ok = _tiles.CanPlaceBlock(_resizing, _tiles.Block(_resizing).Mem.Kind, lw, lh, x, y, _c.Inputs.Length, _c.OutputDrivers.Length);
        return (lw, lh, ok);
    }

    /// <summary>Ends a grip drag: gives the block the size it asked for, if it fits.</summary>
    void FinishResize()
    {
        int b = _resizing;
        var (lw, lh, ok) = ResizeTarget();
        _resizing = -1;
        var m = _tiles.Block(b).Mem;
        if (lw == m.LogW && lh == m.LogH) return;
        if (!ok) { Toast("No room for it at that size: its box and pins would hit something", Theme.Warn); return; }
        var before = Snapshot();
        if (!_tiles.ResizeBlock(b, lw, lh, _c.Inputs.Length, _c.OutputDrivers.Length)) return;
        PushUndo(before);
        Changed();
    }

    /// <summary>The bit of an editable (sandbox) ROM under the mouse: the ROM and the bit's index, or null.</summary>
    (int B, int Bit)? RomBitAt(Vector2 m)
    {
        int b = BlockAt(m);
        if (b < 0 || _tiles.Block(b) is not { Locked: false, Mem.IsRom: true } blk) return null;
        var g = BlockGrid(b);
        if (!g.Contains(m)) return null;
        int col = Math.Clamp((int)((m.X - g.X) / g.W * blk.Mem.W), 0, blk.Mem.W - 1);
        int row = Math.Clamp((int)((m.Y - g.Y) / g.H * blk.Mem.H), 0, blk.Mem.H - 1);
        return (b, row * blk.Mem.W + col);
    }

    /// <summary>Which of the level's screens block b is (counting screens in slot order), for its test expectations.</summary>
    int ScreenNumber(int b)
    {
        int n = 0;
        for (int k = 0; k < b; k++)
            if (_tiles.IsBlockPlaced(k) && !_tiles.Block(k).Mem.IsRom) n++;
        return n;
    }

    /// <summary>A chip's box on screen.</summary>
    RectF ChipRect(int k)
    {
        var (x, y) = _tiles.ChipOrigin(k);
        var (bw, bh) = TileBoard.ChipBox(_tiles.Chip(k).Def);
        return new RectF(_gx + x * _t, _gy + y * _t, bw * _t, bh * _t);
    }

    int ChipAt(Vector2 m)
    {
        for (int k = 0; k < _tiles.ChipSlots; k++)
            if (_tiles.IsChipPlaced(k) && ChipRect(k).Contains(m)) return k;
        return -1;
    }

    bool ChipOutValue(int k, int o) => _c.Value(Node.Chip(_tiles.Chip(k).Inst.OutBase + o));

    static string BlockName(MemBlock m) => $"{m.W}x{m.H} {(m.IsRom ? "ROM" : "screen")}";

    IEnumerable<PinRef> AllPins() => _tiles.AllPins(_c.Inputs.Length, _c.OutputDrivers.Length);

    PinRef HitPin(Vector2 m)
    {
        var best = PinRef.None;
        float bestD = MathF.Max(_pr + 3, 7);
        bestD *= bestD;
        foreach (var p in AllPins())
        {
            float d = Vector2.DistanceSquared(PinPos(p), m);
            if (d < bestD) { bestD = d; best = p; }
        }
        if (best.Kind != PinKind.None) return best;

        // terminal boxes are generous targets too, except where dragging a box moves the terminal
        if (_tiles.FreeTerminals) return PinRef.None;
        for (int i = 0; i < _c.Inputs.Length; i++)
            if (InTerm(i).Contains(m)) return new PinRef(PinKind.LevelIn, i);
        for (int o = 0; o < _c.OutputDrivers.Length && !_tiles.DisplayOutputs; o++)
            if (OutTerm(o).Contains(m)) return new PinRef(PinKind.LevelOut, o);
        return PinRef.None;
    }

    /// <summary>The placed terminal whose box is under the mouse, on a board where terminals can be moved.</summary>
    (bool Out, int I)? TerminalAt(Vector2 m)
    {
        if (!_tiles.FreeTerminals) return null;
        for (int i = 0; i < _c.Inputs.Length; i++)
            if (_tiles.IsTerminalPlaced(false, i) && InTerm(i).Contains(m)) return (false, i);
        for (int o = 0; o < _c.OutputDrivers.Length; o++)
            if (_tiles.IsTerminalPlaced(true, o) && OutTerm(o).Contains(m)) return (true, o);
        return null;
    }

    static PinRef TermPin(bool output, int i) => new(output ? PinKind.LevelOut : PinKind.LevelIn, i);

    int GateAt(Vector2 m)
    {
        for (int g = 0; g < _c.Gates.Length; g++)
            if (_tiles.IsPlaced(g) && GateBody(g).Contains(m)) return g;
        return -1;
    }

    /// <summary>Inputs count as wired when a driver reaches them; outputs always draw solid.</summary>
    bool IsDriven(PinRef p) => p.Kind switch
    {
        PinKind.GateIn => !_c.Gates[p.Index].Drivers[p.Pin].IsNone,
        PinKind.LevelOut => !_c.OutputDrivers[p.Index].IsNone,
        PinKind.DisplayIn => !_tiles.DisplayDrivers[p.Index][p.Pin].IsNone,
        PinKind.BlockIn => !_tiles.Block(p.Index).Mem.Drivers[p.Pin].IsNone,
        PinKind.ChipIn => !_tiles.Chip(p.Index).Inst.InDrivers[p.Pin].IsNone,
        _ => true,
    };

    bool PinValue(PinRef p) => p.Kind switch
    {
        PinKind.GateIn => _c.PinValue(p.Index, p.Pin),
        PinKind.GateOut => _c.Gates[p.Index].Output,
        PinKind.LevelIn => _c.Inputs[p.Index],
        PinKind.LevelOut => _c.OutputValue(p.Index),
        PinKind.DisplayIn => DisplaySegment(p.Index, p.Pin),
        PinKind.BlockIn => _c.Value(_tiles.Block(p.Index).Mem.Drivers[p.Pin]),
        PinKind.BlockOut => _tiles.Block(p.Index).Mem.Output,
        PinKind.ChipIn => _c.Value(_tiles.Chip(p.Index).Inst.InDrivers[p.Pin]),
        PinKind.ChipOut => ChipOutValue(p.Index, p.Pin),
        _ => false,
    };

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
        if (Playing || lv.Sequential || _inSandbox) return _selectedRow;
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
            if (_onMenu || _naming is not null) return;
            if (_showLevels || _showBlueprints || _showSaves || _showChips) { _showLevels = _showBlueprints = _showSaves = _showChips = false; return; }

            if (_side.Contains(_mouse))
            {
                foreach (var (row, r) in _rowRects)
                    if (r.Contains(_mouse)) { SelectRow(row); return; }
                return;
            }
            if (_rightDown) return;

            if (_pasting is not null)
            {
                if (_board.Contains(_mouse)) PasteAt();
                return;
            }
            if (_placingChip is not null)
            {
                if (_board.Contains(_mouse) && !OverPalette(_mouse)) PlaceChipAt();
                return;
            }
            if (_board.Contains(_mouse) && ShiftDown())
            {
                _selecting = _hasSel = true;
                _selA = _selB = World(TileAt(_mouse));
                return;
            }
            _hasSel = false;

            if (_board.Contains(_mouse) && !OverPalette(_mouse) && HitPin(_mouse).Kind == PinKind.None && GripAt(_mouse) is var grip and >= 0)
            {
                // a ROM's or screen's corner grip: drag to double or halve its width and height
                var gm = _tiles.Block(grip).Mem;
                _resizing = grip;
                _resizeLog0 = (gm.LogW, gm.LogH);
                _resizeFrom = _mouse;
                return;
            }

            if (_board.Contains(_mouse) && !OverPalette(_mouse) && HitPin(_mouse).Kind == PinKind.None && RomBitAt(_mouse) is var (rb, bit))
            {
                // a sandbox ROM's bits: a click flips one, a drag sets every bit it passes to that value
                PushUndo();
                var bits = _tiles.Block(rb).Mem.Bits;
                _romPaint = rb;
                _romPaintValue = bits[bit] = !bits[bit];
                ContentChanged();
                return;
            }

            _press = HitPin(_mouse);
            _pressTile = TileAt(_mouse);
            _pressPos = _mouse;
            _pressPalette = _palette.Contains(_mouse);
            _pressPalIn = _paletteIn.Contains(_mouse);
            _pressPalOut = _paletteOut.Contains(_mouse);
            _pressPalClock = _paletteClock.Contains(_mouse);
            _pressPalButton = _paletteButton.Contains(_mouse);
            _pressGate = _press.Kind == PinKind.None ? GateAt(_mouse) : -1;
            _pressTerm = _press.Kind == PinKind.None ? TerminalAt(_mouse) : null;
            _pressPalDisp = _paletteDisp.Contains(_mouse);
            _pressDisp = _press.Kind == PinKind.None ? DisplayAt(_mouse) : -1;
            _pressPalRom = _paletteRom.Contains(_mouse);
            _pressPalScreen = _paletteScreen.Contains(_mouse);
            _pressBlock = _press.Kind == PinKind.None && BlockAt(_mouse) is var blk and >= 0 && !_tiles.Block(blk).Locked ? blk : -1;
            _pressChip = _press.Kind == PinKind.None ? ChipAt(_mouse) : -1;
            _leftDown = true;
            _painting = _gateDragging = _termDragging = _dispDragging = _blockDragging = _chipDragging = false;
            // a push button is 1 from the moment it is pressed until the mouse lets go (or starts dragging)
            if (_press.Kind == PinKind.LevelIn && IsButton(_press.Index)) HoldButton(_press.Index);
            else if (_pressTerm is { Out: false } held && IsButton(held.I)) HoldButton(held.I);
        }
        else if (_onMenu) return;
        else if (button == MouseButton.Middle)
        {
            if (_tiles.Infinite && _board.Contains(_mouse) && !Overlay)
            {
                _panning = true;
                _panLast = _mouse;
            }
        }
        else if (button == MouseButton.Right)
        {
            if (_painting) { CancelPaint(); return; }
            if (_gateDragging || _termDragging || _dispDragging || _blockDragging || _chipDragging) { _gateDragging = _termDragging = _dispDragging = _blockDragging = _chipDragging = _leftDown = false; return; }
            if (_placingChip is not null) { _placingChip = null; return; }
            if (_resizing >= 0) { _resizing = -1; return; }
            if (_romPaint >= 0) return;
            if (_naming is not null) return;
            if (_showLevels || _showBlueprints || _showSaves || _showChips) { _showLevels = _showBlueprints = _showSaves = _showChips = false; return; }
            if (_pasting is not null) { _pasting = null; return; }
            if (_leftDown) return;
            RightPress(_mouse);
        }
    }

    void RightPress(Vector2 m)
    {
        var p = HitPin(m);
        if (p.Kind != PinKind.None)
        {
            // disconnect the pin by clearing the cell next to it
            var (x, y, _) = _tiles.PinCell(p);
            if (_tiles.Paintable(x, y) && _tiles.Conductive(x, y))
            {
                PushUndo();
                _tiles.Set(x, y, TileBoard.Empty);
                Changed();
            }
            return;
        }
        if (TerminalAt(m) is { } term)
        {
            PushUndo();
            RemoveTerminal(term.Out, term.I);
            Changed();
            return;
        }
        if (DisplayAt(m) is var disp and >= 0)
        {
            PushUndo();
            _tiles.RemoveDisplay(disp);
            Changed();
            return;
        }
        if (ChipAt(m) is var chip and >= 0)
        {
            PushUndo();
            _tiles.RemoveChip(chip);
            Changed();
            return;
        }
        if (BlockAt(m) is var blk and >= 0)
        {
            if (_tiles.Block(blk).Locked) { Toast("This is part of the puzzle: it can't be removed", Theme.Dim2); return; }
            PushUndo();
            _tiles.RemoveBlock(blk);
            Changed();
            return;
        }
        int g = GateAt(m);
        if (g >= 0)
        {
            PushUndo();
            RemoveGate(g);
            Changed();
            return;
        }
        // start an erase stroke
        PushUndo();
        _rightDown = true;
        _erasedAny = false;
        _lastErase = TileAt(m);
        EraseTile(_lastErase);
    }

    void EraseTile((int X, int Y) t)
    {
        if (!_tiles.Paintable(t.X, t.Y) || !_tiles.Conductive(t.X, t.Y)) return;
        _tiles.Set(t.X, t.Y, TileBoard.Empty);
        _erasedAny = true;
        Changed();
    }

    void OnMouseMove(Vector2 p)
    {
        _mouse = p;
        if (_panning)
        {
            _camX -= (p.X - _panLast.X) / _zoom;
            _camY -= (p.Y - _panLast.Y) / _zoom;
            _panLast = p;
        }
        if (_selecting) _selB = World(TileAt(_mouse));
        if (_romPaint >= 0)
        {
            if (RomBitAt(_mouse) is var (rb, bit) && rb == _romPaint && _tiles.Block(rb).Mem.Bits[bit] != _romPaintValue)
            {
                _tiles.Block(rb).Mem.Bits[bit] = _romPaintValue;
                ContentChanged();
            }
            return;
        }
        if (_leftDown && !_painting && !_gateDragging && !_termDragging && !_dispDragging && !_blockDragging && !_chipDragging && Vector2.Distance(_mouse, _pressPos) > 4)
        {
            ReleaseButton();   // dragging from a button moves it or paints from it: it lets go
            if (_pressChip >= 0) BeginChipDrag(); else
            if (_pressPalette || _pressGate >= 0) BeginGateDrag();
            else if (_pressPalDisp || _pressDisp >= 0) BeginDispDrag();
            else if (_pressPalRom || _pressPalScreen || _pressBlock >= 0) BeginBlockDrag();
            else if (_pressPalIn || _pressPalOut || _pressPalClock || _pressPalButton || _pressTerm is not null) BeginTermDrag();
            else BeginPaint();
        }
        if (_painting) PaintTo(TileAt(_mouse));
        if (_rightDown)
        {
            // erase every cell between the last position and this one
            var t = TileAt(_mouse);
            var c = _lastErase;
            for (int guard = 0; guard < 500 && c != t; guard++)
            {
                if (Math.Abs(t.X - c.X) >= Math.Abs(t.Y - c.Y)) c.X += Math.Sign(t.X - c.X);
                else c.Y += Math.Sign(t.Y - c.Y);
                EraseTile(c);
            }
            _lastErase = t;
        }
    }

    void BeginPaint()
    {
        (int X, int Y) start;
        byte enteredFrom = 0;
        if (_press.Kind != PinKind.None)
        {
            // starting on a pin: the stroke begins on the cell next to it
            var (x, y, side) = _tiles.PinCell(_press);
            start = (x, y);
            enteredFrom = side;
        }
        else start = _pressTile;

        if (!_tiles.Paintable(start.X, start.Y)) { _leftDown = false; return; }
        PushUndo();
        _painting = true;
        _stroke.Clear();
        _cur = start;
        _enteredFrom = enteredFrom;
        _crossCandidate = enteredFrom != 0 && IsStraightAcross(start, enteredFrom, (-1, -1));
        PaintCell(start);
        Changed();
    }

    void PaintCell((int X, int Y) t)
    {
        int i = _tiles.Index(t.X, t.Y);
        if (_tiles.Cell[i] != TileBoard.Empty) return;
        _tiles.Cell[i] = TileBoard.Wire;
        _stroke.Add(i);
    }

    static byte Perpendicular(byte side) =>
        side is TileBoard.E or TileBoard.W ? (byte)(TileBoard.N | TileBoard.S) : (byte)(TileBoard.E | TileBoard.W);

    /// <summary>
    /// True when cell <paramref name="t"/> was already a straight wire running across the stroke's direction of
    /// travel (entering through <paramref name="enteredFrom"/>), ignoring cells this stroke painted and the cell
    /// the stroke came from. Passing straight through such a cell turns it into a crossing.
    /// </summary>
    bool IsStraightAcross((int X, int Y) t, byte enteredFrom, (int X, int Y) from)
    {
        int i = _tiles.Index(t.X, t.Y);
        if (_tiles.Cell[i] != TileBoard.Wire || _stroke.Contains(i)) return false;
        int fromIndex = _tiles.InBounds(from.X, from.Y) ? _tiles.Index(from.X, from.Y) : -1;
        byte around = _tiles.ConductiveNeighbours(t.X, t.Y, n => n == fromIndex || _stroke.Contains(n));
        return around == Perpendicular(enteredFrom);
    }

    /// <summary>
    /// Extends the current stroke cell by cell towards <paramref name="target"/>, making each cell conductive.
    /// Passing straight through a straight wire that runs across the stroke makes that cell a crossing;
    /// turning or stopping on a wire joins it.
    /// </summary>
    void PaintTo((int X, int Y) target)
    {
        bool changed = false;
        Span<byte> options = stackalloc byte[2];   // the directions to try from each cell, best first (refilled every step)
        for (int guard = 0; guard < 500 && _cur != target; guard++)
        {
            int dx = target.X - _cur.X, dy = target.Y - _cur.Y;
            byte horizontal = dx > 0 ? TileBoard.E : TileBoard.W;
            byte vertical = dy > 0 ? TileBoard.S : TileBoard.N;
            int count = 0;
            if (Math.Abs(dx) >= Math.Abs(dy)) { options[count++] = horizontal; if (dy != 0) options[count++] = vertical; }
            else { options[count++] = vertical; if (dx != 0) options[count++] = horizontal; }

            bool moved = false;
            for (int k = 0; k < count && !moved; k++)
            {
                byte side = options[k];
                var (sx, sy) = TileBoard.Step(side);
                var next = (X: _cur.X + sx, Y: _cur.Y + sy);
                if (!_tiles.Paintable(next.X, next.Y)) continue;

                if (_crossCandidate && side == TileBoard.Opposite(_enteredFrom))
                    _tiles.Cell[_tiles.Index(_cur.X, _cur.Y)] = TileBoard.Crossing;
                byte entered = TileBoard.Opposite(side);
                _crossCandidate = IsStraightAcross(next, entered, _cur);
                PaintCell(next);
                _cur = next;
                _enteredFrom = entered;
                moved = changed = true;
            }
            if (!moved) break;
        }
        if (changed) Changed();
    }

    // ------------------------------------------------------------------ gate placement

    void BeginGateDrag()
    {
        if (_pressPalette)
        {
            if (_tiles.FreeSlot() < 0 && Level.UnlimitedGates) GrowGates(_c.Gates.Length * 2);
            if (_tiles.FreeSlot() < 0)
            {
                Toast($"All {_tiles.GateCapacity} gates are on the board", Theme.Warn);
                _leftDown = false;
                return;
            }
            _dragGate = -1;
            _grab = (1, 1);
        }
        else
        {
            _dragGate = _pressGate;
            var (bx, by) = _tiles.BodyOrigin(_pressGate);
            _grab = (_pressTile.X - bx, _pressTile.Y - by);
        }
        _gateDragging = true;
    }

    /// <summary>Where the dragged gate's body would go, and whether it fits there.</summary>
    ((int X, int Y) Pos, bool Ok) DropTarget()
    {
        var t = TileAt(_mouse);
        var pos = (X: t.X - _grab.X, Y: t.Y - _grab.Y);
        int g = _dragGate >= 0 ? _dragGate : _tiles.FreeSlot();
        bool ok = g >= 0 && _tiles.CanPlace(g, pos.X, pos.Y, _c.Inputs.Length, _c.OutputDrivers.Length);
        return (pos, ok);
    }

    void DropGate()
    {
        _gateDragging = false;
        if (_dragGate >= 0 && _palette.Contains(_mouse))
        {
            // dropped back on the palette: remove it
            PushUndo();
            RemoveGate(_dragGate);
            Changed();
            return;
        }
        var (pos, ok) = DropTarget();
        if (!ok)
        {
            if (_board.Contains(_mouse)) Toast("A gate needs room for its body and pins, clear of other gates and terminals", Theme.Warn);
            return;
        }
        int g = _dragGate >= 0 ? _dragGate : _tiles.FreeSlot();
        if (_dragGate >= 0 && _tiles.BodyOrigin(g) == pos) return;
        PushUndo();
        _tiles.Place(g, pos.X, pos.Y);
        Changed();
    }

    void BeginTermDrag()
    {
        if (_pressTerm is { } t)
        {
            (_dragOut, _dragTerm) = t;
            var (px, py, _) = _tiles.PinCell(TermPin(t.Out, t.I));
            _termGrab = (px - _pressTile.X, py - _pressTile.Y);
        }
        else
        {
            _dragOut = _pressPalOut;
            _dragClock = _pressPalClock;   // a clock is an input terminal that sets itself
            _dragButton = _pressPalButton; // and a button one that is 1 while held
            _dragTerm = -1;
            if (_tiles.FreeTerminalSlot(_dragOut) < 0)
                GrowTerminals(_dragOut ? _c.Inputs.Length : Math.Max(4, _c.Inputs.Length * 2),
                    _dragOut ? Math.Max(4, _c.OutputDrivers.Length * 2) : _c.OutputDrivers.Length);
            // hold a new box by its middle: the pin cell is three cells towards the wiring side
            _termGrab = (_dragOut ? -3 : 3, 0);
        }
        _termDragging = true;
    }

    /// <summary>Where the dragged terminal's pin cell would go, and whether it fits there.</summary>
    ((int X, int Y) Pin, bool Ok) TermDropTarget()
    {
        var t = TileAt(_mouse);
        var pin = (X: t.X + _termGrab.X, Y: t.Y + _termGrab.Y);
        int i = _dragTerm >= 0 ? _dragTerm : _tiles.FreeTerminalSlot(_dragOut);
        bool ok = i >= 0 && _tiles.CanPlaceTerminal(_dragOut, i, pin.X, pin.Y, _c.Inputs.Length, _c.OutputDrivers.Length);
        return (pin, ok);
    }

    bool OverPalette(Vector2 m) => _palette.Contains(m) || _paletteIn.Contains(m) || _paletteOut.Contains(m) || _paletteClock.Contains(m) || _paletteButton.Contains(m) || _paletteDisp.Contains(m) ||
                                   _paletteRom.Contains(m) || _paletteScreen.Contains(m);

    void DropTerm()
    {
        _termDragging = false;
        if (_dragTerm >= 0 && OverPalette(_mouse))
        {
            PushUndo();
            RemoveTerminal(_dragOut, _dragTerm);
            Changed();
            return;
        }
        var (pin, ok) = TermDropTarget();
        if (!ok)
        {
            if (_board.Contains(_mouse) && !OverPalette(_mouse))
                Toast("A terminal needs room for its box, clear of gates, other terminals and pins", Theme.Warn);
            return;
        }
        int i = _dragTerm >= 0 ? _dragTerm : _tiles.FreeTerminalSlot(_dragOut);
        if (_dragTerm >= 0 && _tiles.PinCell(TermPin(_dragOut, i)) is var (px, py, _) && (px, py) == pin) return;
        PushUndo();
        _tiles.PlaceTerminal(_dragOut, i, pin.X, pin.Y);
        if (_dragTerm < 0 && !_dragOut)
        {
            // a new input from ADD INPUT, ADD CLOCK or ADD BUTTON: its slot may have been a clock or button before
            if (_dragClock) SetClock(i, ClockRate.Default);
            else if (ClockOf(i) >= 0) _clock[i] = 0;
            if (_dragButton) _button.Add(i); else _button.Remove(i);
            _c.Inputs[i] = false;
        }
        Changed();
    }

    void BeginDispDrag()
    {
        _dispNew = _pressDisp < 0;
        if (_dispNew)
        {
            _dragDisp = _tiles.FreeDisplaySlot();
            _dispGrab = (TileBoard.DispW / 2, TileBoard.DispH / 2);   // hold a new display by its middle
        }
        else
        {
            _dragDisp = _pressDisp;
            var (x, y) = _tiles.DisplayOrigin(_pressDisp);
            _dispGrab = (_pressTile.X - x, _pressTile.Y - y);
        }
        _dispDragging = true;
    }

    /// <summary>Where the dragged display's box would go, and whether it fits there.</summary>
    ((int X, int Y) Pos, bool Ok) DispDropTarget()
    {
        var t = TileAt(_mouse);
        var pos = (X: t.X - _dispGrab.X, Y: t.Y - _dispGrab.Y);
        return (pos, _tiles.CanPlaceDisplay(_dragDisp, pos.X, pos.Y, _c.Inputs.Length, _c.OutputDrivers.Length));
    }

    void DropDisp()
    {
        _dispDragging = false;
        if (!_dispNew && OverPalette(_mouse))
        {
            PushUndo();
            _tiles.RemoveDisplay(_dragDisp);
            Changed();
            return;
        }
        var (pos, ok) = DispDropTarget();
        if (!ok)
        {
            if (_board.Contains(_mouse) && !OverPalette(_mouse))
                Toast("A display needs room for its box and pins, clear of gates, terminals and other pins", Theme.Warn);
            return;
        }
        if (!_dispNew && _tiles.DisplayOrigin(_dragDisp) == pos) return;
        PushUndo();
        _tiles.PlaceDisplay(_dragDisp, pos.X, pos.Y);
        Changed();
    }

    void BeginChipDrag()
    {
        _dragChip = _pressChip;
        var (x, y) = _tiles.ChipOrigin(_pressChip);
        _chipGrab = (_pressTile.X - x, _pressTile.Y - y);
        _chipDragging = true;
    }

    /// <summary>Where the dragged chip's box would go, and whether it fits there.</summary>
    ((int X, int Y) Pos, bool Ok) ChipDropTarget()
    {
        var t = TileAt(_mouse);
        var pos = (X: t.X - _chipGrab.X, Y: t.Y - _chipGrab.Y);
        return (pos, _tiles.CanPlaceChip(_dragChip, _tiles.Chip(_dragChip).Def, pos.X, pos.Y, _c.Inputs.Length, _c.OutputDrivers.Length));
    }

    void DropChip()
    {
        _chipDragging = false;
        var (pos, ok) = ChipDropTarget();
        if (!ok)
        {
            if (_board.Contains(_mouse) && !OverPalette(_mouse))
                Toast("A chip needs room for its box and pins, clear of gates, terminals and other pins", Theme.Warn);
            return;
        }
        if (_tiles.ChipOrigin(_dragChip) == pos) return;
        PushUndo();
        _tiles.PlaceChip(_dragChip, pos.X, pos.Y);
        Changed();
    }

    /// <summary>Where a chip picked from the menu would go: its box centred on the mouse.</summary>
    (int X, int Y) ChipPlaceOrigin(ChipDef def)
    {
        var t = TileAt(_mouse);
        var (bw, bh) = TileBoard.ChipBox(def);
        return (t.X - bw / 2, t.Y - bh / 2);
    }

    void PlaceChipAt()
    {
        var def = _placingChip!;
        var (x, y) = ChipPlaceOrigin(def);
        if (!_tiles.CanPlaceChip(-1, def, x, y, _c.Inputs.Length, _c.OutputDrivers.Length))
        {
            Toast("It doesn't fit there: a chip needs room for its box and pins", Theme.Warn);
            return;
        }
        PushUndo();
        _tiles.PlaceChip(_tiles.AddChip(def), x, y);
        Changed();
    }

    /// <summary>Ctrl+P: packages the selection into a chip, then asks for its name.</summary>
    void PackageSelection()
    {
        if (!_inSandbox) { Toast("Chips are made and used in the sandbox", Theme.Dim2); return; }
        if (!_hasSel) { Toast("Shift+drag over a circuit with its input and output terminals first, then Ctrl+P", Theme.Dim2); return; }
        var (x0, y0, x1, y1) = SelRect();
        var (def, error) = _tiles.Package(_c, x0, y0, x1, y1, InName, OutName);
        if (def is null) { Toast(error!, Theme.Warn); return; }
        _toChip = def;
        _toSave = null;
        _namingSave = false;
        _naming = "";
    }

    void FinishSavingChip()
    {
        var def = _toChip!;
        string name = (_naming ?? "").Trim();
        if (name.Length == 0) name = $"CHIP {_save.Chips.Count + 1}";
        def.Name = name;
        int existing = _save.Chips.FindIndex(c => c.Name == name);
        if (existing >= 0) _save.Chips[existing] = def; else _save.Chips.Add(def);
        _save.Write();
        _naming = null;
        _toChip = null;
        _hasSel = false;
        Toast($"{(existing >= 0 ? "Replaced" : "Saved")} chip {name} ({DescribeChip(def)}). K opens your chips", Theme.Pass);
    }

    static string DescribeChip(ChipDef d) =>
        $"{d.Inputs.Count} in, {d.Outputs.Count} out, {d.GateCount} gate{(d.GateCount == 1 ? "" : "s")}";

    void BeginBlockDrag()
    {
        _blockNew = _pressBlock < 0;
        if (_blockNew)
        {
            _newKind = _pressPalRom ? BlockKind.Rom : BlockKind.Screen;
            var (bw, bh) = TileBoard.BlockBox(_newLogW[(int)_newKind], _newLogH[(int)_newKind]);
            _dragBlock = -1;
            _blockGrab = (bw / 2, bh / 2);   // hold a new block by its middle
        }
        else
        {
            _dragBlock = _pressBlock;
            var (x, y) = _tiles.BlockOrigin(_pressBlock);
            _blockGrab = (_pressTile.X - x, _pressTile.Y - y);
        }
        _blockDragging = true;
    }

    /// <summary>Kind and size (log2) of the block being dragged.</summary>
    (BlockKind Kind, int LogW, int LogH) DragBlockShape()
    {
        if (_blockNew) return (_newKind, _newLogW[(int)_newKind], _newLogH[(int)_newKind]);
        var m = _tiles.Block(_dragBlock).Mem;
        return (m.Kind, m.LogW, m.LogH);
    }

    /// <summary>Where the dragged block's box would go, and whether it fits there.</summary>
    ((int X, int Y) Pos, bool Ok) BlockDropTarget()
    {
        var t = TileAt(_mouse);
        var pos = (X: t.X - _blockGrab.X, Y: t.Y - _blockGrab.Y);
        var (kind, lw, lh) = DragBlockShape();
        return (pos, _tiles.CanPlaceBlock(_dragBlock, kind, lw, lh, pos.X, pos.Y, _c.Inputs.Length, _c.OutputDrivers.Length));
    }

    void DropBlock()
    {
        _blockDragging = false;
        if (!_blockNew && OverPalette(_mouse))
        {
            PushUndo();
            _tiles.RemoveBlock(_dragBlock);
            Changed();
            return;
        }
        var (pos, ok) = BlockDropTarget();
        if (!ok)
        {
            if (_board.Contains(_mouse) && !OverPalette(_mouse))
                Toast("A ROM or screen needs room for its box and pins, clear of gates, terminals and other pins", Theme.Warn);
            return;
        }
        if (!_blockNew && _tiles.BlockOrigin(_dragBlock) == pos) return;
        PushUndo();
        int b = _blockNew ? _tiles.AddBlock(new MemBlock(_newKind, _newLogW[(int)_newKind], _newLogH[(int)_newKind])) : _dragBlock;
        _tiles.PlaceBlock(b, pos.X, pos.Y);
        Changed();
    }

    /// <summary>
    /// Doubles or halves the width (dw) or height (dh) of the block under the mouse, or of the next one from the
    /// ROM / SCREEN palette button under it. Sizes go from 1 to 64.
    /// </summary>
    void ResizeHovered(int dw, int dh)
    {
        if (Overlay || _painting || _blockDragging || _romPaint >= 0) return;
        foreach (var kind in new[] { BlockKind.Rom, BlockKind.Screen })
        {
            if (!(kind == BlockKind.Rom ? _paletteRom : _paletteScreen).Contains(_mouse)) continue;
            int k = (int)kind;
            _newLogW[k] = Math.Clamp(_newLogW[k] + dw, 0, MemBlock.MaxLog);
            _newLogH[k] = Math.Clamp(_newLogH[k] + dh, 0, MemBlock.MaxLog);
            return;
        }
        int b = BlockAt(_mouse);
        if (b < 0) return;
        if (_tiles.Block(b).Locked) { Toast("This is part of the puzzle: it can't be resized", Theme.Dim2); return; }
        var m = _tiles.Block(b).Mem;
        int lw = m.LogW + dw, lh = m.LogH + dh;
        if (lw < 0 || lh < 0 || lw > MemBlock.MaxLog || lh > MemBlock.MaxLog) { Toast("Sizes go from 1 to 64", Theme.Dim2); return; }
        var before = Snapshot();
        if (!_tiles.ResizeBlock(b, lw, lh, _c.Inputs.Length, _c.OutputDrivers.Length))
        {
            Toast("No room to grow it there: its box and pins would hit something", Theme.Warn);
            return;
        }
        PushUndo(before);
        Changed();
    }

    /// <summary>Takes a terminal off the board; an input's value goes back to 0.</summary>
    void RemoveTerminal(bool output, int i)
    {
        _tiles.RemoveTerminal(output, i);
        if (output) return;
        _c.Inputs[i] = false;
        if (i < _clock.Count) _clock[i] = 0;
        _button.Remove(i);
        if (_held == i) _held = -1;
    }

    /// <summary>A click on a clock: slower, or faster with Shift, wrapping round.</summary>
    void CycleClock(int i)
    {
        PushUndo();
        SetClock(i, (ClockOf(i) + (ShiftDown() ? -1 : 1) + ClockRate.Count) % ClockRate.Count);
        ContentChanged();
    }

    /// <summary>Takes a gate off the board and forgets its fixed values, so its slot comes back fresh.</summary>
    void RemoveGate(int g)
    {
        _tiles.Remove(g);
        Array.Clear(_c.Gates[g].Fixed);
        _c.Gates[g].Output = false;
    }

    void CancelPaint()
    {
        if (_painting && _undo.Count > 0)
        {
            _editOpen = false;
            Restore(_undo.Pop());
            Changed();
        }
        _painting = false;
        _leftDown = false;
    }

    void OnMouseUp(IMouse mouse, MouseButton button)
    {
        _mouse = mouse.Position;
        if (button == MouseButton.Middle)
        {
            _panning = false;
            return;
        }
        if (button == MouseButton.Right)
        {
            if (_rightDown)
            {
                _rightDown = false;
                if (!_erasedAny && _undo.Count > 0) { _undo.Pop(); _editOpen = false; }
            }
            return;
        }
        if (button == MouseButton.Left && _selecting)
        {
            _selecting = false;
            _selB = World(TileAt(_mouse));
            return;
        }
        if (button == MouseButton.Left && _romPaint >= 0)
        {
            _romPaint = -1;
            return;
        }
        if (button == MouseButton.Left && _resizing >= 0)
        {
            FinishResize();
            return;
        }
        if (button == MouseButton.Left) ReleaseButton();
        if (button != MouseButton.Left || !_leftDown) return;
        _leftDown = false;

        if (_painting)
        {
            _painting = false;
            Changed();   // the stroke is checked for shorts as a whole, so it can pass over a wire on its way
            return;
        }
        if (_gateDragging)
        {
            DropGate();
            return;
        }
        if (_termDragging)
        {
            DropTerm();
            return;
        }
        if (_dispDragging)
        {
            DropDisp();
            return;
        }
        if (_blockDragging)
        {
            DropBlock();
            return;
        }
        if (_chipDragging)
        {
            DropChip();
            return;
        }

        // a click without dragging
        if (_press.Kind == PinKind.GateIn && _c.Gates[_press.Index].Drivers[_press.Pin].IsNone)
        {
            PushUndo();
            var fixedPins = _c.Gates[_press.Index].Fixed;
            fixedPins[_press.Pin] = !fixedPins[_press.Pin];
            Changed();
        }
        else if ((_press.Kind == PinKind.LevelIn && IsButton(_press.Index)) || (_pressTerm is { Out: false } pressed && IsButton(pressed.I))) { }   // let go above
        else if (_press.Kind == PinKind.LevelIn && ClockOf(_press.Index) >= 0) CycleClock(_press.Index);
        else if (_pressTerm is { Out: false } clock && ClockOf(clock.I) >= 0) CycleClock(clock.I);
        else if (_press.Kind == PinKind.LevelIn)
        {
            StopTests();
            _c.Inputs[_press.Index] = !_c.Inputs[_press.Index];
            _selectedRow = -1;
        }
        else if (_pressTerm is { Out: false } input)
        {
            StopTests();
            _c.Inputs[input.I] = !_c.Inputs[input.I];
            _selectedRow = -1;
        }
        else if (_press.Kind == PinKind.None && _tiles.Paintable(_pressTile.X, _pressTile.Y))
        {
            var (x, y) = _pressTile;
            int i = _tiles.Index(x, y);
            if (_tiles.Cell[i] == TileBoard.Empty)
            {
                PushUndo();
                _tiles.Cell[i] = TileBoard.Wire;
                Changed();
            }
            else if (CanCross(x, y))
            {
                PushUndo();
                _tiles.Cell[i] = _tiles.Cell[i] == TileBoard.Crossing ? TileBoard.Wire : TileBoard.Crossing;
                Changed();
            }
        }
    }

    /// <summary>A cell can be a crossing when it has conductive neighbours on both axes.</summary>
    bool CanCross(int x, int y)
    {
        byte n = _tiles.ConductiveNeighbours(x, y);
        return (n & (TileBoard.N | TileBoard.S)) != 0 && (n & (TileBoard.E | TileBoard.W)) != 0;
    }

    void OnScroll(float dy)
    {
        if (_onMenu) return;
        if (_showBlueprints) { _bpScroll = MathF.Max(0, _bpScroll - dy * 40); return; }
        if (_showSaves) { _savesScroll = MathF.Max(0, _savesScroll - dy * 40); return; }
        if (_showChips) { _chipScroll = MathF.Max(0, _chipScroll - dy * 40); return; }
        if (_tiles.FreeTerminals && !Overlay && (_paletteRom.Contains(_mouse) || _paletteScreen.Contains(_mouse)))
        {
            // the wheel over ROM / SCREEN sets the next one's size: up doubles, down halves; the height, or the width with Shift
            // (touchpads send small fractions of a notch: one step per whole notch)
            _sizeWheel += dy;
            int step = (int)_sizeWheel, k = (int)(_paletteRom.Contains(_mouse) ? BlockKind.Rom : BlockKind.Screen);
            _sizeWheel -= step;
            if (step == 0) return;
            if (ShiftDown()) _newLogW[k] = Math.Clamp(_newLogW[k] + step, 0, MemBlock.MaxLog);
            else _newLogH[k] = Math.Clamp(_newLogH[k] + step, 0, MemBlock.MaxLog);
            return;
        }
        if (_side.Contains(_mouse)) _scroll -= dy * 3;
        else if (_tiles.Infinite && _board.Contains(_mouse) && !Overlay) ZoomAt(_mouse, MathF.Pow(1.15f, dy));
    }

    void OnKeyChar(IKeyboard kb, char ch)
    {
        if (_naming is null || ch < ' ' || ch > '~' || _naming.Length >= 24) return;
        _naming += char.ToUpperInvariant(ch);
    }

    void OnKeyDown(IKeyboard kb, Key key, int scancode)
    {
        bool ctrl = kb.IsKeyPressed(Key.ControlLeft) || kb.IsKeyPressed(Key.ControlRight);
        if (_onMenu)
        {
            switch (key)
            {
                case Key.Enter or Key.KeypadEnter or Key.Space or Key.P: LoadLevel(_li); break;
                case Key.L: LoadLevel(_li); _showLevels = true; break;
                case Key.S: OpenSandbox(); break;
            }
            return;
        }
        if (_naming is not null)
        {
            // the name prompt takes the keyboard; letters arrive through OnKeyChar
            if (key == Key.Backspace && _naming.Length > 0) _naming = _naming[..^1];
            else if (key is Key.Enter or Key.KeypadEnter) FinishSaving();
            else if (key == Key.Escape) { _naming = null; _toSave = null; _toChip = null; _namingSave = false; }
            return;
        }
        if (_showBlueprints && key is not (Key.Escape or Key.B)) return;
        if (_showSaves && key is not (Key.Escape or Key.O)) return;
        if (_showChips && key is not (Key.Escape or Key.K)) return;
        switch (key)
        {
            case Key.Z when ctrl: Undo(); break;
            case Key.C when ctrl: CopySelection(cut: false); break;
            case Key.X when ctrl: CopySelection(cut: true); break;
            case Key.V when ctrl:
                if (_clipboard is null) Toast("Nothing copied yet: Shift+drag to select, then Ctrl+C", Theme.Dim2);
                else BeginPaste(_clipboard);
                break;
            case Key.S when ctrl && ShiftDown() && _inSandbox: BeginNamingSave(); break;
            case Key.S when ctrl: SaveSelectionAsBlueprint(); break;
            case Key.P when ctrl: PackageSelection(); break;
            case Key.K when _inSandbox && !ctrl: _showChips = !_showChips; _chipScroll = 0; _confirmDeleteChip = null; break;
            case Key.O when _inSandbox: _showSaves = !_showSaves; _savesScroll = 0; _confirmDelete = null; break;
            case Key.A when ctrl: SelectAll(); break;
            case Key.Delete:
            case Key.Backspace: DeleteSelection(); break;
            case Key.B when !ctrl: _showBlueprints = !_showBlueprints; _bpScroll = 0; _confirmDeleteBp = null; break;
            case Key.T when !ctrl:
            case Key.Enter: RunTests(); break;
            case Key.Space: _paused = !_paused; break;
            case Key.S when _paused && !ctrl: StepSim(1); break;
            case Key.R when !ctrl: ResetSim(); break;
            case Key.Home when _tiles.Infinite: RecenterCamera(); break;
            case Key.Escape when Playing: StopTests(); Toast("Tests stopped", Theme.Dim2); break;
            case Key.Escape:
                if (_painting) CancelPaint(); else if (_resizing >= 0) _resizing = -1; else if (_gateDragging || _termDragging || _dispDragging || _blockDragging || _chipDragging) _gateDragging = _termDragging = _dispDragging = _blockDragging = _chipDragging = _leftDown = false;
                else if (_showChips && _confirmDeleteChip is not null) _confirmDeleteChip = null;
                else if (_showChips) _showChips = false;
                else if (_placingChip is not null) _placingChip = null;
                else if (_showBlueprints && _confirmDeleteBp is not null) _confirmDeleteBp = null;
                else if (_showBlueprints) _showBlueprints = false;
                else if (_confirmDelete is not null) _confirmDelete = null;
                else if (_showSaves) _showSaves = false;
                else if (_pasting is not null) _pasting = null;
                else if (_hasSel) _hasSel = _selecting = false;
                else if (_showLevels || !_inSandbox) _showLevels = !_showLevels;
                else ShowMenu();
                break;
            case Key.L when !_inSandbox: _showLevels = !_showLevels; break;
            case Key.Left when _showLevels && _levelPage > 0 && IsUnlocked(Levels.ChapterStart(_levelPage - 1)): _levelPage--; break;
            case Key.Right when _showLevels && _levelPage >= 0 && _levelPage < Levels.Chapters.Length - 1
                                && IsUnlocked(Levels.ChapterStart(_levelPage + 1)): _levelPage++; break;
            case Key.M: ShowMenu(); break;
            case Key.N:
            case Key.PageDown: if (!_inSandbox && IsUnlocked(_li + 1)) LoadLevel(_li + 1); break;
            case Key.P:
            case Key.PageUp: if (!_inSandbox) LoadLevel(_li - 1); break;
            case Key.LeftBracket: ResizeHovered(-1, 0); break;
            case Key.RightBracket: ResizeHovered(1, 0); break;
            case Key.Minus or Key.KeypadSubtract: ResizeHovered(0, -1); break;
            case Key.Equal or Key.KeypadAdd: ResizeHovered(0, 1); break;
            case Key.Number1: _speed = 0; break;
            case Key.Number2: _speed = 1; break;
            case Key.Number3: _speed = 2; break;
            case Key.Number4: _speed = 3; break;
            case Key.Number5: _speed = 4; break;
            case Key.Number6: _speed = 5; break;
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
        if (_onMenu)
        {
            DrawMainMenu();
            DrawToast();
            var mbg = Theme.Bg;
            _gfx.Draw(_b.Vertices, _b.Count, mbg.R, mbg.G, mbg.B, _W, _H);
            return;
        }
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
        else _levelPage = -1;
        if (_showBlueprints)
        {
            _buttons.Clear();
            _rowRects.Clear();
            DrawBlueprintMenu();
        }
        if (_showSaves)
        {
            _buttons.Clear();
            _rowRects.Clear();
            DrawSavesMenu();
        }
        if (_showChips)
        {
            _buttons.Clear();
            _rowRects.Clear();
            DrawChipMenu();
        }
        if (_naming is not null)
        {
            _buttons.Clear();
            _rowRects.Clear();
            DrawNamePrompt();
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

        // empty cells are faint squares, so the grid is visible
        float gap = MathF.Max(1f, MathF.Round(_t * 0.06f));
        var (x0, y0, x1, y1) = VisibleCells();
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if (_tiles.Paintable(x, y) && !_tiles.Conductive(x, y))
                    _b.Rect(_gx + x * _t + gap, _gy + y * _t + gap, _t - 2 * gap, _t - 2 * gap, Theme.Slot);

        // conductive cells: each cell is inset by the grid gap, and the gap is filled where two cells connect
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if (_tiles.Conductive(x, y)) DrawCell(x, y, gap);

        // hovered cell
        var hover = TileAt(_mouse);
        if (!Overlay && _tiles.Paintable(hover.X, hover.Y) && HitPin(_mouse).Kind == PinKind.None)
            _b.RectOutline(_gx + hover.X * _t, _gy + hover.Y * _t, _t, _t, 1.5f, Theme.Accent.WithAlpha(0.6f));

        for (int g = 0; g < _c.Gates.Length; g++)
            if (_tiles.IsPlaced(g)) DrawGate(g);
        for (int i = 0; i < _c.Inputs.Length; i++)
            if (_tiles.IsTerminalPlaced(false, i)) DrawInputTerminal(i);
        int match = MatchingRow();
        if (_tiles.DisplayOutputs) DrawPuzzleDisplay(match);
        else
            for (int o = 0; o < _c.OutputDrivers.Length; o++)
                if (_tiles.IsTerminalPlaced(true, o)) DrawOutputTerminal(o, match);
        for (int d = 0; d < _tiles.DisplaySlots; d++)
            if (_tiles.IsDisplayPlaced(d) && !(_dispDragging && !_dispNew && d == _dragDisp && !OverPalette(_mouse)))
                DrawDisplay(DisplayRect(d), k => DisplaySegment(d, k), null, DisplayAt(_mouse) == d && !Overlay && !_painting);
        for (int b = 0; b < _tiles.BlockSlots; b++)
            if (_tiles.IsBlockPlaced(b) && !(_blockDragging && !_blockNew && b == _dragBlock && !OverPalette(_mouse)))
                DrawBlock(b, match);
        for (int k = 0; k < _tiles.ChipSlots; k++)
            if (_tiles.IsChipPlaced(k) && !(_chipDragging && k == _dragChip)) DrawChip(k, ChipRect(k));

        var hoverPin = Overlay || _gateDragging || _termDragging || _dispDragging || _blockDragging || _chipDragging ? PinRef.None : HitPin(_mouse);
        foreach (var p in AllPins())
            DrawPin(PinPos(p), PinValue(p), IsDriven(p), p == hoverPin);

        DrawPalette();
        if (_tiles.FreeTerminals)
        {
            DrawTermPalette(_paletteIn, false);
            DrawTermPalette(_paletteOut, true);
            DrawClockPalette(_paletteClock);
            DrawButtonPalette(_paletteButton);
            DrawDisplayPalette(_paletteDisp);
            DrawBlockPalette(_paletteRom, BlockKind.Rom);
            DrawBlockPalette(_paletteScreen, BlockKind.Screen);
        }
        if (_gateDragging) DrawGateGhost();
        if (_termDragging) DrawTermGhost();
        if (_dispDragging) DrawDispGhost();
        if (_blockDragging) DrawBlockGhost();
        if (_resizing >= 0) DrawResizeGhost();
        if (_chipDragging) DrawChipGhost(_tiles.Chip(_dragChip).Def, ChipDropTarget().Pos, ChipDropTarget().Ok);
        if (_placingChip is { } pc && !Overlay && _board.Contains(_mouse))
        {
            var at = ChipPlaceOrigin(pc);
            DrawChipGhost(pc, at, _tiles.CanPlaceChip(-1, pc, at.X, at.Y, _c.Inputs.Length, _c.OutputDrivers.Length));
        }
        DrawSelection();
        if (_pasting is not null && !Overlay && _board.Contains(_mouse)) DrawPasteGhost();
        DrawBlueprintButton();
        if (_inSandbox) DrawChipButton();
    }

    /// <summary>ADD INPUT / ADD OUTPUT: drag from it to place a terminal; drop a terminal on it to remove one.</summary>
    void DrawTermPalette(RectF r, bool output)
    {
        bool hover = r.Contains(_mouse) && !Overlay && !_painting;
        bool dropRemoves = hover && ((_termDragging && _dragTerm >= 0) || (_gateDragging && _dragGate >= 0));
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, dropRemoves ? Theme.Fail.WithAlpha(0.25f) : hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 1.5f, dropRemoves ? Theme.Fail : Theme.PanelEdge);

        // a little terminal box with its pin on the wiring side
        float bw = 26, bh = 16, ix = r.X + 10, iy = r.Y + (r.H - bh) / 2;
        _b.RoundRect(ix, iy, bw, bh, 3, Theme.Panel);
        _b.RoundRectOutline(ix, iy, bw, bh, 3, 1.5f, output ? Theme.Warn : Theme.Accent);
        _b.Circle(output ? ix : ix + bw, iy + bh / 2, 2.5f, Theme.PinOff);

        float tx = ix + bw + 10;
        if (dropRemoves)
        {
            _b.Text("REMOVE", tx, r.Y + r.H / 2 - 7, 2, Theme.Fail);
            return;
        }
        _b.Text(output ? "ADD OUTPUT" : "ADD INPUT", tx, r.Y + 7, 2, Theme.Text);
        int placed = _tiles.PlacedTerminals(output) - (output ? 0 : PlacedClocks() + PlacedButtons());   // clocks and buttons have their own counts
        _b.Text($"{placed} PLACED", tx, r.Y + r.H - 17, 2, Theme.Dim2);
    }

    int PlacedClocks() => Enumerable.Range(0, _c.Inputs.Length).Count(i => ClockOf(i) >= 0 && _tiles.IsTerminalPlaced(false, i));

    /// <summary>A square wave in a box w wide and 2h tall, centred on cy: low, up, high, down, low.</summary>
    void DrawWave(float x, float cy, float w, float h, float t, Color4 col)
    {
        if (w <= 0) return;
        float q = w / 4;
        Span<Vector2> pts = stackalloc Vector2[6]
        {
            new(x, cy + h), new(x + q, cy + h), new(x + q, cy - h),
            new(x + 3 * q, cy - h), new(x + 3 * q, cy + h), new(x + w, cy + h),
        };
        _b.Polyline(pts, t, col);
    }

    /// <summary>ADD CLOCK: drag from it to place a clock, an input that switches itself on and off.</summary>
    void DrawClockPalette(RectF r)
    {
        bool hover = r.Contains(_mouse) && !Overlay && !_painting;
        bool dropRemoves = hover && ((_termDragging && _dragTerm >= 0) || (_gateDragging && _dragGate >= 0));
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, dropRemoves ? Theme.Fail.WithAlpha(0.25f) : hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 1.5f, dropRemoves ? Theme.Fail : Theme.PanelEdge);

        // a little terminal box with a wave in it and its pin on the right
        float bw = 26, bh = 16, ix = r.X + 10, iy = r.Y + (r.H - bh) / 2;
        _b.RoundRect(ix, iy, bw, bh, 3, Theme.Panel);
        _b.RoundRectOutline(ix, iy, bw, bh, 3, 1.5f, Theme.Accent);
        DrawWave(ix + 4, iy + bh / 2, bw - 8, 3.5f, 1.5f, Theme.Accent);
        _b.Circle(ix + bw, iy + bh / 2, 2.5f, Theme.PinOff);

        float tx = ix + bw + 10;
        if (dropRemoves)
        {
            _b.Text("REMOVE", tx, r.Y + r.H / 2 - 7, 2, Theme.Fail);
            return;
        }
        _b.Text("ADD CLOCK", tx, r.Y + 7, 2, Theme.Text);
        _b.Text($"{PlacedClocks()} PLACED", tx, r.Y + r.H - 17, 2, Theme.Dim2);
    }

    int PlacedButtons() => _button.Count(i => i < _c.Inputs.Length && _tiles.IsTerminalPlaced(false, i));

    /// <summary>ADD BUTTON: drag from it to place a push button, an input that is 1 only while the mouse holds it.</summary>
    void DrawButtonPalette(RectF r)
    {
        bool hover = r.Contains(_mouse) && !Overlay && !_painting;
        bool dropRemoves = hover && ((_termDragging && _dragTerm >= 0) || (_gateDragging && _dragGate >= 0));
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, dropRemoves ? Theme.Fail.WithAlpha(0.25f) : hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 1.5f, dropRemoves ? Theme.Fail : Theme.PanelEdge);

        // a little terminal box with a round button in it and its pin on the right
        float bw = 26, bh = 16, ix = r.X + 10, iy = r.Y + (r.H - bh) / 2;
        _b.RoundRect(ix, iy, bw, bh, 3, Theme.Panel);
        _b.RoundRectOutline(ix, iy, bw, bh, 3, 1.5f, Theme.Accent);
        _b.Circle(ix + bw / 2, iy + bh / 2, 4.5f, Theme.Accent);
        _b.Circle(ix + bw, iy + bh / 2, 2.5f, Theme.PinOff);

        float tx = ix + bw + 10;
        if (dropRemoves)
        {
            _b.Text("REMOVE", tx, r.Y + r.H / 2 - 7, 2, Theme.Fail);
            return;
        }
        _b.Text("ADD BUTTON", tx, r.Y + 7, 2, Theme.Text);
        _b.Text($"{PlacedButtons()} PLACED", tx, r.Y + r.H - 17, 2, Theme.Dim2);
    }

    /// <summary>ADD DISPLAY: drag from it to place an 8-segment display; drop a display on it to remove it.</summary>
    void DrawDisplayPalette(RectF r)
    {
        bool hover = r.Contains(_mouse) && !Overlay && !_painting;
        bool dropRemoves = hover && ((_dispDragging && !_dispNew) || (_blockDragging && !_blockNew) || (_termDragging && _dragTerm >= 0) || (_gateDragging && _dragGate >= 0));
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, dropRemoves ? Theme.Fail.WithAlpha(0.25f) : hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 1.5f, dropRemoves ? Theme.Fail : Theme.PanelEdge);
        // a little "8."
        float ih = r.H - 14, iw = ih * 0.62f, ix = r.X + 10, iy = r.Y + 7;
        DrawSegments(ix, iy, iw, ih, _ => true, null);
        float tx = ix + iw + 14;
        if (dropRemoves)
        {
            _b.Text("REMOVE", tx, r.Y + r.H / 2 - 7, 2, Theme.Fail);
            return;
        }
        _b.Text("ADD DISPLAY", tx, r.Y + 7, 2, Theme.Text);
        _b.Text($"{_tiles.PlacedDisplays} PLACED", tx, r.Y + r.H - 17, 2, Theme.Dim2);
    }

    /// <summary>ADD ROM / ADD SCREEN: drag from it to place one of the size shown ([ ] and - = change it while hovering).</summary>
    void DrawBlockPalette(RectF r, BlockKind kind)
    {
        bool hover = r.Contains(_mouse) && !Overlay && !_painting;
        bool dropRemoves = hover && ((_blockDragging && !_blockNew) || (_dispDragging && !_dispNew) || (_termDragging && _dragTerm >= 0) || (_gateDragging && _dragGate >= 0));
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, dropRemoves ? Theme.Fail.WithAlpha(0.25f) : hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 1.5f, dropRemoves ? Theme.Fail : Theme.PanelEdge);
        // a little 3x3 grid of bits
        float cs = 6, ix = r.X + 9, iy = r.Y + (r.H - 3 * cs) / 2;
        for (int j = 0; j < 3; j++)
            for (int i = 0; i < 3; i++)
                _b.Rect(ix + i * cs + 0.5f, iy + j * cs + 0.5f, cs - 1, cs - 1,
                    (i + 2 * j) % 3 == 0 ? (kind == BlockKind.Rom ? Theme.Accent : Theme.On) : Theme.WireOff);
        float tx = r.X + 34;
        if (dropRemoves)
        {
            _b.Text("REMOVE", tx, r.Y + r.H / 2 - 7, 2, Theme.Fail);
            return;
        }
        int k = (int)kind;
        _b.Text(kind == BlockKind.Rom ? "ROM" : "SCREEN", tx, r.Y + 7, 2, Theme.Text);
        _b.Text($"{1 << _newLogW[k]}X{1 << _newLogH[k]}", tx, r.Y + r.H - 17, 2, Theme.Dim2);
    }

    /// <summary>Outline of where the dragged block would land, coloured like the gate ghost.</summary>
    void DrawBlockGhost()
    {
        if (OverPalette(_mouse)) return;
        var (pos, ok) = BlockDropTarget();
        var (_, lw, lh) = DragBlockShape();
        var (bw, bh) = TileBoard.BlockBox(lw, lh);
        int wires = 0;
        for (int y = pos.Y; y < pos.Y + bh; y++)
            for (int x = pos.X; x < pos.X + bw; x++)
                if (_tiles.Conductive(x, y)) wires++;
        var col = !ok ? Theme.Fail : wires > 0 ? Theme.Warn : Theme.Accent;
        float x0 = _gx + pos.X * _t, y0 = _gy + pos.Y * _t, w = bw * _t, h = bh * _t;
        _b.RoundRect(x0, y0, w, h, 6, col.WithAlpha(0.18f));
        _b.RoundRectOutline(x0, y0, w, h, 6, 2, col);
    }

    /// <summary>The box a block being resized by its grip would have, with the size it would be.</summary>
    void DrawResizeGhost()
    {
        var (lw, lh, ok) = ResizeTarget();
        var m = _tiles.Block(_resizing).Mem;
        bool same = lw == m.LogW && lh == m.LogH;
        var (x, y) = _tiles.BlockOrigin(_resizing);
        var (bw, bh) = TileBoard.BlockBox(lw, lh);
        var col = !ok ? Theme.Fail : Theme.Accent;
        float x0 = _gx + x * _t, y0 = _gy + y * _t, w = bw * _t, h = bh * _t;
        if (!same)
        {
            _b.RoundRect(x0, y0, w, h, 6, col.WithAlpha(0.18f));
            _b.RoundRectOutline(x0, y0, w, h, 6, 2, col);
        }
        // the size, beside the mouse
        string label = $"{1 << lw}X{1 << lh}";
        float lx = _mouse.X + 16, ly = _mouse.Y + 12, lwid = Batch2D.TextWidth(label, 2) + 16;
        _b.RoundRect(lx, ly, lwid, 26, 5, Theme.Panel);
        _b.RoundRectOutline(lx, ly, lwid, 26, 5, 1.5f, col);
        _b.Text(label, lx + 8, ly + 6, 2, same ? Theme.Dim2 : ok ? Theme.Text : Theme.Fail);
    }

    /// <summary>
    /// A ROM or screen: a panel with its bit grid and pin names. A ROM's set bits are blue and the bit its address
    /// points at is outlined. A screen's lit pixels are green; on a puzzle row that checks the screen, pixels that
    /// differ from the wanted picture are red (bright: lit but shouldn't be; faint: should be lit).
    /// </summary>
    void DrawBlock(int b, int matchRow)
    {
        var blk = _tiles.Block(b);
        var m = blk.Mem;
        var r = BlockRect(b);
        bool hover = BlockAt(_mouse) == b && !Overlay && !_painting && !blk.Locked;
        string[]? want = null;
        if (!m.IsRom && matchRow >= 0 && matchRow < Level.Tests.Count && Level.Tests[matchRow].Screens is { } scr &&
            ScreenNumber(b) is var sn && sn < scr.Length)
            want = scr[sn];
        bool Want(int i) => want is not null && i / m.W < want.Length && i % m.W < want[i / m.W].Length && want[i / m.W][i % m.W] == '1';
        Color4 edge = Theme.PanelEdge;
        if (want is not null) edge = Verifier.ScreenShows(m, want) ? Theme.Pass : Theme.Fail;
        else if (m.IsRom && m.Output) edge = Theme.On;
        else if (blk.Locked) edge = Theme.GateEdge;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 2, edge);

        var g = BlockGrid(b);
        _b.Rect(g.X, g.Y, g.W, g.H, Theme.Bg);
        float px = g.W / m.W, py = g.H / m.H, gap = px >= 5 ? 1 : 0;
        int addr = _c.Address(m);
        for (int i = 0; i < m.Bits.Length; i++)
        {
            bool on = m.Bits[i];
            Color4 col;
            if (m.IsRom) col = on ? Theme.Accent : Theme.Slot;
            else if (want is not null && Want(i) != on) col = on ? Theme.Fail : Theme.Fail.WithAlpha(0.4f);
            else col = on ? Theme.On : Theme.Slot;
            if (!on && col == Theme.Slot && gap == 0) continue;   // tiny bits: the dark grid background is enough
            _b.Rect(g.X + i % m.W * px + gap / 2, g.Y + i / m.W * py + gap / 2, px - gap, py - gap, col);
        }
        // where the address points (for a screen, where a write would land)
        var ac = (X: g.X + addr % m.W * px, Y: g.Y + addr / m.W * py);
        _b.RectOutline(ac.X, ac.Y, px, py, MathF.Max(1, MathF.Min(px, py) * 0.15f),
            m.IsRom ? (m.Output ? Theme.On : Theme.Warn) : (_c.Value(m.Drivers[m.PinWE]) ? Theme.Warn : Theme.Dim));

        // the resize grip, while the mouse is over the block: three short diagonal lines in its corner
        if ((hover && _resizing < 0) || _resizing == b)
        {
            var gr = GripRect(b);
            var gc = GripRect(b).Contains(_mouse) || _resizing == b ? Theme.Accent : Theme.Dim;
            float gx = gr.Right - 3, gy = gr.Bottom - 3, gs = gr.W - 4;
            for (int i = 1; i <= 3; i++)
            {
                float d = gs * i / 3;
                _b.Line(new Vector2(gx - d, gy), new Vector2(gx, gy - d), 1.5f, gc);
            }
        }

        // pin names in the border, beside each pin
        float ls = Math.Clamp(_t * 0.075f, 0.5f, 1.4f);
        if (_t < 12) return;
        for (int k = m.IsRom ? -1 : 0; k < m.PinCount; k++)
        {
            var pin = k < 0 ? new PinRef(PinKind.BlockOut, b) : new PinRef(PinKind.BlockIn, b, k);
            var (cx, cy, side) = _tiles.PinCell(pin);
            var (dx, dy) = TileBoard.Step(side);
            var c = TileCenter(cx + dx, cy + dy);   // the border cell just inside the pin
            string name = k < 0 ? "Q" : m.PinName(k);
            _b.TextCentered(name, c.X, c.Y, ls, PinValue(pin) ? Theme.On : Theme.Dim2);
        }
    }

    /// <summary>Outline of where the dragged display would land, coloured like the gate ghost.</summary>
    void DrawDispGhost()
    {
        if (OverPalette(_mouse)) return;
        var (pos, ok) = DispDropTarget();
        int wires = 0;
        for (int y = pos.Y; y < pos.Y + TileBoard.DispH; y++)
            for (int x = pos.X; x < pos.X + TileBoard.DispW; x++)
                if (_tiles.Conductive(x, y)) wires++;
        var col = !ok ? Theme.Fail : wires > 0 ? Theme.Warn : Theme.Accent;
        float x0 = _gx + pos.X * _t, y0 = _gy + pos.Y * _t, w = TileBoard.DispW * _t, h = TileBoard.DispH * _t;
        _b.RoundRect(x0, y0, w, h, 6, col.WithAlpha(0.18f));
        _b.RoundRectOutline(x0, y0, w, h, 6, 2, col);
    }

    /// <summary>
    /// An 8-segment display in rectangle r: a panel with its pin names down the left side (beside the pins) and the
    /// digit to the right. segment(k) says whether segment k (a..g, dp) is lit; with want, segments that differ from
    /// it are drawn in the fail colour.
    /// </summary>
    void DrawDisplay(RectF r, Func<int, bool> segment, bool[]? want, bool hover, Color4? edge = null)
    {
        _b.RoundRect(r.X, r.Y, r.W, r.H, 8, hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 8, 2, edge ?? Theme.PanelEdge);
        // pin names just inside the edge their pins are on (the bottom)
        float cell = r.W / TileBoard.DispW;
        float ls = Math.Clamp(cell * 0.6f / 7, 0.8f, 1.6f);
        for (int k = 0; k < TileBoard.DispPins; k++)
        {
            var (top, col) = TileBoard.SegmentPin[k];
            string name = TileBoard.SegmentNames[k];
            float cx = r.X + (1.5f + 2 * col) * cell - Batch2D.TextWidth(name, ls) / 2;
            float ty = top ? r.Y + 0.25f * cell : r.Bottom - 0.25f * cell - 7 * ls;
            _b.Text(name, cx, ty, ls, segment(k) ? Theme.On : Theme.Dim);
        }
        // the digit between them, with room on its right for the decimal point
        float dy = r.Y + 1.5f * cell, dh = r.H - 3f * cell;
        float dw = MathF.Min(r.W - 3.4f * cell, dh * 0.55f);
        float dx = r.X + (r.W - dw) / 2 - 0.4f * cell;
        DrawSegments(dx, dy, dw, dh, segment, want);
    }

    /// <summary>The seven segments and decimal point of a digit dw x dh at (x,y) (the point sits to its right).</summary>
    void DrawSegments(float x, float y, float dw, float dh, Func<int, bool> segment, bool[]? want)
    {
        float th = MathF.Max(2, dw * 0.17f), hh = (dh - 3 * th) / 2, rad = th / 2;
        var rects = new (float X, float Y, float W, float H)[]
        {
            (x + th, y, dw - 2 * th, th),                   // a
            (x + dw - th, y + th, th, hh),                  // b
            (x + dw - th, y + 2 * th + hh, th, hh),         // c
            (x + th, y + dh - th, dw - 2 * th, th),         // d
            (x, y + 2 * th + hh, th, hh),                   // e
            (x, y + th, th, hh),                            // f
            (x + th, y + th + hh, dw - 2 * th, th),         // g
        };
        Color4 Col(int k)
        {
            bool on = segment(k);
            if (want is not null && k < want.Length && want[k] != on) return on ? Theme.Fail : Theme.Fail.WithAlpha(0.45f);
            return on ? Theme.On : Theme.WireOff.WithAlpha(0.45f);
        }
        for (int k = 0; k < 7; k++)
        {
            var s = rects[k];
            _b.RoundRect(s.X + 1, s.Y + 1, s.W - 2, s.H - 2, rad, Col(k));
        }
        _b.Circle(x + dw + th * 1.1f, y + dh - th / 2, th * 0.6f, Col(7));
    }

    /// <summary>A puzzle whose outputs are a display: the display, with the selected test row's segments to compare.</summary>
    void DrawPuzzleDisplay(int matchRow)
    {
        bool[]? want = matchRow >= 0 && matchRow < Level.Tests.Count ? Level.Tests[matchRow].Out : null;
        bool all = true;
        int n = _tiles.PuzzleDisplays.Length;
        for (int d = 0; d < n; d++)
        {
            int o0 = d * TileBoard.DispPins;
            bool[]? w = want?.Skip(o0).Take(TileBoard.DispPins).ToArray();
            Color4? edge = null;
            if (w is not null)
            {
                bool ok = true;
                for (int k = 0; k < w.Length && o0 + k < _c.OutputDrivers.Length; k++) ok &= _c.OutputValue(o0 + k) == w[k];
                edge = ok ? Theme.Pass : Theme.Fail;
                all &= ok;
            }
            DrawDisplay(PuzzleDisplayRect(d), k => _c.OutputValue(o0 + k), w, false, edge);
        }
        if (want is not null)
        {
            // the wanted number, just right of the displays, half their height
            var r = PuzzleDisplayRect(0);
            float x = PuzzleDisplayRect(n - 1).Right + _t, h = r.H * 0.5f, w = h * 0.55f;
            _b.Text("WANT", x, r.Y, 1.5f, all ? Theme.Pass : Theme.Fail);
            for (int d = 0; d < n; d++)
            {
                int o0 = d * TileBoard.DispPins;
                DrawSegments(x + d * (w + 0.45f * h), r.Y + 16, w, h, k => want[o0 + k], null);
            }
        }
    }

    /// <summary>Outline of where the dragged terminal would land, coloured like the gate ghost.</summary>
    void DrawTermGhost()
    {
        if (OverPalette(_mouse)) return;
        var (pin, ok) = TermDropTarget();
        var (bx, by, bw, bh) = TileBoard.TerminalBox(_dragOut, pin.X, pin.Y);
        int wires = 0;
        for (int y = by; y < by + bh; y++)
            for (int x = bx; x < bx + bw; x++)
                if (_tiles.Conductive(x, y)) wires++;
        var col = !ok ? Theme.Fail : wires > 0 ? Theme.Warn : Theme.Accent;
        float x0 = _gx + bx * _t, y0 = _gy + by * _t;
        _b.RoundRect(x0, y0, bw * _t, bh * _t, 6, col.WithAlpha(0.18f));
        _b.RoundRectOutline(x0, y0, bw * _t, bh * _t, 6, 2, col);
        if (_dragTerm >= 0)
        {
            var r = _dragOut ? OutTerm(_dragTerm) : InTerm(_dragTerm);
            _b.Rect(r.X, r.Y, r.W, r.H, Theme.Board.WithAlpha(0.6f));
        }
    }

    /// <summary>The gate source in the board's top-left corner: drag from it to add a gate.</summary>
    void DrawPalette()
    {
        var r = _palette;
        int free = _tiles.GateCapacity - _tiles.PlacedCount;
        bool hover = r.Contains(_mouse) && !Overlay && !_painting;
        bool dropRemoves = _gateDragging && _dragGate >= 0 && hover;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, dropRemoves ? Theme.Fail.WithAlpha(0.25f) : hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 1.5f, dropRemoves ? Theme.Fail : Theme.PanelEdge);

        // a little gate: square body with its seven pins
        float s = r.H - 14, ix = r.X + 10, iy = r.Y + 7;
        if (Level.UnlimitedGates) free = 1;
        var col = free > 0 ? Theme.GateEdge : Theme.PanelEdge;
        _b.RoundRect(ix, iy, s, s, 4, free > 0 ? Theme.GateBody : Theme.GateIdle);
        _b.RoundRectOutline(ix, iy, s, s, 4, 1.5f, col);
        float pr = 2.5f;
        foreach (var (px, py) in new[] { (0f, 0.3f), (0f, 0.7f), (0.3f, 0f), (0.7f, 0f), (0.3f, 1f), (0.7f, 1f), (1f, 0.5f) })
            _b.Circle(ix + px * s, iy + py * s, pr, Theme.PinOff);

        float tx = ix + s + 12;
        if (dropRemoves)
        {
            _b.Text("DROP TO REMOVE", tx, r.Y + r.H / 2 - 7, 2, Theme.Fail);
            return;
        }
        if (Level.UnlimitedGates)
        {
            _b.Text("ADD GATE", tx, r.Y + 7, 2, Theme.Text);
            _b.Text($"{_tiles.PlacedCount} PLACED", tx, r.Y + r.H - 17, 2, Theme.Dim2);
            return;
        }
        _b.Text("ADD GATE", tx, r.Y + 7, 2, free > 0 ? Theme.Text : Theme.Dim);
        _b.Text($"{free} OF {_tiles.GateCapacity} LEFT", tx, r.Y + r.H - 17, 2, free > 0 ? Theme.Dim2 : Theme.Warn);
    }

    /// <summary>Outline of where the dragged gate would land: accent if it fits, amber if it will clear wires, red if it doesn't fit.</summary>
    void DrawGateGhost()
    {
        if (OverPalette(_mouse)) return;
        var (pos, ok) = DropTarget();
        float x = _gx + pos.X * _t, y = _gy + pos.Y * _t, s = TileBoard.Body * _t;
        var col = !ok ? Theme.Fail : _tiles.WiresUnder(pos.X, pos.Y) > 0 ? Theme.Warn : Theme.Accent;
        _b.RoundRect(x, y, s, s, _t * 0.35f, col.WithAlpha(0.18f));
        _b.RoundRectOutline(x, y, s, s, _t * 0.35f, 2, col);
        if (_dragGate >= 0)
        {
            // dim the gate where it is now
            var r = GateBody(_dragGate);
            _b.Rect(r.X, r.Y, r.W, r.H, Theme.Board.WithAlpha(0.6f));
        }
    }

    /// <summary>Range of array cells that are on screen inside the board area.</summary>
    (int X0, int Y0, int X1, int Y1) VisibleCells() => (
        Math.Max(0, (int)MathF.Floor((_board.X - _gx) / _t)),
        Math.Max(0, (int)MathF.Floor((_board.Y - _gy) / _t)),
        Math.Min(_tiles.Width - 1, (int)MathF.Ceiling((_board.Right - _gx) / _t)),
        Math.Min(_tiles.Height - 1, (int)MathF.Ceiling((_board.Bottom - _gy) / _t)));

    Color4 NetColor(TileBoard.NetInfo? n) =>
        n is null || n.DriverCount == 0 ? Theme.WireOff
        : n.Short ? Theme.Fail
        : Signal(_c.Value(n.Source));

    void DrawCell(int x, int y, float gap)
    {
        int i = _tiles.Index(x, y);
        float x0 = _gx + x * _t, y0 = _gy + y * _t;
        bool cross = _tiles.Cell[i] == TileBoard.Crossing;
        var hc = NetColor(_tiles.NetAt(i, false));
        var vc = NetColor(_tiles.NetAt(i, true));

        // bridges to the right and bottom neighbours (narrow where either cell is a crossing)
        if (_tiles.Conductive(x + 1, y))
        {
            bool narrow = cross || _tiles.Cell[i + 1] == TileBoard.Crossing;
            float h = narrow ? _t * 0.4f : _t - 2 * gap;
            _b.Rect(x0 + _t - gap, y0 + (_t - h) / 2, 2 * gap, h, hc);
        }
        if (_tiles.Conductive(x, y + 1))
        {
            bool narrow = cross || _tiles.Cell[i + _tiles.Width] == TileBoard.Crossing;
            float w = narrow ? _t * 0.4f : _t - 2 * gap;
            _b.Rect(x0 + (_t - w) / 2, y0 + _t - gap, w, 2 * gap, vc);
        }

        if (!cross)
        {
            _b.Rect(x0 + gap, y0 + gap, _t - 2 * gap, _t - 2 * gap, hc);
            return;
        }

        // crossing: a horizontal strip, with the vertical strip bridging over it
        float s = _t * 0.4f, edge = MathF.Max(1.5f, _t * 0.08f);
        _b.Rect(x0 + gap, y0 + (_t - s) / 2, _t - 2 * gap, s, hc);
        _b.Rect(x0 + (_t - s) / 2 - edge, y0 + gap, s + 2 * edge, _t - 2 * gap, Theme.Board);
        _b.Rect(x0 + (_t - s) / 2, y0 + gap, s, _t - 2 * gap, vc);
    }

    /// <summary>Wired pins are solid; an unwired pin is a ring showing its fixed value (green = 1, grey = 0).</summary>
    void DrawPin(Vector2 p, bool on, bool solid, bool hover)
    {
        if (hover) _b.Circle(p.X, p.Y, _pr + 4, Theme.Accent.WithAlpha(0.35f));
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
        float inset = _t * 0.1f;
        float radius = _t * 0.35f;

        _b.RoundRect(r.X + inset, r.Y + inset, r.W - 2 * inset, r.H - 2 * inset, radius, active ? Theme.GateBody : Theme.GateIdle);
        _b.RoundRectOutline(r.X + inset, r.Y + inset, r.W - 2 * inset, r.H - 2 * inset, radius, 2,
            gate.Output ? Theme.On : (used ? Theme.GateEdge : Theme.PanelEdge));

        // the path the signal takes through the gate: the data pin selected by A,B -> output
        var from = GateInPos(g, GateCell.W + gate.Selected);
        var to = GateOutPos(g);
        Span<Vector2> path = stackalloc Vector2[3] { from, new(from.X, to.Y), to };
        bool pathOn = _c.PinValue(g, GateCell.W + gate.Selected);
        var pathCol = pathOn ? Theme.On : (active ? Theme.WireOff : Theme.PanelEdge);
        float arrow = _t * 0.3f;
        _b.Polyline(path[..2], MathF.Max(1.5f, _t * 0.1f), pathCol);
        Span<Vector2> tail = stackalloc Vector2[2] { path[1], new(to.X - _t * 0.22f - arrow * 0.8f, to.Y) };
        _b.Polyline(tail, MathF.Max(1.5f, _t * 0.1f), pathCol);
        // an arrowhead into the output pin: the signal leaves the gate here
        float tip = to.X - _t * 0.22f;
        _b.Triangle(new(tip, to.Y), new(tip - arrow, to.Y - arrow * 0.7f), new(tip - arrow, to.Y + arrow * 0.7f), pathCol);

        DrawGatePinLabels(r, gate.Selected, active);
    }

    /// <summary>
    /// Labels each input pin with its name, coloured by what it does: A and B (blue) are the select pins,
    /// W..Z (amber) the data pins, each with the A B values that pick it. The picked data pin is brighter.
    /// Too small to read when zoomed far out, so they're left off then.
    /// </summary>
    void DrawGatePinLabels(RectF r, int selected, bool active)
    {
        float s = _t * 0.055f;   // a letter is 7 * s tall, about 0.4 of a cell
        if (s < 0.8f) return;
        float alpha = active ? 1f : 0.55f;
        var sel = Theme.Accent.WithAlpha(alpha);
        float u = _t;   // body cells: pins sit on cells 1 and 3 of each 5-cell side

        // select pins on the left, just inside the body beside each pin
        _b.TextCentered("A", r.X + 0.62f * u, r.Y + 1.5f * u, s, sel);
        _b.TextCentered("B", r.X + 0.62f * u, r.Y + 3.5f * u, s, sel);

        // data pins on top and bottom: the letter on the inner side of the pin (clear of the signal path
        // running straight down from it), and under/over it the A B values that select it
        bool codes = s >= 1.1f;
        for (int k = 0; k < 4; k++)
        {
            bool top = k < 2, left = (k & 1) == 0;
            float px = r.X + (left ? 1.5f : 3.5f) * u;
            float lx = px + (left ? 0.55f : -0.55f) * u;
            float ly = top ? r.Y + 0.6f * u : r.Bottom - 0.6f * u;
            var col = Theme.Warn.WithAlpha(k == selected ? alpha : 0.55f * alpha);
            _b.TextCentered(PinNames[GateCell.W + k], lx, ly, s, col);
            if (codes)
            {
                string code = $"{k >> 1}{k & 1}";
                float cs = s * 0.7f;
                float cy = ly + (top ? 1 : -1) * (7 * s / 2 + 2 + 7 * cs / 2);
                _b.TextCentered(code, lx, cy, cs, Theme.Dim.WithAlpha(alpha));
            }
        }
    }

    string ClockHover(int i)
    {
        int half = ClockRate.HalfPeriod(ClockOf(i));
        return $"Clock = {(_c.Inputs[i] ? 1 : 0)}: {half} steps off, {half} on, from the last reset. Click: slower, Shift+click: faster.";
    }

    void DrawInputTerminal(int i)
    {
        var r = InTerm(i);
        bool on = _c.Inputs[i];
        bool hover = r.Contains(_mouse) && !_painting && !Overlay;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 2, on ? Theme.On : Theme.PanelEdge);
        if (ClockOf(i) is var rate and >= 0)
        {
            // a clock: a square wave, lit while it's on, and its period in steps
            string period = ClockRate.Period(rate).ToString();
            float ty = r.Center.Y - 3.5f * _ts;
            float wx0 = r.X + 6 * _ts, wx1 = r.Right - 7 * _ts - Batch2D.TextWidth(period, _ts);
            DrawWave(wx0, r.Center.Y, wx1 - wx0, 3.5f * _ts, MathF.Max(1.5f, _ts), on ? Theme.On : Theme.Accent);
            _b.Text(period, r.Right - 5 * _ts - Batch2D.TextWidth(period, _ts), ty, _ts, on ? Theme.On : Theme.Dim2);
            return;
        }
        _b.Text(InName(i), r.X + 5 * _ts, r.Center.Y - 3.5f * _ts, _ts, Theme.Accent);
        if (IsButton(i))
        {
            // a push button in place of the value: a round cap, lit and slightly smaller while it's held down
            float cr = 4.5f * _ts, cx = r.Right - 11 * _ts, cy = r.Center.Y;
            _b.Circle(cx, cy, cr + MathF.Max(1, 0.6f * _ts), on ? Theme.On : Theme.PanelEdge);
            _b.Circle(cx, cy, on ? cr * 0.85f : cr, on ? Theme.On : Theme.ButtonHi);
            return;
        }
        string v = on ? "1" : "0";
        _b.Text(v, r.Right - 13 * _ts, r.Center.Y - 3.5f * _ts, _ts, on ? Theme.On : Theme.Dim);
    }

    void DrawOutputTerminal(int o, int matchRow)
    {
        var r = OutTerm(o);
        bool value = _c.OutputValue(o);
        bool? want = matchRow >= 0 && matchRow < Level.Tests.Count && o < Level.Tests[matchRow].Out.Length ? Level.Tests[matchRow].Out[o] : null;
        var edge = want is null ? (value ? Theme.On : Theme.PanelEdge) : (want == value ? Theme.Pass : Theme.Fail);
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 2, edge);
        _b.Text(value ? "1" : "0", r.X + 7 * _ts, r.Center.Y - 3.5f * _ts, _ts, value ? Theme.On : Theme.Dim);
        string name = OutName(o);
        _b.Text(name, r.Right - 5 * _ts - Batch2D.TextWidth(name, _ts), r.Center.Y - 3.5f * _ts, _ts, Theme.Warn);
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
        _b.Text("MUX", 20, (TopH - 28) / 2, 4, Theme.Accent);

        var lv = Level;
        string title = _inSandbox ? lv.Name : $"{_li + 1}/{_levels.Count}  {lv.Name}";
        _b.Text(title, 150, (TopH - 21) / 2, 3, Theme.Text);
        float tx = 150 + Batch2D.TextWidth(title, 3) + 16;
        if (_save.Best.TryGetValue(lv.Id, out int best))
            _b.Text($"SOLVED ({best})", tx, (TopH - 14) / 2, 2, Theme.Pass);

        // right-aligned buttons, laid out right to left
        var items = new List<(string Label, Action Action, bool Enabled)> { ("MENU", ShowMenu, true) };
        if (!_inSandbox)
        {
            items.Add(("LEVELS", () => _showLevels = true, true));
            items.Add(("<", () => LoadLevel(_li - 1), _li > 0));
            items.Add((">", () => LoadLevel(_li + 1), _li < _levels.Count - 1 && IsUnlocked(_li + 1)));
        }
        else items.Add(("SAVES", () => { _showSaves = true; _savesScroll = 0; _confirmDelete = null; }, true));
        items.AddRange(new List<(string Label, Action Action, bool Enabled)>
        {
            ("UNDO", Undo, _undo.Count > 0),
            ("CLEAR", ClearBoard, true),
            ("RESET", ResetSim, true),
            (_paused ? "PLAY" : "PAUSE", () => _paused = !_paused, true),
            ("STEP", () => StepSim(1), _paused),
            ($"SPEED {Speeds[_speed]}/S", () => _speed = (_speed + 1) % Speeds.Length, true),
        });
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
        if (_shorts > 0)
        {
            _b.Text("SHORT CIRCUIT (red wires)", x, y, 2, Theme.Fail);
            y += 20;
        }
        if (_save.Best.TryGetValue(lv.Id, out int best))
        {
            _b.Text($"BEST: {best}", x, y, 2, Theme.Pass);
            y += 20;
        }
        y += 8;

        if (lv.Tests.Count == 0)
        {
            DrawSequence(x, y, w, _side.Bottom - 10 - y);
            return;
        }

        Button(new RectF(x, y, w, 38), Playing ? "SKIP TO THE END  (T)" : "RUN TESTS  (T)", RunTests, primary: !Playing);
        y += 46;
        // the speed the tests (and the board) step at
        Button(new RectF(x, y, 34, 26), "-", () => _speed = Math.Max(0, _speed - 1), enabled: _speed > 0, scale: 1.5f);
        Button(new RectF(x + w - 34, y, 34, 26), "+", () => _speed = Math.Min(Speeds.Length - 1, _speed + 1), enabled: _speed < Speeds.Length - 1, scale: 1.5f);
        string spd = $"SPEED {Speeds[_speed]} STEPS/S" + (_paused ? " (PAUSED)" : "");
        _b.Text(spd, x + (w - Batch2D.TextWidth(spd, 1.5f)) / 2, y + 9, 1.5f, _paused ? Theme.Warn : Theme.Dim2);
        y += 36;

        int pass = 0, fail = 0;
        foreach (var r in _results)
        {
            if (r == RowResult.Pass) pass++;
            else if (r != RowResult.Pending) fail++;
        }
        if (Playing)
            _b.Text($"TESTING ROW {_playRow + 1} OF {lv.Tests.Count}" + (fail > 0 ? $", {fail} FAILED" : ""), x, y, 2, fail > 0 ? Theme.Fail : Theme.Accent);
        else if (pass + fail == 0)
            _b.Text("Not tested yet", x, y, 2, Theme.Dim);
        else if (fail == 0)
            _b.Text($"ALL {pass} TESTS PASS!", x, y, 2, Theme.Pass);
        else
            _b.Text($"{pass} PASS, {fail} FAIL", x, y, 2, Theme.Fail);
        y += 26;

        if (_solvedNow && !_inSandbox && _li < _levels.Count - 1)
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
        // several displays: one column with the number they should show, as 16+ segment columns won't fit
        bool shows = lv.Display && lv.Outputs.Length > TileBoard.DispPins;
        if (shows)
        {
            cols.Add(("SHOWS", cx, Batch2D.TextWidth("SHOWS", s) + 12, true));
            cx += cols[^1].W;
        }
        else
            foreach (var name in lv.Outputs)
            {
                float cw = MathF.Max(Batch2D.TextWidth(name, s), 12) + 12;
                cols.Add((name, cx, cw, true));
                cx += cw;
            }
        // screens a row checks: a column with a thumbnail of each wanted picture
        int scrCol = -1;
        if (lv.Tests.Any(t => t.Screens is not null))
        {
            scrCol = cols.Count;
            cols.Add(("SCREEN", cx, Batch2D.TextWidth("SCREEN", s) + 12, true));
            cx += cols[^1].W;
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
        if (_scrollToRow >= 0)
        {
            if (_scrollToRow < _scroll) _scroll = _scrollToRow;
            else if (_scrollToRow >= _scroll + visible) _scroll = _scrollToRow - visible + 1;
            _scrollToRow = -1;
        }
        _scroll = Math.Clamp(_scroll, 0, maxScroll);
        int first = (int)_scroll;
        int last = Math.Min(n, first + visible);
        int match = MatchingRow();

        for (int r = first; r < last; r++)
        {
            var row = lv.Tests[r];
            var rect = new RectF(x - 6, y - 3, w + 12, rowH);
            if (r == match) _b.Rect(rect.X, rect.Y, rect.W, rect.H, Theme.RowHi);
            else if (rect.Contains(_mouse) && !Overlay) _b.Rect(rect.X, rect.Y, rect.W, rect.H, Theme.RowHover);
            _rowRects.Add((r, rect));

            if (lv.Sequential) _b.Text((r + 1).ToString(), x, y, s, Theme.Dim);
            int ii = 0, oi = 0;
            for (int ci = 0; ci < cols.Count; ci++)
            {
                var col = cols[ci];
                if (ci == scrCol)
                {
                    float tx = col.X;
                    foreach (var pic in row.Screens ?? [])
                    {
                        if (pic is not { Length: > 0 }) continue;
                        int ph = pic.Length, pw = pic.Max(l => l.Length);
                        float px = 14f / Math.Max(pw, ph);
                        _b.Rect(tx - 1, y - 1, pw * px + 2, ph * px + 2, Theme.Bg);
                        for (int pr = 0; pr < ph; pr++)
                            for (int pc = 0; pc < pic[pr].Length; pc++)
                                if (pic[pr][pc] == '1') _b.Rect(tx + pc * px, y + pr * px, px, px, Theme.Text);
                        tx += pw * px + 6;
                    }
                    continue;
                }
                if (shows && col.IsOut)
                {
                    string num = Levels.ShownNumber(row.Out);
                    _b.Text(num, col.X + (Batch2D.TextWidth(col.Name, s) - Batch2D.TextWidth(num, s)) / 2, y, s, Theme.Text);
                    continue;
                }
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
            if (r == _playRow && !_playJudged)
            {
                _b.Circle(resultX + 5, y + 6, 3, Theme.Accent, 10);
                _b.Text($"STEP {_playSteps}", resultX + 16, y, 1.5f, Theme.Accent);
            }
            else if (res == RowResult.Unstable) _b.Text("OSCILLATES", resultX + 16, y, 1.5f, Theme.Warn);
            else if (res == RowResult.Fail) _b.Text("WRONG", resultX + 16, y, 1.5f, Theme.Fail);
            y += rowH;
        }

        y += 4;
        string footer = Playing
            ? "T: skip to the end. Esc: stop. Space: pause, S: step."
            : lv.Sequential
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
        if (_showLevels) return "Pick a level. Left / Right or the tabs change chapter. Esc closes this menu.";
        if (_painting) return "Painting. Straight across a wire makes a crossing; turning or stopping on it joins it. Esc cancels.";
        if (_rightDown) return "Erasing cells.";
        if (_showBlueprints) return "Click a blueprint to place it. Save new ones by selecting part of a circuit and pressing Ctrl+S. Esc closes.";
        if (_naming is not null) return $"Type a name for the {(_namingSave ? "save" : "blueprint")}. Enter saves, Esc cancels.";
        if (_showSaves) return "Click a save to load it; Ctrl+Z after loading brings back the board you had. Esc closes.";
        if (_pasting is not null)
            return "Click to place" + (_pasting.Name.Length > 0 ? " " + _pasting.Name : "") +
                   " (again for more copies). Right-click or Esc stops. Amber: it will touch or clear existing wires.";
        if (_selecting) return "Selecting. Gates count when their whole body is inside.";
        if (_hasSel) return "Selection: Ctrl+C copy, Ctrl+X cut, Del delete, Ctrl+S save as blueprint, Ctrl+V paste. Esc clears.";
        if (_bpButton.Contains(_mouse)) return "Saved blueprints (B). Shift+drag to select part of a circuit, Ctrl+S to save it.";
        if (_gateDragging)
            return _dragGate >= 0
                ? "Moving a gate. Wires under the drop spot are cleared (amber outline). Drop on ADD GATE to remove it. Esc cancels."
                : "Drop the gate on the grid. Wires under it are cleared (amber outline). Esc cancels.";
        if (_termDragging)
            return _dragTerm >= 0
                ? "Moving a terminal. Wires under its box are cleared (amber outline). Drop on the palette to remove it. Esc cancels."
                : $"Drop the {(_dragOut ? "output" : "input")} on the grid; its pin faces {(_dragOut ? "left" : "right")}. Esc cancels.";
        if (_dispDragging)
            return _dispNew
                ? "Drop the display on the grid: its pins A B C D E F G DP are along the bottom. Displays can stand side by side. Esc cancels."
                : "Moving a display. Wires under its box are cleared (amber outline). Drop on the palette to remove it. Esc cancels.";
        if (_showChips) return "Click a chip to place it. Esc closes.";
        if (_placingChip is { } placing)
            return $"Click to place {placing.Name} ({DescribeChip(placing)}). Keep clicking to place more. Right-click or Esc stops.";
        if (_chipDragging) return "Moving a chip. Wires under its box are cleared (amber outline). Esc cancels.";
        if (_chipButton.Contains(_mouse))
            return "Your chips (K). To make one, Shift+drag over a circuit with its input and output terminals, then press Ctrl+P.";
        if (_resizing >= 0)
            return "Resizing: drag right or down to double the width or height, left or up to halve it. Right-click or Esc cancels.";
        if (_blockDragging)
        {
            var (kind, _, _) = DragBlockShape();
            return _blockNew
                ? (kind == BlockKind.Rom
                    ? "Drop the ROM on the grid: row address pins down the left, column address along the top, output Q on the right. Esc cancels."
                    : "Drop the screen on the grid: row address pins down the left, column address along the top, D and WE below. Esc cancels.")
                : "Moving it. Wires under its box are cleared (amber outline). Drop on the palette to remove it. Esc cancels.";
        }
        if (_paletteRom.Contains(_mouse))
            return "Drag a read-only memory onto the grid; Q shows the bit at the row and column address. Mouse wheel sets the height, Shift+wheel the width (or [ ] - =).";
        if (_paletteScreen.Contains(_mouse))
            return "Drag a pixel screen onto the grid: while WE is 1 it sets the pixel at the address to D. It can't be read back. Mouse wheel sets the height, Shift+wheel the width (or [ ] - =).";
        if (_paletteDisp.Contains(_mouse))
            return "Drag an 8-segment display onto the grid. Its pins A B C D E F G DP are along the bottom, so displays can stand side by side. Right-click one to remove it.";
        if (_paletteButton.Contains(_mouse))
            return "Drag a push button onto the grid: an input that is 1 only while you hold the mouse down on it. Right-click one to remove it.";
        if (_paletteIn.Contains(_mouse) || _paletteOut.Contains(_mouse))
            return "Drag an input or output onto the grid. Right-click one to remove it.";
        if (_palette.Contains(_mouse))
            return _tiles.FreeSlot() >= 0 || Level.UnlimitedGates
                ? "Drag a gate onto the grid. Right-click a gate to remove it."
                : $"All {_tiles.GateCapacity} gates are on the board. Remove one to place it elsewhere.";

        var p = HitPin(_mouse);
        switch (p.Kind)
        {
            case PinKind.GateIn:
                return IsDriven(p)
                    ? $"Pin {PinNames[p.Pin]} ({PinRole[p.Pin]}; {PinWhere[p.Pin]}) is wired. Right-click disconnects it."
                    : $"Pin {PinNames[p.Pin]} ({PinRole[p.Pin]}; {PinWhere[p.Pin]}) is unwired, fixed at {(_c.Gates[p.Index].Fixed[p.Pin] ? 1 : 0)}. Click to toggle, drag to paint a wire.";
            case PinKind.GateOut:
                return "Gate output: the data pin A and B pick, one step later. Drag from here to paint a wire. Right-click disconnects.";
            case PinKind.LevelIn:
                return IsButton(p.Index)
                    ? $"Button {InName(p.Index)} = {(_c.Inputs[p.Index] ? 1 : 0)}. Hold the mouse down on it for 1. Drag to paint a wire."
                    : ClockOf(p.Index) >= 0
                    ? ClockHover(p.Index) + " Drag to paint a wire."
                    : $"Input {InName(p.Index)} = {(_c.Inputs[p.Index] ? 1 : 0)}. Click to toggle, drag to paint a wire.";
            case PinKind.LevelOut:
                return _tiles.DisplayOutputs
                    ? $"Display segment {OutName(p.Index)} = {(_c.OutputValue(p.Index) ? 1 : 0)}. Paint a wire to it from a gate output; the test table shows which segments each number lights."
                    : $"Output {OutName(p.Index)}. Paint a wire to it from a gate output.";
            case PinKind.DisplayIn:
                return $"Display pin {TileBoard.SegmentNames[p.Pin]} = {(DisplaySegment(p.Index, p.Pin) ? 1 : 0)}. Paint a wire to it to light that segment.";
            case PinKind.BlockIn:
            {
                var m = _tiles.Block(p.Index).Mem;
                string name = m.PinName(p.Pin), v = PinValue(p) ? "1" : "0";
                string what = p.Pin < m.LogH ? $"row address bit {m.LogH - 1 - p.Pin}"
                            : p.Pin < m.LogH + m.LogW ? $"column address bit {m.LogH + m.LogW - 1 - p.Pin}"
                            : p.Pin == m.PinD ? "data: the value a write puts in the pixel" : "write enable: while 1, the pixel at the address takes D every step";
                return $"{BlockName(m)} pin {name} = {v}: {what}. Unwired pins read 0.";
            }
            case PinKind.BlockOut:
                return $"ROM output Q = {(PinValue(p) ? 1 : 0)}: the bit at the address, one step after the address changes.";
            case PinKind.ChipIn:
                return $"{_tiles.Chip(p.Index).Def.Name} input {_tiles.Chip(p.Index).Def.Inputs[p.Pin]} = {(PinValue(p) ? 1 : 0)}. Unwired inputs read 0.";
            case PinKind.ChipOut:
                return $"{_tiles.Chip(p.Index).Def.Name} output {_tiles.Chip(p.Index).Def.Outputs[p.Pin]} = {(PinValue(p) ? 1 : 0)}.";
        }

        if (TerminalAt(_mouse) is { } term)
            return term.Out
                ? $"Output {OutName(term.I)} = {(_c.OutputValue(term.I) ? 1 : 0)}. Drag to move it, right-click to remove it."
                : IsButton(term.I)
                    ? $"Button {InName(term.I)} = {(_c.Inputs[term.I] ? 1 : 0)}. Hold the mouse down on it for 1, let go for 0. Drag to move, right-click to remove."
                : ClockOf(term.I) >= 0
                    ? ClockHover(term.I) + " Drag to move, right-click to remove."
                    : $"Input {InName(term.I)} = {(_c.Inputs[term.I] ? 1 : 0)}. Click to toggle, drag to move, right-click to remove.";

        if (ChipAt(_mouse) is var chip and >= 0)
        {
            var def = _tiles.Chip(chip).Def;
            return $"Chip {def.Name}: {DescribeChip(def)}. Its gates take a step each, just as on the board. Drag to move it, right-click to remove it.";
        }
        if (BlockAt(_mouse) is var blk and >= 0)
        {
            var bb = _tiles.Block(blk);
            var m = bb.Mem;
            int a = _c.Address(m);
            string at = $"row {a / m.W} column {a % m.W}";
            if (m.IsRom)
                return bb.Locked
                    ? $"This puzzle's {BlockName(m)}: read only. The address points at {at}, which holds {(m.Bits[a] ? 1 : 0)}."
                    : $"{BlockName(m)}: the address points at {at}, which holds {(m.Bits[a] ? 1 : 0)}. Click or drag over bits to set them, drag the border to move, drag the corner grip to resize. Right-click removes.";
            return bb.Locked
                ? $"This puzzle's {BlockName(m)}: the address points at {at}. While WE is 1 that pixel takes D. The test rows check the picture."
                : $"{BlockName(m)}: the address points at {at}. While WE is 1 that pixel takes D; it can't be read back. Drag to move, drag the corner grip to resize. Right-click removes.";
        }
        if (DisplayAt(_mouse) is var disp and >= 0)
        {
            string lit = string.Concat(Enumerable.Range(0, TileBoard.DispPins).Where(k => DisplaySegment(disp, k)).Select(k => TileBoard.SegmentNames[k] + " "));
            return $"8-segment display, lit: {(lit.Length == 0 ? "none" : lit.Trim())}. Drag to move it, right-click to remove it.";
        }
        int g = GateAt(_mouse);
        if (g >= 0)
        {
            bool a = _c.PinValue(g, GateCell.A), b = _c.PinValue(g, GateCell.B);
            int sel = Circuit.SelectIndex(a, b);
            return $"{FuncName(g)}: A={(a ? 1 : 0)} B={(b ? 1 : 0)} selects {PinNames[2 + sel]}, output {(_c.Gates[g].Output ? 1 : 0)}. Drag to move it, right-click to remove it.";
        }

        var t = TileAt(_mouse);
        if (_tiles.Paintable(t.X, t.Y))
        {
            int i = _tiles.Index(t.X, t.Y);
            byte cell = _tiles.Cell[i];
            var net = _tiles.NetAt(i, false) ?? _tiles.NetAt(i, true);
            if (cell != TileBoard.Empty && net is { Short: true })
                return $"SHORT CIRCUIT: {net.DriverCount} outputs drive this wire. A wire can have only one; right-drag to erase.";
            if (cell == TileBoard.Crossing)
                return "Crossing: left/right and top/bottom carry separate signals. Click to make it a plain conductive cell.";
            if (cell == TileBoard.Wire)
                return CanCross(t.X, t.Y)
                    ? "Conductive cell: connects to every conductive neighbour. Click to make it a crossing."
                    : "Conductive cell: connects to every conductive neighbour. Right-drag to erase.";
            return "Empty cell. Click or drag to make cells conductive.";
        }
        return _tiles.Infinite
            ? "Drag to paint, right-drag to erase. Shift+drag selects, B blueprints. O saves. Middle-drag or arrows pan, wheel zooms. Esc menu."
            : "Drag to paint, right-drag to erase. Shift+drag selects (copy, paste, blueprints), B blueprints. T test, Ctrl+Z undo.";
    }

    void DrawLevelMenu()
    {
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.65f));
        // one chapter at a time, picked with the tabs (or Left / Right); it opens on the current puzzle's chapter
        if (_levelPage < 0) _levelPage = Levels.ChapterOf(_li);
        int chapters = Levels.Chapters.Length;
        int first = Levels.ChapterStart(_levelPage), count = Levels.Chapters[_levelPage].Count;
        const float bw = 250, bh = 66, gap = 12, tabH = 44;
        int cols = Math.Clamp((int)((_W - 80 + gap) / (bw + gap)), 1, 4);
        int rows = (count + cols - 1) / cols;
        float pw = cols * bw + (cols - 1) * gap + 48;
        float ph = rows * (bh + gap) - gap + 110 + tabH + 50;
        float px = (_W - pw) / 2, py = MathF.Max(10, (_H - ph) / 2);

        _b.RoundRect(px, py, pw, ph, 12, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 12, 2, Theme.PanelEdge);
        _b.Text("SELECT LEVEL", px + 24, py + 22, 3, Theme.Text);
        Button(new RectF(px + pw - 24 - 44, py + 16, 44, 34), "X", () => _showLevels = false);

        float tw = (pw - 48 - (chapters - 1) * 6) / chapters;
        for (int ch = 0; ch < chapters; ch++)
        {
            int start = Levels.ChapterStart(ch), n = Levels.Chapters[ch].Count;
            int solved = _levels.Skip(start).Take(n).Count(l => _save.Best.ContainsKey(l.Id));
            bool open = IsUnlocked(start);
            var r = new RectF(px + 24 + ch * (tw + 6), py + 66, tw, tabH);
            bool hover = open && r.Contains(_mouse);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 8, ch == _levelPage ? Theme.ButtonHi : hover ? Theme.ButtonHi : Theme.Button.WithAlpha(open ? 1f : 0.45f));
            if (ch == _levelPage) _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 8, 2, Theme.Accent);
            _b.Text($"{ch + 1}", r.X + 12, r.Y + 14, 2, open ? Theme.Text : Theme.Dim);
            if (open)
                _b.Text($"{solved}/{n}", r.Right - 12 - Batch2D.TextWidth($"{solved}/{n}", 2), r.Y + 14, 2, solved == n ? Theme.Pass : Theme.Dim);
            else
                DrawPadlock(r.Right - 26, r.Y + 12, Theme.Dim);
            int page = ch;
            _buttons.Add((r, () => { if (open) _levelPage = page; }));
        }
        _b.Text($"CHAPTER {_levelPage + 1}: {Levels.Chapters[_levelPage].Name}", px + 24, py + 66 + tabH + 18, 2, Theme.Text);

        for (int i = first; i < first + count; i++)
        {
            var lv = _levels[i];
            int k = i - first;
            var r = new RectF(px + 24 + k % cols * (bw + gap), py + 70 + tabH + 50 + k / cols * (bh + gap), bw, bh);
            if (!IsUnlocked(i))
            {
                // locked: dimmed, with a padlock, and not clickable
                _b.RoundRect(r.X, r.Y, r.W, r.H, 8, Theme.Button.WithAlpha(0.45f));
                _b.Text($"{i + 1}. {lv.Name}", r.X + 14, r.Y + 14, 2, Theme.Dim);
                _b.Text($"SOLVE {LastUnlocked + 1} FIRST", r.X + 14, r.Y + 40, 2, Theme.Dim.WithAlpha(0.7f));
                DrawPadlock(r.Right - 26, r.Y + 14, Theme.Dim);
                _buttons.Add((r, () => { }));   // swallow the click so the menu stays open
                continue;
            }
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

    void DrawPadlock(float x, float y, Color4 color)
    {
        _b.RoundRectOutline(x + 3, y, 10, 12, 5, 2, color);   // shackle
        _b.RoundRect(x, y + 7, 16, 12, 2, color);             // body
    }

    // ================================================================== selection, clipboard, blueprints

    bool ShiftDown() => _keyboard is { } kb && (kb.IsKeyPressed(Key.ShiftLeft) || kb.IsKeyPressed(Key.ShiftRight));

    (int X, int Y) World((int X, int Y) a) => (a.X + _tiles.OX, a.Y + _tiles.OY);

    /// <summary>The selection in array cells, inclusive.</summary>
    (int X0, int Y0, int X1, int Y1) SelRect() => (
        Math.Min(_selA.X, _selB.X) - _tiles.OX, Math.Min(_selA.Y, _selB.Y) - _tiles.OY,
        Math.Max(_selA.X, _selB.X) - _tiles.OX, Math.Max(_selA.Y, _selB.Y) - _tiles.OY);

    Blueprint? CaptureSelection()
    {
        if (!_hasSel) { Toast("Nothing selected: Shift+drag over part of the circuit first", Theme.Dim2); return null; }
        var (x0, y0, x1, y1) = SelRect();
        var bp = _tiles.Capture(_c, x0, y0, x1, y1);
        if (bp is null) Toast("The selection has no gates or wires", Theme.Dim2);
        return bp;
    }

    void CopySelection(bool cut)
    {
        if (CaptureSelection() is not { } bp) return;
        _clipboard = bp;
        if (cut) DeleteSelection(toast: false);
        Toast($"{(cut ? "Cut" : "Copied")} {Describe(bp)}. Ctrl+V to paste", Theme.Accent);
    }

    void DeleteSelection(bool toast = true)
    {
        if (!_hasSel) return;
        var (x0, y0, x1, y1) = SelRect();
        PushUndo();
        foreach (int g in _tiles.DeleteRegion(x0, y0, x1, y1))
        {
            Array.Clear(_c.Gates[g].Fixed);
            _c.Gates[g].Output = false;
        }
        _hasSel = false;
        Changed();
        if (toast) Toast("Deleted the selection (Ctrl+Z to undo)", Theme.Dim2);
    }

    void SelectAll()
    {
        var (x, y, w, h) = _tiles.Infinite ? _tiles.ContentBounds() : (_tiles.OX, _tiles.OY, _tiles.Width, _tiles.Height);
        _selA = (x, y);
        _selB = (x + w - 1, y + h - 1);
        _hasSel = true;
    }

    static string Describe(Blueprint bp)
    {
        int cells = bp.Cells.Count(ch => ch != '0');
        string chips = bp.ChipCount > 0 ? $"{bp.ChipCount} chip{(bp.ChipCount == 1 ? "" : "s")}, " : "";
        return $"{chips}{bp.GateCount} gate{(bp.GateCount == 1 ? "" : "s")}, {cells} cell{(cells == 1 ? "" : "s")}";
    }

    void BeginPaste(Blueprint bp)
    {
        if (bp.ChipCount > 0 && !_inSandbox)
        {
            Toast("This has packaged chips in it, and chips work only in the sandbox", Theme.Warn);
            return;
        }
        _placingChip = null;
        _pasting = bp;
        _hasSel = false;
        _fitKey = (int.MinValue, 0, 0, 0, 0);
        if (Level.UnlimitedGates) GrowGates(Math.Max(_c.Gates.Length, _tiles.PlacedCount + bp.GateCount));
    }

    /// <summary>Where the paste ghost's top-left cell is: centred on the mouse.</summary>
    (int X, int Y) PasteOrigin(Blueprint bp)
    {
        var t = TileAt(_mouse);
        return (t.X - bp.W / 2, t.Y - bp.H / 2);
    }

    TileBoard.PasteFit PasteFitAt(Blueprint bp, int x, int y)
    {
        var key = (x, y, _tiles.OX, _tiles.OY, _version);
        if (key != _fitKey)
        {
            _fit = _tiles.CheckPaste(bp, x, y, _c.Inputs.Length, _c.OutputDrivers.Length);
            _fitKey = key;
        }
        return _fit;
    }

    void PasteAt()
    {
        var bp = _pasting!;
        int free = _tiles.GateCapacity - _tiles.PlacedCount;
        if (bp.GateCount > free)
        {
            if (Level.UnlimitedGates) GrowGates(Math.Max(_c.Gates.Length * 2, _tiles.PlacedCount + bp.GateCount));
            else
            {
                Toast($"This needs {bp.GateCount} gates and only {free} of {_tiles.GateCapacity} are left", Theme.Warn);
                return;
            }
        }
        var (x, y) = PasteOrigin(bp);
        if (PasteFitAt(bp, x, y) == TileBoard.PasteFit.Blocked)
        {
            Toast("It doesn't fit there: gates need room for their pins, and cells can't go under gates or terminals", Theme.Warn);
            return;
        }
        PushUndo();
        _tiles.Paste(bp, _c, x, y);
        Changed();
    }

    void SaveSelectionAsBlueprint()
    {
        if (CaptureSelection() is not { } bp) return;
        _toSave = bp;
        _naming = "";
    }

    // ================================================================== named sandbox saves

    string DefaultSaveName => $"SAVE {_save.SandboxSaves.Count + 1}";

    void BeginNamingSave()
    {
        _namingSave = true;
        _toSave = null;
        _naming = "";
    }

    void FinishSavingCircuit()
    {
        string name = (_naming ?? "").Trim();
        if (name.Length == 0) name = DefaultSaveName;
        var entry = new NamedCircuit { Name = name, Saved = DateTime.Now, Circuit = Snapshot() };
        int existing = _save.SandboxSaves.FindIndex(s => s.Name == name);
        if (existing >= 0) _save.SandboxSaves[existing] = entry; else _save.SandboxSaves.Add(entry);
        StoreCircuit();
        _save.Write();
        _naming = null;
        _namingSave = false;
        Toast($"{(existing >= 0 ? "Replaced" : "Saved")} {name}. O opens your saves", Theme.Pass);
    }

    void LoadNamedSave(NamedCircuit entry)
    {
        PushUndo();
        _editOpen = false;   // loading isn't refused: a save from when wires carried an OR can have shorts, shown red
        Restore(entry.Circuit);
        Changed();
        _c.ResetState();
        _steps = 0;
        _hasSel = _selecting = false;
        _pasting = null;
        RecenterCamera();
        _showSaves = false;
        Toast($"Loaded {entry.Name}. Ctrl+Z puts back the board you had", Theme.Pass);
    }

    void DrawSavesMenu()
    {
        if (_confirmDelete is not null && !_save.SandboxSaves.Contains(_confirmDelete)) _confirmDelete = null;
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.65f));
        var list = _save.SandboxSaves;
        const float rh = 56, gap = 8;
        float pw = MathF.Min(760, _W - 40);
        float ph = MathF.Min(Math.Max(1, list.Count) * (rh + gap) - gap + 150, _H - 20);
        float px = (_W - pw) / 2, py = MathF.Max(10, (_H - ph) / 2);

        _b.RoundRect(px, py, pw, ph, 12, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 12, 2, Theme.PanelEdge);
        _b.Text("SANDBOX SAVES", px + 24, py + 22, 3, Theme.Text);
        _b.Text("CLICK A SAVE TO LOAD IT. CTRL+Z UNDOES A LOAD.", px + 24, py + 56, 1.5f, Theme.Dim2);
        Button(new RectF(px + pw - 24 - 44, py + 16, 44, 34), "X", () => _showSaves = false);
        Button(new RectF(px + pw - 24 - 44 - 12 - 160, py + 16, 160, 34), "SAVE BOARD", BeginNamingSave, primary: true);

        if (list.Count == 0)
        {
            _b.Text("NOTHING SAVED YET.", px + 24, py + 96, 2, Theme.Dim);
            return;
        }
        float top = py + 84, bottom = py + ph - 16;
        float maxScroll = MathF.Max(0, list.Count * (rh + gap) - gap - (bottom - top));
        _savesScroll = MathF.Min(_savesScroll, maxScroll);
        // newest first
        for (int k = 0; k < list.Count; k++)
        {
            int index = list.Count - 1 - k;
            var entry = list[index];
            var r = new RectF(px + 24, top + k * (rh + gap) - _savesScroll, pw - 48, rh);
            if (r.Y < top - 1 || r.Bottom > bottom + 1) continue;   // whole rows only
            bool hover = r.Contains(_mouse);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 8, hover ? Theme.ButtonHi : Theme.Button);
            _b.Text(entry.Name, r.X + 14, r.Y + 12, 2, Theme.Text);
            int gates = entry.GateCount;
            _b.Text($"{gates} GATE{(gates == 1 ? "" : "S")}  -  {entry.Saved:yyyy-MM-dd HH:mm}", r.X + 14, r.Y + 34, 1.5f, Theme.Dim2);
            float by = r.Y + (rh - 26) / 2;
            if (ReferenceEquals(_confirmDelete, entry))
            {
                // deleting can't be undone, so it takes a second click
                _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 8, 2, Theme.Fail);
                _b.Text("DELETE FOR GOOD?", r.Right - 56 - 56 - 16 - Batch2D.TextWidth("DELETE FOR GOOD?", 1.5f) - 10, by + 8, 1.5f, Theme.Fail);
                Button(new RectF(r.Right - 56 - 56 - 10, by, 56, 26), "YES", () =>
                {
                    Toast($"Deleted {entry.Name}", Theme.Dim2);
                    list.Remove(entry);
                    _confirmDelete = null;
                    _save.Write();
                }, scale: 1.5f);
                Button(new RectF(r.Right - 56, by, 46, 26), "NO", () => _confirmDelete = null, scale: 1.5f);
                _buttons.Add((r, () => _confirmDelete = null));
                continue;
            }
            Button(new RectF(r.Right - 56, by, 46, 26), "DEL", () => _confirmDelete = entry, scale: 1.5f);
            _buttons.Add((r, () => { if (_confirmDelete is not null) _confirmDelete = null; else LoadNamedSave(list[index]); }));
        }
    }

    void FinishSaving()
    {
        if (_namingSave) { FinishSavingCircuit(); return; }
        if (_toChip is not null) { FinishSavingChip(); return; }
        if (_toSave is not { } bp) { _naming = null; return; }
        string name = (_naming ?? "").Trim();
        if (name.Length == 0) name = $"BLUEPRINT {_save.Blueprints.Count + 1}";
        bp.Name = name;
        int existing = _save.Blueprints.FindIndex(b => b.Name == name);
        if (existing >= 0) _save.Blueprints[existing] = bp; else _save.Blueprints.Add(bp);
        _save.Write();
        _naming = null;
        _toSave = null;
        _hasSel = false;
        Toast($"{(existing >= 0 ? "Replaced" : "Saved")} blueprint {name} ({Describe(bp)}). B to place it", Theme.Pass);
    }

    void DrawSelection()
    {
        if (!_hasSel) return;
        var (x0, y0, x1, y1) = SelRect();
        float x = _gx + x0 * _t, y = _gy + y0 * _t, w = (x1 - x0 + 1) * _t, h = (y1 - y0 + 1) * _t;
        _b.Rect(x, y, w, h, Theme.Accent.WithAlpha(0.08f));
        _b.RectOutline(x, y, w, h, 2, Theme.Accent);
        _b.Text($"{x1 - x0 + 1}x{y1 - y0 + 1}", x, y - 16, 1.5f, Theme.Accent);
    }

    /// <summary>A blueprint drawn as cells and gate bodies, at (x,y) with cell size s.</summary>
    void DrawBlueprintShape(Blueprint bp, float x, float y, float s, Color4 cell, Color4 gate)
    {
        float inset = MathF.Max(0.5f, s * 0.08f);
        for (int j = 0; j < bp.H; j++)
            for (int i = 0; i < bp.W; i++)
            {
                char ch = bp.Cells[j * bp.W + i];
                if (ch == '0') continue;
                float cx = x + i * s, cy = y + j * s;
                if (ch == 'x')
                {
                    _b.Rect(cx, cy + s * 0.3f, s, s * 0.4f, cell);
                    _b.Rect(cx + s * 0.3f, cy, s * 0.4f, s, cell);
                }
                else _b.Rect(cx + inset, cy + inset, s - 2 * inset, s - 2 * inset, cell);
            }
        for (int k = 0; k < bp.GateCount; k++)
        {
            float gx = x + bp.Gates[3 * k] * s, gy = y + bp.Gates[3 * k + 1] * s, b = TileBoard.Body * s;
            _b.RoundRect(gx, gy, b, b, s * 0.35f, gate);
        }
        // chips: their boxes, with a notch on the left like a chip's pin-1 end
        foreach (var cp in bp.Chips ?? [])
        {
            var (bw, bh) = TileBoard.ChipBox(cp.Def);
            float cx = x + cp.X * s, cy = y + cp.Y * s;
            _b.RoundRect(cx + inset, cy + inset, bw * s - 2 * inset, bh * s - 2 * inset, s * 0.35f, gate);
            _b.RoundRectOutline(cx + inset, cy + inset, bw * s - 2 * inset, bh * s - 2 * inset, s * 0.35f, MathF.Max(1, s * 0.08f), cell);
            if (s >= 10) _b.TextCentered(cp.Def.Name, cx + bw * s / 2, cy + bh * s / 2, Math.Clamp(s * 0.1f, 0.8f, 2f), cell);
        }
    }

    void DrawPasteGhost()
    {
        var bp = _pasting!;
        var (x, y) = PasteOrigin(bp);
        int free = _tiles.GateCapacity - _tiles.PlacedCount;
        var fit = bp.GateCount > free && !Level.UnlimitedGates ? TileBoard.PasteFit.Blocked : PasteFitAt(bp, x, y);
        var col = fit switch
        {
            TileBoard.PasteFit.Fits => Theme.Accent,
            TileBoard.PasteFit.ClearsWires => Theme.Warn,
            _ => Theme.Fail,
        };
        float px = _gx + x * _t, py = _gy + y * _t;
        _b.Rect(px, py, bp.W * _t, bp.H * _t, col.WithAlpha(0.06f));
        DrawBlueprintShape(bp, px, py, _t, col.WithAlpha(0.45f), col.WithAlpha(0.3f));
        _b.RectOutline(px, py, bp.W * _t, bp.H * _t, 2, col);
    }

    void DrawBlueprintButton()
    {
        var r = _bpButton;
        bool hover = r.Contains(_mouse) && !Overlay && !_painting;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 1.5f, Theme.PanelEdge);
        // a small stack of sheets
        float ix = r.X + 12, iy = r.Y + 9, s = r.H - 18;
        _b.RoundRectOutline(ix + 5, iy, s, s - 5, 2, 1.5f, Theme.Dim);
        _b.RoundRect(ix, iy + 5, s, s - 5, 2, Theme.Panel);
        _b.RoundRectOutline(ix, iy + 5, s, s - 5, 2, 1.5f, Theme.Accent);
        float tx = ix + s + 16;
        _b.Text("BLUEPRINTS", tx, r.Y + 7, 2, Theme.Text);
        _b.Text($"{_save.Blueprints.Count} SAVED", tx, r.Y + r.H - 17, 2, Theme.Dim2);
        if (!Overlay) _buttons.Add((r, () => { _showBlueprints = true; _bpScroll = 0; _confirmDeleteBp = null; }));
    }

    /// <summary>CHIPS (sandbox): opens the chips menu.</summary>
    void DrawChipButton()
    {
        var r = _chipButton;
        bool hover = r.Contains(_mouse) && !Overlay && !_painting;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 6, hover ? Theme.ButtonHi : Theme.Panel);
        _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 6, 1.5f, Theme.PanelEdge);
        // a little chip with legs
        float s = r.H - 22, ix = r.X + 14, iy = r.Y + 11;
        for (int k = 0; k < 3; k++)
        {
            float ly = iy + s * (0.2f + 0.3f * k);
            _b.Rect(ix - 4, ly, 4, 2, Theme.Dim2);
            _b.Rect(ix + s, ly, 4, 2, Theme.Dim2);
        }
        _b.RoundRect(ix, iy, s, s, 3, Theme.GateBody);
        _b.RoundRectOutline(ix, iy, s, s, 3, 1.5f, Theme.Accent);
        float tx = ix + s + 16;
        _b.Text("CHIPS", tx, r.Y + 7, 2, Theme.Text);
        _b.Text($"{_save.Chips.Count} MADE", tx, r.Y + r.H - 17, 2, Theme.Dim2);
        if (!Overlay) _buttons.Add((r, () => { _showChips = true; _chipScroll = 0; _confirmDeleteChip = null; }));
    }

    /// <summary>A placed chip: a box with its name, input names down the left and output names down the right.</summary>
    void DrawChip(int k, RectF r)
    {
        var def = _tiles.Chip(k).Def;
        bool anyOn = Enumerable.Range(0, def.Outputs.Count).Any(o => ChipOutValue(k, o));
        bool hover = ChipAt(_mouse) == k && !Overlay && !_painting;
        DrawChipBox(def, r, hover ? Theme.ButtonHi : Theme.GateBody, anyOn ? Theme.On : Theme.GateEdge);
    }

    void DrawChipBox(ChipDef def, RectF r, Color4 fill, Color4 edge)
    {
        float radius = MathF.Min(_t * 0.35f, 10);
        _b.RoundRect(r.X + 1, r.Y + 1, r.W - 2, r.H - 2, radius, fill);
        _b.RoundRectOutline(r.X + 1, r.Y + 1, r.W - 2, r.H - 2, radius, 2, edge);
        if (_t < 10) return;
        float ls = Math.Clamp(_t * 0.075f, 0.6f, 1.4f);
        for (int i = 0; i < def.Inputs.Count; i++)
            _b.Text(def.Inputs[i], r.X + 0.3f * _t, r.Y + (1.5f + 2 * i) * _t - 3.5f * ls, ls, Theme.Accent);
        for (int o = 0; o < def.Outputs.Count; o++)
            _b.Text(def.Outputs[o], r.Right - 0.3f * _t - Batch2D.TextWidth(def.Outputs[o], ls), r.Y + (1.5f + 2 * o) * _t - 3.5f * ls, ls, Theme.Warn);
        // the name across the middle, as large as fits between the pin names
        float room = r.W - 2 * (Math.Max(def.Inputs.DefaultIfEmpty("").Max(n => n.Length), def.Outputs.DefaultIfEmpty("").Max(n => n.Length)) * 6 * ls + 0.6f * _t);
        float ns = Math.Clamp(room / MathF.Max(1, Batch2D.TextWidth(def.Name, 1)), 0.6f, 2.2f);
        _b.TextCentered(def.Name, r.X + r.W / 2, r.Y + r.H / 2, ns, Theme.Text);
    }

    /// <summary>Outline of where a chip would land, coloured like the gate ghost.</summary>
    void DrawChipGhost(ChipDef def, (int X, int Y) pos, bool ok)
    {
        if (OverPalette(_mouse)) return;
        var (bw, bh) = TileBoard.ChipBox(def);
        int wires = 0;
        for (int y = pos.Y; y < pos.Y + bh; y++)
            for (int x = pos.X; x < pos.X + bw; x++)
                if (_tiles.Conductive(x, y)) wires++;
        var col = !ok ? Theme.Fail : wires > 0 ? Theme.Warn : Theme.Accent;
        var r = new RectF(_gx + pos.X * _t, _gy + pos.Y * _t, bw * _t, bh * _t);
        DrawChipBox(def, r, col.WithAlpha(0.18f), col);
    }

    void DrawChipMenu()
    {
        if (_confirmDeleteChip is not null && !_save.Chips.Contains(_confirmDeleteChip)) _confirmDeleteChip = null;
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.65f));
        var list = _save.Chips;
        const float rh = 56, gap = 8;
        float pw = MathF.Min(760, _W - 40);
        float ph = MathF.Min(Math.Max(1, list.Count) * (rh + gap) - gap + 150, _H - 20);
        float px = (_W - pw) / 2, py = MathF.Max(10, (_H - ph) / 2);

        _b.RoundRect(px, py, pw, ph, 12, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 12, 2, Theme.PanelEdge);
        _b.Text("CHIPS", px + 24, py + 22, 3, Theme.Text);
        _b.Text("CLICK A CHIP TO PLACE IT. TO MAKE ONE, SHIFT+DRAG OVER A CIRCUIT AND ITS", px + 24, py + 52, 1.5f, Theme.Dim2);
        _b.Text("INPUT AND OUTPUT TERMINALS, THEN PRESS CTRL+P.", px + 24, py + 66, 1.5f, Theme.Dim2);
        Button(new RectF(px + pw - 24 - 44, py + 16, 44, 34), "X", () => _showChips = false);

        if (list.Count == 0)
        {
            _b.Text("NO CHIPS YET.", px + 24, py + 100, 2, Theme.Dim);
            return;
        }
        float top = py + 90, bottom = py + ph - 16;
        float maxScroll = MathF.Max(0, list.Count * (rh + gap) - gap - (bottom - top));
        _chipScroll = MathF.Min(_chipScroll, maxScroll);
        for (int k = 0; k < list.Count; k++)
        {
            var def = list[k];
            var r = new RectF(px + 24, top + k * (rh + gap) - _chipScroll, pw - 48, rh);
            if (r.Y < top - 1 || r.Bottom > bottom + 1) continue;   // whole rows only
            bool hover = r.Contains(_mouse);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 8, hover ? Theme.ButtonHi : Theme.Button);
            _b.Text(def.Name, r.X + 14, r.Y + 12, 2, Theme.Text);
            string pins = $"IN: {string.Join(" ", def.Inputs)}   OUT: {string.Join(" ", def.Outputs)}";
            _b.Text($"{DescribeChip(def).ToUpperInvariant()}  -  {pins}", r.X + 14, r.Y + 34, 1.5f, Theme.Dim2);
            float by = r.Y + (rh - 26) / 2;
            if (ReferenceEquals(_confirmDeleteChip, def))
            {
                // deleting can't be undone, so it takes a second click; chips already on boards keep working
                _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 8, 2, Theme.Fail);
                _b.Text("DELETE FOR GOOD?", r.Right - 56 - 56 - 16 - Batch2D.TextWidth("DELETE FOR GOOD?", 1.5f) - 10, by + 8, 1.5f, Theme.Fail);
                Button(new RectF(r.Right - 56 - 56 - 10, by, 56, 26), "YES", () =>
                {
                    Toast($"Deleted {def.Name}. Copies already on the board stay", Theme.Dim2);
                    list.Remove(def);
                    _confirmDeleteChip = null;
                    _save.Write();
                }, scale: 1.5f);
                Button(new RectF(r.Right - 56, by, 46, 26), "NO", () => _confirmDeleteChip = null, scale: 1.5f);
                _buttons.Add((r, () => _confirmDeleteChip = null));
                continue;
            }
            Button(new RectF(r.Right - 56, by, 46, 26), "DEL", () => _confirmDeleteChip = def, scale: 1.5f);
            _buttons.Add((r, () =>
            {
                if (_confirmDeleteChip is not null) { _confirmDeleteChip = null; return; }
                _placingChip = def;
                _pasting = null;
                _hasSel = false;
                _showChips = false;
            }));
        }
    }

    void DrawBlueprintMenu()
    {
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.65f));
        const float bw = 300, bh = 170, gap = 12;
        int cols = Math.Clamp((int)((_W - 80 + gap) / (bw + gap)), 1, 4);
        var list = _save.Blueprints;
        int rows = Math.Max(1, (list.Count + cols - 1) / cols);
        float pw = cols * bw + (cols - 1) * gap + 48;
        float ph = MathF.Min(rows * (bh + gap) - gap + 130, _H - 20);
        float px = (_W - pw) / 2, py = MathF.Max(10, (_H - ph) / 2);

        _b.RoundRect(px, py, pw, ph, 12, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 12, 2, Theme.PanelEdge);
        _b.Text("BLUEPRINTS", px + 24, py + 22, 3, Theme.Text);
        _b.Text("SHIFT+DRAG TO SELECT, CTRL+S TO SAVE. CLICK ONE TO PLACE IT.", px + 24, py + 56, 1.5f, Theme.Dim2);
        Button(new RectF(px + pw - 24 - 44, py + 16, 44, 34), "X", () => _showBlueprints = false);

        if (list.Count == 0)
        {
            _b.Text("NO BLUEPRINTS YET.", px + 24, py + 90, 2, Theme.Dim);
            return;
        }
        float top = py + 84, bottom = py + ph - 16;
        float maxScroll = MathF.Max(0, rows * (bh + gap) - gap - (bottom - top));
        _bpScroll = MathF.Min(_bpScroll, maxScroll);
        for (int i = 0; i < list.Count; i++)
        {
            var bp = list[i];
            var r = new RectF(px + 24 + i % cols * (bw + gap), top + i / cols * (bh + gap) - _bpScroll, bw, bh);
            if (r.Y < top - 1 || r.Bottom > bottom + 1) continue;   // whole cards only
            bool hover = r.Contains(_mouse);
            bool confirming = ReferenceEquals(_confirmDeleteBp, bp);
            _b.RoundRect(r.X, r.Y, r.W, r.H, 8, hover ? Theme.ButtonHi : Theme.Button);
            if (confirming) _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 8, 2, Theme.Fail);
            _b.Text(bp.Name, r.X + 14, r.Y + 14, 2, Theme.Text);
            if (confirming) _b.Text("DELETE FOR GOOD?", r.X + 14, r.Y + 38, 1.5f, Theme.Fail);
            else _b.Text($"{bp.GateCount} GATE{(bp.GateCount == 1 ? "" : "S")}  {bp.W}x{bp.H}", r.X + 14, r.Y + 38, 1.5f, Theme.Dim2);

            // preview, fitted into the card's lower part
            var area = new RectF(r.X + 14, r.Y + 58, r.W - 28, r.H - 68);
            float s = MathF.Min(MathF.Min(area.W / bp.W, area.H / bp.H), 8);
            DrawBlueprintShape(bp, area.X, area.Y + (area.H - bp.H * s) / 2, s, Theme.WireOff, Theme.GateEdge);

            int index = i;
            if (confirming)
            {
                // deleting can't be undone, so it takes a second click
                Button(new RectF(r.Right - 56 - 56 - 10, r.Y + 10, 56, 26), "YES", () =>
                {
                    Toast($"Deleted blueprint {bp.Name}", Theme.Dim2);
                    list.Remove(bp);
                    _confirmDeleteBp = null;
                    _save.Write();
                }, scale: 1.5f);
                Button(new RectF(r.Right - 56, r.Y + 10, 46, 26), "NO", () => _confirmDeleteBp = null, scale: 1.5f);
                _buttons.Add((r, () => _confirmDeleteBp = null));
                continue;
            }
            Button(new RectF(r.Right - 56, r.Y + 10, 46, 26), "DEL", () => _confirmDeleteBp = bp, scale: 1.5f);
            _buttons.Add((r, () =>
            {
                if (_confirmDeleteBp is not null) { _confirmDeleteBp = null; return; }
                _showBlueprints = false;
                BeginPaste(list[index]);
            }));
        }
    }

    void DrawNamePrompt()
    {
        _b.Rect(0, 0, _W, _H, new Color4(0, 0, 0, 0.55f));
        float pw = 520, ph = 170, px = (_W - pw) / 2, py = (_H - ph) / 2;
        _b.RoundRect(px, py, pw, ph, 12, Theme.Panel);
        _b.RoundRectOutline(px, py, pw, ph, 12, 2, Theme.PanelEdge);
        string typed = (_naming ?? "").Trim();
        _b.Text(_namingSave ? "SAVE SANDBOX BOARD" : _toChip is not null ? "NAME THIS CHIP" : "SAVE AS BLUEPRINT", px + 24, py + 20, 3, Theme.Text);
        if (_namingSave)
        {
            bool replaces = _save.SandboxSaves.Any(s => s.Name == (typed.Length == 0 ? DefaultSaveName : typed));
            _b.Text(replaces ? "REPLACES THE SAVE WITH THIS NAME" : $"{_tiles.PlacedCount} GATES", px + 24, py + 52, 1.5f, replaces ? Theme.Warn : Theme.Dim2);
        }
        else if (_toChip is { } chipDef)
        {
            bool replaces = _save.Chips.Any(c => c.Name == typed);
            _b.Text(replaces ? "REPLACES THE CHIP WITH THIS NAME" : DescribeChip(chipDef).ToUpperInvariant(), px + 24, py + 52, 1.5f, replaces ? Theme.Warn : Theme.Dim2);
        }
        else if (_toSave is { } bp) _b.Text(Describe(bp).ToUpperInvariant(), px + 24, py + 52, 1.5f, Theme.Dim2);
        var field = new RectF(px + 24, py + 76, pw - 48, 40);
        _b.RoundRect(field.X, field.Y, field.W, field.H, 6, Theme.Bg);
        _b.RoundRectOutline(field.X, field.Y, field.W, field.H, 6, 2, Theme.Accent);
        string text = _naming ?? "";
        _b.Text(text.Length == 0 ? (_namingSave ? DefaultSaveName : $"BLUEPRINT {_save.Blueprints.Count + 1}") : text, field.X + 12, field.Y + 13, 2,
            text.Length == 0 ? Theme.Dim : Theme.Text);
        if (Environment.TickCount64 / 500 % 2 == 0)
            _b.Rect(field.X + 12 + Batch2D.TextWidth(text, 2) + (text.Length == 0 ? 0 : 2), field.Y + 10, 2, 20, Theme.Accent);
        _b.Text("ENTER SAVES, ESC CANCELS", px + 24, py + 130, 1.5f, Theme.Dim2);
        Button(new RectF(px + pw - 24 - 90, py + 124, 90, 30), "SAVE", FinishSaving, primary: true);
    }

    // ================================================================== main menu

    void DrawMainMenu()
    {
        _b.Rect(0, 0, _W, _H, Theme.Bg);
        float cx = _W / 2;

        // a faint grid with a few lit wires behind the title, like a board
        const float cell = 28;
        for (float gy0 = 0; gy0 < _H; gy0 += cell)
            for (float gx0 = (_W / 2) % cell - cell; gx0 < _W; gx0 += cell)
                _b.Rect(gx0 + 2, gy0 + 2, cell - 4, cell - 4, Theme.Slot.WithAlpha(0.35f));

        // title, with a gate beside it
        float titleY = MathF.Max(40, _H * 0.16f);
        const float ts = 12;
        float tw = Batch2D.TextWidth("MUX", ts);
        float gs = 84, gx = cx - (tw + gs + 40) / 2, gy = titleY - 2;
        _b.RoundRect(gx, gy, gs, gs, 14, Theme.GateBody);
        _b.RoundRectOutline(gx, gy, gs, gs, 14, 3, Theme.GateEdge);
        foreach (var (px, py) in new[] { (0f, 0.3f), (0f, 0.7f), (0.3f, 0f), (0.7f, 0f), (0.3f, 1f), (0.7f, 1f) })   // pins one cell in from the corners
            _b.Circle(gx + px * gs, gy + py * gs, 6, Theme.PinOff);
        _b.Circle(gx + gs, gy + gs / 2, 6, Theme.On);
        Span<Vector2> path = stackalloc Vector2[3] { new(gx + gs * 0.3f, gy + 12), new(gx + gs * 0.3f, gy + gs / 2), new(gx + gs - 10, gy + gs / 2) };
        _b.Polyline(path, 4, Theme.On);
        _b.Rect(gx + gs + 6, gy + gs / 2 - 4, 34, 8, Theme.On);
        _b.Text("MUX", gx + gs + 40, titleY, ts, Theme.Accent);
        _b.TextCentered("A LOGIC PUZZLE", cx, titleY + gs + 30, 2.5f, Theme.Dim2);

        // choices
        int solved = _levels.Count(l => _save.Best.ContainsKey(l.Id));
        var lv = _levels[_li];
        float bw = 420, bh = 64, y = titleY + gs + 80, x = cx - bw / 2;
        MenuChoice(new RectF(x, y, bw, bh), solved == 0 && _save.LastLevel is null ? "PLAY PUZZLES" : "CONTINUE PUZZLES",
            $"{_li + 1}. {lv.Name}  -  {solved}/{_levels.Count} SOLVED", () => LoadLevel(_li), primary: true);
        y += bh + 14;
        MenuChoice(new RectF(x, y, bw, bh), "SELECT LEVEL", $"{LastUnlocked + 1} OF {_levels.Count} PUZZLES UNLOCKED",
            () => { LoadLevel(_li); _showLevels = true; });
        y += bh + 14;
        MenuChoice(new RectF(x, y, bw, bh), "SANDBOX", "AN ENDLESS BOARD WITH NO GOALS", OpenSandbox);
        y += bh + 14;
        MenuChoice(new RectF(x, y, bw, bh), "QUIT", "", () => _win.Close());

        _b.TextCentered("ENTER CONTINUE   L LEVELS   S SANDBOX", cx, _H - 30, 2, Theme.Dim);
    }

    void MenuChoice(RectF r, string label, string detail, Action action, bool primary = false)
    {
        bool hover = r.Contains(_mouse);
        var bg = primary ? (hover ? Theme.AccentHi : Theme.Accent) : hover ? Theme.ButtonHi : Theme.Panel;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 10, bg);
        if (!primary) _b.RoundRectOutline(r.X, r.Y, r.W, r.H, 10, 1.5f, hover ? Theme.Accent : Theme.PanelEdge);
        var fg = primary ? Theme.Bg : Theme.Text;
        if (detail.Length == 0) _b.TextCentered(label, r.Center.X, r.Center.Y, 3, fg);
        else
        {
            _b.TextCentered(label, r.Center.X, r.Y + 22, 3, fg);
            _b.TextCentered(detail, r.Center.X, r.Y + 47, 1.5f, primary ? Theme.Bg.WithAlpha(0.75f) : Theme.Dim2);
        }
        _buttons.Add((r, action));
    }

    void DrawToast()
    {
        if (_toastT <= 0 || _toast.Length == 0) return;
        float a = (float)Math.Min(1, _toastT * 2);
        float w = Batch2D.TextWidth(_toast, 2) + 40, h = 40;
        float x = _onMenu ? (_W - w) / 2 : _board.X + (_board.W - w) / 2, y = _onMenu ? 14 : _board.Y + 14;
        _b.RoundRect(x, y, w, h, 8, Theme.Panel.WithAlpha(0.95f * a));
        _b.RoundRectOutline(x, y, w, h, 8, 2, _toastColor.WithAlpha(a));
        _b.TextCentered(_toast, x + w / 2, y + h / 2, 2, _toastColor.WithAlpha(a));
    }
}
