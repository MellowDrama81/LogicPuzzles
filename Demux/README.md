# DEMUX

A second logic puzzle game, played on a hex-grid circuit board. C# (.NET 8), drawn with the same Vulkan renderer as MUX (`..\Shared`: `Rendering.props` links its code and shaders into this project, not copies).

## Screenshots

![FULL ADDER](screenshots/full-adder.png)

*FULL ADDER in five gates, on the test row A=1, B=1, CIN=1. Lit wires carry a 1, and wires cross each other in the open hexes between gates.*

![MULTIPLY](screenshots/multiply.png)

*MULTIPLY: two 2-bit numbers multiplied in seven gates.*

![COUNTER](screenshots/counter.png)

*COUNTER, a 2-bit counter driven by CLK, in eight gates, after its tests have passed.*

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

- **Wires and links:** dragging with the WIRE tool paints wire cells and **links** each hex to the one before it. Two neighbouring cells connect only when they're linked. On a hex grid the cells beside two neighbouring sides of a gate touch each other, so joining every neighbour (as MUX does) would short A to B. Drag out of or into a gate, input or output to link it to the wire. A wire joins all its links.
- **Short circuits:** a net can have only one driver: a gate output, an input or a clock. Any edit that would join two of them on one net (painting or linking a wire, turning a crossing back into a wire, placing or turning a gate, pasting, placing a chip) is refused and undone, with a message; a drag is checked as a whole when you let go. So OR, XOR, NAND and the like take two gates: the first gate's outputs feed the second. A save from when such nets carried an OR (wired-OR) can still have some: they are drawn red, read 0, and the tests fail until they're fixed.
- **Crossings:** click a wire with the CROSS tool to turn it into a crossing. Links on opposite sides pass straight through, and each of the three axes stays separate from the others. Click a crossing again to turn it back into a wire. Only the wires that pass through are drawn: each one after the first is drawn as a bridge over a gap in the ones below it, and a crossing with no wires is a small ring.
- **Gates on wires:** a gate or crossing dropped on a wire keeps the wire's links, so you can route first and drop the gate in afterwards.
- **Erasing:** right-drag (or the ERASE tool) removes cells and the links to them.

## Title screen

The game opens on a title screen. A gate beside the name steps through its four input combinations, lighting the output that's on. Its choices are:

- **CONTINUE:** goes back to the puzzle you were on, or from the sandbox to the first unsolved one.
- **SELECT LEVEL:** opens the level list.
- **SANDBOX**
- **QUIT**

Choose with the mouse, or with Up/Down and Enter; L and S jump straight to the level list and the sandbox. Under the choices, rows of hexes show your progress, one per puzzle grouped by chapter, lit once it's solved. Click one to open that puzzle; locked ones stay dark. On a board, the MENU button or M returns to the title screen. The board is saved first, and its undo history is kept if you come straight back to it.

## Levels

64 puzzles in eight chapters of eight, each chapter a step harder than the last and each puzzle a little harder than the one before it:

1. **First gates:** a plain wire, one gate for NOT, AND and NOR, then two for OR, XOR, NAND and SAME.
2. **Several outputs:** crossings, a comparator and a decoder, then answers that need the same output pin and so need more gates.
3. **Three inputs:** gates feeding gates, from AND3 and majority to a full adder and ONLY ONE.
4. **Four inputs:** parity, equality and greater-than on two-bit numbers, increment, a two-bit adder, counting ones, a four-way selector.
5. **Memory:** a sticky bit, a set/reset latch, a held bit with enable, a two-bit register, a lock that opens in order, a flip-flop and a toggle.
6. **Arithmetic:** negate, subtractors, comparing two-bit numbers, a three-bit adder, primes, the bigger of two numbers, multiplication.
7. **Clockwork:** running parity, counters up and down, snapshot and shift registers, a counter with pause, a three-bit counter.
8. **Machines:** a three-to-eight decoder, add or subtract, four-bit equality and addition, a Gray-code counter, an eight-way selector, a four-bit counter and an accumulator.

Each one has a truth table and a par gate count. They open in order: each puzzle is locked until the one before it is solved, and a puzzle you've solved stays open (the sandbox is always open). The level menu (L) shows one chapter at a time: pick one with its tab, or Left / Right. TEST plays every row on the board one step at a time, at the simulation speed: combinational levels start each row from reset; sequential ones (the memory and clockwork levels) run the rows in order and keep their state. A row counts only when the circuit settles, and it is marked before the next row starts. The `-` `+` under the table (or `[` `]`) set the speed, Space pauses and `.` steps; T again skips to the end, Esc stops, and editing the board or clicking a row stops the run. Click a row to load its inputs onto the board; the outputs' outlines then turn green or red.

**SANDBOX** is an open board with no edges. Place inputs and outputs with the IN and OUT tools (5 and 6), and clocks with the CLOCK tool (7). A clock drives its wires by itself: off for half its period, then on, counting steps from the last reset. The number on it is its period in steps (2 to 128, 32 to start with). Click a clock to double its period, or Shift+click to halve it; a drag paints a wire out of it. While a clock is on the board, the simulation keeps running even when everything else has settled.

The sandbox board saves itself as you go, like every board. To keep a version of it, open the saves menu (the SAVES button or O) and press SAVE BOARD: name it, and it's kept with everything on the board, clocks and chips included. Click a save to load it in place of the board you have; Ctrl+Z puts that board back. Saving under a name in use replaces that save, and DEL (then YES) deletes one.

## Blueprints

Shift+drag a box over part of a circuit to select it: every cell whose middle is in the box (a Shift+click takes one hex). Ctrl+C copies it, Ctrl+X cuts it, Delete erases it and Ctrl+A selects everything. Ctrl+V picks up what was copied: it follows the mouse, R turns it 60° at a time (Shift+R the other way), and each click puts down a copy, until a right-click or Esc. A copy keeps only the links inside it; link it to the rest of the board by dragging wires as usual. It can go on empty hexes, and on wires and crossings, which it replaces (the outline turns amber); it can't go on gates, chips or terminals (red).

Ctrl+S saves the selection as a named **blueprint**. The BLUEPRINTS button or B lists them: click one to place it, DEL (then YES) to delete it. Blueprints are shared by every board. Pasted in a puzzle, a blueprint's inputs, outputs and clocks are left out; in the sandbox, its inputs and outputs are numbered after the ones already there.

## Chips

In the sandbox, a selection with IN and OUT terminals in it can be packaged as a **chip** with Ctrl+P: name it, and it joins the CHIPS menu (the CHIPS button or K). Its inputs are the selected IN terminals and its outputs the OUT terminals, in number order, and it behaves exactly like the circuit it came from: each of its gates takes a step, and any clocks inside keep running. Chips can hold other chips.

A chip is a line of hexes with its inputs down the left side (on each hex's NW side, and the last one's SW side) and its outputs down the right (NE, then the last SE), so each pin faces a hex of its own. One hex holds two inputs and two outputs; each more pin on either side adds a hex. Like a gate, it connects only through links: drag a wire into a pin. R turns it while it's following the mouse. A chip can go on empty hexes, wires and crossings (wires keep the links on its pins). Erasing any part removes the whole chip. Deleting a chip from the menu leaves the ones on boards alone; packaging another under a name in use replaces it in the menu.

## Build & run

From this folder (requires the .NET 8 SDK and the Vulkan SDK for `glslc`, as for MUX):

```powershell
dotnet run
```

- `dotnet run -- --pars [levelId|all] [seconds]` finds the fewest gates each puzzle needs, to check pars. Combinational puzzles with up to 6 inputs are searched exhaustively over loop-free circuits, one gate count at a time; memory and clock puzzles by simulating every circuit while there are few enough. Each search stops after the time limit (default 120 s). It prints the circuit it finds in the reference solutions' syntax.
- `dotnet run -- --selftest` runs a reference solution for every level against its tests (within par), and checks hex coordinates, links, crossings, rotation, clocks, blueprints (copy, paste, turning) chips (packaging, turning, nesting, saving) and named sandbox saves (save, replace, load, delete) on real boards.
- `dotnet run -- --validate` turns on the Vulkan validation layer.
- `dotnet run -- --showcase <levelId> <savePath> [seconds]` lays a level's reference solution out on its board (placing the gates and routing the wires, with crossings), checks it passes the tests, and writes it into a save file at `savePath` with that level solved and open. It tries random layouts until one works or the time runs out (default 60 s); big puzzles may not fit. `DEMUX_SHOWCASE_ROW` then opens the game straight on the board: a row number loads that test row's inputs, `test` runs the tests, and `test:5` runs them and then loads row 5. Both are for the screenshots above: point `DEMUX_SAVE_PATH` at the written file so your own save isn't touched.

Progress, boards, named sandbox saves, blueprints and chips are saved to `%LOCALAPPDATA%\DemuxGame\save.json`; set `DEMUX_SAVE_PATH` to use another file. The game used to be called GATES: the first time DEMUX starts, a save in `%LOCALAPPDATA%\GatesGame` is copied across (the old file is left in place).

## Controls

| Action | How |
|---|---|
| Tools | 1 wire, 2 cross, 3 gate, 4 erase (5 in, 6 out, 7 clock in the sandbox) |
| Rotate | R over a gate (or, elsewhere, the rotation for the next gate); click a gate with the GATE tool |
| Toggle an input | Click it (dragging from it paints a wire instead) |
| Erase | Right-drag |
| Pan / zoom | Middle-drag or arrow keys / mouse wheel; Home fits the board |
| Undo / redo | Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) |
| Select | Shift+drag (Shift+click for one hex); Ctrl+A all; Esc clears |
| Copy / cut / paste / delete | Ctrl+C / Ctrl+X / Ctrl+V / Delete; while pasting, R turns it, right-click or Esc stops |
| Blueprints | Ctrl+S saves the selection; B or BLUEPRINTS lists them |
| Sandbox saves | O or SAVES lists them: SAVE BOARD saves this board under a name, click one to load it |
| Chips (sandbox) | Ctrl+P packages the selection; K or CHIPS lists them; R turns one while placing |
| Simulation | Space pauses, `.` steps once while paused, `[` `]` change the speed |
| Test / levels | T (again: skip to the end, Esc: stop) / L; PageUp and PageDown change level |
| Title screen | M or the MENU button; there, Up/Down and Enter choose, L levels, S sandbox |
