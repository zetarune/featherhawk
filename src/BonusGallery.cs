using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class ComancheMenuWindow
{
    private static readonly string[] GalleryTabs = { "Artwork", "Cockpit", "Skies", "Terrain", "Sprites" };
    private readonly List<string>[] galleryFiles = new List<string>[GalleryTabs.Length];
    private int galleryTab, galleryItem, galleryFrame;
    private string galleryName;
    private CdImage galleryImage;
    private CdSpriteFrame[] galleryFrames;
    private byte[] galleryData, galleryPalette;

    private void IndexGallery()
    {
        if (galleryFiles[0] != null) return;
        for (int i = 0; i < galleryFiles.Length; i++) galleryFiles[i] = new List<string>();
        // Only the mission color layers are pictures. Height fields share the DTA format.
        var missions = catalogs.SelectMany(c => c.Missions);
        var terrain = new HashSet<string>(missions.Select(m => m.ColorFile), StringComparer.OrdinalIgnoreCase);
        var heights = new HashSet<string>(missions.Select(m => m.HeightFile), StringComparer.OrdinalIgnoreCase);
        foreach (string file in assets.FileNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            string name = file.ToUpperInvariant();
            try
            {
                if (name.EndsWith(".DTA"))
                {
                    // The small DTA files are palette carriers, not pictures.
                    using (var reader = new BinaryReader(File.OpenRead(assets.Require(file))))
                    {
                        if (reader.BaseStream.Length < 128) continue;
                        reader.BaseStream.Position = 8;
                        int w = reader.ReadUInt16() + 1, h = reader.ReadUInt16() + 1;
                        if (w < 128 || h < 64) continue;
                        if (terrain.Contains(name)) galleryFiles[3].Add(name);
                        else if (!heights.Contains(name) && !(w >= 512 && w == h))
                            galleryFiles[name.StartsWith("CONSOL") ? 1 : 0].Add(name);
                    }
                }
                else if (name.EndsWith(".RLE"))
                {
                    // Audio and music also use RLE containers. Only show indexed SG sheets.
                    byte[] data = CdImage.ReadKrl(assets.Require(file));
                    if (!CdSpriteLayout.IsSprite(data)) continue;
                    var layout = CdSpriteLayout.Read(data);
                    CdImage.ReadPalette(data, layout.PixelEnd, false);
                    int tab = name.StartsWith("SKY") ? 2 : name == "HUDS.RLE" || name == "CONS.RLE" ? 1 : 4;
                    galleryFiles[tab].Add(name);
                }
            }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void LoadGalleryItem()
    {
        IndexGallery();
        var files = galleryFiles[galleryTab];
        string name = files.Count == 0 ? null : files[galleryItem];
        if (name == galleryName) return;
        galleryName = name;
        galleryImage = null;
        galleryFrames = null;
        galleryData = galleryPalette = null;
        galleryFrame = 0;
        if (name == null) return;
        try
        {
            string path = assets.Require(name);
            if (name.EndsWith(".DTA"))
                galleryImage = CdImage.ReadDta(path);
            else
            {
                galleryData = CdImage.ReadKrl(path);
                var layout = CdSpriteLayout.Read(galleryData);
                galleryPalette = CdImage.ReadPalette(galleryData, layout.PixelEnd, false);
                galleryFrames = layout.Frames;
            }
        }
        catch (InvalidDataException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private Bitmap GalleryPicture()
    {
        if (galleryImage != null) return galleryImage.ToBitmap(galleryTab == 1 ? 255 : -1);
        if (galleryFrames == null) return null;
        var f = galleryFrames[galleryFrame];
        // Single-frame terrain stamps use the reverse dimensions of the sky format.
        if (galleryTab == 4 && galleryFrames.Length == 1)
            return CdImage.CreateBitmap(galleryData, galleryPalette,
                new CdSpriteFrame(f.Height, f.Width, f.Offset, 0, 0), 0);
        var pixels = new byte[f.Width * f.Height];
        if (galleryName == "CONS.RLE" || galleryName == "COMA.RLE" || galleryName == "ZOVE.RLE")
        {
            int src = f.Offset;
            for (int row = f.Height-1; row >= 0; row--)
            for (int plane = 0; plane < 4; plane++)
            for (int x = plane; x < f.Width; x += 4)
                pixels[row*f.Width+x] = galleryData[src++];
            return new CdImage(f.Width, f.Height, pixels, galleryPalette).ToBitmap(0);
        }
        // World sprites are stored in bottom-up columns. Panorama columns run top down.
        for (int y = 0; y < f.Height; y++)
        for (int x = 0; x < f.Width; x++)
            pixels[y*f.Width+x] = galleryData[f.Offset + x*f.Height + (galleryTab == 2 ? y : f.Height-1-y)];
        return new CdImage(f.Width, f.Height, pixels, galleryPalette).ToBitmap(galleryTab == 2 ? -1 : 0);
    }

    private void GalleryLabel(CdImage img, int x, int y, int width, string text, byte ink, byte[] inks, int action = -1)
    {
        if (action >= 0) AddHit(x, y - 3, width, 15, action);
        if (font == null) return;
        font.DrawMenuText(img, x + Math.Max(0, (width - font.MeasureMenuText(text))/2), y, ink, text, inks);
    }

    private Bitmap RenderGallery()
    {
        hitItems.Clear();
        LoadGalleryItem();
        var ui = NewOverlay(bgRah66);
        var inks = CdDebriefText.BuildMenuInks(ui);
        GalleryLabel(ui, 6, 5, 86, "BONUS GALLERY", inks['r'], inks);
        GalleryLabel(ui, 96, 5, 154, galleryName ?? "NO ASSETS", inks['w'], inks);
        GalleryLabel(ui, 260, 5, 54, "Back", inks['b'], inks, 9);
        for (int i = 0; i < GalleryTabs.Length; i++)
        {
            int x = 5 + 62*i;
            if (i == galleryTab) CdDebriefText.DrawHighlightBar(ui, x, 19, 62, 11);
            GalleryLabel(ui, x, 20, 62, GalleryTabs[i], inks[i == galleryTab ? 'y' : 'g'], inks, i);
        }
        int count = galleryFiles[galleryTab].Count;
        int frames = galleryFrames == null ? 1 : galleryFrames.Length;
        GalleryLabel(ui, 4, 209, 49, "Prev", inks['g'], inks, 5);
        GalleryLabel(ui, 53, 209, 54, (count == 0 ? 0 : galleryItem+1) + "/" + count, inks['w'], inks);
        GalleryLabel(ui, 107, 209, 44, "Next", inks['g'], inks, 6);
        if (frames > 1)
        {
            GalleryLabel(ui, 166, 209, 36, "-", inks['g'], inks, 7);
            GalleryLabel(ui, 202, 209, 78, "Frame " + (galleryFrame+1) + "/" + frames, inks['y'], inks);
            GalleryLabel(ui, 280, 209, 36, "+", inks['g'], inks, 8);
        }
        GalleryLabel(ui, 0, 226, 320, "PgUp/PgDn group   L/R image   Up/Dn frame", inks['l'], inks);
        Bitmap output = new Bitmap(960, 720);
        using (var g = Graphics.FromImage(output))
        using (var image = GalleryPicture())
        {
            g.Clear(Color.FromArgb(10,15,20));
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            var stage = new Rectangle(15, 102, 930, 504);
            using (var bg = new SolidBrush(Color.FromArgb(24,33,40))) g.FillRectangle(bg, stage);
            if (image != null)
            {
                double aspect = galleryTab == 4 && frames > 1 && galleryName != "COMA.RLE" && galleryName != "ZOVE.RLE" ? 0.55 : 1.0;
                // One source pixel per 320x240 menu pixel at most. Keep frame sizes
                // proportional as a sprite rotates, and shrink oversized maps to fit.
                double fit = Math.Min(924.0/image.Width, 498.0/(image.Height*aspect));
                double scale = fit < 1 ? fit : Math.Min(3, Math.Floor(fit));
                int w = Math.Max(1, (int)Math.Round(image.Width*scale));
                int h = Math.Max(1, (int)Math.Round(image.Height*scale*aspect));
                g.DrawImage(image, new Rectangle((960-w)/2, 102+(504-h)/2, w, h));
                if (frames == 1)
                    GalleryLabel(ui, 168, 209, 146, image.Width + " x " + image.Height, inks['l'], inks);
            }
            else GalleryLabel(ui, 0, 114, 320, "Image unavailable", inks['o'], inks);
            using (var overlay = ui.ToBitmap(255)) g.DrawImage(overlay, new Rectangle(0, 0, 960, 720));
        }
        return output;
    }

    private void GalleryAction(int action)
    {
        if (action == 9) { HandleBack(); return; }
        LoadGalleryItem();
        if (action < GalleryTabs.Length)
        {
            galleryTab = action;
            galleryItem = galleryFrame = 0;
        }
        else if (action == 5 || action == 6)
        {
            int n = galleryFiles[galleryTab].Count;
            if (n > 0) galleryItem = (galleryItem + n + (action == 5 ? -1 : 1)) % n;
        }
        else if (galleryFrames != null)
        {
            int n = galleryFrames.Length;
            galleryFrame = (galleryFrame + n + (action == 7 ? -1 : 1)) % n;
        }
        MarkDirty();
    }

    private bool GalleryKey(Keys key)
    {
        switch (key)
        {
            case Keys.PageUp: GalleryAction((galleryTab + GalleryTabs.Length - 1) % GalleryTabs.Length); break;
            case Keys.PageDown: GalleryAction((galleryTab + 1) % GalleryTabs.Length); break;
            case Keys.Left: GalleryAction(5); break;
            case Keys.Right: case Keys.Enter: case Keys.Space: GalleryAction(6); break;
            case Keys.Up: GalleryAction(7); break;
            case Keys.Down: GalleryAction(8); break;
            default: return false;
        }
        return true;
    }
}
