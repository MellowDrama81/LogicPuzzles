namespace Not;

/// <summary>A circuit as nets: the NOT cubes (the net each reads and the net each drives), the inputs and the outputs.</summary>
public sealed class Netlist
{
    public int NetCount;
    public List<(int In, int Out)> Nots = new();
    public int[] InputNets = [];    // -1 when an input drives nothing
    public int[] OutputNets = [];   // -1 when nothing reaches an output
}

/// <summary>
/// Steps a netlist. Every NOT takes one step: its output this step is the opposite of its input last step.
/// A net is on when any of its drivers (inputs that are on, NOT outputs that are on) is: wired-OR.
/// </summary>
public sealed class Simulator
{
    public readonly Netlist Net;
    public readonly bool[] NotOut;
    public readonly bool[] NetVal;

    public Simulator(Netlist net)
    {
        Net = net;
        NotOut = new bool[net.Nots.Count];
        NetVal = new bool[net.NetCount];
        Reset();
    }

    /// <summary>Every NOT starts as if its input were off, so its output is on.</summary>
    public void Reset()
    {
        Array.Fill(NotOut, true);
        Array.Clear(NetVal);
    }

    public void Drive(bool[] inputs)
    {
        Array.Clear(NetVal);
        for (int i = 0; i < Net.InputNets.Length; i++)
            if (i < inputs.Length && inputs[i] && Net.InputNets[i] >= 0) NetVal[Net.InputNets[i]] = true;
        for (int g = 0; g < NotOut.Length; g++)
            if (NotOut[g]) NetVal[Net.Nots[g].Out] = true;
    }

    /// <summary>One step. Returns whether any NOT changed. Afterwards <see cref="NetVal"/> shows the new outputs.</summary>
    public bool Step(bool[] inputs)
    {
        Drive(inputs);
        bool changed = false;
        for (int g = 0; g < NotOut.Length; g++)
        {
            bool v = !NetVal[Net.Nots[g].In];
            if (v != NotOut[g]) { NotOut[g] = v; changed = true; }
        }
        Drive(inputs);
        return changed;
    }

    /// <summary>Steps until nothing changes. Returns false if the circuit is still changing after maxSteps (it oscillates).</summary>
    public bool Settle(bool[] inputs, int maxSteps = 1000)
    {
        for (int i = 0; i < maxSteps; i++)
            if (!Step(inputs)) return true;
        return false;
    }

    public bool Output(int o) => Net.OutputNets[o] >= 0 && NetVal[Net.OutputNets[o]];

    public bool[] Outputs() => Enumerable.Range(0, Net.OutputNets.Length).Select(Output).ToArray();
}

public readonly record struct RowResult(bool Pass, bool Settled, bool[] Got);

public static class Verifier
{
    /// <summary>
    /// Runs every test row. Combinational levels start each row from reset; sequential ones run the rows in order
    /// and keep their state. A row passes only if the circuit settles with the expected outputs.
    /// </summary>
    public static RowResult[] Run(Netlist net, Level level, out int failures)
    {
        var sim = new Simulator(net);
        var results = new RowResult[level.Tests.Count];
        failures = 0;
        for (int r = 0; r < level.Tests.Count; r++)
        {
            var row = level.Tests[r];
            if (!level.Sequential) sim.Reset();
            bool settled = sim.Settle(row.In);
            var got = sim.Outputs();
            bool pass = settled && got.SequenceEqual(row.Out);
            if (!pass) failures++;
            results[r] = new RowResult(pass, settled, got);
        }
        return results;
    }
}
