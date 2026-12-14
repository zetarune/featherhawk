using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool forceSetup = args.Length == 1 && args[0] == "--setup";
        bool barePathArg = args.Length == 1 && !args[0].StartsWith("-") && Directory.Exists(args[0]);
        if (args.Length == 0 || forceSetup || barePathArg)
        {
            var config = ComancheConfig.Load();
            bool shiftHeld = (Control.ModifierKeys & Keys.Shift) != 0;
            string disc = null;
            if (barePathArg)
            {
                string resolved, status; int count; bool adj;
                disc = ComancheCdLocator.TryNormalizeCdPath(args[0], out resolved, out status, out count, out adj) ? resolved : args[0];
            }
            else if (!forceSetup && !shiftHeld)
            {
                disc = ComancheCdLocator.FindAutoCdPath(config);
            }
            if (disc == null)
            {
                string seed = config.CdPath ?? ComancheCdLocator.FindAutoCdPath(config) ?? "";
                using (var setup = new FirstLaunchSetupDialog(seed, changingExisting: forceSetup || shiftHeld))
                {
                    if (setup.ShowDialog() != DialogResult.OK) return;
                    disc = setup.SelectedCdPath;
                }
            }
            config.CdPath = disc;
            config.Save();
            RunMenuLoop(disc, config, skipSplash: false);
            return;
        }
        if (args.Length > 0 && (args[0] == "--native-menu" || args[0] == "--native-catalog"))
        {
            try
            {
                if (args.Length != 2) throw new InvalidDataException("Supply the CD directory.");
                var config = ComancheConfig.Load();
                config.CdPath = args[1];
                config.Save();
                RunMenuLoop(args[1], config, skipSplash: args[0] == "--native-catalog");
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(error.Message, "Could not open the CD menu", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (IOException error)
            {
                MessageBox.Show(error.Message, "Could not open the CD menu", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }
        if (args.Length > 0 && args[0] == "--audit-cd")
        {
            try
            {
                if (args.Length != 3) throw new InvalidDataException("Supply the CD directory and a report filename.");
                var report = new CdAssetResolver(args[1]).Audit();
                File.WriteAllText(args[2], new JavaScriptSerializer().Serialize(report));
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is InvalidDataException) && !(error is UnauthorizedAccessException))
                    throw;
                Environment.ExitCode = 1;
                MessageBox.Show(error.Message, "CD asset audit failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }
        if (args.Length > 0 && args[0] == "--native-demo")
        {
            try
            {
                int number;
                if (args.Length != 3 || !Int32.TryParse(args[2], out number) || number < 0 || number > 3)
                    throw new InvalidDataException("Supply the CD directory and a demo number from 0 through 3.");
                var assets = new CdAssetResolver(args[1]);
                var mission = CdMission.ReadCatalog(assets.Require("0.MIS"))[number];
                var demo = CdFlightDemo.Read(assets.Require("DEMO" + number + ".SCR"));
                Application.Run(new DirectFlightWindow(assets.LoadPreviewTerrain(mission), mission, demo: demo));
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is InvalidDataException) &&
                    !(error is UnauthorizedAccessException)) throw;
                MessageBox.Show(error.Message, "Could not load flight demo", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }
        if (args.Length > 0 && args[0] == "--native-mission")
        {
            if (args.Length != 4 && args.Length != 5)
            {
                MessageBox.Show("Supply the CD directory, catalog path, zero-based record index and optional flight speed percentage.",
                    "FeatherHawk", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            try
            {
                int speedPercent = 100;
                if (args.Length == 5 && (!Int32.TryParse(args[4], out speedPercent) || speedPercent < 50 || speedPercent > 100))
                    throw new InvalidDataException("Flight speed must be between 50 and 100 percent.");
                var catalog = NativeCatalog.Read(args[2]);
                var records = catalog.Missions;
                int index;
                if (!Int32.TryParse(args[3], out index) || index < 0 || index >= records.Length)
                    throw new InvalidDataException("The requested mission record is outside the catalog.");
                var mission = records[index];
                var assets = new CdAssetResolver(args[1]).LoadPreviewTerrain(mission);
                Func<CdFlightDebrief, bool, bool> missionDebrief = null;
                string cdCatalogPath = Path.GetFullPath(Path.Combine(args[1], "CMOBASE", catalog.File));
                if (String.Equals(Path.GetFullPath(args[2]), cdCatalogPath, StringComparison.OrdinalIgnoreCase))
                    missionDebrief = NativePilotLog.ForDisc(args[1]).BindDirectMission(catalog, index,
                        message => MessageBox.Show(message, "Pilot progress", MessageBoxButtons.OK, MessageBoxIcon.Warning));
                Application.Run(new DirectFlightWindow(assets, mission, missionDebrief, initialSpeedPercent: speedPercent));
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(error.Message, "Could not load mission", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (IOException error)
            {
                MessageBox.Show(error.Message, "Could not load mission", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }
        MessageBox.Show("Usage: FeatherHawk.exe [CDFolder | --setup | --native-menu <CDFolder> | --native-mission <CDFolder> <Catalog> <Record>]",
            "FeatherHawk", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void RunMenuLoop(string disc, ComancheConfig config, bool skipSplash)
    {
        while (!string.IsNullOrEmpty(disc))
        {
            string nextDisc = null;
            try
            {
                using (var menu = new ComancheMenuWindow(disc, NativeCatalog.Load(disc), skipSplash: skipSplash, config: config))
                {
                    Application.Run(menu);
                    nextDisc = menu.PendingReloadCdPath;
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is InvalidDataException) && !(error is UnauthorizedAccessException))
                    throw;
                MessageBox.Show(error.Message, "FeatherHawk â€” Could not open CD data", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            disc = nextDisc;
            skipSplash = true;
        }
    }
}

public sealed class Camera
{
    public uint xRaw { get; set; }
    public uint yRaw { get; set; }
    public int sine { get; set; }
    public int cosine { get; set; }
    public int eye { get; set; }
    public int? nativeEye { get; set; }
    internal int? RawEye { get; set; }
    internal bool SmoothMotion;
    internal MotionPhase Motion;
    internal float? ViewEye, ViewPitch, BankSlope;
    internal int? PlayerSpritePitch { get; set; }
    public int nativePitch { get; set; }
    public int nativeBank { get; set; }
    public int skyPhase { get; set; }
    public int skyBias { get; set; }
    internal int? TargetCameraRange { get; set; }
    public string rolls { get; set; }
    public uint headingRaw { get; set; }
    public uint? nativeViewHeading { get; set; }
    public int speed { get; set; }
    public int altitude { get; set; }
    public uint targetSlot { get; set; }
    public int? hudColor { get; set; }
    public int flightX { get; set; }
    public int flightY { get; set; }
    public int altitudeFill { get; set; }
    public string horizonRows { get; set; }
    public int verticalTrend { get; set; }
    public int reticleFrame { get; set; }
    public int? weapon { get; set; }
    public uint ammunition { get; set; }
    public int chaff { get; set; }
    public int flares { get; set; }
    public bool mapActive { get; set; }
    public TacticalBlip[] tacticalMap { get; set; }
}

public sealed class TacticalBlip
{
    public int x { get; set; }
    public int y { get; set; }
    public int kind { get; set; }
    public bool highlight { get; set; }
}

internal enum DrawDistanceMode { Default = 0, Far = 1, Infinite = 2 }

internal sealed class Terrain
{
    public const int Width = 960;
    public const int Height = 540;
    private const int MapSize = 1024 * 1024;
    private const int PaletteOffset = MapSize * 2;
    private const int SkyOffset = PaletteOffset + 768;
    private const int SkyHeight = 150;
    private const int ProjectionOffset = SkyOffset + 512 * SkyHeight;
    private const int SliceSize = 264;
    private const int FogSize = 512;
    private byte[] data;
    private readonly int[] palette = new int[256];
    private readonly int[] skyPalette;
    private readonly int[] nativeFog;
    private readonly byte[] sixBitPalette;
    private readonly int cloudlessSky, defaultHudColorIndex;
    private readonly DirectTerrainData waterMap;
    private readonly Dictionary<int, int> waterPaletteIndices;
    private readonly byte[,] waterTints;
    private byte[] waterPixels;
    private int[] waterColumnTop, waterColumnBottom;
    private int lastWaterPhase = Int32.MinValue;
    private int waterSeed, waterFrameSeed, waterFrameAccumulator;
    internal bool WaterVisible { get; private set; }
    internal int[] RenderedPixels { get { return pixels; } }
    private uint[] forward;
    private long[] projectionDistances;
    internal int ProjectionLayers { get { return forward.Length; } }
    private uint[] lateral;
    private float[] sliceSlopes, sliceBiases;
    private bool ultraCalibrated;
    private double ultraDFirst, ultraDLast, ultraLatPerCell, ultraSlopeTimesD, ultraBiasOffsetTimesD;
    private bool spritePixelsWritten;
    private bool highResSprites;
    private bool smoothHighResSprites;
    private int spriteDirtyMinY, spriteDirtyMaxY;
    private bool spriteDirtyValid;
    private Slice[] steps;
    private int[] pixels, skyRows, overheadMapPixels;
    // The terrain format has at most 250 slices, including the sky sentinel.
    private byte[] terrainDepth;
    private long[] spriteDepth;
    private readonly Dictionary<CdSpriteFrame, SpriteMip> spriteMips = new Dictionary<CdSpriteFrame, SpriteMip>();

    // Column-major like the CD. Average coverage and premultiplied colour together
    // so transparent palette entries never bleed black into distant silhouettes.
    private sealed class SpriteMip
    {
        internal readonly int W, H;
        internal readonly int[] Pixels;
        internal SpriteMip Smaller;

        internal SpriteMip(int w, int h)
        {
            W = w; H = h;
            Pixels = new int[w * h];
        }

        private float Coverage(int x, int y)
        {
            return (uint)x < (uint)W && (uint)y < (uint)H ? (uint)Pixels[x*H+y] >> 24 : 0;
        }

        internal float ShadowCoverage(float u, float v)
        {
            float x = u*W - 0.5f, y = v*H - 0.5f;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            float fx = x - x0, fy = y - y0;
            return (Coverage(x0, y0)*(1-fx) + Coverage(x0+1, y0)*fx)*(1-fy) +
                   (Coverage(x0, y0+1)*(1-fx) + Coverage(x0+1, y0+1)*fx)*fy;
        }

        internal SpriteMip Reduce()
        {
            if (Smaller != null) return Smaller;
            var next = new SpriteMip((W + 1) / 2, (H + 1) / 2);
            for (int x = 0; x < next.W; x++)
            for (int y = 0; y < next.H; y++)
            {
                int a = 0, r = 0, g = 0, b = 0;
                for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                {
                    int p = Pixels[Math.Min(W - 1, 2*x + dx)*H + Math.Min(H - 1, 2*y + dy)];
                    a += (int)((uint)p >> 24);
                    r += (p >> 16) & 255; g += (p >> 8) & 255; b += p & 255;
                }
                next.Pixels[x*next.H + y] = ((a+2)/4 << 24) | ((r+2)/4 << 16) | ((g+2)/4 << 8) | ((b+2)/4);
            }
            return Smaller = next;
        }
    }

    private SpriteMip FilteredFrame(CdWorldSprites group, CdSpriteFrame frame, float footprint)
    {
        SpriteMip mip;
        if (!spriteMips.TryGetValue(frame, out mip))
        {
            mip = new SpriteMip(frame.Width, frame.Height);
            for (int i = 0; i < mip.Pixels.Length; i++)
            {
                int c = group.Pixels[frame.Offset + i];
                if (c != 0) mip.Pixels[i] = palette[c] | unchecked((int)0xff000000);
            }
            spriteMips.Add(frame, mip);
        }
        while (footprint >= 1.75f && mip.W > 1 && mip.H > 1)
        {
            mip = mip.Reduce();
            footprint *= 0.5f;
        }
        return mip;
    }

    private static void AccumulateTexel(int p, int weight, ref int r, ref int g, ref int b, ref int a)
    {
        r += ((p >> 16) & 255) * weight;
        g += ((p >> 8) & 255) * weight;
        b += (p & 255) * weight;
        a += (int)((uint)p >> 24) * weight;
    }
    // Forward map distance, weighted by the same coverage as the premultiplied sprite layer.
    internal float[] SpriteDistance { get; private set; }
    private bool cpuSpriteHaze;
    private int[] spriteObjectRanks;
    private byte[] spriteSilhouette;
    private int fogOffset;
    public Rectangle TargetBounds { get; private set; }
    public Point? NativeTargetAnchor { get; private set; }
    internal PointF? SmoothTargetAnchor { get; private set; }
    internal readonly Dictionary<CdGroundTarget, int> VisibleTargetDepths = new Dictionary<CdGroundTarget, int>();
    public HudSheet HudSymbols { get; private set; }

    private struct Slice
    {
        public uint X, Y;
        public int Dx, Dy;
    }

    public Terrain(byte[] capture, byte[] directSkyPalette = null, bool useIndexedFog = false,
        DirectTerrainData terrainSource = null, uint[] distances = null, float[] slopes = null, float[] biases = null)
    {
        SetProjection(capture, distances, slopes, biases);
        for (int i = 0; i < palette.Length; i++)
        {
            int offset = PaletteOffset + i * 3;
            palette[i] = Color.FromArgb(Expand(data[offset]), Expand(data[offset + 1]), Expand(data[offset + 2])).ToArgb();
        }
        sixBitPalette = new byte[768];
        Buffer.BlockCopy(capture, PaletteOffset, sixBitPalette, 0, sixBitPalette.Length);
        cloudlessSky = palette[MissionPalette.Nearest(sixBitPalette,
            sixBitPalette[765], sixBitPalette[766], sixBitPalette[767], 254, first: 0)];
        defaultHudColorIndex = MissionPalette.Nearest(sixBitPalette, 15, 63, 15, 255);
        skyPalette = palette;
        if (directSkyPalette != null)
        {
            skyPalette = new int[256];
            if (!useIndexedFog) nativeFog = new int[512];
            for (int i = 0; i < palette.Length; i++)
            {
                skyPalette[i] = Color.FromArgb(Expand(directSkyPalette[i * 3]), Expand(directSkyPalette[i * 3 + 1]),
                    Expand(directSkyPalette[i * 3 + 2])).ToArgb();
                if (nativeFog != null)
                {
                    Color source = Color.FromArgb(palette[i]);
                    nativeFog[i] = BlendHaze(source, 25);
                    nativeFog[i + 256] = BlendHaze(source, 45);
                }
            }
        }
        if (terrainSource != null && (terrainSource.HasWater || terrainSource.HasModernWater))
            waterMap = terrainSource;
        if (terrainSource != null && terrainSource.HasWater)
        {
            waterPaletteIndices = new Dictionary<int, int>();
            waterTints = new byte[4, 256];
            for (int color = 0; color < 256; color++) waterPaletteIndices[palette[color]] = color;
            for (int shade = 0; shade < 4; shade++)
            for (int color = 0; color < 256; color++)
            {
                byte[] source = terrainSource.Palette;
                int tint = (0xfb + shade) * 3, offset = color * 3;
                waterTints[shade, color] = MissionPalette.Nearest(source,
                    (source[tint] + source[offset] + 1) >> 1,
                    (source[tint + 1] + source[offset + 1] + 1) >> 1,
                    (source[tint + 2] + source[offset + 2] + 1) >> 1, 255);
            }
        }
    }

    internal void SetProjection(byte[] capture, uint[] distances = null, float[] slopes = null, float[] biases = null)
    {
        int projectionLength = capture.Length - ProjectionOffset - FogSize;
        if (projectionLength <= 0 || projectionLength % SliceSize != 0 || projectionLength > 250 * SliceSize)
            throw new InvalidDataException("Expected terrain data with projection and fog tables.");
        int count = projectionLength / SliceSize;
        if (distances != null && distances.Length != count)
            throw new InvalidDataException("Terrain projection distances must match the slice count.");
        data = capture;
        fogOffset = capture.Length - FogSize;
        projectionDistances = new long[count];
        forward = new uint[count];
        lateral = new uint[count];
        sliceSlopes = new float[count];
        sliceBiases = new float[count];
        steps = new Slice[count];
        long cumulative = 0;
        for (int i = 0; i < count; i++)
        {
            int offset = ProjectionOffset + i * SliceSize;
            forward[i] = BitConverter.ToUInt32(capture, offset);
            lateral[i] = BitConverter.ToUInt32(capture, offset + 4);
            cumulative += forward[i];
            projectionDistances[i] = distances == null ? cumulative : distances[i];
            if (slopes != null && biases != null && i < slopes.Length)
            {
                sliceSlopes[i] = slopes[i];
                sliceBiases[i] = biases[i];
            }
            else
            {
                int tbl = offset + 8;
                sliceBiases[i] = capture[tbl + 128];
                sliceSlopes[i] = (capture[tbl + 136] - capture[tbl + 120]) / 16f;
            }
        }
    }

    internal void ConfigureUltraProjection(byte[] highDtlBytes)
    {
        const int tableEntries = 250, tableBytes = tableEntries * 4;
        const uint projectionScale = 0x03000000;
        if (highDtlBytes == null || highDtlBytes.Length != 4 + 5 * tableBytes) return;
        int highSlices = BitConverter.ToInt32(highDtlBytes, 0);
        if (highSlices < 101 || highSlices > tableEntries) return;
        // Reference unit direction magnitude in 1.31 fixed-point (2^31)
        const double refDirMag = 2147483648.0;
        const double rawToCells = refDirMag / (4294967296.0 * 4194304.0);
        double cumRaw = 0;
        for (int i = 0; i < highSlices; i++)
        {
            int entry = 4 + i * 4;
            uint lat = BitConverter.ToUInt32(highDtlBytes, entry);
            uint fwd = BitConverter.ToUInt32(highDtlBytes, entry + tableBytes);
            cumRaw += fwd;
            double dCells = cumRaw * rawToCells;
            if (i == 0) ultraDFirst = dCells;
            if (i == highSlices - 1) ultraDLast = dCells;
            if (i == 100)
            {
                uint heightMul = BitConverter.ToUInt32(highDtlBytes, entry + 2 * tableBytes);
                int heightBias = BitConverter.ToInt32(highDtlBytes, entry + 3 * tableBytes);
                int slope = (int)(((ulong)heightMul * projectionScale) >> 32);
                ultraLatPerCell = (lat * rawToCells) / dCells;
                ultraSlopeTimesD = (slope / 65536.0) * dCells;
                ultraBiasOffsetTimesD = (137.0 - heightBias / 256.0) * dCells;
            }
        }
        ultraCalibrated = ultraDLast > ultraDFirst && ultraSlopeTimesD > 0;
    }

    internal void ExtractGpuAssets(DirectTerrainData source, out byte[] heights, out int[] colors,
        out byte[] waterMask, out int[] skyRowMajor, out Color fogColor, out Color cloudless)
    {
        heights = source.Heights;
        colors = new int[MapSize];
        waterMask = new byte[MapSize];
        bool hasW = source.HasWater;
        bool hasM = source.HasModernWater;
        for (int i = 0; i < MapSize; i++)
        {
            colors[i] = palette[data[MapSize + i]];
            if (hasW && source.WaterColorIndex(i) >= 0xfb)
                waterMask[i] = 255;
            else if (hasM && source.ModernWaterIndex(i) >= 0xfb)
                waterMask[i] = 128;
        }
        skyRowMajor = new int[512 * SkyHeight];
        for (int col = 0; col < 512; col++)
        for (int row = 0; row < SkyHeight; row++)
            skyRowMajor[row * 512 + col] = skyPalette[data[SkyOffset + col * SkyHeight + row]];
        fogColor = source.UsesMissionPalette
            ? Color.FromArgb(Expand(sixBitPalette[765]), Expand(sixBitPalette[766]), Expand(sixBitPalette[767]))
            : Color.FromArgb(100, 133, 162);
        cloudless = Color.FromArgb(cloudlessSky);
    }

    internal static float ComputeSkyPhaseFloat(Camera camera)
    {
        uint heading = camera.nativeViewHeading ?? camera.headingRaw;
        int phase = (int)(unchecked(~heading - 0x30000000u) >> 15);
        return phase / 256f;
    }

    internal static void FillRollsFloat(string rollsBase64, float[] dst)
    {
        byte[] bytes = Convert.FromBase64String(rollsBase64 ?? "");
        int n = Math.Min(192, bytes.Length);
        for (int i = 0; i < n; i++) dst[i] = unchecked((sbyte)bytes[i]);
    }

    internal int BuildGpuSlices(Camera camera, int distancePercent, bool ultra, bool smoothFog, float[] row0, float[] row1,
        DrawDistanceMode drawDistance = DrawDistanceMode.Default)
    {
        const double inv2_32 = 1.0 / 4294967296.0;
        if ((ultra || drawDistance != DrawDistanceMode.Default) && ultraCalibrated)
        {
            int count;
            double distMult;
            if (drawDistance == DrawDistanceMode.Infinite)
            {
                count = 1280;
                distMult = 5.5;
            }
            else if (drawDistance == DrawDistanceMode.Far)
            {
                count = 960;
                distMult = 2.5;
            }
            else
            {
                count = 640;
                distMult = 1.0;
            }
            double dirMag = Math.Sqrt((double)camera.sine * camera.sine + (double)camera.cosine * camera.cosine);
            if (dirMag < 1.0) dirMag = 2147483648.0;
            double dirSin = camera.sine / dirMag;
            double dirCos = camera.cosine / dirMag;
            double magScale = dirMag / 2147483648.0;
            double dMin = Math.Max(0.22, ultraDFirst * 0.5 * magScale);
            double dMax = Math.Max(dMin + 1.0, ultraDLast * distMult * magScale * Math.Max(10, Math.Min(100, distancePercent)) / 100.0);
            double ratio = Math.Pow(dMax / dMin, 1.0 / (count - 1));
            double camU = camera.xRaw * inv2_32;
            double camV = camera.yRaw * inv2_32;
            double d = dMin;
            for (int i = 0; i < count; i++)
            {
                double distUv = d / 1024.0;
                double latUv = (ultraLatPerCell * d) / 1024.0;
                double uC = camU + distUv * dirSin;
                double vC = camV - distUv * dirCos;
                row0[i * 4 + 0] = (float)(uC - Math.Floor(uC));
                row0[i * 4 + 1] = (float)(vC - Math.Floor(vC));
                row0[i * 4 + 2] = (float)(latUv * dirCos);
                row0[i * 4 + 3] = (float)(latUv * dirSin);

                float t = (float)((d - dMin) / (dMax - dMin));
                float fogAmt;
                if (drawDistance == DrawDistanceMode.Infinite)
                    fogAmt = Math.Max(0f, Math.Min(0.88f, (t - 0.50f) / 0.50f * 0.88f));
                else if (drawDistance == DrawDistanceMode.Far)
                    fogAmt = Math.Max(0f, Math.Min(0.68f, (t - 0.58f) / 0.42f * 0.68f));
                else if (smoothFog)
                    fogAmt = Math.Max(0f, Math.Min(0.5f, (t - 0.65f) / 0.35f * 0.5f));
                else
                    fogAmt = t > 0.875f ? 0.5f : t > 0.75f ? 0.25f : 0f;
                row1[i * 4 + 0] = (float)(ultraSlopeTimesD * magScale / d);
                row1[i * 4 + 1] = (float)(137.0 - ultraBiasOffsetTimesD * magScale / d);
                row1[i * 4 + 2] = fogAmt;
                row1[i * 4 + 3] = (float)d;
                d *= ratio;
            }
            return count;
        }

        int visible = PrepareSlices(camera, distancePercent);
        int nearFog = visible - (visible >> 2);
        int farFog = visible - (visible >> 3);
        for (int i = 0; i < visible; i++)
        {
            var s = steps[i];
            row0[i * 4 + 0] = (float)(s.X * inv2_32);
            row0[i * 4 + 1] = (float)(s.Y * inv2_32);
            row0[i * 4 + 2] = (float)(s.Dx * inv2_32);
            row0[i * 4 + 3] = (float)(s.Dy * inv2_32);

            float fogAmt = 0f;
            if (smoothFog)
            {
                float t = (float)i / Math.Max(1, visible - 1);
                fogAmt = Math.Max(0f, Math.Min(0.5f, (t - 0.70f) / 0.30f * 0.5f));
            }
            else if (i > farFog) fogAmt = 0.5f;
            else if (i > nearFog) fogAmt = 0.25f;

            row1[i * 4 + 0] = sliceSlopes[i];
            row1[i * 4 + 1] = sliceBiases[i];
            row1[i * 4 + 2] = fogAmt;
            row1[i * 4 + 3] = projectionDistances != null && i < projectionDistances.Length
                ? (float)(projectionDistances[i] * (2147483648.0 / (4294967296.0 * 4194304.0)))
                : (i + 1) * 1.0f;
        }
        return visible;
    }

    // A wrapped, one-byte-per-cell receiver mask. Sample the CD frame as seen
    // from the light, including casters behind the camera. Terrain supplies the
    // receiver height, so shadows climb hills instead of floating over them.
    private byte[] objectShadow;
    internal byte[] BuildObjectShadows(PointF sun, float slope, CdWorldSprites fuel, CdGroundTarget[] tanks,
        CdWorldSprites[] scenery, CdGroundTarget[] actors, CdWorldSprites[] aircraft, Camera player)
    {
        if (objectShadow == null) objectShadow = new byte[1024 * 1024];
        else Array.Clear(objectShadow, 0, objectShadow.Length);
        int row = Math.Max(0, 137 - (int)(180 * slope));
        if (fuel != null) CastGroup(fuel, tanks, sun, slope, row, player);
        if (scenery != null)
            foreach (var group in scenery)
                if (!group.Turret) CastGroup(group, actors, sun, slope, row, player);
        if (aircraft != null && player != null)
            foreach (var group in aircraft)
                CastShadow(group, player.xRaw, player.yRaw, player.RawEye.GetValueOrDefault() + 1,
                    (int)(player.headingRaw >> 24), sun, slope, row, group.Turret);
        return objectShadow;
    }

    private void CastGroup(CdWorldSprites group, CdGroundTarget[] actors, PointF sun, float slope, int row, Camera player)
    {
        if (actors == null) return;
        for (int i = 0; i < group.Positions.Length; i++)
        {
            var actor = actors[group.TargetIndices == null ? i : group.TargetIndices[i]];
            if (!actor.Active) continue;
            uint x = actor.X, y = actor.Y;
            float z = actor.Elevation;
            if (player != null && player.SmoothMotion)
                actor.History.Sample(player.Motion, ref x, ref y, ref z);
            CastShadow(group, x, y, (int)Math.Round(z), actor.Heading, sun, slope, row, false);
        }
    }

    private void CastShadow(CdWorldSprites group, uint rawX, uint rawY, int elevation, int heading,
        PointF sun, float slope, int row, bool rotor)
    {
        bool flip = false;
        var frame = group.Headings == null ? group.FrameForRow(row) :
            group.DirectionalFrame(row, (int)(sun.X * 268435456), (int)(sun.Y * 268435456), heading, out flip);
        // CD scale at unit distance is 25 logical pixels per source texel.
        // Horizontal and vertical focal lengths are 100 and 180 logical pixels.
        const float cellHeight = 75f / 180f;
        float x = rawX / 4194304f, y = rawY / 4194304f, z = elevation * 0.5f;
        float clearance = Math.Max(0, z - data[((int)y & 1023) * 1024 + ((int)x & 1023)]);
        float sinAngle = slope / (float)Math.Sqrt(1 + slope*slope);
        float cosAngle = sinAngle / slope;
        float center = z * cellHeight / slope;
        int pivotY = unchecked((sbyte)frame.PivotY);
        float radius = Math.Max(frame.PivotX, frame.Width - frame.PivotX) * 0.25f + 1;
        float end = center + (frame.Height - pivotY) * (25f / 180f) / sinAngle + 2;
        float start = -radius;
        float x0 = x - sun.X*start, y0 = y - sun.Y*start;
        float x1 = x - sun.X*end, y1 = y - sun.Y*end;
        int left = (int)Math.Floor(Math.Min(x0,x1) - radius), right = (int)Math.Ceiling(Math.Max(x0,x1) + radius);
        int top = (int)Math.Floor(Math.Min(y0,y1) - radius), bottom = (int)Math.Ceiling(Math.Max(y0,y1) + radius);
        SpriteMip mip = FilteredFrame(group, frame, 4f + clearance * 0.09f);
        float opacity = (rotor ? 0.25f : 0.82f) / (1f + clearance * 0.007f);
        for (int my = top; my <= bottom; my++)
        for (int mx = left; mx <= right; mx++)
        {
            float dx = mx + 0.5f - x, dy = my + 0.5f - y;
            float across = dx*sun.Y - dy*sun.X;
            if (Math.Abs(across) > radius) continue;
            float along = -(dx*sun.X + dy*sun.Y);
            int index = (my & 1023)*1024 + (mx & 1023);
            float dz = (data[index] - z)*cellHeight;
            if (along*cosAngle - dz*sinAngle < -radius*0.35f) continue;
            float u = (frame.PivotX + 0.5f + (flip ? -4 : 4)*across) / frame.Width;
            float v = (pivotY + 0.5f + (along*sinAngle + dz*cosAngle)*(180f/25f)) / frame.Height;
            if (u < 0 || u >= 1 || v < 0 || v >= 1) continue;
            byte density = (byte)(mip.ShadowCoverage(u, v)*opacity);
            if (density > objectShadow[index]) objectShadow[index] = density;
        }
    }

    internal int[] RenderSpritesAndWeatherOnly(Camera camera, int width, int height, int distance,
        PlacementMarker[] placements, CdWorldSprites worldSprites, CdGroundTarget selectedTarget, CdWeather weather,
        CdWorldSprites cannonSprites, IList<CdBallisticRound> ballisticRounds, CdGroundTarget[] fuelTargets,
        CdWorldSprites explosionSprites, CdWorldSprites rocketSprites, CdWorldSprites hellfireSprites,
        CdWorldSprites[] groundScenery, CdGroundTarget[] groundTargets, CdWorldSprites enemySprites,
        CdWorldSprites chaffSprites, CdWorldSprites[] playerSprites, CdGroundTarget[] playerVisual,
        int[] objectRanks, out bool hasPixels, bool useHighResSprites = false, bool smoothSprites = true)
    {
        WaterVisible = false;
        spritePixelsWritten = false;
        cpuSpriteHaze = false;
        highResSprites = useHighResSprites && width > 192;
        smoothHighResSprites = smoothSprites;
        if (SpriteDistance == null || pixels.Length != width * height)
        {
            pixels = new int[width * height];
            SpriteDistance = new float[pixels.Length];
            terrainDepth = new byte[pixels.Length];
            spriteDepth = new long[pixels.Length];
            spriteDirtyValid = false;
        }
        else if (spriteDirtyValid)
        {
            int y0 = Math.Max(0, spriteDirtyMinY);
            int y1 = Math.Min(height - 1, spriteDirtyMaxY);
            if (y1 >= y0)
            {
                int start = y0 * width;
                int len = (y1 - y0 + 1) * width;
                Array.Clear(pixels, start, len);
                Array.Clear(spriteDepth, start, len);
                Array.Clear(SpriteDistance, start, len);
            }
            spriteDirtyValid = false;
        }
        if (spriteDepth == null || spriteDepth.Length != pixels.Length)
            spriteDepth = new long[pixels.Length];

        spriteDirtyMinY = height;
        spriteDirtyMaxY = -1;

        var rolls = Convert.FromBase64String(camera.rolls ?? "");
        if (rolls.Length != 192) throw new InvalidDataException("Expected 192 terrain roll offsets.");
        int visible = PrepareSlices(camera, distance);
        int eye = 128 - camera.nativeEye.Value;
        spriteObjectRanks = objectRanks;
        TargetBounds = Rectangle.Empty;
        NativeTargetAnchor = null;
        SmoothTargetAnchor = null;
        VisibleTargetDepths.Clear();

        PrepareSpriteSilhouette(visible, eye);

        bool needDepth = weather != null || placements != null;
        if (camera.SmoothMotion && weather != null && placements == null)
            weather.PrepareParticleDepth(terrainDepth, spriteSilhouette, width, height, visible, camera.nativePitch, rolls);
        else if (needDepth)
        {
            // Fill terrainDepth from the already-computed 192-column spriteSilhouette so weather & placements occlude behind hills.
            for (int col = 0; col < 192; col++)
            {
                int left = ProjectionColumnStart(col, width);
                int right = ProjectionColumnStart(col + 1, width);
                int roll = unchecked((sbyte)rolls[col]);
                int covered = height;
                int highest = 0;
                for (int layer = 0; layer < visible && covered > 0; layer++)
                {
                    int proj = spriteSilhouette[layer * 192 + col];
                    if (proj <= highest) continue;
                    highest = proj;
                    int top = Math.Max(0, ProjectionRowStart(214 - proj - roll - camera.nativePitch, height));
                    if (top >= covered) continue;
                    byte dByte = (byte)layer;
                    for (int row = top; row < covered; row++)
                    {
                        int baseOff = row * width;
                        for (int x = left; x < right; x++) terrainDepth[baseOff + x] = dByte;
                    }
                    covered = top;
                }
                if (covered > 0)
                {
                    byte skyByte = (byte)visible;
                    for (int row = 0; row < covered; row++)
                    {
                        int baseOff = row * width;
                        for (int x = left; x < right; x++) terrainDepth[baseOff + x] = skyByte;
                    }
                }
            }
        }

        if (weather != null)
        {
            if (weather.Draw(pixels, terrainDepth, width, height, visible, camera.nativePitch, rolls, null, false, alphaOverlay: true))
            {
                spritePixelsWritten = true;
                spriteDirtyMinY = 0;
                spriteDirtyMaxY = height - 1;
            }
        }
        if (groundScenery != null)
            DrawCdScenerySprites(camera, rolls, visible, eye, groundScenery, width, height, selectedTarget, groundTargets);
        if (worldSprites != null)
            DrawCdWorldSprites(camera, rolls, visible, eye, worldSprites, width, height, selectedTarget, targets: fuelTargets);
        if (playerSprites != null)
        {
            // Keep external/chase player helicopter (LH67/SPIN) crisp nearest-neighbor even in high-res mode
            // so close-up missiles, T-tail, and rotor blades stay sharp instead of bilinear-blurred.
            bool prevSmooth = smoothHighResSprites;
            smoothHighResSprites = false;
            DrawCdScenerySprites(camera, rolls, visible, eye, playerSprites, width, height, null, playerVisual, camera.PlayerSpritePitch);
            smoothHighResSprites = prevSmooth;
        }
        if (ballisticRounds != null && ballisticRounds.Count > 0)
            DrawCdWorldSprites(camera, rolls, visible, eye, cannonSprites, width, height, null, ballisticRounds,
                rockets: rocketSprites, blasts: explosionSprites, hellfires: hellfireSprites, enemySprites: enemySprites,
                chaffSprites: chaffSprites);
        if (explosionSprites != null && groundTargets != null)
            DrawCdWorldSprites(camera, rolls, visible, eye, explosionSprites, width, height, null,
                targets: groundTargets, drawExplosions: true);
        if (weather != null)
        {
            if (weather.Draw(pixels, terrainDepth, width, height, visible, camera.nativePitch, rolls, null, true, alphaOverlay: true, spriteDistance: SpriteDistance))
            {
                spritePixelsWritten = true;
                spriteDirtyMinY = 0;
                spriteDirtyMaxY = height - 1;
            }
        }
        spriteDirtyValid = spritePixelsWritten && spriteDirtyMaxY >= spriteDirtyMinY;
        hasPixels = spritePixelsWritten;
        highResSprites = false;
        return pixels;
    }

    private static int Expand(int value) { return (value * 255 + 31) / 63; }

    private static int BlendHaze(Color source, int percentage)
    {
        int original = 100 - percentage;
        return Color.FromArgb((source.R * original + 100 * percentage) / 100,
            (source.G * original + 133 * percentage) / 100,
            (source.B * original + 162 * percentage) / 100).ToArgb();
    }

    public void LoadHudSprites(byte[] bytes) { HudSymbols = new HudSheet(bytes, RemapHudPalette(bytes)); }

    internal void LoadHudSprites(byte[] symbols, byte[] controls, byte[] controlPalette)
    {
        var colors = new int[256];
        for (int i = 0; i < colors.Length; i++)
            colors[i] = Color.FromArgb(Expand(controlPalette[i * 3]), Expand(controlPalette[i * 3 + 1]),
                Expand(controlPalette[i * 3 + 2])).ToArgb();
        HudSymbols = new HudSheet(symbols, RemapHudPalette(symbols), controls, colors);
    }

    private int[] RemapHudPalette(byte[] symbols)
    {
        if (symbols == null || symbols.Length < 272 || symbols[0] != 'S' || symbols[1] != 'G') return palette;
        int pixelEnd = BitConverter.ToInt32(symbols, 4);
        if (pixelEnd < 272 || symbols.Length - pixelEnd < 769 || symbols[pixelEnd] != 12) return palette;
        byte[] sourcePalette = CdImage.ReadPalette(symbols, pixelEnd, false);
        byte[] indexMap = MissionPalette.IndexMap(sourcePalette, sixBitPalette, night: false, water: waterMap != null);
        var mapped = new int[256];
        for (int i = 0; i < mapped.Length; i++) mapped[i] = palette[indexMap[i]];
        return mapped;
    }

    public Color HudColor(Camera camera) { return Color.FromArgb(palette[(camera.hudColor ?? defaultHudColorIndex) & 255]); }
    internal Color PaletteColor(int index) { return Color.FromArgb(palette[index]); }

    internal void RenderOverheadMap(Camera camera, uint tacticalRange, Bitmap target)
    {
        int width = target.Width, height = target.Height;
        if (overheadMapPixels == null || overheadMapPixels.Length != width * height)
            overheadMapPixels = new int[width * height];
        int esi = HighWord(tacticalRange, camera.sine);
        int ebp = HighWord(tacticalRange, camera.cosine);
        // DOS 0x17b25 renders an 80x44 rotating overhead terrain map with the helicopter at (40, 32).
        long stepRightX = ((long)ebp * 20) / width;
        long stepRightY = ((long)esi * 20) / width;
        long stepDownX = -((long)esi * 11) / height;
        long stepDownY = ((long)ebp * 11) / height;
        int centerX = width / 2;
        int centerY = height * 32 / 44;
        long originX = (long)camera.xRaw - centerX * stepRightX - centerY * stepDownX;
        long originY = (long)camera.yRaw - centerX * stepRightY - centerY * stepDownY;
        for (int y = 0; y < height; y++)
        {
            long wx = originX + y * stepDownX;
            long wy = originY + y * stepDownY;
            int rowOffset = y * width;
            for (int x = 0; x < width; x++)
            {
                int cellX = (int)(unchecked((uint)wx) >> 22);
                int cellY = (int)(unchecked((uint)wy) >> 22);
                overheadMapPixels[rowOffset + x] = palette[data[MapSize + (cellY << 10) + cellX]];
                wx += stepRightX;
                wy += stepRightY;
            }
        }
        var bits = target.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, target.PixelFormat);
        try { Marshal.Copy(overheadMapPixels, 0, bits.Scan0, overheadMapPixels.Length); }
        finally { target.UnlockBits(bits); }
    }

    private static int HighWord(uint distance, int direction)
    {
        return (int)(((long)distance * direction) >> 32);
    }

    private int PrepareSlices(Camera camera, int distancePercent)
    {
        long maximum = 0;
        foreach (uint step in forward) maximum += step;
        long distance = 0;
        uint x = camera.xRaw, y = camera.yRaw;
        for (int i = 0; i < steps.Length; i++)
        {
            distance += forward[i];
            if (distance * 100 > maximum * distancePercent) return i;
            x = unchecked(x + (uint)HighWord(forward[i], camera.sine));
            y = unchecked(y - (uint)HighWord(forward[i], camera.cosine));
            steps[i] = new Slice
            {
                X = x, Y = y,
                Dx = HighWord(lateral[i], camera.cosine),
                Dy = HighWord(lateral[i], camera.sine)
            };
        }
        return steps.Length;
    }

    public void Render(Camera camera, Bitmap bitmap, int distance, bool haze, PlacementMarker[] placements = null,
        CdWorldSprites worldSprites = null, CdGroundTarget selectedTarget = null, CdWeather weather = null,
        CdWorldSprites cannonSprites = null, IList<CdBallisticRound> ballisticRounds = null, CdGroundTarget[] fuelTargets = null,
        CdWorldSprites explosionSprites = null, CdWorldSprites rocketSprites = null, CdWorldSprites hellfireSprites = null,
        CdWorldSprites[] groundScenery = null, CdGroundTarget[] groundTargets = null, CdWorldSprites enemySprites = null,
        CdWorldSprites chaffSprites = null, CdWorldSprites[] playerSprites = null, CdGroundTarget[] playerVisual = null,
        int waterPhase = 0, bool waterReflections = true, bool clouds = true, int[] objectRanks = null, bool waterBeforeObjects = false,
        bool modernWaterReflections = false, bool trueColorWater = false, bool updateBitmap = true)
    {
        SpriteDistance = null;
        bool direct = camera.nativeEye.HasValue;
        cpuSpriteHaze = direct && haze;
        bool classicWater = waterMap != null && waterMap.HasWater;
        bool syntheticWater = modernWaterReflections && waterMap != null && waterMap.HasModernWater;
        bool reflectWater = direct && waterReflections && (classicWater || syntheticWater);
        bool trackWater = reflectWater || (direct && classicWater && weather != null);
        bool useTrueColorWater = (!classicWater || trueColorWater) && bitmap.Width != 192;
        WaterVisible = false;
        int width = bitmap.Width, height = bitmap.Height;
        if (!direct && (width != Width || height != Height))
            throw new InvalidDataException("Reference rendering requires a 960 Ã— 540 surface.");
        if (pixels == null || pixels.Length != width * height)
        {
            pixels = new int[width * height];
            terrainDepth = new byte[pixels.Length];
        }
        if (trackWater && (waterPixels == null || waterPixels.Length != pixels.Length))
            waterPixels = new byte[pixels.Length];
        if (reflectWater && (waterColumnTop == null || waterColumnTop.Length != width))
        {
            waterColumnTop = new int[width];
            waterColumnBottom = new int[width];
        }
        if (skyRows == null || skyRows.Length != height)
        {
            skyRows = new int[height];
            for (int row = 0; row < height; row++)
                skyRows[row] = (int)Math.Floor((row + 0.5) * 214 / height + 42);
        }
        var rolls = Convert.FromBase64String(camera.rolls ?? "");
        if (rolls.Length != 192) throw new InvalidDataException("Expected 192 terrain roll offsets.");
        int visible = PrepareSlices(camera, distance);
        int nearFog = visible - (visible >> 2);
        int farFog = visible - (visible >> 3);
        int eye = camera.nativeEye.HasValue ? 128 - camera.nativeEye.Value : ((~camera.eye) & 255) >> 1;
        int background = direct || !clouds ? cloudlessSky : Color.FromArgb(100, 133, 162).ToArgb();
        spriteObjectRanks = objectRanks;
        TargetBounds = Rectangle.Empty;
        NativeTargetAnchor = null;
        SmoothTargetAnchor = null;
        VisibleTargetDepths.Clear();

        int visibleWater = 0;
        Action<int> drawColumn = column =>
        {
            int eyeColumn = (2 * column + 1) * (192 * 128) / width;
            int logical = eyeColumn >> 8;
            int step = logical - 95;
            int subcolumn = eyeColumn - (95 * 256 + 128);
            int roll = unchecked((sbyte)rolls[logical]);
            int covered = height, highest = 0;
            if (direct && width == 192 && roll + camera.nativePitch > 0)
            {
                // The DOS terrain column starts at logical row zero before bank and pitch.
                covered = Math.Max(0, ProjectionRowStart(214 - roll - camera.nativePitch, height));
                for (int row = covered, targetIndex = row * width + column; row < height; row++, targetIndex += width)
                {
                    pixels[targetIndex] = palette[16];
                    terrainDepth[targetIndex] = (byte)visible;
                    if (trackWater) waterPixels[targetIndex] = 0;
                }
            }
            int waterTop = height, waterBottom = 0;
            for (int layer = 0; layer < visible; layer++)
            {
                var slice = steps[layer];
                int dx = direct ? (int)(((long)slice.Dx * subcolumn) >> 8) : slice.Dx * step;
                int dy = direct ? (int)(((long)slice.Dy * subcolumn) >> 8) : slice.Dy * step;
                uint x = unchecked(slice.X + (uint)dx) >> 22;
                uint y = unchecked(slice.Y + (uint)dy) >> 22;
                int index = (int)(y * 1024 + x);
                int table = ProjectionOffset + layer * SliceSize + 8;
                // The DOS terrain loop adds the map height to the eye offset in AL.
                int heightIndex = (eye + data[index]) & 255;
                int projected = data[table + heightIndex];
                if (projected <= highest) continue;
                highest = projected;
                int top = Math.Max(0, ProjectionRowStart(214 - projected - roll - camera.nativePitch, height));
                if (top >= covered) continue;

                int color = data[MapSize + index];
                byte water = trackWater ? (classicWater ? waterMap.WaterColorIndex(index) : waterMap.ModernWaterIndex(index)) : (byte)0;
                int pixel = palette[color];
                if (haze && layer > nearFog)
                {
                    int shade = color + (layer > farFog ? 256 : 0);
                    pixel = direct && nativeFog != null ? nativeFog[shade] : palette[data[fogOffset + shade]];
                }
                byte waterByte = water >= 0xfb ? water : (byte)0;
                for (int row = top, targetIndex = top * width + column; row < covered; row++, targetIndex += width)
                {
                    pixels[targetIndex] = pixel;
                    terrainDepth[targetIndex] = (byte)layer;
                    if (trackWater) waterPixels[targetIndex] = waterByte;
                }
                if (water >= 0xfb)
                {
                    waterTop = top;
                    if (waterBottom == 0) waterBottom = covered;
                }
                covered = top;
                if (covered == 0) break;
            }
            if (waterBottom != 0) Interlocked.Exchange(ref visibleWater, 1);
            if (reflectWater)
            {
                waterColumnTop[column] = waterTop;
                waterColumnBottom[column] = waterBottom;
            }
            if (covered == 0) return;

            int skyShift = direct ? roll + camera.skyBias : unchecked((sbyte)(rolls[logical] + camera.skyBias));
            int skySample = direct ? NativeSkySample(camera.nativeViewHeading ?? camera.headingRaw, eyeColumn)
                : (camera.skyPhase + 192 - logical) << 8;
            // At the original column count each DOS column reads a single panorama entry.
            if (direct && width == 192) skySample &= ~255;
            int skyColumn = (skySample >> 8) & 511;
            int skyBase = SkyOffset + skyColumn * SkyHeight;
            int nextSkyBase = SkyOffset + ((skyColumn + 1) & 511) * SkyHeight;
            int skyFraction = skySample & 255;
            int firstSkyRow = direct && width == 192 ? -1 : 0;
            int previousSkyRow = -2, skyPixel = background;
            for (int row = 0, targetIndex = column; row < covered; row++, targetIndex += width)
            {
                int skyRow = Math.Max(firstSkyRow, Math.Min(SkyHeight, skyRows[row] + skyShift));
                if (skyRow != previousSkyRow)
                {
                    if (clouds) skyPixel = PanoramaPixel(skyRow, skyBase, nextSkyBase, skyFraction, background);
                    previousSkyRow = skyRow;
                }
                pixels[targetIndex] = skyPixel;
                terrainDepth[targetIndex] = (byte)visible;
                if (trackWater) waterPixels[targetIndex] = 0;
            }
        };
        int bands = direct && width >= 960 ? Math.Min(width >= 1920 ? 16 : width >= 1280 ? 12 : 4, Environment.ProcessorCount) : 1;
        if (bands == 1)
        {
            for (int column = 0; column < width; column++) drawColumn(column);
        }
        else
        {
            Parallel.For(0, bands, band =>
            {
                int end = (band + 1) * width / bands;
                for (int column = band * width / bands; column < end; column++) drawColumn(column);
            });
        }
        WaterVisible = visibleWater != 0;
        if (weather != null)
            weather.Draw(pixels, terrainDepth, width, height, visible, camera.nativePitch, rolls,
                classicWater && WaterVisible ? waterPixels : null, false);
        // In Chase view (DOS view 6), water reflections run before objects and foreground weather.
        if (reflectWater && waterBeforeObjects) DrawWaterReflections(camera, rolls, width, height, waterPhase, clouds, useTrueColorWater);
        if (direct)
        {
            if (spriteDepth == null || spriteDepth.Length != pixels.Length) spriteDepth = new long[pixels.Length];
            else Array.Clear(spriteDepth, 0, spriteDepth.Length);
            PrepareSpriteSilhouette(visible, eye);
        }
        if (direct && groundScenery != null)
            DrawCdScenerySprites(camera, rolls, visible, eye, groundScenery, width, height, selectedTarget, groundTargets);
        if (direct && worldSprites != null)
            DrawCdWorldSprites(camera, rolls, visible, eye, worldSprites, width, height, selectedTarget,
                targets: fuelTargets);
        if (direct && playerSprites != null)
            DrawCdScenerySprites(camera, rolls, visible, eye, playerSprites, width, height, null, playerVisual, camera.PlayerSpritePitch);
        if (direct && ballisticRounds != null && ballisticRounds.Count > 0)
            DrawCdWorldSprites(camera, rolls, visible, eye, cannonSprites, width, height, null, ballisticRounds,
                rockets: rocketSprites, blasts: explosionSprites, hellfires: hellfireSprites, enemySprites: enemySprites,
                chaffSprites: chaffSprites);
        if (direct && explosionSprites != null && groundTargets != null)
        {
            DrawCdWorldSprites(camera, rolls, visible, eye, explosionSprites, width, height, null,
                targets: groundTargets, drawExplosions: true);
        }
        if (weather != null)
            weather.Draw(pixels, terrainDepth, width, height, visible, camera.nativePitch, rolls,
                classicWater && WaterVisible ? waterPixels : null, true);
        // The CD cockpit applies reflections after the world sprites and precipitation.
        if (reflectWater && !waterBeforeObjects) DrawWaterReflections(camera, rolls, width, height, waterPhase, clouds, useTrueColorWater);

        if (updateBitmap)
        {
            var target = bitmap.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly, bitmap.PixelFormat);
            try { Marshal.Copy(pixels, 0, target.Scan0, pixels.Length); }
            finally { bitmap.UnlockBits(target); }
        }
    }

    private void DrawWaterReflections(Camera camera, byte[] rolls, int width, int height, int phase, bool clouds, bool trueColor = false)
    {
        if (phase != lastWaterPhase)
        {
            lastWaterPhase = phase;
            waterFrameAccumulator = CdWindGust.AdvanceRandom(waterSeed);
            waterFrameSeed = unchecked(waterSeed + waterFrameAccumulator);
        }
        int seed = waterFrameSeed, previousIndex = waterFrameAccumulator & 255;
        if (!WaterVisible) { waterSeed = seed; return; }
        if (width == 192 && waterTints != null && waterPaletteIndices != null)
        {
            for (int column = 0; column < rolls.Length; column++)
            {
                int left = ProjectionColumnStart(column, width);
                int right = ProjectionColumnStart(column + 1, width);
                int waterTop = height, waterBottom = 0;
                for (int x = left; x < right; x++)
                {
                    waterTop = Math.Min(waterTop, waterColumnTop[x]);
                    waterBottom = Math.Max(waterBottom, waterColumnBottom[x]);
                }
                int line = 78 - camera.nativePitch - unchecked((sbyte)rolls[column]);
                int end = Math.Min(214, line + 135);
                if (waterTop < waterBottom)
                {
                    for (int row = Math.Max(0, line); row < end; row++)
                    {
                        int top = Math.Max(waterTop, (row * height + 213) / 214);
                        int bottom = Math.Min(waterBottom, ((row + 1) * height + 213) / 214);
                        if (top >= bottom) continue;
                        int jitter = (previousIndex ^ seed) & 3;
                        int sourceRow = 213 - ((213 - (2 * line - row - jitter)) & 255);
                        int sampleY = Math.Max(0, Math.Min(height - 1, sourceRow * height / 214));
                        bool sampled = false;
                        for (int y = top; y < bottom; y++)
                        for (int x = left; x < right; x++)
                        {
                            int offset = y * width + x;
                            int water = waterPixels[offset];
                            if (water == 0) continue;
                            int shade = Math.Min(3, water - 0xfb);
                            int reflection = sourceRow < 0
                                ? ReflectSkyAboveViewport(camera, rolls[column], width, x, sourceRow, clouds)
                                : pixels[sampleY * width + x];
                            int paletteIndex;
                            bool indexed = waterPaletteIndices.TryGetValue(reflection, out paletteIndex);
                            int result = indexed ? waterTints[shade, paletteIndex] : 0xfb + shade;
                            pixels[offset] = indexed ? palette[result] : BlendPixel(reflection, palette[result], 128);
                            if (!sampled) previousIndex = result;
                            sampled = true;
                        }
                        if (sampled) seed = unchecked(seed + 1);
                    }
                }
                seed = unchecked((int)(((uint)seed >> 1) | ((uint)seed << 31)));
            }
            waterSeed = seed;
            return;
        }
        bool blendTrueColor = trueColor || waterTints == null;
        int bands = width >= 960 ? Math.Min(width >= 1920 ? 16 : width >= 1280 ? 12 : 4, Environment.ProcessorCount) : 1;
        Action<int> drawWaterColumn = column =>
        {
            int left = ProjectionColumnStart(column, width);
            int right = ProjectionColumnStart(column + 1, width);
            int waterTop = height, waterBottom = 0;
            for (int x = left; x < right; x++)
            {
                waterTop = Math.Min(waterTop, waterColumnTop[x]);
                waterBottom = Math.Max(waterBottom, waterColumnBottom[x]);
            }
            if (waterTop >= waterBottom) return;
            uint rot = (uint)waterFrameSeed;
            int shift = column & 31;
            int colSeed = unchecked((int)((rot >> shift) | (rot << (32 - shift))));
            int colPrev = (waterFrameAccumulator ^ (column * 37)) & 255;
            int line = 78 - camera.nativePitch - unchecked((sbyte)rolls[column]);
            int firstRow = Math.Max(Math.Max(0, line), (waterTop * 214) / height - 1);
            int lastRow = Math.Min(214, (waterBottom * 214 + height - 1) / height + 1);
            for (int row = firstRow; row < lastRow; row++)
            {
                int top = Math.Max(waterTop, (row * height + 213) / 214);
                int bottom = Math.Min(waterBottom, ((row + 1) * height + 213) / 214);
                if (top >= bottom) continue;
                int jitter = (colPrev ^ colSeed) & 3;
                int sourceRow = 2 * line - row - jitter;
                bool sampled = false;
                if (sourceRow < 0)
                {
                    for (int x = left; x < right; x++)
                    {
                        int reflection = 0;
                        bool skyComputed = false;
                        for (int y = top, offset = top * width + x; y < bottom; y++, offset += width)
                        {
                            int water = waterPixels[offset];
                            if (water == 0) continue;
                            if (!skyComputed)
                            {
                                reflection = ReflectSkyAboveViewport(camera, rolls[column], width, x, sourceRow, clouds);
                                skyComputed = true;
                            }
                            if (blendTrueColor)
                            {
                                int blended = BlendPixel(pixels[offset], reflection, 128);
                                pixels[offset] = blended;
                                if (!sampled) colPrev = (blended >> 8) & 255;
                            }
                            else
                            {
                                int shade = Math.Min(3, water - 0xfb);
                                int paletteIndex;
                                bool indexed = waterPaletteIndices.TryGetValue(reflection, out paletteIndex);
                                int result = indexed ? waterTints[shade, paletteIndex] : 0xfb + shade;
                                pixels[offset] = indexed ? palette[result] : BlendPixel(reflection, palette[result], 128);
                                if (!sampled) colPrev = result;
                            }
                            sampled = true;
                        }
                    }
                }
                else
                {
                    int sampleRowOffset = Math.Max(0, Math.Min(height - 1, sourceRow * height / 214)) * width;
                    for (int y = top, rowOffset = top * width; y < bottom; y++, rowOffset += width)
                    for (int x = left; x < right; x++)
                    {
                        int offset = rowOffset + x;
                        int water = waterPixels[offset];
                        if (water == 0) continue;
                        int reflection = pixels[sampleRowOffset + x];
                        if (blendTrueColor)
                        {
                            int blended = BlendPixel(pixels[offset], reflection, 128);
                            pixels[offset] = blended;
                            if (!sampled) colPrev = (blended >> 8) & 255;
                        }
                        else
                        {
                            int shade = Math.Min(3, water - 0xfb);
                            int paletteIndex;
                            bool indexed = waterPaletteIndices.TryGetValue(reflection, out paletteIndex);
                            int result = indexed ? waterTints[shade, paletteIndex] : 0xfb + shade;
                            pixels[offset] = indexed ? palette[result] : BlendPixel(reflection, palette[result], 128);
                            if (!sampled) colPrev = result;
                        }
                        sampled = true;
                    }
                }
                if (sampled) colSeed = unchecked(colSeed + 1);
            }
        };
        if (bands == 1)
        {
            for (int column = 0; column < rolls.Length; column++) drawWaterColumn(column);
        }
        else
        {
            Parallel.For(0, bands, band =>
            {
                int start = band * rolls.Length / bands;
                int end = (band + 1) * rolls.Length / bands;
                for (int column = start; column < end; column++) drawWaterColumn(column);
            });
        }
        waterSeed = unchecked((int)(((uint)waterFrameSeed >> 1) | ((uint)waterFrameSeed << 31)) + rolls.Length);
    }

    private int ReflectSkyAboveViewport(Camera camera, byte roll, int width, int x, int row, bool clouds)
    {
        if (!clouds) return cloudlessSky;
        int skyRow = row + 42 + camera.skyBias + unchecked((sbyte)roll);
        if (width != 192) skyRow = Math.Max(0, skyRow);
        int eyeColumn = (2 * x + 1) * (192 * 128) / width;
        int sample = NativeSkySample(camera.nativeViewHeading ?? camera.headingRaw, eyeColumn);
        int column = sample >> 8;
        return PanoramaPixel(skyRow, SkyOffset + column * SkyHeight,
            SkyOffset + ((column + 1) & 511) * SkyHeight, width == 192 ? 0 : sample & 255, cloudlessSky);
    }

    private int PanoramaPixel(int row, int columnBase, int nextColumnBase, int fraction, int background)
    {
        if (row < 0) return palette[15];
        if (row >= SkyHeight) return background;
        int pixel = skyPalette[data[columnBase + row]];
        return fraction == 0 ? pixel : BlendPixel(pixel, skyPalette[data[nextColumnBase + row]], fraction);
    }

    internal static int NativeSkySample(uint heading, int eyeColumn)
    {
        int phase = (int)(unchecked(~heading - 0x30000000u) >> 15);
        // DOS copies the heading-selected column to the right edge, then walks left.
        return (phase + 191 * 256 + 128 - eyeColumn) & ((512 * 256) - 1);
    }

    internal static int BlendPixel(int left, int right, int weight)
    {
        uint a = (uint)left, b = (uint)right;
        uint w = (uint)weight, inverse = 256 - w;
        uint redBlue = (((a & 0xff00ff) * inverse + (b & 0xff00ff) * w) >> 8) & 0xff00ff;
        uint green = (((a & 0x00ff00) * inverse + (b & 0x00ff00) * w) >> 8) & 0x00ff00;
        return unchecked((int)(0xff000000 | redBlue | green));
    }

    private int FindLayer(int depth, int visible)
    {
        for (int i = 0; i < visible; i++)
        {
            if (depth <= (projectionDistances[i] >> 3)) return i;
        }
        return visible;
    }

    private void DrawCdScenerySprites(Camera camera, byte[] rolls, int visible, int eye,
        CdWorldSprites[] groups, int width, int height, CdGroundTarget selected, CdGroundTarget[] targets, int? chaseSpritePitch = null)
    {
        // The CD paints mounts behind the body above the projected-row threshold.
        for (int pass = 0; pass < 3; pass++)
        foreach (var group in groups)
        {
            if (group.Turret == (pass == 1)) continue;
            bool behindBody = pass == 0;
            DrawCdWorldSprites(camera, rolls, visible, eye, group, width, height, selected,
                targets: targets, turretBehindBody: behindBody, chaseSpritePitch: chaseSpritePitch);
            if (group.Turret && targets != null && group.TargetIndices != null &&
                Array.Exists(group.TargetIndices, index => targets[index].IsHokeLauncher))
                DrawCdWorldSprites(camera, rolls, visible, eye, group, width, height, selected,
                    targets: targets, secondHokeMount: true, turretBehindBody: behindBody, chaseSpritePitch: chaseSpritePitch);
        }
    }
    private static int BlendPremulOver(int srcPremul, int srcA, int dst)
    {
        if (srcA >= 255 || dst == 0) return srcPremul;
        int invA = 255 - srcA;
        int dstA = (int)(((uint)dst >> 24) & 255);
        int outA = srcA + ((dstA * invA + 127) / 255);
        int outR = ((srcPremul >> 16) & 255) + ((((dst >> 16) & 255) * invA + 127) / 255);
        int outG = ((srcPremul >> 8) & 255) + ((((dst >> 8) & 255) * invA + 127) / 255);
        int outB = (srcPremul & 255) + (((dst & 255) * invA + 127) / 255);
        return unchecked((int)(((uint)Math.Min(255, outA) << 24) | ((uint)Math.Min(255, outR) << 16) |
            ((uint)Math.Min(255, outG) << 8) | (uint)Math.Min(255, outB)));
    }

    private void DrawCdWorldSprites(Camera camera, byte[] rolls, int visible, int eye,
        CdWorldSprites group, int width, int height, CdGroundTarget selectedTarget, IList<CdBallisticRound> rounds = null,
        CdGroundTarget[] targets = null, bool drawExplosions = false, CdWorldSprites rockets = null,
        CdWorldSprites blasts = null, CdWorldSprites hellfires = null, CdWorldSprites enemySprites = null,
        CdWorldSprites chaffSprites = null, bool secondHokeMount = false, bool turretBehindBody = false, int? chaseSpritePitch = null)
    {
        int count = rounds == null ? group.Positions.Length : rounds.Count;
        int selected = selectedTarget == null || targets == null ? -1 : Array.IndexOf(targets, selectedTarget);
        if (selected >= 0 && group.TargetIndices != null)
            selected = Array.IndexOf(group.TargetIndices, selected);
        int drawCount = selected < 0 ? count : count + 1;
        for (int i = 0; i < drawCount; i++)
        {
            if (i == selected) continue;
            // Draw the selection last so the bounds include only pixels that pass terrain and sprite depth tests.
            bool track = i == count;
            int placementIndex = track ? selected : i;
            int targetIndex = group == null || group.TargetIndices == null ? placementIndex : group.TargetIndices[placementIndex];
            CdGroundTarget target = targets == null ? null : targets[targetIndex];
            int explosionFrame = target == null ? -1 : target.ExplosionFrame;
            if (target != null && (drawExplosions ? explosionFrame < 0 : !target.Active)) continue;
            bool pairedMount = group != null && group.Turret && target != null && target.IsHokeLauncher;
            if (secondHokeMount && !pairedMount) continue;
            CdBallisticRound round = rounds == null ? null : rounds[i];
            if (round != null && round.Kind == CdProjectileKind.Artillery && round.Frame == 0) continue;
            CdWorldSprites model = group;
            if (round != null && round.Kind == CdProjectileKind.Chaff) model = chaffSprites;
            if (round != null && round.UsesExplosionSprite && (round.Kind != CdProjectileKind.EnemyShell || round.Frame > 0))
                model = round.Frame > 0 ? blasts : round.Kind == CdProjectileKind.Hellfire ? hellfires
                    : round.Kind == CdProjectileKind.EnemyGuidedMissile || round.Kind == CdProjectileKind.SupportMissile ? hellfires
                    : (round.Kind == CdProjectileKind.EnemyMissile && !round.UsesPursuitRocket) || round.Kind == CdProjectileKind.Stinger
                        ? enemySprites : rockets;
            if (model == null) continue;
            Point point = round == null ? group.Positions[placementIndex] : Point.Empty;
            int minX = width, minY = height, maxX = -1, maxY = -1;
            uint xRaw = round != null ? round.X : target != null ? target.X : (uint)point.X << 22;
            uint yRaw = round != null ? round.Y : target != null ? target.Y : (uint)point.Y << 22;
            bool motion = camera.SmoothMotion && highResSprites && !chaseSpritePitch.HasValue;
            float visualElevation = round != null ? round.Elevation : target != null ? target.Elevation : 0;
            if (motion && target != null)
            {
                // Gameplay queries must retain the current tick's depth, even on intermediate frames.
                if (!group.Turret && !drawExplosions && target.CanBeTargeted)
                    RecordVisibility(camera, rolls, visible, eye, target);
                target.History.Sample(camera.Motion, ref xRaw, ref yRaw, ref visualElevation);
            }
            else if (motion && round != null && round.Frame == 0)
                round.History.Sample(camera.Motion, ref xRaw, ref yRaw, ref visualElevation);
            int depth, layer, column;
            if (!TryProjectObject(camera, xRaw, yRaw, visible, out depth, out layer, out column)) continue;
            // DOS sprite coordinates use a wider logical range so clipped sprites can cross the viewport edge.
            if (depth > 0x3fffffff || column < -28 || column > 211) continue;
            float distanceCells = depth / 1048576f;
            int projection = ProjectionOffset + layer * SliceSize + 8;
            int elevation = round != null ? round.Elevation : target != null ? target.Elevation
                : CdWorldSprites.FuelElevation(data[point.Y * 1024 + point.X]);
            bool fixedFrame = drawExplosions || (round != null &&
                (!round.IsMissile || round.Frame > 0 || round.Kind == CdProjectileKind.EnemyShell));
            int eyeParity = fixedFrame ? camera.RawEye.GetValueOrDefault() & 1 : 0;
            if (motion && (target != null || round != null)) elevation = (int)Math.Round(visualElevation);
            else visualElevation = elevation;
            int heightIndex = (eye + ((elevation + 1 - eyeParity) >> 1)) & 255;
            int projectedRow = data[projection + heightIndex];
            if (projectedRow == 0 || projectedRow == 255) continue;
            int frameRow = (projectedRow + chaseSpritePitch.GetValueOrDefault()) & 255;
            bool mountsBehindBody = frameRow > 0x82;
            if (model.Turret && mountsBehindBody != turretBehindBody) continue;
            bool oppositeMount = pairedMount && (mountsBehindBody ? secondHokeMount : !secondHokeMount);
            bool mirrored = false;
            CdSpriteFrame sprite;
            if (round != null && round.IsMissile && round.Frame == 0 && round.Kind != CdProjectileKind.EnemyShell)
                sprite = model.DirectionalFrame(frameRow, unchecked((int)(camera.xRaw - round.X)),
                    unchecked((int)(camera.yRaw - round.Y)), round.Heading, out mirrored);
            else if (pairedMount)
                sprite = model.DirectionalFrame(frameRow, unchecked((int)(camera.xRaw - xRaw)),
                    unchecked((int)(camera.yRaw - yRaw)), target.HokeMountHeading(oppositeMount),
                    out mirrored, !oppositeMount && projectedRow <= 0x82 ? 0 : 4);
            else if (round == null && model.Headings != null)
                sprite = model.DirectionalFrame(frameRow, unchecked((int)(camera.xRaw - xRaw)),
                    unchecked((int)(camera.yRaw - yRaw)),
                    target == null ? model.Headings[placementIndex] : target.Heading, out mirrored,
                    sectorOffset: target != null && model.Turret ? target.TurretSpriteSectorOffset(frameRow) : 0);
            else if (round != null)
                sprite = model.Frames[Math.Min(round.UsesExplosionSprite && round.Frame > 0 ? round.Frame - 1 : round.Frame,
                    model.Frames.Length - 1)];
            else
                sprite = drawExplosions ? model.Frames[Math.Min(explosionFrame, model.Frames.Length - 1)]
                    : model.FrameForRow(frameRow);
            // Sprites write their anchor row directly, while terrain fills up to its height boundary.
            int logicalY = 213 - projectedRow - camera.nativePitch;
            if (rounds == null && target != null && target.CanBeTargeted && !group.Turret && !drawExplosions &&
                IsLockPointVisible(camera, rolls, visible, eye, column, projectedRow, depth))
            {
                int markerRow = (logicalY + 1 - unchecked((sbyte)rolls[column])) & 255;
                if (!motion) VisibleTargetDepths[target] = depth;
                if (track) NativeTargetAnchor = new Point(column, markerRow);
            }
            int occlusionLayer = fixedFrame ? layer : SpriteOcclusionLayer(depth, visible);
            int slot = round != null ? round.ObjectSlot : target != null ? target.ObjectSlot : 0;
            int rank = (round != null && round.Kind == CdProjectileKind.Blast) ? 255
                : (spriteObjectRanks == null ? 0 : spriteObjectRanks[slot]);
            long spritePriority = ((long)(0x40000000 - depth) << 8) | (uint)rank;
            int scaleIndex = 127 - Math.Min(127, (int)(0x8000000u / lateral[layer]));
            var scaled = model.ScaleFrame(sprite, scaleIndex);
            int spriteWidth = scaled == null ? sprite.Width : scaled.X.Length;
            int spriteHeight = scaled == null ? sprite.Height : scaled.Y.Length;
            int pivotX = scaled == null ? sprite.PivotX : scaled.PivotX;
            if (mirrored) pivotX = spriteWidth - 1 - pivotX;
            int sourcePivotY = unchecked((sbyte)sprite.PivotY);
            int pivotY = scaled == null ? sourcePivotY : scaled.PivotY;
            if (oppositeMount)
            {
                int shiftedPivot = unchecked((sbyte)(sourcePivotY - 8));
                pivotY = scaled == null ? shiftedPivot : model.ScaleVerticalPivot(scaleIndex, shiftedPivot);
            }
            if (scaled != null && (uint)(projectedRow - pivotY) > 255) continue;
            double scale = scaled != null ? 1.0 :
                Math.Min(2.0, (96.0 * 6 * (1 << 20)) / (Math.Tan(44 * Math.PI / 180) * model.Frames[0].Width * depth));
            double scaleX = scale * width / 192, scaleY = scale * height / 214;
            int logicalLeft = column - pivotX;
            if (scaled != null)
            {
                const int legacyColumnOffset = 33;
                int first = (column + legacyColumnOffset + (mirrored ? scaled.PivotX : -scaled.PivotX)) & 255;
                logicalLeft = first - legacyColumnOffset - (mirrored ? spriteWidth - 1 : 0);
            }
            double left = (column + 0.5) * width / 192 - pivotX * scaleX;
            int firstColumn = scaled == null ? (int)Math.Ceiling(left - 0.5) : ProjectionColumnStart(logicalLeft, width);
            int lastColumn = scaled == null ? (int)Math.Ceiling(left + spriteWidth * scaleX - 0.5)
                : ProjectionColumnStart(logicalLeft + spriteWidth, width);
            if (highResSprites && scaled != null && width > 192 && lastColumn > firstColumn)
            {
                float spanW = Math.Max(1f, lastColumn - firstColumn);
                float spriteLeft = firstColumn;
                float topRow = logicalY - (spriteHeight - 1 - pivotY);
                float spanRows = spriteHeight;
                float bankSlope = (unchecked((sbyte)rolls[191]) - unchecked((sbyte)rolls[0])) / 191f;
                if (motion)
                {
                    // Interpolate the CD projection between adjacent terrain slices.
                    // Keep the unrounded pivot shared by the sprite and its HUD marker.
                    int prev = Math.Max(0, layer - 1);
                    long interval = projectionDistances[layer] - projectionDistances[prev];
                    float t = interval <= 0 ? 1 : Math.Max(0, Math.Min(1,
                        ((long)depth * 8 - projectionDistances[prev]) / (float)interval));
                    float gradient = sliceSlopes[prev] + (sliceSlopes[layer] - sliceSlopes[prev]) * t;
                    float bias = sliceBiases[prev] + (sliceBiases[layer] - sliceBiases[prev]) * t;
                    float rise = visualElevation * 0.5f - (camera.ViewEye ?? camera.nativeEye.Value);
                    float row = 214 - bias - rise * gradient - (camera.ViewPitch ?? camera.nativePitch);
                    int dx = unchecked((int)(xRaw - camera.xRaw)) >> 1;
                    int dy = unchecked((int)(yRaw - camera.yRaw)) >> 1;
                    double side = ((long)dx * camera.cosine + (long)dy * camera.sine) / 4294967296.0;
                    float center = 95.5f + (float)(100 * side / depth);
                    bankSlope = camera.BankSlope ?? bankSlope;
                    float texel = Math.Min(2f, 25f / distanceCells);
                    float px = mirrored ? sprite.Width - 1 - sprite.PivotX : sprite.PivotX;
                    float py = oppositeMount ? unchecked((sbyte)(sourcePivotY - 8)) : sourcePivotY;
                    spriteLeft = (center - (px + 0.5f) * texel) * width / 192f;
                    spanW = Math.Max(1, sprite.Width * texel * width / 192f);
                    spanRows = Math.Max(214f / height, sprite.Height * texel);
                    topRow = row - spanRows + py * texel;
                    firstColumn = (int)Math.Floor(spriteLeft + 0.5f);
                    lastColumn = (int)Math.Floor(spriteLeft + spanW + 0.5f);
                    if (track && !model.Turret && !drawExplosions && NativeTargetAnchor.HasValue)
                        SmoothTargetAnchor = new PointF(center, row - (center - 96) * bankSlope);
                }
                // Recover the sub-column displacement discarded by the original integer projection.
                // Preserve CD placement, scale, and occlusion decisions in the retro path.
                else if (smoothHighResSprites && !chaseSpritePitch.HasValue && round == null && !drawExplosions)
                {
                    int dx = unchecked((int)(xRaw - camera.xRaw)) >> 1;
                    int dy = unchecked((int)(yRaw - camera.yRaw)) >> 1;
                    int side = (int)(((long)dx * camera.cosine) >> 32) + (int)(((long)dy * camera.sine) >> 32);
                    float fraction = side / (float)(lateral[layer] >> 3) - (column - 95);
                    spriteLeft = (logicalLeft + fraction) * width / 192f;
                    spanW = spriteWidth * width / 192f;
                    firstColumn = (int)Math.Floor(spriteLeft + 0.5f);
                    lastColumn = (int)Math.Floor(spriteLeft + spanW + 0.5f);
                }
                int xStart = Math.Max(0, firstColumn), xEnd = Math.Min(width, lastColumn);
                int sw = sprite.Width, sh = sprite.Height, sOff = sprite.Offset;
                byte[] sPix = model.Pixels;
                int[] pal = palette;
                SpriteMip mip = null;
                float footprint = Math.Min(sw / spanW, sh * 214f / Math.Max(1f, spanRows * height));
                if (smoothHighResSprites && footprint >= 1.75f && round == null && !drawExplosions)
                {
                    mip = FilteredFrame(model, sprite, footprint);
                    sw = mip.W; sh = mip.H; sOff = 0;
                }
                for (int x = xStart; x < xEnd; x++)
                {
                    int projectedColumn = ProjectionColumn(x, width);
                    float logicalXF = (x + 0.5f) * 192f / width;
                    float rollF = chaseSpritePitch.HasValue ? 0f : (logicalXF - 96f) * bankSlope;
                    int roll = chaseSpritePitch.HasValue ? 0 : unchecked((sbyte)rolls[projectedColumn]);
                    float topF = (motion ? topRow - rollF : logicalY - rollF - (spriteHeight - 1 - pivotY)) * height / 214f;
                    float bottomF = topF + spanRows * height / 214f;
                    int firstRow = (int)Math.Floor(topF + 0.5f);
                    int lastRow = (int)Math.Floor(bottomF + 0.5f);
                    if (lastRow <= firstRow) continue;
                    float spanH = Math.Max(1f, bottomF - topF);
                    float u = (x + 0.5f - spriteLeft) / spanW;
                    if (mirrored) u = 1f - u;
                    int fxFp = (int)Math.Floor((u * sw - 0.5f) * 256f);
                    int x0 = fxFp >> 8, tx = fxFp & 255, invTx = 256 - tx;
                    int x1 = x0 + 1;
                    bool x0Valid = (uint)x0 < (uint)sw;
                    bool x1Valid = (uint)x1 < (uint)sw;
                    int colOff0 = sOff + x0 * sh;
                    int colOff1 = sOff + x1 * sh;

                    int yStart = Math.Max(0, firstRow), yEnd = Math.Min(height, lastRow);
                    byte silRow = spriteSilhouette[occlusionLayer * 192 + projectedColumn];
                    if (!smoothHighResSprites)
                    {
                        int sx = (int)Math.Floor(u * sw);
                        if (sx < 0) sx = 0; else if (sx >= sw) sx = sw - 1;
                        int colOff = sOff + sx * sh;
                        double fyStartN = (1.0 - (yStart + 0.5 - topF) / spanH) * sh * 65536.0;
                        double fyStepN = -(sh / (double)spanH) * 65536.0;
                        long fyAccN = (long)Math.Floor(fyStartN);
                        long fyIncN = (long)Math.Round(fyStepN);

                        for (int y = yStart, index = yStart * width + x; y < yEnd; y++, index += width, fyAccN += fyIncN)
                        {
                            int logicalRow = ProjectionRow(y, height);
                            int spriteRow = (213 - logicalRow - roll - camera.nativePitch) & 255;
                            if (spriteRow < silRow) continue;
                            if (spriteDepth[index] > spritePriority) continue;

                            int sy = (int)(fyAccN >> 16);
                            if ((uint)sy >= (uint)sh) continue;
                            int c = sPix[colOff + sy];
                            if (c == 0) continue;

                            pixels[index] = pal[c];
                            SpriteDistance[index] = distanceCells;
                            spritePixelsWritten = true;
                            if (y < spriteDirtyMinY) spriteDirtyMinY = y;
                            if (y > spriteDirtyMaxY) spriteDirtyMaxY = y;
                            spriteDepth[index] = spritePriority;
                            terrainDepth[index] = (byte)layer;
                            if (WaterVisible) waterPixels[index] = 0;
                            if (track)
                            {
                                minX = Math.Min(minX, x);
                                minY = Math.Min(minY, y);
                                maxX = Math.Max(maxX, x);
                                maxY = Math.Max(maxY, y);
                            }
                        }
                        continue;
                    }

                    // Compute fyFp = ((1 - (y + 0.5 - topF) / spanH) * sh - 0.5) * 256 linearly as y increases!
                    double fyStart = ((1.0 - (yStart + 0.5 - topF) / spanH) * sh - 0.5) * 65536.0;
                    double fyStep = -(sh / (double)spanH) * 65536.0;
                    long fyAcc = (long)Math.Floor(fyStart);
                    long fyInc = (long)Math.Round(fyStep);

                    for (int y = yStart, index = yStart * width + x; y < yEnd; y++, index += width, fyAcc += fyInc)
                    {
                        int logicalRow = ProjectionRow(y, height);
                        int spriteRow = (213 - logicalRow - roll - camera.nativePitch) & 255;
                        if (spriteRow < silRow) continue;
                        if (spriteDepth[index] > spritePriority) continue;

                        int fyFp = (int)(fyAcc >> 8);
                        int y0 = fyFp >> 8, ty = fyFp & 255, invTy = 256 - ty;
                        int y1 = y0 + 1;
                        bool y0Valid = (uint)y0 < (uint)sh;
                        bool y1Valid = (uint)y1 < (uint)sh;

                        int sumR = 0, sumG = 0, sumB = 0, sumA = 0;
                        int a, r, g, b;
                        if (mip != null)
                        {
                            if (x0Valid && y0Valid) AccumulateTexel(mip.Pixels[colOff0+y0], invTx*invTy, ref sumR, ref sumG, ref sumB, ref sumA);
                            if (x0Valid && y1Valid) AccumulateTexel(mip.Pixels[colOff0+y1], invTx*ty, ref sumR, ref sumG, ref sumB, ref sumA);
                            if (x1Valid && y0Valid) AccumulateTexel(mip.Pixels[colOff1+y0], tx*invTy, ref sumR, ref sumG, ref sumB, ref sumA);
                            if (x1Valid && y1Valid) AccumulateTexel(mip.Pixels[colOff1+y1], tx*ty, ref sumR, ref sumG, ref sumB, ref sumA);
                            a = (sumA + 32768) >> 16;
                            if (a == 0) continue;
                            r = (sumR + 32768) >> 16;
                            g = (sumG + 32768) >> 16;
                            b = (sumB + 32768) >> 16;
                        }
                        else
                        {
                            if (x0Valid)
                            {
                                if (y0Valid) { int c = sPix[colOff0 + y0]; if (c != 0) { int w = (invTx * invTy) >> 8; int p = pal[c]; sumR += ((p >> 16) & 255) * w; sumG += ((p >> 8) & 255) * w; sumB += (p & 255) * w; sumA += w; } }
                                if (y1Valid) { int c = sPix[colOff0 + y1]; if (c != 0) { int w = (invTx * ty) >> 8; int p = pal[c]; sumR += ((p >> 16) & 255) * w; sumG += ((p >> 8) & 255) * w; sumB += (p & 255) * w; sumA += w; } }
                            }
                            if (x1Valid)
                            {
                                if (y0Valid) { int c = sPix[colOff1 + y0]; if (c != 0) { int w = (tx * invTy) >> 8; int p = pal[c]; sumR += ((p >> 16) & 255) * w; sumG += ((p >> 8) & 255) * w; sumB += (p & 255) * w; sumA += w; } }
                                if (y1Valid) { int c = sPix[colOff1 + y1]; if (c != 0) { int w = (tx * ty) >> 8; int p = pal[c]; sumR += ((p >> 16) & 255) * w; sumG += ((p >> 8) & 255) * w; sumB += (p & 255) * w; sumA += w; } }
                            }
                            if (sumA < 46) continue;
                            a = sumA >= 176 ? 255 : (sumA - 46) * 255 / 130;
                            r = (sumR * a) / (sumA * 255);
                            g = (sumG * a) / (sumA * 255);
                            b = (sumB * a) / (sumA * 255);
                        }
                        int sampled = unchecked((int)(((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b));
                        pixels[index] = BlendPremulOver(sampled, a, pixels[index]);
                        SpriteDistance[index] += (distanceCells - SpriteDistance[index]) * (a / 255f);
                        spritePixelsWritten = true;
                        if (y < spriteDirtyMinY) spriteDirtyMinY = y;
                        if (y > spriteDirtyMaxY) spriteDirtyMaxY = y;
                        if (a >= 128)
                        {
                            spriteDepth[index] = spritePriority;
                            terrainDepth[index] = (byte)layer;
                            if (WaterVisible) waterPixels[index] = 0;
                        }
                        if (track && a >= 128)
                        {
                            minX = Math.Min(minX, x);
                            minY = Math.Min(minY, y);
                            maxX = Math.Max(maxX, x);
                            maxY = Math.Max(maxY, y);
                        }
                    }
                }
            }
            else
            for (int x = Math.Max(0, firstColumn); x < Math.Min(width, lastColumn); x++)
            {
                int projectedColumn = ProjectionColumn(x, width);
                int localX = scaled == null ? (int)((x + 0.5 - left) / scaleX) : projectedColumn - logicalLeft;
                if (mirrored) localX = spriteWidth - 1 - localX;
                int sx = scaled == null ? localX : scaled.X[localX];
                int roll = chaseSpritePitch.HasValue ? 0 : unchecked((sbyte)rolls[projectedColumn]);
                int logicalTop = logicalY - roll - (spriteHeight - 1 - pivotY);
                double top = (logicalY - roll) * height / 214.0 - (spriteHeight - 1 - pivotY) * scaleY;
                int firstRow = scaled == null ? (int)Math.Ceiling(top - 0.5) : ProjectionRowStart(logicalTop, height);
                int lastRow = scaled == null ? (int)Math.Ceiling(top + spriteHeight * scaleY - 0.5)
                    : ProjectionRowStart(logicalTop + spriteHeight, height);
                for (int y = Math.Max(0, firstRow); y < Math.Min(height, lastRow); y++)
                {
                    int logicalRow = ProjectionRow(y, height);
                    int sampleRow = scaled == null ? (int)((y + 0.5 - top) / scaleY) : logicalRow - logicalTop;
                    int localY = spriteHeight - 1 - sampleRow;
                    int sy = scaled == null ? localY : scaled.Y[localY];
                    int color = model.Pixels[sprite.Offset + sx * sprite.Height + sy];
                    if (color == 0) continue;
                    int index = y * width + x;
                    int spriteRow = (213 - logicalRow - roll - camera.nativePitch) & 255;
                    if (spriteRow < spriteSilhouette[occlusionLayer * 192 + projectedColumn] ||
                        spriteDepth[index] > spritePriority) continue;
                    if (SpriteDistance != null) SpriteDistance[index] = distanceCells;
                    if (cpuSpriteHaze && layer > visible - (visible >> 2))
                    {
                        int shade = color + (layer > visible - (visible >> 3) ? 256 : 0);
                        pixels[index] = nativeFog != null ? nativeFog[shade] : palette[data[fogOffset + shade]];
                    }
                    else pixels[index] = palette[color];
                    spritePixelsWritten = true;
                    if (y < spriteDirtyMinY) spriteDirtyMinY = y;
                    if (y > spriteDirtyMaxY) spriteDirtyMaxY = y;
                    spriteDepth[index] = spritePriority;
                    terrainDepth[index] = (byte)layer;
                    if (WaterVisible) waterPixels[index] = 0;
                    if (track)
                    {
                        minX = Math.Min(minX, x);
                        minY = Math.Min(minY, y);
                        maxX = Math.Max(maxX, x);
                        maxY = Math.Max(maxY, y);
                    }
                }
            }
            if (track && maxX >= minX)
            {
                var bounds = Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
                TargetBounds = TargetBounds.IsEmpty ? bounds : Rectangle.Union(TargetBounds, bounds);
            }
        }
    }

    private int SpriteOcclusionLayer(int depth, int visible)
    {
        return Math.Min(visible - 1, FindLayer(depth >= 0x500000 ? depth - 0x500000 : depth, visible));
    }

    private int SpriteTerrainRow(int layer, int column, int eye)
    {
        // The DOS silhouette is one logical terrain sample right of the sprite projection.
        int lateralStep = column + 1 - 95;
        var slice = steps[layer];
        uint x = unchecked(slice.X + (uint)(slice.Dx * lateralStep)) >> 22;
        uint y = unchecked(slice.Y + (uint)(slice.Dy * lateralStep)) >> 22;
        int heightIndex = (eye + data[(int)(y * 1024 + x)]) & 255;
        return data[ProjectionOffset + layer * SliceSize + 8 + heightIndex];
    }

    private void PrepareSpriteSilhouette(int visible, int eye)
    {
        if (spriteSilhouette == null || spriteSilhouette.Length < visible * 192)
            spriteSilhouette = new byte[visible * 192];
        for (int layer = 0; layer < visible; layer++)
        for (int column = 0; column < 192; column++)
        {
            int row = SpriteTerrainRow(layer, column, eye);
            int index = layer * 192 + column;
            spriteSilhouette[index] = (byte)(layer == 0 ? row : Math.Max(row, spriteSilhouette[index - 192]));
        }
    }

    private bool TargetClearsTerrain(int column, int projectedRow, int depth, int visible, int eye)
    {
        int lastLayer = SpriteOcclusionLayer(depth, visible);
        for (int i = 0; i <= lastLayer; i++)
            if (SpriteTerrainRow(i, column, eye) > projectedRow) return false;
        return true;
    }
    internal void UpdateTargetVisibility(Camera camera, CdGroundTarget[] targets)
    {
        VisibleTargetDepths.Clear();
        int visible = PrepareSlices(camera, 100);
        int eye = 128 - camera.nativeEye.Value;
        byte[] rolls = Convert.FromBase64String(camera.rolls);
        foreach (var target in targets)
        {
            if (!target.TargetSlotLockable || !target.CanBeTargeted) continue;
            RecordVisibility(camera, rolls, visible, eye, target);
        }
    }

    private void RecordVisibility(Camera camera, byte[] rolls, int visible, int eye, CdGroundTarget target)
    {
        int depth, layer, column;
        if (!TryProjectObject(camera, target.X, target.Y, visible, out depth, out layer, out column)) return;
        int heightIndex = (eye + ((target.Elevation + 1) >> 1)) & 255;
        int row = data[ProjectionOffset + layer * SliceSize + 8 + heightIndex];
        if (IsLockPointVisible(camera, rolls, visible, eye, column, row, depth))
            VisibleTargetDepths[target] = depth;
    }

    internal void UpdateTurretVisibility(Camera camera, CdGroundTarget[] targets)
    {
        UpdateTargetVisibility(camera, targets);
        foreach (var target in targets)
            target.VisibleToTargeting = target.TracksPlayerWithTurret && VisibleTargetDepths.ContainsKey(target);
    }

    private bool TryProjectObject(Camera camera, uint x, uint y, int visible, out int depth, out int layer, out int column)
    {
        int dx = unchecked((int)(x - camera.xRaw)) >> 1;
        int dy = unchecked((int)(y - camera.yRaw)) >> 1;
        depth = ProjectObjectDepth(camera, x, y);
        layer = depth > 0 ? FindLayer(depth, visible) : visible;
        column = 0;
        if (layer >= visible || lateral[layer] < 8) return false;
        int side = (int)(((long)dx * camera.cosine) >> 32) + (int)(((long)dy * camera.sine) >> 32);
        column = 95 + side / (int)(lateral[layer] >> 3);
        return true;
    }

    internal static int ProjectObjectDepth(Camera camera, uint x, uint y)
    {
        int dx = unchecked((int)(x - camera.xRaw)) >> 1;
        int dy = unchecked((int)(y - camera.yRaw)) >> 1;
        return (int)(((long)dx * camera.sine) >> 32) - (int)(((long)dy * camera.cosine) >> 32);
    }

    private bool IsLockPointVisible(Camera camera, byte[] rolls, int visible, int eye, int column, int row, int depth)
    {
        if (depth > 0x3fffffff || column < 17 || column > 173 || row <= 0 || row >= 255) return false;
        int markerRow = (214 - row - camera.nativePitch - unchecked((sbyte)rolls[column])) & 255;
        return markerRow < 200 && TargetClearsTerrain(column, row, depth, visible, eye);
    }

    internal static int ProjectionColumn(int x, int width)
    {
        // Use the pixel center, as the terrain ray and panorama samplers do.
        return (2 * x + 1) * 96 / width;
    }

    internal static int ProjectionColumnStart(int column, int width)
    {
        // Invert pixel-center sampling to get the first pixel assigned to this column.
        return (column * width + 95) / 192;
    }

    internal static int ProjectionRowStart(int row, int height)
    {
        return (row * height + 107) / 214;
    }

    internal static int ProjectionRow(int y, int height)
    {
        // Invert the rounded row boundaries used by terrain and CD-scaled sprites.
        return (214 * y + 106) / height;
    }
}

internal sealed class HudSheet : IDisposable
{
    private readonly Bitmap[] sprites = new Bitmap[34];
    private readonly Point[] pivots = new Point[34];
    private readonly Bitmap[] reticles = new Bitmap[2];
    private readonly Bitmap targetMarker;
    private readonly Point targetMarkerPivot;
    private readonly Bitmap[] weaponIcons = new Bitmap[6];
    private readonly Bitmap[] selectorSprites = new Bitmap[24];
    private static readonly int[] DisplayFrames = { 3, 37, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57 };
    private readonly Bitmap[] displaySprites = new Bitmap[DisplayFrames.Length];
    private readonly Point[] displayPivots = new Point[DisplayFrames.Length];
    private readonly int[] horizonColumnColors;
    private readonly SolidBrush horizonBrush = new SolidBrush(Color.Lime);

    public HudSheet(byte[] sheet, int[] palette, byte[] controls = null, int[] controlPalette = null)
    {
        if (sheet.Length < 272 || sheet[0] != 'S' || sheet[1] != 'G' || sheet[2] != 33)
            throw new InvalidDataException("The HUD sprite sheet header is invalid.");
        for (int i = 1; i < sprites.Length; i++)
        {
            int entry = i * 8;
            int width = sheet[entry], height = sheet[entry + 1];
            int offset = BitConverter.ToInt32(sheet, entry + 4);
            if (width == 0 || height == 0 || offset < 272 || (long)offset + width * height > sheet.Length)
                throw new InvalidDataException("A HUD sprite is out of bounds.");
        }
        for (int i = 1; i < sprites.Length; i++)
        {
            int entry = i * 8;
            int width = sheet[entry], height = sheet[entry + 1];
            int offset = BitConverter.ToInt32(sheet, entry + 4);
            var sprite = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            pivots[i] = new Point(unchecked((sbyte)sheet[entry + 2]), unchecked((sbyte)sheet[entry + 3]));
            for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
            {
                int index = sheet[offset + x * height + y];
                if (index != 0) sprite.SetPixel(x, height - 1 - y, Color.FromArgb(palette[index]));
            }
            sprites[i] = sprite;
        }
        if (sprites[5] != null && sprites[5].Height == 1)
        {
            horizonColumnColors = new int[sprites[5].Width];
            for (int x = 0; x < horizonColumnColors.Length; x++)
                horizonColumnColors[x] = sprites[5].GetPixel(x, 0).ToArgb();
        }
        byte[] planar = controls ?? sheet;
        int group = controls == null ? BitConverter.ToInt32(sheet, 4) : 0;
        if (group < (controls == null ? 272 : 0) || group > planar.Length - 24 ||
            planar[group] != 'S' || planar[group + 1] != 'G') return;
        for (int frame = 1; frame <= 2; frame++)
            reticles[frame - 1] = ReadPlanar(planar, controlPalette ?? palette, group, frame, 20, 19);
        const int markerEntry = 4 * 8;
        if (planar[group + 2] >= 4 && group <= planar.Length - markerEntry - 8)
        {
            int entry = group + markerEntry;
            int width = planar[entry], height = planar[entry + 1];
            if (width != 0 && (width & 3) == 0 && height != 0)
            {
                targetMarker = ReadPlanar(planar, controlPalette ?? palette, group, 4, width, height);
                targetMarkerPivot = new Point(unchecked((sbyte)planar[entry + 2]), unchecked((sbyte)planar[entry + 3]));
            }
        }
        for (int weapon = 0; weapon < weaponIcons.Length; weapon++)
            weaponIcons[weapon] = ReadPlanar(planar, controlPalette ?? palette, group, weapon + 7, 36, 18);
        if (controls == null || planar[group + 2] < 48) return;
        for (int i = 0; i < selectorSprites.Length; i++)
            selectorSprites[i] = ReadPlanar(planar, controlPalette ?? palette, group, 13 + i, 24, 8, false);
        for (int i = 0; i < DisplayFrames.Length; i++)
        {
            int frame = DisplayFrames[i];
            int entry = group + frame * 8;
            if (frame > planar[group + 2] || entry > planar.Length - 8) break;
            int width = planar[entry], height = planar[entry + 1];
            if (width == 0 || height == 0) continue;
            displaySprites[i] = ReadPlanar(planar, controlPalette ?? palette, group, frame, width, height,
                frame == 3 || (frame >= 43 && frame <= 48));
            displayPivots[i] = new Point(unchecked((sbyte)planar[entry + 2]), unchecked((sbyte)planar[entry + 3]));
        }
    }

    internal void DrawDisplaySelector(Graphics graphics, int selection, bool right, int x, int y, int rowSpacing = 112)
    {
        int first = right ? 12 : 0;
        for (int mode = 0; mode < 6; mode++)
        {
            var sprite = selectorSprites[first + mode * 2 + (selection == mode ? 1 : 0)];
            if (sprite == null) continue;
            graphics.DrawImage(sprite, new Rectangle(x + (mode % 3) * 56, y + (mode / 3) * rowSpacing, 48, 16));
        }
    }

    public void DrawDamage(Graphics graphics, int failedSystems, int x, int y)
    {
        DrawDisplayFrame(graphics, 42, x, y);
        for (int i = 0; i < 6; i++)
            if ((failedSystems & (1 << i)) != 0) DrawDisplayFrame(graphics, 43 + i, x, y);
    }

    internal bool HasDisplayFrame(int frame)
    {
        int i = Array.IndexOf(DisplayFrames, frame);
        return i >= 0 && displaySprites[i] != null;
    }

    internal void DrawDisplayFrame(Graphics graphics, int frame, int x, int y)
    {
        const int scale = 2;
        int i = Array.IndexOf(DisplayFrames, frame);
        if (i < 0 || displaySprites[i] == null) return;
        var sprite = displaySprites[i];
        var pivot = displayPivots[i];
        graphics.DrawImage(sprite, new Rectangle(x - pivot.X * scale,
            y + (pivot.Y + 1 - sprite.Height) * scale, sprite.Width * scale, sprite.Height * scale));
    }

    private static Bitmap ReadPlanar(byte[] sheet, int[] palette, int group, int frame, int width, int height,
        bool transparent = true)
    {
        int entry = group + frame * 8;
        if (entry > sheet.Length - 8 || sheet[entry] != width || sheet[entry + 1] != height) return null;
        int offset = BitConverter.ToInt32(sheet, entry + 4);
        if (offset < (frame + 1) * 8 || (long)group + offset + width * height > sheet.Length) return null;
        var bitmap = new Bitmap(width, height, transparent ? PixelFormat.Format32bppPArgb : PixelFormat.Format32bppRgb);
        int source = group + offset;
        for (int row = height - 1; row >= 0; row--)
        for (int plane = 0; plane < 4; plane++)
        for (int x = plane; x < width; x += 4)
        {
            int index = sheet[source++];
            if (index != 0 || !transparent) bitmap.SetPixel(x, row, Color.FromArgb(palette[index]));
        }
        return bitmap;
    }

    public void Weapon(Graphics graphics, int weapon, int x, int y)
    {
        if (weapon < 0 || weapon >= weaponIcons.Length || weaponIcons[weapon] == null) return;
        graphics.DrawImage(weaponIcons[weapon], new Rectangle(x, y, 72, 36));
    }

    public void Blit(Graphics graphics, int id, int x, int y, int scale, int start = 0, int columns = 0, int height = 0)
    {
        var sprite = sprites[id];
        int width = columns == 0 ? sprite.Width : columns;
        graphics.DrawImage(sprite, new Rectangle(x, y, width * scale, height == 0 ? sprite.Height * scale : height),
            start, 0, width, sprite.Height, GraphicsUnit.Pixel);
    }

    public bool Aim(Graphics graphics, int frame, int x, int y, int scale)
    {
        var bitmap = reticles[frame == 2 ? 1 : 0];
        if (bitmap == null) return false;
        graphics.DrawImage(bitmap, new Rectangle(x - 8 * scale, y - 9 * scale, 20 * scale, 19 * scale));
        return true;
    }

    internal void DrawSmoothTargetMarker(D3d11Presenter presenter, Rectangle view, PointF anchor, int shake)
    {
        if (targetMarker == null) return;
        // The 12x9 VGA frame has three transparent columns after its 9x9 graphic.
        float sx = view.Width / 320f, sy = view.Height / 240f;
        int pan = shake - ((shake & 1) != 0 ? 4 : 0);
        float x = view.Left + anchor.X * view.Width / 192f - (targetMarkerPivot.X + 0.5f) * sx;
        float y = view.Top + anchor.Y * view.Height / 214f - (targetMarkerPivot.Y + 0.5f) * sy;
        presenter.DrawMarker(targetMarker, new RectangleF(x - (float)Math.Round(pan * sx),
            y - (float)Math.Round(shake * sy), targetMarker.Width * sx, targetMarker.Height * sy));
    }

    internal bool DrawNativeTargetMarker(Graphics graphics, Point anchor)
    {
        if (targetMarker == null) return false;
        const int scale = 2, inset = 4;
        int x = ((2 * anchor.X + 1) * 160 / 192 + inset - targetMarkerPivot.X) & ~3;
        int y = anchor.Y * 240 / 214 + targetMarkerPivot.Y + 1 - targetMarker.Height;
        graphics.DrawImage(targetMarker, new Rectangle((x - inset) * scale,
            y * scale, targetMarker.Width * scale, targetMarker.Height * scale));
        return true;
    }

    private static readonly string[] FpsLabelRows = {
        "###.###.###..",
        "#...#.#.#...#",
        "##..###.###..",
        "#...#.....#.#",
        "#...#...###.."
    };
    private Bitmap fpsLabelBitmap;

    private Bitmap EnsureFpsLabelBitmap()
    {
        if (fpsLabelBitmap != null) return fpsLabelBitmap;
        Color ink = Color.FromArgb(61, 255, 61);
        if (sprites.Length > 21 && sprites[21] != null)
        {
            Bitmap speedSprite = sprites[21];
            bool found = false;
            for (int sy = 0; sy < speedSprite.Height && !found; sy++)
            for (int sx = 0; sx < speedSprite.Width && !found; sx++)
            {
                Color c = speedSprite.GetPixel(sx, sy);
                if (c.A > 0) { ink = Color.FromArgb(255, c.R, c.G, c.B); found = true; }
            }
        }
        int w = FpsLabelRows[0].Length, h = FpsLabelRows.Length;
        fpsLabelBitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        for (int row = 0; row < h; row++)
        for (int col = 0; col < w; col++)
            if (FpsLabelRows[row][col] == '#') fpsLabelBitmap.SetPixel(col, row, ink);
        return fpsLabelBitmap;
    }

    internal void DrawFps(Graphics graphics, int fps, int x, int y, int scale, bool bottomAligned)
    {
        var label = EnsureFpsLabelBitmap();
        int topY = bottomAligned ? y - (label.Height - 1) * scale : y;
        graphics.DrawImage(label, new Rectangle(x, topY, label.Width * scale, label.Height * scale),
            0, 0, label.Width, label.Height, GraphicsUnit.Pixel);
        int digitsX = x + (label.Width + 1) * scale;
        int clamped = Math.Max(0, Math.Min(9999, fps));
        string text = clamped >= 1000 ? clamped.ToString("0000") : clamped.ToString("000");
        foreach (char digit in text)
        {
            if (bottomAligned) Plot(graphics, 22 + digit - '0', digitsX, y, scale);
            else Blit(graphics, 22 + digit - '0', digitsX, y, scale);
            digitsX += 4 * scale;
        }
    }

    public void Number(Graphics graphics, int value, int x, int y, int scale)
    {
        string text = Math.Min(999, Math.Max(0, value)).ToString("000");
        foreach (char digit in text)
        {
            Blit(graphics, 22 + digit - '0', x, y, scale);
            x += 4 * scale;
        }
    }

    public void StoreNumber(Graphics graphics, uint value, int digits, int x, int y, int scale)
    {
        uint limit = digits == 2 ? 100u : 10000u;
        string text = (value % limit).ToString(digits == 2 ? "00" : "0000");
        foreach (char digit in text)
        {
            Blit(graphics, 10 + digit - '0', x, y, scale);
            x += 5 * scale;
        }
    }

    public void Plot(Graphics graphics, int id, int x, int y, int scale)
    {
        Point pivot = pivots[id];
        Blit(graphics, id, x - pivot.X * scale,
            y + (pivot.Y - sprites[id].Height + 1) * scale, scale);
    }

    internal void DrawMountedCompass(Graphics graphics, uint heading)
    {
        const int scale = 2, inset = 4, y = 5;
        Plot(graphics, 2, (164 - inset) * scale, y * scale, scale);
        var tape = sprites[1];
        var pivot = pivots[1];
        // The original starts at VGA byte column 0x21 on plane zero.
        int left = (0x21 * 4 - pivot.X * 4 - inset) * scale;
        int top = (y + pivot.Y + 1 - tape.Height) * scale;
        Blit(graphics, 1, left, top, scale, (int)(heading >> 25), 64);
    }

    internal void DrawMountedHorizon(Graphics graphics, byte[] offsets)
    {
        const int scale = 2, inset = 4;
        var sprite = sprites[5];
        var pivot = pivots[5];
        if (horizonColumnColors != null)
        {
            int baseX = 165 - pivot.X;
            int baseY = unchecked((byte)(90 + pivot.Y));
            int runStart = -1, runY = 0, runColor = 0;
            for (int column = 0; column <= horizonColumnColors.Length; column++)
            {
                int color = column < horizonColumnColors.Length ? horizonColumnColors[column] : 0;
                int x = baseX + column;
                int y = color != 0 ? baseY - unchecked((sbyte)offsets[(x >> 1) - 61]) : 0;
                if (runStart >= 0 && (color != runColor || y != runY))
                {
                    if (horizonBrush.Color.ToArgb() != runColor) horizonBrush.Color = Color.FromArgb(runColor);
                    graphics.FillRectangle(horizonBrush, (baseX + runStart - inset) * scale, runY * scale,
                        (column - runStart) * scale, scale);
                    runStart = -1;
                }
                if (color != 0 && runStart < 0) { runStart = column; runY = y; runColor = color; }
            }
            return;
        }
        for (int column = 0; column < sprite.Width; column++)
        {
            int x = 165 - pivot.X + column;
            // The source table begins at screen column 122 and has one entry per pair of pixels.
            int row = unchecked((sbyte)offsets[(x >> 1) - 61]);
            int y = unchecked((byte)(90 + pivot.Y)) - row + 1 - sprite.Height;
            Blit(graphics, 5, (x - inset) * scale, y * scale, scale, column, 1);
        }
    }

    public void Dispose()
    {
        foreach (var sprite in sprites)
            if (sprite != null) sprite.Dispose();
        foreach (var reticle in reticles)
            if (reticle != null) reticle.Dispose();
        if (fpsLabelBitmap != null) fpsLabelBitmap.Dispose();
        if (targetMarker != null) targetMarker.Dispose();
        foreach (var icon in weaponIcons)
            if (icon != null) icon.Dispose();
        foreach (var selector in selectorSprites)
            if (selector != null) selector.Dispose();
        foreach (var sprite in displaySprites)
            if (sprite != null) sprite.Dispose();
        horizonBrush.Dispose();
    }
}

internal sealed class CdCockpitHud : IDisposable
{
    private readonly SolidBrush ink = new SolidBrush(Color.Lime);

    internal void DrawMountedFlightSymbology(Graphics graphics, Camera camera, HudSheet symbols, Color color,
        bool showHorizon = true, bool showInstruments = true)
    {
        const int scale = 2, inset = 4, originX = 165, originY = 90;
        int targetX = originX + camera.flightX;
        int targetY = unchecked((byte)(originY + camera.flightY));
        if (showHorizon)
        {
            var offsets = Convert.FromBase64String(camera.horizonRows ?? "");
            if (offsets.Length == 44) symbols.DrawMountedHorizon(graphics, offsets);
        }
        if (!showInstruments) return;
        symbols.Plot(graphics, 33, (targetX - inset) * scale, targetY * scale, scale);

        int x = originX, y = originY;
        int dx = Math.Abs(targetX - x), dy = Math.Abs(targetY - y);
        int stepX = Math.Sign(targetX - x), stepY = Math.Sign(targetY - y);
        bool horizontal = dx >= dy;
        int major = Math.Max(dx, dy), minor = Math.Min(dx, dy);
        // Match the DOS routine's byte-sized fractional step and half-pixel starting error.
        int increment = (int)(((65536L * minor / (major + 1)) + 256) >> 8) & 255;
        int error = 128;
        ink.Color = color;
        for (int i = 0; i <= major; i++)
        {
            graphics.FillRectangle(ink, (x - inset) * scale, y * scale, scale, scale);
            error += increment;
            if (horizontal || error >= 256) x += stepX;
            if (!horizontal || error >= 256) y += stepY;
            error &= 255;
        }
        symbols.Aim(graphics, camera.reticleFrame, (164 - inset) * scale, originY * scale, scale);
    }

    internal void DrawMountedReadouts(Graphics graphics, Camera camera, HudSheet symbols, Color color, int? fps = null, bool minimal = false)
    {
        const int scale = 2, inset = 4;
        int speedX = (minimal ? 31 : 66 - inset) * scale, speedY = (minimal ? 11 : 136) * scale;
        int radarX = ((minimal ? 242 : 288) - inset) * scale;
        const int radarY = 120 * scale, trendY = 88 * scale;
        int trendX = radarX + 8 * scale;
        symbols.Plot(graphics, 21, speedX, speedY, scale);
        DrawMountedNumber(graphics, symbols, camera.speed, speedX, speedY);
        if (fps.HasValue)
            symbols.DrawFps(graphics, fps.Value, minimal ? 282 * scale : (82 - inset) * scale, speedY, scale, bottomAligned: true);

        int altitudeRows = Math.Max(1, Math.Min(65, camera.altitudeFill));
        symbols.Plot(graphics, 4, radarX, radarY, scale);
        ink.Color = color;
        graphics.FillRectangle(ink, radarX, radarY - (altitudeRows - 1) * scale, 2 * scale, altitudeRows * scale);
        int trend = camera.verticalTrend;
        if (trend > 0)
        {
            int length = Math.Min(32, trend + 1) * scale;
            graphics.FillRectangle(ink, trendX, trendY - length, 2 * scale, length);
        }
        else if (trend < 0)
        {
            int length = (Math.Min(32, ~trend) + 1) * scale;
            graphics.FillRectangle(ink, trendX, trendY, 2 * scale, length);
        }
        DrawMountedNumber(graphics, symbols, camera.altitude, radarX - 16 * scale, (123 - altitudeRows) * scale);
    }

    private static void DrawMountedNumber(Graphics graphics, HudSheet symbols, int value, int x, int y)
    {
        value = Math.Max(0, Math.Min(999, value));
        symbols.Plot(graphics, 22 + value / 100, x, y, 2);
        symbols.Plot(graphics, 22 + value / 10 % 10, x + 8, y, 2);
        symbols.Plot(graphics, 22 + value % 10, x + 16, y, 2);
    }

    internal void DrawCameraRange(Graphics graphics, HudSheet symbols, int x, int y, int distance)
    {
        // The target-camera range uses DOS anchor (117, 215) in the display at (72, 174).
        int anchorX = x + 45 * 2, anchorY = y + 41 * 2;
        symbols.Plot(graphics, 32, anchorX, anchorY, 2);
        uint value = unchecked((uint)distance);
        int hundreds = unchecked((byte)(value / 100));
        symbols.Plot(graphics, 22 + (int)(value % 10), anchorX + 16, anchorY, 2);
        symbols.Plot(graphics, 22 + (int)(value / 10 % 10), anchorX + 8, anchorY, 2);
        if (hundreds <= 9) symbols.Plot(graphics, 22 + hundreds, anchorX, anchorY, 2);
    }

    internal void DrawTacticalMap(Graphics g, HudSheet symbols, TacticalBlip[] blips, int mapX = Terrain.Width / 2,
        int mapY = Terrain.Height - 42)
    {
        const int scale = 2;
        if (symbols.HasDisplayFrame(3)) symbols.DrawDisplayFrame(g, 3, mapX, mapY);
        else symbols.Plot(g, 3, mapX, mapY, scale);
        foreach (var blip in blips)
        {
            if (blip.kind < 1 || blip.kind > 33) continue;
            int x = mapX + blip.x * scale, y = mapY + blip.y * scale;
            symbols.Plot(g, blip.kind, x, y, scale);
            if (blip.highlight) symbols.Plot(g, 20, x, y, scale);
        }
    }

    public void Dispose() { ink.Dispose(); }
}

