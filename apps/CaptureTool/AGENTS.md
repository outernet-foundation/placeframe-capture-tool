# apps/CaptureTool

Unity 6 project for the phone-side Capture Tool. The Capture Tool talks to the ZED box over USB via the [Android Open Accessory (AOA) protocol](https://source.android.com/docs/core/interaction/accessories/aoa). The box is the USB host and the AOA accessory. The phone is the USB device, running in Android accessory mode. The box-side bridge is `workloads/aoa-bridge/src/aoa_bridge/main.py`. The bridge's box-side constraints are documented in `workloads/aoa-bridge/AGENTS.md`.

## AOA HTTP path

- h2 is required. The single duplex byte stream over the accessory FD permits only one in-flight HTTP/1.1 request. A concurrent request corrupts framing and tears the pipe down.
- h2c prior-knowledge (no ALPN, no TLS) is the correct variant for a fixed-topology USB link with no IP identity.
- The transport is a vendored-OkHttp client (`AoaAccessoryClient.java` in `Assets/Plugins/Android/placeframe-android.androidlib`, `Protocol.H2_PRIOR_KNOWLEDGE`). `Assets/Scripts/AndroidAoaHttpHandler.cs` calls the client via JNI. The client uses `AoaSocketFactory`. `AoaSocket.connect()` is a no-op. OkHttp therefore writes directly into the `UsbAccessory` `ParcelFileDescriptor`.
- OkHttp resolves URL hostnames before consulting the SocketFactory. The client therefore installs a synthetic `Dns` that returns `127.0.0.1` for any hostname. No connection is ever made to that address.
- Android does not treat AOA as a Network, so default routing can never use the USB cable. No per-network binding exists or is needed.
- `ZedNotReachableException` (`ZedCaptureController.EnsureReachable`) pairs with `AoaSocketFactory`'s `socketIssued` guard. The `socketIssued` guard stops a concurrent socket from corrupting the wire. `ZedNotReachableException` stops a concurrent request from being initiated at all.

## Internet HTTP path (placeframe API, Loki push)

- On the phone the transport is `InternetHttpChannel.java` in `placeframe-android.androidlib`. `Assets/Scripts/AndroidInternetHttpHandler.cs` calls the channel via JNI. The transport uses platform TLS, HTTP/2 over ALPN, a real connection pool, and stale-connection retry.
- Editor and non-Android builds keep the Mono `HttpWebRequest` leaf (`ProgressReportingHttpHandler`) via the `AuthManager.CreateTransportHandler()` seam.
- The Mono leaf has no TLS session resumption, no stale-connection retry, and HTTP/1.1 only. Through a hosted tunnel, those limitations meant a full handshake per request and minute-long edge outages.
- Every backend-bound HttpClient shares the `AuthManager.CreateTransportHandler()` chain (logging, upload progress tracking, actual socket). Authorization handlers wrap the chain as the outermost layer.
- Non-upload calls carry fail-fast bounds: 10s connect, 30s read, 45s whole-call. The Mono leaf enforces the same bounds via response-header and stream-stall deadlines. A silently dead connection therefore fails in seconds.
- Uploads clear every timeout. Progress reporting, the upload foreground service, and cancellation govern uploads.
- The long-lived placeframe API client's timeout is infinite. The infinite timeout therefore never interrupts uploads and reconstructions.
- Discovery is a single quick GET with a finite bound. An unreachable host therefore appears as a connect error instead of hanging the Connect button.
- Upload progress is reported only for requests marked with the upload-progress property (`UploadProgressHandler` attaches the property per upload; `HttpProgress.cs`).
- There is deliberately no ambient context. The Loki sink and the token refresher share the transport and must never report.
- `Draining` buffers the whole multipart body into phone RAM before any wire write. The body's file part is the live AOA tar stream. Both leaves share the `DrainingBuffer`/`UploadProgressTicker` code in `HttpProgress.cs`.
- `Sending` passes the buffered bytes to Java. A counting `RequestBody` in Java advances an absolute sent-bytes counter. The C# side polls the counter at the reporting layer's own 200ms throttle interval.
- The counter is absolute because OkHttp connection retry replays the body from zero. A smaller reading means the Java side restarted the write. No tick fires until the position passes the old mark.
- A final 100% report fires when the response headers arrive.
- The full pre-buffer is deliberate. The box's `aoa_bridge` tears down an undrained pipe after 5s (`OUT_TIMEOUT_MS`). The USB leg must therefore finish independent of wifi stalls.
- The editor's Mono leaf cannot stream a multipart incrementally.
- `Progress<UploadProgress>` captures the current SynchronizationContext at construction. `UIElements.Upload` runs on the main thread. Reports therefore marshal back to the main thread regardless of which worker the handler chain reports from.
- Java-side `IOException`s are rethrown as `HttpRequestException`. The request layer above bases transient-failure handling on `HttpRequestException`. Poll loops catch `HttpRequestException`. `LoggingHttpHandler` logs the exception as a transient throw. The Mono leaf raises the same type.

## Java interop (JNI)

- The stringly-typed Java method and field names appear exactly once, in `AoaJni`/`InternetJni` (`Assets/Scripts/AoaJni.cs`, `Assets/Scripts/InternetJni.cs`). Call sites get compile-checked signatures and a single place to update when the Java contract changes.
- `ReadChunk` and `GetSentBytes` use raw JNI with cached method IDs. `AndroidJavaClass.CallStatic` does a reflective signature lookup and emits two `AndroidJNIHelper` deprecation warnings per call. The warnings matter in the per-chunk download hot path and the upload progress poll.
- okhttp `ResponseBody.byteStream()` is not safe to call repeatedly. Each call wraps the source in a fresh InputStream that races on shared state. The Java side extracts the stream once into `bodyStream`. `JavaInputStreamWrapper` takes the read/close entry points as parameters. Both the AOA and the internet channel therefore bind the wrapper to their own Java class.

## Capture lifecycle controls

- **Localization unavailability**: the `org.outernet.placeframe` SDK presents the transport-level 503+Retry-After outcome as `LocalizerUnavailable`/`RetryAfterSeconds` (`VisualPositioningSystem`). Localizer warm-up under GPU contention is the 503 source. The placeframe repo owns the wire contract.
- 503 *with* Retry-After renders the "localizer starting (~Ns)" line. 503 without Retry-After renders the persistent "Localization unavailable" line. No replica is coming. Only an operator policy change restores localization.
- The unavailability line remains ~15s (`LocalizerStartingGraceSeconds`, `AppUI.cs`) past the last unhealthy observation, because a warm localizer container is not yet a serving container while models load.
- Genuine filter loss (`LocalizationLost`) keeps the red-Metrics treatment.
- `VisualPositioningSystem.Initialize` composes the authenticated API client from the discovered server URL plus the handler `AuthManager` built. `VisualPositioningSystem.Initialize` can therefore only run after a successful login.
- `VisualPositioningSystem.Initialize` throws on a second call, so only the first login initializes `VisualPositioningSystem`. A same-server re-login keeps the existing client. The client's handler refreshes tokens by itself.
- **Upload cancellation is client-side only**: `CaptureController.CancelUpload` aborts the POST during the wire phase, aborts the AOA read during the draining phase, and dequeues while queued.
- The server parses the multipart body before the handler runs. An aborted POST therefore leaves no row and no object (cross-repo fact).
- An abort that occurs after server commit but before the response is read leaves an uploaded-not-reconstructed row. The next refresh shows the row with Reconstruct and Delete Capture. The row is benign, because the capture id is client-chosen.
- Zed enumerate is bounded (5s). Refreshes therefore don't stall on a long socket timeout when the box is unreachable. An absent box is indistinguishable from an empty box.
- Enumerate failure returns the retained last enumeration. A transient failure therefore doesn't blank the menu.

## Reconstruction options come from the API, not from the app

- Capture rows POST reconstructions with no `ReconstructionOptions` payload.
- The reconstructor derives priors-on vs priors-off from the rig itself (multi-camera ⇒ priors-off; monocular ⇒ priors-on). There is no device-type-driven default at the API layer.
- The app exposes no options form. Don't re-add an options form citing "operator flexibility."
- The `reconstructions.manifest` column is a jsonb. The placeframe repo's `core.reconstruction_manifest.Manifest` Pydantic class (`{options, metrics}`) owns the column's shape. The OpenAPI generator emits the column as `Dictionary<string, Object>` here. `ManifestHelpers` therefore round-trips through JSON to recover the typed sub-payloads.

## Upload keep-alive (foreground service)

- Uploads run under `UploadService` (`Assets/Plugins/Android/upload-foreground-service.androidlib`), a `dataSync` foreground service that holds a partial wakelock.
- Without the foreground service, screen-off breaks every upload leg. The cached-apps freezer SIGSTOPs the process. Doze cuts the wifi leg to the API. CPU suspend stalls the AOA pipe until box-side `aoa_bridge` tears the pipe down after 5s of un-drained bulk writes.
- The foreground service exempts the process from the freezer and Doze network cuts. The wakelock covers the USB leg. The USB leg has no network traffic to hold wakeup sources of its own.
- `UploadForegroundService.Acquire/Release` (`Assets/Scripts/UploadForegroundService.cs`) is the only C# surface.
- `UploadForegroundService` is a refcount: each `CaptureController.EnqueueUpload` holds a reference for the upload's full duration (queued + active).
- The foreground service must be started while the app is foregrounded (Android 12+ restricts background FGS starts), so only ever acquire the foreground service from UI-tap-driven flows.
- Any new long-running transfer takes a reference the same way.
- `POST_NOTIFICATIONS` is declared but never runtime-requested. On Android 13+ fresh installs the shade notification is suppressed. The foreground service itself is unaffected and still shows as the task-manager chip.
- Notification progress ticks come from the `Progress<UploadProgress>` callback on the Unity main thread. The ticks therefore pause while the main thread is frozen during screen-off. The notification goes stale until the phone wakes, by design.

## Log drain (box → phone)

- `LogDrainController` is defined outside `ZedCaptureController` to keep `zedStatus` out of scope. Conditioning the drain on AOA reachability would cancel the loop on cable flaps and reset the cursor on recovery. The cancellation and the cursor reset would discard exactly the failure-window logs needed to debug AOA cold-starts.
- The drain query is the LogQL matcher `{service_name=~".+"}`. The matcher selects every stream box-Alloy writes to box-Loki.
- The box's OTLP pipeline maps each container's `service.name` resource attribute to the `service_name` label. The matcher therefore covers all box containers without an explicit allowlist.
- box-Loki stamps entries with the box clock (boots at 1970, no RTC). The query window is therefore box time, not phone time. Entries are restamped to phone time only at push. Labels are untouched.
- The box clock is read from buildinfo's `Date` header. buildinfo takes no time params. buildinfo is therefore safe at any clock (a windowed query misparses a 1970 clock into a 30d-limit rejection).
- The drain sends query start/end as RFC3339Nano, not integer nanoseconds. Loki reads a small integer (a near-epoch 1970 boot clock) as seconds. The misreading inflates the window past its 30-day max. Loki rejects the query with 400.

## USB port contention when testing against the box

- The Pixel has one USB-C port. In end-to-end testing the ZED cable occupies the port and displaces the debug USB cable.
- **Serialize with deferred logcat** (cable-only). `adb logcat -G 4M` + `adb logcat -c` before the swap — the 4 MB ring buffer survives the offline window. Swap the cable back and drain with `adb logcat -d`. Reliable, no network dependency.
- **wifi-adb**. `adb tcpip 5555` + `adb connect <pixel-wifi-ip>:5555` before the swap. wifi-adb only works when the host and the Pixel are on the same wifi without AP client isolation. Office and guest networks often have client isolation. Verify by attempting `adb connect` while the debug cable is still plugged. If the command returns `No route to host`, don't rely on wifi-adb.
- **USB-C hub does not work.** The debug host is the USB host on the debug cable. The box is the USB host on the ZED cable. The Pixel is the USB device on both cables. The Pixel's one USB-C port joins one USB bus, and a USB bus allows exactly one host. A hub plugged into the Pixel makes the Pixel the hub's host — the wrong role toward both peers. Don't buy a USB-C hub for this.
- Slot adb reaches the phone through the host's all-interface server (`adb -a -P 5037 start-server` on the host).
- If adb gets `connection refused` on the bridge IP even after starting the all-interface server, suspect Unity Editor open on the host. Unity spawns its own adb daemon bound to `127.0.0.1:5037` whenever an Android-targeted project is open. The daemon collides with the all-interface server and leaves the bridge IP unbound. Close Unity, then re-run `adb -a -P 5037 start-server`.

## Granting READ_LOGS for the logcat -> Loki relay

- The relay is `Outernet.Logging.LogcatRelay` in the `org.outernet.logging` package (placeframe repo). `App.LogcatTagFilters` and `App.ForwardLogcatLine` in `Assets/Scripts/Capture/App.cs` hold the app-side filter list and forwarding. Filtered lines (USB / accessory framework tags) flow through Serilog into the existing Loki sink. Phone-side diagnosis of `UsbHostManager` / `UsbDeviceManager` decisions therefore does not require swapping the debug cable.
- The package doc (`packages/unity/Logging/AGENTS.md` in placeframe) owns the relay's constraints: READ_LOGS semantics, the echo-drop, and the reader-thread dispatch.
- READ_LOGS is `signature|privileged|development`. Install-time grant is impossible. The `development` flag lets `pm grant` satisfy the permission at runtime —

```
adb shell pm grant com.outernet.captureapp android.permission.READ_LOGS
```

- The grant persists across reboots, app launches, and same-signature `adb install -r` updates, but is lost on uninstall. Re-apply the grant after a true fresh install (the `install` verb does not grant the permission; device-state setup was ruled out of the installer's scope).
- Builds are signed with the repo keystore. Updates therefore replace in place rather than forcing the uninstall that would remove the grant.
- Without the grant the relay still runs, but the relay's Loki output is limited to this app's own log lines. Serilog already captures the app's own log lines by other means — practical signal zero.
- To verify after a session, query Loki for the app's `logGroup="Android"` lines. If the lines are non-empty and show `Pid` values that aren't the app's own, the grant is in place and framework events are flowing.
- `App.LogcatTagFilters` in `Assets/Scripts/Capture/App.cs` holds the tag whitelist. Extend the whitelist (or relax it to `*:V`) only when a specific debugging session needs more. Raw `*:V` is much more verbose than Loki's per-tenant ingestion burst comfortably handles.
- The `OkHttpH2` tag carries OkHttp's HTTP/2 frame trace. `AoaAccessoryClient`'s static initializer pipes `okhttp3.internal.http2.Http2`'s JUL logger to logcat under the `OkHttpH2` tag.

## Reading phone-side logs from Loki

- Capture Tool pushes Unity logs directly to the backend Loki's push endpoint (`{apiUrl}/loki/api/v1/push`, terminated by placeframe's server-side gateway — cross-repo; this repo has no server-side Loki). `Logger<LogGroup>.Initialize` in `App.cs` sets the client-side label `app=capture-tool`.
- Loki auto-derives `service_name=capture-tool` from the `app` label, so either label works for queries.
- Prefer the structured `| json | <field>="<value>"` form over `|= "<substring>"` substring filters — fewer escape-quoting traps.
- If a fresh query returns zero entries, wait ~3s and retry. The Loki sink batches every ~2s when idle. Very recent emissions may therefore not be flushed yet.
- The push uses wifi, not USB-ethernet. The push requires the backend (placeframe's server stack) to be up.
