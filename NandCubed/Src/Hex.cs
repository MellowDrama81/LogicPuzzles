using System.Numerics;

namespace NandCubed;

/// <summary>
/// A cell of the flat-topped hex grid in axial coordinates (q, r).
/// Sides are numbered clockwise from the lower right: 0 SE, 1 S, 2 SW, 3 NW, 4 N, 5 NE
/// (screen y points down). Side d faces the neighbour <see cref="Neighbor"/>(d), and side d + 3 is opposite it.
/// </summary>
public readonly record struct Hex(int Q, int R)
{
    static readonly Hex[] Dirs = [new(1, 0), new(0, 1), new(-1, 1), new(-1, 0), new(0, -1), new(1, -1)];
    public static readonly string[] SideNames = ["SE", "S", "SW", "NW", "N", "NE"];

    public Hex Neighbor(int side) => new(Q + Dirs[side].Q, R + Dirs[side].R);

    public static int Opposite(int side) => (side + 3) % 6;

    public static Hex operator +(Hex a, Hex b) => new(a.Q + b.Q, a.R + b.R);
    public static Hex operator -(Hex a, Hex b) => new(a.Q - b.Q, a.R - b.R);

    /// <summary>This hex, as an offset from (0, 0), turned clockwise by steps × 60° (side d moves to side d + steps).</summary>
    public Hex Rotated(int steps)
    {
        var h = this;
        for (int i = 0; i < ((steps % 6) + 6) % 6; i++) h = new(-h.R, h.Q + h.R);
        return h;
    }

    /// <summary>A six-bit set of sides, turned clockwise by steps × 60°.</summary>
    public static int RotateSides(int bits, int steps)
    {
        int s = ((steps % 6) + 6) % 6;
        return ((bits << s) | (bits >> (6 - s))) & 63;
    }

    /// <summary>Offset ("odd-q") column/row, used to give boards a rectangular shape.</summary>
    public static Hex FromOffset(int col, int row) => new(col, row - (col - (col & 1)) / 2);
    public int Col => Q;
    public int Row => R + (Q - (Q & 1)) / 2;

    static readonly float Sqrt3 = MathF.Sqrt(3);

    /// <summary>Centre of the hex in board units (hex radius = 1).</summary>
    public Vector2 Center => new(1.5f * Q, Sqrt3 * (R + Q / 2f));

    /// <summary>Distance from a hex's centre to the middle of a side, for radius 1.</summary>
    public static readonly float Apothem = Sqrt3 / 2;

    /// <summary>Unit vector from the centre towards the middle of a side.</summary>
    public static Vector2 SideDir(int side)
    {
        float a = (30 + 60 * side) * MathF.PI / 180;
        return new(MathF.Cos(a), MathF.Sin(a));
    }

    /// <summary>Corner i of a hex of radius 1 (corner i lies between sides i - 1 and i).</summary>
    public static Vector2 Corner(int i)
    {
        float a = 60 * i * MathF.PI / 180;
        return new(MathF.Cos(a), MathF.Sin(a));
    }

    /// <summary>The hex containing a point given in board units.</summary>
    public static Hex FromPoint(Vector2 p)
    {
        float q = 2f / 3 * p.X;
        float r = -1f / 3 * p.X + Sqrt3 / 3 * p.Y;
        float s = -q - r;
        float rq = MathF.Round(q), rr = MathF.Round(r), rs = MathF.Round(s);
        float dq = MathF.Abs(rq - q), dr = MathF.Abs(rr - r), ds = MathF.Abs(rs - s);
        if (dq > dr && dq > ds) rq = -rr - rs;
        else if (dr > ds) rr = -rq - rs;
        return new((int)rq, (int)rr);
    }

    /// <summary>Which side of a hex a point (relative to the hex centre) is closest to.</summary>
    public static int SideToward(Vector2 rel)
    {
        float a = MathF.Atan2(rel.Y, rel.X) * 180 / MathF.PI;
        int s = (int)MathF.Round((a - 30) / 60);
        return ((s % 6) + 6) % 6;
    }
}
