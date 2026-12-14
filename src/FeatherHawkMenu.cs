using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class ComancheMenuWindow : Form
{
    internal enum MenuScreen
    {
        SplashLogo,
        SplashTitle,
        SelectPilot,
        MainMenu,
        PilotStats,
        SelectCampaign,
        SelectMission,
        MissionBriefing,
        SelectDemo,
        Options,
        Overview,
        Credits,
        Gallery,
        LoadingMission
    }

    private sealed class HitItem
    {
        internal Rectangle Bounds320;
        internal int Index;
    }

    private readonly string disc;
    private readonly NativeCatalog[] catalogs;
    private readonly CdAssetResolver assets;
    private readonly CdDebriefText font;
    private readonly List<NativePilotProgress> pilots;
    private readonly NativePilotLog pilotLog;
    private readonly ModernEngineSettings settings = new ModernEngineSettings();
    private readonly ComancheConfig config;
    private bool startFullscreenFromConfig;

    internal string PendingReloadCdPath { get; private set; }

    // Decoded 320x240 original CD backgrounds
    private readonly CdImage bgLogo, bgTitle, bgRah66, bgMission, bgHanger, bgCredits;
    private Bitmap renderedFrame;
    private Bitmap prescaledFrame;
    private bool frameDirty = true;

    private MenuScreen screen = MenuScreen.SplashLogo;
    private int selectedPilot;
    private int selectedMain;
    private int selectedCampaign;
    private int selectedMission;
    private int selectedBriefing; // 0 = accept, 1 = reject
    private int selectedDemo;
    private int selectedOption;
    private int briefingScroll;
    private string statusBanner;
    private double statusBannerUntil;

    // Inline new-pilot entry state (matching DOS DEL prompt)
    private bool editingNewPilot;
    private string newPilotDraft = "";
    private int newPilotSlot = -1;

    private readonly List<HitItem> hitItems = new List<HitItem>();
    private Rectangle drawDistanceSliderRect, inertiaSliderRect;
    private bool draggingInertia;
    private readonly List<Rectangle> panelRects = new List<Rectangle>();
    private readonly Stopwatch clock = new Stopwatch();
    private readonly Timer animTimer = new Timer { Interval = 15 };
    private double splashStart;

    // Menu music (MeltySynth SF2 / Retro OPL3 FM via ModernAudioEngine, or Classic Windows MIDI fallback)
    private CdMidiPlayback menuMusic;
    private string activeMusicAsset;
    private MusicSynthMode activeMusicMode;

    // Embedded continuous flight host
    private DirectFlightWindow activeFlight;
    private uint tacticalRange = CdTacticalMap.DefaultRange;

    // Fullscreen toggle state (persists seamlessly across Menu <-> Flight!)
    private bool isFullscreen;
    private FormBorderStyle prevBorder;
    private FormWindowState prevWindowState;
    private Rectangle prevBounds;

    private static readonly string[] MainMenuItems = {
        "|wBegin Mission",
        "|gYour Stats",
        "|gChoose Another Pilot",
        "|gRAH-66 Overview",
        "|gDemo",
        "|gModern Engine Options",
        "|gBonus Gallery",
        "|gCredits",
        "|bExit"
    };

    private static readonly string[] DemoTitles = {
        "1. Oil Tank Holiday",
        "2. DUI Enforcement",
        "3. Flying Werewolves",
        "4. Wing Leader"
    };

    internal MenuScreen CurrentScreen { get { return screen; } }
    internal bool IsFlightActive { get { return activeFlight != null; } }
    internal ModernEngineSettings Settings { get { return settings; } }

    internal ComancheMenuWindow(string disc, NativeCatalog[] catalogs, bool skipSplash = false, ComancheConfig config = null)
    {
        this.disc = disc;
        this.catalogs = catalogs;
        this.config = config;
        assets = new CdAssetResolver(disc);
        font = CdDebriefText.Read(assets.Find("COMANCHE.EXE"));

        // Seed initial options from COMANCHE.MNU when available, keeping Modern GPU defaults on.
        var cdOpts = assets.ReadFlightOptions();
        settings.Clouds = cdOpts.Clouds;
        settings.Haze = cdOpts.Haze;
        settings.WaterReflections = cdOpts.WaterReflections;
        settings.AltitudeStabilizer = cdOpts.AltitudeStabilizer;
        settings.AlternateKeyboard = cdOpts.AlternateKeyboard;
        settings.MixRotorWithCyclic = cdOpts.MixRotor;
        settings.StealthMode = cdOpts.StealthMode;
        if (config != null)
            config.ApplyTo(settings, out startFullscreenFromConfig);

        pilots = LoadPilots();
        pilotLog = NativePilotLog.ForDisc(disc);
        try { pilotLog.Replay(pilots.ToArray(), catalogs); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        bgLogo = LoadMenuBg("BACK.DTA", false);
        bgTitle = LoadMenuBg("TPIC.DTA", true);
        bgRah66 = LoadMenuBg("RAH66.DTA", false);
        bgMission = LoadMenuBg("MISSION.DTA", false);
        bgHanger = LoadMenuBg("HANGER.DTA", false);
        bgCredits = LoadMenuBg("CREDIT1.DTA", false);

        Text = "FeatherHawk";
        ClientSize = new Size(1280, 720);
        MinimumSize = new Size(640, 400);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.Black;
        DoubleBuffered = true;
        KeyPreview = true;

        if (skipSplash) screen = MenuScreen.SelectPilot;

        animTimer.Tick += OnAnimTick;
        Shown += (s, e) =>
        {
            if (startFullscreenFromConfig && !isFullscreen) ToggleFullscreen();
            clock.Start();
            splashStart = clock.Elapsed.TotalSeconds;
            UpdateMenuMusic();
            RebuildMenuFrame();
            animTimer.Start();
        };
    }

    private void SaveConfig()
    {
        if (config == null) return;
        config.CdPath = disc;
        config.CaptureFrom(settings, isFullscreen);
        config.Save();
    }

    private List<NativePilotProgress> LoadPilots()
    {
        var list = new List<NativePilotProgress>();
        string nam = assets.Find("COMANCHE.NAM");
        if (nam != null)
        {
            try { list.AddRange(NativePilotProgress.ReadDosSave(nam, catalogs)); }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (list.Count == 0)
            list.Add(new NativePilotProgress("Pilot 1", 0));
        return list;
    }

    private CdImage LoadMenuBg(string assetName, bool alignBottom)
    {
        string path = assets.Find(assetName);
        if (path == null) return CreateBlankImage();
        try
        {
            var raw = CdImage.ReadDta(path);
            return CropTo320x240(raw, alignBottom);
        }
        catch
        {
            return CreateBlankImage();
        }
    }

    private static CdImage CreateBlankImage()
    {
        var pal = new byte[768];
        for (int i = 0; i < 256; i++) { pal[i * 3] = pal[i * 3 + 1] = pal[i * 3 + 2] = (byte)(i >> 2); }
        return new CdImage(320, 240, new byte[320 * 240], pal);
    }

    private static CdImage CropTo320x240(CdImage src, bool alignBottom)
    {
        var pixels = new byte[320 * 240];
        int srcX0 = Math.Max(0, (src.Width - 320) / 2);
        int srcY0 = alignBottom ? Math.Max(0, src.Height - 240) : Math.Max(0, (src.Height - 240) / 2);
        int copyW = Math.Min(320, src.Width - srcX0);
        int copyH = Math.Min(240, src.Height - srcY0);
        int dstX0 = (320 - copyW) / 2;
        int dstY0 = (240 - copyH) / 2;
        for (int y = 0; y < copyH; y++)
            Buffer.BlockCopy(src.Pixels, (srcY0 + y) * src.Width + srcX0, pixels, (dstY0 + y) * 320 + dstX0, copyW);
        return new CdImage(320, 240, pixels, src.Palette);
    }

    private static CdImage CloneImage(CdImage src)
    {
        var px = new byte[src.Pixels.Length];
        Buffer.BlockCopy(src.Pixels, 0, px, 0, px.Length);
        return new CdImage(src.Width, src.Height, px, src.Palette);
    }

    private NativePilotProgress ActivePilot
    {
        get { return pilots[Math.Max(0, Math.Min(selectedPilot, pilots.Count - 1))]; }
    }

    private NativeCatalog ActiveCatalog
    {
        get { return catalogs[Math.Max(0, Math.Min(selectedCampaign, catalogs.Length - 1))]; }
    }

    private CdMission ActiveMission
    {
        get
        {
            var m = ActiveCatalog.Missions;
            return m[Math.Max(0, Math.Min(selectedMission, m.Length - 1))];
        }
    }

    private void OnAnimTick(object sender, EventArgs args)
    {
        if (activeFlight != null) return;
        double now = clock.Elapsed.TotalSeconds;
        if (menuMusic != null) menuMusic.Update(now);
        if (screen == MenuScreen.SplashLogo && now - splashStart >= 1.4)
        {
            GoToScreen(MenuScreen.SplashTitle);
            splashStart = now;
            return;
        }
        if (screen == MenuScreen.SplashTitle && now - splashStart >= 2.2)
        {
            GoToScreen(MenuScreen.SelectPilot);
            return;
        }
        if (statusBanner != null && now >= statusBannerUntil)
        {
            statusBanner = null;
            MarkDirty();
        }
        if (editingNewPilot) MarkDirty(); // blink cursor
    }

    private void UpdateMenuMusic()
    {
        if (activeFlight != null || !settings.Sound || !settings.Music)
        {
            StopMenuMusic();
            return;
        }
        string want = (screen == MenuScreen.SplashLogo || screen == MenuScreen.SplashTitle)
            ? "OPENMUS.MS3" : "MENUMUS2.MS3";
        if (activeMusicAsset == want && activeMusicMode == settings.MusicSynth)
        {
            if (settings.MusicSynth != MusicSynthMode.WindowsMidi || menuMusic != null) return;
        }
        StopMenuMusic();
        string path = assets.Find(want);
        if (path == null) return;
        try
        {
            var seq = CdMusicSequence.Read(path, assets.Find("COMANCHE.EXE"));
            activeMusicAsset = want;
            activeMusicMode = settings.MusicSynth;
            if (settings.MusicSynth == MusicSynthMode.WindowsMidi)
            {
                menuMusic = new CdMidiPlayback(seq);
            }
            else
            {
                ModernAudioEngine.Shared.SetMusicMode(settings.MusicSynth);
                ModernAudioEngine.Shared.PlaySong(seq, true);
            }
        }
        catch { menuMusic = null; activeMusicAsset = null; }
    }

    private void StopMenuMusic()
    {
        ModernAudioEngine.Shared.StopSong();
        if (menuMusic != null)
        {
            menuMusic.Dispose();
            menuMusic = null;
        }
        activeMusicAsset = null;
    }

    internal void GoToScreen(MenuScreen next)
    {
        screen = next;
        editingNewPilot = false;
        statusBanner = null;
        if (next == MenuScreen.MissionBriefing) { selectedBriefing = 0; briefingScroll = 0; }
        UpdateMenuMusic();
        MarkDirty();
    }

    private void MarkDirty()
    {
        frameDirty = true;
        Invalidate();
    }

    private void ShowStatusBanner(string text, double seconds = 2.5)
    {
        statusBanner = text;
        statusBannerUntil = clock.Elapsed.TotalSeconds + seconds;
        MarkDirty();
    }

    internal Bitmap RenderCurrentScreenToBitmap()
    {
        panelRects.Clear();
        if (screen == MenuScreen.Gallery) return RenderGallery();
        CdImage bgSource;
        CdImage overlay = ComposeCurrentScreen(out bgSource);
        Bitmap bmp = bgSource.ToBitmap(-1);
        if (panelRects.Count > 0)
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceOver;
                using (var glass = new SolidBrush(Color.FromArgb(168, 6, 10, 14)))
                using (var hiPen = new Pen(Color.FromArgb(148, 156, 164)))
                using (var loPen = new Pen(Color.FromArgb(48, 52, 58)))
                using (var shBrush = new SolidBrush(Color.FromArgb(190, 0, 0, 0)))
                {
                    foreach (var r in panelRects)
                    {
                        // Subtle 2px drop shadow
                        g.FillRectangle(shBrush, r.Left + 2, r.Bottom, r.Width, 2);
                        g.FillRectangle(shBrush, r.Right, r.Top + 2, 2, r.Height);
                        // True 32-bit smooth translucent smoked glass
                        g.FillRectangle(glass, r.Left + 1, r.Top + 1, r.Width - 2, r.Height - 2);
                        // Crisp 1px beveled border matching DOS
                        g.DrawLine(hiPen, r.Left, r.Top, r.Right - 2, r.Top);
                        g.DrawLine(hiPen, r.Left, r.Top, r.Left, r.Bottom - 2);
                        g.DrawLine(loPen, r.Left, r.Bottom - 1, r.Right - 1, r.Bottom - 1);
                        g.DrawLine(loPen, r.Right - 1, r.Top + 1, r.Right - 1, r.Bottom - 1);
                    }
                }
                if (overlay != null)
                {
                    using (var ovBmp = overlay.ToBitmap(255))
                        g.DrawImageUnscaled(ovBmp, 0, 0);
                }
            }
        }
        return bmp;
    }

    private CdImage NewOverlay(CdImage bg)
    {
        var px = new byte[320 * 240];
        for (int i = 0; i < px.Length; i++) px[i] = 255;
        return new CdImage(320, 240, px, bg.Palette);
    }

    private void AddGlassPanel(int x, int y, int w, int h)
    {
        panelRects.Add(new Rectangle(x, y, w, h));
    }

    private void RebuildMenuFrame()
    {
        frameDirty = false;
        Bitmap next = RenderCurrentScreenToBitmap();
        if (renderedFrame != null) renderedFrame.Dispose();
        renderedFrame = next;
    }

    private CdImage ComposeCurrentScreen(out CdImage bgSource)
    {
        hitItems.Clear();
        switch (screen)
        {
            case MenuScreen.SplashLogo: bgSource = bgLogo; return null;
            case MenuScreen.SplashTitle: bgSource = bgTitle; return null;
            case MenuScreen.Overview: bgSource = bgHanger; return null;
            case MenuScreen.Credits: bgSource = bgCredits; return null;
            case MenuScreen.SelectPilot: bgSource = bgRah66; return ComposeSelectPilot(bgSource);
            case MenuScreen.MainMenu: bgSource = bgRah66; return ComposeMainMenu(bgSource);
            case MenuScreen.PilotStats: bgSource = bgRah66; return ComposePilotStats(bgSource);
            case MenuScreen.SelectCampaign: bgSource = bgMission; return ComposeSelectCampaign(bgSource);
            case MenuScreen.SelectMission: bgSource = bgMission; return ComposeSelectMission(bgSource);
            case MenuScreen.MissionBriefing: bgSource = bgMission; return ComposeMissionBriefing(bgSource);
            case MenuScreen.SelectDemo: bgSource = bgMission; return ComposeSelectDemo(bgSource);
            case MenuScreen.Options: bgSource = bgRah66; return ComposeOptions(bgSource);
            case MenuScreen.LoadingMission: bgSource = bgMission; return ComposeLoadingMission(bgSource);
            default: bgSource = bgRah66; return null;
        }
    }

    private void AddHit(int x, int y, int w, int h, int index)
    {
        hitItems.Add(new HitItem { Bounds320 = new Rectangle(x, y, w, h), Index = index });
    }

    private CdImage ComposeSelectPilot(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int px = 56, py = 30, pw = 212, ph = 162;
        AddGlassPanel(px, py, pw, ph);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        font.DrawMenuText(img, px + 8, py + 12, inks['r'], "|rSelect Pilot:", inks);

        const int slots = 8;
        int rowTop = py + 34;
        const int rowStep = 12;
        for (int i = 0; i < slots; i++)
        {
            int y = rowTop + i * rowStep;
            bool isSel = i == selectedPilot;
            if (isSel) CdDebriefText.DrawHighlightBar(img, px + 1, y - 1, pw - 2, 11);
            AddHit(px + 2, y - 1, pw - 4, rowStep, i);

            if (editingNewPilot && i == newPilotSlot)
            {
                bool blink = ((int)(clock.Elapsed.TotalSeconds * 3) & 1) == 0;
                font.DrawMenuText(img, px + 22, y, inks['b'], "0", inks);
                font.DrawMenuText(img, px + 34, y, inks['w'], newPilotDraft + (blink ? "_" : ""), inks);
            }
            else if (i < pilots.Count)
            {
                var p = pilots[i];
                string count = p.MissionsCompleted.ToString();
                int cw = font.MeasureMenuText(count);
                font.DrawMenuText(img, px + 28 - cw, y, inks['b'], count, inks);
                font.DrawMenuText(img, px + 34, y, inks['g'], p.Name, inks);
                if (!string.IsNullOrEmpty(p.Awards))
                {
                    int nw = font.MeasureMenuText(p.Name);
                    font.DrawAwardGlyphs(img, Math.Min(px + pw - 64, px + 40 + nw), y, p.Awards);
                }
            }
            else
            {
                font.DrawMenuText(img, px + 22, y, inks['b'], "0", inks);
            }
        }

        string footer = editingNewPilot ? "|wType name, ENTER to save, ESC cancel" : "|p(Press DEL to enter a new player)";
        int fw = font.MeasureMenuText(footer);
        font.DrawMenuText(img, px + (pw - fw) / 2, py + ph - 16, inks['p'], footer, inks);
        return img;
    }

    private CdImage ComposeMainMenu(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int px = 56, py = 24, pw = 212, ph = 178;
        AddGlassPanel(px, py, pw, ph);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        var p = ActivePilot;
        font.DrawMenuText(img, px + 8, py + 11, inks['r'], "|rRAH-66 |gPilot " + p.Name, inks);
        font.DrawMenuText(img, px + 18, py + 31, inks['o'], "|oMAIN OPERATIONS MENU", inks);

        int rowTop = py + 52;
        const int rowStep = 12;
        for (int i = 0; i < MainMenuItems.Length; i++)
        {
            int y = rowTop + i * rowStep;
            if (i == selectedMain) CdDebriefText.DrawHighlightBar(img, px + 1, y - 1, pw - 2, 11);
            AddHit(px + 2, y - 1, pw - 4, rowStep, i);
            font.DrawMenuText(img, px + 18, y, inks['g'], MainMenuItems[i], inks);
        }

        string hint = string.Format("|l{0} {1}p - Alt+Enter", settings.TerrainDetail, settings.RenderHeightLimit);
        int hw = font.MeasureMenuText(hint);
        font.DrawMenuText(img, px + (pw - hw) / 2, py + ph - 13, inks['l'], hint, inks);
        return img;
    }

    private CdImage ComposePilotStats(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int px = 20, py = 28, pw = 280, ph = 176;
        AddGlassPanel(px, py, pw, ph);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        var p = ActivePilot;
        font.DrawMenuText(img, px + 10, py + 12, inks['r'], "|rRAH-66 |gPilot " + p.Name, inks);
        font.DrawMenuText(img, px + 10, py + 30, inks['o'], string.Format("|oTotal Player Score: |w{0:N0}", p.Score), inks);
        font.DrawMenuText(img, px + 10, py + 43, inks['g'], string.Format("|gVictorious Missions: |w{0:N0}", p.MissionsCompleted), inks);
        font.DrawMenuText(img, px + 10, py + 56, inks['g'], string.Format("|gEnemies Destroyed:   |w{0:N0}", p.EnemiesDestroyed), inks);
        font.DrawMenuText(img, px + 10, py + 70, inks['b'], "|bCampaign Awards:", inks);
        if (!string.IsNullOrEmpty(p.Awards))
            font.DrawAwardGlyphs(img, px + 114, py + 70, p.Awards);
        else
            font.DrawMenuText(img, px + 114, py + 70, inks['l'], "None yet", inks);

        // Two-column compact campaign completion tally
        int yBase = py + 88;
        for (int i = 0; i < catalogs.Length && i < 10; i++)
        {
            int col = i / 5, row = i % 5;
            int cx = px + 10 + col * 136;
            int cy = yBase + row * 12;
            int done = 0;
            foreach (var m in catalogs[i].Missions) if (p.Cleared(m)) done++;
            string shortTitle = catalogs[i].Title.Replace("Operation ", "").Replace("Comanche ", "");
            string ink = done >= catalogs[i].Missions.Length ? "|b" : done > 0 ? "|g" : "|l";
            font.DrawMenuText(img, cx, cy, inks['l'], string.Format("{0}{1} {2}/{3}", ink, shortTitle, done, catalogs[i].Missions.Length), inks);
        }

        string footer = "|bPress any key or click to return";
        int fw = font.MeasureMenuText(footer);
        font.DrawMenuText(img, px + (pw - fw) / 2, py + ph - 15, inks['b'], footer, inks);
        return img;
    }

    private CdImage ComposeSelectCampaign(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int px = 56, py = 30, pw = 212, ph = 162;
        AddGlassPanel(px, py, pw, ph);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        font.DrawMenuText(img, px + 8, py + 12, inks['r'], "|rSelect Campaign:", inks);

        var p = ActivePilot;
        int rowTop = py + 34;
        const int rowStep = 12;
        for (int i = 0; i < catalogs.Length && i < 10; i++)
        {
            int y = rowTop + i * rowStep;
            if (i == selectedCampaign) CdDebriefText.DrawHighlightBar(img, px + 1, y - 1, pw - 2, 11);
            AddHit(px + 2, y - 1, pw - 4, rowStep, i);
            font.DrawMenuText(img, px + 16, y, inks['g'], catalogs[i].RawTitle, inks);
            int done = 0;
            foreach (var m in catalogs[i].Missions) if (p.Cleared(m)) done++;
            if (done > 0)
            {
                string badge = done + "/" + catalogs[i].Missions.Length;
                int bw = font.MeasureMenuText(badge);
                font.DrawMenuText(img, px + pw - bw - 6, y, done >= catalogs[i].Missions.Length ? inks['b'] : inks['l'], badge, inks);
            }
        }
        return img;
    }

    private CdImage ComposeSelectMission(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int px = 56, py = 30, pw = 212, ph = 162;
        AddGlassPanel(px, py, pw, ph);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        font.DrawMenuText(img, px + 8, py + 12, inks['r'], "|rSelect Mission:", inks);

        var p = ActivePilot;
        var missions = ActiveCatalog.Missions;
        int rowTop = py + 34;
        const int rowStep = 12;
        for (int i = 0; i < missions.Length && i < 10; i++)
        {
            int y = rowTop + i * rowStep;
            if (i == selectedMission) CdDebriefText.DrawHighlightBar(img, px + 1, y - 1, pw - 2, 11);
            AddHit(px + 2, y - 1, pw - 4, rowStep, i);

            bool cleared = p.Cleared(missions[i]);
            bool canFly = settings.UnlockAllMissions || p.CanFly(missions, i);
            byte color = cleared ? inks['b'] : canFly ? inks['g'] : inks['o'];
            font.DrawMenuText(img, px + 16, y, color, NativeCatalog.DisplayText(missions[i].Title), inks);
        }

        if (statusBanner != null)
        {
            CdDebriefText.DrawSolidBox(img, 42, 198, 236, 20);
            int bw = font.MeasureMenuText(statusBanner);
            font.DrawMenuText(img, 42 + (236 - bw) / 2, 203, inks['o'], statusBanner, inks);
        }
        return img;
    }

    private CdImage ComposeMissionBriefing(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int px = 16, py = 30, pw = 288, ph = 160;
        AddGlassPanel(px, py, pw, ph);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        var m = ActiveMission;
        font.DrawMenuText(img, px + 8, py + 11, inks['b'], NativeCatalog.DisplayText(m.Title), inks);

        string wrapped = font.WrapBriefing(m.Briefing ?? "");
        string[] lines = wrapped.Split('\n');
        const int maxVisibleLines = 9;
        int maxScroll = Math.Max(0, lines.Length - maxVisibleLines);
        briefingScroll = Math.Max(0, Math.Min(briefingScroll, maxScroll));
        byte ink = inks['g'];
        for (int i = 0; i < lines.Length; i++)
        {
            if (i < briefingScroll)
            {
                // Advance active inline color state through scrolled-off lines
                for (int c = 0; c + 1 < lines[i].Length; c++)
                    if (lines[i][c] == '|') ink = inks[lines[i][++c]];
                continue;
            }
            if (i - briefingScroll >= maxVisibleLines) break;
            ink = font.DrawMenuText(img, px + 8, py + 33 + (i - briefingScroll) * 12, ink, lines[i], inks);
        }

        // Authentic floating action box at bottom center
        const int bx = 94, by = 180, bw = 134, bh = 30;
        CdDebriefText.DrawSolidBox(img, bx, by, bw, bh);
        string[] actions = { "|rI accept this mission", "|bI reject this mission" };
        for (int i = 0; i < 2; i++)
        {
            int ay = by + 4 + i * 12;
            if (i == selectedBriefing) CdDebriefText.DrawHighlightBar(img, bx + 1, ay - 1, bw - 2, 11);
            AddHit(bx + 2, ay - 1, bw - 4, 12, i);
            int tw = font.MeasureMenuText(actions[i]);
            font.DrawMenuText(img, bx + (bw - tw) / 2, ay, i == 0 ? inks['r'] : inks['b'], actions[i], inks);
        }
        return img;
    }

    private CdImage ComposeSelectDemo(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int px = 56, py = 46, pw = 212, ph = 130;
        AddGlassPanel(px, py, pw, ph);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        font.DrawMenuText(img, px + 8, py + 12, inks['r'], "|rSelect CD Flight Demo:", inks);

        int rowTop = py + 36;
        const int rowStep = 14;
        for (int i = 0; i < 5; i++)
        {
            int y = rowTop + i * rowStep;
            if (i == selectedDemo) CdDebriefText.DrawHighlightBar(img, px + 1, y - 1, pw - 2, 12);
            AddHit(px + 2, y - 1, pw - 4, rowStep, i);
            string label = i < 4 ? "|g" + DemoTitles[i] : "|bBack to Main Menu";
            font.DrawMenuText(img, px + 16, y, i < 4 ? inks['g'] : inks['b'], label, inks);
        }
        return img;
    }

    private string FormatMusicSynthLabel()
    {
        if (settings.MusicSynth == MusicSynthMode.SoundFont)
            return ModernAudioEngine.Shared.HasSoundFont ? "SF2 (MELTYSYNTH)" : "SF2 (OPL3 FALLBACK)";
        if (settings.MusicSynth == MusicSynthMode.Opl3Fm)
            return "RETRO OPL3 FM";
        return "WINDOWS MIDI";
    }

    private string FormatDrawDistanceLabel()
    {
        switch (settings.DrawDistance)
        {
            case DrawDistanceMode.Far: return "FAR";
            case DrawDistanceMode.Infinite: return "INFINITE";
            default: return "DEFAULT";
        }
    }

    private string FormatQualityPresetLabel()
    {
        switch (settings.DetectQualityPreset())
        {
            case QualityPreset.Original: return "ORIGINAL";
            case QualityPreset.Enhanced: return "ENHANCED";
            default: return "CUSTOM";
        }
    }

    private string[][] BuildOptionRows()
    {
        return new[] {
            new[] { "Overall Quality", FormatQualityPresetLabel() },
            new[] { "Terrain Detail", settings.TerrainDetail },
            new[] { "Render Resolution", settings.RenderHeightLimit + "p" },
            new[] { "Draw Distance", FormatDrawDistanceLabel() },
            new[] { "Distance Fog", settings.DistanceFog.ToString().ToUpperInvariant() },
            new[] { "Lighting (GPU)", settings.Lighting.ToString().ToUpperInvariant() },
            new[] { "GPU Voxel Terrain", settings.GpuTerrain ? "ON" : "OFF" },
            new[] { "Smooth Bilinear Terrain", settings.SmoothTerrain ? "ON" : "OFF" },
            new[] { "CD Quality Artwork", settings.CdQualityArtwork ? "ON" : "OFF" },
            new[] { "Widescreen Cockpit", settings.WidescreenCockpit ? "16:9 EXTENDED" : "4:3 CLASSIC" },
            new[] { "Minimal HUD", settings.MinimalHud ? "ON" : "OFF" },
            new[] { "Dynamic Cockpit Lighting", settings.CockpitLighting ? "ON" : "OFF" },
            new[] { "Cockpit Inertia", settings.CockpitInertiaPercent + "%" },
            new[] { "VSync", settings.VSync ? "ON" : "OFF" },
            new[] { "Water Reflections", settings.WaterReflections ? "ON" : "OFF" },
            new[] { "Classic-Map Water", settings.ModernWater ? "ON" : "OFF" },
            new[] { "HUD FPS Counter", settings.HudFpsCounter ? "ON" : "OFF" },
            new[] { "Sound & Music", settings.Sound ? (settings.Music ? "ALL ON" : "SFX ONLY") : "OFF" },
            new[] { "Music Synth", FormatMusicSynthLabel() },
            new[] { "Smooth Audio & Rotor", settings.SmoothAudio ? "ON" : "OFF" },
            new[] { "Spatial Audio", settings.SpatialAudio ? "ON" : "OFF" },
            new[] { "Controller Flight", settings.Controller ? "ON" : "OFF" },
            new[] { "Unlock All Missions", settings.UnlockAllMissions ? "ON" : "OFF" },
            new[] { "Display Mode", isFullscreen ? "FULLSCREEN" : "WINDOWED" },
            new[] { "CD Data Path", ComancheCdLocator.FormatShortPath(disc) },
            new[] { "|bBack to Main Menu", "" }
        };
    }

    private CdImage ComposeOptions(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int px = 18, py = 1, pw = 284, ph = 238;
        AddGlassPanel(px, py, pw, ph);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        const string title = "Modern Engine Options";
        font.DrawMenuText(img, px + (pw - font.MeasureMenuText(title)) / 2, py + 4, inks['r'], title, inks);

        var rows = BuildOptionRows();
        drawDistanceSliderRect = Rectangle.Empty;
        int rowTop = py + 15;
        const int rowStep = 8;
        for (int i = 0; i < rows.Length; i++)
        {
            int y = rowTop + i * rowStep + (i >= 9 ? 3 : 0) + (i >= 13 ? 3 : 0) +
                (i >= 17 ? 3 : 0) + (i >= 21 ? 3 : 0);
            if (i == selectedOption) CdDebriefText.DrawHighlightBar(img, px + 1, y, pw - 2, rowStep);
            AddHit(px + 2, y, pw - 4, rowStep, i);
            font.DrawMenuText(img, px + 10, y, inks['g'], rows[i][0], inks);
            if (!string.IsNullOrEmpty(rows[i][1]))
            {
                string val = rows[i][1];
                byte vc = val == "OFF" ? inks['o']
                    : val == "CUSTOM" ? inks['b']
                    : (val == "Ultra (GPU)" || val == "2160p" || val == "ON" || val == "ALL ON" || val == "SF2 (MELTYSYNTH)" || val == "16:9 EXTENDED" || val == "FAR" || val == "INFINITE" || val == "VOLUMETRIC" || val == "CINEMATIC" || val == "ENHANCED") ? inks['y']
                    : inks['w'];
                int vw = font.MeasureMenuText(val);
                font.DrawMenuText(img, px + pw - vw - 10, y, vc, val, inks);
                if (i == 3 || i == 12)
                {
                    const int trackWidth = 46;
                    // Reserve the widest readout so the tracks stay aligned as values change.
                    int trackRight = px + pw - 10 - font.MeasureMenuText("INFINITE") - 5;
                    var track = new Rectangle(trackRight - trackWidth, y, trackWidth, rowStep);
                    if (i == 3) drawDistanceSliderRect = track;
                    else inertiaSliderRect = track;
                    DrawOptionSlider(img, track.X, track.Y, track.Width, 7,
                        i == 3 ? (int)settings.DrawDistance : settings.CockpitInertiaPercent, i == 3 ? 2 : 100, inks);
                }
            }
        }
        return img;
    }

    private static void DrawOptionSlider(CdImage img, int x, int y, int w, int h, int value, int maxValue, byte[] inks)
    {
        byte dark = MissionPalette.Nearest(img.Palette, 8, 10, 12, 255);
        byte mid = MissionPalette.Nearest(img.Palette, 26, 30, 34, 255);
        byte fill = inks['g'];
        byte knob = inks['y'];
        byte bright = inks['w'];
        int trackY = y + h / 2 - 1;
        // Track groove
        for (int yy = trackY; yy <= trackY + 2; yy++)
            for (int xx = x; xx < x + w; xx++)
                img.Pixels[yy * img.Width + xx] = yy == trackY ? dark : mid;
        // Filled active bar up to thumb
        int knobX = x + (maxValue > 0 ? ((w - 5) * value + maxValue/2) / maxValue : 0);
        for (int xx = x + 1; xx <= knobX + 2; xx++)
            img.Pixels[(trackY + 1) * img.Width + xx] = fill;
        for (int s = 0; s <= maxValue; s += maxValue > 10 ? 10 : 1)
        {
            int tx = x + 2 + (maxValue > 0 ? ((w - 5) * s + maxValue/2) / maxValue : 0);
            img.Pixels[y * img.Width + tx] = mid;
            img.Pixels[(y + h - 1) * img.Width + tx] = mid;
        }
        // Beveled slider thumb
        for (int yy = y; yy < y + h; yy++)
            for (int xx = knobX; xx < knobX + 5; xx++)
                img.Pixels[yy * img.Width + xx] = (yy == y || xx == knobX) ? bright : (yy == y + h - 1 || xx == knobX + 4) ? dark : knob;
    }

    private CdImage ComposeLoadingMission(CdImage bg)
    {
        var img = NewOverlay(bg);
        const int bx = 80, by = 100, bw = 160, bh = 38;
        AddGlassPanel(bx, by, bw, bh);
        CdDebriefText.DrawSolidBox(img, bx, by, bw, bh);
        if (font == null) return img;
        var inks = CdDebriefText.BuildMenuInks(img);
        string line1 = "|bLoading Mission...";
        string line2 = "|w" + NativeCatalog.DisplayText(ActiveMission.Title);
        font.DrawMenuText(img, bx + (bw - font.MeasureMenuText(line1)) / 2, by + 8, inks['b'], line1, inks);
        font.DrawMenuText(img, bx + (bw - font.MeasureMenuText(line2)) / 2, by + 22, inks['w'], line2, inks);
        return img;
    }

    private Rectangle MenuDrawRectangle()
    {
        int cw = ClientSize.Width, ch = ClientSize.Height;
        if (cw <= 0 || ch <= 0) return Rectangle.Empty;
        double scale = Math.Min(cw / 320.0, ch / 240.0);
        int w = (int)Math.Round(320 * scale), h = (int)Math.Round(240 * scale);
        return new Rectangle((cw - w) / 2, (ch - h) / 2, w, h);
    }

    private Point ClientToMenu320(Point pt)
    {
        Rectangle r = MenuDrawRectangle();
        if (r.Width <= 0 || r.Height <= 0) return new Point(-1, -1);
        int mx = (pt.X - r.Left) * 320 / r.Width;
        int my = (pt.Y - r.Top) * 240 / r.Height;
        return new Point(mx, my);
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        if (activeFlight != null) return;
        if (frameDirty || renderedFrame == null) RebuildMenuFrame();
        Rectangle dst = MenuDrawRectangle();
        if (dst.Width <= 0 || dst.Height <= 0 || renderedFrame == null) return;

        bool exactInt = dst.Width % 320 == 0 && dst.Height % 240 == 0;
        args.Graphics.CompositingMode = CompositingMode.SourceCopy;
        args.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        if (exactInt)
        {
            args.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            args.Graphics.DrawImage(renderedFrame, dst);
        }
        else
        {
            // Sharp-bilinear: integer 3x prescale then high-quality bilinear keeps bitmap font crisp on any aspect!
            if (prescaledFrame == null) prescaledFrame = new Bitmap(960, 720, PixelFormat.Format32bppRgb);
            using (var pg = Graphics.FromImage(prescaledFrame))
            {
                pg.CompositingMode = CompositingMode.SourceCopy;
                pg.InterpolationMode = InterpolationMode.NearestNeighbor;
                pg.PixelOffsetMode = PixelOffsetMode.Half;
                pg.DrawImage(renderedFrame, new Rectangle(0, 0, 960, 720));
            }
            args.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            args.Graphics.DrawImage(prescaledFrame, dst);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (activeFlight == null) Invalidate();
    }

    private void SetInertiaFromMouse(int x)
    {
        selectedOption = 12;
        // Use client pixels for dragging so the short track still supports 1% steps.
        Rectangle menu = MenuDrawRectangle();
        double column = (x - menu.Left) * 320.0 / Math.Max(1, menu.Width);
        double fraction = (column - inertiaSliderRect.Left - 2.5) / (inertiaSliderRect.Width - 5);
        settings.CockpitInertiaPercent = (int)Math.Round(100 * Math.Max(0, Math.Min(1, fraction)));
        MarkDirty();
    }

    protected override void OnMouseCaptureChanged(EventArgs args)
    {
        base.OnMouseCaptureChanged(args);
        if (!Capture && draggingInertia)
        {
            draggingInertia = false;
            SaveConfig();
        }
    }

    protected override void OnMouseMove(MouseEventArgs args)
    {
        base.OnMouseMove(args);
        if (activeFlight != null || editingNewPilot) return;
        Point m = ClientToMenu320(args.Location);
        if (screen == MenuScreen.Options && draggingInertia)
        {
            SetInertiaFromMouse(args.X);
            return;
        }
        if (screen == MenuScreen.Options && (args.Button & MouseButtons.Left) != 0 && !drawDistanceSliderRect.IsEmpty && drawDistanceSliderRect.Contains(m))
        {
            selectedOption = 3;
            int rel = m.X - drawDistanceSliderRect.Left;
            int third = Math.Max(1, drawDistanceSliderRect.Width / 3);
            settings.DrawDistance = rel < third ? DrawDistanceMode.Default
                : rel < third * 2 ? DrawDistanceMode.Far : DrawDistanceMode.Infinite;
            SaveConfig();
            MarkDirty();
            return;
        }
        foreach (var item in hitItems)
        {
            if (!item.Bounds320.Contains(m)) continue;
            if (SetSelectionForCurrentScreen(item.Index)) MarkDirty();
            break;
        }
    }

    protected override void OnMouseDown(MouseEventArgs args)
    {
        base.OnMouseDown(args);
        if (activeFlight != null) return;
        if (args.Button == MouseButtons.Right) { HandleBack(); return; }
        if (args.Button != MouseButtons.Left) return;
        if (screen == MenuScreen.SplashLogo) { GoToScreen(MenuScreen.SplashTitle); splashStart = clock.Elapsed.TotalSeconds; return; }
        if (screen == MenuScreen.SplashTitle) { GoToScreen(MenuScreen.SelectPilot); return; }
        if (screen == MenuScreen.PilotStats || screen == MenuScreen.Overview || screen == MenuScreen.Credits)
        {
            GoToScreen(MenuScreen.MainMenu);
            return;
        }
        if (editingNewPilot) return;
        Point m = ClientToMenu320(args.Location);
        if (screen == MenuScreen.Gallery)
        {
            foreach (var item in hitItems)
                if (item.Bounds320.Contains(m)) { GalleryAction(item.Index); break; }
            return;
        }
        if (screen == MenuScreen.Options && inertiaSliderRect.Contains(m))
        {
            draggingInertia = true;
            Capture = true;
            SetInertiaFromMouse(args.X);
            return;
        }
        if (screen == MenuScreen.Options && !drawDistanceSliderRect.IsEmpty && drawDistanceSliderRect.Contains(m))
        {
            selectedOption = 3;
            int rel = m.X - drawDistanceSliderRect.Left;
            int third = Math.Max(1, drawDistanceSliderRect.Width / 3);
            settings.DrawDistance = rel < third ? DrawDistanceMode.Default
                : rel < third * 2 ? DrawDistanceMode.Far : DrawDistanceMode.Infinite;
            SaveConfig();
            MarkDirty();
            return;
        }
        foreach (var item in hitItems)
        {
            if (!item.Bounds320.Contains(m)) continue;
            SetSelectionForCurrentScreen(item.Index);
            ActivateSelection(1);
            return;
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        if (activeFlight != null) return base.IsInputKey(keyData);
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
            case Keys.Enter: case Keys.Space: case Keys.Escape: case Keys.Delete:
                return true;
            default: return base.IsInputKey(keyData);
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs args)
    {
        base.OnKeyPress(args);
        if (activeFlight != null || !editingNewPilot) return;
        if (args.KeyChar == '\b')
        {
            if (newPilotDraft.Length > 0) newPilotDraft = newPilotDraft.Substring(0, newPilotDraft.Length - 1);
            args.Handled = true;
            MarkDirty();
        }
        else if (args.KeyChar >= 32 && args.KeyChar <= 126 && newPilotDraft.Length < 20)
        {
            newPilotDraft += args.KeyChar;
            args.Handled = true;
            MarkDirty();
        }
    }

    protected override void OnKeyDown(KeyEventArgs args)
    {
        if (args.Alt && args.KeyCode == Keys.Enter)
        {
            args.Handled = args.SuppressKeyPress = true;
            ToggleFullscreen();
            return;
        }
        if (activeFlight != null)
        {
            base.OnKeyDown(args);
            return;
        }
        if (editingNewPilot)
        {
            if (args.KeyCode == Keys.Enter)
            {
                string trimmed = newPilotDraft.Trim();
                if (trimmed.Length > 0)
                {
                    if (newPilotSlot < pilots.Count) pilots[newPilotSlot] = new NativePilotProgress(trimmed, -1);
                    else { pilots.Add(new NativePilotProgress(trimmed, -1)); selectedPilot = pilots.Count - 1; }
                }
                editingNewPilot = false;
                MarkDirty();
                args.Handled = args.SuppressKeyPress = true;
            }
            else if (args.KeyCode == Keys.Escape)
            {
                editingNewPilot = false;
                MarkDirty();
                args.Handled = args.SuppressKeyPress = true;
            }
            return;
        }

        if (screen == MenuScreen.SplashLogo) { GoToScreen(MenuScreen.SplashTitle); splashStart = clock.Elapsed.TotalSeconds; args.Handled = true; return; }
        if (screen == MenuScreen.SplashTitle) { GoToScreen(MenuScreen.SelectPilot); args.Handled = true; return; }
        if (screen == MenuScreen.PilotStats || screen == MenuScreen.Overview || screen == MenuScreen.Credits)
        {
            GoToScreen(MenuScreen.MainMenu);
            args.Handled = true;
            return;
        }

        if (screen == MenuScreen.Gallery && GalleryKey(args.KeyCode))
        {
            args.Handled = args.SuppressKeyPress = true;
            return;
        }
        if (args.KeyCode == Keys.Escape) { HandleBack(); args.Handled = true; return; }
        if (args.KeyCode == Keys.Up) { MoveSelection(-1); args.Handled = true; return; }
        if (args.KeyCode == Keys.Down) { MoveSelection(1); args.Handled = true; return; }
        if (args.KeyCode == Keys.Left && screen == MenuScreen.Options) { ActivateSelection(-1); args.Handled = true; return; }
        if (args.KeyCode == Keys.Right && screen == MenuScreen.Options) { ActivateSelection(1); args.Handled = true; return; }
        if (args.KeyCode == Keys.PageUp && screen == MenuScreen.MissionBriefing) { briefingScroll = Math.Max(0, briefingScroll - 3); MarkDirty(); args.Handled = true; return; }
        if (args.KeyCode == Keys.PageDown && screen == MenuScreen.MissionBriefing) { briefingScroll += 3; MarkDirty(); args.Handled = true; return; }
        if (args.KeyCode == Keys.Delete && screen == MenuScreen.SelectPilot)
        {
            editingNewPilot = true;
            newPilotDraft = "";
            newPilotSlot = Math.Min(selectedPilot, Math.Min(pilots.Count, 7));
            MarkDirty();
            args.Handled = true;
            return;
        }
        if (args.KeyCode == Keys.Enter || args.KeyCode == Keys.Space)
        {
            ActivateSelection(1);
            args.Handled = true;
            return;
        }
        base.OnKeyDown(args);
    }

    private bool SetSelectionForCurrentScreen(int idx)
    {
        switch (screen)
        {
            case MenuScreen.SelectPilot: if (selectedPilot == idx) return false; selectedPilot = idx; return true;
            case MenuScreen.MainMenu: if (selectedMain == idx) return false; selectedMain = idx; return true;
            case MenuScreen.SelectCampaign: if (selectedCampaign == idx) return false; selectedCampaign = idx; return true;
            case MenuScreen.SelectMission: if (selectedMission == idx) return false; selectedMission = idx; return true;
            case MenuScreen.MissionBriefing: if (selectedBriefing == idx) return false; selectedBriefing = idx; return true;
            case MenuScreen.SelectDemo: if (selectedDemo == idx) return false; selectedDemo = idx; return true;
            case MenuScreen.Options: if (selectedOption == idx) return false; selectedOption = idx; return true;
            default: return false;
        }
    }

    private void MoveSelection(int delta)
    {
        switch (screen)
        {
            case MenuScreen.SelectPilot:
                selectedPilot = (selectedPilot + delta + 8) % 8;
                break;
            case MenuScreen.MainMenu:
                selectedMain = (selectedMain + delta + MainMenuItems.Length) % MainMenuItems.Length;
                break;
            case MenuScreen.SelectCampaign:
                selectedCampaign = (selectedCampaign + delta + catalogs.Length) % catalogs.Length;
                break;
            case MenuScreen.SelectMission:
                int mCount = ActiveCatalog.Missions.Length;
                selectedMission = (selectedMission + delta + mCount) % mCount;
                break;
            case MenuScreen.MissionBriefing:
                selectedBriefing = (selectedBriefing + delta + 2) % 2;
                break;
            case MenuScreen.SelectDemo:
                selectedDemo = (selectedDemo + delta + 5) % 5;
                break;
            case MenuScreen.Options:
                int oCount = BuildOptionRows().Length;
                selectedOption = (selectedOption + delta + oCount) % oCount;
                break;
        }
        MarkDirty();
    }

    private void HandleBack()
    {
        switch (screen)
        {
            case MenuScreen.SelectPilot: Close(); break;
            case MenuScreen.MainMenu: GoToScreen(MenuScreen.SelectPilot); break;
            case MenuScreen.PilotStats:
            case MenuScreen.SelectCampaign:
            case MenuScreen.SelectDemo:
            case MenuScreen.Options:
            case MenuScreen.Overview:
            case MenuScreen.Credits:
            case MenuScreen.Gallery:
                GoToScreen(MenuScreen.MainMenu);
                break;
            case MenuScreen.SelectMission: GoToScreen(MenuScreen.SelectCampaign); break;
            case MenuScreen.MissionBriefing: GoToScreen(MenuScreen.SelectMission); break;
        }
    }

    private void ActivateSelection(int direction)
    {
        switch (screen)
        {
            case MenuScreen.SelectPilot:
                if (selectedPilot >= pilots.Count)
                {
                    editingNewPilot = true;
                    newPilotDraft = "";
                    newPilotSlot = Math.Min(pilots.Count, 7);
                    selectedPilot = newPilotSlot;
                    MarkDirty();
                }
                else GoToScreen(MenuScreen.MainMenu);
                break;
            case MenuScreen.MainMenu:
                switch (selectedMain)
                {
                    case 0: GoToScreen(MenuScreen.SelectCampaign); break;
                    case 1: GoToScreen(MenuScreen.PilotStats); break;
                    case 2: GoToScreen(MenuScreen.SelectPilot); break;
                    case 3: GoToScreen(MenuScreen.Overview); break;
                    case 4: GoToScreen(MenuScreen.SelectDemo); break;
                    case 5: GoToScreen(MenuScreen.Options); break;
                    case 6: GoToScreen(MenuScreen.Gallery); break;
                    case 7: GoToScreen(MenuScreen.Credits); break;
                    case 8: Close(); break;
                }
                break;
            case MenuScreen.SelectCampaign:
                selectedMission = 0;
                GoToScreen(MenuScreen.SelectMission);
                break;
            case MenuScreen.SelectMission:
                if (!settings.UnlockAllMissions && !ActivePilot.CanFly(ActiveCatalog.Missions, selectedMission))
                {
                    ShowStatusBanner("|oYou must finish |gGREEN|o missions.");
                    return;
                }
                GoToScreen(MenuScreen.MissionBriefing);
                break;
            case MenuScreen.MissionBriefing:
                if (selectedBriefing == 0) LaunchEmbeddedMission(ActiveCatalog, selectedMission, null);
                else GoToScreen(MenuScreen.SelectMission);
                break;
            case MenuScreen.SelectDemo:
                if (selectedDemo == 4) { GoToScreen(MenuScreen.MainMenu); return; }
                string demoPath = assets.Find("DEMO" + selectedDemo + ".SCR");
                if (demoPath != null) LaunchEmbeddedMission(catalogs[0], selectedDemo, demoPath);
                break;
            case MenuScreen.Options:
                CycleOption(selectedOption, direction);
                break;
        }
    }

    private void CycleOption(int idx, int dir)
    {
        string[] details = { "Low", "Medium", "High", "Ultra (GPU)" };
        int[] heights = { 720, 1080, 1440, 2160 };
        switch (idx)
        {
            case 0:
                QualityPreset cur = settings.DetectQualityPreset();
                bool wantEnhanced = cur == QualityPreset.Original || (cur == QualityPreset.Custom && dir >= 0);
                settings.ApplyQualityPreset(wantEnhanced);
                UpdateMenuMusic();
                break;
            case 1:
                int di = Math.Max(0, Array.IndexOf(details, settings.TerrainDetail));
                settings.TerrainDetail = details[(di + dir + details.Length) % details.Length];
                break;
            case 2:
                int hi = Math.Max(0, Array.IndexOf(heights, settings.RenderHeightLimit));
                settings.RenderHeightLimit = heights[(hi + dir + heights.Length) % heights.Length];
                break;
            case 3:
                int distCount = 3;
                settings.DrawDistance = (DrawDistanceMode)(((int)settings.DrawDistance + dir + distCount) % distCount);
                break;
            case 4: settings.DistanceFog = (DistanceFogMode)(((int)settings.DistanceFog + dir + 3) % 3); break;
            case 5: settings.Lighting = (LightingMode)(((int)settings.Lighting + dir + 3) % 3); break;
            case 6: settings.GpuTerrain = !settings.GpuTerrain; break;
            case 7: settings.SmoothTerrain = !settings.SmoothTerrain; break;
            case 8: settings.CdQualityArtwork = !settings.CdQualityArtwork; break;
            case 9: settings.WidescreenCockpit = !settings.WidescreenCockpit; break;
            case 10: settings.MinimalHud = !settings.MinimalHud; break;
            case 11: settings.CockpitLighting = !settings.CockpitLighting; break;
            case 12:
                settings.CockpitInertiaPercent = Math.Max(0, Math.Min(100, settings.CockpitInertiaPercent + dir * 5));
                break;
            case 13: settings.VSync = !settings.VSync; break;
            case 14: settings.WaterReflections = !settings.WaterReflections; break;
            case 15: settings.ModernWater = !settings.ModernWater; break;
            case 16: settings.HudFpsCounter = !settings.HudFpsCounter; break;
            case 17:
                if (settings.Sound && settings.Music) { settings.Music = false; }
                else if (settings.Sound) { settings.Sound = false; settings.Music = false; }
                else { settings.Sound = true; settings.Music = true; }
                UpdateMenuMusic();
                break;
            case 18:
                int modeCount = 3;
                settings.MusicSynth = (MusicSynthMode)(((int)settings.MusicSynth + dir + modeCount) % modeCount);
                UpdateMenuMusic();
                break;
            case 19:
                settings.SmoothAudio = !settings.SmoothAudio;
                if (!settings.SmoothAudio) settings.SpatialAudio = false;
                break;
            case 20:
                settings.SpatialAudio = !settings.SpatialAudio;
                if (settings.SpatialAudio) settings.SmoothAudio = true;
                break;
            case 21: settings.Controller = !settings.Controller; break;
            case 22: settings.UnlockAllMissions = !settings.UnlockAllMissions; break;
            case 23: ToggleFullscreen(); break;
            case 24: ChangeCdPathFromOptions(); return;
            case 25: GoToScreen(MenuScreen.MainMenu); return;
        }
        SaveConfig();
        MarkDirty();
    }

    private void ChangeCdPathFromOptions()
    {
        StopMenuMusic();
        using (var setup = new FirstLaunchSetupDialog(disc, changingExisting: true))
        {
            if (setup.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(setup.SelectedCdPath))
            {
                string next = setup.SelectedCdPath;
                if (config != null)
                {
                    config.CdPath = next;
                    config.CaptureFrom(settings, isFullscreen);
                    config.Save();
                }
                if (!string.Equals(next.TrimEnd('\\'), disc.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    PendingReloadCdPath = next;
                    Close();
                    return;
                }
            }
        }
        UpdateMenuMusic();
        MarkDirty();
    }

    internal void ToggleFullscreen()
    {
        if (!isFullscreen)
        {
            prevBorder = FormBorderStyle;
            prevWindowState = WindowState;
            prevBounds = Bounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;
            isFullscreen = true;
        }
        else
        {
            FormBorderStyle = prevBorder;
            WindowState = prevWindowState;
            if (WindowState == FormWindowState.Normal) Bounds = prevBounds;
            isFullscreen = false;
        }
        SaveConfig();
        MarkDirty();
    }

    internal void LaunchEmbeddedMission(NativeCatalog collection, int missionIdx, string demoPath)
    {
        if (activeFlight != null) return;
        var record = collection.Missions[missionIdx];
        MenuScreen returnScreen = demoPath != null ? MenuScreen.SelectDemo : MenuScreen.SelectMission;

        screen = MenuScreen.LoadingMission;
        RebuildMenuFrame();
        Invalidate();
        Update();

        StopMenuMusic();
        animTimer.Stop();

        try
        {
            var terrainData = assets.LoadPreviewTerrain(record);
            var demo = demoPath == null ? null : CdFlightDemo.Read(demoPath);
            var progress = ActivePilot;
            var flightWin = new DirectFlightWindow(terrainData, record,
                missionDebrief: (result, succeeded) =>
                {
                    if (demo != null) return false;
                    bool setback = progress.RecordSortie(collection, missionIdx, result, succeeded);
                    try { pilotLog.Append(progress.Name, collection.File, missionIdx, result, succeeded, progress.SaveSlot); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    return setback;
                },
                demo: demo,
                initialSpeedPercent: settings.FlightSpeedPercent,
                initialTacticalRange: tacticalRange,
                sharedSettings: settings,
                onEmbeddedExit: () => ReturnFromEmbeddedFlight(returnScreen),
                onToggleFullscreen: ToggleFullscreen);

            flightWin.TopLevel = false;
            flightWin.FormBorderStyle = FormBorderStyle.None;
            flightWin.Dock = DockStyle.Fill;
            activeFlight = flightWin;
            Text = "FeatherHawk | " + NativeCatalog.DisplayText(record.Title);
            Controls.Add(flightWin);
            flightWin.Show();
            flightWin.StartEmbedded();
            flightWin.Focus();
        }
        catch (Exception ex)
        {
            activeFlight = null;
            animTimer.Start();
            GoToScreen(returnScreen);
            ShowStatusBanner("|rLoad failed: " + ex.Message, 4.0);
        }
    }

    private void ReturnFromEmbeddedFlight(MenuScreen returnScreen)
    {
        if (activeFlight != null)
        {
            tacticalRange = activeFlight.TacticalRange;
            var old = activeFlight;
            activeFlight = null;
            Controls.Remove(old);
            old.Dispose();
        }
        Text = "FeatherHawk";
        SaveConfig();
        GoToScreen(returnScreen);
        animTimer.Start();
        Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SaveConfig();
            animTimer.Dispose();
            StopMenuMusic();
            ModernAudioEngine.Shared.UpdateRotor(false, 0);
            ModernAudioEngine.Shared.StopOneShot(null);
            if (activeFlight != null) { activeFlight.Dispose(); activeFlight = null; }
            if (renderedFrame != null) { renderedFrame.Dispose(); renderedFrame = null; }
            if (prescaledFrame != null) { prescaledFrame.Dispose(); prescaledFrame = null; }
        }
        base.Dispose(disposing);
    }
}
