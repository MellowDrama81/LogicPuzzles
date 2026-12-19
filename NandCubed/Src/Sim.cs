namespace NandCubed;

/// <summary>
/// A circuit as nets. Each part is an array: its kind (see <see cref="PartKind"/>) and then the net on each of its pins,
/// in <see cref="Parts"/> order (inputs first).
/// </summary>
public sealed class Netlist
{
    public int NetCount;
    public List<int[]> Gates = new();
    public int[] InputNets = [];
    public int[] OutputNets = [];   // -1 when an output isn't connected to anything
    public List<(int Net, int HalfPeriod)> Clocks = new();

    /// <summary>How many things drive each net: inputs, clocks and part outputs.</summary>
    public int[] DriverCounts()
    {
        var count = new int[NetCount];
        foreach (int n in InputNets) if (n >= 0) count[n]++;
        foreach (var (n, _) in Clocks) count[n]++;
        foreach (var g in Gates)
        {
            int k = g[0];
            for (int p = Parts.Inputs(k); p < Parts.Pins(k); p++) count[g[1 + p]]++;
        }
        return count;
    }

    /// <summary>
    /// Short circuits: nets with more than one driver. Returns how many drivers are too many, summed over those
    /// nets (0 when there are none), so joining one more driver to a short raises it.
    /// </summary>
    public int Shorts() => DriverCounts().Sum(c => Math.Max(0, c - 1));
}

/// <summary>
/// Steps a netlist. A signal is three bits, 0 to 7: red is 4, green 2 and blue 1. Every part takes one step: its
/// outputs this step come from its inputs last step. A net carries its one driver's colour (a part output, an input or
/// a clock, which is white while it's on). A net with several drivers is a short circuit: it reads black whatever
/// they do (the board refuses edits that make one). Clocks count steps from the last reset.
/// </summary>
public sealed class Simulator
{
    public readonly Netlist Net;
    public int[] GateOut;       // part g's output o (0..2) at g * 3 + o
    public int[] NetVal;
    public long Tick;           // steps since the last reset
    /// <summary>Nets with more than one driver, which are always black.</summary>
    public readonly bool[] Shorted;

    public bool ClockOn(int halfPeriod) => Tick / halfPeriod % 2 == 1;

    public Simulator(Netlist net)
    {
        Net = net;
        GateOut = new int[net.Gates.Count * 3];
        NetVal = new int[net.NetCount];
        Shorted = net.DriverCounts().Select(c => c > 1).ToArray();
        Reset();
    }

    /// <summary>
    /// Power on: every part starts as if all its inputs were black (a NAND white, a MIX or SPLIT black), and every
    /// input is black. Then the parts change one at a time, always the first in order whose output is out of date,
    /// each seeing the changes before it, so a loop that would flicker forever when they all switch at once (two NANDs
    /// holding each other, both on) falls one way or the other instead. Which way depends on the order of the parts,
    /// so a level never checks a memory before its inputs have set it. With <paramref name="reverse"/> the order is
    /// turned round: the self-test runs both, to be sure no solution leans on luck.
    /// </summary>
    public void Reset(bool reverse = false)
    {
        Array.Clear(GateOut);
        for (int g = 0; g < Net.Gates.Count; g++) Eval(g, black: true);
        Tick = 0;
        Drive([]);
        int n = Net.Gates.Count;
        for (int changes = 0; changes < 20 * n + 200; changes++)
        {
            int g = -1;
            for (int i = 0; i < n && g < 0; i++)
            {
                int k = reverse ? n - 1 - i : i;
                if (Eval(k)) g = k;
            }
            if (g < 0) break;   // settled; a loop that never settles (an odd ring of NANDs) runs from wherever it got to
            var pins = Net.Gates[g];
            int first = Parts.Inputs(pins[0]);
            for (int o = 0; o < Parts.Outputs(pins[0]); o++)
                if (!Shorted[pins[1 + first + o]]) NetVal[pins[1 + first + o]] = GateOut[g * 3 + o];
        }
        Drive([]);
    }

    /// <summary>Works out part g's outputs from the nets on its inputs (or from black inputs). Returns whether they changed.</summary>
    bool Eval(int g, bool black = false)
    {
        var pins = Net.Gates[g];
        int k = pins[0];
        Span<int> ins = stackalloc int[3];
        Span<int> outs = stackalloc int[3];
        for (int p = 0; p < Parts.Inputs(k); p++) ins[p] = black ? 0 : NetVal[pins[1 + p]];
        Parts.Eval(k, ins, outs);
        bool changed = false;
        for (int o = 0; o < Parts.Outputs(k); o++)
            if (GateOut[g * 3 + o] != outs[o]) { GateOut[g * 3 + o] = outs[o]; changed = true; }
        return changed;
    }

    void Drive(int[] inputs)
    {
        Array.Clear(NetVal);
        for (int i = 0; i < Net.InputNets.Length; i++)
            if (i < inputs.Length && Net.InputNets[i] >= 0) NetVal[Net.InputNets[i]] = inputs[i];
        foreach (var (net, half) in Net.Clocks)
            if (ClockOn(half)) NetVal[net] = 7;
        for (int g = 0; g < Net.Gates.Count; g++)
        {
            var pins = Net.Gates[g];
            int k = pins[0], first = Parts.Inputs(k);
            for (int o = 0; o < Parts.Outputs(k); o++) NetVal[pins[1 + first + o]] = GateOut[g * 3 + o];
        }
        for (int n = 0; n < NetVal.Length; n++)
            if (Shorted[n]) NetVal[n] = 0;
    }

    /// <summary>One step. Returns whether any part output or clock changed.</summary>
    public bool Step(int[] inputs)
    {
        Drive(inputs);
        bool changed = false;
        for (int g = 0; g < Net.Gates.Count; g++) changed |= Eval(g);
        foreach (var (_, half) in Net.Clocks)
            if ((Tick + 1) % half == 0) changed = true;   // this clock flips as the step ends
        Tick++;
        Drive(inputs);
        return changed;
    }

    /// <summary>Steps until nothing changes. Returns false if it is still changing after maxSteps.</summary>
    public bool Settle(int[] inputs, int maxSteps = 1000)
    {
        for (int i = 0; i < maxSteps; i++)
            if (!Step(inputs)) return true;
        return false;
    }

    public int Output(int i) => Net.OutputNets[i] >= 0 ? NetVal[Net.OutputNets[i]] : 0;

    public int[] Outputs() => Enumerable.Range(0, Net.OutputNets.Length).Select(Output).ToArray();

    /// <summary>The colour on output pin o (0..2) of part g.</summary>
    public int PartOut(int g, int o) => GateOut[g * 3 + o];
}

public enum RowResult { NotRun, Pass, Fail, Unstable }

public static class Verifier
{
    /// <summary>How long a row may take to settle before it counts as oscillating.</summary>
    public const int MaxSettleSteps = 1000;

    /// <summary>Whether a settled circuit's outputs are what a test row wants (outputs shown as - aren't checked).</summary>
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
