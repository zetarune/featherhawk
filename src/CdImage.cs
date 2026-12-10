using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal sealed class CdImage
{
    private const int MaxDecodedBytes = 16 * 1024 * 1024;
    internal readonly int Width, Height;
    internal readonly byte[] Pixels, Palette;

    internal CdImage(int width, int height, byte[] pixels, byte[] palette)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
        Palette = palette;
    }

    internal static CdImage ReadDta(string path)
    {
        byte[] source = File.ReadAllBytes(path);
        if (source.Length < 128 || Encoding.ASCII.GetString(source, 0, 8) != "Kyle DTA")
            throw new InvalidDataException(Path.GetFileName(path) + " has an invalid DTA header.");
        int width = BitConverter.ToUInt16(source, 8) + 1;
        int height = BitConverter.ToUInt16(source, 10) + 1;
        long size = (long)width * height;
        if (size > MaxDecodedBytes)
            throw new InvalidDataException(Path.GetFileName(path) + " exceeds the decoded image limit.");
        int offset = 128;
        var pixels = DecodeRuns(source, ref offset, (int)size);
        return new CdImage(width, height, pixels, ReadPalette(source, offset, true));
    }

    internal Bitmap ToBitmap(int transparentIndex)
    {
        return CreateBitmap(Pixels, Palette, new CdSpriteFrame(Width, Height, 0, 0, 0), transparentIndex);
    }

    internal static Bitmap CreateBitmap(byte[] pixels, byte[] palette, CdSpriteFrame frame, int transparentIndex = -1)
    {
        var colors = new int[256];
        for (int i = 0; i < colors.Length; i++)
        {
            if (i == transparentIndex) continue;
            int r = palette == null ? i : ExpandChannel(palette[i * 3]);
            int g = palette == null ? i : ExpandChannel(palette[i * 3 + 1]);
            int b = palette == null ? i : ExpandChannel(palette[i * 3 + 2]);
            colors[i] = Color.FromArgb(r, g, b).ToArgb();
        }
        var buffer = new int[frame.Width * frame.Height];
        for (int i = 0; i < buffer.Length; i++)
            buffer[i] = colors[pixels[frame.Offset + i]];
        var format = transparentIndex >= 0 ? PixelFormat.Format32bppPArgb : PixelFormat.Format32bppRgb;
        var bitmap = new Bitmap(frame.Width, frame.Height, format);
        var area = new Rectangle(0, 0, frame.Width, frame.Height);
        var bits = bitmap.LockBits(area, ImageLockMode.WriteOnly, format);
        try { Marshal.Copy(buffer, 0, bits.Scan0, buffer.Length); }
        finally { bitmap.UnlockBits(bits); }
        return bitmap;
    }

    private static int ExpandChannel(int value) { return (value << 2) | (value >> 4); }

    internal static CdImage ReadPanorama(string path)
    {
        byte[] source = ReadKrl(path);
        if (!CdSpriteLayout.IsSprite(source))
            throw new InvalidDataException(Path.GetFileName(path) + " is not a single-frame SG image.");
        var layout = CdSpriteLayout.Read(source);
        if (layout.Frames.Length != 1)
            throw new InvalidDataException(Path.GetFileName(path) + " is not a single-frame SG image.");
        var frame = layout.Frames[0];
        var pixels = new byte[frame.Width * frame.Height];
        Buffer.BlockCopy(source, frame.Offset, pixels, 0, pixels.Length);
        return new CdImage(frame.Width, frame.Height, pixels, ReadPalette(source, layout.PixelEnd, false));
    }

    internal static byte[] ReadKrl(string path)
    {
        int trailingBytes;
        return ReadKrl(path, out trailingBytes);
    }

    internal static byte[] ReadKrl(string path, out int trailingBytes)
    {
        byte[] source = File.ReadAllBytes(path);
        string signature = source.Length >= 8 ? Encoding.ASCII.GetString(source, 0, 4) : "";
        if (signature != "KRL0" && signature != "KRL1")
            throw new InvalidDataException(Path.GetFileName(path) + " has an unsupported KRL signature.");
        int size = BitConverter.ToInt32(source, 4);
        if (size < 0 || size > MaxDecodedBytes)
            throw new InvalidDataException(Path.GetFileName(path) + " declares an invalid decoded size.");
        int offset = 8;
        if (signature == "KRL1")
        {
            byte[] decoded = DecodeRuns(source, ref offset, size);
            trailingBytes = source.Length - offset;
            return decoded;
        }
        if (size != source.Length - offset)
            throw new InvalidDataException(Path.GetFileName(path) + " does not match its KRL0 size.");
        var bytes = new byte[size];
        Buffer.BlockCopy(source, offset, bytes, 0, size);
        trailingBytes = 0;
        return bytes;
    }

    internal static byte[] ReadPalette(byte[] source, int offset, bool convertToSixBits)
    {
        if (source.Length - offset < 769 || source[offset] != 12)
            throw new InvalidDataException("Missing or truncated indexed palette.");
        byte[] palette = new byte[768];
        for (int i = 0; i < palette.Length; i++)
        {
            byte component = source[offset + i + 1];
            if (!convertToSixBits && component > 63)
                throw new InvalidDataException("Invalid six-bit SG palette component.");
            palette[i] = convertToSixBits ? (byte)(component >> 2) : component;
        }
        return palette;
    }

    private static byte[] DecodeRuns(byte[] source, ref int offset, int size)
    {
        var output = new byte[size];
        for (int dst = 0; dst < size;)
        {
            if (offset >= source.Length) throw new InvalidDataException("Truncated run-length data.");
            byte value = source[offset++];
            int count = 1;
            if (value >= 0xc0)
            {
                count = value & 63;
                if (count == 0 || count > size - dst || offset >= source.Length)
                    throw new InvalidDataException("Invalid run in indexed image.");
                value = source[offset++];
            }
            for (int end = dst + count; dst < end; dst++) output[dst] = value;
        }
        return output;
    }
}

internal sealed class CdSpriteLayout
{
    internal readonly CdSpriteFrame[] Frames;
    internal readonly int PixelEnd;

    private CdSpriteLayout(CdSpriteFrame[] frames, int pixelEnd)
    {
        Frames = frames;
        PixelEnd = pixelEnd;
    }

    internal static bool IsSprite(byte[] data)
    {
        return data.Length >= 2 && data[0] == 'S' && data[1] == 'G';
    }

    internal static CdSpriteLayout Read(byte[] data)
    {
        if (data.Length < 16 || !IsSprite(data) || data[2] == 0 || data[3] != 0)
            throw new InvalidDataException("Invalid or unsupported SG header.");
        int count = data[2];
        int directoryEnd = 8 + count * 8;
        int pixelEnd = BitConverter.ToInt32(data, 4);
        if (pixelEnd < directoryEnd || pixelEnd > data.Length)
            throw new InvalidDataException("SG frame directory or pixel range exceeds its bounds.");
        var frames = new CdSpriteFrame[count];
        for (int i = 0; i < count; i++)
        {
            int entry = 8 + i * 8;
            int width = count == 1 ? BitConverter.ToUInt16(data, entry + 2) : data[entry];
            int height = count == 1 ? BitConverter.ToUInt16(data, entry) : data[entry + 1];
            int offset = BitConverter.ToInt32(data, entry + 4);
            if (width == 0 || height == 0 || offset < directoryEnd ||
                offset + (long)width * height > pixelEnd)
                throw new InvalidDataException("SG frame " + i + " exceeds its pixel range.");
            frames[i] = new CdSpriteFrame(width, height, offset,
                count == 1 ? 0 : data[entry + 2], count == 1 ? 0 : data[entry + 3]);
        }
        return new CdSpriteLayout(frames, pixelEnd);
    }
}

internal sealed class CdSpriteFrame
{
    internal readonly int Width, Height, Offset, PivotX, PivotY;

    internal CdSpriteFrame(int width, int height, int offset, int pivotX, int pivotY)
    {
        Width = width;
        Height = height;
        Offset = offset;
        PivotX = pivotX;
        PivotY = pivotY;
    }
}

internal static class CdSoundBank
{
    // Sound Blaster time constant A6h sets one mono sample per 90 microseconds.
    private const int SampleRate = 11111;

    internal static byte[] ReadWave(string path, int sample, bool rawSamples = false, int? playbackIncrement = null)
    {
        byte[] bank = CdImage.ReadKrl(path);
        if (bank.Length < 8 || bank[0] != 'K' || bank[1] != '1')
            throw new InvalidDataException("Invalid K1 sound bank.");
        int entries = BitConverter.ToUInt16(bank, 2);
        int directoryEnd = 4 + entries * 4;
        if (directoryEnd > bank.Length || sample < 0 || sample >= entries)
            throw new InvalidDataException("K1 sound bank entry is out of range.");
        int start = BitConverter.ToInt32(bank, 4 + sample * 4);
        int end = sample + 1 == entries ? bank.Length : BitConverter.ToInt32(bank, 8 + sample * 4);
        if (start < directoryEnd || end > bank.Length || end - (long)start < 5)
            throw new InvalidDataException("K1 sample is outside the sound bank.");
        int limit = BitConverter.ToUInt16(bank, start);
        int increment = BitConverter.ToUInt16(bank, start + 2);
        if (limit <= 4 || limit >= end - start || increment == 0)
            throw new InvalidDataException("K1 sample length or playback increment is invalid.");
        if (rawSamples) increment = 1 << 16;
        if (playbackIncrement.HasValue) increment = playbackIncrement.Value;
        int outputLength = (int)((((long)(limit - 4) << 16) + increment - 1) / increment);
        if (outputLength > 16 * 1024 * 1024)
            throw new InvalidDataException("K1 sample exceeds the decoded sound limit.");

        using (var output = new MemoryStream(44 + outputLength + (outputLength & 1)))
        using (var writer = new BinaryWriter(output))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + outputLength + (outputLength & 1));
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(SampleRate);
            writer.Write(SampleRate);
            writer.Write((short)1);
            writer.Write((short)8);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(outputLength);
            long phase = 4L << 16;
            for (int i = 0; i < outputLength; i++, phase += increment)
                writer.Write(bank[start + (int)(phase >> 16)]);
            if ((outputLength & 1) != 0) writer.Write((byte)0);
            return output.ToArray();
        }
    }
}

internal static class CdTimer
{
    private const int InputFrequency = 1193182;
    private const int Divisor = 0x47b4;
    internal const double TicksPerSecond = (double)InputFrequency / Divisor;

    internal static int AdvanceRandom(int state)
    {
        uint mixed = unchecked(((uint)state ^ 0xa50a50a0u) + 0x50a05u);
        return unchecked((int)((mixed >> 3) | (mixed << 29)));
    }
}

internal sealed class CdMusicSequence
{
    internal struct Event
    {
        internal readonly int Tick, Message;
        internal Event(int tick, int message) { Tick = tick; Message = message; }
    }

    internal const double TicksPerSecond = CdTimer.TicksPerSecond;
    private const int ChannelTableOffset = 0x3236d;
    private const int PatchTableOffset = 0x323af;
    private const int CdPatchVolume = 128;
    private static readonly byte[] DefaultChannels = { 1, 2, 3, 4, 5, 6, 7, 8, 0, 9 };
    internal readonly Event[] Events;
    internal readonly int Duration;

    private CdMusicSequence(Event[] events, int duration) { Events = events; Duration = duration; }

    internal static CdMusicSequence Read(string path, string executable = null, int musicGain = 250)
    {
        byte[] raw = File.ReadAllBytes(path);
        byte[] bytes = (raw.Length >= 3 && raw[0] == (byte)'M' && raw[1] == (byte)'S' && raw[2] == (byte)'3')
            ? raw : CdImage.ReadKrl(path);
        if (bytes.Length < 51 || Encoding.ASCII.GetString(bytes, 0, 3) != "MS3")
            throw new InvalidDataException("Invalid CD sequence header.");
        var events = new System.Collections.Generic.List<Event>();
        var notes = new int[10];
        var pitchOffsets = new int[10];
        var sentPitchOffsets = new int[10];
        byte[] driver = CdExecutableData.ReadPrefix(executable, PatchTableOffset + 128);
        byte[] channels = DefaultChannels;
        if (driver != null)
        {
            channels = new byte[10];
            Buffer.BlockCopy(driver, ChannelTableOffset, channels, 0, channels.Length);
        }
        for (int i = 0; i < notes.Length; i++)
        {
            notes[i] = -1;
            int midi = channels[i];
            if (midi == 0) continue;
            if (midi != 9)
            {
                events.Add(new Event(0, Control(midi, 0, 127)));
                events.Add(new Event(0, Control(midi, 101, 0)));
                events.Add(new Event(0, Control(midi, 100, 0)));
                events.Add(new Event(0, Control(midi, 6, 12)));
                events.Add(new Event(0, Control(midi, 101, 127)));
                events.Add(new Event(0, Control(midi, 100, 127)));
            }
            events.Add(new Event(0, Program(driver, midi, bytes[32 + i])));
        }
        int tick = 0, offset = 48;
        while (offset < bytes.Length)
        {
            int status = bytes[offset++];
            if (status == 0xff && offset + 1 < bytes.Length && bytes[offset] == 0x2f)
            {
                FlushBends(events, channels, tick, pitchOffsets, sentPitchOffsets);
                return new CdMusicSequence(events.ToArray(), Math.Max(1, tick));
            }
            int command = status & 0xf0, channel = status & 15;
            if (command < 0x80 || command > 0xe0)
                throw new InvalidDataException("Unsupported CD music event.");
            int first = command == 0x80 ? 0 : ReadByte(bytes, ref offset);
            int second = command == 0x90 || command == 0xb0 ? ReadByte(bytes, ref offset) : 0;
            if (command == 0x80 || command == 0x90)
            {
                int visited = 0;
                while (channel < notes.Length && (visited & (1 << channel)) == 0)
                {
                    visited |= 1 << channel;
                    int midi = channels[channel];
                    if (midi != 0 && notes[channel] >= 0)
                        events.Add(new Event(tick, (0x80 | midi) | (notes[channel] << 8) | (64 << 16)));
                    notes[channel] = -1;
                    if (midi != 0 && command == 0x90 && first != 0)
                    {
                        int note = first & 127;
                        int velocity = NoteVelocity(second, CdPatchVolume, musicGain);
                        notes[channel] = note;
                        events.Add(new Event(tick, (0x90 | midi) | (note << 8) | (velocity << 16)));
                        sentPitchOffsets[channel] = -1;
                    }
                    channel = bytes[16 + channel] - 1;
                    if (channel < 0) break;
                }
            }
            else if (channel < notes.Length && channels[channel] != 0)
            {
                int midi = channels[channel];
                if (command == 0xc0) events.Add(new Event(tick, Program(driver, midi, first)));
                else if (command == 0xe0)
                    pitchOffsets[channel] = first;
            }
            int delay = ReadByte(bytes, ref offset);
            if ((delay & 128) != 0) delay = ((delay & 127) << 7) | ReadByte(bytes, ref offset);
            if (delay > 0) FlushBends(events, channels, tick, pitchOffsets, sentPitchOffsets);
            tick += delay;
        }
        throw new InvalidDataException("CD music track is missing its end event.");
    }

    private static int Control(int channel, int controller, int value)
    {
        return (0xb0 | channel) | (controller << 8) | (value << 16);
    }

    internal static int NoteVelocity(int velocity, int patchVolume, int musicGain)
    {
        int scaledVolume = ((patchVolume * musicGain) >> 8) + 1;
        return Math.Min(127, (scaledVolume * ((velocity << 1) & 255)) >> 8);
    }

    internal static int PitchBend(int offset)
    {
        return (((24 + offset) & 255) * 340) & 0x3fff;
    }

    private static void FlushBends(System.Collections.Generic.List<Event> events, byte[] channels,
        int tick, int[] pitchOffsets, int[] sentPitchOffsets)
    {
        // The CD driver processes every command for the tick before writing channel pitch.
        for (int channel = channels.Length - 1; channel >= 0; channel--)
        {
            if (pitchOffsets[channel] == sentPitchOffsets[channel]) continue;
            int bend = PitchBend(pitchOffsets[channel]);
            events.Add(new Event(tick, (0xe0 | channels[channel]) | ((bend & 127) << 8) | ((bend >> 7) << 16)));
            sentPitchOffsets[channel] = pitchOffsets[channel];
        }
    }

    private static int Program(byte[] driver, int channel, int patch)
    {
        patch &= 127;
        int program = driver == null ? patch : (driver[PatchTableOffset + patch] - 1) & 127;
        return (0xc0 | channel) | (program << 8);
    }

    private static int ReadByte(byte[] data, ref int offset)
    {
        if (offset >= data.Length) throw new InvalidDataException("Truncated CD music event.");
        return data[offset++];
    }
}

internal sealed class CdSpriteScale
{
    internal const int ScaleCount = 128;
    private const int ScalePointers = 0x1fc9c;
    private const int ScaleData = 0x2009c;
    private const int PrefixBytes = 0x2215b;
    private readonly byte[] image;

    private CdSpriteScale(byte[] image) { this.image = image; }

    internal static CdSpriteScale Read(string path)
    {
        byte[] image = CdExecutableData.ReadPrefix(path, PrefixBytes);
        return image == null ? null : new CdSpriteScale(image);
    }

    internal int ScaledPivot(int scale, int pivot)
    {
        int start = SampleStart(scale);
        int position = 0, step = 0;
        int anchor = Math.Abs(pivot);
        while (position <= anchor) position += image[start + step++];
        int index = step - 1;
        return pivot < 0 ? -index : index;
    }

    internal int[] Samples(int scale, int length)
    {
        int start = SampleStart(scale);
        int position = 0, step = 0;
        var samples = new List<int>(length);
        while (position < length)
        {
            samples.Add(position);
            position += image[start + step++];
        }
        return samples.ToArray();
    }

    private int SampleStart(int scale)
    {
        if (scale < 0 || scale >= ScaleCount) throw new ArgumentOutOfRangeException("scale");
        return ScaleData + BitConverter.ToInt32(image, ScalePointers + scale * 4);
    }
}

internal sealed class CdDebriefText
{
    private const int DataSegment = 0x1800;
    private const int FontBase = DataSegment + 0x2a47d;
    private const int Labels = DataSegment + 0x2ba85;
    private readonly byte[] executable;

    private CdDebriefText(byte[] executable) { this.executable = executable; }

    internal static CdDebriefText Read(string path)
    {
        byte[] image = CdExecutableData.ReadPrefix(path, DataSegment + 0x2bb84);
        return image == null ? null : new CdDebriefText(image);
    }

    internal void Draw(CdImage image, CdFlightDebrief result, bool succeeded, bool aircraftLost, bool fuelExhausted)
    {
        DrawPanel(image);
        byte orange = ScreenColor(image, 63, 32, 16);
        byte green = ScreenColor(image, 16, 63, 16);
        byte blue = ScreenColor(image, 16, 48, 63);
        // The VGA text cursor starts at plane 1, byte 8, row 38 of the visible screen.
        int x = (image.Width - 320) / 2 + 33;
        DrawLine(image, x, 38, orange, ReadText(Labels + 2, 15) + Number(result.Score, 8, '\u00fc'));
        DrawPercent(image, x, 62, 0x2baa4, result.SurvivalPercent, green);
        DrawPercent(image, x, 74, 0x2babe, result.ObjectivesPercent, green);
        DrawPercent(image, x, 86, 0x2bade, result.EnemyPercent, green);
        DrawPercent(image, x, 98, 0x2baf8, result.WeaponsPercent, green);
        DrawPercent(image, x, 110, 0x2bb12, result.FuelPercent, green);
        int status;
        if (result.CampaignSetback)
            status = 0x2ba27;
        else if (aircraftLost)
        {
            if (result.Sunk) status = 0x2ba56;
            else status = result.EnemiesRemaining > 3 ? 0x2b99a : 0x2b96b;
        }
        else if (succeeded)
            status = result.EscortLost ? 0x2b9c9 : 0x2b90d;
        else
            status = fuelExhausted ? 0x2b9f8 : 0x2b93c;
        DrawLine(image, x, 134, orange, ReadText(DataSegment + status));
        DrawLine(image, x, 158, blue, ReadText(DataSegment + 0x2bb5c).Replace("|b", ""));
    }

    private static byte ScreenColor(CdImage image, int red, int green, int blue)
    {
        return MissionPalette.Nearest(image.Palette, red, green, blue, 255, first: 0);
    }

    internal Bitmap DrawPilotAwards(byte[] palette, string awards)
    {
        byte red = MissionPalette.Nearest(palette, 63, 16, 16, 255, first: 0);
        byte purple = MissionPalette.Nearest(palette, 63, 16, 63, 255, first: 0);
        byte white = MissionPalette.Nearest(palette, 63, 63, 63, 255, first: 0);
        byte blue = MissionPalette.Nearest(palette, 16, 48, 63, 255, first: 0);
        byte orange = MissionPalette.Nearest(palette, 63, 32, 16, 255, first: 0);
        byte[] colors = { 0, red, purple, white, blue, orange, red, purple, blue, orange, red };
        const int glyphWidth = 6, height = 10;
        int width = glyphWidth * awards.Length;
        var pixels = new byte[width * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 255;
        var strip = new CdImage(width, height, pixels, palette);
        for (int i = 0; i < awards.Length; i++)
            DrawLine(strip, i * glyphWidth, 0, colors[awards[i]], awards[i].ToString());
        return strip.ToBitmap(255);
    }

    internal string WrapBriefing(string briefing)
    {
        // Catalog text stores paragraphs with '^'. DOS uses the same proportional
        // glyph advances for wrapping, including the bytes of inline color commands.
        const int lineWidth = 280;
        var encoding = Encoding.GetEncoding(437);
        byte[] source = encoding.GetBytes(briefing);
        char[] decoded = encoding.GetChars(source);
        var text = new StringBuilder();
        int width = 0, breakAt = -1, resumeAt = 0;
        byte previous = 32;
        for (int i = 0; i < source.Length; i++)
        {
            byte character = source[i];
            if (character == 10 || (character < 32 && previous == 32)) continue;
            if (character < 32) character = 32;
            if (character == 32)
            {
                breakAt = text.Length;
                resumeAt = i;
            }
            previous = character;
            if (character == '^')
            {
                text.Append('\n');
                width = 0;
                breakAt = -1;
                previous = 32;
                continue;
            }
            text.Append(character == 32 ? ' ' : decoded[i]);
            width += executable[FontBase + 8 + character];
            if (width <= lineWidth) continue;
            if (breakAt >= 0)
            {
                text.Length = breakAt;
                i = resumeAt;
            }
            text.Append('\n');
            width = 0;
            breakAt = -1;
        }
        return text.ToString();
    }

    internal Bitmap DrawBriefing(byte[] palette, string wrappedBriefing)
    {
        const int width = 281, rowPitch = 12;
        string[] lines = wrappedBriefing.Split('\n');
        int height = lines.Length * rowPitch;
        var pixels = new byte[width * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 255;
        var image = new CdImage(width, height, pixels, palette);
        var inks = new byte[256];
        byte white = ScreenColor(image, 63, 63, 63);
        for (int i = 0; i < inks.Length; i++) inks[i] = white;
        inks['g'] = ScreenColor(image, 16, 63, 16);
        inks['r'] = ScreenColor(image, 63, 16, 16);
        inks['b'] = ScreenColor(image, 16, 48, 63);
        inks['p'] = ScreenColor(image, 63, 16, 63);
        inks['y'] = ScreenColor(image, 63, 56, 16);
        inks['o'] = ScreenColor(image, 63, 32, 16);
        inks['d'] = ScreenColor(image, 28, 28, 28);
        inks['l'] = ScreenColor(image, 40, 40, 40);
        byte ink = inks['g'];
        var source = Encoding.GetEncoding(437);
        var glyphs = Encoding.GetEncoding(28591);
        for (int row = 0; row < lines.Length; row++)
            ink = DrawLine(image, 0, row * rowPitch, ink, glyphs.GetString(source.GetBytes(lines[row])), inks);
        return image.ToBitmap(255);
    }

    internal static void DrawMenuPanel(CdImage image, int left, int top, int width, int height, bool striped = false)
    {
        int right = Math.Min(image.Width - 1, left + width - 1);
        int bottom = Math.Min(image.Height - 1, top + height - 1);
        left = Math.Max(0, left);
        top = Math.Max(0, top);
        if (right <= left + 2 || bottom <= top + 2) return;

        byte middle = ScreenColor(image, 28, 28, 28);
        byte dark = ScreenColor(image, 14, 14, 14);
        var shade = new byte[256];
        var deep = new byte[256];
        for (int index = 0; index < 256; index++)
        {
            int c = index * 3;
            int r = image.Palette[c], g = image.Palette[c + 1], b = image.Palette[c + 2];
            shade[index] = ScreenColor(image, (r * 2 + 2) / 5, (g * 2 + 2) / 5, (b * 2 + 2) / 5);
            deep[index] = ScreenColor(image, r / 6, g / 6, b / 6);
        }
        for (int y = top + 1; y < bottom; y++)
        {
            int row = y * image.Width;
            for (int x = left + 1; x < right; x++)
            {
                bool louver = striped && ((x & 3) == 0 || (x & 3) == 3);
                image.Pixels[row + x] = louver ? deep[image.Pixels[row + x]] : shade[image.Pixels[row + x]];
            }
        }
        for (int x = left; x < right; x++) image.Pixels[top * image.Width + x] = middle;
        for (int x = left; x <= right; x++) image.Pixels[bottom * image.Width + x] = dark;
        for (int y = top; y < bottom; y++) image.Pixels[y * image.Width + left] = middle;
        for (int y = top + 1; y <= bottom; y++) image.Pixels[y * image.Width + right] = dark;
        // 2px exterior drop shadow
        for (int sy = bottom + 1; sy <= Math.Min(image.Height - 1, bottom + 2); sy++)
            for (int x = left + 2; x <= Math.Min(image.Width - 1, right + 2); x++)
                image.Pixels[sy * image.Width + x] = 0;
        for (int y = top + 2; y <= bottom; y++)
            for (int sx = right + 1; sx <= Math.Min(image.Width - 1, right + 2); sx++)
                image.Pixels[y * image.Width + sx] = 0;
    }

    private static byte MenuColor(CdImage image, int red, int green, int blue)
    {
        return MissionPalette.Nearest(image.Palette, red, green, blue, 254, first: 0);
    }

    internal static void DrawSolidBox(CdImage image, int left, int top, int width, int height)
    {
        int right = Math.Min(image.Width - 1, left + width - 1);
        int bottom = Math.Min(image.Height - 1, top + height - 1);
        left = Math.Max(0, left);
        top = Math.Max(0, top);
        if (right <= left + 2 || bottom <= top + 2) return;
        byte middle = MenuColor(image, 36, 36, 36);
        byte dark = MenuColor(image, 16, 16, 16);
        for (int y = top + 1; y < bottom; y++)
            Array.Clear(image.Pixels, y * image.Width + left + 1, right - left - 1);
        for (int x = left; x < right; x++) image.Pixels[top * image.Width + x] = middle;
        for (int x = left; x <= right; x++) image.Pixels[bottom * image.Width + x] = dark;
        for (int y = top; y < bottom; y++) image.Pixels[y * image.Width + left] = middle;
        for (int y = top + 1; y <= bottom; y++) image.Pixels[y * image.Width + right] = dark;
        for (int sy = bottom + 1; sy <= Math.Min(image.Height - 1, bottom + 2); sy++)
            for (int x = left + 2; x <= Math.Min(image.Width - 1, right + 2); x++)
                image.Pixels[sy * image.Width + x] = 0;
        for (int y = top + 2; y <= bottom; y++)
            for (int sx = right + 1; sx <= Math.Min(image.Width - 1, right + 2); sx++)
                image.Pixels[y * image.Width + sx] = 0;
    }

    internal static void DrawHighlightBar(CdImage image, int left, int top, int width, int height)
    {
        byte bar = MenuColor(image, 42, 42, 42);
        int x0 = Math.Max(0, left), x1 = Math.Min(image.Width - 1, left + width - 1);
        int y0 = Math.Max(0, top), y1 = Math.Min(image.Height - 1, top + height - 1);
        for (int y = y0; y <= y1; y++)
        {
            int row = y * image.Width;
            for (int x = x0; x <= x1; x++) image.Pixels[row + x] = bar;
        }
    }

    internal static byte[] BuildMenuInks(CdImage image)
    {
        var inks = new byte[256];
        byte white = MenuColor(image, 63, 63, 63);
        for (int i = 0; i < inks.Length; i++) inks[i] = white;
        inks['w'] = white;
        inks['g'] = MenuColor(image, 16, 63, 16);
        inks['r'] = MenuColor(image, 63, 16, 16);
        inks['b'] = MenuColor(image, 16, 48, 63);
        inks['p'] = MenuColor(image, 63, 16, 63);
        inks['y'] = MenuColor(image, 63, 56, 16);
        inks['o'] = MenuColor(image, 63, 32, 16);
        inks['d'] = MenuColor(image, 28, 28, 28);
        inks['l'] = MenuColor(image, 44, 44, 44);
        return inks;
    }

    internal byte DrawMenuText(CdImage image, int x, int y, byte defaultColor, string text, byte[] inks)
    {
        if (string.IsNullOrEmpty(text)) return defaultColor;
        var source = Encoding.GetEncoding(437);
        var glyphs = Encoding.GetEncoding(28591);
        return DrawLine(image, x, y, defaultColor, glyphs.GetString(source.GetBytes(text)), inks);
    }

    internal void DrawAwardGlyphs(CdImage image, int x, int y, string awards)
    {
        if (string.IsNullOrEmpty(awards)) return;
        byte red = MenuColor(image, 63, 16, 16);
        byte purple = MenuColor(image, 63, 16, 63);
        byte white = MenuColor(image, 63, 63, 63);
        byte blue = MenuColor(image, 16, 48, 63);
        byte orange = MenuColor(image, 63, 32, 16);
        byte[] colors = { 0, red, purple, white, blue, orange, red, purple, blue, orange, red };
        for (int i = 0; i < awards.Length; i++)
        {
            char g = awards[i];
            if (g >= 1 && g <= 10)
                DrawLine(image, x + i * 6, y, colors[g], g.ToString());
        }
    }

    internal int MeasureMenuText(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var source = Encoding.GetEncoding(437);
        byte[] bytes = source.GetBytes(text);
        int w = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            byte c = bytes[i];
            if (c == (byte)'|' && i + 1 < bytes.Length) { i++; continue; }
            if (c == 0xfc) continue;
            if (c == 0xfd) { w += 6; continue; }
            w += executable[FontBase + 8 + c];
        }
        return w;
    }

    internal static void DrawPanel(CdImage image)
    {
        const int top = 30, bottom = 189;
        // The VGA procedure starts four planar bytes into the visible page and spans 72 bytes.
        int left = (image.Width - 320) / 2 + 16;
        int right = left + 287;
        byte middle = ScreenColor(image, 28, 28, 28);
        byte dark = ScreenColor(image, 16, 16, 16);
        var shade = new byte[256];
        for (int index = 0; index < shade.Length; index++)
        {
            int color = index * 3;
            shade[index] = ScreenColor(image, (image.Palette[color] + 1) / 2,
                (image.Palette[color + 1] + 1) / 2, (image.Palette[color + 2] + 1) / 2);
        }
        for (int y = top + 1; y < bottom; y++)
        for (int x = left; x <= right; x++)
        {
            int pixel = y * image.Width + x;
            image.Pixels[pixel] = shade[image.Pixels[pixel]];
        }

        int start = top * image.Width + left;
        for (int x = 0; x < 287; x++) image.Pixels[start + x] = middle;
        start = bottom * image.Width + left;
        for (int x = 0; x < 288; x++) image.Pixels[start + x] = dark;
        for (int y = bottom + 1; y <= bottom + 2; y++)
            Array.Clear(image.Pixels, y * image.Width + left + 1, 287);
        for (int y = top; y < bottom; y++)
            image.Pixels[y * image.Width + left] = middle;
        for (int y = top + 1; y <= bottom; y++)
        {
            image.Pixels[y * image.Width + right - 1] = dark;
            image.Pixels[y * image.Width + right] = 0;
        }
    }

    private static string Number(int value, int width, char padding)
    {
        return value.ToString(CultureInfo.InvariantCulture).PadLeft(width, padding);
    }

    private void DrawPercent(CdImage image, int x, int y, int label, int percent, byte color)
    {
        DrawLine(image, x, y, color, Number(percent, 3, '\u00fd') + ReadText(DataSegment + label + 3));
    }

    private string ReadText(int offset, int length = Int32.MaxValue)
    {
        int end = offset;
        while (end - offset < length && executable[end] != 0) end++;
        return Encoding.GetEncoding(28591).GetString(executable, offset, end - offset);
    }

    private byte DrawLine(CdImage image, int x, int y, byte color, string text, byte[] inks = null)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char character = text[i];
            if (inks != null && character == '|')
            {
                if (i + 1 < text.Length) color = inks[text[++i]];
                continue;
            }
            if (character == 0xfc) continue;
            if (character == 0xfd) { x += 6; continue; }
            int width = executable[FontBase + 8 + character];
            int column = FontBase + BitConverter.ToUInt16(executable, FontBase + 264 + character * 2);
            for (int dx = 0; dx < width; dx++, column += 4)
            {
                uint rows = BitConverter.ToUInt32(executable, column);
                for (int dy = 0; dy < 10; dy++, rows >>= 2)
                {
                    if ((rows & 3) == 0 || x + dx >= image.Width || y + dy >= image.Height) continue;
                    image.Pixels[(y + dy) * image.Width + x + dx] = (rows & 2) != 0 ? (byte)0 : color;
                }
            }
            x += width;
        }
        return color;
    }
}

internal static class CdExecutableData
{
    internal static byte[] ReadPrefix(string path, int size)
    {
        if (path == null) return null;
        byte[] packed = File.ReadAllBytes(path);
        using (var hash = SHA256.Create())
        {
            string fingerprint = BitConverter.ToString(hash.ComputeHash(packed)).Replace("-", "");
            if (fingerprint != "1FB8EC4023D8727A644685D49BE64CA608BC2BDC12431CB4A00D6A0E8E653F4D") return null;
        }
        return new LzExePrefix(packed).Read(size);
    }

    private sealed class LzExePrefix
    {
        private readonly byte[] packed;
        private int cursor, flags, remaining = 16;

        internal LzExePrefix(byte[] packed)
        {
            this.packed = packed;
            cursor = BitConverter.ToUInt16(packed, 8) * 16;
            flags = Word();
        }

        private int Byte()
        {
            if (cursor >= packed.Length) throw new InvalidDataException("Truncated CD executable data.");
            return packed[cursor++];
        }

        private int Word() { return Byte() | (Byte() << 8); }

        private int Bit()
        {
            int value = flags & 1;
            flags >>= 1;
            if (--remaining == 0)
            {
                flags = Word();
                remaining = 16;
            }
            return value;
        }

        internal byte[] Read(int length)
        {
            var output = new byte[length];
            int written = 0;
            while (written < output.Length)
            {
                if (Bit() == 1)
                {
                    output[written++] = (byte)Byte();
                    continue;
                }

                int offset, count;
                if (Bit() == 1)
                {
                    int low = Byte(), control = Byte();
                    offset = low + ((control & 0xf8) << 5) - 8192;
                    count = (control & 7) + 2;
                    if (count == 2)
                    {
                        int extension = Byte();
                        if (extension == 0) throw new InvalidDataException("CD executable ended before the requested data.");
                        if (extension == 1) continue;
                        count = extension + 1;
                    }
                }
                else
                {
                    count = 2 + 2 * Bit() + Bit();
                    offset = Byte() - 256;
                }

                if (written + offset < 0) throw new InvalidDataException("Invalid CD executable back-reference.");
                for (int i = 0; i < count && written < output.Length; i++, written++)
                    output[written] = output[written + offset];
            }
            return output;
        }
    }
}
