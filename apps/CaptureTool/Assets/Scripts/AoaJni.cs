#if !UNITY_EDITOR && UNITY_ANDROID
using System;
using UnityEngine;

namespace Placeframe.Client
{
    internal static class AoaJni
    {
        private static readonly AndroidJavaClass cls = new("io.placeframe.android.AoaAccessoryClient");

        private static readonly IntPtr clsRaw = cls.GetRawClass();
        private static readonly IntPtr readChunkMethod =
            AndroidJNI.GetStaticMethodID(clsRaw, "readChunk", "(Ljava/io/InputStream;I)[B");

        public static void RegisterEventListener(AndroidJavaObject activity, AndroidJavaProxy listener) =>
            cls.CallStatic("registerEventListener", activity, listener);

        public static AndroidJavaObject Execute(
            AndroidJavaObject activity,
            string method,
            string url,
            string[] headerNames,
            string[] headerValues,
            byte[] body,
            string contentType
        ) => cls.CallStatic<AndroidJavaObject>(
            "execute", activity, method, url, headerNames, headerValues, body, contentType);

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
