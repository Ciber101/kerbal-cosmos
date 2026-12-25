# Notices

Kerbal Cosmos. Copyright (c) 2026 Kerbal Cosmos contributors.

This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the
Free Software Foundation, either version 3 of the License, or (at your option) any later version. It is distributed in the hope that it will be
useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. The full text is in
[LICENSE](LICENSE).

**Additional permission under section 7 of the GNU GPL version 3:** if you modify this program, or any covered work, by linking or combining it
with Kerbal Space Program, the Unity engine, or other mods for Kerbal Space Program (or modified versions of those), the licensors of this program
grant you additional permission to convey the resulting work. This does not cover those other works themselves: they stay under their own terms.

## Work of others in here

* AgX display transform by Troy Sobotka; the fitted approximation in `kc_tone.hlsl` is from "Minimal AgX", Copyright (c)
  2024 Missing Deadlines (Benjamin Wrensch), used under the MIT License (its text is at the end of this page).
* CIE 1931 colour matching functions: the analytic multi-lobe fit of Wyman, Sloan and Shirley, "Simple Analytic
  Approximations to the CIE XYZ Color Matching Functions", JCGT 2(2), 2013.
* Mass-radius relation: Chen and Kipping, ApJ 834, 17 (2017). Luminosity function: Schechter, ApJ 203, 297 (1976).
* Gradient noise gradients and fade curve: Ken Perlin, "Improving Noise" (2002). Hash finaliser: MurmurHash3 (public domain).
* Bloom tap weights: Daniel Rakos, "Efficient Gaussian blur with linear sampling" (2010). Firefly-safe average: Brian Karis (2014).
* Star, galaxy and nebula data are read at install time from the player's own SpaceEngine installation and are not
  part of this repository.

## MIT License (for the parts of "Minimal AgX" in `kc_tone.hlsl`)

Copyright (c) 2024 Missing Deadlines (Benjamin Wrensch)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
