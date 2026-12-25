// Gets the other mods that Kerbal Cosmos needs, and those that make it look its best, into the finished game: with CKAN, the mod manager for KSP.
// CKAN itself comes from its own page on GitHub, and it takes every mod from where its author put it. Nothing of them is in this download.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

partial class KCSetup
{
    const string CKAN_EXE = "https://github.com/KSP-CKAN/CKAN/releases/latest/download/ckan.exe";
    // CKAN's name, what shows that it is there already, and in which set it is (1: needed, 2: clouds, air and light, 4: ground with rocks, grass and trees). All are named one by one:
    // whatever several mods could provide (Scatterer's settings, the size of the textures), and anything in a list from a file, CKAN may leave out without a word
    static readonly string[,] PACK =
    {
        { "RealSolarSystem", "RealSolarSystem/RealSolarSystem.cfg", "1" }, { "EnvironmentalVisualEnhancements", "EnvironmentalVisualEnhancements/Plugins/*", "2" }, { "RSSVE-HR", "RSSVE/*", "2" }, { "Scatterer-config", "Scatterer/config/config.cfg", "2" }, { "Scatterer-sunflare", "StockScattererConfigs/Sunflares/*", "2" }, { "Scatterer", "Scatterer/Scatterer.dll", "2" },
        { "Deferred", "zzz_Deferred/*", "2" }, { "TUFX", "TUFX/*", "2" }, { "BetterTimeWarpCont", "BetterTimeWarp/*", "2" }, { "SMURFF", "SMURFF/*", "2" }, { "KSPBurst", "000_KSPBurst/*", "4" }, { "ParallaxContinued", "ParallaxContinued/*", "4" },
        { "ParallaxContinued-Terrain-Textures", "Parallax_StockTerrainTextures/*", "4" }, { "ParallaxContinued-Scatter-Textures", "Parallax_StockScatterTextures/*", "4" }, { "ParallaxContinued-Planet-Textures", "Parallax_StockPlanetTextures/*", "4" }
    };
    // the rest of what Kerbal Cosmos is played and tested with: buildings, flames, sound, cockpits, tools and parts (CKAN's name, its folder). Nothing hangs on them: one that
    // cannot be had is left out. Not here: paid mods, and those for other planet packs
    static readonly string[,] MORE =
    {
        { "KerbalKonstructs", "KerbalKonstructs" }, { "KSCSwitcher", "KSCSwitcher" }, { "DistantObject-default", "DistantObject" }, { "DistantObject", "DistantObject" },
        { "PlanetShine", "PlanetShine" }, { "PlanetShine-Config-Default", "PlanetShine" }, { "Singularity", "Singularity" }, { "Firefly", "Firefly" }, { "TexturesUnlimited", "000_TexturesUnlimited" },
        { "ReStock", "ReStock" }, { "Waterfall", "Waterfall" }, { "StockWaterfallEffects", "StockWaterfallEffects" }, { "WaterfallRestock", "WaterfallRestock" },
        { "RocketSoundEnhancement", "RocketSoundEnhancement" }, { "RocketSoundEnhancement-Config-Default", "RocketSoundEnhancementDefault" }, { "Chatterer", "Chatterer" },
        { "ChattererExtended", "Chatterer/ChattererExtended.version" }, { "ThroughTheEyesOfaKerbal", "ThroughTheEyes" }, { "FreeIva", "FreeIva" }, { "RasterPropMonitor", "JSI" },
        { "RasterPropMonitor-Core", "JSI" }, { "Reviva", "Reviva" }, { "CameraTools", "CameraTools" }, { "Trajectories", "Trajectories" }, { "KerbalEngineerRedux", "KerbalEngineer" },
        { "KerbalJointReinforcementContinued", "KerbalJointReinforcement" }, { "TweakScaleRescaled", "TweakScale" }, { "HUDReplacer", "HUDReplacer" }, { "ZTheme", "ZTheme" },
        { "VaporCones", "VaporCones" }, { "ConformalDecals", "ConformalDecals" }, { "DiRT", "DiRT" }, { "MirrorShields", "MirrorShields" }, { "KerbalizedFlagpack", "KerbalizedFlagpack" },
        { "HangerExtenderExtended", "FShangarExtender" }, { "CustomBarnKit", "CustomBarnKit" }, { "HideEmptyTechNodes", "HideEmptyTechTreeNodes" }, { "CommunityTechTree", "CommunityTechTree" },
        { "BallisticFoxsLukewarmTUFXProfile", "Fox's Profiles" }, { "BallisticFoxsNeutralTUFXProfile", "Fox's Profiles" }, { "BallisticFoxsVintageTUFXProfile", "Fox's Profiles" },
        { "C1ustasTUFXProfiles", "Adiri's TUFX Profiles" }, { "NearFutureAeronautics", "NearFutureAeronautics" }, { "NearFutureConstruction", "NearFutureConstruction" },
        { "NearFutureElectrical", "NearFutureElectrical" }, { "NearFutureElectrical-Core", "NearFutureElectrical" }, { "NearFutureProps", "NearFutureProps" },
        { "NearFuturePropulsion", "NearFuturePropulsion" }, { "NearFutureSolar", "NearFutureSolar" }, { "NearFutureSolar-Core", "NearFutureSolar" }, { "NearFutureSpacecraft", "NearFutureSpacecraft" },
        { "FarFutureTechnologies", "FarFutureTechnologies" }, { "KerbalAtomics", "KerbalAtomics" }, { "KerbalAtomics-NTRModSupport", "KerbalAtomicsLH2NTRModSupport" }, { "CryoTanks", "CryoTanks" },
        { "HeatControl", "HeatControl" }, { "SystemHeat", "SystemHeat" }, { "SystemHeat-Converters", "SystemHeatConverters" }, { "SystemHeat-FissionEngines", "SystemHeatFissionEngines" },
        { "SystemHeat-FissionReactors", "SystemHeatFissionReactors" }, { "SystemHeat-Harvesters", "SystemHeatHarvesters" }, { "StationPartsExpansionRedux", "StationPartsExpansionRedux" },
        { "StationPartsExpansionRedux-IVAs", "StationPartsExpansionReduxIVAs" }, { "KerbalPlanetaryBaseSystems", "PlanetaryBaseInc" }, { "PlanetsideExplorationTechnologies", "Benjee10_MMSEV" },
        { "OPTSpacePlaneMain", "OPT" }, { "OPTReconfig", "OPT_Reconfig" }, { "ProceduralParts", "ProceduralParts" }, { "KerBalloons", "KerBalloons" }, { "DeepFreeze", "REPOSoftTech/DeepFreeze" },
        { "SillyPhotonDrives", "SillyPhotonDrives" }
    };
    const string FULL = "full", SMALL = "small", NEEDED_ONLY = "needed", ALL_OF_IT = "everything";

    /// <summary>Which set (null: none).</summary>
    string AskMods()
    {
        string got = null; using (var f = new Form { Text = "Get the mods", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Font, Padding = new Padding(12) })
        {
            var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill }; f.Controls.Add(p);
            p.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(600, 0), Margin = new Padding(3, 3, 3, 10), Text = "This gets the free program CKAN and lets it put the mods into\n" + Target + "\n\nEvery mod comes from its own author's page." + (Is == Way.Into ? "" : " Your own KSP is not touched.") + " Mods that are there already stay as they are." });
            foreach (string[] o in new[] { new[] { ALL_OF_IT, "Everything it is played and tested with\nfull look, flames, sound, cockpits, tools, many parts   (download about 7 GB, 18 GB on the disk)" }, new[] { FULL, "Full look\nclouds, air, light, rocks, grass and trees   (download about 5 GB, 12 GB on the disk)" }, new[] { SMALL, "Smaller download\nclouds, air and light, plain ground   (download about 0.7 GB, 2 GB on the disk)" }, new[] { NEEDED_ONLY, "Only what it cannot do without\nno clouds, no haze   (download about 0.5 GB, 1.5 GB on the disk)" }, new[] { null, "Cancel" } })
            { string id = o[0]; var b = new Button { Text = o[1], Width = 600, Height = id == null ? 30 : 52, TextAlign = ContentAlignment.MiddleCenter }; b.Click += (s, e) => { got = id; f.Close(); }; p.Controls.Add(b); if (id == null) f.CancelButton = b; }
            f.ShowDialog(this);
        }
        return got;
    }

    void Mods()
    {
        string t = Target; if (busy || t == null) return; string set = AskMods(); if (set == null) return;
        busy = true; stopping = false; Freeze(false); go.Text = "Stop"; Bar(-1);
        worker = new Thread(() =>
        {
            string wrong = null; bool stopped = false; try { GetMods(t, set); } catch (SetupCancel) { stopped = true; } catch (Exception e) { wrong = e.Message; }
            try
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false; child = null; Bar(-2); Status(""); Freeze(true); Mode(); if (stopped) { Say("\nStopped. What was downloaded is kept: press \"Get the mods...\" to go on."); return; }
                    if (wrong != null) { Say("\nSTOPPED: " + wrong); return; }
                    Checks(false); List<string[]> miss = Missing(t); if (miss.Count > 0) { Say("\nStill missing: " + string.Join(", ", miss.Select(m => m[0])), BAD); return; }
                    Say("\nAll the mods are in. Press \"Start the game\". The first start takes some minutes longer than later ones.", OK);
                }));
            }
            catch (Exception) { }
        }) { IsBackground = true }; worker.Start();
    }
    void Freeze(bool on) { foreach (Control c in new Control[] { check, away, anew, ksp, se, dest, bKsp, bSe, bDest, saves, fit, icon, wNew, wUp, wInto, play, models, mods }) c.Enabled = on; }

    static bool Admin() { try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch (Exception) { return false; } }
    static readonly Regex Progress = new Regex(@"^\s*(.*?)\s*left - (\d+)%\s*$");
    void GetMods(string game, string set)
    {
        bool all = set == ALL_OF_IT; if (all) set = FULL; int want = set == FULL ? 7 : set == SMALL ? 3 : 1; var l = new List<string>(); if (!Any(game, "RSS-Textures/*")) l.Add(set == FULL ? "RSSTextures8192" : "RSSTextures4096");      // (CKAN asks for the size otherwise)
        for (int i = 0; i < PACK.GetLength(0); i++) if ((want & int.Parse(PACK[i, 2])) != 0 && !Any(game, PACK[i, 1])) l.Add(PACK[i, 0]);
        Say("\nThe mods for " + game); if (l.Count == 0 && !all && Missing(game).Count == 0) { Say("They are all there already.", OK); return; }
        if (Running("KSP_x64", "KSP")) throw new SetupStop("KSP is running. Close it, then try again."); if (Admin()) throw new SetupStop("CKAN does not work with administrator rights. Close this setup and start it normally (double click, not \"Run as administrator\"), or use CKAN yourself: see MODS.md.");
        long free = Win.Free(game), need = (all ? 18L : set == FULL ? 12L : 3L) << 30; if (free >= 0 && free < need) throw new SetupStop("The mods need about " + GB(need) + " but only " + GB(free) + " are free on " + Path.GetPathRoot(game) + ".");
        string exe = Path.Combine(Home, "ckan.exe"); try { Fetch(CKAN_EXE, exe + ".new", null, "CKAN"); File.Delete(exe); File.Move(exe + ".new", exe); } catch (Exception) { if (!File.Exists(exe)) throw; Say("  (the CKAN from last time is used)"); }
        string at = " --headless --gamedir \"" + game.TrimEnd('\\') + "\""; Say("Getting the list of mods"); if (Ckan(exe, "update" + at) != 0) throw new SetupStop("CKAN could not get its list of mods. " + HELP);
        if (l.Count > 0) { Say("Getting: " + string.Join(", ", l)); if (Ckan(exe, "install --no-recommends" + at + " " + string.Join(" ", l)) != 0) throw new SetupStop("CKAN could not put them in (its reason is above). " + HELP); }
        // long burns in time warp: nice to have, and its server is often away: nothing else hangs on it
        if (set == FULL && !Any(game, "PersistentThrust/*") && Ckan(exe, "install --no-recommends" + at + " PersistentThrust") != 0) Say("PersistentThrust did not come. It is not needed: get it with CKAN later if you like.", NOTE);
        var not = new List<string>(); for (int i = 0; i < PACK.GetLength(0); i++) if ((want & int.Parse(PACK[i, 2])) != 0 && !Any(game, PACK[i, 1])) not.Add(PACK[i, 0]); if (not.Count > 0) throw new SetupStop("These did not arrive: " + string.Join(", ", not) + ". Try again, or get them with CKAN yourself.");
        if (all) More(exe, at, game); Say("The mods are in.", OK);
    }
    static bool There(string game, string what) { string p = Path.Combine(game, "GameData", what); return Directory.Exists(p) || File.Exists(p); }
    void More(string exe, string at, string game)
    {
        var l = new List<string>(); for (int i = 0; i < MORE.GetLength(0); i++) if (!There(game, MORE[i, 1])) l.Add(MORE[i, 0]); if (l.Count == 0) return;
        Say("And the rest: " + l.Count + " more"); if (Ckan(exe, "install --no-recommends" + at + " " + string.Join(" ", l)) == 0) return;
        Say("One of them stopped all the others. Now one after the other: this takes a while."); var not = new List<string>();
        for (int i = 0; i < MORE.GetLength(0); i++) if (!There(game, MORE[i, 1]) && Ckan(exe, "install --no-recommends" + at + " " + MORE[i, 0]) != 0) not.Add(MORE[i, 0]);
        if (not.Count > 0) Say("Left out: " + string.Join(", ", not) + ". Kerbal Cosmos does not need them. Get them with CKAN later if you like.", NOTE);
    }
    const string HELP = "What was downloaded is kept, so just try again. When a CKAN window is open for this game, close it first.";
    int Ckan(string exe, string what)
    {
        int c = Exec(new ProcessStartInfo(exe, what) { WorkingDirectory = Home }, s => { Match m = Progress.Match(s); if (m.Success) { Bar(int.Parse(m.Groups[2].Value)); Status(m.Groups[1].Value + " left"); } else if (s.Trim() != "") foreach (string p in Regex.Replace(s.Trim(), @"^\d+ \[\d+\] ERROR \S+ \(null\) - ", "").Replace("%0A", "\n").Split('\n')) if (p.Trim() != "") Say("  " + p.Trim()); });
        Bar(-1); Status(""); if (stopping) throw new SetupCancel(); return c;
    }
}
