using System.Text.Json;
using System.Text.Json.Serialization;

namespace Not;

public sealed class SavedCube
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
    /// <summary>The kind by name, so a save naming a kind the game no longer has still loads.</summary>
    public string Kind { get; set; } = "";
    public int Rot { get; set; }
    public int Index { get; set; }
    /// <summary>A wire's linked world faces.</summary>
    public int Links { get; set; }
    /// <summary>A destination's colour.</summary>
    public int Tint { get; set; }
}

public sealed class LevelSave
{
    public List<SavedCube> Cubes { get; set; } = new();
    public bool Solved { get; set; }
    public int Best { get; set; } = -1;     // fewest NOTs in a passing build, -1 = none yet
}

/// <summary>Progress and boards, kept in %LOCALAPPDATA%\NotGame\save.json (or NOT_SAVE_PATH).</summary>
public sealed class SaveData
{
    public Dictionary<string, LevelSave> Levels { get; set; } = new();
    public string Current { get; set; } = "";

    internal static string FilePath => Environment.GetEnvironmentVariable("NOT_SAVE_PATH") is { Length: > 0 } p
        ? p
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotGame", "save.json");

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static SaveData FromJson(string json) => JsonSerializer.Deserialize<SaveData>(json, Options) ?? new();

    public static SaveData Load()
    {
        try
        {
            if (File.Exists(FilePath)) return FromJson(File.ReadAllText(FilePath));
        }
        catch (Exception e)
        {
            Console.WriteLine($"Couldn't read save ({e.Message}); starting fresh.");
        }
        return new();
    }

    public void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, ToJson());
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e)
        {
            Console.WriteLine($"Couldn't write save: {e.Message}");
        }
    }

    public LevelSave For(string id) => Levels.TryGetValue(id, out var s) ? s : Levels[id] = new LevelSave();

    /// <summary>Stores the cubes the player placed (a level's locked terminals come from the level).</summary>
    public static void Store(LevelSave s, Board b, bool sandbox) =>
        s.Cubes = b.Cubes.Where(kv => sandbox || !kv.Value.Locked)
            .Select(kv => new SavedCube { X = kv.Key.X, Y = kv.Key.Y, Z = kv.Key.Z, Kind = kv.Value.Kind.ToString(), Rot = kv.Value.Rot, Index = kv.Value.Index, Links = kv.Value.Links, Tint = kv.Value.Tint })
            .ToList();

    /// <summary>
    /// The fixed-shape wiring cubes of older saves, by their faces unturned; each loads as a wire with the same links.
    /// The old crossing cubes (CROSS, TWIN BEND, CROSS 3) have no wire that matches, so they're dropped.
    /// </summary>
    static readonly Dictionary<string, int> OldWires = new()
    {
        ["Straight"] = Face.Mask(Face.PZ, Face.NZ),
        ["Bend"] = Face.Mask(Face.NZ, Face.PX),
        ["Tee"] = Face.Mask(Face.NZ, Face.PZ, Face.PX),
        ["Corner"] = Face.Mask(Face.NZ, Face.PX, Face.PY),
        ["Plus"] = Face.Mask(Face.PX, Face.NX, Face.PZ, Face.NZ),
        ["Hub"] = 63,
    };

    public static void LoadInto(LevelSave s, Board b, bool sandbox)
    {
        foreach (var c in s.Cubes)
        {
            var p = new Int3(c.X, c.Y, c.Z);
            if (!b.InBounds(p) || b.Cubes.ContainsKey(p) || c.Rot is < 0 or >= Orient.Count) continue;
            if (OldWires.TryGetValue(c.Kind, out int mask))
            {
                b.Cubes[p] = Cube.Wire(Orient.MapMask(c.Rot, mask));
                continue;
            }
            if (!Enum.TryParse<CubeKind>(c.Kind, out var kind) || !Enum.IsDefined(kind) || int.TryParse(c.Kind, out _)) continue;
            if (!sandbox && kind is CubeKind.Source or CubeKind.Dest) continue;
            b.Cubes[p] = kind == CubeKind.Wire ? Cube.Wire(c.Links & 63)
                : new Cube(kind, c.Rot, c.Index, Tint: kind == CubeKind.Dest ? (c.Tint % Kinds.DestTints + Kinds.DestTints) % Kinds.DestTints : 0);
        }
    }
}
