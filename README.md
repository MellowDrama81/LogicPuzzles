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

## Tile wiring (prototype, `tile-wiring` branch)

The board is a grid of tiles. Each gate takes up 3×3 tiles, with `Level.Gap` free tiles between gates (default 4). You paint wires onto the free tiles. Each tile remembers which of its four sides carry wire, and two neighbouring tiles connect when both have the side facing each other. `Src/TileBoard.cs` turns the tiles into nets and writes them into the circuit's wiring, so the simulator is unchanged.

- **Crossings:** painting straight across a straight wire makes a crossing (drawn as a bridge), and the two signals stay separate. Turning or stopping on a wire joins it. Click a 4-way tile to switch it between crossing and junction (junctions get a dot).
- **Short circuits:** a net with more than one driver (gate outputs or level inputs) is shown in red. Its inputs are left undriven, so the tests fail.

`Src/Router.cs` (A* orthogonal routing) isn't used on this branch. It's kept for a future auto-route tool that paints tiles for you.

Progress and circuits are saved to `%LOCALAPPDATA%\GateGame\save.json`.

## Controls

| Action | How |
|---|---|
| Paint wire | Left-drag across tiles; start on a pin or terminal to attach to it, drag into a pin to connect it |
| Crossing / junction | Paint straight over a wire to cross it, end or turn on it to join; click a 4-way tile to toggle |
| Erase | Right-click or right-drag over tiles; right-click a pin to disconnect it |
| Toggle a fixed value | Click an unwired gate input |
| Toggle a level input | Click its terminal |
| Reset a gate's fixed values | Right-click the gate |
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
