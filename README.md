# GATE

A logic puzzle game in C# (.NET 8), rendered with Vulkan through Silk.NET.

The board is a 2D grid of identical **gates**. Each gate has six inputs and one output:

| A | B | output |
|---|---|--------|
| 0 | 0 | W |
| 0 | 1 | X |
| 1 | 0 | Y |
| 1 | 1 | Z |

Each gate is drawn as a square: A and B on the left, W and X on top, Y and Z on the bottom, and the output on the right. A line inside the square shows which data pin is currently selected. A and B choose which of W, X, Y, Z goes to the output. An unwired input is a hollow ring that holds a fixed value (grey = 0, green = 1); click it to toggle. Any input can be wired instead, including W..Z, so a single gate can work as a 4:1 multiplexer. Wire gates together to make each level's outputs match its truth table.

## Build & run

Requirements: .NET 8 SDK, and the Vulkan SDK (for `glslc`; found through `%VULKAN_SDK%` or on `PATH`).

```powershell
dotnet run
```

Options:

- `dotnet run -- --validate` turns on the Khronos validation layer and logs its messages to the console.
- `dotnet run -- --selftest` checks a built-in reference solution for every level.
- `dotnet run -- --seed-solutions <levelId>` writes the reference solutions into the save file. This is for development: set `GATE_SAVE_PATH` to a scratch file first so your own save isn't overwritten.

Wires are routed automatically on orthogonal paths using A* on a grid (`Src/Router.cs`). The router avoids gate bodies, penalises bends, overlaps and corners on other wires, and lets wires from the same output share segments. Branch points are marked with a dot.

Progress and circuits are saved to `%LOCALAPPDATA%\GateGame\save.json`.

## Controls

| Action | How |
|---|---|
| Wire | Drag from an output (gate output or input terminal) to an input, or the other way |
| Move a wire | Drag it off the input it's attached to |
| Toggle a fixed value | Click an unwired gate input |
| Toggle a level input | Click its terminal |
| Delete | Right-click a wire, input pin, output pin (all its wires) or gate body (clears the gate) |
| Run tests | `T` / Enter |
| Undo | Ctrl+Z |
| Pause / step | Space / `S` |
| Reset gate states | `R` |
| Sim speed | `1`-`4` |
| Levels menu | Esc / `L`; `N` / `P` for next/previous level |

Clicking a row of the truth table loads its inputs, so you can watch the circuit handle that case.

## Simulation rules

All gates update at the same time, one step per tick, so each gate adds one step of delay. Feedback loops are allowed, which makes memory possible (D latch, toggle flip-flop, counter levels). In tests, a combinational level resets every gate to 0 before each row, then lets the circuit settle (up to 256 steps). A circuit that never settles fails that row as *oscillating*. Sequential levels reset once and then run the rows in order.

## Layout

- `Src/Rendering/VulkanRenderer.cs`: instance, device, swapchain, 4x MSAA render pass, a single alpha-blended triangle pipeline, and per-frame vertex buffers
- `Src/Rendering/Batch2D.cs`, `Font5x7.cs`: shapes, bezier wires, and bitmap text drawn as triangles
- `Src/Sim/`: the circuit model, simulator, verifier, levels and save data
- `Src/Game.cs`: board layout, input handling, and UI
- `Shaders/`: GLSL compiled to SPIR-V at build time and embedded in the assembly
