using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;

namespace EasyCdMp3.Core
{
    public sealed class MetadataLookupClient : IMetadataLookupClient
    {
        public const string UserAgent = "EasyCdMp3/1.0.0 ( https://github.com/nankojin-ops/EasyCdMp3-app )";
        public const long ApiMaxBytes = 2L * 1024L * 1024L;
        public const int ApiTimeoutMs = 10000;
        public const long ImageMaxBytes = ImageValidator.MaxImageBytes;
        public const int ImageTimeoutMs = 15000;
        public const int MusicBrainzMinIntervalMs = 1000;

        private static readonly string[] JsonAcceptTypes = new string[] { "application/json" };
        private static readonly string[] ImageAcceptTypes = new string[] { "image/jpeg", "image/jpg", "image/png" };
        private static readonly Regex UuidPattern = new Regex(
            @"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z",
            RegexOptions.Compiled);

        private readonly IHttpTransport _transport;
        private readonly IClock _clock;
        private readonly DiagnosticLogger _logger;
        private readonly object _rateLock = new object();
        private long _lastMusicBrainzCallMs = -1;

        public MetadataLookupClient(IHttpTransport transport, DiagnosticLogger logger)
            : this(transport, new SystemClock(), logger)
        {
        }

        public MetadataLookupClient(IHttpTransport transport, IClock clock, DiagnosticLogger logger)
        {
            if (transport == null)
            {
                throw new ArgumentNullException("transport");
            }
            _transport = transport;
            _clock = clock ?? new SystemClock();
            _logger = logger;
        }

        public AlbumLookupResult LookupByDiscId(string discId, bool fetchCoverArt, CancellationToken cancellationToken)
        {
            if (!UrlSecurityPolicy.ValidateDiscId(discId))
            {
                return AlbumLookupResult.Fail(AppErrorCode.InvalidDiscId, "DiscID format rejected.");
            }

            string url = "https://musicbrainz.org/ws/2/discid/" + discId + "?inc=recordings+artists&fmt=json";
            string normalizedUrl;
            string reason;
            if (!UrlSecurityPolicy.ValidateUrl(url, UrlRequestContext.MusicBrainzApi, false, out normalizedUrl, out reason))
            {
                return AlbumLookupResult.Fail(AppErrorCode.LookupHostRejected, reason);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnforceMusicBrainzRateLimit(cancellationToken);

                HttpBinaryResponse response = _transport.GetBinary(
                    normalizedUrl,
                    UrlRequestContext.MusicBrainzApi,
                    JsonAcceptTypes,
                    ApiMaxBytes,
                    ApiTimeoutMs,
                    UserAgent,
                    cancellationToken);

                if (response == null)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupFailed, "HTTP transport returned null.");
                }
                if (response.StatusCode == 404)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupNotFound, "MusicBrainz returned 404.");
                }
                if (response.StatusCode == 429 || response.StatusCode == 503)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupRateLimited, "MusicBrainz returned HTTP " + response.StatusCode.ToString(CultureInfo.InvariantCulture));
                }
                if (response.StatusCode < 200 || response.StatusCode >= 300)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupFailed, "MusicBrainz returned HTTP " + response.StatusCode.ToString(CultureInfo.InvariantCulture));
                }

                JsonValue root = MiniJsonParser.Parse(response.Body);
                List<LookupCandidate> candidates = ParseMusicBrainzResponse(root);
                if (candidates.Count == 0)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupNotFound, "No matching releases in MusicBrainz response.");
                }

                if (fetchCoverArt)
                {
                    LookupCandidate primary = candidates[0];
                    if (!string.IsNullOrEmpty(primary.CoverArtUrl))
                    {
                        string mime;
                        Result<byte[]> imgResult = FetchCoverImage(
                            primary.CoverArtUrl,
                            UrlRequestContext.CoverArtArchiveImage,
                            out mime,
                            cancellationToken);
                        if (imgResult.IsSuccess)
                        {
                            primary.CoverImageBytes = imgResult.Value;
                            primary.CoverMimeType = mime;
                        }
                    }
                }

                AlbumLookupResult result = new AlbumLookupResult();
                result.Success = true;
                result.Candidates = candidates;
                return result;
            }
            catch (OperationCanceledException)
            {
                return AlbumLookupResult.Fail(AppErrorCode.Cancelled, "MusicBrainz lookup cancelled.");
            }
            catch (AppException ex)
            {
                LogWarn("MusicBrainz lookup failed: " + ex.ErrorCode.ToString());
                return AlbumLookupResult.Fail(ex.ErrorCode, ex.TechnicalDetail);
            }
            catch (Exception ex)
            {
                LogWarn("MusicBrainz lookup exception: " + ex.GetType().Name);
                return AlbumLookupResult.Fail(AppErrorCode.LookupFailed, ex.GetType().Name);
            }
        }

        public AlbumLookupResult SearchByKeyword(string query, bool fetchCoverArt, CancellationToken cancellationToken)
        {
            string escaped = UrlSecurityPolicy.SanitizeAndEscapeSearchQuery(query);
            if (string.IsNullOrEmpty(escaped))
            {
                return AlbumLookupResult.Fail(AppErrorCode.LookupNotFound, "Search query is empty after sanitization.");
            }

            string url = "https://itunes.apple.com/search?term=" + escaped + "&entity=album&country=jp&limit=10";
            string normalizedUrl;
            string reason;
            if (!UrlSecurityPolicy.ValidateUrl(url, UrlRequestContext.ItunesApi, false, out normalizedUrl, out reason))
            {
                return AlbumLookupResult.Fail(AppErrorCode.LookupHostRejected, reason);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                HttpBinaryResponse response = _transport.GetBinary(
                    normalizedUrl,
                    UrlRequestContext.ItunesApi,
                    JsonAcceptTypes,
                    ApiMaxBytes,
                    ApiTimeoutMs,
                    UserAgent,
                    cancellationToken);

                if (response == null)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupFailed, "HTTP transport returned null.");
                }
                if (response.StatusCode == 429)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupRateLimited, "iTunes API returned HTTP 429.");
                }
                if (response.StatusCode < 200 || response.StatusCode >= 300)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupFailed, "iTunes API returned HTTP " + response.StatusCode.ToString(CultureInfo.InvariantCulture));
                }

                JsonValue root = MiniJsonParser.Parse(response.Body);
                List<LookupCandidate> candidates = ParseItunesResponse(root);
                if (candidates.Count == 0)
                {
                    return AlbumLookupResult.Fail(AppErrorCode.LookupNotFound, "No matching albums in iTunes response.");
                }

                if (fetchCoverArt)
                {
                    LookupCandidate primary = candidates[0];
                    if (!string.IsNullOrEmpty(primary.CoverArtUrl))
                    {
                        string mime;
                        Result<byte[]> imgResult = FetchCoverImage(
                            primary.CoverArtUrl,
                            UrlRequestContext.ItunesCoverImage,
                            out mime,
                            cancellationToken);
                        if (imgResult.IsSuccess)
                        {
                            primary.CoverImageBytes = imgResult.Value;
                            primary.CoverMimeType = mime;
                        }
                    }
                }

                AlbumLookupResult result = new AlbumLookupResult();
                result.Success = true;
                result.Candidates = candidates;
                return result;
            }
            catch (OperationCanceledException)
            {
                return AlbumLookupResult.Fail(AppErrorCode.Cancelled, "iTunes search cancelled.");
            }
            catch (AppException ex)
            {
                LogWarn("iTunes search failed: " + ex.ErrorCode.ToString());
                return AlbumLookupResult.Fail(ex.ErrorCode, ex.TechnicalDetail);
            }
            catch (Exception ex)
            {
                LogWarn("iTunes search exception: " + ex.GetType().Name);
                return AlbumLookupResult.Fail(AppErrorCode.LookupFailed, ex.GetType().Name);
            }
        }

        public Result<byte[]> FetchCoverImage(
            string url,
            UrlRequestContext context,
            out string mimeType,
            CancellationToken cancellationToken)
        {
            mimeType = null;

            // JSON API 用文脈を誤って画像取得に使わせない
            if (context != UrlRequestContext.CoverArtArchiveImage && context != UrlRequestContext.ItunesCoverImage)
            {
                return Result<byte[]>.Fail(AppErrorCode.LookupHostRejected, "Invalid context for cover image fetch.");
            }

            string normalizedUrl;
            string reason;
            if (!UrlSecurityPolicy.ValidateUrl(url, context, false, out normalizedUrl, out reason))
            {
                return Result<byte[]>.Fail(AppErrorCode.LookupHostRejected, reason);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                HttpBinaryResponse response = _transport.GetBinary(
                    normalizedUrl,
                    context,
                    ImageAcceptTypes,
                    ImageMaxBytes,
                    ImageTimeoutMs,
                    UserAgent,
                    cancellationToken);

                if (response == null)
                {
                    return Result<byte[]>.Fail(AppErrorCode.LookupFailed, "HTTP transport returned null for image.");
                }
                if (response.StatusCode == 429)
                {
                    return Result<byte[]>.Fail(AppErrorCode.LookupRateLimited, "Cover image server returned 429.");
                }
                if (response.StatusCode < 200 || response.StatusCode >= 300)
                {
                    return Result<byte[]>.Fail(AppErrorCode.LookupFailed, "Cover image HTTP " + response.StatusCode.ToString(CultureInfo.InvariantCulture));
                }

                ImageValidationResult validation = ImageValidator.Validate(response.Body, response.ContentType);
                if (!validation.IsValid)
                {
                    LogWarn("Cover image validation rejected: " + validation.Reason);
                    return Result<byte[]>.Fail(AppErrorCode.InvalidCoverImage, validation.Reason);
                }

                mimeType = validation.MimeType;
                return Result<byte[]>.Ok(response.Body);
            }
            catch (OperationCanceledException)
            {
                return Result<byte[]>.Fail(AppErrorCode.Cancelled, "Cover image fetch cancelled.");
            }
            catch (AppException ex)
            {
                return Result<byte[]>.Fail(ex.ErrorCode, ex.TechnicalDetail);
            }
            catch (Exception ex)
            {
                LogWarn("Cover image fetch exception: " + ex.GetType().Name);
                return Result<byte[]>.Fail(AppErrorCode.LookupFailed, ex.GetType().Name);
            }
        }

        private void EnforceMusicBrainzRateLimit(CancellationToken cancellationToken)
        {
            int waitMs = 0;
            lock (_rateLock)
            {
                long now = _clock.GetMonotonicMilliseconds();
                if (_lastMusicBrainzCallMs >= 0)
                {
                    long elapsed = now - _lastMusicBrainzCallMs;
                    if (elapsed >= 0 && elapsed < MusicBrainzMinIntervalMs)
                    {
                        waitMs = (int)(MusicBrainzMinIntervalMs - elapsed);
                    }
                }
                _lastMusicBrainzCallMs = now + waitMs;
            }

            if (waitMs > 0)
            {
                _clock.Sleep(waitMs, cancellationToken);
            }
        }

        private static List<LookupCandidate> ParseMusicBrainzResponse(JsonValue root)
        {
            List<LookupCandidate> results = new List<LookupCandidate>();
            if (root == null || root.Type != JsonValueType.Object)
            {
                return results;
            }

            List<JsonValue> releases = root.GetArray("releases");
            if (releases == null)
            {
                return results;
            }

            for (int i = 0; i < releases.Count; i++)
            {
                JsonValue rel = releases[i];
                if (rel == null || rel.Type != JsonValueType.Object)
                {
                    continue;
                }

                LookupCandidate candidate = new LookupCandidate();
                candidate.Source = "MusicBrainz";
                candidate.ReleaseId = rel.GetString("id") ?? string.Empty;
                candidate.Title = rel.GetString("title") ?? string.Empty;
                candidate.Artist = FormatArtistCredit(rel.GetArray("artist-credit"));

                int year;
                if (Id3v2Reader.TryParseFourDigitYear(rel.GetString("date"), out year))
                {
                    candidate.Year = year;
                }

                if (UuidPattern.IsMatch(candidate.ReleaseId))
                {
                    candidate.CoverArtUrl = "https://coverartarchive.org/release/" + candidate.ReleaseId.ToLowerInvariant() + "/front-500";
                }

                List<JsonValue> mediaList = rel.GetArray("media");
                if (mediaList != null && mediaList.Count > 0)
                {
                    JsonValue firstMedia = mediaList[0];
                    if (firstMedia != null && firstMedia.Type == JsonValueType.Object)
                    {
                        List<JsonValue> tracks = firstMedia.GetArray("tracks");
                        if (tracks != null)
                        {
                            for (int t = 0; t < tracks.Count; t++)
                            {
                                JsonValue tr = tracks[t];
                                if (tr == null || tr.Type != JsonValueType.Object)
                                {
                                    continue;
                                }

                                TrackMetadata meta = new TrackMetadata();
                                meta.Title = tr.GetString("title") ?? string.Empty;
                                string trackArtist = FormatArtistCredit(tr.GetArray("artist-credit"));
                                meta.Artist = string.IsNullOrEmpty(trackArtist) ? candidate.Artist : trackArtist;
                                meta.Album = candidate.Title;
                                meta.Year = candidate.Year;

                                int pos = tr.GetInt32("position") ?? (t + 1);
                                meta.TrackNumber = pos;
                                meta.TrackTotal = tracks.Count;
                                candidate.Tracks.Add(meta);
                            }
                            candidate.TrackCount = tracks.Count;
                        }
                    }
                }

                results.Add(candidate);
            }

            return results;
        }

        private static string FormatArtistCredit(List<JsonValue> credits)
        {
            if (credits == null || credits.Count == 0)
            {
                return string.Empty;
            }

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < credits.Count; i++)
            {
                JsonValue credit = credits[i];
                if (credit == null || credit.Type != JsonValueType.Object)
                {
                    continue;
                }

                string name = credit.GetString("name");
                if (string.IsNullOrEmpty(name))
                {
                    JsonValue artistObj = credit.GetObject("artist");
                    if (artistObj != null)
                    {
                        name = artistObj.GetString("name");
                    }
                }

                if (!string.IsNullOrEmpty(name))
                {
                    sb.Append(name);
                }

                string joinPhrase = credit.GetString("joinphrase");
                if (!string.IsNullOrEmpty(joinPhrase))
                {
                    sb.Append(joinPhrase);
                }
            }

            return sb.ToString().Trim();
        }

        private static List<LookupCandidate> ParseItunesResponse(JsonValue root)
        {
            List<LookupCandidate> results = new List<LookupCandidate>();
            if (root == null || root.Type != JsonValueType.Object)
            {
                return results;
            }

            List<JsonValue> items = root.GetArray("results");
            if (items == null)
            {
                return results;
            }

            for (int i = 0; i < items.Count; i++)
            {
                JsonValue item = items[i];
                if (item == null || item.Type != JsonValueType.Object)
                {
                    continue;
                }

                string title = item.GetString("collectionName") ?? string.Empty;
                if (string.IsNullOrEmpty(title))
                {
                    continue;
                }

                LookupCandidate candidate = new LookupCandidate();
                candidate.Source = "iTunes";
                candidate.Title = title;
                candidate.Artist = item.GetString("artistName") ?? string.Empty;
                candidate.TrackCount = item.GetInt32("trackCount") ?? 0;

                int? colId = item.GetInt32("collectionId");
                if (colId.HasValue)
                {
                    candidate.ReleaseId = colId.Value.ToString(CultureInfo.InvariantCulture);
                }

                int year;
                if (Id3v2Reader.TryParseFourDigitYear(item.GetString("releaseDate"), out year))
                {
                    candidate.Year = year;
                }

                string artwork = item.GetString("artworkUrl100");
                if (!string.IsNullOrEmpty(artwork))
                {
                    string highRes = artwork.Replace("100x100bb", "600x600bb");
                    string normalized;
                    string dummyReason;
                    if (UrlSecurityPolicy.ValidateUrl(highRes, UrlRequestContext.ItunesCoverImage, false, out normalized, out dummyReason))
                    {
                        candidate.CoverArtUrl = normalized;
                    }
                    else if (UrlSecurityPolicy.ValidateUrl(artwork, UrlRequestContext.ItunesCoverImage, false, out normalized, out dummyReason))
                    {
                        candidate.CoverArtUrl = normalized;
                    }
                }

                results.Add(candidate);
            }

            return results;
        }

        private void LogWarn(string message)
        {
            if (_logger != null)
            {
                _logger.LogWarning("MetadataLookupClient", message);
            }
        }
    }
}
