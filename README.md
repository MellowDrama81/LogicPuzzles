# Logic puzzle games

Two logic puzzle games in C# (.NET 8), drawn with a shared Vulkan renderer (Silk.NET).

| Folder | What's in it |
|---|---|
| [`Gate/`](Gate/README.md) | **GATE**: a square grid of 4-to-1 selector gates, wired cell by cell |
| [`Gates/`](Gates/README.md) | **GATES**: a hex-grid circuit board; each gate has inputs A and B and four outputs, one for each combination of A and B |
| `Shared/` | The Vulkan renderer, 2D batch, bitmap font and shaders both games use. `Rendering.props` links them into each project. |

Requirements: the .NET 8 SDK and the Vulkan SDK (for `glslc`).

`dotnet build` here builds both games (`Games.sln`). To play one, run `dotnet run` in its folder.
