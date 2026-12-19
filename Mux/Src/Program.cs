using Mux;
using Gate.Rendering;
using Mux.Sim;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

ParentConsole.Attach();

if (args.Contains("--selftest"))
    return SelfTest.Run() | SelfTest.TileTest();   // --routes checks that boards can be wired (slow, not needed)
if (args.Contains("--routes"))
    return SelfTest.RouteTest(show: true, only: args.SkipWhile(a => a != "--routes").Skip(1).FirstOrDefault(),
        attempts: int.TryParse(args.SkipWhile(a => a != "--routes").Skip(2).FirstOrDefault(), out int n) ? n : 3000);
if (args.Contains("--pars"))
    return SelfTest.ParCheck(args.SkipWhile(a => a != "--pars").Skip(1).FirstOrDefault(),
        int.TryParse(args.SkipWhile(a => a != "--pars").Skip(2).FirstOrDefault(), out int secs) ? secs : 120);
if (args.Contains("--convert-save"))
    return SelfTest.ConvertSave();
if (args.Contains("--seed-solutions"))
    return SelfTest.SeedSolutions(args.SkipWhile(a => a != "--seed-solutions").Skip(1).FirstOrDefault());

bool validation = args.Contains("--validate") || Environment.GetEnvironmentVariable("MUX_VULKAN_VALIDATION") == "1";

var options = WindowOptions.DefaultVulkan;
options.Size = new Vector2D<int>(1600, 920);
options.Title = "MUX - a logic puzzle";

using var window = Window.Create(options);
VulkanRenderer? renderer = null;
Game? game = null;

window.Load += () =>
{
    WindowIcon.Apply(window);
    renderer = new VulkanRenderer(window, validation);
    Console.WriteLine($"Vulkan device: {renderer.DeviceName}{(renderer.Msaa ? " (4x MSAA)" : "")}");
    game = new Game(window, window.CreateInput(), renderer);
};
window.Update += dt => game?.Update(dt);
window.Render += _ => game?.Render();
window.Closing += () =>
{
    game?.SaveAll();
    renderer?.WaitIdle();
};

window.Run();
renderer?.Dispose();
return 0;

/// <summary>Builds a reference solution for every level and checks that it passes, to validate levels and the simulator.</summary>
static partial class SelfTest
{
    static readonly Dictionary<string, string[]> Solutions = new()
    {
        ["not"] = ["0: A=i0 W=1", "o0=g0"],
        ["and"] = ["0: A=i0 B=i1 Z=1", "o0=g0"],
        ["xor"] = ["0: A=i0 B=i1 X=1 Y=1", "o0=g0"],
        ["and3"] = ["0: A=i0 B=i1 Z=i2", "o0=g0"],
        ["mux2"] = ["0: A=i0 W=i1 Y=i2", "o0=g0"],
        ["maj"] = ["0: A=i0 B=i1 X=i2 Y=i2 Z=1", "o0=g0"],
        ["half"] = ["0: A=i0 B=i1 X=1 Y=1", "1: A=i0 B=i1 Z=1", "o0=g0", "o1=g1"],
        ["par3"] = ["0: A=i2 W=1", "1: A=i0 B=i1 W=i2 X=g0 Y=g0 Z=i2", "o0=g1"],
        ["full"] = ["0: A=i2 W=1", "1: A=i0 B=i1 W=i2 X=g0 Y=g0 Z=i2", "2: A=i0 B=i1 X=i2 Y=i2 Z=1", "o0=g1", "o1=g2"],
        ["mux4"] = ["0: A=i0 B=i1 W=i2 X=i3 Y=i4 Z=i5", "o0=g0"],
        ["par4"] = ["0: A=i0 B=i1 X=1 Y=1", "1: A=i3 W=1", "2: A=g0 B=i2 W=i3 X=g1 Y=g1 Z=i3", "o0=g2"],
        // segments for 0-3: a = d (not 1), b always on, c (not 2), e (0 or 2), f (only 0), g = B1, dp off
        ["digit"] = ["0: A=i0 B=i1 W=1 Y=1 Z=1", "1: W=1", "2: A=i0 B=i1 W=1 X=1 Z=1", "3: A=i1 W=1", "4: A=i0 B=i1 W=1",
                     "o0=g0", "o1=g1", "o2=g2", "o3=g0", "o4=g3", "o5=g4", "o6=i0"],
        // g0 = A1 XNOR B1 (high bits equal), shared by both outputs; found by --pars
        ["cmp"] = ["0: A=i0 B=i2 W=1 Z=1", "1: A=g0 B=i3 W=i0 X=i0 Y=i1", "2: A=i1 B=i3 W=g0 Z=g0", "o0=g1", "o1=g2"],
        ["add2"] = ["0: A=i1 B=i3 X=1 Y=1", "1: A=i1 B=i3 Z=1", "2: A=i1 B=i3 W=1 X=1 Y=1", "3: A=i0 B=i2 W=g1 X=g2 Y=g2 Z=g1",
                    "4: A=i0 B=i2 X=g1 Y=g1 Z=1", "o0=g4", "o1=g3", "o2=g0"],
        ["latch"] = ["0: A=i1 W=g0 Y=i0", "o0=g0"],
        ["toggle"] = ["0: A=i0 B=g1 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "o0=g1"],
        // NOT C1 and NOT C0 address the screen's column, so column c of the ROM lands in column 3 - c
        ["mirror"] = ["0: A=i2 W=1", "1: A=i3 W=1", "b0: R1=i0 R0=i1 C1=i2 C0=i3", "b1: R1=i0 R0=i1 C1=g0 C0=g1 D=r0 WE=i4"],
        ["counter"] = ["0: A=i0 B=g1 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "2: A=g1 B=g3 W=g2 X=g2 Y=1", "3: A=g1 W=g2 Y=g3", "o0=g3", "o1=g1"],
        // ones: a 5-stage Johnson counter q0..q4 = g5..g9 (masters g0..g4, D0 = !q4) cycles through 10 states;
        // tens: a flip-flop clocked by q4 falling (9 -> 0) that holds NOT tens in g11, which lights A D E F of a 0
        ["or"] = ["0: A=i0 B=i1 X=1 Y=1 Z=1", "o0=g0"],
        ["nand"] = ["0: A=i0 B=i1 W=1 X=1 Y=1", "o0=g0"],
        ["nor"] = ["0: A=i0 B=i1 W=1", "o0=g0"],
        ["xnor"] = ["0: A=i0 B=i1 W=1 Z=1", "o0=g0"],
        ["inhibit"] = ["0: A=i0 B=i1 Y=1", "o0=g0"],
        ["andor"] = ["0: A=i0 B=i1 X=i2 Y=i2 Z=i2", "o0=g0"],
        ["nand3"] = ["0: A=i2 W=1", "1: A=i0 B=i1 W=1 X=1 Y=1 Z=g0", "o0=g1"],
        ["onehot"] = ["0: A=i2 W=1", "1: A=i0 B=i1 W=i2 X=g0 Y=g0", "o0=g1"],
        ["sort2"] = ["0: A=i0 B=i1 X=1 Y=1 Z=1", "1: A=i0 B=i1 Z=1", "o0=g0", "o1=g1"],
        ["swap"] = ["0: A=i0 W=i1 Y=i2", "1: A=i0 W=i2 Y=i1", "o0=g0", "o1=g1"],
        ["halfsub"] = ["0: A=i0 B=i1 X=1 Y=1", "1: A=i0 B=i1 X=1", "o0=g0", "o1=g1"],
        ["sort3"] = ["0: A=i0 B=i1 W=i2 X=1 Y=1 Z=1", "1: A=i0 B=i1 X=i2 Y=i2 Z=1", "2: A=i0 B=i1 Z=i2", "o0=g0", "o1=g1", "o2=g2"],
        ["decoder"] = ["0: A=i0 B=i1 W=1", "1: A=i0 B=i1 X=1", "2: A=i0 B=i1 Y=1", "3: A=i0 B=i1 Z=1", "o0=g0", "o1=g1", "o2=g2", "o3=g3"],
        ["demux"] = ["0: A=i0 B=i1 W=i2", "1: A=i0 B=i1 X=i2", "2: A=i0 B=i1 Y=i2", "3: A=i0 B=i1 Z=i2", "o0=g0", "o1=g1", "o2=g2", "o3=g3"],
        ["gray"] = ["0: A=i0 B=i1 X=1 Y=1", "1: A=i1 B=i2 X=1 Y=1", "o0=i0", "o1=g0", "o2=g1"],
        ["ungray"] = ["0: A=i0 B=i1 X=1 Y=1", "1: A=g0 B=i2 X=1 Y=1", "o0=i0", "o1=g0", "o2=g1"],
        // found by --pars: when B and BIN differ, the borrow (g0) is NOT A, which is just what DIFF needs
        ["fullsub"] = ["0: A=i0 B=i1 W=i2 X=i1 Z=i2", "1: A=i1 B=i2 W=i0 X=g0 Y=g0 Z=i0", "o0=g1", "o1=g0"],
        // B2 flips when A1 A0 = 11; with A2 A1 as selectors, the A1 = 1 cases are A0 and NOT A0 (which is B0)
        ["inc3"] = ["0: A=i2 W=1", "1: A=i1 B=i2 X=1 Y=1", "2: A=i0 B=i1 X=i2 Y=1 Z=g0", "o0=g2", "o1=g1", "o2=g0"],
        // P0 = a0 b0, P3 = a1 b1 a0 b0, P2 = a1 b1 NOT(a0 b0), P1 = a1 b0 XOR a0 b1 (picked by a1 a0)
        ["mul2"] = ["0: A=i1 B=i3 Z=1", "1: A=i1 B=i3 W=1 X=1 Y=1", "2: A=i0 B=i2 Z=g0", "3: A=i0 B=i2 Z=g1",
                    "4: A=i2 B=i3 X=1 Y=1", "5: A=i0 B=i1 X=i2 Y=i3 Z=g4", "o0=g2", "o1=g3", "o2=g5", "o3=g0"],
        ["srlatch"] = ["0: A=i0 B=i1 W=g0 Y=1", "o0=g0"],
        ["reg2"] = ["0: A=i2 W=g0 Y=i0", "1: A=i2 W=g1 Y=i1", "o0=g0", "o1=g1"],
        // master (g0) open while CLK is 0, slave (g1) open while CLK is 1
        ["dff"] = ["0: A=i1 W=i0 Y=g0", "1: A=i1 W=g1 Y=g0", "o0=g1"],
        ["tff"] = ["0: A=i1 W=g2 Y=g0", "1: A=i1 W=g1 Y=g0", "2: A=i0 B=g1 X=1 Y=1", "o0=g1"],
        // like COUNTER, but Q1 flips when Q0 rises instead of when it falls
        ["downcount"] = ["0: A=i0 B=g1 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "2: A=g1 B=g3 W=1 Y=g2 Z=g2", "3: A=g1 W=g3 Y=g2", "o0=g3", "o1=g1"],
        // a 2-stage Johnson counter: Q0 takes NOT Q1, Q1 takes Q0
        ["graycount"] = ["0: A=i0 B=g3 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "2: A=i0 W=g1 Y=g2", "3: A=i0 W=g3 Y=g2", "o0=g3", "o1=g1"],
        // flip-flop 1 holds the last D; flip-flop 2 takes D AND that on each edge
        ["twoinrow"] = ["0: A=i1 W=i0 Y=g0", "1: A=i1 W=g1 Y=g0", "2: A=i1 B=g1 X=i0 Y=g2 Z=g2", "3: A=i1 W=g3 Y=g2", "o0=g3"],
        // Q0 takes Q1 NOR Q0, Q1 takes Q0
        ["mod3"] = ["0: A=i0 B=g1 W=g4 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "2: A=i0 W=g1 Y=g2", "3: A=i0 W=g3 Y=g2", "4: A=g3 W=1", "o0=g3", "o1=g1"],
        // SUM = A XOR B XOR carry; the carry flip-flop (g3, g4) takes MAJORITY(A, B, carry)
        ["serialadd"] = ["0: A=g4 W=1", "1: A=i0 B=i1 W=g4 X=g0 Y=g0 Z=g4", "2: A=i0 B=i1 X=g4 Y=g4 Z=1", "3: A=i2 W=g2 Y=g3", "4: A=i2 W=g4 Y=g3", "o0=g1"],
        ["shift3"] = ["0: A=i1 W=i0 Y=g0", "1: A=i1 W=g1 Y=g0", "2: A=i1 W=g1 Y=g2", "3: A=i1 W=g3 Y=g2", "4: A=i1 W=g3 Y=g4", "5: A=i1 W=g5 Y=g4",
                      "o0=g1", "o1=g3", "o2=g5"],
        ["count3"] = ["0: A=i0 B=g1 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "2: A=g1 B=g3 W=g2 X=g2 Y=1", "3: A=g1 W=g2 Y=g3",
                      "4: A=g3 B=g5 W=g4 X=g4 Y=1", "5: A=g3 W=g4 Y=g5", "o0=g5", "o1=g3", "o2=g1"],
        // a ripple counter whose four latches all go to 0 while RST is 1
        ["countrst"] = ["0: A=i0 B=i1 W=g2 Y=g0", "1: A=i0 B=i1 W=g1 Y=g0", "2: A=g1 W=1",
                        "3: A=g1 B=i1 W=g3 Y=g5", "4: A=g1 B=i1 W=g3 Y=g4", "5: A=g4 W=1", "o0=g4", "o1=g1"],
        // Q0 toggles; Q1 takes Q1 XOR Q0 XOR NOT UP
        ["updown"] = ["0: A=i0 B=g1 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "2: A=i1 W=1", "3: A=g1 B=g5 W=g2 X=i1 Y=i1 Z=g2",
                      "4: A=i0 W=g3 Y=g4", "5: A=i0 W=g5 Y=g4", "o0=g5", "o1=g1"],
        ["checker"] = ["0: A=i1 B=i3 W=1 Z=1", "b0: R1=i0 R0=i1 C1=i2 C0=i3 D=g0 WE=i4"],
        ["copy"] = ["b0: R1=i0 R0=i1 C1=i2 C0=i3", "b1: R1=i0 R0=i1 C1=i2 C0=i3 D=r0 WE=i4"],
        ["invert"] = ["0: A=r0 W=1", "b0: R1=i0 R0=i1 C1=i2 C0=i3", "b1: R1=i0 R0=i1 C1=i2 C0=i3 D=g0 WE=i4"],
        // the edge rows are R1 = R0, the edge columns C1 = C0
        ["frame"] = ["0: A=i0 B=i1 W=1 Z=1", "1: A=i2 B=i3 W=1 X=g0 Y=g0 Z=1", "b0: R1=i0 R0=i1 C1=i2 C0=i3 D=g1 WE=i4"],
        ["diff"] = ["0: A=r0 B=r1 X=1 Y=1", "b0: R1=i0 R0=i1 C1=i2 C0=i3", "b1: R1=i0 R0=i1 C1=i2 C0=i3", "b2: R1=i0 R0=i1 C1=i2 C0=i3 D=g0 WE=i4"],
        // ROM (r, c) goes to screen (c, 3 - r)
        ["rot90"] = ["0: A=i0 W=1", "1: A=i1 W=1", "b0: R1=i0 R0=i1 C1=i2 C0=i3", "b1: R1=i2 R0=i3 C1=g0 C0=g1 D=r0 WE=i4"],
        ["rot180"] = ["0: A=i0 W=1", "1: A=i1 W=1", "2: A=i2 W=1", "3: A=i3 W=1", "b0: R1=i0 R0=i1 C1=i2 C0=i3",
                      "b1: R1=g0 R0=g1 C1=g2 C0=g3 D=r0 WE=i4"],
        ["octal"] = ["0: A=i0 B=i2 W=1 X=i1 Y=i1 Z=1", "1: A=i0 B=i1 W=1 X=i2 Y=1 Z=1", "2: A=i0 B=i2 W=1 Y=i1", "3: A=i0 B=i1 W=g0 Y=1 Z=g2",
                     "4: A=i0 B=i1 X=1 Y=1 Z=g2", "5: A=i0 W=1", "6: A=i1 B=i2 W=1 X=g5 Y=g5 Z=1", "7: A=i0 B=i1 W=g0 X=1 Y=i2 Z=g2",
                     "o0=g0", "o1=g6", "o2=g1", "o3=g7", "o4=g2", "o5=g3", "o6=g4"],
        ["bcd"] = ["0: A=i1 B=i2 W=1 X=i3 Y=1 Z=1", "1: A=i1 B=i3 W=1 Y=i2", "2: A=i1 B=i2 W=i0 X=1 Y=1 Z=g1", "3: A=i1 W=1",
                   "4: A=i1 B=i3 W=1 X=g2 Y=i2 Z=1", "5: A=i2 B=i3 W=1 X=g3 Y=g3 Z=1", "6: A=i0 B=i2 W=g4 X=g2 Y=1", "7: A=i0 B=g2 W=g1 X=i1 Z=1",
                   "o0=g4", "o1=g5", "o2=g0", "o3=g6", "o4=g1", "o5=g7", "o6=g2"],
        // COUNTER (g0..g3) feeding DIGIT DISPLAY's decoder
        ["dispcount"] = ["0: A=i0 B=g1 W=1 Y=g0 Z=g0", "1: A=i0 W=g1 Y=g0", "2: A=g1 B=g3 W=g2 X=g2 Y=1", "3: A=g1 W=g2 Y=g3",
                         "4: A=g3 B=g1 W=1 Y=1 Z=1", "5: W=1", "6: A=g3 B=g1 W=1 X=1 Z=1", "7: A=g1 W=1", "8: A=g3 B=g1 W=1",
                         "o0=g4", "o1=g5", "o2=g6", "o3=g4", "o4=g7", "o5=g8", "o6=g3"],
        ["calc"] = ["0: A=i0 B=i1 X=1", "1: A=i2 B=g0 W=i0 X=i3 Y=1 Z=1", "2: A=i0 B=i2 W=1 X=1 Y=1", "3: A=i1 B=i3 W=1 X=g2 Y=g2 Z=g2",
                    "4: A=i0 B=i2 W=1 Z=1", "5: A=i1 B=i3 W=g2 X=g1 Y=g1 Z=g4", "6: A=i1 B=i3 W=g2 Z=g4", "7: A=g0 B=g5 W=i0 X=g4 Y=i2",
                    "8: A=i0 W=1", "9: A=i0 B=g6 W=1 X=g7 Y=1 Z=i1",
                    "o0=g5", "o1=g3", "o2=g9", "o3=g5", "o4=g6", "o5=g7", "o6=g1"],
        ["hex"] = ["0: A=i0 W=1", "1: A=i1 W=1", "2: A=i2 W=1", "3: A=i3 W=1", "4: A=i0 B=i3 W=1 Y=1 Z=1", "5: A=i1 B=i2 W=g3 X=g4 Y=i0 Z=g4",
                   "6: A=i0 B=i1 X=1 Y=1", "7: A=i2 B=g6 W=g3 X=1 Y=i0 Z=g4", "8: A=i2 B=g7 W=i0 X=g6 Y=g1 Z=1", "9: A=i3 B=g6 X=1 Y=1",
                   "10: A=i1 B=g5 W=g8 X=g3 Y=i3 Z=g7", "11: A=i2 B=g9 W=g1 X=1 Y=g0 Z=g1", "12: A=i0 B=g7 W=i3 X=1 Y=1 Z=g1",
                   "13: A=i2 B=g9 W=1 X=i0 Y=g4 Z=g0",
                   "o0=g10", "o1=g11", "o2=g12", "o3=g13", "o4=g5", "o5=g7", "o6=g8"],
        // the ones half of TWO-DIGIT COUNTER: a 5-stage Johnson counter (g0..g9) and its segment decoder (g13..g20)
        ["count10"] = ["0: A=i0 B=g9 W=1 Y=g0 Z=g0", "1: A=i0 W=g5 Y=g1", "2: A=i0 W=g6 Y=g2", "3: A=i0 W=g7 Y=g3", "4: A=i0 W=g8 Y=g4",
                       "5: A=i0 W=g5 Y=g0", "6: A=i0 W=g6 Y=g1", "7: A=i0 W=g7 Y=g2", "8: A=i0 W=g8 Y=g3", "9: A=i0 W=g9 Y=g4",
                       "13: A=g5 B=g8 W=1 X=1 Y=g6 Z=g9", "14: A=g6 B=g9 W=1 X=1 Y=1", "15: A=g5 B=g6 W=1 X=1 Y=1 Z=g7",
                       "16: A=g5 B=g7 W=g9 X=g6 Y=g6 Z=1", "17: A=g5 B=g8 W=1 X=g16 Y=g6 Z=g9", "18: A=g5 B=g6 W=g7 Y=1 Z=g7",
                       "19: A=g9 B=g18 W=1 Y=g8", "20: A=g5 B=g7 W=1 X=g6 Z=g8",
                       "o0=g13", "o1=g14", "o2=g15", "o3=g17", "o4=g19", "o5=g20", "o6=g16"],
        ["count20"] = ["0: A=i0 B=g9 W=1 Y=g0 Z=g0", "1: A=i0 W=g5 Y=g1", "2: A=i0 W=g6 Y=g2", "3: A=i0 W=g7 Y=g3", "4: A=i0 W=g8 Y=g4",
                       "5: A=i0 W=g5 Y=g0", "6: A=i0 W=g6 Y=g1", "7: A=i0 W=g7 Y=g2", "8: A=i0 W=g8 Y=g3", "9: A=i0 W=g9 Y=g4",
                       "10: A=g9 W=g10 Y=g11", "11: A=g9 B=g10 W=1 Y=g11 Z=g11", "12: W=1",
                       "13: A=g5 B=g8 W=1 X=1 Y=g6 Z=g9", "14: A=g6 B=g9 W=1 X=1 Y=1", "15: A=g5 B=g6 W=1 X=1 Y=1 Z=g7",
                       "16: A=g5 B=g7 W=g9 X=g6 Y=g6 Z=1", "17: A=g5 B=g8 W=1 X=g16 Y=g6 Z=g9", "18: A=g5 B=g6 W=g7 Y=1 Z=g7",
                       "19: A=g9 B=g18 W=1 Y=g8", "20: A=g5 B=g7 W=1 X=g6 Z=g8",
                       "o0=g11", "o1=g12", "o2=g12", "o3=g11", "o4=g11", "o5=g11",
                       "o8=g13", "o9=g14", "o10=g15", "o11=g17", "o12=g19", "o13=g20", "o14=g16"],
    };

    public static int Run()
    {
        int failed = 0;
        foreach (var level in Levels.All())
        {
            if (level.Tests.Count == 0) continue;
            if (!Solutions.TryGetValue(level.Id, out var spec))
            {
                Console.WriteLine($"{level.Id,-8} no reference solution");
                failed++;
                continue;
            }
            var c = Build(level, spec);
            var results = Verifier.Run(c, level, out int failures);
            int used = c.UsedCount();
            bool ok = failures == 0 && used <= level.Par;
            Console.WriteLine($"{level.Id,-8} {(ok ? "OK  " : "FAIL")} {results.Length - failures}/{results.Length} rows, {used} gates (par {level.Par})" +
                              (failures > 0 ? "  results: " + string.Join(",", results) : ""));
            if (!ok) failed++;
        }
        // the sandbox's sequence recorder, played with each level's own test inputs, must see the expected outputs
        foreach (var level in Levels.All())
        {
            if (!Solutions.TryGetValue(level.Id, out var spec)) continue;
            var rec = Verifier.Record(Build(level, spec), level.Tests.Select(t => t.In).ToList(), resetEachRow: !level.Sequential);
            for (int r = 0; r < rec.Length; r++)
                if (!rec[r].Stable || !rec[r].Out.Take(level.Outputs.Length).SequenceEqual(level.Tests[r].Out))
                {
                    Console.WriteLine($"{level.Id,-8} FAIL sequence recorder disagrees on row {r + 1}");
                    failed++;
                    break;
                }
        }
        // the level menu shows one chapter at a time, so the chapters must cover every puzzle exactly
        if (Levels.Chapters.Sum(ch => ch.Count) != Levels.All().Count)
        {
            Console.WriteLine($"chapters hold {Levels.Chapters.Sum(ch => ch.Count)} puzzles, but there are {Levels.All().Count}");
            failed++;
        }
        var ids = Levels.All().GroupBy(l => l.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (ids.Count > 0) { Console.WriteLine($"duplicate level ids: {string.Join(", ", ids)}"); failed++; }
        Console.WriteLine(failed == 0 ? "All reference solutions pass." : $"{failed} level(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// Dev aid: writes every reference solution into the save file (set MUX_SAVE_PATH to keep your own save
    /// untouched) and marks those levels solved, optionally opening on the given level id. That level's solution is also laid out on its board by
    /// the router (gates placed, wires and crossings painted), as used for the README's screenshots.
    /// </summary>
    public static int SeedSolutions(string? startLevel)
    {
        var save = SaveData.Load();
        foreach (var level in Levels.All())
            if (Solutions.TryGetValue(level.Id, out var spec))
            {
                var circuit = Build(level, spec);
                var laid = level.Id == startLevel ? LayoutConvert.Relayout(level, circuit) : null;
                if (level.Id == startLevel) Console.WriteLine(laid is null ? $"{level.Id}: the router found no layout" : $"{level.Id}: laid out on its board");
                save.Circuits[level.Id] = laid ?? CircuitDto.From(circuit);
                save.Best[level.Id] = circuit.Gates.Count(g => g.Drivers.Any(d => !d.IsNone) || g.Fixed.Any(f => f));   // solved, so every level is open
            }
        if (startLevel is not null) save.LastLevel = startLevel;
        save.Write();
        Console.WriteLine($"Wrote reference solutions to {SaveData.FilePath}");
        return 0;
    }

    /// <summary>
    /// Checks cell wiring: an AND gate whose two input wires cross twice. With crossing cells the inputs stay
    /// separate; with plain conductive cells there they join into one net with two drivers: a short circuit, which
    /// leaves the gate's pins unwired, so the tests fail.
    /// </summary>
    public static int TileTest()
    {
        var level = Levels.All().First(l => l.Id == "and");
        const int gap = 6; // wide enough for two parallel wires with a blank cell between them
        int failed = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}");
            if (!ok) failed++;
        }

        foreach (bool cross in new[] { true, false })
        {
            var c = new Circuit(level.Cols, level.Rows, level.Inputs.Length, level.Outputs.Length);
            var t = new TileBoard(level.Cols, level.Rows, gap, level.Inputs.Length, level.Outputs.Length);
            c.Gates[0].Fixed[GateCell.Z] = true; // AND
            var origin = t.GridOrigin(0);
            int nIn = level.Inputs.Length, nOut = level.Outputs.Length;
            if (cross)
            {
                Check(!t.CanPlace(0, 0, origin.Y, nIn, nOut), "placement: gate can't touch the board edge");
                Check(t.CanPlace(0, origin.X, origin.Y, nIn, nOut), "placement: free spot accepted");
            }
            t.Place(0, origin.X, origin.Y);
            if (cross)
            {
                Check(!t.CanPlace(1, origin.X + 1, origin.Y + 1, nIn, nOut), "placement: gates can't overlap");
                // gate 0's output pin cell is just right of its body; a second gate starting there would cover it
                Check(!t.CanPlace(1, origin.X + TileBoard.Body, origin.Y, nIn, nOut), "placement: body can't cover another gate's pin cell");
                Check(t.CanPlace(1, origin.X + TileBoard.Body + 1, origin.Y, nIn, nOut), "placement: pin cells may sit side by side");
            }

            var inA = t.PinCell(new PinRef(PinKind.LevelIn, 0));
            var inB = t.PinCell(new PinRef(PinKind.LevelIn, 1));
            var pinA = t.PinCell(new PinRef(PinKind.GateIn, 0, GateCell.A));
            var pinB = t.PinCell(new PinRef(PinKind.GateIn, 0, GateCell.B));
            var gOut = t.PinCell(new PinRef(PinKind.GateOut, 0));
            var lOut = t.PinCell(new PinRef(PinKind.LevelOut, 0));
            int colA = pinA.X - 1, colB = pinA.X - 3;

            // A: right to colA, up to pin A's row, right into pin A
            Paint(t, (inA.X, inA.Y), (colA, inA.Y), (colA, pinA.Y), (pinA.X, pinA.Y));
            // B: right to colB (crossing A's horizontal run), up to pin B's row, right (crossing A's vertical run)
            Paint(t, (inB.X, inB.Y), (colB, inB.Y), (colB, pinB.Y), (pinB.X, pinB.Y));
            byte state = cross ? TileBoard.Crossing : TileBoard.Wire;
            t.Set(colB, inA.Y, state);
            t.Set(colA, pinB.Y, state);
            // output: down from the gate output, then right to the output terminal
            Paint(t, (gOut.X, gOut.Y), (gOut.X, lOut.Y), (lOut.X, lOut.Y));

            int shorts = t.Compile(c);
            var results = Verifier.Run(c, level, out int failures);
            if (cross)
            {
                Check(shorts == 0, "crossing: no shorts");
                Check(failures == 0, $"crossing: AND passes ({results.Length - failures}/{results.Length})");
                var copy = new TileBoard(level.Cols, level.Rows, gap, level.Inputs.Length, level.Outputs.Length);
                copy.LoadGates(t.SerializeGates(), nIn, nOut);
                Check(copy.Load(t.Serialize()) && copy.Serialize() == t.Serialize()
                      && copy.SerializeGates().SequenceEqual(t.SerializeGates()), "serialize round trip");
                // somewhere a second gate fits on top of wires
                (int X, int Y) spot = (-1, -1);
                int wires = 0;
                for (int sy = 1; sy < copy.Height && spot.X < 0; sy++)
                    for (int sx = 1; sx < copy.Width && spot.X < 0; sx++)
                        if (copy.WiresUnder(sx, sy) > 0 && copy.CanPlace(1, sx, sy, nIn, nOut)) { spot = (sx, sy); wires = copy.WiresUnder(sx, sy); }
                Check(spot.X >= 0, $"placement: allowed over wires ({wires} under it)");
                copy.Place(1, spot.X, spot.Y);
                Check(copy.WiresUnder(spot.X, spot.Y) == 0, "placement: wires under the gate are cleared");

                // a compact save (no driver lists) rebuilds the same working circuit from its cells
                var dto = CircuitDto.From(c);
                dto.Tiles = t.Serialize();
                dto.GatePos = t.SerializeGates();
                dto.Compact();
                var json = System.Text.Json.JsonSerializer.Serialize(dto, new System.Text.Json.JsonSerializerOptions
                    { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
                var back = System.Text.Json.JsonSerializer.Deserialize<CircuitDto>(json)!;
                var c2 = new Circuit(level.Cols, level.Rows, nIn, nOut);
                var t2 = new TileBoard(level.Cols, level.Rows, gap, nIn, nOut);
                bool applied = back.ApplyTo(c2);
                t2.LoadGates(back.GatePos, nIn, nOut);
                t2.Load(back.Tiles);
                t2.Compile(c2);
                Verifier.Run(c2, level, out int failures2);
                Check(!json.Contains("Drivers") && applied && failures2 == 0,
                    $"compact save: {json.Length} bytes, no driver lists, reloads and passes");
            }
            else
            {
                Check(shorts == 1 && c.Gates[0].Drivers[GateCell.A].IsNone && c.Gates[0].Drivers[GateCell.B].IsNone,
                    $"plain cells: the two input wires join into a short circuit ({shorts}), which drives neither pin");
                Check(failures > 0, "plain cells: the shorted AND gate fails its tests");
                var net = t.NetAt(t.Index(colA, pinB.Y), false);
                Check(net is { Short: true, DriverCount: 2 }, "plain cells: the joined wire is a short with two drivers");
            }
        }
        // every level's board must have room for its terminals and at least its par number of gates
        foreach (var lv in Levels.All())
        {
            int nIn = lv.Inputs.Length, nOut = lv.Outputs.Length;
            var t = new TileBoard(lv.Cols, lv.Rows, lv.Gap, nIn, nOut, lv.Width, lv.Height, displayOutputs: lv.Display);
            bool terminalsFit = 2 * Math.Max(nIn, nOut) <= t.Height;
            int placed = 0;
            for (int y = 1; y < t.Height && placed < lv.MaxGates; y++)
                for (int x = 1; x < t.Width && placed < lv.MaxGates; x++)
                    if (t.CanPlace(placed, x, y, nIn, nOut)) t.Place(placed++, x, y);
            if (!terminalsFit || placed < lv.Par)
                Check(false, $"level {lv.Id}: {t.Width}x{t.Height} board fits {placed} gates (par {lv.Par}), terminals fit: {terminalsFit}");
        }
        Check(true, "every level's board fits its terminals and par gates");

        // infinite board: growing left/up/right/down keeps every cell, gate and pin at the same world position
        {
            var inf = new TileBoard(16, 16, 4, 1, 1, 20, 12, infinite: true);
            var cInf = new Circuit(16, 16, 1, 1);
            var pin = inf.PinCell(new PinRef(PinKind.LevelIn, 0));
            Check(!inf.Paintable(pin.X - 1, pin.Y), "infinite: terminal box cells are blocked");
            Check(inf.Paintable(pin.X, pin.Y), "infinite: terminal pin cell is paintable");
            int gx = pin.X + 3, gy = pin.Y - 1;              // gate whose A pin cell is two cells right of the input
            inf.Place(0, gx, gy);
            Paint(inf, (pin.X, pin.Y), (gx - 1, pin.Y));      // wire: input -> gate pin A
            int ox = inf.OX, oy = inf.OY;
            (int, int) World(int x, int y) => (x + inf.OX, y + inf.OY);
            var gateWorld = World(gx, gy);
            var pinWorld = World(pin.X, pin.Y);
            bool grew = inf.EnsureCovers(ox - 30, oy - 20, ox + inf.Width + 25, oy + inf.Height + 15);
            var (ngx, ngy) = inf.BodyOrigin(0);
            var npin = inf.PinCell(new PinRef(PinKind.LevelIn, 0));
            Check(grew && inf.OX == ox - 30 && inf.OY == oy - 20, $"infinite: grew to origin ({inf.OX},{inf.OY}), {inf.Width}x{inf.Height}");
            Check(World(ngx, ngy) == gateWorld && World(npin.X, npin.Y) == pinWorld, "infinite: gate and terminal keep their world position");
            inf.Compile(cInf);
            Check(cInf.Gates[0].Drivers[GateCell.A] == Node.Input(0), "infinite: wiring still connects after growing");

            // undo restores the smaller bounds it was saved with
            var saved = (X: inf.OX, Y: inf.OY, W: inf.Width, H: inf.Height, Cells: inf.Serialize(), Gates: inf.SerializeGates());
            inf.EnsureCovers(inf.OX - 10, inf.OY, inf.OX, inf.OY);
            inf.SetBounds(saved.X, saved.Y, saved.W, saved.H);
            inf.LoadGates(saved.Gates, 1, 1);
            Check(inf.Load(saved.Cells) && inf.Serialize() == saved.Cells && inf.SerializeGates().SequenceEqual(saved.Gates),
                "infinite: restoring saved bounds round-trips");

            // a save trimmed to the content reloads to the same circuit at the same world positions
            inf.EnsureCovers(inf.OX - 200, inf.OY - 100, inf.OX + inf.Width + 200, inf.OY + inf.Height + 100);
            var (rx, ry, rw, rh) = inf.ContentBounds();
            string region = inf.SerializeRegion(rx, ry, rw, rh);
            var regionGates = inf.SerializeGatesRegion(rx, ry);
            var copy = new TileBoard(16, 16, 4, 1, 1, 20, 12, infinite: true);
            copy.SetBounds(rx, ry, rw, rh);
            copy.LoadGates(regionGates, 1, 1);
            bool loaded = copy.Load(region);
            var cCopy = new Circuit(16, 16, 1, 1);
            copy.Compile(cCopy);
            var (cgx, cgy) = copy.BodyOrigin(0);
            Check(rw * rh * 20 < inf.Width * inf.Height, $"infinite: trimmed save is {rw}x{rh} of a {inf.Width}x{inf.Height} board");
            Check(loaded && (cgx + copy.OX, cgy + copy.OY) == gateWorld && cCopy.Gates[0].Drivers[GateCell.A] == Node.Input(0),
                "infinite: trimmed save reloads with the same gate position and wiring");
        }

        // levels without a gate limit grow their gate slots; saves with more gates than the start load after growing
        {
            var big = new Circuit(8, 8, 4, 4);
            big.EnsureGateCount(100);
            big.Gates[99].Fixed[GateCell.W] = true;
            var clone = big.Clone();
            Check(big.Gates.Length == 100 && clone.Gates.Length == 100 && clone.Gates[99].Fixed[GateCell.W],
                "unlimited: circuit grows to 100 gate slots and clones them all");
            var dto = CircuitDto.From(big).Compact();
            var fresh = new Circuit(8, 8, 4, 4);
            bool tooSmall = !dto.ApplyTo(fresh);
            fresh.EnsureGateCount(dto.Fixed.Count);
            Check(tooSmall && dto.ApplyTo(fresh) && fresh.Gates[99].Fixed[GateCell.W],
                "unlimited: a 100-gate save loads once the circuit has grown");
            var board = new TileBoard(8, 8, 4, 4, 4, 40, 28, infinite: true);
            board.EnsureGateSlots(100);
            Check(board.GateCapacity == 100 && board.FreeSlot() == 0, "unlimited: board grows matching gate slots");
        }

        // free terminals: placed by the player, wired like anything else, saved by world position
        {
            var fb = new TileBoard(8, 8, 4, 1, 1, 40, 44, infinite: true, freeTerminals: true);
            var fc = new Circuit(8, 8, 1, 1);
            Check(!fb.IsTerminalPlaced(false, 0) && fb.FreeTerminalSlot(false) == 0 && fb.FreeTerminalSlot(true) == 0,
                "free terminals: start off the board");
            int ix = 12, iy = 12;                                  // input pin cell (array coordinates)
            fb.Set(ix - 2, iy, TileBoard.Wire);                    // a wire where the input's box will go
            Check(fb.CanPlaceTerminal(false, 0, ix, iy, 1, 1), "free terminals: input fits over a wire");
            fb.PlaceTerminal(false, 0, ix, iy);
            Check(!fb.Conductive(ix - 2, iy) && !fb.Paintable(ix - 2, iy), "free terminals: box clears and blocks its cells");
            fb.Place(0, ix + 3, iy - 1);                           // gate pin A's cell is two cells right of the input
            fc.Gates[0].Fixed[GateCell.W] = true;                  // A=0 -> 1, A=1 -> Y = 0: an inverter
            Paint(fb, (ix, iy), (ix + 2, iy));
            var op = fb.PinCell(new PinRef(PinKind.GateOut, 0));
            Check(!fb.CanPlaceTerminal(true, 0, ix + 2, iy + 1, 1, 1), "free terminals: output can't overlap a gate");
            Check(fb.CanPlaceTerminal(true, 0, op.X + 3, op.Y, 1, 1), "free terminals: output fits beside the gate");
            fb.PlaceTerminal(true, 0, op.X + 3, op.Y);
            Paint(fb, (op.X, op.Y), (op.X + 3, op.Y));
            fb.Compile(fc);
            fc.Inputs[0] = false; fc.Settle(20);
            bool off = fc.OutputValue(0);
            fc.Inputs[0] = true; fc.Settle(20);
            Check(off && !fc.OutputValue(0), "free terminals: input -> inverter -> output works");

            var tin = fb.SerializeTerminals(false);
            var tout = fb.SerializeTerminals(true);
            var fb2 = new TileBoard(8, 8, 4, 1, 1, 40, 44, infinite: true, freeTerminals: true);
            fb2.LoadTerminals(tin, tout);
            fb2.LoadGates(fb.SerializeGates(), 1, 1);
            fb2.Load(fb.Serialize());
            var fc2 = new Circuit(8, 8, 1, 1);
            fc2.Gates[0].Fixed[GateCell.W] = true;
            fb2.Compile(fc2);
            fc2.Settle(20);
            Check(fb2.PinCell(new PinRef(PinKind.LevelOut, 0)) == fb.PinCell(new PinRef(PinKind.LevelOut, 0)) && fc2.OutputValue(0),
                "free terminals: positions save and reload");

            fb.EnsureTerminalSlots(3, 1);
            fc.EnsureTerminalCount(3, 1);
            Check(fb.FreeTerminalSlot(false) == 1 && fc.Inputs.Length == 3, "free terminals: slots grow");
            fb.RemoveTerminal(true, 0);
            fb.Compile(fc);
            Check(fc.OutputDrivers[0].IsNone && fb.Paintable(op.X + 2, op.Y), "free terminals: removing an output unwires it and frees its cells");
            fb.Clear();
            Check(fb.PlacedTerminals(false) == 0, "free terminals: clearing the board removes them");
        }

        // sandbox displays: placed like terminals, their eight pins read whatever wire reaches them, saved by world cell
        {
            var db = new TileBoard(8, 8, 4, 1, 1, 40, 44, infinite: true, freeTerminals: true);
            var dc = new Circuit(8, 8, 1, 1);
            db.PlaceTerminal(false, 0, 10, 10);                         // input pin cell (10,10)
            int d = db.FreeDisplaySlot();
            Check(db.CanPlaceDisplay(d, 16, 9, 1, 1), "display: fits in free space");
            db.PlaceDisplay(d, 16, 9);                                  // box x 16..32, y 9..9+DispH-1; pins A B C .. DP at x 17, 19, 21 .. 31, y 9+DispH
            int py = 9 + TileBoard.DispH;
            Check(!db.CanPlaceDisplay(db.FreeDisplaySlot(), 18, 12, 1, 1) && !db.Paintable(17, 15), "display: its box blocks cells and other displays");
            Check(db.CanPlaceDisplay(db.FreeDisplaySlot(), 16 + TileBoard.DispW, 9, 1, 1), "display: a second one fits right beside it (multi-digit numbers)");
            Paint(db, (10, 10), (13, 10), (13, py + 2), (21, py + 2), (21, py)); // input -> segment C, from below
            Paint(db, (17, py + 2), (17, py));                                   // ...and A, branching off it
            db.Compile(dc);
            Check(db.DisplayDrivers[d][0] == Node.Input(0) && db.DisplayDrivers[d][2] == Node.Input(0) && db.DisplayDrivers[d][1].IsNone,
                "display: wires reach pins A and C, B is unwired");
            var dpos = db.SerializeDisplays();
            var db2 = new TileBoard(8, 8, 4, 1, 1, 40, 44, infinite: true, freeTerminals: true);
            db2.LoadTerminals(db.SerializeTerminals(false), db.SerializeTerminals(true));
            db2.LoadDisplays(dpos);
            db2.LoadGates(db.SerializeGates(), 1, 1);
            db2.Load(db.Serialize());
            db2.Compile(new Circuit(8, 8, 1, 1));
            Check(db2.IsDisplayPlaced(d) && db2.DisplayOrigin(d) == (16, 9) && db2.DisplayDrivers[d][2] == Node.Input(0), "display: position saves and reloads");
            db.RemoveDisplay(d);
            db.Compile(dc);
            Check(db.PlacedDisplays == 0 && db.Paintable(17, 15), "display: removing it frees its cells");

            // a puzzle display: the level's 8 outputs are a fixed display's pins, on the board below its box
            var lvd = Levels.All().First(l => l.Display);
            var pb = new TileBoard(lvd.Cols, lvd.Rows, lvd.Gap, lvd.Inputs.Length, lvd.Outputs.Length, lvd.Width, lvd.Height, displayOutputs: true);
            var (bx, by) = pb.PuzzleDisplays[0];
            var pins = Enumerable.Range(0, 8).Select(o => pb.PinCell(new PinRef(PinKind.LevelOut, o))).ToArray();
            Check(pb.DisplayOutputs && pins.All(q => pb.Paintable(q.X, q.Y) && q.Y == by + TileBoard.DispH) &&
                  pins.Select(q => (q.X, q.Y)).Distinct().Count() == 8 && !pb.Paintable(bx + 2, by + 2),
                "display puzzle: its outputs are pins below a fixed display box on the board");
            var lv2 = Levels.All().First(l => l.Display && l.Outputs.Length == 2 * TileBoard.DispPins);
            var pb2 = new TileBoard(lv2.Cols, lv2.Rows, lv2.Gap, lv2.Inputs.Length, lv2.Outputs.Length, lv2.Width, lv2.Height, displayOutputs: true);
            var pins2 = Enumerable.Range(0, 16).Select(o => pb2.PinCell(new PinRef(PinKind.LevelOut, o))).ToArray();
            Check(pb2.PuzzleDisplays.Length == 2 && pb2.PuzzleDisplays[1].X == pb2.PuzzleDisplays[0].X + TileBoard.DispW &&
                  pins2.Select(q => (q.X, q.Y)).Distinct().Count() == 16 && pins2.All(q => pb2.Paintable(q.X, q.Y)),
                "display puzzle: two displays stand side by side, tens on the left, with 16 separate pins");

            // puzzle boards are infinite in the game: the display and its pins keep their world cells as the board grows
            var ib = new TileBoard(lvd.Cols, lvd.Rows, lvd.Gap, lvd.Inputs.Length, lvd.Outputs.Length, lvd.Width, lvd.Height, infinite: true, displayOutputs: true);
            (int, int)[] WorldPins(TileBoard b) => Enumerable.Range(0, 8).Select(o => b.PinCell(new PinRef(PinKind.LevelOut, o))).Select(q => (q.X + b.OX, q.Y + b.OY)).ToArray();
            var before = WorldPins(ib);
            var inPinW = ib.PinCell(new PinRef(PinKind.LevelIn, 0));
            bool grew2 = ib.EnsureCovers(ib.OX - 20, ib.OY - 15, ib.OX + ib.Width + 10, ib.OY + ib.Height + 10);
            var (ibx, iby) = ib.PuzzleDisplays[0];
            Check(ib.DisplayOutputs && grew2 && WorldPins(ib).SequenceEqual(before) && !ib.Paintable(ibx + 2, iby + 2) &&
                  WorldPins(ib).All(q => ib.Paintable(q.Item1 - ib.OX, q.Item2 - ib.OY) && ib.Paintable(q.Item1 - ib.OX + 1, q.Item2 - ib.OY)),
                "infinite puzzle: the display keeps its place when the board grows, and its pins have no terminal boxes");

            // a save from when puzzle boards had edges loads onto the infinite board at the same world cells
            var fixedB = new TileBoard(lvd.Cols, lvd.Rows, lvd.Gap, lvd.Inputs.Length, lvd.Outputs.Length, lvd.Width, lvd.Height, displayOutputs: true);
            var fin = fixedB.PinCell(new PinRef(PinKind.LevelIn, 0));
            var fa = fixedB.PinCell(new PinRef(PinKind.LevelOut, 0));
            Paint(fixedB, (fin.X, fin.Y), (fin.X + 3, fin.Y), (fin.X + 3, fa.Y + 3), (fa.X, fa.Y + 3), (fa.X, fa.Y));   // under the display
            var fc0 = new Circuit(lvd.Cols, lvd.Rows, lvd.Inputs.Length, lvd.Outputs.Length);
            fixedB.Compile(fc0);
            var ob = new TileBoard(lvd.Cols, lvd.Rows, lvd.Gap, lvd.Inputs.Length, lvd.Outputs.Length, lvd.Width, lvd.Height, infinite: true, displayOutputs: true);
            ob.SetBounds(0, 0, ob.BaseWidth, ob.BaseHeight);
            ob.LoadGates(fixedB.SerializeGates(), lvd.Inputs.Length, lvd.Outputs.Length);
            bool loaded = ob.Load(fixedB.Serialize());
            ob.EnsureCovers(ob.OX - 10, ob.OY - 5, ob.OX + ob.Width + 10, ob.OY + ob.Height + 5);
            var oc = new Circuit(lvd.Cols, lvd.Rows, lvd.Inputs.Length, lvd.Outputs.Length);
            ob.Compile(oc);
            Check(fc0.OutputDrivers[0] == Node.Input(0) && loaded && oc.OutputDrivers[0] == Node.Input(0),
                "infinite puzzle: a save from a board with edges loads wired the same");

            // locked ROMs and screens keep their world cells too
            var lvm = Levels.All().First(l => l.Blocks.Count > 0);
            var mb = new TileBoard(lvm.Cols, lvm.Rows, lvm.Gap, lvm.Inputs.Length, lvm.Outputs.Length, lvm.Width, lvm.Height, infinite: true, blocks: lvm.Blocks);
            var m0 = mb.PinCell(new PinRef(PinKind.BlockIn, 0, 0));
            var m0w = (m0.X + mb.OX, m0.Y + mb.OY);
            mb.EnsureCovers(mb.OX - 12, mb.OY - 9, mb.OX + mb.Width, mb.OY + mb.Height);
            var m1 = mb.PinCell(new PinRef(PinKind.BlockIn, 0, 0));
            Check((m1.X + mb.OX, m1.Y + mb.OY) == m0w && mb.Block(0).Locked, "infinite puzzle: locked blocks keep their place when the board grows");
        }

        // a sandbox clock: off then on for a half period each, and it survives a save
        {
            string wave = string.Concat(Enumerable.Range(0, 8).Select(s => ClockRate.On(1, s) ? '1' : '0'));
            var json = System.Text.Json.JsonSerializer.Serialize(new CircuitDto { Clocks = [0, 1 + ClockRate.Default] });
            var back = System.Text.Json.JsonSerializer.Deserialize<CircuitDto>(json);
            Check(wave == "00110011" && ClockRate.Period(1) == 4 && back?.Clocks is [0, var r] && r == 1 + ClockRate.Default,
                "clock: half period 2 runs 00110011, and a save keeps which inputs are clocks");
            var bjson = System.Text.Json.JsonSerializer.Serialize(new CircuitDto { Buttons = [1, 3] });
            Check(System.Text.Json.JsonSerializer.Deserialize<CircuitDto>(bjson)?.Buttons is [1, 3] &&
                  System.Text.Json.JsonSerializer.Deserialize<CircuitDto>(json)?.Buttons is null,
                "button: a save keeps which inputs are push buttons, and older saves have none");
        }

        // copy and paste: a gate with fixed pins, wires and a crossing come out the same somewhere else
        {
            var bb = new TileBoard(4, 4, 4, 1, 1, 40, 20);
            var bc = new Circuit(4, 4, 1, 1);
            bb.Place(0, 5, 5);
            bc.Gates[0].Fixed[GateCell.W] = bc.Gates[0].Fixed[GateCell.Z] = true;
            Paint(bb, (2, 6), (4, 6));                      // into pin A (body 5..9, pin A at (4, 6))
            Paint(bb, (2, 12), (8, 12));                    // a horizontal run below the gate...
            Paint(bb, (5, 11), (5, 13));                    // ...crossed by a vertical one
            bb.Set(5, 12, TileBoard.Crossing);
            var bp = bb.Capture(bc, 1, 3, 10, 14)!;
            Check(bp.GateCount == 1 && bp.Cells.Contains('x') && bp.W == 8 && bp.H == 9,      // content spans x 2..9, y 5..13
                $"copy: captured {bp.GateCount} gate, {bp.W}x{bp.H}, crossing kept");
            Check(bb.CheckPaste(bp, 3, 4, 1, 1) == TileBoard.PasteFit.Blocked, "paste: refused on top of the original");
            Check(bb.CheckPaste(bp, 20, 4, 1, 1) == TileBoard.PasteFit.Fits, "paste: fits in free space");
            var json = System.Text.Json.JsonSerializer.Serialize(bp);
            var back = System.Text.Json.JsonSerializer.Deserialize<Blueprint>(json)!;
            var pasted = bb.Paste(back, bc, 20, 4);
            int g = pasted.Single();
            // the paste moved everything by (+18, -1)
            bool same = bb.BodyOrigin(g) == (23, 4) && bc.Gates[g].Fixed.SequenceEqual(bc.Gates[0].Fixed);
            for (int y = 5; y <= 13; y++)
                for (int x = 2; x <= 9; x++)
                    same &= bb.Cell[bb.Index(x, y)] == bb.Cell[bb.Index(x + 18, y - 1)];
            Check(same && bb.PlacedCount == 2, "paste: gate, fixed pins, wires and crossing match the original");
            var removed = bb.DeleteRegion(19, 3, 28, 12);
            Check(removed.SequenceEqual([g]) && bb.PlacedCount == 1 && !bb.Conductive(24, 11) && bb.Conductive(5, 12),
                "delete: removes the selected gate and cells, leaves the rest");
            var full = new TileBoard(1, 1, 4, 1, 1, 40, 20);
            Check(full.CheckPaste(bp, 20, 4, 1, 1) == TileBoard.PasteFit.Fits && full.GateCapacity == 1, "paste: fits when a slot is free");
            full.Place(0, 30, 10);
            Check(full.CheckPaste(bp, 10, 4, 1, 1) == TileBoard.PasteFit.Blocked, "paste: refused with no gate slots left");
        }

        // converting from 3x3 gates: an old blueprint (gate 0's output wired to gate 1's A) still connects when stretched
        {
            var old = new Blueprint
            {
                W = 10, H = 3,
                Cells = "1000110000" + "0000100001" + "0000000000",   // lead into gate 0's A; out (4,1) -> (4,0) -> gate 1's A (5,0)
                Gates = [1, 0, 4, 6, 0, 4],                            // old 3x3 bodies at (1,0) and (6,0), W fixed
            };
            bool kept = LayoutConvert.StretchBlueprintForTest(old);
            var sb = new TileBoard(4, 4, 4, 1, 1, 40, 20);
            var sc = new Circuit(4, 4, 1, 1);
            var pg = sb.Paste(old, sc, 10, 5);
            sb.Compile(sc);
            Check(kept && old.W == 14 && old.H == 5 && pg.Count == 2 && sc.Gates[pg[1]].Drivers[GateCell.A] == Node.Gate(pg[0]),
                $"convert: an old 3x3 blueprint stretches to {old.W}x{old.H} and gate 0 still drives gate 1's A");
        }

        // only placed gates are simulated: an unplaced gate stays at 0 even with W fixed to 1
        {
            var sim = new Circuit(2, 2, 1, 1);
            var board = new TileBoard(2, 2, 4, 1, 1);
            sim.Gates[0].Fixed[GateCell.W] = true;    // not placed
            sim.Gates[1].Fixed[GateCell.W] = true;    // placed
            var o = board.GridOrigin(1);
            board.Place(1, o.X, o.Y);
            board.Compile(sim);
            sim.Step();
            var copy = sim.Clone();
            copy.Gates[0].Output = false;
            copy.Step();
            Check(sim.Active.Length == 1 && !sim.Gates[0].Output && sim.Gates[1].Output && !copy.Gates[0].Output,
                "active gates: only the placed gate is simulated, in copies too");
        }

        // a 2x2 ROM holding XOR, wired on a board: in0 -> column address, in1 -> row address, Q -> the output
        {
            var rb = new TileBoard(1, 1, 4, 2, 1, 40, 30);
            var rc = new Circuit(1, 1, 2, 1);
            var rom = new MemBlock(BlockKind.Rom, 1, 1);
            rom.SetRows(["01", "10"]);
            var in0 = rb.PinCell(new PinRef(PinKind.LevelIn, 0));
            var in1 = rb.PinCell(new PinRef(PinKind.LevelIn, 1));
            int bx = 20, by = in1.Y + 2;
            Check(rb.CanPlaceBlock(-1, BlockKind.Rom, 1, 1, bx, by, 2, 1), "rom: fits on an empty board");
            int b = rb.AddBlock(rom);
            rb.PlaceBlock(b, bx, by);
            Check(!rb.CanPlace(0, bx + 1, by + 1, 2, 1), "rom: a gate can't be placed on it");
            var row = rb.PinCell(new PinRef(PinKind.BlockIn, b, 0));
            var col = rb.PinCell(new PinRef(PinKind.BlockIn, b, 1));
            var q = rb.PinCell(new PinRef(PinKind.BlockOut, b));
            var lo = rb.PinCell(new PinRef(PinKind.LevelOut, 0));
            Paint(rb, (in0.X, in0.Y), (col.X, in0.Y), (col.X, col.Y));
            Paint(rb, (in1.X, in1.Y), (row.X - 2, in1.Y), (row.X - 2, row.Y), (row.X, row.Y));
            Paint(rb, (q.X, q.Y), (lo.X - 2, q.Y), (lo.X - 2, lo.Y), (lo.X, lo.Y));
            rb.Compile(rc);
            bool xor = true;
            for (int m = 0; m < 4; m++)
            {
                rc.Inputs[0] = (m & 1) != 0;
                rc.Inputs[1] = (m & 2) != 0;
                rc.ResetState();
                xor &= rc.Settle(16) && rc.OutputValue(0) == (rc.Inputs[0] ^ rc.Inputs[1]);
            }
            Check(xor && rc.Blocks.Length == 1 && rc.OutputDrivers[0] == Node.Rom(0), "rom: reads the bit at (row, column) on the output");
            rc.Inputs[0] = true; rc.Inputs[1] = false;
            rc.ResetState();
            bool before = rc.OutputValue(0);
            rc.Step();
            Check(!before && rc.OutputValue(0), "rom: Q follows the address one step later, like a gate");
            Check(rb.AllPins(2, 1).Count(p => p.Kind == PinKind.BlockIn && p.Index == b) == 2,
                "rom: read only - its only inputs are its address pins");

            Check(rb.ResizeBlock(b, 2, 1, 2, 1) && rb.Block(b).Mem.Rows().SequenceEqual(["0100", "1000"]),
                "rom: resizing keeps the bits that still fit");
        }

        // packaged chips: a puzzle's routed solution, packaged, behaves exactly like the board it came from
        {
            (TileBoard T, Circuit C) Routed(string id)
            {
                var lv = Levels.All().First(l => l.Id == id);
                var sol = Build(lv, Solutions[id]);
                var t = Router.Solve(lv, sol, 3000, lv.Width, lv.Height)!.Value.Board;
                var c = new Circuit(lv.Cols, lv.Rows, lv.Inputs.Length, lv.Outputs.Length);
                for (int g = 0; g < c.Gates.Length; g++) Array.Copy(sol.Gates[g].Fixed, c.Gates[g].Fixed, GateCell.PinCount);
                t.Compile(c);
                return (t, c);
            }
            ChipDef? Pack(TileBoard t, Circuit c, string name)
            {
                var (def, err) = t.Package(c, 0, 0, t.Width - 1, t.Height - 1, i => "I" + i, o => "O" + o);
                if (def is null) { Check(false, $"chip: packaging {name} failed: {err}"); return null; }
                def.Name = name;
                return def;
            }
            // a circuit holding only the chip, its pins wired to the circuit's inputs and outputs
            Circuit Alone(ChipDef def)
            {
                var c = new Circuit(1, 1, def.Inputs.Count, def.Outputs.Count);
                var inst = new ChipInst(def);
                for (int k = 0; k < def.Inputs.Count; k++) inst.InDrivers[k] = Node.Input(k);
                c.SetChips([inst]);
                for (int k = 0; k < def.Outputs.Count; k++) c.OutputDrivers[k] = Node.Chip(inst.OutBase + k);
                return c;
            }
            // drives both with the same random inputs, sometimes resetting, and compares outputs after every step
            bool Same(Circuit a, Circuit b, int seed)
            {
                var rng = new Random(seed);
                Array.Clear(a.Inputs); Array.Clear(b.Inputs);
                a.ResetState(); b.ResetState();
                for (int step = 0; step < 300; step++)
                {
                    if (rng.Next(40) == 0) { a.ResetState(); b.ResetState(); }
                    if (rng.Next(3) == 0)
                        for (int k = 0; k < a.Inputs.Length; k++) a.Inputs[k] = b.Inputs[k] = rng.Next(2) == 1;
                    for (int k = 0; k < a.OutputDrivers.Length; k++)
                        if (a.OutputValue(k) != b.OutputValue(k)) return false;
                    a.Step(); b.Step();
                }
                return true;
            }

            var (ft, fc) = Routed("full");
            if (Pack(ft, fc, "FULL ADDER") is { } full)
            {
                Check(full.Inputs.Count == 3 && full.Outputs.Count == 2 && full.GateCount == fc.UsedCount(),
                    $"chip: a full adder packages to 3 in, 2 out, {full.GateCount} gates");
                Check(Same(fc, Alone(full), 1), "chip: the full adder chip matches its board step for step");
                var json = System.Text.Json.JsonSerializer.Serialize(full);
                var back = System.Text.Json.JsonSerializer.Deserialize<ChipDef>(json)!;
                Check(Same(fc, Alone(back), 2), "chip: a saved and reloaded chip still matches");
            }
            var (tt, tc) = Routed("toggle");
            if (Pack(tt, tc, "TOGGLE") is { } toggle)
                Check(Same(tc, Alone(toggle), 3), "chip: a sequential circuit (toggle) packages with its timing and memory");

            var (nt, nc) = Routed("not");
            if (Pack(nt, nc, "NOT") is { } not)
            {
                // two NOT chips in a row on a fresh board, then that board packaged: a chip made of chips
                var b = new TileBoard(1, 1, 4, 1, 1, 60, 30);
                var ip = b.PinCell(new PinRef(PinKind.LevelIn, 0));
                var op = b.PinCell(new PinRef(PinKind.LevelOut, 0));
                var (bw, _) = TileBoard.ChipBox(not);
                int x1 = 20, x2 = x1 + bw + 6, y = ip.Y - 1;
                Check(b.CanPlaceChip(-1, not, x1, y, 1, 1), "chip: fits on an empty board");
                int k1 = b.AddChip(not); b.PlaceChip(k1, x1, y);
                int k2 = b.AddChip(not);
                Check(!b.CanPlaceChip(k2, not, x1 + 2, y + 1, 1, 1), "chip: can't overlap another chip");
                b.PlaceChip(k2, x2, y);
                var in1 = b.PinCell(new PinRef(PinKind.ChipIn, k1, 0));
                var out1 = b.PinCell(new PinRef(PinKind.ChipOut, k1, 0));
                var in2 = b.PinCell(new PinRef(PinKind.ChipIn, k2, 0));
                var out2 = b.PinCell(new PinRef(PinKind.ChipOut, k2, 0));
                Paint(b, (ip.X, ip.Y), (in1.X, in1.Y));
                Paint(b, (out1.X, out1.Y), (in2.X, in2.Y));
                Paint(b, (out2.X, out2.Y), (op.X - 2, out2.Y), (op.X - 2, op.Y), (op.X, op.Y));
                var bc = new Circuit(1, 1, 1, 1);
                int shorts = b.Compile(bc);
                bool delay = shorts == 0 && bc.Chips.Length == 2;
                bc.Inputs[0] = false; bc.ResetState();
                for (int s = 0; s < 4; s++) bc.Step();
                bool start = bc.OutputValue(0);
                bc.Inputs[0] = true;
                bc.Step();
                bool after1 = bc.OutputValue(0);
                bc.Step();
                delay &= !start && !after1 && bc.OutputValue(0);
                Check(delay, "chip: two NOT chips wired in a row pass the input through two steps later");
                if (Pack(b, bc, "BUFFER") is { } buf)
                {
                    Check(buf.GateCount == 2 * not.GateCount, $"chip: a chip of chips holds their gates ({buf.GateCount})");
                    Check(Same(bc, Alone(buf), 4), "chip: the chip made of chips matches its board step for step");
                }
                var copy = new TileBoard(1, 1, 4, 1, 1, 60, 30);
                copy.LoadChips(b.SerializeChips());
                copy.Load(b.Serialize());
                var cc = new Circuit(1, 1, 1, 1);
                copy.Compile(cc);
                Check(cc.Chips.Length == 2 && Same(bc, cc, 5), "chip: chips on a saved board come back wired");

                // copy and paste: the two chips and the wire between them, onto an empty board
                var bpc = b.Capture(bc, x1 - 1, y - 1, x2 + bw, y + 5)!;
                Check(bpc.ChipCount == 2, $"chip blueprint: a selection takes the chips inside it ({bpc.ChipCount})");
                var bpj = System.Text.Json.JsonSerializer.Deserialize<Blueprint>(System.Text.Json.JsonSerializer.Serialize(bpc))!;
                Check(bpj.ChipCount == 2 && bpj.Chips![0].Def.GateCount == not.GateCount, "chip blueprint: chips survive saving the blueprint");
                Check(b.CheckPaste(bpj, 0, y - 1, 1, 1) == TileBoard.PasteFit.Blocked || b.CheckPaste(bpj, x1 - 1, y, 1, 1) == TileBoard.PasteFit.Blocked,
                    "chip blueprint: can't paste chips over other chips");
                var pb = new TileBoard(1, 1, 4, 1, 1, 60, 30);
                var pfit = pb.CheckPaste(bpj, 20, 12, 1, 1);
                Check(pfit != TileBoard.PasteFit.Blocked, $"chip blueprint: fits on an empty board ({pfit})");
                pb.Paste(bpj, new Circuit(1, 1, 1, 1), 20, 12);
                var pc = new Circuit(1, 1, 1, 1);
                int pshorts = pb.Compile(pc);
                Check(pshorts == 0 && pc.Chips.Length == 2 && pc.Chips.Count(ch => ch.InDrivers[0].Kind == NodeKind.Chip) == 1,
                    "chip blueprint: pasted chips come back wired to each other");
                var cutB = new TileBoard(1, 1, 4, 1, 1, 60, 30);
                cutB.Paste(bpj, new Circuit(1, 1, 1, 1), 20, 12);
                cutB.DeleteRegion(19, 11, 20 + bpj.W, 12 + bpj.H);
                Check(cutB.PlacedChips == 0, "chip blueprint: cutting a selection removes its chips");

                var (e1, err1) = b.Package(bc, x1, y, x2 - 1, y + 4, i => "I", o => "O");
                Check(e1 is null && err1!.Contains("output"), "chip: refused without an output terminal in the selection");
                b.RemoveChip(k2);
                var rc = new Circuit(1, 1, 1, 1);
                b.Compile(rc);
                Check(rc.Chips.Length == 1, "chip: removed chips leave the circuit");
            }
        }

        // a screen: while WE is 1 it writes D to the addressed pixel; it has no output, so it can't be read back
        {
            var sc = new Circuit(1, 1, 4, 0);
            var scr = new MemBlock(BlockKind.Screen, 1, 1);   // pins R0, C0, D, WE
            for (int k = 0; k < 4; k++) scr.Drivers[k] = Node.Input(k);
            sc.SetBlocks([scr]);
            sc.Inputs[0] = true; sc.Inputs[1] = false; sc.Inputs[2] = true;   // row 1, column 0, D = 1, WE = 0
            sc.Step();
            bool noWrite = !scr.Bits.Any(v => v);
            sc.Inputs[3] = true;
            sc.Step();
            sc.Inputs[3] = false; sc.Inputs[0] = false;
            sc.Step();
            Check(noWrite && scr.Rows().SequenceEqual(["00", "10"]), "screen: writes D at the address only while WE is 1");
            var copy = sc.Clone();
            copy.ResetState();
            Check(scr.Bits[2] && !copy.Blocks[0].Bits[2], "screen: a copy simulates apart, and reset clears it");
            var g = new Circuit(1, 1, 0, 0);
            g.Gates[0].Fixed[GateCell.W] = true;
            var s2 = new MemBlock(BlockKind.Screen, 0, 0);
            s2.Drivers[s2.PinWE] = Node.Gate(0);
            g.SetBlocks([s2]);
            Check(g.UsedCount() == 1, "screen: a gate wired only to a screen counts as used");

            var sb = new TileBoard(1, 1, 4, 0, 0, 40, 30);
            int sbi = sb.AddBlock(new MemBlock(BlockKind.Screen, 3, 2));
            sb.PlaceBlock(sbi, 10, 10);
            Check(sb.AllPins(0, 0).All(p => p.Kind != PinKind.BlockOut) && sb.AllPins(0, 0).Count(p => p.Kind == PinKind.BlockIn) == 2 + 3 + 2,
                "screen: write only - address, D and WE pins, and no output");
        }

        // a puzzle's blocks are locked; a level row can check what its screen shows
        {
            var lv = new Level
            {
                Id = "screen-test", Name = "", Description = "", Inputs = ["D"], Outputs = [], Cols = 1, Rows = 1,
                Blocks = [new LevelBlock(BlockKind.Rom, 1, 0, 4, 4, ["10"]), new LevelBlock(BlockKind.Screen, 0, 0, 14, 4)],
                Tests = [new TestRow([true], []) { Screens = [["1"]] }, new TestRow([false], []) { Screens = [["0"]] }],
            };
            var lb = new TileBoard(1, 1, 4, 1, 0, 30, 20, blocks: lv.Blocks);
            Check(lb.BlockSlots == 2 && lb.IsBlockPlaced(0) && lb.Block(0).Mem.Rows().SequenceEqual(["10"]) &&
                  !lb.CanPlaceBlock(0, BlockKind.Rom, 1, 0, 5, 5, 1, 0) && !lb.ResizeBlock(0, 2, 0, 1, 0),
                "locked: a puzzle's ROM is on the board with its contents, and can't be moved or resized");
            lb.RemoveBlock(1);
            lb.Clear();
            lb.LoadBlocks(null);
            Check(lb.IsBlockPlaced(0) && lb.IsBlockPlaced(1) && lb.SerializeBlocks() is null,
                "locked: removing, clearing and loading leave a puzzle's blocks, and saves don't include them");
            var lc = new Circuit(1, 1, 1, 0);
            lb.Compile(lc);
            var screen = lc.Blocks[1];
            screen.Drivers[screen.PinD] = Node.Input(0);
            screen.Drivers[screen.PinWE] = Node.Input(0);   // lit by a 1 row; each row of a combinational level starts from a reset
            Verifier.Run(lc, lv, out int f1);
            var bad = new Level { Id = lv.Id, Name = "", Description = "", Inputs = lv.Inputs, Outputs = [], Cols = 1, Rows = 1, Blocks = lv.Blocks,
                Tests = [new TestRow([true], []) { Screens = [["0"]] }] };
            Verifier.Run(lc, bad, out int f2);
            Check(f1 == 0 && f2 == 1, "screen rows: a row passes when the screen shows the wanted picture and fails when not");
            var mirror = Levels.All().First(l => l.Id == "mirror");
            var straight = Build(mirror, ["b0: R1=i0 R0=i1 C1=i2 C0=i3", "b1: R1=i0 R0=i1 C1=i2 C0=i3 D=r0 WE=i4"]);
            Verifier.Run(straight, mirror, out int f3);
            Check(f3 > 0, $"mirror: copying the picture without flipping it fails ({f3} rows wrong)");
        }

        // saving: the player's ROM (with its bits) and screen come back where they were
        {
            var a = new TileBoard(1, 1, 4, 0, 0, 30, 20, infinite: true, freeTerminals: true);
            var rom = new MemBlock(BlockKind.Rom, 2, 1);
            rom.SetRows(["1001", "0110"]);
            a.PlaceBlock(a.AddBlock(rom), 3, 4);
            a.PlaceBlock(a.AddBlock(new MemBlock(BlockKind.Screen, 4, 3)), 3, 16);
            var json = System.Text.Json.JsonSerializer.Serialize(a.SerializeBlocks());
            var back = new TileBoard(1, 1, 4, 0, 0, 30, 20, infinite: true, freeTerminals: true);
            back.LoadBlocks(System.Text.Json.JsonSerializer.Deserialize<List<BlockDto>>(json));
            Check(back.BlockSlots == 2 && back.Block(0).Mem.Rows().SequenceEqual(["1001", "0110"]) && back.BlockOrigin(0) == a.BlockOrigin(0) &&
                  back.Block(1).Mem is { IsRom: false, W: 16, H: 8 } && back.BlockOrigin(1) == a.BlockOrigin(1),
                "save: ROM contents, sizes and positions round trip");
        }

        Console.WriteLine(failed == 0 ? "Tile tests pass." : $"{failed} tile check(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Makes cells conductive along straight segments between the given corner points.</summary>
    static void Paint(TileBoard t, params (int X, int Y)[] corners)
    {
        for (int i = 0; i + 1 < corners.Length; i++)
        {
            var (x, y) = corners[i];
            var to = corners[i + 1];
            t.Set(x, y, TileBoard.Wire);
            while ((x, y) != to)
            {
                x += Math.Sign(to.X - x);
                if (x == to.X) y += Math.Sign(to.Y - y);
                t.Set(x, y, TileBoard.Wire);
            }
        }
    }
    static Circuit Build(Level level, string[] spec)
    {
        var c = new Circuit(level.Cols, level.Rows, level.Inputs.Length, level.Outputs.Length);
        // the level's locked ROMs and screens; "b1: D=r0 WE=i4" wires block 1's pins by name
        c.SetBlocks(level.Blocks.Select(lb =>
        {
            var m = new MemBlock(lb.Kind, lb.LogW, lb.LogH);
            if (lb.Kind == BlockKind.Rom) m.SetRows(lb.Rom);
            return m;
        }));
        static Node Parse(string s) => ParseNode(s);
        foreach (var line in spec)
        {
            if (line.StartsWith('o'))
            {
                var parts = line.Split('=');
                c.OutputDrivers[int.Parse(parts[0][1..])] = Parse(parts[1]);
                continue;
            }
            var head = line.Split(':');
            if (head[0].StartsWith('b'))
            {
                var blk = c.Blocks[int.Parse(head[0][1..])];
                foreach (var token in head[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = token.Split('=');
                    int pin = Enumerable.Range(0, blk.PinCount).First(k => blk.PinName(k) == kv[0]);
                    blk.Drivers[pin] = Parse(kv[1]);
                }
                continue;
            }
            var gate = c.Gates[int.Parse(head[0])];
            foreach (var token in head[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = token.Split('=');
                int pin = "ABWXYZ".IndexOf(kv[0][0]);
                if (kv[1] is "0" or "1") gate.Fixed[pin] = kv[1] == "1";
                else gate.Drivers[pin] = Parse(kv[1]);
            }
        }
        return c;
    }

    /// <summary>
    /// Dev aid (--convert-save): converts the save at MUX_SAVE_PATH from 3x3 to 5x5 gates like the game does on
    /// start, then lays out each puzzle's converted board and runs its tests.
    /// </summary>
    public static int ConvertSave()
    {
        var save = SaveData.Load();
        if (save.Layout >= SaveData.CurrentLayout) { Console.WriteLine("Already converted."); return 0; }
        var report = LayoutConvert.Migrate(save);
        save.Write();
        Console.WriteLine(report);
        foreach (var level in Levels.All())
        {
            if (!save.Circuits.TryGetValue(level.Id, out var dto)) { Console.WriteLine($"{level.Id,-8} (no board)"); continue; }
            var c = new Circuit(level.Cols, level.Rows, level.Inputs.Length, level.Outputs.Length);
            var t = new TileBoard(level.Cols, level.Rows, level.Gap, level.Inputs.Length, level.Outputs.Length, level.Width, level.Height, displayOutputs: level.Display);
            dto.ApplyTo(c);
            t.LoadGates(dto.GatePos, level.Inputs.Length, level.Outputs.Length);
            bool loaded = t.Load(dto.Tiles);
            t.Compile(c);
            Verifier.Run(c, level, out int failures);
            Console.WriteLine($"{level.Id,-8} {(loaded ? "" : "(empty) ")}{c.UsedCount()} gates, {level.Tests.Count - failures}/{level.Tests.Count} tests pass");
        }
        return report.Mismatches == 0 ? 0 : 1;
    }

    static Node ParseNode(string s) => s[0] switch
    {
        'g' => Node.Gate(int.Parse(s[1..])),
        'r' => Node.Rom(int.Parse(s[1..])),   // a ROM's output, by its index among the level's blocks
        _ => Node.Input(int.Parse(s[1..])),
    };
}
