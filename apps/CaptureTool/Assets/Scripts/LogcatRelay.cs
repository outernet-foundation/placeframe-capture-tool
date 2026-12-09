#if !UNITY_EDITOR && UNITY_ANDROID
using System;
using UnityEngine;

namespace Placeframe.Client
{
    public static class LogcatRelay
    {
        private static readonly string[] TagFilters =
        {
            "UsbHostManager:V",
            "UsbDeviceManager:V",
            "UsbService:V",
            "UsbAccessory:V",
            "UsbHostController:V",
            "UsbPortManager:V",
            "UsbDescriptorParser:V",
            "OkHttpH2:V",
            "*:S",
        };

        private static AndroidJavaClass _readerCls;
        private static LineListenerProxy _proxy;

        public static void Start()
        {
            if (_proxy != null) return;
            try
            {
                _readerCls = new AndroidJavaClass("io.placeframe.android.LogcatReader");
                _proxy = new LineListenerProxy();
                _readerCls.CallStatic("start", _proxy, TagFilters);
            }
            catch (Exception exception)
            {
                Log.Error(LogGroup.Android, exception, "logcat relay start failed");
                _readerCls?.Dispose();
                _readerCls = null;
                _proxy = null;
            }
        }

        public static void Stop()
        {
            if (_readerCls == null) return;
            try
            {
                _readerCls.CallStatic("stop");
            }
            catch (Exception exception)
            {
                Log.Error(LogGroup.Android, exception, "logcat relay stop failed");
            }
            _readerCls.Dispose();
            _readerCls = null;
            _proxy = null;
        }

        private sealed class LineListenerProxy : AndroidJavaProxy
        {
            public LineListenerProxy() : base("io.placeframe.android.LogcatReader$LineListener") {}

            public void onLine(string level, string tag, int pid, string message)
            {
                if (level == "E" || level == "F" || level == "A")
                    Log.Error(
                        LogGroup.Android,
                        "logcat tag={Tag} level={Level} pid={Pid} {Message}",
                        tag, level, pid, message
                    );
                else
                    Log.Info(
                        LogGroup.Android,
                        "logcat tag={Tag} level={Level} pid={Pid} {Message}",
                        tag, level, pid, message
                    );
            }
        }
    }
}
#endif
