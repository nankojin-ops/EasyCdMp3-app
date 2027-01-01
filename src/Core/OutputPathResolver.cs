using System;
using System.Globalization;
using System.IO;

namespace EasyCdMp3.Core
{
    public static class OutputPathResolver
    {
        // .ec.<12hex>.t.mp3 / .ec.<12hex>.g.mp3 の厳密文字数
        public const int TempFileNameLength = 22;
        public const int ExtensionLength = 4;
        // " (9999)" の最大文字数
        public const int DuplicateSuffixMaxLength = 7;
        public const int MaxSafePathLength = 255;
        public const int MaxDuplicateIndex = 9999;

        public static void ValidatePathLengthBudget(string parentDirectory, int baseNameLength)
        {
            if (string.IsNullOrWhiteSpace(parentDirectory))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Parent directory is empty.");
            }

            if (baseNameLength < 0)
            {
                throw new ArgumentOutOfRangeException("baseNameLength");
            }

            if (PathSanitizer.ContainsControlOrNullChar(parentDirectory))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Parent directory contains control characters.");
            }

            string trimmedParent = parentDirectory.TrimEnd('\\', '/');
            int finalRequired = trimmedParent.Length + 1 + Math.Max(TempFileNameLength, baseNameLength + ExtensionLength + DuplicateSuffixMaxLength);
            int tempRequired = trimmedParent.Length + 1 + TempFileNameLength + DuplicateSuffixMaxLength;

            if (finalRequired >= MaxSafePathLength || tempRequired >= MaxSafePathLength)
            {
                throw new AppException(
                    AppErrorCode.OutputPathTooLong,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Path budget exceeded: final={0}, temp={1}, limit<{2}",
                        finalRequired,
                        tempRequired,
                        MaxSafePathLength));
            }
        }

        public static string BuildCandidatePath(string parentDirectory, string sanitizedBaseName, int duplicateIndex)
        {
            if (string.IsNullOrWhiteSpace(parentDirectory))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Parent directory is empty.");
            }
            if (string.IsNullOrWhiteSpace(sanitizedBaseName))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Base name is empty.");
            }
            if (duplicateIndex < 0 || duplicateIndex > MaxDuplicateIndex)
            {
                throw new AppException(AppErrorCode.OutputFileCollision, "Duplicate index out of range.");
            }

            string fileName;
            if (duplicateIndex == 0)
            {
                fileName = sanitizedBaseName + ".mp3";
            }
            else
            {
                fileName = sanitizedBaseName + " (" + duplicateIndex.ToString(CultureInfo.InvariantCulture) + ").mp3";
            }

            string candidate = Path.Combine(parentDirectory, fileName);
            PathSanitizer.EnsureInsideBaseDirectory(parentDirectory, candidate);
            return candidate;
        }

        public static string ResolveRipOutputPath(
            IFileSystem fileSystem,
            string rootOutputDirectory,
            string albumTitle,
            int trackNumber,
            string trackTitle,
            out string parentDirectory,
            out string sanitizedBaseName)
        {
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }
            if (string.IsNullOrWhiteSpace(rootOutputDirectory))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Root output directory is empty.");
            }

            string sanitizedAlbum = PathSanitizer.SanitizeAlbumName(albumTitle);
            string rawTrack = string.IsNullOrWhiteSpace(trackTitle)
                ? string.Format(CultureInfo.InvariantCulture, "トラック {0:D2}", Math.Max(0, trackNumber))
                : trackTitle;

            string prefix = string.Format(CultureInfo.InvariantCulture, "{0:D2} - ", Math.Max(0, trackNumber));
            int availableTitleLen = Math.Max(1, PathSanitizer.MaxTrackNameLength - prefix.Length);
            string sanitizedTrackPart = PathSanitizer.SanitizeSegment(rawTrack, availableTitleLen, PathSanitizer.DefaultTrackFallback);
            sanitizedBaseName = PathSanitizer.SanitizeTrackName(prefix + sanitizedTrackPart);

            parentDirectory = Path.Combine(rootOutputDirectory, sanitizedAlbum);
            PathSanitizer.EnsureInsideBaseDirectory(rootOutputDirectory, parentDirectory);
            ValidatePathLengthBudget(parentDirectory, sanitizedBaseName.Length);

            return FindFirstAvailableCandidate(fileSystem, parentDirectory, sanitizedBaseName);
        }

        public static string ResolveConversionOutputPath(
            IFileSystem fileSystem,
            string outputDirectory,
            string sourceFilePath,
            out string parentDirectory,
            out string sanitizedBaseName)
        {
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Output directory is empty.");
            }

            string rawBase = string.Empty;
            if (!string.IsNullOrWhiteSpace(sourceFilePath))
            {
                rawBase = Path.GetFileNameWithoutExtension(sourceFilePath);
            }

            sanitizedBaseName = PathSanitizer.SanitizeTrackName(rawBase);
            parentDirectory = outputDirectory;
            ValidatePathLengthBudget(parentDirectory, sanitizedBaseName.Length);

            return FindFirstAvailableCandidate(fileSystem, parentDirectory, sanitizedBaseName);
        }

        public static string FindFirstAvailableCandidate(
            IFileSystem fileSystem,
            string parentDirectory,
            string sanitizedBaseName)
        {
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }

            for (int index = 0; index <= MaxDuplicateIndex; index++)
            {
                string candidate = BuildCandidatePath(parentDirectory, sanitizedBaseName, index);
                if (!fileSystem.FileExists(candidate))
                {
                    return candidate;
                }
            }

            throw new AppException(
                AppErrorCode.OutputFileCollision,
                "All candidate filenames (0..9999) already exist.");
        }
    }
}
