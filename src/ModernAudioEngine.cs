using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MeltySynth;

internal enum MusicSynthMode
{
    SoundFont = 0,
    Opl3Fm = 1,
    WindowsMidi = 2
}

internal static class Mt32PatchMap
{
    // Official Roland SC-55 Bank 127 (MT-32 -> General MIDI Program 0..127) mapping.
    // Used when a SoundFont does not define Bank 127 natively (e.g., GeneralUser GS).
    internal static readonly byte[] ToGm = {
        // 0..15: Pianos & Chromatic Percussion
        0, 1, 2, 4, 4, 5, 5, 3, 16, 17, 18, 16, 19, 19, 21, 22,
        // 16..31: Harpsichord, Clavi, Celesta, Organs, Strings/Choir pads
        6, 6, 6, 7, 7, 7, 8, 8, 62, 62, 63, 63, 38, 38, 39, 39,
        // 32..47: Synth Brass, Fantasy, Bells, Strings
        88, 95, 52, 92, 97, 99, 14, 54, 102, 96, 53, 102, 81, 100, 14, 80,
        // 48..63: Strings, Harp, Guitar, Bass
        48, 48, 49, 45, 40, 40, 42, 42, 43, 46, 24, 25, 26, 27, 28, 30,
        // 64..79: Basses, Winds, Brass
        32, 32, 33, 34, 35, 36, 36, 37, 73, 73, 72, 74, 75, 64, 65, 66,
        // 80..95: Reeds, Brass
        67, 71, 71, 68, 68, 69, 70, 22, 56, 56, 57, 57, 60, 60, 58, 61,
        // 96..111: Brass, Percussion, Ethnic
        61, 11, 11, 12, 12, 13, 14, 9, 14, 105, 106, 104, 107, 108, 109, 110,
        // 112..127: Percussive & Sound FX
        47, 117, 116, 118, 115, 114, 119, 125, 121, 120, 122, 123, 124, 126, 127, 127
    };
}

internal sealed class Opl3FmSynth
{
    private struct FmPatch
    {
        public byte ModMult, CarMult; // frequency multipliers (0=0.5, 1=1, 2=2, 3=3, 4=4, ...)
        public float ModIndex;        // modulation depth in radians
        public float Feedback;        // modulator self-feedback
        public byte ModWave, CarWave; // 0=sine, 1=half-sine, 2=abs-sine, 3=pulse-sine, 4=even-sine, 5=saw
        public float Attack, Decay, Sustain, Release;
        public float ModDecay, ModSustain;
        public bool Additive;
    }

    private sealed class Voice
    {
        public bool Active, Released;
        public int Channel, Note;
        public float Velocity, PanL, PanR;
        public double ModPhase, CarPhase, BaseFreq;
        public float PrevMod;
        public float Env, ModEnv;
        public int Stage; // 0=attack, 1=decay, 2=sustain, 3=release
        public FmPatch Patch;
        public bool IsDrum;
        public int DrumKind;
        public uint NoiseState;
        public long Age;
    }

    private readonly int sampleRate;
    private readonly Voice[] voices = new Voice[24];
    private readonly int[] channelProgram = new int[16];
    private readonly float[] channelVol = new float[16];
    private readonly float[] channelPan = new float[16];
    private readonly float[] channelPitchFactor = new float[16];
    private readonly int[] channelBank = new int[16];
    private long voiceCounter;

    // Tiny reverb/chorus comb for stereo warmth even in OPL3 mode
    private readonly float[] delayL, delayR;
    private int delayPos;

    private static readonly float[] MultTable = { 0.5f, 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f, 10f, 10f, 12f, 12f, 15f, 15f };

    internal Opl3FmSynth(int sampleRate)
    {
        this.sampleRate = sampleRate;
        for (int i = 0; i < voices.Length; i++) voices[i] = new Voice();
        delayL = new float[(int)(sampleRate * 0.037)];
        delayR = new float[(int)(sampleRate * 0.043)];
        Reset();
    }

    internal void Reset()
    {
        for (int i = 0; i < 16; i++)
        {
            channelProgram[i] = 0;
            channelVol[i] = 0.85f;
            channelPan[i] = 0.5f;
            channelPitchFactor[i] = 1f;
            channelBank[i] = 0;
        }
        foreach (var v in voices) v.Active = false;
        Array.Clear(delayL, 0, delayL.Length);
        Array.Clear(delayR, 0, delayR.Length);
    }

    internal void ProcessMidiMessage(int channel, int command, int data1, int data2)
    {
        if (channel < 0 || channel >= 16) return;
        switch (command)
        {
            case 0x80:
                NoteOff(channel, data1);
                break;
            case 0x90:
                if (data2 == 0) NoteOff(channel, data1);
                else NoteOn(channel, data1, data2);
                break;
            case 0xB0:
                if (data1 == 0) channelBank[channel] = data2;
                else if (data1 == 7) channelVol[channel] = data2 / 127f;
                else if (data1 == 10) channelPan[channel] = data2 / 127f;
                else if (data1 == 120 || data1 == 123) AllNotesOff(channel);
                break;
            case 0xC0:
                channelProgram[channel] = data1 & 127;
                break;
            case 0xE0:
                int bend = ((data2 << 7) | data1) - 8192;
                // Comanche sets pitch bend range to +-12 semitones via RPN 0
                double semitones = (bend / 8192.0) * 12.0;
                channelPitchFactor[channel] = (float)Math.Pow(2.0, semitones / 12.0);
                break;
        }
    }

    internal void AllNotesOff(int channel = -1)
    {
        foreach (var v in voices)
            if (v.Active && (channel < 0 || v.Channel == channel))
            {
                v.Released = true;
                v.Stage = 3;
            }
    }

    private void NoteOff(int channel, int note)
    {
        foreach (var v in voices)
            if (v.Active && !v.Released && v.Channel == channel && v.Note == note)
            {
                v.Released = true;
                v.Stage = 3;
            }
    }

    private void NoteOn(int channel, int note, int vel)
    {
        Voice v = null;
        for (int i = 0; i < voices.Length; i++)
            if (!voices[i].Active) { v = voices[i]; break; }
        if (v == null)
        {
            // Steal oldest released or oldest voice
            v = voices[0];
            for (int i = 1; i < voices.Length; i++)
                if ((voices[i].Released && !v.Released) || (voices[i].Released == v.Released && voices[i].Age < v.Age))
                    v = voices[i];
        }

        v.Active = true;
        v.Released = false;
        v.Channel = channel;
        v.Note = note;
        v.Velocity = (vel / 127f) * (vel / 127f * 0.45f + 0.55f);
        float pan = channel == 9 ? 0.5f : channelPan[channel];
        // Slight per-channel stereo spread for rich OPL3 stereo soundstage
        float spread = ((channel % 5) - 2) * 0.09f;
        pan = Math.Max(0.1f, Math.Min(0.9f, pan + spread));
        v.PanL = (float)Math.Cos(pan * Math.PI * 0.5);
        v.PanR = (float)Math.Sin(pan * Math.PI * 0.5);
        v.ModPhase = 0;
        v.CarPhase = 0;
        v.PrevMod = 0;
        v.Env = 0.001f;
        v.ModEnv = 1f;
        v.Stage = 0;
        v.Age = ++voiceCounter;
        v.NoiseState = (uint)(0x12345678 ^ (note * 2654435761u) ^ (uint)voiceCounter);

        if (channel == 9)
        {
            v.IsDrum = true;
            SetupDrumVoice(v, note);
        }
        else
        {
            v.IsDrum = false;
            int gm = channelBank[channel] == 127 ? Mt32PatchMap.ToGm[channelProgram[channel] & 127] : (channelProgram[channel] & 127);
            v.Patch = SelectGmFmPatch(gm);
            v.BaseFreq = 440.0 * Math.Pow(2.0, (note - 69) / 12.0);
        }
    }

    private static void SetupDrumVoice(Voice v, int note)
    {
        // Classic OPL3 percussion synthesis
        if (note == 35 || note == 36) // Kick
        {
            v.DrumKind = 0; v.BaseFreq = 140;
            v.Patch = new FmPatch { ModMult = 1, CarMult = 1, ModIndex = 2.4f, Attack = 0.002f, Decay = 0.14f, Sustain = 0f, Release = 0.06f, ModDecay = 0.04f, ModSustain = 0f };
        }
        else if (note == 38 || note == 40) // Snare
        {
            v.DrumKind = 1; v.BaseFreq = 210;
            v.Patch = new FmPatch { ModMult = 2, CarMult = 1, ModIndex = 3.5f, Attack = 0.001f, Decay = 0.16f, Sustain = 0f, Release = 0.05f, ModDecay = 0.08f, ModSustain = 0.1f };
        }
        else if (note == 42 || note == 44 || note == 46) // Hi-Hat (closed/open)
        {
            v.DrumKind = 2; v.BaseFreq = 620;
            float d = note == 46 ? 0.32f : 0.055f;
            v.Patch = new FmPatch { ModMult = 7, CarMult = 3, ModIndex = 5.0f, Attack = 0.001f, Decay = d, Sustain = 0f, Release = 0.04f, ModDecay = d, ModSustain = 0.2f };
        }
        else if (note == 49 || note == 51 || note == 52 || note == 55 || note == 57) // Crash/Ride cymbal
        {
            v.DrumKind = 2; v.BaseFreq = 510;
            v.Patch = new FmPatch { ModMult = 9, CarMult = 4, ModIndex = 6.0f, Attack = 0.003f, Decay = 0.55f, Sustain = 0f, Release = 0.15f, ModDecay = 0.45f, ModSustain = 0.2f };
        }
        else // Toms / Timpani / Percussion
        {
            v.DrumKind = 3;
            v.BaseFreq = 90 + (note % 24) * 14;
            v.Patch = new FmPatch { ModMult = 1, CarMult = 1, ModIndex = 1.8f, Attack = 0.002f, Decay = 0.22f, Sustain = 0f, Release = 0.08f, ModDecay = 0.08f, ModSustain = 0f };
        }
    }

    private static FmPatch SelectGmFmPatch(int gm)
    {
        if (gm <= 7) // Piano / Electric Piano
            return new FmPatch { ModMult = 2, CarMult = 1, ModIndex = gm >= 4 ? 2.8f : 2.0f, Feedback = 0.18f, ModWave = 0, CarWave = 0, Attack = 0.004f, Decay = 0.45f, Sustain = 0.22f, Release = 0.18f, ModDecay = 0.25f, ModSustain = 0.18f };
        if (gm <= 15) // Chromatic Percussion / Bells
            return new FmPatch { ModMult = 7, CarMult = 1, ModIndex = 2.6f, Feedback = 0.08f, ModWave = 0, CarWave = 0, Attack = 0.003f, Decay = 0.65f, Sustain = 0.05f, Release = 0.25f, ModDecay = 0.35f, ModSustain = 0.1f };
        if (gm <= 23) // Organ
            return new FmPatch { ModMult = 2, CarMult = 1, ModIndex = 1.6f, Feedback = 0.22f, ModWave = 1, CarWave = 0, Attack = 0.015f, Decay = 0.1f, Sustain = 0.85f, Release = 0.12f, ModDecay = 0.1f, ModSustain = 0.75f, Additive = true };
        if (gm <= 31) // Guitar (clean -> distorted)
            return new FmPatch { ModMult = 2, CarMult = 1, ModIndex = gm >= 29 ? 4.2f : 2.5f, Feedback = gm >= 29 ? 0.55f : 0.25f, ModWave = 1, CarWave = gm >= 29 ? (byte)2 : (byte)1, Attack = 0.005f, Decay = 0.55f, Sustain = 0.32f, Release = 0.16f, ModDecay = 0.35f, ModSustain = 0.35f };
        if (gm <= 39) // Bass (punchy Sound Blaster FM bass!)
            return new FmPatch { ModMult = 1, CarMult = 1, ModIndex = gm >= 36 ? 3.8f : 2.6f, Feedback = 0.35f, ModWave = 1, CarWave = 0, Attack = 0.004f, Decay = 0.28f, Sustain = 0.42f, Release = 0.10f, ModDecay = 0.14f, ModSustain = 0.25f };
        if (gm <= 55) // Strings / Ensemble / Choir
            return new FmPatch { ModMult = 1, CarMult = 1, ModIndex = 1.9f, Feedback = 0.30f, ModWave = 2, CarWave = 1, Attack = 0.09f, Decay = 0.3f, Sustain = 0.78f, Release = 0.30f, ModDecay = 0.25f, ModSustain = 0.65f };
        if (gm <= 63) // Brass (heroic Comanche synth/orchestral brass!)
            return new FmPatch { ModMult = 1, CarMult = 1, ModIndex = 3.2f, Feedback = 0.42f, ModWave = 1, CarWave = 0, Attack = 0.032f, Decay = 0.22f, Sustain = 0.72f, Release = 0.18f, ModDecay = 0.16f, ModSustain = 0.58f };
        if (gm <= 79) // Reed / Flute / Wind
            return new FmPatch { ModMult = 2, CarMult = 1, ModIndex = 1.8f, Feedback = 0.20f, ModWave = 0, CarWave = 0, Attack = 0.025f, Decay = 0.18f, Sustain = 0.72f, Release = 0.16f, ModDecay = 0.20f, ModSustain = 0.55f };
        if (gm <= 87) // Synth Lead
            return new FmPatch { ModMult = 2, CarMult = 1, ModIndex = 3.4f, Feedback = 0.45f, ModWave = 2, CarWave = 5, Attack = 0.010f, Decay = 0.20f, Sustain = 0.75f, Release = 0.18f, ModDecay = 0.15f, ModSustain = 0.65f };
        if (gm <= 103) // Synth Pad / FX
            return new FmPatch { ModMult = 3, CarMult = 1, ModIndex = 2.1f, Feedback = 0.25f, ModWave = 0, CarWave = 1, Attack = 0.12f, Decay = 0.45f, Sustain = 0.65f, Release = 0.38f, ModDecay = 0.40f, ModSustain = 0.45f };
        // Ethnic / Percussive / Timpani
        return new FmPatch { ModMult = 3, CarMult = 1, ModIndex = 2.8f, Feedback = 0.25f, ModWave = 1, CarWave = 0, Attack = 0.005f, Decay = 0.35f, Sustain = 0.10f, Release = 0.20f, ModDecay = 0.18f, ModSustain = 0.10f };
    }

    private static float EvalOplWave(double phase, byte wave)
    {
        double p = phase - Math.Floor(phase);
        double s = Math.Sin(p * (2.0 * Math.PI));
        switch (wave)
        {
            case 1: return p < 0.5 ? (float)s : 0f; // Half-sine
            case 2: return (float)Math.Abs(s);      // Abs-sine
            case 3: return (p < 0.25 || (p >= 0.5 && p < 0.75)) ? (float)Math.Abs(s) : 0f; // Pulse-sine
            case 4: return p < 0.5 ? (float)Math.Sin(p * 4.0 * Math.PI) : 0f;
            case 5: return (float)(1.0 - 2.0 * p);  // Saw-like OPL3 derived
            default: return (float)s;
        }
    }

    internal void Render(float[] left, float[] right, int offset, int count)
    {
        double invSr = 1.0 / sampleRate;
        const float masterGain = 0.22f;
        for (int i = 0; i < count; i++)
        {
            float sumL = 0f, sumR = 0f;
            for (int vi = 0; vi < voices.Length; vi++)
            {
                var v = voices[vi];
                if (!v.Active) continue;
                var p = v.Patch;

                // Envelope update
                if (v.Stage == 0)
                {
                    v.Env += (float)(invSr / Math.Max(0.001f, p.Attack));
                    if (v.Env >= 1f) { v.Env = 1f; v.Stage = 1; }
                }
                else if (v.Stage == 1)
                {
                    v.Env -= (float)((1f - p.Sustain) * invSr / Math.Max(0.005f, p.Decay));
                    if (v.Env <= p.Sustain)
                    {
                        v.Env = p.Sustain;
                        v.Stage = v.IsDrum && p.Sustain <= 0.001f ? 3 : 2;
                    }
                }
                else if (v.Stage == 3)
                {
                    v.Env -= (float)(invSr / Math.Max(0.005f, p.Release));
                    if (v.Env <= 0.0005f) { v.Active = false; continue; }
                }

                if (v.ModEnv > p.ModSustain)
                {
                    v.ModEnv -= (float)((1f - p.ModSustain) * invSr / Math.Max(0.005f, p.ModDecay));
                    if (v.ModEnv < p.ModSustain) v.ModEnv = p.ModSustain;
                }

                float sample;
                if (v.IsDrum)
                {
                    v.NoiseState = v.NoiseState * 1664525u + 1013904223u;
                    float noise = ((int)(v.NoiseState >> 16) / 32768f) - 1f;
                    double f = v.BaseFreq;
                    if (v.DrumKind == 0) f = 45.0 + 130.0 * v.Env * v.Env; // Kick pitch sweep
                    else if (v.DrumKind == 3) f = v.BaseFreq * (0.65 + 0.35 * v.Env);
                    v.CarPhase += f * invSr;
                    v.ModPhase += f * MultTable[p.ModMult] * invSr;
                    float mod = EvalOplWave(v.ModPhase, 0) * p.ModIndex * v.ModEnv;
                    float tone = EvalOplWave(v.CarPhase + mod * (0.5 / Math.PI), 0);
                    if (v.DrumKind == 0) sample = tone * 1.3f;
                    else if (v.DrumKind == 1) sample = tone * 0.45f + noise * 0.75f;
                    else if (v.DrumKind == 2) sample = noise * 0.55f + tone * 0.25f;
                    else sample = tone;
                }
                else
                {
                    double freq = v.BaseFreq * channelPitchFactor[v.Channel];
                    v.ModPhase += freq * MultTable[p.ModMult] * invSr;
                    v.CarPhase += freq * MultTable[p.CarMult] * invSr;
                    float mod = EvalOplWave(v.ModPhase + v.PrevMod * p.Feedback * (0.5 / Math.PI), p.ModWave);
                    v.PrevMod = mod;
                    if (p.Additive)
                        sample = (EvalOplWave(v.CarPhase, p.CarWave) + mod * 0.45f * v.ModEnv) * 0.72f;
                    else
                        sample = EvalOplWave(v.CarPhase + mod * p.ModIndex * v.ModEnv * (0.5 / Math.PI), p.CarWave);
                }

                float amp = sample * v.Env * v.Velocity * channelVol[v.Channel] * masterGain;
                sumL += amp * v.PanL;
                sumR += amp * v.PanR;
            }

            // Light stereo cross-delay ambience (OPL3 stereo warmth)
            float dL = delayL[delayPos % delayL.Length];
            float dR = delayR[delayPos % delayR.Length];
            delayL[delayPos % delayL.Length] = sumL + dR * 0.22f;
            delayR[delayPos % delayR.Length] = sumR + dL * 0.22f;
            delayPos++;

            left[offset + i] += sumL + dL * 0.18f;
            right[offset + i] += sumR + dR * 0.18f;
        }
    }
}

internal sealed class ModernAudioEngine : IDisposable
{
    internal const int SampleRate = 48000;
    private const int BlockFrames = 1024; // ~21.3 ms per buffer, 4 buffers = ~85 ms ring
    private const int BufferCount = 4;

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
    private static extern int waveOutOpen(out IntPtr device, uint id, ref WaveFormat format, IntPtr callback, IntPtr instance, int flags);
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

    // Listener transforms run on the game thread under gate. The mixer only
    // slews gains and filter coefficients, never reads flight or terrain state.
    private sealed class SpatialVoice
    {
        internal float Left = 1, Right = 1, Filter = 1, Value;
        private float left = 1, right = 1, filter = 1;

        internal void Aim(float pan, float gain, float cutoff, bool reset)
        {
            left = gain * (float)Math.Sqrt(1 - pan);
            right = gain * (float)Math.Sqrt(1 + pan);
            filter = cutoff;
            if (reset) { Left = left; Right = right; Filter = filter; Value = 0; }
        }

        internal void Add(float sample, float[] l, float[] r, int i)
        {
            Left += (left - Left) * 0.004f;
            Right += (right - Right) * 0.004f;
            Filter += (filter - Filter) * 0.004f;
            Value = Filter == 1 ? sample : Value + (sample - Value) * Filter;
            l[i] += Value * Left;
            r[i] += Value * Right;
        }
    }

    private Camera listener;
    private DirectTerrainData listenerMap;
    private readonly SpatialVoice aircraftSound = new SpatialVoice(), cannonSound = new SpatialVoice();
    private double lastListenerTime, lastRotorDistance = -1, rotorPitch = 1, targetPitch = 1;

    private double Locate(SpatialVoice voice, CdAircraftPose? origin, bool reset)
    {
        if (listener == null || !origin.HasValue)
        {
            voice.Aim(0, 1, 1, reset);
            return -1;
        }
        var src = origin.Value;
        // Signed subtraction follows the shortest path around the wrapped map.
        double x = listener.xRaw / 4194304.0, y = listener.yRaw / 4194304.0;
        double dx = unchecked((int)(src.X - listener.xRaw)) / 4194304.0;
        double dy = unchecked((int)(src.Y - listener.yRaw)) / 4194304.0;
        double z = listener.nativeEye.GetValueOrDefault();
        double dz = src.Eye * 0.5 - z;
        double distance = Math.Sqrt(dx*dx + dy*dy + dz*dz*0.174);
        double sine = listener.sine / 2147483648.0, cosine = listener.cosine / 2147483648.0;
        double divisor = Math.Max(4, distance * Math.Sqrt(sine*sine + cosine*cosine));
        double pan = (dx*cosine + dy*sine) / divisor;
        double rear = Math.Max(0, (dy*cosine - dx*sine) / divisor);
        double gain = (1 - 0.18*rear) / Math.Sqrt(1 + distance*distance / 25600);
        float filter = (float)(1 - 0.58*rear);
        int steps = Math.Min(96, (int)(distance / 3));
        for (int i = 1; i < steps; i++)
        {
            double t = i / (double)steps;
            if (listenerMap.HeightAt(x + dx*t, y + dy*t) <= z + dz*t + 2) continue;
            gain *= 0.58;
            filter = 0.12f;
            break;
        }
        voice.Aim((float)(0.88 * pan), (float)gain, filter, reset);
        return distance;
    }

    internal void UpdateListener(bool enabled, Camera camera, DirectTerrainData map, CdAircraftPose? aircraft, double time)
    {
        lock (gate)
        {
            listener = enabled ? camera : null;
            listenerMap = enabled ? map : null;
            foreach (var voice in sfxVoices)
                if (voice.Active) Locate(voice.Spatial, voice.Origin, false);
            double distance = Locate(aircraftSound, aircraft, false);
            Locate(cannonSound, aircraft, false);
            double dt = time - lastListenerTime;
            targetPitch = 1;
            // Subtle Doppler on external flybys. Ignore jumps between cameras.
            if (distance >= 0 && lastRotorDistance >= 0 && dt > 0 && dt < 0.25)
            {
                double speed = (lastRotorDistance - distance) / dt;
                if (Math.Abs(speed) < 300) targetPitch += Math.Max(-0.07, Math.Min(0.07, speed * 0.00045));
            }
            lastRotorDistance = distance;
            lastListenerTime = time;
        }
    }

    private sealed class OneShotVoice
    {
        public bool Active;
        public float[] Samples;
        public int SrcRate;
        public double Phase, Step;
        public float Gain;
        public double Z1, Z2;
        public object Identity;
        public CdAircraftPose? Origin;
        public readonly SpatialVoice Spatial = new SpatialVoice();
    }

    private static readonly object SharedLock = new object();
    private static ModernAudioEngine sharedInstance;
    private static SoundFont cachedSoundFont;
    private static string cachedSoundFontPath;
    private static bool cachedHasBank127;

    internal static ModernAudioEngine Shared
    {
        get
        {
            lock (SharedLock)
            {
                if (sharedInstance == null) sharedInstance = new ModernAudioEngine();
                return sharedInstance;
            }
        }
    }

    internal static string ActiveSoundFontName { get { return cachedSoundFontPath == null ? "None" : Path.GetFileName(cachedSoundFontPath); } }

    private readonly object gate = new object();
    private readonly float[] mixL = new float[BlockFrames];
    private readonly float[] mixR = new float[BlockFrames];
    private readonly float[] subL = new float[64];
    private readonly float[] subR = new float[64];
    private readonly short[] pcmOut = new short[BlockFrames * 2];
    private readonly OneShotVoice[] sfxVoices = new OneShotVoice[16];
    private readonly OneShotVoice radioVoice = new OneShotVoice();
    private readonly Dictionary<byte[], float[]> decodedWaveCache = new Dictionary<byte[], float[]>();

    // Dedicated monophonic Smooth Cannon voice (phase-coherent seamless loop, zero comb-filtering!)
    private byte[] cannonSourceWave;
    private float[] cannonLoopSamples;
    private int cannonSrcRate;
    private double cannonPhase;
    private int cannonHoldSamples;
    private bool cannonActive;
    private float cannonFadeGain;
    private float cannonGain = 0.56f;
    private double cannonLpB0, cannonLpB1, cannonLpB2, cannonLpA1, cannonLpA2;
    private double cannonZ1, cannonZ2;
    // Shared 2-pole Butterworth LPF coefficients for smooth 48 kHz SFX/radio de-aliasing (fc = 4400 Hz)
    private double sfxLpB0, sfxLpB1, sfxLpB2, sfxLpA1, sfxLpA2;

    private Synthesizer meltySynth;
    private bool soundFontHasBank127;
    private readonly int[] meltyChannelBank = new int[16];
    private readonly Opl3FmSynth opl3Synth;
    private MusicSynthMode musicMode = MusicSynthMode.SoundFont;

    // Sample-accurate CD music sequencer state
    private CdMusicSequence activeSong;
    private double songTickAccum;
    private int songNextEvent;
    private bool songEnded;
    private bool musicEnabled = true;
    private float musicVolume = 1.45f;

    // Smooth Rotor state (48 kHz cubic Hermite + 2-pole Butterworth LPF + cosine crossfaded loop!)
    private float[] rotorSamples;
    private int rotorSrcRate;
    private double rotorPhase;
    private double rotorSmoothedInc = 65536.0;
    private double rotorTargetInc = 65536.0;
    private bool rotorPlaying;
    private float rotorFadeGain;
    // 4-pole cascaded Butterworth LPF state (fc = 1100 Hz @ 48 kHz) for warm, smooth rotor without 8-bit buzz
    private double rotorLpB0, rotorLpB1, rotorLpB2, rotorLpA1, rotorLpA2;
    private double rotorZ1, rotorZ2, rotorZ3, rotorZ4;

    // WaveOut device & dedicated audio thread
    private IntPtr device;
    private readonly IntPtr[] headers = new IntPtr[BufferCount];
    private readonly IntPtr[] dataPtrs = new IntPtr[BufferCount];
    private Thread audioThread;
    private volatile bool running;
    private bool unavailable;
    private readonly bool offlineOnly;

    internal static ModernAudioEngine CreateOffline()
    {
        return new ModernAudioEngine(true);
    }

    private ModernAudioEngine(bool offlineOnly = false)
    {
        this.offlineOnly = offlineOnly;
        for (int i = 0; i < sfxVoices.Length; i++) sfxVoices[i] = new OneShotVoice();
        opl3Synth = new Opl3FmSynth(SampleRate);
        InitButterworth(1100.0, out rotorLpB0, out rotorLpB1, out rotorLpB2, out rotorLpA1, out rotorLpA2);
        InitButterworth(4000.0, out cannonLpB0, out cannonLpB1, out cannonLpB2, out cannonLpA1, out cannonLpA2);
        InitButterworth(4400.0, out sfxLpB0, out sfxLpB1, out sfxLpB2, out sfxLpA1, out sfxLpA2);
        TryLoadDefaultSoundFont();
    }

    private static void InitButterworth(double cutoffHz, out double b0, out double b1, out double b2, out double a1, out double a2)
    {
        double w0 = 2.0 * Math.PI * cutoffHz / SampleRate;
        double cosW0 = Math.Cos(w0);
        double alpha = Math.Sin(w0) / Math.Sqrt(2.0);
        double a0 = 1.0 + alpha;
        b0 = ((1.0 - cosW0) * 0.5) / a0;
        b1 = (1.0 - cosW0) / a0;
        b2 = b0;
        a1 = (-2.0 * cosW0) / a0;
        a2 = (1.0 - alpha) / a0;
    }

    internal void TryLoadDefaultSoundFont()
    {
        lock (gate)
        {
            if (meltySynth != null) return;
            if (cachedSoundFont == null)
            {
                string path = FindSoundFontFile();
                if (path != null)
                {
                    try
                    {
                        cachedSoundFont = new SoundFont(path);
                        cachedSoundFontPath = path;
                        cachedHasBank127 = false;
                        foreach (var p in cachedSoundFont.Presets)
                            if (p.BankNumber == 127) { cachedHasBank127 = true; break; }
                    }
                    catch { cachedSoundFont = null; cachedSoundFontPath = null; }
                }
            }
            if (cachedSoundFont != null)
            {
                var settings = new SynthesizerSettings(SampleRate);
                settings.EnableReverbAndChorus = true;
                settings.MaximumPolyphony = 64;
                meltySynth = new Synthesizer(cachedSoundFont, settings);
                meltySynth.MasterVolume = 1.0f;
                soundFontHasBank127 = cachedHasBank127;
            }
        }
    }

    internal static string FindSoundFontFile()
    {
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        string[] dirs = {
            Path.Combine(exeDir, "soundfonts"),
            exeDir,
            Path.Combine(exeDir, @"..\local\soundfonts"),
            Path.Combine(Environment.CurrentDirectory, @"local\soundfonts"),
            Path.Combine(Environment.CurrentDirectory, "soundfonts")
        };
        foreach (string dir in dirs)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                string[] files = Directory.GetFiles(dir, "*.sf2");
                if (files.Length > 0)
                {
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    return files[0];
                }
            }
            catch { }
        }
        return null;
    }

    internal bool HasSoundFont { get { return meltySynth != null; } }

    internal void SetMusicMode(MusicSynthMode mode)
    {
        lock (gate)
        {
            if (musicMode == mode) return;
            SilenceMusicLocked();
            musicMode = mode;
            if (activeSong != null)
            {
                songTickAccum = 0;
                songNextEvent = 0;
                songEnded = false;
            }
        }
    }

    internal void PlaySong(CdMusicSequence sequence, bool enabled)
    {
        EnsureStarted();
        lock (gate)
        {
            musicEnabled = enabled;
            if (activeSong == sequence && enabled) return;
            SilenceMusicLocked();
            activeSong = sequence;
            songTickAccum = 0;
            songNextEvent = 0;
            songEnded = false;
            if (meltySynth != null && enabled)
            {
                // Apply subtle lush stereo reverb & chorus for MeltySynth SoundFont playback
                for (int ch = 0; ch < 16; ch++)
                {
                    if (ch == 9) continue;
                    meltySynth.ProcessMidiMessage(ch, 0xB0, 91, 44); // Reverb send
                    meltySynth.ProcessMidiMessage(ch, 0xB0, 93, 18); // Chorus send
                }
            }
        }
    }

    internal void StopSong()
    {
        lock (gate)
        {
            activeSong = null;
            SilenceMusicLocked();
        }
    }

    private void SilenceMusicLocked()
    {
        if (meltySynth != null) meltySynth.NoteOffAll(true);
        opl3Synth.AllNotesOff();
        Array.Clear(meltyChannelBank, 0, meltyChannelBank.Length);
    }

    internal void ConfigureRotorSample(byte[] wave)
    {
        if (wave == null || wave.Length < 48) return;
        int len = BitConverter.ToInt32(wave, 40);
        int sr = BitConverter.ToInt32(wave, 24);
        if (len < 16 || 44 + len > wave.Length) return;

        // Convert 8-bit unsigned PCM to float [-1..+1], remove DC offset, and apply 64-sample cosine loop crossfade!
        var raw = new float[len];
        double mean = 0;
        for (int i = 0; i < len; i++)
        {
            raw[i] = (wave[44 + i] - 128f) / 128f;
            mean += raw[i];
        }
        float dc = (float)(mean / len);
        for (int i = 0; i < len; i++) raw[i] -= dc;

        int xfade = Math.Min(64, len / 6);
        int loopLen = len - xfade;
        var smoothLoop = new float[loopLen];
        Array.Copy(raw, 0, smoothLoop, 0, loopLen);
        for (int i = 0; i < xfade; i++)
        {
            float t = (float)i / xfade;
            float wHead = 0.5f - 0.5f * (float)Math.Cos(t * Math.PI);
            float wTail = 1f - wHead;
            smoothLoop[i] = raw[i] * wHead + raw[loopLen + i] * wTail;
        }

        lock (gate)
        {
            rotorSamples = smoothLoop;
            rotorSrcRate = Math.Max(4000, sr);
            rotorPhase = 0;
            rotorZ1 = rotorZ2 = rotorZ3 = rotorZ4 = 0;
        }
    }

    internal void UpdateRotor(bool play, int increment)
    {
        if (play) EnsureStarted();
        lock (gate)
        {
            rotorPlaying = play;
            if (increment > 0) rotorTargetInc = increment;
            if (!play && rotorFadeGain <= 0.0001f)
            {
                rotorPhase = 0;
                rotorZ1 = rotorZ2 = rotorZ3 = rotorZ4 = 0;
            }
        }
    }

    private float[] GetOrDecodeWaveLocked(byte[] wave, out int sr)
    {
        sr = BitConverter.ToInt32(wave, 24);
        int len = BitConverter.ToInt32(wave, 40);
        if (len <= 0 || 44 + len > wave.Length) return null;
        float[] cached;
        if (decodedWaveCache.TryGetValue(wave, out cached)) return cached;

        var floats = new float[len];
        double mean = 0;
        for (int i = 0; i < len; i++) { floats[i] = (wave[44 + i] - 128f) / 128f; mean += floats[i]; }
        float dc = (float)(mean / len);
        for (int i = 0; i < len; i++) floats[i] -= dc;
        // Micro 1.5 ms edge ramps prevent 8-bit sample boundary clicks
        int ramp = Math.Min(Math.Max(8, sr * 3 / 2000), len / 4);
        for (int i = 0; i < ramp; i++)
        {
            float w = (float)i / ramp;
            floats[i] *= w;
            floats[len - 1 - i] *= w;
        }
        decodedWaveCache[wave] = floats;
        return floats;
    }

    private void EnsureCannonLoopLocked(byte[] wave)
    {
        if (ReferenceEquals(cannonSourceWave, wave) && cannonLoopSamples != null) return;
        int len = BitConverter.ToInt32(wave, 40);
        int sr = Math.Max(4000, BitConverter.ToInt32(wave, 24));
        if (len < 64 || 44 + len > wave.Length) return;

        var raw = new float[len];
        double mean = 0;
        for (int i = 0; i < len; i++) { raw[i] = (wave[44 + i] - 128f) / 128f; mean += raw[i]; }
        float dc = (float)(mean / len);
        for (int i = 0; i < len; i++) raw[i] -= dc;

        // SND1.RLE[6] is a 7-shot rotary cannon recording (5360 samples @ 11111 Hz, period = 765 samples, r = 0.926).
        // Wrapping at 6 * 765 = 4590 samples aligns Shot 7's attack phase-coherently onto Shot 1 for a seamless click-free loop!
        int xfade = Math.Min(48, len / 12);
        int loopLen = (len >= 4640 && sr >= 10000 && sr <= 12000) ? 4590 : (len - xfade);
        var loop = new float[loopLen];
        Array.Copy(raw, 0, loop, 0, loopLen);
        int tailStart = Math.Min(loopLen, len - xfade);
        for (int i = 0; i < xfade; i++)
        {
            float t = (float)i / xfade;
            float wHead = 0.5f - 0.5f * (float)Math.Cos(t * Math.PI);
            float wTail = 1f - wHead;
            loop[i] = raw[i] * wHead + raw[tailStart + i] * wTail;
        }

        cannonSourceWave = wave;
        cannonLoopSamples = loop;
        cannonSrcRate = sr;
    }

    internal bool PlayOneShot(byte[] wave, int attenuationBand = 0, object identity = null, CdSoundCueKind kind = CdSoundCueKind.Effect, CdAircraftPose? origin = null)
    {
        if (wave == null || wave.Length < 48) return false;
        EnsureStarted();
        int band = Math.Max(0, Math.Min(7, attenuationBand));

        lock (gate)
        {
            if (kind == CdSoundCueKind.Cannon)
            {
                EnsureCannonLoopLocked(wave);
                if (cannonLoopSamples == null) return false;
                cannonGain = 0.54f / (1 << band);
                // 85 ms hold bridges 15 Hz (66.7 ms) fire ticks smoothly and gates off crisply after a single tap
                cannonHoldSamples = (int)(SampleRate * 0.085);
                if (!cannonActive && cannonFadeGain <= 0.001f)
                {
                    cannonPhase = 0;
                    cannonZ1 = cannonZ2 = 0;
                }
                cannonActive = true;
                return true;
            }

            int sr;
            float[] floats = GetOrDecodeWaveLocked(wave, out sr);
            if (floats == null) return false;
            float gain = 0.62f / (1 << band);
            double step = Math.Max(4000, sr) / (double)SampleRate;

            if (kind == CdSoundCueKind.Radio)
            {
                if (identity != null && radioVoice.Active && ReferenceEquals(radioVoice.Identity, identity))
                    return true;
                radioVoice.Active = true;
                radioVoice.Samples = floats;
                radioVoice.SrcRate = Math.Max(4000, sr);
                radioVoice.Phase = 0;
                radioVoice.Step = step;
                radioVoice.Gain = gain;
                radioVoice.Z1 = radioVoice.Z2 = 0;
                radioVoice.Identity = identity;
                return true;
            }

            OneShotVoice slot = null;
            for (int i = 0; i < sfxVoices.Length; i++)
            {
                var v = sfxVoices[i];
                if (v.Active && identity != null && ReferenceEquals(v.Identity, identity) &&
                    (listener == null || Nullable.Equals(v.Origin, origin)))
                {
                    // Prevent near-in-phase comb-filtering when the same SFX fires within 45 ms
                    if (v.Phase < v.SrcRate * 0.045)
                    {
                        if (gain > v.Gain) v.Gain = gain;
                        return true;
                    }
                }
                if (!v.Active && slot == null) slot = v;
            }
            if (slot == null) slot = sfxVoices[0];
            slot.Active = true;
            slot.Samples = floats;
            slot.SrcRate = Math.Max(4000, sr);
            slot.Phase = 0;
            slot.Step = step;
            slot.Gain = gain;
            slot.Z1 = slot.Z2 = 0;
            slot.Identity = identity;
            slot.Origin = origin;
            Locate(slot.Spatial, origin, true);
            return true;
        }
    }

    internal void StopOneShot(object identity = null)
    {
        lock (gate)
        {
            if (identity == null)
            {
                listener = null;
                listenerMap = null;
                lastRotorDistance = -1;
                targetPitch = rotorPitch = 1;
                aircraftSound.Aim(0, 1, 1, true);
                cannonSound.Aim(0, 1, 1, true);
                cannonActive = false;
                cannonHoldSamples = 0;
                cannonFadeGain = 0;
                radioVoice.Active = false;
            }
            else if (ReferenceEquals(radioVoice.Identity, identity))
            {
                radioVoice.Active = false;
            }
            for (int i = 0; i < sfxVoices.Length; i++)
                if (identity == null || ReferenceEquals(sfxVoices[i].Identity, identity))
                    sfxVoices[i].Active = false;
        }
    }

    private void EnsureStarted()
    {
        if (offlineOnly || running || unavailable) return;
        lock (gate)
        {
            if (running || unavailable) return;
            var fmt = new WaveFormat
            {
                Tag = 1,
                Channels = 2,
                SamplesPerSecond = SampleRate,
                BitsPerSample = 16,
                BlockAlign = 4,
                BytesPerSecond = SampleRate * 4
            };
            if (waveOutOpen(out device, UInt32.MaxValue, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0)
            {
                device = IntPtr.Zero;
                unavailable = true;
                return;
            }
            int byteLen = BlockFrames * 4;
            for (int i = 0; i < BufferCount; i++)
            {
                dataPtrs[i] = Marshal.AllocHGlobal(byteLen);
                headers[i] = Marshal.AllocHGlobal(HeaderSize);
                Marshal.StructureToPtr(new WaveHeader { Data = dataPtrs[i], Length = byteLen }, headers[i], false);
                if (waveOutPrepareHeader(device, headers[i], HeaderSize) != 0)
                {
                    unavailable = true;
                    CleanupWaveOut();
                    return;
                }
            }
            running = true;
            audioThread = new Thread(AudioLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "FeatherHawkAudio48k" };
            audioThread.Start();
        }
    }

    private void AudioLoop()
    {
        while (running)
        {
            bool queuedAny = false;
            for (int i = 0; i < BufferCount && running; i++)
            {
                if ((Marshal.ReadInt32(headers[i], FlagsOffset) & InQueue) != 0) continue;
                RenderBlockToPcm();
                Marshal.Copy(pcmOut, 0, dataPtrs[i], pcmOut.Length);
                if (waveOutWrite(device, headers[i], HeaderSize) == 0)
                    queuedAny = true;
            }
            Thread.Sleep(queuedAny ? 4 : 8);
        }
    }

    // Also callable offline by verification probes to render exact 48 kHz stereo PCM without opening waveOut!
    internal void RenderOfflineBlock(float[] outL, float[] outR, int count)
    {
        lock (gate) RenderMixLocked(outL, outR, count);
    }

    private void RenderBlockToPcm()
    {
        lock (gate) RenderMixLocked(mixL, mixR, BlockFrames);
        for (int i = 0; i < BlockFrames; i++)
        {
            // Soft tanh limiter prevents digital clipping during loud explosions + rotor + music
            float l = (float)Math.Tanh(mixL[i]);
            float r = (float)Math.Tanh(mixR[i]);
            pcmOut[i * 2] = (short)Math.Max(-32767, Math.Min(32767, (int)(l * 32760f)));
            pcmOut[i * 2 + 1] = (short)Math.Max(-32767, Math.Min(32767, (int)(r * 32760f)));
        }
    }

    private void RenderMixLocked(float[] outL, float[] outR, int totalFrames)
    {
        Array.Clear(outL, 0, totalFrames);
        Array.Clear(outR, 0, totalFrames);

        // 1. Sample-accurate MIDI music synthesis (sub-block 64 frames = 1.33 ms precision!)
        if (activeSong != null && musicEnabled && musicMode != MusicSynthMode.WindowsMidi)
        {
            bool useSf2 = musicMode == MusicSynthMode.SoundFont && meltySynth != null;
            int pos = 0;
            const int subChunk = 64;
            double ticksPerSample = CdMusicSequence.TicksPerSecond / SampleRate;
            while (pos < totalFrames)
            {
                int n = Math.Min(subChunk, totalFrames - pos);
                PumpSongEventsLocked(n * ticksPerSample, useSf2);
                if (useSf2)
                {
                    if (n == subChunk)
                    {
                        meltySynth.Render(subL, subR);
                        for (int i = 0; i < n; i++)
                        {
                            outL[pos + i] += subL[i] * musicVolume;
                            outR[pos + i] += subR[i] * musicVolume;
                        }
                    }
                    else
                    {
                        var tailL = new float[n];
                        var tailR = new float[n];
                        meltySynth.Render(tailL, tailR);
                        for (int i = 0; i < n; i++)
                        {
                            outL[pos + i] += tailL[i] * musicVolume;
                            outR[pos + i] += tailR[i] * musicVolume;
                        }
                    }
                }
                else
                {
                    opl3Synth.Render(outL, outR, pos, n);
                }
                pos += n;
            }
        }

        // 2. Smooth 48 kHz Rotor Engine (cubic Hermite interpolation + 2-pole Butterworth LPF + smooth slew/fade)
        if (rotorSamples != null && (rotorPlaying || rotorFadeGain > 0.0005f))
        {
            int len = rotorSamples.Length;
            double baseRateRatio = rotorSrcRate / (double)SampleRate;
            float targetFade = rotorPlaying ? 1f : 0f;
            float fadeRate = 1f / (SampleRate * 0.08f); // 80 ms smooth start/stop fade
            const float rotorGain = 0.34f;

            for (int i = 0; i < totalFrames; i++)
            {
                if (rotorFadeGain < targetFade) rotorFadeGain = Math.Min(targetFade, rotorFadeGain + fadeRate);
                else if (rotorFadeGain > targetFade) rotorFadeGain = Math.Max(targetFade, rotorFadeGain - fadeRate);
                if (rotorFadeGain <= 0.0002f && !rotorPlaying) break;

                // Smooth pitch slewing (no harsh step jumps when tapping collective!)
                rotorSmoothedInc += (rotorTargetInc - rotorSmoothedInc) * 0.0012;
                rotorPitch += (targetPitch - rotorPitch) * 0.0004;
                double step = baseRateRatio * (rotorSmoothedInc / 65536.0) * rotorPitch;

                int idx1 = (int)rotorPhase;
                float frac = (float)(rotorPhase - idx1);
                int idx0 = idx1 - 1; if (idx0 < 0) idx0 += len;
                int idx2 = idx1 + 1; if (idx2 >= len) idx2 -= len;
                int idx3 = idx2 + 1; if (idx3 >= len) idx3 -= len;

                // 4-point Catmull-Rom cubic interpolation
                float y0 = rotorSamples[idx0], y1 = rotorSamples[idx1], y2 = rotorSamples[idx2], y3 = rotorSamples[idx3];
                float c0 = y1;
                float c1 = 0.5f * (y2 - y0);
                float c2 = y0 - 2.5f * y1 + 2f * y2 - 0.5f * y3;
                float c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
                double interp = ((c3 * frac + c2) * frac + c1) * frac + c0;

                // Cascaded 4-pole Butterworth LPF (1100 Hz) preserves warm 60-500 Hz blade thump while removing harsh 8-bit buzz
                double y1f = rotorLpB0 * interp + rotorZ1;
                rotorZ1 = rotorLpB1 * interp - rotorLpA1 * y1f + rotorZ2;
                rotorZ2 = rotorLpB2 * interp - rotorLpA2 * y1f;

                double y = rotorLpB0 * y1f + rotorZ3;
                rotorZ3 = rotorLpB1 * y1f - rotorLpA1 * y + rotorZ4;
                rotorZ4 = rotorLpB2 * y1f - rotorLpA2 * y;

                float s = (float)y * rotorFadeGain * rotorGain;
                aircraftSound.Add(s, outL, outR, i);

                rotorPhase += step;
                if (rotorPhase >= len) rotorPhase -= len;
            }
        }

        // 3. Monophonic Smooth 48 kHz Cannon voice (phase-coherent loop + cubic Hermite + 2-pole 4 kHz Butterworth LPF)
        if (cannonLoopSamples != null && (cannonActive || cannonFadeGain > 0.0005f))
        {
            int len = cannonLoopSamples.Length;
            double step = cannonSrcRate / (double)SampleRate;
            float fadeInRate = 1f / (SampleRate * 0.0015f);  // 1.5 ms crisp anti-click attack
            float fadeOutRate = 1f / (SampleRate * 0.035f);  // 35 ms clean tail decay on trigger release

            for (int i = 0; i < totalFrames; i++)
            {
                if (cannonHoldSamples > 0)
                {
                    cannonHoldSamples--;
                    if (cannonFadeGain < 1f) cannonFadeGain = Math.Min(1f, cannonFadeGain + fadeInRate);
                }
                else
                {
                    cannonActive = false;
                    if (cannonFadeGain > 0f) cannonFadeGain = Math.Max(0f, cannonFadeGain - fadeOutRate);
                    if (cannonFadeGain <= 0.0002f) { cannonFadeGain = 0f; break; }
                }

                int idx1 = (int)cannonPhase;
                float frac = (float)(cannonPhase - idx1);
                int idx0 = idx1 - 1; if (idx0 < 0) idx0 += len;
                int idx2 = idx1 + 1; if (idx2 >= len) idx2 -= len;
                int idx3 = idx2 + 1; if (idx3 >= len) idx3 -= len;

                float y0 = cannonLoopSamples[idx0], y1 = cannonLoopSamples[idx1], y2 = cannonLoopSamples[idx2], y3 = cannonLoopSamples[idx3];
                float c0 = y1;
                float c1 = 0.5f * (y2 - y0);
                float c2 = y0 - 2.5f * y1 + 2f * y2 - 0.5f * y3;
                float c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
                double interp = ((c3 * frac + c2) * frac + c1) * frac + c0;

                double y = cannonLpB0 * interp + cannonZ1;
                cannonZ1 = cannonLpB1 * interp - cannonLpA1 * y + cannonZ2;
                cannonZ2 = cannonLpB2 * interp - cannonLpA2 * y;

                float s = (float)y * cannonFadeGain * cannonGain;
                cannonSound.Add(s, outL, outR, i);

                cannonPhase += step;
                if (cannonPhase >= len) cannonPhase -= len;
            }
        }

        // 4. Smooth 48 kHz cubic-interpolated Radio & SFX voices (2-pole 4.4 kHz Butterworth LPF)
        MixOneShotVoiceLocked(radioVoice, outL, outR, totalFrames);
        for (int vi = 0; vi < sfxVoices.Length; vi++)
            MixOneShotVoiceLocked(sfxVoices[vi], outL, outR, totalFrames);
    }

    private void MixOneShotVoiceLocked(OneShotVoice v, float[] outL, float[] outR, int totalFrames)
    {
        if (!v.Active) return;
        float[] buf = v.Samples;
        int len = buf.Length;
        int maxIdx = len - 1;
        for (int i = 0; i < totalFrames; i++)
        {
            int idx1 = (int)v.Phase;
            if (idx1 >= maxIdx) { v.Active = false; break; }
            float frac = (float)(v.Phase - idx1);
            int idx0 = idx1 > 0 ? idx1 - 1 : 0;
            int idx2 = idx1 + 1;
            int idx3 = idx2 + 1 < len ? idx2 + 1 : maxIdx;

            float y0 = buf[idx0], y1 = buf[idx1], y2 = buf[idx2], y3 = buf[idx3];
            float c0 = y1;
            float c1 = 0.5f * (y2 - y0);
            float c2 = y0 - 2.5f * y1 + 2f * y2 - 0.5f * y3;
            float c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
            double interp = ((c3 * frac + c2) * frac + c1) * frac + c0;

            double y = sfxLpB0 * interp + v.Z1;
            v.Z1 = sfxLpB1 * interp - sfxLpA1 * y + v.Z2;
            v.Z2 = sfxLpB2 * interp - sfxLpA2 * y;

            float s = (float)y * v.Gain;
            v.Spatial.Add(s, outL, outR, i);
            v.Phase += v.Step;
        }
    }

    private void PumpSongEventsLocked(double deltaTicks, bool useSf2)
    {
        var seq = activeSong;
        if (seq == null) return;
        int period = seq.Duration + 1;
        songTickAccum += deltaTicks;
        if (songTickAccum >= period)
        {
            songTickAccum %= period;
            if (!songEnded)
            {
                if (useSf2) meltySynth.NoteOffAll(false);
                else opl3Synth.AllNotesOff();
            }
            songNextEvent = 0;
            songEnded = false;
        }
        int tick = (int)songTickAccum;
        while (songNextEvent < seq.Events.Length && seq.Events[songNextEvent].Tick <= tick)
        {
            int msg = seq.Events[songNextEvent++].Message;
            int status = msg & 0xFF;
            int cmd = status & 0xF0;
            int ch = status & 0x0F;
            int d1 = (msg >> 8) & 0x7F;
            int d2 = (msg >> 16) & 0x7F;

            if (useSf2)
            {
                if (cmd == 0xB0 && d1 == 0)
                {
                    meltyChannelBank[ch] = d2;
                    // If SoundFont has no Bank 127 (MT-32), keep MeltySynth on Bank 0 and remap program below!
                    int mappedBank = (d2 == 127 && !soundFontHasBank127) ? 0 : d2;
                    meltySynth.ProcessMidiMessage(ch, cmd, d1, mappedBank);
                }
                else if (cmd == 0xC0)
                {
                    int prog = (meltyChannelBank[ch] == 127 && !soundFontHasBank127 && ch != 9)
                        ? Mt32PatchMap.ToGm[d1] : d1;
                    meltySynth.ProcessMidiMessage(ch, cmd, prog, 0);
                }
                else
                {
                    meltySynth.ProcessMidiMessage(ch, cmd, d1, d2);
                }
            }
            else
            {
                opl3Synth.ProcessMidiMessage(ch, cmd, d1, d2);
            }
        }
        if (tick >= seq.Duration && !songEnded)
        {
            if (useSf2) meltySynth.NoteOffAll(false);
            else opl3Synth.AllNotesOff();
            songEnded = true;
        }
    }

    private void CleanupWaveOut()
    {
        if (device == IntPtr.Zero) return;
        waveOutReset(device);
        for (int i = 0; i < BufferCount; i++)
        {
            if (headers[i] != IntPtr.Zero)
            {
                waveOutUnprepareHeader(device, headers[i], HeaderSize);
                Marshal.FreeHGlobal(headers[i]);
                headers[i] = IntPtr.Zero;
            }
            if (dataPtrs[i] != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(dataPtrs[i]);
                dataPtrs[i] = IntPtr.Zero;
            }
        }
        waveOutClose(device);
        device = IntPtr.Zero;
    }

    public void Dispose()
    {
        running = false;
        if (audioThread != null)
        {
            try { audioThread.Join(300); } catch { }
            audioThread = null;
        }
        lock (gate)
        {
            activeSong = null;
            rotorPlaying = false;
            CleanupWaveOut();
        }
    }
}
