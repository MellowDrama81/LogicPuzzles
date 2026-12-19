# NAND³

A fifth logic puzzle game, a cousin of NAND, on DEMUX's hex-grid circuit board, where every signal is a colour. C# (.NET 8), drawn with the same Vulkan renderer (`..\Shared`).

The name is NAND³, said "Nand Cubed": a NAND of three bits, on signals of three bits. Wherever the game shows its name (title bar, title screen, icon), the 3 is a superscript, drawn smaller and raised after NAND, never as a plain "NAND3"; where only plain text fits (file and folder names, the save path), it's written NandCubed.

## Screenshots

![FULL ADDER](screenshots/full-adder.png)

*FULL ADDER in 18 parts. Each wire shows the colour it carries; with all three inputs white, SUM and COUT are both white.*

![OPPOSITE](screenshots/opposite.png)

*OPPOSITE: yellow in, blue out. SPLIT separates the colour into its three channels, a NAND turns each one round, and MIX puts them back together.*

![LATCH](screenshots/latch.png)

*LATCH: SET and RESET in seven parts, after its tests have passed.*

## Signals

A signal is three bits, one each for red, green and blue. A bit that is on lights its colour, so the eight signals are the eight colours of mixed light:

| R G B | colour  |
|-------|---------|
| 0 0 0 | black   |
| 1 0 0 | red     |
| 0 1 0 | green   |
| 0 0 1 | blue    |
| 1 1 0 | yellow  |
| 1 0 1 | magenta |
| 0 1 1 | cyan    |
| 1 1 1 | white   |

Black and white are the two plain logic values, off and on: a wire that carries one bit carries one of them. The other six colours turn up where bits are grouped together. Every wire is drawn in the colour it carries; black wires are drawn dark grey with an outline so they stay visible on the board. An input pin that nothing reaches reads black.

## The parts

There are three parts, each one hex with its pins on separate sides. Unrotated, inputs come in from below and outputs leave from above, so a circuit reads bottom to top; press R to turn a part 60° (Shift+R the other way).

| part  | inputs                    | outputs                      | does |
|-------|---------------------------|------------------------------|------|
| NAND  | S                         | N                            | black if the input is white; white for any other input |
| MIX   | R on SW, G on S, B on SE  | N                            | builds a colour: its red comes from the R input, its green from G, its blue from B |
| SPLIT | S                         | R on NW, G on N, B on NE     | takes a colour apart: each output is white when its bit is on, black when it's off |

- **NAND** is a NAND of the input's three bits, with the answer spread over all three: the output is always black or white. With nothing on its input it is a constant white.
- **MIX** pins are filters: each input passes only its own colour's bit and ignores the other two. So MIX(x, x, x) is x, and MIX(x, black, black) keeps only the red of x. A MIX with nothing on it is black.
- **SPLIT** turns one colour into three plain bits.

Each part takes one simulation step, so a signal through MIX then NAND takes two steps, and outputs can loop back to inputs to make memory.

### Why these three are enough

- **Logic:** NAND(MIX(a, b, white)) is the NAND of plain bits a and b; NAND(MIX(a, b, c)) is a three-input NAND, and NAND(a) is NOT a. White comes free from a NAND with nothing on it. NAND alone builds every logic function.
- **Colour:** SPLIT reads the bits out of a colour and MIX writes bits into one, so any colour can be turned into any other. Swapping or turning the bits round (red to green, green to blue, blue to red) is a SPLIT wired across into a MIX.
- **Memory:** loops, with a step in every part, make latches, as in the other games.

There is no OR: an OR of two bits takes four parts (a NOT on each, a MIX and a NAND), as there's no wired OR in NAND and DEMUX either.

## The board

Wiring is DEMUX's:

- **Wires and links:** the WIRE tool paints wire cells and links each hex to the one before it; neighbouring cells connect only where they're linked. Drag out of or into a part, input or output to link it to the wire. A wire joins all its links.
- **Short circuits:** a net can have only one driver: a part's output, an input or a clock. An edit that would join two is refused and undone, with a message. Nets never mix colours by themselves: that's what MIX is for.
- **Crossings:** the CROSS tool turns a wire into a crossing, where links on opposite sides pass straight through and the three axes stay separate.
- **Parts on wires:** a part or crossing dropped on a wire keeps the wire's links.
- **Erasing:** right-drag (or the ERASE tool) removes cells and the links to them.

## Inputs and outputs

A puzzle's inputs and outputs are each either a **bit** (black or white) or a **colour** (any of the eight). Click a bit input to toggle it; click a colour input to step to the next colour (Shift+click goes back), in the order of the table above. An output is checked on all three bits. A wire, pin or terminal is drawn in the colour it carries (black as an unlit grey); colour terminals have an amber edge. When a test row is loaded, each output's edge turns green or red and its lamp shows the letter of the colour it should be (K for black).

## Power-on

Every part starts as if its inputs were black: NANDs white, MIXes and SPLITs black. As in NAND, loops of NANDs could flicker forever if every part switched at once, so at power-on the parts settle one at a time and such a loop falls one way or the other. Memory puzzles check nothing (`-` in the table) until their inputs have set the memory, and counters have a RESET input.

## Levels

64 puzzles in eight chapters of eight, each a step harder than the last. Where it helps, a colour is a number from 0 to 7: red is 4, green 2 and blue 1. Pars are the part counts of the reference solutions in `Src/Program.cs`.

| # | Chapter | Puzzles (par) |
|---|---|---|
| 1 | Black and white | WIRE (0), NOT (1), NAND (2), AND (3), NOT ALL (2), OR (4), NOR (5), XOR (8) |
| 2 | Colour | SPLIT (1), MIX (1), RED ONLY (1), SWAP (2), TURN (2), IS IT WHITE (2), OPPOSITE (5), ANY LIGHT (6) |
| 3 | Spotting colours | SPOT YELLOW (4), PRIMARY (12), GREY (9), MOSTLY ON (9), TWO LIGHTS (12), ODD (16), BRIGHTNESS (19), SORT THE LIGHTS (18) |
| 4 | Colours as numbers | DOUBLE (2), HALF (2), NEXT (20), PREVIOUS (24), NEGATE (20), EIGHT LAMPS (27), PICK (20), ADD (46) |
| 5 | Memory | STICKY (6), LATCH (7), HOLD (8), READ / WRITE (11), HOLD A COLOUR (25), IN ORDER (12), FLIP-FLOP (17), TOGGLE (20) |
| 6 | Arithmetic | HALF ADDER (9), FULL ADDER (18), LIGHT SWITCH (10), COMPARE (11), PRIME (8), TIMES THREE (22), FULL SUBTRACTOR (18), SUBTRACT (48) |
| 7 | Clockwork | RUNNING PARITY (28), COUNTER (46), TRAFFIC LIGHTS (51), COUNTDOWN (46), SNAPSHOT (50), SHIFT (33), PAUSE (55), COLOUR COUNTER (74) |
| 8 | Machines | SAME COLOUR (32), BIGGER (27), ADD OR SUBTRACT (79), BIG ADDER (105), GRAY COUNTER (54), EIGHT-WAY SELECTOR (46), FOUR-BIT COUNTER (100), ACCUMULATOR (101) |

Each puzzle has a truth table and a par, counting every NAND, MIX and SPLIT. TEST, the level menu, the speed controls and clicking a row to load it work as in DEMUX.

## Sandbox, blueprints and chips

As in DEMUX: **SANDBOX** is an open board with IN, OUT and CLOCK tools (an IN placed in the sandbox starts as a bit; pressing C over it makes it a colour, or back). Named sandbox saves, blueprints (Shift+drag to select, Ctrl+C / X / V, Ctrl+S) and chips (Ctrl+P in the sandbox) work the same way, and chips use DEMUX's layout: a line of hexes with inputs down the left and outputs down the right. A chip's pins carry colours like any other.

## Build & run

```powershell
dotnet run
```

- `dotnet run -- --pars [levelId|all] [seconds]` searches for the fewest parts a puzzle needs (120 seconds each by default). It covers only combinational puzzles with at most 64 table rows, and in practice settles those of about six parts or fewer; memory, clockwork and the bigger puzzles are skipped, so their pars come from the reference solutions alone.
- `dotnet run -- --selftest` runs a reference solution for every level (within par, and memory levels with power-on settling both ways) and checks the parts, filters, links, crossings, rotation, clocks, blueprints, chips and saves on real boards.
- `dotnet run -- --validate` turns on the Vulkan validation layer.
- `dotnet run -- --showcase <levelId> <savePath> [seconds]` lays a level's reference solution out on its board (placing the parts and routing the wires, with crossings), checks it passes the tests, and writes it into a save file at `savePath` with that level solved and open. It tries random layouts until one works or the time runs out (default 60 s); big puzzles may not fit. `NANDCUBED_SHOWCASE_ROW` then opens the game straight on the board: a row number loads that test row's inputs, `test` runs the tests, and `test:5` runs them and then loads row 5. Both are for the screenshots above: point `NANDCUBED_SAVE_PATH` at the written file so your own save isn't touched.

Progress is saved to `%LOCALAPPDATA%\NandCubedGame\save.json`; `NANDCUBED_SAVE_PATH` chooses another file.

## Controls

As in DEMUX, with the tools renumbered for the three parts:

| Action | How |
|---|---|
| Tools | 1 wire, 2 cross, 3 NAND, 4 MIX, 5 SPLIT, 6 erase (7 in, 8 out, 9 clock in the sandbox) |
| Rotate | R over a part (or, elsewhere, the rotation for the next part) |
| Set an input | Click it: a bit toggles, a colour steps to the next (Shift+click goes back) |
| Colour or bit | C over a sandbox IN or OUT |
| Everything else | Pan, zoom, undo, select, copy and paste, blueprints, saves, chips, simulation, test and the title screen as in DEMUX |
