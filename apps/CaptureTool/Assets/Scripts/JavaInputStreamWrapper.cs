#if !UNITY_EDITOR && UNITY_ANDROID
using System;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Placeframe.Client
{
    // okhttp ResponseBody.byteStream() is not safe to call repeatedly
    // (each call wraps the source in a fresh InputStream that races on
    // shared state) — the Java side extracts it once into bodyStream. The
    // read and close entry points are passed in so both the AOA and the
    // internet channel bind the wrapper to their own Java class.
    internal sealed class JavaInputStreamWrapper : Stream
    {
        private readonly AndroidJavaObject response;
        private readonly AndroidJavaObject bodyStream;
        private readonly CancellationToken cancellationToken;
        private readonly Func<AndroidJavaObject, int, byte[]> readChunk;
        private readonly Action<AndroidJavaObject> closeResponse;
        private bool disposed;

        public JavaInputStreamWrapper(
            AndroidJavaObject response,
            AndroidJavaObject bodyStream,
            CancellationToken cancellationToken,
            Func<AndroidJavaObject, int, byte[]> readChunk,
            Action<AndroidJavaObject> closeResponse
        )
        {
            this.response = response;
            this.bodyStream = bodyStream;
            this.cancellationToken = cancellationToken;
            this.readChunk = readChunk;
            this.closeResponse = closeResponse;
        }

        public override bool CanRead => !disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (disposed) throw new ObjectDisposedException(nameof(JavaInputStreamWrapper));
            if (bodyStream == null) return 0;
            cancellationToken.ThrowIfCancellationRequested();
            AndroidJNI.AttachCurrentThread();

            byte[] chunk = readChunk(bodyStream, count);
            if (chunk == null || chunk.Length == 0) return 0;
            Buffer.BlockCopy(chunk, 0, buffer, offset, chunk.Length);
            return chunk.Length;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposed) return;
            disposed = true;
            SafeCloseResponse();
            response?.Dispose();
            bodyStream?.Dispose();
            base.Dispose(disposing);
        }

        private void SafeCloseResponse()
        {
            if (response == null) return;
            try { closeResponse(response); } catch { }
        }
    }
}
#endif
