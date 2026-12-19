namespace Demux;

/// <summary>A circuit as nets: each gate lists the net on each of its six pins (see <see cref="GatePins"/>).</summary>
public sealed class Netlist
{
    public int NetCount;
    public List<int[]> Gates = new();
    public int[] InputNets = [];
    public int[] OutputNets = [];   // -1 when an output isn't connected to anything
    public List<(int Net, int HalfPeriod)> Clocks = new();

    /// <summary>How many things drive each net: inputs, clocks and gate outputs.</summary>
    public int[] DriverCounts()
    {
        var count = new int[NetCount];
        foreach (int n in InputNets) if (n >= 0) count[n]++;
        foreach (var (n, _) in Clocks) count[n]++;
        foreach (var pins in Gates)
            for (int o = 0; o < 4; o++) count[pins[2 + o]]++;   // pins 2..5 are the outputs 00, 01, 10, 11
        return count;
    }

    /// <summary>
    /// Short circuits: nets with more than one driver. Returns how many drivers are too many, summed over those
    /// nets (0 when there are none), so joining one more driver to a short raises it.
    /// </summary>
    public int Shorts() => DriverCounts().Sum(c => Math.Max(0, c - 1));
}

/// <summary>
/// Steps a netlist. Every gate takes one step: its outputs this step come from its inputs last step. A net is on
/// when its one driver (a gate output, an input or a clock) is. A net with several drivers is a short circuit: it
/// reads 0 whatever they do (the board refuses edits that make one). Clocks count steps from the last reset.
/// </summary>
public sealed class Simulator
{
    public readonly Netlist Net;
    public bool[] GateOut;      // gate g's output o (0..3) at g * 4 + o
    public bool[] NetVal;
    public long Tick;           // steps since the last reset
    /// <summary>Nets with more than one driver, which are never on.</summary>
    public readonly bool[] Shorted;

    public bool ClockOn(int halfPeriod) => Tick / halfPeriod % 2 == 1;

    public Simulator(Netlist net)
    {
        Net = net;
        GateOut = new bool[net.Gates.Count * 4];
        NetVal = new bool[net.NetCount];
        Shorted = net.DriverCounts().Select(c => c > 1).ToArray();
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
        for (int n = 0; n < NetVal.Length; n++)
            if (Shorted[n]) NetVal[n] = false;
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
    /// <summary>How long a row may take to settle before it counts as oscillating.</summary>
    public const int MaxSettleSteps = 1000;

    /// <summary>Whether a settled circuit's outputs are what a test row wants.</summary>
    public static RowResult Judge(Simulator sim, TestRow t) => sim.Outputs().SequenceEqual(t.Out) ? RowResult.Pass : RowResult.Fail;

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
            results[r] = sim.Settle(t.In, MaxSettleSteps) ? Judge(sim, t) : RowResult.Unstable;
            if (results[r] != RowResult.Pass) failures++;
        }
        return results;
    }
}
