# NOT

A third logic puzzle game, built in 3D out of cubes. C# (.NET 8), drawn with Vulkan. It uses the shared 2D batch, font and shaders from `..\Shared` for the HUD, and adds its own renderer (`Src\Render\Renderer3D.cs`) with a depth buffer and lit 3D shaders (`Shaders\mesh.*`).

## The cubes

Every piece is a cube in a box of cells. Neighbouring cubes join only when **both** have a connector on the faces that touch.

| Cube | Key | What it does |
|---|---|---|
| NOT | 1 | The only gate. It reads its back face and drives its front face with the opposite: input off, output on; input on, output off. Arrows on its sides point from input to output. |
| STRAIGHT | 2 | Joins two opposite faces. |
| BEND | 3 | Joins two neighbouring faces. |
| TEE | 4 | Joins three faces in a plane. |
| CORNER | 5 | Joins three faces that meet at a corner. |
| PLUS | 6 | Joins four faces in a plane. |
| CROSS | 7 | Two straight paths crossing without touching. |
| TWIN BEND | 8 | Two separate bends, back to back. |
| CROSS 3 | 9 | Three straight paths, one on each axis, all apart. |
| HUB | 0 | Joins all six faces. |
| SOURCE | I (sandbox) | Drives its front face with a puzzle input. |
| DEST | O (sandbox) | Reads its back face as a puzzle output. |

Every cube can be turned to any of its 24 orientations. A NOT takes one simulation step, so loops make memory (or, a NOT feeding itself, an oscillator).

**Wired-OR:** a net is on when any of its drivers (sources, NOT outputs) is on, so joining two signals makes an OR, and with NOT that's every logic function. Joining works both ways: after A joins B, everything on A's wire reads A or B. To use a signal alone *and* in an OR, copy it first with two NOTs in a row.

## Levels

24 puzzles in three chapters of eight. Each puzzle opens when the one before it is solved.

1. **First cubes:** a wire, a turn, a climb, a split, NOT, OR, a swap on one floor (it needs a CROSS) and NOR.
2. **Logic:** NAND, AND, IMPLY, a signal and its opposite, COPY (the two-NOT copy), INHIBIT, AND3 and a NOR of three signals coming from three sides.
3. **Machines:** a set/reset latch, AND & OR together, APART, XOR, SAME, SELECT, a held bit with enable, and a half adder.

Each has a truth table and a par count of NOT cubes. TEST (or Enter) runs every row: combinational puzzles start each row from reset; the two memory puzzles run the rows in order and keep their state. A row counts only when the circuit settles. Click a row (or Up/Down) to load its inputs; the destinations get a green or red frame.

**SANDBOX** is an open 15 x 9 x 15 box where you place your own sources and destinations (I and O). Ctrl+click a source, or its button in the side panel, to switch it.

## Build & run

From this folder (requires the .NET 8 SDK and the Vulkan SDK for `glslc`, as for GATE and GATES):

```powershell
dotnet run
```

- `dotnet run -- --selftest` checks a reference netlist for every level (within par), the 24 orientations and each kind's distinct turns, and real boards: lines of straights, crossings, a hub, a NOT the right and wrong way round, a climb of bends, a swap through a crossing, a wired-OR, an oscillating NOT and saving.
- `dotnet run -- --validate` turns on the Vulkan validation layer.

Progress and boards are saved to `%LOCALAPPDATA%\NotGame\save.json`; set `NOT_SAVE_PATH` to use another file.

## Controls

| Action | How |
|---|---|
| Choose a cube | 1-9, 0 (I and O in the sandbox), or click it in the panel |
| Place | Click a face to put a cube against it, or click the floor you're building on |
| Remove | Right-click, Delete or X |
| Turn | R about the vertical axis, T tips it toward you, G rolls it (Shift turns the other way). Over a placed cube, turns that cube; elsewhere, the next one |
| Copy a cube's kind and turn | P over it |
| Floor to build on | Q / E |
| Camera | Right-drag orbits, middle-drag pans, wheel zooms, Left/Right arrows orbit, Home resets |
| Switch a source | Ctrl+click it |
| Undo / redo | Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) |
| Test / levels | Enter / L; PageUp and PageDown change level |
| Simulation | Space pauses, `.` steps once while paused, `[` `]` change the speed |
