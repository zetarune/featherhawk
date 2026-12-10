using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace MeltySynth
{
    /// <summary>
    /// Reperesents a SoundFont.
    /// </summary>
    public sealed class SoundFont
    {
        private SoundFontInfo info;
        private int bitsPerSample;
        private short[] waveData;
        private SampleHeader[] sampleHeaders;
        private Preset[] presets;
        private Instrument[] instruments;

        /// <summary>
        /// Loads a SoundFont from the stream.
        /// </summary>
        /// <param name="stream">
        /// The data stream used to load the SoundFont.
        /// </param>
        public SoundFont(Stream stream)
        {
            if (stream == null)
            {
                throw new ArgumentNullException("stream");
            }

            Load(stream);

            // Workaround for nullable warnings in .NET Standard 2.1.
            Debug.Assert(info != null);
            Debug.Assert(waveData != null);
            Debug.Assert(sampleHeaders != null);
            Debug.Assert(presets != null);
            Debug.Assert(instruments != null);
        }

        /// <summary>
        /// Loads a SoundFont from the file.
        /// </summary>
        /// <param name="path">
        /// The SoundFont file name and path.
        /// </param>
        public SoundFont(string path)
        {
            if (path == null)
            {
                throw new ArgumentNullException("path");
            }

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read))
            {
                Load(stream);
            }

            // Workaround for nullable warnings in .NET Standard 2.1.
            Debug.Assert(info != null);
            Debug.Assert(waveData != null);
            Debug.Assert(sampleHeaders != null);
            Debug.Assert(presets != null);
            Debug.Assert(instruments != null);
        }

        private void Load(Stream stream)
        {
            using (var reader = new BinaryReader(stream, Encoding.ASCII, true))
            {
                var chunkId = reader.ReadFourCC();
                if (chunkId != "RIFF")
                {
                    throw new InvalidDataException("The RIFF chunk was not found.");
                }

                var size = reader.ReadInt32();

                var formType = reader.ReadFourCC();
                if (formType != "sfbk")
                {
                    throw new InvalidDataException(string.Format("The type of the RIFF chunk must be 'sfbk', but was '{0}'.", formType));
                }

                info = new SoundFontInfo(reader);

                var sampleData = new SoundFontSampleData(reader);
                bitsPerSample = sampleData.BitsPerSample;
                waveData = sampleData.Samples;

                var parameters = new SoundFontParameters(reader);
                sampleHeaders = parameters.SampleHeaders;
                presets = parameters.Presets;
                instruments = parameters.Instruments;
            }

            CheckSamples();
            CheckRegions();
        }

        /// <summary>
        /// Gets the name of the SoundFont.
        /// </summary>
        /// <returns>
        /// The name of the SoundFont.
        /// </returns>
        public override string ToString()
        {
            return info.BankName;
        }

        private void CheckSamples()
        {
            var sampleCount = waveData.Length - 4; // This offset is to ensure that out of range access is safe.

            foreach (var sample in sampleHeaders)
            {
                if (!(0 <= sample.Start && sample.Start < sampleCount))
                {
                    throw new InvalidDataException(string.Format("The start position of the sample '{0}' is out of range.", sample.Name));
                }
                if (!(0 <= sample.StartLoop && sample.StartLoop < sampleCount))
                {
                    throw new InvalidDataException(string.Format("The loop start position of the sample '{0}' is out of range.", sample.Name));
                }
                if (!(0 < sample.End && sample.End <= sampleCount))
                {
                    throw new InvalidDataException(string.Format("The end position of the sample '{0}' is out of range.", sample.Name));
                }
                if (!(0 <= sample.EndLoop && sample.EndLoop <= sampleCount))
                {
                    throw new InvalidDataException(string.Format("The loop end position of the sample '{0}' is out of range.", sample.Name));
                }
            }
        }

        private void CheckRegions()
        {
            var sampleCount = waveData.Length - 4; // This offset is to ensure that out of range access is safe.

            foreach (var instrument in instruments)
            {
                foreach (var region in instrument.RegionArray)
                {
                    if (!(0 <= region.SampleStart && region.SampleStart < sampleCount))
                    {
                        throw new InvalidDataException(string.Format("The start position of the sample '{0}' in the instrument '{1}' is out of range.", region.Sample.Name, instrument.Name));
                    }
                    if (!(0 <= region.SampleStartLoop && region.SampleStartLoop < sampleCount))
                    {
                        throw new InvalidDataException(string.Format("The loop start position of the sample '{0}' in the instrument '{1}' is out of range.", region.Sample.Name, instrument.Name));
                    }
                    if (!(0 < region.SampleEnd && region.SampleEnd <= sampleCount))
                    {
                        throw new InvalidDataException(string.Format("The end position of the sample '{0}' in the instrument '{1}' is out of range.", region.Sample.Name, instrument.Name));
                    }
                    if (!(0 <= region.SampleEndLoop && region.SampleEndLoop <= sampleCount))
                    {
                        throw new InvalidDataException(string.Format("The loop end position of the sample '{0}' in the instrument '{1}' is out of range.", region.Sample.Name, instrument.Name));
                    }

                    switch (region.SampleModes)
                    {
                        case LoopMode.NoLoop:
                        case LoopMode.Continuous:
                        case LoopMode.LoopUntilNoteOff:
                            break;
                        default:
                            throw new InvalidDataException(string.Format("The sample '{0}' in the instrument '{1}' has an invalid loop mode.", region.Sample.Name, instrument.Name));
                    }
                }
            }
        }

        /// <summary>
        /// The information of the SoundFont.
        /// </summary>
        public SoundFontInfo Info { get { return info; } }

        /// <summary>
        /// The bits per sample of the sample data.
        /// </summary>
        /// <remarks>
        /// This value is always 16.
        /// </remarks>
        public int BitsPerSample { get { return bitsPerSample; } }

        /// <summary>
        /// The sample data.
        /// </summary>
        /// <remarks>
        /// This single array contains all the waveform data in the SoundFont.
        /// An instance of <see cref="SampleHeader"/> indicates a range of the array corresponding to a sample.
        /// </remarks>
        public short[] WaveData { get { return waveData; } }

        /// <summary>
        /// The samples of the SoundFont.
        /// </summary>
        public IReadOnlyList<SampleHeader> SampleHeaders { get { return sampleHeaders; } }

        /// <summary>
        /// The presets of the SoundFont.
        /// </summary>
        public IReadOnlyList<Preset> Presets { get { return presets; } }

        /// <summary>
        /// The instruments of the SoundFont.
        /// </summary>
        public IReadOnlyList<Instrument> Instruments { get { return instruments; } }

        // Internally exposes the raw arrays for fast enumeration.
        internal short[] WaveDataArray { get { return waveData; } }
        internal SampleHeader[] SampleHeaderArray { get { return sampleHeaders; } }
        internal Preset[] PresetArray { get { return presets; } }
        internal Instrument[] InstrumentArray { get { return instruments; } }
    }
}
