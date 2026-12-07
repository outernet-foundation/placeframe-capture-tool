# apps/CaptureTool

Unity 6 project for the phone-side Capture Tool. Talks to the ZED box over USB via the [Android Open Accessory (AOA) protocol](https://source.android.com/docs/core/interaction/accessories/aoa): the ZED is the USB host, the phone is a USB accessory, and the app speaks HTTP/2 cleartext (h2c, prior-knowledge) directly to the accessory file descriptor with no IP layer. HTTP/2 is required because the single duplex byte stream over the accessory FD permits only one in-flight HTTP/1.1 request — a concurrent request corrupts framing and tears the pipe down. HTTP/2 frames multiple logical streams over the one transport, which is exactly the property the medium is missing; `h2c` (prior-knowledge, no ALPN, no TLS) is the correct flavour for a fixed-topology USB link with no IP identity. The HTTP path is a Java+OkHttp hybrid: `Assets/Scripts/AndroidAoaHttpHandler.cs` is the `HttpMessageHandler` shim that marshals requests via JNI into the `AoaAccessoryClient.java` in `Assets/Plugins/Android/placeframe-android.androidlib`, which holds a vendored-OkHttp client (`Protocol.H2_PRIOR_KNOWLEDGE`) wired to `AoaSocketFactory` (`AoaSocket.connect()` is a no-op so OkHttp writes straight into the `UsbAccessory` `ParcelFileDescriptor`). OkHttp still resolves URL hostnames before consulting the SocketFactory, so the client installs a synthetic `Dns` that returns `127.0.0.1` for any hostname — the address is never dialled. The ZED-side bridge is in `workloads/aoa-bridge/src/aoa_bridge/main.py`. Internet-bound HTTP (placeframe API, Loki push) is the same Java+OkHttp shape on device: `Assets/Scripts/AndroidInternetHttpHandler.cs` marshals requests via JNI (`InternetJni.cs`) into `InternetHttpChannel.java` in `placeframe-android.androidlib`, a second vendored-OkHttp client — platform TLS, HTTP/2 over ALPN, a real connection pool, stale-connection retry — where the Mono `HttpWebRequest` leaf (kept for editor and non-Android builds by the `AuthManager.CreateTransportHandler()` seam) has no TLS session resumption, no stale-connection retry, and HTTP/1.1 only, which through a hosted tunnel meant a full handshake per request and minute-long edge blackouts. Non-upload calls carry a fail-fast envelope (10s connect, 30s read, 45s whole-call); uploads clear every timeout and are governed by progress reporting, the upload foreground service, and cancellation. Upload progress is reported only for requests stamped with the upload-progress property (`UploadProgressHandler` attaches it per upload, see `HttpProgress.cs`; there is deliberately no ambient context — the Loki sink and token refresher share the transport and must never report), and there is no per-network binding because AOA isn't a Network from Android's point of view, so default routing can't accidentally use the USB cable. Upload progress is phased: `Draining` buffers the whole multipart body (whose file part is the live AOA tar stream) into phone RAM before any wire write — the `DrainingBuffer`/`UploadProgressTicker` machinery in `HttpProgress.cs` is shared by both leaves — then `Sending` hands the buffered bytes to Java, where a counting `RequestBody` advances an absolute sent-bytes counter that the C# side polls on the reporting layer's own 200ms throttle cadence; a per-chunk callback would carry no additional information, and an absolute counter keeps OkHttp's connection retry (which replays the body from zero) reporting correctly. The full pre-buffer is deliberate — the box's `aoa_bridge` tears down an undrained pipe after 5s, so the USB leg must finish independent of wifi stalls, and the editor's Mono leaf cannot stream a multipart incrementally on device-class builds. The row label and shade notification render `Fetching`/`Uploading` off the phase, and the speed suffix always renders (as `0 B/s` when the measured speed is zero) rather than vanishing.

## Reconstruction options come from the API, not from the capture app

Capture rows POST reconstructions with no `ReconstructionOptions` payload. The reconstructor derives priors-on vs priors-off from the rig itself (multi-camera ⇒ priors-off; monocular ⇒ priors-on) — there is no device-type-driven default at the API layer. The capture app does not expose an options form, does not cache one, and does not reconstruct one from prior runs. The generated C# `ReconstructionOptions` DTO stays available for API-direct consumers, but the phone is not one of them. Don't re-add an options dialog on the grounds of "operator flexibility."

## Upload keep-alive (foreground service)

Uploads run under `UploadService` (`Assets/Plugins/Android/upload-foreground-service.androidlib`), a `dataSync` foreground service holding a partial wakelock. Without it, screen-off breaks every upload leg: the cached-apps freezer SIGSTOPs the process, Doze cuts the wifi leg to the API, and CPU suspend stalls the AOA pipe until box-side `aoa_bridge` tears it down after 5s of un-drained bulk writes. The FGS exempts the process from the freezer and Doze network cuts; the wakelock covers the USB leg, which has no network traffic to hold wakeup sources of its own.

`UploadForegroundService.Acquire/Release` (`Assets/Scripts/UploadForegroundService.cs`) is the only C# surface: a refcount where each `CaptureController.EnqueueUpload` holds a reference for its full duration (queued + active — the refcount wraps the semaphore wait too, since `_uploadOrder` empties while the active upload is still in flight). The service must be started while the app is foregrounded (Android 12+ restricts background FGS starts), so only ever acquire it from UI-tap-driven flows. Any new long-running transfer takes a reference the same way.

`POST_NOTIFICATIONS` is declared but never runtime-requested: on Android 13+ fresh installs the shade notification is suppressed (the FGS itself is unaffected and still shows as the task-manager chip). Notification progress ticks come from the `Progress<UploadProgress>` callback on the Unity main thread, so they pause while the main thread is frozen during screen-off — the notification goes stale until wake, by design.

## Invoking Unity from a Pulsar slot

Use `uv run --locked build-unity` (or `uvx --from unity-devkit build-unity`) for every Unity invocation; never call `/opt/unity/.../Unity` directly.

**Build (and install) on the host-attached phone:**

```
uv run --locked build-unity --project CaptureTool --platform AndroidMobile
adb install -r -d apps/CaptureTool/Build/Capture_Tool.apk   # path is printed at end of build
```

Both `--project` and `--platform` are required. `--project` is the `name` field of the project's `unity-devkit.json`; `--platform` is a key of its `platforms` map. Absent `--registry` the verb is the local build: it preps NuGet/dotnet tools, builds Unity in batchmode via the playerbuild entry, streams the log, and prints the produced APK path on success. Use the same command for a "did this `.cs` change compile?" sanity check — Unity bails fast on `error CS####` before the Android build starts.

The CI shape is the same verb plus `--registry` (license/UPM/library caches, version stamping, build-output shelving) — not usable from a slot.

**Local signing**: CI signs with the repo keystore (the `ANDROID_*` repo secrets, threaded by the binding's build-unity). A local build that must install over a CI build (or vice versa) needs the same key — export the quartet in the shell before `build-unity` / `install --build`:

```
export KEYSTORE_PATH="$HOME/.keystores/capturetool.keystore"
export KEYSTORE_PASSWORD=...
export KEYSTORE_ALIAS=capturetool
export KEYSTORE_ALIAS_PASSWORD=...
```

All four or none — a partial set fails the build loudly; none falls back to the machine's debug keystore (which Android then refuses to install over the properly-signed install). Without the exports a plain compile sanity check works fine.

`build-unity` goes through `unity_batchmode_command`, which prefixes `env -u ADB_SERVER_SOCKET` on non-Windows. Background: Unity's Android build module runs `adb kill-server` on teardown. Since every slot has `ADB_SERVER_SOCKET` forwarded to the host adb daemon (set unconditionally by `uv run agent-shell`), an unscrubbed kill propagates through the socket and terminates the *host-side* server — next `adb` call from the slot then fails with `Connection refused` until the host runs `adb -a -P 5037 start-server` again. The `env -u` strip in `unity_batchmode_command` confines Unity's adb dance to a local daemon inside the slot. Direct `/opt/unity/.../Unity` invocations bypass that guard, which is why the rule is "always `build-unity`."

## USB port contention when testing against the ZED box

The Pixel has one USB-C port. In end-to-end testing the ZED cable occupies it, which displaces the debug USB cable. Two ways to cope, in order of preference:

- **Serialize with deferred logcat** (cable-only). `adb logcat -G 4M` + `adb logcat -c` before the swap — the 4 MB ring buffer survives the offline window. Swap the cable back and drain with `adb logcat -d`. Reliable, no network dependency.
- **wifi-adb**. `adb tcpip 5555` + `adb connect <pixel-wifi-ip>:5555` before the swap. Only works when the host and Pixel are on the same wifi without AP client isolation. Office and guest networks often have client isolation — verify by attempting `adb connect` while the debug cable is still plugged; if it returns `No route to host`, don't rely on it.
- **USB-C hub does not work.** The Pixel can't simultaneously be a USB device (to the debug host) and a USB host (to the ZED gadget). These roles are mutually exclusive on a single USB-C port, regardless of what hub is in between. Don't buy one for this.

## Granting READ_LOGS for the logcat -> Loki relay

`LogcatRelay` (`Assets/Scripts/LogcatRelay.cs`) tails Android's logcat in a background thread and forwards filtered lines (USB / accessory framework tags) through Serilog into the existing Loki sink, so phone-side diagnosis of `UsbHostManager` / `UsbDeviceManager` decisions does not require swapping the debug cable. The reader runs unconditionally, but the kernel only exposes other processes' lines to apps holding `android.permission.READ_LOGS`. That permission is `signature|privileged|development`, so install-time grant is impossible; the `development` flag is what lets `pm grant` satisfy it at runtime.

After every fresh install of the Capture Tool, the grant has to be re-applied — it persists across reboots, app launches, and same-signature `adb install -r` updates, but is lost on uninstall. Builds are signed with the repo keystore (CI reads the `ANDROID_*` repo secrets; local shells must export the quartet below), so updates replace in place and no longer force the uninstall that used to wipe the grant. The install tool no longer grants it (device-state setup ruled out of the installer's scope): apply it by hand after a true fresh install —

`uvx --from unity-devkit install --build --project CaptureTool` builds, installs, and applies the grant in one step (same `grant_permissions` path as above) — prefer it for local deploys. Only when you've hand-built with `build-unity` + `adb install` does the grant have to be applied manually:

```
adb shell pm grant com.outernet.captureapp android.permission.READ_LOGS
``` Without it, the relay still runs but its Loki output is limited to this app's own log lines (which Serilog already captures by other means, so the practical signal is zero). To verify after a session, query Loki for `{app="capture-tool"} | json | logGroup="Android"` — non-empty (and showing `Pid` values that aren't the app's own) means the grant is in place and framework events are flowing through.

The tag whitelist lives in `LogcatRelay.TagFilters`; extend it (or relax to `*:V`) only when a specific debugging session needs more — raw `*:V` is much chattier than Loki's per-tenant ingestion burst comfortably handles.

## Reading phone-side logs from Loki

Capture Tool pushes Unity logs directly to the backend Loki's push endpoint (`{apiUrl}/loki/api/v1/push`, terminated by placeframe's server-side gateway — cross-repo) with client-side label `app=capture-tool` set in `AuthManager.cs:EnableLoki(...)`. Loki auto-derives `service_name=capture-tool` from the `app` label, so either label works for queries. Quicker than swapping to the debug cable when the phone is plugged into the ZED.

Read them from the backend (placeframe's Grafana, or its `loki-query` tool from a placeframe checkout — this repo has no server-side Loki). Useful LogQL shapes, single-quoted so the shell doesn't expand `{}` or `|`:

```
'{app="capture-tool"} | json | logGroup="Android"'
'{app="capture-tool"} | json | logGroup="Zed"'
'{app="capture-tool"} | json | logGroup="Android" | Tag="UsbHostManager"'
```

Prefer the structured `| json | <field>="<value>"` form over `|= "<substring>"` substring filters — fewer escape-quoting traps. If a fresh query returns zero entries, wait ~3s and retry: `LokiSink` batches every ~2s when idle, so very recent emissions may not be flushed yet. The relay only works while the backend (placeframe's server stack) is up and the phone has wifi (the relay POST goes over wifi, not USB-ethernet). For ZED-box-side logs see `workloads/zed-capture/AGENTS.md`.

## NuGet packages (`Assets/packages.config`)

NuGetForUnity's CLI (`dotnet nugetforunity restore`, what CI and `build-unity` run) only downloads packages already listed — it does **not** resolve transitive dependencies; resolution happens only in the editor UI. The current `packages.config` is transitively complete. Any future package addition must have its .NET Standard 2.0 transitive dependencies added manually (check the dependency list on nuget.org; skip low-level BCL packages Unity's runtime already provides). Missing transitives compile fine locally in the editor but fail in CI where only `restore` runs.

## Slot preconditions for on-device work

Before starting any on-device testing, sanity check:

| Check | Expected |
|---|---|
| `echo "$ADB_SERVER_SOCKET"` | `tcp:<incusbr0-host-ip>:5037` |
| `adb version` | No `* daemon started successfully` line (would indicate a local daemon = wrong socket) |
| `adb devices` | Pixel listed as `device`, not `unauthorized` or empty |

If any check fails, the host adb server isn't reachable or the slot was created before adb forwarding became unconditional. `forward_env` only fires at container creation, so an older slot may have a stale or absent `ADB_SERVER_SOCKET`. Destroy the slot and relaunch with `uv run agent-shell` to pick up the current value.

If `ADB_SERVER_SOCKET` is set but the slot gets `connection refused` on `<incusbr0-host-ip>:5037` even after `adb -a -P 5037 start-server` on the host, suspect Unity Editor open on the host. Unity spawns its own adb daemon bound to `127.0.0.1:5037` whenever an Android-targeted project is open, which collides with the all-interface server and leaves the bridge IP unbound. Ask the user to close Unity, then re-run `adb -a -P 5037 start-server`.
