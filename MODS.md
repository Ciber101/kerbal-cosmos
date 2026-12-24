# Mods

Kerbal Cosmos does not include any other mod. Install these yourself (CKAN finds all of the free ones).

All of them go into the game that the setup made, not into your own KSP. In CKAN press "Add new" in the list of games and
choose the new folder first.

## Required

| Mod | Why |
|---|---|
| [Real Solar System](https://github.com/KSP-RO/RealSolarSystem/releases) and [RSS-Textures](https://github.com/KSP-RO/RSS-Textures/releases) | The home system. The Earth, the Moon and the planets stay exactly as RSS makes them. Any size of the textures works. |
| [Kopernicus](https://github.com/Kopernicus/Kopernicus/releases) | Planets, rings and the light of stars. |
| [Modular Flight Integrator](https://ksp.sarbian.com/jenkins/job/ModularFlightIntegrator/) | Kopernicus needs it. |
| [KSPTextureLoader](https://github.com/Phantomical/KSPTextureLoader/releases) and [KSPBurst](https://github.com/KSPModdingLibs/KSPBurst/releases) | The newer versions of Kopernicus need them. |
| [Module Manager](https://ksp.sarbian.com/jenkins/job/ModuleManager/) | Changes to configuration files. |
| [Harmony 2](https://github.com/KSPModdingLibs/HarmonyKSP/releases) (folder `000_Harmony`) | Changes to KSP's code while it runs. |

CKAN installs all of them when you choose "Real Solar System". The setup checks each one and says what is missing.
SpaceEngine is not a mod but is needed as well: see the README.

## Strongly recommended (planets look bare without them)

| Mod | What it adds at other stars |
|---|---|
| Scatterer | Air and haze, seen from orbit and from the ground. Its temporal anti-aliasing is switched off by a patch: it smears clouds and stars. |
| EVE Redux | Clouds. Every planet with air gets its own weather. |
| RSSVE | Clouds and air of the Earth and the other planets at home. Also the pattern for clouds elsewhere. |
| Parallax Continued with its packs (Stock Scatter, Terrain, Planet Textures) | Rocks, grass and trees (without it: plainer rocks and KSP's own trees and cacti). |

## Optional

| Mod | What it changes |
|---|---|
| Deferred | Better lighting on the ground. |
| TUFX | Post processing. The free-fly camera keeps your profile. Smoothing of the sky camera is switched off (it blurs the stars) and temporal smoothing becomes SMAA. |
| Distant Object Enhancement | Distant flares. Kerbal Cosmos fixes its sky darkening in deep space. |
| Kerbal Konstructs | Launch sites move with the home system. |
| Better Time Warp | Higher time warp rates: at these distances the stock ones are slow. |
| TweakScale | Warp rings of any size. |
| Community Tech Tree | The warp drive moves to its last nodes. |
| Trajectories, Singularity | Work normally. |

## Paid

**blackrack's volumetric clouds** (his own build of EVE Redux together with StockVolumetricClouds, instead of the free EVE
Redux) cost money, on his Patreon. They are not needed. With them, planets with air get volumetric clouds and weather, the
Earth and the other planets at home too. Without them the Earth keeps RSSVE's clouds and other planets get flat layers
from EVE Redux.

## Do not go together with it

* Everything that moves or replaces the home planets: KSRSS, JNSQ, Galileo's Planet Pack, Outer Planets Mod, Beyond Home,
  Minor Planets Expansion, Sigma Dimensions and others. The setup leaves the ones it knows out of the new game (you can
  keep them with a tick). In your own KSP they stay.
* Principia has never been tried with it. It moves planets by its own physics, so do not expect it to work.
