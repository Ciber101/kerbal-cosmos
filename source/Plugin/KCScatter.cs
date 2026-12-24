// KerbalCosmos v61: rocks, grass, flowers, bushes, cacti and trees on procedural planets, out to miles.
// Built the way KSP's own scatter works (PQSLandControl: per terrain quad, the instances of a kind combined into one mesh
// that lives under the quad, on the quad's own surface, shown and hidden with it), with everything else taken from
// Parallax, the scatter mod installed here: its models (Parallax_StockScatterTextures/Models), textures, LOD models and
// distances, scales, slope limits, altitude bands and densities, as its own configs (Configs/*.cfg) give them. Trees reach
// 10.5 km like Parallax's, big rocks 4-6 km.
// Placement: every kind has a fixed grid of candidate spots on the planet (a cube-sphere grid, jittered by a hash), so the
// same rock or tree is always in the same place, on every quad level; nearer (finer) quads only add to what farther ones
// show, nothing moves. Heights come from the quad's own mesh (its triangles), so nothing floats or sinks.
// Meshes are made on a worker thread and handed to Unity a few per frame.
// Kinds by planet: temperate (air, seas, mild) = grass, ferns, daisies, bushes, oaks, pines, a few rocks; warm and dry =
// dry grass, cacti, baobabs, slabs; icy = Minmus rocks; airless = Mun rocks (or Dres rocks); lava = Dres rocks; other dry
// air = Duna slabs and rocks. Plant colours follow the planet's vegetation hue (the foliage textures are recoloured).
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;
using KerbalCosmos;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCScatter : MonoBehaviour
    {
        // ================= models (Parallax_StockScatterTextures), used as Parallax's configs use them =================
        const string P = "Parallax_StockScatterTextures/";
        const string TK = "Textures/Kerbin/PluginData/", TMu = "Textures/Mun/PluginData/", TMi = "Textures/Minmus/PluginData/",
                     TDu = "Textures/Duna/PluginData/", TDr = "Textures/Dres/PluginData/";
        const string OWN = "own:";                                                               // our own rocks (KCScatterOwn), when that pack is not there
        const string KSPM = "ksp:";                                                              // KSP's own trees and cacti then
        const int CUT = 1, TWO = 2, CROSS = 4, RECOLOR = 8, SOFT = 16, FLATN = 32;

        class Model
        {
            public string path, tex; public int flags; public float cutoff, dec; public Color col;
            public bool tried, ok; public Vector3[] v, n; public Vector2[] uv; public int[] t; public Material mat; public int matId;
            public int[] of; public Vector3[] foot; /* which single rock each corner belongs to; middle (x, z) and half width of each */ public Model from; public float cell, piece = -1f;                                       // made from another one with corners closer than this melted together; size of its largest single rock
        }
        static readonly Dictionary<string, Model> models = new Dictionary<string, Model>();
        static Model M(string path, string tex, int flags = 0, float cutoff = 0.5f, float dec = 0f, float r = 1f, float g = 1f, float b = 1f)
        {
            string key = path + "|" + tex + "|" + flags + "|" + cutoff + "|" + dec;
            Model m; if (models.TryGetValue(key, out m)) return m;
            m = new Model { path = path, tex = tex, flags = flags, cutoff = cutoff, dec = dec, col = new Color(r, g, b, 1f) };
            models[key] = m; return m;
        }

        static Model[][] Less(Model[][] vars, float share)
        {
            var o = new Model[vars.Length][]; for (int i = 0; i < o.Length; i++) { o[i] = new Model[vars[i].Length]; for (int k = 0; k < o[i].Length; k++) { Model m = vars[i][k]; string key = m.path + "|" + m.tex + "|" + m.flags + "|" + m.dec + "|/" + share; Model q; if (!models.TryGetValue(key, out q)) models[key] = q = new Model { path = m.path, tex = m.tex, flags = m.flags, cutoff = m.cutoff, col = m.col, from = m, cell = share }; o[i][k] = q; } } return o;
        }

        class Lod { public float from, upTo; public bool shadows; public Model[][] vars; }
        static Lod L(float upTo, bool shadows, params Model[][] vars) { return new Lod { upTo = upTo, shadows = shadows, vars = vars }; }
        static Model[] V(params Model[] parts) { return parts; }
        static Vector3 S3(float s) { return new Vector3(s, s, s); }
        static Vector3 S3(float x, float y, float z) { return new Vector3(x, y, z); }

        const int PLANT = 0, TREE = 1, ROCK = 2;
        class Kind
        {
            public string name; public int group; public bool small; public float range, dens, noiseL, cover, ndev, altLo, altHi, altLoM, thin;
            public bool align; public Vector3 smin, smax; public Lod[] lods; public int lat;   // lat: +1 likes high latitudes, -1 low
        }
        // range m | dens: per m2 inside its patches | noiseL: patch size m | cover: share of ground in patches | ndev: Parallax's
        // maxNormalDeviance | altLo/altHi: share of the planet's relief above sea level, altLoM metres more | thin: farther (coarser)
        // quads keep 2^(-levels*thin) of it | lods: Parallax's LOD models and distances
        static Kind K(string name, int group, bool small, float range, float dens, float noiseL, float cover, float ndev, bool align,
                      Vector3 smin, Vector3 smax, float altLo, float altHi, float altLoM, float thin, params Lod[] lods)
        {
            return new Kind { name = name, group = group, small = small, range = range, dens = dens, noiseL = noiseL, cover = cover, ndev = ndev, align = align,
                              smin = smin, smax = smax, altLo = altLo, altHi = altHi, altLoM = altLoM, thin = thin, lods = lods };
        }
        const float FAR = 1e9f, NOLIM = 100f;

        // ---- Kerbin (Parallax: KerbinGrass/KerbinGrassTall, KerbinFern, Daisy, KerbinShrub, OakTree(+Top), PineTree(+Top))
        static readonly Kind[] Temperate = {
            K("grass", PLANT, true, 250, 0.035f, 700, 0.75f, 0.3f, true, S3(0.08f, 0.07f, 0.08f), S3(0.13f, 0.13f, 0.13f), 0.002f, 0.42f, 2f, 0f,
              L(12, false, V(M("Models/Kerbin/bettergrassUV2", TK + "gradient.dds", TWO | RECOLOR | FLATN))),
              L(FAR, false, V(M("Models/Kerbin/grassbillboard", TK + "grassbillboard.dds", CUT | TWO | RECOLOR | FLATN, 0.6f)))),
            K("fern", PLANT, true, 150, 0.0085f, 250, 0.45f, 0.3f, true, S3(0.04f), S3(0.08f), 0.004f, 0.40f, 3f, 0f,
              L(FAR, false, V(M("Models/Kerbin/fern", TK + "fern.dds", CUT | RECOLOR | SOFT, 0.5f, 0f, 0.85f, 0.83f, 0.8f)))),
            K("daisy", PLANT, true, 200, 0.0046f, 300, 0.35f, 0.3f, true, S3(0.3f), S3(0.4f), 0.006f, 0.40f, 5f, 0f,
              L(25, false, V(M("Models/Kerbin/daisyPatchLOD0", TK + "daisy.dds", CUT | TWO | SOFT))),
              L(90, false, V(M("Models/Kerbin/daisyPatchLOD1", TK + "daisy.dds", CUT | TWO | SOFT))),
              L(FAR, false, V(M("Models/Kerbin/daisyPatchLOD2", TK + "daisybillboard.dds", CUT | FLATN)))),
            K("bush", PLANT, true, 200, 0.010f, 350, 0.4f, 0.5f, true, S3(3f), S3(3.5f), 0.006f, 0.45f, 5f, 0f,
              L(40, false, V(M("Models/Laythe/cottonlod1", TK + "shrub.dds", CUT | RECOLOR | SOFT, 0.5f, 0f, 0.85f, 0.85f, 0.85f))),
              L(FAR, false, V(M("Models/Laythe/cottonlod2", TK + "shrub.dds", CUT | RECOLOR | SOFT, 0.5f, 0f, 0.85f, 0.85f, 0.85f)))),
            K("oak", TREE, false, 10500, 1.4e-4f, 9000, 0.45f, 0.5f, false, S3(1.1f), S3(1.95f), 0.003f, 0.33f, 5f, 0f,
              L(200, true, V(M("Models/Kerbin/oakTrunkLOD0", TK + "oakTrunk.dds"), M("Models/Kerbin/oakLeavesLOD1", TK + "oakLeaves.dds", CUT | RECOLOR, 0.35f, 0f, 0.94f, 0.95f, 0.88f))),
              L(1000, true, V(M("Models/Kerbin/oakTrunkLOD1", TK + "oakTrunk.dds"), M("Models/Kerbin/oakLeavesLOD1", TK + "oakLeaves.dds", CUT | RECOLOR, 0.35f, 0f, 0.94f, 0.95f, 0.88f))),
              L(FAR, false, V(M("Models/Kerbin/oakTrunkLOD2", TK + "oakBillboard.dds", CUT | TWO | CROSS | RECOLOR | SOFT, 0.6f, 0f, 0.9f, 0.9f, 0.82f),
                              M("Models/Kerbin/oakLeavesLOD2", TK + "oakTreeTop.dds", CUT | RECOLOR | FLATN, 0.7f, 0f, 0.9f, 0.9f, 0.82f)))),
            K("pine", TREE, false, 10500, 5e-5f, 7000, 0.4f, 0.5f, false, S3(2.8f, 2.8f, 2.8f), S3(4.8f, 7f, 4.8f), 0.02f, 0.6f, 10f, 0f,
              L(230, true, V(M("Models/Kerbin/pinetrunk0", TK + "trunk.dds", CUT | TWO), M("Models/Kerbin/pineleaves1", TK + "spruce.dds", CUT | TWO | RECOLOR, 0.5f, 0f, 0.75f, 0.8f, 0.9f))),
              L(1500, true, V(M("Models/Kerbin/pinetrunk1", TK + "trunk.dds", CUT | TWO), M("Models/Kerbin/pineleaves1", TK + "spruce.dds", CUT | TWO | RECOLOR, 0.5f, 0f, 0.75f, 0.8f, 0.9f))),
              L(FAR, false, V(M("Models/Kerbin/pine2", TK + "cutoutpine.dds", CUT | TWO | CROSS | RECOLOR | SOFT), M("Models/Kerbin/pine2Top", TK + "cutoutpine.dds", CUT | TWO | RECOLOR | SOFT)))),
            K("rocks", ROCK, false, 1500, 4e-4f, 1200, 0.3f, 0.22f, true, S3(0.1f), S3(0.25f), -NOLIM, NOLIM, 0f, 0.5f,
              L(120, true, V(M("Models/Dres/medvar2lod1", TDr + "rockatlas.dds"))),
              L(FAR, false, V(M("Models/Dres/medvar2lod2", TDr + "rockatlas.dds")))) };

        // ---- Kerbin's deserts (KerbinDryGrass, the cacti, BaobabTreeTrunk(+Top)) and Duna's slabs
        static readonly Kind[] Dry = {
            K("drygrass", PLANT, true, 250, 0.05f, 500, 0.55f, 0.3f, true, S3(0.04f, 0.04f, 0.04f), S3(0.18f, 0.10f, 0.18f), 0.002f, 0.5f, 2f, 0f,
              L(75, false, V(M("Models/Kerbin/lushgrass0", TK + "desertgrass.dds", CUT | TWO | RECOLOR | FLATN))),
              L(150, false, V(M("Models/Kerbin/lushgrass1", TK + "desertgrass.dds", CUT | TWO | RECOLOR | FLATN))),
              L(FAR, false, V(M("Models/Kerbin/lushgrass2", TK + "desertgrass.dds", CUT | TWO | RECOLOR | FLATN)))),
            K("cactus", PLANT, false, 2500, 3e-4f, 1500, 0.5f, 0.5f, false, S3(2f), S3(3f), 0.003f, 0.4f, 5f, 0f,
              L(250, true, V(M("Models/Kerbin/Cacti/tinycacti1", TK + "cactus.dds", RECOLOR)), V(M("Models/Kerbin/Cacti/smallcacti1", TK + "cactus.dds", RECOLOR)),
                           V(M("Models/Kerbin/Cacti/medcacti1", TK + "cactus.dds", RECOLOR)), V(M("Models/Kerbin/Cacti/largecacti1", TK + "cactus.dds", RECOLOR)),
                           V(M("Models/Kerbin/Cacti/hugecacti1", TK + "cactus.dds", RECOLOR))),
              L(FAR, false, V(M("Models/Kerbin/Cacti/tinycacti2", TK + "cactus.dds", RECOLOR)), V(M("Models/Kerbin/Cacti/smallcacti2", TK + "cactus.dds", RECOLOR)),
                            V(M("Models/Kerbin/Cacti/medcacti2", TK + "cactus.dds", RECOLOR)), V(M("Models/Kerbin/Cacti/largecacti2", TK + "cactus.dds", RECOLOR)),
                            V(M("Models/Kerbin/Cacti/hugecacti2", TK + "cactus.dds", RECOLOR)))),
            K("cactusclump", PLANT, false, 2000, 1.4e-4f, 1500, 0.5f, 0.5f, false, S3(2f), S3(3f), 0.003f, 0.4f, 5f, 0f,
              L(250, true, V(M("Models/Kerbin/Cacti/smallcacticluster1", TK + "cactus.dds", RECOLOR)), V(M("Models/Kerbin/Cacti/medcacticluster1", TK + "cactus.dds", RECOLOR)),
                           V(M("Models/Kerbin/Cacti/largecacticluster1", TK + "cactus.dds", RECOLOR))),
              L(FAR, false, V(M("Models/Kerbin/Cacti/smallcacticluster2", TK + "cactus.dds", RECOLOR)), V(M("Models/Kerbin/Cacti/medcacticluster2", TK + "cactus.dds", RECOLOR)),
                            V(M("Models/Kerbin/Cacti/largecacticluster2", TK + "cactus.dds", RECOLOR)))),
            K("baobab", TREE, false, 6000, 1.6e-4f, 6000, 0.6f, 0.5f, false, S3(0.7f), S3(2f), 0.003f, 0.33f, 5f, 0f,
              L(250, true, V(M("Models/Kerbin/Cacti/baobabtrunk0", TK + "desertwood.dds", CUT), M("Models/Kerbin/Cacti/baobableaves", TK + "baobableaf.dds", CUT | TWO | RECOLOR))),
              L(450, true, V(M("Models/Kerbin/Cacti/baobabtrunk1", TK + "desertwood.dds", CUT), M("Models/Kerbin/Cacti/baobableaves", TK + "baobableaf.dds", CUT | TWO | RECOLOR))),
              L(FAR, false, V(M("Models/Kerbin/Cacti/baobabtreebillboard", TK + "baobabcutout.dds", CUT | TWO | CROSS | RECOLOR | SOFT),
                              M("Models/Kerbin/Cacti/baobabtreetop", TK + "baobabcutouttop.dds", CUT | TWO | RECOLOR | SOFT)))),
            K("slabs", ROCK, false, 1500, 2.3e-4f, 1500, 0.5f, 0.13f, true, S3(0.1f), S3(0.6f), -NOLIM, NOLIM, 0f, 0.5f,
              L(250, true, V(M("Models/Duna/desertslabmed2", TDu + "slabsatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Duna/desertslabmed2", TDu + "slabsatlas.dds", 0, 0.5f, 0.07f, 1.1f, 1.1f, 1.1f)))),
            K("bigslabs", ROCK, false, 3000, 2.3e-4f, 1800, 0.5f, 0.13f, true, S3(0.2f), S3(1f), -NOLIM, NOLIM, 0f, 0.5f,
              L(700, true, V(M("Models/Duna/desertslablarge2", TDu + "slabsatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Duna/desertslablarge2", TDu + "slabsatlas.dds", 0, 0.5f, 0.07f, 1.1f, 1.1f, 1.1f)))) };

        // ---- Minmus (SmallRocks, MedRocks, LargeRocks)
        static readonly Kind[] Cold = {
            K("icepebbles", ROCK, true, 250, 0.013f, 700, 0.5f, 0.22f, true, S3(0.4f), S3(0.55f), -NOLIM, NOLIM, 0f, 0f,
              L(25, false, V(M("Models/Minmus/smallRocksLOD2", TMi + "rockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Minmus/smallRocksLOD2", TMi + "rockatlas.dds", 0, 0.5f, 0.08f, 1.1f, 1.1f, 1.1f)))),
            K("icerocks", ROCK, false, 2000, 5.7e-4f, 1000, 0.5f, 0.22f, true, S3(0.3f), S3(0.6f), -NOLIM, NOLIM, 0f, 0.5f,
              L(120, true, V(M("Models/Minmus/medRocksLOD2", TMi + "rockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Minmus/medRocksLOD2", TMi + "rockatlas.dds", 0, 0.5f, 0.07f, 1.1f, 1.1f, 1.1f)))),
            K("iceboulders", ROCK, false, 4500, 1.2e-4f, 1400, 0.5f, 0.22f, true, S3(0.6f), S3(1.0f), -NOLIM, NOLIM, 0f, 0.5f,
              L(650, true, V(M("Models/Minmus/largeRocksLOD2", TMi + "rockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Minmus/largeRocksLOD2", TMi + "rockatlas.dds", 0, 0.5f, 0.07f, 1.1f, 1.1f, 1.1f)))) };

        // ---- Mun (SmallRocks, MedRocks, LargeRocks, HugeRocks, HugeRocks2/41)
        static readonly Kind[] Airless = {
            K("pebbles", ROCK, true, 150, 0.021f, 600, 0.5f, 0.13f, true, S3(0.05f), S3(0.07f), -NOLIM, NOLIM, 0f, 0f,
              L(50, false, V(M("Models/Mun/clusterofsmalls3", TMu + "rockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Mun/clusterofsmalls3", TMu + "rockatlas.dds", 0, 0.5f, 0.03f, 1.1f, 1.1f, 1.1f)))),
            K("munrocks", ROCK, false, 900, 0.0031f, 1000, 0.5f, 0.15f, true, S3(0.1f), S3(0.2f), -NOLIM, NOLIM, 0f, 0.5f,
              L(120, true, V(M("Models/Mun/clustermed3", TMu + "rockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Mun/clustermed3", TMu + "rockatlas.dds", 0, 0.5f, 0.04f, 1.1f, 1.1f, 1.1f)))),
            K("bigrocks", ROCK, false, 2500, 4.8e-4f, 1400, 0.5f, 0.2f, true, S3(0.09f), S3(0.3f), -NOLIM, NOLIM, 0f, 0.5f,
              L(180, true, V(M("Models/Mun/clusterlarge3", TMu + "rockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Mun/clusterlarge3", TMu + "rockatlas.dds", 0, 0.5f, 0.04f, 1.1f, 1.1f, 1.1f)))),
            K("hugerocks", ROCK, false, 6000, 3.7e-4f, 1800, 0.5f, 0.2f, true, S3(0.2f), S3(0.4f), -NOLIM, NOLIM, 0f, 0.5f,
              L(220, true, V(M("Models/Mun/clusterhuge3", TMu + "rockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Mun/clusterhuge3", TMu + "rockatlas.dds", 0, 0.5f, 0.05f, 1.1f, 1.1f, 1.1f)))),
            K("boulders", ROCK, false, 6000, 3.7e-4f, 1800, 0.5f, 0.2f, true, S3(0.3f), S3(1.0f), -NOLIM, NOLIM, 0f, 0.5f,
              L(220, true, V(M("Models/Mun/large1lod2", TMu + "largerockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f)), V(M("Models/Mun/large5lod2", TMu + "largerockatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Mun/large1lod2", TMu + "largerockatlas.dds", 0, 0.5f, 0.08f, 1.1f, 1.1f, 1.1f)), V(M("Models/Mun/large5lod2", TMu + "largerockatlas.dds", 0, 0.5f, 0.08f, 1.1f, 1.1f, 1.1f)))) };

        // ---- Dres (SmallRocksVar1/2, MedRocksVar1-3, LargeRocksVar1-3)
        static readonly Kind[] Lava = {
            K("lavapebbles", ROCK, true, 150, 0.018f, 400, 0.5f, 0.22f, true, S3(0.1f), S3(0.2f), -NOLIM, NOLIM, 0f, 0f,
              L(30, false, V(M("Models/Dres/smallvar1lod1", TDr + "rockatlas.dds")), V(M("Models/Dres/smallvar2lod1", TDr + "rockatlas.dds"))),
              L(FAR, false, V(M("Models/Dres/smallvar1lod2", TDr + "rockatlas.dds")), V(M("Models/Dres/smallvar2lod2", TDr + "rockatlas.dds")))),
            K("lavarocks", ROCK, false, 1200, 0.001f, 800, 0.5f, 0.22f, true, S3(0.1f), S3(0.3f), -NOLIM, NOLIM, 0f, 0.5f,
              L(120, true, V(M("Models/Dres/medvar1lod1", TDr + "rockatlas.dds")), V(M("Models/Dres/medvar2lod1", TDr + "rockatlas.dds")), V(M("Models/Dres/medvar3lod1", TDr + "rockatlas.dds"))),
              L(FAR, false, V(M("Models/Dres/medvar1lod2", TDr + "rockatlas.dds")), V(M("Models/Dres/medvar2lod2", TDr + "rockatlas.dds")), V(M("Models/Dres/medvar3lod2", TDr + "rockatlas.dds")))),
            K("lavaboulders", ROCK, false, 6000, 2.5e-4f, 1200, 0.5f, 0.22f, true, S3(0.1f), S3(0.5f), -NOLIM, NOLIM, 0f, 0.5f,
              L(240, true, V(M("Models/Dres/largevar1lod1", TDr + "rockatlas.dds")), V(M("Models/Dres/largevar2lod1", TDr + "rockatlas.dds")), V(M("Models/Dres/largevar3lod1", TDr + "rockatlas.dds"))),
              L(FAR, false, V(M("Models/Dres/largevar1lod2", TDr + "rockatlas.dds")), V(M("Models/Dres/largevar2lod2", TDr + "rockatlas.dds")), V(M("Models/Dres/largevar3lod2", TDr + "rockatlas.dds")))) };

        // ---- Duna's ground (dry air, nothing grows): slabs, Dres rocks on Duna's rock texture
        static readonly Kind[] DryRocks = {
            Dry[4], Dry[5],
            K("dustrocks", ROCK, false, 1200, 0.001f, 900, 0.5f, 0.22f, true, S3(0.1f), S3(0.3f), -NOLIM, NOLIM, 0f, 0.5f,
              L(120, true, V(M("Models/Dres/medvar1lod1", TDu + "rockatlas.dds")), V(M("Models/Dres/medvar3lod1", TDu + "rockatlas.dds"))),
              L(FAR, false, V(M("Models/Dres/medvar1lod2", TDu + "rockatlas.dds")), V(M("Models/Dres/medvar3lod2", TDu + "rockatlas.dds")))),
            K("dustpebbles", ROCK, true, 140, 0.012f, 600, 0.5f, 0.13f, true, S3(0.2f), S3(0.5f), -NOLIM, NOLIM, 0f, 0f,
              L(40, false, V(M("Models/Duna/desertslabsmall2", TDu + "slabsatlas.dds", 0, 0.5f, 0f, 1.1f, 1.1f, 1.1f))),
              L(FAR, false, V(M("Models/Duna/desertslabsmall2", TDu + "slabsatlas.dds", 0, 0.5f, 0.06f, 1.1f, 1.1f, 1.1f)))) };

        static readonly Kind[] Own = {
            K("ownpebbles", ROCK, true, 150, 0.018f, 500, 0.5f, 0.2f, true, S3(0.5f), S3(1.2f), -NOLIM, NOLIM, 0f, 0f, L(FAR, false, V(M(OWN + "pebbles0", "own")), V(M(OWN + "pebbles1", "own")), V(M(OWN + "pebbles2", "own")), V(M(OWN + "pebbles3", "own")))),
            K("ownrocks", ROCK, false, 900, 0.0022f, 900, 0.5f, 0.22f, true, S3(0.4f), S3(1.8f), -NOLIM, NOLIM, 0f, 0.5f, L(FAR, true, V(M(OWN + "rock0", "own")), V(M(OWN + "rock1", "own")), V(M(OWN + "slab0", "own")))),
            K("ownboulders", ROCK, false, 3000, 1.8e-4f, 1300, 0.5f, 0.25f, true, S3(2f), S3(7f), -NOLIM, NOLIM, 0f, 0.5f, L(FAR, true, V(M(OWN + "rock2", "own")), V(M(OWN + "rock3", "own")), V(M(OWN + "slab1", "own")))),
            K("owngiants", ROCK, false, 8000, 6e-6f, 2600, 0.45f, 0.3f, true, S3(8f), S3(26f), -NOLIM, NOLIM, 0f, 0.5f, L(FAR, true, V(M(OWN + "rock4", "own")), V(M(OWN + "rock5", "own")))) };
        static readonly Kind OwnTree = K("owntree", TREE, false, 5000, 1.3e-4f, 9000, 0.45f, 0.45f, false, S3(0.4f), S3(0.85f), 0.003f, 0.36f, 5f, 0f,
              L(260, true, V(M(KSPM + "Tree00", KSPM + "Tree00", CUT | TWO, 0.4f))), L(1300, false, V(M(KSPM + "Tree00", KSPM + "Tree00", CUT | TWO, 0.4f))), L(FAR, false, V(M(OWN + "crown0", "own", 0, 0.5f, 0f, 1f, 1f, 0.98f)))),
            OwnPine = K("ownpine", TREE, false, 5000, 9e-5f, 7000, 0.45f, 0.5f, false, S3(1.5f), S3(2.8f, 3.2f, 2.8f), 0.01f, 0.6f, 8f, 0f,
              L(420, true, V(M(KSPM + "Pine00", KSPM + "Pine00", CUT, 0.4f))), L(FAR, false, V(M(OWN + "cone0", "own", 0, 0.5f, 0f, 0.98f, 1f, 1f)))),
            OwnCactus = K("owncactus", PLANT, false, 700, 2.5e-4f, 1500, 0.5f, 0.5f, false, S3(0.4f), S3(0.9f), 0.003f, 0.4f, 5f, 0f, L(FAR, true, V(M(KSPM + "cactus", KSPM + "cactus"))));
        static readonly Kind[] OwnLiving = { OwnTree, OwnPine, Own[0], Own[1], Own[2] }, OwnDry = { OwnCactus, Own[0], Own[1], Own[2], Own[3] };
        static bool? pack; static bool Pack { get { if (pack == null) { pack = GameDatabase.Instance.GetModelPrefab(P + "Models/Mun/large1lod2") != null; if (pack == false) Debug.Log("[KerbalCosmos.Scatter] Parallax's scatter pack is not installed: rocks of our own"); } return pack.Value; } }

        static Kind[] KindsFor(KCPlanets.Body b, CelestialBody cb)
        {
            Kind[] k = KindsOf(b, cb); return k == null || Pack ? k : k == Temperate ? OwnLiving : k == Dry ? OwnDry : Own;
        }
        static Kind[] KindsOf(KCPlanets.Body b, CelestialBody cb)
        {
            if (b == null || b.sp == null || cb == null || cb.pqsController == null) return null;
            if (b.type == 2 || b.type == 4) return null;                                                // giants: no ground
            if (b.type == 3) return Lava;
            bool air = cb.atmosphere, sea = cb.ocean;
            KCAtmo.Info ai; bool have = KCAtmo.Last.TryGetValue(cb, out ai);
            double Pk = have ? ai.P0 : 0, T = have ? ai.T0 : b.teq;
            // plants only where they could live: 30-600 kPa at 245-330 K at the ground with seas; dry plants in warm dry air
            if (air && sea && Pk >= 30 && Pk <= 600 && T >= 245 && T <= 330) return Temperate;
            if (air && Pk >= 10 && T >= 270 && T < 360) return Dry;
            if (b.type == 1 || b.teq < 240) return Cold;
            if (air) return DryRocks;
            ulong h = (ulong)(b.seed * 104729.0) ^ 0x2545F4914F6CDD1DUL;
            return Rnd(ref h) < 0.6 ? Airless : Lava;
        }

        // ================= per planet =================
        class PKind
        {
            public Kind k; public float range, maxW; public double altLo, altHi, fadeW, pBase, nScale, thr; public int M; public ulong seed; public uint nseed; public Lod[] lods; public float piece;
        }
        class Ctx { public double R; public bool sea; public double iceSin; public float ppr; public Vector3d[] bare; public double[] bare2; }      // bare: no rock or plant within this (squared, of the unit sphere) of a building

        // ================= quads and chunks =================
        class Entry
        {
            public PQ q; public Transform qt; public bool fine, dead, planned; public Vector3[] v, n; public Vector3d off; public float W;
            public int face; public double sx, sy, exs, ext, eys, eyt, det; public Vector3 centre; public int Gs, Gm;
            public Chunk[] small, med; public int waiting, at; public float subAt = -1f; public bool was;
        }
        class Chunk
        {
            public Entry e; public float u0, u1, v0, v1, half, d; public Vector3 centre; public int[] lod, want; public int ver;
            public bool busy, has, counted, wantSolid; public List<Slot> slots = new List<Slot>();
            public List<Rock> solid;                                                    // its rocks as something to stand on or run into (near the craft)
        }
        class Rock { public GameObject go; public Mesh mesh; public MeshCollider mc; public int id; public volatile bool cooked; public bool gone; }
        class Slot { public GameObject go; public MeshFilter mf; public MeshRenderer mr; public float range; public int verts; }
        class Job { public Chunk c; public Entry e; public int ver, gen, lv; public bool solid; public PKind[] ks; public int[] lods; public float prio; public Ctx ctx; public List<Out> outs; public Exception err; }
        class Out { public Model m; public bool shadows, rock; public float range; public Buf b; }

        static KCScatter inst;
        static volatile int gen = 1;
        readonly Dictionary<PQ, Entry> entries = new Dictionary<PQ, Entry>();
        readonly List<Entry> fresh = new List<Entry>(), list = new List<Entry>(); int planAt, visAt;
        readonly Stack<Slot> pool = new Stack<Slot>();
        CelestialBody body; Kind[] kinds; KCPlanets.Body sbody; PKind[] smallKinds = new PKind[0], medKinds = new PKind[0]; Ctx ctx; float maxWAny;
        float nextChoose, nextStats; GameObject poolRoot; long totalVerts; int[] tmp = new int[32];
        static Shader cutoutSh, solidSh;
        static readonly HashSet<string> warned = new HashSet<string>();

        void Start()
        {
            inst = this;
            poolRoot = new GameObject("KCScatterPool"); poolRoot.SetActive(false); DontDestroyOnLoad(poolRoot);
            cutoutSh = Shader.Find("KSP/Alpha/Cutoff") ?? Shader.Find("Legacy Shaders/Transparent/Cutout/Diffuse");
            solidSh = Shader.Find("KSP/Diffuse") ?? Shader.Find("Legacy Shaders/Diffuse");
        }
        void OnDestroy()
        {
            try { ClearAll(); } catch { }
            while (pool.Count > 0) { Slot s = pool.Pop(); if (s.go != null) { if (s.mf != null && s.mf.sharedMesh != null) Destroy(s.mf.sharedMesh); Destroy(s.go); } }
            if (poolRoot != null) Destroy(poolRoot);
            if (inst == this) inst = null;
        }

        /// <summary>From KCGroundMod.OnQuadBuilt / OnQuadDestroy (KSP's PQS calls).</summary>
        public static void QuadBuilt(PQ q)
        {
            try { KCScatter s = inst; if (s == null || s.kinds == null || q == null || s.body == null || q.sphereRoot != s.body.pqsController) return; s.AddEntry(q); }
            catch (Exception e) { Warn("quadbuilt", e.ToString()); }
        }
        public static void QuadGone(PQ q)
        {
            try { KCScatter s = inst; if (s == null || q == null) return; Entry e; if (s.entries.TryGetValue(q, out e)) s.DropEntry(e); }
            catch (Exception e) { Warn("quadgone", e.ToString()); }
        }

        void Update()
        {
            try
            {
                if (Time.unscaledTime >= nextChoose) { nextChoose = Time.unscaledTime + 0.5f; Choose(); }
                if (kinds == null) return;
                Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
                if (cam == null) return;
                if (KCCam.LocalParked) { Collect(0.004); Cooked(); return; }                    // the free camera is far away: what stands here stays (a craft may lean on a rock)
                Vector3 cw = cam.transform.position; Vessel av = FlightGlobals.ActiveVessel; craftW = av != null ? (Vector3)av.CoM : cw;
                if (fresh.Count > 0) { for (int i = 0; i < fresh.Count; i++) Plan(fresh[i], cw); fresh.Clear(); }
                { int n = Mathf.Min(list.Count, 1 + (int)(list.Count * Mathf.Min(1f, 4f * Time.unscaledDeltaTime))); for (int i = 0; i < n; i++) { if (++planAt >= list.Count) planAt = 0; Plan(list[planAt], cw); } }
                TintRocks();
                Collect(0.004); Cooked();
                Visibility(cw);
                if (Time.unscaledTime >= nextStats) { nextStats = Time.unscaledTime + 30f; Stats(); }
            }
            catch (Exception ex) { Debug.LogError("[KerbalCosmos.Scatter] " + ex); nextChoose = Time.unscaledTime + 5f; }
        }

        // the body under the craft and what grows there
        void Choose()
        {
            Vessel v = FlightGlobals.ActiveVessel;
            CelestialBody cb = v != null ? v.mainBody : null;
            KCPlanets.Body sb = cb != null ? KCProxies.BodyOf(cb) : null;
            Kind[] want = cb != null && KCCam.IsProxy(cb) ? KindsFor(sb, cb) : null;
            if (cb == body && want == kinds && sb == sbody) { if (kinds == null || Time.unscaledTime < nextBare) return; nextBare = Time.unscaledTime + 4f; Bare(); if (bareSum == ctxSum) return; }
            ClearAll(); body = cb; kinds = want; sbody = sb;
            if (kinds == null) return;
            Setup(cb, sb);
            Scan(cb.pqsController);
        }

        // Kerbal Konstructs' buildings, also those put up while one looks on
        readonly List<KeyValuePair<Vector3d, double>> bare = new List<KeyValuePair<Vector3d, double>>(); double bareSum, ctxSum; float nextBare;
        void Bare() { bare.Clear(); KCLaunchSites.Cleared(body, bare); bareSum = bare.Count; foreach (var q in bare) bareSum += q.Key.x * 3 + q.Key.y * 5 + q.Key.z * 7 + q.Value * 1e-3; }
        void Setup(CelestialBody cb, KCPlanets.Body sb)
        {
            double R = cb.Radius, relief = Math.Max(1000.0, cb.pqsController.mapMaxHeight);
            KCGroundMod tm = KCGround.ModOf(cb);
            // plants stay under the snow line and off the ice caps the ground shows (its colours: snow above snowLevel of the land's
            // height, ice above iceLat of the latitude); altitude 0 is the sea or, on dry worlds, the lowest ground (base0 below)
            double sea = tm != null ? Math.Max(0.0, Math.Min(0.95, tm.SeaLevel)) : 0.0, land = Math.Max(500.0, (1.0 - sea) * relief);
            double base0 = tm != null ? tm.AltOfUp(0) : 0.0;
            double snow = tm != null && tm.SnowLevel < 1.5f ? base0 + (tm.SnowLevel - 0.06) * land : 1e12;
            float iceLat = tm != null ? tm.IceLat : KCPlanets.IceLat(sb);
            ctx = new Ctx { ppr = Ppr, R = cb.pqsController.radius > 0 ? cb.pqsController.radius : R, sea = cb.ocean, iceSin = iceLat < 1.5f ? Math.Sin(Math.Max(0.0, iceLat - 0.09) * Math.PI / 2) : 2.0 };
            Bare(); ctxSum = bareSum; ctx.bare = new Vector3d[bare.Count]; ctx.bare2 = new double[bare.Count]; for (int i = 0; i < bare.Count; i++) { ctx.bare[i] = bare[i].Key; double q = bare[i].Value / ctx.R; ctx.bare2[i] = q * q; }
            KCAtmo.Info ai; double T0 = KCAtmo.Last.TryGetValue(cb, out ai) ? ai.T0 : sb.teq;
            ulong pseed = (ulong)(sb.seed * 1000003.0) ^ 0x9E3779B97F4A7C15UL;
            var sk = new List<PKind>(); var mk = new List<PKind>(); maxWAny = 0;
            for (int i = 0; i < kinds.Length; i++)
            {
                Kind k = kinds[i];
                float mult = k.group == ROCK ? sb.rockAmt : k.group == TREE ? sb.treeAmt : sb.plantAmt;
                if (k.name.EndsWith("pine")) mult *= Mathf.Clamp((float)(310 - T0) / 40f, 0.15f, 1f);     // pines thin out in hot climates,
                if (k.name == "oak" || k.name == "owntree") mult *= Mathf.Clamp((float)(T0 - 250) / 25f, 0.1f, 1f);       // oaks in cold ones
                if (mult <= 0.02f) continue;
                bool okModels = true;
                foreach (Lod l in k.lods) foreach (Model[] parts in l.vars) foreach (Model m in parts) if (!LoadModel(m)) okModels = false; else if (k.group == ROCK) Piece(m);
                if (!okModels) Warn("kind " + k.name, "some models of " + k.name + " are missing; drawing what loaded");
                double dens = k.dens * mult, cell = Math.Sqrt(0.7 / dens);
                int Mc = (int)Math.Min(int.MaxValue - 2, Math.Ceiling(2 * R / cell));
                double c = 2 * R / Mc;
                ulong h = pseed ^ (ulong)(k.name.GetHashCode() & 0x7fffffff) * 0x100000001B3UL; Rnd(ref h);
                // v61: ranges up (user: "5x farther", no fps drop at 23M verts): plants 3x, rocks 4x, trees 2.5x; the far
                // part thinned by quad size so it stays sharp-ish and in memory
                float rng = Mathf.Min(40000f, k.range * (k.group == ROCK && !k.small ? 3f : 2f));
                var pk = new PKind
                {
                    k = k, range = rng, maxW = rng * 1.3f, M = Mc, pBase = Math.Min(1.0, dens * c * c), seed = h,
                    nseed = (uint)(h >> 32), nScale = R / k.noiseL, thr = Thr(k.cover),
                    altLo = k.altLo <= -NOLIM || !cb.ocean ? -1e12 : base0 + k.altLo * land + k.altLoM,
                    altHi = k.altHi >= NOLIM ? 1e12 : Math.Min(base0 + k.altHi * land, snow), fadeW = Math.Max(20.0, 0.05 * land)
                };
                pk.lods = Farther(k, pk); if (k.group == ROCK && !k.small && pk.piece > 0) { pk.range = Mathf.Clamp(Ppr * pk.piece * k.smax.x / 1.5f, k.range, rng); pk.maxW = pk.range * 1.3f; }      // as far as the largest are more than a point
                k.lat = k.name.EndsWith("pine") ? 1 : k.name == "oak" || k.name == "owntree" ? -1 : 0;
                (k.small ? sk : mk).Add(pk);
                maxWAny = Mathf.Max(maxWAny, pk.maxW);
            }
            smallKinds = sk.ToArray(); medKinds = mk.ToArray();
            if (tmp.Length < Math.Max(smallKinds.Length, medKinds.Length)) tmp = new int[Math.Max(smallKinds.Length, medKinds.Length)];
            Dress(sb);
            var names = new List<string>(); foreach (PKind p in smallKinds) names.Add(p.k.name); foreach (PKind p in medKinds) names.Add(p.k.name + " " + (p.range / 1000f).ToString("0.#") + " km");
            Debug.Log("[KerbalCosmos.Scatter] " + sb.name + ": " + string.Join(", ", names.ToArray()) + " (land relief " + (land / 1000).ToString("0.#") + " km, per terrain quad)");
        }

        // planet colours: foliage textures shifted to this world's vegetation hue, rocks tinted like its ground
        static float recDh, recS = 1f, recV = 1f; static int recVer = 1;
        void Dress(KCPlanets.Body b)
        {
            bool temperate = kinds == Temperate || kinds == OwnLiving;
            if (temperate)
            {
                float H, S, Vv; Color.RGBToHSV(b.c1, out H, out S, out Vv);
                float dh = H - 0.25f; if (dh > 0.5f) dh -= 1f; if (dh < -0.5f) dh += 1f;
                recDh = dh; recS = Mathf.Clamp(S / 0.5f, 0.55f, 1.35f); recV = Mathf.Clamp(Vv / 0.38f, 0.75f, 1.25f);
            }
            else { ulong h = (ulong)(b.seed * 7907.0) ^ 0x7F4A7C15UL; recDh = (float)(Rnd(ref h) - 0.5) * 0.1f; recS = 0.85f + 0.3f * (float)Rnd(ref h); recV = 1f; }
            recVer++;
            foreach (Kind k in kinds)
                foreach (Lod l in k.lods) foreach (Model[] parts in l.vars) foreach (Model m in parts)
                {
                    if (!m.ok || m.mat == null) continue;
                    if ((m.flags & RECOLOR) != 0) { Texture2D t = RecolorTex(m.tex); if (t != null) m.mat.mainTexture = t; }
                    if (k.group != ROCK) m.mat.color = m.tex == "own" ? new Color(Mathf.Min(1f, b.c1.r * 2.1f), Mathf.Min(1f, b.c1.g * 2.1f), Mathf.Min(1f, b.c1.b * 1.9f), 1f) : m.tex.StartsWith(KSPM) ? Color.Lerp(Color.white, b.plantTint, 0.7f) : m.col;
                }
            rockNow = new Color(0, 0, 0, 0); nextTint = 0; TintRocks();
        }

        // Rocks are pieces of the ground they lie on: their pictures (grey Mun rock, orange Duna slabs, green Minmus stone) are
        // brought to the colour of the ground round the craft, and follow it as you travel.
        static Color rockNow; static float nextTint; static readonly Dictionary<string, Color> meanOf = new Dictionary<string, Color>();
        void TintRocks()
        {
            if (kinds == null || body == null || Time.unscaledTime < nextTint) return; nextTint = Time.unscaledTime + 1f;
            KCGroundMod tm = KCGround.ModOf(body); Vessel v = FlightGlobals.ActiveVessel; if (tm == null || v == null) return;
            Vector3d n = body.GetRelSurfaceNVector(v.latitude, v.longitude), e = Vector3d.Cross(n, Vector3d.up); if (e.sqrMagnitude < 1e-6) e = Vector3d.right; e = e.normalized; Vector3d u = Vector3d.Cross(e, n);
            double s = 1500.0 / Math.Max(1.0, body.Radius); Color c = new Color(0, 0, 0, 0);
            for (int i = 0; i < 5; i++) c += tm.ColourAt(n + (i == 1 ? e * s : i == 2 ? e * -s : i == 3 ? u * s : i == 4 ? u * -s : Vector3d.zero), 400.0) * 0.2f;
            c.a = 1f; rockNow = rockNow.a <= 0f ? c : Color.Lerp(rockNow, c, 0.35f);
            float l = rockNow.r * 0.3f + rockNow.g * 0.59f + rockNow.b * 0.11f; Color g = Color.Lerp(rockNow, new Color(l, l, l, 1f), 0.15f) * 1.08f;
            foreach (Kind k in kinds)
            {
                if (k.group != ROCK) continue;
                foreach (Lod lo in k.lods) foreach (Model[] parts in lo.vars) foreach (Model m in parts)
                {
                    if (!m.ok || m.mat == null) continue;
                    Color a; if (!meanOf.TryGetValue(m.tex, out a)) meanOf[m.tex] = a = Mean(m.tex);
                    m.mat.color = new Color(Mathf.Min(3f, g.r / a.r), Mathf.Min(3f, g.g / a.g), Mathf.Min(3f, g.b / a.b), 1f);
                }
            }
        }
        // average colour of a rock picture (its unused black parts left out)
        static Color Mean(string rel)
        {
            if (rel == "own") return new Color(0.5f, 0.5f, 0.5f, 1f);
            try
            {
                int w, h; Color32[] px = DdsPixels(KSPUtil.ApplicationRootPath + "GameData/" + P + rel, 128, out w, out h); double r = 0, g = 0, b = 0; int n = 0;
                if (px != null) foreach (Color32 q in px) { if (q.r + q.g + q.b < 45) continue; r += q.r; g += q.g; b += q.b; n++; }
                if (n > 20) return new Color(Mathf.Max(0.08f, (float)(r / n / 255)), Mathf.Max(0.08f, (float)(g / n / 255)), Mathf.Max(0.08f, (float)(b / n / 255)), 1f);
            }
            catch (Exception e) { Warn("mean " + rel, "texture " + rel + ": " + e.Message); }
            return new Color(0.5f, 0.5f, 0.5f, 1f);
        }

        void Scan(PQS pqs)
        {
            if (pqs == null || pqs.quads == null) return;
            var st = new Stack<PQ>(); foreach (PQ r in pqs.quads) if (r != null) st.Push(r);
            while (st.Count > 0)
            {
                PQ q = st.Pop(); if (q == null) continue;
                if (q.isBuilt) AddEntry(q);
                if (q.isSubdivided && q.subNodes != null) foreach (PQ c in q.subNodes) if (c != null) st.Push(c);
            }
        }

        void AddEntry(PQ q)
        {
            Entry old; if (entries.TryGetValue(q, out old)) DropEntry(old);
            int N = PQS.cacheSideVertCount; Vector3[] vs = q.verts;
            if (vs == null || vs.Length < N * N || q.sphereRoot == null) return;
            bool fine = q.subdivision >= q.sphereRoot.maxLevel;
            float W = Mathf.Max((vs[N - 1] - vs[0]).magnitude, (vs[N * (N - 1)] - vs[0]).magnitude);
            if (!fine && W > maxWAny) return;
            var e = new Entry { q = q, qt = q.quadTransform != null ? q.quadTransform : q.transform, fine = fine, W = W };
            e.v = (Vector3[])vs.Clone();
            e.off = q.sphereRoot.surfaceRelativeQuads ? q.positionPlanet : Vector3d.zero;
            e.n = GridNormals(e.v, e.off, N);
            if (!Map(e)) return;
            e.centre = Surf(e, 0.5, 0.5);
            // chunks: 64 m for grass and pebbles (finest quads only), ~400 m for the rest there, ~1.5 km on farther quads
            e.Gs = Mathf.Clamp(Mathf.RoundToInt(W / 64f), 1, 32);
            e.Gm = Mathf.Clamp(Mathf.RoundToInt(W / (fine ? 400f : 1500f)), 1, 4);
            entries[q] = e; e.at = list.Count; list.Add(e); fresh.Add(e);
        }

        void DropEntry(Entry e)
        {
            e.dead = true;
            if (e.small != null) foreach (Chunk c in e.small) if (c != null) Kill(c);
            if (e.med != null) foreach (Chunk c in e.med) if (c != null) Kill(c);
            e.small = e.med = null;
            entries.Remove(e.q); int l = list.Count - 1; if (e.at <= l && list[e.at] == e) { list[e.at] = list[l]; list[e.at].at = e.at; list.RemoveAt(l); }
        }

        void ClearAll()
        {
            gen++;
            lock (qlock) todo.Clear();
            var all = new List<Entry>(entries.Values); foreach (Entry e in all) DropEntry(e);
            entries.Clear(); list.Clear(); fresh.Clear(); totalVerts = 0;
        }

        // ---- which chunks, at which LOD
        Vector3 craftW; const float SOLID = 260f;
        void Plan(Entry e, Vector3 camW)
        {
            if (e.dead || e.q == null || e.qt == null) return;
            Vector3 cam = e.qt.InverseTransformPoint(camW), craft = e.qt.InverseTransformPoint(craftW);
            float dq = Mathf.Max(0f, (e.centre - cam).magnitude - 0.71f * e.W), dc = Mathf.Max(0f, (e.centre - craft).magnitude - 0.71f * e.W); if (dc < 2 * SOLID) dq = Mathf.Min(dq, dc);
            e.planned = true;
            PlanGrid(e, cam, craft, dq, smallKinds, ref e.small, e.Gs);
            PlanGrid(e, cam, craft, dq, medKinds, ref e.med, e.Gm);
        }

        void PlanGrid(Entry e, Vector3 cam, Vector3 craft, float dq, PKind[] ks, ref Chunk[] grid, int G)
        {
            if (ks.Length == 0 || G <= 0) return;
            float maxR = 0; foreach (PKind k in ks) maxR = Mathf.Max(maxR, k.range);
            if (dq > maxR * 1.15f) { if (grid != null) { foreach (Chunk c in grid) if (c != null) Kill(c); grid = null; } return; }
            if (grid == null) grid = new Chunk[G * G];
            float half = 0.71f * e.W / G;
            for (int cy = 0; cy < G; cy++)
                for (int cx = 0; cx < G; cx++)
                {
                    int i = cy * G + cx; Chunk c = grid[i];
                    Vector3 centre = c != null ? c.centre : Surf(e, (cx + 0.5) / G, (cy + 0.5) / G);
                    float d = Mathf.Max(0f, (centre - cam).magnitude - half), dc = Mathf.Max(0f, (centre - craft).magnitude - half);
                    // (a quad that has been divided is not the ground any more: its rocks, at the coarse ground's height, stood invisible over the real ones)
                    bool any = false, rocks = false, solid = !(e.q.isSubdivided && !e.was) && dc < (c != null && c.solid != null ? 1.4f * SOLID : SOLID);
                    for (int k = 0; k < ks.Length; k++)
                    {
                        // farther (coarser) quads carry a kind only while they are small next to its range
                        // (rocks by the craft are there whole, wherever the camera is: they are solid)
                        bool rock = ks[k].k.group == ROCK;
                        tmp[k] = e.fine || e.W <= ks[k].maxW ? LodFor(ks[k], rock && solid ? 0f : d, c != null ? c.lod[k] : -1) : -1;
                        if (tmp[k] >= 0) { any = true; if (rock) rocks = true; }
                    }
                    if (!any) { if (c != null) { Kill(c); grid[i] = null; } continue; }
                    if (c == null)
                    {
                        c = new Chunk { e = e, u0 = (float)cx / G, u1 = (float)(cx + 1) / G, v0 = (float)cy / G, v1 = (float)(cy + 1) / G, centre = centre, half = half,
                                        lod = Filled(ks.Length), want = new int[ks.Length], counted = true };
                        grid[i] = c; e.waiting++;
                    }
                    c.d = d; bool diff = solid && rocks && c.solid == null; if (!solid && c.solid != null) Soften(c); c.wantSolid = solid && rocks;
                    for (int k = 0; k < ks.Length; k++) { c.want[k] = tmp[k]; if (tmp[k] != c.lod[k]) diff = true; }
                    if (diff && !c.busy) Submit(c, ks, e, c.wantSolid ? 0f : d);
                }
        }

        static int[] Filled(int n) { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = -1; return a; }

        static int LodFor(PKind k, float d, int cur)
        {
            const float hy = 1.1f;
            if (d > k.range * (cur >= 0 ? hy : 1f)) return -1;
            Lod[] ls = k.lods;
            for (int i = 0; i < ls.Length; i++)
            {
                float up = ls[i].upTo;
                if (cur >= 0) { if (i == cur) up *= hy; else if (i < cur) up /= hy; }
                if (d < up) return i;
            }
            return ls.Length - 1;
        }

        void Submit(Chunk c, PKind[] ks, Entry e, float d)
        {
            if ((totalVerts > 9000000 && d > 800f) || totalVerts > 16000000) return;               // memory guard: near first
            c.ver++; c.busy = true;
            int lv = Math.Max(0, (int)Math.Round(Math.Log(Math.Max(1.0, e.W / 1200.0), 2)));       // quad size, not level
            Enqueue(new Job { c = c, e = e, ver = c.ver, gen = gen, lv = lv, ks = ks, lods = (int[])c.want.Clone(), prio = c.wantSolid ? 0 : d, ctx = ctx, solid = c.wantSolid && c.solid == null });
        }

        void Kill(Chunk c)
        {
            c.ver++; c.busy = false;
            foreach (Slot s in c.slots) Release(s);
            c.slots.Clear(); Soften(c);
            if (c.counted && !c.has) { c.e.waiting--; c.counted = false; }
        }

        // ---- results from the worker: meshes, a few milliseconds per frame
        void Collect(double budget)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < budget)
            {
                Job j;
                lock (dlock) { if (done.Count == 0) break; j = done.Dequeue(); }
                Apply(j);
            }
        }

        void Apply(Job j)
        {
            Chunk c = j.c;
            if (j.gen != gen || c.e.dead || c.ver != j.ver) { if (j.outs != null) foreach (Out o in j.outs) Give(o.b); return; }
            c.busy = false;
            if (j.err != null) { Warn("job", j.err.ToString()); c.lod = j.lods; return; }
            var old = c.slots; c.slots = new List<Slot>(); if (j.solid && c.solid == null) Harden(c, j.outs);
            foreach (Out o in j.outs)
            {
                Buf b = o.b; if (o.m.mat == null) { Give(b); continue; }
                Slot s = GetSlot(c.e.qt);
                var mesh = new Mesh { name = "kcScatter" };
                if (b.nv > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.SetVertices(b.v, 0, b.nv); mesh.SetNormals(b.n, 0, b.nv); mesh.SetUVs(0, b.uv, 0, b.nv); mesh.SetTriangles(b.t, 0, b.nt, 0, true);
                mesh.UploadMeshData(true);                                                       // (the GPU's copy only)
                if (s.mf.sharedMesh != null) Destroy(s.mf.sharedMesh);
                s.mf.sharedMesh = mesh;
                s.mr.sharedMaterial = o.m.mat;
                s.mr.shadowCastingMode = o.shadows ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
                s.range = o.range; s.verts = b.nv; totalVerts += b.nv; Give(b);
                c.slots.Add(s);
            }
            foreach (Slot s in old) Release(s); { Camera cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null; if (cam != null) Vis(c, Shown(c.e, Time.time), c.e.qt.InverseTransformPoint(cam.transform.position)); }
            c.lod = j.lods;
            if (!c.has) { c.has = true; if (c.counted) { c.e.waiting--; c.counted = false; } }
        }

        // ---- rocks to stand on and run into: colliders of their own on KSP's scenery layer. They stay while the craft is near,
        // whatever the camera's distance does to the pictures.
        static readonly List<Rock> cooking = new List<Rock>();
        static void Harden(Chunk c, List<Out> outs)
        {
            c.solid = new List<Rock>();
            foreach (Out o in outs)
            {
                if (!o.rock || o.b == null || o.b.nv == 0) continue; Buf b = o.b;
                var m = new Mesh { name = "kcRock" }; if (b.nv > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; m.SetVertices(b.v, 0, b.nv); m.SetTriangles(b.t, 0, b.nt, 0, true);
                var go = new GameObject("kcRock"); go.layer = 15; go.transform.SetParent(c.e.qt, false); go.transform.localPosition = Vector3.zero; go.transform.localRotation = Quaternion.identity; go.transform.localScale = Vector3.one;
                var r = new Rock { go = go, mesh = m, id = m.GetInstanceID() }; c.solid.Add(r); cooking.Add(r);
                // PhysX takes some milliseconds for a field of rocks: not on the thread that draws
                ThreadPool.QueueUserWorkItem(_ => { try { Physics.BakeMesh(r.id, false); } catch (Exception) { } r.cooked = true; });
            }
        }
        static void Cooked()
        {
            for (int i = cooking.Count - 1; i >= 0; i--)
            {
                Rock r = cooking[i]; if (!r.cooked) continue; cooking.RemoveAt(i);
                if (r.gone || r.go == null) { if (r.mesh != null) Destroy(r.mesh); if (r.go != null) Destroy(r.go); continue; }
                r.mc = r.go.AddComponent<MeshCollider>(); r.mc.sharedMesh = r.mesh;
            }
        }
        static void Soften(Chunk c)
        {
            if (c.solid == null) return;
            foreach (Rock r in c.solid) { r.gone = true; if (r.mc == null) continue; KCContacts.Gone(r.mc); r.mc.sharedMesh = null; if (r.mesh != null) Destroy(r.mesh); if (r.go != null) Destroy(r.go); }      // (one that is still being cooked goes in Cooked)
            c.solid = null;
        }

        Slot GetSlot(Transform parent)
        {
            Slot s = null;
            while (pool.Count > 0 && (s == null || s.go == null)) s = pool.Pop();
            if (s == null || s.go == null)
            {
                var go = new GameObject("kcScatter"); go.layer = 15;
                s = new Slot { go = go, mf = go.AddComponent<MeshFilter>(), mr = go.AddComponent<MeshRenderer>() };
                s.mr.receiveShadows = true;
                s.mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                s.mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            }
            s.go.SetActive(false);
            s.go.transform.SetParent(parent, false);
            s.go.transform.localPosition = Vector3.zero; s.go.transform.localRotation = Quaternion.identity; s.go.transform.localScale = Vector3.one;
            return s;
        }

        void Release(Slot s)
        {
            totalVerts -= s.verts; s.verts = 0;
            if (s.go == null) return;
            if (s.mf != null && s.mf.sharedMesh != null) { Destroy(s.mf.sharedMesh); s.mf.sharedMesh = null; }
            s.go.SetActive(false);
            if (pool.Count >= 600 || poolRoot == null) { Destroy(s.go); return; }
            s.go.transform.SetParent(poolRoot.transform, false);
            pool.Push(s);
        }

        // ---- shown with the quad (KSP's own visibility: subdivided, behind the horizon), each kind out to its range
        // (those whose quad has just come or gone at once, the distances of the others in turn)
        void Visibility(Vector3 camW)
        {
            float now = Time.time; int n = list.Count, turn = 1 + n / 6; visAt = n > 0 ? (visAt + turn) % n : 0;
            for (int i = 0; i < n; i++)
            {
                Entry e = list[i]; if (e.dead || e.qt == null || e.q == null) continue; bool shown = Shown(e, now); int k = i - visAt; if (k < 0) k += n; if (shown == e.was && (!shown || k >= turn)) continue; e.was = shown;
                Vector3 cam = shown ? e.qt.InverseTransformPoint(camW) : Vector3.zero;
                if (e.small != null) foreach (Chunk c in e.small) if (c != null) Vis(c, shown, cam);
                if (e.med != null) foreach (Chunk c in e.med) if (c != null) Vis(c, shown, cam);
            }
        }
        static void Vis(Chunk c, bool shown, Vector3 cam)
        {
            if (c.slots.Count == 0) return;
            float d = shown ? Mathf.Max(0f, (c.centre - cam).magnitude - c.half) : 1e9f;
            for (int i = 0; i < c.slots.Count; i++)
            {
                Slot s = c.slots[i]; if (s.go == null) continue;
                bool on = shown && d < s.range;
                if (s.go.activeSelf != on) s.go.SetActive(on);
            }
        }
        bool Shown(Entry e, float now)
        {
            PQ q = e.q;
            if (!q.isSubdivided) { e.subAt = -1f; return q.isVisible && (q.meshRenderer == null || q.meshRenderer.enabled); }
            // just subdivided: keep showing this quad's things until its children have theirs (at most 3 s), so nothing blinks
            if (e.subAt < 0f) e.subAt = now;
            return now - e.subAt < 3f && !ChildrenReady(q, 2);
        }
        bool ChildrenReady(PQ q, int depth)
        {
            if (q.subNodes == null) return true;
            foreach (PQ c in q.subNodes)
            {
                if (c == null) continue;
                if (c.isSubdivided) { if (depth > 0 && !ChildrenReady(c, depth - 1)) return false; continue; }
                if (!c.isVisible) continue;
                Entry ce; if (!entries.TryGetValue(c, out ce)) continue;
                if (!ce.planned || ce.waiting > 0) return false;
            }
            return true;
        }

        void Stats()
        {
            int chunks = 0, slots = 0, active = 0;
            foreach (Entry e in entries.Values)
            {
                if (e.small != null) foreach (Chunk c in e.small) if (c != null && c.slots.Count > 0) { chunks++; slots += c.slots.Count; foreach (Slot s in c.slots) if (s.go != null && s.go.activeSelf) active++; }
                if (e.med != null) foreach (Chunk c in e.med) if (c != null && c.slots.Count > 0) { chunks++; slots += c.slots.Count; foreach (Slot s in c.slots) if (s.go != null && s.go.activeSelf) active++; }
            }
            int q; lock (qlock) q = todo.Count;
            Debug.Log("[KerbalCosmos.Scatter] " + entries.Count + " quads, " + chunks + " chunks, " + slots + " meshes (" + active + " shown), " + (totalVerts / 1000) + "k verts, " + q + " queued");
        }

        // ================= geometry =================
        static readonly Vector3d[] Axis = { new Vector3d(1, 0, 0), new Vector3d(-1, 0, 0), new Vector3d(0, 1, 0), new Vector3d(0, -1, 0), new Vector3d(0, 0, 1), new Vector3d(0, 0, -1) };
        static readonly Vector3d[] AxU = { new Vector3d(0, 1, 0), new Vector3d(0, 1, 0), new Vector3d(0, 0, 1), new Vector3d(0, 0, 1), new Vector3d(1, 0, 0), new Vector3d(1, 0, 0) };
        static readonly Vector3d[] AxV = { new Vector3d(0, 0, 1), new Vector3d(0, 0, 1), new Vector3d(1, 0, 0), new Vector3d(1, 0, 0), new Vector3d(0, 1, 0), new Vector3d(0, 1, 0) };
        static int FaceOf(Vector3d d)
        {
            double ax = Math.Abs(d.x), ay = Math.Abs(d.y), az = Math.Abs(d.z);
            if (ax >= ay && ax >= az) return d.x >= 0 ? 0 : 1;
            if (ay >= az) return d.y >= 0 ? 2 : 3;
            return d.z >= 0 ? 4 : 5;
        }
        static bool Gn(Vector3d d, int f, out double s, out double t)
        {
            double a = Vector3d.Dot(d, Axis[f]); s = t = 0; if (a < 1e-6) return false;
            s = Vector3d.Dot(d, AxU[f]) / a; t = Vector3d.Dot(d, AxV[f]) / a; return true;
        }
        static Vector3d Dir(Entry e, int i) { return ((Vector3d)e.v[i] + e.off).normalized; }
        // the ground's normals from the quad's own vertex grid (central differences), pointing away from the centre
        static Vector3[] GridNormals(Vector3[] v, Vector3d off, int N)
        {
            var n = new Vector3[N * N];
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    int xa = Math.Max(0, x - 1), xb = Math.Min(N - 1, x + 1), ya = Math.Max(0, y - 1), yb = Math.Min(N - 1, y + 1);
                    Vector3 du = v[y * N + xb] - v[y * N + xa], dv = v[yb * N + x] - v[ya * N + x];
                    Vector3 c = Vector3.Cross(du, dv); float l = c.magnitude;
                    Vector3d r = (Vector3d)v[y * N + x] + off;
                    Vector3 up = (Vector3)r.normalized;
                    if (l < 1e-9f) { n[y * N + x] = up; continue; }
                    c /= l; if (Vector3.Dot(c, up) < 0) c = -c;
                    n[y * N + x] = c;
                }
            return n;
        }

        // KSP builds a quad from a regular grid on its cube face, pushed out to the sphere (PQ.Build: quadMatrix x cacheVerts,
        // normalized); in the face's gnomonic coordinates that grid is affine, so a point's place in the quad is exact
        static bool Map(Entry e)
        {
            int N = PQS.cacheSideVertCount;
            int f = FaceOf(Dir(e, N * N / 2)); e.face = f;
            double s0, t0, s1, t1, s2, t2;
            if (!Gn(Dir(e, 0), f, out s0, out t0) || !Gn(Dir(e, N - 1), f, out s1, out t1) || !Gn(Dir(e, N * (N - 1)), f, out s2, out t2)) return false;
            e.sx = s0; e.sy = t0; e.exs = s1 - s0; e.ext = t1 - t0; e.eys = s2 - s0; e.eyt = t2 - t0;
            e.det = e.exs * e.eyt - e.ext * e.eys;
            return Math.Abs(e.det) > 1e-20;
        }

        // the quad's surface at (u along its rows, v along its columns), on its own triangles (PQS.CreateIndexCache:
        // (i, i+N, i+1) and (i+1, i+N, i+N+1))
        static Vector3 Surf(Entry e, double u, double v) { Vector3 p, n; SurfN(e, u, v, out p, out n); return p; }
        static void SurfN(Entry e, double u, double v, out Vector3 p, out Vector3 nrm)
        {
            int N = PQS.cacheSideVertCount;
            double gx = u * (N - 1), gy = v * (N - 1);
            int ix = (int)gx, iy = (int)gy;
            if (ix > N - 2) ix = N - 2; if (iy > N - 2) iy = N - 2; if (ix < 0) ix = 0; if (iy < 0) iy = 0;
            float fx = (float)(gx - ix), fy = (float)(gy - iy);
            int i0 = iy * N + ix;
            Vector3 a = e.v[i0], b = e.v[i0 + 1], c = e.v[i0 + N], d = e.v[i0 + N + 1];
            p = fx + fy <= 1f ? a + (b - a) * fx + (c - a) * fy : d + (c - d) * (1f - fx) + (b - d) * (1f - fy);
            if (e.n != null)
            {
                Vector3 na = e.n[i0], nb = e.n[i0 + 1], nc = e.n[i0 + N], nd = e.n[i0 + N + 1];
                nrm = (na * ((1 - fx) * (1 - fy)) + nb * (fx * (1 - fy)) + nc * ((1 - fx) * fy) + nd * (fx * fy)).normalized;
            }
            else nrm = Vector3.zero;
        }

        // ================= worker thread =================
        static readonly Thread[] workers = new Thread[2];
        static readonly object qlock = new object(), dlock = new object();
        static readonly List<Job> todo = new List<Job>();
        static readonly Queue<Job> done = new Queue<Job>();
        static void Enqueue(Job j)
        {
            lock (qlock) { todo.Add(j); Monitor.Pulse(qlock); }
            for (int i = 0; i < (Environment.ProcessorCount >= 6 ? 2 : 1); i++) if (workers[i] == null || !workers[i].IsAlive) { workers[i] = new Thread(Loop) { IsBackground = true, Name = "KCScatter", Priority = System.Threading.ThreadPriority.BelowNormal }; workers[i].Start(); }
        }
        static void Loop()
        {
            while (true)
            {
                Job j;
                lock (qlock)
                {
                    while (todo.Count == 0) Monitor.Wait(qlock);
                    int best = 0; for (int i = 1; i < todo.Count; i++) if (todo[i].prio < todo[best].prio) best = i;
                    j = todo[best]; todo[best] = todo[todo.Count - 1]; todo.RemoveAt(todo.Count - 1);
                }
                if (j.gen != gen || j.c.ver != j.ver) continue;                                      // stale before it started
                try { Run(j); } catch (Exception ex) { j.err = ex; }
                lock (dlock) done.Enqueue(j);
            }
        }

        class Buf
        {
            public Vector3[] v = new Vector3[1024], n = new Vector3[1024]; public Vector2[] uv = new Vector2[1024]; public int[] t = new int[2048]; public int nv, nt; public bool full;
            public void Need(int addV, int addT)
            {
                if (nv + addV > v.Length) { int s = Math.Max(v.Length * 2, nv + addV); Array.Resize(ref v, s); Array.Resize(ref n, s); Array.Resize(ref uv, s); }
                if (nt + addT > t.Length) Array.Resize(ref t, Math.Max(t.Length * 2, nt + addT));
            }
        }
        // the arrays go round: worker, main thread (Unity takes its copy), worker. Made anew for every mesh they were tens of megabytes a second for
        // the garbage collector on the way down to a planet
        static readonly Stack<Buf> spare = new Stack<Buf>();
        static Buf Take() { lock (spare) if (spare.Count > 0) { Buf b = spare.Pop(); b.nv = b.nt = 0; b.full = false; return b; } return new Buf(); }
        static void Give(Buf b) { if (b == null || b.v.Length > 150000) return; lock (spare) if (spare.Count < 48) spare.Push(b); }
        const int MaxBufVerts = 400000;

        // one chunk: the candidate spots of each kind inside it, kept or not, placed on the quad, and their meshes merged
        static void Run(Job j)
        {
            Entry e = j.e; Chunk c = j.c; Ctx cx = j.ctx; float ppr = cx.ppr;
            var bufs = new Dictionary<int, Buf>(); var meta = new Dictionary<int, Out>();
            for (int k = 0; k < j.ks.Length; k++)
            {
                int lod = j.lods[k]; if (lod < 0) continue;
                PKind pk = j.ks[k]; Kind kd = pk.k; Lod L = pk.lods[lod]; float least = L.from > 0 && pk.piece > 0 ? 1.4f * L.from / (ppr * pk.piece) : 0f;
                double kt = kd.group == ROCK ? 0.35 : 0.5; double thin = j.lv > 0 ? Math.Max(0.05, Math.Pow(2.0, -j.lv * kt)) : 1.0;
                double pMax = pk.pBase * thin; if (pMax <= 0) continue;
                int M = pk.M; double ds = 2.0 / M;
                // the chunk's corners in the face's coordinates, and the grid cells they cover
                double smin = 1e9, smax = -1e9, tmin = 1e9, tmax = -1e9;
                for (int q = 0; q < 4; q++)
                {
                    double u = (q & 1) == 0 ? c.u0 : c.u1, v = (q & 2) == 0 ? c.v0 : c.v1;
                    double s = e.sx + u * e.exs + v * e.eys, t = e.sy + u * e.ext + v * e.eyt;
                    if (s < smin) smin = s; if (s > smax) smax = s; if (t < tmin) tmin = t; if (t > tmax) tmax = t;
                }
                int i0 = Math.Max(0, (int)Math.Floor((smin + 1) / ds)), i1 = Math.Min(M - 1, (int)Math.Floor((smax + 1) / ds));
                int j0 = Math.Max(0, (int)Math.Floor((tmin + 1) / ds)), j1 = Math.Min(M - 1, (int)Math.Floor((tmax + 1) / ds));
                if ((long)(i1 - i0 + 1) * (j1 - j0 + 1) > 3000000L) continue;
                Vector3d A = Axis[e.face], U = AxU[e.face], Vv = AxV[e.face];
                double cosN = 1.0 - kd.ndev; bool plant = kd.group != ROCK;
                for (int i = i0; i <= i1; i++)
                    for (int jj = j0; jj <= j1; jj++)
                    {
                        ulong h = Hash(pk.seed, (ulong)e.face, (ulong)i, (ulong)jj);
                        double u0r = Rnd(ref h);
                        if (u0r >= pMax) continue;                                                    // same draw on every quad level
                        double s = (i + Rnd(ref h)) * ds - 1, t = (jj + Rnd(ref h)) * ds - 1;
                        double rs = s - e.sx, rt = t - e.sy;
                        double al = (rs * e.eyt - rt * e.eys) / e.det, be = (e.exs * rt - e.ext * rs) / e.det;
                        if (al < c.u0 || al >= c.u1 || be < c.v0 || be >= c.v1 || al < 0 || al >= 1 || be < 0 || be >= 1) continue;
                        double aa = 1 + s * s + t * t; double p = pMax / (aa * Math.Sqrt(aa));       // even density over the cube face
                        if (u0r >= p) continue;
                        Vector3d d = (A + U * s + Vv * t).normalized;
                        bool built = false; for (int q = 0; q < cx.bare.Length; q++) if ((d - cx.bare[q]).sqrMagnitude < cx.bare2[q]) { built = true; break; } if (built) continue;
                        if (plant && Math.Abs(d.y) > cx.iceSin) continue;                              // ice caps
                        if (kd.lat != 0) { double ay = Math.Abs(d.y); p *= kd.lat > 0 ? Math.Min(1.0, 0.35 + 0.9 * ay) : Math.Max(0.2, Math.Min(1.0, 1.2 - 0.8 * ay)); if (u0r >= p) continue; }
                        if (kd.cover < 0.99f) { p *= Mask(d, pk); if (u0r >= p) continue; }
                        Vector3 pl, nl; SurfN(e, al, be, out pl, out nl);
                        Vector3d pr = (Vector3d)pl + e.off; double rr = pr.magnitude; double alt = rr - cx.R;
                        if (cx.sea && alt < 1.0) continue;                                             // nothing under the sea
                        if (alt < pk.altLo || alt > pk.altHi) continue;
                        if (pk.altHi < 1e11 || pk.altLo > -1e11)
                        {
                            double f = 1.0;                                                           // thinning out towards its altitude limits
                            if (pk.altLo > -1e11) f = Math.Min(f, (alt - pk.altLo) / pk.fadeW);
                            if (pk.altHi < 1e11) f = Math.Min(f, (pk.altHi - alt) / pk.fadeW);
                            p *= f; if (u0r >= p) continue;
                        }
                        Vector3 up = new Vector3((float)(pr.x / rr), (float)(pr.y / rr), (float)(pr.z / rr));
                        if (e.n != null && Vector3.Dot(nl, up) < cosN) continue;                      // too steep
                        // the instance (Parallax: random scale between min and max, random turn, on the ground or upright)
                        float ts = (float)Rnd(ref h), ty = Mathf.Lerp(ts, (float)Rnd(ref h), 0.5f); if (Mathf.Lerp(kd.smin.x, kd.smax.x, ts) < least) continue;                // too small to see from there
                        Vector3 sc = new Vector3(Mathf.Lerp(kd.smin.x, kd.smax.x, ts), Mathf.Lerp(kd.smin.y, kd.smax.y, ty), Mathf.Lerp(kd.smin.z, kd.smax.z, ts));
                        float yaw = (float)(Rnd(ref h) * 2 * Math.PI);
                        int vi = L.vars.Length > 1 ? Math.Min(L.vars.Length - 1, (int)(Rnd(ref h) * L.vars.Length)) : 0;
                        Vector3 upv = kd.align && e.n != null ? nl : up;
                        Vector3 refv = Math.Abs(upv.x) < 0.6f ? new Vector3(1, 0, 0) : new Vector3(0, 0, 1);
                        Vector3 right = Vector3.Cross(upv, refv).normalized, fwd = Vector3.Cross(right, upv);
                        float cy = (float)Math.Cos(yaw), sy = (float)Math.Sin(yaw);
                        Vector3 r2 = right * cy + fwd * sy, f2 = fwd * cy - right * sy;
                        foreach (Model m in L.vars[vi])
                        {
                            if (!m.ok) continue;
                            bool hard = kd.group == ROCK && lod == 0; int key = m.matId * 4 + (L.shadows ? 1 : 0) + (hard ? 2 : 0);            // one mesh for all that looks alike: fewer things to draw
                            Buf b; if (!bufs.TryGetValue(key, out b)) { b = Take(); bufs[key] = b; meta[key] = new Out { m = m, shadows = L.shadows, rock = hard, range = pk.range }; } else if (pk.range > meta[key].range) meta[key].range = pk.range;
                            if (b.full) continue;
                            if (b.nv + m.v.Length > MaxBufVerts) { b.full = true; continue; }
                            Add(b, m, pl, r2, upv, f2, sc, kd.group == ROCK ? Drape(e, m, al, be, pl, r2, upv, f2, sc) : null);
                        }
                    }
            }
            j.outs = new List<Out>();
            foreach (KeyValuePair<int, Buf> kv in bufs)
            {
                Buf b = kv.Value; if (b.nv == 0) { Give(b); continue; }
                Out o = meta[kv.Key]; o.b = b; j.outs.Add(o);
            }
        }

        // A model is a field of rocks on a flat floor, some metres to a hundred across. On a hill's crest the outer ones hung in the air (and large slabs
        // stood out over the slope): each single rock goes down, or up, to the ground under itself, to the lowest of five places under a large one.
        [ThreadStatic] static float[] drop;
        static float[] Drape(Entry e, Model m, double al, double be, Vector3 pl, Vector3 r, Vector3 up, Vector3 f, Vector3 sc)
        {
            if (m.of == null || m.foot == null) return null; if (drop == null || drop.Length < m.foot.Length) drop = new float[Math.Max(64, m.foot.Length)];
            // the quad's own grid near here: from metres to places in it
            const double D = 0.01; double a0 = al < 0.5 ? al : al - D, b0 = be < 0.5 ? be : be - D; Vector3 o = Surf(e, a0, b0), A = (Surf(e, a0 + D, b0) - o) / (float)D, B = (Surf(e, a0, b0 + D) - o) / (float)D; A -= up * Vector3.Dot(A, up); B -= up * Vector3.Dot(B, up);
            float aa = Vector3.Dot(A, A), ab = Vector3.Dot(A, B), bb = Vector3.Dot(B, B), det = aa * bb - ab * ab; if (det < 1e-6f * aa * bb || aa <= 0 || bb <= 0) return null;
            for (int k = 0; k < m.foot.Length; k++)
            {
                Vector3 q = m.foot[k]; float w = 0.7f * q.z * Mathf.Max(sc.x, sc.z), low = 1e9f; int n = w > 1f ? 5 : 1;
                for (int i = 0; i < n; i++)
                {
                    Vector3 d = r * (q.x * sc.x + (i == 1 ? w : i == 2 ? -w : 0)) + f * (q.y * sc.z + (i == 3 ? w : i == 4 ? -w : 0)); float da = Vector3.Dot(d, A), db = Vector3.Dot(d, B);
                    double u = al + (da * bb - db * ab) / det, v = be + (db * aa - da * ab) / det; if (u < -0.03) u = -0.03; else if (u > 1.03) u = 1.03; if (v < -0.03) v = -0.03; else if (v > 1.03) v = 1.03;
                    float h = Vector3.Dot(Surf(e, u, v) - pl, up); if (h < low) low = h;
                }
                drop[k] = low;
            }
            return drop;
        }

        static void Add(Buf b, Model m, Vector3 pl, Vector3 r, Vector3 up, Vector3 f, Vector3 sc, float[] low)
        {
            int nv = m.v.Length, nt = m.t.Length; b.Need(nv, nt);
            int o = b.nv; float ix = 1f / sc.x, iy = 1f / sc.y, iz = 1f / sc.z;
            Vector3[] mv = m.v, mn = m.n; Vector2[] mu = m.uv;
            for (int i = 0; i < nv; i++)
            {
                Vector3 a = mv[i], n = mn[i];
                b.v[o + i] = pl + r * (a.x * sc.x) + up * (low != null ? a.y * sc.y + low[m.of[i]] : a.y * sc.y) + f * (a.z * sc.z);
                Vector3 nn = r * (n.x * ix) + up * (n.y * iy) + f * (n.z * iz);
                float l = nn.magnitude; b.n[o + i] = l > 1e-6f ? nn / l : up;
                b.uv[o + i] = mu[i];
            }
            int[] mt = m.t; int ot = b.nt;
            for (int i = 0; i < nt; i++) b.t[ot + i] = mt[i] + o;
            b.nv += nv; b.nt += nt;
        }

        // ================= noise (patches: forests, meadows, rock fields) =================
        static double Thr(float cover)
        {
            if (cover >= 0.99f) return 0;
            double pp = Math.Min(0.99, Math.Max(0.01, 1.0 - cover));
            double z = 4.91 * (Math.Pow(pp, 0.14) - Math.Pow(1 - pp, 0.14));                         // normal quantile (Tukey lambda)
            return 0.5 + 0.13 * z;
        }
        static double Mask(Vector3d d, PKind pk)
        {
            double x = d.x * pk.nScale, y = d.y * pk.nScale, z = d.z * pk.nScale;
            double n = 0.62 * VN(x, y, z, pk.nseed) + 0.38 * VN(x * 2.71 + 17.3, y * 2.71 - 5.1, z * 2.71 + 9.7, pk.nseed + 1u);
            double a = pk.thr - 0.08, b = pk.thr + 0.08, t = Math.Min(1.0, Math.Max(0.0, (n - a) / (b - a)));
            return t * t * (3 - 2 * t);
        }
        static double VN(double x, double y, double z, uint seed)
        {
            double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
            long ix = (long)fx, iy = (long)fy, iz = (long)fz;
            double tx = x - fx, ty = y - fy, tz = z - fz;
            tx = tx * tx * (3 - 2 * tx); ty = ty * ty * (3 - 2 * ty); tz = tz * tz * (3 - 2 * tz);
            double c000 = H3(ix, iy, iz, seed), c100 = H3(ix + 1, iy, iz, seed), c010 = H3(ix, iy + 1, iz, seed), c110 = H3(ix + 1, iy + 1, iz, seed);
            double c001 = H3(ix, iy, iz + 1, seed), c101 = H3(ix + 1, iy, iz + 1, seed), c011 = H3(ix, iy + 1, iz + 1, seed), c111 = H3(ix + 1, iy + 1, iz + 1, seed);
            double x00 = c000 + (c100 - c000) * tx, x10 = c010 + (c110 - c010) * tx, x01 = c001 + (c101 - c001) * tx, x11 = c011 + (c111 - c011) * tx;
            double y0 = x00 + (x10 - x00) * ty, y1 = x01 + (x11 - x01) * ty;
            return y0 + (y1 - y0) * tz;
        }
        static double H3(long x, long y, long z, uint s)
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL ^ (ulong)y * 0xC2B2AE3D27D4EB4FUL ^ (ulong)z * 0x165667B19E3779F9UL ^ (ulong)s * 0xD6E8FEB86659FD93UL;
            h ^= h >> 32; h *= 0xD6E8FEB86659FD93UL; h ^= h >> 32;
            return (h >> 11) * (1.0 / 9007199254740992.0);
        }

        // ================= loading (main thread) =================
        static bool LoadModel(Model m)
        {
            if (m.tried) return m.ok;
            m.tried = true;
            try
            {
                if (m.from != null)
                {
                    if (!LoadModel(m.from)) return false; Vector3[] fv = m.from.v, fn = m.from.n; Vector2[] fu = m.from.uv; int[] ft = m.from.t; float pc = Piece(m.from);
                    Decimate(ref fv, ref fn, ref fu, ref ft, m.cell * pc); if (!ReferenceEquals(fn, m.from.n)) for (int i = 0; i < fn.Length; i++) fn[i] = (fn[i] + Vector3.up * 0.7f).normalized; m.v = fv;            // (half their corners are at the ground: lit from the side only, far stones were black dots)
                     m.n = fn; m.uv = fu; m.t = ft; m.mat = m.from.mat; m.matId = m.from.matId; m.ok = m.mat != null; return m.ok;
                }
                if (m.path.StartsWith(OWN)) { m.ok = KCScatterOwn.Make(m.path.Substring(OWN.Length), out m.v, out m.n, out m.uv, out m.t); m.mat = MakeMat(m); return m.ok; }
                if (m.path.StartsWith(KSPM)) { if (!KCScatterOwn.KspMesh(m.path.Substring(KSPM.Length), out m.v, out m.n, out m.uv, out m.t)) { Warn("model " + m.path, "KSP's own model is not there: " + m.path); return false; } if ((m.flags & TWO) != 0) Back(ref m.v, ref m.n, ref m.uv, ref m.t, true); m.mat = MakeMat(m); m.ok = true; return true; }
                GameObject pf = GameDatabase.Instance.GetModelPrefab(P + m.path);
                if (pf == null) { Warn("model " + m.path, "model missing: " + m.path); return false; }
                MeshFilter mf = pf.GetComponent<MeshFilter>(); if (mf == null) mf = pf.GetComponentInChildren<MeshFilter>(true);
                Mesh me = mf != null ? mf.sharedMesh : null;
                if (me == null || !me.isReadable) { Warn("model " + m.path, "model mesh not readable: " + m.path); return false; }
                // the raw mesh, as Parallax uses it (the models carry odd root offsets that Parallax ignores too)
                Vector3[] v = me.vertices, n = me.normals; Vector2[] uv = me.uv; int[] t = me.triangles;
                if (n == null || n.Length != v.Length) { n = new Vector3[v.Length]; for (int i = 0; i < n.Length; i++) n[i] = Vector3.up; }
                if (uv == null || uv.Length != v.Length) uv = new Vector2[v.Length];
                int before = v.Length;
                if (m.dec > 0) { Bounds bb = me.bounds; float ext = Mathf.Max(bb.size.x, Mathf.Max(bb.size.y, bb.size.z)); Decimate(ref v, ref n, ref uv, ref t, Mathf.Max(0.01f, m.dec * ext)); }
                if ((m.flags & CROSS) != 0) Cross(ref v, ref n, ref uv, ref t);
                if ((m.flags & FLATN) != 0) for (int i = 0; i < n.Length; i++) n[i] = Vector3.up;
                else if ((m.flags & SOFT) != 0) for (int i = 0; i < n.Length; i++) n[i] = (n[i] * 0.35f + Vector3.up).normalized;
                if ((m.flags & TWO) != 0) Back(ref v, ref n, ref uv, ref t, (m.flags & (FLATN | SOFT)) != 0);
                m.v = v; m.n = n; m.uv = uv; m.t = t;
                m.mat = MakeMat(m);
                m.ok = true;
                Debug.Log("[KerbalCosmos.Scatter] " + m.path + (m.dec > 0 ? " (far LOD)" : "") + ": " + v.Length + " verts" + (v.Length != before ? " (from " + before + ")" : ""));
                return true;
            }
            catch (Exception e) { Warn("model " + m.path, "model " + m.path + ": " + e.Message); return false; }
        }

        // the size of the largest thing in a model that hangs together (many models are a handful of rocks): decides how far it is seen
        static float Piece(Model m)
        {
            if (m.piece >= 0) return m.piece; var id = new Dictionary<Vector3, int>(); var up = new List<int>(); var at = new int[m.v.Length];
            for (int i = 0; i < m.v.Length; i++) { int k; if (!id.TryGetValue(m.v[i], out k)) { k = up.Count; id[m.v[i]] = k; up.Add(k); } at[i] = k; }
            Func<int, int> root = k => { while (up[k] != k) { up[k] = up[up[k]]; k = up[k]; } return k; };
            for (int i = 0; i + 2 < m.t.Length; i += 3) { int a = root(at[m.t[i]]), b = root(at[m.t[i + 1]]); if (a != b) up[b] = a; int c = root(at[m.t[i + 2]]); a = root(a); if (a != c) up[c] = a; }
            var box = new Dictionary<int, Bounds>(); for (int i = 0; i < m.v.Length; i++) { int k = root(at[i]); Bounds q; if (box.TryGetValue(k, out q)) q.Encapsulate(m.v[i]); else q = new Bounds(m.v[i], Vector3.zero); box[k] = q; }
            var num = new Dictionary<int, int>(); m.of = new int[m.v.Length]; m.foot = new Vector3[box.Count]; for (int i = 0; i < m.v.Length; i++) { int k = root(at[i]), j; if (!num.TryGetValue(k, out j)) { num[k] = j = num.Count; Bounds q = box[k]; m.foot[j] = new Vector3(q.center.x, q.center.z, 0.5f * Mathf.Max(q.size.x, q.size.z)); } m.of[i] = j; }
            float best = 0; foreach (Bounds q in box.Values) best = Mathf.Max(best, Mathf.Max(q.size.x, Mathf.Max(q.size.y, q.size.z))); return m.piece = best;
        }
        // Farther LODs from what a thing's size on the screen needs (Parallax's own models stop at some hundred corners, fine for one rock and far too
        // many for the fifty thousand between here and the horizon): a couple of dozen corners a rock under 22 points, eight under 9.
        static float Ppr { get { return Mathf.Clamp(Screen.height / 1.155f, 600f, 1500f); } }                     // points on the screen a radian is wide
        static Lod[] Farther(Kind k, PKind pk)
        {
            var l = new List<Lod>(); float from = 0; Lod last = k.lods[k.lods.Length - 1]; for (int i = 0; i + 1 < k.lods.Length; i++) { Lod q = k.lods[i]; l.Add(new Lod { from = from, upTo = q.upTo, shadows = q.shadows, vars = q.vars }); from = q.upTo; }
            pk.piece = 0; foreach (Model[] parts in last.vars) foreach (Model m in parts) if (m.ok) pk.piece = Mathf.Max(pk.piece, Piece(m)); float mean = 0.5f * (k.smin.x + k.smax.x) * pk.piece;
            if (k.group != ROCK || pk.piece <= 0) { l.Add(new Lod { from = from, upTo = FAR, shadows = last.shadows, vars = last.vars }); return l.ToArray(); }
            float d1 = Mathf.Max(from * 1.2f, Ppr * mean / 22f), d2 = Mathf.Max(d1 * 1.3f, Ppr * mean / 9f); Model[][] a = Less(last.vars, 0.42f), b = Less(last.vars, 0.74f); foreach (Model[] parts in a) foreach (Model m in parts) if (LoadModel(m)) Piece(m); foreach (Model[] parts in b) foreach (Model m in parts) if (LoadModel(m)) Piece(m);
            l.Add(new Lod { from = from, upTo = d1, shadows = last.shadows, vars = last.vars }); l.Add(new Lod { from = d1, upTo = d2, vars = a }); for (float d = d2; ; d *= 1.8f) { bool end = d * 1.8f >= pk.range; l.Add(new Lod { from = d, upTo = end ? FAR : d * 1.8f, vars = b }); if (end) break; }
            return l.ToArray();
        }

        static readonly Dictionary<string, Material> mats = new Dictionary<string, Material>(); static readonly Dictionary<string, int> matIds = new Dictionary<string, int>();
        static Material MakeMat(Model m)
        {
            bool cut = (m.flags & CUT) != 0; string look = m.tex + "|" + (m.flags & (CUT | RECOLOR)) + "|" + (cut ? m.cutoff : 0f) + "|" + m.col; Material had; if (mats.TryGetValue(look, out had) && had != null) { m.matId = matIds[look]; return had; } if (!matIds.ContainsKey(look)) matIds[look] = matIds.Count + 1; m.matId = matIds[look];
            var mat = new Material(cut ? cutoutSh : solidSh) { name = "kcScatter " + m.tex };
            Texture2D tex = m.tex == "own" ? KCScatterOwn.Grain() : m.tex.StartsWith(KSPM) ? KCScatterOwn.KspTex(m.tex.Substring(KSPM.Length)) : (m.flags & RECOLOR) != 0 ? RecolorTex(m.tex) : Dds(KSPUtil.ApplicationRootPath + "GameData/" + P + m.tex, m.tex.Contains("atlas") ? 2048 : 1024);
            if (tex != null) mat.mainTexture = tex;
            if (cut) mat.SetFloat("_Cutoff", m.cutoff);
            mat.color = m.col; mats[look] = mat;
            return mat;
        }

        // a far LOD: vertices merged on a grid (vertex clustering)
        static void Decimate(ref Vector3[] v, ref Vector3[] n, ref Vector2[] uv, ref int[] t, float cell)
        {
            var map = new Dictionary<long, int>(); var nv = new List<Vector3>(); var nn = new List<Vector3>(); var nu = new List<Vector2>(); var cnt = new List<int>();
            var remap = new int[v.Length]; float ylo = float.MaxValue, yhi = float.MinValue; for (int i = 0; i < v.Length; i++) { ylo = Mathf.Min(ylo, v[i].y); yhi = Mathf.Max(yhi, v[i].y); } float cy = Mathf.Max(1e-5f, Mathf.Min(cell, 0.51f * (yhi - ylo)));      // (slabs keep a top)
            for (int i = 0; i < v.Length; i++)
            {
                long kx = (long)Math.Floor(v[i].x / cell) & 0x1FFFFF, ky = (long)Math.Floor((v[i].y - ylo) / cy) & 0x1FFFFF, kz = (long)Math.Floor(v[i].z / cell) & 0x1FFFFF;
                long key = kx | (ky << 21) | (kz << 42);
                int idx;
                if (!map.TryGetValue(key, out idx)) { idx = nv.Count; map[key] = idx; nv.Add(v[i]); nn.Add(n[i]); nu.Add(uv[i]); cnt.Add(1); }
                else { nv[idx] += v[i]; nn[idx] += n[i]; cnt[idx]++; }
                remap[i] = idx;
            }
            for (int i = 0; i < nv.Count; i++) { nv[i] /= cnt[i]; Vector3 a = nn[i]; nn[i] = a.sqrMagnitude > 1e-8f ? a.normalized : Vector3.up; }
            var tri = new List<int>(); var seen = new HashSet<long>();
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                int a = remap[t[i]], b = remap[t[i + 1]], c = remap[t[i + 2]];
                if (a == b || b == c || a == c) continue;
                int lo = Math.Min(a, Math.Min(b, c)), hi = Math.Max(a, Math.Max(b, c)), mid = a + b + c - lo - hi;
                long key = ((long)lo << 42) | ((long)mid << 21) | (long)hi;
                if (!seen.Add(key)) continue;
                tri.Add(a); tri.Add(b); tri.Add(c);
            }
            if (tri.Count == 0) return;                                                               // too coarse: keep the original
            v = nv.ToArray(); n = nn.ToArray(); uv = nu.ToArray(); t = tri.ToArray();
        }
        // billboards: a second card turned 90 degrees (Parallax turns its one card to the camera in its shader)
        static void Cross(ref Vector3[] v, ref Vector3[] n, ref Vector2[] uv, ref int[] t)
        {
            int c = v.Length, tc = t.Length;
            Array.Resize(ref v, c * 2); Array.Resize(ref n, c * 2); Array.Resize(ref uv, c * 2); Array.Resize(ref t, tc * 2);
            for (int i = 0; i < c; i++) { Vector3 a = v[i], b = n[i]; v[c + i] = new Vector3(a.z, a.y, -a.x); n[c + i] = new Vector3(b.z, b.y, -b.x); uv[c + i] = uv[i]; }
            for (int i = 0; i < tc; i++) t[tc + i] = t[i] + c;
        }
        // two-sided (Parallax's TWO_SIDED): the faces again, turned round
        static void Back(ref Vector3[] v, ref Vector3[] n, ref Vector2[] uv, ref int[] t, bool keepNormals)
        {
            int c = v.Length, tc = t.Length;
            Array.Resize(ref v, c * 2); Array.Resize(ref n, c * 2); Array.Resize(ref uv, c * 2); Array.Resize(ref t, tc * 2);
            for (int i = 0; i < c; i++) { v[c + i] = v[i]; n[c + i] = keepNormals ? n[i] : -n[i]; uv[c + i] = uv[i]; }
            for (int i = 0; i + 2 < tc; i += 3) { t[tc + i] = t[i] + c; t[tc + i + 1] = t[i + 2] + c; t[tc + i + 2] = t[i + 1] + c; }
        }

        // ---- foliage textures recoloured to the planet's vegetation (greens move to its hue; browns, trunks and flowers stay)
        class RTex { public int w, h, ver; public Color32[] src; public Texture2D tex; }
        static readonly Dictionary<string, RTex> rtex = new Dictionary<string, RTex>();
        static Texture2D RecolorTex(string rel)
        {
            RTex r;
            if (!rtex.TryGetValue(rel, out r))
            {
                r = new RTex(); rtex[rel] = r;
                try { int w, h; r.src = DdsPixels(KSPUtil.ApplicationRootPath + "GameData/" + P + rel, 512, out w, out h); r.w = w; r.h = h; }
                catch (Exception e) { Warn("tex " + rel, "texture " + rel + ": " + e.Message); }
            }
            if (r.src == null) return null;
            if (r.tex == null) { r.tex = new Texture2D(r.w, r.h, TextureFormat.RGBA32, true) { name = "kcScatter " + rel, anisoLevel = 4 }; r.ver = -1; }
            if (r.ver != recVer)
            {
                var px = new Color32[r.src.Length];
                for (int i = 0; i < px.Length; i++) px[i] = Shift(r.src[i]);
                r.tex.SetPixels32(px); r.tex.Apply(true, false); r.ver = recVer;
            }
            return r.tex;
        }
        static Color32 Shift(Color32 c)
        {
            float R = c.r / 255f, G = c.g / 255f, B = c.b / 255f;
            float mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B)), dl = mx - mn;
            if (dl < 1e-4f || mx <= 0f) return c;
            float S = dl / mx, H;
            if (mx == R) H = (G - B) / dl / 6f; else if (mx == G) H = ((B - R) / dl + 2f) / 6f; else H = ((R - G) / dl + 4f) / 6f;
            if (H < 0) H += 1f;
            float w = Mathf.SmoothStep(0f, 1f, (H - 0.08f) / 0.06f) * (1f - Mathf.SmoothStep(0f, 1f, (H - 0.5f) / 0.08f)) * Mathf.SmoothStep(0f, 1f, (S - 0.05f) / 0.1f);
            if (w <= 0.001f) return c;
            float H2 = H + recDh * w; H2 -= Mathf.Floor(H2);
            float S2 = Mathf.Clamp01(S * Mathf.Lerp(1f, recS, w)), V2 = Mathf.Clamp01(mx * Mathf.Lerp(1f, recV, w));
            Color o = Color.HSVToRGB(H2, S2, V2);
            return new Color32((byte)(o.r * 255f + 0.5f), (byte)(o.g * 255f + 0.5f), (byte)(o.b * 255f + 0.5f), c.a);
        }

        // ---- DDS (DXT1/DXT5/BC7): the largest mip at or under maxSize, with its chain (the rock atlases are 8192 wide)
        static readonly Dictionary<string, Texture2D> texCache = new Dictionary<string, Texture2D>();
        static bool DdsHeader(byte[] d, out int w, out int h, out int mips, out TextureFormat fmt, out int off)
        {
            w = h = mips = 0; off = 128; fmt = (TextureFormat)(-1);
            if (d.Length <= 128 || d[0] != 'D' || d[1] != 'D' || d[2] != 'S') return false;
            h = BitConverter.ToInt32(d, 12); w = BitConverter.ToInt32(d, 16); mips = Math.Max(1, BitConverter.ToInt32(d, 28));
            string four = System.Text.Encoding.ASCII.GetString(d, 84, 4);
            if (four == "DXT1") fmt = TextureFormat.DXT1;
            else if (four == "DXT5") fmt = TextureFormat.DXT5;
            else if (four == "DX10") { int dxgi = BitConverter.ToInt32(d, 128); off = 148; fmt = dxgi == 98 || dxgi == 99 ? TextureFormat.BC7 : dxgi == 71 || dxgi == 72 ? TextureFormat.DXT1 : dxgi == 77 || dxgi == 78 ? TextureFormat.DXT5 : (TextureFormat)(-1); }
            return (int)fmt >= 0;
        }
        static int LevelSize(int w, int h, TextureFormat fmt) { return Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * (fmt == TextureFormat.DXT1 ? 8 : 16); }
        // reads only the header and the levels it needs (the 8192 atlases are 85 MB each)
        static byte[] DdsRead(string path, int maxSize, bool chainWanted, out int w0, out int h0, out TextureFormat fmt, out bool chain)
        {
            w0 = h0 = 0; fmt = (TextureFormat)(-1); chain = false;
            if (!File.Exists(path)) return null;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var hd = new byte[148]; int got = fs.Read(hd, 0, hd.Length); if (got < 128) return null;
                int w, h, mips, off; if (!DdsHeader(hd, out w, out h, out mips, out fmt, out off)) return null;
                int full = (int)Math.Floor(Math.Log(Math.Max(w, h), 2)) + 1; chain = chainWanted && mips >= full;
                int skip = 0; long pos = off;
                while (mips >= full && Math.Max(w >> skip, h >> skip) > maxSize && skip < full - 1) { pos += LevelSize(Math.Max(1, w >> skip), Math.Max(1, h >> skip), fmt); skip++; }
                w0 = Math.Max(1, w >> skip); h0 = Math.Max(1, h >> skip);
                int levels = chain ? full - skip : 1, size = 0;
                for (int m = 0; m < levels; m++) size += LevelSize(Math.Max(1, w0 >> m), Math.Max(1, h0 >> m), fmt);
                if (pos + size > fs.Length) return null;
                var raw = new byte[size]; fs.Seek(pos, SeekOrigin.Begin);
                int read = 0; while (read < size) { int r = fs.Read(raw, read, size - read); if (r <= 0) return null; read += r; }
                return raw;
            }
        }
        static Texture2D Dds(string path, int maxSize)
        {
            string key = path + "@" + maxSize;
            Texture2D t; if (texCache.TryGetValue(key, out t)) return t;
            t = null;
            try
            {
                int w0, h0; TextureFormat fmt; bool chain;
                byte[] raw = DdsRead(path, maxSize, true, out w0, out h0, out fmt, out chain);
                if (raw != null && (w0 % 4 == 0 || w0 < 4) && (h0 % 4 == 0 || h0 < 4))
                {
                    t = new Texture2D(w0, h0, fmt, chain) { anisoLevel = 4, name = "kcScatter " + Path.GetFileName(path) };
                    t.LoadRawTextureData(raw); t.Apply(false, true);
                }
                if (t == null) Warn("tex " + path, "texture not loaded: " + path);
            }
            catch (Exception e) { Warn("tex " + path, "texture " + path + ": " + e.Message); t = null; }
            texCache[key] = t;
            return t;
        }
        // decoded pixels (for recolouring), from the largest mip at or under maxSize; rows in file order, as Unity loads DDS
        static Color32[] DdsPixels(string path, int maxSize, out int w0, out int h0)
        {
            TextureFormat fmt; bool chain;
            byte[] raw = DdsRead(path, maxSize, false, out w0, out h0, out fmt, out chain);
            if (raw == null || (fmt != TextureFormat.DXT1 && fmt != TextureFormat.DXT5)) return null;
            return DecodeDXT(raw, 0, w0, h0, fmt == TextureFormat.DXT5);
        }
        static Color32[] DecodeDXT(byte[] d, int off, int w, int h, bool dxt5)
        {
            var px = new Color32[w * h]; int bw = Math.Max(1, (w + 3) / 4), bh = Math.Max(1, (h + 3) / 4), bs = dxt5 ? 16 : 8;
            var col = new Color32[4]; var al = new byte[8];
            for (int by = 0; by < bh; by++)
                for (int bx = 0; bx < bw; bx++)
                {
                    int p = off + (by * bw + bx) * bs; ulong abits = 0;
                    if (dxt5)
                    {
                        byte a0 = d[p], a1 = d[p + 1]; al[0] = a0; al[1] = a1;
                        if (a0 > a1) for (int i = 1; i < 7; i++) al[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
                        else { for (int i = 1; i < 5; i++) al[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5); al[6] = 0; al[7] = 255; }
                        for (int i = 0; i < 6; i++) abits |= (ulong)d[p + 2 + i] << (8 * i);
                        p += 8;
                    }
                    int c0 = d[p] | d[p + 1] << 8, c1 = d[p + 2] | d[p + 3] << 8;
                    uint bits = (uint)(d[p + 4] | d[p + 5] << 8 | d[p + 6] << 16 | d[p + 7] << 24);
                    col[0] = C565(c0); col[1] = C565(c1);
                    if (c0 > c1 || dxt5)
                    {
                        col[2] = new Color32((byte)((2 * col[0].r + col[1].r) / 3), (byte)((2 * col[0].g + col[1].g) / 3), (byte)((2 * col[0].b + col[1].b) / 3), 255);
                        col[3] = new Color32((byte)((col[0].r + 2 * col[1].r) / 3), (byte)((col[0].g + 2 * col[1].g) / 3), (byte)((col[0].b + 2 * col[1].b) / 3), 255);
                    }
                    else
                    {
                        col[2] = new Color32((byte)((col[0].r + col[1].r) / 2), (byte)((col[0].g + col[1].g) / 2), (byte)((col[0].b + col[1].b) / 2), 255);
                        col[3] = new Color32(0, 0, 0, 0);
                    }
                    for (int i = 0; i < 16; i++)
                    {
                        int x = bx * 4 + (i & 3), y = by * 4 + (i >> 2); if (x >= w || y >= h) continue;
                        Color32 c = col[(bits >> (2 * i)) & 3];
                        if (dxt5) c.a = al[(int)((abits >> (3 * i)) & 7)];
                        px[y * w + x] = c;
                    }
                }
            return px;
        }
        static Color32 C565(int c)
        {
            int r = (c >> 11) & 31, g = (c >> 5) & 63, b = c & 31;
            return new Color32((byte)((r << 3) | (r >> 2)), (byte)((g << 2) | (g >> 4)), (byte)((b << 3) | (b >> 2)), 255);
        }

        static void Warn(string key, string msg) { lock (warned) { if (!warned.Add(key)) return; } Debug.LogWarning("[KerbalCosmos.Scatter] " + msg); }

        static ulong Hash(ulong a, ulong b, ulong c, ulong d)
        {
            ulong h = a * 0x9E3779B97F4A7C15UL ^ (b + 0x632BE59BD9B4E019UL) * 0xC2B2AE3D27D4EB4FUL ^ (c * 0x165667B19E3779F9UL) ^ (d * 0xD6E8FEB86659FD93UL + (d << 40));
            h ^= h >> 31; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 29; return h;
        }
        static double Rnd(ref ulong s) { s += 0x9E3779B97F4A7C15UL; ulong z = s; z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL; z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL; z ^= z >> 31; return (z >> 11) * (1.0 / 9007199254740992.0); }
    }
}
