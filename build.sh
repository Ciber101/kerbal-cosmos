#!/bin/bash
# Kerbal Cosmos build (Linux/WSL with mono-mcs and mingw-w64, or Windows with Git Bash + mono).
# usage: ./build.sh <KSP_x64_Data/Managed folder (or a folder with copies of KSP's managed dlls)> [out dir]
#        ./build.sh setup        only the setup program
# Prebuilt binaries are already in GameData/KerbalCosmos: you only need this to change the code.
set -e
M="$1"; [ -d "$M" ] && M="$(cd "$M" && pwd)"; cd "$(dirname "$0")"
build_setup()
{
  T="$(mktemp -d)"; python3 - "$T/kc.ico" <<'P'
# the icon: a small spiral galaxy, drawn here (Python with numpy and pillow)
import sys, numpy as np
from PIL import Image
n = 256; y, x = np.mgrid[0:n, 0:n] / (n / 2) - 1 + 1 / n; x, y = x * .94 + y * .34, (y * .94 - x * .34) * 1.9; r = np.hypot(x, y); a = np.arctan2(y, x)
arm = (.5 + .5 * np.cos(2 * a - 9 * np.log(r + .08))) ** 2 * np.exp(-3.2 * r) * 2.2; core = np.exp(-(r / .16) ** 2) * 1.4 + np.exp(-5 * r) * .5; fade = np.clip((1 - r) * 4, 0, 1)
c = np.stack([arm * .55 + core, arm * .75 + core * .88, arm * 1.2 + core * .62], -1) * fade[..., None]; al = np.clip(c.max(-1) * 1.6, 0, 1); c = np.clip(c / np.maximum(al[..., None], 1e-3), 0, 1)
Image.fromarray((np.dstack([c, al]) * 255).astype(np.uint8), 'RGBA').save(sys.argv[1], sizes=[(s, s) for s in (16, 24, 32, 48, 64, 128, 256)])
P
  cat > "$T/kc.manifest" <<'P'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <assemblyIdentity version="1.0.0.0" name="KerbalCosmos.Setup" type="win32"/>
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3"><security><requestedPrivileges><requestedExecutionLevel level="asInvoker" uiAccess="false"/></requestedPrivileges></security></trustInfo>
  <dependency><dependentAssembly><assemblyIdentity type="win32" name="Microsoft.Windows.Common-Controls" version="6.0.0.0" processorArchitecture="*" publicKeyToken="6595b64144ccf1df" language="*"/></dependentAssembly></dependency>
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1"><application><supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}"/></application></compatibility>
</assembly>
P
  printf '1 ICON "%s"\n1 24 "%s"\n' "$T/kc.ico" "$T/kc.manifest" > "$T/kc.rc"; "${WINDRES:-x86_64-w64-mingw32-windres}" -O res "$T/kc.rc" "$T/kc.res"
  mcs $KCDEF -sdk:4.6.1-api -target:winexe -optimize+ -win32res:"$T/kc.res" -out:"setup/Kerbal Cosmos Setup.exe" -r:System.Windows.Forms -r:System.Drawing -r:System.IO.Compression -r:System.IO.Compression.FileSystem setup/Setup.cs setup/Copy.cs setup/Install.cs setup/Mods.cs setup/Versions.cs source/Shared/KCReleases.cs
  rm -rf "$T"; echo "built setup/Kerbal Cosmos Setup.exe"
}
if [ "$1" = setup ]; then build_setup; exit 0; fi
OUT="${2:-GameData/KerbalCosmos}"; P="$OUT/Plugins"; mkdir -p "$P" "$OUT/PluginData/Shaders"
H="$M/0Harmony.dll"; [ -f "$H" ] || H="$M/../../GameData/000_Harmony/0Harmony.dll"
U="UnityEngine UnityEngine.CoreModule UnityEngine.IMGUIModule UnityEngine.ParticleSystemModule UnityEngine.InputLegacyModule UnityEngine.TextRenderingModule UnityEngine.PhysicsModule UnityEngine.AnimationModule UnityEngine.ImageConversionModule UnityEngine.UI UnityEngine.UIModule UnityEngine.ScreenCaptureModule UnityEngine.AudioModule UnityEngine.UnityWebRequestModule"
R="-r:$M/Assembly-CSharp.dll -r:$H"; for d in $U; do R="$R -r:$M/$d.dll"; done
F="$KCDEF -target:library -sdk:4.5 -unsafe -optimize+ -nowarn:618,612,414,649,169,219"
python3 source/Terrain/gen_terrain.py source/Plugin && mv source/Plugin/kc_planet_terrain.hlsl "$OUT/PluginData/Shaders/"
mcs $F -out:"$P/KerbalCosmos.Camera.dll" $R source/Camera/*.cs
mcs $F -out:"$P/KerbalCosmos.Sky.dll" $R -r:"$P/KerbalCosmos.Camera.dll" source/Sky/*.cs
mcs $F -out:"$P/KerbalCosmos.dll" $R -r:"$P/KerbalCosmos.Camera.dll" -r:"$P/KerbalCosmos.Sky.dll" source/Plugin/*.cs source/Shared/*.cs
EVE="$(dirname "$M")/../GameData/EnvironmentalVisualEnhancements/Plugins"; [ -n "$EVE_DIR" ] && EVE="$EVE_DIR"
if [ -f "$EVE/Atmosphere.dll" ]; then mcs $F -out:"$P/KerbalCosmos.Clouds.dll" $R -r:"$P/KerbalCosmos.dll" -r:"$P/KerbalCosmos.Camera.dll" -r:"$EVE/Atmosphere.dll" -r:"$EVE/Utils.dll" -r:"$EVE/EVEManager.dll" source/Clouds/*.cs
else echo "EVE not found (set EVE_DIR): KerbalCosmos.Clouds.dll not rebuilt"; fi
if [ -f "$EVE/Utils.dll" ]; then mcs $F -out:"$P/KerbalCosmos.MenuFix.dll" $R -r:"$EVE/Utils.dll" -r:"$EVE/Atmosphere.dll" -r:"$EVE/EVEManager.dll" source/MenuFix/*.cs; fi
if python3 -c "import numpy" 2>/dev/null && command -v ffmpeg >/dev/null; then python3 source/Parts/build_parts.py "$OUT/Parts" --sounds; else echo "numpy or ffmpeg not found: warp drive models, textures and sounds not rebuilt"; fi
x86_64-w64-mingw32-g++ -O2 -shared -static -static-libgcc -static-libstdc++ -o "$OUT/PluginData/KCRender.dll" source/Native/KCRender.cpp -ld3d11 -ld3dcompiler_47 -ldxgi
build_setup
echo "built into $OUT"
