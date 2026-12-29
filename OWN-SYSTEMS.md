# Your own star systems

You can give any star your own planets with a small text file. Nothing has to be built, and updates of Kerbal Cosmos do not touch it.

1. Make a folder of your own in `GameData`, for example `GameData/MySystems`, and in it a file such as `barnard.cfg`. (Not inside `GameData/KerbalCosmos`.)
2. Write the system, start KSP, press **F7**, then **Enter**, type the name of the star, and **G** to fly there.

```
KC_SYSTEM
{
	star = Barnard's Star            // a name the star has in the game (Enter in the free camera finds them)
	PLANET
	{
		name = Haven
		distance = 0.06              // from the star, in AU (the Earth is at 1). Near small, dim stars it is warm close in
		mass = 1.1                   // Earth = 1
		water = 0.6                  // 0 to 1: how much of it is sea
		air = 0.45                   // 0 to 1: none to very thick
		MOON
		{
			name = Pebble
			distance = 20            // from the planet's centre, in radii of the planet
			mass = 0.01
		}
	}
	PLANET
	{
		name = Big Tom
		distance = 0.4
		mass = 300
		rings = true
		moons = false
	}
}
```

Only `distance` and `mass` matter; everything left out is chosen for you, always the same way.

| For a PLANET | |
|---|---|
| `type` | `rocky`, `icy`, `lava`, `gas` or `icegiant`. Left out: from mass and radius |
| `radius` | Earth = 1. Left out: from the mass |
| `eccentricity`, `inclination` | shape and tilt (degrees) of the orbit |
| `water`, `air` | 0 to 1, for planets with a ground |
| `color`, `color2` | the two main colours, `red, green, blue` from 0 to 1, for example `0.6, 0.3, 0.2` |
| `rings` | `true` or `false` |
| `moons` | `false`: none. With `MOON` blocks only those. Left out: chosen for you |

A `MOON` takes `name`, `distance`, `mass`, `radius`, `water`, `air`, `color`, `color2`.

* A system can have 24 planets and moons together.
* The planets of that star are replaced, all of them.
* If a saved game already has a craft at that star, the star keeps its old planets in that game.
* Mistakes are named in `KSP.log`; look for `KerbalCosmos.OwnSystems`.

**With an AI:** give it this page and say what you want, for example "make me a system around Tau Ceti with two water worlds and a ringed giant".
