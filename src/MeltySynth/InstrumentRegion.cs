using System;
using System.IO;
using System.Linq;

namespace MeltySynth
{
    /// <summary>
    /// Represents an instrument region.
    /// </summary>
    /// <remarks>
    /// An instrument region contains all the parameters necessary to synthesize a note.
    /// </remarks>
    public sealed class InstrumentRegion
    {
        internal static readonly InstrumentRegion Default = new InstrumentRegion();

        private readonly short[] gs;

        private readonly SampleHeader sample;

        private InstrumentRegion()
        {
            gs = new short[61];
            gs[(int)GeneratorType.InitialFilterCutoffFrequency] = 13500;
            gs[(int)GeneratorType.DelayModulationLfo] = -12000;
            gs[(int)GeneratorType.DelayVibratoLfo] = -12000;
            gs[(int)GeneratorType.DelayModulationEnvelope] = -12000;
            gs[(int)GeneratorType.AttackModulationEnvelope] = -12000;
            gs[(int)GeneratorType.HoldModulationEnvelope] = -12000;
            gs[(int)GeneratorType.DecayModulationEnvelope] = -12000;
            gs[(int)GeneratorType.ReleaseModulationEnvelope] = -12000;
            gs[(int)GeneratorType.DelayVolumeEnvelope] = -12000;
            gs[(int)GeneratorType.AttackVolumeEnvelope] = -12000;
            gs[(int)GeneratorType.HoldVolumeEnvelope] = -12000;
            gs[(int)GeneratorType.DecayVolumeEnvelope] = -12000;
            gs[(int)GeneratorType.ReleaseVolumeEnvelope] = -12000;
            gs[(int)GeneratorType.KeyRange] = 0x7F00;
            gs[(int)GeneratorType.VelocityRange] = 0x7F00;
            gs[(int)GeneratorType.KeyNumber] = -1;
            gs[(int)GeneratorType.Velocity] = -1;
            gs[(int)GeneratorType.ScaleTuning] = 100;
            gs[(int)GeneratorType.OverridingRootKey] = -1;

            sample = SampleHeader.Default;
        }

        private InstrumentRegion(Instrument instrument, Zone global, Zone local, SampleHeader[] samples) : this()
        {
            foreach (var generator in global.Generators)
            {
                SetParameter(generator);
            }

            foreach (var generator in local.Generators)
            {
                SetParameter(generator);
            }

            var id = gs[(int)GeneratorType.SampleID];
            if (!(0 <= id && id < samples.Length))
            {
                throw new InvalidDataException(string.Format("The instrument '{0}' contains an invalid sample ID '{1}'.", instrument.Name, id));
            }

            sample = samples[id];
        }

        internal static InstrumentRegion[] Create(Instrument instrument, Zone[] zones, SampleHeader[] samples)
        {
            // Is the first one the global zone?
            if (zones[0].Generators.Count == 0 || zones[0].Generators.Last().Type != GeneratorType.SampleID)
            {
                // The first one is the global zone.
                var global = zones[0];

                // The global zone is regarded as the base setting of subsequent zones.
                var regions = new InstrumentRegion[zones.Length - 1];
                for (var i = 0; i < regions.Length; i++)
                {
                    regions[i] = new InstrumentRegion(instrument, global, zones[i + 1], samples);
                }
                return regions;
            }
            else
            {
                // No global zone.
                var regions = new InstrumentRegion[zones.Length];
                for (var i = 0; i < regions.Length; i++)
                {
                    regions[i] = new InstrumentRegion(instrument, Zone.Empty, zones[i], samples);
                }
                return regions;
            }
        }

        private void SetParameter(Generator generator)
        {
            var index = (int)generator.Type;

            // Unknown generators should be ignored.
            if (0 <= index && index < gs.Length)
            {
                gs[index] = (short)generator.Value;
            }
        }

        /// <summary>
        /// Checks if the region covers the given key and velocity.
        /// </summary>
        /// <param name="key">The key of a note.</param>
        /// <param name="velocity">The velocity of a note.</param>
        /// <returns>
        /// <c>true</c> if the region covers the given key and velocity.
        /// </returns>
        public bool Contains(int key, int velocity)
        {
            var containsKey = KeyRangeStart <= key && key <= KeyRangeEnd;
            var containsVelocity = VelocityRangeStart <= velocity && velocity <= VelocityRangeEnd;
            return containsKey && containsVelocity;
        }

        /// <summary>
        /// Gets the string representation of the region.
        /// </summary>
        /// <returns>
        /// The string representation of the region.
        /// </returns>
        public override string ToString()
        {
            return string.Format("{0} (Key: {1}-{2}, Velocity: {3}-{4})", sample.Name, KeyRangeStart, KeyRangeEnd, VelocityRangeStart, VelocityRangeEnd);
        }

        internal short this[GeneratorType generatortType] { get { return gs[(int)generatortType]; } }

        /// <summary>
        /// The sample corresponding to the region.
        /// </summary>
        public SampleHeader Sample { get { return sample; } }

        public int SampleStart { get { return sample.Start + StartAddressOffset; } }
        public int SampleEnd { get { return sample.End + EndAddressOffset; } }
        public int SampleStartLoop { get { return sample.StartLoop + StartLoopAddressOffset; } }
        public int SampleEndLoop { get { return sample.EndLoop + EndLoopAddressOffset; } }

        public int StartAddressOffset { get { return 32768 * this[GeneratorType.StartAddressCoarseOffset] + this[GeneratorType.StartAddressOffset]; } }
        public int EndAddressOffset { get { return 32768 * this[GeneratorType.EndAddressCoarseOffset] + this[GeneratorType.EndAddressOffset]; } }
        public int StartLoopAddressOffset { get { return 32768 * this[GeneratorType.StartLoopAddressCoarseOffset] + this[GeneratorType.StartLoopAddressOffset]; } }
        public int EndLoopAddressOffset { get { return 32768 * this[GeneratorType.EndLoopAddressCoarseOffset] + this[GeneratorType.EndLoopAddressOffset]; } }

        public int ModulationLfoToPitch { get { return this[GeneratorType.ModulationLfoToPitch]; } }
        public int VibratoLfoToPitch { get { return this[GeneratorType.VibratoLfoToPitch]; } }
        public int ModulationEnvelopeToPitch { get { return this[GeneratorType.ModulationEnvelopeToPitch]; } }
        public float InitialFilterCutoffFrequency { get { return SoundFontMath.CentsToHertz(this[GeneratorType.InitialFilterCutoffFrequency]); } }
        public float InitialFilterQ { get { return 0.1F * this[GeneratorType.InitialFilterQ]; } }
        public int ModulationLfoToFilterCutoffFrequency { get { return this[GeneratorType.ModulationLfoToFilterCutoffFrequency]; } }
        public int ModulationEnvelopeToFilterCutoffFrequency { get { return this[GeneratorType.ModulationEnvelopeToFilterCutoffFrequency]; } }

        public float ModulationLfoToVolume { get { return 0.1F * this[GeneratorType.ModulationLfoToVolume]; } }

        public float ChorusEffectsSend { get { return 0.1F * this[GeneratorType.ChorusEffectsSend]; } }
        public float ReverbEffectsSend { get { return 0.1F * this[GeneratorType.ReverbEffectsSend]; } }
        public float Pan { get { return 0.1F * this[GeneratorType.Pan]; } }

        public float DelayModulationLfo { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.DelayModulationLfo]); } }
        public float FrequencyModulationLfo { get { return SoundFontMath.CentsToHertz(this[GeneratorType.FrequencyModulationLfo]); } }
        public float DelayVibratoLfo { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.DelayVibratoLfo]); } }
        public float FrequencyVibratoLfo { get { return SoundFontMath.CentsToHertz(this[GeneratorType.FrequencyVibratoLfo]); } }
        public float DelayModulationEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.DelayModulationEnvelope]); } }
        public float AttackModulationEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.AttackModulationEnvelope]); } }
        public float HoldModulationEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.HoldModulationEnvelope]); } }
        public float DecayModulationEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.DecayModulationEnvelope]); } }
        public float SustainModulationEnvelope { get { return 0.1F * this[GeneratorType.SustainModulationEnvelope]; } }
        public float ReleaseModulationEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.ReleaseModulationEnvelope]); } }
        public int KeyNumberToModulationEnvelopeHold { get { return this[GeneratorType.KeyNumberToModulationEnvelopeHold]; } }
        public int KeyNumberToModulationEnvelopeDecay { get { return this[GeneratorType.KeyNumberToModulationEnvelopeDecay]; } }
        public float DelayVolumeEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.DelayVolumeEnvelope]); } }
        public float AttackVolumeEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.AttackVolumeEnvelope]); } }
        public float HoldVolumeEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.HoldVolumeEnvelope]); } }
        public float DecayVolumeEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.DecayVolumeEnvelope]); } }
        public float SustainVolumeEnvelope { get { return 0.1F * this[GeneratorType.SustainVolumeEnvelope]; } }
        public float ReleaseVolumeEnvelope { get { return SoundFontMath.TimecentsToSeconds(this[GeneratorType.ReleaseVolumeEnvelope]); } }
        public int KeyNumberToVolumeEnvelopeHold { get { return this[GeneratorType.KeyNumberToVolumeEnvelopeHold]; } }
        public int KeyNumberToVolumeEnvelopeDecay { get { return this[GeneratorType.KeyNumberToVolumeEnvelopeDecay]; } }

        public int KeyRangeStart { get { return this[GeneratorType.KeyRange] & 0xFF; } }
        public int KeyRangeEnd { get { return (this[GeneratorType.KeyRange] >> 8) & 0xFF; } }
        public int VelocityRangeStart { get { return this[GeneratorType.VelocityRange] & 0xFF; } }
        public int VelocityRangeEnd { get { return (this[GeneratorType.VelocityRange] >> 8) & 0xFF; } }

        public float InitialAttenuation { get { return 0.1F * this[GeneratorType.InitialAttenuation]; } }

        public int CoarseTune { get { return this[GeneratorType.CoarseTune]; } }
        public int FineTune { get { return this[GeneratorType.FineTune] + sample.PitchCorrection; } }
        public LoopMode SampleModes { get { return this[GeneratorType.SampleModes] != 2 ? (LoopMode)this[GeneratorType.SampleModes] : LoopMode.NoLoop; } }

        public int ScaleTuning { get { return this[GeneratorType.ScaleTuning]; } }
        public int ExclusiveClass { get { return this[GeneratorType.ExclusiveClass]; } }
        public int RootKey { get { return this[GeneratorType.OverridingRootKey] != -1 ? this[GeneratorType.OverridingRootKey] : sample.OriginalPitch; } }
    }
}
