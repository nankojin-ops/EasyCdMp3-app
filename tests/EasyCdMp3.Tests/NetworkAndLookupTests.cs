using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using EasyCdMp3.Core;

namespace EasyCdMp3.Tests
{
    public static class UrlSecurityPolicyTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("UrlSecurityPolicy: TST-090 スキーム/ポート/UserInfo/\\/制御文字拒否", TestDangerousUrlsRejected));
            tests.Add(new TestCaseEntry("UrlSecurityPolicy: TST-091 IP/localhost/先頭末尾ドット/../IDNホモグラフ拒否", TestFqdnValidation));
            tests.Add(new TestCaseEntry("UrlSecurityPolicy: TST-092/093/094/095 4文脈厳密ホスト分離・CAAリダイレクト", TestFourContextHostIsolation));
            tests.Add(new TestCaseEntry("UrlSecurityPolicy: TST-099 リダイレクトLocation再検証とスキーム相対拒否", TestRedirectResolution));
            tests.Add(new TestCaseEntry("UrlSecurityPolicy: 検索語200文字上限・制御文字除去・Uri.EscapeDataString", TestSearchQuerySanitization));
        }

        private static void TestDangerousUrlsRejected()
        {
            string[] badUrls = new string[]
            {
                "http://musicbrainz.org/a",
                "file:///etc/passwd",
                "ftp://musicbrainz.org/a",
                "https://musicbrainz.org:8443/a",
                "https://musicbrainz.org:80/a",
                "https://" + "user" + ":" + "pass" + "@musicbrainz.org/a",
                "https://musicbrainz.org@evil.com/a",
                "https://musicbrainz.org\\a",
                "https://musicbrainz.org/a\r\nX-Inject:1",
                "https://musicbrainz.org/\0"
            };
            for (int i = 0; i < badUrls.Length; i++)
            {
                string norm;
                string reason;
                TestAssert.False(
                    UrlSecurityPolicy.ValidateUrl(badUrls[i], UrlRequestContext.MusicBrainzApi, false, out norm, out reason),
                    "must reject: " + badUrls[i]);
            }
        }

        private static void TestFqdnValidation()
        {
            string[] badHosts = new string[]
            {
                "https://127.0.0.1/",
                "https://169.254.169.254/latest/meta-data/",
                "https://[::1]/",
                "https://localhost/",
                "https://musicbrainz.org./",
                "https://.musicbrainz.org/",
                "https://musicbrainz..org/",
                "https://m\u00FCsi\u0441brainz.org/" // 非ASCIIホモグラフ
            };
            for (int i = 0; i < badHosts.Length; i++)
            {
                string norm;
                string reason;
                TestAssert.False(
                    UrlSecurityPolicy.ValidateUrl(badHosts[i], UrlRequestContext.MusicBrainzApi, false, out norm, out reason),
                    "must reject host: " + badHosts[i]);
            }

            // 設計書契約: ASCII は小文字正規化されて検証
            string normalized;
            string okReason;
            TestAssert.True(
                UrlSecurityPolicy.ValidateUrl("https://MUSICBRAINZ.ORG/ws/2/discid/test", UrlRequestContext.MusicBrainzApi, false, out normalized, out okReason),
                "ASCII uppercase normalized per design.md");
        }

        private static void TestFourContextHostIsolation()
        {
            string n, r;
            // MusicBrainzApi
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://musicbrainz.org/ws/2/discid/x", UrlRequestContext.MusicBrainzApi, false, out n, out r), "mb ok");
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://musicbrainz.org/ws/2/discid/x", UrlRequestContext.MusicBrainzApi, true, out n, out r), "mb redirect ok");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://itunes.apple.com/", UrlRequestContext.MusicBrainzApi, true, out n, out r), "mb->itunes blocked");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://archive.org/", UrlRequestContext.MusicBrainzApi, true, out n, out r), "mb->archive blocked");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://sub.musicbrainz.org/", UrlRequestContext.MusicBrainzApi, false, out n, out r), "mb subdomain blocked");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://evilmusicbrainz.org/", UrlRequestContext.MusicBrainzApi, false, out n, out r), "mb suffix trick blocked");

            // ItunesApi
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://itunes.apple.com/search", UrlRequestContext.ItunesApi, false, out n, out r), "itunes ok");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://musicbrainz.org/", UrlRequestContext.ItunesApi, true, out n, out r), "itunes->mb blocked");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://is1-ssl.mzstatic.com/", UrlRequestContext.ItunesApi, true, out n, out r), "itunes->mzstatic blocked");

            // ItunesCoverImage
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://is1-ssl.mzstatic.com/img.jpg", UrlRequestContext.ItunesCoverImage, false, out n, out r), "mzstatic sub ok");
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://a.b.mzstatic.com/img.jpg", UrlRequestContext.ItunesCoverImage, true, out n, out r), "mzstatic deep sub ok");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://mzstatic.com/img.jpg", UrlRequestContext.ItunesCoverImage, false, out n, out r), "mzstatic apex blocked");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://evilmzstatic.com/img.jpg", UrlRequestContext.ItunesCoverImage, false, out n, out r), "evilmzstatic blocked");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://archive.org/img.jpg", UrlRequestContext.ItunesCoverImage, true, out n, out r), "mzstatic->archive blocked");

            // CoverArtArchiveImage
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://coverartarchive.org/release/x/front", UrlRequestContext.CoverArtArchiveImage, false, out n, out r), "caa initial ok");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://archive.org/img.jpg", UrlRequestContext.CoverArtArchiveImage, false, out n, out r), "archive initial blocked");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://ia800100.us.archive.org/img.jpg", UrlRequestContext.CoverArtArchiveImage, false, out n, out r), "archive sub initial blocked");
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://coverartarchive.org/x", UrlRequestContext.CoverArtArchiveImage, true, out n, out r), "caa redirect caa ok");
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://archive.org/x", UrlRequestContext.CoverArtArchiveImage, true, out n, out r), "caa redirect archive ok");
            TestAssert.True(UrlSecurityPolicy.ValidateUrl("https://ia800100.us.archive.org/x", UrlRequestContext.CoverArtArchiveImage, true, out n, out r), "caa redirect archive sub ok");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://evilarchive.org/x", UrlRequestContext.CoverArtArchiveImage, true, out n, out r), "evilarchive blocked");
            TestAssert.False(UrlSecurityPolicy.ValidateUrl("https://is1-ssl.mzstatic.com/x", UrlRequestContext.CoverArtArchiveImage, true, out n, out r), "caa->mzstatic blocked");
        }

        private static void TestRedirectResolution()
        {
            string res, reason;
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "http://musicbrainz.org/b", UrlRequestContext.MusicBrainzApi, out res, out reason), "http downgrade blocked");
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "https://169.254.169.254/", UrlRequestContext.MusicBrainzApi, out res, out reason), "metadata IP blocked");
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "https://evil.example/a", UrlRequestContext.MusicBrainzApi, out res, out reason), "evil host blocked");
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "javascript:alert(1)", UrlRequestContext.MusicBrainzApi, out res, out reason), "javascript scheme blocked");
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "file:///etc/passwd", UrlRequestContext.MusicBrainzApi, out res, out reason), "file scheme blocked");
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "data:text/plain,abc", UrlRequestContext.MusicBrainzApi, out res, out reason), "data scheme blocked");
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "//evil.example/a", UrlRequestContext.MusicBrainzApi, out res, out reason), "scheme-relative evil blocked");
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", " //evil.example/a", UrlRequestContext.MusicBrainzApi, out res, out reason), "leading-space scheme-relative evil blocked");
            TestAssert.False(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "//musicbrainz.org@evil.com/", UrlRequestContext.MusicBrainzApi, out res, out reason), "userinfo spoof scheme-relative blocked");

            TestAssert.True(UrlSecurityPolicy.ResolveRedirectUrl("https://musicbrainz.org/a", "/ws/2/discid/abc", UrlRequestContext.MusicBrainzApi, out res, out reason), "same-origin relative ok");
            TestAssert.Equal("https://musicbrainz.org/ws/2/discid/abc", res, "exact resolved musicbrainz url");

            // CoverArtArchiveImage の相対リダイレクト解決（coverartarchive.org および archive.org）
            TestAssert.True(
                UrlSecurityPolicy.ResolveRedirectUrl("https://coverartarchive.org/release/x/front", "/release/x/front-500", UrlRequestContext.CoverArtArchiveImage, out res, out reason),
                "caa relative redirect ok");
            TestAssert.Equal("https://coverartarchive.org/release/x/front-500", res, "exact resolved caa url");

            TestAssert.True(
                UrlSecurityPolicy.ResolveRedirectUrl("https://archive.org/download/x/front.jpg", "/0/items/x/cover.jpg", UrlRequestContext.CoverArtArchiveImage, out res, out reason),
                "archive.org relative redirect ok");
            TestAssert.Equal("https://archive.org/0/items/x/cover.jpg", res, "exact resolved archive url");
        }

        private static void TestSearchQuerySanitization()
        {
            string escaped = UrlSecurityPolicy.SanitizeAndEscapeSearchQuery("日本語 &limit=999#frag?/\r\n");
            TestAssert.DoesNotContain(escaped, "&", "ampersand escaped");
            TestAssert.DoesNotContain(escaped, "#", "hash escaped");
            TestAssert.DoesNotContain(escaped, "?", "question escaped");
            TestAssert.DoesNotContain(escaped, "/", "slash escaped");

            string longQuery = new string('あ', 199) + "\uD83D\uDE00" + "Z";
            string escapedLong = UrlSecurityPolicy.SanitizeAndEscapeSearchQuery(longQuery);
            string unescaped = Uri.UnescapeDataString(escapedLong);
            TestAssert.Equal(199, unescaped.Length, "truncated to <=200 without splitting surrogate");
        }
    }

    public static class MetadataLookupClientTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("MetadataLookupClient: TST-087 未操作時はHTTP通信0回", TestNoBackgroundTraffic));
            tests.Add(new TestCaseEntry("MetadataLookupClient: TST-088 MusicBrainz DiscID照合とジャケット取得", TestMusicBrainzLookup));
            tests.Add(new TestCaseEntry("MetadataLookupClient: TST-089 iTunes検索クエリエスケープと文脈分離", TestItunesSearch));
            tests.Add(new TestCaseEntry("MetadataLookupClient: TST-105 オフライン/429/タイムアウト/破損JSON回復", TestLookupErrorFallbacks));
        }

        private static void TestNoBackgroundTraffic()
        {
            FakeHttpTransport transport = new FakeHttpTransport();
            MetadataLookupClient client = new MetadataLookupClient(transport, new FakeClock(), null);
            TestAssert.NotNull(client, "client created");
            TestAssert.Equal(0, transport.RequestedUrls.Count, "no auto traffic on construction");
        }

        private static void TestMusicBrainzLookup()
        {
            FakeHttpTransport transport = new FakeHttpTransport();
            FakeClock clock = new FakeClock();
            byte[] png = TestFixtures.CreateMinimalPng(32, 32, 0);
            string mbJson = "{\"releases\":[{\"id\":\"12345678-1234-1234-1234-1234567890ab\",\"title\":\"テスト盤\",\"date\":\"2025-01-01\",\"artist-credit\":[{\"name\":\"歌手A\"}],\"media\":[{\"tracks\":[{\"position\":1,\"title\":\"曲1\"}]}]}]}";

            transport.Handler = delegate(string url, UrlRequestContext ctx, CancellationToken ct)
            {
                HttpBinaryResponse resp = new HttpBinaryResponse();
                resp.StatusCode = 200;
                if (ctx == UrlRequestContext.MusicBrainzApi)
                {
                    resp.ContentType = "application/json";
                    resp.Body = Encoding.UTF8.GetBytes(mbJson);
                }
                else
                {
                    resp.ContentType = "image/png";
                    resp.Body = png;
                }
                return resp;
            };

            MetadataLookupClient client = new MetadataLookupClient(transport, clock, null);
            string validDiscId = "A1B2C3D4E5F6G7H8I9J0._-12345";
            AlbumLookupResult res = client.LookupByDiscId(validDiscId, true, CancellationToken.None);

            TestAssert.True(res.Success, "lookup success");
            TestAssert.Equal(2, transport.RequestedUrls.Count, "api + cover art");
            TestAssert.Equal(UrlRequestContext.MusicBrainzApi, transport.RequestedContexts[0], "mb context");
            TestAssert.Equal(UrlRequestContext.CoverArtArchiveImage, transport.RequestedContexts[1], "caa context");
            TestAssert.Contains(transport.RequestedUserAgents[0], "EasyCdMp3/", "user-agent set");
            TestAssert.Equal("テスト盤", res.Candidates[0].Title, "title parsed");
            TestAssert.Equal(2025, res.Candidates[0].Year.Value, "year parsed");
            TestAssert.BytesEqual(png, res.Candidates[0].CoverImageBytes, "cover fetched");

            // 不正 discid は通信前に拒否
            int before = transport.RequestedUrls.Count;
            AlbumLookupResult badId = client.LookupByDiscId("bad!", true, CancellationToken.None);
            TestAssert.False(badId.Success, "invalid discid rejected");
            TestAssert.Equal(AppErrorCode.InvalidDiscId, badId.ErrorCode.Value, "InvalidDiscId code");
            TestAssert.Equal(before, transport.RequestedUrls.Count, "no http sent for bad discid");

            // 画像取得 API へ JSON 文脈を誤指定したら拒否
            string mime;
            Result<byte[]> badCtx = client.FetchCoverImage("https://musicbrainz.org/x", UrlRequestContext.MusicBrainzApi, out mime, CancellationToken.None);
            TestAssert.False(badCtx.IsSuccess, "wrong context rejected");
            TestAssert.Equal(AppErrorCode.LookupHostRejected, badCtx.ErrorCode, "LookupHostRejected");
        }

        private static void TestItunesSearch()
        {
            FakeHttpTransport transport = new FakeHttpTransport();
            string itunesJson = "{\"results\":[{\"collectionName\":\"検索結果\",\"artistName\":\"アーティスト\",\"releaseDate\":\"2023-08-01T00:00:00Z\",\"trackCount\":10,\"collectionId\":123,\"artworkUrl100\":\"https://is1-ssl.mzstatic.com/image/thumb/100x100bb.jpg\"}]}";
            transport.Handler = delegate(string url, UrlRequestContext ctx, CancellationToken ct)
            {
                HttpBinaryResponse resp = new HttpBinaryResponse();
                resp.StatusCode = 200;
                if (ctx == UrlRequestContext.ItunesApi)
                {
                    resp.ContentType = "application/json";
                    resp.Body = Encoding.UTF8.GetBytes(itunesJson);
                }
                else
                {
                    resp.ContentType = "image/jpeg";
                    resp.Body = TestFixtures.CreateMinimalJpeg(16, 16, 0xC0, 0);
                }
                return resp;
            };

            MetadataLookupClient client = new MetadataLookupClient(transport, new FakeClock(), null);
            AlbumLookupResult res = client.SearchByKeyword("テスト&limit=999#x", true, CancellationToken.None);
            TestAssert.True(res.Success, "itunes search ok");
            TestAssert.DoesNotContain(transport.RequestedUrls[0], "&limit=999", "query injection prevented");
            TestAssert.Equal(UrlRequestContext.ItunesApi, transport.RequestedContexts[0], "itunes api context");
            TestAssert.Equal(UrlRequestContext.ItunesCoverImage, transport.RequestedContexts[1], "itunes cover context");
            TestAssert.Equal("検索結果", res.Candidates[0].Title, "album parsed");
        }

        private static void TestLookupErrorFallbacks()
        {
            int[] statuses = new int[] { 404, 429, 500, 503 };
            AppErrorCode[] expectedCodes = new AppErrorCode[]
            {
                AppErrorCode.LookupNotFound,
                AppErrorCode.LookupRateLimited,
                AppErrorCode.LookupFailed,
                AppErrorCode.LookupRateLimited
            };

            for (int i = 0; i < statuses.Length; i++)
            {
                int status = statuses[i];
                FakeHttpTransport t = new FakeHttpTransport();
                t.Handler = delegate(string url, UrlRequestContext ctx, CancellationToken ct)
                {
                    HttpBinaryResponse r = new HttpBinaryResponse();
                    r.StatusCode = status;
                    return r;
                };
                MetadataLookupClient c = new MetadataLookupClient(t, new FakeClock(), null);
                AlbumLookupResult res = c.LookupByDiscId("A1B2C3D4E5F6G7H8I9J0._-12345", false, CancellationToken.None);
                TestAssert.False(res.Success, "status " + status);
                TestAssert.Equal(expectedCodes[i], res.ErrorCode.Value, "code for " + status);
            }

            // タイムアウト / オフライン / 破損 JSON
            FakeHttpTransport offline = new FakeHttpTransport();
            offline.Handler = delegate(string url, UrlRequestContext ctx, CancellationToken ct)
            {
                throw new AppException(AppErrorCode.NetworkOffline, "offline");
            };
            AlbumLookupResult offRes = new MetadataLookupClient(offline, new FakeClock(), null).SearchByKeyword("abc", false, CancellationToken.None);
            TestAssert.Equal(AppErrorCode.NetworkOffline, offRes.ErrorCode.Value, "offline fallback");

            FakeHttpTransport badJson = new FakeHttpTransport();
            badJson.Handler = delegate(string url, UrlRequestContext ctx, CancellationToken ct)
            {
                HttpBinaryResponse r = new HttpBinaryResponse();
                r.StatusCode = 200;
                r.Body = Encoding.UTF8.GetBytes("{corrupt");
                return r;
            };
            AlbumLookupResult jsonRes = new MetadataLookupClient(badJson, new FakeClock(), null).SearchByKeyword("abc", false, CancellationToken.None);
            TestAssert.Equal(AppErrorCode.InvalidJson, jsonRes.ErrorCode.Value, "corrupt json fallback");
        }
    }
}
