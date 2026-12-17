# GATES

A second logic puzzle game, played on a hex-grid circuit board. C# (.NET 8), drawn with the same Vulkan renderer as GATE (`..\Shared`: `Rendering.props` links its code and shaders into this project, not copies).

## The gate

Every gate is one hex with a pin on each of its six sides: two inputs and four outputs. Exactly one output is on at a time:

| pin  | on when               |
|------|-----------------------|
| `00` | not A and not B       |
| `01` | not A and B           |
| `10` | A and not B           |
| `11` | A and B               |

Unrotated, A is on the NW side and B on the SW side, and the outputs run clockwise from the top: `00` N, `01` NE, `10` SE, `11` S. Press R to rotate a gate in 60° steps (Shift+R goes the other way). A line inside the gate points at the output that is on. An input that nothing reaches reads 0, so a gate with nothing on its inputs is a constant 1 on `00`. Each gate takes one simulation step, so outputs can loop back to inputs to make memory.

## The board

- **Wires and links:** dragging with the WIRE tool paints wire cells and **links** each hex to the one before it. Two neighbouring cells connect only when they're linked. On a hex grid the cells beside two neighbouring sides of a gate touch each other, so joining every neighbour (as GATE does) would short A to B. Drag out of or into a gate, input or output to link it to the wire. A wire joins all its links.
- **Wired-OR:** a net fed by several outputs is on when any of them is, so OR, XOR, NAND and the like are a single gate with the right outputs joined.
- **Crossings:** click a wire with the CROSS tool to turn it into a crossing. Links on opposite sides pass straight through, and each of the three axes stays separate from the others. Click a crossing again to turn it back into a wire. Only the wires that pass through are drawn: each one after the first is drawn as a bridge over a gap in the ones below it, and a crossing with no wires is a small ring.
- **Gates on wires:** a gate or crossing dropped on a wire keeps the wire's links, so you can route first and drop the gate in afterwards.
- **Erasing:** right-drag (or the ERASE tool) removes cells and the links to them.

## Title screen

The game opens on a title screen. A gate beside the name steps through its four input combinations, lighting the output that's on. Its choices are:

- **CONTINUE:** goes back to the puzzle you were on, or from the sandbox to the first unsolved one.
- **SELECT LEVEL:** opens the level list.
- **SANDBOX**
- **QUIT**

Choose with the mouse, or with Up/Down and Enter; L and S jump straight to the level list and the sandbox. Under the choices, a row of hexes shows your progress, one per puzzle, lit once it's solved. Click one to open that puzzle. On a board, the MENU button or M returns to the title screen. The board is saved first, and its undo history is kept if you come straight back to it.

## Levels

Fourteen puzzles from NOT to a full adder, a two-bit comparator, a decoder and a set/reset latch. Each one has a truth table and a par gate count. TEST runs every row: combinational levels start each row from reset; sequential ones (LATCH) run the rows in order and keep their state. A row counts only when the circuit settles. Click a row to load its inputs onto the board; the outputs' outlines then turn green or red.

**SANDBOX** is an open board with no edges. Place inputs and outputs with the IN and OUT tools (5 and 6), and clocks with the CLOCK tool (7). A clock drives its wires by itself: off for half its period, then on, counting steps from the last reset. The number on it is its period in steps (2 to 128, 32 to start with). Click a clock to double its period, or Shift+click to halve it; a drag paints a wire out of it. While a clock is on the board, the simulation keeps running even when everything else has settled.

## Build & run

From this folder (requires the .NET 8 SDK and the Vulkan SDK for `glslc`, as for GATE):

```powershell
dotnet run
```

- `dotnet run -- --selftest` runs a reference solution for every level against its tests (within par), and checks hex coordinates, links, crossings and rotation on a real board.
- `dotnet run -- --validate` turns on the Vulkan validation layer.

Progress and boards are saved to `%LOCALAPPDATA%\GatesGame\save.json`; set `GATES_SAVE_PATH` to use another file.

## Controls

| Action | How |
|---|---|
| Tools | 1 wire, 2 cross, 3 gate, 4 erase (5 in, 6 out, 7 clock in the sandbox) |
| Rotate | R over a gate (or, elsewhere, the rotation for the next gate); click a gate with the GATE tool |
| Toggle an input | Click it (dragging from it paints a wire instead) |
| Erase | Right-drag |
| Pan / zoom | Middle-drag or arrow keys / mouse wheel; Home fits the board |
| Undo / redo | Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) |
| Simulation | Space pauses, `.` steps once while paused, `[` `]` change the speed |
| Test / levels | T / L; PageUp and PageDown change level |
| Title screen | M or the MENU button; there, Up/Down and Enter choose, L levels, S sandbox |
