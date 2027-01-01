using System;
using System.Collections.Generic;
using System.Globalization;
using EasyCdMp3.Core;

namespace EasyCdMp3.Windows
{
    public static class MediaFoundationDiagnostics
    {
        public static MfDiagnosticResult CheckAvailability(DiagnosticLogger logger)
        {
            MfDiagnosticResult result = new MfDiagnosticResult();
            bool comInitialized = false;
            bool mfStarted = false;

            try
            {
                int comHr = MediaFoundationInterop.CoInitializeEx(IntPtr.Zero, MediaFoundationInterop.COINIT_MULTITHREADED);
                if (comHr == MediaFoundationInterop.S_OK || comHr == MediaFoundationInterop.S_FALSE)
                {
                    comInitialized = true;
                }
                else if (comHr == MediaFoundationInterop.RPC_E_CHANGED_MODE)
                {
                    // 既に別アパートメントで初期化済みの場合は CoUninitialize 対象外で続行
                    comInitialized = false;
                }
                else if (comHr < 0)
                {
                    result.IsAvailable = false;
                    result.ErrorCode = AppErrorCode.MediaFoundationMp3Unavailable;
                    result.TechnicalDetail = "CoInitializeEx failed hr=0x" + comHr.ToString("X8", CultureInfo.InvariantCulture);
                    LogError(logger, result.TechnicalDetail, comHr);
                    return result;
                }

                int mfHr = MediaFoundationInterop.MFStartup(
                    MediaFoundationInterop.MF_VERSION,
                    MediaFoundationInterop.MFSTARTUP_NOSOCKET);
                if (mfHr < 0)
                {
                    result.IsAvailable = false;
                    result.ErrorCode = AppErrorCode.MediaFoundationMp3Unavailable;
                    result.TechnicalDetail = "MFStartup failed hr=0x" + mfHr.ToString("X8", CultureInfo.InvariantCulture);
                    LogError(logger, result.TechnicalDetail, mfHr);
                    return result;
                }
                mfStarted = true;

                uint usedFlags;
                int enumHr;
                IMFCollection collection = EnumerateMp3OutputTypes(out usedFlags, out enumHr);
                if (collection == null)
                {
                    result.IsAvailable = false;
                    result.ErrorCode = AppErrorCode.MediaFoundationMp3Unavailable;
                    result.TechnicalDetail = "No MP3 encoder output types found hr=0x" + enumHr.ToString("X8", CultureInfo.InvariantCulture);
                    LogError(logger, result.TechnicalDetail, enumHr);
                    return result;
                }

                try
                {
                    uint count = 0;
                    int countHr = collection.GetElementCount(out count);
                    if (countHr < 0 || count == 0)
                    {
                        result.IsAvailable = false;
                        result.ErrorCode = AppErrorCode.MediaFoundationMp3Unavailable;
                        result.TechnicalDetail = "MP3 output collection empty hr=0x" + countHr.ToString("X8", CultureInfo.InvariantCulture);
                        return result;
                    }

                    HashSet<int> sampleRates = new HashSet<int>();
                    Guid srKey = MediaFoundationInterop.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                    for (uint i = 0; i < count; i++)
                    {
                        object elemObj = null;
                        try
                        {
                            if (collection.GetElement(i, out elemObj) >= 0 && elemObj != null)
                            {
                                IMFMediaType mediaType = elemObj as IMFMediaType;
                                if (mediaType != null)
                                {
                                    uint sr;
                                    if (mediaType.GetUINT32(ref srKey, out sr) >= 0 && sr > 0)
                                    {
                                        sampleRates.Add((int)sr);
                                    }
                                }
                            }
                        }
                        finally
                        {
                            MediaFoundationInterop.SafeFinalReleaseComObject(elemObj);
                        }
                    }

                    List<int> sortedRates = new List<int>(sampleRates);
                    sortedRates.Sort();

                    result.IsAvailable = true;
                    result.Mp3EncoderCount = (int)count;
                    result.SupportedSampleRates = sortedRates;
                    result.TechnicalDetail = string.Format(
                        CultureInfo.InvariantCulture,
                        "MF MP3 available: count={0}, flags=0x{1:X2}",
                        count,
                        usedFlags);
                    return result;
                }
                finally
                {
                    MediaFoundationInterop.SafeFinalReleaseComObject(collection);
                }
            }
            catch (DllNotFoundException ex)
            {
                result.IsAvailable = false;
                result.ErrorCode = AppErrorCode.MediaFoundationMp3Unavailable;
                result.TechnicalDetail = "Media Foundation DLL missing: " + ex.GetType().Name;
                LogError(logger, result.TechnicalDetail, null);
                return result;
            }
            catch (EntryPointNotFoundException ex)
            {
                result.IsAvailable = false;
                result.ErrorCode = AppErrorCode.MediaFoundationMp3Unavailable;
                result.TechnicalDetail = "Media Foundation entry point missing: " + ex.GetType().Name;
                LogError(logger, result.TechnicalDetail, null);
                return result;
            }
            catch (Exception ex)
            {
                result.IsAvailable = false;
                result.ErrorCode = AppErrorCode.MediaFoundationMp3Unavailable;
                result.TechnicalDetail = "MF diagnostic exception: " + ex.GetType().Name;
                LogError(logger, result.TechnicalDetail, ex.HResult);
                return result;
            }
            finally
            {
                if (mfStarted)
                {
                    MediaFoundationInterop.MFShutdown();
                }
                if (comInitialized)
                {
                    MediaFoundationInterop.CoUninitialize();
                }
            }
        }

        internal static IMFCollection EnumerateMp3OutputTypes(out uint usedFlags, out int lastHr)
        {
            Guid mp3SubType = MediaFoundationInterop.MFAudioFormat_MP3;

            // 優先: SYNCMFT | LOCALMFT | SORTANDFILTER (0x51)
            usedFlags = MediaFoundationInterop.MFT_ENUM_FLAG_PREFERRED_MP3;
            IMFCollection collection = null;
            lastHr = MediaFoundationInterop.MFTranscodeGetAudioOutputAvailableTypes(
                ref mp3SubType,
                usedFlags,
                null,
                out collection);

            if (lastHr >= 0 && collection != null)
            {
                uint count;
                if (collection.GetElementCount(out count) >= 0 && count > 0)
                {
                    return collection;
                }
                MediaFoundationInterop.SafeFinalReleaseComObject(collection);
                collection = null;
            }

            // 失敗または 0 件時のみフォールバック: ALL | SORTANDFILTER (0x7F)
            usedFlags = MediaFoundationInterop.MFT_ENUM_FLAG_FALLBACK_MP3;
            lastHr = MediaFoundationInterop.MFTranscodeGetAudioOutputAvailableTypes(
                ref mp3SubType,
                usedFlags,
                null,
                out collection);

            if (lastHr >= 0 && collection != null)
            {
                uint count;
                if (collection.GetElementCount(out count) >= 0 && count > 0)
                {
                    return collection;
                }
                MediaFoundationInterop.SafeFinalReleaseComObject(collection);
                collection = null;
            }

            return null;
        }

        private static void LogError(DiagnosticLogger logger, string detail, int? hresult)
        {
            if (logger != null)
            {
                logger.LogError("MediaFoundationDiagnostics", AppErrorCode.MediaFoundationMp3Unavailable, detail, null, hresult);
            }
        }
    }
}
