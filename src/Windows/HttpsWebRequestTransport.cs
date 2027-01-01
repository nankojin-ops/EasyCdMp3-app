using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using EasyCdMp3.Core;

namespace EasyCdMp3.Windows
{
    public sealed class HttpsWebRequestTransport : IHttpTransport
    {
        public const int MaxRedirects = 5;
        private const int ReadChunkSize = 16384;

        static HttpsWebRequestTransport()
        {
            // TLS 1.2 単独の明示代入（|= 禁止、SSLv3/TLS1.0/1.1 を確実に除外、TLS 1.3 は非併用）
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        }

        public HttpBinaryResponse GetBinary(
            string url,
            UrlRequestContext context,
            IList<string> acceptContentTypes,
            long maxBytes,
            int timeoutMs,
            string userAgent,
            CancellationToken cancellationToken)
        {
            if (maxBytes <= 0)
            {
                throw new ArgumentOutOfRangeException("maxBytes");
            }
            if (timeoutMs <= 0)
            {
                throw new ArgumentOutOfRangeException("timeoutMs");
            }

            Stopwatch deadline = Stopwatch.StartNew();
            string currentUrl = url;

            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int remainingMs = timeoutMs - (int)deadline.ElapsedMilliseconds;
                if (remainingMs <= 0)
                {
                    throw new AppException(AppErrorCode.LookupTimeout, "HTTP overall deadline exceeded before hop.");
                }

                string normalizedUrl;
                string reason;
                if (!UrlSecurityPolicy.ValidateUrl(currentUrl, context, hop > 0, out normalizedUrl, out reason))
                {
                    throw new AppException(AppErrorCode.LookupHostRejected, reason);
                }

                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(normalizedUrl);
                request.Method = "GET";
                request.AllowAutoRedirect = false;
                // Gzip 爆弾防止
                request.AutomaticDecompression = DecompressionMethods.None;
                request.Timeout = remainingMs;
                request.ReadWriteTimeout = remainingMs;
                request.KeepAlive = false;

                if (!string.IsNullOrEmpty(userAgent))
                {
                    request.UserAgent = userAgent;
                }

                if (acceptContentTypes != null && acceptContentTypes.Count > 0)
                {
                    List<string> accepts = new List<string>(acceptContentTypes.Count);
                    for (int i = 0; i < acceptContentTypes.Count; i++)
                    {
                        if (!string.IsNullOrWhiteSpace(acceptContentTypes[i]))
                        {
                            accepts.Add(acceptContentTypes[i]);
                        }
                    }
                    if (accepts.Count > 0)
                    {
                        request.Accept = string.Join(", ", accepts.ToArray());
                    }
                }

                int timedOutFlag = 0;
                Timer deadlineTimer = null;
                CancellationTokenRegistration cancelReg = default(CancellationTokenRegistration);
                HttpWebResponse response = null;

                try
                {
                    cancelReg = cancellationToken.Register(delegate()
                    {
                        TryAbort(request);
                    });

                    deadlineTimer = new Timer(
                        delegate(object state)
                        {
                            Interlocked.Exchange(ref timedOutFlag, 1);
                            TryAbort(request);
                        },
                        null,
                        remainingMs,
                        Timeout.Infinite);

                    try
                    {
                        response = (HttpWebResponse)request.GetResponse();
                    }
                    catch (WebException ex)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            throw new OperationCanceledException(cancellationToken);
                        }
                        if (Volatile.Read(ref timedOutFlag) != 0 || ex.Status == WebExceptionStatus.Timeout)
                        {
                            throw new AppException(AppErrorCode.LookupTimeout, "HTTP request timed out.", ex);
                        }

                        HttpWebResponse errorResp = ex.Response as HttpWebResponse;
                        if (errorResp != null)
                        {
                            response = errorResp;
                        }
                        else if (ex.Status == WebExceptionStatus.NameResolutionFailure
                            || ex.Status == WebExceptionStatus.ConnectFailure
                            || ex.Status == WebExceptionStatus.ConnectionClosed
                            || ex.Status == WebExceptionStatus.ProxyNameResolutionFailure)
                        {
                            throw new AppException(AppErrorCode.NetworkOffline, "HTTP connection failed: " + ex.Status.ToString(), ex);
                        }
                        else
                        {
                            throw new AppException(AppErrorCode.LookupFailed, "HTTP request failed: " + ex.Status.ToString(), ex);
                        }
                    }

                    int statusCode = (int)response.StatusCode;
                    if (IsRedirectStatusCode(statusCode))
                    {
                        if (hop >= MaxRedirects)
                        {
                            throw new AppException(AppErrorCode.LookupHostRejected, "Maximum redirect hop limit (5) exceeded.");
                        }

                        string location = response.Headers["Location"];
                        string nextUrl;
                        string redirectReason;
                        if (!UrlSecurityPolicy.ResolveRedirectUrl(normalizedUrl, location, context, out nextUrl, out redirectReason))
                        {
                            throw new AppException(AppErrorCode.LookupHostRejected, redirectReason);
                        }

                        currentUrl = nextUrl;
                        continue;
                    }

                    if (response.ContentLength > maxBytes)
                    {
                        TryAbort(request);
                        throw new AppException(GetOversizeErrorCode(context), "Content-Length exceeds allowed maximum.");
                    }

                    byte[] body = ReadResponseBodyWithLimit(
                        response,
                        request,
                        context,
                        maxBytes,
                        deadline,
                        timeoutMs,
                        ref timedOutFlag,
                        cancellationToken);

                    HttpBinaryResponse result = new HttpBinaryResponse();
                    result.StatusCode = statusCode;
                    result.ContentType = response.ContentType ?? string.Empty;
                    result.FinalUrl = normalizedUrl;
                    result.Body = body;

                    string[] keys = response.Headers.AllKeys;
                    if (keys != null)
                    {
                        for (int i = 0; i < keys.Length; i++)
                        {
                            string key = keys[i];
                            if (!string.IsNullOrEmpty(key))
                            {
                                result.Headers[key] = response.Headers[key] ?? string.Empty;
                            }
                        }
                    }

                    return result;
                }
                finally
                {
                    if (response != null)
                    {
                        response.Close();
                    }
                    if (deadlineTimer != null)
                    {
                        deadlineTimer.Dispose();
                    }
                    cancelReg.Dispose();
                }
            }

            throw new AppException(AppErrorCode.LookupHostRejected, "Redirect loop exhausted.");
        }

        private static byte[] ReadResponseBodyWithLimit(
            HttpWebResponse response,
            HttpWebRequest request,
            UrlRequestContext context,
            long maxBytes,
            Stopwatch deadline,
            int timeoutMs,
            ref int timedOutFlag,
            CancellationToken cancellationToken)
        {
            using (Stream stream = response.GetResponseStream())
            {
                if (stream == null)
                {
                    return new byte[0];
                }

                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buffer = new byte[ReadChunkSize];
                    long total = 0;

                    while (true)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            TryAbort(request);
                            throw new OperationCanceledException(cancellationToken);
                        }
                        if (Volatile.Read(ref timedOutFlag) != 0 || deadline.ElapsedMilliseconds >= timeoutMs)
                        {
                            TryAbort(request);
                            throw new AppException(AppErrorCode.LookupTimeout, "HTTP response read exceeded overall deadline.");
                        }

                        int read;
                        try
                        {
                            read = stream.Read(buffer, 0, buffer.Length);
                        }
                        catch (WebException ex)
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                throw new OperationCanceledException(cancellationToken);
                            }
                            if (Volatile.Read(ref timedOutFlag) != 0 || ex.Status == WebExceptionStatus.Timeout)
                            {
                                throw new AppException(AppErrorCode.LookupTimeout, "HTTP stream read timed out.", ex);
                            }
                            throw new AppException(AppErrorCode.LookupFailed, "HTTP stream read error.", ex);
                        }
                        catch (IOException ex)
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                throw new OperationCanceledException(cancellationToken);
                            }
                            if (Volatile.Read(ref timedOutFlag) != 0 || deadline.ElapsedMilliseconds >= timeoutMs)
                            {
                                throw new AppException(AppErrorCode.LookupTimeout, "HTTP stream read timed out.", ex);
                            }
                            throw new AppException(AppErrorCode.LookupFailed, "HTTP stream IO error.", ex);
                        }

                        if (read <= 0)
                        {
                            break;
                        }

                        // maxBytes + 1 バイト到達で即時中断
                        total += read;
                        if (total > maxBytes)
                        {
                            TryAbort(request);
                            throw new AppException(GetOversizeErrorCode(context), "HTTP response body exceeded maxBytes limit.");
                        }

                        ms.Write(buffer, 0, read);
                    }

                    return ms.ToArray();
                }
            }
        }

        private static bool IsRedirectStatusCode(int statusCode)
        {
            return statusCode == 301
                || statusCode == 302
                || statusCode == 303
                || statusCode == 307
                || statusCode == 308;
        }

        private static AppErrorCode GetOversizeErrorCode(UrlRequestContext context)
        {
            if (context == UrlRequestContext.CoverArtArchiveImage || context == UrlRequestContext.ItunesCoverImage)
            {
                return AppErrorCode.InvalidCoverImage;
            }
            return AppErrorCode.InvalidJson;
        }

        private static void TryAbort(HttpWebRequest request)
        {
            try
            {
                request.Abort();
            }
            catch (Exception)
            {
            }
        }
    }
}
