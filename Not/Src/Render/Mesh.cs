using System.Numerics;
using Gate.Rendering;

namespace Not.Render;

/// <summary>Accumulates world-space triangles for <see cref="Renderer3D"/>. Unlit triangles (lit: false) keep their color.</summary>
public sealed class Mesh
{
    Vertex3D[] _v = new Vertex3D[1 << 16];
    int _n;

    public Vertex3D[] Vertices => _v;
    public int Count => _n;
    public void Clear() => _n = 0;

    void Ensure(int add)
    {
        if (_n + add > _v.Length) Array.Resize(ref _v, Math.Max(_v.Length * 2, _n + add));
    }

    void V(Vector3 p, Vector3 n, in Color4 c)
    {
        ref var v = ref _v[_n++];
        v.X = p.X; v.Y = p.Y; v.Z = p.Z; v.NX = n.X; v.NY = n.Y; v.NZ = n.Z; v.R = c.R; v.G = c.G; v.B = c.B; v.A = c.A;
    }

    public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, Color4 col)
    {
        Ensure(3);
        V(a, normal, col); V(b, normal, col); V(c, normal, col);
    }

    public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Color4 col)
    {
        Ensure(6);
        V(a, normal, col); V(b, normal, col); V(c, normal, col);
        V(a, normal, col); V(c, normal, col); V(d, normal, col);
    }

    /// <summary>A box along the axes, centred at c with half-sizes h.</summary>
    public void Box(Vector3 c, Vector3 h, Color4 col, bool lit = true) =>
        OrientedBox(c, new Vector3(h.X, 0, 0), new Vector3(0, h.Y, 0), new Vector3(0, 0, h.Z), col, lit);

    /// <summary>A box centred at c whose half-edges are the three (perpendicular) vectors u, v and w.</summary>
    public void OrientedBox(Vector3 c, Vector3 u, Vector3 v, Vector3 w, Color4 col, bool lit = true)
    {
        Side(c, u, v, w, col, lit);
        Side(c, -u, w, v, col, lit);
        Side(c, v, w, u, col, lit);
        Side(c, -v, u, w, col, lit);
        Side(c, w, u, v, col, lit);
        Side(c, -w, v, u, col, lit);
    }

    void Side(Vector3 c, Vector3 n, Vector3 a, Vector3 b, Color4 col, bool lit)
    {
        var f = c + n;
        var normal = lit && n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.Zero;
        Quad(f - a - b, f + a - b, f + a + b, f - a + b, normal, col);
    }

    /// <summary>A square rod from a to b, t thick.</summary>
    public void Beam(Vector3 a, Vector3 b, float t, Color4 col, bool lit = true)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 1e-5f) return;
        var u = d / len;
        var side = MathF.Abs(u.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var v = Vector3.Normalize(Vector3.Cross(u, side)) * (t / 2);
        var w = Vector3.Normalize(Vector3.Cross(u, v)) * (t / 2);
        OrientedBox((a + b) / 2, u * (len / 2), v, w, col, lit);
    }

    /// <summary>A square plate on a cube face: centred at c, facing n, half-size h, th thick.</summary>
    public void Plate(Vector3 c, Vector3 n, float h, float th, Color4 col, bool lit = true)
    {
        var side = MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var a = Vector3.Normalize(Vector3.Cross(n, side)) * h;
        var b = Vector3.Normalize(Vector3.Cross(n, a)) * h;
        OrientedBox(c, n * (th / 2), a, b, col, lit);
    }

    /// <summary>A four-sided pyramid from a square base at c (half-size h, facing n) to its tip at c + n * len.</summary>
    public void Pyramid(Vector3 c, Vector3 n, float h, float len, Color4 col, bool lit = true)
    {
        var side = MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var a = Vector3.Normalize(Vector3.Cross(n, side)) * h;
        var b = Vector3.Normalize(Vector3.Cross(n, a)) * h;
        var tip = c + n * len;
        Vector3[] corners = [c - a - b, c + a - b, c + a + b, c - a + b];
        for (int i = 0; i < 4; i++)
        {
            var p = corners[i];
            var q = corners[(i + 1) % 4];
            var normal = lit ? Vector3.Normalize(Vector3.Cross(q - p, tip - p)) : Vector3.Zero;
            if (lit && Vector3.Dot(normal, (p + q) / 2 - c) < 0) normal = -normal;
            Triangle(p, q, tip, normal, col);
        }
        Quad(corners[0], corners[1], corners[2], corners[3], lit ? -n : Vector3.Zero, col);
    }
}
