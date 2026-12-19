namespace Nand;

/// <summary>A circuit as nets: each gate lists the net on each of its three pins, A, B and OUT (see <see cref="GatePins"/>).</summary>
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
            count[pins[GatePins.Out]]++;
        return count;
    }

    /// <summary>
    /// Short circuits: nets with more than one driver. Returns how many drivers are too many, summed over those
    /// nets (0 when there are none), so joining one more driver to a short raises it.
    /// </summary>
    public int Shorts() => DriverCounts().Sum(c => Math.Max(0, c - 1));
}

/// <summary>
/// Steps a netlist. Every gate takes one step: its output this step comes from its inputs last step. A net is on
/// when its one driver (a gate output, an input or a clock) is. A net with several drivers is a short circuit: it
/// reads 0 whatever they do (the board refuses edits that make one). Clocks count steps from the last reset.
/// </summary>
public sealed class Simulator
{
    public readonly Netlist Net;
    public bool[] GateOut;      // each gate's output
    public bool[] NetVal;
    public long Tick;           // steps since the last reset
    /// <summary>Nets with more than one driver, which are never on.</summary>
    public readonly bool[] Shorted;

    public bool ClockOn(int halfPeriod) => Tick / halfPeriod % 2 == 1;

    public Simulator(Netlist net)
    {
        Net = net;
        GateOut = new bool[net.Gates.Count];
        NetVal = new bool[net.NetCount];
        Shorted = net.DriverCounts().Select(c => c > 1).ToArray();
        Reset();
    }

    /// <summary>
    /// Power on: every gate starts on, with every input off. Then the gates settle one at a time, each seeing
    /// the ones before it, so a loop that would flicker forever when they all switch at once (two gates holding
    /// each other, both on) falls one way or the other instead. Which way depends on the order of the gates, so a
    /// level never checks a memory before its inputs have set it. With <paramref name="reverse"/> they settle in
    /// the opposite order: the self-test runs both, to be sure no solution leans on luck.
    /// </summary>
    public void Reset(bool reverse = false)
    {
        Array.Fill(GateOut, true);
        Tick = 0;
        var none = Array.Empty<bool>();
        int n = Net.Gates.Count;
        for (int sweep = 0; sweep < 64; sweep++)
        {
            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                int g = reverse ? n - 1 - i : i;
                Drive(none);
                var pins = Net.Gates[g];
                bool v = GatePins.Nand(NetVal[pins[GatePins.A]], NetVal[pins[GatePins.B]]);
                if (GateOut[g] != v) { GateOut[g] = v; changed = true; }
            }
            if (!changed) break;   // a loop with an odd number of gates never settles; it runs from wherever it is
        }
        Drive(none);
    }

    void Drive(bool[] inputs)
    {
        Array.Clear(NetVal);
        for (int i = 0; i < Net.InputNets.Length; i++)
            if (i < inputs.Length && inputs[i] && Net.InputNets[i] >= 0) NetVal[Net.InputNets[i]] = true;
        foreach (var (net, half) in Net.Clocks)
            if (ClockOn(half)) NetVal[net] = true;
        for (int g = 0; g < Net.Gates.Count; g++)
            if (GateOut[g]) NetVal[Net.Gates[g][GatePins.Out]] = true;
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
            bool v = GatePins.Nand(NetVal[pins[GatePins.A]], NetVal[pins[GatePins.B]]);
            if (GateOut[g] != v) { GateOut[g] = v; changed = true; }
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
    public static RowResult Judge(Simulator sim, TestRow t)
    {
        for (int o = 0; o < t.Out.Length; o++)
            if (t.Checks(o) && sim.Output(o) != t.Out[o]) return RowResult.Fail;
        return RowResult.Pass;
    }

    /// <summary>
    /// Runs a level's test rows. Each row's inputs are held until the circuit settles. In a combinational
    /// level every row starts from reset; in a sequential one the rows run in order and the state carries over.
    /// </summary>
    public static RowResult[] Run(Netlist net, Level level, out int failures, bool reverse = false)
    {
        var sim = new Simulator(net);
        if (reverse) sim.Reset(true);
        var results = new RowResult[level.Tests.Count];
        failures = 0;
        for (int r = 0; r < level.Tests.Count; r++)
        {
            var t = level.Tests[r];
            if (!level.Sequential) sim.Reset(reverse);
            results[r] = sim.Settle(t.In, MaxSettleSteps) ? Judge(sim, t) : RowResult.Unstable;
            if (results[r] != RowResult.Pass) failures++;
        }
        return results;
    }
}
