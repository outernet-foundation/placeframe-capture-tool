package io.placeframe.android;

import java.io.IOException;
import java.io.InputStream;
import java.util.Arrays;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicLong;

import okhttp3.Call;
import okhttp3.Headers;
import okhttp3.MediaType;
import okhttp3.OkHttpClient;
import okhttp3.Request;
import okhttp3.RequestBody;
import okhttp3.Response;

// Internet-bound HTTP for the Unity side, over the vendored OkHttp. The Mono
// HttpWebRequest stack Unity offers as a leaf transport has no TLS session
// resumption (every connection pays a full handshake), no stale-connection
// retry (a pooled connection the server closed surfaces as a caller-visible
// SecureChannelFailure), and speaks HTTP/1.1 only. OkHttp on Android uses the
// platform TLS stack (session resumption works), negotiates HTTP/2 with the
// server over ALPN so every poll and log push multiplexes over one pooled
// connection, and retries a request once when a pooled connection turns out
// to be dead. The HTTP/2 frame logger installed by AoaAccessoryClient's
// static initializer is JVM-global, so GOAWAY/RST_STREAM frames observed on
// these connections also surface under the OkHttpH2 logcat tag.
public final class InternetHttpChannel {
    // Non-upload requests: connect 10s, per-read stall 30s, whole-call cap
    // 45s — the same fail-fast envelope the Mono transport enforced (15s
    // response-header deadline plus 30s stream-stall deadline, worst case
    // 45s). Uploads are long by design and governed by progress reporting,
    // the upload foreground service, and cancellation, so the derived upload
    // client clears every timeout.
    private static final long CONNECT_TIMEOUT_MS = 10_000L;
    private static final long READ_TIMEOUT_MS = 30_000L;
    private static final long WRITE_TIMEOUT_MS = 30_000L;
    private static final long CALL_TIMEOUT_MS = 45_000L;

    private static final int BODY_CHUNK_BYTES = 64 * 1024;

    private static final OkHttpClient baseClient = new OkHttpClient.Builder()
        .connectTimeout(CONNECT_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        .readTimeout(READ_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        .writeTimeout(WRITE_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        .callTimeout(CALL_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        .build();

    private static final OkHttpClient uploadClient = baseClient.newBuilder()
        .callTimeout(0, TimeUnit.MILLISECONDS)
        .readTimeout(0, TimeUnit.MILLISECONDS)
        .writeTimeout(0, TimeUnit.MILLISECONDS)
        .build();

    private static final ConcurrentHashMap<String, Call> callsByCallId = new ConcurrentHashMap<>();
    private static final ConcurrentHashMap<String, AtomicLong> sentBytesByCallId = new ConcurrentHashMap<>();

    private InternetHttpChannel() {}

    public static HttpResult execute(
        String callId,
        boolean isUpload,
        String method,
        String url,
        String[] headerNames,
        String[] headerValues,
        byte[] body,
        String contentType
    ) throws IOException {
        Request.Builder builder = new Request.Builder().url(url);
        for (int i = 0; i < headerNames.length; i++) {
            if (isTransportOwnedHeader(headerNames[i])) continue;
            builder.addHeader(headerNames[i], headerValues[i]);
        }
        boolean methodRequiresBody = method.equals("POST") || method.equals("PUT") || method.equals("PATCH");
        RequestBody requestBody;
        if (body != null) {
            MediaType mediaType = contentType != null ? MediaType.parse(contentType) : null;
            requestBody = isUpload ? new CountingRequestBody(callId, body, mediaType) : RequestBody.create(body, mediaType);
        } else if (methodRequiresBody) {
            requestBody = RequestBody.create(new byte[0], null);
        } else {
            requestBody = null;
        }
        builder.method(method, requestBody);

        OkHttpClient client = isUpload ? uploadClient : baseClient;
        Call call = client.newCall(builder.build());
        callsByCallId.put(callId, call);
        try {
            Response response = call.execute();
            Headers responseHeaders = response.headers();
            String[] respNames = new String[responseHeaders.size()];
            String[] respValues = new String[responseHeaders.size()];
            for (int i = 0; i < responseHeaders.size(); i++) {
                respNames[i] = responseHeaders.name(i);
                respValues[i] = responseHeaders.value(i);
            }
            return new HttpResult(
                response.code(),
                respNames,
                respValues,
                response,
                response.body() != null ? response.body().byteStream() : null
            );
        } finally {
            callsByCallId.remove(callId);
            sentBytesByCallId.remove(callId);
        }
    }

    public static void cancelCall(String callId) {
        Call call = callsByCallId.get(callId);
        if (call != null) call.cancel();
    }

    // Progress is a poll, not a callback: the C# reporting layer throttles
    // ticks to 200ms, so a counter the C# side reads on a 200ms timer carries
    // exactly the information a per-chunk callback would — without a new JNI
    // marshaling direction. Retry-on-connection-failure can replay the body
    // from zero, so the counter holds an absolute position, never a delta.
    public static long getSentBytes(String callId) {
        AtomicLong counter = sentBytesByCallId.get(callId);
        return counter != null ? counter.get() : 0L;
    }

    public static byte[] readChunk(InputStream stream, int maxSize) throws IOException {
        byte[] buffer = new byte[maxSize];
        int read = stream.read(buffer);
        if (read <= 0) return null;
        return read < maxSize ? Arrays.copyOf(buffer, read) : buffer;
    }

    public static void closeResponse(Response response) {
        if (response == null) return;
        try { response.close(); } catch (Exception ignored) {}
    }

    // OkHttp derives these from the URL and the request body; a copy
    // forwarded from the managed side is rejected or silently wrong.
    private static boolean isTransportOwnedHeader(String name) {
        return name.equalsIgnoreCase("Content-Length")
            || name.equalsIgnoreCase("Host")
            || name.equalsIgnoreCase("Connection")
            || name.equalsIgnoreCase("Transfer-Encoding")
            || name.equalsIgnoreCase("Expect");
    }

    // Counts bytes handed to the socket while the whole body is already
    // materialized in memory, so writeTo is replayable for retries and the
    // counter is the absolute bytes-written position for this attempt.
    private static final class CountingRequestBody extends RequestBody {
        private final String callId;
        private final byte[] content;
        private final MediaType contentType;

        CountingRequestBody(String callId, byte[] content, MediaType contentType) {
            this.callId = callId;
            this.content = content;
            this.contentType = contentType;
        }

        @Override public MediaType contentType() {
            return contentType;
        }

        @Override public long contentLength() {
            return content.length;
        }

        @Override public void writeTo(okio.BufferedSink sink) throws IOException {
            sentBytesByCallId.putIfAbsent(callId, new AtomicLong());
            AtomicLong counter = sentBytesByCallId.get(callId);
            long total = content.length;
            long sent = 0;
            while (sent < total) {
                int length = (int) Math.min(BODY_CHUNK_BYTES, total - sent);
                sink.write(content, (int) sent, length);
                sent += length;
                counter.set(sent);
            }
        }
    }

    public static final class HttpResult {
        public final int statusCode;
        public final String[] headerNames;
        public final String[] headerValues;
        public final Response response;
        public final InputStream bodyStream;

        HttpResult(int statusCode, String[] headerNames, String[] headerValues, Response response, InputStream bodyStream) {
            this.statusCode = statusCode;
            this.headerNames = headerNames;
            this.headerValues = headerValues;
            this.response = response;
            this.bodyStream = bodyStream;
        }
    }
}
