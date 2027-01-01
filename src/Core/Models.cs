using System;
using System.Collections.Generic;

namespace EasyCdMp3.Core
{
    public enum AppErrorCode
    {
        None = 0,
        Unknown = 1,
        MediaFoundationMp3Unavailable = 2,
        CdDriveNotFound = 3,
        CdNoMedia = 4,
        CdDataOnly = 5,
        CdReadError = 6,
        CdTocInvalid = 7,
        UnsupportedInputFormat = 8,
        DiskFull = 9,
        OutputAccessDenied = 10,
        OutputPathTooLong = 11,
        OutputPathInvalid = 12,
        OutputFileCollision = 13,
        NetworkOffline = 14,
        LookupTimeout = 15,
        LookupRateLimited = 16,
        LookupHostRejected = 17,
        LookupFailed = 18,
        LookupNotFound = 19,
        InvalidDiscId = 20,
        InvalidCoverImage = 21,
        InvalidId3Tag = 22,
        InvalidJson = 23,
        SettingsCorrupted = 24,
        NoTracksSelected = 25,
        InputFileNotFound = 26,
        Cancelled = 27,
        DrmProtectedOrUnreadable = 28
    }

    public enum PcmSampleEncoding
    {
        Int16 = 1,
        Int24 = 2,
        Int32 = 3,
        Float32 = 4
    }

    public enum ConvertOutputMode
    {
        SameAsSource = 0,
        CustomDirectory = 1
    }

    public enum ConversionItemStatus
    {
        Pending = 0,
        Running = 1,
        Succeeded = 2,
        Failed = 3,
        Skipped = 4,
        Cancelled = 5
    }

    public enum JobProgressKind
    {
        ItemStarted = 0,
        Progress = 1,
        ItemCompleted = 2,
        ItemFailed = 3,
        Warning = 4,
        Finished = 5,
        Cancelled = 6
    }

    public enum JobCompletionStatus
    {
        Completed = 0,
        CompletedWithWarnings = 1,
        Failed = 2,
        Cancelled = 3
    }

    public enum UrlRequestContext
    {
        MusicBrainzApi = 0,
        ItunesApi = 1,
        CoverArtArchiveImage = 2,
        ItunesCoverImage = 3
    }

    public sealed class PcmFormat
    {
        public PcmFormat(PcmSampleEncoding sampleEncoding, int sampleRate, int channels, uint channelMask)
        {
            SampleEncoding = sampleEncoding;
            SampleRate = sampleRate;
            Channels = channels;
            ChannelMask = channelMask;
        }

        public PcmFormat(PcmSampleEncoding sampleEncoding, int sampleRate, int channels)
            : this(sampleEncoding, sampleRate, channels, 0u)
        {
        }

        public PcmSampleEncoding SampleEncoding { get; set; }
        public int SampleRate { get; set; }
        public int Channels { get; set; }
        public uint ChannelMask { get; set; }
    }

    public sealed class AudioQuality
    {
        public AudioQuality()
        {
            BitrateKbps = QualityPresets.DefaultBitrateKbps;
            Channels = QualityPresets.DefaultChannels;
            PreferredSampleRate = QualityPresets.DefaultSampleRate;
        }

        public AudioQuality(int bitrateKbps, int channels, int preferredSampleRate)
        {
            BitrateKbps = bitrateKbps;
            Channels = channels;
            PreferredSampleRate = preferredSampleRate;
        }

        public int BitrateKbps { get; set; }
        public int Channels { get; set; }
        public int PreferredSampleRate { get; set; }

        public static AudioQuality CreateDefault()
        {
            return new AudioQuality(
                QualityPresets.DefaultBitrateKbps,
                QualityPresets.DefaultChannels,
                QualityPresets.DefaultSampleRate);
        }
    }

    public sealed class CdDriveInfo
    {
        public CdDriveInfo()
        {
            DriveLetter = string.Empty;
            DisplayName = string.Empty;
            VolumeLabel = string.Empty;
        }

        public string DriveLetter { get; set; }
        public string DisplayName { get; set; }
        public bool HasMedia { get; set; }
        public bool IsVirtual { get; set; }
        public string VolumeLabel { get; set; }
    }

    public sealed class CdTrack
    {
        public CdTrack()
        {
            Title = string.Empty;
            Artist = string.Empty;
        }

        public int TrackNumber { get; set; }
        public int StartLba { get; set; }
        public int EndLbaExclusive { get; set; }
        public int SectorCount { get; set; }
        public double DurationSeconds { get; set; }
        public bool IsAudio { get; set; }
        public bool IsSelected { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public byte Control { get; set; }
    }

    public sealed class CdToc
    {
        public CdToc()
        {
            Tracks = new List<CdTrack>();
            AudioTracks = new List<CdTrack>();
            DiscId = string.Empty;
        }

        public int FirstTrack { get; set; }
        public int LastTrack { get; set; }
        public int LeadOutOffset { get; set; }
        public List<CdTrack> Tracks { get; set; }
        public List<CdTrack> AudioTracks { get; set; }
        public bool IsMultiSession { get; set; }
        public bool UsedFallbackStandardToc { get; set; }
        public bool HasAmbiguousSessionBoundary { get; set; }
        public string DiscId { get; set; }
    }

    public sealed class TrackMetadata
    {
        public TrackMetadata()
        {
            Title = string.Empty;
            Artist = string.Empty;
            Album = string.Empty;
        }

        public string Title { get; set; }
        public string Artist { get; set; }
        public string Album { get; set; }
        public int? TrackNumber { get; set; }
        public int? TrackTotal { get; set; }
        public int? Year { get; set; }
        public byte[] CoverImageBytes { get; set; }
        public string CoverMimeType { get; set; }

        public bool HasAnyField()
        {
            return !string.IsNullOrEmpty(Title)
                || !string.IsNullOrEmpty(Artist)
                || !string.IsNullOrEmpty(Album)
                || TrackNumber.HasValue
                || Year.HasValue
                || (CoverImageBytes != null && CoverImageBytes.Length > 0);
        }
    }

    public sealed class RipRequest
    {
        public RipRequest()
        {
            DriveLetter = string.Empty;
            SelectedTracks = new List<CdTrack>();
            AlbumTitle = string.Empty;
            AlbumArtist = string.Empty;
            OutputDirectory = string.Empty;
            Quality = AudioQuality.CreateDefault();
        }

        public string DriveLetter { get; set; }
        public CdToc Toc { get; set; }
        public List<CdTrack> SelectedTracks { get; set; }
        public string AlbumTitle { get; set; }
        public string AlbumArtist { get; set; }
        public int? Year { get; set; }
        public byte[] CoverImageBytes { get; set; }
        public string CoverMimeType { get; set; }
        public string OutputDirectory { get; set; }
        public AudioQuality Quality { get; set; }
    }

    public sealed class RipTrackResult
    {
        public RipTrackResult()
        {
            Title = string.Empty;
            OutputPath = string.Empty;
            UserMessage = string.Empty;
            Warnings = new List<string>();
        }

        public int TrackNumber { get; set; }
        public string Title { get; set; }
        public bool Succeeded { get; set; }
        public string OutputPath { get; set; }
        public int? AppliedBitrateKbps { get; set; }
        public AppErrorCode? ErrorCode { get; set; }
        public string UserMessage { get; set; }
        public List<string> Warnings { get; set; }
    }

    public sealed class RipBatchResult
    {
        public RipBatchResult()
        {
            OutputDirectory = string.Empty;
            TrackResults = new List<RipTrackResult>();
            Warnings = new List<string>();
            UserMessage = string.Empty;
        }

        public JobCompletionStatus Status { get; set; }
        public string OutputDirectory { get; set; }
        public List<RipTrackResult> TrackResults { get; set; }
        public List<string> Warnings { get; set; }
        public AppErrorCode? ErrorCode { get; set; }
        public string UserMessage { get; set; }
    }

    public sealed class ConversionItem
    {
        public ConversionItem()
        {
            Id = string.Empty;
            SourcePath = string.Empty;
            Extension = string.Empty;
            OutputPath = string.Empty;
            UserMessage = string.Empty;
            Status = ConversionItemStatus.Pending;
        }

        public string Id { get; set; }
        public string SourcePath { get; set; }
        public string Extension { get; set; }
        public long FileSizeBytes { get; set; }
        public double? EstimatedDurationSeconds { get; set; }
        public ConversionItemStatus Status { get; set; }
        public string OutputPath { get; set; }
        public int? AppliedBitrateKbps { get; set; }
        public AppErrorCode? ErrorCode { get; set; }
        public string UserMessage { get; set; }
    }

    public sealed class ConversionItemResult
    {
        public ConversionItemResult()
        {
            Id = string.Empty;
            SourcePath = string.Empty;
            OutputPath = string.Empty;
            UserMessage = string.Empty;
            Warnings = new List<string>();
        }

        public string Id { get; set; }
        public string SourcePath { get; set; }
        public ConversionItemStatus Status { get; set; }
        public string OutputPath { get; set; }
        public int? AppliedBitrateKbps { get; set; }
        public AppErrorCode? ErrorCode { get; set; }
        public string UserMessage { get; set; }
        public List<string> Warnings { get; set; }
    }

    public sealed class BatchConversionRequest
    {
        public BatchConversionRequest()
        {
            InputPaths = new List<string>();
            OutputMode = ConvertOutputMode.SameAsSource;
            OutputDirectory = string.Empty;
            Quality = AudioQuality.CreateDefault();
            PreserveExistingTags = true;
        }

        public List<string> InputPaths { get; set; }
        public ConvertOutputMode OutputMode { get; set; }
        public string OutputDirectory { get; set; }
        public AudioQuality Quality { get; set; }
        public bool PreserveExistingTags { get; set; }
    }

    public sealed class BatchConversionResult
    {
        public BatchConversionResult()
        {
            Items = new List<ConversionItem>();
            Results = new List<ConversionItemResult>();
            Warnings = new List<string>();
            UserMessage = string.Empty;
        }

        public JobCompletionStatus Status { get; set; }
        public List<ConversionItem> Items { get; set; }
        public List<ConversionItemResult> Results { get; set; }
        public List<string> Warnings { get; set; }
        public int SucceededCount { get; set; }
        public int FailedCount { get; set; }
        public int SkippedCount { get; set; }
        public AppErrorCode? ErrorCode { get; set; }
        public string UserMessage { get; set; }
    }

    public sealed class LookupCandidate
    {
        public LookupCandidate()
        {
            Source = string.Empty;
            Title = string.Empty;
            Artist = string.Empty;
            Tracks = new List<TrackMetadata>();
            CoverArtUrl = string.Empty;
            ReleaseId = string.Empty;
        }

        public string Source { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public int? Year { get; set; }
        public int TrackCount { get; set; }
        public List<TrackMetadata> Tracks { get; set; }
        public string CoverArtUrl { get; set; }
        public byte[] CoverImageBytes { get; set; }
        public string CoverMimeType { get; set; }
        public string ReleaseId { get; set; }
    }

    public sealed class AlbumLookupResult
    {
        public AlbumLookupResult()
        {
            Candidates = new List<LookupCandidate>();
            UserMessage = string.Empty;
            Detail = string.Empty;
        }

        public bool Success { get; set; }
        public List<LookupCandidate> Candidates { get; set; }
        public AppErrorCode? ErrorCode { get; set; }
        public string UserMessage { get; set; }
        public string Detail { get; set; }

        public static AlbumLookupResult Fail(AppErrorCode code, string detail)
        {
            AlbumLookupResult result = new AlbumLookupResult();
            result.Success = false;
            result.ErrorCode = code;
            result.UserMessage = ErrorCatalog.FormatUserMessage(code);
            result.Detail = detail ?? string.Empty;
            return result;
        }
    }

    public sealed class AppSettings
    {
        public const int CurrentSchemaVersion = 1;

        public AppSettings()
        {
            SchemaVersion = CurrentSchemaVersion;
            OutputDirectory = string.Empty;
            ConvertOutputMode = ConvertOutputMode.SameAsSource;
            ConvertOutputDirectory = string.Empty;
            DefaultBitrateKbps = QualityPresets.DefaultBitrateKbps;
            DefaultChannels = QualityPresets.DefaultChannels;
        }

        public int SchemaVersion { get; set; }
        public string OutputDirectory { get; set; }
        public ConvertOutputMode ConvertOutputMode { get; set; }
        public string ConvertOutputDirectory { get; set; }
        public int DefaultBitrateKbps { get; set; }
        public int DefaultChannels { get; set; }
    }

    public sealed class SettingsLoadResult
    {
        public SettingsLoadResult()
        {
            Settings = new AppSettings();
            StorageDirectory = string.Empty;
            SettingsFilePath = string.Empty;
            WarningMessage = string.Empty;
        }

        public AppSettings Settings { get; set; }
        public string StorageDirectory { get; set; }
        public string SettingsFilePath { get; set; }
        public bool UsedFallbackDirectory { get; set; }
        public bool WasRecovered { get; set; }
        public AppErrorCode? WarningCode { get; set; }
        public string WarningMessage { get; set; }
    }

    public sealed class JobProgressEvent
    {
        public JobProgressEvent()
        {
            StatusText = string.Empty;
            OutputPath = string.Empty;
            Detail = string.Empty;
        }

        public JobProgressKind Kind { get; set; }
        public int ItemIndex { get; set; }
        public int ItemCount { get; set; }
        public int ItemPercent { get; set; }
        public int OverallPercent { get; set; }
        public string StatusText { get; set; }
        public string OutputPath { get; set; }
        public AppErrorCode? ErrorCode { get; set; }
        public string Detail { get; set; }
    }

    public sealed class AppErrorInfo
    {
        public AppErrorInfo(AppErrorCode code, string title, string message, string guidance)
        {
            Code = code;
            Title = title;
            Message = message;
            Guidance = guidance;
        }

        public AppErrorCode Code { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
        public string Guidance { get; set; }
    }

    public sealed class AppException : Exception
    {
        public AppException(AppErrorCode errorCode)
            : this(errorCode, null, null, null)
        {
        }

        public AppException(AppErrorCode errorCode, string technicalDetail)
            : this(errorCode, null, technicalDetail, null)
        {
        }

        public AppException(AppErrorCode errorCode, string technicalDetail, Exception innerException)
            : this(errorCode, null, technicalDetail, innerException)
        {
        }

        public AppException(AppErrorCode errorCode, string userMessage, string technicalDetail, Exception innerException)
            : base(string.IsNullOrEmpty(userMessage) ? ErrorCatalog.Get(errorCode).Message : userMessage, innerException)
        {
            ErrorCode = errorCode;
            UserMessage = string.IsNullOrEmpty(userMessage) ? ErrorCatalog.FormatUserMessage(errorCode) : userMessage;
            TechnicalDetail = technicalDetail ?? string.Empty;
        }

        public AppErrorCode ErrorCode { get; set; }
        public string UserMessage { get; set; }
        public string TechnicalDetail { get; set; }
    }

    public sealed class Result<T>
    {
        private Result()
        {
            UserMessage = string.Empty;
            TechnicalDetail = string.Empty;
        }

        public bool IsSuccess { get; set; }
        public T Value { get; set; }
        public AppErrorCode ErrorCode { get; set; }
        public string UserMessage { get; set; }
        public string TechnicalDetail { get; set; }

        public static Result<T> Ok(T value)
        {
            Result<T> result = new Result<T>();
            result.IsSuccess = true;
            result.Value = value;
            result.ErrorCode = AppErrorCode.None;
            return result;
        }

        public static Result<T> Fail(AppErrorCode code, string technicalDetail)
        {
            return Fail(code, ErrorCatalog.FormatUserMessage(code), technicalDetail);
        }

        public static Result<T> Fail(AppErrorCode code, string userMessage, string technicalDetail)
        {
            Result<T> result = new Result<T>();
            result.IsSuccess = false;
            result.ErrorCode = code;
            result.UserMessage = userMessage ?? string.Empty;
            result.TechnicalDetail = technicalDetail ?? string.Empty;
            return result;
        }
    }

    public sealed class MfDiagnosticResult
    {
        public MfDiagnosticResult()
        {
            SupportedSampleRates = new List<int>();
            TechnicalDetail = string.Empty;
        }

        public bool IsAvailable { get; set; }
        public int Mp3EncoderCount { get; set; }
        public List<int> SupportedSampleRates { get; set; }
        public AppErrorCode? ErrorCode { get; set; }
        public string TechnicalDetail { get; set; }
    }

    public sealed class HttpBinaryResponse
    {
        public HttpBinaryResponse()
        {
            ContentType = string.Empty;
            Body = new byte[0];
            FinalUrl = string.Empty;
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public int StatusCode { get; set; }
        public string ContentType { get; set; }
        public byte[] Body { get; set; }
        public string FinalUrl { get; set; }
        public Dictionary<string, string> Headers { get; set; }
    }

    public sealed class ImageValidationResult
    {
        public ImageValidationResult()
        {
            MimeType = string.Empty;
            Reason = string.Empty;
            ErrorCode = AppErrorCode.None;
        }

        public bool IsValid { get; set; }
        public string MimeType { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public AppErrorCode ErrorCode { get; set; }
        public string Reason { get; set; }

        public static ImageValidationResult Ok(string mimeType, int width, int height)
        {
            ImageValidationResult result = new ImageValidationResult();
            result.IsValid = true;
            result.MimeType = mimeType;
            result.Width = width;
            result.Height = height;
            result.ErrorCode = AppErrorCode.None;
            return result;
        }

        public static ImageValidationResult Fail(string reason)
        {
            ImageValidationResult result = new ImageValidationResult();
            result.IsValid = false;
            result.ErrorCode = AppErrorCode.InvalidCoverImage;
            result.Reason = reason ?? string.Empty;
            return result;
        }
    }
}
