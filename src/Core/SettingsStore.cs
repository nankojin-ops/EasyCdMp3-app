using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace EasyCdMp3.Core
{
    public sealed class SettingsStore : ISettingsStore
    {
        public const int MaxSettingsFileBytes = 65536;
        public const string SettingsFileName = "settings.json";

        private readonly IFileSystem _fileSystem;
        private readonly string _appDirectory;
        private readonly string _localAppDataDirectory;
        private readonly string _defaultMusicDirectory;
        private readonly DiagnosticLogger _logger;

        public SettingsStore(
            string appDirectory,
            string defaultMusicDirectory,
            DiagnosticLogger logger)
            : this(
                new SystemFileSystem(),
                appDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                defaultMusicDirectory,
                logger)
        {
        }

        public SettingsStore(
            IFileSystem fileSystem,
            string appDirectory,
            string localAppDataDirectory,
            string defaultMusicDirectory,
            DiagnosticLogger logger)
        {
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }

            _fileSystem = fileSystem;
            _appDirectory = appDirectory ?? string.Empty;
            _localAppDataDirectory = localAppDataDirectory ?? string.Empty;
            _defaultMusicDirectory = defaultMusicDirectory ?? string.Empty;
            _logger = logger;
        }

        public string ResolveStorageDirectory(out bool usedFallback)
        {
            usedFallback = false;

            if (!string.IsNullOrWhiteSpace(_appDirectory) && _fileSystem.IsDirectoryWritable(_appDirectory))
            {
                return _appDirectory;
            }

            usedFallback = true;
            string fallbackDir = string.IsNullOrWhiteSpace(_localAppDataDirectory)
                ? string.Empty
                : Path.Combine(_localAppDataDirectory, "EasyCdMp3");

            if (!string.IsNullOrWhiteSpace(fallbackDir))
            {
                try
                {
                    if (!_fileSystem.DirectoryExists(fallbackDir))
                    {
                        _fileSystem.CreateDirectory(fallbackDir);
                    }
                }
                catch (Exception ex)
                {
                    if (_logger != null)
                    {
                        _logger.LogWarning("SettingsStore", "Failed to create fallback dir: " + ex.GetType().Name);
                    }
                }
            }

            return fallbackDir;
        }

        public SettingsLoadResult Load()
        {
            bool usedFallback;
            string storageDir = ResolveStorageDirectory(out usedFallback);
            string filePath = string.IsNullOrEmpty(storageDir) ? string.Empty : Path.Combine(storageDir, SettingsFileName);

            SettingsLoadResult result = new SettingsLoadResult();
            result.StorageDirectory = storageDir;
            result.SettingsFilePath = filePath;
            result.UsedFallbackDirectory = usedFallback;
            result.Settings = CreateDefaultSettings();

            // フォールバック時は読取元の確認（アプリフォルダに既存ファイルがあれば読み取る）
            string readPath = filePath;
            if (usedFallback && !string.IsNullOrWhiteSpace(_appDirectory))
            {
                string appSettingsPath = Path.Combine(_appDirectory, SettingsFileName);
                if (string.IsNullOrEmpty(filePath) || !_fileSystem.FileExists(filePath))
                {
                    if (_fileSystem.FileExists(appSettingsPath))
                    {
                        readPath = appSettingsPath;
                    }
                }
            }

            if (string.IsNullOrEmpty(readPath) || !_fileSystem.FileExists(readPath))
            {
                return result;
            }

            try
            {
                long size = _fileSystem.GetFileSize(readPath);
                if (size <= 0 || size > MaxSettingsFileBytes)
                {
                    MarkCorrupted(result, "Settings file size invalid or exceeds 64 KB.");
                    return result;
                }

                byte[] rawBytes = _fileSystem.ReadAllBytes(readPath);
                if (rawBytes == null || rawBytes.Length == 0 || rawBytes.Length > MaxSettingsFileBytes)
                {
                    MarkCorrupted(result, "Settings raw byte length invalid.");
                    return result;
                }

                JsonValue root = MiniJsonParser.Parse(rawBytes);
                if (root == null || root.Type != JsonValueType.Object)
                {
                    MarkCorrupted(result, "Settings JSON root is not an object.");
                    return result;
                }

                int? schemaVersion = root.GetInt32("schemaVersion");
                if (!schemaVersion.HasValue || schemaVersion.Value != AppSettings.CurrentSchemaVersion)
                {
                    MarkCorrupted(result, "Settings schemaVersion missing or unsupported.");
                    return result;
                }

                bool hadInvalidField = false;
                AppSettings loaded = CreateDefaultSettings();
                loaded.SchemaVersion = AppSettings.CurrentSchemaVersion;

                int? bitrate = root.GetInt32("defaultBitrateKbps");
                if (bitrate.HasValue && QualityPresets.IsValidBitrate(bitrate.Value))
                {
                    loaded.DefaultBitrateKbps = bitrate.Value;
                }
                else
                {
                    hadInvalidField = true;
                }

                int? channels = root.GetInt32("defaultChannels");
                if (channels.HasValue && QualityPresets.IsValidChannels(channels.Value))
                {
                    loaded.DefaultChannels = channels.Value;
                }
                else
                {
                    hadInvalidField = true;
                }

                ConvertOutputMode mode;
                if (TryParseConvertOutputMode(root.GetProperty("convertOutputMode"), out mode))
                {
                    loaded.ConvertOutputMode = mode;
                }
                else
                {
                    hadInvalidField = true;
                }

                string outputDir = root.GetString("outputDirectory");
                if (IsValidUsableDirectory(outputDir))
                {
                    loaded.OutputDirectory = outputDir;
                }
                else
                {
                    loaded.OutputDirectory = _defaultMusicDirectory;
                    hadInvalidField = true;
                }

                string convertDir = root.GetString("convertOutputDirectory");
                if (string.IsNullOrEmpty(convertDir))
                {
                    if (loaded.ConvertOutputMode == ConvertOutputMode.CustomDirectory)
                    {
                        loaded.ConvertOutputDirectory = _defaultMusicDirectory;
                        hadInvalidField = true;
                    }
                    else
                    {
                        loaded.ConvertOutputDirectory = string.Empty;
                    }
                }
                else if (IsValidUsableDirectory(convertDir))
                {
                    loaded.ConvertOutputDirectory = convertDir;
                }
                else
                {
                    loaded.ConvertOutputDirectory = _defaultMusicDirectory;
                    if (loaded.ConvertOutputMode == ConvertOutputMode.CustomDirectory)
                    {
                        loaded.ConvertOutputMode = ConvertOutputMode.SameAsSource;
                    }
                    hadInvalidField = true;
                }

                result.Settings = loaded;
                if (hadInvalidField)
                {
                    MarkCorrupted(result, "One or more settings fields fell back to defaults.");
                }
                return result;
            }
            catch (AppException ex)
            {
                MarkCorrupted(result, "Settings parse error: " + ex.ErrorCode.ToString());
                result.Settings = CreateDefaultSettings();
                return result;
            }
            catch (Exception ex)
            {
                MarkCorrupted(result, "Settings load error: " + ex.GetType().Name);
                result.Settings = CreateDefaultSettings();
                return result;
            }
        }

        public void Save(AppSettings settings)
        {
            if (settings == null)
            {
                throw new ArgumentNullException("settings");
            }

            bool usedFallback;
            string storageDir = ResolveStorageDirectory(out usedFallback);
            if (string.IsNullOrWhiteSpace(storageDir))
            {
                throw new AppException(AppErrorCode.OutputAccessDenied, "No writable settings directory available.");
            }

            if (!_fileSystem.DirectoryExists(storageDir))
            {
                _fileSystem.CreateDirectory(storageDir);
            }

            Dictionary<string, JsonValue> obj = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            obj["schemaVersion"] = JsonValue.FromNumber(AppSettings.CurrentSchemaVersion);
            obj["outputDirectory"] = JsonValue.FromString(settings.OutputDirectory ?? _defaultMusicDirectory);
            obj["convertOutputMode"] = JsonValue.FromString(settings.ConvertOutputMode.ToString());
            obj["convertOutputDirectory"] = JsonValue.FromString(settings.ConvertOutputDirectory ?? string.Empty);

            int bitrate = QualityPresets.IsValidBitrate(settings.DefaultBitrateKbps)
                ? settings.DefaultBitrateKbps
                : QualityPresets.DefaultBitrateKbps;
            int channels = QualityPresets.IsValidChannels(settings.DefaultChannels)
                ? settings.DefaultChannels
                : QualityPresets.DefaultChannels;

            obj["defaultBitrateKbps"] = JsonValue.FromNumber(bitrate);
            obj["defaultChannels"] = JsonValue.FromNumber(channels);

            string json = MiniJsonParser.Serialize(JsonValue.FromObject(obj));
            byte[] utf8Bytes = Encoding.UTF8.GetBytes(json);
            if (utf8Bytes.Length > MaxSettingsFileBytes)
            {
                throw new AppException(AppErrorCode.InvalidJson, "Serialized settings exceed 64 KB limit.");
            }

            string targetPath = Path.Combine(storageDir, SettingsFileName);
            byte[] randomBytes = new byte[6];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(randomBytes);
            }
            string tempPath = Path.Combine(storageDir, ".ec." + SystemFileSystem.ToLowerHex(randomBytes) + ".s.tmp");

            try
            {
                _fileSystem.WriteAllBytes(tempPath, utf8Bytes);
                _fileSystem.ReplaceFileAtomic(tempPath, targetPath);
            }
            catch (Exception)
            {
                try
                {
                    if (_fileSystem.FileExists(tempPath))
                    {
                        _fileSystem.DeleteFile(tempPath);
                    }
                }
                catch (Exception)
                {
                }
                throw;
            }
        }

        private AppSettings CreateDefaultSettings()
        {
            AppSettings defaults = new AppSettings();
            defaults.SchemaVersion = AppSettings.CurrentSchemaVersion;
            defaults.OutputDirectory = _defaultMusicDirectory;
            defaults.ConvertOutputMode = ConvertOutputMode.SameAsSource;
            defaults.ConvertOutputDirectory = string.Empty;
            defaults.DefaultBitrateKbps = QualityPresets.DefaultBitrateKbps;
            defaults.DefaultChannels = QualityPresets.DefaultChannels;
            return defaults;
        }

        private bool IsValidUsableDirectory(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return false;
            }
            if (PathSanitizer.ContainsControlOrNullChar(directoryPath))
            {
                return false;
            }
            if (!PathSanitizer.IsAbsolutePathLike(directoryPath))
            {
                return false;
            }

            try
            {
                // 存在しないドライブ・書込不可ディレクトリを拒否し、実在し書込可能な別ドライブは保持
                if (!_fileSystem.DirectoryExists(directoryPath))
                {
                    return false;
                }
                if (_fileSystem.GetAvailableFreeSpace(directoryPath) < 0)
                {
                    return false;
                }
                return _fileSystem.IsDirectoryWritable(directoryPath);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryParseConvertOutputMode(JsonValue value, out ConvertOutputMode mode)
        {
            mode = ConvertOutputMode.SameAsSource;
            if (value == null)
            {
                return false;
            }

            if (value.Type == JsonValueType.String)
            {
                if (string.Equals(value.StringValue, "SameAsSource", StringComparison.Ordinal))
                {
                    mode = ConvertOutputMode.SameAsSource;
                    return true;
                }
                if (string.Equals(value.StringValue, "CustomDirectory", StringComparison.Ordinal))
                {
                    mode = ConvertOutputMode.CustomDirectory;
                    return true;
                }
                return false;
            }

            return false;
        }

        private void MarkCorrupted(SettingsLoadResult result, string reason)
        {
            result.WasRecovered = true;
            result.WarningCode = AppErrorCode.SettingsCorrupted;
            result.WarningMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.SettingsCorrupted);
            if (_logger != null)
            {
                _logger.LogWarning("SettingsStore", reason);
            }
        }
    }
}
