using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gates;

public sealed class SavedCell
{
    public int Q { get; set; }
    public int R { get; set; }
    public CellKind Kind { get; set; }
    public int Rot { get; set; }
    public int Index { get; set; }
    public int Links { get; set; }
}

public sealed class LevelSave
{
    public List<SavedCell> Cells { get; set; } = new();
    public bool Solved { get; set; }
    public int Best { get; set; }      // fewest gates in a passing circuit, 0 = none yet
}

/// <summary>Progress and boards, kept in %LOCALAPPDATA%\GatesGame\save.json (or GATES_SAVE_PATH).</summary>
public sealed class SaveData
{
    public Dictionary<string, LevelSave> Levels { get; set; } = new();
    public string Current { get; set; } = "";

    static string FilePath => Environment.GetEnvironmentVariable("GATES_SAVE_PATH") is { Length: > 0 } p
        ? p
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GatesGame", "save.json");

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static SaveData Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<SaveData>(File.ReadAllText(FilePath), Options) ?? new();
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
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e)
        {
            Console.WriteLine($"Couldn't write save: {e.Message}");
        }
    }

    public LevelSave For(string id) => Levels.TryGetValue(id, out var s) ? s : Levels[id] = new LevelSave();

    /// <summary>Stores the board's cells. Locked terminals are stored only for their links: the rest comes from the level.</summary>
    public static void Store(LevelSave s, Board b) =>
        s.Cells = b.Cells
            .Select(kv => new SavedCell { Q = kv.Key.Q, R = kv.Key.R, Kind = kv.Value.Kind, Rot = kv.Value.Rot, Index = kv.Value.Index, Links = kv.Value.Links })
            .ToList();

    public static void LoadInto(LevelSave s, Board b)
    {
        foreach (var c in s.Cells)
        {
            var h = new Hex(c.Q, c.R);
            if (!b.InBounds(h)) continue;
            if (b.Cells.TryGetValue(h, out var locked))
            {
                if (locked.Locked && locked.Kind == c.Kind) b.Cells[h] = locked with { Links = c.Links };
                continue;
            }
            b.Cells[h] = new Cell(c.Kind, c.Rot, c.Index, Links: c.Links);
        }
    }
}
