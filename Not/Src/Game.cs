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
    public static readonly Color4 GridLine = Color4.Hex(0x6A7896);
    public static readonly Color4 Frame = Color4.Hex(0x323B50);
    public static readonly Color4 SignalOn = Color4.Hex(0xFFC857);
    public static readonly Color4 SignalOff = Color4.Hex(0x8C9CC8);     // light steel: shaded, it still stands out from Bg
    public static readonly Color4 Cap = Color4.Hex(0x232A3A);
    public static readonly Color4 NotBody = Color4.Hex(0x9A3B52);
    public static readonly Color4 SourceBody = Color4.Hex(0x2C7A72);
    // a destination's colours: its body, and the glow when its signal is on (one per Kinds.DestTints)
    public static readonly (string Name, Color4 Body, Color4 Lit)[] DestColors =
    [
        ("VIOLET", Color4.Hex(0x4A4F94), Color4.Hex(0xC4C8FF)),
        ("RED", Color4.Hex(0x8E2F3A), Color4.Hex(0xFF9AA2)),
        ("ORANGE", Color4.Hex(0x94532A), Color4.Hex(0xFFC08A)),
        ("YELLOW", Color4.Hex(0x857626), Color4.Hex(0xFFF08A)),
        ("GREEN", Color4.Hex(0x2F7A45), Color4.Hex(0x9CF5B4)),
        ("CYAN", Color4.Hex(0x2A7484), Color4.Hex(0x9AF0FF)),
        ("PINK", Color4.Hex(0x8A3A78), Color4.Hex(0xFFA8EC)),
        ("WHITE", Color4.Hex(0x6A7080), Color4.Hex(0xF4F6FF)),
    ];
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
    CubeKind _kind = CubeKind.Wire;
    int _rot;
    int _tint;                                // the next destination's colour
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

    // a wire being drawn (or cut, with Shift): the board before it, and each cell it has reached with what the step
    // there changed, so dragging back takes the step back
    Dictionary<Int3, Cube>? _strokeSnap;
    bool _cutting;
    bool _strokeMoved;                        // it has taken a step; a stroke that never does is a click
    readonly List<(Int3 Cell, Int3 From, Cube? Was, Cube? WasFrom)> _path = new();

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
        if (!Level.Sandbox && _kind is CubeKind.Source or CubeKind.Dest) _kind = CubeKind.Wire;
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
        Commit(snap);
    }

    /// <summary>Makes the change since <paramref name="snap"/> one undo step (nothing, if the board is the same).</summary>
    void Commit(Dictionary<Int3, Cube> snap)
    {
        if (snap.Count == _board.Cubes.Count && snap.All(kv => _board.Get(kv.Key) == kv.Value)) return;
        _undo.Push(snap);
        _redo.Clear();
        Changed();
        SaveBoard();
    }

    void Undo()
    {
        if (_strokeSnap is not null || _undo.Count == 0) return;
        _redo.Push(_board.Snapshot());
        _board.Restore(_undo.Pop());
        Changed();
        SaveBoard();
    }

    void Redo()
    {
        if (_strokeSnap is not null || _redo.Count == 0) return;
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
        PickCell();
        // a NOT drops into a straight wire under the mouse
        if (_kind == CubeKind.Not && _strokeSnap is null && _hoverCube is { } h && StraightAxis(h) >= 0)
        {
            _place = h;
            _placeOk = true;
        }
    }

    /// <summary>The even face of the axis a wire at p runs straight along (it has exactly two opposite links), or -1.</summary>
    int StraightAxis(Int3 p)
    {
        if (_board.Get(p) is not { Kind: CubeKind.Wire } w) return -1;
        for (int f = 0; f < 6; f += 2) if (w.Links == (1 << f | 1 << f + 1)) return f;
        return -1;
    }

    /// <summary>How a NOT dropped at p is turned: along the straight wire there, keeping its direction if it can.</summary>
    int NotRotAt(Int3 p)
    {
        int axis = StraightAxis(p);
        if (axis < 0 || Orient.Map(_rot, Kinds.NotOut) >> 1 == axis >> 1) return _rot;
        return Orient.Facing(Kinds.NotOut, axis);
    }

    void PickCell()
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

        // the floor of the building layer, out to a sensible distance (it would reach the horizon)
        float planeY = _layer - 0.5f;
        if (MathF.Abs(d.Y) > 1e-5f)
        {
            float t = (planeY - o.Y) / d.Y;
            if (t > 0 && t < MaxReach && t < best)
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
        int rot = _kind == CubeKind.Not ? NotRotAt(p) : _rot;
        int tint = _kind == CubeKind.Dest ? _tint : 0;
        Edit(() => _board.Cubes[p] = new Cube(_kind, rot, index, Tint: tint));
    }

    // ------------------------------------------------------------------ drawing wires

    /// <summary>
    /// Where a drag would start: the cube under the mouse if it's on the floor being built on or above it, otherwise
    /// the cell of that floor under the mouse. Cubes below the floor don't count, so wires can be drawn over them.
    /// </summary>
    Int3? StrokeStart()
    {
        if (_hoverCube is { } h && h.Y >= _layer) return h;
        return LayerCell(_layer);
    }

    /// <summary>How far along the mouse ray a floor counts as under the mouse.</summary>
    float MaxReach => _dist * 3 + 20;

    /// <summary>The cell of floor y under the mouse, or null if that floor is behind the camera or near the horizon.</summary>
    Int3? LayerCell(int y)
    {
        var (o, d) = MouseRay();
        if (MathF.Abs(d.Y) < 1e-5f) return null;
        float t = (y - 0.5f - o.Y) / d.Y;
        if (t <= 0 || t > MaxReach) return null;
        var hit = o + d * t;
        var cell = new Int3((int)MathF.Round(hit.X), y, (int)MathF.Round(hit.Z));
        return _board.InBounds(cell) ? cell : null;
    }

    void StartStroke()
    {
        if (StrokeStart() is not { } start) return;
        _strokeSnap = _board.Snapshot();
        _cutting = Shift;
        _strokeMoved = false;
        _path.Clear();
        _path.Add((start, start, null, null));
        _layer = start.Y;
    }

    /// <summary>Carries the stroke toward the cell under the mouse on its floor, one step at a time.</summary>
    void StrokeToMouse()
    {
        var cur = _path[^1].Cell;
        Int3 target;
        if (_hoverCube is { } h && h.Y == cur.Y) target = h;
        else if (LayerCell(cur.Y) is { } c) target = c;
        else return;
        for (int guard = 0; guard < 64 && target != cur; guard++)
        {
            var diff = target - cur;
            int fx = diff.X > 0 ? Face.PX : Face.NX, fz = diff.Z > 0 ? Face.PZ : Face.NZ;
            bool xFirst = Math.Abs(diff.X) >= Math.Abs(diff.Z);
            int first = xFirst ? fx : fz, second = xFirst ? fz : fx;
            bool moved = StrokeStep(first) || ((xFirst ? diff.Z : diff.X) != 0 && StrokeStep(second));
            if (!moved) break;
            cur = _path[^1].Cell;
        }
    }

    /// <summary>One step of the stroke through a face of its current cell: links (or cuts), or goes back a step.</summary>
    bool StrokeStep(int face)
    {
        var from = _path[^1].Cell;
        var to = from.Step(face);
        if (!_cutting && _path.Count >= 2 && _path[^2].Cell == to)
        {
            var last = _path[^1];
            Put(last.From, last.WasFrom);
            Put(last.Cell, last.Was);
            _path.RemoveAt(_path.Count - 1);
            Changed();
            return true;
        }
        if (!_board.InBounds(to)) return false;
        Cube? was = _board.Get(to), wasFrom = _board.Get(from);
        if (_cutting) _board.Unlink(from, face);
        else if (!_board.Link(from, face)) return false;
        _path.Add((to, from, was, wasFrom));
        _strokeMoved = true;
        Changed();
        return true;
    }

    void Put(Int3 p, Cube? c)
    {
        if (c is { } v) _board.Cubes[p] = v;
        else _board.Cubes.Remove(p);
    }

    void EndStroke()
    {
        if (_strokeSnap is not { } snap) return;
        _strokeSnap = null;
        // a drawn wire's ends join any pin facing them, so a drag may start or end beside a NOT, source or destination
        if (!_cutting && _path.Count > 1)
        {
            _board.JoinPins(_path[0].Cell);
            _board.JoinPins(_path[^1].Cell);
        }
        // a click (no drag) joins the cell to the wires directly above and below it; Shift-click cuts those links
        if (!_strokeMoved)
        {
            var p = _path[0].Cell;
            if (!_cutting) _board.JoinVertical(p);
            else { _board.Unlink(p, Face.PY); _board.Unlink(p, Face.NY); }
        }
        _path.Clear();
        _board.Prune();
        Changed();
        Commit(snap);
    }

    void CancelStroke()
    {
        if (_strokeSnap is not { } snap) return;
        _board.Restore(snap);
        _strokeSnap = null;
        _path.Clear();
        Changed();
    }

    void RemoveAt(Int3 p)
    {
        if (!Editable(p)) { if (_board.Get(p) is { Locked: true }) Toast("Sources and destinations are part of the puzzle.", Theme.Dim2); return; }
        Edit(() => _board.Remove(p));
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
            if (c.Kind == CubeKind.Wire) return;     // a wire's shape is its links: draw them instead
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

    /// <summary>Changes the colour of the destination under the mouse, or of the next one. Puzzle outputs keep theirs.</summary>
    void CycleTint(bool back)
    {
        int step = back ? Kinds.DestTints - 1 : 1;
        if (_hoverCube is { } h && _board.Get(h) is { Kind: CubeKind.Dest } d)
        {
            if (!Editable(h)) { Toast("Puzzle outputs keep their colour.", Theme.Dim2); return; }
            Edit(() => _board.Cubes[h] = d with { Tint = (d.Tint + step) % Kinds.DestTints });
        }
        else if (_kind == CubeKind.Dest) _tint = (_tint + step) % Kinds.DestTints;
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
            if (_kind == CubeKind.Wire) StartStroke();
            else Place();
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
        if (button == MouseButton.Left) EndStroke();
        else if (button == MouseButton.Right)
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

    float _wheel;                             // wheel movement not yet turned into whole floors (touchpads send fractions)

    /// <summary>The wheel changes the floor being built on (taking a wire being drawn with it); with Ctrl it zooms.</summary>
    void OnScroll(float dy)
    {
        if (_showLevels) return;
        if (Ctrl) { Zoom(dy); return; }
        _wheel += dy;
        while (_wheel >= 1) { _wheel -= 1; ChangeFloor(1); }
        while (_wheel <= -1) { _wheel += 1; ChangeFloor(-1); }
    }

    void Zoom(float steps) => _dist = Math.Clamp(_dist * MathF.Pow(0.88f, steps), 2.5f, 80f);

    /// <summary>Moves the floor being built on up (+1) or down (-1); while drawing, the wire steps with it.</summary>
    void ChangeFloor(int dir)
    {
        if (_strokeSnap is not null)
        {
            if (StrokeStep(dir > 0 ? Face.PY : Face.NY)) _layer = _path[^1].Cell.Y;
        }
        else _layer = Math.Clamp(_layer + dir, 0, Board.Height - 1);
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
            case >= Key.Number1 and <= Key.Number9 when key - Key.Number1 < Kinds.Palette.Length: SelectKind(Kinds.Palette[key - Key.Number1]); break;
            case Key.I: SelectKind(CubeKind.Source); break;
            case Key.O: SelectKind(CubeKind.Dest); break;
            case Key.R: Turn(0, Shift); break;
            case Key.T: Turn(1, Shift); break;
            case Key.G: Turn(2, Shift); break;
            case Key.Q: ChangeFloor(-1); break;
            case Key.E: ChangeFloor(1); break;
            case Key.Equal or Key.KeypadAdd: Zoom(1); break;
            case Key.Minus or Key.KeypadSubtract: Zoom(-1); break;
            case Key.P:
                if (_hoverCube is { } hp && _board.Get(hp) is { } pc && (pc.Kind is CubeKind.Wire or CubeKind.Not || Level.Sandbox))
                {
                    _kind = pc.Kind;
                    _rot = pc.Rot;
                    if (pc.Kind == CubeKind.Dest) _tint = pc.Tint;
                }
                break;
            case Key.C: CycleTint(Shift); break;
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
            case Key.Escape when _strokeSnap is not null: CancelStroke(); break;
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
        if (_strokeSnap is not null) StrokeToMouse();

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
        // the space has no edges: a grid on the ground, and one on the floor being built on, fade out around the camera
        Grid(-0.5f, Theme.GridLine, _layer == 0 ? 0.55f : 0.3f);
        if (_layer != 0) Grid(_layer - 0.5f, Theme.Accent, 0.4f);

        foreach (var (p, c) in _board.Cubes)
            DrawCube(_opaque, p, c, 1f, _comp.Nets.TryGetValue(p, out var n) ? n : null);

        // the face under the mouse, and the cube a click would add
        if (_hoverCube is { } hc && _hoverFace >= 0 && !(_kind == CubeKind.Wire && hc.Y < _layer))
        {
            var nrm = Face.Normal(_hoverFace);
            _glass.Plate(hc.ToVector3() + nrm * 0.505f, nrm, 0.42f, 0.01f, Color4.Hex(0xFFFFFF, 0.16f), lit: false);
        }
        if (_kind == CubeKind.Wire)
        {
            // where a stroke would start, or the cell it has reached
            Int3? at = _strokeSnap is not null ? _path[^1].Cell : StrokeStart() is { } st && _board.Get(st) is null ? st : null;
            bool cut = _strokeSnap is not null ? _cutting : Shift;
            if (at is { } a) _glass.Box(a.ToVector3(), new Vector3(0.2f), (cut ? Theme.Fail : Theme.Accent).WithAlpha(0.45f), lit: false);
            // the links up and down that a click here would make (or, with Shift, cut)
            if (_strokeSnap is null && StrokeStart() is { } cs)
            {
                int have = _board.Get(cs) is { Kind: CubeKind.Wire } cw ? cw.Links : 0;
                int show = cut ? have & (1 << Face.PY | 1 << Face.NY) : _board.VerticalJoins(cs) & ~have;
                foreach (int f in new[] { Face.PY, Face.NY })
                    if ((show >> f & 1) != 0)
                        _glass.Beam(cs.ToVector3(), cs.ToVector3() + Face.Normal(f), 0.12f, (cut ? Theme.Fail : Theme.Accent).WithAlpha(0.55f), lit: false);
            }
        }
        else if (_place is { } pl)
        {
            if (_placeOk) DrawCube(_glass, pl, new Cube(_kind, _kind == CubeKind.Not ? NotRotAt(pl) : _rot, Tint: _kind == CubeKind.Dest ? _tint : 0), 0.5f, null);
            else _glass.Box(pl.ToVector3(), new Vector3(0.48f), Theme.Fail.WithAlpha(0.25f), lit: false);
        }
    }

    /// <summary>Grid lines on the plane at height y, centred under the camera's target and fading with distance from it.</summary>
    void Grid(float y, Color4 col, float alpha)
    {
        int r = Math.Clamp((int)MathF.Ceiling(_dist * 1.3f), 10, 70);
        int cx = (int)MathF.Round(_target.X), cz = (int)MathF.Round(_target.Z);
        int seg = Math.Max(2, r / 10);                           // lines are drawn in short pieces so each can fade
        for (int i = -r; i <= r; i++)
            for (int j = -r; j < r; j += seg)
            {
                float mid = j + seg / 2f;
                float fade = 1 - MathF.Sqrt(i * i + mid * mid) / r;
                if (fade <= 0) continue;
                var c = col.WithAlpha(alpha * fade * fade);
                float a = cx + i - 0.5f, b0 = cz + j - 0.5f, b1 = b0 + seg;
                _glass.Beam(new(a, y, b0), new(a, y, b1), 0.025f, c, lit: false);
                float a2 = cz + i - 0.5f, c0 = cx + j - 0.5f, c1 = c0 + seg;
                _glass.Beam(new(c0, y, a2), new(c1, y, a2), 0.025f, c, lit: false);
            }
    }

    static Color4 A(Color4 c, float alpha) => c.WithAlpha(c.A * alpha);

    /// <summary>Draws a cube at p. nets gives the wire's (or each pin's) net for lighting; null draws it unpowered.</summary>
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
                // lit up when its signal is on: the body glows (unshaded) inside a soft halo
                var tint = Theme.DestColors[c.Tint % Theme.DestColors.Length];
                m.Box(at, new Vector3(0.4f), A(on ? tint.Lit : tint.Body, alpha), lit: !on);
                if (on && alpha >= 1) _glass.Box(at, new Vector3(0.47f), Theme.SignalOn.WithAlpha(0.22f), lit: false);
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
                int mask = c.Links;
                bool on = On(0);
                var col = A(on ? Theme.SignalOn : Theme.SignalOff, alpha);
                var mid = at + Average(mask) * 0.3f;
                m.Box(mid, new Vector3(0.12f), col, lit: !on);
                for (int f = 0; f < 6; f++)
                {
                    if ((mask >> f & 1) == 0) continue;
                    var n = Face.Normal(f);
                    bool joined = alpha >= 1 && _board.Joins(p, f);
                    var end = at + n * (joined ? 0.5f : 0.46f);
                    m.Beam(mid, end, 0.2f, col, lit: !on);
                    if (!joined) m.Plate(at + n * 0.46f, n, 0.11f, 0.02f, A(Theme.Cap, alpha));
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
            string keyName = k switch { CubeKind.Source => "I", CubeKind.Dest => "O", _ => (i + 1).ToString() };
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
        if (_kind == CubeKind.Dest)
        {
            // the next destination's colour
            y += 4;
            float sw = (w - (Theme.DestColors.Length - 1) * 6) / Theme.DestColors.Length;
            for (int i = 0; i < Theme.DestColors.Length; i++)
            {
                int ii = i;
                var r = new RectF(x + i * (sw + 6), y, sw, 24);
                _b.RoundRect(r.X, r.Y, r.W, r.H, 5, Theme.DestColors[i].Lit);
                if (i == _tint) _b.RoundRectOutline(r.X - 3, r.Y - 3, r.W + 6, r.H + 6, 7, 2, Theme.Text);
                _buttons.Add((r, () => _tint = ii));
            }
            y += 30;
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
            if (c.Kind == CubeKind.Dest) hover += Editable(h) ? $"  {Theme.DestColors[c.Tint % Theme.DestColors.Length].Name}, C CHANGES IT" : "";
        }
        string left = $"FLOOR {_layer + 1}/{Board.Height} (WHEEL, Q E)   {sim}   {hover}";
        _b.Text(left, 12, y + 9, 2, Theme.Dim2);
        const string help = "DRAG WIRE  SHIFT-DRAG CUT  CLICK PLACE  RIGHT-CLICK REMOVE  RIGHT-DRAG ORBIT  R T G TURN";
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
