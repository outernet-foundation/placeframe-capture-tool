#if !UNITY_EDITOR && UNITY_ANDROID
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Placeframe.Client
{
    public sealed class AndroidInternetHttpHandler : HttpMessageHandler
    {
        private static readonly TimeSpan ProgressPollInterval = TimeSpan.FromMilliseconds(200);

        private static readonly HashSet<string> TransportOwnedHeaderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Host", "Expect", "Connection", "Transfer-Encoding", "Content-Length"
        };

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var progress = request.Properties.TryGetValue(ProgressReportingHttpHandler.ProgressProperty, out var value)
                && value is IProgress<UploadProgress> typedProgress
                ? typedProgress
                : null;
            bool isUpload = progress != null;

            byte[] body = null;
            UploadProgressTicker sendingTicker = null;
            if (request.Content != null)
            {
                if (isUpload)
                {
                    var drained = await DrainForSendAsync(request.Content, progress, cancellationToken);
                    body = drained.body;
                    sendingTicker = drained.ticker;
                }
                else
                {
                    body = await request.Content.ReadAsByteArrayAsync();
                }
            }

            string callId = Guid.NewGuid().ToString("N");
            var sendTask = UniTask.RunOnThreadPool(
                () => SendSync(request, body, callId, isUpload, cancellationToken)
            );
            using (cancellationToken.Register(() => InternetJni.CancelCall(callId)))
            {
                if (isUpload)
                {
                    long sentBytes = 0;
                    while (!sendTask.Status.IsCompleted())
                    {
                        await UniTask.Delay(ProgressPollInterval);
                        long currentSent = InternetJni.GetSentBytes(callId);
                        if (currentSent > sentBytes)
                            sendingTicker.Add(currentSent - sentBytes);
                        sentBytes = currentSent;
                    }
                }

                var response = await sendTask;
                if (cancellationToken.IsCancellationRequested)
                {
                    response.Dispose();
                    throw new OperationCanceledException(cancellationToken);
                }

                if (isUpload && body != null && body.Length > 0)
                    progress.Report(new UploadProgress(
                        UploadPhase.Sending,
                        100f,
                        body.Length,
                        body.Length,
                        sendingTicker.LastBytesPerSecond
                    ));
                return response;
            }
        }

        private static async Task<(byte[] body, UploadProgressTicker ticker)> DrainForSendAsync(
            HttpContent content,
            IProgress<UploadProgress> progress,
            CancellationToken cancellationToken
        )
        {
            var total = content.Headers.ContentLength;
            var ticker = new UploadProgressTicker(progress, total, UploadPhase.Draining);
            using var drain = new DrainingBuffer(total, ticker, cancellationToken);
            await content.CopyToAsync(drain);
            drain.VerifyComplete();
            var body = drain.ToArray();

            progress.Report(new UploadProgress(
                UploadPhase.Sending,
                percent: total.HasValue && total.Value > 0 ? 0f : (float?)null,
                bytesSent: 0,
                bytesTotal: total,
                bytesPerSecond: null
            ));
            return (body, ticker);
        }

        private static HttpResponseMessage SendSync(
            HttpRequestMessage request,
            byte[] body,
            string callId,
            bool isUpload,
            CancellationToken cancellationToken
        )
        {
            AndroidJNI.AttachCurrentThread();

            string contentType = request.Content?.Headers
                .Where(header => string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                .Select(header => string.Join(", ", header.Value))
                .FirstOrDefault();

            var contentHeaders = request.Content?.Headers
                .Where(header => !string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>();

            var headerNames = new List<string>();
            var headerValues = new List<string>();
            foreach (var (key, headerValue) in request.Headers
                .Concat(contentHeaders)
                .Where(header => !TransportOwnedHeaderNames.Contains(header.Key))
                .SelectMany(header => header.Value, (header, headerValue) => (header.Key, headerValue)))
            {
                headerNames.Add(key);
                headerValues.Add(headerValue);
            }

            try
            {
                using var result = InternetJni.Execute(
                    callId,
                    isUpload,
                    request.Method.Method,
                    request.RequestUri.ToString(),
                    headerNames.ToArray(),
                    headerValues.ToArray(),
                    body,
                    contentType
                );

                var response = InternetJni.Response(result);
                var bodyStream = InternetJni.BodyStream(result);
                string[] names = InternetJni.HeaderNames(result);
                string[] values = InternetJni.HeaderValues(result);

                try
                {
                    var httpResponse = new HttpResponseMessage((HttpStatusCode)InternetJni.StatusCode(result));
                    httpResponse.Content = new StreamContent(
                        new JavaInputStreamWrapper(response, bodyStream, cancellationToken, InternetJni.ReadChunk, InternetJni.CloseResponse));
                    for (int i = 0; i < names.Length; i++)
                    {
                        if (names[i] == null) continue;
                        HttpHeaders target = (string.Equals(names[i], "Content-Length", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(names[i], "Content-Type", StringComparison.OrdinalIgnoreCase))
                            ? httpResponse.Content.Headers
                            : httpResponse.Headers;
                        target.TryAddWithoutValidation(names[i], values[i]);
                    }
                    return httpResponse;
                }
                catch
                {
                    if (response != null)
                    {
                        try { InternetJni.CloseResponse(response); } catch { }
                    }
                    response?.Dispose();
                    bodyStream?.Dispose();
                    throw;
                }
            }
            catch (AndroidJavaException exception)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException(cancellationToken);
                throw new HttpRequestException(exception.Message, exception);
            }
        }
    }
}
#endif
