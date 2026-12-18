using System.Numerics;

namespace Not;

/// <summary>
/// The six faces of a cube: 0 +X, 1 -X, 2 +Y (up), 3 -Y (down), 4 +Z, 5 -Z. Opposite faces differ only in the low bit.
/// </summary>
public static class Face
{
    public const int PX = 0, NX = 1, PY = 2, NY = 3, PZ = 4, NZ = 5;
    public static readonly string[] Names = ["+X", "-X", "UP", "DOWN", "+Z", "-Z"];

    public static int Opposite(int f) => f ^ 1;

    public static Int3 Dir(int f) => f switch
    {
        PX => new(1, 0, 0),
        NX => new(-1, 0, 0),
        PY => new(0, 1, 0),
        NY => new(0, -1, 0),
        PZ => new(0, 0, 1),
        _ => new(0, 0, -1),
    };

    public static Vector3 Normal(int f) => Dir(f).ToVector3();

    public static int FromDir(Int3 d)
    {
        for (int f = 0; f < 6; f++) if (Dir(f) == d) return f;
        throw new ArgumentException($"not a face direction: {d}");
    }

    public static int Mask(params int[] faces) => faces.Aggregate(0, (m, f) => m | 1 << f);
}

public readonly record struct Int3(int X, int Y, int Z)
{
    public static Int3 operator +(Int3 a, Int3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Int3 operator -(Int3 a, Int3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public Vector3 ToVector3() => new(X, Y, Z);
    public Int3 Step(int face) => this + Face.Dir(face);
    public override string ToString() => $"({X},{Y},{Z})";
}

/// <summary>
/// The 24 ways a cube can be turned, as integer rotation matrices. Orientation 0 is unturned.
/// <see cref="Map"/> tells where a cube's own face ends up in the world.
/// </summary>
public static class Orient
{
    public const int Count = 24;

    // m[r*3+c]: world = M * local
    static readonly int[][] Mats;
    static readonly int[,] FaceMap;            // [orientation, local face] -> world face
    static readonly int[,] Turn;               // [orientation, axis*2 + (negative ? 1 : 0)] -> orientation

    static Orient()
    {
        var list = new List<int[]> { new[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 } };
        for (int i = 0; i < list.Count; i++)
            for (int axis = 0; axis < 3; axis++)
            {
                var next = Mul(AxisTurn(axis, 1), list[i]);
                if (!list.Any(m => m.SequenceEqual(next))) list.Add(next);
            }
        if (list.Count != Count) throw new InvalidOperationException("cube rotations");
        Mats = list.ToArray();

        FaceMap = new int[Count, 6];
        Turn = new int[Count, 6];
        for (int o = 0; o < Count; o++)
        {
            for (int f = 0; f < 6; f++) FaceMap[o, f] = Face.FromDir(Apply(Mats[o], Face.Dir(f)));
            for (int axis = 0; axis < 3; axis++)
                for (int s = 0; s < 2; s++)
                {
                    var m = Mul(AxisTurn(axis, s == 0 ? 1 : -1), Mats[o]);
                    Turn[o, axis * 2 + s] = Array.FindIndex(Mats, x => x.SequenceEqual(m));
                }
        }
    }

    /// <summary>A quarter turn about a world axis (0 X, 1 Y, 2 Z), counter-clockwise looking down the positive axis when dir is 1.</summary>
    static int[] AxisTurn(int axis, int dir) => axis switch
    {
        0 => [1, 0, 0, 0, 0, -dir, 0, dir, 0],
        1 => [0, 0, dir, 0, 1, 0, -dir, 0, 0],
        _ => [0, -dir, 0, dir, 0, 0, 0, 0, 1],
    };

    static int[] Mul(int[] a, int[] b)
    {
        var r = new int[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                r[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
        return r;
    }

    static Int3 Apply(int[] m, Int3 v) =>
        new(m[0] * v.X + m[1] * v.Y + m[2] * v.Z, m[3] * v.X + m[4] * v.Y + m[5] * v.Z, m[6] * v.X + m[7] * v.Y + m[8] * v.Z);

    /// <summary>The world face that local face f of a cube in orientation o points to.</summary>
    public static int Map(int o, int f) => FaceMap[o, f];

    /// <summary>The world faces a mask of local faces points to.</summary>
    public static int MapMask(int o, int mask)
    {
        int r = 0;
        for (int f = 0; f < 6; f++) if ((mask >> f & 1) != 0) r |= 1 << Map(o, f);
        return r;
    }

    /// <summary>The orientation after a quarter turn about a world axis (0 X, 1 Y, 2 Z); negative turns the other way.</summary>
    public static int Rotate(int o, int axis, bool negative) => Turn[o, axis * 2 + (negative ? 1 : 0)];

    /// <summary>A cell offset turned by orientation o.</summary>
    public static Int3 TurnCell(int o, Int3 v) => Apply(Mats[o], v);

    /// <summary>The orientation of a cube in orientation r after the whole of it is turned by o.</summary>
    public static int Compose(int o, int r)
    {
        for (int n = 0; n < Count; n++)
        {
            bool same = true;
            for (int f = 0; f < 6 && same; f++) same = Map(n, f) == Map(o, Map(r, f));
            if (same) return n;
        }
        return r;
    }

    /// <summary>A direction in the cube's own frame turned into the world.</summary>
    public static Vector3 Apply(int o, Vector3 v)
    {
        var m = Mats[o];
        return new(m[0] * v.X + m[1] * v.Y + m[2] * v.Z, m[3] * v.X + m[4] * v.Y + m[5] * v.Z, m[6] * v.X + m[7] * v.Y + m[8] * v.Z);
    }

    /// <summary>The first orientation that turns local face <paramref name="local"/> to world face <paramref name="world"/>.</summary>
    public static int Facing(int local, int world)
    {
        for (int o = 0; o < Count; o++) if (Map(o, local) == world) return o;
        return 0;
    }
}

public enum CubeKind
{
    Not, Wire, Source, Dest,
}

/// <summary>
/// What each kind of cube connects. Unturned, signals run toward +Z: a NOT reads its -Z face and drives its +Z face,
/// a source drives +Z and a destination reads -Z. A wire cube has its own set of links (world faces), drawn by dragging,
/// and joins every one of them to every other; paths cross by passing over or under each other, not inside a cube.
/// </summary>
public static class Kinds
{
    public static readonly CubeKind[] Palette = [CubeKind.Wire, CubeKind.Not];

    public const int NotIn = Face.NZ, NotOut = Face.PZ, SourceOut = Face.PZ, DestIn = Face.NZ;

    /// <summary>How many colours a destination can be (0 is the default).</summary>
    public const int DestTints = 8;

    public static string Name(CubeKind k) => k switch
    {
        CubeKind.Not => "NOT",
        CubeKind.Wire => "WIRE",
        CubeKind.Source => "SOURCE",
        _ => "DEST",
    };

    public static string Help(CubeKind k) => k switch
    {
        CubeKind.Not => "Input on the back face, output on the front: the output is on when the input is off. Click a straight wire to drop one into it.",
        CubeKind.Wire => "Drag from cube to cube to draw a wire; every cube joins all its links. Drag back to take a step back. The wheel (or Q and E) takes it up and down floors. Click a cell to join it to the wire directly above or below. Shift-drag (or Shift-click) cuts links.",
        CubeKind.Source => "Drives its front face with a puzzle input.",
        _ => "Reads its back face as a puzzle output, and lights up when it's on. C (Shift+C back), or a swatch below, changes its colour.",
    };

    /// <summary>How many distinct orientations a kind has (turns that give the same connections count once).</summary>
    public static int DistinctOrientations(CubeKind k)
    {
        var seen = new HashSet<string>();
        for (int o = 0; o < Orient.Count; o++) seen.Add(Signature(k, o));
        return seen.Count;
    }

    /// <summary>The kind's world connections in an orientation, as a string, for comparing orientations.</summary>
    public static string Signature(CubeKind k, int o) => k switch
    {
        CubeKind.Not => $"N{Orient.Map(o, NotIn)}>{Orient.Map(o, NotOut)}",
        CubeKind.Source => $"S{Orient.Map(o, SourceOut)}",
        CubeKind.Dest => $"D{Orient.Map(o, DestIn)}",
        _ => "W",
    };
}

/// <summary>
/// A cube on the board. Index is a source's input number or a destination's output number. Links is a wire's set of
/// linked world faces (Rot means nothing to a wire). Tint is a destination's colour, one of <see cref="Kinds.DestTints"/>.
/// </summary>
public readonly record struct Cube(CubeKind Kind, int Rot = 0, int Index = 0, bool Locked = false, int Links = 0, int Tint = 0)
{
    public static Cube Wire(int links) => new(CubeKind.Wire, Links: links);

    public int InFace => Orient.Map(Rot, Kind == CubeKind.Dest ? Kinds.DestIn : Kinds.NotIn);
    public int OutFace => Orient.Map(Rot, Kind == CubeKind.Source ? Kinds.SourceOut : Kinds.NotOut);

    /// <summary>The world faces with a connector on them.</summary>
    public int ConnectorMask => Kind switch
    {
        CubeKind.Not => 1 << InFace | 1 << OutFace,
        CubeKind.Source => 1 << OutFace,
        CubeKind.Dest => 1 << InFace,
        _ => Links,
    };
}
