using System;
using System.Net.Http;
using System.Threading;

using Cysharp.Threading.Tasks;

using UnityEngine;

using UnityEngine.Events;

using TMPro;

using FofX.Stateful;

using Nessle;

using ObserveThing;

using Placeframe.Core;

using PlaceframeApiClient.Api;
using PlaceframeApiClient.Client;

using PlaceframeApiClient.Model;

using static Nessle.UIBuilder;

using DeviceType = PlaceframeApiClient.Model.DeviceType;

namespace Placeframe.Client
{
    public static partial class UIElements
    {
        public static string CaptureStatusText(
            CaptureUploadStatus status,
            ReconstructionReadWithQueue reconstruction,
            float? clientProgress,
            double? uploadBytesPerSecond,
            UploadPhase? clientUploadPhase,
            (int? position, int? depth) uploadQueue) =>
            status switch
            {
                CaptureUploadStatus.NotUploaded => "Not uploaded",
                CaptureUploadStatus.Queued => $"Upload queued{UploadQueuedSuffix(uploadQueue.position, uploadQueue.depth)}",
                CaptureUploadStatus.Uploading =>
                    $"{UploadPhaseLabel(clientUploadPhase)}{ClientProgressSuffix(clientProgress)}{UploadSpeedSuffix(uploadBytesPerSecond)}",
                CaptureUploadStatus.UploadFailed => "Upload failed",
                CaptureUploadStatus.ReconstructionNotStarted => "Uploaded",
                CaptureUploadStatus.Reconstructing => ReconstructingPhaseLabel(reconstruction),
                CaptureUploadStatus.Paused => PausedPhaseLabel(reconstruction),
                CaptureUploadStatus.ReconstructionFailed =>
                    reconstruction == null ? "Failed" : $"Failed (attempt {reconstruction.ErrorCount + 1}/5)",
                CaptureUploadStatus.Uploaded => "Reconstruction complete",
                CaptureUploadStatus.MapCreated => "Map created",
                _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
            };

        private static string UploadQueuedSuffix(int? position, int? depth) =>
            position == null || depth == null ? "" : $" [{position}/{depth}]";

        private static string UploadPhaseLabel(UploadPhase? phase) =>
            phase == UploadPhase.Draining ? "Fetching" : "Uploading";

        private static string ClientProgressSuffix(float? clientProgress) =>
            clientProgress is float p && p >= 0f ? $" {p:0}%" : "";

        private static string UploadSpeedSuffix(double? uploadBytesPerSecond) =>
            " · " + ByteFormatting.FormatBytesPerSecond(uploadBytesPerSecond is double bps && bps > 0 ? (long)bps : 0);

        private static void RebuildVerbButtons(CaptureState capture, ObservableList<IControl> buttons, CaptureUploadStatus status)
        {
            foreach (var button in buttons)
                button.Dispose();
            buttons.Clear();
            foreach (var (label, onClick) in status switch
            {
                CaptureUploadStatus.NotUploaded => new (string, UnityAction)[]
                {
                    ("Upload", () => CaptureController.EnqueueUpload(capture).Forget()),
                },
                CaptureUploadStatus.Queued or CaptureUploadStatus.Uploading => new (string, UnityAction)[]
                {
                    (
                        "Cancel Upload",
                        () => ConfirmDialog(new ConfirmDialogProps()
                        {
                            title = "Cancel Upload",
                            onConfirm = () => CaptureController.CancelUpload(capture.id)
                        })
                    ),
                },
                CaptureUploadStatus.UploadFailed => new (string, UnityAction)[]
                {
                    ("Retry Upload", () => CaptureController.EnqueueUpload(capture).Forget()),
                },
                CaptureUploadStatus.ReconstructionNotStarted => new (string, UnityAction)[]
                {
                    ("Reconstruct", () => Reconstruct(capture).Forget()),
                    (
                        "Delete Capture",
                        () => ConfirmDialog(new ConfirmDialogProps()
                        {
                            title = "Delete Capture",
                            onConfirm = () => DeleteCapture(capture).Forget()
                        })
                    ),
                },
                CaptureUploadStatus.Reconstructing => new (string, UnityAction)[]
                {
                    ("Pause", () => Pause(capture).Forget()),
                    (
                        "Cancel Reconstruction",
                        () => ConfirmDialog(new ConfirmDialogProps()
                        {
                            title = "Cancel Reconstruction",
                            onConfirm = () => DeleteReconstruction(capture).Forget()
                        })
                    ),
                },
                CaptureUploadStatus.Paused => new (string, UnityAction)[]
                {
                    ("Resume", () => Resume(capture).Forget()),
                    (
                        "Cancel Reconstruction",
                        () => ConfirmDialog(new ConfirmDialogProps()
                        {
                            title = "Cancel Reconstruction",
                            onConfirm = () => DeleteReconstruction(capture).Forget()
                        })
                    ),
                },
                CaptureUploadStatus.ReconstructionFailed => new (string, UnityAction)[]
                {
                    ("Retry Reconstruction", () => Resume(capture).Forget()),
                    (
                        "Cancel Reconstruction",
                        () => ConfirmDialog(new ConfirmDialogProps()
                        {
                            title = "Cancel Reconstruction",
                            onConfirm = () => DeleteReconstruction(capture).Forget()
                        })
                    ),
                },
                CaptureUploadStatus.Uploaded => new (string, UnityAction)[]
                {
                    ("Create Map", () => CreateMap(capture).Forget()),
                    (
                        "Delete Reconstruction",
                        () => ConfirmDialog(new ConfirmDialogProps()
                        {
                            title = "Delete Reconstruction",
                            onConfirm = () => DeleteReconstruction(capture).Forget()
                        })
                    ),
                },
                CaptureUploadStatus.MapCreated => new (string, UnityAction)[]
                {
                    (
                        "Delete Map",
                        () => ConfirmDialog(new ConfirmDialogProps()
                        {
                            title = "Delete Map",
                            onConfirm = () => DeleteMap(capture).Forget()
                        })
                    ),
                },
                _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
            })
                buttons.Add(LabeledButton(new LabeledButtonProps()
                {
                    label = Props.Value(label),
                    onClick = onClick
                }));
        }

        private static readonly TimeSpan UploadCheckpointInterval = TimeSpan.FromSeconds(30);

        public static async UniTask Upload(CaptureState capture, CancellationToken cancellationToken)
        {
            var id = capture.id;
            UploadProgress lastProgress = default;
            var lastCheckpoint = DateTime.UtcNow;
            try
            {
                var type = capture.type.value;

                // Progress<T> captures the current SynchronizationContext at construction;
                // Upload runs on the main thread, so reports marshal back to the main thread
                // regardless of which worker the handler chain reports from.
                var progress = new Progress<UploadProgress>(p =>
                {
                    capture.clientUploadPhase.value = p.Phase;
                    capture.clientProgress.value = p.Percent;
                    capture.uploadBytesPerSecond.value = p.BytesPerSecond;
                    lastProgress = p;
                    var speedText = ByteFormatting.FormatBytesPerSecond(p.BytesPerSecond is double bps && bps > 0 ? (long)bps : 0);
                    UploadForegroundService.UpdateNotification(
                        p.Phase == UploadPhase.Draining ? "Fetching" : "Uploading",
                        p.Percent,
                        speedText);
                    Log.Info(
                        LogGroup.Capture,
                        "Upload tick capture={CaptureId} phase={Phase} sent={BytesSent}B total={BytesTotal}B percent={Percent}",
                        id,
                        p.Phase,
                        p.BytesSent,
                        p.BytesTotal,
                        p.Percent ?? -1f);
                    var now = DateTime.UtcNow;
                    if (now - lastCheckpoint >= UploadCheckpointInterval)
                    {
                        lastCheckpoint = now;
                        Log.Info(
                            LogGroup.Capture,
                            "Upload checkpoint capture={CaptureId} sent={BytesSent}B total={BytesTotal}B speed={BytesPerSecond:F0}B/s percent={Percent:F1}",
                            id,
                            p.BytesSent,
                            p.BytesTotal,
                            p.BytesPerSecond ?? 0,
                            p.Percent ?? 0);
                    }
                });

                capture.clientPhase.value = CaptureClientPhase.Uploading;
                capture.clientProgress.value = null;
                capture.clientUploadPhase.value = null;
                capture.uploadBytesPerSecond.value = null;

                var captureData = type switch
                {
                    DeviceType.Zed => await ZedCaptureController.GetCapture(id, cancellationToken),
                    DeviceType.ARFoundation => await CaptureManager.GetCaptureTar(id),
                    _ => throw new ArgumentException($"Unknown DeviceType {type}"),
                };

                await UniTask.SwitchToMainThread();

                Log.Info(LogGroup.Capture, "Upload starting capture={CaptureId} size={BytesTotal}B", id, capture.sessionSizeBytes.value);

                var apiUrl = App.state.settings.apiUrl.value;
                var uploadApi = new DefaultApi(
                    new HttpClient(
                        new UploadProgressHandler(progress) { InnerHandler = AuthManager.HttpMessageHandler },
                        disposeHandler: false)
                    {
                        BaseAddress = new Uri(apiUrl),
                        Timeout = Timeout.InfiniteTimeSpan
                    },
                    new Configuration { BasePath = apiUrl, Timeout = Timeout.InfiniteTimeSpan });

                await uploadApi.CreateCaptureSessionAsync(
                    type,
                    captureData,
                    id: id,
                    name: capture.name.value,
                    recordedAt: capture.recordedAt.value,
                    cancellationToken: cancellationToken);

                Log.Info(LogGroup.Capture, "Upload finished capture={CaptureId} sent={BytesSent}B", id, lastProgress.BytesSent);

                capture.serverCaptureExists.value = true;

                capture.clientPhase.value = CaptureClientPhase.Idle;
                capture.clientProgress.value = null;
                capture.clientUploadPhase.value = null;
                capture.uploadBytesPerSecond.value = null;
            }
            catch (OperationCanceledException ex)
            {
                Log.Info(
                    LogGroup.Capture,
                    ex,
                    "Upload cancelled capture={CaptureId} sent={BytesSent}B total={BytesTotal}B lastSpeed={BytesPerSecond:F0}B/s",
                    id,
                    lastProgress.BytesSent,
                    lastProgress.BytesTotal,
                    lastProgress.BytesPerSecond ?? 0);
                throw;
            }
            catch (Exception ex)
            {
                Log.Info(
                    LogGroup.Capture,
                    ex,
                    "Upload failed capture={CaptureId} sent={BytesSent}B total={BytesTotal}B lastSpeed={BytesPerSecond:F0}B/s",
                    id,
                    lastProgress.BytesSent,
                    lastProgress.BytesTotal,
                    lastProgress.BytesPerSecond ?? 0);
                capture.clientPhase.value = CaptureClientPhase.Failed;
                throw;
            }
        }

        public static async UniTask Reconstruct(CaptureState capture)
        {
            try
            {
                var reconstruction = await CreateReconstruction(capture.id);
                capture.reconstruction.value = reconstruction;
                capture.clientPhase.value = CaptureClientPhase.Idle;
            }
            catch
            {
                capture.clientPhase.value = CaptureClientPhase.Failed;
                throw;
            }
        }

        public static async UniTask Resume(CaptureState capture)
        {
            try
            {
                var reconstruction = await VisualPositioningSystem.Api
                    .ResumeReconstructionAsync(capture.reconstruction.value.Id);
                capture.reconstruction.value = reconstruction;
            }
            catch (Exception exception)
            {
                Log.Info(LogGroup.Capture, exception, "Resume failed capture={CaptureId}", capture.id);
            }
        }

        public static async UniTask Pause(CaptureState capture)
        {
            try
            {
                var reconstruction = await VisualPositioningSystem.Api
                    .PauseReconstructionAsync(capture.reconstruction.value.Id);
                capture.reconstruction.value = reconstruction;
            }
            catch (Exception exception)
            {
                Log.Info(LogGroup.Capture, exception, "Pause failed capture={CaptureId}", capture.id);
            }
        }

        public static async UniTask CreateMap(CaptureState capture)
        {
            try
            {
                var map = await VisualPositioningSystem.Api
                    .CreateLocalizationMapAsync(
                        new LocalizationMapCreate(capture.reconstruction.value.Id, 0, 0, 0, 0, 0, 0, 1, 0)
                        {
                            Name = capture.name.value,
                        });
                capture.localizationMapId.value = map.Id;
            }
            catch
            {
                capture.clientPhase.value = CaptureClientPhase.Failed;
                throw;
            }
        }

        public static async UniTask DeleteReconstruction(CaptureState capture)
        {
            try
            {
                await VisualPositioningSystem.Api.DeleteReconstructionAsync(capture.reconstruction.value.Id);
                capture.reconstruction.value = null;
            }
            catch (Exception exception)
            {
                Log.Info(LogGroup.Capture, exception, "DeleteReconstruction failed capture={CaptureId}", capture.id);
            }
        }

        public static async UniTask DeleteCapture(CaptureState capture)
        {
            try
            {
                await VisualPositioningSystem.Api.DeleteCaptureSessionAsync(capture.id);

                if (capture.hasLocalFiles.value)
                {
                    capture.serverCaptureExists.value = false;
                    return;
                }

                App.state.captures.Remove(capture.id);
            }
            catch (Exception exception)
            {
                Log.Info(LogGroup.Capture, exception, "DeleteCapture failed capture={CaptureId}", capture.id);
            }
        }

        public static async UniTask DeleteMap(CaptureState capture)
        {
            try
            {
                await VisualPositioningSystem.Api.DeleteLocalizationMapAsync(capture.localizationMapId.value);
                capture.localizationMapId.value = Guid.Empty;
            }
            catch (Exception exception)
            {
                Log.Info(LogGroup.Capture, exception, "DeleteMap failed capture={CaptureId}", capture.id);
            }
        }

        private static UniTask<ReconstructionReadWithQueue> CreateReconstruction(Guid captureId) =>
            VisualPositioningSystem.Api
                .CreateReconstructionAsync(new ReconstructionCreateWithOptions(new ReconstructionCreate(captureId)))
                .AsUniTask();

        private static string ReconstructingPhaseLabel(ReconstructionReadWithQueue reconstruction)
        {
            if (reconstruction == null)
                return "Reconstruction queued";

            return reconstruction.Status switch
            {
                ReconstructionStatus.Queued => QueuedPhaseLabel(reconstruction),
                ReconstructionStatus.Working => WorkingPhaseLabel(reconstruction),
                ReconstructionStatus.Succeeded => "Finalizing",
                ReconstructionStatus.Failed => "Failed",
                ReconstructionStatus.Paused => PausedPhaseLabel(reconstruction),
                _ => throw new ArgumentOutOfRangeException(nameof(reconstruction.Status), reconstruction.Status, null)
            };
        }

        private static string QueuedPhaseLabel(ReconstructionReadWithQueue reconstruction) =>
            reconstruction.SchedulerBlocked == true
                ? "Reconstruction queued — waiting for GPU"
                : $"Reconstruction queued{QueuedSuffix(reconstruction)}";

        private static string PausedPhaseLabel(ReconstructionReadWithQueue reconstruction) =>
            reconstruction?.Phase == null
                ? "Paused"
                : $"{WorkingPhaseLabel(reconstruction)} (Paused)";

        private static string WorkingPhaseLabel(ReconstructionReadWithQueue reconstruction) =>
            reconstruction.Phase switch
            {
                ReconstructionPhase.CanonicalizingImages => $"Preparing images{ProgressSuffix(reconstruction)}",
                ReconstructionPhase.ExtractingFeatures => $"Extracting features{ProgressSuffix(reconstruction)}",
                ReconstructionPhase.TrainingOpqMatrix => "Training index",
                ReconstructionPhase.TrainingProductQuantizer => "Training index",
                ReconstructionPhase.MatchingFeatures => $"Matching features{ProgressSuffix(reconstruction)}",
                ReconstructionPhase.VerifyingGeometry => $"Verifying geometry{ProgressSuffix(reconstruction)}",
                ReconstructionPhase.Reconstructing => $"Reconstructing{ProgressSuffix(reconstruction)}{AttemptSuffix(reconstruction)}",
                ReconstructionPhase.Resuming => $"Resuming…{ProgressSuffix(reconstruction)}",
                null => "Working",
                _ => throw new ArgumentOutOfRangeException(nameof(reconstruction.Phase), reconstruction.Phase, null)
            };

        private static string ProgressSuffix(ReconstructionReadWithQueue reconstruction) =>
            reconstruction == null || reconstruction.ProgressTotal == null
                ? ""
                : $" [{reconstruction.ProgressCurrent}/{reconstruction.ProgressTotal}]";

        private static string QueuedSuffix(ReconstructionReadWithQueue reconstruction) =>
            reconstruction.QueuePosition == null || reconstruction.QueueDepth == null
                ? ""
                : $" [{reconstruction.QueuePosition}/{reconstruction.QueueDepth}]";

        private static string AttemptSuffix(ReconstructionReadWithQueue reconstruction) =>
            reconstruction.ProgressAttempt == null || reconstruction.ProgressAttempt <= 1 ? "" : $" (attempt {reconstruction.ProgressAttempt})";

        public static IControl CaptureRow(CaptureState capture)
        {
            var buttons = new ObservableList<IControl>();
            var statusSubscription = capture.status.Subscribe(
                status => RebuildVerbButtons(capture, buttons, status));
            var control = Columns(new()
            {
                spacing = Props.Value(30f),
                layout = new()
                {
                    flexibleWidth = Props.Value(1f),
                    minHeight = Props.Value(75f),
                },
                columns = buttons
            });
            control.AddBinding(statusSubscription);

            return VerticalLayout(new()
            {
                childControlWidth = Props.Value(true),
                childControlHeight = Props.Value(true),
                spacing = Props.Value(10f),
                padding = Props.Value(new RectOffset(30, 30, 30, 30)),
                children = Props.List(
                    Image(new()
                    {
                        style = { color = Props.Value(new Color(.25f, .25f, .25f, 1f)) },
                        layout = Utility.FillParentProps(new() { ignoreLayout = Props.Value(true) })
                    }),
                    LabeledControl(new LabeledControlProps()
                    {
                        label = Props.Value("Name"),
                        labelWidth = Props.Value(240f),
                        control = HorizontalLayout(new()
                        {
                            layout = new() { flexibleWidth = Props.Value(1f) },
                            children = Props.List(
                                InputField(new InputFieldProps()
                                {
                                    layout = new() { flexibleWidth = Props.Value(1f) },
                                    value = capture.name,
                                    placeholderValue = Props.Value($"<i>Unnamed [{capture.id}]"),
                                    inputTextStyle = new TextStyleProps()
                                    {
                                        verticalAlignment = Props.Value(VerticalAlignmentOptions.Capline),
                                        textWrappingMode = Props.Value(TextWrappingModes.Normal),
                                        overflowMode = Props.Value(TextOverflowModes.Ellipsis)
                                    },
                                    placeholderTextStyle = new TextStyleProps()
                                    {
                                        verticalAlignment = Props.Value(VerticalAlignmentOptions.Capline),
                                        textWrappingMode = Props.Value(TextWrappingModes.Normal),
                                        overflowMode = Props.Value(TextOverflowModes.Ellipsis)
                                    },
                                    onEndEdit = x => capture.name.value = x
                                }),
                                RoundIconButton(new RoundIconButtonProps()
                                {
                                    icon = new ImageProps()
                                    {
                                        sprite = Props.Value(elements.moreMenuSprite),
                                        style = { preserveAspect = Props.Value(true) }
                                    },
                                    onClick = () => CaptureDataDialog(capture)
                                })
                            )
                        })
                    }),
                    LabeledControl(new LabeledControlProps()
                    {
                        label = Props.Value("Source"),
                        labelWidth = Props.Value(240f),
                        control = Text(new TextProps()
                        {
                            layout = new() { flexibleWidth = Props.Value(1f) },
                            value = capture.type.ObservableSelect(x => x == PlaceframeApiClient.Model.DeviceType.ARFoundation ? "Mobile" : "Zed"),
                            style = new TextStyleProps()
                            {
                                verticalAlignment = Props.Value(VerticalAlignmentOptions.Capline),
                                horizontalAlignment = Props.Value(HorizontalAlignmentOptions.Right)
                            }
                        })
                    }),
                    LabeledControl(new LabeledControlProps()
                    {
                        label = Props.Value("Size"),
                        labelWidth = Props.Value(240f),
                        control = Text(new TextProps()
                        {
                            layout = new() { flexibleWidth = Props.Value(1f) },
                            value = capture.sessionSizeBytes.ObservableSelect(x => x is long bytes ? ByteFormatting.FormatBytes(bytes) : "—"),
                            style = new TextStyleProps()
                            {
                                verticalAlignment = Props.Value(VerticalAlignmentOptions.Capline),
                                horizontalAlignment = Props.Value(HorizontalAlignmentOptions.Right)
                            }
                        })
                    }),
                    LabeledControl(new LabeledControlProps()
                    {
                        label = Props.Value("Recorded At"),
                        labelWidth = Props.Value(240f),
                        control = Text(new TextProps()
                        {
                            layout = new() { flexibleWidth = Props.Value(1f) },
                            value = capture.recordedAt.ObservableSelect(x => x.ToString()),
                            style = new TextStyleProps()
                            {
                                verticalAlignment = Props.Value(VerticalAlignmentOptions.Capline),
                                horizontalAlignment = Props.Value(HorizontalAlignmentOptions.Right)
                            }
                        })
                    }),
                    Text(new TextProps()
                    {
                        layout = new() { flexibleWidth = Props.Value(1f) },
                        value = Observables.ObservableCombineValues(
                            capture.status,
                            capture.reconstruction,
                            capture.clientProgress,
                            capture.uploadBytesPerSecond,
                            capture.clientUploadPhase,
                            Observables.ObservableCombineValues(
                                capture.uploadQueuePosition,
                                capture.uploadQueueDepth,
                                (position, depth) => (position, depth)),
                            CaptureStatusText
                        ),
                        style = new TextStyleProps()
                        {
                            verticalAlignment = Props.Value(VerticalAlignmentOptions.Capline),
                            horizontalAlignment = Props.Value(HorizontalAlignmentOptions.Right)
                        }
                    }),
                    control
                )
            });
        }
    }
}
