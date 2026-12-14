using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class DirectTerrainData
{
    internal const int Grid = 1024;
    internal const int CellCount = Grid * Grid;
    internal const int SkySize = 512 * 150;
    internal readonly byte[] Heights, Colors, Palette, Sky, SkyPalette;
    internal readonly bool UsesMissionPalette;
    private readonly byte[] waterColorIndices;
    private readonly byte[] modernWaterIndices;
    private readonly bool night;
    private readonly CdAssetResolver assets;
    private readonly Lazy<CdSpriteScale> spriteScale;
    private readonly Lazy<CdTargetTables> targetTables;

    internal DirectTerrainData(string disc, string heightFile = "D1.DTA", string colorFile = "C1.DTA",
        string skyFile = "SKY2.RLE", string paletteFile = null)
        : this(new CdAssetResolver(disc), heightFile, colorFile, skyFile, paletteFile)
    {
    }

    internal DirectTerrainData(CdAssetResolver assets, string heightFile, string colorFile,
        string skyFile, string paletteFile, int terrainMode = 0)
    {
        this.assets = assets;
        spriteScale = new Lazy<CdSpriteScale>(() => CdSpriteScale.Read(assets.Find("COMANCHE.EXE")));
        targetTables = new Lazy<CdTargetTables>(() => CdTargetTables.Read(assets.Find("COMANCHE.EXE")));
        var height = CdImage.ReadDta(assets.Require(heightFile));
        var color = CdImage.ReadDta(assets.Require(colorFile));
        var sky = CdImage.ReadPanorama(assets.Require(skyFile));
        if (color.Width != Grid || color.Height != Grid)
            throw new InvalidDataException("The native terrain renderer requires a 1024 × 1024 color map.");
        if (sky.Width != 512 || sky.Height != 150)
            throw new InvalidDataException("The native terrain renderer requires a 512 × 150 panorama.");
        UsesMissionPalette = paletteFile != null;
        Heights = ExpandHeightMap(height);
        Palette = paletteFile == null ? color.Palette : CdImage.ReadDta(assets.Require(paletteFile)).Palette;
        if (colorFile.Length > 2 && (Char.ToUpperInvariant(colorFile[2]) == 'W' ||
            (colorFile.Length > 3 && Char.ToUpperInvariant(colorFile[3]) == 'W')))
            waterColorIndices = color.Pixels;
        else
            modernWaterIndices = BuildModernWaterMask(Heights, color);
        night = terrainMode == 1;
        Colors = paletteFile == null ? color.Pixels : MissionPalette.IndexPixels(color, Palette,
            night: night, water: HasWater, preserveWaterIndices: true);
        Sky = paletteFile == null ? sky.Pixels : MissionPalette.IndexPixels(sky, Palette, night: night, water: HasWater);
        SkyPalette = paletteFile == null ? sky.Palette : Palette;
    }

    internal Rectangle[] OverlayBounds(CdMission mission) { return assets.OverlayBounds(mission.Overlays); }

    internal void StampOverlay(int width, int height, byte[] pixels, CdTerrainOverlay overlay)
    {
        int start = overlay.Y * Grid + overlay.X;
        byte heightValue = 255;
        for (int row = 0; row < height; row++)
        {
            int offset = start + row * Grid;
            int columns = Math.Min(width, CellCount * 2 - offset);
            if (columns <= 0) break;
            for (int column = 0; column < columns; column++)
            {
                byte color = pixels[row * width + column];
                if (color == 0) continue;
                int index = offset + column;
                if (index < CellCount)
                {
                    if (heightValue == 255)
                        heightValue = unchecked((byte)(Heights[index] + overlay.Extra.GetValueOrDefault()));
                    Colors[index] = color;
                    if (waterColorIndices != null) waterColorIndices[index] = color;
                    if (modernWaterIndices != null) modernWaterIndices[index] = 0;
                    Heights[index] = heightValue;
                }
                else
                {
                    // DOS allocates the color map immediately after the height map.
                    int colorIndex = index - CellCount;
                    if (heightValue == 255)
                        heightValue = unchecked((byte)(Colors[colorIndex] + overlay.Extra.GetValueOrDefault()));
                    Colors[colorIndex] = heightValue;
                    if (waterColorIndices != null) waterColorIndices[colorIndex] = heightValue;
                }
            }
        }
    }
    internal CdWorldSprites LoadWorldSprites(CdMission mission)
    {
        var points = mission.FuelPlacements;
        string path = assets.Find("FUEL.RLE");
        return points.Length == 0 || path == null ? null : new CdWorldSprites(path, Palette,
            Array.ConvertAll(points, placement => new Point(placement.X, placement.Y)),
            spriteScale.Value, night: night, water: HasWater);
    }

    internal CdWorldSprites[] LoadGroundScenery(CdMission mission)
    {
        return LoadGroundLayers(mission, false).Concat(LoadGroundLayers(mission, true)).ToArray();
    }

    internal CdWorldSprites[] LoadPlayerSprites(CdMission mission)
    {
        var groups = new System.Collections.Generic.List<CdWorldSprites>();
        for (int operand = 1; operand <= 2; operand++)
        {
            string asset = mission.PlayerSpriteAsset(operand);
            string path = asset == null ? null : assets.Find(asset);
            if (path == null) continue;
            groups.Add(new CdWorldSprites(path, Palette, new[] { Point.Empty }, spriteScale.Value,
                bearingTable: targetTables.Value, headings: new[] { 0 }, turret: operand == 2, night: night, water: HasWater));
        }
        return groups.ToArray();
    }

    private System.Collections.Generic.IEnumerable<CdWorldSprites> LoadGroundLayers(CdMission mission, bool turret)
    {
        return mission.GroundPlacements.Select((placement, index) => new { Placement = placement, Index = index })
            .GroupBy(item => turret ? mission.TurretAsset(item.Placement) : mission.WorldObjectAsset(item.Placement),
                StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Key != null && !group.Key.Equals("FUEL.RLE", StringComparison.OrdinalIgnoreCase))
            .Select(group => new { Path = assets.Find(group.Key), Items = group.ToArray() })
            .Where(group => group.Path != null)
            .Select(group => new CdWorldSprites(group.Path, Palette,
                Array.ConvertAll(group.Items, item => new Point(item.Placement.X, item.Placement.Y)),
                spriteScale.Value, bearingTable: targetTables.Value,
                headings: Array.ConvertAll(group.Items, item => item.Placement.Heading & 255),
                targetIndices: Array.ConvertAll(group.Items, item => item.Index), turret: turret, night: night, water: HasWater));
    }

    internal CdWorldSprites LoadCannonSprites()
    {
        string path = assets.Find("BULL.RLE");
        return path == null ? null : new CdWorldSprites(path, Palette, new Point[0],
            spriteScale.Value, false, water: HasWater);
    }

    internal CdWorldSprites LoadChaffSprites()
    {
        string path = assets.Find("CHAF.RLE");
        return path == null ? null : new CdWorldSprites(path, Palette, new Point[0], spriteScale.Value, false, night: night, water: HasWater);
    }

    internal CdWorldSprites LoadMissileSprites(string asset)
    {
        string path = assets.Find(asset);
        return path == null ? null : new CdWorldSprites(path, Palette, new Point[0], spriteScale.Value,
            bearingTable: targetTables.Value, night: night, water: HasWater);
    }

    internal CdWorldSprites LoadExplosionSprites(CdMission mission)
    {
        if (mission.Assets.Length < 5) return null;
        string path = assets.Find(CdMission.AssetName(mission.Assets[4]));
        return path == null ? null : new CdWorldSprites(path, Palette,
            Array.ConvertAll(mission.GroundPlacements, placement => new Point(placement.X, placement.Y)),
            spriteScale.Value, false, water: HasWater);
    }
    internal byte[] ReadHudSheet() { return CdImage.ReadKrl(assets.Require("HUDS.RLE")); }
    internal byte[] ReadEngineWave(bool rawSamples = false)
    {
        return CdSoundBank.ReadWave(assets.Require("SND1.RLE"), 2, rawSamples);
    }
    internal byte[] ReadMissileWarningWave() { return CdSoundBank.ReadWave(assets.Require("SPEAK0.RLE"), 1); }
    internal CdMusicSequence ReadMusicSequence(CdMission mission, bool? outcome)
    {
        int index = outcome == null ? 6 : outcome.Value ? 8 : 10;
        if (mission == null || index >= mission.Assets.Length) return null;
        string path = assets.Find(CdMission.AssetName(mission.Assets[index]));
        return path == null ? null : CdMusicSequence.Read(path, assets.Find("COMANCHE.EXE"),
            ReadFlightOptions().MusicGain);
    }
    internal CdMidiPlayback ReadMusic(CdMission mission, bool? outcome)
    {
        var seq = ReadMusicSequence(mission, outcome);
        return seq == null ? null : new CdMidiPlayback(seq);
    }
    internal CdOneShotSound[] LoadWeaponSounds()
    {
        string bank = assets.Require("SND1.RLE");
        int[] samples = { 7, 4, 1, 5, 2, 6 };
        var sounds = Array.ConvertAll(samples, index => new CdOneShotSound(CdSoundBank.ReadWave(bank, index - 1)));
        return sounds.Concat(new[] { new CdOneShotSound(CdSoundBank.ReadWave(bank, 3, playbackIncrement: 0x20000)) }).ToArray();
    }

    internal CdOneShotSound[] LoadRadioSounds(CdMission mission)
    {
        string path = assets.Require(CdMission.AssetName(mission.Assets[5]));
        int[] samples = { 2, 3, 5, 6, 7, 1, 11, 9, 10, 12 };
        var sounds = Array.ConvertAll(samples, index => new CdOneShotSound(CdSoundBank.ReadWave(path, index - 1)));
        // Artillery acknowledges the request with sample 1 from the shared speech bank.
        return sounds.Concat(new[]
        {
            new CdOneShotSound(CdSoundBank.ReadWave(assets.Require("SPEAK0.RLE"), 0)),
            new CdOneShotSound(ReadMissileWarningWave()),
            new CdOneShotSound(CdSoundBank.ReadWave(path, 7)),
            new CdOneShotSound(CdSoundBank.ReadWave(path, 3)),
            new CdOneShotSound(CdSoundBank.ReadWave(path, 12)),
            new CdOneShotSound(CdSoundBank.ReadWave(path, 14)),
            new CdOneShotSound(CdSoundBank.ReadWave(path, 13))
        }).ToArray();
    }
    internal Bitmap ReadDebriefImage(CdMission mission, bool succeeded)
    {
        string path = assets.FindDebriefImage(mission, succeeded);
        return path == null ? null : CdImage.ReadDta(path).ToBitmap(-1);
    }
    internal Bitmap ReadCdDebrief(CdMission mission, CdFlightDebrief result, bool succeeded, bool aircraftLost, bool fuelExhausted)
    {
        string path = assets.FindDebriefImage(mission, succeeded);
        if (path == null) return null;
        var text = CdDebriefText.Read(assets.Find("COMANCHE.EXE"));
        if (text == null) return null;
        var image = CdImage.ReadDta(path);
        if (image.Width != 328 || image.Height != 240) return null;
        text.Draw(image, result, succeeded, aircraftLost, fuelExhausted);
        return image.ToBitmap(-1);
    }
    internal Bitmap ReadCockpit(CdCockpitView view)
    {
        return CdImage.ReadDta(assets.Require("CONSOL" + (int)view + "S.DTA")).ToBitmap(255);
    }
    internal bool HasCockpit(CdCockpitView view)
    {
        return assets.Find("CONSOL" + (int)view + "S.DTA") != null;
    }
    internal CdWindGust ReadWindGust() { return CdWindGust.Read(assets.Find("COMANCHE.EXE")); }
    internal int ReadInitialRandomState()
    {
        return CdWindGust.ReadInitialRandomState(assets.Find("COMANCHE.EXE"));
    }
    internal CdTargetTables ReadTargetTables() { return targetTables.Value; }

    internal void LoadHud(Terrain terrain)
    {
        byte[] symbols = ReadHudSheet();
        string path = assets.Find("CONS.RLE");
        if (path == null)
        {
            terrain.LoadHudSprites(symbols);
            return;
        }
        byte[] controls = CdImage.ReadKrl(path);
        var layout = CdSpriteLayout.Read(controls);
        terrain.LoadHudSprites(symbols, controls, CdImage.ReadPalette(controls, layout.PixelEnd, false));
    }

    private static byte[] ExpandHeightMap(CdImage height)
    {
        if (height.Width == Grid && height.Height == Grid) return height.Pixels;
        const int half = Grid / 2;
        if (height.Width != half || height.Height != half)
            throw new InvalidDataException("The native terrain renderer accepts 512 or 1024 square height maps.");
        var expanded = new byte[CellCount];
        for (int y = 0; y < half; y++)
        {
            int row = y * 2 * Grid;
            for (int x = 0; x < half; x++)
            {
                int left = height.Pixels[y * half + x];
                int right = height.Pixels[y * half + (x + 1) % half];
                expanded[row + x * 2] = (byte)left;
                expanded[row + x * 2 + 1] = AverageHeightByte(left, right);
            }
        }
        for (int y = 1; y < Grid; y += 2)
            for (int x = 0; x < Grid; x++)
                expanded[y * Grid + x] = AverageHeightByte(expanded[(y - 1) * Grid + x], expanded[((y + 1) % Grid) * Grid + x]);
        return expanded;
    }

    private static byte AverageHeightByte(int first, int second)
    {
        // The CD interpolator adds in an eight-bit register before halving.
        return (byte)(((first + second) & 255) >> 1);
    }

    internal int HeightAt(double x, double y)
    {
        return Heights[(((int)Math.Floor(y)) & 1023) * Grid + (((int)Math.Floor(x)) & 1023)];
    }

    internal bool IsWaterCell(uint x, uint y)
    {
        return WaterColorIndex((int)(y * Grid + x)) >= 0xfb;
    }

    internal bool HasWater { get { return waterColorIndices != null; } }
    internal byte WaterColorIndex(int index) { return waterColorIndices == null ? (byte)0 : waterColorIndices[index]; }
    internal bool HasModernWater { get { return modernWaterIndices != null; } }
    internal byte ModernWaterIndex(int index) { return modernWaterIndices == null ? (byte)0 : modernWaterIndices[index]; }

    private static byte[] BuildModernWaterMask(byte[] heights, CdImage color)
    {
        // Classic non-W maps paint rivers/lakes at sea level (height 0) with cool blue/teal colors.
        var isWaterPalette = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            int r = color.Palette[i * 3], g = color.Palette[i * 3 + 1], b = color.Palette[i * 3 + 2];
            if (b - r >= 8 && b >= g - 2)
                isWaterPalette[i] = (byte)(0xfb + Math.Min(3, (r + g + b) / 28));
        }
        byte[] mask = null;
        byte[] src = color.Pixels;
        for (int i = 0; i < CellCount; i++)
        {
            if (heights[i] != 0) continue;
            byte shade = isWaterPalette[src[i]];
            if (shade == 0) continue;
            if (mask == null) mask = new byte[CellCount];
            mask[i] = shade;
        }
        return mask;
    }
    internal CdFlightOptions ReadFlightOptions() { return assets.ReadFlightOptions(); }

    internal byte[] BuildRenderData(string detailAsset = "MEDIUM.DTL")
    {
        uint[] distances;
        return BuildRenderData(detailAsset, out distances);
    }

    internal byte[] BuildRenderData(string detailAsset, out uint[] distances)
    {
        float[] slopes, biases;
        return BuildRenderData(detailAsset, out distances, out slopes, out biases);
    }

    internal byte[] ReadDetailBytes(string detailAsset)
    {
        return File.ReadAllBytes(assets.Require(detailAsset));
    }

    internal byte[] BuildRenderData(string detailAsset, out uint[] distances, out float[] slopes, out float[] biases)
    {
        const int tableEntries = 250, tableBytes = tableEntries * sizeof(uint), rowSize = 264;
        const uint projectionScale = 0x03000000;
        byte[] detail = File.ReadAllBytes(assets.Require(detailAsset));
        if (detail.Length != sizeof(uint) + 5 * tableBytes)
            throw new InvalidDataException("Invalid CD terrain detail table size: " + detailAsset);
        int slices = BitConverter.ToInt32(detail, 0);
        if (slices < 1 || slices > tableEntries)
            throw new InvalidDataException("Invalid CD terrain slice count: " + detailAsset);
        int end = 2 * CellCount + Palette.Length + Sky.Length;
        byte[] data = new byte[end + slices * rowSize + 512];
        distances = new uint[slices];
        slopes = new float[slices];
        biases = new float[slices];
        Buffer.BlockCopy(Heights, 0, data, 0, CellCount);
        Buffer.BlockCopy(Colors, 0, data, CellCount, CellCount);
        Buffer.BlockCopy(Palette, 0, data, 2 * CellCount, Palette.Length);
        Buffer.BlockCopy(Sky, 0, data, 2 * CellCount + Palette.Length, Sky.Length);
        for (int slice = 0; slice < slices; slice++)
        {
            int row = end + slice * rowSize;
            int entry = sizeof(uint) + slice * sizeof(uint);
            distances[slice] = BitConverter.ToUInt32(detail, entry + 4 * tableBytes);
            Buffer.BlockCopy(detail, entry + tableBytes, data, row, sizeof(uint));
            Buffer.BlockCopy(detail, entry, data, row + sizeof(uint), sizeof(uint));
            uint heightMultiplier = BitConverter.ToUInt32(detail, entry + 2 * tableBytes);
            int heightBias = BitConverter.ToInt32(detail, entry + 3 * tableBytes);
            int slope = (int)(((ulong)heightMultiplier * projectionScale) >> 32);
            slopes[slice] = slope / 65536f;
            biases[slice] = heightBias / 256f;
            for (int height = 0; height < 256; height++)
            {
                long projected = heightBias + (((long)(height - 128) * slope) >> 8);
                data[row + 8 + height] = (byte)(Math.Max(0L, Math.Min(0xff00L, projected)) >> 8);
            }
        }
        if (UsesMissionPalette)
            MissionPalette.BuildFog(Palette, data, end + slices * rowSize, HasWater);
        return data;
    }
}

internal static class MissionPalette
{
    // Measured six-bit component transfer values for the color distance calculation.
    private static readonly int[] Intensity = {
        0, 1, 2, 4, 5, 7, 8, 10, 12, 13, 15, 17, 19, 21, 23, 25,
        27, 29, 31, 33, 35, 37, 40, 42, 44, 46, 49, 51, 54, 56, 58, 61,
        63, 66, 68, 71, 73, 76, 78, 80, 83, 85, 87, 90, 92, 94, 96, 98,
        100, 102, 104, 106, 108, 110, 112, 114, 116, 118, 119, 121, 123, 124, 126, 127
    };

    internal static byte[] IndexPixels(CdImage image, byte[] palette, bool night = false, bool water = false,
        bool preserveWaterIndices = false)
    {
        byte[] map = IndexMap(image.Palette, palette, night, water, preserveWaterIndices);
        var pixels = new byte[image.Pixels.Length];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = map[image.Pixels[i]];
        return pixels;
    }

    internal static byte[] IndexMap(byte[] sourcePalette, byte[] palette, bool night = false, bool water = false,
        bool preserveWaterIndices = false)
    {
        var map = new byte[256];
        map[255] = 255;
        int lastTarget = water ? 250 : 254;
        int lastSource = water ? (preserveWaterIndices ? 250 : 255) : 254;
        if (water && preserveWaterIndices)
            for (int source = 251; source <= 255; source++) map[source] = (byte)source;
        for (int source = 1; source <= lastSource; source++)
        {
            int offset = source * 3;
            int red = sourcePalette[offset], green = sourcePalette[offset + 1], blue = sourcePalette[offset + 2];
            if (night)
            {
                int intensity = (2 * red + 5 * green + blue) >> 3;
                red = intensity >> 2;
                green = Math.Min(63, intensity + 10);
                blue = (blue + intensity) >> 1;
            }
            map[source] = Nearest(palette, red, green, blue, lastTarget);
        }
        return map;
    }

    internal static byte Nearest(byte[] palette, int r, int g, int b, int last, int first = 1)
    {
        int lowest = Int32.MaxValue;
        byte closest = (byte)first;
        for (int index = first; index <= last; index++)
        {
            int target = index * 3;
            int red = (Intensity[r] - Intensity[palette[target]]) * 30;
            int green = (Intensity[g] - Intensity[palette[target + 1]]) * 55;
            int blue = (b - palette[target + 2]) * 30;
            int distance = red * red + green * green + blue * blue;
            if (distance >= lowest) continue;
            lowest = distance;
            closest = (byte)index;
            if (distance == 0) break;
        }
        return closest;
    }

    internal static void BuildFog(byte[] palette, byte[] data, int offset, bool water = false)
    {
        const int fogColor = 255 * 3;
        int lastColor = water ? 0xfa : 0xff;
        for (int bank = 0; bank < 2; bank++)
        {
            int weight = bank == 0 ? 3 : 1;
            for (int i = 0; i < lastColor; i++)
            {
                int source = i * 3;
                int red = (palette[source] * weight + palette[fogColor] + weight) / (weight + 1);
                int green = (palette[source + 1] * weight + palette[fogColor + 1] + weight) / (weight + 1);
                int blue = (palette[source + 2] * weight + palette[fogColor + 2] + weight) / (weight + 1);
                data[offset + i] = Nearest(palette, red, green, blue, lastColor);
            }
            for (int i = lastColor; i < 256; i++) data[offset + i] = (byte)i;
            offset += 256;
        }
    }
}

internal sealed class CdWorldSprites
{
    internal const int LookupLength = 50;
    internal readonly Point[] Positions;
    internal readonly int[] Headings;
    internal readonly int[] TargetIndices;
    internal readonly bool Turret;
    internal readonly CdSpriteFrame[] Frames;
    internal readonly byte[] Pixels;
    private readonly byte[] lookup = new byte[LookupLength];
    private readonly CdSpriteScale scaleTable;
    private readonly CdTargetTables bearingTable;
    private readonly CdScaledSprite[,] scaledFrames;

    internal CdWorldSprites(string path, byte[] palette, Point[] positions, CdSpriteScale scaleTable,
        bool usesFrameLookup = true, CdTargetTables bearingTable = null, int[] headings = null, int[] targetIndices = null,
        bool turret = false, bool night = false, bool water = false)
    {
        byte[] data = CdImage.ReadKrl(path);
        var layout = CdSpriteLayout.Read(data);
        Frames = layout.Frames;
        this.scaleTable = scaleTable;
        this.bearingTable = bearingTable;
        if (scaleTable != null) scaledFrames = new CdScaledSprite[Frames.Length, CdSpriteScale.ScaleCount];
        Positions = positions;
        Headings = headings;
        TargetIndices = targetIndices;
        Turret = turret;
        var map = MissionPalette.IndexMap(CdImage.ReadPalette(data, layout.PixelEnd, false), palette, night: night, water: water);
        const int paletteAndSeparator = 770;
        int lookupStart = layout.PixelEnd + paletteAndSeparator;
        if (usesFrameLookup)
        {
            if (data.Length - lookupStart < lookup.Length)
                throw new InvalidDataException(Path.GetFileName(path) + " is missing its frame lookup.");
            Buffer.BlockCopy(data, lookupStart, lookup, 0, lookup.Length);
        }
        Pixels = new byte[layout.PixelEnd];
        foreach (var frame in Frames)
        {
            int end = frame.Offset + frame.Width * frame.Height;
            for (int i = frame.Offset; i < end; i++) Pixels[i] = map[data[i]];
        }
    }

    internal CdSpriteFrame FrameForRow(int row)
    {
        return Frames[FrameIndexForRow(lookup, 0, row, Frames.Length)];
    }

    internal CdSpriteFrame DirectionalFrame(int row, int west, int north, int heading, out bool mirrored, int sectorBias = 4, int sectorOffset = 0)
    {
        int bearing = bearingTable == null
            ? (int)Math.Round(Math.Atan2(-west, north) * (128 / Math.PI)) & 255
            : bearingTable.Bearing(west, north);
        int sector = ((~bearing + heading + sectorBias) & 255) >> 3;
        int selector = (lookup[((sector + sectorOffset) & 31) + 2] + lookup[0x22 + (row >> 4)]) & 255;
        mirrored = (selector & 128) != 0;
        return Frames[Math.Max(0, Math.Min(Frames.Length - 1, (selector & 127) - 1))];
    }

    internal CdScaledSprite ScaleFrame(CdSpriteFrame frame, int scale)
    {
        if (scaleTable == null) return null;
        int frameIndex = Array.IndexOf(Frames, frame);
        CdScaledSprite scaled = scaledFrames[frameIndex, scale];
        if (scaled == null)
        {
            scaled = new CdScaledSprite(scaleTable.Samples(scale, frame.Width), scaleTable.Samples(scale, frame.Height),
                scaleTable.ScaledPivot(scale, frame.PivotX), ScaleVerticalPivot(scale, unchecked((sbyte)frame.PivotY)));
            scaledFrames[frameIndex, scale] = scaled;
        }
        return scaled;
    }

    internal int ScaleVerticalPivot(int scale, int pivot)
    {
        return scaleTable.ScaledPivot(scale, pivot);
    }

    internal static int FrameIndexForRow(byte[] table, int start, int row, int frameCount)
    {
        return Math.Max(0, Math.Min(frameCount - 1, table[start + 2] + table[start + 0x22 + (row >> 4)] - 1));
    }

    internal static int FuelElevation(int terrainHeight)
    {
        // The CD placement routine doubles the terrain byte and adds the sprite anchor offset.
        return Math.Min(255, ((terrainHeight << 1) & 255) + 9);
    }
}

internal sealed class CdScaledSprite
{
    internal readonly int[] X, Y;
    internal readonly int PivotX, PivotY;

    internal CdScaledSprite(int[] x, int[] y, int pivotX, int pivotY)
    {
        X = x;
        Y = y;
        PivotX = pivotX;
        PivotY = pivotY;
    }
}

internal sealed class CdWindGust
{
    private const int SeedOffset = 0x1c254;
    internal const int DefaultInitialRandomState = 0x12345678;
    private const int PhaseOffset = 0x29854;
    private const int ProfileOffset = 0x29858;
    private const int ProfileLength = 156;
    private readonly byte[] profile = new byte[ProfileLength];
    private int random, phase;
    internal readonly int InitialRandomState;

    private CdWindGust(byte[] image)
    {
        random = InitialRandomState = BitConverter.ToInt32(image, SeedOffset);
        phase = BitConverter.ToInt32(image, PhaseOffset);
        Buffer.BlockCopy(image, ProfileOffset, profile, 0, profile.Length);
    }

    internal static CdWindGust Read(string executable)
    {
        byte[] image = CdExecutableData.ReadPrefix(executable, ProfileOffset + ProfileLength);
        return image == null ? null : new CdWindGust(image);
    }

    internal static int ReadInitialRandomState(string executable)
    {
        byte[] image = CdExecutableData.ReadPrefix(executable, SeedOffset + sizeof(int));
        return image == null ? DefaultInitialRandomState : BitConverter.ToInt32(image, SeedOffset);
    }

    internal int NextSample()
    {
        random = AdvanceRandom(random);
        return Sample(random);
    }

    internal int Sample(int state)
    {
        phase += state & 3;
        if ((phase >> 2) >= profile.Length) phase = 0;
        return unchecked((sbyte)profile[phase >> 2]);
    }

    internal static int AdvanceRandom(int seed, int feedback = unchecked((int)0xbc9abb09))
    {
        int shifted = unchecked(-seed) >> 1;
        return shifted < 0 ? shifted ^ feedback : shifted;
    }
}

internal sealed class CdWeather
{
    private struct Particle
    {
        internal int X, Y, Fall, DepthDivisor, DepthLayer;
        internal bool Drawn;
    }

    private static readonly byte[] NearDepth = { 3, 3, 3, 3, 3, 2, 2, 2 };
    private static readonly byte[] NearFall = { 5, 5, 5, 5, 5, 4, 4, 3 };
    private static readonly byte[] FarDepth = { 8, 7, 6, 5, 4, 3, 3, 3 };
    private static readonly byte[] FarFall = { 12, 11, 9, 7, 6, 5, 5, 5 };
    private static readonly byte[] FrontDepth = { 14, 12, 10, 9 };
    private static readonly byte[] FrontFall = { 19, 18, 15, 12 };
    private readonly CdWeatherWindow[] windows;
    private readonly Particle[] particles = new Particle[96 + 128 + 64];
    private readonly byte[] palette;
    private readonly int[] rgbPalette = new int[256];
    private readonly Dictionary<int, int> paletteIndex = new Dictionary<int, int>();
    private readonly int[] snowBlend = new int[256], rainBlend = new int[256];
    private readonly int snowColor;
    private readonly int[] snowTint, rainTint;
    private readonly int lastColor;
    private readonly sbyte[] windDrift = new sbyte[13];
    private int foregroundWindDrift;
    private bool rain, active;
    internal float Storm { get; private set; }
    internal bool Snowing { get { return !rain; } }
    internal int ProjectionLayers { get; set; }

    internal CdWeather(CdWeatherWindow[] windows, byte[] palette, bool water)
    {
        this.windows = windows;
        this.palette = palette;
        lastColor = water ? 0xfa : 0xff;
        snowTint = new[] { 63, 63, 63 };
        rainTint = new[] { 16, 32, 48 };
        foreach (var window in windows)
        {
            if (window.Tint == null) continue;
            if (window.Rain) rainTint = window.Tint;
            else snowTint = window.Tint;
        }
        for (int i = 0; i < rgbPalette.Length; i++)
        {
            int source = i * 3;
            int color = Color.FromArgb((palette[source] * 255 + 31) / 63,
                (palette[source + 1] * 255 + 31) / 63, (palette[source + 2] * 255 + 31) / 63).ToArgb();
            rgbPalette[i] = color;
            if (!paletteIndex.ContainsKey(color)) paletteIndex.Add(color, i);
        }
        snowColor = rgbPalette[MissionPalette.Nearest(palette, Math.Min(63, snowTint[0]),
            Math.Min(63, snowTint[1]), Math.Min(63, snowTint[2]), lastColor)];
        for (int i = 0; i < rgbPalette.Length; i++)
        {
            int source = i * 3;
            snowBlend[i] = i >= lastColor ? rgbPalette[i] :
                Tint(palette[source], palette[source + 1], palette[source + 2], snowTint);
            rainBlend[i] = i >= lastColor ? rgbPalette[i] :
                Tint(palette[source], palette[source + 1], palette[source + 2], rainTint);
        }
    }

    private int Tint(int red, int green, int blue, int[] tint)
    {
        return rgbPalette[MissionPalette.Nearest(palette, (red + Math.Min(63, tint[0]) + 1) >> 1,
            (green + Math.Min(63, tint[1]) + 1) >> 1, (blue + Math.Min(63, tint[2]) + 1) >> 1, lastColor)];
    }

    private int BlendPrecipitation(int color)
    {
        int index;
        if (paletteIndex.TryGetValue(color, out index)) return (rain ? rainBlend : snowBlend)[index];
        var rgb = Color.FromArgb(color);
        return Tint((rgb.R * 63 + 127) / 255, (rgb.G * 63 + 127) / 255, (rgb.B * 63 + 127) / 255,
            rain ? rainTint : snowTint);
    }

    internal bool UpdateBackground(int tick, int yaw, ref int random)
    {
        active = false;
        foreach (var window in windows)
        {
            if (tick < window.Start || tick > window.End) continue;
            active = true;
            rain = window.Rain;
        }
        // Fade lighting and visibility on simulation ticks. Particle timing stays native.
        if (tick == 0) Storm = active ? 1f : 0f;
        else Storm = active ? Math.Min(1f, Storm + 1f/45f) : Math.Max(0f, Storm - 1f/75f);
        return UpdateLayer(0, 224, yaw, ref random);
    }

    internal bool UpdateForeground(int yaw, int lateral, ref int random)
    {
        return UpdateLayer(224, particles.Length, yaw + (lateral >> 20), ref random);
    }

    internal void SetWind(int wind)
    {
        foregroundWindDrift = unchecked((sbyte)(wind * 3)) >> 1;
        for (int i = 1; i < windDrift.Length; i++)
        {
            int drift;
            if (i <= 3) drift = foregroundWindDrift >> 2;
            else if (i <= 6) drift = wind >> 1;
            else if (i <= 9) drift = foregroundWindDrift >> 1;
            else drift = wind;
            windDrift[i] = unchecked((sbyte)drift);
        }
    }

    private bool UpdateLayer(int start, int end, int driftInput, ref int random)
    {
        bool changed = false;
        for (int i = start; i < end; i++)
        {
            bool foreground = i >= 224;
            var particle = particles[i];
            bool wasDrawn = particle.Drawn;
            particle.Drawn = false;
            if (particle.Fall > 0)
            {
                int drift = NextWeatherBit(ref random) - NextWeatherBit(ref random);
                int wind = foreground ? foregroundWindDrift
                    : particle.Fall < windDrift.Length ? windDrift[particle.Fall] : 0;
                int nextY = particle.Y - particle.Fall - NextWeatherBit(ref random);
                if (nextY >= 0)
                {
                    particle.X = (particle.X - driftInput - drift + wind) & 255;
                    particle.Y = nextY;
                    particle.Drawn = true;
                }
                // DOS keeps the expired slot during dry weather and still consumes its drift bits.
                else if (active) particle.Fall = 0;
            }
            if (particle.Fall == 0 && active)
            {
                changed = true;
                int feedback = unchecked((int)(foreground ? 0xbc9abb01u : 0xbc9abb09u));
                random = CdWindGust.AdvanceRandom(random, feedback);
                particle.X = random & 255;
                particle.Y = 255;
                int kind = (random >> 8) & (foreground ? 3 : 7);
                byte[] fall = foreground ? FrontFall : i < 96 ? NearFall : FarFall;
                byte[] depths = foreground ? FrontDepth : i < 96 ? NearDepth : FarDepth;
                particle.Fall = fall[kind] + (random & 1);
                particle.DepthDivisor = depths[kind];
                particle.DepthLayer = ProjectionLayers > 0 ? ProjectionLayers / particle.DepthDivisor : -1;
            }
            changed |= wasDrawn || particle.Drawn;
            particles[i] = particle;
        }
        return changed;
    }

    private static int NextWeatherBit(ref int random)
    {
        int bit = random & 1;
        random = unchecked((int)(((uint)random >> 1) | ((uint)random << 31)));
        return bit;
    }

    // The GPU sprite pass only reads terrain depth under precipitation. Populate
    // both particle layers before drawing sprites, which can then overwrite depth.
    internal void PrepareParticleDepth(byte[] depth, byte[] silhouette, int width, int height,
        int visible, int pitch, byte[] rolls)
    {
        for (int i = 0; i < particles.Length; i++)
        {
            var p = particles[i];
            int col = p.X - 32;
            if (!p.Drawn || (uint)col >= 192) continue;
            int offset = pitch + unchecked((sbyte)rolls[col]);
            int bottom = 214 - p.Y - offset;
            int left = Terrain.ProjectionColumnStart(col, width);
            int right = Terrain.ProjectionColumnStart(col + 1, width);
            for (int row = Math.Max(0, bottom - (i >= 224 ? 1 : 0)); row <= bottom && row < 214; row++)
            {
                // Each column stores the running maximum projected height.
                int low = 0, high = visible, threshold = Math.Max(1, 214 - row - offset);
                while (low < high)
                {
                    int mid = (low + high) / 2;
                    if (silhouette[mid * 192 + col] >= threshold) high = mid;
                    else low = mid + 1;
                }
                int end = Terrain.ProjectionRowStart(row + 1, height);
                for (int y = Terrain.ProjectionRowStart(row, height); y < end; y++)
                for (int x = left; x < right; x++)
                    depth[y * width + x] = (byte)low;
            }
        }
    }

    internal bool Draw(int[] pixels, byte[] terrainDepth, int width, int height, int visible,
        int pitch, byte[] rolls, byte[] waterMask, bool foreground, bool alphaOverlay = false, float[] spriteDistance = null)
    {
        bool drewAny = false;
        int translucentPremul = 0;
        if (alphaOverlay)
        {
            int[] tint = rain ? rainTint : snowTint;
            int tr = (Math.Min(63, tint[0]) * 255 + 31) / 63;
            int tg = (Math.Min(63, tint[1]) * 255 + 31) / 63;
            int tb = (Math.Min(63, tint[2]) * 255 + 31) / 63;
            translucentPremul = unchecked((int)(0x80000000u | ((uint)(tr >> 1) << 16) | ((uint)(tg >> 1) << 8) | (uint)(tb >> 1)));
        }
        int start = foreground ? 224 : 0, end = foreground ? particles.Length : 224;
        for (int i = start; i < end; i++)
        {
            var particle = particles[i];
            int column = particle.X - 32;
            if (!particle.Drawn || column < 0 || column >= rolls.Length) continue;
            int logicalRow = 214 - particle.Y - pitch - unchecked((sbyte)rolls[column]);
            if (logicalRow < 0 || logicalRow > (foreground ? 214 : 213)) continue;
            int x = Terrain.ProjectionColumnStart(column, width);
            int endX = Terrain.ProjectionColumnStart(column + 1, width);
            int y = Terrain.ProjectionRowStart(Math.Max(0, logicalRow - (foreground ? 1 : 0)), height);
            int endY = Terrain.ProjectionRowStart(Math.Min(214, logicalRow + 1), height);
            int depth = particle.DepthLayer >= 0 ? particle.DepthLayer : visible / particle.DepthDivisor;
            for (int row = y; row < endY; row++)
            for (int col = x; col < endX; col++)
            {
                int index = row * width + col;
                if (terrainDepth[index] < depth) continue;
                bool translucent = rain || i < 96;
                if (translucent && waterMask != null && waterMask[index] >= 0xfb) continue;
                if (alphaOverlay)
                {
                    pixels[index] = translucent ? translucentPremul : snowColor;
                    if (spriteDistance != null) spriteDistance[index] = 0;
                }
                else
                    pixels[index] = translucent ? BlendPrecipitation(pixels[index]) : snowColor;
                drewAny = true;
                if (waterMask != null) waterMask[index] = 0;
            }
        }
        return drewAny;
    }
}

internal enum CdCockpitView { Forward = 1, Left, Right, Rear, Compact }
internal enum CdDisplayMode { Map, AirContacts, Camera, Objectives, Damage, Off }
[Flags]
internal enum CdFlightSound { None = 0, Cannon = 1, MissileLaunch = 2, Explosion = 4, AircraftHit = 8,
    ArtilleryIncoming = 16, ArtilleryImpact = 32, RocketLaunch = 64 }
internal struct CdFlightAudioCue
{
    internal readonly int SampleIndex;
    internal readonly int AttenuationBand;
    internal readonly bool IsRadio;
    internal readonly CdAircraftPose? Origin;

    internal CdFlightAudioCue(CdFlightSound sound, int attenuationBand, CdAircraftPose? origin = null)
        : this((int)sound, false, attenuationBand, origin) { }

    internal CdFlightAudioCue(CdRadioCall radio)
        : this((int)radio, true, 0) { }

    private CdFlightAudioCue(int sound, bool isRadio, int attenuationBand, CdAircraftPose? origin = null)
    {
        int index = 0;
        for (int bits = sound; bits > 1; bits >>= 1) index++;
        SampleIndex = index;
        AttenuationBand = attenuationBand;
        IsRadio = isRadio;
        Origin = origin;
    }
}

[Flags]
internal enum CdRadioCall { None = 0, TerrainImpactA = 1, TerrainImpactB = 2, EscortDown = 4, MissionStart = 8,
    ObjectivesCleared = 16, ObjectiveHit = 32, AircraftDown = 64, ArtilleryWarning = 128,
    EscortTargetAligned = 256, EscortIdentified = 512, ArtilleryAcknowledged = 1024, MissileWarning = 2048,
    YawFailure = 4096, EngineFailure = 8192, SystemFailure = 16384, RocketFailure = 32768, CannonFailure = 65536 }
internal enum CdProjectileKind { Cannon, Rocket, Hellfire, EnemyMissile, Chaff, Flare, EnemyGuidedMissile, EnemyShell,
    ConvoyRound, SupportMissile, Stinger, Artillery, Blast }

internal struct CdAircraftPose
{
    internal readonly uint X, Y;
    internal readonly int Eye;

    internal CdAircraftPose(uint x, uint y, int eye)
    {
        X = x;
        Y = y;
        Eye = eye;
    }
}

internal struct CdDemoFrame
{
    internal readonly byte Key, Lift, TriggerCount, TargetCount;
    internal readonly short Roll, Pitch;

    internal CdDemoFrame(byte[] data, int offset)
    {
        Key = data[offset];
        Lift = data[offset + 1];
        TriggerCount = data[offset + 2];
        TargetCount = data[offset + 3];
        Roll = BitConverter.ToInt16(data, offset + 4);
        Pitch = BitConverter.ToInt16(data, offset + 6);
    }
}

internal sealed class CdFlightDemo
{
    internal readonly CdAircraftPose Start;
    internal readonly uint Heading;
    internal readonly CdDemoFrame[] Frames;

    private CdFlightDemo(byte[] data)
    {
        Start = new CdAircraftPose(BitConverter.ToUInt32(data, 4), BitConverter.ToUInt32(data, 8), data[16]);
        Heading = BitConverter.ToUInt32(data, 12);
        Frames = new CdDemoFrame[(data.Length - 17) / 8];
        for (int i = 0; i < Frames.Length; i++) Frames[i] = new CdDemoFrame(data, 17 + i * 8);
    }

    internal static CdFlightDemo Read(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 25 || BitConverter.ToUInt32(data, 0) != data.Length - 4 ||
            (data.Length - 17) % 8 != 0)
            throw new InvalidDataException("Invalid CD flight demo: " + Path.GetFileName(path));
        return new CdFlightDemo(data);
    }
}

// One timing curve per frame for the camera, actors, shadows and marker.
// A short blend carries velocity through a tick boundary. A second, longer
// correction smooths acceleration without delaying steady motion any further.
internal struct MotionPhase
{
    private const double Delay = 1.0 / 16; // 4.17 ms at 15 Hz and normal speed
    private const double Window = 2 * Delay;
    private const double Bias = 1 - 2 * Delay;
    // Join two parabolas with equal velocity, ending at (1 - Delay) with unit slope.
    private static readonly double Curvature = Bias + Math.Sqrt(1 + Bias * Bias);
    private static readonly double Join = (1 + 1 / Curvature) / 2;
    private readonly double current, prior, tail;
    internal readonly bool Smooth;

    internal MotionPhase(double t, bool smooth)
    {
        Smooth = smooth;
        if (!smooth) { current = t; prior = tail = 0; return; }
        double remaining = Math.Max(0, Window - t);
        tail = remaining * remaining / (2 * Window);
        current = t < Join ? Curvature * t * t / 2 :
            t - Delay - Curvature * (1 - t) * (1 - t) / 2;
        prior = current - t + Delay;
    }

    private double Displacement(double delta, double previous)
    {
        if (!Smooth) return delta * current;
        // Limit the incoming tangent to avoid overshoot on stops and reversals.
        // Fade the excess over the short window so the position stays continuous.
        double tangent = delta >= 0 ? Math.Max(0, Math.Min(previous, 2 * delta))
                                    : Math.Min(0, Math.Max(previous, 2 * delta));
        return delta * current - tangent * prior - (previous - tangent) * tail;
    }

    internal uint Position(uint from, uint to, int previousDelta)
    {
        int delta = unchecked((int)(to - from));
        return unchecked(from + (uint)(int)Displacement(delta, previousDelta));
    }

    internal double Value(double from, double to, double previousDelta)
    {
        return from + Displacement(to - from, previousDelta);
    }
}

// Stored on the object, never on a recycled slot. New objects start at their current pose.
internal struct RenderHistory
{
    private uint x, y;
    private int z, dx, dy, dz;
    private bool valid;

    internal void Capture(uint east, uint south, int elevation, bool continuous = true)
    {
        bool prior = continuous && valid;
        dx = prior ? unchecked((int)(east - x)) : 0;
        dy = prior ? unchecked((int)(south - y)) : 0;
        dz = prior ? elevation - z : 0;
        x = east; y = south; z = elevation; valid = true;
    }

    internal bool Moved(uint east, uint south, int elevation)
    {
        return valid && (east != x || south != y || elevation != z || dx != 0 || dy != 0 || dz != 0);
    }

    internal void Sample(MotionPhase phase, ref uint east, ref uint south, ref float elevation)
    {
        if (!valid || !phase.Smooth) return;
        east = phase.Position(x, east, dx);
        south = phase.Position(y, south, dy);
        elevation = (float)phase.Value(z, elevation, dz);
    }
}

internal sealed class CdGroundTarget
{
    internal RenderHistory History;
    internal int ObjectSlot;
    internal readonly Point Position;
    internal int Elevation { get; private set; }
    internal readonly bool IsObjective;
    internal readonly bool CanBeTargeted;
    internal int? LastProjectedDepth;
    internal int? LastProjectedBearing;
    internal readonly bool CountsAsEnemy;
    internal readonly bool IsFuel;
    internal readonly int TacticalGlyph;
    internal uint X { get; private set; }
    internal uint Y { get; private set; }
    internal int Heading { get; private set; }
    internal int TurretHeading { get { return (Heading + turretOffset) & 255; } }
    internal int TurretSpriteSectorOffset(int projectionRow)
    {
        return ((turretOffset + (projectionRow > 0x82 ? 4 : 0)) & 255) >> 3;
    }
    internal int HokeMountHeading(bool opposite)
    {
        return opposite ? (Heading - turretOffset) & 255 : TurretHeading;
    }
    private int? alternateAttackHeading;
    internal int AlternateAttackHeading { get { return alternateAttackHeading.GetValueOrDefault(); } }
    private readonly int speed;
    private readonly bool hasTurret;
    internal bool TracksPlayerWithTurret { get { return hasTurret && !isAirDefenseTank && !UsesPursuitMovement; } }
    internal bool VisibleToTargeting { get; set; }
    private readonly bool isAirDefenseTank;
    private readonly bool isConvoy;
    internal readonly bool IsShip;
    internal readonly bool IsPursuitHelicopter;
    internal readonly bool IsHokeLauncher;
    internal bool UsesPursuitMovement { get { return IsPursuitHelicopter || IsHokeLauncher; } }
    internal readonly bool IsEscort;
    internal readonly bool IsSupportHelicopter;
    internal bool IsFriendly { get { return IsEscort || IsSupportHelicopter; } }
    internal CdGroundTarget SupportTarget { get; private set; }
    internal bool EscortDown { get { return IsEscort && destruction > 0; } }
    private readonly byte fireMask;
    private byte fireCounter;
    private int delay, turn, turretOffset;
    internal int? MissileHeading { get; private set; }
    internal int? PursuitLaunchElevation { get; private set; }
    internal bool ThreatensPlayer { get; private set; }
    internal readonly CdProjectileKind TurretProjectile;
    internal Point WorldPosition { get { return new Point((int)(X >> 22), (int)(Y >> 22)); } }
    internal void UpdatePlayerSprite(uint x, uint y, int eye, uint heading, int tick)
    {
        X = x;
        Y = y;
        Elevation = Math.Min(255, eye + 1);
        Heading = (int)(unchecked(heading + 0x00800000u) >> 24);
        // The opening cockpit draw advances the rotor before the first flight tick.
        turretOffset = unchecked(-(tick + 1) * 16) & 255;
    }
    private int durability, destruction;
    private readonly bool isStaticProp;
    private readonly int bodyRemovalPhase;
    private CdAircraftPose savedHullPose;
    internal bool Active { get { return destruction < bodyRemovalPhase; } }
    internal bool Resolved { get { return destruction >= bodyRemovalPhase + 19; } }
    // Static props lose targeting at body removal. Turret explosions retain it until the slot clears.
    internal bool TargetSlotLockable { get { return isStaticProp ? Active : !Resolved; } }
    internal int ExplosionFrame { get { return Active || Resolved ? -1 : destruction - bodyRemovalPhase; } }
    internal bool StartsSeparateBlast { get; private set; }
    internal int SeparateBlastElevation { get; private set; }
    internal bool ReportsGroundVehicleLoss { get { return StartsSeparateBlast && bodyRemovalPhase == 15; } }
    internal bool ReportsPursuitLoss { get; private set; }
    internal CdRadioCall EscortRadioCall { get; private set; }

    internal CdGroundTarget(DirectTerrainData map, CdObjectPlacement placement, bool isFuel = true, byte fireSeed = 0)
    {
        Position = new Point(placement.X, placement.Y);
        X = (uint)Position.X << 22;
        Y = (uint)Position.Y << 22;
        Heading = placement.Heading & 255;
        hasTurret = placement.HasTankTurret;
        isAirDefenseTank = placement.IsAirDefenseTank;
        isConvoy = placement.IsConvoyVehicle;
        fireCounter = fireSeed;
        IsShip = placement.IsShip;
        IsPursuitHelicopter = placement.IsPursuitHelicopter;
        IsHokeLauncher = placement.IsHokeLauncher;
        IsEscort = placement.IsEscort;
        IsSupportHelicopter = placement.IsSupportHelicopter;
        if (hasTurret || isConvoy || IsShip || UsesPursuitMovement || IsFriendly)
        {
            speed = placement.Operands.Length > 7 ? (placement.Operands[7] & 255) << 21 : 0;
            delay = placement.Operands.Length > 9 ? placement.Operands[9] : 0;
        }
        if (hasTurret || IsShip || UsesPursuitMovement || IsFriendly)
        {
            TurretProjectile = IsFriendly ? CdProjectileKind.SupportMissile :
                placement.Type == 15 || placement.Type == 14 || placement.Type == 16 ? CdProjectileKind.EnemyShell :
                placement.Type == 5 || placement.Type == 6 || placement.Type == 8 || placement.Type == 12 || placement.Type == 17 ?
                CdProjectileKind.EnemyGuidedMissile :
                CdProjectileKind.EnemyMissile;
            fireMask = placement.Operands.Length > 8 ? unchecked((byte)placement.Operands[8]) : (byte)255;
        }
        else if (placement.Type == 10)
        {
            TurretProjectile = CdProjectileKind.ConvoyRound;
            fireMask = placement.Operands.Length > 8 ? unchecked((byte)placement.Operands[8]) : (byte)255;
        }
        Elevation = CdWorldSprites.FuelElevation(map.HeightAt((uint)Position.X, (uint)Position.Y));
        IsObjective = placement.Marked;
        CanBeTargeted = placement.CanBeTargeted;
        CountsAsEnemy = placement.CountsAsEnemy;
        IsFuel = isFuel;
        isStaticProp = placement.Type == 3;
        bodyRemovalPhase = hasTurret || isConvoy || IsShip ? 15 : 5;
        if (bodyRemovalPhase == 15 || IsEscort) savedHullPose = new CdAircraftPose(X, Y, Elevation);
        var tables = map.ReadTargetTables();
        TacticalGlyph = tables == null ? (isFuel ? 3 : 0) : tables.ObjectGlyph(placement.Operands[0] & 255);
        durability = placement.Durability;
    }

    internal bool Update(DirectTerrainData map, CdTargetTables tables, uint playerX = 0, uint playerY = 0,
        int playerEye = 0, int random = 0, int terrainMode = 0, int playerHeadingSample = 0,
        CdGroundTarget[] actors = null, bool stealthMode = true, bool chaffActive = false,
        CdGroundTarget selectedTarget = null, bool escortWeaponSelected = false, bool escortDefending = false, int? playerSine = null, int? playerCosine = null)
    {
        MissileHeading = null;
        PursuitLaunchElevation = null;
        ThreatensPlayer = false;
        SupportTarget = null;
        StartsSeparateBlast = false;
        ReportsPursuitLoss = false;
        alternateAttackHeading = null;
        EscortRadioCall = CdRadioCall.None;
        if (UsesPursuitMovement && Active)
        {
            fireCounter = unchecked((byte)(fireCounter + 1));
            if (IsHokeLauncher) turretOffset = (turretOffset - 16) & 255;
        }
        if (destruction > 0)
        {
            if (Resolved) return false;
            if ((UsesPursuitMovement || IsFriendly) && destruction < 5)
            {
                if (destruction == 1)
                {
                    ReportsPursuitLoss = UsesPursuitMovement;
                    destruction = 2;
                }
                Heading = (Heading + 16) & 255;
                int nextElevation = Elevation - 4;
                int surface = (map.HeightAt(X >> 22, Y >> 22) << 1) & 255;
                if (nextElevation <= surface)
                {
                    if (IsEscort)
                    {
                        X = savedHullPose.X;
                        Y = savedHullPose.Y;
                        Elevation = savedHullPose.Eye;
                    }
                    destruction = 5;
                }
                else
                {
                    Elevation = nextElevation;
                    if (destruction == 2 && Elevation <= ((surface + 15) & 255))
                    {
                        destruction = 3;
                        StartsSeparateBlast = true;
                        SeparateBlastElevation = Elevation;
                    }
                }
                return true;
            }
            if (bodyRemovalPhase == 15 && destruction == bodyRemovalPhase - 1)
            {
                X = savedHullPose.X;
                Y = savedHullPose.Y;
                Elevation = savedHullPose.Eye;
            }
            SeparateBlastElevation = Elevation;
            if (IsShip && Active && Elevation > 0) Elevation--;
            destruction++;
            StartsSeparateBlast = (isStaticProp || bodyRemovalPhase == 15) && destruction == 2;
            return true;
        }
        if (tables == null) return false;
        if (bodyRemovalPhase == 15 || IsEscort) savedHullPose = new CdAircraftPose(X, Y, Elevation);
        if (IsSupportHelicopter || escortDefending) return UpdateSupportHelicopter(map, tables, playerX, playerY, actors);
        if (IsEscort) return UpdateEscort(map, tables, playerX, playerY, playerHeadingSample, selectedTarget, escortWeaponSelected, playerSine, playerCosine);
        if (IsShip) return UpdateShip(map, tables, playerX, playerY, terrainMode, stealthMode);
        if (UsesPursuitMovement) return UpdatePursuitActor(map, tables, playerX, playerY, playerEye, random, terrainMode, stealthMode);
        bool moved = Move(map, tables);
        alternateAttackHeading = hasTurret ? TurretHeading : Heading;
        if (isAirDefenseTank) return TrackAirDefense(tables, actors) || moved;
        bool tracked = TracksPlayerWithTurret && TrackTurret(tables, playerX, playerY, playerEye, stealthMode,
            chaffActive && (random & 12) != 0);
        if (TurretProjectile == CdProjectileKind.ConvoyRound)
        {
            fireCounter = unchecked((byte)(fireCounter + 1));
            int west = unchecked((int)(X - playerX)), north = unchecked((int)(Y - playerY));
            uint range = ((uint)random & 0x1fc00000u) + 0x05000000u;
            if ((fireCounter & fireMask) == 0 && CdTargetTables.ApproximateRange(west, north) < range)
                MissileHeading = tables.Bearing(west, north);
        }
        return moved || tracked;
    }

    private bool UpdateSupportHelicopter(DirectTerrainData map, CdTargetTables tables, uint playerX, uint playerY,
        CdGroundTarget[] actors)
    {
        if (delay > 0) { delay--; return false; }
        uint oldX = X, oldY = Y;
        int oldHeading = Heading, oldElevation = Elevation;
        int west = unchecked((int)(X - playerX)), north = unchecked((int)(Y - playerY));
        if (CdTargetTables.ApproximateRange(west, north) > 0x32000000u)
        {
            int delta = unchecked((sbyte)(tables.Bearing(west, north) - Heading));
            if (delta < -16 || delta > 16) Heading = (Heading + (delta < 0 ? -2 : 2)) & 255;
        }
        X = unchecked(X + (uint)tables.DirectionStep(Heading, speed, false));
        Y = unchecked(Y - (uint)tables.DirectionStep(Heading, speed, true));
        int clearance = Math.Min(255, ((map.HeightAt(X >> 22, Y >> 22) << 1) & 255) + 50);
        int climb = clearance - Elevation;
        if (climb > 15) { X = oldX; Y = oldY; }
        if (climb > 4) Elevation = Math.Min(255, Elevation + 8);
        // DOS compares a negative clearance difference as a signed byte.
        else if (unchecked((sbyte)climb) < -4) Elevation -= 8;
        fireCounter = unchecked((byte)(fireCounter + 1));
        int turn;
        if ((fireCounter & fireMask) == 0)
            SupportTarget = FindHostileAirContact(tables, actors, Heading, out turn);
        if (SupportTarget != null) MissileHeading = Heading;
        return X != oldX || Y != oldY || Heading != oldHeading || Elevation != oldElevation;
    }

    private bool TrackAirDefense(CdTargetTables tables, CdGroundTarget[] actors)
    {
        fireCounter = unchecked((byte)(fireCounter + 1));
        if ((fireCounter & fireMask) != 0) return false;
        int turn;
        SupportTarget = FindHostileAirContact(tables, actors, (Heading - turretOffset) & 255, out turn);
        if (SupportTarget == null) return false;
        if (turn != 0) turretOffset = (turretOffset + (turn < 0 ? -1 : 1)) & 255;
        MissileHeading = TurretHeading;
        delay = 5;
        return turn != 0;
    }

    private CdGroundTarget FindHostileAirContact(CdTargetTables tables, CdGroundTarget[] actors, int heading, out int turn)
    {
        turn = 0;
        if (actors == null) return null;
        foreach (var actor in actors)
        {
            if (actor == this || !actor.Active || actor.IsFriendly ||
                (actor.TacticalGlyph != 7 && actor.TacticalGlyph != 8)) continue;
            int west = unchecked((int)(X - actor.X)), north = unchecked((int)(Y - actor.Y));
            uint range = CdTargetTables.ApproximateRange(west, north);
            if (range <= 0x0c800000u || range >= 0x28000000u) continue;
            // SUB/RCR in DOS preserves the borrow, halving the full signed difference.
            int delta = (tables.Bearing(west, north) - heading) >> 1;
            if ((delta ^ (delta >> 31)) >= 16) continue;
            turn = delta;
            return actor;
        }
        return null;
    }

    internal CdGroundTarget FindAlternateTarget(CdTargetTables tables, CdGroundTarget[] actors)
    {
        if (tables == null || !alternateAttackHeading.HasValue || destruction != 0 || (fireCounter & fireMask) != 0 ||
            (!(hasTurret || IsShip || UsesPursuitMovement) || isAirDefenseTank)) return null;
        foreach (var actor in actors)
        {
            if (actor == this || !actor.Active || (actor.TacticalGlyph != 6 && actor.TacticalGlyph != 9)) continue;
            int west = unchecked((int)(X - actor.X)), north = unchecked((int)(Y - actor.Y));
            uint range = CdTargetTables.ApproximateRange(west, north);
            if (range <= 0x0a000000u || range >= 0x2bc00000u) continue;
            int delta = (tables.Bearing(west, north) - AlternateAttackHeading) >> 1;
            if ((delta ^ (delta >> 31)) < 16) return actor;
        }
        return null;
    }

    private bool UpdateEscort(DirectTerrainData map, CdTargetTables tables, uint playerX, uint playerY, int playerHeadingSample,
        CdGroundTarget selectedTarget, bool escortWeaponSelected, int? playerSine = null, int? playerCosine = null)
    {
        uint oldX = X, oldY = Y;
        int oldHeading = Heading, oldElevation = Elevation;
        var escortTarget = escortWeaponSelected ? selectedTarget : null;
        if (escortTarget != null) Elevation = Math.Min(255, Elevation + 9);
        // The DOS escort uses the cached nine-bit aircraft heading and signed products.
        const int trailOffset = -0x11800000;
        uint leadX = escortTarget == null ? playerX : escortTarget.X;
        uint leadY = escortTarget == null ? playerY : escortTarget.Y;
        uint followX = unchecked(leadX + (uint)(((long)trailOffset * (playerCosine ?? tables.DirectionAt(playerHeadingSample, true))) >> 32));
        uint followY = unchecked(leadY + (uint)(((long)trailOffset * (playerSine ?? tables.DirectionAt(playerHeadingSample))) >> 32));
        int west = unchecked((int)(X - followX)), north = unchecked((int)(Y - followY));
        int delta = unchecked((sbyte)(tables.Bearing(west, north) - Heading));
        if (delta < -4 || delta > 4)
        {
            Heading = (Heading + (delta < 0 ? -8 : 8)) & 255;
            fireCounter = 15;
        }
        else if ((fireCounter = unchecked((byte)(fireCounter - 1))) == 0)
        {
            if (selectedTarget == this) EscortRadioCall = CdRadioCall.EscortIdentified;
            else if (escortTarget != null) EscortRadioCall = CdRadioCall.EscortTargetAligned;
        }
        if (CdTargetTables.ApproximateRange(west, north) > 0x19000000u)
        {
            X = unchecked(X + (uint)tables.DirectionStep(Heading, speed, false));
            Y = unchecked(Y - (uint)tables.DirectionStep(Heading, speed, true));
        }
        int clearance = Math.Min(255, ((map.HeightAt(X >> 22, Y >> 22) << 1) & 255) + 34);
        int climb = clearance - Elevation;
        if (climb > 15) { X = oldX; Y = oldY; }
        if (climb > 4) Elevation = Math.Min(255, Elevation + 8);
        else if (unchecked((sbyte)climb) < -4) Elevation -= 8;
        return X != oldX || Y != oldY || Heading != oldHeading || Elevation != oldElevation;
    }

    internal static uint EngagementRange(int terrainMode, bool stealthMode)
    {
        return unchecked((uint)(((terrainMode ^ 1) * 64 + 0xb9 + (stealthMode ? 0 : 0x6e)) << 22));
    }

    private bool UpdateShip(DirectTerrainData map, CdTargetTables tables, uint playerX, uint playerY, int terrainMode,
        bool stealthMode)
    {
        int oldHeading = Heading;
        fireCounter = unchecked((byte)(fireCounter + 1));
        bool moving = Move(map, tables);
        alternateAttackHeading = Heading;
        int west = unchecked((int)(X - playerX)), north = unchecked((int)(Y - playerY));
        uint range = CdTargetTables.ApproximateRange(west, north);
        if (range >= EngagementRange(terrainMode, stealthMode)) return moving;
        ThreatensPlayer = range > 0x05000000u;
        int delta = unchecked((sbyte)(tables.Bearing(west, north) - Heading));
        if (range > 0x05000000u && (delta ^ (delta >> 31)) < 10 && (fireCounter & fireMask) == 0)
        {
            MissileHeading = Heading;
            delay = 5;
        }
        else if ((range <= 0x05000000u || (delta ^ (delta >> 31)) >= 10) && turn == 0)
        {
            Heading = (oldHeading - (speed >> 21)) & 255;
            return moving || Heading != oldHeading;
        }
        return moving;
    }

    private bool UpdatePursuitActor(DirectTerrainData map, CdTargetTables tables, uint playerX, uint playerY,
        int playerEye, int random, int terrainMode, bool stealthMode)
    {
        if (delay > 0) { delay--; return IsHokeLauncher; }
        uint oldX = X, oldY = Y;
        int oldElevation = Elevation, oldHeading = Heading;
        X = unchecked(X + (uint)tables.DirectionStep(Heading, speed, false));
        Y = unchecked(Y - (uint)tables.DirectionStep(Heading, speed, true));
        int clearance = Math.Min(255, ((map.HeightAt(X >> 22, Y >> 22) << 1) & 255) + 36);
        int climb = clearance - Elevation;
        if (climb > 20) { X = oldX; Y = oldY; }
        if (climb > 4) Elevation = Math.Min(255, Elevation + 8);
        else if (climb < -4) Elevation -= 8;
        alternateAttackHeading = Heading;

        int west = unchecked((int)(X - playerX)), north = unchecked((int)(Y - playerY));
        uint range = CdTargetTables.ApproximateRange(west, north);
        // DOS dispatches the shot before applying the engagement climb.
        PursuitLaunchElevation = Elevation;
        uint engagementRange = EngagementRange(terrainMode, stealthMode);
        int delta = unchecked((sbyte)(tables.Bearing(west, north) - Heading));
        int difference = delta ^ (delta >> 31);
        if (range < engagementRange && difference < 14)
        {
            if ((fireCounter & fireMask) == 0) MissileHeading = Heading;
            Elevation = PursuitEngagementElevation(Elevation, playerEye);
        }
        else if (range < engagementRange && range <= 0x05000000u) Heading += random & 7;
        else if (range < engagementRange && range < 0x19000000u && difference < 70)
            Heading += delta < 0 ? -12 : 12;
        else Heading += (random & 3) - 2;
        Heading &= 255;
        return IsHokeLauncher || X != oldX || Y != oldY || Elevation != oldElevation || Heading != oldHeading;
    }

    internal static int PursuitEngagementElevation(int elevation, int playerEye)
    {
        // DOS substitutes 10 only when the byte subtraction borrows.
        int threshold = playerEye < 10 ? 10 : playerEye - 10;
        if (elevation > threshold) return elevation;
        return elevation > 239 ? 254 : elevation + 10;
    }

    private bool Move(DirectTerrainData map, CdTargetTables tables)
    {
        if (speed == 0) return false;
        bool lightVehicle = isConvoy || IsShip || isAirDefenseTank;
        if (!lightVehicle && durability <= 6) return false;
        if (delay > 0)
        {
            delay--;
            return false;
        }
        if (lightVehicle && durability <= 2) return false;
        uint nextX, nextY;
        if (TryMove(map, tables, Heading, out nextX, out nextY))
        {
            turn = 0;
            X = nextX;
            Y = nextY;
        }
        else
        {
            if (turn == 0)
            {
                if (TryMove(map, tables, Heading + 32, out nextX, out nextY)) turn = 1;
                else if (TryMove(map, tables, Heading - 32, out nextX, out nextY)) turn = -1;
                else if (TryMove(map, tables, Heading + 64, out nextX, out nextY)) turn = 1;
                else turn = -1;
            }
            Heading = (Heading + turn * ((speed >> 21) + (lightVehicle ? 0 : 1))) & 255;
        }
        return true;
    }

    private bool TrackTurret(CdTargetTables tables, uint playerX, uint playerY, int playerEye, bool stealthMode,
        bool trackingDisrupted)
    {
        fireCounter = unchecked((byte)(fireCounter + 1));
        if (trackingDisrupted) return false;
        int west = unchecked((int)(X - playerX));
        int north = unchecked((int)(Y - playerY));
        uint distance = CdTargetTables.ApproximateRange(west, north);
        uint range = 0x25800000u + ((uint)playerEye << 21) + (stealthMode ? 0u : 0x1b800000u);
        if (VisibleToTargeting) range += 0x11800000u;
        if (distance >= range) return false;
        ThreatensPlayer = true;
        int delta = unchecked((sbyte)(tables.Bearing(west, north) - TurretHeading));
        int difference = delta ^ (delta >> 31);
        if (difference < 13 && (fireCounter & fireMask) == 0) MissileHeading = TurretHeading;
        if (delta == 0) return false;
        int step = difference < 13 ? 1 : 2;
        turretOffset = (turretOffset + (delta < 0 ? -step : step)) & 255;
        return true;
    }

    private bool TryMove(DirectTerrainData map, CdTargetTables tables, int heading, out uint x, out uint y)
    {
        x = unchecked(X + (uint)tables.DirectionStep(heading & 255, speed, false));
        y = unchecked(Y - (uint)tables.DirectionStep(heading & 255, speed, true));
        return CdWorldSprites.FuelElevation(map.HeightAt(x >> 22, y >> 22)) == Elevation;
    }

    internal bool Hit(uint x, uint y, int roundElevation, CdProjectileKind kind = CdProjectileKind.Cannon,
        int impactRandom = -1)
    {
        bool artillery = kind == CdProjectileKind.Artillery;
        if (Resolved) return false;
        int dx = unchecked((int)(x - X));
        int dy = unchecked((int)(y - Y));
        int dz = (roundElevation - Elevation) >> 1;
        int horizontal = artillery ? 0x0c800000 : kind == CdProjectileKind.Cannon || kind == CdProjectileKind.ConvoyRound
            ? 0x01c00000 : 0x01400000;
        int vertical = artillery ? 50 : kind == CdProjectileKind.Cannon || kind == CdProjectileKind.Stinger ||
            CdBallisticRound.IsEnemyProjectile(kind) ? 20 : 15;
        if ((dx ^ (dx >> 31)) > horizontal || (dy ^ (dy >> 31)) > horizontal ||
            (dz ^ (dz >> 31)) > vertical) return false;
        int damage;
        switch (kind)
        {
            case CdProjectileKind.Artillery: damage = 100; break;
            case CdProjectileKind.Hellfire: damage = 80; break;
            case CdProjectileKind.EnemyMissile:
            case CdProjectileKind.EnemyGuidedMissile:
            case CdProjectileKind.SupportMissile:
            case CdProjectileKind.Stinger:
            case CdProjectileKind.EnemyShell: damage = (impactRandom & 0xc0) == 0 ? 6 : 8; break;
            case CdProjectileKind.Rocket: damage = (impactRandom & 0xc0) == 0 ? 5 : 6; break;
            default: damage = 1; break;
        }
        if (durability < damage && Active) destruction |= 1;
        durability = (durability - damage) & 255;
        return true;
    }
}

internal sealed class CdBallisticRound
{
    internal RenderHistory History;
    internal int ObjectSlot;
    internal const int TransientSlotCount = 80;
    private readonly int dx, dy;
    private uint altitude;
    private int verticalSpeed, age;
    internal uint X, Y;
    internal readonly CdProjectileKind Kind;
    internal bool UsesPursuitRocket { get; set; }
    internal static bool IsEnemyProjectile(CdProjectileKind kind)
    {
        return kind == CdProjectileKind.EnemyMissile || kind == CdProjectileKind.EnemyGuidedMissile ||
            kind == CdProjectileKind.EnemyShell || kind == CdProjectileKind.ConvoyRound;
    }

    internal bool IsMissile { get { return Kind != CdProjectileKind.ConvoyRound &&
        (IsEnemyProjectile(Kind) || Kind == CdProjectileKind.Rocket || Kind == CdProjectileKind.Hellfire ||
            Kind == CdProjectileKind.SupportMissile || Kind == CdProjectileKind.Stinger ||
            Kind == CdProjectileKind.Artillery); } }
    internal bool IsRadarContact { get { return Frame == 0 && IsMissile &&
        Kind != CdProjectileKind.Rocket && Kind != CdProjectileKind.Hellfire &&
        Kind != CdProjectileKind.Stinger && Kind != CdProjectileKind.Artillery; } }
    internal bool IsCountermeasure { get { return Kind == CdProjectileKind.Chaff || Kind == CdProjectileKind.Flare; } }
    internal bool UsesExplosionSprite { get { return IsMissile || aircraftImpactBlast || Kind == CdProjectileKind.Blast; } }
    private bool aircraftImpactBlast;
    internal bool Diverted { get; private set; }
    internal int Heading { get; private set; }
    internal int Frame { get; private set; }
    internal int Elevation { get { return (int)(altitude >> 24); } }
    internal bool HitAircraft { get; private set; }
    internal CdGroundTarget SupportTarget;
    internal CdGroundTarget StingerTarget;
    internal const int ArtilleryWarningAge = 70, ArtilleryIncomingAge = 100, ArtilleryImpactAge = 120;
    internal int Age { get { return age; } }

    internal CdBallisticRound(uint x, uint y, int elevation, int pitch, int sine, int cosine, int? aimVelocity = null,
        CdProjectileKind kind = CdProjectileKind.Cannon, int heading = 0)
    {
        X = x;
        Y = y;
        altitude = (uint)elevation << 24;
        Kind = kind;
        if (kind == CdProjectileKind.Cannon) age = 1;
        Heading = heading;
        verticalSpeed = aimVelocity ?? (-pitch << 22);
        int speed = kind == CdProjectileKind.EnemyShell ? 0x03800000 :
            IsMissile || kind == CdProjectileKind.ConvoyRound ? 0x04000000 : 0x08000000;
        dx = (int)(((long)speed * sine) >> 32);
        dy = -(int)(((long)speed * cosine) >> 32);
    }

    internal bool Update(DirectTerrainData map, CdGroundTarget[] targets = null, CdTargetTables aim = null,
        CdGroundTarget selected = null, CdAircraftPose? aircraft = null, bool flareDiversion = false,
        bool aircraftCanTakeHit = true, int impactRandom = -1, Action<CdGroundTarget> artilleryBlast = null, CdAircraftPose? playerObjectPose = null)
    {
        HitAircraft = false;
        if (IsCountermeasure)
        {
            int lifetime = Kind == CdProjectileKind.Chaff ? 30 : 20;
            if (++age >= lifetime) return false;
            altitude = unchecked(altitude - 0x01000000);
            if (altitude == 0) return false;
            if (Kind == CdProjectileKind.Chaff) Frame = age & 7;
            return true;
        }
        if (Frame > 0) return ++Frame < (UsesExplosionSprite ? 20 : 7);
        if (Kind == CdProjectileKind.Artillery)
        {
            if (++age < ArtilleryImpactAge) return true;
            if (targets != null)
                foreach (var target in targets)
                    if (target.Hit(X, Y, Elevation, Kind) && artilleryBlast != null) artilleryBlast(target);
            HitAircraft = aircraft.HasValue && ReachedAircraft(X, Y, Elevation, aircraft.Value, 50, 0x0c800000);
            Frame = 1;
            return true;
        }
        bool guided = Kind == CdProjectileKind.Hellfire;
        bool enemy = IsEnemyProjectile(Kind);
        bool enemyGuided = Kind == CdProjectileKind.EnemyGuidedMissile;
        bool support = Kind == CdProjectileKind.SupportMissile;
        bool stinger = Kind == CdProjectileKind.Stinger;
        bool terrainGuided = enemyGuided || support || stinger;
        var assigned = stinger ? StingerTarget : SupportTarget;
        CdAircraftPose? guidancePose = aircraft;
        if (assigned != null)
            guidancePose = new CdAircraftPose(assigned.X, assigned.Y, assigned.Elevation);
        else if (enemyGuided && aircraft.HasValue)
            guidancePose = playerObjectPose ?? new CdAircraftPose(aircraft.Value.X, aircraft.Value.Y, Math.Min(255, aircraft.Value.Eye + 1));
        else if (support || stinger)
            guidancePose = null;
        int stepX = dx, stepY = dy;
        long nextAltitude = altitude;
        if (Kind == CdProjectileKind.EnemyShell)
        {
            if (++age >= 128) { Frame = 1; return true; }
            if (aim != null)
            {
                stepX = aim.DirectionStep(Heading, 0x03800000, false);
                stepY = -aim.DirectionStep(Heading, 0x03800000, true);
            }
            nextAltitude = (long)altitude + verticalSpeed;
            if (nextAltitude > UInt32.MaxValue) nextAltitude = UInt32.MaxValue;
            verticalSpeed -= 0x02000000;
        }
        else if (guided || support || stinger || (enemy && Kind != CdProjectileKind.ConvoyRound))
        {
            if (++age >= 128)
            {
                Frame = 1;
                return true;
            }
            if (aim != null)
            {
                if (guided && selected != null) nextAltitude = (long)Guide(aim, selected) << 24;
                if (terrainGuided && guidancePose.HasValue && !Diverted && (assigned == null || !assigned.Resolved))
                {
                    var target = guidancePose.Value;
                    int bearing = aim.Bearing(unchecked((int)(X - target.X)), unchecked((int)(Y - target.Y)));
                    SteerHeading(bearing, 25);
                    // Heading updated by SteerHeading using DOS SUB/RCR sign flag.
                }
                stepX = aim.DirectionStep(Heading, 0x04000000, false);
                stepY = -aim.DirectionStep(Heading, 0x04000000, true);
            }
            if (terrainGuided)
            {
                uint sampleX = unchecked(X + (uint)stepX);
                uint sampleY = unchecked(Y + (uint)stepY);
                int currentSurface = (map.HeightAt(sampleX >> 22, sampleY >> 22) * 2) & 255;
                int desired = Math.Min(255, currentSurface + 20);
                if (guidancePose.HasValue && !Diverted) desired = Math.Max(desired, guidancePose.Value.Eye);
                int adjusted = Elevation;
                if (desired - adjusted > 10) adjusted = Math.Min(255, adjusted + 16);
                else if (adjusted - desired > 8) adjusted -= 16;
                nextAltitude = (long)adjusted << 24;
            }
            else if (UsesPursuitRocket)
                nextAltitude = (long)altitude - 0x01000000;
            else if (enemy && guidancePose.HasValue)
            {
                int adjusted = Elevation;
                int aimHeight = Diverted ? 1 : (assigned == null && playerObjectPose.HasValue ? playerObjectPose.Value.Eye : guidancePose.Value.Eye);
                if (adjusted > aimHeight) adjusted -= 5;
                else if (adjusted < aimHeight)
                {
                    adjusted += 18;
                    if (adjusted > 255)
                    {
                        adjusted = 254;
                        age += 10;
                    }
                }
                if (adjusted < 0 || age >= 128)
                {
                    Frame = 1;
                    return true;
                }
                nextAltitude = (long)adjusted << 24;
            }
        }
        else
        {
            if (Kind == CdProjectileKind.ConvoyRound && aim != null)
            {
                stepX = aim.DirectionStep(Heading, 0x04000000, false);
                stepY = -aim.DirectionStep(Heading, 0x04000000, true);
            }
            verticalSpeed -= 0x00100000;
            nextAltitude += verticalSpeed;
        }
        uint nextX = unchecked(X + (uint)stepX), nextY = unchecked(Y + (uint)stepY);
        if (nextAltitude > UInt32.MaxValue) return false;
        int surface = (map.HeightAt(nextX >> 22, nextY >> 22) * 2) & 255;
        bool convoyRound = Kind == CdProjectileKind.ConvoyRound;
        bool cannonFlight = Kind == CdProjectileKind.Cannon || convoyRound;
        int contactHeight = UsesPursuitRocket ? surface :
            Kind == CdProjectileKind.EnemyMissile ? surface - 1 : surface + 1;
        if (nextAltitude < 0 || (nextAltitude >> 24) <= contactHeight)
        {
            Frame = IsMissile || (cannonFlight && nextAltitude < 0) ? 1 : 3;
            return true;
        }
        if (cannonFlight && ++age >= 128)
        {
            Frame = 1;
            return true;
        }
        int armedAge = convoyRound ? 2 : 3;
        if (targets != null && (Kind != CdProjectileKind.Cannon || age >= 2) &&
            (!guided || age > 3) && (!(enemy || support || stinger) || age >= armedAge))
        {
            // Mission actors are stored in DOS slot order, from 60 down.
            foreach (var target in targets)
            {
                if (!target.Hit(nextX, nextY, (int)(nextAltitude >> 24), Kind, impactRandom)) continue;
                if (guided || (enemy && !convoyRound) || terrainGuided) altitude = (uint)target.Elevation << 24;
                Frame = 1;
                return true;
            }
        }
        if (cannonFlight && age >= 2 && aircraft.HasValue &&
            ReachedAircraft(nextX, nextY, (int)(nextAltitude >> 24), aircraft.Value, 12))
        {
            // The cannon marks the impact before the shared aircraft damage routine checks flares.
            Frame = 1;
            HitAircraft = !flareDiversion && aircraftCanTakeHit;
            if (HitAircraft) aircraftImpactBlast = true;
            else
            {
                X = nextX;
                Y = nextY;
                altitude = (uint)nextAltitude;
            }
            return true;
        }
        // A flare clears the missile's guidance target. Later close passes still run the hit check.
        if (((enemy && !convoyRound) || terrainGuided) && age >= armedAge && aircraft.HasValue &&
            ReachedAircraft(nextX, nextY, (int)(nextAltitude >> 24), aircraft.Value, 15))
        {
            if (flareDiversion) Diverted = true;
            else if (aircraftCanTakeHit)
            {
                HitAircraft = true;
                Frame = 1;
                return true;
            }
        }
        X = nextX;
        Y = nextY;
        altitude = (uint)nextAltitude;
        return true;
    }

    internal static CdBallisticRound CreateBlast(uint x, uint y, int elevation)
    {
        return new CdBallisticRound(x, y, elevation, 0, 0, 0, kind: CdProjectileKind.Blast) { Frame = 1 };
    }

    private static bool ReachedAircraft(uint x, uint y, int elevation, CdAircraftPose aircraft, int vertical,
        int horizontal = 0x01400000)
    {
        int dx = unchecked((int)(x - aircraft.X)), dy = unchecked((int)(y - aircraft.Y));
        int dz = (elevation - aircraft.Eye) >> 1;
        return (dx ^ (dx >> 31)) <= horizontal && (dy ^ (dy >> 31)) <= horizontal &&
            (dz ^ (dz >> 31)) <= vertical;
    }

    private void SteerHeading(int bearing, int limit)
    {
        int diff = bearing - Heading;
        if (diff == 0) return;
        int signedDiff = unchecked((sbyte)diff);
        int rcr = (diff >> 1) & 255;
        int step = Math.Min(limit, signedDiff < 0 ? (-rcr) & 255 : rcr);
        Heading = (Heading + (signedDiff < 0 ? -step : step)) & 255;
    }

    private int Guide(CdTargetTables aim, CdGroundTarget target)
    {
        int west = unchecked((int)(X - target.X));
        int north = unchecked((int)(Y - target.Y));
        SteerHeading(aim.Bearing(west, north), 20);
        // Heading updated by SteerHeading using DOS SUB/RCR sign flag.
        int elevated = Elevation < 250 ? Elevation + 3 : Elevation;
        int delta = target.Elevation - elevated;
        if (delta > 4) return Math.Min(255, elevated + 8);
        if (delta >= 0 || age < 6) return elevated;
        uint a = (uint)(west ^ (west >> 31)), b = (uint)(north ^ (north >> 31));
        uint distance = Math.Max(a, b) + (Math.Min(a, b) >> 1);
        int ticks = (int)(unchecked(distance << 1) / 0x04000000u);
        int correction = ticks == 0 ? ~delta : ~delta / ticks;
        return Math.Max(0, elevated - ((correction + 3) & 255));
    }
}

internal sealed class CdTargetTables
{
    private const int ObjectGlyphs = 0x24e68;
    private const int Sectors = 0x24eb1;
    private const int Bearings = 0x24ed1;
    private const int Sines = 0x37710;
    private readonly byte[] image;

    private CdTargetTables(byte[] image) { this.image = image; }

    internal static CdTargetTables Read(string path)
    {
        byte[] image = CdExecutableData.ReadPrefix(path, Sines + 0xa04);
        return image == null ? null : new CdTargetTables(image);
    }

    internal int Bearing(int west, int north)
    {
        int quadrant = (north < 0 ? 4 : 0) | (west < 0 ? 2 : 0);
        int x = west ^ (west >> 31);
        int y = north ^ (north >> 31);
        if (x <= y)
        {
            quadrant++;
            int temp = x;
            x = y;
            y = temp;
        }
        int direction = BitConverter.ToInt32(image, Sectors + quadrant * 4);
        int denominator = x >> 10;
        if (denominator != 0) direction ^= image[Bearings + y / denominator];
        return (~((direction + 1) >> 1)) & 255;
    }

    internal int ObjectGlyph(int kind)
    {
        return kind >= 0 && kind < 6 ? image[ObjectGlyphs + kind] : 0;
    }

    internal static uint ApproximateRange(int west, int north)
    {
        int x = west ^ (west >> 31), y = north ^ (north >> 31);
        return (uint)Math.Max(x, y) + (uint)(Math.Min(x, y) >> 1);
    }

    internal int Depth(int east, int south, uint heading)
    {
        int sine, cosine;
        ViewBasis(heading, out sine, out cosine);
        return HighWord(east >> 1, sine) - HighWord(south >> 1, cosine);
    }

    internal void ViewBasis(uint heading, out int sine, out int cosine)
    {
        int index = (int)(heading >> 23) * 4;
        uint step = heading << 9;
        int fraction = (int)(step >> 1), inverse = (int)(~step >> 1);
        sine = Interpolate(index, fraction, inverse);
        cosine = Interpolate(index + 0x200, fraction, inverse);
    }

    internal static int Velocity(int depth, int elevationDifference)
    {
        return (elevationDifference << 23) / ((int)((uint)depth >> 25) + 1) + (int)((uint)depth >> 5);
    }

    internal int DirectionStep(int heading, int speed, bool cosine)
    {
        int value = BitConverter.ToInt32(image, Sines + heading * 8 + (cosine ? 0x200 : 0));
        return HighWord(speed, value);
    }

    internal int DirectionAt(int sample, bool cosine = false)
    {
        return BitConverter.ToInt32(image, Sines + sample * 4 + (cosine ? 0x200 : 0));
    }

    private int Interpolate(int offset, int fraction, int inverse)
    {
        int first = BitConverter.ToInt32(image, Sines + offset);
        int second = BitConverter.ToInt32(image, Sines + offset + 4);
        return unchecked((HighWord(first, inverse) + HighWord(second, fraction)) << 1);
    }

    private static int HighWord(int a, int b) { return (int)(((long)a * b) >> 32); }
}

internal sealed class DirectFlight
{
    // One map cell occupies 22 fractional bits. Heading wraps after one unsigned turn.
    internal const int TicksPerSecond = 15;
    private const int FuelOutDeadline = -270;
    private const int CrashDuration = 100;
    private const int Cell = 1 << 22;
    private const int CyclicLimit = 350;
    private const int CollectiveStep = 16;
    private const int MaximumCollective = 240;
    private const int PedalStep = 0x400000;
    private const int YawLimit = 0x4000000;
    private const int SideLimit = 0x1000000;
    private const int ForwardLimit = 0x1800000;
    private const int ReverseLimit = -0xC00000;
    private static readonly int[] Sines = new int[512];
    private static readonly int[] Cosines = new int[512];

    private readonly DirectTerrainData map;
    private readonly CdWindWindow[] winds;
    private readonly CdWindGust gust;
    private readonly CdMissionSetup stores;
    private readonly CdTargetTables targetTables;
    private readonly int[] ammunition;
    private int weapon = 2;
    private readonly CdGroundTarget wingman;
    private int rocketOffset = 0x01800000;
    private int chaff, flares;
    private bool chaffRequested, flareRequested;
    private bool aircraftHitLastTick;
    private bool missileWarningForNextUpdate;
    internal bool AutomaticChaff { get; set; }
    internal bool AutomaticFlares { get; set; }
    private int reticleFrame = 1;
    private byte demoTriggerCount;
    private CdBallisticRound cameraMissile;
    internal bool MissileCameraEnabled = true;
    private static readonly string LevelCameraRolls = Convert.ToBase64String(new byte[192]);
    private readonly List<CdBallisticRound> ballisticRounds = new List<CdBallisticRound>();
    internal readonly IList<CdBallisticRound> BallisticRounds;
    private readonly CdBallisticRound[] projectileSlots = new CdBallisticRound[CdBallisticRound.TransientSlotCount];
    internal readonly CdGroundTarget[] FuelTargets = new CdGroundTarget[0];
    internal readonly CdGroundTarget[] GroundTargets = new CdGroundTarget[0];
    internal int GroundTargetsRemaining { get; private set; }
    private int objectivesRemaining;
    internal int ObjectivesRemaining { get { return objectivesRemaining; } }
    internal int ObjectiveCount { get; private set; }
    private readonly int enemyCount;
    private int? flyAway;
    private int? crashCountdown;
    private bool crashGroundImpactBlasted;
    private int crashLastBlastTick = -100;
    private int combatRandom = CdWindGust.DefaultInitialRandomState;
    internal CdWeather Weather { get; private set; }
    internal bool WeatherChanged { get; private set; }
    private double timerPhase;
    private int escortReactionTicks;
    private readonly sbyte[] systemHealth;
    private readonly bool supportsObjectiveCompletion;
    private readonly bool hasPlayerSlot;
    // A mission with a player object occupies slot 61, the last candidate for transient allocation.
    private int ProjectileSlotCount { get { return projectileSlots.Length - (hasPlayerSlot ? 1 : 0); } }
    internal bool GroundTargetsChanged { get; private set; }
    internal CdFlightSound SoundEvents { get; private set; }
    internal readonly List<CdFlightAudioCue> AudioCues = new List<CdFlightAudioCue>();
    internal int ExplosionSoundBand { get; private set; }
    internal CdRadioCall RadioCalls { get; private set; }
    private bool escortLossAnnounced;
    private int announcedSystemFailures;
    private static readonly CdRadioCall[] SystemFailureCalls =
    {
        CdRadioCall.YawFailure, CdRadioCall.EngineFailure, CdRadioCall.SystemFailure,
        CdRadioCall.RocketFailure, CdRadioCall.SystemFailure, CdRadioCall.CannonFailure
    };
    internal int? Airframe { get; private set; }
    private int flightTicks;
    private bool fuelDeadlineReached;
    internal bool MissionAborted { get; private set; }
    private int impactUntil;
    private int shakeInterrupts;
    internal int ScreenShake { get; private set; }
    private uint x, y, heading;
    private int eye, radar, collective;
    private CdAircraftPose? demoInitialPose;
    internal bool AltitudeStabilizer = true;
    internal bool MixRotorWithCyclic = true;
    internal bool StealthMode = true;
    private int lift = 5;
    private int verticalTrend;
    private int forward, lateral, roll, pitch, yaw, playerSine, playerCosine;
    private CdAircraftPose? playerObjectPose;
    private int engineGaugeValue = 15;
    private uint previousX, previousY, previousHeading;
    private int previousEye, previousRoll, previousPitch;
    private int lastDx, lastDy, lastHeadingDelta, lastEyeDelta, lastRollDelta, lastPitchDelta;

    internal void CaptureViewMotion(bool continuous)
    {
        lastDx = continuous ? unchecked((int)(x - previousX)) : 0;
        lastDy = continuous ? unchecked((int)(y - previousY)) : 0;
        lastHeadingDelta = continuous ? unchecked((int)(heading - previousHeading)) : 0;
        lastEyeDelta = continuous ? eye - previousEye : 0;
        lastRollDelta = continuous ? roll - previousRoll : 0;
        lastPitchDelta = continuous ? pitch - previousPitch : 0;
    }

    static DirectFlight()
    {
        for (int i = 0; i < Sines.Length; i++)
        {
            double angle = i * (2 * Math.PI / Sines.Length);
            Sines[i] = (int)(Math.Sin(angle) * Int32.MaxValue);
            Cosines[i] = (int)(Math.Cos(angle) * Int32.MaxValue);
        }
    }

    internal DirectFlight(DirectTerrainData map, CdMission mission = null, CdFlightDemo demo = null,
        int weatherProjectionLayers = 0, bool initialStealth = true)
        : this(map, mission == null ? 300 : mission.StartX, mission == null ? 800 : mission.StartY,
            mission == null ? 0 : mission.StartHeading, mission == null ? null : mission.Winds)
    {
        if (mission != null)
        {
            combatRandom = gust == null ? map.ReadInitialRandomState() : gust.InitialRandomState;
            StealthMode = initialStealth;
            stores = mission.Setup;
            Airframe = stores.EnduranceSetting;
            chaff = stores.EquipmentPair[0] & 255;
            flares = stores.EquipmentPair[1] & 255;
            ammunition = (int[])stores.WeaponLoads.Clone();
            systemHealth = Array.ConvertAll(stores.SystemSettings, preset => unchecked((sbyte)(preset - 1)));
            DisableFailedWeapons();
            GroundTargets = Array.ConvertAll(mission.GroundPlacements, placement =>
            {
                combatRandom = CdWindGust.AdvanceRandom(combatRandom);
                return new CdGroundTarget(map, placement, mission.UsesFuelSprite(placement), unchecked((byte)combatRandom));
            });
            FuelTargets = Array.FindAll(GroundTargets, target => target.IsFuel);
            wingman = Array.FindLast(GroundTargets, target => target.IsEscort);
            targetTables = map.ReadTargetTables();
            GroundTargetsRemaining = GroundTargets.Length;
            supportsObjectiveCompletion = mission.SupportsObjectiveCompletion;
            hasPlayerSlot = mission.PlayerPlacement != null;
            ObjectiveCount = objectivesRemaining = mission.ObjectiveCount;
            enemyCount = mission.EnemyCount;
            // Run opening cockpit draw at mission spawn before demo pose injection, matching DOS.
            if (mission.Weather.Length > 0)
            {
                Weather = new CdWeather(mission.Weather, map.Palette, map.HasWater)
                    { ProjectionLayers = weatherProjectionLayers };
                WeatherChanged = Weather.UpdateBackground(0, 0, ref combatRandom);
            }
            // The opening cockpit draw advances the mission objects before accepting input.
            UpdateActors();
            if (Weather != null) WeatherChanged |= Weather.UpdateForeground(0, 0, ref combatRandom);
            // The opening CD cockpit update samples wind at time zero before the interactive loop.
            int? startupWind = ApplyWind(0, heading);
            if (startupWind.HasValue) Weather.SetWind(startupWind.Value);
            int startSample = (int)(heading >> 23);
            playerSine = targetTables == null ? Sines[startSample] : targetTables.DirectionAt(startSample);
            playerCosine = targetTables == null ? Cosines[startSample] : targetTables.DirectionAt(startSample, true);
            if (demo != null) StartDemo(demo);
        }
    }

    internal DirectFlight(DirectTerrainData map, int startX, int startY, int startHeading, CdWindWindow[] winds = null)
    {
        BallisticRounds = ballisticRounds.AsReadOnly();
        this.map = map;
        this.winds = winds ?? new CdWindWindow[0];
        if (this.winds.Length > 0) gust = map.ReadWindGust();
        x = (uint)startX * Cell;
        y = (uint)startY * Cell;
        heading = (uint)startHeading << 24;
        eye = Math.Min(255, SurfaceHeight() + 4);
        radar = eye - SurfaceHeight();
        StorePose();
    }

    internal void AdjustCollective(int direction)
    {
        collective = Clamp(collective + direction * CollectiveStep, 0, MaximumCollective);
    }

    internal void CutCollective() { collective = 0; }

    internal void StartDemo(CdFlightDemo demo)
    {
        // The DOS loader replaces the live pose and leaves the saved position and altitude intact.
        if (!demoInitialPose.HasValue) demoInitialPose = new CdAircraftPose(x, y, eye);
        x = demo.Start.X;
        y = demo.Start.Y;
        eye = demo.Start.Eye;
        heading = demo.Heading;
        forward = lateral = yaw = roll = pitch = 0;
        StorePose();
    }

    internal int CollectivePercent { get { return collective * 100 / MaximumCollective; } }
    internal void CycleWeapon(int direction)
    {
        if (stores == null) return;
        SelectWeapon((weapon + stores.WeaponLoads.Length + direction) % stores.WeaponLoads.Length);
    }

    internal void SelectWeapon(int slot)
    {
        if (stores == null) return;
        weapon = slot;
        demoTriggerCount = 0;
    }

    internal void LaunchRocketPair(CdGroundTarget target, int? projectedDepth = null)
    {
        if (ammunition == null || FlightEnded) return;
        // The CD refreshes the saved pose before dispatching this post-flight key.
        var launchPose = new CdAircraftPose(x, y, eye);
        for (int shot = 0; shot < 2 && ammunition[1] > 0 &&
            BallisticRounds.Count < ProjectileSlotCount; shot++)
        {
            AddProjectile(LaunchMissile(CdProjectileKind.Rocket, target, launchPose, projectedDepth));
            ammunition[1]--;
            QueueWeaponSound(CdFlightSound.RocketLaunch);
        }
    }
    internal uint WorldX { get { return x; } }
    internal uint WorldY { get { return y; } }
    internal int RadarAltitude { get { return Math.Max(0, 2 * radar - 10); } }
    internal int FlightTicks { get { return flightTicks; } }
    internal long? FuelTicks
    {
        // The first DOS cockpit draw consumes one fuel tick before the interactive loop starts.
        get { return stores == null ? (long?)null : Math.Max(FuelOutDeadline, (long)stores.TimeBudget - 1 - flightTicks); }
    }
    internal int FuelGaugeRows
    {
        get
        {
            long? fuel = FuelTicks;
            if (!fuel.HasValue || (fuel.Value < 0 && (flightTicks & 1) == 0)) return 0;
            return (int)Math.Min(22, (Math.Max(0L, fuel.Value + 4L * pitch) >> 8) + 1);
        }
    }
    internal int LiftGaugeRows { get { return Math.Min(22, (lift >> 3) + 1); } }
    internal int EngineGaugeRows { get { return Math.Min(22, (engineGaugeValue >> 3) + 1); } }
    internal int RotorIncrement { get { return 0x4000 + Math.Min(0x8000, engineGaugeValue << 8); } }
    internal bool TurretWarning { get { return GroundTargets.Any(target => target.Active && target.ThreatensPlayer); } }
    internal bool FuelExhausted { get { return FuelTicks < 0; } }
    internal bool MissionSucceeded { get { return FlightEnded && !AircraftLost && objectivesRemaining == 0; } }
    internal bool MissionEnding { get { return !MissionAborted && flyAway > 0; } }
    internal bool AircraftLost { get { return crashCountdown.HasValue; } }
    internal int CrashFallTicks { get { return CrashDuration - crashCountdown.GetValueOrDefault(CrashDuration); } }
    internal bool FlightEnded { get { return MissionAborted || fuelDeadlineReached || flyAway == 0 || crashCountdown == 0; } }
    internal bool EnginePowered { get { return !FlightEnded && !AircraftLost && (stores == null ? collective > 0 : lift > 0); } }

    internal void AbortMission()
    {
        if (stores != null && !FlightEnded) MissionAborted = true;
    }

    internal CdFlightDebrief Debrief()
    {
        if (stores == null) return new CdFlightDebrief();
        int cleared = ObjectiveCount - ObjectivesRemaining;
        // The DOS tally stops counting an enemy once its body is replaced by an explosion.
        int destroyedEnemies = GroundTargets.Count(target => target.CountsAsEnemy && !target.Active);
        int enemyPercent = ScorePercent(destroyedEnemies, enemyCount);
        int objectivesPercent = ScorePercent(cleared, ObjectiveCount);
        int completionBonus = cleared == ObjectiveCount ? 1500 : 0;
        int survivalPercent = AircraftLost ? 0 : ScorePercent(Airframe.Value + 1, stores.EnduranceSetting + 1);
        int weaponsPercent = ScorePercent(WeightedStores(ammunition), WeightedStores(stores.WeaponLoads));
        int fuelPercent = ScorePercent(Math.Max(0L, FuelTicks.Value), stores.TimeBudget);
        // The CD latches escort loss in the actor update, after processing the initial hit.
        bool escortLost = escortLossAnnounced;
        // The CD tally adds each percentage once, then awards an extra sixteen times aircraft survival.
        int score = AircraftLost ? 0 : 100 * cleared + completionBonus + objectivesPercent +
            17 * survivalPercent + enemyPercent + 32 * destroyedEnemies + weaponsPercent + fuelPercent;
        if (cleared == ObjectiveCount && escortLost)
            score = Math.Max(0, score - 1000);
        return new CdFlightDebrief { Score = score, Cleared = cleared, Objectives = ObjectiveCount,
            DestroyedEnemies = destroyedEnemies, SurvivalPercent = survivalPercent, EnemyPercent = enemyPercent, WeaponsPercent = weaponsPercent,
            ObjectivesPercent = objectivesPercent,
            FuelPercent = fuelPercent, EnemiesRemaining = enemyCount - destroyedEnemies, EscortLost = escortLost,
            AircraftLost = AircraftLost, Sunk = AircraftLost && map.HasWater && eye <= 1 };
    }

    private static int ScorePercent(long remaining, int total)
    {
        return total == 0 ? 100 : (int)(100L * remaining / total);
    }

    private static int WeightedStores(int[] loads)
    {
        return (loads[0] >> 7) + (loads[1] >> 3) + loads[2] + loads[3] + loads[4] + loads[5];
    }
    internal void RequestCountermeasure(bool flare)
    {
        if (flare) flareRequested = true;
        else chaffRequested = true;
    }

    internal void ClearCountermeasureRequests() { chaffRequested = flareRequested = false; }
    internal void DriveCockpit(CockpitSpring spring)
    {
        spring.Tick(forward, lateral, eye - previousEye, roll - previousRoll, pitch - previousPitch,
            YawDegreesPerSecond, RecentImpact || ObjectImpact || ScreenShake != 0);
    }

    internal double YawDegreesPerSecond { get { return yaw * (360.0 * TicksPerSecond / 4294967296.0); } }
    internal bool RecentImpact { get { return flightTicks < impactUntil; } }
    internal bool ObjectImpact { get; private set; }

    internal void Step(int longitudinal, int bank, int pedal, PlacementMarker[] objects = null,
        bool triggerHeld = false, bool triggerPressed = false, CdGroundTarget cannonTarget = null, CdGroundTarget missileTarget = null,
        bool updateVerticalGauge = true, uint? weatherViewHeading = null, CdDemoFrame? demoFrame = null,
        Action<Camera, CdGroundTarget[]> sampleTurretVisibility = null, Point? analogCyclic = null,
        int analogPedal = 0, int simulationSpeedPercent = 100, bool useSimulationTimer = true,
        bool sampleMissileWarning = true, Func<CdGroundTarget, int?> projectedTargetDepth = null)
    {
        SoundEvents = CdFlightSound.None;
        AudioCues.Clear();
        ExplosionSoundBand = 0;
        RadioCalls = CdRadioCall.None;
        WeatherChanged = false;
        TargetLockDisrupted = false;
        if (FlightEnded) return;
        if (stores != null && flightTicks == 0) QueueRadioSound(CdRadioCall.MissionStart);
        if (stores != null && (flightTicks & 31) == 0)
        {
            for (int system = SystemFailureCalls.Length - 1; system >= 0; system--)
            {
                int flag = 1 << system;
                if ((announcedSystemFailures & flag) != 0 || !SystemFailed(system)) continue;
                announcedSystemFailures |= flag;
                QueueRadioSound(SystemFailureCalls[system]);
            }
        }
        if (useSimulationTimer) AdvanceTimer(100.0 / (TicksPerSecond * simulationSpeedPercent));
        // The original collision fallback uses the pose saved at the end of the last update.
        var safePose = demoInitialPose ?? new CdAircraftPose(x, y, eye);
        StorePose();
        demoInitialPose = null;
        bool fuelDeadlineThisUpdate = FuelTicks == FuelOutDeadline;
        if (demoFrame.HasValue) collective = Clamp(demoFrame.Value.Lift - 5, 0, MaximumCollective);
        lift = FuelExhausted && !fuelDeadlineThisUpdate ? Math.Max(0, lift - 1)
            : demoFrame.HasValue ? demoFrame.Value.Lift : collective + 5;
        flightTicks++;
        uint windViewHeading = weatherViewHeading ?? heading;
        int? weatherWind = stores == null ? ApplyWind(flightTicks, windViewHeading) : null;
        int weatherYaw = yaw >> 23, weatherLateral = lateral;
        if (Weather != null) WeatherChanged = Weather.UpdateBackground(flightTicks, weatherYaw, ref combatRandom);
        // The Hellfire seeker reads the selected slot even after it has cleared.
        var retainedTarget = missileTarget ?? cannonTarget;
        bool incomingWarning = missileWarningForNextUpdate;
        UpdateProjectiles(retainedTarget, safePose);
        UpdateActors(missileTarget != null && missileTarget.Active ? missileTarget : null, safePose);
        if (cameraMissile != null && cameraMissile.Frame != 0) ClearMissileCamera();
        // The DOS panel latches contacts after the object update for the following flight update.
        if (sampleMissileWarning)
        {
            missileWarningForNextUpdate = HasMissileWarning();
            if (missileWarningForNextUpdate && !incomingWarning) QueueRadioSound(CdRadioCall.MissileWarning);
        }
        if (sampleTurretVisibility != null) sampleTurretVisibility(Snapshot(), GroundTargets);
        if (fuelDeadlineThisUpdate)
        {
            // The last DOS loop updates objects, then branches to debrief before moving the aircraft.
            fuelDeadlineReached = true;
            return;
        }
        if (AircraftLost)
        {
            if (--crashCountdown == 0) return;
            lift = 0;
            shakeInterrupts = 10; // DOS 0x1B2AC: continuous violent crash shudder every tick
            bool spawnCrashBlast = (combatRandom & 15) == 0;
            if (!demoFrame.HasValue)
            {
                // In interactive flight, guarantee a fireball on ground impact and periodic blasts during chase view
                // so unlucky RNG runs never produce a silent, explosion-free sink.
                if (!crashGroundImpactBlasted && eye <= SurfaceHeight() + 8)
                {
                    crashGroundImpactBlasted = true;
                    spawnCrashBlast = true;
                }
                else if (crashCountdown <= 56 && flightTicks - crashLastBlastTick >= 16)
                {
                    spawnCrashBlast = true;
                }
            }
            if (spawnCrashBlast)
            {
                crashLastBlastTick = flightTicks;
                SpawnBlast(previousX, previousY, Math.Min(255, previousEye + 1));
            }
            longitudinal = bank = 0;
        }
        else if (MissionEnding)
        {
            if (--flyAway == 0) return;
            lift = 254;
            if (eye <= 250) eye += 4;
            longitudinal = eye >= 230 ? 1 : 0;
            // The CD overrides cyclic input but still processes the pedals and trigger.
            bank = 0;
        }
        int speedDrag = lift <= 16 ? 3 : 5;
        bool useRecordedCyclic = demoFrame.HasValue && !AircraftLost && !MissionEnding;
        Point cyclic = analogCyclic.GetValueOrDefault();
        if (AircraftLost || MissionEnding) cyclic = Point.Empty;
        int cyclicSide = useRecordedCyclic ? demoFrame.Value.Roll : bank == 0 ? cyclic.X : bank * CyclicLimit;
        int cyclicForward = useRecordedCyclic ? demoFrame.Value.Pitch : longitudinal == 0 ? cyclic.Y : -longitudinal * CyclicLimit;
        int cyclicLoad = cyclicForward >> 5;
        engineGaugeValue = Math.Min(200, lift * 3 + (cyclicLoad ^ (cyclicLoad >> 31)));
        if (SystemFailed(1)) engineGaugeValue >>= 1;
        int forwardLimit = SystemFailed(1) ? 0x800000 : ForwardLimit;
        int reverseLimit = SystemFailed(1) ? -0x400000 : ReverseLimit;
        forward = Clamp(Damp(forward, speedDrag) - cyclicForward * 2048, reverseLimit, forwardLimit);
        int lateralLimit = MixRotorWithCyclic ? SideLimit >> 1 : SideLimit;
        lateral = Clamp(Damp(lateral, speedDrag) + cyclicSide * 2048, -lateralLimit, lateralLimit);
        roll = Clamp(Damp(roll, speedDrag - 1) + ((cyclicSide + 8) >> 4), -133, 133);
        pitch = Clamp(Damp(pitch, speedDrag - 2) + ((16 - cyclicForward) >> 5), -33, 33);
        int yawDrift = SystemFailed(0) && !AircraftLost ? 0x600000 : 0;
        int cyclicYaw = MixRotorWithCyclic ? cyclicSide * 16384 : 0;
        if (!demoFrame.HasValue && pedal == 0)
            yaw += analogPedal << 14;
        // The keyboard pedals act after the CD's assisted yaw limiter.
        yaw = Clamp(Damp(yaw, speedDrag - 1) + yawDrift + cyclicYaw, -YawLimit, YawLimit) + pedal * PedalStep;

        // The CD uses this update's pitch and the position before movement for a new shot.
        if (demoFrame.HasValue)
        {
            // The CD merges recorded presses, but the cannon reads the held-key state.
            demoTriggerCount |= demoFrame.Value.TriggerCount;
            if (weapon == 0)
            {
                demoTriggerCount = 0;
                triggerPressed = false;
            }
            else
            {
                triggerPressed = demoTriggerCount != 0;
                if (triggerPressed) demoTriggerCount--;
            }
        }
        UpdateTrigger(triggerHeld, triggerPressed, cannonTarget, missileTarget,
            safePose, projectedTargetDepth);
        // The damaged targeting system drops the lock after the weapon dispatch.
        TargetLockDisrupted = IsTargetLockDisrupted();
        if (stores != null && ContactsMissionObject())
            ReboundFromCdStrike(safePose.X, safePose.Y, safePose.Eye, true);
        else
            UpdateAltitude(lift, safePose.X, safePose.Y, safePose.Eye);
        heading = unchecked(heading + (uint)yaw);
        int angle = (int)(heading >> 23);
        int sine = targetTables == null ? Sines[angle] : targetTables.DirectionAt(angle);
        int cosine = targetTables == null ? Cosines[angle] : targetTables.DirectionAt(angle, true);
        playerSine = sine;
        playerCosine = cosine;
        uint nextX = unchecked(x + (uint)(HighWord(forward, sine) + HighWord(lateral, cosine)));
        uint nextY = unchecked(y + (uint)(HighWord(lateral, sine) - HighWord(forward, cosine)));
        if ((nextX != x || nextY != y) && HitsObject(nextX, nextY, objects))
            Rebound(true);
        else
        {
            x = nextX;
            y = nextY;
        }
        if (stores != null)
            weatherWind = ApplyWind(flightTicks, windViewHeading);
        DeployAutomaticCountermeasures(incomingWarning, safePose);
        // The CD dispatches the manual release key after flight, including during the departure and crash countdowns.
        var releasePose = new CdAircraftPose(x, y, eye);
        byte key = demoFrame.HasValue ? demoFrame.Value.Key : (byte)0;
        if (chaffRequested || key == 0x27) DropCountermeasure(CdProjectileKind.Chaff, ref chaff, releasePose);
        if (flareRequested || key == 0x28) DropCountermeasure(CdProjectileKind.Flare, ref flares, releasePose);
        ClearCountermeasureRequests();
        // The DOS HUD saves the latest eye height even when the instrument group skips its filter.
        if (updateVerticalGauge) verticalTrend = UpdateVerticalTrend(verticalTrend, eye - previousEye);
        if (Weather != null)
        {
            WeatherChanged |= Weather.UpdateForeground(weatherYaw, weatherLateral, ref combatRandom);
            if (weatherWind.HasValue) Weather.SetWind(weatherWind.Value);
        }
    }

    private void UpdateActors(CdGroundTarget selectedTarget = null, CdAircraftPose? actorPose = null)
    {
        bool chaffActive = BallisticRounds.Any(round => round.Kind == CdProjectileKind.Chaff);
        var pose = actorPose ?? new CdAircraftPose(x, y, eye);
        if (hasPlayerSlot) { playerObjectPose = new CdAircraftPose(pose.X, pose.Y, Math.Min(255, pose.Eye + 1)); combatRandom = CdWindGust.AdvanceRandom(combatRandom); }
        GroundTargetsChanged = false;
        foreach (var target in GroundTargets)
        {
            if (target.Resolved) continue;
            bool active = target.Active;
            bool hadExplosion = target.ExplosionFrame >= 0;
            bool escortDefending = target.IsEscort && !target.EscortDown && escortReactionTicks > 0;
            if (escortDefending) escortReactionTicks--;
            if (target.Update(map, targetTables, pose.X, pose.Y, pose.Eye, combatRandom, stores == null ? 0 : stores.TerrainMode,
                (int)(heading >> 23), GroundTargets, StealthMode, chaffActive, selectedTarget, weapon == 5, escortDefending, playerSine, playerCosine))
            {
                GroundTargetsChanged = true;
                if (active && !target.Active) GroundTargetsRemaining--;
                if (!hadExplosion && target.ExplosionFrame >= 0) QueueBlastSound(target.X, target.Y, target.Elevation);
                bool canSpawnBlast = target.StartsSeparateBlast && BallisticRounds.Count < ProjectileSlotCount;
                if (canSpawnBlast) SpawnBlast(target.X, target.Y, target.SeparateBlastElevation);
                if (!AircraftLost && (target.ReportsGroundVehicleLoss || target.ReportsPursuitLoss ||
                    (canSpawnBlast && !target.UsesPursuitMovement && !target.IsFriendly && target.IsObjective)))
                    QueueRadioSound(CdRadioCall.ObjectiveHit);
                if (target.Resolved && target.IsObjective && --objectivesRemaining == 0 && supportsObjectiveCompletion && !AircraftLost)
                {
                    flyAway = 100;
                    QueueRadioSound(CdRadioCall.ObjectivesCleared);
                }
            }
            QueueRadioSound(target.EscortRadioCall);
            if (target.EscortDown && !escortLossAnnounced)
            {
                escortLossAnnounced = true;
                ammunition[5] = 0;
                QueueRadioSound(CdRadioCall.EscortDown);
            }
            // DOS actors continue evaluating attacks during departure and crash countdowns.
            if (stores != null)
            {
                if (stores.AlternateObjectMode)
                {
                    var alternate = target.FindAlternateTarget(targetTables, GroundTargets);
                    if (alternate != null)
                    {
                        if (alternate.IsEscort && escortReactionTicks == 0) escortReactionTicks = 20;
                        else LaunchEnemyProjectile(target, target.AlternateAttackHeading, alternate);
                    }
                }
                if (target.MissileHeading.HasValue)
                    LaunchEnemyProjectile(target, target.MissileHeading.Value, target.SupportTarget);
            }
            combatRandom = CdWindGust.AdvanceRandom(combatRandom);
        }
    }

    internal void AdvanceTimer(double elapsedSeconds)
    {
        if (stores == null || FlightEnded || elapsedSeconds <= 0) return;
        timerPhase += elapsedSeconds * CdTimer.TicksPerSecond;
        while (timerPhase >= 1)
        {
            timerPhase -= 1;
            combatRandom = CdTimer.AdvanceRandom(combatRandom);
            if (shakeInterrupts > 0)
                ScreenShake = --shakeInterrupts == 0 ? 0 : combatRandom & 3;
        }
    }

    private void UpdateProjectiles(CdGroundTarget guidedTarget, CdAircraftPose? aircraftPose = null)
    {
        var aircraft = aircraftPose ?? new CdAircraftPose(x, y, eye);
        bool flareActive = BallisticRounds.Any(round => round.Kind == CdProjectileKind.Flare);
        aircraftHitLastTick = false;
        // DOS reserves transient object slots 140 through 61 and visits them in that order.
        for (int i = 0; i < ProjectileSlotCount; i++)
        {
            var round = projectileSlots[i];
            if (round == null) continue;
            bool inFlight = round.Frame == 0;
            bool flareDiversion = flareActive && (combatRandom & 12) != 0;
            Action<CdGroundTarget> artilleryBlast = null;
            if (inFlight && round.Kind == CdProjectileKind.Artillery &&
                round.Age == CdBallisticRound.ArtilleryImpactAge - 1)
            {
                QueueWeaponSound(CdFlightSound.ArtilleryImpact, 0, new CdAircraftPose(round.X, round.Y, round.Elevation));
                artilleryBlast = SpawnArtilleryBlast;
            }
            if (!round.Update(map, GroundTargets, targetTables, guidedTarget, aircraft, flareDiversion,
                !AircraftLost && !MissionEnding, combatRandom, artilleryBlast, hasPlayerSlot ? playerObjectPose : null))
            {
                projectileSlots[i] = null;
                ballisticRounds.Remove(round);
                if (round.Kind == CdProjectileKind.Flare)
                    flareActive = BallisticRounds.Any(item => item.Kind == CdProjectileKind.Flare);
            }
            if (inFlight && round.Kind == CdProjectileKind.Artillery)
            {
                if (round.Age == CdBallisticRound.ArtilleryWarningAge) QueueRadioSound(CdRadioCall.ArtilleryWarning);
                if (round.Age == CdBallisticRound.ArtilleryIncomingAge) QueueWeaponSound(CdFlightSound.ArtilleryIncoming, 0, new CdAircraftPose(round.X, round.Y, round.Elevation));
                if (round.Frame > 0)
                {

                    shakeInterrupts = 5;
                    if (round.HitAircraft)
                    {
                        aircraftHitLastTick = true;
                        QueueWeaponSound(CdFlightSound.AircraftHit);
                        Airframe = 0;
                        if (!AircraftLost) crashCountdown = CrashDuration;
                        shakeInterrupts = 10;
                    }
                }
            }
            else if (round.HitAircraft)
            {
                aircraftHitLastTick = true;
                QueueWeaponSound(CdFlightSound.AircraftHit);
                QueueBlastSound(round.X, round.Y, round.Elevation);
                ApplyDamage(2);
            }
            else if (inFlight && round.IsMissile && round.Frame > 0) QueueBlastSound(round.X, round.Y, round.Elevation);
            if (stores != null) combatRandom = CdWindGust.AdvanceRandom(combatRandom);
        }
    }

    internal bool UpdateProjectedSlotDepths(Camera camera, PlacementMarker[] placements, int[] depths,
        bool assignSlots = false, HashSet<int> foregroundDepths = null)
    {
        bool tied = false;
        foreach (var placement in placements)
        {
            if (placement.ObjectSlot == 0 || placement.GroundTargetIndex < 0) continue;
            var actor = GroundTargets[placement.GroundTargetIndex];
            if (assignSlots) actor.ObjectSlot = placement.ObjectSlot;
            if (!actor.Resolved)
                tied |= RecordProjectedDepth(camera, actor.X, actor.Y, placement.ObjectSlot, depths, foregroundDepths);
        }
        if (hasPlayerSlot) tied |= RecordProjectedDepth(camera, x, y, 61, depths, foregroundDepths);
        for (int i = 0; i < ProjectileSlotCount; i++)
        {
            var round = projectileSlots[i];
            if (round != null)
                tied |= RecordProjectedDepth(camera, round.X, round.Y, round.ObjectSlot, depths, foregroundDepths);
        }
        return tied;
    }

    private static bool RecordProjectedDepth(Camera camera, uint x, uint y, int slot, int[] depths,
        HashSet<int> foregroundDepths)
    {
        int depth = depths[slot] = Terrain.ProjectObjectDepth(camera, x, y);
        return foregroundDepths != null && depth > 0 && depth <= 0x3fffffff && !foregroundDepths.Add(depth);
    }

    private void SpawnArtilleryBlast(CdGroundTarget target)
    {
        SpawnBlast(target.X, target.Y, target.Elevation);
    }

    internal void AddProjectile(CdBallisticRound round)
    {
        int slot = Array.IndexOf(projectileSlots, null, 0, ProjectileSlotCount);
        if (slot < 0) return;
        projectileSlots[slot] = round;
        round.ObjectSlot = 140 - slot;
        ballisticRounds.Add(round);
    }

    private void SpawnBlast(uint blastX, uint blastY, int elevation)
    {
        if (BallisticRounds.Count >= ProjectileSlotCount) return;
        AddProjectile(CdBallisticRound.CreateBlast(blastX, blastY, elevation));
        QueueBlastSound(blastX, blastY, elevation);
    }

    private void QueueBlastSound(uint blastX, uint blastY, int elevation)
    {
        int band = (int)(CdTargetTables.ApproximateRange(unchecked((int)(x - blastX)), unchecked((int)(y - blastY))) >> 29);
        if (band > 4) return;
        if ((SoundEvents & CdFlightSound.Explosion) == 0 || band < ExplosionSoundBand) ExplosionSoundBand = band;
        QueueWeaponSound(CdFlightSound.Explosion, band, new CdAircraftPose(blastX, blastY, elevation));
    }

    private void QueueWeaponSound(CdFlightSound sound, int attenuationBand = 0, CdAircraftPose? origin = null)
    {
        SoundEvents |= sound;
        AudioCues.Add(new CdFlightAudioCue(sound, attenuationBand, origin));
    }

    private void QueueRadioSound(CdRadioCall radio)
    {
        if (radio == CdRadioCall.None) return;
        RadioCalls |= radio;
        AudioCues.Add(new CdFlightAudioCue(radio));
    }

    private void LaunchEnemyProjectile(CdGroundTarget target, int bearing, CdGroundTarget assignedTarget)
    {
        bool convoyRound = target.TurretProjectile == CdProjectileKind.ConvoyRound;
        bool support = target.TurretProjectile == CdProjectileKind.SupportMissile;
        if (BallisticRounds.Count >= ProjectileSlotCount ||
            (!target.TracksPlayerWithTurret && !target.UsesPursuitMovement && !convoyRound && !support && assignedTarget == null &&
            (combatRandom & 12) != 0 && BallisticRounds.Any(round =>
            round.Kind == CdProjectileKind.Chaff || (CdBallisticRound.IsEnemyProjectile(round.Kind) && round.Frame == 0)))) return;
        int elevation = convoyRound || support || target.UsesPursuitMovement
            ? target.PursuitLaunchElevation ?? target.Elevation :
            (target.Elevation + (target.IsShip ? 8 : 6)) & 255;
        int? velocity = convoyRound ? 0x06000000 : (int?)null;
        if (target.TurretProjectile == CdProjectileKind.EnemyShell && targetTables != null)
        {
            var aim = assignedTarget;
            uint aimX = aim == null ? x : aim.X, aimY = aim == null ? y : aim.Y;
            int aimElevation = aim == null ? eye : aim.Elevation;
            int west = unchecked((int)(target.X - aimX)), north = unchecked((int)(target.Y - aimY));
            bearing = targetTables.Bearing(west, north);
            uint halfRange = Math.Max(1u, CdTargetTables.ApproximateRange(west, north) >> 1);
            int heightDifference = unchecked((sbyte)(aimElevation - elevation)) >> 1;
            int reciprocal = unchecked((int)(UInt32.MaxValue / halfRange));
            velocity = unchecked((int)halfRange + (int)(((long)(heightDifference << 24) * reciprocal) >> 7));
        }
        AddProjectile(new CdBallisticRound(target.X, target.Y, elevation,
            0, Sines[bearing * 2], Cosines[bearing * 2], velocity, kind: target.TurretProjectile, heading: bearing)
            {
                SupportTarget = assignedTarget,
                // The pursuit launch uses the CD descending rocket update and ROCK.RLE.
                UsesPursuitRocket = target.UsesPursuitMovement && target.TurretProjectile == CdProjectileKind.EnemyMissile
            });
    }

    private void DeployAutomaticCountermeasures(bool incomingWarning, CdAircraftPose savedPose)
    {
        if (!AutomaticFlares && !AutomaticChaff) return;
        bool turretThreat = GroundTargets.Any(target => target.ThreatensPlayer);
        if (incomingWarning || (!turretThreat && aircraftHitLastTick))
        {
            if (AutomaticFlares && eye > 10 && !BallisticRounds.Any(round => round.Kind == CdProjectileKind.Flare))
                DropCountermeasure(CdProjectileKind.Flare, ref flares, savedPose);
        }
        else if (turretThreat && AutomaticChaff && eye > 20 &&
            !BallisticRounds.Any(round => round.Kind == CdProjectileKind.Chaff))
            DropCountermeasure(CdProjectileKind.Chaff, ref chaff, savedPose);
    }

    internal bool MissileWarningLatched { get { return missileWarningForNextUpdate; } }
    internal void ResetMissileWarning() { missileWarningForNextUpdate = false; }

    internal IEnumerable<CdBallisticRound> RadarContacts()
    {
        foreach (var round in projectileSlots)
            if (round != null && round.IsRadarContact) yield return round;
    }

    internal bool HasMissileWarning()
    {
        int angle = (int)(heading >> 23);
        int sine = Sines[angle], cosine = Cosines[angle];
        if (targetTables != null) targetTables.ViewBasis(heading, out sine, out cosine);
        foreach (var round in RadarContacts())
        {
            Point contact;
            if (CdTacticalMap.TryMissileWarning(round, x, y, sine, cosine, out contact)) return true;
        }
        return false;
    }

    private void DropCountermeasure(CdProjectileKind kind, ref int storesRemaining, CdAircraftPose pose)
    {
        if (storesRemaining == 0 || BallisticRounds.Count >= ProjectileSlotCount) return;
        storesRemaining--;
        AddProjectile(new CdBallisticRound(pose.X, pose.Y, pose.Eye, 0, 0, 0, kind: kind));
    }

    private bool SystemFailed(int system)
    {
        return systemHealth != null && systemHealth[system] < 0;
    }

    internal bool CanSelectTarget { get { return !SystemFailed(2); } }
    internal bool LeftDisplayFailed { get { return SystemFailed(6); } }
    internal bool RightDisplayFailed { get { return SystemFailed(7); } }
    internal int DamageWarningMask
    {
        get
        {
            int mask = 0;
            for (int i = 0; i < 6; i++)
                if (SystemFailed(i)) mask |= 1 << i;
            return mask;
        }
    }
    internal bool TargetLockDisrupted { get; private set; }
    private bool IsTargetLockDisrupted() { return SystemFailed(4) && (combatRandom & 0x1c) == 0; }

    private void DisableFailedWeapons()
    {
        if (SystemFailed(3)) ammunition[1] = 0;
        if (SystemFailed(5)) ammunition[0] = 0;
    }

    private void ApplyDamage(int minimumDamage)
    {
        if (!Airframe.HasValue || AircraftLost || MissionEnding) return;
        shakeInterrupts = 10;
        uint mixed = unchecked((uint)combatRandom + x);
        unchecked
        {
            systemHealth[mixed & 7]--;
            systemHealth[(mixed & 255) >> 5]--;
        }
        DisableFailedWeapons();
        combatRandom = unchecked((int)((mixed >> 8) | (mixed << 24)));
        int remaining = Airframe.Value - (minimumDamage + (combatRandom & 3));
        Airframe = Math.Max(0, remaining);
        if (remaining < 0) crashCountdown = CrashDuration;
    }

    private void UpdateTrigger(bool held, bool pressed, CdGroundTarget cannonTarget, CdGroundTarget missileTarget,
        CdAircraftPose launchPose, Func<CdGroundTarget, int?> projectedTargetDepth)
    {
        reticleFrame = 1;
        if (ammunition == null || !(pressed || (weapon == 0 && held))) return;
        // DOS sets the trigger frame before dispatching the selected weapon handler.
        reticleFrame = 2;
        if (ammunition[weapon] == 0) return;
        if (BallisticRounds.Count >= ProjectileSlotCount) return;
        if (weapon == 5)
        {
            LaunchWingmanMissile();
            return;
        }
        if (weapon == 4)
        {
            if (missileTarget == null) return;
            uint targetX = missileTarget.X, targetY = missileTarget.Y;
            int surface = (map.HeightAt(targetX >> 22, targetY >> 22) * 2) & 255;
            AddProjectile(new CdBallisticRound(targetX, targetY, Math.Min(255, surface + 11),
                0, 0, 0, kind: CdProjectileKind.Artillery));
            ammunition[weapon]--;
            QueueRadioSound(CdRadioCall.ArtilleryAcknowledged);
            return;
        }
        var aimTarget = weapon == 0 ? cannonTarget : missileTarget;
        int? depth = weapon <= 1 && aimTarget != null && projectedTargetDepth != null
            ? projectedTargetDepth(aimTarget) : null;
        var round = weapon == 0 ? LaunchCannonRound(cannonTarget, launchPose, depth) : LaunchMissile(
            weapon == 3 ? CdProjectileKind.Stinger : (CdProjectileKind)weapon, missileTarget, launchPose, depth);
        AddProjectile(round);
        QueueWeaponSound(weapon == 0 ? CdFlightSound.Cannon :
            weapon == 1 ? CdFlightSound.RocketLaunch : CdFlightSound.MissileLaunch);
        if (round.Kind == CdProjectileKind.Hellfire || round.Kind == CdProjectileKind.Stinger) cameraMissile = round;
        int rounds = weapon == 0 ? 2 : 1;
        ammunition[weapon] = Math.Max(0, ammunition[weapon] - rounds);
    }

    private void LaunchWingmanMissile()
    {
        if (wingman == null || wingman.Resolved)
        {
            ammunition[weapon] = 0;
            return;
        }
        int sample = wingman.Heading * 2;
        int sine = targetTables == null ? Sines[sample] : targetTables.DirectionAt(sample);
        int cosine = targetTables == null ? Cosines[sample] : targetTables.DirectionAt(sample, true);
        AddProjectile(new CdBallisticRound(wingman.X, wingman.Y, wingman.Elevation, 0, sine, cosine,
            kind: CdProjectileKind.Hellfire, heading: wingman.Heading));
        ammunition[weapon]--;
        QueueWeaponSound(CdFlightSound.MissileLaunch, 1, new CdAircraftPose(wingman.X, wingman.Y, wingman.Elevation));
    }

    private CdBallisticRound LaunchCannonRound(CdGroundTarget target, CdAircraftPose launchPose, int? projectedDepth)
    {
        int angle = (int)(heading >> 24) * 2;
        int? velocity = null;
        if (targetTables != null)
        {
            if (target != null && (target.Active || projectedDepth.HasValue))
            {
                int east = unchecked((int)(target.X - x));
                int south = unchecked((int)(target.Y - y));
                int depth = projectedDepth ?? targetTables.Depth(east, south, heading);
                if (projectedDepth.HasValue || (depth > 0 && depth <= 0x3fffffff))
                {
                    angle = (target.LastProjectedBearing ??
                        targetTables.Bearing(unchecked(-east), unchecked(-south))) * 2;
                    velocity = CdTargetTables.Velocity(depth, target.Elevation - launchPose.Eye);
                }
            }
        }
        int sine = targetTables == null ? Sines[angle] : targetTables.DirectionAt(angle);
        int cosine = targetTables == null ? Cosines[angle] : targetTables.DirectionAt(angle, true);
        return new CdBallisticRound(launchPose.X, launchPose.Y, launchPose.Eye, pitch, sine, cosine, velocity);
    }

    internal void ClearMissileCamera() { cameraMissile = null; }

    internal Camera TacticalCamera(CdGroundTarget target)
    {
        uint viewX, viewY;
        int viewEye, bearing;
        int? targetRange = null;
        if (MissileCameraEnabled && cameraMissile != null && cameraMissile.Frame == 0 && BallisticRounds.Contains(cameraMissile))
        {
            viewX = cameraMissile.X;
            viewY = cameraMissile.Y;
            viewEye = cameraMissile.Elevation;
            bearing = cameraMissile.Heading;
        }
        else
        {
            if (target == null || targetTables == null) return null;
            int west = unchecked((int)(x - target.X)), north = unchecked((int)(y - target.Y));
            bearing = target.LastProjectedBearing ?? targetTables.Bearing(west, north);
            int depth = target.LastProjectedDepth ?? targetTables.Depth(unchecked(-west), unchecked(-north), heading);
            targetRange = depth >> 20;
            const int offset = 0x10000000;
            viewX = unchecked(target.X - (uint)targetTables.DirectionStep(bearing, offset, false));
            viewY = unchecked(target.Y + (uint)targetTables.DirectionStep(bearing, offset, true));
            viewEye = target.Elevation;
        }
        uint viewHeading = (uint)bearing << 24;
        int sample = bearing * 2;
        return new Camera {
            xRaw = viewX, yRaw = viewY, nativeEye = (viewEye >> 1) + 1, RawEye = viewEye,
            headingRaw = viewHeading,
            TargetCameraRange = targetRange,
            sine = CameraDirection(sample),
            cosine = CameraDirection(sample, true),
            skyPhase = (int)((unchecked(~viewHeading - 0x30000000u) >> 23) & 0x1fe),
            rolls = LevelCameraRolls
        };
    }

    private CdBallisticRound LaunchMissile(CdProjectileKind kind, CdGroundTarget target, CdAircraftPose launchPose,
        int? projectedDepth = null)
    {
        int course = (int)(heading >> 23);
        int sine = targetTables == null ? Sines[course] : targetTables.DirectionAt(course);
        int cosine = targetTables == null ? Cosines[course] : targetTables.DirectionAt(course, true);
        bool stinger = kind == CdProjectileKind.Stinger;
        bool guided = kind == CdProjectileKind.Hellfire || stinger;
        int offset = guided ? 0x03000000 : 0x01000000;
        rocketOffset = -rocketOffset;
        uint launchX = unchecked(launchPose.X + (uint)(HighWord(rocketOffset, cosine) - HighWord(offset, sine)));
        uint launchY = unchecked(launchPose.Y + (uint)(HighWord(rocketOffset, sine) + HighWord(offset, cosine)));
        int bearing = (int)(unchecked(heading + (guided ? 0u : 0x00800000u)) >> 24);
        int? verticalVelocity = null;
        if (!guided && targetTables != null)
        {
            if (target != null && (target.Active || projectedDepth.HasValue))
            {
                int depth = projectedDepth ?? targetTables.Depth(unchecked((int)(target.X - x)),
                    unchecked((int)(target.Y - y)), heading);
                if (projectedDepth.HasValue || (depth > 0 && depth <= 0x3fffffff))
                    verticalVelocity = ((target.Elevation - launchPose.Eye) << 23) / ((int)((uint)depth >> 24) + 1)
                        + (int)((uint)depth >> 4);
            }
        }
        int sample = bearing * 2;
        int flightSine = targetTables == null ? Sines[sample] : targetTables.DirectionAt(sample);
        int flightCosine = targetTables == null ? Cosines[sample] : targetTables.DirectionAt(sample, true);
        return new CdBallisticRound(launchX, launchY, launchPose.Eye, pitch, flightSine, flightCosine,
            aimVelocity: verticalVelocity, kind: kind, heading: bearing) { StingerTarget = stinger ? target : null };
    }

    internal static int UpdateVerticalTrend(int trend, int eyeDelta)
    {
        // The gauge quantizes eye displacement in pairs and wraps the sum as a signed byte.
        int input = (eyeDelta >> 1) << 2;
        return unchecked((sbyte)(input + trend)) >> 1;
    }

    private bool HitsObject(uint nextX, uint nextY, PlacementMarker[] objects)
    {
        if (objects == null) return false;
        foreach (var item in objects)
        {
            if (item.CollisionRadius == 0) continue;
            double dx = unchecked((int)(nextX - ((uint)item.X << 22))) / (double)Cell;
            double dy = unchecked((int)(nextY - ((uint)item.Y << 22))) / (double)Cell;
            if (dx * dx + dy * dy > item.CollisionRadius * item.CollisionRadius) continue;
            int top = 2 * (map.HeightAt(item.X, item.Y) + item.Height) + 1;
            if (eye <= top) return true;
        }
        return false;
    }

    private void Rebound(bool objectImpact)
    {
        forward = -forward >> 1;
        lateral = -lateral;
        eye = (Math.Min(255, eye + 4) + eye) >> 1;
        impactUntil = flightTicks + TicksPerSecond;
        ObjectImpact = objectImpact;
    }

    private bool ContactsMissionObject()
    {
        foreach (var target in GroundTargets)
        {
            if (target.Active && WithinObjectContact(x, y, eye, target.X, target.Y, target.Elevation))
                return true;
        }
        return false;
    }

    internal static bool WithinObjectContact(uint x, uint y, int eye, uint targetX, uint targetY, int targetEye)
    {
        int dz = (eye - targetEye) >> 1;
        int dx = unchecked((int)(x - targetX));
        int dy = unchecked((int)(y - targetY));
        return (dz ^ (dz >> 31)) <= 12 &&
            (dx ^ (dx >> 31)) <= 0x1000000 && (dy ^ (dy >> 31)) <= 0x1000000;
    }

    private void ReboundFromCdStrike(uint safeX, uint safeY, int safeEye, bool objectImpact)
    {
        x = safeX;
        y = safeY;
        eye = safeEye;
        if (AircraftLost || MissionEnding) return;

        Rebound(objectImpact);
        int sample = combatRandom & 3;
        if (sample < 2) QueueRadioSound(sample == 0 ? CdRadioCall.TerrainImpactA : CdRadioCall.TerrainImpactB);
        ApplyDamage(0);
    }

    // Integrate the mission wind in map space, independently of camera heading and frame rate.
    internal PointF MistOffset { get; private set; }

    private int? ApplyWind(int tick, uint weatherHeading)
    {
        foreach (var wind in winds)
        {
            if (tick < wind.Start || tick > wind.End) continue;
            double radians = wind.Heading * (Math.PI / 128.0);
            double drift = wind.Strength / (32.0 * TicksPerSecond * 1024.0);
            MistOffset = new PointF(MistOffset.X + (float)(Math.Sin(radians) * drift),
                MistOffset.Y - (float)(Math.Cos(radians) * drift));
            int angle = (int)(unchecked(((uint)wind.Heading << 24) - heading) >> 23);
            int sample = 4;
            if (gust != null)
            {
                if (stores == null) sample = gust.NextSample();
                else
                {
                    combatRandom = CdWindGust.AdvanceRandom(combatRandom);
                    sample = gust.Sample(combatRandom);
                }
            }
            sample <<= 18;
            int sine = targetTables == null ? Sines[angle] : targetTables.DirectionAt(angle);
            int cosine = targetTables == null ? Cosines[angle] : targetTables.DirectionAt(angle, true);
            forward += HighWord(sample, (int)(((long)cosine * wind.Strength) >> 7));
            lateral += HighWord(sample, (int)(((long)sine * wind.Strength) >> 7));
            if (Weather == null) return null;
            int viewAngle = (int)(unchecked(((uint)wind.Heading << 24) - weatherHeading) >> 23);
            int viewSine = targetTables == null ? Sines[viewAngle] : targetTables.DirectionAt(viewAngle);
            return unchecked((sbyte)HighWord((int)((uint)sample >> 16), viewSine));
        }
        return null;
    }

    private int SurfaceHeight()
    {
        return ((map.HeightAt(x >> 22, y >> 22) * 2) + 1) & 255;
    }

    internal static int UnstabilizedLift(int lift, int forward, int pitch, int roll)
    {
        int forwardStep = forward >> 21;
        int speed = forwardStep ^ (forwardStep >> 31);
        int adjusted = Math.Min(255, Math.Max(0, lift - 5) + speed);
        int pitchRows = (pitch * 3) >> 3;
        int pitchLoss = Math.Abs(pitchRows);
        if (pitchRows > 0 && forwardStep < 0) pitchLoss = Math.Max(0, pitchLoss - speed);
        adjusted = Math.Max(0, adjusted - pitchLoss);
        int rollLoss = (roll ^ (roll >> 31)) >> 4;
        return Math.Min(255, Math.Max(0, adjusted - rollLoss) + 5);
    }

    private void UpdateAltitude(int lift, uint safeX, uint safeY, int safeEye)
    {
        int surface = SurfaceHeight();
        int clearance = eye - surface;
        if (clearance <= 0)
        {
            if (clearance >= -2)
            {
                // The CD's shallow terrain correction writes the adjusted height as a byte.
                eye = stores == null ? Math.Min(255, surface + 1) : (surface + 1) & 255;
                return;
            }

            if (stores == null) Rebound(false);
            else ReboundFromCdStrike(safeX, safeY, safeEye, false);
            return;
        }

        if (clearance <= 6)
        {
            if (lift <= 6)
            {
                forward = lateral = roll = pitch = yaw = 0;
                radar = clearance;
                if (stores != null && map.IsWaterCell(x >> 22, y >> 22))
                {
                    eye = Math.Max(0, safeEye - 1);
                    if (eye <= 3) ReboundFromCdStrike(safeX, safeY, eye, false);
                }
                else if (stores != null)
                    eye = (eye + safeEye) >> 1;
                return;
            }
            eye = Math.Min(255, eye + 1);
        }
        int effectiveLift = AltitudeStabilizer ? lift : UnstabilizedLift(lift, forward, pitch, roll);
        int error = effectiveLift - ((clearance + radar + 1) >> 1);
        radar = clearance;
        if (error > 0) eye = Math.Min(255, eye + 2 + (error >> 3));
        if (error < 0) eye = Math.Max(0, eye - 3 - (-error >> (AltitudeStabilizer ? 3 : 2)));
        eye = (eye + safeEye) >> 1;
    }

    private static int HighWord(int value, int fraction) { return (int)(((long)value * fraction) >> 32); }
    private static int Damp(int value, int shift) { return value - ((value >> shift) | (value > 0 ? 1 : 0)); }
    private static int Clamp(int value, int low, int high) { return Math.Max(low, Math.Min(high, value)); }

    private void StorePose()
    {
        previousX = x;
        previousY = y;
        previousHeading = heading;
        previousEye = eye;
        previousRoll = roll;
        previousPitch = pitch;
    }

    internal static byte[] HudHorizonOffsets(int bank, int pitch)
    {
        const int firstColumnPair = 122 / 2;
        const int centerColumnPair = 82;
        var rows = new byte[44];
        for (int i = 0; i < rows.Length; i++)
        {
            int distance = firstColumnPair + i - centerColumnPair;
            int offset = (Math.Abs(distance) * bank + 128) >> 8;
            rows[i] = unchecked((byte)(pitch + (distance < 0 ? -offset : offset)));
        }
        return rows;
    }

    internal static byte[] SceneRollOffsets(int bank)
    {
        var rows = new byte[192];
        for (int column = 0; column < 96; column++)
        {
            rows[column] = unchecked((byte)-(((96 - column) * bank + 128) >> 8));
            rows[96 + column] = unchecked((byte)((column * bank + 128) >> 8));
        }
        return rows;
    }

    // Keep the integer camera for CD visibility, instruments and simulation queries.
    private static double ViewTilt(int roll, int pitch, CdCockpitView view, out int bank)
    {
        bank = roll;
        double tilt = pitch;
        switch (view)
        {
            case CdCockpitView.Left: bank = 4 * pitch; tilt = -roll / 4.0; break;
            case CdCockpitView.Right: bank = -4 * pitch; tilt = roll / 4.0; break;
            case CdCockpitView.Rear: bank = -roll; tilt = -pitch; break;
        }
        double limit = Math.Max(0, 33 - Math.Abs(bank) / 4.0);
        return Math.Max(-limit, Math.Min(limit, tilt));
    }

    internal void SmoothView(Camera camera, MotionPhase phase, CdCockpitView view)
    {
        // Limit each pose before smoothing. Clipping the interpolated pitch instead
        // introduces a sudden stop when the aircraft reaches its bank-dependent limit.
        int priorBank, startBank, endBank;
        double prior = ViewTilt(previousRoll - lastRollDelta, previousPitch - lastPitchDelta, view, out priorBank);
        double start = ViewTilt(previousRoll, previousPitch, view, out startBank);
        double end = ViewTilt(roll, pitch, view, out endBank);
        camera.BankSlope = (float)(phase.Value(startBank, endBank, startBank - priorBank) / 256);
        camera.ViewPitch = (float)phase.Value(start, end, start - prior);
        camera.ViewEye = (float)(1 + phase.Value(previousEye, eye, lastEyeDelta) * 0.5);
    }

    internal Camera Snapshot(double fraction = 1, CdCockpitView view = CdCockpitView.Forward)
    {
        return Snapshot(new MotionPhase(fraction, false), view);
    }

    internal Camera Snapshot(MotionPhase phase, CdCockpitView view)
    {
        uint flightHeading = phase.Position(previousHeading, heading, lastHeadingDelta);
        uint viewHeading = flightHeading;
        int viewRoll = (int)Math.Round(phase.Value(previousRoll, roll, lastRollDelta));
        int viewPitch = (int)Math.Round(phase.Value(previousPitch, pitch, lastPitchDelta));
        int forwardRoll = viewRoll;
        switch (view)
        {
            case CdCockpitView.Left:
                viewHeading = unchecked(flightHeading - 0x40000000u);
                viewRoll = viewPitch << 2;
                viewPitch = -forwardRoll >> 2;
                break;
            case CdCockpitView.Right:
                viewHeading = unchecked(flightHeading + 0x40000000u);
                viewRoll = -viewPitch << 2;
                viewPitch = forwardRoll >> 2;
                break;
            case CdCockpitView.Rear:
                viewHeading = unchecked(flightHeading + 0x80000000u);
                viewRoll = -viewRoll;
                viewPitch = -viewPitch;
                break;
        }
        int sine, cosine;
        var cameraTables = map.ReadTargetTables();
        if (cameraTables != null)
        {
            cameraTables.ViewBasis(viewHeading, out sine, out cosine);
        }
        else
        {
            double angle = viewHeading * (2 * Math.PI / 4294967296.0);
            sine = (int)(Math.Sin(angle) * Int32.MaxValue);
            cosine = (int)(Math.Cos(angle) * Int32.MaxValue);
        }
        int viewEye = (int)Math.Round(phase.Value(previousEye, eye, lastEyeDelta));
        int pitchLimit = 33 - Math.Abs(viewRoll) / 4;
        int pitchRows = Clamp(viewPitch, -pitchLimit, pitchLimit);
        int bankRows = viewRoll * 96 / 256;
        byte[] rolls = SceneRollOffsets(viewRoll);
        return new Camera {
            xRaw = phase.Position(previousX, x, lastDx), yRaw = phase.Position(previousY, y, lastDy),
            sine = sine, cosine = cosine,
            headingRaw = flightHeading, nativeViewHeading = view == CdCockpitView.Forward ? (uint?)null : viewHeading,
            skyPhase = (int)((unchecked(~viewHeading - 0x30000000u) >> 23) & 0x1fe),
            nativeEye = (viewEye >> 1) + 1, RawEye = viewEye, nativePitch = pitchRows, nativeBank = bankRows,
            skyBias = pitchRows, rolls = Convert.ToBase64String(rolls),
            horizonRows = Convert.ToBase64String(HudHorizonOffsets(viewRoll, pitchRows)),
            altitude = RadarAltitude,
            altitudeFill = (radar >> 2) + 1,
            verticalTrend = verticalTrend,
            weapon = stores == null ? (int?)null : weapon,
            ammunition = ammunition == null ? 0u : (uint)ammunition[weapon],
            reticleFrame = reticleFrame,
            chaff = chaff, flares = flares,
            flightX = lateral >> 19, flightY = (-forward) >> 19,
            speed = Math.Max(forward ^ (forward >> 31), lateral ^ (lateral >> 31)) >> 17
        };
    }

    internal Camera ChaseCamera(Camera pose, CdGroundTarget visual)
    {
        int playerEye = pose.RawEye ?? (pose.nativeEye.Value - 1) * 2;
        visual.UpdatePlayerSprite(pose.xRaw, pose.yRaw, playerEye, pose.headingRaw, FlightTicks);
        uint viewHeading = unchecked(pose.headingRaw - (uint)(yaw << 2));
        if (AircraftLost || MissionEnding) viewHeading = unchecked(viewHeading - 0xa0000000u);
        int angle = (int)(viewHeading >> 23);
        int sine = CameraDirection(angle), cosine = CameraDirection(angle, true);
        const int pullback = 0x0c800000;
        uint chaseX = unchecked(pose.xRaw - (uint)HighWord(pullback, sine));
        uint chaseY = unchecked(pose.yRaw + (uint)HighWord(pullback, cosine));
        int surface = ((map.HeightAt(chaseX >> 22, chaseY >> 22) << 1) & 255);
        int viewEye = Math.Max(playerEye, Math.Min(255, surface + 12));
        return new Camera {
            xRaw = chaseX, yRaw = chaseY, headingRaw = pose.headingRaw, nativeViewHeading = viewHeading,
            skyPhase = (int)((unchecked(~viewHeading - 0x30000000u) >> 23) & 0x1fe),
            sine = sine, cosine = cosine, nativeEye = (viewEye >> 1) + 1, RawEye = viewEye,
            nativeBank = pose.nativeBank, rolls = pose.rolls, PlayerSpritePitch = pitch
        };
    }

    internal CdAircraftPose CaptureFixedCamera()
    {
        int angle = (int)(heading >> 23);
        const int distance = 0x02800000;
        uint cameraX = unchecked(x - (uint)HighWord(distance, CameraDirection(angle)));
        uint cameraY = unchecked(y + (uint)HighWord(distance, CameraDirection(angle, true)));
        int surface = (map.HeightAt(x >> 22, y >> 22) << 1) & 255;
        return new CdAircraftPose(cameraX, cameraY, Math.Min(255, surface + 10));
    }

    internal Camera FixedCamera(Camera pose, CdGroundTarget visual, CdAircraftPose camera)
    {
        int playerEye = pose.RawEye ?? (pose.nativeEye.Value - 1) * 2;
        visual.UpdatePlayerSprite(pose.xRaw, pose.yRaw, playerEye, pose.headingRaw, FlightTicks);
        int west = unchecked((int)(pose.xRaw - camera.X)), north = unchecked((int)(pose.yRaw - camera.Y));
        int bearing = targetTables == null ? (int)(pose.headingRaw >> 24) : (targetTables.Bearing(west, north) + 128) & 255;
        uint viewHeading = (uint)bearing << 24;
        return new Camera {
            xRaw = camera.X, yRaw = camera.Y, nativeEye = (camera.Eye >> 1) + 1, RawEye = camera.Eye,
            headingRaw = pose.headingRaw, nativeViewHeading = viewHeading,
            sine = CameraDirection(bearing * 2), cosine = CameraDirection(bearing * 2, true),
            skyPhase = (int)((unchecked(~viewHeading - 0x30000000u) >> 23) & 0x1fe),
            rolls = LevelCameraRolls
        };
    }

    private int CameraDirection(int angle, bool cosine = false)
    {
        return targetTables == null ? (cosine ? Cosines[angle] : Sines[angle]) : targetTables.DirectionAt(angle, cosine);
    }
}

internal struct CdFlightDebrief
{
    internal int Score, Cleared, Objectives, DestroyedEnemies, SurvivalPercent, EnemyPercent, WeaponsPercent, FuelPercent;
    internal int ObjectivesPercent;
    internal int EnemiesRemaining;
    internal bool EscortLost;
    internal bool Sunk;
    internal bool AircraftLost, CampaignSetback;
}

internal enum QualityPreset
{
    Original,
    Enhanced,
    Custom
}

internal enum LightingMode { Original, Enhanced, Cinematic }
internal enum SunPosition { Mission, Sunrise, Morning, Midday, Sunset, Night }

internal enum DistanceFogMode { Original, Enhanced, Volumetric }

internal sealed class ModernEngineSettings
{
    internal string TerrainDetail = "Ultra (GPU)";
    internal int RenderHeightLimit = 2160;
    internal bool GpuPresentation = true;
    internal bool GpuTerrain = true;
    internal bool SmoothTerrain = false;
    internal bool CdQualityArtwork = true;
    internal const DistanceFogMode DefaultFog = DistanceFogMode.Volumetric;
    internal DistanceFogMode DistanceFog = DefaultFog;
    internal const LightingMode DefaultLighting = LightingMode.Cinematic;
    internal LightingMode Lighting = DefaultLighting;
    internal DrawDistanceMode DrawDistance = DrawDistanceMode.Infinite;
    internal bool WidescreenCockpit = true;
    internal bool CockpitLighting = true;
    internal int CockpitInertiaPercent = 100;
    internal bool VSync = true;
    internal bool HudFpsCounter = true;
    internal bool MinimalHud;
    internal bool ModernWater = true;
    internal bool TrueColorWater = true;
    internal bool Clouds = true;
    internal bool Haze = true;
    internal bool WaterReflections = true;
    internal bool Sound = true;
    internal bool Music = true;
    internal MusicSynthMode MusicSynth = MusicSynthMode.SoundFont;
    internal bool SmoothAudio = true;
    internal bool SpatialAudio = true;
    internal bool Controller = false;
    internal bool AlternateKeyboard = false;
    internal bool AltitudeStabilizer = true;
    internal bool MixRotorWithCyclic = true;
    internal bool StealthMode = false;
    internal bool UnlockAllMissions = false;
    internal int FlightSpeedPercent = 100;

    internal QualityPreset DetectQualityPreset(bool includeCockpitEffects = true)
    {
        if (DrawDistance == DrawDistanceMode.Default &&
            Lighting == LightingMode.Original && DistanceFog == DistanceFogMode.Original &&
            !SmoothTerrain &&
            !CdQualityArtwork &&
            !WidescreenCockpit && (!includeCockpitEffects || (!CockpitLighting && CockpitInertiaPercent == 0)) &&
            !ModernWater &&
            !TrueColorWater &&
            MusicSynth == MusicSynthMode.Opl3Fm &&
            !SmoothAudio)
            return QualityPreset.Original;

        if (DrawDistance == DrawDistanceMode.Infinite &&
            Lighting == DefaultLighting && DistanceFog == DefaultFog &&
            !SmoothTerrain &&
            CdQualityArtwork &&
            WidescreenCockpit && (!includeCockpitEffects || (CockpitLighting && CockpitInertiaPercent == 100)) &&
            WaterReflections &&
            ModernWater &&
            TrueColorWater &&
            MusicSynth == MusicSynthMode.SoundFont &&
            SmoothAudio && SpatialAudio)
            return QualityPreset.Enhanced;

        return QualityPreset.Custom;
    }

    internal void ApplyQualityPreset(bool enhanced)
    {
        CockpitLighting = enhanced;
        CockpitInertiaPercent = enhanced ? 100 : 0;
        if (enhanced)
        {
            DrawDistance = DrawDistanceMode.Infinite;
            DistanceFog = DefaultFog;
            Lighting = DefaultLighting;
            SmoothTerrain = false;
            CdQualityArtwork = true;
            WidescreenCockpit = true;
            WaterReflections = true;
            ModernWater = true;
            TrueColorWater = true;
            MusicSynth = MusicSynthMode.SoundFont;
            SmoothAudio = SpatialAudio = true;
        }
        else
        {
            // Classic DOS visuals & audio at modern high-res presentation with retro blocky sprites
            DrawDistance = DrawDistanceMode.Default;
            Lighting = LightingMode.Original;
            DistanceFog = DistanceFogMode.Original;
            SmoothTerrain = false;
            CdQualityArtwork = false;
            WidescreenCockpit = false;
            ModernWater = false;
            TrueColorWater = false;
            MusicSynth = MusicSynthMode.Opl3Fm;
            SmoothAudio = SpatialAudio = false;
        }
    }
}

internal sealed class DirectFlightWindow : Form
{
    private static readonly Keys[] WeaponKeys = { Keys.Z, Keys.X, Keys.C, Keys.V, Keys.B, Keys.N };
    private static readonly Keys[] AlternateWeaponKeys = { Keys.B, Keys.W, Keys.R, Keys.T, Keys.C, Keys.F };
    private static readonly byte[] AlternateWeaponScans = { 0x30, 0x11, 0x13, 0x14, 0x2e, 0x21 };
    private readonly Terrain terrain;
    private readonly Terrain tacticalTerrain;
    private CdWorldSprites[] playerSprites;
    private CdGroundTarget[] playerVisual;
    private byte[] gpuObjectShadows;
    private bool chaseView;
    private int crashCockpitUpdates;
    private bool crashChaseView;
    private CdAircraftPose? fixedCamera;
    private CdAircraftPose? fixedCameraAnchor;
    private bool ExternalViewActive { get { return chaseView || crashChaseView || fixedCamera.HasValue; } }
    private Bitmap tacticalCameraBitmap, tacticalMapBitmap, scaledCockpitCache, cockpitFrameBuffer, cockpitOutputBuffer;
    private Bitmap scaledCockpitSource, scaledCockpitWings;
    private int[] cockpitSrcPixels, cockpitDstPixels;
    private GCHandle cockpitDstHandle;
    private Bitmap sceneOutputBuffer;
    private int[] sceneDstPixels;
    private GCHandle sceneDstHandle;
    private D3d11Presenter d3dPresenter;
    private Bitmap gpuOverlayBitmap;
    private Bitmap forwardCameraCropBitmap;
    private Bitmap forwardCameraMiniBitmap;
    private int[] forwardCameraCropPixels;
    private GCHandle forwardCameraCropHandle;
    private readonly float[] gpuSliceRow0 = new float[2048 * 4];
    private readonly float[] gpuSliceRow1 = new float[2048 * 4];
    private readonly float[] gpuRollsFloat = new float[192];
    private int[] gpuSpritePixels;
    private bool gpuSpriteHasPixels;
    private int gpuRenderW, gpuRenderH, gpuSpriteW, gpuSpriteH;
    private bool ultraDetailSelected;
    private bool idleHooked;
    private readonly SolidBrush panelGaugeBrush = new SolidBrush(Color.Lime);
    private int? tacticalCameraRange;
    private CdFlightDebrief debrief;
    private bool debriefUsesCdText;
    private bool tacticalCameraVisible;
    private readonly DirectTerrainData source;
    private readonly Func<CdFlightDebrief, bool, bool> missionDebrief;
    private DirectFlight flight;
    private Bitmap bitmap;
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage { public IntPtr HWnd; public uint Msg; public IntPtr WParam, LParam; public uint Time; public Point Pt; }
    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out NativeMessage msg, IntPtr hWnd, uint min, uint max, uint remove);
    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint period);
    private bool GpuPresentActive { get { return d3dPresenter != null && d3dPresenter.IsValid && (gpuPresentOption == null || gpuPresentOption.Checked); } }
    private bool GpuTerrainActive { get { return GpuPresentActive && d3dPresenter.HasUploadedTerrain && (gpuTerrainOption == null || gpuTerrainOption.Checked); } }
    private bool SmoothTerrainEnabled { get { return smoothTerrainOption != null && smoothTerrainOption.Checked; } }
    private ToolStripMenuItem cockpitLightOption;
    private TrackBar cockpitInertiaSlider;
    private int InertiaPercent { get { return cockpitInertiaSlider == null ? 0 : cockpitInertiaSlider.Value; } }
    private readonly CockpitSpring cockpitSpring = new CockpitSpring();
    private CockpitOffset cockpitOffset;
    private bool CdQualityArtworkEnabled { get { return cdQualityArtworkOption == null || cdQualityArtworkOption.Checked; } }
    private ToolStripMenuItem spatialAudioOption;
    private bool SmoothAudioEnabled { get { return smoothAudioOption == null || smoothAudioOption.Checked; } }
    private bool GpuVsyncEnabled { get { return vsyncOption == null || vsyncOption.Checked; } }
    private bool highResTimerActive;
    private readonly Timer timer = new Timer { Interval = 15 };
    private string activeDetailName = "Medium";
    private int fpsFrameCount;
    private double fpsWindowStart;
    private double measuredFps;
    private readonly Stopwatch clock = new Stopwatch();
    private readonly string flightTitle;
    private readonly CdFlightDemo demo;
    private int demoFrameIndex;
    private byte demoTargetCount;
    private bool paused;
    private Keys resumeKey;
    private readonly System.Collections.Generic.HashSet<Keys> held = new System.Collections.Generic.HashSet<Keys>();
    private double previous, pending;
    private bool liveDosTimer;
    private double timerThrough;
    private int speedPercent;
    private Camera displayedCamera;
    private bool showCockpit = true;
    private bool showCdCockpit;
    private bool unobstructedView;
    private CdCockpitView cockpitView = CdCockpitView.Forward;
    private readonly Bitmap[] cdCockpits = new Bitmap[5];
    private readonly Bitmap[] cdCockpitWings = new Bitmap[5];
    private readonly bool[] cdCockpitWingsChecked = new bool[5];
    private bool soundEnabled = true;
    private CdOneShotSound.RotorLoop engineSound;
    private CdOneShotSound[] weaponSounds;
    private readonly CdCockpitSoundChannels soundChannels = new CdCockpitSoundChannels();
    private CdOneShotSound[] radioSounds;
    private readonly List<CdFlightAudioCue> audioCues = new List<CdFlightAudioCue>();
    private CdMidiPlayback music;
    private bool? musicOutcome;
    private bool musicLoaded;
    private bool showCdHud;
    private readonly ContextMenuStrip hudMenu;
    private readonly ToolStripMenuItem controllerOption;
    private readonly ToolStripMenuItem alternateKeyboardOption;
    private bool AlternateKeyboard { get { return alternateKeyboardOption != null && alternateKeyboardOption.Checked; } }
    private WindowsController.Buttons previousControllerButtons;
    private int renderHeightLimit = 1080;
    private readonly ToolStripMenuItem horizonOption, instrumentsOption, compassOption, minimalHudOption;
    private readonly ToolStripMenuItem altitudeStabilizerOption, mixRotorOption, stealthOption;
    private readonly ToolStripMenuItem cloudsOption, hazeOption, reflectionsOption;
    private ToolStripMenuItem modernWaterOption, trueColorWaterOption, gpuPresentOption, gpuTerrainOption, smoothTerrainOption, cdQualityArtworkOption, fogMenu, widescreenCockpitOption, smoothAudioOption, vsyncOption, fpsCounterOption;
    private ToolStripMenuItem terrainDetailMenu, renderResolutionMenu, musicSynthMenu, drawDistanceMenu, qualityPresetMenu;
    private DrawDistanceMode activeDrawDistance = DrawDistanceMode.Infinite;
    private MusicSynthMode activeMusicSynth = MusicSynthMode.SoundFont;
    private CdMusicSequence activeMusicSequence;
    private byte[] rotorWaveBytes;
    private int displayedFps = -1;
    private bool showTactical = true;
    private CdDisplayMode leftDisplayMode, rightDisplayMode;
    private bool tacticalPulse;
    private int displayedDamageWarnings;
    private int displayedFuelGauge, displayedLiftGauge, displayedEngineGauge;
    private bool displayedMissileWarning, displayedTurretWarning;
    private readonly Color warmGaugeColor, alarmGaugeColor;
    private bool displayedLeftDisplayFailed, displayedRightDisplayFailed;
    private uint tacticalRange;
    internal uint TacticalRange { get { return tacticalRange; } }
    private int tacticalZoomMotion;
    private CdCockpitHud cdHud;
    private bool showFlightTelemetry;
    private int displayedCollective = -1;
    private int displayedWaterPhase;
    private int displayedShake;
    private bool displayedImpact;
    private bool displayedObjectImpact;
    private readonly PlacementMarker[] scenePlacements;
    private readonly int[] projectedObjectDepths = new int[141];
    private readonly int[] renderObjectDepths = new int[141];
    private readonly HashSet<int> foregroundObjectDepths = new HashSet<int>();
    private readonly PlacementMarker[] navigationPlacements;
    private readonly CdWorldSprites worldSprites;
    private readonly CdWorldSprites[] groundScenery;
    private readonly CdWorldSprites cannonSprites;
    private readonly CdWorldSprites rocketSprites;
    private readonly CdWorldSprites hellfireSprites;
    private readonly CdWorldSprites enemySprites;
    private readonly CdWorldSprites chaffSprites;
    private readonly CdWorldSprites explosionSprites;
    private int navigationIndex = -1;
    private bool hasTargetableTurrets;
    private readonly CdMission missionRecord;
    private int displayedCdSeconds = -1;
    private bool displayedFuelExhausted, displayedFlightEnded;
    private int? displayedAirframe;
    private Bitmap debriefImage;
    private bool debriefLoaded;
    private bool triggerPending;
    private bool rocketPairPending;
    private int targetCyclePending;
    private bool refreshScene;
    private bool first = true;
    private int lastEye, lastSpeed, lastAltitude, lastAltitudeFill, lastTrend, lastPitch, lastFlightX, lastFlightY;
    private string lastHorizonRows;
    private int? lastWeapon;
    private uint lastAmmunition;
    private int lastReticle, lastChaff, lastFlares;
    private uint lastHeading, lastX, lastY;

    private readonly ModernEngineSettings sharedSettings;
    private readonly Action onEmbeddedExit;
    private readonly Action onToggleFullscreen;
    private bool embeddedSessionStarted;
    private bool embeddedExiting;
    private bool standaloneFullscreen;
    private FormBorderStyle standalonePrevBorder;
    private FormWindowState standalonePrevState;
    private Rectangle standalonePrevBounds;

    internal DirectFlightWindow(DirectTerrainData source, CdMission mission = null,
        Func<CdFlightDebrief, bool, bool> missionDebrief = null, CdFlightDemo demo = null, int initialSpeedPercent = 100,
        uint initialTacticalRange = CdTacticalMap.DefaultRange, ModernEngineSettings sharedSettings = null,
        Action onEmbeddedExit = null, Action onToggleFullscreen = null)
    {
        this.sharedSettings = sharedSettings;
        this.onEmbeddedExit = onEmbeddedExit;
        this.onToggleFullscreen = onToggleFullscreen;
        speedPercent = sharedSettings != null ? sharedSettings.FlightSpeedPercent : initialSpeedPercent;
        tacticalRange = initialTacticalRange;
        this.source = source;
        this.missionDebrief = missionDebrief;
        this.demo = demo;
        missionRecord = mission;
        missionSun = InferMissionSun(mission);
        var options = mission == null ? new CdFlightOptions(null) : source.ReadFlightOptions();
        activeDetailName = options.TerrainDetail;
        uint[] distances;
        float[] slopes, biases;
        byte[] terrainData = source.BuildRenderData(options.TerrainDetail.ToUpperInvariant() + ".DTL", out distances, out slopes, out biases);
        terrain = new Terrain(terrainData, source.SkyPalette, source.UsesMissionPalette, source, distances, slopes, biases);
        try { terrain.ConfigureUltraProjection(source.ReadDetailBytes("HIGH.DTL")); } catch { }
        if (mission != null) tacticalTerrain = new Terrain(terrainData, source.SkyPalette, source.UsesMissionPalette, source, distances, slopes, biases);
        ResetFlight(options.StealthMode);
        if (mission != null)
        {
            flight.AutomaticChaff = options.AutoChaff;
            flight.AutomaticFlares = options.AutoFlares;
            flight.MissileCameraEnabled = options.MissileCamera;
            warmGaugeColor = terrain.PaletteColor(MissionPalette.Nearest(source.Palette, 63, 32, 16, 255));
            alarmGaugeColor = terrain.PaletteColor(MissionPalette.Nearest(source.Palette, 63, 16, 16, 255));
            scenePlacements = PlacementMarker.FromMission(mission);
            worldSprites = source.LoadWorldSprites(mission);
            groundScenery = source.LoadGroundScenery(mission);
            cannonSprites = source.LoadCannonSprites();
            chaffSprites = source.LoadChaffSprites();
            rocketSprites = source.LoadMissileSprites("ROCK.RLE");
            hellfireSprites = source.LoadMissileSprites("HELL.RLE");
            enemySprites = source.LoadMissileSprites("STGR.RLE");
            explosionSprites = source.LoadExplosionSprites(mission);
            flight.UpdateProjectedSlotDepths(flight.Snapshot(), scenePlacements, projectedObjectDepths, assignSlots: true);
            navigationPlacements = Array.FindAll(scenePlacements, item => item.TargetSlot != 0 && item.GroundTargetIndex >= 0);
            Array.Sort(navigationPlacements, (left, right) => left.TargetSlot.CompareTo(right.TargetSlot));
            hasTargetableTurrets = Array.Exists(flight.GroundTargets, target => target.TracksPlayerWithTurret && target.CanBeTargeted);
            LoadDefaultCockpit();
        }
        flightTitle = mission == null ? "FeatherHawk" : "FeatherHawk | " + NativeCatalog.DisplayText(mission.Title);
        if (demo != null) flightTitle = "FeatherHawk | " + NativeCatalog.DisplayText(mission.Title) + " (Demo)";
        Text = speedPercent == 100 ? flightTitle : flightTitle + " | " + speedPercent + "% flight speed";
        ClientSize = new Size(960, 540);
        MinimumSize = new Size(480, 310);
        BackColor = Color.Black;
        DoubleBuffered = true;
        KeyPreview = true;
        if (missionRecord != null)
        {
            hudMenu = new ContextMenuStrip();
            minimalHudOption = AddHudOption("Minimal HUD", false);
            minimalHudOption.ShortcutKeyDisplayString = "Shift+H";
            minimalHudOption.CheckedChanged += (sender, args) => { refreshScene = true; };
            horizonOption = AddHudOption("Horizon cue", options.Horizon);
            instrumentsOption = AddHudOption("Flight instruments", options.Instruments);
            compassOption = AddHudOption("Compass", options.Compass);
            var missileCameraOption = AddHudOption("Missile camera", options.MissileCamera);
            missileCameraOption.CheckedChanged += (sender, args) =>
            {
                flight.MissileCameraEnabled = missileCameraOption.Checked;
                refreshScene = true;
            };
            hudMenu.Items.Add(new ToolStripSeparator());
            altitudeStabilizerOption = AddHudOption("Altitude stabilizer", options.AltitudeStabilizer);
            controllerOption = AddHudOption("Controller flight controls", false);
            alternateKeyboardOption = AddHudOption("Alternate CD keyboard", options.AlternateKeyboard);
            alternateKeyboardOption.CheckedChanged += (sender, args) => tacticalZoomMotion = 0;
            mixRotorOption = AddHudOption("Rotor mixed with cyclic", options.MixRotor);
            stealthOption = AddHudOption("Stealth mode", options.StealthMode);
            hudMenu.Items.Add(new ToolStripSeparator());
            AddTerrainDetailMenu(options.TerrainDetail);
            AddRenderResolutionMenu();
            cloudsOption = AddHudOption("Clouds", options.Clouds);
            hazeOption = AddHudOption("Haze", options.Haze);
            reflectionsOption = AddHudOption("Water reflections", options.WaterReflections);
            cloudsOption.CheckedChanged += (sender, args) => refreshScene = true;
            hazeOption.CheckedChanged += (sender, args) => refreshScene = true;
            reflectionsOption.CheckedChanged += (sender, args) => refreshScene = true;
            hudMenu.Items.Add(new ToolStripSeparator());
            AddModernEngineMenu();
            ContextMenuStrip = hudMenu;
        }
        // Use the idle loop's direct present path for Enhanced timer frames too.
        // A deferred WM_PAINT can otherwise present a stale frame after a newer idle frame.
        timer.Tick += (sender, args) => AdvanceAndPresent(Visible && GpuTerrainActive &&
            CurrentQualityPreset(false) == QualityPreset.Enhanced);
        Shown += (sender, args) => StartSession();
    }

    internal void StartEmbedded()
    {
        StartSession();
        Focus();
    }

    private void StartSession()
    {
        if (embeddedSessionStarted) return;
        embeddedSessionStarted = true;
        if (!highResTimerActive && timeBeginPeriod(1) == 0) highResTimerActive = true;
        string gpuErr;
        d3dPresenter = D3d11Presenter.TryCreate(Handle, Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height), out gpuErr);
        if (d3dPresenter != null) UploadGpuTerrain();
        if (gpuPresentOption != null)
        {
            gpuPresentOption.Enabled = d3dPresenter != null;
            gpuPresentOption.Checked = d3dPresenter != null && (sharedSettings == null || sharedSettings.GpuPresentation);
        }
        bool hasGpuTerrain = d3dPresenter != null && d3dPresenter.HasUploadedTerrain;
        if (gpuTerrainOption != null)
        {
            gpuTerrainOption.Enabled = hasGpuTerrain;
            gpuTerrainOption.Checked = hasGpuTerrain && (sharedSettings == null || sharedSettings.GpuTerrain);
        }
        if (smoothTerrainOption != null)
        {
            smoothTerrainOption.Enabled = hasGpuTerrain;
            if (sharedSettings != null) smoothTerrainOption.Checked = sharedSettings.SmoothTerrain;
        }
        if (sharedSettings != null)
        {
            ApplySharedSettings(hasGpuTerrain);
        }
        else
        {
            if (soundEnabled) EnsureSoundAssetsLoaded();
            if (hasGpuTerrain)
            {
                SelectRenderResolutionLimit(2160);
                SelectUltraDetail();
            }
        }
        if (!idleHooked) { Application.Idle += OnApplicationIdle; idleHooked = true; }
        liveDosTimer = missionRecord != null && demo == null;
        clock.Start();
        Advance();
        timer.Start();
    }

    private void ApplySharedSettings(bool hasGpuTerrain)
    {
        if (cdQualityArtworkOption != null) cdQualityArtworkOption.Checked = sharedSettings.CdQualityArtwork;
        SelectDistanceFog(sharedSettings.DistanceFog);
        SelectLighting(sharedSettings.Lighting, sunOverride);
        SelectDrawDistance(sharedSettings.DrawDistance);
        if (widescreenCockpitOption != null) widescreenCockpitOption.Checked = sharedSettings.WidescreenCockpit;
        if (cockpitLightOption != null) cockpitLightOption.Checked = sharedSettings.CockpitLighting;
        if (cockpitInertiaSlider != null) cockpitInertiaSlider.Value = sharedSettings.CockpitInertiaPercent;
        if (vsyncOption != null) vsyncOption.Checked = sharedSettings.VSync;
        if (fpsCounterOption != null) fpsCounterOption.Checked = sharedSettings.HudFpsCounter;
        minimalHudOption.Checked = sharedSettings.MinimalHud;
        if (modernWaterOption != null) modernWaterOption.Checked = sharedSettings.ModernWater;
        if (trueColorWaterOption != null) trueColorWaterOption.Checked = sharedSettings.TrueColorWater;
        if (cloudsOption != null) cloudsOption.Checked = sharedSettings.Clouds;
        if (hazeOption != null) hazeOption.Checked = sharedSettings.Haze;
        if (reflectionsOption != null) reflectionsOption.Checked = sharedSettings.WaterReflections;
        if (controllerOption != null) controllerOption.Checked = sharedSettings.Controller;
        if (alternateKeyboardOption != null) alternateKeyboardOption.Checked = sharedSettings.AlternateKeyboard;
        if (altitudeStabilizerOption != null) altitudeStabilizerOption.Checked = sharedSettings.AltitudeStabilizer;
        if (mixRotorOption != null) mixRotorOption.Checked = sharedSettings.MixRotorWithCyclic;
        if (stealthOption != null) stealthOption.Checked = sharedSettings.StealthMode;
        if (smoothAudioOption != null) smoothAudioOption.Checked = sharedSettings.SmoothAudio;
        if (spatialAudioOption != null) spatialAudioOption.Checked = sharedSettings.SpatialAudio;
        SelectMusicSynth(sharedSettings.MusicSynth);
        soundEnabled = sharedSettings.Sound;
        if (soundEnabled) EnsureSoundAssetsLoaded();
        SelectRenderResolutionLimit(sharedSettings.RenderHeightLimit);
        string wantDetail = sharedSettings.TerrainDetail ?? "Ultra (GPU)";
        if (wantDetail == "Ultra (GPU)" && hasGpuTerrain)
            SelectUltraDetail();
        else
        {
            string dtlName = wantDetail == "Ultra (GPU)" ? "High" : wantDetail;
            try
            {
                uint[] d; float[] sl, bi;
                byte[] det = source.BuildRenderData(dtlName.ToUpperInvariant() + ".DTL", out d, out sl, out bi);
                terrain.SetProjection(det, d, sl, bi);
                if (tacticalTerrain != null) tacticalTerrain.SetProjection(det, d, sl, bi);
                if (flight != null && flight.Weather != null) flight.Weather.ProjectionLayers = terrain.ProjectionLayers;
                ultraDetailSelected = false;
                activeDetailName = dtlName;
                if (terrainDetailMenu != null)
                    foreach (ToolStripMenuItem choice in terrainDetailMenu.DropDownItems)
                        choice.Checked = choice.Text == dtlName;
            }
            catch { }
        }
    }

    private void SyncSharedSettings()
    {
        if (sharedSettings == null) return;
        sharedSettings.TerrainDetail = ultraDetailSelected ? "Ultra (GPU)" : activeDetailName;
        sharedSettings.RenderHeightLimit = renderHeightLimit;
        if (gpuPresentOption != null) sharedSettings.GpuPresentation = gpuPresentOption.Checked;
        if (gpuTerrainOption != null) sharedSettings.GpuTerrain = gpuTerrainOption.Checked;
        if (smoothTerrainOption != null) sharedSettings.SmoothTerrain = smoothTerrainOption.Checked;
        if (cdQualityArtworkOption != null) sharedSettings.CdQualityArtwork = cdQualityArtworkOption.Checked;
        sharedSettings.DistanceFog = activeFog;
        sharedSettings.Lighting = lighting;
        sharedSettings.DrawDistance = activeDrawDistance;
        if (widescreenCockpitOption != null) sharedSettings.WidescreenCockpit = widescreenCockpitOption.Checked;
        if (cockpitLightOption != null) sharedSettings.CockpitLighting = cockpitLightOption.Checked;
        if (cockpitInertiaSlider != null) sharedSettings.CockpitInertiaPercent = InertiaPercent;
        if (vsyncOption != null) sharedSettings.VSync = vsyncOption.Checked;
        if (fpsCounterOption != null) sharedSettings.HudFpsCounter = fpsCounterOption.Checked;
        sharedSettings.MinimalHud = minimalHudOption.Checked;
        if (modernWaterOption != null) sharedSettings.ModernWater = modernWaterOption.Checked;
        if (trueColorWaterOption != null) sharedSettings.TrueColorWater = trueColorWaterOption.Checked;
        if (cloudsOption != null) sharedSettings.Clouds = cloudsOption.Checked;
        if (hazeOption != null) sharedSettings.Haze = hazeOption.Checked;
        if (reflectionsOption != null) sharedSettings.WaterReflections = reflectionsOption.Checked;
        if (controllerOption != null) sharedSettings.Controller = controllerOption.Checked;
        if (alternateKeyboardOption != null) sharedSettings.AlternateKeyboard = alternateKeyboardOption.Checked;
        if (altitudeStabilizerOption != null) sharedSettings.AltitudeStabilizer = altitudeStabilizerOption.Checked;
        if (mixRotorOption != null) sharedSettings.MixRotorWithCyclic = mixRotorOption.Checked;
        if (stealthOption != null) sharedSettings.StealthMode = stealthOption.Checked;
        if (smoothAudioOption != null) sharedSettings.SmoothAudio = smoothAudioOption.Checked;
        if (spatialAudioOption != null) sharedSettings.SpatialAudio = spatialAudioOption.Checked;
        sharedSettings.MusicSynth = activeMusicSynth;
        sharedSettings.Sound = soundEnabled;
        sharedSettings.FlightSpeedPercent = speedPercent;
    }

    private DistanceFogMode activeFog = ModernEngineSettings.DefaultFog;

    private LightingMode lighting = ModernEngineSettings.DefaultLighting;
    private SunPosition sunOverride;
    private ToolStripMenuItem lightingMenu, sunMenu;

    private void SelectLighting(LightingMode mode, SunPosition position)
    {
        lighting = mode;
        sunOverride = position;
        if (lightingMenu != null)
            foreach (ToolStripMenuItem item in lightingMenu.DropDownItems)
                item.Checked = (LightingMode)item.Tag == mode;
        if (sunMenu != null)
            foreach (ToolStripMenuItem item in sunMenu.DropDownItems)
                item.Checked = (SunPosition)item.Tag == position;
        refreshScene = true;
        Invalidate();
    }

    // The CD identifies night explicitly. Other light angles are estimates from the sky art.
    private readonly SunPosition missionSun;
    private static SunPosition InferMissionSun(CdMission missionRecord)
    {
        if (missionRecord == null) return SunPosition.Midday;
        if (missionRecord.Setup.TerrainMode == 1) return SunPosition.Night;
        switch (missionRecord.SkyFile.ToLowerInvariant())
        {
            case "sky4.rle": return SunPosition.Night;
            case "sky1.rle": return SunPosition.Morning;
            case "sky3.rle": case "sky6.rle": return SunPosition.Sunset;
            default: return SunPosition.Midday;
        }
    }

    private void SelectDistanceFog(DistanceFogMode mode)
    {
        activeFog = mode;
        if (fogMenu != null)
            foreach (ToolStripMenuItem item in fogMenu.DropDownItems)
                item.Checked = (DistanceFogMode)item.Tag == mode;
        refreshScene = true;
        Invalidate();
    }

    private void SelectDrawDistance(DrawDistanceMode mode)
    {
        activeDrawDistance = mode;
        if (drawDistanceMenu != null)
            foreach (ToolStripMenuItem item in drawDistanceMenu.DropDownItems)
                item.Checked = item.Tag is DrawDistanceMode && (DrawDistanceMode)item.Tag == mode;
        refreshScene = true;
        Invalidate();
    }

    private void ApplyFlightQualityPreset(bool enhanced)
    {
        if (smoothTerrainOption != null) smoothTerrainOption.Checked = false;
        SelectLighting(enhanced ? ModernEngineSettings.DefaultLighting : LightingMode.Original, SunPosition.Mission);
        SelectDistanceFog(enhanced ? ModernEngineSettings.DefaultFog : DistanceFogMode.Original);
        if (cdQualityArtworkOption != null) cdQualityArtworkOption.Checked = enhanced;
        if (widescreenCockpitOption != null) widescreenCockpitOption.Checked = enhanced;
        cockpitLightOption.Checked = enhanced;
        cockpitInertiaSlider.Value = enhanced ? 100 : 0;
        if (modernWaterOption != null) modernWaterOption.Checked = enhanced;
        if (trueColorWaterOption != null) trueColorWaterOption.Checked = enhanced;
        if (enhanced && reflectionsOption != null) reflectionsOption.Checked = true;
        SelectDrawDistance(enhanced ? DrawDistanceMode.Infinite : DrawDistanceMode.Default);
        SelectMusicSynth(enhanced ? MusicSynthMode.SoundFont : MusicSynthMode.Opl3Fm);
        if (smoothAudioOption != null) smoothAudioOption.Checked = enhanced;
        if (spatialAudioOption != null) spatialAudioOption.Checked = enhanced;
        UpdateQualityPresetMenuChecks();
        refreshScene = true;
        Invalidate();
    }

    private readonly ModernEngineSettings presentationSettings = new ModernEngineSettings();

    private QualityPreset CurrentQualityPreset(bool includeCockpitEffects = true)
    {
        var snap = presentationSettings;
        snap.DrawDistance = activeDrawDistance;
        snap.DistanceFog = activeFog;
        snap.Lighting = lighting;
        snap.SmoothTerrain = smoothTerrainOption != null && smoothTerrainOption.Checked;
        snap.CdQualityArtwork = cdQualityArtworkOption == null || cdQualityArtworkOption.Checked;
        snap.WidescreenCockpit = widescreenCockpitOption == null || widescreenCockpitOption.Checked;
        snap.CockpitLighting = cockpitLightOption != null && cockpitLightOption.Checked;
        snap.CockpitInertiaPercent = InertiaPercent;
        snap.WaterReflections = reflectionsOption == null || reflectionsOption.Checked;
        snap.ModernWater = modernWaterOption != null && modernWaterOption.Checked;
        snap.TrueColorWater = trueColorWaterOption != null && trueColorWaterOption.Checked;
        snap.MusicSynth = activeMusicSynth;
        snap.SpatialAudio = spatialAudioOption == null || spatialAudioOption.Checked;
        snap.SmoothAudio = smoothAudioOption == null || smoothAudioOption.Checked;
        return snap.DetectQualityPreset(includeCockpitEffects);
    }

    private void UpdateQualityPresetMenuChecks()
    {
        if (qualityPresetMenu == null) return;
        QualityPreset active = CurrentQualityPreset();
        foreach (ToolStripMenuItem item in qualityPresetMenu.DropDownItems)
            item.Checked = item.Tag is QualityPreset && (QualityPreset)item.Tag == active;
    }

    private void SelectMusicSynth(MusicSynthMode mode)
    {
        if (activeMusicSynth == mode && musicSynthMenu != null)
        {
            foreach (ToolStripMenuItem item in musicSynthMenu.DropDownItems)
                item.Checked = (MusicSynthMode)item.Tag == mode;
            return;
        }
        StopMusic();
        activeMusicSynth = mode;
        ModernAudioEngine.Shared.SetMusicMode(mode);
        musicLoaded = false;
        if (musicSynthMenu != null)
            foreach (ToolStripMenuItem item in musicSynthMenu.DropDownItems)
                item.Checked = (MusicSynthMode)item.Tag == mode;
    }

    private void EnsureSoundAssetsLoaded()
    {
        try
        {
            if (rotorWaveBytes == null)
            {
                rotorWaveBytes = source.ReadEngineWave(true);
                ModernAudioEngine.Shared.ConfigureRotorSample(rotorWaveBytes);
            }
            if (engineSound == null)
                engineSound = new CdOneShotSound.RotorLoop(rotorWaveBytes);
            if (missionRecord != null && weaponSounds == null)
                weaponSounds = source.LoadWeaponSounds();
            if (missionRecord != null && radioSounds == null)
                radioSounds = source.LoadRadioSounds(missionRecord);
        }
        catch { }
    }

    private void FinishFlightSession()
    {
        if (embeddedExiting) return;
        embeddedExiting = true;
        SyncSharedSettings();
        timer.Stop();
        if (idleHooked) { Application.Idle -= OnApplicationIdle; idleHooked = false; }
        UpdateEngineSound(false);
        StopOneShotSounds();
        StopMusic();
        if (onEmbeddedExit != null)
            BeginInvoke(onEmbeddedExit);
        else
            Close();
    }

    private void ToggleFullscreen()
    {
        if (onToggleFullscreen != null) { onToggleFullscreen(); return; }
        if (!standaloneFullscreen)
        {
            standalonePrevBorder = FormBorderStyle;
            standalonePrevState = WindowState;
            standalonePrevBounds = Bounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;
            standaloneFullscreen = true;
        }
        else
        {
            FormBorderStyle = standalonePrevBorder;
            WindowState = standalonePrevState;
            if (WindowState == FormWindowState.Normal) Bounds = standalonePrevBounds;
            standaloneFullscreen = false;
        }
        refreshScene = true;
    }

    internal void UploadGpuTerrain()
    {
        if (d3dPresenter == null || !d3dPresenter.SupportsGpuTerrain) return;
        byte[] heights, waterMask;
        int[] colors, skyRowMajor;
        Color fogColor, cloudless;
        terrain.ExtractGpuAssets(source, out heights, out colors, out waterMask, out skyRowMajor, out fogColor, out cloudless);
        d3dPresenter.UploadTerrainAssets(heights, colors, waterMask, skyRowMajor, fogColor, cloudless);
    }

    private void SelectRenderResolutionLimit(int height)
    {
        renderHeightLimit = height;
        if (renderResolutionMenu != null)
        {
            string label = height + "p";
            foreach (ToolStripMenuItem choice in renderResolutionMenu.DropDownItems)
                choice.Checked = choice.Text == label;
        }
        refreshScene = true;
    }

    private void SelectUltraDetail()
    {
        try
        {
            uint[] distances;
            float[] slopes, biases;
            byte[] detail = source.BuildRenderData("HIGH.DTL", out distances, out slopes, out biases);
            terrain.SetProjection(detail, distances, slopes, biases);
            if (tacticalTerrain != null) tacticalTerrain.SetProjection(detail, distances, slopes, biases);
            if (flight != null && flight.Weather != null) flight.Weather.ProjectionLayers = terrain.ProjectionLayers;
            ultraDetailSelected = true;
            activeDetailName = "Ultra (GPU)";
            if (terrainDetailMenu != null)
                foreach (ToolStripMenuItem choice in terrainDetailMenu.DropDownItems)
                    choice.Checked = choice.Text == "Ultra (GPU)";
            refreshScene = true;
        }
        catch { }
    }

    private void AddTerrainDetailMenu(string selectedDetail)
    {
        terrainDetailMenu = new ToolStripMenuItem("Terrain detail");
        hudMenu.Items.Add(terrainDetailMenu);
        foreach (string name in new[] { "Low", "Medium", "High", "Ultra (GPU)" })
        {
            var option = new ToolStripMenuItem(name) { Checked = name == selectedDetail };
            option.Click += (sender, args) =>
            {
                if (option.Checked) return;
                if (name == "Ultra (GPU)") { SelectUltraDetail(); return; }
                try
                {
                    uint[] distances;
                    float[] slopes, biases;
                    byte[] detail = source.BuildRenderData(name.ToUpperInvariant() + ".DTL", out distances, out slopes, out biases);
                    terrain.SetProjection(detail, distances, slopes, biases);
                    tacticalTerrain.SetProjection(detail, distances, slopes, biases);
                    if (flight.Weather != null) flight.Weather.ProjectionLayers = terrain.ProjectionLayers;
                    foreach (ToolStripMenuItem choice in terrainDetailMenu.DropDownItems) choice.Checked = choice == option;
                    ultraDetailSelected = false;
                    activeDetailName = name;
                    refreshScene = true;
                }
                catch (Exception error)
                {
                    if (!(error is IOException) && !(error is InvalidDataException) &&
                        !(error is UnauthorizedAccessException)) throw;
                    MessageBox.Show(this, error.Message, "Could not change terrain detail",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            terrainDetailMenu.DropDownItems.Add(option);
        }
    }

    private void AddRenderResolutionMenu()
    {
        renderResolutionMenu = new ToolStripMenuItem("Render resolution limit");
        hudMenu.Items.Add(renderResolutionMenu);
        foreach (int height in new[] { 720, 1080, 1440, 2160 })
        {
            var option = new ToolStripMenuItem(height + "p") { Checked = height == renderHeightLimit };
            option.Click += (sender, args) => SelectRenderResolutionLimit(height);
            renderResolutionMenu.DropDownItems.Add(option);
        }
    }

    private void AddModernEngineMenu()
    {
        var menu = new ToolStripMenuItem("Modern Engine Options");
        hudMenu.Items.Add(menu);
        gpuPresentOption = new ToolStripMenuItem("GPU presentation (Direct3D 11)") { Checked = true, CheckOnClick = true };
        gpuPresentOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        gpuTerrainOption = new ToolStripMenuItem("GPU voxel terrain (Direct3D 11)") { Checked = true, CheckOnClick = true };
        gpuTerrainOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        smoothTerrainOption = new ToolStripMenuItem("Smooth bilinear terrain") { Checked = false, CheckOnClick = true };
        smoothTerrainOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        cdQualityArtworkOption = new ToolStripMenuItem("CD quality artwork (smooth HD sprites)") { Checked = true, CheckOnClick = true };
        cdQualityArtworkOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        lightingMenu = new ToolStripMenuItem("Lighting (GPU)");
        foreach (LightingMode mode in Enum.GetValues(typeof(LightingMode)))
        {
            var item = new ToolStripMenuItem(mode.ToString()) { Tag = mode, Checked = mode == lighting };
            item.Click += (sender, args) => SelectLighting(mode, sunOverride);
            lightingMenu.DropDownItems.Add(item);
        }
        sunMenu = new ToolStripMenuItem("Sun position (this flight)");
        foreach (SunPosition pos in Enum.GetValues(typeof(SunPosition)))
        {
            string label = pos == SunPosition.Mission ? "Mission (" + missionSun + ")" : pos.ToString();
            var item = new ToolStripMenuItem(label) { Tag = pos, Checked = pos == sunOverride };
            item.Click += (sender, args) => SelectLighting(lighting == LightingMode.Original && pos != SunPosition.Mission
                ? LightingMode.Cinematic : lighting, pos);
            sunMenu.DropDownItems.Add(item);
        }
        fogMenu = new ToolStripMenuItem("Distance fog");
        foreach (DistanceFogMode mode in Enum.GetValues(typeof(DistanceFogMode)))
        {
            var item = new ToolStripMenuItem(mode.ToString()) { Tag = mode, Checked = mode == activeFog };
            item.Click += (sender, args) => SelectDistanceFog(mode);
            fogMenu.DropDownItems.Add(item);
        }
        drawDistanceMenu = new ToolStripMenuItem("Draw distance");
        foreach (var entry in new[] {
            Tuple.Create("Default (Classic)", DrawDistanceMode.Default),
            Tuple.Create("Far (2.5×)", DrawDistanceMode.Far),
            Tuple.Create("Infinite (Horizon)", DrawDistanceMode.Infinite)
        })
        {
            var item = new ToolStripMenuItem(entry.Item1) { Tag = entry.Item2, Checked = entry.Item2 == activeDrawDistance };
            var mode = entry.Item2;
            item.Click += (s, a) => SelectDrawDistance(mode);
            drawDistanceMenu.DropDownItems.Add(item);
        }
        widescreenCockpitOption = new ToolStripMenuItem("Widescreen 16:9 cockpit") { Checked = true, CheckOnClick = true };
        widescreenCockpitOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        smoothAudioOption = new ToolStripMenuItem("Smooth audio & rotor mixer") { Checked = true, CheckOnClick = true };
        smoothAudioOption.CheckedChanged += (sender, args) =>
        {
            UpdateEngineSound(false);
            StopOneShotSounds();
            UpdateEngineSound(soundEnabled && flight.EnginePowered && !flight.FlightEnded && clock.IsRunning);
        };
        spatialAudioOption = new ToolStripMenuItem("Spatial audio") { Checked = true, CheckOnClick = true };
        spatialAudioOption.CheckedChanged += (sender, args) =>
        {
            if (spatialAudioOption.Checked) smoothAudioOption.Checked = true;
        };
        smoothAudioOption.CheckedChanged += (sender, args) =>
        {
            if (!smoothAudioOption.Checked) spatialAudioOption.Checked = false;
        };
        musicSynthMenu = new ToolStripMenuItem("Music synth");
        foreach (var entry in new[] {
            Tuple.Create("SoundFont (MeltySynth SF2)", MusicSynthMode.SoundFont),
            Tuple.Create("Retro OPL3 FM (Sound Blaster)", MusicSynthMode.Opl3Fm),
            Tuple.Create("Classic Windows MIDI", MusicSynthMode.WindowsMidi)
        })
        {
            var item = new ToolStripMenuItem(entry.Item1) { Tag = entry.Item2, Checked = entry.Item2 == activeMusicSynth };
            var mode = entry.Item2;
            item.Click += (s, a) => SelectMusicSynth(mode);
            musicSynthMenu.DropDownItems.Add(item);
        }
        vsyncOption = new ToolStripMenuItem("VSync") { Checked = true, CheckOnClick = true };
        modernWaterOption = new ToolStripMenuItem("Water reflections on classic maps") { Checked = true, CheckOnClick = true };
        modernWaterOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        trueColorWaterOption = new ToolStripMenuItem("True-color water reflections") { Checked = true, CheckOnClick = true };
        trueColorWaterOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        fpsCounterOption = new ToolStripMenuItem("HUD FPS counter") { Checked = true, CheckOnClick = true };
        fpsCounterOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        qualityPresetMenu = new ToolStripMenuItem("Overall quality preset");
        var origPresetItem = new ToolStripMenuItem("Original (Classic DOS, High-Res)") { Tag = QualityPreset.Original };
        origPresetItem.Click += (s, a) => ApplyFlightQualityPreset(false);
        var enhPresetItem = new ToolStripMenuItem("Enhanced (All Modern Features)") { Tag = QualityPreset.Enhanced };
        enhPresetItem.Click += (s, a) => ApplyFlightQualityPreset(true);
        qualityPresetMenu.DropDownItems.Add(origPresetItem);
        qualityPresetMenu.DropDownItems.Add(enhPresetItem);
        qualityPresetMenu.DropDownOpening += (s, a) => UpdateQualityPresetMenuChecks();

        menu.DropDownItems.Add(qualityPresetMenu);
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(gpuPresentOption);
        menu.DropDownItems.Add(gpuTerrainOption);
        menu.DropDownItems.Add(smoothTerrainOption);
        menu.DropDownItems.Add(cdQualityArtworkOption);
        menu.DropDownItems.Add(fogMenu);
        menu.DropDownItems.Add(lightingMenu);
        menu.DropDownItems.Add(sunMenu);
        menu.DropDownItems.Add(drawDistanceMenu);
        menu.DropDownItems.Add(widescreenCockpitOption);
        cockpitLightOption = new ToolStripMenuItem("Dynamic cockpit lighting") { Checked = true, CheckOnClick = true };
        var inertiaMenu = new ToolStripMenuItem("Cockpit inertia (100%)");
        cockpitInertiaSlider = new TrackBar {
            Minimum = 0, Maximum = 100, Value = 100, TickFrequency = 10, SmallChange = 1,
            LargeChange = 10, Width = 200, AccessibleName = "Cockpit inertia percentage"
        };
        var inertiaLabel = new ToolStripLabel("100%");
        inertiaMenu.DropDownItems.Add(inertiaLabel);
        inertiaMenu.DropDownItems.Add(new ToolStripControlHost(cockpitInertiaSlider) { AutoSize = false, Size = cockpitInertiaSlider.Size });
        cockpitLightOption.CheckedChanged += (sender, args) => { refreshScene = true; Invalidate(); };
        cockpitInertiaSlider.ValueChanged += (sender, args) =>
        {
            inertiaLabel.Text = InertiaPercent + "%";
            inertiaMenu.Text = "Cockpit inertia (" + inertiaLabel.Text + ")";
            if (InertiaPercent == 0) { cockpitSpring.Reset(); cockpitOffset = new CockpitOffset(); }
            refreshScene = true;
            Invalidate();
        };
        menu.DropDownItems.Add(cockpitLightOption);
        menu.DropDownItems.Add(inertiaMenu);
        menu.DropDownItems.Add(vsyncOption);
        menu.DropDownItems.Add(fpsCounterOption);
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(musicSynthMenu);
        menu.DropDownItems.Add(smoothAudioOption);
        menu.DropDownItems.Add(spatialAudioOption);
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(modernWaterOption);
        menu.DropDownItems.Add(trueColorWaterOption);
    }

    private void OnApplicationIdle(object sender, EventArgs args)
    {
        NativeMessage msg;
        while (GpuPresentActive && clock.IsRunning && !paused && !IsDisposed && Visible &&
            !PeekMessage(out msg, IntPtr.Zero, 0, 0, 0))
        {
            if (!AdvanceAndPresent(true))
                System.Threading.Thread.Sleep(1);
        }
    }

    private ToolStripMenuItem AddHudOption(string name, bool enabled)
    {
        var option = new ToolStripMenuItem(name) { Checked = enabled, CheckOnClick = true };
        option.CheckedChanged += (sender, args) => Invalidate();
        hudMenu.Items.Add(option);
        return option;
    }

    private Point ReadKeyboardCyclic()
    {
        Point cyclic = Point.Empty;
        // The DOS keyboard routine applies diagonal keys, then each cardinal axis.
        if (held.Contains(Keys.NumPad3) || held.Contains(Keys.PageDown)) cyclic = new Point(1, -1);
        else if (held.Contains(Keys.NumPad1) || held.Contains(Keys.End)) cyclic = new Point(-1, -1);
        else if (held.Contains(Keys.NumPad9) || held.Contains(Keys.PageUp)) cyclic = new Point(1, 1);
        else if (held.Contains(Keys.NumPad7) || held.Contains(Keys.Home)) cyclic = new Point(-1, 1);

        if (held.Contains(Keys.Right) || held.Contains(Keys.NumPad6)) cyclic.X = 1;
        else if (held.Contains(Keys.Left) || held.Contains(Keys.NumPad4)) cyclic.X = -1;
        if (held.Contains(Keys.Down) || held.Contains(Keys.NumPad2)) cyclic.Y = -1;
        else if (held.Contains(Keys.Up) || held.Contains(Keys.NumPad8)) cyclic.Y = 1;
        return cyclic;
    }

    private void LoadDefaultCockpit()
    {
        try
        {
            cdCockpits[0] = source.ReadCockpit(CdCockpitView.Forward);
            showCdCockpit = true;
        }
        catch (IOException) { }
        catch (InvalidDataException) { }
        catch (UnauthorizedAccessException) { }
        try
        {
            LoadCdHud();
            showCdHud = true;
        }
        catch (IOException) { }
        catch (InvalidDataException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void LoadCdHud()
    {
        if (cdHud != null) return;
        source.LoadHud(terrain);
        cdHud = new CdCockpitHud();
    }

    private void ResetFlight(bool? initialStealth = null)
    {
        cockpitSpring.Reset();
        cockpitOffset = new CockpitOffset();
        hasMotionHistory = false;
        tacticalImageTick = -1;
        tacticalImageTarget = null;
        tacticalImagePose = null;
        bool automaticChaff = flight != null && flight.AutomaticChaff;
        bool automaticFlares = flight != null && flight.AutomaticFlares;
        bool missileCamera = flight == null || flight.MissileCameraEnabled;
        flight = new DirectFlight(source, missionRecord, demo, terrain.ProjectionLayers,
            initialStealth ?? (stealthOption == null || stealthOption.Checked));
        flight.AutomaticChaff = automaticChaff;
        flight.AutomaticFlares = automaticFlares;
        flight.MissileCameraEnabled = missileCamera;
        demoFrameIndex = 0;
        demoTargetCount = 0;
        if (demo != null) ApplyDemoKey(0x02);
        Array.Clear(projectedObjectDepths, 0, projectedObjectDepths.Length);
        if (scenePlacements != null) flight.UpdateProjectedSlotDepths(flight.Snapshot(), scenePlacements, projectedObjectDepths, assignSlots: true);
        fixedCameraAnchor = fixedCamera = null;
        chaseView = crashChaseView = unobstructedView = false;
        cockpitView = CdCockpitView.Forward;
        if (missionRecord != null)
        {
            showCockpit = true;
            showCdCockpit = cdCockpits[0] != null;
        }
        navigationIndex = -1;
        leftDisplayMode = CdDisplayMode.Map;
        rightDisplayMode = CdDisplayMode.Camera;
        if (debriefImage != null) debriefImage.Dispose();
        debriefImage = null;
        debriefLoaded = false;
        triggerPending = false;
        rocketPairPending = false;
        tacticalZoomMotion = 0;
        previousControllerButtons = 0;
        targetCyclePending = 0;
        crashCockpitUpdates = 0;
        held.Clear();
        pending = 0;
        previous = clock.Elapsed.TotalSeconds;
        timerThrough = previous;
        refreshScene = true;
        UpdateEngineSound(false);
        StopOneShotSounds();
        StopMusic();
        musicLoaded = false;
    }

    private void AdvanceLiveTimer(double time)
    {
        if (time <= timerThrough) return;
        flight.AdvanceTimer(time - timerThrough);
        timerThrough = time;
    }

    private void CollectFlightTime(double now)
    {
        pending += Math.Min(now - previous, 0.2) * speedPercent / 100.0;
        previous = now;
    }

    private void FreezeFlightClock()
    {
        if (!clock.IsRunning) return;
        clock.Stop();
        double now = clock.Elapsed.TotalSeconds;
        CollectFlightTime(now);
        if (liveDosTimer) AdvanceLiveTimer(now);
    }

    private void Advance() { AdvanceAndPresent(false); }

    private bool hasMotionHistory;

    private void CaptureMotion()
    {
        flight.CaptureViewMotion(hasMotionHistory);
        foreach (var actor in flight.GroundTargets)
            actor.History.Capture(actor.X, actor.Y, actor.Elevation, hasMotionHistory);
        for (int i = 0; i < flight.BallisticRounds.Count; i++)
        {
            var r = flight.BallisticRounds[i];
            r.History.Capture(r.X, r.Y, r.Elevation, hasMotionHistory);
        }
        hasMotionHistory = true;
    }

    private bool MovingSprites()
    {
        if (flight.BallisticRounds.Count > 0) return true;
        foreach (var a in flight.GroundTargets)
            if (a.Active && a.History.Moved(a.X, a.Y, a.Elevation)) return true;
        return false;
    }

    private bool AdvanceAndPresent(bool directGpuPresent)
    {
        if (!clock.IsRunning) return false;
        double now = clock.Elapsed.TotalSeconds;
        CollectFlightTime(now);
        const double step = 1.0 / DirectFlight.TicksPerSecond;
        bool enhanced = CurrentQualityPreset(false) == QualityPreset.Enhanced;
        bool interpolate = enhanced && GpuTerrainActive;
        bool inertia = GpuTerrainActive && InertiaPercent > 0;
        if (!interpolate) hasMotionHistory = false;
        audioCues.Clear();
        bool tacticalRangeChanged = false;
        int demoDisplayUpdates = 0;
        while ((pending >= step || demoDisplayUpdates > 0) && !flight.FlightEnded)
        {
            if (liveDosTimer) AdvanceLiveTimer(now - Math.Max(0, pending - step) * 100.0 / speedPercent);
            bool primingDemoDisplay = demoDisplayUpdates > 0;
            if (primingDemoDisplay) demoDisplayUpdates--;
            CdDemoFrame? demoInput = null;
            if (demo != null)
            {
                if (demoFrameIndex == demo.Frames.Length) { FinishFlightSession(); return false; }
                demoInput = demo.Frames[demoFrameIndex++];
            }
            int analogPedal = 0;
            var controllerButtons = (WindowsController.Buttons)0;
            Point analogCyclic = !demoInput.HasValue && controllerOption != null && controllerOption.Checked
                ? WindowsController.ReadFlightControls(out analogPedal, out controllerButtons, enhanced) : Point.Empty;
            var pressedButtons = UpdateControllerButtons(controllerButtons);
            int cycleDirection = targetCyclePending;
            if (cycleDirection == 0 && (pressedButtons & WindowsController.Buttons.SelectTarget) != 0)
                cycleDirection = 1;
            if (demoInput.HasValue)
            {
                demoTargetCount |= demoInput.Value.TargetCount;
                cycleDirection = demoTargetCount == 0 ? 0 : 1;
                if (demoTargetCount != 0) demoTargetCount--;
            }
            targetCyclePending = 0;
            CdGroundTarget lockedTarget = NavigationTarget();
            bool cockpitTargetingView = !ExternalViewActive && !unobstructedView;
            bool cycleTarget = cycleDirection != 0 && flight.CanSelectTarget && cockpitTargetingView;
            CdCockpitView targetingView = showCdCockpit ? cockpitView : CdCockpitView.Forward;
            bool sampleTurrets = hasTargetableTurrets && !unobstructedView;
            bool sampleSelection = cockpitTargetingView && (cycleDirection != 0 || navigationIndex >= 0);
            Action<Camera, CdGroundTarget[]> sampleVisibility = null;
            if (missionRecord != null)
            {
                // The CD tests updated actor positions from the aircraft pose before it moves.
                sampleVisibility = (aircraftCamera, targets) =>
                {
                    if (targetingView != CdCockpitView.Forward) aircraftCamera = flight.Snapshot(view: targetingView);
                    if (chaseView || crashChaseView) aircraftCamera = flight.ChaseCamera(aircraftCamera, playerVisual[0]);
                    else if (fixedCamera.HasValue) aircraftCamera = flight.FixedCamera(aircraftCamera, playerVisual[0], fixedCamera.Value);
                    flight.UpdateProjectedSlotDepths(aircraftCamera, scenePlacements, projectedObjectDepths);
                    if (lockedTarget != null && !lockedTarget.Resolved)
                    {
                        lockedTarget.LastProjectedDepth = Terrain.ProjectObjectDepth(aircraftCamera, lockedTarget.X, lockedTarget.Y);
                        var tables = source.ReadTargetTables();
                        if (tables != null)
                            lockedTarget.LastProjectedBearing = tables.Bearing(
                                unchecked((int)(aircraftCamera.xRaw - lockedTarget.X)),
                                unchecked((int)(aircraftCamera.yRaw - lockedTarget.Y)));
                    }
                    if (sampleTurrets) terrain.UpdateTurretVisibility(aircraftCamera, targets);
                    else if (sampleSelection) terrain.UpdateTargetVisibility(aircraftCamera, targets);
                    if (!cycleTarget) return;
                    int next = CycleVisibleTarget(navigationPlacements, flight.GroundTargets,
                        terrain.VisibleTargetDepths, navigationIndex, cycleDirection, projectedObjectDepths);
                    if (next != navigationIndex)
                    {
                        navigationIndex = next;
                        var selected = NavigationTarget();
                        if (selected != null) selected.LastProjectedDepth = terrain.VisibleTargetDepths[selected];
                        refreshScene = true;
                    }
                };
            }
            bool hadRounds = flight.BallisticRounds.Count > 0;
            int targetsBefore = flight.GroundTargetsRemaining;
            if (altitudeStabilizerOption != null) flight.AltitudeStabilizer = altitudeStabilizerOption.Checked;
            if (mixRotorOption != null) flight.MixRotorWithCyclic = mixRotorOption.Checked;
            if (stealthOption != null) flight.StealthMode = stealthOption.Checked;
            int previousCrashFallTicks = flight.CrashFallTicks;
            Point keyboardCyclic = ReadKeyboardCyclic();
            if (interpolate) CaptureMotion();
            flight.Step(keyboardCyclic.Y, keyboardCyclic.X,
                demoInput.HasValue ? 0 :
                    (((!AlternateKeyboard && held.Contains(Keys.R)) || held.Contains(Keys.Delete)) ? 1 : 0) -
                    ((held.Contains(Keys.Q) || held.Contains(Keys.Insert)) ? 1 : 0),
                null,
                !demoInput.HasValue && (held.Contains(Keys.Space) || (controllerButtons & WindowsController.Buttons.Fire) != 0),
                !demoInput.HasValue && (triggerPending || (pressedButtons & WindowsController.Buttons.Fire) != 0),
                lockedTarget, lockedTarget,
                updateVerticalGauge: missionRecord == null || (showCdHud && TargetLockView && instrumentsOption.Checked),
                weatherViewHeading: displayedCamera == null ? null : displayedCamera.nativeViewHeading,
                demoFrame: demoInput,
                analogCyclic: analogCyclic, analogPedal: analogPedal, simulationSpeedPercent: speedPercent,
                useSimulationTimer: !liveDosTimer,
                sampleMissileWarning: cockpitTargetingView && targetingView == CdCockpitView.Forward,
                projectedTargetDepth: ProjectedTargetDepth,
                sampleTurretVisibility: sampleVisibility);
            if (inertia) flight.DriveCockpit(cockpitSpring);
            ClearDisruptedTargetLock();
            // The CD validates the selected slot's visibility after firing and target cycling.
            var selectedTarget = NavigationTarget();
            if (sampleSelection && selectedTarget != null && !terrain.VisibleTargetDepths.ContainsKey(selectedTarget))
            {
                navigationIndex = -1;
                refreshScene = true;
            }
            if (cycleTarget) flight.ClearMissileCamera();
            if (missionRecord != null && TargetLockView &&
                (!showCdCockpit || cockpitView == CdCockpitView.Forward))
            {
                bool broader = !demoInput.HasValue && held.Contains(Keys.Oemcomma);
                bool narrower = !demoInput.HasValue && held.Contains(Keys.OemPeriod);
                uint range = CdTacticalMap.AdjustRange(tacticalRange, broader, narrower);
                if (range != tacticalRange || (broader && narrower)) tacticalZoomMotion = 0;
                range = CdTacticalMap.ApplyZoomMotion(range, tacticalZoomMotion);
                tacticalRangeChanged |= tacticalRange != range;
                tacticalRange = range;
            }
            if (hasTargetableTurrets && unobstructedView)
                foreach (var actor in flight.GroundTargets) actor.VisibleToTargeting = false;
            if (demoInput.HasValue && !primingDemoDisplay)
            {
                int previousView = DemoViewMode;
                ApplyDemoKey(demoInput.Value.Key);
                // DOS advances the replay while drawing each of the two display pages.
                if (DemoViewMode != previousView) demoDisplayUpdates = 2;
            }
            else if (!demoInput.HasValue && rocketPairPending) LaunchRocketPairAtNavigationTarget();
            rocketPairPending = false;
            audioCues.AddRange(flight.AudioCues);
            if (flight.CrashFallTicks > previousCrashFallTicks && !flight.FlightEnded &&
                !ExternalViewActive &&
                (demo == null || (showCdCockpit && cockpitView == CdCockpitView.Forward)) &&
                ++crashCockpitUpdates == 45)
            {
                crashChaseView = EnsurePlayerVisual();
                refreshScene = true;
                // The DOS view switch runs the flight update while priming each of its two display pages.
                flight.ResetMissileWarning();
                if (demo != null) demoDisplayUpdates = 2;
                else for (int page = 0; page < 2 && !flight.FlightEnded; page++)
                {
                    if (interpolate) CaptureMotion();
                    flight.Step(0, 0, 0, updateVerticalGauge: false, useSimulationTimer: !liveDosTimer, sampleMissileWarning: false);
                    if (inertia) flight.DriveCockpit(cockpitSpring);
                    ClearDisruptedTargetLock();
                    audioCues.AddRange(flight.AudioCues);
                }
                audioCues.Add(new CdFlightAudioCue(CdRadioCall.AircraftDown));
            }
            triggerPending = false;
            if (ExternalViewActive) refreshScene = true;
            if (hadRounds || flight.BallisticRounds.Count > 0 || flight.GroundTargetsChanged) refreshScene = true;
            if (targetsBefore != flight.GroundTargetsRemaining)
            {
                refreshScene = true;
                if (navigationIndex >= 0 && !NavigationTarget().TargetSlotLockable) navigationIndex = -1;
            }
            if (flight.WeatherChanged) refreshScene = true;
            if (!primingDemoDisplay) pending -= step;
        }
        if (liveDosTimer) AdvanceLiveTimer(now);
        if (flight.FlightEnded) pending = 0;
        if (flight.FlightEnded && !debriefLoaded) LoadDebrief();
        UpdateMusic(now);
        double fraction = flight.FlightEnded ? 1 : pending / step;
        var viewMode = showCdCockpit && !ExternalViewActive ? cockpitView : CdCockpitView.Forward;
        bool stabilize = interpolate && hasMotionHistory && !flight.FlightEnded;
        var phase = new MotionPhase(fraction, stabilize);
        Camera camera = flight.Snapshot(phase, viewMode);
        Camera playerPose = camera;
        if (chaseView || crashChaseView) camera = flight.ChaseCamera(camera, playerVisual[0]);
        else if (fixedCamera.HasValue) camera = flight.FixedCamera(camera, playerVisual[0], fixedCamera.Value);
        if (interpolate)
        {
            camera.SmoothMotion = true;
            camera.Motion = phase;
            playerPose.SmoothMotion = true;
            playerPose.Motion = phase;
            if (!ExternalViewActive) flight.SmoothView(camera, phase, viewMode);
            if (hasMotionHistory && !flight.FlightEnded && MovingSprites()) refreshScene = true;
        }
        if (displayedCamera != null && (camera.SmoothMotion != displayedCamera.SmoothMotion ||
            (interpolate && (camera.ViewPitch != displayedCamera.ViewPitch ||
             camera.ViewEye != displayedCamera.ViewEye || camera.BankSlope != displayedCamera.BankSlope))))
            refreshScene = true;
        int collective = flight.CollectivePercent;
        bool mapVisible = (leftDisplayMode == CdDisplayMode.Map && !flight.LeftDisplayFailed) ||
            (rightDisplayMode == CdDisplayMode.Map && !flight.RightDisplayFailed);
        bool pulse = showCdHud && showTactical && mapVisible && (flight.FlightTicks & 3) == 0;
        bool pulseChanged = pulse != tacticalPulse;
        tacticalPulse = pulse;
        int damageWarnings = showCdHud && (flight.FlightTicks & 3) != 0 ? flight.DamageWarningMask : 0;
        bool damageWarningsChanged = damageWarnings != displayedDamageWarnings;
        displayedDamageWarnings = damageWarnings;
        bool displaysChanged = displayedLeftDisplayFailed != flight.LeftDisplayFailed ||
            displayedRightDisplayFailed != flight.RightDisplayFailed;
        displayedLeftDisplayFailed = flight.LeftDisplayFailed;
        displayedRightDisplayFailed = flight.RightDisplayFailed;
        CdAircraftPose? exterior = ExternalViewActive
            ? new CdAircraftPose(playerPose.xRaw, playerPose.yRaw, playerPose.RawEye.GetValueOrDefault())
            : (CdAircraftPose?)null;
        if (soundEnabled && SmoothAudioEnabled)
            ModernAudioEngine.Shared.UpdateListener(spatialAudioOption == null || spatialAudioOption.Checked,
                camera, source, exterior, now);
        UpdateEngineSound(soundEnabled && flight.EnginePowered && !flight.FlightEnded);
        if (soundEnabled)
            foreach (var cue in audioCues)
            {
                var bank = cue.IsRadio ? radioSounds : weaponSounds;
                if (bank == null) continue;
                var kind = cue.IsRadio ? CdSoundCueKind.Radio :
                    cue.SampleIndex == 0 ? CdSoundCueKind.Cannon : CdSoundCueKind.Effect;
                var sampleIdentity = !cue.IsRadio && cue.SampleIndex == 6 ? bank[1] : null;
                if (SmoothAudioEnabled)
                    ModernAudioEngine.Shared.PlayOneShot(bank[cue.SampleIndex].WaveBytes, cue.AttenuationBand,
                        sampleIdentity ?? bank[cue.SampleIndex], kind, cue.Origin ?? (cue.IsRadio ? null : exterior));
                else
                    soundChannels.Play(bank[cue.SampleIndex], kind, cue.AttenuationBand, sampleIdentity);
            }
        bool missileWarning = flight.MissileWarningLatched, turretWarning = flight.TurretWarning;
        bool gaugesChanged = displayedFuelGauge != flight.FuelGaugeRows || displayedLiftGauge != flight.LiftGaugeRows ||
            displayedEngineGauge != flight.EngineGaugeRows || displayedMissileWarning != missileWarning ||
            displayedTurretWarning != turretWarning;
        displayedFuelGauge = flight.FuelGaugeRows;
        displayedLiftGauge = flight.LiftGaugeRows;
        displayedEngineGauge = flight.EngineGaugeRows;
        displayedMissileWarning = missileWarning;
        displayedTurretWarning = turretWarning;
        UpdateEngineSound(soundEnabled && flight.EnginePowered && !flight.FlightEnded);
        const int rate = DirectFlight.TicksPerSecond;
        long? fuelTicks = flight.FuelTicks;
        int cdSeconds = !fuelTicks.HasValue ? -1 : (int)((Math.Max(0L, fuelTicks.Value) + rate - 1) / rate);
        Rectangle view = ViewRectangle();
        if (view.Width == 0 || view.Height == 0) return false;
        int width = Math.Min(renderHeightLimit * Terrain.Width / Terrain.Height, view.Width);
        int height = Math.Min(renderHeightLimit, view.Height);
        bool gpuTerrain = GpuTerrainActive;
        bool resized = gpuTerrain
            ? (gpuRenderW != width || gpuRenderH != height)
            : (bitmap == null || bitmap.Width != width || bitmap.Height != height);
        int waterPhase = flight.FlightTicks;
        bool mapHasWater = source.HasWater || (modernWaterOption != null && modernWaterOption.Checked && source.HasModernWater);
        bool waterChanged = (terrain.WaterVisible || (gpuTerrain && mapHasWater)) && displayedWaterPhase != waterPhase &&
            (reflectionsOption == null || reflectionsOption.Checked);
        // Still airframes need a new GPU pass as the wind moves the mist.
        bool mistChanged = gpuTerrain && displayedWaterPhase != waterPhase &&
            (lighting == LightingMode.Cinematic || (activeFog == DistanceFogMode.Volumetric &&
            (hazeOption == null || hazeOption.Checked)));
        var offset = inertia && !MinimalHudActive && !ExternalViewActive && !unobstructedView && showCdCockpit
            ? cockpitSpring.Sample(pending, cockpitView, InertiaPercent) : new CockpitOffset();
        bool cockpitMoved = offset.X != cockpitOffset.X || offset.Y != cockpitOffset.Y || offset.Angle != cockpitOffset.Angle;
        cockpitOffset = offset;
        bool shakeChanged = displayedShake != flight.ScreenShake;
        displayedShake = flight.ScreenShake;
        if (!first && !resized && !refreshScene && !waterChanged && lastEye == camera.nativeEye && lastHeading == camera.headingRaw &&
            lastX == camera.xRaw && lastY == camera.yRaw && lastSpeed == camera.speed && lastAltitude == camera.altitude &&
            lastAltitudeFill == camera.altitudeFill && lastFlightX == camera.flightX && lastFlightY == camera.flightY &&
            lastTrend == camera.verticalTrend &&
            (!showCdHud || lastHorizonRows == camera.horizonRows) &&
            lastWeapon == camera.weapon && lastAmmunition == camera.ammunition && lastReticle == camera.reticleFrame &&
            lastChaff == camera.chaff && lastFlares == camera.flares &&
            lastPitch == camera.nativePitch && displayedCamera.rolls == camera.rolls && displayedCollective == collective &&
            displayedImpact == flight.RecentImpact && displayedObjectImpact == flight.ObjectImpact &&
            displayedCdSeconds == cdSeconds && displayedFuelExhausted == flight.FuelExhausted &&
            displayedFlightEnded == flight.FlightEnded && displayedAirframe == flight.Airframe)
        {
            if (displaysChanged) UpdateTacticalCamera(NavigationTarget());
            if (displaysChanged || tacticalRangeChanged) UpdateTacticalMap(camera);
            int currentFps = (int)Math.Round(measuredFps);
            bool fpsChanged = fpsCounterOption != null && fpsCounterOption.Checked && currentFps != displayedFps;
            if (fpsChanged) displayedFps = currentFps;
            if (mistChanged) displayedWaterPhase = waterPhase;
            if (cockpitMoved || mistChanged || shakeChanged || pulseChanged || tacticalRangeChanged || damageWarningsChanged || displaysChanged ||
                fpsChanged || (showCdHud && gaugesChanged))
            {
                if (directGpuPresent && GpuPresentActive) RenderGpuFrame();
                else Invalidate();
                return true;
            }
            return false;
        }
        if (!gpuTerrain && resized)
        {
            if (bitmap != null) bitmap.Dispose();
            bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        }
        gpuRenderW = width;
        gpuRenderH = height;
        first = false;
        refreshScene = false;
        lastEye = camera.nativeEye.Value;
        lastHeading = camera.headingRaw;
        lastX = camera.xRaw;
        lastY = camera.yRaw;
        lastSpeed = camera.speed;
        lastAltitude = camera.altitude;
        lastAltitudeFill = camera.altitudeFill;
        lastTrend = camera.verticalTrend;
        lastHorizonRows = camera.horizonRows;
        lastWeapon = camera.weapon;
        lastAmmunition = camera.ammunition;
        lastReticle = camera.reticleFrame;
        lastChaff = camera.chaff;
        lastFlares = camera.flares;
        lastFlightX = camera.flightX;
        lastFlightY = camera.flightY;
        lastPitch = camera.nativePitch;
        displayedCamera = camera;
        displayedCollective = collective;
        displayedWaterPhase = waterPhase;
        displayedCdSeconds = cdSeconds;
        displayedFuelExhausted = flight.FuelExhausted;
        displayedFlightEnded = flight.FlightEnded;
        displayedAirframe = flight.Airframe;
        displayedImpact = flight.RecentImpact;
        displayedObjectImpact = flight.ObjectImpact;
        CdGroundTarget target = NavigationTarget();
        if (gpuTerrain)
        {
            // CD Quality Artwork ON: full 1080p bilinear-filtered CD sprites.
            // CD Quality Artwork OFF: crisp retro-pixelated 640x360 nearest-neighbor sprites
            // (integer multiple of 720p/1080p/1440p/2160p — blocky DOS feel without 192x214 crushing).
            bool cdQuality = CdQualityArtworkEnabled;
            gpuSpriteW = Math.Min(width, cdQuality ? 1920 : 640);
            gpuSpriteH = Math.Min(height, cdQuality ? 1080 : 360);
            SunPosition sun = sunOverride == SunPosition.Mission ? missionSun : sunOverride;
            gpuObjectShadows = null;
            if (lighting == LightingMode.Cinematic && sun != SunPosition.Night)
            {
                if (playerSprites == null && missionRecord != null && missionRecord.PlayerPlacement != null)
                    playerSprites = source.LoadPlayerSprites(missionRecord);
                gpuObjectShadows = terrain.BuildObjectShadows(d3dPresenter.SunDirection, D3d11Presenter.SunSlope(sun),
                    worldSprites, flight.FuelTargets, groundScenery, flight.GroundTargets,
                    flight.AircraftLost ? null : playerSprites, playerPose);
            }
            gpuSpritePixels = terrain.RenderSpritesAndWeatherOnly(camera, gpuSpriteW, gpuSpriteH, 100,
                null, worldSprites, target,
                flight.Weather, cannonSprites, flight.BallisticRounds, flight.FuelTargets, explosionSprites, rocketSprites,
                hellfireSprites, groundScenery, flight.GroundTargets, enemySprites, chaffSprites,
                playerSprites: ExternalViewActive ? playerSprites : null, playerVisual: ExternalViewActive ? playerVisual : null,
                objectRanks: RenderObjectRanks(camera), hasPixels: out gpuSpriteHasPixels,
                useHighResSprites: true, smoothSprites: cdQuality);
        }
        else
        {
            terrain.Render(camera, bitmap, 100, hazeOption == null || hazeOption.Checked,
                null, worldSprites, target,
                flight.Weather, cannonSprites, flight.BallisticRounds, flight.FuelTargets, explosionSprites, rocketSprites,
                hellfireSprites, groundScenery, flight.GroundTargets, enemySprites, chaffSprites,
                playerSprites: ExternalViewActive ? playerSprites : null, playerVisual: ExternalViewActive ? playerVisual : null,
                waterPhase: waterPhase, waterReflections: reflectionsOption == null || reflectionsOption.Checked,
                clouds: cloudsOption == null || cloudsOption.Checked, objectRanks: RenderObjectRanks(camera), waterBeforeObjects: chaseView || crashChaseView,
                modernWaterReflections: modernWaterOption != null && modernWaterOption.Checked,
                trueColorWater: trueColorWaterOption != null && trueColorWaterOption.Checked,
                updateBitmap: !GpuPresentActive);
        }
        UpdateTacticalCamera(target);
        UpdateTacticalMap(camera);
        if (directGpuPresent && GpuPresentActive) RenderGpuFrame();
        else Invalidate();
        return true;
    }

    private int[] motionOrder, motionRanks;

    private int[] RenderObjectRanks(Camera camera)
    {
        if (scenePlacements == null) return null;
        Array.Copy(projectedObjectDepths, renderObjectDepths, projectedObjectDepths.Length);
        foregroundObjectDepths.Clear();
        if (!flight.UpdateProjectedSlotDepths(camera, scenePlacements, renderObjectDepths,
            foregroundDepths: foregroundObjectDepths)) return null;
        bool reuse = displayedCamera != null && displayedCamera.SmoothMotion;
        if (reuse && motionOrder == null)
        {
            motionOrder = new int[renderObjectDepths.Length];
            motionRanks = new int[renderObjectDepths.Length];
        }
        int[] order = OrderObjectSlots(renderObjectDepths, reuse ? motionOrder : null);
        var ranks = reuse ? motionRanks : new int[order.Length];
        for (int i = 1; i < order.Length; i++) ranks[order[i]] = order.Length - i;
        return ranks;
    }

    private int tacticalImageTick = -1;
    private CdGroundTarget tacticalImageTarget;
    private Camera tacticalImagePose;

    private void UpdateTacticalCamera(CdGroundTarget target)
    {
        bool enabled = tacticalTerrain != null && showCdHud && TargetLockView &&
            (!showCdCockpit || cockpitView == CdCockpitView.Forward) &&
            ((!displayedLeftDisplayFailed && leftDisplayMode == CdDisplayMode.Camera) ||
             (!displayedRightDisplayFailed && rightDisplayMode == CdDisplayMode.Camera));
        var camera = enabled ? flight.TacticalCamera(target) : null;
        tacticalCameraVisible = camera != null;
        tacticalCameraRange = tacticalCameraVisible ? camera.TargetCameraRange : null;
        if (!tacticalCameraVisible) { tacticalImageTick = -1; return; }
        // The inset is a separate CPU render of a tick-based camera. Reuse it
        // between ticks while the main view and marker continue moving.
        bool reuse = displayedCamera != null && displayedCamera.SmoothMotion;
        if (reuse && tacticalImageTick == flight.FlightTicks && tacticalImageTarget == target &&
            tacticalImagePose != null && tacticalImagePose.xRaw == camera.xRaw &&
            tacticalImagePose.yRaw == camera.yRaw && tacticalImagePose.headingRaw == camera.headingRaw &&
            tacticalImagePose.nativeEye == camera.nativeEye) return;
        tacticalImageTick = reuse ? flight.FlightTicks : -1;
        tacticalImageTarget = target;
        tacticalImagePose = camera;
        if (tacticalCameraBitmap == null)
            tacticalCameraBitmap = new Bitmap(160, 88, PixelFormat.Format32bppRgb);
        tacticalTerrain.Render(camera, tacticalCameraBitmap, 100, hazeOption.Checked, worldSprites: worldSprites,
            weather: flight.Weather, cannonSprites: cannonSprites, ballisticRounds: flight.BallisticRounds,
            fuelTargets: flight.FuelTargets, explosionSprites: explosionSprites, rocketSprites: rocketSprites,
            hellfireSprites: hellfireSprites, groundScenery: groundScenery, groundTargets: flight.GroundTargets,
            enemySprites: enemySprites, chaffSprites: chaffSprites, waterPhase: flight.FlightTicks,
            waterReflections: reflectionsOption.Checked, clouds: cloudsOption.Checked, objectRanks: RenderObjectRanks(camera),
            modernWaterReflections: modernWaterOption != null && modernWaterOption.Checked,
            trueColorWater: trueColorWaterOption != null && trueColorWaterOption.Checked);
    }

    private void UpdateTacticalMap(Camera camera)
    {
        bool enabled = showCdHud && showTactical && TargetLockView &&
            (!showCdCockpit || cockpitView == CdCockpitView.Forward) &&
            ((!displayedLeftDisplayFailed && leftDisplayMode == CdDisplayMode.Map) ||
             (!displayedRightDisplayFailed && rightDisplayMode == CdDisplayMode.Map));
        if (!enabled) return;
        if (tacticalMapBitmap == null)
            tacticalMapBitmap = new Bitmap(160, 88, PixelFormat.Format32bppRgb);
        terrain.RenderOverheadMap(camera, tacticalRange, tacticalMapBitmap);
    }

    protected override bool IsInputKey(Keys keyData)
    {
        if (paused) return true;
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
            case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown: return true;
            case Keys.Tab: case Keys.Enter: return missionRecord != null || base.IsInputKey(keyData);
            default: return base.IsInputKey(keyData);
        }
    }

    protected override void OnMouseDown(MouseEventArgs args)
    {
        if (flight != null && flight.FlightEnded && args.Button == MouseButtons.Left)
        {
            FinishFlightSession();
            return;
        }
        base.OnMouseDown(args);
    }

    protected override void OnKeyDown(KeyEventArgs args)
    {
        if (args.Handled) return;
        if (args.Alt && args.KeyCode == Keys.Enter)
        {
            args.Handled = args.SuppressKeyPress = true;
            ToggleFullscreen();
            return;
        }
        if (demo != null)
        {
            args.Handled = args.SuppressKeyPress = true;
            FinishFlightSession();
            return;
        }
        if (flight.FlightEnded && (args.KeyCode == Keys.Enter || args.KeyCode == Keys.Space))
        {
            args.Handled = args.SuppressKeyPress = true;
            FinishFlightSession();
            return;
        }
        if (args.KeyCode == resumeKey)
        {
            args.Handled = args.SuppressKeyPress = true;
            return;
        }
        bool pressed = held.Add(args.KeyCode);
        if (paused || (missionRecord != null && !flight.FlightEnded && args.KeyCode == Keys.P))
        {
            args.Handled = args.SuppressKeyPress = true;
            if (!pressed) return;
            if (paused)
            {
                paused = false;
                held.Remove(args.KeyCode);
                resumeKey = args.KeyCode;
                Text = speedPercent == 100 ? flightTitle : flightTitle + " | " + speedPercent + "% flight speed";
                clock.Start();
                Advance();
            }
            else
            {
                paused = true;
                Text += " | Paused";
                FreezeFlightClock();
                UpdateEngineSound(false);
                StopOneShotSounds();
                if (music != null) music.Suspend();
            }
            return;
        }
        if (missionRecord != null &&
            (TrySelectWeaponKey(args, pressed) || TrySelectDisplay(args, pressed)))
        {
            args.Handled = args.SuppressKeyPress = true;
            return;
        }
        if (pressed && missionRecord != null && (args.KeyCode == Keys.Oem1 || args.KeyCode == Keys.Oem7))
        {
            bool flare = args.KeyCode == Keys.Oem7;
            if (!args.Control) flight.RequestCountermeasure(flare);
            else if (flare) flight.AutomaticFlares = !flight.AutomaticFlares;
            else flight.AutomaticChaff = !flight.AutomaticChaff;
        }
        if (pressed && args.KeyCode == Keys.Escape && (missionRecord != null || flight.FlightEnded))
        {
            args.Handled = args.SuppressKeyPress = true;
            if (flight.FlightEnded) FinishFlightSession();
            else if (MessageBox.Show(this, "End the current mission and view the debrief?", "End mission",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                flight.AbortMission();
                Advance();
            }
            return;
        }
        if (pressed && args.KeyCode == Keys.Space && missionRecord != null) triggerPending = true;
        if (pressed && args.KeyCode == Keys.F4 && EnsurePlayerVisual())
        {
            if (args.Shift)
            {
                chaseView = false;
                if (fixedCamera.HasValue) fixedCamera = null;
                else SelectFixedTrackingView(true);
            }
            else
            {
                fixedCamera = null;
                chaseView = !(chaseView || crashChaseView);
            }
            crashChaseView = false;
            refreshScene = true;
            Advance();
        }
        if (pressed && missionRecord != null && args.KeyCode >= Keys.D1 && args.KeyCode <= Keys.D5)
        {
            SelectCockpit((CdCockpitView)(args.KeyCode - Keys.D1 + 1));
        }
        if (pressed && missionRecord != null && args.KeyCode == Keys.D6)
        {
            if (args.Shift) SelectUnobstructedView();
            else SelectChaseView();
        }
        if (pressed && missionRecord != null && args.KeyCode == Keys.D7)
            SelectFixedTrackingView(true);
        if (pressed && missionRecord != null && args.KeyCode == Keys.D8)
            SelectFixedTrackingView(false);
        if (pressed && args.KeyCode == Keys.F7)
        {
            try
            {
                EnsureSoundAssetsLoaded();
                soundEnabled = !soundEnabled;
                if (!soundEnabled) StopOneShotSounds();
                if (!soundEnabled) StopMusic();
                UpdateEngineSound(soundEnabled && flight.EnginePowered && !flight.FlightEnded && clock.IsRunning);
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is InvalidDataException) &&
                    !(error is UnauthorizedAccessException) && !(error is InvalidOperationException)) throw;
                MessageBox.Show(this, error.Message, "Could not load the CD audio", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        if (args.KeyData == (Keys.Shift | Keys.H) && minimalHudOption != null)
        {
            if (pressed) minimalHudOption.Checked = !minimalHudOption.Checked;
            args.Handled = args.SuppressKeyPress = true;
            return;
        }
        if (pressed && args.KeyCode == Keys.H && missionRecord != null)
        {
            try
            {
                LoadCdHud();
                showCdHud = !showCdHud;
                refreshScene = true;
                Advance();
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is InvalidDataException) &&
                    !(error is UnauthorizedAccessException)) throw;
                MessageBox.Show(this, error.Message, "Could not load the CD HUD", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        if (pressed && args.KeyCode == Keys.T && missionRecord != null)
        {
            showTactical = !showTactical;
            Invalidate();
        }
        if (pressed && args.KeyCode == Keys.F8)
        {
            showFlightTelemetry = !showFlightTelemetry;
            Invalidate();
        }
        if (args.KeyCode == Keys.F5)
        {
            if (pressed)
            {
                ResetFlight();
                held.Add(Keys.F5);
                Advance();
            }
            return;
        }
        if (args.KeyCode == Keys.OemMinus || args.KeyCode == Keys.Subtract ||
            args.KeyCode == Keys.Oemplus || args.KeyCode == Keys.Add)
        {
            if (pressed)
            {
                bool slower = args.KeyCode == Keys.OemMinus || args.KeyCode == Keys.Subtract;
                if (args.Control && missionRecord != null)
                {
                    tacticalRange = CdTacticalMap.AdjustRange(tacticalRange, slower, !slower);
                    Invalidate();
                    return;
                }
                int increment = args.Shift ? 5 : 25;
                int speed = Math.Max(50, Math.Min(100, speedPercent + (slower ? -increment : increment)));
                if (speed != speedPercent)
                {
                    Advance();
                    speedPercent = speed;
                    Text = speedPercent == 100 ? flightTitle : flightTitle + " | " + speedPercent + "% flight speed";
                }
            }
            return;
        }
        if (pressed && args.KeyCode == Keys.C && args.Shift)
        {
            unobstructedView = false;
            showCockpit = !showCockpit;
            Invalidate();
        }
        if (pressed && args.KeyCode == Keys.M && missionRecord != null && args.Modifiers == Keys.None)
        {
            rocketPairPending = true;
            args.Handled = args.SuppressKeyPress = true;
            return;
        }
        bool bracket = args.KeyCode == Keys.OemOpenBrackets || args.KeyCode == Keys.OemCloseBrackets;
        if (missionRecord != null && bracket && !args.Shift)
        {
            args.Handled = args.SuppressKeyPress = true;
            if (pressed)
            {
                flight.CycleWeapon(args.KeyCode == Keys.OemCloseBrackets ? 1 : -1);
                Advance();
            }
            return;
        }
        if (missionRecord != null &&
            (args.KeyCode == Keys.Tab || args.KeyCode == Keys.Enter || bracket))
        {
            args.Handled = args.SuppressKeyPress = true;
            if (pressed && flight.CanSelectTarget && navigationPlacements.Length != 0 &&
                !ExternalViewActive && !unobstructedView)
            {
                targetCyclePending = args.KeyCode == Keys.OemOpenBrackets ? -1 : 1;
                Advance();
            }
            return;
        }
        if (args.KeyCode == Keys.E) flight.AdjustCollective(1);
        if (args.KeyCode == Keys.D) flight.AdjustCollective(-1);
        base.OnKeyDown(args);
    }

    private bool TrySelectWeaponKey(KeyEventArgs args, bool pressed)
    {
        if (args.Modifiers != Keys.None) return false;
        int slot = Array.IndexOf(AlternateKeyboard ? AlternateWeaponKeys : WeaponKeys, args.KeyCode);
        if (slot >= 0)
        {
            if (pressed) flight.SelectWeapon(slot);
            return true;
        }
        if (!AlternateKeyboard) return false;
        switch (args.KeyCode)
        {
            case Keys.A: if (pressed) flight.CutCollective(); return true;
            case Keys.S: if (pressed) tacticalZoomMotion = -1; return true;
            case Keys.M: if (pressed) tacticalZoomMotion = 0; return true;
            case Keys.G: if (pressed) tacticalZoomMotion = 1; return true;
            default: return false;
        }
    }

    private WindowsController.Buttons UpdateControllerButtons(WindowsController.Buttons buttons)
    {
        var pressed = buttons & ~previousControllerButtons;
        previousControllerButtons = buttons;
        int collectiveStep = WindowsController.CollectiveDirection(pressed);
        if (collectiveStep != 0 && !held.Contains(Keys.E) && !held.Contains(Keys.D))
            flight.AdjustCollective(collectiveStep);
        return pressed;
    }

    private int DemoViewMode
    {
        get { return chaseView || crashChaseView ? 6 : fixedCamera.HasValue ? 7 : (int)cockpitView; }
    }

    private void ApplyDemoKey(byte key)
    {
        if (key == 0x1a || key == 0x1b) flight.CycleWeapon(key == 0x1a ? -1 : 1);
        int slot = AlternateKeyboard ? Array.IndexOf(AlternateWeaponScans, key) :
            key >= 0x2c && key <= 0x31 ? key - 0x2c : -1;
        if (slot >= 0) flight.SelectWeapon(slot);
        if (!AlternateKeyboard && key == 0x32) LaunchRocketPairAtNavigationTarget();
        if (AlternateKeyboard)
        {
            if (key == 0x1e) flight.CutCollective();
            if (key == 0x1f) tacticalZoomMotion = -1;
            if (key == 0x32) tacticalZoomMotion = 0;
            if (key == 0x22) tacticalZoomMotion = 1;
        }
        if (key >= 0x3b && key <= 0x44)
            SelectDisplaySlot(key - 0x3b);
        else if (key == 0x57 || key == 0x58)
            SelectDisplaySlot(key - 0x57 + 10);
        if (key == 0x02) SelectCockpit(CdCockpitView.Forward);
        else if (key >= 0x03 && key <= 0x06)
        {
            SelectCockpit((CdCockpitView)(key - 1));
        }
        else if (key == 0x07)
        {
            SelectChaseView();
        }
        else if (key == 0x08 || key == 0x09)
        {
            SelectFixedTrackingView(key == 0x08);
        }
    }

    private void SelectChaseView()
    {
        if (!EnsurePlayerVisual()) return;
        fixedCamera = null;
        crashChaseView = false;
        if (!chaseView) flight.ResetMissileWarning();
        chaseView = true;
        refreshScene = true;
    }

    private void SelectFixedTrackingView(bool replaceAnchor)
    {
        if (!EnsurePlayerVisual()) return;
        if (replaceAnchor || !fixedCamera.HasValue)
        {
            flight.ResetMissileWarning();
        }
        chaseView = crashChaseView = false;
        if (replaceAnchor || !fixedCameraAnchor.HasValue) fixedCameraAnchor = flight.CaptureFixedCamera();
        fixedCamera = fixedCameraAnchor;
        refreshScene = true;
    }

    private void SelectUnobstructedView()
    {
        unobstructedView = true;
        chaseView = crashChaseView = false;
        fixedCamera = null;
        showCockpit = showCdCockpit = false;
        refreshScene = true;
    }

    private bool EnsurePlayerVisual()
    {
        if (missionRecord == null || missionRecord.PlayerPlacement == null) return false;
        int exterior = (int)CdCockpitView.Compact - 1;
        if (cdCockpits[exterior] == null && source.HasCockpit(CdCockpitView.Compact))
            cdCockpits[exterior] = source.ReadCockpit(CdCockpitView.Compact);
        if (playerSprites == null)
        {
            playerSprites = source.LoadPlayerSprites(missionRecord);
        }
        if (playerVisual == null)
        {
            playerVisual = new[] { new CdGroundTarget(source, missionRecord.PlayerPlacement, false) { ObjectSlot = 61 } };
        }
        return playerSprites.Length != 0;
    }

    private bool TrySelectDisplay(KeyEventArgs args, bool pressed)
    {
        int slot;
        Keys key = args.KeyCode;
        if (key >= Keys.F1 && key <= Keys.F12 &&
            (args.Control || (!args.Alt && !args.Shift && (key <= Keys.F3 || key >= Keys.F9))))
        {
            slot = key - Keys.F1;
        }
        else
        {
            bool right = key == Keys.A || key == Keys.S;
            if (!right && key != Keys.W) return false;
            int direction = (key == Keys.W && !args.Shift) || key == Keys.S ? 1 : -1;
            slot = ((int)(right ? rightDisplayMode : leftDisplayMode) + direction + 6) % 6;
            if (right) slot += 6;
        }
        if (pressed)
        {
            SelectDisplaySlot(slot);
            Advance();
        }
        return true;
    }

    private void SelectDisplaySlot(int slot)
    {
        if (slot >= 6) rightDisplayMode = (CdDisplayMode)(slot - 6);
        else leftDisplayMode = (CdDisplayMode)slot;
        refreshScene = true;
    }
    protected override void OnKeyUp(KeyEventArgs args)
    {
        if (resumeKey == args.KeyCode) resumeKey = Keys.None;
        held.Remove(args.KeyCode);
        base.OnKeyUp(args);
    }

    private bool TargetLockView
    {
        get { return !ExternalViewActive && !unobstructedView &&
            (!showCdCockpit || cockpitView == CdCockpitView.Forward || cockpitView == CdCockpitView.Compact); }
    }

    // With a selected slot, DOS advances from that slot even when it has just become obscured.
    internal static int CycleVisibleTarget(PlacementMarker[] placements, CdGroundTarget[] targets,
        IDictionary<CdGroundTarget, int> visible, int current, int direction, int[] slotDepths = null)
    {
        if (current < 0)
        {
            int best = -1, bestDepth = int.MaxValue; bool tied = false;
            for (int i = 0; i < placements.Length; i++)
            {
                int depth;
                if (!visible.TryGetValue(targets[placements[i].GroundTargetIndex], out depth) || depth > bestDepth)
                    continue;
                if (depth == bestDepth) { tied = true; continue; }
                best = i;
                bestDepth = depth;
                tied = false;
            }
            if (!tied || slotDepths == null) return best;
            int[] order = OrderObjectSlots(slotDepths);
            for (int rank = 1; rank < order.Length; rank++)
            {
                for (int i = 0; i < placements.Length; i++)
                {
                    int depth;
                    if (placements[i].TargetSlot == order[rank] &&
                        visible.TryGetValue(targets[placements[i].GroundTargetIndex], out depth) && depth == bestDepth)
                        return i;
                }
            }
            return best;
        }
        for (int offset = 1; offset < placements.Length; offset++)
        {
            int index = (current + offset * direction + placements.Length) % placements.Length;
            if (visible.ContainsKey(targets[placements[index].GroundTargetIndex])) return index;
        }
        return -1;
    }

    internal static int[] OrderObjectSlots(int[] depths, int[] workspace = null)
    {
        // The CD visits the sorted slots backwards. A tied lock goes to the last eligible slot visited.
        int[] order = workspace ?? new int[depths.Length];
        for (int slot = 1; slot < order.Length; slot++) order[slot] = slot;
        for (int end = order.Length - 1; end > 1; end--)
        {
            int maximum = end;
            for (int candidate = end - 1; candidate > 0; candidate--)
                if (depths[order[candidate]] >= depths[order[maximum]]) maximum = candidate;
            int previous = order[end];
            order[end] = order[maximum];
            order[maximum] = previous;
        }
        return order;
    }

    private CdGroundTarget NavigationTarget()
    {
        return navigationIndex < 0 ? null : flight.GroundTargets[navigationPlacements[navigationIndex].GroundTargetIndex];
    }

    private void LaunchRocketPairAtNavigationTarget()
    {
        var target = NavigationTarget();
        // The DOS shortcut combines the updated launch pose with the last object projection.
        int? projectedDepth = target == null ? null : ProjectedTargetDepth(target);
        flight.LaunchRocketPair(target, projectedDepth);
    }

    private int? ProjectedTargetDepth(CdGroundTarget target)
    {
        int depth;
        return target.LastProjectedDepth ??
            (terrain.VisibleTargetDepths.TryGetValue(target, out depth) ? depth : (int?)null);
    }

    private void ClearDisruptedTargetLock()
    {
        if (!flight.TargetLockDisrupted || navigationIndex < 0) return;
        navigationIndex = -1;
        refreshScene = true;
    }
    protected override void OnActivated(EventArgs args)
    {
        if (timer.Enabled && !paused) clock.Start();
        base.OnActivated(args);
    }

    protected override void OnDeactivate(EventArgs args)
    {
        FreezeFlightClock();
        held.Clear();
        resumeKey = Keys.None;
        triggerPending = false;
        rocketPairPending = false;
        previousControllerButtons = 0;
        targetCyclePending = 0;
        flight.ClearCountermeasureRequests();
        UpdateEngineSound(false);
        StopOneShotSounds();
        if (music != null) music.Suspend();
        ModernAudioEngine.Shared.StopSong();
        base.OnDeactivate(args);
    }

    private void UpdateEngineSound(bool play)
    {
        bool rotorPlaying = soundChannels.SetRotorPlaying(play);
        if (SmoothAudioEnabled)
        {
            if (engineSound != null) engineSound.Update(false, flight.RotorIncrement);
            ModernAudioEngine.Shared.UpdateRotor(rotorPlaying, flight.RotorIncrement);
        }
        else
        {
            ModernAudioEngine.Shared.UpdateRotor(false, flight.RotorIncrement);
            if (engineSound != null) engineSound.Update(rotorPlaying, flight.RotorIncrement);
        }
    }

    private void StopOneShotSounds()
    {
        ModernAudioEngine.Shared.StopOneShot();
        if (weaponSounds != null)
            foreach (var sound in weaponSounds) sound.Stop();
        if (radioSounds != null)
            foreach (var sound in radioSounds) sound.Stop();
    }

    private void StopMusic()
    {
        ModernAudioEngine.Shared.StopSong();
        if (music != null) music.Dispose();
    }

    private void UpdateMusic(double now)
    {
        if (!soundEnabled || missionRecord == null || (sharedSettings != null && !sharedSettings.Music)) return;
        bool? outcome = flight.FlightEnded ? (bool?)flight.MissionSucceeded : null;
        if (!musicLoaded || musicOutcome != outcome)
        {
            StopMusic();
            music = null;
            activeMusicSequence = null;
            musicLoaded = true;
            musicOutcome = outcome;
            try
            {
                activeMusicSequence = source.ReadMusicSequence(missionRecord, outcome);
                if (activeMusicSequence != null)
                {
                    if (activeMusicSynth == MusicSynthMode.WindowsMidi)
                        music = new CdMidiPlayback(activeMusicSequence);
                    else
                    {
                        ModernAudioEngine.Shared.SetMusicMode(activeMusicSynth);
                        ModernAudioEngine.Shared.PlaySong(activeMusicSequence, true);
                    }
                }
            }
            catch (IOException) { }
            catch (InvalidDataException) { }
        }
        if (music != null) music.Update(now);
    }

    protected override void OnPaintBackground(PaintEventArgs args)
    {
        if (GpuPresentActive) return;
        base.OnPaintBackground(args);
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        if (GpuPresentActive)
        {
            if (!first) RenderGpuFrame();
            return;
        }
        base.OnPaint(args);
        if (first) return;
        Rectangle rect = ViewRectangle();
        if (displayedFlightEnded)
        {
            DrawDebrief(args.Graphics, rect);
            return;
        }
        if (bitmap == null) return;
        var sceneState = args.Graphics.Save();
        try
        {
            args.Graphics.CompositingQuality = CompositingQuality.HighSpeed;
            if (displayedShake != 0)
            {
                // VGA shake advances the display start by 81 or 82 bytes per phase and pans by one pel.
                int pan = displayedShake - ((displayedShake & 1) != 0 ? 4 : 0);
                args.Graphics.SetClip(rect, CombineMode.Intersect);
                args.Graphics.CompositingMode = CompositingMode.SourceCopy;
                BlitScaledScene(args.Graphics, rect);
                args.Graphics.TranslateTransform(-pan * rect.Width / 320f, -displayedShake * rect.Height / 240f);
                BlitScaledScene(args.Graphics, rect);
                args.Graphics.CompositingMode = CompositingMode.SourceOver;
            }
            else
            {
                args.Graphics.CompositingMode = CompositingMode.SourceCopy;
                BlitScaledScene(args.Graphics, rect);
                args.Graphics.CompositingMode = CompositingMode.SourceOver;
            }
            Rectangle cockpitRect = CockpitRectangle(rect);
            CdCockpitView activeView = ExternalViewActive ? CdCockpitView.Compact : cockpitView;
            Bitmap activeWings = MinimalHudActive ? null : ActiveWidescreenCockpitWings(activeView);
            Rectangle cockpitDrawRect = activeWings != null ? ExtendedCockpitRectangle(rect) : cockpitRect;
            bool compact = showCdCockpit && cockpitView == CdCockpitView.Compact;
            bool mountedHud = !MinimalHudActive && showCdHud && !ExternalViewActive && !unobstructedView && TargetLockView &&
                (compact || (missionRecord != null && showCdCockpit && showCockpit));
            args.Graphics.SetClip(rect, CombineMode.Intersect);
            if (ExternalViewActive)
            {
                var exterior = cdCockpits[(int)CdCockpitView.Compact - 1];
                if (exterior != null) DrawCachedFlightCockpit(args.Graphics, cockpitDrawRect, exterior, activeWings);
            }
            else if (MinimalHudActive && showCdHud)
            {
                Bitmap cues = PrepareMinimalFlightCues();
                BlitPixelLockedCockpit(args.Graphics, cockpitRect, cues);
            }
            else if (mountedHud)
            {
                DrawCompositedCockpitAndHud(args.Graphics, cockpitDrawRect, cdCockpits[(int)cockpitView - 1], activeWings,
                    displayedCamera, terrain.HudSymbols, compact);
            }
            else if (!MinimalHudActive && showCockpit && showCdCockpit)
            {
                DrawCachedFlightCockpit(args.Graphics, cockpitDrawRect, cdCockpits[(int)cockpitView - 1], activeWings);
            }
            if (showCdHud && !ExternalViewActive && !unobstructedView)
                DrawCdHud(args.Graphics, rect, cockpitRect, displayedCamera, terrain.HudSymbols, TargetLockView && !mountedHud);
        }
        finally { args.Graphics.Restore(sceneState); }
        double fpsNow = clock.Elapsed.TotalSeconds;
        fpsFrameCount++;
        if (fpsNow - fpsWindowStart >= 0.5)
        {
            measuredFps = fpsFrameCount / Math.Max(0.001, fpsNow - fpsWindowStart);
            fpsFrameCount = 0;
            fpsWindowStart = fpsNow;
        }
        if (showFlightTelemetry)
        {
            string telemetry = String.Format(
                "{0:F0} FPS ({1}, {2})   Tick {3}   Pitch {4:+0;-0;0} px   Bank {5:+0;-0;0} px   Yaw {6:+0.0;-0.0;0.0}°/s",
                measuredFps, activeDetailName, GpuPresentActive ? "D3D11" : "CPU", flight.FlightTicks, displayedCamera.nativePitch, displayedCamera.nativeBank, flight.YawDegreesPerSecond);
            TextRenderer.DrawText(args.Graphics, telemetry, Font,
                new Rectangle(rect.Left + 12, rect.Top + 108, rect.Width - 24, 20), Color.White, Color.Black,
                TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
        if (showFlightTelemetry && displayedCdSeconds >= 0)
        {
            string fuel = flight.MissionEnding ? "Objectives complete"
                : displayedFuelExhausted ? "Fuel exhausted"
                : String.Format("Fuel {0:00}:{1:00}", displayedCdSeconds / 60, displayedCdSeconds % 60);
            TextRenderer.DrawText(args.Graphics,
                fuel, Font, new Point(rect.Left + 12, rect.Top + 84), Color.White, Color.Black);
        }
        if (showFlightTelemetry && flight.GroundTargets.Length > 0)
            TextRenderer.DrawText(args.Graphics,
                (flight.FuelTargets.Length == flight.GroundTargets.Length ? "Tanks remaining " : "Objects remaining ") +
                flight.GroundTargetsRemaining, Font,
                new Point(rect.Left + 12, rect.Top + 108), Color.White, Color.Black);
        if (showFlightTelemetry && displayedAirframe.HasValue)
            TextRenderer.DrawText(args.Graphics, flight.AircraftLost ? "Aircraft disabled" :
                "Airframe " + displayedAirframe.Value + "/" + missionRecord.Setup.EnduranceSetting, Font,
                new Point(rect.Left + 12, rect.Top + 132), Color.White, Color.Black);
        if (displayedImpact && showFlightTelemetry)
        {
            TextRenderer.DrawText(args.Graphics, displayedObjectImpact ? "Object impact" : "Terrain impact", Font,
                new Rectangle(rect.Left + 12, rect.Top + 58, rect.Width - 24, 20), Color.Orange, Color.Black,
                TextFormatFlags.Left | TextFormatFlags.SingleLine);
        }
        PlacementMarker navigation = navigationIndex < 0 ? null : navigationPlacements[navigationIndex];
        if (navigation != null)
        {
            Point position = NavigationTarget().WorldPosition;
            if (position.X != navigation.X || position.Y != navigation.Y)
                navigation = new PlacementMarker(position.X, position.Y, navigation.Marked);
        }
        if (navigation != null && showFlightTelemetry && !unobstructedView)
        {
            var cue = NavigationCue.From(displayedCamera, navigation);
            string name = String.Format("Target {0}/{1}", navigationIndex + 1, navigationPlacements.Length);
            string course = cue.TurnDegrees == 0 ? "Ahead" :
                String.Format("{0}° {1}", Math.Abs(cue.TurnDegrees), cue.TurnDegrees < 0 ? "left" : "right");
            string caption = String.Format("{0}   ·   {1:000}°   ·   {2:0} map units   ·   {3}",
                name, cue.Bearing, cue.Range, course);
            TextRenderer.DrawText(args.Graphics, caption, Font,
                new Rectangle(rect.Left + 12, rect.Top + 34, rect.Width - 24, 20),
                Color.Aquamarine, Color.Black, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
    }

    private Rectangle ViewRectangle()
    {
        double scale = Math.Min(ClientSize.Width / (double)Terrain.Width, ClientSize.Height / (double)Terrain.Height);
        int width = (int)(Terrain.Width * scale), height = (int)(Terrain.Height * scale);
        return new Rectangle((ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);
    }

    internal static Rectangle CockpitRectangle(Rectangle view)
    {
        // Keep the original 320x240 (4:3) cockpit artwork unstretched and centered inside widescreen frames.
        int width = Math.Min(view.Width, (view.Height * 4 + 1) / 3);
        int height = Math.Min(view.Height, (width * 3 + 2) / 4);
        return new Rectangle(view.Left + (view.Width - width) / 2, view.Top + (view.Height - height) / 2, width, height);
    }

    internal static Rectangle ExtendedCockpitRectangle(Rectangle view)
    {
        // Exact unstretched 428:240 (54px left + 320px original 4:3 center + 54px right) locked so the
        // middle 320x240 aligns pixel-for-pixel with CockpitRectangle(view).
        Rectangle center = CockpitRectangle(view);
        if (center.Width <= 0 || center.Height <= 0) return center;
        int width = (int)Math.Round(center.Height * 428.0 / 240.0);
        return new Rectangle(center.Left + (center.Width - width) / 2, center.Top, width, center.Height);
    }

    private Bitmap EnsureCockpitWing(CdCockpitView view)
    {
        int index = (int)view - 1;
        if (index < 0 || index >= cdCockpitWings.Length) return null;
        if (cdCockpitWingsChecked[index]) return cdCockpitWings[index];
        cdCockpitWingsChecked[index] = true;
        string file = "consol" + (int)view + "_wings.png";
        string[] candidates = {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "widescreen", file),
            Path.Combine(Directory.GetCurrentDirectory(), "widescreen", file)
        };
        foreach (string path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                using (var raw = new Bitmap(path))
                {
                    if (raw.Width != 428 || raw.Height != 240) continue;
                    var pargb = new Bitmap(428, 240, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(pargb))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.DrawImageUnscaled(raw, 0, 0);
                    }
                    cdCockpitWings[index] = pargb;
                    return pargb;
                }
            }
            catch { }
        }
        return null;
    }

    private Bitmap ActiveWidescreenCockpitWings(CdCockpitView view)
    {
        if (widescreenCockpitOption != null && !widescreenCockpitOption.Checked) return null;
        return EnsureCockpitWing(view);
    }

    private void DrawCdHud(Graphics graphics, Rectangle view, Rectangle cockpitViewRect, Camera camera, HudSheet symbols, bool showInstruments = true)
    {
        bool compact = showCdCockpit && cockpitView == CdCockpitView.Compact;
        bool mounted = compact || (missionRecord != null && showCdCockpit && showCockpit);
        if (showInstruments && MinimalHudActive)
            DrawMinimalPanel(graphics, view, camera, symbols);
        else if (showInstruments && mounted)
            DrawMountedCockpitDisplays(graphics, cockpitViewRect, camera, symbols, compact);
        var state = graphics.Save();
        try
        {
            graphics.TranslateTransform(view.Left, view.Top);
            graphics.ScaleTransform(view.Width / 960f, view.Height / 540f);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            if (terrain.NativeTargetAnchor.HasValue && !terrain.SmoothTargetAnchor.HasValue)
            {
                var markerState = graphics.Save();
                try
                {
                    graphics.ScaleTransform(Terrain.Width / 640f, Terrain.Height / 480f);
                    symbols.DrawNativeTargetMarker(graphics, terrain.NativeTargetAnchor.Value);
                }
                finally { graphics.Restore(markerState); }
            }
        }
        finally { graphics.Restore(state); }
    }

    private bool MinimalHudActive
    {
        get { return minimalHudOption != null && minimalHudOption.Checked && !ExternalViewActive &&
            !unobstructedView && cockpitView == CdCockpitView.Forward; }
    }

    private Bitmap PrepareMinimalFlightCues()
    {
        // Rasterize each DOS pixel as exactly 2x2. Scaling into the 960x540 panel overlay
        // first would turn identical strokes into alternating two- and three-pixel columns.
        // Present this buffer before DrawMinimalPanel reuses it for the live instruments.
        return PrepareCockpitAndHudBuffer(null, null, displayedCamera, terrain.HudSymbols,
            compact: true, scale: 2, minimal: true);
    }

    private void DrawMinimalPanel(Graphics graphics, Rectangle view, Camera camera, HudSheet symbols)
    {
        // Sample the live instruments with their original labels, selectors and backgrounds.
        Bitmap panel = PrepareCockpitAndHudBuffer(cdCockpits[0], null, camera, symbols, false, 2, panelOnly: true);
        var state = graphics.Save();
        try
        {
            graphics.TranslateTransform(view.Left, view.Top);
            graphics.ScaleTransform(view.Width / 960f, view.Height / 540f);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;

            // Source coordinates are in the CD's 320x240 space. Destinations use the 960x540 overlay.
            DrawInstrument(graphics, panel, 67, 161, 82, 71, 8, 390);     // left display
            DrawInstrument(graphics, panel, 171, 161, 82, 71, 788, 390);  // right display
            DrawInstrument(graphics, panel, 41, 166, 16, 32, 660, 468);   // lift and engine
            DrawInstrument(graphics, panel, 265, 166, 45, 32, 692, 468);  // fuel and countermeasures
            DrawInstrument(graphics, panel, 266, 199, 50, 39, 430, 454);  // warning radar
            DrawInstrument(graphics, panel, 128, 146, 19, 9, 386, 514);   // IR
            DrawInstrument(graphics, panel, 172, 146, 19, 9, 536, 514);   // R
            if (camera.weapon.HasValue)
                DrawInstrument(graphics, panel, 8, 205, 43, 30, 178, 472); // ammo and weapon
        }
        finally { graphics.Restore(state); }
    }

    private static void DrawInstrument(Graphics graphics, Bitmap panel, int x, int y, int w, int h, int left, int top)
    {
        graphics.DrawImage(panel, new Rectangle(left, top, w * 2, h * 2),
            new Rectangle(x * 2, y * 2, w * 2, h * 2), GraphicsUnit.Pixel);
    }

    private void DrawMountedCockpitDisplays(Graphics graphics, Rectangle cockpitViewRect, Camera camera, HudSheet symbols,
        bool compact, bool minimal = false, bool panelOnly = false)
    {
        const int left = (72 - 4) * 2, right = (176 - 4) * 2, panelTop = 174 * 2;
        var state = graphics.Save();
        try
        {
            // The sprite routines draw at twice the 320x240 DOS coordinates; map uniformly into the 4:3 cockpit rect.
            graphics.TranslateTransform(cockpitViewRect.Left, cockpitViewRect.Top);
            graphics.ScaleTransform(cockpitViewRect.Width / 640f, cockpitViewRect.Height / 480f);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            Color hudColor = terrain.HudColor(camera);
            if (!panelOnly)
            {
                if (compassOption.Checked) symbols.DrawMountedCompass(graphics, camera.headingRaw);
                cdHud.DrawMountedFlightSymbology(graphics, camera, symbols, hudColor,
                    horizonOption.Checked, instrumentsOption.Checked);
                if (instrumentsOption.Checked)
                    cdHud.DrawMountedReadouts(graphics, camera, symbols, hudColor,
                        fpsCounterOption != null && fpsCounterOption.Checked ? (int?)Math.Round(measuredFps) : null, minimal);
            }
            if (compact) return;
            DrawCdDisplay(graphics, camera, symbols, leftDisplayMode, displayedLeftDisplayFailed, left, panelTop);
            DrawCdDisplay(graphics, camera, symbols, rightDisplayMode, displayedRightDisplayFailed, right, panelTop);
            symbols.DrawDisplaySelector(graphics, (int)leftDisplayMode, false, left, 326, 120);
            symbols.DrawDisplaySelector(graphics, (int)rightDisplayMode, true, right, 326, 120);
            DrawMissileWarning(graphics, camera, symbols, (272 - 4) * 2, 203 * 2);
            DrawPanelGauge(graphics, 272, displayedFuelGauge, warmGaugeColor);
            DrawPanelGauge(graphics, 48, displayedLiftGauge, warmGaugeColor);
            DrawPanelGauge(graphics, 56, displayedEngineGauge, alarmGaugeColor);
            symbols.DrawDisplayFrame(graphics, displayedMissileWarning ? 53 : 52, (140 - 4) * 2, 153 * 2);
            symbols.DrawDisplayFrame(graphics, displayedTurretWarning ? 55 : 54, (184 - 4) * 2, 153 * 2);
            if (camera.weapon.HasValue)
            {
                int weapon = camera.weapon.Value;
                symbols.Weapon(graphics, weapon, (16 - 4) * 2, 217 * 2);
                symbols.DrawDisplayFrame(graphics, 37, (12 - 4) * 2, 201 * 2);
                panelGaugeBrush.Color = hudColor;
                graphics.FillRectangle(panelGaugeBrush, (12 - 4 + weapon * 8) * 2, 201 * 2, 4, 2);
                symbols.StoreNumber(graphics, camera.ammunition, 4, (24 - 4) * 2, 208 * 2, 2);
                symbols.StoreNumber(graphics, (uint)camera.chaff, 2, (302 - 4) * 2, 178 * 2, 2);
                symbols.StoreNumber(graphics, (uint)camera.flares, 2, (302 - 4) * 2, 187 * 2, 2);
            }
        }
        finally { graphics.Restore(state); }
    }

    private void DrawPanelGauge(Graphics graphics, int dosX, int rows, Color color)
    {
        const int bottom = (188 + 1) * 2;
        int x = (dosX - 4) * 2;
        graphics.FillRectangle(Brushes.Black, x, bottom - 44, 4, 44);
        if (rows <= 0) return;
        panelGaugeBrush.Color = color;
        graphics.FillRectangle(panelGaugeBrush, x, bottom - rows * 2, 4, rows * 2);
    }

    private void DrawMissileWarning(Graphics graphics, Camera camera, HudSheet symbols, int x, int y)
    {
        symbols.DrawDisplayFrame(graphics, 57, x, y);
        foreach (var round in flight.RadarContacts())
        {
            Point contact;
            if (CdTacticalMap.TryMissileWarning(round, camera.xRaw, camera.yRaw, camera.sine, camera.cosine, out contact))
                symbols.Plot(graphics, 8, x + (22 + contact.X) * 2, y + (15 + contact.Y) * 2, 2);
        }
    }

    private void DrawCdDisplay(Graphics graphics, Camera camera, HudSheet symbols, CdDisplayMode mode, bool failed, int x, int y)
    {
        if (failed)
        {
            symbols.DrawDisplayFrame(graphics, 50, x, y);
            return;
        }
        switch (mode)
        {
            case CdDisplayMode.Map:
                if (showTactical)
                {
                    if (tacticalMapBitmap != null)
                        graphics.DrawImage(tacticalMapBitmap, new Rectangle(x, y, 160, 88));
                    cdHud.DrawTacticalMap(graphics, symbols,
                        CdTacticalMap.Project(camera, flight.GroundTargets, tacticalRange, tacticalPulse), x + 80, y + 64);
                }
                break;
            case CdDisplayMode.AirContacts:
                symbols.DrawDisplayFrame(graphics, 49, x, y);
                foreach (var contact in CdTacticalMap.ProjectAirContacts(camera, flight.RadarContacts()))
                    symbols.Plot(graphics, contact.kind, x + (39 + contact.x) * 2, y + (22 + contact.y) * 2, 2);
                break;
            case CdDisplayMode.Objectives:
                symbols.DrawDisplayFrame(graphics, 56, x, y);
                symbols.StoreNumber(graphics, (uint)flight.ObjectiveCount, 2, x + 130, y + 36, 2);
                symbols.StoreNumber(graphics, (uint)flight.ObjectivesRemaining, 2, x + 130, y + 56, 2);
                break;
            case CdDisplayMode.Damage:
                symbols.DrawDamage(graphics, displayedDamageWarnings, x, y);
                break;
            case CdDisplayMode.Camera:
                if (tacticalCameraVisible)
                {
                    graphics.DrawImage(tacticalCameraBitmap, new Rectangle(x, y, 160, 88));
                    if (tacticalCameraRange.HasValue)
                        cdHud.DrawCameraRange(graphics, symbols, x, y, tacticalCameraRange.Value);
                    break;
                }
                if (GpuTerrainActive && UpdateForwardCameraCropFromTactical())
                {
                    graphics.DrawImageUnscaled(forwardCameraCropBitmap, x, y);
                    break;
                }
                if (bitmap != null)
                {
                    // DOS 0x9980->0x9a91 displays the center 80x88 crop of the forward view when no target is locked.
                    if (GpuPresentActive && UpdateForwardCameraCropFromPixels())
                    {
                        graphics.DrawImageUnscaled(forwardCameraCropBitmap, x, y);
                        break;
                    }
                    var forwardCrop = new Rectangle(
                        bitmap.Width * 56 / 192, bitmap.Height * 51 / 214,
                        bitmap.Width * 80 / 192, bitmap.Height * 88 / 214);
                    graphics.DrawImage(bitmap, new Rectangle(x, y, 160, 88), forwardCrop, GraphicsUnit.Pixel);
                    break;
                }
                symbols.DrawDisplayFrame(graphics, 51, x, y);
                break;
            case CdDisplayMode.Off:
                symbols.DrawDisplayFrame(graphics, 51, x, y);
                break;
        }
    }

    internal static void DrawCdCockpit(Graphics graphics, Rectangle view, Bitmap cockpit)
    {
        DrawCdCockpit(graphics, view, cockpit, new Rectangle(0, 0, cockpit.Width, cockpit.Height));
    }

    private static int CockpitBufferScale(Rectangle view)
    {
        if (view.Height <= 480) return 2;
        if (view.Height % 720 == 0) return 3;
        if (view.Height % 480 == 0) return 2;
        return Math.Min(4, Math.Max(3, (view.Height + 239) / 240));
    }

    private Bitmap EnsureScaledCockpitCache(Bitmap cockpit, Bitmap wings, int scale)
    {
        const int wingWidth = 54;
        int logicalW = wings != null ? 428 : 320;
        int width = logicalW * scale, height = 240 * scale;
        if (scaledCockpitCache == null || scaledCockpitSource != cockpit || scaledCockpitWings != wings ||
            scaledCockpitCache.Width != width || scaledCockpitCache.Height != height)
        {
            if (scaledCockpitCache != null) scaledCockpitCache.Dispose();
            scaledCockpitCache = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var cacheGraphics = Graphics.FromImage(scaledCockpitCache))
            {
                cacheGraphics.CompositingMode = CompositingMode.SourceCopy;
                cacheGraphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                cacheGraphics.PixelOffsetMode = PixelOffsetMode.Half;
                if (wings != null)
                {
                    cacheGraphics.DrawImage(wings, new Rectangle(0, 0, width, height),
                        new Rectangle(0, 0, wings.Width, wings.Height), GraphicsUnit.Pixel);
                    if (cockpit != null)
                        DrawCdFlightCockpit(cacheGraphics, new Rectangle(wingWidth * scale, 0, 320 * scale, height), cockpit);
                }
                else
                {
                    DrawCdFlightCockpit(cacheGraphics, new Rectangle(0, 0, width, height), cockpit);
                }
            }
            scaledCockpitSource = cockpit;
            scaledCockpitWings = wings;
        }
        return scaledCockpitCache;
    }

    private void BlitScaledScene(Graphics graphics, Rectangle rect)
    {
        int dstW = rect.Width, dstH = rect.Height;
        int srcW = bitmap.Width, srcH = bitmap.Height;
        if (srcW == dstW && srcH == dstH)
        {
            graphics.DrawImageUnscaled(bitmap, rect.Left, rect.Top);
            return;
        }
        int[] src = terrain.RenderedPixels;
        if (src == null || src.Length != srcW * srcH)
        {
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(bitmap, rect);
            return;
        }
        if (sceneOutputBuffer == null || sceneOutputBuffer.Width != dstW || sceneOutputBuffer.Height != dstH)
        {
            if (sceneOutputBuffer != null) sceneOutputBuffer.Dispose();
            if (sceneDstHandle.IsAllocated) sceneDstHandle.Free();
            sceneDstPixels = new int[dstW * dstH];
            sceneDstHandle = GCHandle.Alloc(sceneDstPixels, GCHandleType.Pinned);
            sceneOutputBuffer = new Bitmap(dstW, dstH, dstW * 4, PixelFormat.Format32bppRgb, sceneDstHandle.AddrOfPinnedObject());
        }
        int[] dst = sceneDstPixels;
        int bands = Math.Min(8, Environment.ProcessorCount);
        if (dstW % srcW == 0 && dstH % srcH == 0)
        {
            int scaleX = dstW / srcW, scaleY = dstH / srcH;
            int rowBytes = dstW * sizeof(int);
            Parallel.For(0, bands, band =>
            {
                int syStart = band * srcH / bands;
                int syEnd = (band + 1) * srcH / bands;
                for (int sy = syStart; sy < syEnd; sy++)
                {
                    int srcRow = sy * srcW;
                    int dstRow0 = sy * scaleY * dstW;
                    if (scaleX == 2)
                    {
                        for (int sx = 0, dx = dstRow0; sx < srcW; sx++, dx += 2)
                        {
                            int p = src[srcRow + sx];
                            dst[dx] = p;
                            dst[dx + 1] = p;
                        }
                    }
                    else if (scaleX == 3)
                    {
                        for (int sx = 0, dx = dstRow0; sx < srcW; sx++, dx += 3)
                        {
                            int p = src[srcRow + sx];
                            dst[dx] = p;
                            dst[dx + 1] = p;
                            dst[dx + 2] = p;
                        }
                    }
                    else
                    {
                        for (int sx = 0, dx = dstRow0; sx < srcW; sx++, dx += scaleX)
                        {
                            int p = src[srcRow + sx];
                            for (int k = 0; k < scaleX; k++) dst[dx + k] = p;
                        }
                    }
                    int srcByteOff = dstRow0 * sizeof(int);
                    for (int rep = 1; rep < scaleY; rep++)
                        Buffer.BlockCopy(dst, srcByteOff, dst, (dstRow0 + rep * dstW) * sizeof(int), rowBytes);
                }
            });
        }
        else
        {
            int maxSx = srcW - 1, maxSy = srcH - 1;
            long stepX = ((long)srcW << 16) / dstW;
            long stepY = ((long)srcH << 16) / dstH;
            long startX = (stepX >> 1) - 32768;
            long startY = (stepY >> 1) - 32768;
            Parallel.For(0, bands, band =>
            {
                int yStart = band * dstH / bands;
                int yEnd = (band + 1) * dstH / bands;
                for (int y = yStart; y < yEnd; y++)
                {
                    long fy = startY + y * stepY;
                    if (fy < 0) fy = 0;
                    int sy0 = (int)(fy >> 16);
                    int wy = (int)((fy >> 8) & 255);
                    if (sy0 >= maxSy) { sy0 = maxSy; wy = 0; }
                    int sy1 = wy == 0 ? sy0 : sy0 + 1;
                    int row0 = sy0 * srcW, row1 = sy1 * srcW, dstRow = y * dstW;
                    int iwy = 256 - wy;
                    long fx = startX;
                    for (int x = 0; x < dstW; x++, fx += stepX)
                    {
                        long cfx = fx < 0 ? 0 : fx;
                        int sx0 = (int)(cfx >> 16);
                        int wx = (int)((cfx >> 8) & 255);
                        if (sx0 >= maxSx) { sx0 = maxSx; wx = 0; }
                        int sx1 = wx == 0 ? sx0 : sx0 + 1;
                        int p00 = src[row0 + sx0];
                        int p01 = src[row0 + sx1];
                        int p10 = src[row1 + sx0];
                        int p11 = src[row1 + sx1];
                        if (p00 == p01 && p00 == p10 && p00 == p11)
                        {
                            dst[dstRow + x] = p00;
                            continue;
                        }
                        int iwx = 256 - wx;
                        int w00 = (iwx * iwy) >> 8;
                        int w01 = (wx * iwy) >> 8;
                        int w10 = (iwx * wy) >> 8;
                        int w11 = 256 - w00 - w01 - w10;
                        uint u00 = (uint)p00, u01 = (uint)p01, u10 = (uint)p10, u11 = (uint)p11;
                        uint rb = (u00 & 0x00ff00ffu) * (uint)w00 + (u01 & 0x00ff00ffu) * (uint)w01 +
                                  (u10 & 0x00ff00ffu) * (uint)w10 + (u11 & 0x00ff00ffu) * (uint)w11;
                        uint g = (u00 & 0x0000ff00u) * (uint)w00 + (u01 & 0x0000ff00u) * (uint)w01 +
                                 (u10 & 0x0000ff00u) * (uint)w10 + (u11 & 0x0000ff00u) * (uint)w11;
                        dst[dstRow + x] = unchecked((int)(0xff000000u | ((rb >> 8) & 0x00ff00ffu) | ((g >> 8) & 0x0000ff00u)));
                    }
                }
            });
        }
        graphics.DrawImageUnscaled(sceneOutputBuffer, rect.Left, rect.Top);
    }

    private void BlitPixelLockedCockpit(Graphics graphics, Rectangle view, Bitmap buffer)
    {
        int dstW = view.Width, dstH = view.Height;
        int srcW = buffer.Width, srcH = buffer.Height;
        if (srcW == dstW && srcH == dstH)
        {
            graphics.DrawImageUnscaled(buffer, view.Left, view.Top);
            return;
        }
        if (dstW % srcW == 0 && dstH % srcH == 0)
        {
            if (dstH <= 720)
            {
                var state = graphics.Save();
                try
                {
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    graphics.DrawImage(buffer, view, new Rectangle(0, 0, srcW, srcH), GraphicsUnit.Pixel);
                }
                finally { graphics.Restore(state); }
                return;
            }
            EnsureCockpitOutputBuffer(dstW, dstH);
            if (cockpitSrcPixels == null || cockpitSrcPixels.Length != srcW * srcH)
                cockpitSrcPixels = new int[srcW * srcH];
            var intSrcBits = buffer.LockBits(new Rectangle(0, 0, srcW, srcH), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try { Marshal.Copy(intSrcBits.Scan0, cockpitSrcPixels, 0, cockpitSrcPixels.Length); }
            finally { buffer.UnlockBits(intSrcBits); }
            int[] isrc = cockpitSrcPixels, idst = cockpitDstPixels;
            int scaleX = dstW / srcW, scaleY = dstH / srcH, rowBytes = dstW * sizeof(int);
            int intBands = Math.Min(8, Environment.ProcessorCount);
            Parallel.For(0, intBands, band =>
            {
                int syStart = band * srcH / intBands;
                int syEnd = (band + 1) * srcH / intBands;
                for (int sy = syStart; sy < syEnd; sy++)
                {
                    int srcRow = sy * srcW, dstRow0 = sy * scaleY * dstW;
                    for (int sx = 0, dx = dstRow0; sx < srcW; sx++, dx += scaleX)
                    {
                        int p = isrc[srcRow + sx];
                        for (int k = 0; k < scaleX; k++) idst[dx + k] = p;
                    }
                    int srcByteOff = dstRow0 * sizeof(int);
                    for (int rep = 1; rep < scaleY; rep++)
                        Buffer.BlockCopy(idst, srcByteOff, idst, (dstRow0 + rep * dstW) * sizeof(int), rowBytes);
                }
            });
            graphics.DrawImageUnscaled(cockpitOutputBuffer, view.Left, view.Top);
            return;
        }
        // Fractional scales: fast parallel 2x2 bilinear on the integer-prescaled PArgb buffer (sharp-bilinear).
        EnsureCockpitOutputBuffer(dstW, dstH);
        if (cockpitSrcPixels == null || cockpitSrcPixels.Length != srcW * srcH)
            cockpitSrcPixels = new int[srcW * srcH];

        var srcBits = buffer.LockBits(new Rectangle(0, 0, srcW, srcH), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try { Marshal.Copy(srcBits.Scan0, cockpitSrcPixels, 0, cockpitSrcPixels.Length); }
        finally { buffer.UnlockBits(srcBits); }

        int[] src = cockpitSrcPixels, dst = cockpitDstPixels;
        int maxSx = srcW - 1, maxSy = srcH - 1;
        long stepX = ((long)srcW << 16) / dstW;
        long stepY = ((long)srcH << 16) / dstH;
        long startX = (stepX >> 1) - 32768;
        long startY = (stepY >> 1) - 32768;
        int bands = Math.Min(8, Environment.ProcessorCount);
        Parallel.For(0, bands, band =>
        {
            int yStart = band * dstH / bands;
            int yEnd = (band + 1) * dstH / bands;
            for (int y = yStart; y < yEnd; y++)
            {
                long fy = startY + y * stepY;
                if (fy < 0) fy = 0;
                int sy0 = (int)(fy >> 16);
                int wy = (int)((fy >> 8) & 255);
                if (sy0 >= maxSy) { sy0 = maxSy; wy = 0; }
                int sy1 = wy == 0 ? sy0 : sy0 + 1;
                int row0 = sy0 * srcW, row1 = sy1 * srcW, dstRow = y * dstW;
                int iwy = 256 - wy;
                long fx = startX;
                for (int x = 0; x < dstW; x++, fx += stepX)
                {
                    long cfx = fx < 0 ? 0 : fx;
                    int sx0 = (int)(cfx >> 16);
                    int wx = (int)((cfx >> 8) & 255);
                    if (sx0 >= maxSx) { sx0 = maxSx; wx = 0; }
                    int sx1 = wx == 0 ? sx0 : sx0 + 1;
                    int p00 = src[row0 + sx0];
                    int p01 = src[row0 + sx1];
                    int p10 = src[row1 + sx0];
                    int p11 = src[row1 + sx1];
                    if (p00 == p01 && p00 == p10 && p00 == p11)
                    {
                        dst[dstRow + x] = p00;
                        continue;
                    }
                    int iwx = 256 - wx;
                    int w00 = (iwx * iwy) >> 8;
                    int w01 = (wx * iwy) >> 8;
                    int w10 = (iwx * wy) >> 8;
                    int w11 = 256 - w00 - w01 - w10;
                    uint u00 = (uint)p00, u01 = (uint)p01, u10 = (uint)p10, u11 = (uint)p11;
                    uint rb = (u00 & 0x00ff00ffu) * (uint)w00 + (u01 & 0x00ff00ffu) * (uint)w01 +
                              (u10 & 0x00ff00ffu) * (uint)w10 + (u11 & 0x00ff00ffu) * (uint)w11;
                    uint ag = ((u00 >> 8) & 0x00ff00ffu) * (uint)w00 + ((u01 >> 8) & 0x00ff00ffu) * (uint)w01 +
                              ((u10 >> 8) & 0x00ff00ffu) * (uint)w10 + ((u11 >> 8) & 0x00ff00ffu) * (uint)w11;
                    dst[dstRow + x] = (int)(((rb >> 8) & 0x00ff00ffu) | (ag & 0xff00ff00u));
                }
            }
        });

        graphics.DrawImageUnscaled(cockpitOutputBuffer, view.Left, view.Top);
    }

    private void EnsureCockpitOutputBuffer(int dstW, int dstH)
    {
        if (cockpitOutputBuffer != null && cockpitOutputBuffer.Width == dstW && cockpitOutputBuffer.Height == dstH) return;
        if (cockpitOutputBuffer != null) cockpitOutputBuffer.Dispose();
        if (cockpitDstHandle.IsAllocated) cockpitDstHandle.Free();
        cockpitDstPixels = new int[dstW * dstH];
        cockpitDstHandle = GCHandle.Alloc(cockpitDstPixels, GCHandleType.Pinned);
        cockpitOutputBuffer = new Bitmap(dstW, dstH, dstW * 4, PixelFormat.Format32bppPArgb, cockpitDstHandle.AddrOfPinnedObject());
    }

    private void DrawCachedFlightCockpit(Graphics graphics, Rectangle view, Bitmap cockpit, Bitmap wings = null)
    {
        if (cockpit == null || view.Width <= 0 || view.Height <= 0) return;
        var cache = EnsureScaledCockpitCache(cockpit, wings, CockpitBufferScale(view));
        BlitPixelLockedCockpit(graphics, view, cache);
    }

    private bool UpdateForwardCameraCropFromTactical()
    {
        if (tacticalTerrain == null || displayedCamera == null) return false;
        const int miniW = 160, miniH = 90;
        if (forwardCameraMiniBitmap == null)
            forwardCameraMiniBitmap = new Bitmap(miniW, miniH, PixelFormat.Format32bppRgb);
        tacticalTerrain.Render(displayedCamera, forwardCameraMiniBitmap, 100, hazeOption == null || hazeOption.Checked,
            worldSprites: worldSprites, weather: flight.Weather, cannonSprites: cannonSprites,
            ballisticRounds: flight.BallisticRounds, fuelTargets: flight.FuelTargets, explosionSprites: explosionSprites,
            rocketSprites: rocketSprites, hellfireSprites: hellfireSprites, groundScenery: groundScenery,
            groundTargets: flight.GroundTargets, enemySprites: enemySprites, chaffSprites: chaffSprites,
            waterPhase: displayedWaterPhase, waterReflections: reflectionsOption == null || reflectionsOption.Checked,
            clouds: cloudsOption == null || cloudsOption.Checked, objectRanks: RenderObjectRanks(displayedCamera),
            modernWaterReflections: modernWaterOption != null && modernWaterOption.Checked,
            trueColorWater: trueColorWaterOption != null && trueColorWaterOption.Checked,
            updateBitmap: false);
        int[] src = tacticalTerrain.RenderedPixels;
        if (src == null || src.Length != miniW * miniH) return false;
        const int dstW = 160, dstH = 88;
        if (forwardCameraCropBitmap == null)
        {
            forwardCameraCropPixels = new int[dstW * dstH];
            forwardCameraCropHandle = GCHandle.Alloc(forwardCameraCropPixels, GCHandleType.Pinned);
            forwardCameraCropBitmap = new Bitmap(dstW, dstH, dstW * 4, PixelFormat.Format32bppRgb, forwardCameraCropHandle.AddrOfPinnedObject());
        }
        int cropX = miniW * 56 / 192, cropY = miniH * 51 / 214;
        int cropW = miniW * 80 / 192, cropH = miniH * 88 / 214;
        int[] dst = forwardCameraCropPixels;
        for (int dy = 0; dy < dstH; dy++)
        {
            int sy = cropY + dy * cropH / dstH;
            int srcRow = sy * miniW + cropX;
            int dstRow = dy * dstW;
            for (int dx = 0; dx < dstW; dx++)
                dst[dstRow + dx] = src[srcRow + dx * cropW / dstW];
        }
        return true;
    }

    private bool UpdateForwardCameraCropFromPixels()
    {
        int[] src = terrain.RenderedPixels;
        if (src == null || bitmap == null || src.Length != bitmap.Width * bitmap.Height) return false;
        const int dstW = 160, dstH = 88;
        if (forwardCameraCropBitmap == null)
        {
            forwardCameraCropPixels = new int[dstW * dstH];
            forwardCameraCropHandle = GCHandle.Alloc(forwardCameraCropPixels, GCHandleType.Pinned);
            forwardCameraCropBitmap = new Bitmap(dstW, dstH, dstW * 4, PixelFormat.Format32bppRgb, forwardCameraCropHandle.AddrOfPinnedObject());
        }
        int srcW = bitmap.Width, srcH = bitmap.Height;
        int cropX = srcW * 56 / 192, cropY = srcH * 51 / 214;
        int cropW = srcW * 80 / 192, cropH = srcH * 88 / 214;
        int[] dst = forwardCameraCropPixels;
        for (int dy = 0; dy < dstH; dy++)
        {
            int sy = cropY + dy * cropH / dstH;
            int srcRow = sy * srcW + cropX;
            int dstRow = dy * dstW;
            for (int dx = 0; dx < dstW; dx++)
                dst[dstRow + dx] = src[srcRow + dx * cropW / dstW];
        }
        return true;
    }

    private void RenderGpuFrame()
    {
        if (!GpuPresentActive || first) return;
        int cw = ClientSize.Width, ch = ClientSize.Height;
        if (cw <= 0 || ch <= 0) return;
        Rectangle rect = ViewRectangle();
        if (rect.Width <= 0 || rect.Height <= 0) return;
        try
        {
            d3dPresenter.BeginFrame(cw, ch);
            if (displayedFlightEnded)
            {
                if (debriefUsesCdText && debriefImage != null)
                {
                    Rectangle src = CdVisibleScreen(debriefImage);
                    EnsureGpuOverlay(src.Width, src.Height);
                    using (var og = Graphics.FromImage(gpuOverlayBitmap))
                    {
                        og.CompositingMode = CompositingMode.SourceCopy;
                        og.InterpolationMode = InterpolationMode.NearestNeighbor;
                        og.PixelOffsetMode = PixelOffsetMode.Half;
                        og.DrawImage(debriefImage, new Rectangle(0, 0, src.Width, src.Height), src, GraphicsUnit.Pixel);
                    }
                    d3dPresenter.DrawCockpit(gpuOverlayBitmap, CockpitRectangle(rect));
                }
                else
                {
                    EnsureGpuOverlay(960, 540);
                    using (var og = Graphics.FromImage(gpuOverlayBitmap))
                    {
                        og.Clear(Color.Black);
                        DrawDebrief(og, new Rectangle(0, 0, 960, 540));
                    }
                    d3dPresenter.DrawOverlay(gpuOverlayBitmap, rect, opaque: true);
                }
                d3dPresenter.EndFrame(GpuVsyncEnabled);
                return;
            }
            if (GpuTerrainActive && gpuRenderW > 0 && gpuRenderH > 0)
            {
                bool smooth = SmoothTerrainEnabled;
                bool enhancedFog = activeFog != DistanceFogMode.Original;
                int sliceCount = terrain.BuildGpuSlices(displayedCamera, 100, ultraDetailSelected, smooth, gpuSliceRow0, gpuSliceRow1, activeDrawDistance);
                float bankSlope;
                if (displayedCamera.BankSlope.HasValue)
                {
                    bankSlope = displayedCamera.BankSlope.Value;
                    for (int i = 0; i < 192; i++) gpuRollsFloat[i] = (i - 96) * bankSlope;
                }
                else
                {
                    Terrain.FillRollsFloat(displayedCamera.rolls, gpuRollsFloat);
                    bankSlope = (gpuRollsFloat[191] - gpuRollsFloat[0]) / 191f;
                }
                bool classicWater = source.HasWater;
                bool modernWater = !classicWater && source.HasModernWater && (modernWaterOption != null && modernWaterOption.Checked);
                bool reflectWater = reflectionsOption == null || reflectionsOption.Checked;
                double dirMag = Math.Sqrt((double)displayedCamera.sine * displayedCamera.sine + (double)displayedCamera.cosine * displayedCamera.cosine);
                if (dirMag < 1.0) dirMag = 2147483648.0;
                float camDirX = (float)(displayedCamera.sine / dirMag);
                float camDirY = (float)(-displayedCamera.cosine / dirMag);
                d3dPresenter.RenderGpuTerrain(gpuRenderW, gpuRenderH, rect, displayedShake,
                    gpuSliceRow0, gpuSliceRow1, sliceCount, gpuRollsFloat,
                    displayedCamera.ViewEye ?? displayedCamera.nativeEye.Value,
                    displayedCamera.ViewPitch ?? displayedCamera.nativePitch,
                    displayedCamera.ViewPitch ?? displayedCamera.skyBias,
                    Terrain.ComputeSkyPhaseFloat(displayedCamera), bankSlope,
                    hazeOption == null || hazeOption.Checked,
                    cloudsOption == null || cloudsOption.Checked,
                    smooth, classicWater, modernWater, reflectWater,
                    chaseView || crashChaseView, displayedWaterPhase,
                    gpuSpriteHasPixels ? gpuSpritePixels : null, terrain.SpriteDistance, gpuSpriteW, gpuSpriteH,
                    enhancedFog: enhancedFog, camDirX: camDirX, camDirY: camDirY,
                    smoothSprites: CdQualityArtworkEnabled && !(chaseView || crashChaseView),
                    volumetric: activeFog == DistanceFogMode.Volumetric, mistOffset: flight.MistOffset,
                    cameraX: displayedCamera.xRaw, cameraY: displayedCamera.yRaw,
                    lighting: lighting, sun: sunOverride == SunPosition.Mission ? missionSun : sunOverride,
                    objectShadows: gpuObjectShadows, storm: flight.Weather == null ? 0f : flight.Weather.Storm,
                    snow: flight.Weather != null && flight.Weather.Snowing,
                    nightPalette: missionSun == SunPosition.Night,
                    cockpitLighting: cockpitLightOption != null && cockpitLightOption.Checked && !MinimalHudActive &&
                        showCdCockpit && showCockpit && !ExternalViewActive && !unobstructedView);
            }
            else if (bitmap != null && terrain.RenderedPixels != null)
                d3dPresenter.DrawScene(terrain.RenderedPixels, bitmap.Width, bitmap.Height, rect, displayedShake);

            Rectangle cockpitRect = CockpitRectangle(rect);
            CdCockpitView activeView = ExternalViewActive ? CdCockpitView.Compact : cockpitView;
            Bitmap activeWings = MinimalHudActive ? null : ActiveWidescreenCockpitWings(activeView);
            Rectangle cockpitDrawRect = activeWings != null ? ExtendedCockpitRectangle(rect) : cockpitRect;
            bool compact = showCdCockpit && cockpitView == CdCockpitView.Compact;
            bool mountedHud = !MinimalHudActive && showCdHud && !ExternalViewActive && !unobstructedView && TargetLockView &&
                (compact || (missionRecord != null && showCdCockpit && showCockpit));
            bool interior = GpuTerrainActive && d3dPresenter.HasCockpitShader && !MinimalHudActive &&
                !ExternalViewActive && !unobstructedView && showCdCockpit && showCockpit && !compact &&
                cockpitLightOption != null && (cockpitLightOption.Checked || InertiaPercent > 0) &&
                cdCockpits[(int)cockpitView - 1] != null;
            if (interior)
            {
                Bitmap art = EnsureScaledCockpitCache(cdCockpits[(int)cockpitView - 1], activeWings, 2);
                Bitmap panel = mountedHud ? PrepareCockpitAndHudBuffer(null, activeWings, displayedCamera,
                    terrain.HudSymbols, false, 2, panelOnly: true) : null;
                d3dPresenter.DrawInterior(art, panel, cockpitDrawRect, rect, cockpitOffset,
                    cockpitLightOption.Checked);
                if (mountedHud)
                {
                    // Projected symbology stays registered to the world. Keep the
                    // same buffer width as the panel so switching layers never resizes it.
                    var cues = PrepareCockpitAndHudBuffer(null, activeWings, displayedCamera,
                        terrain.HudSymbols, true, 2);
                    d3dPresenter.DrawCockpit(cues, cockpitDrawRect, rect);
                }
            }
            else if (ExternalViewActive)
            {
                var exterior = cdCockpits[(int)CdCockpitView.Compact - 1];
                if (exterior != null) d3dPresenter.DrawCockpit(EnsureScaledCockpitCache(exterior, activeWings, 2), cockpitDrawRect, rect);
            }
            else if (MinimalHudActive && showCdHud)
            {
                Bitmap cues = PrepareMinimalFlightCues();
                d3dPresenter.DrawCockpit(cues, cockpitRect, rect);
            }
            else if (mountedHud)
            {
                Bitmap composed = PrepareCockpitAndHudBuffer(cdCockpits[(int)cockpitView - 1], activeWings,
                    displayedCamera, terrain.HudSymbols, compact, 2);
                d3dPresenter.DrawCockpit(composed, cockpitDrawRect, rect);
            }
            else if (!MinimalHudActive && showCockpit && showCdCockpit)
            {
                var cp = cdCockpits[(int)cockpitView - 1];
                if (cp != null) d3dPresenter.DrawCockpit(EnsureScaledCockpitCache(cp, activeWings, 2), cockpitDrawRect, rect);
            }

            double fpsNow = clock.Elapsed.TotalSeconds;
            fpsFrameCount++;
            if (fpsNow - fpsWindowStart >= 0.5)
            {
                measuredFps = fpsFrameCount / Math.Max(0.001, fpsNow - fpsWindowStart);
                fpsFrameCount = 0;
                fpsWindowStart = fpsNow;
            }

            bool unmountedCdHud = showCdHud && !ExternalViewActive && !unobstructedView &&
                ((terrain.NativeTargetAnchor.HasValue && !terrain.SmoothTargetAnchor.HasValue) || (TargetLockView && !mountedHud));
            bool needsOverlay = unmountedCdHud || showFlightTelemetry;
            if (needsOverlay)
            {
                EnsureGpuOverlay(960, 540);
                var overlayRect = new Rectangle(0, 0, 960, 540);
                using (var og = Graphics.FromImage(gpuOverlayBitmap))
                {
                    og.CompositingQuality = CompositingQuality.HighSpeed;
                    og.Clear(Color.Transparent);
                    if (unmountedCdHud)
                        DrawCdHud(og, overlayRect, CockpitRectangle(overlayRect), displayedCamera, terrain.HudSymbols, TargetLockView && !mountedHud);
                    if (showFlightTelemetry) DrawGpuOverlayText(og, overlayRect);
                }
                d3dPresenter.DrawOverlay(gpuOverlayBitmap, rect, opaque: false);
            }
            if (showCdHud && !ExternalViewActive && !unobstructedView && terrain.SmoothTargetAnchor.HasValue)
                terrain.HudSymbols.DrawSmoothTargetMarker(d3dPresenter, rect, terrain.SmoothTargetAnchor.Value, displayedShake);
            d3dPresenter.EndFrame(GpuVsyncEnabled);
        }
        catch (Exception)
        {
            if (d3dPresenter != null) { d3dPresenter.Dispose(); d3dPresenter = null; }
            if (gpuPresentOption != null) { gpuPresentOption.Checked = false; gpuPresentOption.Enabled = false; }
            if (gpuTerrainOption != null) { gpuTerrainOption.Checked = false; gpuTerrainOption.Enabled = false; }
            if (smoothTerrainOption != null) smoothTerrainOption.Enabled = false;
            refreshScene = true;
            Invalidate();
        }
    }

    private void EnsureGpuOverlay(int width, int height)
    {
        if (gpuOverlayBitmap != null && gpuOverlayBitmap.Width == width && gpuOverlayBitmap.Height == height) return;
        if (gpuOverlayBitmap != null) gpuOverlayBitmap.Dispose();
        gpuOverlayBitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
    }

    private void DrawOverlayTextPill(Graphics graphics, string text, float x, float y, Color color, bool rightAlign = false, float maxWidth = 0)
    {
        var size = graphics.MeasureString(text, Font);
        float drawX = rightAlign ? x + maxWidth - size.Width : x;
        panelGaugeBrush.Color = Color.FromArgb(200, 0, 0, 0);
        graphics.FillRectangle(panelGaugeBrush, drawX - 2, y - 1, size.Width + 4, size.Height + 2);
        panelGaugeBrush.Color = color;
        graphics.DrawString(text, Font, panelGaugeBrush, drawX, y);
    }

    private void DrawGpuOverlayText(Graphics graphics, Rectangle rect)
    {
        if (showFlightTelemetry)
        {
            string backend = GpuTerrainActive ? (SmoothTerrainEnabled ? "D3D11-GPU Smooth" : "D3D11-GPU Classic") : "D3D11-CPU";
            string telemetry = String.Format(
                "{0:F0} FPS ({1}, {2})   Tick {3}   Pitch {4:+0;-0;0} px   Bank {5:+0;-0;0} px   Yaw {6:+0.0;-0.0;0.0}°/s",
                measuredFps, activeDetailName, backend, flight.FlightTicks, displayedCamera.nativePitch, displayedCamera.nativeBank, flight.YawDegreesPerSecond);
            DrawOverlayTextPill(graphics, telemetry, rect.Left + 12, rect.Top + 108, Color.White, rightAlign: true, maxWidth: rect.Width - 24);
        }
        if (showFlightTelemetry && displayedCdSeconds >= 0)
        {
            string fuel = flight.MissionEnding ? "Objectives complete"
                : displayedFuelExhausted ? "Fuel exhausted"
                : String.Format("Fuel {0:00}:{1:00}", displayedCdSeconds / 60, displayedCdSeconds % 60);
            DrawOverlayTextPill(graphics, fuel, rect.Left + 12, rect.Top + 84, Color.White);
        }
        if (showFlightTelemetry && flight.GroundTargets.Length > 0)
            DrawOverlayTextPill(graphics,
                (flight.FuelTargets.Length == flight.GroundTargets.Length ? "Tanks remaining " : "Objects remaining ") +
                flight.GroundTargetsRemaining, rect.Left + 12, rect.Top + 108, Color.White);
        if (showFlightTelemetry && displayedAirframe.HasValue)
            DrawOverlayTextPill(graphics, flight.AircraftLost ? "Aircraft disabled" :
                "Airframe " + displayedAirframe.Value + "/" + missionRecord.Setup.EnduranceSetting, rect.Left + 12, rect.Top + 132, Color.White);
        if (displayedImpact && showFlightTelemetry)
            DrawOverlayTextPill(graphics, displayedObjectImpact ? "Object impact" : "Terrain impact", rect.Left + 12, rect.Top + 58, Color.Orange);
        PlacementMarker navigation = navigationIndex < 0 ? null : navigationPlacements[navigationIndex];
        if (navigation != null)
        {
            Point position = NavigationTarget().WorldPosition;
            if (position.X != navigation.X || position.Y != navigation.Y)
                navigation = new PlacementMarker(position.X, position.Y, navigation.Marked);
        }
        if (navigation != null && showFlightTelemetry && !unobstructedView)
        {
            var cue = NavigationCue.From(displayedCamera, navigation);
            string name = String.Format("Target {0}/{1}", navigationIndex + 1, navigationPlacements.Length);
            string course = cue.TurnDegrees == 0 ? "Ahead" :
                String.Format("{0}° {1}", Math.Abs(cue.TurnDegrees), cue.TurnDegrees < 0 ? "left" : "right");
            string caption = String.Format("{0}   ·   {1:000}°   ·   {2:0} map units   ·   {3}",
                name, cue.Bearing, cue.Range, course);
            DrawOverlayTextPill(graphics, caption, rect.Left + 12, rect.Top + 34, Color.Aquamarine);
        }
    }

    private Bitmap PrepareCockpitAndHudBuffer(Bitmap cockpit, Bitmap wings, Camera camera, HudSheet symbols, bool compact, int scale, bool panelOnly = false, bool minimal = false)
    {
        const int wingWidth = 54;
        int logicalW = wings != null ? 428 : 320;
        int width = logicalW * scale, height = 240 * scale;
        if (cockpitFrameBuffer == null || cockpitFrameBuffer.Width != width || cockpitFrameBuffer.Height != height)
        {
            if (cockpitFrameBuffer != null) cockpitFrameBuffer.Dispose();
            cockpitFrameBuffer = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        }
        using (var bufferGraphics = Graphics.FromImage(cockpitFrameBuffer))
        {
            bufferGraphics.CompositingQuality = CompositingQuality.HighSpeed;
            bufferGraphics.CompositingMode = CompositingMode.SourceCopy;
            if (cockpit != null)
            {
                var cache = EnsureScaledCockpitCache(cockpit, wings, scale);
                bufferGraphics.DrawImageUnscaled(cache, 0, 0);
            }
            else bufferGraphics.Clear(Color.Transparent);
            bufferGraphics.CompositingMode = CompositingMode.SourceOver;
            var centerRect = new Rectangle(wings != null ? wingWidth * scale : 0, 0, 320 * scale, height);
            DrawMountedCockpitDisplays(bufferGraphics, centerRect, camera, symbols, compact, minimal: minimal, panelOnly: panelOnly);
        }
        return cockpitFrameBuffer;
    }

    private void DrawCompositedCockpitAndHud(Graphics graphics, Rectangle view, Bitmap cockpit, Bitmap wings,
        Camera camera, HudSheet symbols, bool compact)
    {
        if (view.Width <= 0 || view.Height <= 0) return;
        const int wingWidth = 54;
        int scale = CockpitBufferScale(view);
        int logicalW = wings != null ? 428 : 320;
        int width = logicalW * scale, height = 240 * scale;
        if (cockpitFrameBuffer == null || cockpitFrameBuffer.Width != width || cockpitFrameBuffer.Height != height)
        {
            if (cockpitFrameBuffer != null) cockpitFrameBuffer.Dispose();
            cockpitFrameBuffer = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        }
        using (var bufferGraphics = Graphics.FromImage(cockpitFrameBuffer))
        {
            bufferGraphics.CompositingQuality = CompositingQuality.HighSpeed;
            bufferGraphics.CompositingMode = CompositingMode.SourceCopy;
            if (cockpit != null)
            {
                var cache = EnsureScaledCockpitCache(cockpit, wings, scale);
                bufferGraphics.DrawImageUnscaled(cache, 0, 0);
            }
            else bufferGraphics.Clear(Color.Transparent);
            bufferGraphics.CompositingMode = CompositingMode.SourceOver;
            var centerRect = new Rectangle(wings != null ? wingWidth * scale : 0, 0, 320 * scale, height);
            DrawMountedCockpitDisplays(bufferGraphics, centerRect, camera, symbols, compact);
        }
        BlitPixelLockedCockpit(graphics, view, cockpitFrameBuffer);
    }

    internal static void DrawCdFlightCockpit(Graphics graphics, Rectangle view, Bitmap cockpit)
    {
        DrawCdCockpit(graphics, view, cockpit, CdVisibleScreen(cockpit));
    }

    private static Rectangle CdVisibleScreen(Bitmap screen)
    {
        const int visibleWidth = 320, visibleHeight = 240;
        int width = Math.Min(visibleWidth, screen.Width);
        int height = Math.Min(visibleHeight, screen.Height);
        return new Rectangle((screen.Width - width) / 2, 0, width, height);
    }

    private static void DrawCdCockpit(Graphics graphics, Rectangle view, Bitmap cockpit, Rectangle source)
    {
        var state = graphics.Save();
        try
        {
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(cockpit, view, source, GraphicsUnit.Pixel);
        }
        finally { graphics.Restore(state); }
    }

    private void SelectCockpit(CdCockpitView view)
    {
        try
        {
            int index = (int)view - 1;
            if (cdCockpits[index] == null) cdCockpits[index] = source.ReadCockpit(view);
            if (ExternalViewActive || unobstructedView || cockpitView != view)
            {
                flight.ResetMissileWarning();
            }
            fixedCamera = null;
            chaseView = crashChaseView = false;
            cockpitView = view;
            unobstructedView = false;
            showCdCockpit = showCockpit = true;
            refreshScene = true;
        }
        catch (Exception error)
        {
            if (!(error is IOException) && !(error is InvalidDataException) &&
                !(error is UnauthorizedAccessException)) throw;
            MessageBox.Show(this, error.Message, "Could not load the CD cockpit", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void LoadDebrief()
    {
        debriefLoaded = true;
        debrief = flight.Debrief();
        if (missionDebrief != null) debrief.CampaignSetback = missionDebrief(debrief, flight.MissionSucceeded);
        debriefUsesCdText = false;
        try
        {
            debriefImage = source.ReadCdDebrief(missionRecord, debrief, flight.MissionSucceeded,
                flight.AircraftLost, flight.FuelTicks <= 0);
            debriefUsesCdText = debriefImage != null;
            if (!debriefUsesCdText) debriefImage = source.ReadDebriefImage(missionRecord, flight.MissionSucceeded);
        }
        catch (Exception error)
        {
            if (!(error is IOException) && !(error is InvalidDataException) &&
                !(error is UnauthorizedAccessException)) throw;
        }
    }

    internal static void DrawCdDebriefImage(Graphics graphics, Rectangle view, Bitmap image)
    {
        Rectangle source = CdVisibleScreen(image);
        double scale = Math.Min(view.Width / (double)source.Width, view.Height / (double)source.Height);
        int width = (int)Math.Round(source.Width * scale), height = (int)Math.Round(source.Height * scale);
        var dst = new Rectangle(view.Left + (view.Width - width) / 2,
            view.Top + (view.Height - height) / 2, width, height);
        bool exactInt = width > 0 && height > 0 && width % source.Width == 0 && height % source.Height == 0;
        if (exactInt)
        {
            DrawCdCockpit(graphics, dst, image, source);
            return;
        }
        // Sharp-bilinear: integer 3x prescale then high-quality bilinear keeps 320x240 debrief font strokes crisp & uniform
        using (var prescaled = new Bitmap(source.Width * 3, source.Height * 3, PixelFormat.Format32bppRgb))
        {
            using (var pg = Graphics.FromImage(prescaled))
            {
                pg.CompositingMode = CompositingMode.SourceCopy;
                pg.InterpolationMode = InterpolationMode.NearestNeighbor;
                pg.PixelOffsetMode = PixelOffsetMode.Half;
                pg.DrawImage(image, new Rectangle(0, 0, prescaled.Width, prescaled.Height), source, GraphicsUnit.Pixel);
            }
            var state = graphics.Save();
            try
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(prescaled, dst);
            }
            finally { graphics.Restore(state); }
        }
    }

    private void DrawDebrief(Graphics graphics, Rectangle view)
    {
        if (debriefImage != null)
            DrawCdDebriefImage(graphics, view, debriefImage);
        if (debriefUsesCdText) return;

        int captionHeight = missionRecord == null ? 59 : 115;
        var caption = new Rectangle(view.Left, view.Bottom - captionHeight, view.Width, captionHeight);
        using (var background = new SolidBrush(Color.FromArgb(218, 16, 24, 32)))
            graphics.FillRectangle(background, caption);
        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        string result = flight.MissionSucceeded ? "Mission complete"
            : flight.AircraftLost ? "Flight ended · Aircraft lost"
            : flight.MissionAborted && !flight.FuelExhausted ? "Mission aborted" : "Flight ended · Fuel exhausted";
        TextRenderer.DrawText(graphics, result, Font,
            new Rectangle(caption.X, caption.Y + 5, caption.Width, 21), Color.White, center);
        if (missionRecord != null)
        {
            TextRenderer.DrawText(graphics, String.Format("Mission score {0:00000000}  ·  Objectives {1}/{2}",
                debrief.Score, debrief.Cleared, debrief.Objectives), Font,
                new Rectangle(caption.X, caption.Y + 26, caption.Width, 21), Color.White, center);
            TextRenderer.DrawText(graphics, String.Format("Aircraft {0}%   ·   Enemies {1}%   ·   Weapons {2}%   ·   Fuel {3}%",
                debrief.SurvivalPercent, debrief.EnemyPercent, debrief.WeaponsPercent, debrief.FuelPercent), Font,
                new Rectangle(caption.X, caption.Y + 51, caption.Width, 21), Color.LightGray, center);
        }
        TextRenderer.DrawText(graphics, "F5 Restart    Esc Close", Font,
            new Rectangle(caption.X, caption.Bottom - 29, caption.Width, 20), Color.LightGray, center);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (idleHooked) { Application.Idle -= OnApplicationIdle; idleHooked = false; }
            if (d3dPresenter != null) { d3dPresenter.Dispose(); d3dPresenter = null; }
            if (gpuOverlayBitmap != null) { gpuOverlayBitmap.Dispose(); gpuOverlayBitmap = null; }
            if (forwardCameraCropBitmap != null) { forwardCameraCropBitmap.Dispose(); forwardCameraCropBitmap = null; }
            if (forwardCameraMiniBitmap != null) { forwardCameraMiniBitmap.Dispose(); forwardCameraMiniBitmap = null; }
            if (forwardCameraCropHandle.IsAllocated) forwardCameraCropHandle.Free();
            if (highResTimerActive) { timeEndPeriod(1); highResTimerActive = false; }
            timer.Dispose();
            if (hudMenu != null) hudMenu.Dispose();
            if (bitmap != null) bitmap.Dispose();
            if (tacticalCameraBitmap != null) tacticalCameraBitmap.Dispose();
            if (tacticalMapBitmap != null) tacticalMapBitmap.Dispose();
            if (scaledCockpitCache != null) scaledCockpitCache.Dispose();
            if (cockpitFrameBuffer != null) cockpitFrameBuffer.Dispose();
            if (cockpitOutputBuffer != null) { cockpitOutputBuffer.Dispose(); cockpitOutputBuffer = null; }
            if (cockpitDstHandle.IsAllocated) cockpitDstHandle.Free();
            if (sceneOutputBuffer != null) { sceneOutputBuffer.Dispose(); sceneOutputBuffer = null; }
            if (sceneDstHandle.IsAllocated) sceneDstHandle.Free();
            panelGaugeBrush.Dispose();
            if (terrain != null && terrain.HudSymbols != null) terrain.HudSymbols.Dispose();
            if (cdHud != null) cdHud.Dispose();
            if (debriefImage != null) debriefImage.Dispose();
            foreach (var cockpit in cdCockpits)
                if (cockpit != null) cockpit.Dispose();
            foreach (var wing in cdCockpitWings)
                if (wing != null) wing.Dispose();
            UpdateEngineSound(false);
            if (engineSound != null) engineSound.Dispose();
            StopMusic();
            if (weaponSounds != null)
                foreach (var sound in weaponSounds) sound.Dispose();
            if (radioSounds != null)
                foreach (var sound in radioSounds) sound.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class CdMidiPlayback : IDisposable
{
    [DllImport("winmm.dll")]
    private static extern int midiOutOpen(out IntPtr device, uint id, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")]
    private static extern int midiOutShortMsg(IntPtr device, uint message);
    [DllImport("winmm.dll")]
    private static extern int midiOutReset(IntPtr device);
    [DllImport("winmm.dll")]
    private static extern int midiOutClose(IntPtr device);

    private readonly CdMusicSequence sequence;
    private IntPtr device;
    private double started;
    private long cycle;
    private int next;
    private bool unavailable, ended, startedPlayback;

    internal CdMidiPlayback(CdMusicSequence sequence) { this.sequence = sequence; }

    internal void Update(double now)
    {
        if (unavailable) return;
        if (device == IntPtr.Zero)
        {
            unavailable = midiOutOpen(out device, UInt32.MaxValue, IntPtr.Zero, IntPtr.Zero, 0) != 0;
            if (unavailable) { device = IntPtr.Zero; return; }
            if (!startedPlayback)
            {
                started = now;
                startedPlayback = true;
            }
            cycle = (long)((now - started) * CdMusicSequence.TicksPerSecond) / (sequence.Duration + 1);
            next = 0;
            ended = false;
        }
        long elapsed = (long)((now - started) * CdMusicSequence.TicksPerSecond);
        Dispatch(elapsed, message => midiOutShortMsg(device, (uint)message), () => midiOutReset(device));
    }

    internal void Dispatch(long elapsed, Action<int> send, Action silence)
    {
        // The DOS end marker silences the sequence and schedules the next start one timer tick later.
        int period = sequence.Duration + 1;
        long currentCycle = elapsed / period;
        int tick = (int)(elapsed % period);
        if (currentCycle != cycle)
        {
            if (!ended) silence();
            cycle = currentCycle;
            next = 0;
            ended = false;
        }
        while (next < sequence.Events.Length && sequence.Events[next].Tick <= tick)
            send(sequence.Events[next++].Message);
        if (tick == sequence.Duration && !ended)
        {
            silence();
            ended = true;
        }
    }

    internal void Suspend()
    {
        if (device == IntPtr.Zero) return;
        midiOutReset(device);
        midiOutClose(device);
        device = IntPtr.Zero;
    }

    public void Dispose()
    {
        Suspend();
        startedPlayback = false;
    }
}

internal sealed class CdOneShotSound : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        internal ushort Tag, Channels;
        internal int SamplesPerSecond, BytesPerSecond;
        internal ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        internal IntPtr Data;
        internal int Length, Recorded;
        internal IntPtr User;
        internal int Flags, Loops;
        internal IntPtr Next, Reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out IntPtr device, uint id, ref WaveFormat format,
        IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr device);
    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr device);

    private static readonly int HeaderSize = Marshal.SizeOf(typeof(WaveHeader));
    private static readonly int FlagsOffset = Marshal.OffsetOf(typeof(WaveHeader), "Flags").ToInt32();
    private const int InQueue = 0x10;
    private readonly byte[] wave;
    private CdOneShotSound[] channelCopies;
    private IntPtr device, data, header;
    private bool prepared;
    private int loadedBand;

    internal byte[] WaveBytes { get { return wave; } }
    internal CdOneShotSound(byte[] wave) { this.wave = wave; }

    internal CdOneShotSound ForChannel(int channel)
    {
        if (channel == 0) return this;
        if (channelCopies == null) channelCopies = new CdOneShotSound[2];
        if (channelCopies[channel - 1] == null)
            channelCopies[channel - 1] = new CdOneShotSound(wave);
        return channelCopies[channel - 1];
    }

    internal bool IsPlaying
    {
        get { return header != IntPtr.Zero && (Marshal.ReadInt32(header, FlagsOffset) & InQueue) != 0; }
    }

    internal bool Play(int attenuationBand = 0)
    {
        if (device == IntPtr.Zero && !Open()) return false;
        if (IsPlaying) return true;
        if (loadedBand != attenuationBand)
        {
            int length = BitConverter.ToInt32(wave, 40);
            if (attenuationBand == 0) Marshal.Copy(wave, 44, data, length);
            else
            {
                var samples = new byte[length];
                for (int i = 0; i < length; i++) samples[i] = AttenuateSample(wave[44 + i], attenuationBand);
                Marshal.Copy(samples, 0, data, length);
            }
            loadedBand = attenuationBand;
        }
        return waveOutWrite(device, header, HeaderSize) == 0;
    }

    // DOS shifts the unsigned PCM sample, then restores the midpoint with its bias table.
    internal static byte AttenuateSample(byte sample, int band)
    {
        int bias = band == 7 ? 126 : 128 - (128 >> band);
        return (byte)((sample >> band) + bias);
    }

    private bool Open()
    {
        var format = new WaveFormat {
            Tag = 1, Channels = 1, SamplesPerSecond = BitConverter.ToInt32(wave, 24),
            BytesPerSecond = BitConverter.ToInt32(wave, 28), BlockAlign = 1, BitsPerSample = 8
        };
        if (waveOutOpen(out device, UInt32.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0)
        {
            device = IntPtr.Zero;
            return false;
        }
        int length = BitConverter.ToInt32(wave, 40);
        data = Marshal.AllocHGlobal(length);
        header = Marshal.AllocHGlobal(HeaderSize);
        Marshal.Copy(wave, 44, data, length);
        loadedBand = 0;
        Marshal.StructureToPtr(new WaveHeader { Data = data, Length = length }, header, false);
        prepared = waveOutPrepareHeader(device, header, HeaderSize) == 0;
        if (!prepared) Dispose();
        return prepared;
    }

    internal void Stop()
    {
        StopBuffer();
        if (channelCopies != null)
            foreach (var other in channelCopies)
                if (other != null) other.StopBuffer();
    }

    internal void StopBuffer()
    {
        if (device != IntPtr.Zero) waveOutReset(device);
    }

    public void Dispose()
    {
        if (channelCopies != null)
            foreach (var other in channelCopies)
                if (other != null) other.Dispose();
        if (device == IntPtr.Zero) return;
        StopBuffer();
        if (prepared && waveOutUnprepareHeader(device, header, HeaderSize) != 0) return;
        waveOutClose(device);
        Marshal.FreeHGlobal(header);
        Marshal.FreeHGlobal(data);
        device = header = data = IntPtr.Zero;
        prepared = false;
    }

    internal sealed class RotorLoop : IDisposable
    {
        private const int BlockSamples = 256;
        private readonly object gate = new object();
        private readonly byte[] samples, output = new byte[BlockSamples];
        private readonly IntPtr[] headers = new IntPtr[4];
        private readonly System.Threading.Timer pump;
        private readonly int sampleRate;
        private IntPtr device;
        private uint phase;
        private int increment, activeIncrement;
        private bool playing, unavailable;

        internal RotorLoop(byte[] wave)
        {
            samples = new byte[BitConverter.ToInt32(wave, 40)];
            Buffer.BlockCopy(wave, 44, samples, 0, samples.Length);
            sampleRate = BitConverter.ToInt32(wave, 24);
            pump = new System.Threading.Timer(Pump, null, -1, -1);
        }

        internal void Update(bool play, int newIncrement)
        {
            lock (gate)
            {
                increment = newIncrement;
                if (play == playing) return;
                if (!play)
                {
                    playing = false;
                    pump.Change(-1, -1);
                    waveOutReset(device);
                    phase = 0;
                    return;
                }
                if (unavailable || (device == IntPtr.Zero && !Open())) return;
                playing = true;
                QueueBlocks();
                pump.Change(10, 10);
            }
        }

        private bool Open()
        {
            var format = new WaveFormat { Tag = 1, Channels = 1, SamplesPerSecond = sampleRate,
                BytesPerSecond = sampleRate, BlockAlign = 1, BitsPerSample = 8 };
            if (waveOutOpen(out device, UInt32.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0)
            {
                device = IntPtr.Zero;
                unavailable = true;
                return false;
            }
            for (int i = 0; i < headers.Length; i++)
            {
                var block = new WaveHeader { Data = Marshal.AllocHGlobal(BlockSamples), Length = BlockSamples };
                IntPtr header = Marshal.AllocHGlobal(HeaderSize);
                Marshal.StructureToPtr(block, header, false);
                if (waveOutPrepareHeader(device, header, HeaderSize) != 0)
                {
                    Marshal.FreeHGlobal(header);
                    Marshal.FreeHGlobal(block.Data);
                    Close();
                    unavailable = true;
                    return false;
                }
                headers[i] = header;
            }
            return true;
        }

        private void Pump(object unused)
        {
            lock (gate)
                if (playing) QueueBlocks();
        }

        private void QueueBlocks()
        {
            foreach (IntPtr header in headers)
            {
                if ((Marshal.ReadInt32(header, FlagsOffset) & InQueue) != 0) continue;
                int blockIncrement = activeIncrement;
                uint endPhase = FillSamples(samples, output, phase, increment, ref blockIncrement);
                Marshal.Copy(output, 0, Marshal.ReadIntPtr(header), output.Length);
                if (waveOutWrite(device, header, HeaderSize) == 0)
                {
                    phase = endPhase;
                    activeIncrement = blockIncrement;
                }
            }
        }

        internal static uint FillSamples(byte[] samples, byte[] output, uint phase, int increment, ref int activeIncrement)
        {
            uint end = (uint)samples.Length << 16;
            for (int i = 0; i < output.Length; i++)
            {
                if (phase == 0) activeIncrement = increment;
                output[i] = samples[phase >> 16];
                phase += (uint)activeIncrement;
                if (phase >= end) phase = 0;
            }
            return phase;
        }

        private void Close()
        {
            if (device == IntPtr.Zero) return;
            waveOutReset(device);
            for (int i = 0; i < headers.Length; i++)
            {
                if (headers[i] == IntPtr.Zero) continue;
                if (waveOutUnprepareHeader(device, headers[i], HeaderSize) != 0) continue;
                Marshal.FreeHGlobal(Marshal.ReadIntPtr(headers[i]));
                Marshal.FreeHGlobal(headers[i]);
                headers[i] = IntPtr.Zero;
            }
            if (waveOutClose(device) == 0) device = IntPtr.Zero;
        }

        public void Dispose()
        {
            lock (gate)
            {
                playing = false;
                pump.Dispose();
                Close();
            }
        }
    }
}

internal static class WindowsController
{
    [Flags]
    internal enum Buttons : ushort
    {
        LowerCollective = 0x0100, RaiseCollective = 0x0200, Fire = 0x1000, SelectTarget = 0x2000
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        internal uint Packet;
        internal ushort Buttons;
        internal byte LeftTrigger, RightTrigger;
        internal short LeftX, LeftY, RightX, RightY;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState", ExactSpelling = true)]
    private static extern uint GetState(uint index, out State state);

    private static bool available = true;

    private static long retryControllerAt;

    internal static Point ReadFlightControls(out int pedal, out Buttons buttons, bool enhanced = false)
    {
        pedal = 0;
        buttons = 0;
        if (!available || (enhanced && Stopwatch.GetTimestamp() < retryControllerAt)) return Point.Empty;
        try
        {
            State state;
            if (GetState(0, out state) == 0)
            {
                retryControllerAt = 0;
                buttons = (Buttons)state.Buttons;
                return MapSticks(state.LeftX, state.LeftY, state.RightX, enhanced, out pedal);
            }
            // Probing an empty XInput slot can block the simulation on some drivers.
            if (enhanced) retryControllerAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        }
        catch (DllNotFoundException) { available = false; }
        catch (EntryPointNotFoundException) { available = false; }
        return Point.Empty;
    }

    internal static Point MapSticks(short x, short y, short yaw, bool enhanced, out int pedal)
    {
        if (!enhanced)
        {
            pedal = ScaleAxis(yaw);
            return new Point(ScaleAxis(x), -ScaleAxis(y));
        }
        // XInput thumb thresholds in raw counts. Yaw is one-dimensional.
        const int cyclicCenter = 7849, yawCenter = 8689;
        int magnitude = Math.Abs((int)yaw);
        pedal = Math.Sign(yaw) * Math.Max(0, magnitude - yawCenter) * 512 /
            ((yaw < 0 ? 32768 : 32767) - yawCenter);
        double radius = Math.Sqrt((double)x*x + (double)y*y);
        if (radius <= cyclicCenter) return Point.Empty;
        double gain = 512 * Math.Min(1, (radius - cyclicCenter) / (32767 - cyclicCenter)) / radius;
        return new Point((int)Math.Round(x * gain), -(int)Math.Round(y * gain));
    }

    internal static int ScaleAxis(short value)
    {
        return value * 512 / (value < 0 ? 32768 : 32767);
    }

    internal static int CollectiveDirection(Buttons pressed)
    {
        return ((pressed & Buttons.RaiseCollective) != 0 ? 1 : 0) -
            ((pressed & Buttons.LowerCollective) != 0 ? 1 : 0);
    }
}

internal enum CdSoundCueKind { Cannon, Effect, Radio }

internal sealed class CdCockpitSoundChannels
{
    private readonly CdOneShotSound[] channels = new CdOneShotSound[3];
    private readonly CdOneShotSound[] cues = new CdOneShotSound[3];
    private bool rotorPlaying;

    internal bool SetRotorPlaying(bool playing)
    {
        rotorPlaying = playing && (channels[2] == null || !channels[2].IsPlaying);
        return rotorPlaying;
    }

    internal void Play(CdOneShotSound sound, CdSoundCueKind kind, int attenuationBand = 0, CdOneShotSound sampleIdentity = null)
    {
        sampleIdentity = sampleIdentity ?? sound;
        int busy = rotorPlaying ? 4 : 0;
        int duplicate = -1;
        for (int i = 0; i < channels.Length; i++)
        {
            var sample = channels[i];
            if (sample == null || !sample.IsPlaying) continue;
            busy |= 1 << i;
            if (duplicate < 0 && cues[i] == sampleIdentity) duplicate = i;
        }
        int channel = SelectChannel(kind, busy, duplicate, rotorPlaying, attenuationBand);
        if (channel < 0) return;
        if (channels[channel] != null) channels[channel].StopBuffer();
        var buffer = sound.ForChannel(channel);
        channels[channel] = buffer.Play(attenuationBand) ? buffer : null;
        cues[channel] = channels[channel] == null ? null : sampleIdentity;
        if (channel == 2 && channels[channel] != null) rotorPlaying = false;
    }

    internal static int SelectChannel(CdSoundCueKind kind, int busy, int duplicate, bool rotorPlaying,
        int attenuationBand = 0)
    {
        if (kind == CdSoundCueKind.Radio)
        {
            if (duplicate >= 0) return -1;
            if (rotorPlaying) return 2;
            if ((busy & 1) == 0) return 0;
            return (busy & 2) == 0 ? 1 : -1;
        }
        if (kind == CdSoundCueKind.Effect)
            for (int i = 0; i < 3; i++)
                if ((busy & (1 << i)) == 0) return i;
        return duplicate >= 0 ? duplicate : attenuationBand == 0 ? 0 : -1;
    }
}

internal static class CdTacticalMap
{
    internal const uint DefaultRange = 0x08000000;

    internal static uint AdjustRange(uint range, bool broader, bool narrower)
    {
        const uint increment = 0x00800000;
        if (broader && range < 0x10000000) range += increment;
        if (narrower && range > 0x02000000) range -= increment;
        return range;
    }

    internal static uint ApplyZoomMotion(uint range, int direction)
    {
        int next = (int)range + direction * 0x00800000;
        return next > 0x00800000 && next < 0x10000000 ? (uint)next : range;
    }

    internal static TacticalBlip[] Project(Camera camera, CdGroundTarget[] targets, uint range, bool pulse)
    {
        uint scale = UInt32.MaxValue / (range >> 5);
        var blips = new System.Collections.Generic.List<TacticalBlip>();
        // The mission roster already follows the DOS draw order, from slot 60 down.
        foreach (var target in targets)
        {
            if (!target.Active || target.TacticalGlyph == 0) continue;
            Point relative = RelativePosition(camera, target.X, target.Y);
            int x = (int)(((long)relative.X * scale) >> 32);
            int y = (int)(((long)-relative.Y * scale) >> 32);
            if (x <= -38 || x >= 38 || y <= -32 || y >= 11) continue;
            blips.Add(new TacticalBlip { x = x, y = y, kind = target.TacticalGlyph, highlight = pulse && target.IsObjective });
        }
        return blips.ToArray();
    }

    internal static TacticalBlip[] ProjectAirContacts(Camera camera,
        IEnumerable<CdBallisticRound> rounds)
    {
        var blips = new System.Collections.Generic.List<TacticalBlip>();
        // The original assigns glyph 8 on launch and clears it when a missile becomes an explosion.
        foreach (var round in rounds)
        {
            if (!round.IsRadarContact) continue;
            Point relative = RelativePosition(camera, round.X, round.Y);
            int x = relative.X >> 23;
            int y = -relative.Y >> 23;
            if (x <= -40 || x >= 40 || y <= -22 || y >= 22) continue;
            blips.Add(new TacticalBlip { x = x, y = y, kind = 8 });
        }
        return blips.ToArray();
    }

    internal static bool TryMissileWarning(CdBallisticRound round, uint worldX, uint worldY,
        int sine, int cosine, out Point contact)
    {
        contact = Point.Empty;
        if (!round.IsRadarContact) return false;
        Point relative = RelativePosition(worldX, worldY, sine, cosine, round.X, round.Y);
        int side = relative.X >> 24, depth = -relative.Y >> 24;
        if (side <= -20 || side >= 20 || depth <= -15 || depth >= 15) return false;
        contact = new Point(side, depth);
        return true;
    }

    private static Point RelativePosition(Camera camera, uint x, uint y)
    {
        return RelativePosition(camera.xRaw, camera.yRaw, camera.sine, camera.cosine, x, y);
    }

    private static Point RelativePosition(uint worldX, uint worldY, int sine, int cosine, uint x, uint y)
    {
        int east = unchecked((int)(x - worldX)) >> 1;
        int south = unchecked((int)(y - worldY)) >> 1;
        return new Point(
            HighWord(east, cosine) + HighWord(south, sine),
            HighWord(east, sine) - HighWord(south, cosine));
    }

    private static int HighWord(int a, int b) { return (int)(((long)a * b) >> 32); }
}

internal sealed class NavigationCue
{
    internal readonly int Bearing, TurnDegrees;
    internal readonly double Range;

    private NavigationCue(int bearing, int turn, double range)
    {
        Bearing = bearing;
        TurnDegrees = turn;
        Range = range;
    }

    internal static NavigationCue From(Camera camera, PlacementMarker marker)
    {
        const double cell = 1 << 22;
        double east = unchecked((int)(((uint)marker.X << 22) - camera.xRaw)) / cell;
        double north = -(unchecked((int)(((uint)marker.Y << 22) - camera.yRaw)) / cell);
        double range = Math.Sqrt(east * east + north * north);
        double heading = camera.headingRaw * (360.0 / 4294967296.0);
        double desired = range == 0 ? heading : Math.Atan2(east, north) * (180.0 / Math.PI);
        int bearing = ((int)Math.Round(desired) + 360) % 360;
        int turn = (int)Math.Round((desired - heading + 540) % 360 - 180);
        return new NavigationCue(bearing, turn, range);
    }
}

internal sealed class PlacementMarker
{
    internal readonly int X, Y;
    internal readonly bool Marked;
    internal readonly int Height, CollisionRadius;
    internal readonly int TargetSlot, GroundTargetIndex, ObjectSlot;

    internal PlacementMarker(int x, int y, bool marked, int height = 6, int collisionRadius = 0, int targetSlot = 0,
        int groundTargetIndex = -1, int objectSlot = 0)
    {
        X = x;
        Y = y;
        Marked = marked;
        Height = height;
        CollisionRadius = collisionRadius;
        TargetSlot = targetSlot;
        GroundTargetIndex = groundTargetIndex;
        ObjectSlot = objectSlot;
    }

    internal static PlacementMarker[] FromMission(CdMission mission)
    {
        var points = new System.Collections.Generic.List<PlacementMarker>();
        int nextSlot = 60;
        foreach (var directive in mission.Directives)
        {
            var item = directive.Placement;
            if (item == null) continue;
            // The DOS loader fills slots 60 through 1 in directive order. The player uses slot 61.
            int slot = item.Type >= 1 && item.Type <= 17 && nextSlot > 0 ? nextSlot-- : 0;
            // Placement classes 0 through 4 have a nonzero entry in the original lock table.
            points.Add(new PlacementMarker(item.X, item.Y, item.Marked, targetSlot: item.CanBeTargeted ? slot : 0,
                groundTargetIndex: Array.IndexOf(mission.GroundPlacements, item), objectSlot: slot));
        }
        return points.ToArray();
    }
}
