using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

internal sealed class CdAssetResolver
{
    private readonly Dictionary<string, string> files =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly string disc;

    internal CdAssetResolver(string disc)
    {
        this.disc = Path.GetFullPath(disc);
        Index("COMANCHE");
        Index("CMOBASE");
    }

    private void Index(string directory)
    {
        foreach (string path in Directory.EnumerateFiles(Path.Combine(disc, directory)))
        {
            string name = Path.GetFileName(path);
            if (!files.ContainsKey(name)) files.Add(name, path);
        }
    }

    internal IEnumerable<string> FileNames { get { return files.Keys; } }

    internal string Find(string name)
    {
        string path;
        return files.TryGetValue(name, out path) ? path : null;
    }

    internal string Require(string name)
    {
        // The explicit free-flight asset arguments can also point at an absolute file.
        string path = Path.IsPathRooted(name) ? name : Find(name);
        if (path == null) throw new FileNotFoundException("CD asset was not found: " + name, name);
        return path;
    }

    internal CdFlightOptions ReadFlightOptions()
    {
        string path = Find("COMANCHE.MNU");
        return new CdFlightOptions(path == null ? null : File.ReadAllBytes(path));
    }

    internal string[] MissingPreviewFiles(CdMission mission)
    {
        return new[] { mission.PaletteFile, mission.HeightFile, mission.ColorFile, mission.SkyFile, "MEDIUM.DTL" }
            .Concat(mission.Overlays.Select(overlay => overlay.Asset))
            .Concat(new[] { mission.PlayerSpriteAsset(1), mission.PlayerSpriteAsset(2), mission.ResourceFile(4) })
            .Concat(mission.GroundPlacements.SelectMany(placement => new[]
            {
                mission.WorldObjectAsset(placement), mission.TurretAsset(placement)
            }))
            .Where(name => name != null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(name => Find(name) == null)
            .ToArray();
    }

    internal string FindDebriefImage(CdMission mission, bool succeeded)
    {
        int imageIndex = succeeded ? 7 : 9;
        if (mission.Assets.Length <= imageIndex) return null;
        return Find(mission.ResourceFile(imageIndex));
    }

    internal DirectTerrainData LoadPreviewTerrain(CdMission mission)
    {
        string[] missing = MissingPreviewFiles(mission);
        if (missing.Length > 0)
            throw new FileNotFoundException("Missing CD files required by the flight preview: " + String.Join(", ", missing));
        var terrain = new DirectTerrainData(this, mission.HeightFile, mission.ColorFile, mission.SkyFile, mission.PaletteFile,
            mission.Setup.TerrainMode);
        foreach (var overlay in mission.Overlays)
        {
            var image = CdImage.ReadPanorama(Require(overlay.Asset));
            // F reads the SG dimensions in the opposite order from the panorama loader.
            var pixels = MissionPalette.IndexPixels(image, terrain.Palette, night: mission.Setup.TerrainMode == 1,
                water: terrain.HasWater);
            terrain.StampOverlay(image.Height, image.Width, pixels, overlay);
        }
        return terrain;
    }

    internal Rectangle[] OverlayBounds(CdTerrainOverlay[] overlays)
    {
        var bounds = new Rectangle[overlays.Length];
        var dimensions = new Dictionary<string, Size>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < overlays.Length; i++)
        {
            CdTerrainOverlay overlay = overlays[i];
            Size size;
            if (!dimensions.TryGetValue(overlay.Asset, out size))
            {
                var frames = CdSpriteLayout.Read(CdImage.ReadKrl(Require(overlay.Asset))).Frames;
                if (frames.Length != 1)
                    throw new InvalidDataException("Terrain overlay requires a single SG frame: " + overlay.Asset);
                size = new Size(frames[0].Height, frames[0].Width);
                dimensions.Add(overlay.Asset, size);
            }
            bounds[i] = new Rectangle(overlay.X, overlay.Y, size.Width, size.Height);
        }
        return bounds;
    }

    internal object Audit()
    {
        int records = 0, references = 0;
        int previewReady = 0, presentationReady = 0;
        int recordsWithBriefings = 0;
        int placements = 0, initializedActors = 0, largestMission = 0;
        var missing = new List<object>();
        var previewFailures = new List<object>();
        var presentationFailures = new List<object>();
        var sharedFlightAssetFailures = new List<object>();
        DirectTerrainData firstTerrain = null;
        var directives = new SortedDictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
        string[] catalogs = Directory.GetFiles(Path.Combine(disc, "CMOBASE"), "*.MIS");
        Array.Sort(catalogs, StringComparer.OrdinalIgnoreCase);
        foreach (string catalog in catalogs)
        {
            CdMission[] missions = CdMission.ReadCatalog(catalog);
            for (int record = 0; record < missions.Length; record++)
            {
                CdMission mission = missions[record];
                records++;
                placements += mission.Directives.Count(directive => directive.Placement != null &&
                    directive.Placement.Type != 0);
                if (mission.Briefing.Length > 0) recordsWithBriefings++;
                try
                {
                    var terrain = LoadPreviewTerrain(mission);
                    terrain.OverlayBounds(mission);
                    var flight = new DirectFlight(terrain, mission);
                    terrain.LoadWorldSprites(mission);
                    terrain.LoadGroundScenery(mission);
                    terrain.LoadPlayerSprites(mission);
                    if (terrain.LoadExplosionSprites(mission) == null)
                        throw new InvalidDataException("Missing mission explosion sprites.");
                    initializedActors += flight.GroundTargets.Length;
                    largestMission = Math.Max(largestMission, flight.GroundTargets.Length);
                    previewReady++;
                    if (firstTerrain == null) firstTerrain = terrain;
                    try
                    {
                        AuditPresentation(terrain, mission);
                        presentationReady++;
                    }
                    catch (Exception error)
                    {
                        if (!(error is IOException) && !(error is InvalidDataException) &&
                            !(error is UnauthorizedAccessException)) throw;
                        presentationFailures.Add(new { catalog = Path.GetFileName(catalog), record, reason = error.Message });
                    }
                }
                catch (Exception error)
                {
                    if (!(error is IOException) && !(error is InvalidDataException) &&
                        !(error is UnauthorizedAccessException)) throw;
                    previewFailures.Add(new { catalog = Path.GetFileName(catalog), record, reason = error.Message });
                }
                for (int i = 0; i < mission.Directives.Length; i++)
                {
                    CdMissionDirective directive = mission.Directives[i];
                    string opcode = directive.Placement == null ? directive.Opcode.ToUpperInvariant() : "placement";
                    List<object> occurrences;
                    if (!directives.TryGetValue(opcode, out occurrences))
                    {
                        occurrences = new List<object>();
                        directives.Add(opcode, occurrences);
                    }
                    occurrences.Add(new { catalog = Path.GetFileName(catalog), record, directive = i });
                }
                for (int i = 0; i < mission.Assets.Length; i++)
                {
                    references++;
                    CheckReference(mission.ResourceFile(i), catalog, record, "resource list", missing);
                }
                foreach (var overlay in mission.Overlays)
                {
                    references++;
                    CheckReference(overlay.Asset, catalog, record, "F", missing);
                }
            }
        }
        if (firstTerrain != null) AuditSharedFlightAssets(firstTerrain, sharedFlightAssetFailures);
        var spriteGroups = new List<object>();
        var invalidContainers = new List<object>();
        var trailingData = new List<object>();
        var names = new List<string>(files.Keys);
        names.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            if (!Path.GetExtension(name).Equals(".RLE", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                int trailingBytes;
                byte[] data = CdImage.ReadKrl(files[name], out trailingBytes);
                if (trailingBytes != 0) trailingData.Add(new { asset = name, trailingBytes });
                if (!CdSpriteLayout.IsSprite(data)) continue;
                var layout = CdSpriteLayout.Read(data);
                spriteGroups.Add(new { asset = name, frames = layout.Frames.Length, pixelEnd = layout.PixelEnd });
            }
            catch (InvalidDataException error)
            {
                invalidContainers.Add(new { asset = name, reason = error.Message });
            }
        }
        return new { records, references, found = references - missing.Count, missing, directives,
            previewReady, previewFailures, recordsWithBriefings, placements, initializedActors, largestMission,
            spriteGroups, trailingData, invalidContainers, presentationReady, presentationFailures,
            sharedFlightAssetsReady = firstTerrain != null && sharedFlightAssetFailures.Count == 0, sharedFlightAssetFailures };
    }

    private void AuditSharedFlightAssets(DirectTerrainData terrain, List<object> failures)
    {
        foreach (string detail in new[] { "LOW.DTL", "MEDIUM.DTL", "HIGH.DTL" })
            AuditSharedAsset(detail, () => terrain.BuildRenderData(detail), failures);
        foreach (CdCockpitView view in Enum.GetValues(typeof(CdCockpitView)))
            AuditSharedAsset("CONSOL" + (int)view + "S.DTA", () => terrain.ReadCockpit(view).Dispose(), failures);
        AuditSharedAsset("HUDS.RLE / CONS.RLE", () =>
        {
            Require("CONS.RLE");
            terrain.LoadHud(new Terrain(terrain.BuildRenderData(), terrain.SkyPalette, terrain.UsesMissionPalette));
        }, failures);
        AuditSharedAsset("BULL.RLE", () => { Require("BULL.RLE"); terrain.LoadCannonSprites(); }, failures);
        AuditSharedAsset("CHAF.RLE", () => { Require("CHAF.RLE"); terrain.LoadChaffSprites(); }, failures);
        foreach (string missile in new[] { "ROCK.RLE", "HELL.RLE", "STGR.RLE" })
            AuditSharedAsset(missile, () => { Require(missile); terrain.LoadMissileSprites(missile); }, failures);
        AuditSharedAsset("SND1.RLE", () =>
        {
            terrain.ReadEngineWave(true);
            foreach (var sound in terrain.LoadWeaponSounds()) sound.Dispose();
        }, failures);
        AuditSharedAsset("SPEAK0.RLE", () => terrain.ReadMissileWarningWave(), failures);
    }

    private static void AuditSharedAsset(string asset, Action decode, List<object> failures)
    {
        try { decode(); }
        catch (Exception error)
        {
            if (!(error is IOException) && !(error is InvalidDataException) &&
                !(error is UnauthorizedAccessException)) throw;
            failures.Add(new { asset, reason = error.Message });
        }
    }
    private static void AuditPresentation(DirectTerrainData terrain, CdMission mission)
    {
        foreach (bool? outcome in new bool?[] { null, true, false })
        {
            using (var music = terrain.ReadMusic(mission, outcome))
                if (music == null) throw new InvalidDataException("Missing mission or debrief music.");
            if (outcome.HasValue)
                using (var image = terrain.ReadCdDebrief(mission, new CdFlightDebrief(), outcome.Value, false, false))
                    if (image == null) throw new InvalidDataException("Could not compose the CD debrief.");
        }
        foreach (var sound in terrain.LoadRadioSounds(mission)) sound.Dispose();
    }

    private void CheckReference(string name, string catalog, int record, string source, List<object> missing)
    {
        if (Find(name) != null) return;
        string alternative = Path.ChangeExtension(name, ".DTA");
        missing.Add(new {
            catalog = Path.GetFileName(catalog),
            record,
            source,
            asset = name,
            sameStemDta = Find(alternative) != null ? alternative : null
        });
    }
}

internal sealed class CdFlightOptions
{
    private readonly byte[] menu;

    internal CdFlightOptions(byte[] menu) { this.menu = menu != null && menu.Length == 43 ? menu : null; }

    internal string TerrainDetail
    {
        get
        {
            if (menu == null) return "Medium";
            return menu[24] == '0' ? "High" : menu[24] == '2' ? "Low" : "Medium";
        }
    }

    internal bool Clouds { get { return Enabled(28); } }
    internal int MusicGain { get { return menu != null && menu[26] == '1' ? 100 : 250; } }
    internal bool Haze { get { return Enabled(30); } }
    internal bool WaterReflections { get { return Enabled(31); } }
    internal bool Horizon { get { return Enabled(32); } }
    internal bool Instruments { get { return Enabled(33); } }
    internal bool Compass { get { return Enabled(34); } }
    internal bool MissileCamera { get { return Enabled(35); } }
    internal bool MixRotor { get { return Enabled(36); } }
    internal bool AltitudeStabilizer { get { return Enabled(37); } }
    internal bool StealthMode { get { return Enabled(38); } }
    internal bool AutoChaff { get { return Enabled(39, false); } }
    internal bool AutoFlares { get { return Enabled(40, false); } }
    internal bool AlternateKeyboard { get { return Enabled(41, false); } }

    private bool Enabled(int offset, bool fallback = true)
    {
        if (menu == null) return fallback;
        if (menu[offset] == '}') return true;
        if (menu[offset] == '{') return false;
        return fallback;
    }
}
