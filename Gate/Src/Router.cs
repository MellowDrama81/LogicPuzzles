namespace Gate;

public readonly record struct GridPt(int X, int Y);

/// <summary>
/// Routes wires as orthogonal paths on an integer grid with A*. Gate bodies are blocked; the cost
/// function prefers few bends, avoids running alongside or cornering on other nets' wires, and lets
/// wires of the same net share segments (so fan-out forms a tree).
/// </summary>
public sealed class Router
{
    public const int PX = 0, NX = 1, PY = 2, NY = 3; // travel directions; d ^ 1 is the opposite direction
    static readonly int[] DX = { 1, -1, 0, 0 };
    static readonly int[] DY = { 0, 0, 1, -1 };

    const float Step = 1f, SharedStep = 0.25f, Bend = 3f;
    const float OverlapOther = 12f, CrossOther = 1.5f, CornerOther = 15f, ReservedNode = 40f;

    readonly int _x0, _y0, _w, _h;
    readonly bool[] _blocked, _reserved;
    readonly int[] _occH, _occV, _corner; // -1 = free, -2 = several nets, otherwise the net id

    public Router(int x0, int y0, int x1, int y1)
    {
        _x0 = x0; _y0 = y0;
        _w = x1 - x0 + 1; _h = y1 - y0 + 1;
        int n = _w * _h;
        _blocked = new bool[n];
        _reserved = new bool[n];
        _occH = new int[n]; _occV = new int[n]; _corner = new int[n];
        Array.Fill(_occH, -1); Array.Fill(_occV, -1); Array.Fill(_corner, -1);
    }

    bool Inside(int x, int y) => x >= _x0 && x < _x0 + _w && y >= _y0 && y < _y0 + _h;
    int Index(int x, int y) => (y - _y0) * _w + (x - _x0);

    public void Block(int x, int y) { if (Inside(x, y)) _blocked[Index(x, y)] = true; }
    /// <summary>Pin approach points: other wires pay heavily to pass through them.</summary>
    public void Reserve(int x, int y) { if (Inside(x, y)) _reserved[Index(x, y)] = true; }

    static bool Other(int occ, int net) => occ != -1 && occ != net;
    static void Mark(ref int occ, int net) => occ = occ == -1 ? net : occ == net ? net : -2;

    /// <summary>
    /// Finds a path from <paramref name="s"/> (leaving in direction <paramref name="startDir"/>) to
    /// <paramref name="t"/> (arriving ideally in direction <paramref name="endDir"/>) and records it as used by
    /// <paramref name="net"/>. Returns every grid node along the path, or null if there is none.
    /// </summary>
    public List<GridPt>? Route(int net, GridPt s, int startDir, GridPt t, int endDir)
    {
        if (!Inside(s.X, s.Y) || !Inside(t.X, t.Y)) return null;
        int states = _w * _h * 4;
        var g = new float[states];
        var prev = new int[states];
        var closed = new bool[states];
        Array.Fill(g, float.MaxValue);
        var open = new PriorityQueue<int, float>();

        int sIdx = Index(s.X, s.Y), tIdx = Index(t.X, t.Y);
        int start = sIdx * 4 + startDir;
        g[start] = 0;
        prev[start] = -1;
        open.Enqueue(start, Heuristic(s.X, s.Y, t));

        float best = float.MaxValue;
        int bestState = -1;
        while (open.TryDequeue(out int cur, out float f))
        {
            if (f >= best) break;
            if (closed[cur]) continue;
            closed[cur] = true;

            int node = cur >> 2, dir = cur & 3;
            float gc = g[cur];
            if (node == tIdx)
            {
                float total = gc + (dir == endDir ? 0 : Bend);
                if (total < best) { best = total; bestState = cur; }
                continue;
            }

            int x = node % _w + _x0, y = node / _w + _y0;
            for (int d = 0; d < 4; d++)
            {
                if (d == (dir ^ 1)) continue;
                int nx = x + DX[d], ny = y + DY[d];
                if (!Inside(nx, ny)) continue;
                int ni = Index(nx, ny);
                if (_blocked[ni] && ni != tIdx) continue;

                float ng = gc + StepCost(net, node, dir, ni, d, tIdx);
                int ns = ni * 4 + d;
                if (ng < g[ns])
                {
                    g[ns] = ng;
                    prev[ns] = cur;
                    open.Enqueue(ns, ng + Heuristic(nx, ny, t));
                }
            }
        }
        if (bestState < 0) return null;

        var path = new List<GridPt>();
        for (int st = bestState; st >= 0; st = prev[st])
        {
            int node = st >> 2;
            path.Add(new GridPt(node % _w + _x0, node / _w + _y0));
        }
        path.Reverse();
        Commit(net, path);
        return path;
    }

    float StepCost(int net, int cur, int dir, int next, int d, int tIdx)
    {
        bool horizontal = d < 2;
        int along = horizontal ? _occH[next] : _occV[next];
        int alongCur = horizontal ? _occH[cur] : _occV[cur];
        int across = horizontal ? _occV[next] : _occH[next];

        float c = along == net && alongCur == net ? SharedStep : Step;
        if (d != dir)
        {
            c += Bend;
            // turning on top of another net's wire would look like a connection
            if (Other(_occH[cur], net) || Other(_occV[cur], net)) c += CornerOther;
        }
        if (Other(along, net)) c += OverlapOther;
        if (Other(across, net)) c += CrossOther;
        if (Other(_corner[next], net)) c += CornerOther;
        if (_reserved[next] && next != tIdx) c += ReservedNode;
        return c;
    }

    static float Heuristic(int x, int y, GridPt t) => Math.Abs(t.X - x) + Math.Abs(t.Y - y);

    void Commit(int net, List<GridPt> path)
    {
        for (int i = 0; i + 1 < path.Count; i++)
        {
            var a = path[i];
            var b = path[i + 1];
            int ia = Index(a.X, a.Y), ib = Index(b.X, b.Y);
            if (a.Y == b.Y) { Mark(ref _occH[ia], net); Mark(ref _occH[ib], net); }
            else { Mark(ref _occV[ia], net); Mark(ref _occV[ib], net); }
        }
        for (int i = 1; i + 1 < path.Count; i++)
        {
            var a = path[i - 1];
            var c = path[i + 1];
            if (a.X != c.X && a.Y != c.Y) Mark(ref _corner[Index(path[i].X, path[i].Y)], net);
        }
    }
}
