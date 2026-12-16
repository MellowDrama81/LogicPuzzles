using System.Text.Json;

namespace Gate.Sim;

/// <summary>Wiring of one circuit, used for saving and for undo.</summary>
public sealed class CircuitDto
{
    public int Cols { get; set; }
    public int Rows { get; set; }
    /// <summary>Per gate, bit p set = fixed value of pin p is 1.</summary>
    public List<int> Fixed { get; set; } = new();
    /// <summary>Per gate, per pin: "g12" (gate output), "i3" (level input) or null.</summary>
    public List<List<string?>> Drivers { get; set; } = new();
    public List<string?> Outputs { get; set; } = new();
    /// <summary>Tile wiring (one char per tile), when the board uses tile wiring. Drivers are then derived from it.</summary>
    public string? Tiles { get; set; }
    /// <summary>Gate positions on the cell grid as [x0, y0, x1, y1, ...], -1 for gates not placed.</summary>
    public List<int>? GatePos { get; set; }
    /// <summary>For an infinite board: the world cell at the top-left of <see cref="Tiles"/>, and its size.</summary>
    public int TilesX { get; set; }
    public int TilesY { get; set; }
    public int TilesW { get; set; }
    public int TilesH { get; set; }

    public static CircuitDto From(Circuit c)
    {
        var dto = new CircuitDto { Cols = c.Cols, Rows = c.Rows };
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

    /// <summary>Copies this wiring into the circuit. Returns false if the shapes do not match.</summary>
    public bool ApplyTo(Circuit c)
    {
        if (Cols != c.Cols || Rows != c.Rows || Fixed.Count != c.Gates.Length || Drivers.Count != c.Gates.Length ||
            Outputs.Count != c.OutputDrivers.Length)
            return false;

        c.ClearAll();
        for (int i = 0; i < c.Gates.Length; i++)
        {
            var g = c.Gates[i];
            for (int p = 0; p < GateCell.PinCount; p++)
            {
                g.Fixed[p] = (Fixed[i] & (1 << p)) != 0;
                g.Drivers[p] = p < Drivers[i].Count ? Decode(Drivers[i][p], c) : Node.None;
            }
        }
        for (int o = 0; o < c.OutputDrivers.Length; o++)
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

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>%LOCALAPPDATA%\GateGame\save.json, or the path in GATE_SAVE_PATH if set.</summary>
    public static string FilePath =>
        Environment.GetEnvironmentVariable("GATE_SAVE_PATH") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GateGame", "save.json");

    public static SaveData Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<SaveData>(File.ReadAllText(FilePath), Options) ?? new SaveData();
        }
        catch (Exception e)
        {
            Console.WriteLine($"Could not read save file: {e.Message}");
        }
        return new SaveData();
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
