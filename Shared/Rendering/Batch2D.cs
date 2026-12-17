using System.Numerics;

namespace Gate.Rendering;

public readonly record struct Color4(float R, float G, float B, float A = 1f)
{
    public static Color4 Hex(uint rgb, float a = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, a);

    public Color4 WithAlpha(float a) => this with { A = a };

    public static Color4 Lerp(Color4 x, Color4 y, float t) =>
        new(x.R + (y.R - x.R) * t, x.G + (y.G - x.G) * t, x.B + (y.B - x.B) * t, x.A + (y.A - x.A) * t);
}

/// <summary>Accumulates 2D shapes and bitmap text as a triangle list for <see cref="VulkanRenderer"/>.</summary>
public sealed class Batch2D
{
    Vertex[] _v = new Vertex[1 << 16];
    int _n;

    public Vertex[] Vertices => _v;
    public int Count => _n;

    public void Clear() => _n = 0;

    void Ensure(int add)
    {
        if (_n + add > _v.Length) Array.Resize(ref _v, Math.Max(_v.Length * 2, _n + add));
    }

    void V(float x, float y, in Color4 c)
    {
        ref var v = ref _v[_n++];
        v.X = x; v.Y = y; v.R = c.R; v.G = c.G; v.B = c.B; v.A = c.A;
    }

    public void Triangle(Vector2 a, Vector2 b, Vector2 c, Color4 col)
    {
        Ensure(3);
        V(a.X, a.Y, col); V(b.X, b.Y, col); V(c.X, c.Y, col);
    }

    public void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color4 col)
    {
        Ensure(6);
        V(a.X, a.Y, col); V(b.X, b.Y, col); V(c.X, c.Y, col);
        V(a.X, a.Y, col); V(c.X, c.Y, col); V(d.X, d.Y, col);
    }

    public void Rect(float x, float y, float w, float h, Color4 c)
    {
        if (w <= 0 || h <= 0) return;
        Ensure(6);
        V(x, y, c); V(x + w, y, c); V(x + w, y + h, c);
        V(x, y, c); V(x + w, y + h, c); V(x, y + h, c);
    }

    public void RectOutline(float x, float y, float w, float h, float t, Color4 c)
    {
        Rect(x, y, w, t, c);
        Rect(x, y + h - t, w, t, c);
        Rect(x, y + t, t, h - 2 * t, c);
        Rect(x + w - t, y + t, t, h - 2 * t, c);
    }

    /// <summary>Filled pie slice / disc segment centered at (cx,cy) from angle a0 to a1 (radians).</summary>
    public void Fan(float cx, float cy, float r, float a0, float a1, int segments, Color4 c)
    {
        Ensure(segments * 3);
        float step = (a1 - a0) / segments;
        float px = cx + MathF.Cos(a0) * r, py = cy + MathF.Sin(a0) * r;
        for (int i = 1; i <= segments; i++)
        {
            float a = a0 + step * i;
            float nx = cx + MathF.Cos(a) * r, ny = cy + MathF.Sin(a) * r;
            V(cx, cy, c); V(px, py, c); V(nx, ny, c);
            px = nx; py = ny;
        }
    }

    /// <summary>Ring segment between radii rIn and rOut.</summary>
    public void Arc(float cx, float cy, float rIn, float rOut, float a0, float a1, int segments, Color4 c)
    {
        Ensure(segments * 6);
        float step = (a1 - a0) / segments;
        for (int i = 0; i < segments; i++)
        {
            float a = a0 + step * i, b = a + step;
            float ca = MathF.Cos(a), sa = MathF.Sin(a), cb = MathF.Cos(b), sb = MathF.Sin(b);
            var p0 = new Vector2(cx + ca * rIn, cy + sa * rIn);
            var p1 = new Vector2(cx + ca * rOut, cy + sa * rOut);
            var p2 = new Vector2(cx + cb * rOut, cy + sb * rOut);
            var p3 = new Vector2(cx + cb * rIn, cy + sb * rIn);
            V(p0.X, p0.Y, c); V(p1.X, p1.Y, c); V(p2.X, p2.Y, c);
            V(p0.X, p0.Y, c); V(p2.X, p2.Y, c); V(p3.X, p3.Y, c);
        }
    }

    public void Circle(float cx, float cy, float r, Color4 c, int segments = 20) =>
        Fan(cx, cy, r, 0, MathF.Tau, segments, c);

    public void Ring(float cx, float cy, float r, float thickness, Color4 c, int segments = 24) =>
        Arc(cx, cy, r - thickness, r, 0, MathF.Tau, segments, c);

    public void RoundRect(float x, float y, float w, float h, float r, Color4 c)
    {
        r = MathF.Min(r, MathF.Min(w, h) / 2);
        if (r <= 0.5f) { Rect(x, y, w, h, c); return; }
        Rect(x + r, y, w - 2 * r, h, c);
        Rect(x, y + r, r, h - 2 * r, c);
        Rect(x + w - r, y + r, r, h - 2 * r, c);
        const int seg = 6;
        Fan(x + r, y + r, r, MathF.PI, MathF.PI * 1.5f, seg, c);
        Fan(x + w - r, y + r, r, MathF.PI * 1.5f, MathF.Tau, seg, c);
        Fan(x + w - r, y + h - r, r, 0, MathF.PI * 0.5f, seg, c);
        Fan(x + r, y + h - r, r, MathF.PI * 0.5f, MathF.PI, seg, c);
    }

    public void RoundRectOutline(float x, float y, float w, float h, float r, float t, Color4 c)
    {
        r = MathF.Min(r, MathF.Min(w, h) / 2);
        if (r < t) { RectOutline(x, y, w, h, t, c); return; }
        Rect(x + r, y, w - 2 * r, t, c);
        Rect(x + r, y + h - t, w - 2 * r, t, c);
        Rect(x, y + r, t, h - 2 * r, c);
        Rect(x + w - t, y + r, t, h - 2 * r, c);
        const int seg = 6;
        Arc(x + r, y + r, r - t, r, MathF.PI, MathF.PI * 1.5f, seg, c);
        Arc(x + w - r, y + r, r - t, r, MathF.PI * 1.5f, MathF.Tau, seg, c);
        Arc(x + w - r, y + h - r, r - t, r, 0, MathF.PI * 0.5f, seg, c);
        Arc(x + r, y + h - r, r - t, r, MathF.PI * 0.5f, MathF.PI, seg, c);
    }

    public void Line(Vector2 a, Vector2 b, float thickness, Color4 c)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 1e-4f) return;
        var n = new Vector2(-d.Y, d.X) / len * (thickness * 0.5f);
        Quad(a + n, b + n, b - n, a - n, c);
    }

    public void Polyline(ReadOnlySpan<Vector2> pts, float thickness, Color4 c)
    {
        for (int i = 0; i + 1 < pts.Length; i++)
            Line(pts[i], pts[i + 1], thickness, c);
        // round joints hide the gaps between segments
        float r = thickness * 0.5f;
        if (r >= 1f)
            for (int i = 1; i + 1 < pts.Length; i++)
                Circle(pts[i].X, pts[i].Y, r, c, 8);
    }

    public static void BezierPoints(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Span<Vector2> output)
    {
        int n = output.Length - 1;
        for (int i = 0; i <= n; i++)
        {
            float t = (float)i / n, u = 1 - t;
            output[i] = u * u * u * p0 + 3 * u * u * t * p1 + 3 * u * t * t * p2 + t * t * t * p3;
        }
    }

    public void Bezier(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float thickness, Color4 c, int segments = 28)
    {
        Span<Vector2> pts = stackalloc Vector2[segments + 1];
        BezierPoints(p0, p1, p2, p3, pts);
        Polyline(pts, thickness, c);
    }

    // ------------------------------------------------------------------ text

    public const float GlyphHeight = Font5x7.Height;

    public static float TextWidth(string s, float scale) =>
        s.Length == 0 ? 0 : (s.Length * Font5x7.Advance - 1) * scale;

    /// <summary>Draws text with its top-left corner at (x, y). Each glyph is 5x7 "pixels" of size <paramref name="scale"/>.</summary>
    public void Text(string s, float x, float y, float scale, Color4 c)
    {
        if (scale >= 1f && MathF.Abs(scale - MathF.Round(scale)) < 0.01f)
        {
            x = MathF.Round(x);
            y = MathF.Round(y);
        }
        float pen = x;
        foreach (char ch in s)
        {
            if (ch != ' ')
            {
                var glyph = Font5x7.Glyph(ch);
                for (int col = 0; col < Font5x7.Width; col++)
                {
                    int bits = glyph[col];
                    int row = 0;
                    while (row < Font5x7.Height)
                    {
                        if ((bits & (1 << row)) == 0) { row++; continue; }
                        int start = row;
                        while (row < Font5x7.Height && (bits & (1 << row)) != 0) row++;
                        Rect(pen + col * scale, y + start * scale, scale, (row - start) * scale, c);
                    }
                }
            }
            pen += Font5x7.Advance * scale;
        }
    }

    public void TextCentered(string s, float cx, float cy, float scale, Color4 c) =>
        Text(s, cx - TextWidth(s, scale) / 2, cy - Font5x7.Height * scale / 2, scale, c);

    public static List<string> Wrap(string text, float maxWidth, float scale)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && TextWidth(candidate, scale) > maxWidth)
                {
                    lines.Add(line);
                    line = word;
                }
                else line = candidate;
            }
            lines.Add(line);
        }
        return lines;
    }
}
