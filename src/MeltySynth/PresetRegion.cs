using System;
using System.IO;
using System.Linq;

namespace MeltySynth
{
    /// <summary>
    /// Represents a preset region.
    /// </summary>
    /// <remarks>
    /// A preset region indicates how the parameters of the instrument should be modified in the preset.
    /// </remarks>
    public sealed class PresetRegion
    {
        internal static readonly PresetRegion Default = new PresetRegion();

        private readonly short[] gs;

        private readonly Instrument instrument;

        private PresetRegion()
        {
            gs = new short[61];
            gs[(int)GeneratorType.KeyRange] = 0x7F00;
            gs[(int)GeneratorType.VelocityRange] = 0x7F00;

            instrument = Instrument.Default;
        }

        private PresetRegion(Preset preset, Zone global, Zone local, Instrument[] instruments) : this()
        {
            foreach (var generator in global.Generators)
            {
                SetParameter(generator);
            }

            foreach (var generator in local.Generators)
            {
                SetParameter(generator);
            }

            var id = gs[(int)GeneratorType.Instrument];
            if (!(0 <= id && id < instruments.Length))
            {
                throw new InvalidDataException(string.Format("The preset '{0}' contains an invalid instrument ID '{1}'.", preset.Name, id));
            }

            instrument = instruments[id];
        }

        internal static PresetRegion[] Create(Preset preset, Zone[] zones, Instrument[] instruments)
        {
            // Is the first one the global zone?
            if (zones[0].Generators.Count == 0 || zones[0].Generators.Last().Type != GeneratorType.Instrument)
            {
                // The first one is the global zone.
                var global = zones[0];

                // The global zone is regarded as the base setting of subsequent zones.
                var regions = new PresetRegion[zones.Length - 1];
                for (var i = 0; i < regions.Length; i++)
                {
                    regions[i] = new PresetRegion(preset, global, zones[i + 1], instruments);
                }
                return regions;
            }
            else
            {
                // No global zone.
                var regions = new PresetRegion[zones.Length];
                for (var i = 0; i < regions.Length; i++)
                {
                    regions[i] = new PresetRegion(preset, Zone.Empty, zones[i], instruments);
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
            return string.Format("{0} (Key: {1}-{2}, Velocity: {3}-{4})", instrument.Name, KeyRangeStart, KeyRangeEnd, VelocityRangeStart, VelocityRangeEnd);
        }

        internal short this[GeneratorType generatortType] { get { return gs[(int)generatortType]; } }

        /// <summary>
        /// The instrument corresponding to the region.
        /// </summary>
        public Instrument Instrument { get { return instrument; } }

        // public int StartAddressOffset => 32768 * this[GeneratorParameterType.StartAddressCoarseOffset] + this[GeneratorParameterType.StartAddressOffset];
        // public int EndAddressOffset => 32768 * this[GeneratorParameterType.EndAddressCoarseOffset] + this[GeneratorParameterType.EndAddressOffset];
        // public int StartLoopAddressOffset => 32768 * this[GeneratorParameterType.StartLoopAddressCoarseOffset] + this[GeneratorParameterType.StartLoopAddressOffset];
        // public int EndLoopAddressOffset => 32768 * this[GeneratorParameterType.EndLoopAddressCoarseOffset] + this[GeneratorParameterType.EndLoopAddressOffset];

        public int ModulationLfoToPitch { get { return this[GeneratorType.ModulationLfoToPitch]; } }
        public int VibratoLfoToPitch { get { return this[GeneratorType.VibratoLfoToPitch]; } }
        public int ModulationEnvelopeToPitch { get { return this[GeneratorType.ModulationEnvelopeToPitch]; } }
        public float InitialFilterCutoffFrequency { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.InitialFilterCutoffFrequency]); } }
        public float InitialFilterQ { get { return 0.1F * this[GeneratorType.InitialFilterQ]; } }
        public int ModulationLfoToFilterCutoffFrequency { get { return this[GeneratorType.ModulationLfoToFilterCutoffFrequency]; } }
        public int ModulationEnvelopeToFilterCutoffFrequency { get { return this[GeneratorType.ModulationEnvelopeToFilterCutoffFrequency]; } }

        public float ModulationLfoToVolume { get { return 0.1F * this[GeneratorType.ModulationLfoToVolume]; } }

        public float ChorusEffectsSend { get { return 0.1F * this[GeneratorType.ChorusEffectsSend]; } }
        public float ReverbEffectsSend { get { return 0.1F * this[GeneratorType.ReverbEffectsSend]; } }
        public float Pan { get { return 0.1F * this[GeneratorType.Pan]; } }

        public float DelayModulationLfo { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.DelayModulationLfo]); } }
        public float FrequencyModulationLfo { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.FrequencyModulationLfo]); } }
        public float DelayVibratoLfo { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.DelayVibratoLfo]); } }
        public float FrequencyVibratoLfo { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.FrequencyVibratoLfo]); } }
        public float DelayModulationEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.DelayModulationEnvelope]); } }
        public float AttackModulationEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.AttackModulationEnvelope]); } }
        public float HoldModulationEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.HoldModulationEnvelope]); } }
        public float DecayModulationEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.DecayModulationEnvelope]); } }
        public float SustainModulationEnvelope { get { return 0.1F * this[GeneratorType.SustainModulationEnvelope]; } }
        public float ReleaseModulationEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.ReleaseModulationEnvelope]); } }
        public int KeyNumberToModulationEnvelopeHold { get { return this[GeneratorType.KeyNumberToModulationEnvelopeHold]; } }
        public int KeyNumberToModulationEnvelopeDecay { get { return this[GeneratorType.KeyNumberToModulationEnvelopeDecay]; } }
        public float DelayVolumeEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.DelayVolumeEnvelope]); } }
        public float AttackVolumeEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.AttackVolumeEnvelope]); } }
        public float HoldVolumeEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.HoldVolumeEnvelope]); } }
        public float DecayVolumeEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.DecayVolumeEnvelope]); } }
        public float SustainVolumeEnvelope { get { return 0.1F * this[GeneratorType.SustainVolumeEnvelope]; } }
        public float ReleaseVolumeEnvelope { get { return SoundFontMath.CentsToMultiplyingFactor(this[GeneratorType.ReleaseVolumeEnvelope]); } }
        public int KeyNumberToVolumeEnvelopeHold { get { return this[GeneratorType.KeyNumberToVolumeEnvelopeHold]; } }
        public int KeyNumberToVolumeEnvelopeDecay { get { return this[GeneratorType.KeyNumberToVolumeEnvelopeDecay]; } }

        public int KeyRangeStart { get { return this[GeneratorType.KeyRange] & 0xFF; } }
        public int KeyRangeEnd { get { return (this[GeneratorType.KeyRange] >> 8) & 0xFF; } }
        public int VelocityRangeStart { get { return this[GeneratorType.VelocityRange] & 0xFF; } }
        public int VelocityRangeEnd { get { return (this[GeneratorType.VelocityRange] >> 8) & 0xFF; } }

        public float InitialAttenuation { get { return 0.1F * this[GeneratorType.InitialAttenuation]; } }

        public int CoarseTune { get { return this[GeneratorType.CoarseTune]; } }
        public int FineTune { get { return this[GeneratorType.FineTune]; } }
        // public LoopMode SampleModes => this[GeneratorParameterType.SampleModes];

        public int ScaleTuning { get { return this[GeneratorType.ScaleTuning]; } }
        // public int ExclusiveClass => this[GeneratorParameterType.ExclusiveClass];
        // public int RootKey => this[GeneratorParameterType.OverridingRootKey];
    }
}
