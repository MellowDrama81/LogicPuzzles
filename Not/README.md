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

### Copy and paste

- **SELECT (3)**, then drag out a box on the floor you're building on. Scroll (or Q / E) while dragging to make it taller. Ctrl+A selects everything you've built.
- **Ctrl+C** copies the box, **Ctrl+X** cuts it, **Delete** clears it. A puzzle's own sources and destinations are never copied or removed.
- **Ctrl+V** shows the copy under the mouse, its bottom on the floor you're building on (scroll to move it up or down). R, T and G turn it. Click to put it down; it turns red where something is in the way. Shift+click keeps pasting. Esc stops.
- The copy is kept when you change level, so you can carry a circuit from one puzzle to another. Sources and destinations only paste in the sandbox, where they take new numbers.

### Blueprints

Blueprints are named pieces you keep for good, in every level. Select a box and press **Ctrl+B** (or **SAVE AS BLUEPRINT** in the side panel) to save it under a name; with nothing selected, Ctrl+B saves what you last copied. **B** (or **BLUEPRINTS** in the top bar) lists them: click one to pick it up, then click to place as many copies as you like (R, T and G turn it, Esc puts it away), and **DELETE** asks once more before removing one. Each blueprint is a file in the `blueprints` folder beside the save file.

NOT, source and destination cubes turn to any of their 24 orientations. A NOT takes one simulation step, so loops make memory (or, a NOT feeding itself, an oscillator).

**Wired-OR:** a net is on when any of its drivers (sources, NOT outputs) is on, so joining two signals makes an OR, and with NOT that's every logic function. Joining works both ways: after A joins B, everything on A's wire reads A or B. To use a signal alone *and* in an OR, copy it first with two NOTs in a row.

## Levels

64 puzzles in eight chapters of eight, each harder than the last. Each puzzle opens when the one before it is solved; the level list (L) shows one chapter at a time, with Left / Right to change chapter.

1. **First cubes:** a wire, a turn, a climb, a split, NOT, OR, a swap (one path bridges over the other) and NOR.
2. **Logic:** NAND, AND, IMPLY, a signal and its opposite, COPY (the two-NOT copy), INHIBIT, AND3 and a NOR of three signals coming from three sides.
3. **Several outputs:** two NOTs, AND & OR together, APART, XOR, SAME, a half adder, a half subtractor and COMPARE (less, same, more).
4. **Three inputs:** (A and B) or C, SELECT, MAJORITY, ALL ALIKE, a 2-to-4 DECODER, ONLY ONE, PARITY and a full adder.
5. **Four inputs:** AND4, GREATER and EQUAL on two-bit numbers, a FOUR-WAY SELECT, INCREMENT, PRIME, PARITY 4 and a two-bit adder.
6. **Memory:** a set/reset latch, one where RESET WINS (even when both let go at once), HOLD, READ / WRITE, a two-bit REGISTER, IN ORDER, an edge-triggered FLIP-FLOP and TOGGLE.
7. **Arithmetic:** the BIGGER ONE of two numbers, a full subtractor, NEGATE, MULTIPLY, COMPARE TWO BITS, a two-bit subtractor, COUNT ONES and a three-bit adder.
8. **Clockwork:** RUNNING PARITY, SHIFT, a GRAY COUNTER, COUNTER, COUNTDOWN, PAUSE, a THREE-BIT COUNTER and an ACCUMULATOR.

Each has a truth table and a par count of NOT cubes. TEST (or Enter) runs every row: combinational puzzles start each row from reset; the memory and clockwork puzzles run the rows in order and keep their state. A row counts only when the circuit settles. Click a row (or Up/Down) to load its inputs; the destinations get a green or red frame. A long table scrolls with the wheel.

Every NOT starts on, so a loop that nothing forces can flicker forever. The clocked puzzles have a CLR input that is on for their first rows: wire it into each memory so the whole machine starts settled.

Every par is met by a reference solution that `--selftest` checks; the smaller ones are the fewest an exhaustive search of loop-free circuits could find. A useful way to count: a net that several NOTs read is a NAND of the nets those NOTs read, at one NOT per input, and any number of NOTs may read one net.

**SANDBOX**, picked from the title screen, is open space where you place your own sources and destinations (I and O). Ctrl+click a source, or its button in the side panel, to switch it.

The sandbox board saves itself as you go. **SAVE** keeps a copy under a name you type (letters, digits, spaces, - and _), and **LOAD** lists your saved designs: click one to open it (Ctrl+Z goes back to what you had), **COPY** takes it to paste with Ctrl+V, here or in a puzzle, and **DELETE** asks once more before removing it. Each design is a file in the `designs` folder beside the save file, so they're easy to back up or share.

## Build & run

From this folder (requires the .NET 8 SDK and the Vulkan SDK for `glslc`, as for GATE and GATES):

```powershell
dotnet run
```

- `dotnet run -- --selftest` checks a reference netlist for every level (within par; the big ones are built as NAND networks by `Ckt` in `Program.cs`), the 24 orientations and each kind's distinct turns, and real boards: straight wires, a plus, a hub, a NOT the right and wrong way round, a climb, a swap with one path bridging over the other, a wired-OR, an oscillating NOT, drawing, cutting and removing links, dropping a NOT into a drawn wire, saving, and loading an old save with fixed-shape cubes.
- `dotnet run -- --validate` turns on the Vulkan validation layer.

Progress and boards are saved to `%LOCALAPPDATA%\NotGame\save.json`, sandbox designs to the `designs` folder beside it and blueprints to `blueprints`; set `NOT_SAVE_PATH` to use another file (the folders then go beside that).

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
| Select a box | 3, then drag (wheel for height); Ctrl+A selects everything; Esc clears |
| Copy / cut / clear / paste | Ctrl+C / Ctrl+X / Delete / Ctrl+V (R T G turn, click puts it down, Shift+click again, Esc stops) |
| Blueprints | Ctrl+B saves the selected box (or the clipboard); B lists them to place |
| Destination colour (sandbox) | C over it, Shift+C back; the panel swatches set the next one's |
| Floor to build on | Wheel, or Q / E |
| Camera | Right-drag orbits, middle-drag pans, Ctrl+wheel or + / - zooms, Left/Right arrows orbit, Home resets |
| Switch a source | Ctrl+click it |
| Undo / redo | Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) |
| Menu | M (or MENU) goes back to the title screen: continue, pick a level, open the sandbox, quit |
| Test / levels | Enter / L; PageUp and PageDown change level, N goes to the next one (or NEXT LEVEL in the panel once solved) |
| Simulation | Space pauses, `.` steps once while paused, `[` `]` change the speed |
