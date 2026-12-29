# Changing Kerbal Cosmos with an AI agent

For players: open your AI agent (one that can work with files on your PC), give it this link and say what you want changed:
`https://github.com/Ciber101/kerbal-cosmos/blob/main/CHANGE-IT-WITH-AI.md`

Only want other planets? That needs no code: see [OWN-SYSTEMS.md](OWN-SYSTEMS.md). Settings are explained in `GameData/KerbalCosmos/Settings.cfg`.

## For the agent

**Rules**
* Work in a copy of the repository and test in a separate copy of KSP (the setup makes one), never in the player's only game. Back up `saves` first.
* Never put files of KSP, SpaceEngine or other mods into the repository or a version you share. The star data in `PluginData` is made on each PC from the player's own SpaceEngine: do not share it.
* The license is GPL 3 or later: whoever shares a changed version shares its source code under the same license and says what was changed.
* Saved games depend on the planets staying the same. Do not change the order or number of random draws (`U()`) in `KCPlanets.cs` and `KCEdition.cs`; `First` there must never change.

**Where things are**

| | |
|---|---|
| `source/Plugin` | the mod: `KCStars`, `KCGalaxies`, `KCGalaxyPoints` (sky), `KCPlanets`, `KCEdition`, `KCOwnSystems` (which planets there are), `KCProxies` (makes them real KSP bodies), `KCGround`, `KCScaledMaps` (terrain), `KCMap`, `KCCruise` (between the stars), `KCWarp*` (the drive), `KCHelp`, `KCUpdate`, `KCSet` (windows, updates, settings) |
| `source/Camera` | the free camera and its keys |
| `source/Terrain` | the terrain generator; it writes the C# and the shader version, change it only there |
| `source/Clouds`, `source/MenuFix`, `source/Sky` | EVE clouds, the main menu, the sky picture |
| `source/Native/KCRender.cpp` | the DirectX 11 renderer |
| `GameData/KerbalCosmos/PluginData/Shaders` | HLSL shaders, compiled when the game starts: they can be changed without building |
| `setup` | the setup program (C#) and what builds the star data (Python) |

**Building**: `./build.sh "<KSP>/KSP_x64_Data/Managed"` on Linux, WSL or Git Bash with Mono; the renderer and the setup's icon need mingw-w64. Set `EVE_DIR` to EVE's `Plugins` folder to build the cloud part too. Without a change to one of the parts its ready-made file can stay.

**Testing**: copy `GameData/KerbalCosmos` over the one in the test game, but keep its `PluginData` (only replace `Shaders` and `KCRender.dll` in there). Start KSP, then read `KSP.log`: lines of the mod begin with `[KerbalCosmos.`, errors with `[EXC` or `[ERR`. Look at the main menu, a flight, the free camera (F7), a planet of another star and the map.

**Giving it back**: small, clear changes as a pull request at https://github.com/Ciber101/kerbal-cosmos/pulls, with what was changed, why, and how it was tested.
