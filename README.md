# Logic puzzle games

Four logic puzzle games in C# (.NET 8), drawn with Vulkan (Silk.NET) and sharing one renderer's code, and the design for a fifth.

| Folder | What's in it |
|---|---|
| [`Mux/`](Mux/README.md) | **MUX**: a square grid of 4-to-1 selector gates, wired cell by cell |
| [`Demux/`](Demux/README.md) | **DEMUX**: a hex-grid circuit board; each gate has inputs A and B and four outputs, one for each combination of A and B |
| [`Nand/`](Nand/README.md) | **NAND**: a hex grid with one gate, a NAND with a pin on every other side; no wires, just painted hexes, and bridges where paths cross |
| [`Nor/`](Nor/README.md) | **NOR**: NAND's twin, built from NOR gates instead |
| [`RGB/`](RGB/README.md) | **RGB** (design only, not built yet): DEMUX's wired hex board with 3-bit signals shown as colours, and three parts: a NAND, a MIX and a SPLIT |
| `Shared/` | The Vulkan renderer, 2D batch, bitmap font and shaders the games use. `Rendering.props` links them into each project, and gives each game its icon. |
| `Shared/Icons/` | `make_icons.py` (needs Pillow) draws the games' icons into each game's `Icon/` folder: `icon.ico` for the .exe and raw RGBA images for the window. Run it again after changing the drawings; `--preview` also writes a preview sheet. |

Requirements: the .NET 8 SDK and the Vulkan SDK (for `glslc`).

`dotnet build` here builds all four games (`Games.sln`). To play one, run `dotnet run` in its folder.
