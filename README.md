# Logic puzzle games

Five logic puzzle games in C# (.NET 8), drawn with Vulkan (Silk.NET) and sharing one renderer's code.

| Folder | What's in it |
|---|---|
| [`Mux/`](Mux/README.md) | **MUX**: a square grid of 4-to-1 selector gates, wired cell by cell |
| [`Demux/`](Demux/README.md) | **DEMUX**: a hex-grid circuit board; each gate has inputs A and B and four outputs, one for each combination of A and B |
| [`Nand/`](Nand/README.md) | **NAND**: a hex grid with one gate, a NAND with a pin on every other side; no wires, just painted hexes, and bridges where paths cross |
| [`Nor/`](Nor/README.md) | **NOR**: NAND's twin, built from NOR gates instead |
| [`NandCubed/`](NandCubed/README.md) | **NAND³** ("Nand Cubed"): DEMUX's wired hex board with 3-bit signals shown as colours, and three parts: a NAND, a MIX and a SPLIT |
| `Shared/` | The Vulkan renderer, 2D batch, bitmap font and shaders the games use. `Rendering.props` links them into each project, and gives each game its icon. |
| `Shared/Icons/` | `make_icons.py` (needs Pillow) draws the games' icons into each game's `Icon/` folder: `icon.ico` for the .exe and raw RGBA images for the window. Run it again after changing the drawings; `--preview` also writes a preview sheet. |

| MUX | DEMUX | NAND | NOR | NAND³ |
|---|---|---|---|---|
| [![MUX full adder](Mux/screenshots/full-adder.png)](Mux/README.md#screenshots) | [![DEMUX full adder](Demux/screenshots/full-adder.png)](Demux/README.md#screenshots) | [![NAND half adder](Nand/screenshots/half-adder.png)](Nand/README.md#screenshots) | [![NOR half adder](Nor/screenshots/half-adder.png)](Nor/README.md#screenshots) | [![NAND³ full adder](NandCubed/screenshots/full-adder.png)](NandCubed/README.md#screenshots) |

Requirements: the .NET 8 SDK and the Vulkan SDK (for `glslc`).

`dotnet build` here builds all five games (`Games.sln`). To play one, run `dotnet run` in its folder.

## Installers

```powershell
powershell -ExecutionPolicy Bypass -File Installer\build-installers.ps1
```

This publishes each game in Release as a single self-contained `.exe`, so players don't need .NET installed. It then builds an `.msi` for each game into `Installer\out`, named like `Nand-1.0.0-Setup.msi`.

- An installer installs for the current user only and needs no admin rights. It puts the game in `%LOCALAPPDATA%\Programs\<Game>` and adds a Start menu shortcut.
- Uninstalling leaves saves alone.
- Pass `-Version 1.1.0` for a new release, so it replaces the old one, or `-Games Nand,Nor` to build some games only.
- WiX comes as a NuGet package (`WixToolset.Sdk`), so nothing else needs installing.
