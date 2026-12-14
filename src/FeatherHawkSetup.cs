using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public sealed class ComancheConfig
{
    public string CdPath { get; set; }
    public string TerrainDetail { get; set; }
    public int? RenderHeightLimit { get; set; }
    public bool? GpuPresentation { get; set; }
    public bool? GpuTerrain { get; set; }
    public bool? SmoothTerrain { get; set; }
    public bool? CdQualityArtwork { get; set; }
    public bool? EnhancedFog { get; set; } // v1.1 and earlier
    public string Lighting { get; set; }
    public string DistanceFog { get; set; }
    public string DrawDistance { get; set; }
    public bool? CockpitLighting { get; set; }
    public bool? CockpitInertia { get; set; } // Older on/off profiles
    public int? CockpitInertiaPercent { get; set; }
    public bool? WidescreenCockpit { get; set; }
    public bool? VSync { get; set; }
    public bool? HudFpsCounter { get; set; }
    public bool? MinimalHud { get; set; }
    public bool? ModernWater { get; set; }
    public bool? TrueColorWater { get; set; }
    public bool? Clouds { get; set; }
    public bool? Haze { get; set; }
    public bool? WaterReflections { get; set; }
    public bool? Sound { get; set; }
    public bool? Music { get; set; }
    public string MusicSynth { get; set; }
    public bool? SmoothAudio { get; set; }
    public bool? SpatialAudio { get; set; }
    public bool? Controller { get; set; }
    public bool? AlternateKeyboard { get; set; }
    public bool? AltitudeStabilizer { get; set; }
    public bool? MixRotorWithCyclic { get; set; }
    public bool? StealthMode { get; set; }
    public bool? UnlockAllMissions { get; set; }
    public bool? Fullscreen { get; set; }
    public int? FlightSpeedPercent { get; set; }

    internal static string ConfigFilePath()
    {
        string portable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "featherhawk-config.json");
        if (File.Exists(portable) || IsDirectoryWritable(AppDomain.CurrentDomain.BaseDirectory))
            return portable;
        string appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FeatherHawk");
        return Path.Combine(appData, "featherhawk-config.json");
    }

    internal static string DefaultLocalDataDirectory()
    {
        string portableDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
        if (IsDirectoryWritable(AppDomain.CurrentDomain.BaseDirectory))
            return portableDir;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FeatherHawk", "data");
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            string probe = Path.Combine(dir, ".featherhawk-write-test-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch { return false; }
    }

    internal static ComancheConfig Load(string explicitPath = null)
    {
        string path = explicitPath ?? ConfigFilePath();
        try
        {
            if (File.Exists(path))
            {
                var serializer = new JavaScriptSerializer();
                var loaded = serializer.Deserialize<ComancheConfig>(File.ReadAllText(path));
                if (loaded != null) return loaded;
            }
        }
        catch { }
        return new ComancheConfig();
    }

    internal void Save(string explicitPath = null)
    {
        string path = explicitPath ?? ConfigFilePath();
        try
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var serializer = new JavaScriptSerializer();
            File.WriteAllText(path, serializer.Serialize(this));
        }
        catch { }
    }

    internal void ApplyTo(ModernEngineSettings settings, out bool startFullscreen)
    {
        startFullscreen = Fullscreen ?? false;
        if (!string.IsNullOrEmpty(TerrainDetail)) settings.TerrainDetail = TerrainDetail;
        if (RenderHeightLimit.HasValue && (RenderHeightLimit == 720 || RenderHeightLimit == 1080 || RenderHeightLimit == 1440 || RenderHeightLimit == 2160))
            settings.RenderHeightLimit = RenderHeightLimit.Value;
        if (GpuPresentation.HasValue) settings.GpuPresentation = GpuPresentation.Value;
        if (GpuTerrain.HasValue) settings.GpuTerrain = GpuTerrain.Value;
        if (SmoothTerrain.HasValue) settings.SmoothTerrain = SmoothTerrain.Value;
        if (CdQualityArtwork.HasValue) settings.CdQualityArtwork = CdQualityArtwork.Value;
        DistanceFogMode fog;
        if (Enum.TryParse(DistanceFog, true, out fog) && Enum.IsDefined(typeof(DistanceFogMode), fog))
            settings.DistanceFog = fog;
        else if (EnhancedFog.HasValue)
            settings.DistanceFog = EnhancedFog.Value ? ModernEngineSettings.DefaultFog : DistanceFogMode.Original;
        if (!string.IsNullOrEmpty(DrawDistance))
        {
            DrawDistanceMode parsedDist;
            if (Enum.TryParse(DrawDistance, true, out parsedDist)) settings.DrawDistance = parsedDist;
        }
        if (WidescreenCockpit.HasValue) settings.WidescreenCockpit = WidescreenCockpit.Value;
        if (VSync.HasValue) settings.VSync = VSync.Value;
        if (HudFpsCounter.HasValue) settings.HudFpsCounter = HudFpsCounter.Value;
        if (MinimalHud.HasValue) settings.MinimalHud = MinimalHud.Value;
        if (ModernWater.HasValue) settings.ModernWater = ModernWater.Value;
        if (TrueColorWater.HasValue) settings.TrueColorWater = TrueColorWater.Value;
        if (Clouds.HasValue) settings.Clouds = Clouds.Value;
        if (Haze.HasValue) settings.Haze = Haze.Value;
        if (WaterReflections.HasValue) settings.WaterReflections = WaterReflections.Value;
        if (Sound.HasValue) settings.Sound = Sound.Value;
        if (Music.HasValue) settings.Music = Music.Value;
        if (!string.IsNullOrEmpty(MusicSynth))
        {
            MusicSynthMode parsed;
            if (Enum.TryParse(MusicSynth, true, out parsed)) settings.MusicSynth = parsed;
        }
        if (SmoothAudio.HasValue) settings.SmoothAudio = SmoothAudio.Value;
        settings.SpatialAudio = settings.SmoothAudio && (SpatialAudio ?? true);
        if (Controller.HasValue) settings.Controller = Controller.Value;
        if (AlternateKeyboard.HasValue) settings.AlternateKeyboard = AlternateKeyboard.Value;
        if (AltitudeStabilizer.HasValue) settings.AltitudeStabilizer = AltitudeStabilizer.Value;
        if (MixRotorWithCyclic.HasValue) settings.MixRotorWithCyclic = MixRotorWithCyclic.Value;
        if (StealthMode.HasValue) settings.StealthMode = StealthMode.Value;
        if (UnlockAllMissions.HasValue) settings.UnlockAllMissions = UnlockAllMissions.Value;
        if (FlightSpeedPercent.HasValue && FlightSpeedPercent >= 50 && FlightSpeedPercent <= 100)
            settings.FlightSpeedPercent = FlightSpeedPercent.Value;

        LightingMode light;
        if (Enum.TryParse(Lighting, true, out light) && Enum.IsDefined(typeof(LightingMode), light))
            settings.Lighting = light;
        else
        {
            // Older profiles have no lighting field. Recognise the original preset
            // after loading all its settings before applying the modern default.
            settings.Lighting = LightingMode.Original;
            if (settings.DetectQualityPreset(false) != QualityPreset.Original)
                settings.Lighting = ModernEngineSettings.DefaultLighting;
        }
        bool enhanced = settings.DetectQualityPreset(false) == QualityPreset.Enhanced;
        settings.CockpitLighting = CockpitLighting ?? enhanced;
        int inertia = CockpitInertiaPercent ?? ((CockpitInertia ?? enhanced) ? 100 : 0);
        settings.CockpitInertiaPercent = Math.Max(0, Math.Min(100, inertia));
    }

    internal void CaptureFrom(ModernEngineSettings settings, bool fullscreen)
    {
        if (settings == null) return;
        TerrainDetail = settings.TerrainDetail;
        RenderHeightLimit = settings.RenderHeightLimit;
        GpuPresentation = settings.GpuPresentation;
        GpuTerrain = settings.GpuTerrain;
        SmoothTerrain = settings.SmoothTerrain;
        CdQualityArtwork = settings.CdQualityArtwork;
        Lighting = settings.Lighting.ToString();
        DistanceFog = settings.DistanceFog.ToString();
        EnhancedFog = settings.DistanceFog != DistanceFogMode.Original;
        DrawDistance = settings.DrawDistance.ToString();
        WidescreenCockpit = settings.WidescreenCockpit;
        CockpitLighting = settings.CockpitLighting;
        CockpitInertiaPercent = settings.CockpitInertiaPercent;
        CockpitInertia = settings.CockpitInertiaPercent > 0;
        VSync = settings.VSync;
        HudFpsCounter = settings.HudFpsCounter;
        MinimalHud = settings.MinimalHud;
        ModernWater = settings.ModernWater;
        TrueColorWater = settings.TrueColorWater;
        Clouds = settings.Clouds;
        Haze = settings.Haze;
        WaterReflections = settings.WaterReflections;
        Sound = settings.Sound;
        Music = settings.Music;
        MusicSynth = settings.MusicSynth.ToString();
        SmoothAudio = settings.SmoothAudio;
        SpatialAudio = settings.SpatialAudio;
        Controller = settings.Controller;
        AlternateKeyboard = settings.AlternateKeyboard;
        AltitudeStabilizer = settings.AltitudeStabilizer;
        MixRotorWithCyclic = settings.MixRotorWithCyclic;
        StealthMode = settings.StealthMode;
        UnlockAllMissions = settings.UnlockAllMissions;
        Fullscreen = fullscreen;
        FlightSpeedPercent = settings.FlightSpeedPercent;
    }
}

internal static class ComancheCdLocator
{
    internal static bool IsExactCdRoot(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return false;
        try
        {
            string cmobase = Path.Combine(dir, "CMOBASE");
            return Directory.Exists(cmobase) &&
                   File.Exists(Path.Combine(cmobase, "0.MIS")) &&
                   File.Exists(Path.Combine(cmobase, "COMANCHE.EXE"));
        }
        catch { return false; }
    }

    internal static bool TryNormalizeCdPath(string input, out string resolved, out string status, out int missionCount, out bool autoAdjusted)
    {
        resolved = null;
        status = "";
        missionCount = 0;
        autoAdjusted = false;
        if (string.IsNullOrWhiteSpace(input))
        {
            status = "Select or drop the folder containing your original CD data files (CMOBASE and COMANCHE).";
            return false;
        }
        string trimmed = input.Trim().Trim('"');
        try
        {
            if (File.Exists(trimmed))
                trimmed = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(trimmed) || !Directory.Exists(trimmed))
            {
                status = "Folder does not exist.";
                return false;
            }
            string full = Path.GetFullPath(trimmed).TrimEnd('\\');
            if (full.Length == 2 && full[1] == ':') full += "\\";

            // 1. Exact root match
            if (IsExactCdRoot(full))
            {
                resolved = full;
            }
            else
            {
                // 2. User clicked inside CMOBASE or COMANCHE -> step up 1 level
                string parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(parent) && IsExactCdRoot(parent))
                {
                    resolved = parent;
                    autoAdjusted = true;
                }
                else
                {
                    // 3. Common child folders (COMANCHECD, CD, data) or single child subfolder
                    string[] childNames = { "COMANCHECD", "CD", "data", "comanche" };
                    foreach (string name in childNames)
                    {
                        string child = Path.Combine(full, name);
                        if (IsExactCdRoot(child)) { resolved = child; autoAdjusted = true; break; }
                    }
                    if (resolved == null)
                    {
                        try
                        {
                            foreach (string sub in Directory.GetDirectories(full))
                                if (IsExactCdRoot(sub)) { resolved = sub; autoAdjusted = true; break; }
                        }
                        catch { }
                    }
                }
            }

            if (resolved == null)
            {
                status = "Could not find CMOBASE\\0.MIS and COMANCHE.EXE. Select the original CD root folder.";
                return false;
            }

            // Count catalogs & missions for immediate user feedback
            var catalogs = NativeCatalog.Load(resolved);
            int total = 0;
            foreach (var c in catalogs) total += c.Missions.Length;
            missionCount = total;
            bool hasComancheDir = Directory.Exists(Path.Combine(resolved, "COMANCHE"));
            if (!hasComancheDir)
            {
                status = "Found CMOBASE (" + total + " missions), but the COMANCHE terrain folder is missing.";
                return false;
            }
            status = string.Format("Game data verified: {0} missions across {1} campaigns{2}.",
                total, catalogs.Length, autoAdjusted ? " (auto-adjusted to CD root)" : "");
            return true;
        }
        catch (Exception ex)
        {
            status = "Could not read CD data files: " + ex.Message;
            return false;
        }
    }

    internal static bool IsOpticalOrRemovableDrive(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return false;
            string root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return false;
            var info = new DriveInfo(root);
            return info.DriveType == DriveType.CDRom || info.DriveType == DriveType.Removable;
        }
        catch { return false; }
    }

    internal static string FindAutoCdPath(ComancheConfig config)
    {
        var candidates = new List<string>();
        if (config != null && !string.IsNullOrWhiteSpace(config.CdPath))
            candidates.Add(config.CdPath);

        string envData = Environment.GetEnvironmentVariable("FEATHERHAWK_DATA");
        if (!string.IsNullOrEmpty(envData)) candidates.Add(envData);
        string envDisc = Environment.GetEnvironmentVariable("COMANCHE_CD");
        if (!string.IsNullOrEmpty(envDisc)) candidates.Add(envDisc);

        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        candidates.Add(exeDir);
        candidates.Add(Path.Combine(exeDir, "data"));
        candidates.Add(Path.Combine(exeDir, "COMANCHECD"));
        candidates.Add(Path.Combine(exeDir, "CD"));
        candidates.Add(ComancheConfig.DefaultLocalDataDirectory());

        // Prioritize optical CD/ISO drives before scanning fixed drives
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType != DriveType.CDRom) continue;
                candidates.Add(drive.RootDirectory.FullName);
                candidates.Add(Path.Combine(drive.RootDirectory.FullName, "COMANCHECD"));
            }
        }
        catch { }

        candidates.Add(Environment.CurrentDirectory);

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                candidates.Add(Path.Combine(drive.RootDirectory.FullName, "COMANCHECD"));
                candidates.Add(Path.Combine(drive.RootDirectory.FullName, @"comanche\COMANCHECD"));
            }
        }
        catch { }

        string resolved, status;
        int count;
        bool adjusted;
        foreach (string dir in candidates)
        {
            if (TryNormalizeCdPath(dir, out resolved, out status, out count, out adjusted))
                return resolved;
        }
        return null;
    }

    internal static string FormatShortPath(string path, int maxLen = 19)
    {
        if (string.IsNullOrEmpty(path)) return "(NOT SET)";
        string clean = path.TrimEnd('\\');
        if (clean.Length <= maxLen) return clean.ToUpperInvariant();
        string leaf = Path.GetFileName(clean);
        string root = Path.GetPathRoot(clean) ?? "";
        string combined = root + "...\\" + leaf;
        if (combined.Length <= maxLen) return combined.ToUpperInvariant();
        return ("...\\" + leaf).Substring(0, Math.Min(maxLen, leaf.Length + 4)).ToUpperInvariant();
    }
}

internal sealed class FirstLaunchSetupDialog : Form
{
    private readonly TextBox pathBox;
    private readonly Button browseButton;
    private readonly Label statusLabel;
    private readonly CheckBox copyLocalCheck;
    private readonly ProgressBar copyProgress;
    private readonly Button launchButton;
    private readonly Button cancelButton;
    private readonly bool isChangingExisting;

    private string verifiedPath;
    private bool copying;

    internal string SelectedCdPath { get; private set; }

    internal FirstLaunchSetupDialog(string initialPath, bool changingExisting = false)
    {
        isChangingExisting = changingExisting;
        Text = changingExisting ? "FeatherHawk — Change Game Data Folder" : "FeatherHawk — First-Time Data Setup";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 290);
        BackColor = Color.FromArgb(14, 20, 24);
        ForeColor = Color.FromArgb(216, 232, 220);
        Font = new Font("Segoe UI", 9.5f);
        AllowDrop = true;

        var header = new Label
        {
            Text = "FEATHERHAWK",
            Font = new Font("Segoe UI", 13f, FontStyle.Bold),
            ForeColor = Color.FromArgb(88, 255, 110),
            Location = new Point(20, 16),
            AutoSize = true
        };
        var subtitle = new Label
        {
            Text = "Select or drag-and-drop your original CD data folder (containing CMOBASE and COMANCHE).",
            ForeColor = Color.FromArgb(182, 202, 190),
            Location = new Point(20, 46),
            Size = new Size(520, 36)
        };

        var pathLabel = new Label
        {
            Text = "Game CD data folder:",
            ForeColor = Color.FromArgb(150, 215, 165),
            Location = new Point(20, 88),
            AutoSize = true
        };
        pathBox = new TextBox
        {
            Location = new Point(20, 110),
            Size = new Size(426, 26),
            BackColor = Color.FromArgb(24, 34, 40),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Text = initialPath ?? ""
        };
        browseButton = new Button
        {
            Text = "Browse...",
            Location = new Point(454, 108),
            Size = new Size(86, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(34, 50, 58),
            ForeColor = Color.White
        };
        browseButton.FlatAppearance.BorderColor = Color.FromArgb(84, 128, 104);

        statusLabel = new Label
        {
            Location = new Point(20, 144),
            Size = new Size(520, 34),
            ForeColor = Color.FromArgb(255, 198, 92)
        };

        string localTarget = ComancheConfig.DefaultLocalDataDirectory();
        copyLocalCheck = new CheckBox
        {
            Text = "Copy CD files into local data folder (no need to keep disc/ISO mounted)",
            Location = new Point(20, 184),
            Size = new Size(520, 24),
            ForeColor = Color.FromArgb(188, 212, 196),
            AutoEllipsis = true
        };
        var tip = new ToolTip();
        tip.SetToolTip(copyLocalCheck, "Destination: " + localTarget);

        copyProgress = new ProgressBar
        {
            Location = new Point(20, 214),
            Size = new Size(520, 14),
            Style = ProgressBarStyle.Continuous,
            Visible = false
        };

        launchButton = new Button
        {
            Text = changingExisting ? "Save && Apply" : "Launch FeatherHawk",
            Location = new Point(304, 240),
            Size = new Size(140, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(30, 118, 54),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Enabled = false
        };
        launchButton.FlatAppearance.BorderColor = Color.FromArgb(92, 224, 116);

        cancelButton = new Button
        {
            Text = changingExisting ? "Cancel" : "Exit",
            Location = new Point(454, 240),
            Size = new Size(86, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(44, 48, 52),
            ForeColor = Color.FromArgb(215, 220, 224),
            DialogResult = DialogResult.Cancel
        };
        cancelButton.FlatAppearance.BorderColor = Color.FromArgb(96, 106, 112);

        Controls.AddRange(new Control[] {
            header, subtitle, pathLabel, pathBox, browseButton,
            statusLabel, copyLocalCheck, copyProgress, launchButton, cancelButton
        });
        AcceptButton = launchButton;
        CancelButton = cancelButton;

        pathBox.TextChanged += (s, e) => ValidateCurrentPath();
        browseButton.Click += OnBrowseClick;
        launchButton.Click += OnLaunchClick;
        DragEnter += (s, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (s, e) =>
        {
            var items = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (items != null && items.Length > 0) pathBox.Text = items[0];
        };

        ValidateCurrentPath();
    }

    private void OnBrowseClick(object sender, EventArgs args)
    {
        using (var dialog = new FolderBrowserDialog
        {
            Description = "Select your original CD data folder (containing CMOBASE and COMANCHE)",
            ShowNewFolderButton = false
        })
        {
            if (!string.IsNullOrWhiteSpace(pathBox.Text) && Directory.Exists(pathBox.Text.Trim()))
                dialog.SelectedPath = pathBox.Text.Trim();
            if (dialog.ShowDialog(this) == DialogResult.OK)
                pathBox.Text = dialog.SelectedPath;
        }
    }

    private void ValidateCurrentPath()
    {
        string resolved, detail;
        int count;
        bool adjusted;
        bool ok = ComancheCdLocator.TryNormalizeCdPath(pathBox.Text, out resolved, out detail, out count, out adjusted);
        verifiedPath = ok ? resolved : null;
        statusLabel.Text = detail;
        statusLabel.ForeColor = ok ? Color.FromArgb(96, 255, 128) : Color.FromArgb(255, 192, 92);
        launchButton.Enabled = ok && !copying;

        if (ok)
        {
            string localTarget = Path.GetFullPath(ComancheConfig.DefaultLocalDataDirectory()).TrimEnd('\\');
            bool alreadyLocal = string.Equals(resolved.TrimEnd('\\'), localTarget, StringComparison.OrdinalIgnoreCase);
            copyLocalCheck.Enabled = !alreadyLocal;
            if (alreadyLocal) copyLocalCheck.Checked = false;
            else if (ComancheCdLocator.IsOpticalOrRemovableDrive(resolved)) copyLocalCheck.Checked = true;
        }
    }

    private void OnLaunchClick(object sender, EventArgs args)
    {
        if (copying || string.IsNullOrEmpty(verifiedPath)) return;
        if (!copyLocalCheck.Checked)
        {
            SelectedCdPath = verifiedPath;
            DialogResult = DialogResult.OK;
            Close();
            return;
        }

        string srcRoot = verifiedPath;
        string dstRoot = ComancheConfig.DefaultLocalDataDirectory();
        copying = true;
        pathBox.Enabled = browseButton.Enabled = copyLocalCheck.Enabled = launchButton.Enabled = cancelButton.Enabled = false;
        copyProgress.Visible = true;
        copyProgress.Value = 0;
        statusLabel.ForeColor = Color.FromArgb(140, 218, 255);
        statusLabel.Text = "Copying CD assets locally...";

        var worker = new Thread(() =>
        {
            try
            {
                CopyCdAssets(srcRoot, dstRoot, (done, total) =>
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)(() =>
                    {
                        copyProgress.Maximum = Math.Max(1, total);
                        copyProgress.Value = Math.Min(total, done);
                        statusLabel.Text = string.Format("Copying CD assets ({0}/{1} files)...", done, total);
                    }));
                });
                if (!IsDisposed)
                {
                    BeginInvoke((Action)(() =>
                    {
                        SelectedCdPath = dstRoot;
                        DialogResult = DialogResult.OK;
                        Close();
                    }));
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    BeginInvoke((Action)(() =>
                    {
                        copying = false;
                        pathBox.Enabled = browseButton.Enabled = copyLocalCheck.Enabled = launchButton.Enabled = cancelButton.Enabled = true;
                        copyProgress.Visible = false;
                        statusLabel.ForeColor = Color.FromArgb(255, 118, 108);
                        statusLabel.Text = "Copy failed: " + ex.Message;
                    }));
                }
            }
        }) { IsBackground = true };
        worker.Start();
    }

    internal static void CopyCdAssets(string srcRoot, string dstRoot, Action<int, int> onProgress)
    {
        var files = new List<string>();
        foreach (string sub in new[] { "CMOBASE", "COMANCHE" })
        {
            string srcSub = Path.Combine(srcRoot, sub);
            if (Directory.Exists(srcSub))
                files.AddRange(Directory.GetFiles(srcSub, "*", SearchOption.AllDirectories));
        }
        int total = files.Count;
        int done = 0;
        foreach (string srcFile in files)
        {
            string rel = srcFile.Substring(srcRoot.Length).TrimStart('\\', '/');
            string dstFile = Path.Combine(dstRoot, rel);
            string dstDir = Path.GetDirectoryName(dstFile);
            if (!Directory.Exists(dstDir)) Directory.CreateDirectory(dstDir);
            File.Copy(srcFile, dstFile, true);
            try { File.SetAttributes(dstFile, FileAttributes.Normal); } catch { }
            done++;
            if (onProgress != null && (done == total || (done & 3) == 0))
                onProgress(done, total);
        }
    }
}
