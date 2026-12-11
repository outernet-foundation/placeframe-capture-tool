using FofX.Stateful;
using FofX;
using Nessle;
using ObserveThing;
using Outernet.Logging;
using Placeframe.Core;
using UnityEngine;
using static Placeframe.Client.UIElements;
#if !UNITY_EDITOR
using Placeframe.Core.ARFoundation;
#endif

namespace Placeframe.Client
{
    public class App : AppBase<AppState>
    {
        public SceneReferences sceneReferences;
        public UIPrimitiveSet uiPrimitives;
        public UIElementSet uiElements;
        public LocalizationMapVisualizerManager localizationMapManager;

        private IControl ui;

        private static readonly string[] LogcatTagFilters =
        {
            "UsbHostManager:V",
            "UsbDeviceManager:V",
            "UsbService:V",
            "UsbAccessory:V",
            "UsbHostController:V",
            "UsbPortManager:V",
            "UsbDescriptorParser:V",
            "OkHttpH2:V",
            "*:S"
        };

        protected override void InitializeState(AppState state)
            => state.Initialize(
                Settings.DefaultObservationContext,
                new UnityLogger() { logLevel = FofX.LogLevel.Trace },
                "root");

        protected override void Awake()
        {
            Logger<LogGroup>.Initialize(labels: new[]
            {
                ("app", "capture-tool"),
#if UNITY_EDITOR
                ("platform", "editor"),
#else
                ("platform", "android-mobile"),
#endif
            });
#if !UNITY_EDITOR && UNITY_ANDROID
            LogcatRelay.Start(LogcatTagFilters, ForwardLogcatLine);
#endif
            sceneReferences.Initialize();

            Application.targetFrameRate = 120;
            UIBuilder.primitives = uiPrimitives;
            UIElements.elements = uiElements;

            base.Awake();

            Instantiate(localizationMapManager);

#if UNITY_EDITOR
            var cameraProvider = new NoOpCameraProvider();
#else
            var cameraProvider = new ARFoundationCameraProvider(SceneReferences.ARCameraManager, SceneReferences.ARAnchorManager);
#endif

            CaptureManager.Initialize(cameraProvider);
            LocalizationManager.Initialize(cameraProvider);
            AuthManager.Initialize();
            SettingsManager.Initialize();
            ui = AppUI();
            CaptureController.Initialize();
        }

        private static void ForwardLogcatLine(string level, string tag, int pid, string message)
        {
            if (level == "E" || level == "F" || level == "A")
                Log.Error(LogGroup.Android, "logcat tag={Tag} level={Level} pid={Pid} {Message}", tag, level, pid, message);
            else
                Log.Info(LogGroup.Android, "logcat tag={Tag} level={Level} pid={Pid} {Message}", tag, level, pid, message);
        }

        void OnDestroy()
        {
            CaptureController.Shutdown();
            LocalizationManager.Shutdown();
            SettingsManager.Shutdown();
            AuthManager.Shutdown();
            ui?.Dispose();
        }
    }
}
