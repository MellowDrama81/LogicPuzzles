namespace Gate.Sim;

public enum NodeKind : byte { None, LevelInput, Gate, Or, Rom, Chip }

/// <summary>
/// A signal source: one of the level's input terminals, a gate's output, or a wired-OR net (a wire fed by several
/// sources, which is on when any of them is; see <see cref="Circuit.OrNets"/>).
/// </summary>
public readonly record struct Node(NodeKind Kind, int Index)
{
    public static readonly Node None = default;
    public bool IsNone => Kind == NodeKind.None;
    public static Node Gate(int i) => new(NodeKind.Gate, i);
    public static Node Input(int i) => new(NodeKind.LevelInput, i);
    public static Node Or(int i) => new(NodeKind.Or, i);
    public static Node Rom(int i) => new(NodeKind.Rom, i);
    /// <summary>A chip output, by its index in the circuit's table of chip outputs (see <see cref="ChipInst.OutBase"/>).</summary>
    public static Node Chip(int i) => new(NodeKind.Chip, i);
}

public enum BlockKind : byte { Rom, Screen }

/// <summary>
/// A memory block with a W x H grid of bits, both powers of two, addressed by row and column. Its pins are the row
/// address (log2 H bits, most significant first), then the column address (log2 W bits, most significant first).
/// <list type="bullet">
/// <item>ROM: read only. Its output Q is the bit at (row, column), one step after the address, like a gate. The
/// circuit can never change its contents, so it can't be used as memory.</item>
/// <item>Screen: write only. Two more pins, D then WE: on every step WE is 1, the pixel at (row, column) takes D.
/// It has no output, so the circuit can never read a pixel back, so it can't be used as memory either.</item>
/// </list>
/// Unwired pins read 0. Row 0 is the top row, column 0 the left column.
/// </summary>
public sealed class MemBlock
{
    public const int MaxLog = 6;   // 64 x 64
    public readonly BlockKind Kind;
    public readonly int LogW, LogH;
    public int W => 1 << LogW;
    public int H => 1 << LogH;
    /// <summary>ROM: its contents (row-major). Screen: which pixels are lit (simulation state).</summary>
    public readonly bool[] Bits;
    public readonly Node[] Drivers;
    /// <summary>ROM only: the bit last read.</summary>
    public bool Output;
    internal bool Next;

    public MemBlock(BlockKind kind, int logW, int logH, bool[]? bits = null)
    {
        Kind = kind;
        LogW = Math.Clamp(logW, 0, MaxLog);
        LogH = Math.Clamp(logH, 0, MaxLog);
        Bits = bits is not null && bits.Length == W * H ? bits : new bool[W * H];
        Drivers = new Node[PinCount];
    }

    public bool IsRom => Kind == BlockKind.Rom;
    public int PinCount => LogH + LogW + (IsRom ? 0 : 2);
    /// <summary>Screen pins: data and write enable.</summary>
    public int PinD => LogH + LogW;
    public int PinWE => LogH + LogW + 1;

    public string PinName(int pin) =>
        pin < LogH ? "R" + (LogH - 1 - pin) : pin < LogH + LogW ? "C" + (LogH + LogW - 1 - pin) : pin == PinD ? "D" : "WE";

    /// <summary>A copy with the same contents, cropped or padded with 0s to the new size (bit (r,c) stays put).</summary>
    public MemBlock Resized(int logW, int logH)
    {
        var b = new MemBlock(Kind, logW, logH);
        for (int r = 0; r < Math.Min(H, b.H); r++)
            for (int c = 0; c < Math.Min(W, b.W); c++)
                b.Bits[r * b.W + c] = Bits[r * W + c];
        return b;
    }

    /// <summary>A copy for simulating apart from this one: a screen's pixels are copied, a ROM's contents shared.</summary>
    public MemBlock CloneState()
    {
        var b = new MemBlock(Kind, LogW, LogH, IsRom ? Bits : (bool[])Bits.Clone()) { Output = Output };
        Array.Copy(Drivers, b.Drivers, Drivers.Length);
        return b;
    }

    /// <summary>Contents as one string per row of '0'/'1'.</summary>
    public string[] Rows() =>
        Enumerable.Range(0, H).Select(r => new string(Enumerable.Range(0, W).Select(c => Bits[r * W + c] ? '1' : '0').ToArray())).ToArray();

    /// <summary>Sets the contents from rows of '0'/'1' (missing cells are 0).</summary>
    public void SetRows(IReadOnlyList<string>? rows)
    {
        Array.Clear(Bits);
        if (rows is null) return;
        for (int r = 0; r < H && r < rows.Count; r++)
            for (int c = 0; c < W && c < rows[r].Length; c++)
                Bits[r * W + c] = rows[r][c] == '1';
    }
}

/// <summary>
/// One cell of the board. Six inputs: A, B select which of W, X, Y, Z is passed to the output:
/// A=0 B=0 -> W,  A=0 B=1 -> X,  A=1 B=0 -> Y,  A=1 B=1 -> Z.
/// An unwired input uses its fixed value (toggled by the player).
/// </summary>
public sealed class GateCell
{
    public const int A = 0, B = 1, W = 2, X = 3, Y = 4, Z = 5, PinCount = 6;

    public readonly Node[] Drivers = new Node[PinCount];
    public readonly bool[] Fixed = new bool[PinCount];
    public bool Output;
    /// <summary>Which of W..Z (0..3) was selected on the last step.</summary>
    public int Selected;
}

/// <summary>
/// The board. Simulation is synchronous: every step, all gates compute their next output from the
/// current values, then all outputs update at once (one unit of delay per gate). Feedback loops
/// are allowed, which makes latches and flip-flops possible.
/// </summary>
public sealed class Circuit
{
    public readonly int Cols, Rows;
    /// <summary>Gate slots. Starts at cols x rows; levels without a gate limit grow it (<see cref="EnsureGateCount"/>).</summary>
    public GateCell[] Gates { get; private set; }
    public bool[] Inputs { get; private set; }
    public Node[] OutputDrivers { get; private set; }
    bool[] _next;
    /// <summary>
    /// Wired-OR nets: wires fed by several sources (gate outputs and level inputs). A pin on one reads the OR of
    /// them, with no delay of its own. Set by the board when it works out the wiring.
    /// </summary>
    public IReadOnlyList<Node[]> OrNets => _orNets;
    Node[][] _orNets = [];
    /// <summary>ROMs and screens on the board (a ROM's output is <see cref="Node.Rom"/> of its index). Set by the board.</summary>
    public MemBlock[] Blocks { get; private set; } = [];
    public void SetBlocks(IEnumerable<MemBlock> blocks) => Blocks = blocks.ToArray();
    /// <summary>Packaged chips on the board. Set by the board.</summary>
    public ChipInst[] Chips { get; private set; } = [];
    (int Chip, int Out)[] _chipOuts = [];

    public void SetChips(IEnumerable<ChipInst> chips)
    {
        Chips = chips.ToArray();
        var outs = new List<(int, int)>();
        for (int i = 0; i < Chips.Length; i++)
        {
            Chips[i].OutBase = outs.Count;
            for (int k = 0; k < Chips[i].Def.Outputs.Count; k++) outs.Add((i, k));
        }
        _chipOuts = outs.ToArray();
    }

    /// <summary>The chip and output a <see cref="Node.Chip"/> index stands for.</summary>
    public (int Chip, int Out) ChipOutput(int i) => _chipOuts[i];

    bool ChipValue(int i)
    {
        var (ci, k) = _chipOuts[i];
        return Inner(Chips[ci], Chips[ci].Def.OutNodes[k]);
    }

    /// <summary>A node inside a chip: one of its inputs (read from the circuit around it), gates or wired-OR nets.</summary>
    bool Inner(ChipInst chip, Node n)
    {
        switch (n.Kind)
        {
            case NodeKind.LevelInput: return Value(chip.InDrivers[n.Index]);
            case NodeKind.Gate: return chip.State[n.Index];
            case NodeKind.Or:
                foreach (var m in chip.Def.OrNodes[n.Index])
                    if (Inner(chip, m)) return true;
                return false;
            default: return false;
        }
    }

    bool InnerPin(ChipInst chip, int g, int p)
    {
        var d = chip.Def.Drv[g][p];
        return d.IsNone ? chip.Def.FixedPin(g, p) : Inner(chip, d);
    }
    public void SetOrNets(IEnumerable<Node[]> nets) => _orNets = nets.ToArray();
    /// <summary>
    /// Indices of the gates that take part in the simulation. Every gate by default; a board where gates are
    /// placed sets it to just the placed ones (<see cref="SetActive"/>), so idle slots cost nothing.
    /// </summary>
    int[] _active;
    bool _allActive = true;
    public ReadOnlySpan<int> Active => _active;
    public Circuit(int cols, int rows, int inputCount, int outputCount)
    {
        Cols = cols;
        Rows = rows;
        Gates = new GateCell[cols * rows];
        for (int i = 0; i < Gates.Length; i++) Gates[i] = new GateCell();
        Inputs = new bool[inputCount];
        OutputDrivers = new Node[outputCount];
        _next = new bool[Gates.Length];
        _active = Enumerable.Range(0, Gates.Length).ToArray();
    }

    /// <summary>Adds gate slots (all unwired, fixed values 0) until there are at least <paramref name="count"/>.</summary>
    public void EnsureGateCount(int count)
    {
        if (count <= Gates.Length) return;
        int old = Gates.Length;
        var gates = Gates;
        Array.Resize(ref gates, count);
        for (int i = old; i < count; i++) gates[i] = new GateCell();
        Gates = gates;
        _next = new bool[count];
        if (_allActive) _active = Enumerable.Range(0, count).ToArray();
    }

    /// <summary>Adds level inputs and outputs (off, unwired) until there are at least this many.</summary>
    public void EnsureTerminalCount(int inputs, int outputs)
    {
        if (inputs > Inputs.Length) { var a = Inputs; Array.Resize(ref a, inputs); Inputs = a; }
        if (outputs > OutputDrivers.Length) { var a = OutputDrivers; Array.Resize(ref a, outputs); OutputDrivers = a; }
    }

    /// <summary>Simulates only these gates from now on. Gates left out keep their output at 0.</summary>
    public void SetActive(IEnumerable<int> gates)
    {
        _active = gates.ToArray();
        _allActive = false;
        var active = new HashSet<int>(_active);
        for (int i = 0; i < Gates.Length; i++)
            if (!active.Contains(i)) Gates[i].Output = false;
    }

    public bool Value(Node n) => n.Kind switch
    {
        NodeKind.LevelInput => Inputs[n.Index],
        NodeKind.Gate => Gates[n.Index].Output,
        NodeKind.Or => OrValue(n.Index),
        NodeKind.Rom => Blocks[n.Index].Output,
        NodeKind.Chip => ChipValue(n.Index),
        _ => false,
    };

    bool OrValue(int net)
    {
        foreach (var d in _orNets[net])
            if (Value(d)) return true;
        return false;
    }

    public bool PinValue(int gate, int pin)
    {
        var g = Gates[gate];
        var d = g.Drivers[pin];
        return d.IsNone ? g.Fixed[pin] : Value(d);
    }

    public bool OutputValue(int o) => Value(OutputDrivers[o]);

    public static int SelectIndex(bool a, bool b) => (a ? 2 : 0) | (b ? 1 : 0);

    /// <summary>The cell a block's address pins point at (row * W + column).</summary>
    public int Address(MemBlock b)
    {
        int row = 0, col = 0;
        for (int k = 0; k < b.LogH; k++) row = (row << 1) | (Value(b.Drivers[k]) ? 1 : 0);
        for (int k = 0; k < b.LogW; k++) col = (col << 1) | (Value(b.Drivers[b.LogH + k]) ? 1 : 0);
        return row * b.W + col;
    }

    /// <summary>
    /// Advances one tick. Returns true if anything changed: a gate or ROM output, or a screen pixel. Every gate and
    /// ROM reads the values from before the tick; a screen writes its pixel from them too.
    /// </summary>
    public bool Step()
    {
        foreach (int i in _active)
        {
            int sel = SelectIndex(PinValue(i, GateCell.A), PinValue(i, GateCell.B));
            Gates[i].Selected = sel;
            _next[i] = PinValue(i, GateCell.W + sel);
        }
        foreach (var chip in Chips)
            for (int g = 0; g < chip.State.Length; g++)
            {
                int sel = SelectIndex(InnerPin(chip, g, GateCell.A), InnerPin(chip, g, GateCell.B));
                chip.Next[g] = InnerPin(chip, g, GateCell.W + sel);
            }
        bool changed = false;
        foreach (var b in Blocks)
        {
            if (b.IsRom) { b.Next = b.Bits[Address(b)]; continue; }
            if (!Value(b.Drivers[b.PinWE])) continue;
            int a = Address(b);
            bool d = Value(b.Drivers[b.PinD]);
            if (b.Bits[a] != d) { b.Bits[a] = d; changed = true; }
        }
        foreach (int i in _active)
        {
            if (Gates[i].Output != _next[i]) changed = true;
            Gates[i].Output = _next[i];
        }
        foreach (var b in Blocks)
        {
            if (!b.IsRom) continue;
            if (b.Output != b.Next) changed = true;
            b.Output = b.Next;
        }
        foreach (var chip in Chips)
            for (int g = 0; g < chip.State.Length; g++)
            {
                if (chip.State[g] != chip.Next[g]) changed = true;
                chip.State[g] = chip.Next[g];
            }
        return changed;
    }

    /// <summary>Steps until nothing changes. Returns false if still changing after maxSteps (oscillation).</summary>
    public bool Settle(int maxSteps)
    {
        for (int i = 0; i < maxSteps; i++)
            if (!Step()) return true;
        return false;
    }

    public void ResetState()
    {
        foreach (var g in Gates) g.Output = false;
        foreach (var b in Blocks)
            if (b.IsRom) b.Output = false;
            else Array.Clear(b.Bits);
        foreach (var chip in Chips) Array.Clear(chip.State);
        foreach (int i in _active)
            Gates[i].Selected = SelectIndex(PinValue(i, GateCell.A), PinValue(i, GateCell.B));
    }

    public Circuit Clone()
    {
        var c = new Circuit(Cols, Rows, Inputs.Length, OutputDrivers.Length);
        c.EnsureGateCount(Gates.Length);
        c.EnsureTerminalCount(Inputs.Length, OutputDrivers.Length);
        if (!_allActive) { c._active = (int[])_active.Clone(); c._allActive = false; }
        for (int i = 0; i < Gates.Length; i++)
        {
            Array.Copy(Gates[i].Drivers, c.Gates[i].Drivers, GateCell.PinCount);
            Array.Copy(Gates[i].Fixed, c.Gates[i].Fixed, GateCell.PinCount);
            c.Gates[i].Output = Gates[i].Output;
        }
        Array.Copy(Inputs, c.Inputs, Inputs.Length);
        Array.Copy(OutputDrivers, c.OutputDrivers, OutputDrivers.Length);
        c._orNets = _orNets;   // never changed in place, only replaced
        c.Blocks = Blocks.Select(b => b.CloneState()).ToArray();
        c.Chips = Chips.Select(ch => ch.CloneState()).ToArray();
        c._chipOuts = _chipOuts;   // never changed in place, only replaced
        return c;
    }

    public bool HasFanout(Node n)
    {
        // feeding a wired-OR net counts if the net goes somewhere
        for (int k = 0; k < _orNets.Length; k++)
            if (Array.IndexOf(_orNets[k], n) >= 0 && HasFanout(Node.Or(k))) return true;
        foreach (int i in _active)
            foreach (var d in Gates[i].Drivers)
                if (d == n) return true;
        foreach (var d in OutputDrivers)
            if (d == n) return true;
        foreach (var b in Blocks)
            foreach (var d in b.Drivers)
                if (d == n) return true;
        foreach (var chip in Chips)
            foreach (var d in chip.InDrivers)
                if (d == n) return true;
        return false;
    }

    public bool HasAnyInputWire(int gate)
    {
        foreach (var d in Gates[gate].Drivers)
            if (!d.IsNone) return true;
        return false;
    }

    /// <summary>A gate counts as used when its output goes somewhere.</summary>
    public bool IsUsed(int gate) => HasFanout(Node.Gate(gate));

    public int UsedCount()
    {
        int n = 0;
        foreach (int i in _active)
            if (IsUsed(i)) n++;
        return n;
    }

    public void DisconnectAllFrom(Node n)
    {
        foreach (var g in Gates)
            for (int p = 0; p < GateCell.PinCount; p++)
                if (g.Drivers[p] == n) g.Drivers[p] = Node.None;
        for (int o = 0; o < OutputDrivers.Length; o++)
            if (OutputDrivers[o] == n) OutputDrivers[o] = Node.None;
    }

    public void ClearGate(int gate)
    {
        var g = Gates[gate];
        Array.Clear(g.Drivers);
        Array.Clear(g.Fixed);
        DisconnectAllFrom(Node.Gate(gate));
    }

    public void ClearAll()
    {
        foreach (var g in Gates)
        {
            Array.Clear(g.Drivers);
            Array.Clear(g.Fixed);
            g.Output = false;
        }
        Array.Clear(OutputDrivers);
        _orNets = [];
        Blocks = [];
        Chips = [];
        _chipOuts = [];
    }
}
