using System;

namespace MeltySynth
{
    internal struct RegionPair
    {
        private readonly PresetRegion preset;
        private readonly InstrumentRegion instrument;

        internal RegionPair(PresetRegion preset, InstrumentRegion instrument)
        {
            this.preset = preset;
            this.instrument = instrument;
        }

        private int this[GeneratorType generatortType] { get { return instrument[generatortType] + preset[generatortType]; } }

        public PresetRegion Preset { get { return preset; } }
        public InstrumentRegion Instrument { get { return instrument; } }

        public int SampleStart { get { return instrument.SampleStart; } }
        public int SampleEnd { get { return instrument.SampleEnd; } }
        public int SampleStartLoop { get { return instrument.SampleStartLoop; } }
        public int SampleEndLoop { get { return instrument.SampleEndLoop; } }

        public int StartAddressOffset { get { return instrument.StartAddressOffset; } }
        public int EndAddressOffset { get { return instrument.EndAddressOffset; } }
        public int StartLoopAddressOffset { get { return instrument.StartLoopAddressOffset; } }
        public int EndLoopAddressOffset { get { return instrument.EndLoopAddressOffset; } }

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

        // public int KeyRangeStart => this[GeneratorParameterType.KeyRange] & 0xFF;
        // public int KeyRangeEnd => (this[GeneratorParameterType.KeyRange] >> 8) & 0xFF;
        // public int VelocityRangeStart => this[GeneratorParameterType.VelocityRange] & 0xFF;
        // public int VelocityRangeEnd => (this[GeneratorParameterType.VelocityRange] >> 8) & 0xFF;

        public float InitialAttenuation { get { return 0.1F * this[GeneratorType.InitialAttenuation]; } }

        public int CoarseTune { get { return this[GeneratorType.CoarseTune]; } }
        public int FineTune { get { return this[GeneratorType.FineTune] + instrument.Sample.PitchCorrection; } }
        public LoopMode SampleModes { get { return instrument.SampleModes; } }

        public int ScaleTuning { get { return this[GeneratorType.ScaleTuning]; } }
        public int ExclusiveClass { get { return instrument.ExclusiveClass; } }
        public int RootKey { get { return instrument.RootKey; } }
    }
}
