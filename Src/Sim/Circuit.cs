namespace Gate.Sim;

public enum NodeKind : byte { None, LevelInput, Gate, Or }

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

    /// <summary>Advances one tick. Returns true if any gate output changed.</summary>
    public bool Step()
    {
        foreach (int i in _active)
        {
            int sel = SelectIndex(PinValue(i, GateCell.A), PinValue(i, GateCell.B));
            Gates[i].Selected = sel;
            _next[i] = PinValue(i, GateCell.W + sel);
        }
        bool changed = false;
        foreach (int i in _active)
        {
            if (Gates[i].Output != _next[i]) changed = true;
            Gates[i].Output = _next[i];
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
    }
}
