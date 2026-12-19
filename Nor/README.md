# NOR

A logic puzzle game on a hex grid, the twin of NAND with the other universal gate: one gate, no wires. C# (.NET 8), drawn with the same Vulkan renderer (`..\Shared`: `Rendering.props` links its code and shaders into this project).

## Screenshots

![HALF ADDER](screenshots/half-adder.png)

*HALF ADDER in five NORs. The painted areas are the nets (green ones carry a 1), and bridges hop signals over each other.*

![LATCH](screenshots/latch.png)

*LATCH: SET and RESET in four NORs, after its tests have passed.*

## The gate

The only gate is a NOR: its output Q is on only when both inputs, A and B, are off. Its three pins sit on every other side of the hex, so each pair of pins has an empty side between them. Unrotated, A is on the N side, B on the SW side and Q on the SE side. Press R to turn a gate 60° (Shift+R goes the other way). A pin connects only to the hex in front of it; the three empty sides connect to nothing. An input pin that nothing reaches reads 0, so a gate with nothing on its inputs is a constant 1, and a gate with both inputs on one signal is a NOT. Each gate takes one simulation step, so outputs can loop back to inputs to make memory.

## The board

- **Paint:** there are no wires. The PAINT tool (1) paints whole hexes as conductive. Painted hexes that touch are joined, and paint touching a pin, input, output or clock joins it. A bare hex conducts nothing, so a gap of one bare hex keeps two painted areas apart. Right-drag (or ERASE, 4) unpaints.
- **Short circuits:** an area can have only one driver: a gate's Q, an input or a clock. Paint that would join two of them is refused hex by hex (the rest of the stroke still goes down), with a message. So there's no wired OR: OR takes two gates (a NOR, then a NOT).
- **Bridges:** on a hex grid, the six hexes around a hex all touch each other, so two painted paths can't cross in one hex. The BRIDGE tool (2) places a bridge over a hex: its two ends go on either side of that hex, in a line, and one path runs through the middle hex while the other goes over it, end to end. Each end connects only on its outer side. The middle hex stays free for paint or anything else. Click a bridge again (either end, or the hex it spans), or press R, to turn it to the next of its three directions; erasing either end removes it.
- **Gates on paint:** a gate, input, output or clock dropped on paint replaces that hex, so you can paint first and drop the gate in afterwards.

## Power-on

Every gate starts with its output on. Gates in a loop can then flicker forever when they all switch at once (two gates holding each other, both on), which real circuits don't do, so at power-on the gates settle one at a time and such a loop falls one way or the other. Which way isn't something to count on: the memory levels check nothing (their table shows `-`) until their inputs have set the memory, and the counters have a RESET input that, held while CLK turns on, sets every output to 0. The self-test runs every memory solution with the gates settling in both orders.

## Levels

64 puzzles in eight chapters of eight, the same as NAND's but built from NORs:

1. **First gates:** a painted path, then NOR, NOT, OR, AND, NAND, SAME and XOR.
2. **Several outputs:** bridges, a half adder, a comparator, a decoder.
3. **Three inputs:** AND3 and majority to a full adder and ONLY ONE.
4. **Four inputs:** parity, equality and greater-than on two-bit numbers, increment, a two-bit adder, counting ones, a four-way selector.
5. **Memory:** a sticky bit with CLEAR, a set/reset latch, a held bit with enable, a two-bit register, a lock that opens in order, a flip-flop and a toggle.
6. **Arithmetic:** negate, subtractors, comparing two-bit numbers, a three-bit adder, primes, the bigger of two numbers, multiplication.
7. **Clockwork:** running parity, counters up and down, snapshot and shift registers, a counter with pause, a three-bit counter.
8. **Machines:** a three-to-eight decoder, add or subtract, four-bit equality and addition, a Gray-code counter, an eight-way selector, a four-bit counter and an accumulator.

Each board's size follows from its par, so bigger puzzles get more room. Where the search couldn't finish, par is the best reference circuit found: one designed for NOR (NOR latches, three-gate XNORs when both signals' complements are at hand), or the NAND game's circuit turned into NORs. Those pars aren't proven minimums, so a careful design may still beat them. TEST plays the rows one step at a time, as in DEMUX: `-` `+` under the table (or `[` `]`) set the speed, Space pauses and `.` steps; T again skips to the end, Esc stops. Click a row to load its inputs onto the board.

The title screen, level menu, sandbox (IN 5, OUT 6, CLOCK 7), named sandbox saves, blueprints (Shift+drag to select, Ctrl+C / X / V, Ctrl+S) and chips (Ctrl+P in the sandbox) work as in DEMUX and NAND. A chip is a line of hexes with its pins on every other hex, inputs on the NW side and outputs on the NE side, so the hexes in front of its pins never touch each other. A pasted blueprint can replace paint but not gates, chips or terminals.

## Build & run

```powershell
dotnet run
```

- `dotnet run -- --pars [levelId|all] [seconds]` finds the fewest NORs each puzzle needs: combinational puzzles with up to 6 inputs exhaustively by truth table; memory puzzles by simulating every circuit while there are few enough. Each search stops after the time limit (default 120 s).
- `dotnet run -- --selftest` runs a reference solution for every level (within par) and checks the NOR table, pins and rotation, paint, shorts, bridges, clocks, hex maths, blueprints, chips and saves on real boards.
- `dotnet run -- --validate` turns on the Vulkan validation layer.
- `dotnet run -- --showcase <levelId> <savePath> [seconds]` lays a level's reference solution out on its board (placing the gates and painting the nets, with bridges where they cross), checks it passes the tests, and writes it into a save file at `savePath` with that level solved and open. It tries random layouts until one works or the time runs out (default 60 s); big puzzles may not fit. `NOR_SHOWCASE_ROW` then opens the game straight on the board: a row number loads that test row's inputs, `test` runs the tests, and `test:5` runs them and then loads row 5. Both are for the screenshots above: point `NOR_SAVE_PATH` at the written file so your own save isn't touched.

Progress, boards, saves, blueprints and chips are saved to `%LOCALAPPDATA%\NorGame\save.json`; set `NOR_SAVE_PATH` to use another file.
