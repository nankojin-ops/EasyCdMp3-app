using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace EasyCdMp3.Core
{
    public sealed class DiagnosticLogger
    {
        public const long MaxLogFileBytes = 1024L * 1024L;
        public const string LogFileName = "easycdmp3.log";
        public const string BackupLogFileName = "easycdmp3.log.1";

        private readonly object _sync = new object();
        private readonly string _logDirectory;
        private readonly string _logFilePath;
        private readonly string _backupLogFilePath;
        private readonly IClock _clock;

        public DiagnosticLogger(string logDirectory)
            : this(logDirectory, new SystemClock())
        {
        }

        public DiagnosticLogger(string logDirectory, IClock clock)
        {
            _logDirectory = logDirectory ?? string.Empty;
            _logFilePath = string.IsNullOrEmpty(_logDirectory) ? string.Empty : Path.Combine(_logDirectory, LogFileName);
            _backupLogFilePath = string.IsNullOrEmpty(_logDirectory) ? string.Empty : Path.Combine(_logDirectory, BackupLogFileName);
            _clock = clock ?? new SystemClock();
        }

        public string LogFilePath
        {
            get { return _logFilePath; }
        }

        public void LogInfo(string category, string message)
        {
            WriteEntry("INFO", category, message, null, null, null);
        }

        public void LogWarning(string category, string message)
        {
            WriteEntry("WARN", category, message, null, null, null);
        }

        public void LogError(string category, AppErrorCode code, string detail, int? win32Error, int? hresult)
        {
            WriteEntry("ERROR", category, detail, code, win32Error, hresult);
        }

        private void WriteEntry(
            string level,
            string category,
            string message,
            AppErrorCode? code,
            int? win32Error,
            int? hresult)
        {
            if (string.IsNullOrEmpty(_logDirectory) || string.IsNullOrEmpty(_logFilePath))
            {
                return;
            }

            try
            {
                string line = FormatLine(level, category, message, code, win32Error, hresult);
                byte[] lineBytes = Encoding.UTF8.GetBytes(line);

                lock (_sync)
                {
                    if (!Directory.Exists(_logDirectory))
                    {
                        Directory.CreateDirectory(_logDirectory);
                    }

                    RotateIfNeeded(lineBytes.Length);

                    using (FileStream fs = new FileStream(_logFilePath, FileMode.Append, FileAccess.Write, FileShare.Read))
                    {
                        fs.Write(lineBytes, 0, lineBytes.Length);
                        fs.Flush();
                    }
                }
            }
            catch (Exception)
            {
                // ログ書込失敗によりアプリ本体を停止させない
            }
        }

        private void RotateIfNeeded(int incomingBytes)
        {
            if (!File.Exists(_logFilePath))
            {
                return;
            }

            FileInfo info = new FileInfo(_logFilePath);
            if (info.Length + incomingBytes <= MaxLogFileBytes)
            {
                return;
            }

            // 現行 (.log) + バックアップ 1 世代 (.log.1) の計 2 世代ローテート
            if (File.Exists(_backupLogFilePath))
            {
                File.Delete(_backupLogFilePath);
            }

            File.Move(_logFilePath, _backupLogFilePath);
        }

        private string FormatLine(
            string level,
            string category,
            string message,
            AppErrorCode? code,
            int? win32Error,
            int? hresult)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(_clock.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            sb.Append(" [");
            sb.Append(level);
            sb.Append("] [");
            sb.Append(SanitizeLogText(category));
            sb.Append("]");

            if (code.HasValue)
            {
                sb.Append(" code=");
                sb.Append(code.Value.ToString());
            }

            if (win32Error.HasValue)
            {
                sb.Append(" win32=");
                sb.Append(win32Error.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (hresult.HasValue)
            {
                sb.Append(" hr=0x");
                sb.Append(hresult.Value.ToString("X8", CultureInfo.InvariantCulture));
            }

            if (!string.IsNullOrEmpty(message))
            {
                sb.Append(" ");
                sb.Append(SanitizeLogText(message));
            }

            sb.Append("\n");
            return sb.ToString();
        }

        private static string SanitizeLogText(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch == '\r' || ch == '\n' || ch == '\t')
                {
                    sb.Append(' ');
                }
                else if (ch >= 0x20 && ch != 0x7F)
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }
    }
}
