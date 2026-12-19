using System.Text.Json;
using System.Text.Json.Serialization;

namespace Demux;

public sealed class SavedCell
{
    public int Q { get; set; }
    public int R { get; set; }
    public CellKind Kind { get; set; }
    public int Rot { get; set; }
    public int Index { get; set; }
    public int Links { get; set; }
    public string? Chip { get; set; }   // a chip part: its definition's Id in SaveData.ChipDefs

    public static SavedCell From(Hex h, Cell c) =>
        new() { Q = h.Q, R = h.R, Kind = c.Kind, Rot = c.Rot, Index = c.Index, Links = c.Links, Chip = c.Chip?.Id };
}

/// <summary>A named blueprint, its cells at offsets from (0, 0).</summary>
public sealed class SavedBlueprint
{
    public string Name { get; set; } = "";
    public List<SavedCell> Cells { get; set; } = new();

    [JsonIgnore] public int GateCount => Cells.Count(c => c.Kind == CellKind.Gate);
    [JsonIgnore] public int ChipCount => Cells.Count(c => c.Kind == CellKind.Chip && c.Index == 0);
}

/// <summary>A sandbox board saved under a name: every cell, with chips by their definitions' Ids.</summary>
public sealed class NamedSave
{
    public string Name { get; set; } = "";
    public DateTime Saved { get; set; }
    public List<SavedCell> Cells { get; set; } = new();

    [JsonIgnore] public int GateCount => Cells.Count(c => c.Kind == CellKind.Gate);
    [JsonIgnore] public int ChipCount => Cells.Count(c => c.Kind == CellKind.Chip && c.Index == 0);
}

public sealed class LevelSave
{
    public List<SavedCell> Cells { get; set; } = new();
    public bool Solved { get; set; }
    public int Best { get; set; }      // fewest gates in a passing circuit, 0 = none yet
}

/// <summary>Progress and boards, kept in %LOCALAPPDATA%\DemuxGame\save.json (or DEMUX_SAVE_PATH).</summary>
public sealed class SaveData
{
    public Dictionary<string, LevelSave> Levels { get; set; } = new();
    public string Current { get; set; } = "";
    public List<SavedBlueprint> Blueprints { get; set; } = new();
    public List<string> Chips { get; set; } = new();          // the chips menu, as Ids into ChipDefs
    public List<ChipDef> ChipDefs { get; set; } = new();      // every chip a board, blueprint, save or the menu uses
    public List<NamedSave> SandboxSaves { get; set; } = new();

    static string FilePath => Environment.GetEnvironmentVariable("DEMUX_SAVE_PATH") is { Length: > 0 } p
        ? p
        : DefaultPath;

    static readonly string DefaultPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DemuxGame", "save.json");

    /// <summary>
    /// The game was called GATES and saved to %LOCALAPPDATA%\GatesGame. The first time DEMUX runs, that save is
    /// copied to DemuxGame (the old file is left where it was).
    /// </summary>
    static SaveData()
    {
        try
        {
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GatesGame", "save.json");
            if (!File.Exists(DefaultPath) && File.Exists(old))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DefaultPath)!);
                File.Copy(old, DefaultPath);
            }
        }
        catch { }
    }

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson()
    {
        // keep only the chip definitions something still uses
        var used = Levels.Values.SelectMany(l => l.Cells).Concat(Blueprints.SelectMany(b => b.Cells)).Concat(SandboxSaves.SelectMany(s => s.Cells))
            .Select(c => c.Chip).OfType<string>().Concat(Chips).ToHashSet();
        ChipDefs.RemoveAll(d => !used.Contains(d.Id));
        return JsonSerializer.Serialize(this, Options);
    }

    public static SaveData FromJson(string json) => JsonSerializer.Deserialize<SaveData>(json, Options) ?? new();

    public static SaveData Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return FromJson(File.ReadAllText(FilePath));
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

    // ------------------------------------------------------------------ chips and blueprints

    public ChipDef? Def(string? id) => id is null ? null : ChipDefs.Find(d => d.Id == id);

    /// <summary>Makes sure a chip definition is in <see cref="ChipDefs"/>.</summary>
    public void Register(ChipDef d)
    {
        if (!ChipDefs.Any(x => ReferenceEquals(x, d) || x.Id == d.Id)) ChipDefs.Add(d);
    }

    /// <summary>The chips menu, oldest first.</summary>
    public List<ChipDef> ChipMenu => Chips.Select(Def).OfType<ChipDef>().ToList();

    /// <summary>Adds a chip to the menu, replacing one with the same name.</summary>
    public bool AddChip(ChipDef d)
    {
        Register(d);
        int existing = ChipMenu.FindIndex(c => c.Name == d.Name);
        if (existing >= 0) Chips[Chips.IndexOf(ChipMenu[existing].Id)] = d.Id; else Chips.Add(d.Id);
        return existing >= 0;
    }

    SavedCell Save(Hex h, Cell c)
    {
        if (c.Chip is { } d) Register(d);
        return SavedCell.From(h, c);
    }

    /// <summary>The cell a saved one stands for; null for a chip part whose definition is missing.</summary>
    Cell? Load(SavedCell c)
    {
        var def = Def(c.Chip);
        if (c.Kind == CellKind.Chip && def is null) return null;
        return new Cell(c.Kind, c.Rot, c.Index, Links: c.Links, Chip: c.Kind == CellKind.Chip ? def : null);
    }

    public SavedBlueprint StoreBlueprint(Blueprint bp) =>
        new() { Name = bp.Name, Cells = bp.Cells.Select(kv => Save(kv.Key, kv.Value)).ToList() };

    public Blueprint LoadBlueprint(SavedBlueprint s)
    {
        var bp = new Blueprint { Name = s.Name };
        foreach (var c in s.Cells)
            if (Load(c) is { } cell) bp.Cells[new Hex(c.Q, c.R)] = cell;
        return bp;
    }

    /// <summary>Adds a blueprint, replacing one with the same name. Returns whether it replaced one.</summary>
    public bool AddBlueprint(Blueprint bp)
    {
        var saved = StoreBlueprint(bp);
        int existing = Blueprints.FindIndex(b => b.Name == bp.Name);
        if (existing >= 0) Blueprints[existing] = saved; else Blueprints.Add(saved);
        return existing >= 0;
    }

    // ------------------------------------------------------------------ boards

    /// <summary>Saves a sandbox board under a name, replacing a save with the same name. Returns whether it replaced one.</summary>
    public bool AddSandboxSave(string name, Board b, DateTime when)
    {
        var entry = new NamedSave { Name = name, Saved = when, Cells = b.Cells.Select(kv => Save(kv.Key, kv.Value)).ToList() };
        int existing = SandboxSaves.FindIndex(s => s.Name == name);
        if (existing >= 0) SandboxSaves[existing] = entry; else SandboxSaves.Add(entry);
        return existing >= 0;
    }

    /// <summary>Replaces everything on a board with a named save's cells.</summary>
    public void LoadSandboxSave(NamedSave s, Board b)
    {
        b.Cells.Clear();
        foreach (var c in s.Cells)
            if (Load(c) is { } cell) b.Cells[new Hex(c.Q, c.R)] = cell;
    }

    /// <summary>Stores the board's cells. Locked terminals are stored only for their links: the rest comes from the level.</summary>
    public void Store(LevelSave s, Board b) => s.Cells = b.Cells.Select(kv => Save(kv.Key, kv.Value)).ToList();

    public void LoadInto(LevelSave s, Board b)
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
            if (Load(c) is { } cell) b.Cells[h] = cell;
        }
    }
}
