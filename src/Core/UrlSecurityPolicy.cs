using System;
using System.Net;

namespace EasyCdMp3.Core
{
    public static class UrlSecurityPolicy
    {
        public const int MaxSearchQueryLength = 200;
        public const int MaxHostLength = 253;
        public const int MaxLabelLength = 63;

        public const string MusicBrainzHost = "musicbrainz.org";
        public const string ItunesApiHost = "itunes.apple.com";
        public const string CoverArtArchiveHost = "coverartarchive.org";
        public const string ArchiveOrgHost = "archive.org";
        public const string MzStaticDomain = "mzstatic.com";

        public static bool ValidateUrl(string rawUrl, UrlRequestContext context, bool isRedirect, out string normalizedUrl, out string reason)
        {
            normalizedUrl = null;
            reason = null;

            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                reason = "URL is empty.";
                return false;
            }

            // Uri 解析前にバックスラッシュおよび制御文字を即時拒否
            for (int i = 0; i < rawUrl.Length; i++)
            {
                char ch = rawUrl[i];
                if (ch == '\\' || ch <= 0x1F || ch == 0x7F)
                {
                    reason = "URL contains backslash or control character.";
                    return false;
                }
            }

            if (!rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                reason = "Only https scheme is allowed.";
                return false;
            }

            string authorityHost;
            if (!TryExtractStrictAuthorityHost(rawUrl, out authorityHost, out reason))
            {
                return false;
            }

            string lowerHost;
            if (!TryValidateStrictFqdn(authorityHost, out lowerHost, out reason))
            {
                return false;
            }

            Uri uri;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out uri))
            {
                reason = "URL failed Uri parsing.";
                return false;
            }

            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            {
                reason = "Parsed URI scheme is not https.";
                return false;
            }

            if (uri.Port != 443)
            {
                reason = "Only port 443 is allowed.";
                return false;
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                reason = "UserInfo in URL is forbidden.";
                return false;
            }

            if (!IsHostAllowedForContext(lowerHost, context, isRedirect))
            {
                reason = "Host is not allowed for the requested context.";
                return false;
            }

            normalizedUrl = uri.AbsoluteUri;
            return true;
        }

        public static bool ResolveRedirectUrl(string currentUrl, string locationHeader, UrlRequestContext context, out string resolvedUrl, out string reason)
        {
            resolvedUrl = null;
            reason = null;

            if (string.IsNullOrWhiteSpace(locationHeader))
            {
                reason = "Redirect Location header is empty.";
                return false;
            }

            for (int i = 0; i < locationHeader.Length; i++)
            {
                char ch = locationHeader[i];
                if (ch == '\\' || ch <= 0x1F || ch == 0x7F)
                {
                    reason = "Redirect Location contains backslash or control character.";
                    return false;
                }
            }

            string candidate;
            bool isAbsoluteOrSchemeRelative =
                locationHeader.StartsWith("//", StringComparison.Ordinal)
                || locationHeader.IndexOf("://", StringComparison.Ordinal) >= 0;

            if (isAbsoluteOrSchemeRelative)
            {
                if (locationHeader.StartsWith("//", StringComparison.Ordinal))
                {
                    candidate = "https:" + locationHeader;
                }
                else
                {
                    candidate = locationHeader;
                }
            }
            else if (locationHeader.IndexOf(':') >= 0)
            {
                // javascript:, data:, file: 等スキーム付き非 HTTPS をそのまま検証へ渡し拒否
                candidate = locationHeader;
            }
            else
            {
                string currentNormalized;
                string currentReason;
                if (!ValidateUrl(currentUrl, context, true, out currentNormalized, out currentReason))
                {
                    reason = "Current URL invalid during redirect resolution.";
                    return false;
                }

                Uri baseUri = new Uri(currentNormalized);
                Uri combined;
                if (!Uri.TryCreate(baseUri, locationHeader, out combined))
                {
                    reason = "Failed to combine relative redirect URL.";
                    return false;
                }
                candidate = combined.AbsoluteUri;
            }

            return ValidateUrl(candidate, context, true, out resolvedUrl, out reason);
        }

        public static bool IsHostAllowedForContext(string lowerAsciiHost, UrlRequestContext context, bool isRedirect)
        {
            if (string.IsNullOrEmpty(lowerAsciiHost))
            {
                return false;
            }

            switch (context)
            {
                case UrlRequestContext.MusicBrainzApi:
                    return string.Equals(lowerAsciiHost, MusicBrainzHost, StringComparison.Ordinal);

                case UrlRequestContext.ItunesApi:
                    return string.Equals(lowerAsciiHost, ItunesApiHost, StringComparison.Ordinal);

                case UrlRequestContext.ItunesCoverImage:
                    return IsStrictSubdomainOf(lowerAsciiHost, MzStaticDomain);

                case UrlRequestContext.CoverArtArchiveImage:
                    if (!isRedirect)
                    {
                        return string.Equals(lowerAsciiHost, CoverArtArchiveHost, StringComparison.Ordinal);
                    }
                    return string.Equals(lowerAsciiHost, CoverArtArchiveHost, StringComparison.Ordinal)
                        || string.Equals(lowerAsciiHost, ArchiveOrgHost, StringComparison.Ordinal)
                        || IsStrictSubdomainOf(lowerAsciiHost, ArchiveOrgHost);

                default:
                    return false;
            }
        }

        public static bool IsStrictSubdomainOf(string lowerHost, string baseDomain)
        {
            string suffix = "." + baseDomain;
            if (lowerHost.Length <= suffix.Length)
            {
                return false;
            }
            return lowerHost.EndsWith(suffix, StringComparison.Ordinal);
        }

        public static bool ValidateDiscId(string discId)
        {
            return DiscIdCalculator.IsValidDiscId(discId);
        }

        public static string SanitizeAndEscapeSearchQuery(string rawQuery)
        {
            if (string.IsNullOrWhiteSpace(rawQuery))
            {
                return string.Empty;
            }

            char[] buffer = new char[rawQuery.Length];
            int len = 0;
            for (int i = 0; i < rawQuery.Length; i++)
            {
                char ch = rawQuery[i];
                if (ch <= 0x1F || ch == 0x7F)
                {
                    continue;
                }
                buffer[len++] = ch;
            }

            string cleaned = new string(buffer, 0, len).Trim();
            if (cleaned.Length == 0)
            {
                return string.Empty;
            }

            cleaned = PathSanitizer.TruncateRespectingSurrogates(cleaned, MaxSearchQueryLength);
            return Uri.EscapeDataString(cleaned);
        }

        private static bool TryExtractStrictAuthorityHost(string rawUrl, out string host, out string reason)
        {
            host = null;
            reason = null;

            int start = 8; // "https://".Length
            int end = rawUrl.Length;
            for (int i = start; i < rawUrl.Length; i++)
            {
                char ch = rawUrl[i];
                if (ch == '/' || ch == '?' || ch == '#')
                {
                    end = i;
                    break;
                }
            }

            string authority = rawUrl.Substring(start, end - start);
            if (authority.Length == 0)
            {
                reason = "URL host is empty.";
                return false;
            }

            if (authority.IndexOf('@') >= 0)
            {
                reason = "UserInfo in URL is forbidden.";
                return false;
            }

            // IPv6 リテラルブラケットも即時拒否
            if (authority.IndexOf('[') >= 0 || authority.IndexOf(']') >= 0)
            {
                reason = "IPv6 literal host is forbidden.";
                return false;
            }

            int colonIndex = authority.IndexOf(':');
            if (colonIndex >= 0)
            {
                if (authority.IndexOf(':', colonIndex + 1) >= 0)
                {
                    reason = "Multiple colons in URL authority are forbidden.";
                    return false;
                }

                string portText = authority.Substring(colonIndex + 1);
                if (!string.Equals(portText, "443", StringComparison.Ordinal))
                {
                    reason = "Only port 443 is allowed.";
                    return false;
                }

                host = authority.Substring(0, colonIndex);
            }
            else
            {
                host = authority;
            }

            if (host.Length == 0)
            {
                reason = "URL host is empty.";
                return false;
            }

            return true;
        }

        private static bool TryValidateStrictFqdn(string rawHost, out string lowerHost, out string reason)
        {
            lowerHost = null;
            reason = null;

            if (string.IsNullOrEmpty(rawHost) || rawHost.Length > MaxHostLength)
            {
                reason = "Host length invalid.";
                return false;
            }

            if (rawHost[0] == '.' || rawHost[rawHost.Length - 1] == '.')
            {
                reason = "Leading or trailing dot in host is forbidden.";
                return false;
            }

            // ASCII のみ許可して小文字化
            char[] lowerChars = new char[rawHost.Length];
            for (int i = 0; i < rawHost.Length; i++)
            {
                char ch = rawHost[i];
                if (ch >= 'A' && ch <= 'Z')
                {
                    lowerChars[i] = (char)(ch + 32);
                }
                else if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '.')
                {
                    lowerChars[i] = ch;
                }
                else
                {
                    reason = "Host contains disallowed non-FQDN character.";
                    return false;
                }
            }

            string candidate = new string(lowerChars);
            if (candidate.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                reason = "Consecutive dots in host are forbidden.";
                return false;
            }

            if (string.Equals(candidate, "localhost", StringComparison.Ordinal)
                || candidate.EndsWith(".localhost", StringComparison.Ordinal))
            {
                reason = "localhost is forbidden.";
                return false;
            }

            IPAddress parsedIp;
            if (IPAddress.TryParse(candidate, out parsedIp))
            {
                reason = "IP literal host is forbidden.";
                return false;
            }

            string[] labels = candidate.Split('.');
            if (labels.Length < 2)
            {
                reason = "Single-label host is forbidden.";
                return false;
            }

            bool allNumeric = true;
            for (int i = 0; i < labels.Length; i++)
            {
                string label = labels[i];
                if (label.Length < 1 || label.Length > MaxLabelLength)
                {
                    reason = "Host label length invalid.";
                    return false;
                }
                if (label[0] == '-' || label[label.Length - 1] == '-')
                {
                    reason = "Host label cannot start or end with hyphen.";
                    return false;
                }
                for (int j = 0; j < label.Length; j++)
                {
                    if (label[j] < '0' || label[j] > '9')
                    {
                        allNumeric = false;
                    }
                }
            }

            if (allNumeric)
            {
                reason = "Numeric IP-like host is forbidden.";
                return false;
            }

            lowerHost = candidate;
            return true;
        }
    }
}
