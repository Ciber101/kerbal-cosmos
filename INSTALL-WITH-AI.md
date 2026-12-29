# Installing Kerbal Cosmos: instructions for an AI agent

You are helping a player to install Kerbal Cosmos, a free mod for Kerbal Space Program 1.12.5, on Windows. The setup does the work.
You find the folders, start it, read what it says and tell the player in plain words how it went.

## Rules

* The player needs their **own KSP 1.12.5** and their **own copy of SpaceEngine** (the version on Steam), both installed. Check that first.
  When one is missing, say so and stop. Do not look for copies of either game anywhere else.
* Never change the player's own KSP or SpaceEngine. The setup only reads them and makes a **new** game in a new folder.
* Ask before big downloads, and which set the player wants: everything is about 7 GB (18 GB on the disk), the full look about 5 GB (12 GB on the disk), the small set about 0.7 GB (2 GB on the disk).
* No administrator rights: start everything as the normal user. CKAN refuses to work as administrator.
* KSP and CKAN must be closed while the setup works.
* The setup is not signed. When Windows or a virus scanner stops it, tell the player and let them decide. Do not switch protection off.

## 1. Look

| What | Where it usually is |
|---|---|
| KSP | `C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program` (the folder with `KSP_x64.exe`; `readme.txt` in it names the version) |
| SpaceEngine | `C:\Program Files (x86)\Steam\steamapps\common\SpaceEngine` (the folder with `data\catalogs\Catalogs.pak`) |
| other Steam libraries | listed in `C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf` |

The new game needs room for a copy of the player's KSP, plus 3 GB, plus the mods. Choose a drive that has it, and a short path outside
`Program Files` and outside OneDrive, for example `D:\Games\Kerbal Cosmos`. Tell the player which folders you take.

Does the player's KSP have other planet packs, or saved games they care about? The saved games are copied and the originals stay. But when their KSP has no Real Solar
System, craft near the small Kerbin would end up inside the real Earth: use `--no-saves` for a fresh start and tell them.

## 2. Install (PowerShell)

```powershell
$d = "$env:USERPROFILE\Downloads\kerbal-cosmos"
Invoke-WebRequest "https://github.com/Ciber101/kerbal-cosmos/archive/refs/heads/main.zip" -OutFile "$d.zip"
Expand-Archive "$d.zip" $d -Force
$setup = "$d\kerbal-cosmos-main\setup\Kerbal Cosmos Setup.exe"
$p = Start-Process $setup -Wait -PassThru -ArgumentList '--batch --new "D:\Games\Kerbal Cosmos" --mods full'
$p.ExitCode      # 0: well, 1: something is wrong, 2: stopped
Get-Content "$env:LOCALAPPDATA\KerbalCosmos\setup.log" -Tail 60
```

It takes from a few minutes to an hour, depending on the size of the player's KSP and the connection. `setup.log` grows while it works. Read it now and then.

| Option | |
|---|---|
| `--new <folder>` | makes the new game there. When it stopped half way, the same command goes on where it was |
| `--update <folder>` | brings a game this setup made up to date (its saved games are backed up first) |
| `--mods everything` | the full look, and buildings, engine flames, sound, cockpits, tools and hundreds of parts: what the mod is played and tested with. Mods that cannot be had are left out and named in the log |
| `--mods full` | gets all the mods it needs, and clouds, air, light, rocks, grass and trees |
| `--mods small` | the same without the ground cover. `--mods needed`: only what it cannot do without, no clouds |
| `--ksp <folder>`, `--se <folder>` | when the setup does not find KSP or SpaceEngine by itself |
| `--no-saves`, `--no-shortcut` | without the saved games, without the icon on the desktop |

Only the mods are missing in a game that is made already? `--batch --update "<folder>" --mods full`.

## 3. Check

* Exit code 0, and `setup.log` ends without `STOPPED` and without `BEFORE YOU START IT`.
* `<new game>\GameData` holds `KerbalCosmos`, `Kopernicus`, `ModularFlightIntegrator`, `000_Harmony`, `KSPTextureLoader`, `RealSolarSystem`, `RSS-Textures` and a `ModuleManager*.dll`.
  For the full look also `EnvironmentalVisualEnhancements`, `RSSVE`, `Scatterer` and `ParallaxContinued`.
* Something is wrong? The reason is in `setup.log`. Solve it and run the same command again.

## 4. Tell the player

* Start the game with the new icon on the desktop, not from Steam. The first start takes some minutes longer.
* Some mods ask a few things once at the first start: a texture cache (No is fine), Kopernicus about terrain detail (OK), two windows of the toolbar mods (Accept, Hide).
* In flight **F7** starts the free camera, **Enter** finds any star by name, **G** flies there. The galaxy button in KSP's toolbar has the help.
* Once, when they like: **Galaxies up close...** in the setup. SpaceEngine then makes its galaxy models (30 to 60 minutes). Until then galaxies up close and the
  band of the Milky Way look plain.
* To get rid of everything: delete the folder of the new game. Their own KSP is as it was.
* Problems: `<new game>\KSP.log`, and https://github.com/Ciber101/kerbal-cosmos/issues

## Later

* **Galaxies up close** need SpaceEngine's own models, once. Put `PluginData/KerbalCosmos_ModelHarvest.se` into `SpaceEngine/addons/scripts` (ask the player first), let the player start SpaceEngine, press ~ and type `run KerbalCosmos_ModelHarvest`, and wait 30 to 60 minutes. On Linux run `setup.py` again afterwards: it copies the models from Proton's folder to where KSP sees them.
* **Updates**: the game's main menu offers them. By command line: `"Kerbal Cosmos Setup.exe" --switch <version> --game "<game folder>" --batch` with KSP closed. It downloads, checks, backs up the saved games and changes the version; an older version works the same way.
* The player wants something changed: see [CHANGE-IT-WITH-AI.md](CHANGE-IT-WITH-AI.md) and [OWN-SYSTEMS.md](OWN-SYSTEMS.md).
