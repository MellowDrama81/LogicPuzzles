using System.Numerics;
using Gate.Rendering;
using Not.Render;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Not;

static class Theme
{
    public static readonly Color4 Bg = Color4.Hex(0x0E1016);
    public static readonly Color4 Panel = Color4.Hex(0x1A1F2A, 0.94f);
    public static readonly Color4 PanelEdge = Color4.Hex(0x2B3242);
    public static readonly Color4 Text = Color4.Hex(0xE5E9F0);
    public static readonly Color4 Dim = Color4.Hex(0x6F7A8F);
    public static readonly Color4 Dim2 = Color4.Hex(0xA3ACBF);
    public static readonly Color4 Accent = Color4.Hex(0x7AA2F7);
    public static readonly Color4 Pass = Color4.Hex(0x4ADE80);
    public static readonly Color4 Fail = Color4.Hex(0xF87171);
    public static readonly Color4 Warn = Color4.Hex(0xFBBF24);
    public static readonly Color4 RowHi = Color4.Hex(0x26304A);
    public static readonly Color4 RowHover = Color4.Hex(0x212838);
    public static readonly Color4 Button = Color4.Hex(0x283044);
    public static readonly Color4 ButtonHi = Color4.Hex(0x35405A);
    public static readonly Color4 ButtonSel = Color4.Hex(0x3B5190);

    // the world
    public static readonly Color4 Floor = Color4.Hex(0x151A24);
    public static readonly Color4 GridLine = Color4.Hex(0x232B3B);
    public static readonly Color4 BoxEdge = Color4.Hex(0x3A4459);
    public static readonly Color4 Frame = Color4.Hex(0x323B50);
    public static readonly Color4 SignalOn = Color4.Hex(0xFFC857);
    public static readonly Color4 SignalOff = Color4.Hex(0x3C4763);
    public static readonly Color4 Cap = Color4.Hex(0x232A3A);
    public static readonly Color4 NotBody = Color4.Hex(0x9A3B52);
    public static readonly Color4 SourceBody = Color4.Hex(0x2C7A72);
    public static readonly Color4 DestBody = Color4.Hex(0x4A4F94);
    public static readonly Color4 ArrowOff = Color4.Hex(0x5A2433);
}

readonly record struct RectF(float X, float Y, float W, float H)
{
    public bool Contains(Vector2 p) => p.X >= X && p.X < X + W && p.Y >= Y && p.Y < Y + H;
}

public sealed class Game
{
    const float TopH = 56, SideW = 360, BottomH = 32;
    static readonly int[] Speeds = [1, 3, 8, 20, 60, 240];

    readonly IWindow _win;
    readonly Renderer3D _gfx;
    readonly Batch2D _b = new();
    readonly Mesh _opaque = new(), _glass = new();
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
    int _speedIdx = 3;
    bool _paused;
    double _simAcc;
    bool _settled;

    // what the next cube is
    CubeKind _kind = CubeKind.Straight;
    int _rot;
    int _layer;

    // camera: orbiting a target point
    Vector3 _target;
    float _yaw, _pitch, _dist;

    // mouse
    Vector2 _mouse, _pressAt;
    bool _orbiting, _panning, _rightDown;
    Int3? _hoverCube;
    int _hoverFace = -1;
    Int3? _place;                             // where a click puts a cube
    bool _placeOk;

    readonly Stack<Dictionary<Int3, Cube>> _undo = new(), _redo = new();
    readonly List<(RectF R, Action A)> _buttons = new();
    readonly List<(RectF R, int Row)> _rowRects = new();
    bool _showLevels;
    bool _confirmClear;

    string _toast = "";
    double _toastT;
    Color4 _toastColor = Theme.Text;

    public Game(IWindow win, IInputContext input, Renderer3D gfx)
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
        bool firstRun = _save.Current == "";
        int start = _save.Current == "sandbox" ? -1 : _levels.FindIndex(l => l.Id == _save.Current);
        if (_save.Current == "" || (start >= 0 && !Unlocked(start))) start = FirstUnsolved;
        else if (start < -1) start = FirstUnsolved;
        LoadLevel(start);
        _showLevels = firstRun;
    }

    // ------------------------------------------------------------------ level state

    bool Solved(int li) => _save.Levels.TryGetValue(_levels[li].Id, out var s) && s.Solved;
    bool Unlocked(int li) => li <= 0 || Solved(li) || Solved(li - 1);
    int FirstUnsolved => Math.Max(0, Enumerable.Range(0, _levels.Count).FirstOrDefault(i => !Solved(i), _levels.Count - 1));

    void LoadLevel(int li)
    {
        _li = li;
        _board = Level.NewBoard();
        SaveData.LoadInto(_save.For(Level.Id), _board, Level.Sandbox);
        _undo.Clear();
        _redo.Clear();
        _results = null;
        _selRow = -1;
        _inputs = new bool[Level.Inputs.Length];
        _save.Current = Level.Id;
        if (!Level.Sandbox && _kind is CubeKind.Source or CubeKind.Dest) _kind = CubeKind.Straight;
        _layer = 0;
        _confirmClear = false;
        _dirty = true;
        ResetCamera();
    }

    void SaveBoard()
    {
        SaveData.Store(_save.For(Level.Id), _board, Level.Sandbox);
        _save.Write();
    }

    public void SaveAll() => SaveBoard();

    void Recompile()
    {
        int nIn = Level.Inputs.Length, nOut = Level.Outputs.Length;
        if (Level.Sandbox)
        {
            nIn = _board.Cubes.Values.Where(c => c.Kind == CubeKind.Source).Select(c => c.Index + 1).DefaultIfEmpty(0).Max();
            nOut = _board.Cubes.Values.Where(c => c.Kind == CubeKind.Dest).Select(c => c.Index + 1).DefaultIfEmpty(0).Max();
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
        _sim.Drive(_inputs);
        _settled = false;
        _dirty = false;
    }

    void Changed()
    {
        _dirty = true;
        _results = null;
    }

    void Edit(Action change)
    {
        var snap = _board.Snapshot();
        change();
        if (snap.Count == _board.Cubes.Count && snap.All(kv => _board.Get(kv.Key) == kv.Value)) return;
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
        Edit(() =>
        {
            foreach (var p in _board.Cubes.Where(kv => !kv.Value.Locked).Select(kv => kv.Key).ToList()) _board.Cubes.Remove(p);
        });
        _confirmClear = false;
        Toast("Board cleared (Ctrl+Z to undo).", Theme.Dim2);
    }

    void RunTests()
    {
        if (Level.Sandbox) return;
        if (_dirty) Recompile();
        _results = Verifier.Run(_comp.Netlist, Level, out int failures);
        int nots = _board.NotCount;
        if (failures == 0)
        {
            var s = _save.For(Level.Id);
            bool first = !s.Solved;
            s.Solved = true;
            if (s.Best < 0 || nots < s.Best) s.Best = nots;
            SaveBoard();
            string n = $"{nots} NOT{(nots == 1 ? "" : "s")}";
            Toast(first ? $"SOLVED with {n}! (par {Level.Par})" : $"All rows pass: {n} (best {s.Best}, par {Level.Par}).", Theme.Pass);
        }
        else Toast($"{failures} of {_results.Length} rows fail.", Theme.Fail);
    }

    void LoadRow(int r)
    {
        if (r < 0 || r >= Level.Tests.Count) return;
        _selRow = r;
        if (_dirty) Recompile();
        if (Level.Sequential)
        {
            // replay the rows up to this one, as the test does
            _sim.Reset();
            for (int i = 0; i <= r; i++) _sim.Settle(Level.Tests[i].In);
        }
        else _sim.Reset();
        Array.Copy(Level.Tests[r].In, _inputs, _inputs.Length);
        _sim.Drive(_inputs);
        _settled = false;
    }

    void Toast(string s, Color4 c)
    {
        _toast = s;
        _toastT = 3.5;
        _toastColor = c;
    }

    void SwitchTo(int li)
    {
        if (li >= 0 && !Unlocked(li)) { Toast("Solve the puzzle before it first.", Theme.Warn); return; }
        SaveBoard();
        LoadLevel(li);
        _showLevels = false;
    }

    // ------------------------------------------------------------------ camera

    Vector3 Center => new((Level.W - 1) / 2f, (Level.H - 1) / 2f, (Level.D - 1) / 2f);

    void ResetCamera()
    {
        _target = Center;
        _yaw = MathF.PI + 0.55f;
        _pitch = 0.62f;
        _dist = MathF.Max(Level.W, MathF.Max(Level.D, Level.H * 1.4f)) * 1.45f + 3.5f;
    }

    Vector3 Eye => _target + _dist * new Vector3(MathF.Cos(_pitch) * MathF.Sin(_yaw), MathF.Sin(_pitch), MathF.Cos(_pitch) * MathF.Cos(_yaw));

    Matrix4x4 ViewProj()
    {
        var view = Matrix4x4.CreateLookAt(Eye, _target, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(0.78f, MathF.Max(_W, 1) / MathF.Max(_H, 1), 0.1f, 400f);
        proj.M22 = -proj.M22;                                          // Vulkan's clip space has y down
        var shift = Matrix4x4.Identity;                                 // centre the scene in the space beside the panel
        shift.M41 = SideW / MathF.Max(_W, 1);
        shift.M42 = (TopH - BottomH) / MathF.Max(_H, 1);
        return view * proj * shift;
    }

    (Vector3 Origin, Vector3 Dir) MouseRay()
    {
        Matrix4x4.Invert(ViewProj(), out var inv);
        float nx = _mouse.X / _W * 2 - 1, ny = _mouse.Y / _H * 2 - 1;
        var a = Vector4.Transform(new Vector4(nx, ny, 0, 1), inv);
        var b = Vector4.Transform(new Vector4(nx, ny, 1, 1), inv);
        var p0 = new Vector3(a.X, a.Y, a.Z) / a.W;
        var p1 = new Vector3(b.X, b.Y, b.Z) / b.W;
        return (p0, Vector3.Normalize(p1 - p0));
    }

    bool ToScreen(Vector3 world, out Vector2 screen)
    {
        var c = Vector4.Transform(new Vector4(world, 1), ViewProj());
        screen = default;
        if (c.W <= 0.01f) return false;
        screen = new Vector2((c.X / c.W + 1) / 2 * _W, (c.Y / c.W + 1) / 2 * _H);
        return true;
    }

    /// <summary>The world axis (0 X, 2 Z) closest to a horizontal direction, and whether it points the other way.</summary>
    static (int Axis, bool Negative) Nearest(Vector3 d) =>
        MathF.Abs(d.X) >= MathF.Abs(d.Z) ? (0, d.X < 0) : (2, d.Z < 0);

    // ------------------------------------------------------------------ picking

    bool OverWorld => !_showLevels && _mouse.X >= SideW && _mouse.Y >= TopH && _mouse.Y < _H - BottomH && !_buttons.Any(b => b.R.Contains(_mouse));

    /// <summary>Finds the cube under the mouse and the face it enters, and the cell a click would fill.</summary>
    void Pick()
    {
        _hoverCube = null;
        _hoverFace = -1;
        _place = null;
        _placeOk = false;
        if (!OverWorld || _orbiting || _panning) return;
        var (o, d) = MouseRay();

        float best = float.MaxValue;
        foreach (var p in _board.Cubes.Keys)
        {
            if (RayBox(o, d, p.ToVector3(), 0.5f, out float t, out int face) && t < best)
            {
                best = t;
                _hoverCube = p;
                _hoverFace = face;
            }
        }

        // a cube face with no room beside it (the top of the box, a wall) gives way to the floor behind it
        bool roomBeside = _hoverCube is { } h0 && _board.InBounds(h0.Step(_hoverFace));

        // the floor of the building layer
        float planeY = _layer - 0.5f;
        if (MathF.Abs(d.Y) > 1e-5f)
        {
            float t = (planeY - o.Y) / d.Y;
            if (t > 0 && (t < best || !roomBeside))
            {
                var hit = o + d * t;
                var cell = new Int3((int)MathF.Round(hit.X), _layer, (int)MathF.Round(hit.Z));
                if (_board.InBounds(cell))
                {
                    if (t < best)
                    {
                        _hoverCube = null;
                        _hoverFace = -1;
                    }
                    _place = cell;
                    _placeOk = _board.Get(cell) is null;
                    return;
                }
            }
        }

        if (_hoverCube is { } hc)
        {
            var cell = hc.Step(_hoverFace);
            if (_board.InBounds(cell)) { _place = cell; _placeOk = _board.Get(cell) is null; }
        }
    }

    /// <summary>Ray against the cube of half-size h at c: the distance to where it enters, and the face it enters by.</summary>
    static bool RayBox(Vector3 o, Vector3 d, Vector3 c, float h, out float tHit, out int face)
    {
        float tMin = float.NegativeInfinity, tMax = float.PositiveInfinity;
        face = -1;
        tHit = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            float oa = axis == 0 ? o.X : axis == 1 ? o.Y : o.Z;
            float da = axis == 0 ? d.X : axis == 1 ? d.Y : d.Z;
            float ca = axis == 0 ? c.X : axis == 1 ? c.Y : c.Z;
            if (MathF.Abs(da) < 1e-8f)
            {
                if (oa < ca - h || oa > ca + h) return false;
                continue;
            }
            float t1 = (ca - h - oa) / da, t2 = (ca + h - oa) / da;
            int f1 = axis * 2 + 1, f2 = axis * 2;                     // the -axis face is entered at t1 when moving +axis
            if (t1 > t2) { (t1, t2) = (t2, t1); (f1, f2) = (f2, f1); }
            if (t1 > tMin) { tMin = t1; face = f1; }
            tMax = MathF.Min(tMax, t2);
            if (tMin > tMax) return false;
        }
        if (tMax < 0 || face < 0) return false;
        tHit = tMin;
        return true;
    }

    // ------------------------------------------------------------------ editing

    bool Editable(Int3 p) => _board.Get(p) is { } c && (!c.Locked || Level.Sandbox);

    void Place()
    {
        if (_place is not { } p || !_placeOk) return;
        int index = 0;
        if (_kind is CubeKind.Source or CubeKind.Dest)
        {
            var used = _board.Cubes.Values.Where(c => c.Kind == _kind).Select(c => c.Index).ToHashSet();
            while (used.Contains(index)) index++;
        }
        Edit(() => _board.Cubes[p] = new Cube(_kind, _rot, index));
    }

    void RemoveAt(Int3 p)
    {
        if (!Editable(p)) { if (_board.Get(p) is { Locked: true }) Toast("Sources and destinations are part of the puzzle.", Theme.Dim2); return; }
        Edit(() => _board.Cubes.Remove(p));
    }

    /// <summary>Turns the cube under the mouse, or the next cube to place. Axis 1 is up; 0 and 2 come from the camera.</summary>
    void Turn(int key, bool back)
    {
        var fwd = _target - Eye;
        fwd.Y = 0;
        var right = Vector3.Cross(fwd, Vector3.UnitY);
        (int axis, bool neg) = key switch
        {
            0 => (1, false),
            1 => Nearest(right),
            _ => Nearest(fwd),
        };
        neg ^= back;
        if (_hoverCube is { } p && Editable(p))
        {
            var c = _board.Cubes[p];
            int next = c.Rot;
            // skip turns that look the same (a straight turned about its own axis)
            var sig = Kinds.Signature(c.Kind, c.Rot);
            for (int i = 0; i < 4; i++)
            {
                next = Orient.Rotate(next, axis, neg);
                if (Kinds.Signature(c.Kind, next) != sig) break;
            }
            Edit(() => _board.Cubes[p] = c with { Rot = next });
        }
        else
        {
            var sig = Kinds.Signature(_kind, _rot);
            for (int i = 0; i < 4; i++)
            {
                _rot = Orient.Rotate(_rot, axis, neg);
                if (Kinds.Signature(_kind, _rot) != sig) break;
            }
        }
    }

    void ToggleSource(Int3 p)
    {
        if (_board.Get(p) is not { Kind: CubeKind.Source } c) return;
        if (_dirty) Recompile();
        if (c.Index < _inputs.Length) _inputs[c.Index] = !_inputs[c.Index];
        _selRow = -1;
        _settled = false;
    }

    void SelectKind(CubeKind k)
    {
        if (k is CubeKind.Source or CubeKind.Dest && !Level.Sandbox) return;
        _kind = k;
    }

    // ------------------------------------------------------------------ input

    bool Shift => _kb is not null && (_kb.IsKeyPressed(Key.ShiftLeft) || _kb.IsKeyPressed(Key.ShiftRight));
    bool Ctrl => _kb is not null && (_kb.IsKeyPressed(Key.ControlLeft) || _kb.IsKeyPressed(Key.ControlRight));

    void OnMouseDown(IMouse mouse, MouseButton button)
    {
        _mouse = mouse.Position;
        _pressAt = _mouse;
        if (button == MouseButton.Left)
        {
            foreach (var (r, a) in _buttons.ToList())
                if (r.Contains(_mouse)) { a(); return; }
            if (_showLevels) return;
            foreach (var (r, row) in _rowRects)
                if (r.Contains(_mouse)) { LoadRow(row); return; }
            if (!OverWorld) return;
            Pick();
            if (Ctrl && _hoverCube is { } h && _board.Get(h) is { Kind: CubeKind.Source }) { ToggleSource(h); return; }
            Place();
        }
        else if (button == MouseButton.Right)
        {
            if (_showLevels) { _showLevels = false; return; }
            _rightDown = true;
        }
        else if (button == MouseButton.Middle)
        {
            if (OverWorld) _panning = true;
        }
    }

    void OnMouseMove(Vector2 p)
    {
        var d = p - _mouse;
        _mouse = p;
        if (_rightDown && !_orbiting && Vector2.Distance(p, _pressAt) > 4) _orbiting = true;
        if (_orbiting)
        {
            _yaw -= d.X * 0.008f;
            _pitch = Math.Clamp(_pitch + d.Y * 0.008f, -1.45f, 1.45f);
        }
        if (_panning)
        {
            var fwd = Vector3.Normalize(_target - Eye);
            var right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
            var up = Vector3.Cross(right, fwd);
            float k = _dist * 0.0014f;
            _target += (-right * d.X + up * d.Y) * k;
        }
    }

    void OnMouseUp(IMouse mouse, MouseButton button)
    {
        _mouse = mouse.Position;
        if (button == MouseButton.Right)
        {
            if (_rightDown && !_orbiting && OverWorld)
            {
                Pick();
                if (_hoverCube is { } h) RemoveAt(h);
            }
            _rightDown = _orbiting = false;
        }
        else if (button == MouseButton.Middle) _panning = false;
    }

    void OnScroll(float dy)
    {
        if (_showLevels) return;
        _dist = Math.Clamp(_dist * MathF.Pow(0.88f, dy), 2.5f, 80f);
    }

    void OnKeyDown(IKeyboard kb, Key key, int scancode)
    {
        if (_showLevels)
        {
            if (key is Key.Escape or Key.L) _showLevels = false;
            return;
        }
        if (Ctrl)
        {
            if (key == Key.Z) { if (Shift) Redo(); else Undo(); }
            else if (key == Key.Y) Redo();
            return;
        }
        switch (key)
        {
            case >= Key.Number1 and <= Key.Number9: SelectKind(Kinds.Palette[key - Key.Number1]); break;
            case Key.Number0: SelectKind(CubeKind.Hub); break;
            case Key.I: SelectKind(CubeKind.Source); break;
            case Key.O: SelectKind(CubeKind.Dest); break;
            case Key.R: Turn(0, Shift); break;
            case Key.T: Turn(1, Shift); break;
            case Key.G: Turn(2, Shift); break;
            case Key.Q: _layer = Math.Max(0, _layer - 1); break;
            case Key.E: _layer = Math.Min(Level.H - 1, _layer + 1); break;
            case Key.P:
                if (_hoverCube is { } hp && _board.Get(hp) is { } pc && (Kinds.IsWire(pc.Kind) || pc.Kind == CubeKind.Not || Level.Sandbox))
                {
                    _kind = pc.Kind;
                    _rot = pc.Rot;
                }
                break;
            case Key.Delete or Key.X:
                if (_hoverCube is { } hd) RemoveAt(hd);
                break;
            case Key.Enter or Key.KeypadEnter: RunTests(); break;
            case Key.L: _showLevels = true; break;
            case Key.Home: ResetCamera(); break;
            case Key.Space: _paused = !_paused; break;
            case Key.Period:
                if (_paused) { if (_dirty) Recompile(); _sim.Step(_inputs); }
                break;
            case Key.LeftBracket: _speedIdx = Math.Max(0, _speedIdx - 1); break;
            case Key.RightBracket: _speedIdx = Math.Min(Speeds.Length - 1, _speedIdx + 1); break;
            case Key.PageUp: if (_li > 0) SwitchTo(_li - 1); break;
            case Key.PageDown: if (_li >= 0 && _li < _levels.Count - 1) SwitchTo(_li + 1); break;
            case Key.Up: _selRow = Math.Max(0, _selRow - 1); LoadRow(_selRow); break;
            case Key.Down: LoadRow(Math.Min(Level.Tests.Count - 1, _selRow + 1)); break;
            case Key.Left: _yaw += 0.12f; break;
            case Key.Right: _yaw -= 0.12f; break;
            case Key.Escape: _confirmClear = false; _selRow = -1; break;
        }
    }

    // ------------------------------------------------------------------ per frame

    public void Update(double dt)
    {
        _toastT = Math.Max(0, _toastT - dt);
        if (_dirty) Recompile();
        if (_paused) return;
        _simAcc += dt * Speeds[_speedIdx];
        int steps = (int)Math.Min(_simAcc, 2000);
        _simAcc -= steps;
        if (_simAcc > 4) _simAcc = 0;
        for (int i = 0; i < steps; i++)
        {
            bool changed = _sim.Step(_inputs);
            _settled = !changed;
            if (!changed) { _simAcc = 0; break; }
        }
    }

    public void Render()
    {
        _W = _win.Size.X;
        _H = _win.Size.Y;
        if (_W <= 0 || _H <= 0) return;
        if (_dirty) Recompile();

        _buttons.Clear();
        _rowRects.Clear();
        _b.Clear();
        _opaque.Clear();
        _glass.Clear();

        // HUD first so its buttons are known when picking
        DrawTopBar();
        DrawSidePanel();
        DrawStatusBar();
        Pick();

        DrawWorld();
        DrawLabels();
        if (_showLevels) DrawLevelMenu();
        DrawToast();

        _gfx.Draw(_opaque, _glass, _b, ViewProj(), Vector3.Normalize(new Vector3(0.45f, 1f, -0.35f)), Eye, Theme.Bg, _W, _H);
    }

    // ------------------------------------------------------------------ the world

    bool NetOn(int net) => net >= 0 && net < _sim.NetVal.Length && _sim.NetVal[net];

    void DrawWorld()
    {
        float x0 = -0.5f, x1 = Level.W - 0.5f, z0 = -0.5f, z1 = Level.D - 0.5f, y0 = -0.5f, y1 = Level.H - 0.5f;
        // floor and grid
        _opaque.Box(new Vector3((x0 + x1) / 2, y0 - 0.04f, (z0 + z1) / 2), new Vector3((x1 - x0) / 2 + 0.1f, 0.04f, (z1 - z0) / 2 + 0.1f), Theme.Floor);
        for (int i = 0; i <= Level.W; i++)
            _opaque.Beam(new Vector3(x0 + i, y0 + 0.002f, z0), new Vector3(x0 + i, y0 + 0.002f, z1), 0.025f, Theme.GridLine, lit: false);
        for (int i = 0; i <= Level.D; i++)
            _opaque.Beam(new Vector3(x0, y0 + 0.002f, z0 + i), new Vector3(x1, y0 + 0.002f, z0 + i), 0.025f, Theme.GridLine, lit: false);

        // the edges of the box you may build in
        var e = Theme.BoxEdge;
        foreach (float y in new[] { y0, y1 })
        {
            _opaque.Beam(new(x0, y, z0), new(x1, y, z0), 0.03f, e, false);
            _opaque.Beam(new(x0, y, z1), new(x1, y, z1), 0.03f, e, false);
            _opaque.Beam(new(x0, y, z0), new(x0, y, z1), 0.03f, e, false);
            _opaque.Beam(new(x1, y, z0), new(x1, y, z1), 0.03f, e, false);
        }
        foreach (var (x, z) in new[] { (x0, z0), (x1, z0), (x0, z1), (x1, z1) })
            _opaque.Beam(new(x, y0, z), new(x, y1, z), 0.03f, e, false);

        // the layer being built on, when it isn't the floor
        if (_layer > 0)
        {
            float y = _layer - 0.5f;
            _glass.Box(new Vector3((x0 + x1) / 2, y, (z0 + z1) / 2), new Vector3((x1 - x0) / 2, 0.005f, (z1 - z0) / 2), Theme.Accent.WithAlpha(0.10f), lit: false);
            for (int i = 0; i <= Level.W; i++) _glass.Beam(new(x0 + i, y, z0), new(x0 + i, y, z1), 0.02f, Theme.Accent.WithAlpha(0.35f), false);
            for (int i = 0; i <= Level.D; i++) _glass.Beam(new(x0, y, z0 + i), new(x1, y, z0 + i), 0.02f, Theme.Accent.WithAlpha(0.35f), false);
        }

        foreach (var (p, c) in _board.Cubes)
            DrawCube(_opaque, p, c, 1f, _comp.Nets.TryGetValue(p, out var n) ? n : null);

        // the face under the mouse, and the cube a click would add
        if (_hoverCube is { } hc && _hoverFace >= 0)
        {
            var nrm = Face.Normal(_hoverFace);
            _glass.Plate(hc.ToVector3() + nrm * 0.505f, nrm, 0.42f, 0.01f, Color4.Hex(0xFFFFFF, 0.16f), lit: false);
        }
        if (_place is { } pl)
        {
            if (_placeOk) DrawCube(_glass, pl, new Cube(_kind, _rot), 0.5f, null);
            else _glass.Box(pl.ToVector3(), new Vector3(0.48f), Theme.Fail.WithAlpha(0.25f), lit: false);
        }
    }

    static Color4 A(Color4 c, float alpha) => c.WithAlpha(c.A * alpha);

    /// <summary>Draws a cube at p. nets gives each channel's (or pin's) net for lighting; null draws it unpowered.</summary>
    void DrawCube(Mesh m, Int3 p, Cube c, float alpha, int[]? nets)
    {
        var at = p.ToVector3();
        bool On(int i) => nets is not null && i < nets.Length && NetOn(nets[i]);

        void Stub(int face, bool on)
        {
            var n = Face.Normal(face);
            bool joined = alpha >= 1 && _board.Joins(p, face);
            float end = joined ? 0.5f : 0.46f;
            m.Beam(at + n * 0.38f, at + n * end, 0.17f, A(on ? Theme.SignalOn : Theme.SignalOff, alpha), lit: !on);
            if (!joined) m.Plate(at + n * 0.46f, n, 0.1f, 0.02f, A(Theme.Cap, alpha));
        }

        void Arrows(int from, int to, Color4 col)
        {
            var dir = Face.Normal(to);
            for (int f = 0; f < 6; f++)
            {
                if (f == from || f == to) continue;
                var s = Face.Normal(f);
                var perp = Vector3.Cross(s, dir);
                var cc = at + s * 0.405f;
                m.Triangle(cc + dir * 0.22f, cc - dir * 0.14f + perp * 0.17f, cc - dir * 0.14f - perp * 0.17f, Vector3.Zero, col);
            }
        }

        switch (c.Kind)
        {
            case CubeKind.Not:
            {
                bool inOn = On(0), outOn = On(1);
                m.Box(at, new Vector3(0.4f), A(Theme.NotBody, alpha));
                Arrows(c.InFace, c.OutFace, A(outOn ? Theme.SignalOn : Theme.ArrowOff, alpha));
                Stub(c.InFace, inOn);
                Stub(c.OutFace, outOn);
                // a ring on the input face says "this side reads"
                var n = Face.Normal(c.InFace);
                m.Plate(at + n * 0.4f, n, 0.2f, 0.015f, A(Theme.Cap, alpha));
                break;
            }
            case CubeKind.Source:
            {
                bool on = On(0);
                m.Box(at, new Vector3(0.4f), A(Theme.SourceBody, alpha));
                Arrows(Face.Opposite(c.OutFace), c.OutFace, A(on ? Theme.SignalOn : Color4.Hex(0x1C4A46), alpha));
                Stub(c.OutFace, on);
                break;
            }
            case CubeKind.Dest:
            {
                bool on = On(0);
                m.Box(at, new Vector3(0.4f), A(Theme.DestBody, alpha));
                Stub(c.InFace, on);
                // a lamp on the far side shows what arrives
                var n = Face.Normal(Face.Opposite(c.InFace));
                m.Plate(at + n * 0.405f, n, 0.22f, 0.02f, A(on ? Theme.SignalOn : Color4.Hex(0x2A2D55), alpha), lit: !on);
                if (_selRow >= 0 && !Level.Sandbox && c.Index < Level.Outputs.Length && _settled && alpha >= 1)
                {
                    bool want = Level.Tests[_selRow].Out[c.Index];
                    var col = want == on ? Theme.Pass : Theme.Fail;
                    Frame(m, at, 0.43f, 0.05f, col, lit: false);
                }
                break;
            }
            default:
            {
                Frame(m, at, 0.46f, 0.045f, A(Theme.Frame, alpha), lit: true);
                var chans = c.WorldChannels().ToArray();
                var spread = Vector3.Normalize(Vector3.One);
                int straightCount = chans.Count(ch => Average(ch).LengthSquared() < 1e-4f);
                int k = 0;
                for (int i = 0; i < chans.Length; i++)
                {
                    bool on = On(i);
                    var col = A(on ? Theme.SignalOn : Theme.SignalOff, alpha);
                    var avg = Average(chans[i]);
                    var mid = at + avg * 0.3f;
                    if (avg.LengthSquared() < 1e-4f && straightCount > 1)
                        mid = at + spread * ((k++ - (straightCount - 1) / 2f) * 0.26f);
                    m.Box(mid, new Vector3(0.1f), col, lit: !on);
                    for (int f = 0; f < 6; f++)
                    {
                        if ((chans[i] >> f & 1) == 0) continue;
                        var n = Face.Normal(f);
                        bool joined = alpha >= 1 && _board.Joins(p, f);
                        var end = at + n * (joined ? 0.5f : 0.46f);
                        m.Beam(mid, end, 0.15f, col, lit: !on);
                        if (!joined) m.Plate(at + n * 0.46f, n, 0.09f, 0.02f, A(Theme.Cap, alpha));
                    }
                }
                break;
            }
        }
    }

    static Vector3 Average(int mask)
    {
        var s = Vector3.Zero;
        int n = 0;
        for (int f = 0; f < 6; f++) if ((mask >> f & 1) != 0) { s += Face.Normal(f); n++; }
        return n == 0 ? s : s / n;
    }

    /// <summary>The twelve edges of a cube of half-size h.</summary>
    static void Frame(Mesh m, Vector3 c, float h, float t, Color4 col, bool lit)
    {
        for (int a = 0; a < 3; a++)
            for (int s1 = -1; s1 <= 1; s1 += 2)
                for (int s2 = -1; s2 <= 1; s2 += 2)
                {
                    Vector3 along = a == 0 ? Vector3.UnitX : a == 1 ? Vector3.UnitY : Vector3.UnitZ;
                    Vector3 u = a == 0 ? Vector3.UnitY : Vector3.UnitX;
                    Vector3 v = a == 2 ? Vector3.UnitY : Vector3.UnitZ;
                    var off = (u * s1 + v * s2) * h;
                    m.Beam(c + off - along * (h + t / 2), c + off + along * (h + t / 2), t, col, lit);
                }
    }

    /// <summary>Names over the sources and destinations.</summary>
    void DrawLabels()
    {
        var labels = new List<(float Depth, Vector2 At, string Text, Color4 Col)>();
        foreach (var (p, c) in _board.Cubes)
        {
            if (c.Kind is not (CubeKind.Source or CubeKind.Dest)) continue;
            string name = c.Kind == CubeKind.Source
                ? (Level.Sandbox ? $"I{c.Index}" : c.Index < Level.Inputs.Length ? Level.Inputs[c.Index].Name : "?")
                : (Level.Sandbox ? $"O{c.Index}" : c.Index < Level.Outputs.Length ? Level.Outputs[c.Index].Name : "?");
            var world = p.ToVector3() + new Vector3(0, 0.75f, 0);
            if (!ToScreen(world, out var s)) continue;
            bool on = c.Kind == CubeKind.Source ? c.Index < _inputs.Length && _inputs[c.Index]
                : _comp.Nets.TryGetValue(p, out var n) && NetOn(n[0]);
            labels.Add((Vector3.Distance(world, Eye), s, name, on ? Theme.SignalOn : Theme.Text));
        }
        foreach (var (_, at, text, col) in labels.OrderByDescending(l => l.Depth))
        {
            if (at.X < SideW || at.Y < TopH) continue;
            float w = Batch2D.TextWidth(text, 2) + 12;
            _b.RoundRect(at.X - w / 2, at.Y - 12, w, 24, 5, Color4.Hex(0x0E1016, 0.8f));
            _b.TextCentered(text, at.X, at.Y, 2, col);
        }
    }

    // ------------------------------------------------------------------ HUD

    void Button(RectF r, string label, Action action, bool selected = false, bool enabled = true, float scale = 2)
    {
        bool hover = r.Contains(_mouse) && enabled;
        var bg = selected ? Theme.ButtonSel : hover ? Theme.ButtonHi : Theme.Button;
        _b.RoundRect(r.X, r.Y, r.W, r.H, 5, enabled ? bg : bg.WithAlpha(0.4f));
        _b.TextCentered(label, r.X + r.W / 2, r.Y + r.H / 2, scale, enabled ? Theme.Text : Theme.Dim);
        if (enabled) _buttons.Add((r, action));
    }

    void DrawTopBar()
    {
        _b.Rect(0, 0, _W, TopH, Theme.Panel);
        _b.Rect(0, TopH - 1, _W, 1, Theme.PanelEdge);
        _b.Text("NOT", 18, 14, 4, Theme.Fail);
        string where = Level.Sandbox ? "SANDBOX" : $"{Levels.Chapters[Levels.ChapterOf(_li)]}  {_li + 1}/{_levels.Count}";
        _b.Text(where, 110, 12, 2, Theme.Dim);
        _b.Text(Level.Name, 110, 30, 2, Theme.Text);

        float x = _W - 16;
        void Right(float w, string label, Action a, bool sel = false, bool en = true)
        {
            x -= w;
            Button(new RectF(x, 12, w, 32), label, a, sel, en);
            x -= 8;
        }
        Right(110, "LEVELS", () => _showLevels = true);
        if (!Level.Sandbox) Right(96, "TEST", RunTests);
        Right(80, "REDO", Redo, en: _redo.Count > 0);
        Right(80, "UNDO", Undo, en: _undo.Count > 0);
        if (_confirmClear)
        {
            Right(60, "NO", () => _confirmClear = false);
            Right(110, "CLEAR?", ClearBoard, sel: true);
        }
        else Right(90, "CLEAR", () => _confirmClear = true, en: _board.PlacedCount > 0);

        int nots = _board.NotCount;
        string stats = Level.Sandbox ? $"NOT {nots}   CUBES {_board.PlacedCount}" : $"NOT {nots} / PAR {Level.Par}   CUBES {_board.PlacedCount}";
        var sc = !Level.Sandbox && nots > Level.Par ? Theme.Warn : Theme.Dim2;
        _b.Text(stats, x - Batch2D.TextWidth(stats, 2) - 16, 21, 2, sc);
    }

    void DrawSidePanel()
    {
        _b.Rect(0, TopH, SideW, _H - TopH - BottomH, Theme.Panel);
        _b.Rect(SideW - 1, TopH, 1, _H - TopH - BottomH, Theme.PanelEdge);
        float x = 16, y = TopH + 14, w = SideW - 32;

        foreach (var line in Batch2D.Wrap(Level.Description, w, 2))
        {
            _b.Text(line, x, y, 2, Theme.Text);
            y += 18;
        }
        if (!Level.Sandbox && _save.Levels.TryGetValue(Level.Id, out var ls) && ls.Solved)
        {
            y += 4;
            _b.Text($"SOLVED  BEST {ls.Best} NOT", x, y, 2, Theme.Pass);
            y += 18;
        }

        // the palette
        y += 12;
        _b.Text("CUBES", x, y, 2, Theme.Dim);
        y += 20;
        var kinds = Kinds.Palette.ToList();
        if (Level.Sandbox) { kinds.Add(CubeKind.Source); kinds.Add(CubeKind.Dest); }
        float bw = (w - 8) / 2;
        for (int i = 0; i < kinds.Count; i++)
        {
            var k = kinds[i];
            string keyName = k switch { CubeKind.Source => "I", CubeKind.Dest => "O", CubeKind.Hub => "0", _ => (i + 1).ToString() };
            var r = new RectF(x + i % 2 * (bw + 8), y + i / 2 * 30, bw, 26);
            Button(r, "", () => SelectKind(k), _kind == k, scale: 2);
            _b.Text(keyName, r.X + 8, r.Y + 6, 2, Theme.Dim);
            _b.Text(Kinds.Name(k), r.X + 30, r.Y + 6, 2, Theme.Text);
        }
        y += (kinds.Count + 1) / 2 * 30 + 4;
        foreach (var line in Batch2D.Wrap(Kinds.Help(_kind), w, 2))
        {
            _b.Text(line, x, y, 2, Theme.Dim2);
            y += 18;
        }

        // the tests
        y += 14;
        if (Level.Sandbox)
        {
            _b.Text("INPUTS", x, y, 2, Theme.Dim);
            y += 20;
            for (int i = 0; i < _inputs.Length; i++)
            {
                int ii = i;
                var r = new RectF(x + i % 6 * 54, y + i / 6 * 30, 48, 26);
                Button(r, $"I{i}", () => { _inputs[ii] = !_inputs[ii]; _settled = false; }, _inputs[i]);
            }
            if (_inputs.Length == 0) _b.Text("Place a SOURCE (I).", x, y, 2, Theme.Dim2);
            return;
        }

        _b.Text(Level.Sequential ? "TESTS (IN ORDER)" : "TESTS", x, y, 2, Theme.Dim);
        y += 22;
        var ins = Level.Inputs.Select(t => t.Name).ToArray();
        var outs = Level.Outputs.Select(t => t.Name).ToArray();
        float colW(string s) => MathF.Max(Batch2D.TextWidth(s, 2) + 10, 22);
        float cx = x + 6;
        var inX = new float[ins.Length];
        for (int i = 0; i < ins.Length; i++) { inX[i] = cx; _b.Text(ins[i], cx, y, 2, Theme.Dim2); cx += colW(ins[i]); }
        cx += 10;
        var outX = new float[outs.Length];
        for (int i = 0; i < outs.Length; i++) { outX[i] = cx; _b.Text(outs[i], cx, y, 2, Theme.Dim2); cx += colW(outs[i]); }
        y += 20;

        float rowH = 20;
        float avail = _H - BottomH - 10 - y;
        int maxRows = Math.Max(1, (int)(avail / rowH));
        for (int r = 0; r < Level.Tests.Count && r < maxRows; r++)
        {
            var row = Level.Tests[r];
            var rr = new RectF(x, y, w, rowH);
            if (r == _selRow) _b.Rect(rr.X, rr.Y, rr.W, rr.H, Theme.RowHi);
            else if (rr.Contains(_mouse)) _b.Rect(rr.X, rr.Y, rr.W, rr.H, Theme.RowHover);
            _rowRects.Add((rr, r));
            for (int i = 0; i < row.In.Length; i++) _b.Text(row.In[i] ? "1" : "0", inX[i], y + 3, 2, Theme.Text);
            for (int o = 0; o < row.Out.Length; o++)
            {
                var col = Theme.Text;
                if (_results is { } res && r < res.Length)
                    col = res[r].Got[o] == row.Out[o] && res[r].Settled ? Theme.Pass : Theme.Fail;
                _b.Text(row.Out[o] ? "1" : "0", outX[o], y + 3, 2, col);
            }
            if (_results is { } res2 && r < res2.Length)
            {
                string mark = res2[r].Pass ? "OK" : res2[r].Settled ? "NO" : "~";
                _b.Text(mark, x + w - 30, y + 3, 2, res2[r].Pass ? Theme.Pass : Theme.Fail);
            }
            y += rowH;
        }
    }

    void DrawStatusBar()
    {
        float y = _H - BottomH;
        _b.Rect(0, y, _W, BottomH, Theme.Panel);
        _b.Rect(0, y, _W, 1, Theme.PanelEdge);
        string sim = _paused ? "PAUSED (SPACE, . STEPS)" : _settled ? $"SETTLED  {Speeds[_speedIdx]}/S" : $"RUNNING  {Speeds[_speedIdx]}/S";
        string hover = "";
        if (_hoverCube is { } h && _board.Get(h) is { } c)
        {
            hover = $"{Kinds.Name(c.Kind)} {h}";
            if (c.Kind == CubeKind.Source) hover += "  CTRL+CLICK SWITCHES IT";
        }
        string left = $"FLOOR {_layer + 1}/{Level.H} (Q E)   {sim}   {hover}";
        _b.Text(left, 12, y + 9, 2, Theme.Dim2);
        const string help = "CLICK PLACE  RIGHT-CLICK REMOVE  RIGHT-DRAG ORBIT  R T G TURN  P PICK";
        float hx = _W - Batch2D.TextWidth(help, 2) - 12;
        if (hx > 12 + Batch2D.TextWidth(left, 2) + 24) _b.Text(help, hx, y + 9, 2, Theme.Dim);
    }

    void DrawLevelMenu()
    {
        _b.Rect(0, 0, _W, _H, Color4.Hex(0x05070B, 0.72f));
        float w = MathF.Min(1100, _W - 80), h = MathF.Min(640, _H - 80);
        float x = (_W - w) / 2, y = (_H - h) / 2;
        _b.RoundRect(x, y, w, h, 10, Color4.Hex(0x1A1F2A));
        _b.RoundRectOutline(x, y, w, h, 10, 1.5f, Theme.PanelEdge);
        _b.Text("NOT", x + 24, y + 20, 5, Theme.Fail);
        _b.Text("A PUZZLE OF CUBES, WIRES AND ONE GATE", x + 130, y + 32, 2, Theme.Dim2);

        float colW = (w - 48 - 2 * 20) / Levels.Chapters.Length;
        for (int ch = 0; ch < Levels.Chapters.Length; ch++)
        {
            float cx = x + 24 + ch * (colW + 20), cy = y + 90;
            _b.Text($"{ch + 1}. {Levels.Chapters[ch]}", cx, cy, 2, Theme.Dim2);
            cy += 26;
            for (int i = 0; i < Levels.PerChapter; i++)
            {
                int li = ch * Levels.PerChapter + i;
                if (li >= _levels.Count) break;
                var lv = _levels[li];
                bool open = Unlocked(li), solved = Solved(li);
                var r = new RectF(cx, cy, colW, 50);
                bool hover = r.Contains(_mouse) && open;
                _b.RoundRect(r.X, r.Y, r.W, r.H, 6, li == _li ? Theme.ButtonSel : hover ? Theme.ButtonHi : Theme.Button.WithAlpha(open ? 1 : 0.4f));
                _b.Text($"{li + 1}", r.X + 10, r.Y + 8, 2, Theme.Dim);
                _b.Text(lv.Name, r.X + 44, r.Y + 8, 2, open ? Theme.Text : Theme.Dim);
                string detail = !open ? "LOCKED" : solved ? $"SOLVED  {_save.Levels[lv.Id].Best} NOT  PAR {lv.Par}" : $"PAR {lv.Par} NOT";
                _b.Text(detail, r.X + 44, r.Y + 28, 2, solved ? Theme.Pass : Theme.Dim);
                if (open) _buttons.Add((r, () => SwitchTo(li)));
                cy += 56;
            }
        }
        var sb = new RectF(x + w - 180, y + 22, 156, 36);
        Button(sb, "SANDBOX", () => SwitchTo(-1), _li < 0);
    }

    void DrawToast()
    {
        if (_toastT <= 0 || _toast.Length == 0) return;
        float a = (float)Math.Min(1, _toastT * 2);
        float w = Batch2D.TextWidth(_toast, 2) + 32;
        float x = SideW + (_W - SideW - w) / 2, y = TopH + 16;
        _b.RoundRect(x, y, w, 36, 8, Color4.Hex(0x1A1F2A, 0.95f * a));
        _b.RoundRectOutline(x, y, w, 36, 8, 1.5f, _toastColor.WithAlpha(a));
        _b.TextCentered(_toast, x + w / 2, y + 18, 2, _toastColor.WithAlpha(a));
    }
}
