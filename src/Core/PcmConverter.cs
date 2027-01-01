using System;
using System.IO;

namespace EasyCdMp3.Core
{
    public sealed class PcmConverter
    {
        public const int MinSampleRate = 1000;
        public const int MaxSampleRate = 384000;
        public const int MinChannels = 1;
        public const int MaxChannels = 32;

        private const double CenterSurroundGain = 0.7071;
        private const double Surround51Scale = 0.4142;
        private const double Surround71Scale = 0.3204;

        private readonly PcmFormat _inputFormat;
        private readonly int _targetSampleRate;
        private readonly int _targetChannels;
        private readonly int _bytesPerSample;
        private readonly int _inputFrameBytes;
        private readonly long _inRateReduced;
        private readonly long _outRateReduced;

        private readonly byte[] _carryBuffer;
        private int _carryLength;

        private readonly double[] _prevFrame;
        private bool _hasPrevFrame;
        private long _globalOutFrames;
        private long _consumedInFrames;

        public PcmConverter(PcmFormat inputFormat, int targetSampleRate, int targetChannels)
        {
            if (inputFormat == null)
            {
                throw new ArgumentNullException("inputFormat");
            }

            ValidateSampleRate(inputFormat.SampleRate, "inputFormat.SampleRate");
            ValidateSampleRate(targetSampleRate, "targetSampleRate");
            ValidateChannels(inputFormat.Channels, "inputFormat.Channels");
            ValidateChannels(targetChannels, "targetChannels");

            int bytesPerSample = GetBytesPerSample(inputFormat.SampleEncoding);

            if (targetChannels != 1 && targetChannels != 2 && targetChannels != inputFormat.Channels)
            {
                throw new NotSupportedException("Unsupported target channel count.");
            }

            _inputFormat = new PcmFormat(
                inputFormat.SampleEncoding,
                inputFormat.SampleRate,
                inputFormat.Channels,
                inputFormat.ChannelMask);
            _targetSampleRate = targetSampleRate;
            _targetChannels = targetChannels;
            _bytesPerSample = bytesPerSample;
            _inputFrameBytes = inputFormat.Channels * bytesPerSample;
            int gcd = GreatestCommonDivisor(inputFormat.SampleRate, targetSampleRate);
            _inRateReduced = inputFormat.SampleRate / gcd;
            _outRateReduced = targetSampleRate / gcd;

            _carryBuffer = new byte[_inputFrameBytes];
            _carryLength = 0;

            _prevFrame = new double[targetChannels];
            _hasPrevFrame = false;
            _globalOutFrames = 0;
            _consumedInFrames = 0;
        }

        private static int GreatestCommonDivisor(int a, int b)
        {
            int x = Math.Abs(a);
            int y = Math.Abs(b);
            while (y != 0)
            {
                int t = x % y;
                x = y;
                y = t;
            }
            return x > 0 ? x : 1;
        }

        public static PcmFormat CreateValidatedFormat(
            PcmSampleEncoding encoding,
            int bitsPerSample,
            int sampleRate,
            int channels,
            uint channelMask)
        {
            ValidateSampleRate(sampleRate, "sampleRate");
            ValidateChannels(channels, "channels");
            ValidateEncodingAndBits(encoding, bitsPerSample);
            return new PcmFormat(encoding, sampleRate, channels, channelMask);
        }

        public static void ValidateEncodingAndBits(PcmSampleEncoding encoding, int bitsPerSample)
        {
            switch (encoding)
            {
                case PcmSampleEncoding.Int16:
                    if (bitsPerSample != 16)
                    {
                        throw new NotSupportedException("Int16 encoding requires 16 bitsPerSample.");
                    }
                    break;
                case PcmSampleEncoding.Int24:
                    if (bitsPerSample != 24)
                    {
                        throw new NotSupportedException("Int24 encoding requires 24 bitsPerSample.");
                    }
                    break;
                case PcmSampleEncoding.Int32:
                    if (bitsPerSample != 32)
                    {
                        throw new NotSupportedException("Int32 encoding requires 32 bitsPerSample.");
                    }
                    break;
                case PcmSampleEncoding.Float32:
                    if (bitsPerSample != 32)
                    {
                        throw new NotSupportedException("Float32 encoding requires 32 bitsPerSample.");
                    }
                    break;
                default:
                    throw new ArgumentOutOfRangeException("encoding");
            }
        }

        public static int GetBytesPerSample(PcmSampleEncoding encoding)
        {
            switch (encoding)
            {
                case PcmSampleEncoding.Int16: return 2;
                case PcmSampleEncoding.Int24: return 3;
                case PcmSampleEncoding.Int32: return 4;
                case PcmSampleEncoding.Float32: return 4;
                default:
                    throw new ArgumentOutOfRangeException("encoding");
            }
        }

        private static void ValidateSampleRate(int sampleRate, string paramName)
        {
            if (sampleRate < MinSampleRate || sampleRate > MaxSampleRate)
            {
                throw new ArgumentOutOfRangeException(paramName);
            }
        }

        private static void ValidateChannels(int channels, string paramName)
        {
            if (channels < MinChannels || channels > MaxChannels)
            {
                throw new ArgumentOutOfRangeException(paramName);
            }
        }

        public byte[] Convert(byte[] input, int offset, int count)
        {
            if (input == null)
            {
                throw new ArgumentNullException("input");
            }
            if (offset < 0 || count < 0 || offset + count > input.Length)
            {
                throw new ArgumentOutOfRangeException("count");
            }
            if (count == 0)
            {
                return new byte[0];
            }

            int totalBytes = _carryLength + count;
            int inFrames = totalBytes / _inputFrameBytes;
            if (inFrames == 0)
            {
                // キャリーオーバー結合後も 1 フレーム未満：状態を更新せず早期リターン
                Buffer.BlockCopy(input, offset, _carryBuffer, _carryLength, count);
                _carryLength += count;
                return new byte[0];
            }

            int bytesToConsume = inFrames * _inputFrameBytes;
            int remainder = totalBytes - bytesToConsume;
            byte[] combined = new byte[bytesToConsume];
            if (_carryLength > 0)
            {
                Buffer.BlockCopy(_carryBuffer, 0, combined, 0, _carryLength);
                int fromInput = bytesToConsume - _carryLength;
                Buffer.BlockCopy(input, offset, combined, _carryLength, fromInput);
                if (remainder > 0)
                {
                    Buffer.BlockCopy(input, offset + fromInput, _carryBuffer, 0, remainder);
                }
            }
            else
            {
                Buffer.BlockCopy(input, offset, combined, 0, bytesToConsume);
                if (remainder > 0)
                {
                    Buffer.BlockCopy(input, offset + bytesToConsume, _carryBuffer, 0, remainder);
                }
            }
            _carryLength = remainder;

            double[] mixed = DecodeAndMixFrames(combined, inFrames);

            if (_inputFormat.SampleRate == _targetSampleRate)
            {
                byte[] directOut = new byte[inFrames * _targetChannels * 2];
                int outPos = 0;
                for (int i = 0; i < mixed.Length; i++)
                {
                    WriteInt16Le(directOut, outPos, mixed[i]);
                    outPos += 2;
                }
                return directOut;
            }

            using (MemoryStream ms = new MemoryStream())
            {
                byte[] frameBytes = new byte[_targetChannels * 2];
                long upperBound = (_consumedInFrames + inFrames - 1) * _outRateReduced;
                while ((_globalOutFrames * _inRateReduced) < upperBound)
                {
                    long numer = _globalOutFrames * _inRateReduced;
                    long globalIdx = numer / _outRateReduced;
                    long rem = numer % _outRateReduced;
                    int idx = (int)(globalIdx - _consumedInFrames);
                    double frac = (double)rem / (double)_outRateReduced;
                    int outPos = 0;

                    if (idx < 0)
                    {
                        for (int ch = 0; ch < _targetChannels; ch++)
                        {
                            double s1 = mixed[ch];
                            double s0 = _hasPrevFrame ? _prevFrame[ch] : s1;
                            WriteInt16Le(frameBytes, outPos, s0 * (1.0 - frac) + s1 * frac);
                            outPos += 2;
                        }
                    }
                    else
                    {
                        int base0 = idx * _targetChannels;
                        int base1 = (idx + 1) * _targetChannels;
                        for (int ch = 0; ch < _targetChannels; ch++)
                        {
                            double s0 = mixed[base0 + ch];
                            double s1 = mixed[base1 + ch];
                            WriteInt16Le(frameBytes, outPos, s0 * (1.0 - frac) + s1 * frac);
                            outPos += 2;
                        }
                    }

                    ms.Write(frameBytes, 0, frameBytes.Length);
                    _globalOutFrames++;
                }

                int lastFrameOffset = (inFrames - 1) * _targetChannels;
                for (int ch = 0; ch < _targetChannels; ch++)
                {
                    _prevFrame[ch] = mixed[lastFrameOffset + ch];
                }
                _hasPrevFrame = true;
                _consumedInFrames += inFrames;

                return ms.ToArray();
            }
        }

        public byte[] Flush()
        {
            byte[] output = new byte[0];

            if (_inputFormat.SampleRate != _targetSampleRate
                && _hasPrevFrame
                && (_globalOutFrames * _inRateReduced) < (_consumedInFrames * _outRateReduced))
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] frameBytes = new byte[_targetChannels * 2];
                    long endBound = _consumedInFrames * _outRateReduced;
                    while (_hasPrevFrame && (_globalOutFrames * _inRateReduced) < endBound)
                    {
                        int outPos = 0;
                        for (int ch = 0; ch < _targetChannels; ch++)
                        {
                            WriteInt16Le(frameBytes, outPos, _prevFrame[ch]);
                            outPos += 2;
                        }
                        ms.Write(frameBytes, 0, frameBytes.Length);
                        _globalOutFrames++;
                    }
                    output = ms.ToArray();
                }
            }

            _hasPrevFrame = false;
            _globalOutFrames = 0;
            _consumedInFrames = 0;
            _carryLength = 0;
            Array.Clear(_prevFrame, 0, _prevFrame.Length);
            Array.Clear(_carryBuffer, 0, _carryBuffer.Length);

            return output;
        }

        private double[] DecodeAndMixFrames(byte[] data, int inFrames)
        {
            int inCh = _inputFormat.Channels;
            int outCh = _targetChannels;
            double[] result = new double[inFrames * outCh];
            double[] frame = new double[inCh];

            int pos = 0;
            int outPos = 0;

            for (int f = 0; f < inFrames; f++)
            {
                for (int c = 0; c < inCh; c++)
                {
                    frame[c] = DecodeSample(data, pos);
                    pos += _bytesPerSample;
                }

                if (inCh == outCh)
                {
                    for (int c = 0; c < outCh; c++)
                    {
                        result[outPos + c] = ClampUnit(frame[c]);
                    }
                }
                else if (inCh == 1 && outCh == 2)
                {
                    double m = ClampUnit(frame[0]);
                    result[outPos] = m;
                    result[outPos + 1] = m;
                }
                else if (inCh == 2 && outCh == 1)
                {
                    result[outPos] = ClampUnit(0.5 * (frame[0] + frame[1]));
                }
                else
                {
                    double left;
                    double right;
                    DownmixMultiToStereo(frame, inCh, out left, out right);
                    if (outCh == 2)
                    {
                        result[outPos] = left;
                        result[outPos + 1] = right;
                    }
                    else
                    {
                        result[outPos] = ClampUnit(0.5 * (left + right));
                    }
                }

                outPos += outCh;
            }

            return result;
        }

        private static void DownmixMultiToStereo(double[] frame, int inCh, out double left, out double right)
        {
            if (inCh == 6)
            {
                // 5.1ch 標準順: FL, FR, FC, LFE, BL, BR（LFE 除外）
                left = ClampUnit((frame[0] + CenterSurroundGain * frame[2] + CenterSurroundGain * frame[4]) * Surround51Scale);
                right = ClampUnit((frame[1] + CenterSurroundGain * frame[2] + CenterSurroundGain * frame[5]) * Surround51Scale);
                return;
            }

            if (inCh == 8)
            {
                // 7.1ch 標準順: FL, FR, FC, LFE, BL, BR, SL, SR（LFE 除外）
                left = ClampUnit((frame[0] + CenterSurroundGain * frame[2] + CenterSurroundGain * frame[4] + CenterSurroundGain * frame[6]) * Surround71Scale);
                right = ClampUnit((frame[1] + CenterSurroundGain * frame[2] + CenterSurroundGain * frame[5] + CenterSurroundGain * frame[7]) * Surround71Scale);
                return;
            }

            // その他多ch（3..5, 7, 9ch以上）: Ch0->L, Ch1->R, Ch2->左右0.7071, 残余偶数->L・奇数->R 0.7071
            double l = frame[0];
            double r = frame[1];
            double lWeight = 1.0;
            double rWeight = 1.0;

            if (inCh >= 3)
            {
                l += CenterSurroundGain * frame[2];
                r += CenterSurroundGain * frame[2];
                lWeight += CenterSurroundGain;
                rWeight += CenterSurroundGain;
            }

            for (int c = 3; c < inCh; c++)
            {
                if (c % 2 == 0)
                {
                    l += CenterSurroundGain * frame[c];
                    lWeight += CenterSurroundGain;
                }
                else
                {
                    r += CenterSurroundGain * frame[c];
                    rWeight += CenterSurroundGain;
                }
            }

            double maxWeight = Math.Max(lWeight, rWeight);
            left = ClampUnit(l / maxWeight);
            right = ClampUnit(r / maxWeight);
        }

        private double DecodeSample(byte[] data, int offset)
        {
            switch (_inputFormat.SampleEncoding)
            {
                case PcmSampleEncoding.Int16:
                    {
                        short s = (short)(data[offset] | (data[offset + 1] << 8));
                        return s >= 0 ? (s / 32767.0) : (s / 32768.0);
                    }
                case PcmSampleEncoding.Int24:
                    {
                        int raw = data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16);
                        if ((raw & 0x00800000) != 0)
                        {
                            raw |= unchecked((int)0xFF000000);
                        }
                        return raw >= 0 ? (raw / 8388607.0) : (raw / 8388608.0);
                    }
                case PcmSampleEncoding.Int32:
                    {
                        int raw = data[offset]
                            | (data[offset + 1] << 8)
                            | (data[offset + 2] << 16)
                            | (data[offset + 3] << 24);
                        return raw >= 0 ? (raw / 2147483647.0) : (raw / 2147483648.0);
                    }
                case PcmSampleEncoding.Float32:
                    {
                        float f;
                        if (BitConverter.IsLittleEndian)
                        {
                            f = BitConverter.ToSingle(data, offset);
                        }
                        else
                        {
                            byte[] tmp = new byte[4];
                            tmp[0] = data[offset + 3];
                            tmp[1] = data[offset + 2];
                            tmp[2] = data[offset + 1];
                            tmp[3] = data[offset];
                            f = BitConverter.ToSingle(tmp, 0);
                        }

                        if (float.IsNaN(f))
                        {
                            return 0.0;
                        }
                        if (float.IsPositiveInfinity(f))
                        {
                            return 1.0;
                        }
                        if (float.IsNegativeInfinity(f))
                        {
                            return -1.0;
                        }
                        return ClampUnit((double)f);
                    }
                default:
                    throw new ArgumentOutOfRangeException("SampleEncoding");
            }
        }

        private static double ClampUnit(double value)
        {
            if (double.IsNaN(value))
            {
                return 0.0;
            }
            if (value > 1.0)
            {
                return 1.0;
            }
            if (value < -1.0)
            {
                return -1.0;
            }
            return value;
        }

        private static void WriteInt16Le(byte[] buffer, int offset, double value)
        {
            double clamped = ClampUnit(value);
            double scaled = clamped >= 0.0 ? clamped * 32767.0 : clamped * 32768.0;
            int quantized = (int)Math.Round(scaled);
            if (quantized > 32767)
            {
                quantized = 32767;
            }
            else if (quantized < -32768)
            {
                quantized = -32768;
            }

            short s = (short)quantized;
            buffer[offset] = (byte)(s & 0xFF);
            buffer[offset + 1] = (byte)((s >> 8) & 0xFF);
        }
    }
}
