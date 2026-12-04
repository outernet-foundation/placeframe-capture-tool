#if !UNITY_EDITOR && UNITY_ANDROID
using System;
using UnityEngine;

namespace Placeframe.Client
{
    // Strongly-typed wrappers over every JNI lookup into
    // io.placeframe.android.InternetHttpChannel. The stringly-typed method
    // and field names live here exactly once; call sites get compile-checked
    // signatures and a single place to update when the Java contract changes.
    internal static class InternetJni
    {
        private static readonly AndroidJavaClass cls = new("io.placeframe.android.InternetHttpChannel");

        // ReadChunk runs per-chunk in the download hot path and GetSentBytes
        // runs on the upload progress poll, where AndroidJavaClass.CallStatic
        // does a reflective signature lookup and emits two
        // AndroidJNIHelper deprecation warnings per call. Raw JNI with cached
        // method IDs avoids both.
        private static readonly IntPtr clsRaw = cls.GetRawClass();
        private static readonly IntPtr readChunkMethod =
            AndroidJNI.GetStaticMethodID(clsRaw, "readChunk", "(Ljava/io/InputStream;I)[B");
        private static readonly IntPtr getSentBytesMethod =
            AndroidJNI.GetStaticMethodID(clsRaw, "getSentBytes", "(Ljava/lang/String;)J");

        public static AndroidJavaObject Execute(
            string callId,
            bool isUpload,
            string method,
            string url,
            string[] headerNames,
            string[] headerValues,
            byte[] body,
            string contentType
        ) => cls.CallStatic<AndroidJavaObject>(
            "execute", callId, isUpload, method, url, headerNames, headerValues, body, contentType);

        public static void CancelCall(string callId)
        {
            AndroidJNI.AttachCurrentThread();
            cls.CallStatic("cancelCall", callId);
        }

        public static byte[] ReadChunk(AndroidJavaObject stream, int maxSize)
        {
            var args = new jvalue[2];
            args[0].l = stream.GetRawObject();
            args[1].i = maxSize;
            IntPtr result = AndroidJNI.CallStaticObjectMethod(clsRaw, readChunkMethod, args);
            if (result == IntPtr.Zero) return null;
            try
            {
                return AndroidJNI.FromByteArray(result);
            }
            finally
            {
                AndroidJNI.DeleteLocalRef(result);
            }
        }

        public static long GetSentBytes(string callId)
        {
            AndroidJNI.AttachCurrentThread();
            var args = new jvalue[1];
            IntPtr utf = AndroidJNI.NewStringUTF(callId);
            args[0].l = utf;
            try
            {
                return AndroidJNI.CallStaticLongMethod(clsRaw, getSentBytesMethod, args);
            }
            finally
            {
                AndroidJNI.DeleteLocalRef(utf);
            }
        }

        public static void CloseResponse(AndroidJavaObject response) =>
            cls.CallStatic("closeResponse", response);

        public static int StatusCode(AndroidJavaObject result) => result.Get<int>("statusCode");
        public static string[] HeaderNames(AndroidJavaObject result) => result.Get<string[]>("headerNames");
        public static string[] HeaderValues(AndroidJavaObject result) => result.Get<string[]>("headerValues");
        public static AndroidJavaObject Response(AndroidJavaObject result) => result.Get<AndroidJavaObject>("response");
        public static AndroidJavaObject BodyStream(AndroidJavaObject result) => result.Get<AndroidJavaObject>("bodyStream");
    }
}
#endif
