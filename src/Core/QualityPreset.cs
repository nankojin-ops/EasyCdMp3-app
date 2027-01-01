using System;

namespace EasyCdMp3.Core
{
    public enum AudioChannelMode
    {
        Mono = 1,
        Stereo = 2
    }

    public enum QualityPreset
    {
        Lightweight128Kbps = 128,
        Standard192Kbps = 192,
        High256Kbps = 256,
        Ultra320Kbps = 320
    }

    public static class QualityPresets
    {
        public const int DefaultBitrateKbps = 192;
        public const int DefaultChannels = 2;
        public const int DefaultSampleRate = 44100;
        public const QualityPreset DefaultPreset = QualityPreset.Standard192Kbps;
        public const AudioChannelMode DefaultChannelMode = AudioChannelMode.Stereo;

        public static bool IsValidBitrate(int bitrateKbps)
        {
            return bitrateKbps == 128
                || bitrateKbps == 192
                || bitrateKbps == 256
                || bitrateKbps == 320;
        }

        public static bool IsValidChannels(int channels)
        {
            return channels == 1 || channels == 2;
        }

        public static QualityPreset GetPresetOrDefault(int bitrateKbps)
        {
            if (IsValidBitrate(bitrateKbps))
            {
                return (QualityPreset)bitrateKbps;
            }
            return DefaultPreset;
        }

        public static AudioChannelMode GetChannelModeOrDefault(int channels)
        {
            if (channels == 1)
            {
                return AudioChannelMode.Mono;
            }
            return AudioChannelMode.Stereo;
        }

        public static AudioQuality ToAudioQuality(QualityPreset preset, AudioChannelMode channelMode)
        {
            int bitrate = (int)preset;
            if (!IsValidBitrate(bitrate))
            {
                bitrate = DefaultBitrateKbps;
            }

            int channels = (int)channelMode;
            if (!IsValidChannels(channels))
            {
                channels = DefaultChannels;
            }

            return new AudioQuality(bitrate, channels, DefaultSampleRate);
        }

        public static AudioQuality NormalizeOrDefault(AudioQuality quality)
        {
            if (quality == null)
            {
                return AudioQuality.CreateDefault();
            }

            int bitrate = IsValidBitrate(quality.BitrateKbps) ? quality.BitrateKbps : DefaultBitrateKbps;
            int channels = IsValidChannels(quality.Channels) ? quality.Channels : DefaultChannels;
            int sampleRate = (quality.PreferredSampleRate == 44100 || quality.PreferredSampleRate == 48000)
                ? quality.PreferredSampleRate
                : DefaultSampleRate;

            return new AudioQuality(bitrate, channels, sampleRate);
        }

        public static string GetDisplayName(QualityPreset preset)
        {
            switch (preset)
            {
                case QualityPreset.Lightweight128Kbps:
                    return "軽量 128kbps（容量節約）";
                case QualityPreset.Standard192Kbps:
                    return "標準 192kbps（おすすめ）";
                case QualityPreset.High256Kbps:
                    return "高音質 256kbps";
                case QualityPreset.Ultra320Kbps:
                    return "最高音質 320kbps";
                default:
                    throw new ArgumentOutOfRangeException("preset");
            }
        }
    }
}
