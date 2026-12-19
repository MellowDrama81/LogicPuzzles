using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mux.Sim;

/// <summary>A ROM or screen placed by the player: its kind ("rom" or "screen"), size, box top-left world cell and a ROM's contents.</summary>
public sealed class BlockDto
{
    public string Kind { get; set; } = "rom";
    public int W { get; set; }
    public int H { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    /// <summary>A ROM's contents, one '0'/'1' string per row (top row first). Null for a screen.</summary>
    public List<string>? Bits { get; set; }
}

/// <summary>A packaged chip on a board: its definition and its box's top-left world cell.</summary>
public sealed class ChipPlacement
{
    public ChipDef Def { get; set; } = new();
    public int X { get; set; }
    public int Y { get; set; }
}

/// <summary>
/// A clock's rate: it stays off, then on, for <see cref="HalfPeriod"/> steps each, counting steps from the last reset.
/// </summary>
public static class ClockRate
{
    public const int Count = 7, Default = 4;
    public static int HalfPeriod(int rate) => 1 << Math.Clamp(rate, 0, Count - 1);
    public static int Period(int rate) => 2 * HalfPeriod(rate);
    public static bool On(int rate, long step) => step / HalfPeriod(rate) % 2 == 1;
}

/// <summary>Wiring of one circuit, used for saving and for undo.</summary>
public sealed class CircuitDto
{
    public int Cols { get; set; }
    public int Rows { get; set; }
    /// <summary>Per gate, bit p set = fixed value of pin p is 1. Gates past the end of the list are all 0.</summary>
    public List<int> Fixed { get; set; } = new();
    /// <summary>
    /// Per gate, per pin: "g12" (gate output), "i3" (level input) or null. Left out (null) when the wiring is
    /// derived from <see cref="Tiles"/> instead.
    /// </summary>
    public List<List<string?>>? Drivers { get; set; }
    public List<string?>? Outputs { get; set; }
    /// <summary>Tile wiring (one char per tile), when the board uses tile wiring. Drivers are then derived from it.</summary>
    public string? Tiles { get; set; }
    /// <summary>Gate positions on the cell grid as [x0, y0, x1, y1, ...], -1 for gates not placed.</summary>
    public List<int>? GatePos { get; set; }
    /// <summary>
    /// On a board where the player places terminals: each input's and output's pin cell in world coordinates as
    /// [x0, y0, x1, y1, ...], null pairs for terminals not on the board. Null (absent) on other boards.
    /// </summary>
    public List<int?>? TermIn { get; set; }
    public List<int?>? TermOut { get; set; }
    /// <summary>Sandbox 8-segment displays: box top-left world cells as [x0, y0, ...], null pairs for removed ones.</summary>
    public List<int?>? Displays { get; set; }
    /// <summary>The player's ROMs and screens (a puzzle's locked ones come from the level). Null when there are none.</summary>
    public List<BlockDto>? Blocks { get; set; }
    /// <summary>Packaged chips on a sandbox board, each with its own copy of its definition. Null when there are none.</summary>
    public List<ChipPlacement>? Chips { get; set; }
    /// <summary>For an infinite board: the world cell at the top-left of <see cref="Tiles"/>, and its size.</summary>
    public int TilesX { get; set; }
    public int TilesY { get; set; }
    public int TilesW { get; set; }
    public int TilesH { get; set; }
    /// <summary>Sandbox input sequence: one string per row, one '0'/'1' per input. Null when there is none.</summary>
    public List<string>? Seq { get; set; }
    /// <summary>The sequence resets the circuit before every row (null = keeps state, like a sequential level).</summary>
    public bool? SeqReset { get; set; }
    /// <summary>
    /// Sandbox clocks: per input slot, 0 for a plain input or 1 + its rate (see <see cref="ClockRate"/>) for a clock,
    /// which sets itself. Null when there are none.
    /// </summary>
    public List<int>? Clocks { get; set; }
    /// <summary>Sandbox push buttons: the input slots that are buttons (1 only while the mouse holds them down). Null when there are none.</summary>
    public List<int>? Buttons { get; set; }
    public static CircuitDto From(Circuit c)
    {
        var dto = new CircuitDto { Cols = c.Cols, Rows = c.Rows, Drivers = new(), Outputs = new() };
        foreach (var g in c.Gates)
        {
            int mask = 0;
            for (int p = 0; p < GateCell.PinCount; p++)
                if (g.Fixed[p]) mask |= 1 << p;
            dto.Fixed.Add(mask);
            dto.Drivers.Add(g.Drivers.Select(Encode).ToList());
        }
        dto.Outputs = c.OutputDrivers.Select(Encode).ToList();
        return dto;
    }

    /// <summary>
    /// For a cell-based save: drops the driver lists (the cells define the wiring) and the trailing gates that
    /// have no fixed values or position, which is most of them on a big board.
    /// </summary>
    public CircuitDto Compact()
    {
        Drivers = null;
        Outputs = null;
        int n = Fixed.Count;
        while (n > 0 && Fixed[n - 1] == 0) n--;
        Fixed.RemoveRange(n, Fixed.Count - n);
        if (GatePos is { } pos)
        {
            int m = pos.Count;
            while (m >= 2 && pos[m - 2] < 0) m -= 2;
            pos.RemoveRange(m, pos.Count - m);
        }
        foreach (var term in new[] { TermIn, TermOut, Displays })
        {
            if (term is null) continue;
            int m = term.Count;
            while (m >= 2 && term[m - 2] is null) m -= 2;
            term.RemoveRange(m, term.Count - m);
        }
        if (Displays is { Count: 0 }) Displays = null;
        return this;
    }

    /// <summary>
    /// Copies this circuit's fixed values, and its drivers if it has them, into the circuit. Returns false if the
    /// shapes do not match.
    /// </summary>
    public bool ApplyTo(Circuit c)
    {
        // a save with driver lists must match the circuit's shape; a cell-based one only needs enough gate slots
        if ((Drivers is not null && (Cols != c.Cols || Rows != c.Rows)) || Fixed.Count > c.Gates.Length ||
            (Drivers is not null && Drivers.Count != c.Gates.Length) ||
            (Outputs is not null && Outputs.Count > c.OutputDrivers.Length))
            return false;

        c.ClearAll();
        for (int i = 0; i < c.Gates.Length; i++)
        {
            var g = c.Gates[i];
            int mask = i < Fixed.Count ? Fixed[i] : 0;
            for (int p = 0; p < GateCell.PinCount; p++)
            {
                g.Fixed[p] = (mask & (1 << p)) != 0;
                g.Drivers[p] = Drivers is not null && p < Drivers[i].Count ? Decode(Drivers[i][p], c) : Node.None;
            }
        }
        if (Outputs is not null)
            for (int o = 0; o < Outputs.Count; o++)
                c.OutputDrivers[o] = Decode(Outputs[o], c);
        return true;
    }

    static string? Encode(Node n) => n.Kind switch
    {
        NodeKind.Gate => "g" + n.Index,
        NodeKind.LevelInput => "i" + n.Index,
        _ => null,
    };

    static Node Decode(string? s, Circuit c)
    {
        if (string.IsNullOrEmpty(s) || s.Length < 2 || !int.TryParse(s.AsSpan(1), out int idx) || idx < 0) return Node.None;
        if (s[0] == 'g' && idx < c.Gates.Length) return Node.Gate(idx);
        if (s[0] == 'i' && idx < c.Inputs.Length) return Node.Input(idx);
        return Node.None;
    }
}

public sealed class SaveData
{
    public Dictionary<string, int> Best { get; set; } = new();
    public Dictionary<string, CircuitDto> Circuits { get; set; } = new();
    public string? LastLevel { get; set; }
    /// <summary>
    /// Board layout version: 0 = gates were 3x3 (saves from before the change), 2 = 5x5 gates. Older saves are
    /// converted when loaded (see LayoutConvert).
    /// </summary>
    public int Layout { get; set; }
    public const int CurrentLayout = 2;    /// <summary>Saved blueprints, shared by every level.</summary>
    public List<Blueprint> Blueprints { get; set; } = new();
    /// <summary>Sandbox boards the player saved under a name, newest last.</summary>
    public List<NamedCircuit> SandboxSaves { get; set; } = new();
    /// <summary>Packaged chips the player made in the sandbox, to place from the chips menu.</summary>
    public List<ChipDef> Chips { get; set; } = new();
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>%LOCALAPPDATA%\MuxGame\save.json, or the path in MUX_SAVE_PATH if set.</summary>
    public static string FilePath =>
        Environment.GetEnvironmentVariable("MUX_SAVE_PATH") is { Length: > 0 } custom
            ? custom
            : DefaultPath;

    static readonly string DefaultPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MuxGame", "save.json");

    /// <summary>
    /// The game was called GATE and saved to %LOCALAPPDATA%\GateGame. The first time MUX runs, that save is copied
    /// to MuxGame (the old file is left where it was).
    /// </summary>
    static SaveData()
    {
        try
        {
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GateGame", "save.json");
            if (!File.Exists(DefaultPath) && File.Exists(old))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DefaultPath)!);
                File.Copy(old, DefaultPath);
            }
        }
        catch { }
    }

    public static SaveData Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<SaveData>(File.ReadAllText(FilePath), Options) ?? new SaveData { Layout = CurrentLayout };
        }
        catch (Exception e)
        {
            Console.WriteLine($"Could not read save file: {e.Message}");
        }
        return new SaveData { Layout = CurrentLayout };
    }

    public void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception e)
        {
            Console.WriteLine($"Could not write save file: {e.Message}");
        }
    }
}

/// <summary>A whole sandbox board saved under a name.</summary>
public sealed class NamedCircuit
{
    public string Name { get; set; } = "";
    public DateTime Saved { get; set; }
    public CircuitDto Circuit { get; set; } = new();

    [JsonIgnore] public int GateCount
    {
        get
        {
            var pos = Circuit.GatePos;
            if (pos is null) return 0;
            int n = 0;
            for (int i = 0; i + 1 < pos.Count; i += 2) if (pos[i] >= 0) n++;
            return n;
        }
    }
}

/// <summary>
/// A piece of circuit that can be pasted: a rectangle of cells plus the gates inside it, with their fixed pin
/// values. Used for the clipboard and for saved blueprints. Inputs and outputs are not part of it.
/// </summary>
public sealed class Blueprint
{
    public string Name { get; set; } = "";
    public int W { get; set; }
    public int H { get; set; }
    /// <summary>One char per cell, row by row: '0' empty, '1' conductive, 'x' crossing.</summary>
    public string Cells { get; set; } = "";
    /// <summary>Per gate: body top-left x, y (relative to the blueprint), and its fixed-pin mask.</summary>
    public List<int> Gates { get; set; } = new();
    /// <summary>Packaged chips, box top-left relative to the blueprint. Null when there are none. Sandbox only.</summary>
    public List<ChipPlacement>? Chips { get; set; }

    [JsonIgnore] public int GateCount => Gates.Count / 3;
    [JsonIgnore] public int ChipCount => Chips?.Count ?? 0;
    [JsonIgnore] public bool IsEmpty => GateCount == 0 && ChipCount == 0 && !Cells.Any(ch => ch != '0');
}