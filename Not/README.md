# NOT

A third logic puzzle game, built in 3D out of cubes. C# (.NET 8), drawn with Vulkan. It uses the shared 2D batch, font and shaders from `..\Shared` for the HUD, and adds its own renderer (`Src\Render\Renderer3D.cs`) with a depth buffer and lit 3D shaders (`Shaders\mesh.*`).

## The cubes

Every piece is a cube in a space of cells ten floors high and endless in length and width. A grid on the ground (and on the floor you're building on) fades out around the camera. Neighbouring cubes join only when **both** have a connector on the faces that touch.

| Cube | Key | What it does |
|---|---|---|
| WIRE | 1 | Drawn, not placed: drag from cube to cube and each step links the two cells. A wire cube joins every one of its links to every other, so its shape (straight, bend, tee, up to all six faces) is whatever you drew through it. There are no crossings inside a cube: paths cross by passing over or under each other. |
| NOT | 2 | The only gate. It reads its back face and drives its front face with the opposite: input off, output on; input on, output off. Arrows on its sides point from input to output. Click a straight wire with NOT to drop one into it, lined up with the wire. |
| SOURCE | I (sandbox) | Drives its front face with a puzzle input. |
| DEST | O (sandbox) | Reads its back face as a puzzle output, and lights up when its signal is on. In the sandbox, C (Shift+C back) changes its colour, as do the swatches in the side panel for the next one; a puzzle's outputs keep the colour the level gives them. |

### Drawing wires

- **Drag** from a cube, or from the floor you're building on, to draw. The wire follows the mouse across that floor, and links into a NOT, source or destination only through a pin. Its two ends also join any pin that faces them, so a drag can start or end in the cell in front of a pin.
- **Drag back** over the last cell to take that step back. **Esc** while dragging cancels the whole stroke.
- **The wheel** (or **E / Q**) changes the floor you build on; while dragging, the wire steps up or down with it.
- **Click** a cell without dragging to join it to the wire (or a pin facing it) directly above and below; a see-through bar shows the join first. Clicking an empty cell above a wire makes a riser down to it.
- **Shift-drag** cuts the links it crosses, and **Shift-click** cuts a cell's links up and down. Wire cubes left with no links disappear.
- **Right-click** removes a whole cube; the wires next to it drop their links to it.
- A whole stroke is one undo step.

NOT, source and destination cubes turn to any of their 24 orientations. A NOT takes one simulation step, so loops make memory (or, a NOT feeding itself, an oscillator).

**Wired-OR:** a net is on when any of its drivers (sources, NOT outputs) is on, so joining two signals makes an OR, and with NOT that's every logic function. Joining works both ways: after A joins B, everything on A's wire reads A or B. To use a signal alone *and* in an OR, copy it first with two NOTs in a row.

## Levels

24 puzzles in three chapters of eight. Each puzzle opens when the one before it is solved.

1. **First cubes:** a wire, a turn, a climb, a split, NOT, OR, a swap (one path bridges over the other) and NOR.
2. **Logic:** NAND, AND, IMPLY, a signal and its opposite, COPY (the two-NOT copy), INHIBIT, AND3 and a NOR of three signals coming from three sides.
3. **Machines:** a set/reset latch, AND & OR together, APART, XOR, SAME, SELECT, a held bit with enable, and a half adder.

Each has a truth table and a par count of NOT cubes. TEST (or Enter) runs every row: combinational puzzles start each row from reset; the two memory puzzles run the rows in order and keep their state. A row counts only when the circuit settles. Click a row (or Up/Down) to load its inputs; the destinations get a green or red frame.

**SANDBOX** is open space where you place your own sources and destinations (I and O). Ctrl+click a source, or its button in the side panel, to switch it.

## Build & run

From this folder (requires the .NET 8 SDK and the Vulkan SDK for `glslc`, as for GATE and GATES):

```powershell
dotnet run
```

- `dotnet run -- --selftest` checks a reference netlist for every level (within par), the 24 orientations and each kind's distinct turns, and real boards: straight wires, a plus, a hub, a NOT the right and wrong way round, a climb, a swap with one path bridging over the other, a wired-OR, an oscillating NOT, drawing, cutting and removing links, dropping a NOT into a drawn wire, saving, and loading an old save with fixed-shape cubes.
- `dotnet run -- --validate` turns on the Vulkan validation layer.

Progress and boards are saved to `%LOCALAPPDATA%\NotGame\save.json`; set `NOT_SAVE_PATH` to use another file.

## Controls

| Action | How |
|---|---|
| Choose a cube | 1 WIRE, 2 NOT (I and O in the sandbox), or click it in the panel |
| Draw a wire | Drag; drag back to step back; wheel (or E / Q) while dragging to climb; Esc cancels |
| Join to the wire above / below | Click the cell |
| Cut links | Shift-drag; Shift-click cuts up and down |
| Place a NOT (or source, destination) | Click a face to put it against it, click the floor you're building on, or click a straight wire |
| Remove | Right-click, Delete or X |
| Turn | R about the vertical axis, T tips it toward you, G rolls it (Shift turns the other way). Over a placed NOT, turns it; elsewhere, the next one |
| Copy a cube's kind and turn | P over it |
| Destination colour (sandbox) | C over it, Shift+C back; the panel swatches set the next one's |
| Floor to build on | Wheel, or Q / E |
| Camera | Right-drag orbits, middle-drag pans, Ctrl+wheel or + / - zooms, Left/Right arrows orbit, Home resets |
| Switch a source | Ctrl+click it |
| Undo / redo | Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) |
| Test / levels | Enter / L; PageUp and PageDown change level |
| Simulation | Space pauses, `.` steps once while paused, `[` `]` change the speed |
