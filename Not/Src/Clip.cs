namespace Not;

/// <summary>
/// Copied cubes: each at an offset from the corner of the box they came from (all offsets are 0 or more, under
/// <see cref="Size"/>). A clip can be turned whole and pasted at any corner cell.
/// </summary>
public sealed class Clip
{
    public required List<(Int3 Off, Cube Cube)> Cubes;
    public required Int3 Size;

    /// <summary>The corner cells of the box spanning a and b, lowest first.</summary>
    public static (Int3 Min, Int3 Max) Box(Int3 a, Int3 b) =>
        (new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)), new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)));

    public static bool InBox(Int3 p, Int3 min, Int3 max) =>
        p.X >= min.X && p.Y >= min.Y && p.Z >= min.Z && p.X <= max.X && p.Y <= max.Y && p.Z <= max.Z;

    /// <summary>The cubes of the box spanning a and b that the player may move (not a puzzle's fixed terminals), or null if none.</summary>
    public static Clip? Copy(Board b, Int3 a, Int3 c)
    {
        var (min, max) = Box(a, c);
        var cubes = b.Cubes.Where(kv => !kv.Value.Locked && InBox(kv.Key, min, max))
            .Select(kv => (kv.Key - min, kv.Value with { Locked = false })).ToList();
        return cubes.Count == 0 ? null : new Clip { Cubes = cubes, Size = max - min + new Int3(1, 1, 1) };
    }

    /// <summary>The clip turned whole by orientation o: positions, NOT and terminal turns, and wire links.</summary>
    public Clip Turned(int o)
    {
        // the box turns about its corner; shift it back so its lowest cell is at 0 again
        var far = Orient.TurnCell(o, Size - new Int3(1, 1, 1));
        var shift = new Int3(Math.Min(0, far.X), Math.Min(0, far.Y), Math.Min(0, far.Z));
        var cubes = Cubes.Select(e =>
        {
            var c = e.Cube.Kind == CubeKind.Wire
                ? e.Cube with { Links = Orient.MapMask(o, e.Cube.Links) }
                : e.Cube with { Rot = Orient.Compose(o, e.Cube.Rot) };
            return (Orient.TurnCell(o, e.Off) - shift, c);
        }).ToList();
        return new Clip { Cubes = cubes, Size = new(Math.Abs(far.X) + 1, Math.Abs(far.Y) + 1, Math.Abs(far.Z) + 1) };
    }

    /// <summary>The cubes that a paste at corner would put down: sources and destinations only in the sandbox.</summary>
    public IEnumerable<(Int3 P, Cube Cube)> At(Int3 corner, bool sandbox) =>
        Cubes.Where(e => sandbox || e.Cube.Kind is not (CubeKind.Source or CubeKind.Dest)).Select(e => (corner + e.Off, e.Cube));

    /// <summary>Whether a paste at corner lands only on empty cells in bounds.</summary>
    public bool Fits(Board b, Int3 corner, bool sandbox) => At(corner, sandbox).All(e => b.InBounds(e.P) && b.Get(e.P) is null);

    /// <summary>
    /// Puts the clip down at corner (check <see cref="Fits"/> first). Pasted sources and destinations take the next
    /// free numbers, so they don't clash with the ones already there.
    /// </summary>
    public void PasteInto(Board b, Int3 corner, bool sandbox)
    {
        var used = new Dictionary<CubeKind, HashSet<int>>
        {
            [CubeKind.Source] = b.Cubes.Values.Where(c => c.Kind == CubeKind.Source).Select(c => c.Index).ToHashSet(),
            [CubeKind.Dest] = b.Cubes.Values.Where(c => c.Kind == CubeKind.Dest).Select(c => c.Index).ToHashSet(),
        };
        foreach (var (p, cube) in At(corner, sandbox))
        {
            var c = cube;
            if (used.TryGetValue(c.Kind, out var taken))
            {
                int i = 0;
                while (taken.Contains(i)) i++;
                taken.Add(i);
                c = c with { Index = i };
            }
            b.Cubes[p] = c;
        }
    }
}
