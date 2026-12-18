using System.Text.Json;

namespace Not;

/// <summary>A sandbox board saved under a name.</summary>
public sealed class Design
{
    public string Name { get; set; } = "";
    public List<SavedCube> Cubes { get; set; } = new();
}

/// <summary>
/// Named boards, one JSON file each, in folders beside the save file so they're easy to back up or pass on: sandbox
/// designs (whole boards) in "designs", and blueprints (pieces to paste in any level) in "blueprints". Names are kept
/// to letters, digits, spaces, '-' and '_', in capitals.
/// </summary>
public static class Designs
{
    public const int MaxName = 24;

    public static string DefaultFolder => Path.Combine(Path.GetDirectoryName(SaveData.FilePath)!, "designs");
    public static string BlueprintFolder => Path.Combine(Path.GetDirectoryName(SaveData.FilePath)!, "blueprints");

    /// <summary>Saves a clip as a blueprint (its cubes at their offsets). Returns an error, or null.</summary>
    public static string? SaveClip(string name, Clip clip, string? folder = null)
    {
        var b = new Board();
        foreach (var (p, c) in clip.At(new Int3(0, 0, 0), sandbox: true)) b.Cubes[p] = c;
        return Save(name, b, folder ?? BlueprintFolder);
    }

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Whether a character may be part of a design's name.</summary>
    public static bool NameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_';

    /// <summary>A name made safe for a file: allowed characters only, in capitals, trimmed, at most <see cref="MaxName"/> long.</summary>
    public static string Clean(string name)
    {
        var s = new string(name.Where(NameChar).Select(char.ToUpperInvariant).ToArray()).Trim();
        return s.Length > MaxName ? s[..MaxName].TrimEnd() : s;
    }

    static string PathOf(string name, string? folder) => Path.Combine(folder ?? DefaultFolder, Clean(name) + ".json");

    /// <summary>The saved designs' names, most recently saved first.</summary>
    public static List<string> List(string? folder = null)
    {
        var dir = folder ?? DefaultFolder;
        if (!Directory.Exists(dir)) return new();
        return new DirectoryInfo(dir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => Path.GetFileNameWithoutExtension(f.Name)).Where(n => Clean(n) == n && n.Length > 0).ToList();
    }

    public static bool Exists(string name, string? folder = null) => Clean(name).Length > 0 && File.Exists(PathOf(name, folder));

    /// <summary>Saves the board's cubes under the name, replacing a design of that name. Returns an error, or null.</summary>
    public static string? Save(string name, Board b, string? folder = null)
    {
        name = Clean(name);
        if (name.Length == 0) return "A design needs a name.";
        try
        {
            var file = PathOf(name, folder);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var level = new LevelSave();
            SaveData.Store(level, b, sandbox: true);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Design { Name = name, Cubes = level.Cubes }, Options));
            File.Move(tmp, file, overwrite: true);
            return null;
        }
        catch (Exception e)
        {
            return $"Couldn't save: {e.Message}";
        }
    }

    /// <summary>The design's cubes on a board of their own, or null if it can't be read.</summary>
    public static Board? Read(string name, string? folder = null)
    {
        try
        {
            var d = JsonSerializer.Deserialize<Design>(File.ReadAllText(PathOf(name, folder)), Options);
            if (d is null) return null;
            var b = new Board();
            SaveData.LoadInto(new LevelSave { Cubes = d.Cubes }, b, sandbox: true);
            return b;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The design as a clip, to paste anywhere, or null if it's empty or can't be read.</summary>
    public static Clip? ToClip(string name, string? folder = null)
    {
        if (Read(name, folder) is not { } b || b.Cubes.Count == 0) return null;
        var ps = b.Cubes.Keys.ToList();
        return Clip.Copy(b, new(ps.Min(p => p.X), ps.Min(p => p.Y), ps.Min(p => p.Z)), new(ps.Max(p => p.X), ps.Max(p => p.Y), ps.Max(p => p.Z)));
    }

    public static void Delete(string name, string? folder = null)
    {
        try { File.Delete(PathOf(name, folder)); }
        catch (Exception) { }
    }
}
