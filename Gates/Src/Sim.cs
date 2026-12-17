namespace Gates;

/// <summary>A circuit as nets: each gate lists the net on each of its six pins (see <see cref="GatePins"/>).</summary>
public sealed class Netlist
{
    public int NetCount;
    public List<int[]> Gates = new();
    public int[] InputNets = [];
    public int[] OutputNets = [];   // -1 when an output isn't connected to anything
    public List<(int Net, int HalfPeriod)> Clocks = new();
}

/// <summary>
/// Steps a netlist. Every gate takes one step: its outputs this step come from its inputs last step.
/// A net is on when any of its drivers (gate outputs that are on, inputs that are on, clocks that are on) is:
/// wired-OR. Clocks count steps from the last reset.
/// </summary>
public sealed class Simulator
{
    public readonly Netlist Net;
    public bool[] GateOut;      // gate g's output o (0..3) at g * 4 + o
    public bool[] NetVal;
    public long Tick;           // steps since the last reset

    public bool ClockOn(int halfPeriod) => Tick / halfPeriod % 2 == 1;

    public Simulator(Netlist net)
    {
        Net = net;
        GateOut = new bool[net.Gates.Count * 4];
        NetVal = new bool[net.NetCount];
        Reset();
    }

    /// <summary>Every gate starts with inputs 0, so its "not A and not B" output is on.</summary>
    public void Reset()
    {
        Array.Clear(GateOut);
        for (int g = 0; g < Net.Gates.Count; g++) GateOut[g * 4] = true;
        Array.Clear(NetVal);
        Tick = 0;
    }

    void Drive(bool[] inputs)
    {
        Array.Clear(NetVal);
        for (int i = 0; i < Net.InputNets.Length; i++)
            if (i < inputs.Length && inputs[i] && Net.InputNets[i] >= 0) NetVal[Net.InputNets[i]] = true;
        foreach (var (net, half) in Net.Clocks)
            if (ClockOn(half)) NetVal[net] = true;
        for (int g = 0; g < Net.Gates.Count; g++)
            for (int o = 0; o < 4; o++)
                if (GateOut[g * 4 + o]) NetVal[Net.Gates[g][2 + o]] = true;
    }

    /// <summary>One step. Returns whether any gate output or clock changed.</summary>
    public bool Step(bool[] inputs)
    {
        Drive(inputs);
        bool changed = false;
        for (int g = 0; g < Net.Gates.Count; g++)
        {
            var pins = Net.Gates[g];
            int sel = GatePins.Selected(NetVal[pins[GatePins.A]], NetVal[pins[GatePins.B]]);
            for (int o = 0; o < 4; o++)
            {
                bool v = o == sel;
                if (GateOut[g * 4 + o] != v) { GateOut[g * 4 + o] = v; changed = true; }
            }
        }
        foreach (var (_, half) in Net.Clocks)
            if ((Tick + 1) % half == 0) changed = true;   // this clock flips as the step ends
        Tick++;
        Drive(inputs);
        return changed;
    }

    /// <summary>Steps until nothing changes. Returns false if it is still changing after maxSteps.</summary>
    public bool Settle(bool[] inputs, int maxSteps = 1000)
    {
        for (int i = 0; i < maxSteps; i++)
            if (!Step(inputs)) return true;
        return false;
    }

    public bool Output(int i) => Net.OutputNets[i] >= 0 && NetVal[Net.OutputNets[i]];

    public bool[] Outputs() => Enumerable.Range(0, Net.OutputNets.Length).Select(Output).ToArray();
}

public enum RowResult { NotRun, Pass, Fail, Unstable }

public static class Verifier
{
    /// <summary>
    /// Runs a level's test rows. Each row's inputs are held until the circuit settles. In a combinational
    /// level every row starts from reset; in a sequential one the rows run in order and the state carries over.
    /// </summary>
    public static RowResult[] Run(Netlist net, Level level, out int failures)
    {
        var sim = new Simulator(net);
        var results = new RowResult[level.Tests.Count];
        failures = 0;
        for (int r = 0; r < level.Tests.Count; r++)
        {
            var t = level.Tests[r];
            if (!level.Sequential) sim.Reset();
            if (!sim.Settle(t.In)) results[r] = RowResult.Unstable;
            else results[r] = sim.Outputs().SequenceEqual(t.Out) ? RowResult.Pass : RowResult.Fail;
            if (results[r] != RowResult.Pass) failures++;
        }
        return results;
    }
}
