using System.Text.Json.Serialization;

namespace Gate.Sim;

/// <summary>
/// A packaged chip: a circuit built in the sandbox and saved as one part, with its input terminals as input pins
/// and its output terminals as output pins. It is kept as a flat netlist: chips packaged from other chips have
/// their gates copied in, so a chip only ever holds gates. Inside a chip every gate takes one step, exactly as it
/// did on the board, so a chip behaves the same as the circuit it was made from.
///
/// References inside a chip are strings: "i3" is the chip's input 3, "g5" its gate 5, "w2" its wired-OR net 2;
/// null means unwired (a gate pin then uses its fixed value).
/// </summary>
public sealed class ChipDef
{
    public string Name { get; set; } = "";
    public List<string> Inputs { get; set; } = new();
    public List<string> Outputs { get; set; } = new();
    /// <summary>Per gate, bit p set = fixed value of pin p is 1.</summary>
    public List<int> Fixed { get; set; } = new();
    /// <summary>Per gate, per pin (A B W X Y Z): what drives it.</summary>
    public List<List<string?>> Drivers { get; set; } = new();
    /// <summary>Wired-OR nets: each is on when any of its members is.</summary>
    public List<List<string>> Ors { get; set; } = new();
    /// <summary>What drives each output.</summary>
    public List<string?> Outs { get; set; } = new();

    [JsonIgnore] public int GateCount => Fixed.Count;

    // the netlist as nodes: LevelInput = a chip input, Gate = a chip gate, Or = a chip wired-OR net
    Node[][]? _drv;
    Node[][] _ors = [];
    Node[] _outs = [];

    [JsonIgnore] internal Node[][] Drv { get { Prepare(); return _drv!; } }
    [JsonIgnore] internal Node[][] OrNodes { get { Prepare(); return _ors; } }
    [JsonIgnore] internal Node[] OutNodes { get { Prepare(); return _outs; } }

    void Prepare()
    {
        if (_drv is not null) return;
        _drv = Enumerable.Range(0, GateCount).Select(g => Enumerable.Range(0, GateCell.PinCount)
            .Select(p => g < Drivers.Count && p < Drivers[g].Count ? Parse(Drivers[g][p]) : Node.None).ToArray()).ToArray();
        _ors = Ors.Select(o => o.Select(Parse).ToArray()).ToArray();
        _outs = Enumerable.Range(0, Outputs.Count).Select(k => k < Outs.Count ? Parse(Outs[k]) : Node.None).ToArray();
    }

    /// <summary>A reference, or None if it is malformed or points past the chip's parts.</summary>
    Node Parse(string? s)
    {
        if (s is not { Length: >= 2 } || !int.TryParse(s.AsSpan(1), out int i) || i < 0) return Node.None;
        return s[0] switch
        {
            'i' when i < Inputs.Count => Node.Input(i),
            'g' when i < GateCount => Node.Gate(i),
            'w' when i < Ors.Count => Node.Or(i),
            _ => Node.None,
        };
    }

    public static string? Ref(Node n) => n.Kind switch
    {
        NodeKind.LevelInput => "i" + n.Index,
        NodeKind.Gate => "g" + n.Index,
        NodeKind.Or => "w" + n.Index,
        _ => null,
    };

    internal bool FixedPin(int g, int p) => (Fixed[g] & (1 << p)) != 0;
}

/// <summary>A chip placed on a board: its definition, what drives each input pin, and its gates' outputs.</summary>
public sealed class ChipInst
{
    public readonly ChipDef Def;
    /// <summary>What each input pin reads, in the circuit around the chip. Set by the board.</summary>
    public readonly Node[] InDrivers;
    public readonly bool[] State;
    internal readonly bool[] Next;
    /// <summary>Output k is <see cref="Node.Chip"/>(OutBase + k) in the circuit. Set by <see cref="Circuit.SetChips"/>.</summary>
    public int OutBase { get; internal set; }

    public ChipInst(ChipDef def)
    {
        Def = def;
        InDrivers = new Node[def.Inputs.Count];
        State = new bool[def.GateCount];
        Next = new bool[def.GateCount];
    }

    public ChipInst CloneState()
    {
        var c = new ChipInst(Def) { OutBase = OutBase };
        Array.Copy(InDrivers, c.InDrivers, InDrivers.Length);
        Array.Copy(State, c.State, State.Length);
        return c;
    }
}
