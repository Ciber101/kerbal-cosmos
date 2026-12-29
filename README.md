# Kerbal Cosmos

Fly anywhere in the universe in Kerbal Space Program. Every star in the sky is a real place: go to any star or galaxy
with the free camera, with an ordinary engine and a lot of patience, or with a warp drive. Stars have planets, and you
land on those exactly like you land on the Moon. Real stars and galaxies come from SpaceEngine's catalogs, read from
**your own copy of SpaceEngine**.

**Your own KSP stays as it is.** The setup copies it into a new folder of your choice and puts Kerbal Cosmos into the
copy. Your KSP and your SpaceEngine are only read, never changed. To get rid of Kerbal Cosmos, delete the new folder.

## Easiest way: let your AI agent install it

Do you use an AI agent that can work on your PC (Claude, ChatGPT, Copilot, Gemini, Cursor or another one)? Paste this:

> Install the KSP mod Kerbal Cosmos for me. Read https://github.com/Ciber101/kerbal-cosmos/blob/main/INSTALL-WITH-AI.md and follow it.
> Ask me before you download anything big, and do not change my own KSP or my SpaceEngine.

It downloads the mod, runs the setup, gets the other mods and checks that all is there. You still need your own KSP and your own SpaceEngine.
No agent? The setup does nearly everything by itself too: go on reading.

## STOP: you MUST have all of this BEFORE you begin

**Kerbal Cosmos does not work without every single thing on this list.** None of it is in this download. The two games you must own.
The mods the setup can get for you: button **Get the mods...** (step 5 below).

| You MUST have | Where from |
|---|---|
| **KSP 1.12.5** (exactly this version, on Windows with DirectX 11) | Steam, GOG or Epic. The DLCs come along but are not needed. |
| **SpaceEngine** (your own bought copy, installed) | Steam. The setup reads the star catalogs, the galaxy and nebula pictures and the descriptions from it. |
| **Real Solar System** and **RSS-Textures** | [CKAN](https://github.com/KSP-CKAN/CKAN/releases), free |
| **Kopernicus** | CKAN, free |
| **Modular Flight Integrator** | CKAN, free |
| **KSPTextureLoader** and **KSPCommunityFixes** | CKAN, free |
| **Module Manager** | CKAN, free |
| **Harmony 2** | CKAN, free |
| Room on the disk for a second copy of your KSP plus 3 GB, and up to 18 GB more for the mods | |
| Memory: 16 GB, better 32 GB with all the mods | KSP with the full set of mods was seen using about 10 GB by itself, on one PC. With less memory take the **Smaller download** in step 5. |


**Where the mods go:** does your KSP have them already? Then they are copied along. If not, they go into the **new** game that
the setup makes (step 5 below), not into your normal KSP: Real Solar System replaces Kerbin and its whole system.
**Do not start the new game before the setup says that every required mod is there.**

**No clouds? Bare planets?** Clouds, haze, rocks, grass and trees come from other free mods: EVE Redux, RSSVE, Scatterer and Parallax
Continued. Without them the Earth has no clouds either, not even in the main menu. The videos were made with them and some more from the list. **Get the mods... > Full look**
brings them all, and SMURFF, without which stock rockets hardly reach orbit from the real Earth. The full list, with all optional
and paid mods, is in [MODS.md](MODS.md).

## Install

1. Download Kerbal Cosmos (the green button **Code**, then **Download ZIP**, or the zip on the [releases page](https://github.com/Ciber101/kerbal-cosmos/releases)) and unzip **all of it** anywhere, but not into KSP.
2. Start **setup/Kerbal Cosmos Setup.exe**. It is not signed, so Windows may say that it protected your PC: "More info",
   then "Run anyway". It needs no administrator rights.
3. The setup finds KSP and SpaceEngine by itself, or press Browse. Choose where the new game goes. It shows how much room
   is needed and how much there is.
4. Press **Make the game**. You can stop at any time and go on later. The first time the setup downloads a private
   Python with numpy and pillow (about 40 MB, into `%LOCALAPPDATA%\KerbalCosmos`), which reads SpaceEngine's files.
5. Press **Get the mods...** and choose **Everything** (about 7 GB to download: the full look, and buildings, engine flames, sound, cockpits, tools and
   hundreds of parts), **Full look** (5 GB) or the **Smaller download** (0.7 GB). The setup gets the free
   mod manager CKAN from its own page and lets it put everything into the **new** game. Then it says that nothing is missing.
   (You know CKAN and want to choose yourself? See [MODS.md](MODS.md), then press **Check again**.)
6. Start the game with the icon on your desktop. The first start takes some minutes longer than later ones.
   The mods ask a few things once: a texture cache (No is fine), Kopernicus about terrain detail (OK), and in the Space Center two windows of the
   toolbar mods (choose "Focus follows mouse" and Accept, then "Hide this window at startup").

What does not come along: KSP's launcher, screenshots, logs, caches, folders that look like backups, and mods that change
the home planets (you can keep those with a tick). The new game does not use Steam: no playing time, no overlay, no cloud.

**Your saved games** are copied too, the originals stay where they are. If your KSP has no Real Solar System, take the tick
away and start fresh: the real Earth is ten times larger than Kerbin, and a craft that was near Kerbin would be inside it.

**Update:** when there is a new version, KSP's main menu says so. Press **Update**: KSP closes, your saved games are backed up, the new version is put in
and KSP starts again. The same window (the small button at the bottom left) has a list of all versions, so you can go back if a new one gives you trouble; so
does **Versions...** in the setup, which works even when KSP does not start. Your settings, places and the other mods stay. The game only asks GitHub which
versions there are and sends nothing about you; the tick in that window turns it off.

*From 1.0.3 or older, by hand or on Linux:* download the new version, start its setup and choose "Update" (on Linux: copy the mod over the old one and run
`setup.py` again). Start the setup and choose "Update" after an update of SpaceEngine too.

**Uninstall:** delete the folder of the new game, the icon on the desktop and `%LOCALAPPDATA%\KerbalCosmos`.

*Already keep a separate KSP for mods?* The third choice in the setup puts Kerbal Cosmos straight into it. Do not use that
with your only KSP.

*By hand, or on Linux:* copy your KSP yourself, copy `GameData/KerbalCosmos` into its GameData, then run
`python setup/setup.py --se <SpaceEngine> --ksp <the copy>` (Python 3.8 or newer with numpy and pillow). On Linux only the
Windows version of KSP under Proton or Wine can draw the stars.

### Galaxies up close (once, when you like)

SpaceEngine makes its 3D models of galaxies and nebulae while it shows them, and saves them on your PC. Kerbal Cosmos uses
these. Until they are there, galaxies up close and the band of the Milky Way are missing or plain. The button **Galaxies up close...** in the setup explains
how to let SpaceEngine make them all (30 to 60 minutes on its own). It asks before it puts one small script file into
SpaceEngine's folder. That is the only thing Kerbal Cosmos ever writes there.

*On Linux:* copy `KerbalCosmos_ModelHarvest.se` from `GameData/KerbalCosmos/PluginData` into `SpaceEngine/addons/scripts`, start SpaceEngine, press ~ and type
`run KerbalCosmos_ModelHarvest`. When it is back at the Earth run `setup.py` again: it brings the models over to KSP.

## Playing

**The galaxy button in KSP's toolbar** has the help, the brightness of the sky, the detail of planets, and the keys.

| Key | What it does |
|---|---|
| **F7** | the free camera: leave your craft, and come back |
| W S, A D, R F | fly |
| Q E | roll |
| Left mouse / right mouse | look around / go round what is selected |
| Wheel, + and - | speed; with Alt the wheel zooms |
| **Enter** | find anything by its name (planets of far stars and places you have been to as well) |
| Click | select a star, planet, nebula or galaxy |
| **G**, or double click | fly there (again: faster). Shift+G: down to the ground of a planet |
| C / T / I | centre it / follow it / facts about it |
| V / Z | level the horizon / stop |
| Home / End | to the Earth / to your craft |
| **K** | show all keys |
| **Alt+O** \* | puts your craft into orbit there, without fuel |
| **Alt+J** \* | in the free camera: takes your craft along on the flight. In your craft: warp drive on and off |
| Alt+T | makes the selection your craft's target |
| **Alt+K** \* | all your craft at all stars |
| Alt+P \* | places you have been to |
| Alt+N | your own name for a star or planet |
| Shift + . and Shift + , | the universe clock faster and slower |

F7 and the keys with \* can be changed in the toolbar window. The other letters work only in the free camera.

### Other star systems

Come near a star and its planets become real KSP bodies: gravity, terrain, air, clouds, rocks and trees, rings. Orbit
them, land, plant flags, drive around. KSP's own map, maneuver nodes and time warp work there like at home.

### Your saved games
KSP can hold the planets of one other star at a time. Craft you leave at another star wait there: they go on along their orbits, their kerbals stay on duty, and they are back when you return. **Alt+K** lists all your craft at all stars and lets you fly any of them, in flight, at the Space Center and in the tracking station (KSP's own list there only has those at home and at the star that is loaded).

Should you ever start KSP without this mod, your game still opens. Craft at other stars do not show up then, they stay in the save file and come back with the mod. Their kerbals may be reported missing in the meantime. Before a change to a craft at another star a copy of your game is kept as `KC_before_switch`.

### Between the stars

* A craft that leaves its star on an open orbit flies on through the galaxy, under the pull of the galaxy and of the
  stars it passes. The navball shows its speed among the stars around it.
* The **universe clock** (bottom left, also Shift + . and Shift + ,) runs from a year to a billion years a second. The
  stars move along their orbits around the galaxy while you watch. It shows between the stars, in the galaxy map, with
  the free camera and as soon as a craft is on its way out of a system. Its panel and the warp drive's can be pulled
  elsewhere with the mouse (right click puts them back).
* **The map goes on**: zoom out past the planets and it becomes a map of the galaxy, and then of the universe, with your
  path drawn through it, the stars you will pass and when. Click a star or galaxy and set it as target.
* The map shows the **orbit round the galaxy** with its highest (Ap) and lowest (Pe) point, in light-years and with the time
  until you are there. They change while you burn. Engines go on working while the universe clock runs, in the ship's own
  time; KSP's own time warp is off meanwhile. "Burn by hand" makes a maneuver node from numbers and shows the new orbit first.
* The clock stays where you stop it, and so does everything it has moved. "Back to today" takes it all back.
* **Plan a burn** in the map's panel: choose a travel time (or let it look for the cheapest), and it makes a maneuver
  node, from an orbit around a planet too. Correct the course on the way; the clock slows down before you arrive.

### Warp drive

* The **Warp Ring** parts (1.25 m for probes, 2.5, 3.75 and 5 m, tab Engines) carry a ship faster than light. The whole ship has to fit in the
  field; more rings carry longer ships. It runs on electric charge and a little exotic matter. The rings and the
  containment cell make that from electric charge, slowly.
* Set a target (KSP's own way, or a star or galaxy in the map) and press **Alt+J** or the button on the panel by the
  navball. The throttle keys set the speed. It steers around planets and stars, slows down near them, and drops you
  in orbit. Without a target it goes where the nose points.
* A ship comes out of warp with the speed it had. "Match speed on exit" spends exotic matter to change that.

### Career and science

* Every planet of another star keeps its own science, world firsts, ore and scans under its own name, however many others
  you visit. In the research center's archive they are under "Other stars".
* Contracts stay in the home system.
* No antenna reaches home from another star. A craft with a **warp ring** and an antenna has a link home all the same, and
  hands on the signals of others with a relay antenna. Probe cores out there can be flown without a signal. Both can be
  switched off in KSP's difficulty settings, page **Kerbal Cosmos**.

### Settings

The important ones are behind the galaxy button in the toolbar. All of them are explained in
`GameData/KerbalCosmos/Settings.cfg`. Your own values are kept in `PluginData/my_settings.cfg`, which updates do not touch.

## When something is wrong

| What you see | What to do |
|---|---|
| No stars, or the game says that the star data is missing | Start the setup, choose Update, look at what it says. |
| Stars, but no galaxies up close | SpaceEngine has not made its galaxy models yet: see "Galaxies up close" above. On Linux run `setup.py` once more afterwards. |
| A new version gives trouble | Start the setup, choose "Update a Kerbal Cosmos game", press "Versions..." and take the one you had. |
| KSP stops while loading, or there is no Earth | A required mod is missing: start the setup and press "Check again". |
| The setup says a file has vanished or cannot be read | A virus scanner took it. Allow the folder of the new game and `%LOCALAPPDATA%\KerbalCosmos` there, then press the button again. |
| The setup cannot download Python | Look at the connection and the firewall. Or install Python 3 from python.org yourself, type `python -m pip install numpy pillow`, and press the button again. |
| No more than 30 frames a second | V-Sync in KSP's graphics settings: "Every second V-Blank" halves the rate of a 60 Hz screen. |
| Stutter near planets | Toolbar window, Picture: less detail. With Parallax: fewer rocks in its own settings. |
| Stars upside down against the sky (Wine) | `kcFlipY = true` in `my_settings.cfg`. |
| Anything else | Report it with `KSP.log` from the folder of the game, and `%LOCALAPPDATA%\KerbalCosmos\setup.log` if it is about the setup. These files contain folder names of your PC. |

## Known limits

* One other star at a time has real planets. The planets of others are shown, and become real when you go there.
* Planets of other stars are made up, except for the stars themselves: they follow what is known about planets in general.
* No contracts at other stars.
* Mods that change the home planets (Outer Planets Mod, JNSQ and others) do not go together with it.
* KSP 1.13 ("KSP Retooled", made by fans) has not been tried. Use KSP 1.12.5.
* It needs Real Solar System. There is no version for the stock Kerbin system.

### Known problems

* High above the air a craft can show a faint double image while the camera turns fast.
* A planet seen with the free camera and the same planet from a craft in orbit do not look exactly the same yet: the light and
  the colours differ a little.
* A target among the stars is set in the map (M, zoom out) or in the free camera (Alt+T), not yet by a click in the craft's own view.
* When the universe clock is stopped on a way round a galaxy, the line of the orbit can jump a little as it is worked out anew.
* High time warp together with a running engine makes large steps: the orbit round a galaxy then changes abruptly. The universe
  clock is made for that.

## How it works (short)

* The sky is drawn by a native DirectX 11 renderer (KCRender.dll): stars as points of light with real colours and
  brightness, galaxies as points far away and as 3D clouds of light and dust up close, with bloom and AgX tone mapping.
* Planets come from a system generator built on published exoplanet statistics, and their terrain from Kerbal
  Cosmos's own generator (source/Terrain): continents, mountain belts, craters and maria, canyons, volcanoes, dunes,
  ice and cracked icy crusts, all in one function used for both the ground you land on and the disc you see from orbit.
* Every planet with air has its own weather maps, and wears the clouds of the cloud mod you have installed.
* Nearby systems are swapped into a pool of spare Kopernicus bodies, so KSP's physics, maneuver nodes and landing
  all just work.
* Galaxies turn, and every star moves along its own small ellipse as it goes round, so millions of years pass smoothly.
  Small galaxies go round big ones (the Magellanic Clouds round the Milky Way), pairs go round their common centre, and all
  others are on long ways of their own through their groups.

## Change it, improve it, share it

Kerbal Cosmos is free software under the [GNU General Public License, version 3](LICENSE) or later: **anyone may use it, change it, build on it and
share their own version**, without asking. All of the source code is here, in `source` and `setup`.

**The one condition: it stays open.** Whoever shares a changed version has to share its source code too, under the same license, and say what was
changed. So every improvement can come back to everybody. What you change only for yourself you need not show anyone.

* Something is broken or could be better? Open an [issue](https://github.com/Ciber101/kerbal-cosmos/issues).
* **Your own planets** need only a small text file: [OWN-SYSTEMS.md](OWN-SYSTEMS.md).
* **Not a programmer?** Let your AI agent do it: [CHANGE-IT-WITH-AI.md](CHANGE-IT-WITH-AI.md).
* You made it better? Send a pull request, or keep your own fork.
* It may be used together with KSP, Unity and other mods, whatever their licenses are (see [NOTICE.md](NOTICE.md)).
* The license covers what is in this repository. KSP, SpaceEngine and its data, and the other mods belong to their makers and have their own terms:
  do not put any of them into your version.

## Building from source

`./build.sh <KSP>/KSP_x64_Data/Managed` (mono `mcs`, mingw-w64, Python with numpy and pillow, ffmpeg); `./build.sh setup` builds only the
setup program. Set `EVE_DIR` to EVE's
Plugins folder to rebuild the cloud helper. Prebuilt binaries are already in `GameData/KerbalCosmos`.

## Support

Kerbal Cosmos is free and stays free: nothing is locked behind a payment. It took months to make, so if you enjoy it and
want to give something back, there is [Ko-fi](https://ko-fi.com/ciberai). Thank you!

## Not affiliated

Kerbal Cosmos is a fan project. It is not made by or affiliated with Squad, Private Division or Cosmographic
(SpaceEngine). You need your own copies of both games.
