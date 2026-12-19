# RGB

A fifth logic puzzle game, on DEMUX's hex-grid circuit board, where every signal is a colour. C# (.NET 8), to be drawn with the same Vulkan renderer (`..\Shared`).

**Status: design only.** Nothing here is built yet; this file is the plan. "RGB" is a working name.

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

A puzzle's inputs and outputs are each either a **bit** (black or white) or a **colour** (any of the eight). Click a bit input to toggle it; click a colour input to step to the next colour (Shift+click goes back), in the order of the table above. An output is checked on all three bits, and when a test row is loaded, a wrong output shows the colour it should be beside it.

## Power-on

Every part starts as if its inputs were black: NANDs white, MIXes and SPLITs black. As in NAND, loops of NANDs could flicker forever if every part switched at once, so at power-on the parts settle one at a time and such a loop falls one way or the other. Memory puzzles check nothing (`-` in the table) until their inputs have set the memory, and counters have a RESET input.

## Levels

64 puzzles in eight chapters of eight, each a step harder than the last. Colour levels treat a colour as a number from 0 to 7 where it helps: red is 4, green 2 and blue 1.

1. **Black and white:** a plain wire, NOT, NAND (MIX then NAND), AND, a three-input NAND, OR, NOR and XOR. Only bits, no colours yet.
2. **Colour:** split a colour, build one, keep only the red, swap red and blue, turn the colours round, the opposite colour, is it white, is it grey (black or white).
3. **Light:** where two colours overlap (bit by bit AND), adding two lights (bit by bit OR), the difference of two colours (XOR), are two colours the same, is it a primary (one bit on), is it a mixed colour (two on), how bright (count the bits), the brighter of two.
4. **Colours as numbers:** next colour (add one), parity, greater-than, add two colours (mod 8), colour to one of eight lamps, eight lamps to a colour, pick one of two colours, pick one of four bits.
5. **Memory:** a sticky bit, a set/reset latch, a held bit with enable, a held colour with enable, a lock that opens to a sequence of colours, a flip-flop, a toggle, a colour flip-flop.
6. **Arithmetic:** negate a colour, subtract, a full adder, compare two colours as numbers, add with carry out, primes, the bigger of two, multiply two bits by a colour.
7. **Clockwork:** a light that runs red, green, blue, a counter 0 to 7 shown as a colour, a counter that counts down, running parity, a shift register of colours, traffic lights (red, red and yellow, green, yellow), a counter with pause, a Gray-code counter.
8. **Machines:** add two six-bit numbers (two colours each), add or subtract, six-bit equality, an eight-way colour selector, a colour accumulator, a four-colour register file, a six-bit counter, a colour sequencer that plays back what it was shown.

Each puzzle has a truth table and a par: the fewest parts, counting every NAND, MIX and SPLIT. TEST, the level menu, the speed controls and clicking a row to load it work as in DEMUX.

## Sandbox, blueprints and chips

As in DEMUX: **SANDBOX** is an open board with IN, OUT and CLOCK tools (an IN placed in the sandbox starts as a bit; pressing C over it makes it a colour, or back). Named sandbox saves, blueprints (Shift+drag to select, Ctrl+C / X / V, Ctrl+S) and chips (Ctrl+P in the sandbox) work the same way, and chips use DEMUX's layout: a line of hexes with inputs down the left and outputs down the right. A chip's pins carry colours like any other.

## Build & run (planned)

```powershell
dotnet run
```

- `dotnet run -- --pars [levelId|all] [seconds]` will find the fewest parts each puzzle needs, as in the other games.
- `dotnet run -- --selftest` will run a reference solution for every level (within par) and check the parts, filters, links, crossings, rotation, clocks, blueprints, chips and saves on real boards.
- `dotnet run -- --validate` turns on the Vulkan validation layer.

Progress will be saved to `%LOCALAPPDATA%\RgbGame\save.json`; `RGB_SAVE_PATH` will choose another file.

## Controls

As in DEMUX, with the tools renumbered for the three parts:

| Action | How |
|---|---|
| Tools | 1 wire, 2 cross, 3 NAND, 4 MIX, 5 SPLIT, 6 erase (7 in, 8 out, 9 clock in the sandbox) |
| Rotate | R over a part (or, elsewhere, the rotation for the next part) |
| Set an input | Click it: a bit toggles, a colour steps to the next (Shift+click goes back) |
| Everything else | Pan, zoom, undo, select, copy and paste, blueprints, saves, chips, simulation, test and the title screen as in DEMUX |

## Open questions

- **Par:** count every part (as above), or only NANDs, which would make MIX and SPLIT free and the puzzles closer to NAND's?
- **Name:** RGB for now.
