# MUX

A logic puzzle game in C# (.NET 8), rendered with Vulkan through Silk.NET.

The board is a 2D grid of identical **gates**. Each gate has six inputs and one output:

| A | B | output |
|---|---|--------|
| 0 | 0 | W |
| 0 | 1 | X |
| 1 | 0 | Y |
| 1 | 1 | Z |

Each gate is drawn as a square: A and B on the left, W and X on top, Y and Z on the bottom (each pin one cell in from a corner), and the output in the middle of the right side. Inside the square each input is labelled by its role: A and B (blue) are the select pins, and W, X, Y, Z (amber) are the data pins, each with the A B values that pick it (00, 01, 10, 11; left off when zoomed far out). A line inside the square shows which data pin is currently selected, ending in an arrow at the output. A and B choose which of W, X, Y, Z goes to the output. An unwired input is a hollow ring that holds a fixed value (grey = 0, green = 1); click it to toggle. Any input can be wired instead, including W..Z, so a single gate can work as a 4:1 multiplexer. Wire gates together to make each level's outputs match its truth table.

## Screenshots

![FULL ADDER](screenshots/full-adder.png)

*FULL ADDER in three gates, on the test row A=1, B=1, CIN=1: lit wires carry a 1, and wires that pass over each other meet at crossings.*

![TWO-BIT ADDER](screenshots/two-bit-adder.png)

*TWO-BIT ADDER in five gates, after its 16 tests have passed.*

![COUNTER](screenshots/counter.png)

*COUNTER, a 2-bit counter that steps on each rising edge of CLK, in four gates, after its tests have passed.*

## Build & run

Requirements: .NET 8 SDK, and the Vulkan SDK (for `glslc`; found through `%VULKAN_SDK%` or on `PATH`). Run the commands below from this `Mux` folder.

```powershell
dotnet run
```

Options:

- `dotnet run -- --validate` turns on the Khronos validation layer and logs its messages to the console.
- `dotnet run -- --selftest` checks a built-in reference solution for every level (its tests pass within par) and runs the board tests. It no longer lays the solutions out on a board: every board is infinite, so the board's size doesn't limit a solution.
- **Saves from 3×3 gates:** gates used to be 3×3 with their pins on the corners. A save from then is converted the first time the game starts, after the old file is copied to `save.before-5x5-gates.json` beside it. Sandbox boards, named saves and blueprints are stretched: an extra column goes in on each side of every gate and an extra row above and below, which grows the gates to 5×5 and keeps every wire connected (`Src/LayoutConvert.cs` checks that the same pins share a net before and after). Puzzle boards have fixed sizes, so each puzzle's circuit is read from its old cells and laid out again on its new board by the route checker's router; one it can't lay out with exactly the same wiring is cleared. Solved status and best scores are kept either way. `dotnet run -- --convert-save` converts the save at `MUX_SAVE_PATH` the same way and tests each puzzle.
- `dotnet run -- --routes [levelId] [attempts]` lays each reference solution out on its level's starting board (placing gates, painting wires, adding crossings), runs the tests on the result and draws the layout. It's slow when a level doesn't route, so it isn't part of `--selftest`; set `MUX_ROUTE_SIZE=WxH` to try another board size.
- `dotnet run -- --pars [levelId|all] [seconds]` searches for solutions with fewer gates than par (one driver per wire), to check that pars are right. Puzzles without memory are searched exhaustively over loop-free circuits by truth table; memory puzzles by simulating every circuit, when there are few enough. Each search stops after the time limit (default 120 s).
- `dotnet run -- --seed-solutions <levelId>` writes the reference solutions into the save file and marks those levels solved; the named level's solution is laid out on its board by the router and opened next time. This is for development: set `MUX_SAVE_PATH` to a scratch file first so your own save isn't overwritten.
- `MUX_SHOWCASE_ROW` (used for the screenshots above) opens the game straight on the board: a row number loads that test row's inputs, `test` runs the tests, and `test:5` runs them and then loads row 5.

## Cell wiring (prototype, `tile-wiring` branch)

The board is a grid of cells, and the board starts empty. Every board, in puzzles too, has no edges: it starts at the level's `Width × Height` with the terminals on its left and right sides, and grows as you pan (middle-drag or arrow keys) and zoom (mouse wheel); Home brings the view back. Drag gates from **ADD GATE** (top left of the board) onto the grid: each gate takes up 5×5 cells, and a puzzle allows up to `Cols × Rows` gates. A level with `UnlimitedGates = true` (the sandbox) has no limit: it starts with `Cols × Rows` gate slots and doubles them whenever they run out. Its pin cells must be on the board, and it can't cover another gate's body or pin cells, or a terminal's. Dropping a gate onto wires clears the wire cells under its body (the drop outline turns amber when it will). A level with `FreeTerminals = true` (the sandbox, infinite boards only) also lets you place inputs and outputs: drag them from ADD INPUT / ADD OUTPUT, drag a box to move it, click an input to toggle it, and right-click or drop it on the palette to remove it. Their positions are saved by world cell; older saves keep their terminals on the original edges. Each level sets its board size in cells with `Width` and `Height` (if they're left at 0, the board is sized to fit `Cols × Rows` gates with `Gap` cells between them). `--selftest` checks that every level's board fits its terminals and at least its par number of gates. Each cell not under a gate is either **empty** (non-conductive) or **conductive**. A conductive cell connects to every conductive neighbour above, below, left and right, and a pin connects to the cell beside it. So two parallel wires need an empty cell between them. `Src/TileBoard.cs` turns the cells into nets and writes them into the circuit's wiring, so the simulator is unchanged.

- **Crossings:** a third cell state, **crossing**, connects its left and right neighbours to each other and its top and bottom neighbours to each other, but keeps the two signals separate. Painting straight across a straight wire turns that cell into a crossing automatically. Clicking a conductive cell that has neighbours on both axes switches it between conductive and crossing.
- **Infinite boards:** a level with `Infinite = true` (the sandbox, which is its own mode from the main menu rather than one of the puzzles: `Levels.Sandbox()`) has no edges. The view pans with the middle mouse button or the arrow keys, zooms with the mouse wheel, and Home recentres it. The board grows to cover whatever is on screen (up to 1000 cells a side), and terminals sit on the grid as blocked cells so wires can run around them. Saves and undo steps store only the area around terminals, gates and wires, however far you have panned. Cell-based saves don't store per-gate wiring (it's rebuilt from the cells on load), only fixed pin values and positions for the gates in use.
- **Short circuits:** a conductor can have only one driver (a gate output, a level input, a ROM or a chip output). An edit that would put a second one on it (painting a wire, placing or moving a gate or terminal, pasting) is refused and undone, with a message; a paint stroke is checked when you let go, so it can pass over a wire on its way. Use a crossing cell where two wires must cross without joining. A save from when such wires carried an OR (wired-OR) can still hold some: they are drawn red, the pins on them read nothing, and the tests fail until they're fixed.

`Src/Router.cs` (A* orthogonal routing) isn't used on this branch. It's kept for a future auto-route tool that paints cells for you.

Progress and circuits are saved to `%LOCALAPPDATA%\MuxGame\save.json`; set `MUX_SAVE_PATH` to use another file. The game used to be called GATE: the first time MUX starts, a save in `%LOCALAPPDATA%\GateGame` is copied across (the old file is left in place).


- **8-segment displays:** a display is a 7-segment digit plus a decimal point, a box `TileBoard.DispW` × `DispH` (17 × 13) cells. Its eight pins are all on its bottom edge, two cells apart, left to right A B C D E F G DP (A is the top bar, then clockwise B, C, D, E, F, and G across the middle), so every wire comes from one side and displays can stand side by side to make a number of several digits. In the sandbox, drag one from **ADD DISPLAY**, drag its box to move it, and right-click it or drop it on the palette to remove it; each lit segment shows the wire reaching its pin, and displays are saved by world cell. A puzzle with `Display = true` has exactly eight outputs (A..G, DP) that form a fixed display on the board, two cells in from its right edge and top (`TileBoard.PuzzleDisplays`): the outputs are its pins below it, and its box blocks the cells under it. Its segments are checked like any other outputs; when a test row is selected, segments that differ from it show red and the wanted digit is drawn beside the board. The **DIGIT DISPLAY** puzzle (show B1 B0 as 0-3) uses one.
- **ROMs and screens:** two memory blocks with a grid of W × H bits, each a power of two from 1 to 64, addressed by row and column. Row address pins (R msb..R0) run down the left side and column address pins (C msb..C0) along the top, two cells apart. A **ROM** is read only: its output Q, on the right, is the bit at the address one step later (like a gate), and nothing in the circuit can change its contents. A **screen** is write only: on every step its WE pin (below, beside D) is 1, the addressed pixel takes D, and it has no output. Neither can be used as cheap memory. In the sandbox, drag one from **ROM** or **SCREEN**, drag its box (a ROM's border) to move it, right-click it or drop it on the palette to remove it; click or drag over a ROM's bits to set them; while hovering a block (or its palette button, for the next one) `[` `]` halve/double its width and `-` `=` its height. Unwired pins read 0. A puzzle can lock blocks on its board with `Level.Blocks` (`LevelBlock`: kind, size, position, ROM contents); they can be wired to but not moved, resized, edited or removed, and a test row's `Screens` gives the picture each screen must show once the row settles. The **MIRROR** puzzle (copy a ROM's 4x4 picture onto a screen, flipped left to right) uses one of each.

### Copy, paste and blueprints

- **Select:** Shift+drag over the board. Cells inside the rectangle are selected, and gates count when their whole body is inside. Ctrl+A selects everything. Inputs and outputs are never part of a selection.
- **Ctrl+C / Ctrl+X / Del:** copy, cut, or delete the selection (all undoable).
- **Ctrl+V:** the copy follows the mouse, centred on it. Click to place it, and keep clicking for more copies; right-click or Esc stops. The outline is blue when it fits, amber when it will clear or touch existing wires, and red when it doesn't fit (gates need room for their pins, and cells can't go under gates or terminals). Pasted gates keep their fixed pin values, and in a puzzle they count against the gate limit.
- **Packaged chips (sandbox):** build a circuit with its input and output terminals, Shift+drag over all of it and press Ctrl+P to package it as a named chip. The selection's input terminals become the chip's inputs (down its left side) and its output terminals its outputs (down the right), each in top-to-bottom order and named like the terminals. **CHIPS** (under BLUEPRINTS, or `K`) lists your chips: click one to place copies, then drag a chip to move it and right-click to remove it. A chip can hold other chips, so a 4-bit adder can be built from full-adder chips. Every gate inside still takes one step, so a chip behaves exactly like the circuit it was made from, timing and memory included. Packaging is refused when the selection has no output terminal, when a wire comes in from outside without an input terminal, when a chip is only partly selected, when an output is wired straight to an input, or when a display, ROM or screen is inside. Each placed chip keeps its own copy of its definition, so deleting or replacing a chip in the menu doesn't change boards already using it. Copy, cut, paste and blueprints take the chips whose whole box is inside the selection; a blueprint with chips can only be placed in the sandbox.
- **Blueprints:** Ctrl+S saves the selection as a named blueprint. **BLUEPRINTS** (top right of the board, or B) lists them with a preview; click one to place it like a paste, or DEL to delete it (after a YES/NO check). Blueprints are kept in the save file and work in every level.

## Controls

| Action | How |
|---|---|
| Paint conductive cells | Click a cell, or left-drag across cells; start the drag on a pin or terminal to begin beside it |
| Crossing | Paint straight across a wire to cross it; end or turn on it to join it; click a cell to switch it between conductive and crossing |
| Erase | Right-click or right-drag over cells; right-click a pin to clear the cell beside it |
| Toggle a fixed value | Click an unwired gate input |
| Toggle a level input | Click its terminal |
| Add a gate | Drag it from ADD GATE onto the grid |
| Move a gate | Drag its body (wires stay where they are) |
| Remove a gate | Right-click it, or drag it back onto ADD GATE |
| Displays (sandbox) | Drag from ADD DISPLAY onto the grid; drag a display to move it; right-click it (or drop it on the palette) to remove it |
| Clocks (sandbox) | Drag from ADD CLOCK onto the grid. A clock is an input that sets itself: off for half its period, then on, counting steps from the last reset (RESET or `R` restarts it). The number on it is its period in steps (2 to 128, 32 to start with): click it to double the period, Shift+click to halve it. Move and remove it like an input. A sequence run treats a clock as a plain input: each row holds the value set in its column |
| Push buttons (sandbox) | Drag from ADD BUTTON onto the grid. A button is an input that is 1 only while you hold the mouse down on it (its box or its pin) and 0 again when you let go; dragging from it moves it or paints a wire instead. Move and remove it like an input. A sequence run treats a button as a plain input |
| ROMs and screens (sandbox) | Drag from ROM / SCREEN onto the grid; drag to move (a ROM by its border); click or drag over a ROM's bits to set them; `[` `]` width, `-` `=` height while hovering; right-click to remove |
| Packaged chips (sandbox) | Shift+drag over a circuit and its terminals, then Ctrl+P and a name; `K` or CHIPS lists them, click one to place it; drag a chip to move it, right-click to remove it |
| Run tests | `T` / Enter plays the rows on the board one step at a time: each row's inputs go on, the circuit steps at the sim speed until it settles, and the row is marked before the next starts. The sidebar's `-` `+` (or `1`-`6`) set the speed, Space pauses and `S` steps; `T` again skips to the end, Esc stops. Editing the board or setting an input stops the run |
| Undo | Ctrl+Z |
| Pause / step | Space / `S` |
| Reset gate states | `R` |
| Sim speed | `1`-`6` (1, 4, 15, 60, 250 or 1000 steps a second), or `-` `+` beside RUN TESTS |
| Main menu | Opens on start; `M` or the MENU button returns to it (Esc in the sandbox). Enter continues puzzles, `L` level select, `S` sandbox |
| Levels menu (puzzles) | Esc / `L`; `N` / `P` for next/previous level. The 64 puzzles come in eight chapters of eight (`Levels.Chapters`), one chapter per page: pick it with the tabs or Left / Right. Puzzles unlock in order: one opens once every puzzle before it is solved, and locked ones show a padlock. A puzzle you have solved stays open even if a new puzzle is added before it |
| Input sequence (sandbox) | The sidebar's SEQUENCE table: + ROW adds the board's current inputs as a row (after the selected one), - ROW removes the selected or last row, click a 0/1 to flip it and a row to load it onto the board. RUN or `T` plays the rows in order and records each output, like a puzzle's tests; KEEP STATE / RESET EACH ROW picks whether the circuit keeps its state between rows. Saved with the board, in named saves too, and undoable |
| Named saves (sandbox) | `O` or the SAVES button lists them: click one to load it (Ctrl+Z undoes the load), DEL removes it after a YES/NO check. SAVE BOARD or Ctrl+Shift+S saves the whole board under a name; an existing name is replaced |
| Pan / zoom | Middle-drag or arrow keys / mouse wheel; Home recentres. Every board grows as you pan, in puzzles too |

Clicking a row of the truth table loads its inputs, so you can watch the circuit handle that case.

## Puzzles

64 puzzles in eight chapters, each a little harder than the last (par is the fewest gates the reference solution uses):

| Chapter | Puzzles | Par |
|---|---|---|
| 1. First gates | inverter, AND, OR, NAND, NOR, XOR, equal, A but not B | 1 |
| 2. Three inputs | triple AND, either and C, selector, majority, triple NAND, exactly one, parity 3, 4:1 mux | 1-2 |
| 3. Several outputs | sort 2, half adder, crossover, half subtractor, sort 3, decoder, demux, Gray code | 2-4 |
| 4. Arithmetic | from Gray code, full adder, full subtractor, parity 4, plus one, comparator, 2-bit adder, multiplier | 2-6 |
| 5. Memory | set and reset, D latch, 2-bit register, flip-flop, toggle, toggle enable, counter, countdown | 1-4 |
| 6. Sequences | Gray counter, two in a row, count to three, serial adder, shift register, 3-bit counter, reset button, up and down | 4-6 |
| 7. ROM and screen | checkerboard, copy, negative, frame, spot the difference, mirror, quarter turn, upside down | 0-4 |
| 8. Displays | digit display, octal digit, decimal digit, scoreboard, calculator, hex digit, one-digit counter, two-digit counter | 5-21 |

Each chapter that brings in something new (memory, ROMs and screens) starts gently again. `--selftest` checks every puzzle's reference solution and that the chapters cover every puzzle.

## Simulation rules

All gates update at the same time, one step per tick, so each gate adds one step of delay. Feedback loops are allowed, which makes memory possible (D latch, toggle flip-flop, counter levels). In tests, a combinational level resets every gate to 0 before each row, then lets the circuit settle (up to 256 steps). A circuit that never settles fails that row as *oscillating*. Sequential levels reset once and then run the rows in order.

## Layout

- `../Shared/Rendering/VulkanRenderer.cs`: instance, device, swapchain, 4x MSAA render pass, a single alpha-blended triangle pipeline, and per-frame vertex buffers
- `../Shared/Rendering/Batch2D.cs`, `Font5x7.cs`: shapes, bezier wires, and bitmap text drawn as triangles
- `Src/Sim/`: the circuit model, simulator, verifier, levels and save data
- `Src/Game.cs`: board layout, input handling, and UI
- `../Shared/Shaders/`: GLSL compiled to SPIR-V at build time and embedded in the assembly (`../Shared/Rendering.props` sets this up for both games)
