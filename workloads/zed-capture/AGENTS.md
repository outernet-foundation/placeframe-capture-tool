# zed-capture

## What this is

- The zed-capture service runs on the box (a Jetson appliance with a stereo ZED X camera attached over GMSL2).
- The service turns physical-world stereo captures into a serializable tar package that the rest of Placeframe consumes.
- The service exposes a REST API to the phone-side CaptureTool over the AOA bridge.
- The service emits per-frame stereo JPGs, `frames.csv` pose rows, and a typed manifest per session.

## Hardware constraints

- **No WiFi. Ever.** WiFi is fundamentally less reliable than physical wires. All connectivity is wired — no exceptions.
- The ZED Box Mini is a Jetson Orin-based device.
- The ZED X camera connects via its 2x GMSL2 FAKRA-Z ports, not USB.
- The box has two operational ports: 1x USB 3.0 Type-A (the phone AOA port) and 1x Micro USB 2.0 Type-B (the deploy link + serial console).

## Box networking

- The box is offline by design — no default route, ever.
- The host ships images at install time; the box never pulls images from a registry.
- The ZED SDK's download path is hard-disabled (`ZED_SDK_DISABLE_DOWNLOAD=1`); the install seeds the camera calibration and the positional-tracking model instead.
- By default, the SDK downloads the positional-tracking model on demand on first `enable_positional_tracking`.
- The micro-USB OTG port is the deploy link. NVIDIA's stock `nv-l4t-usb-device-mode.service` brings up a CDC-ethernet gadget at a deterministic `192.168.55.1`; the gadget serves DHCP to the connected laptop.
- The phone's AOA link runs on the separate always-host Type-A port — no conflict. See `workloads/aoa-bridge/AGENTS.md` for the bridge.
- `scripts/AGENTS.md` holds the transport's mechanics (gadget link, image shipping, model seeding).

## Shape

- The runtime is a `threading.Thread`-based actor.
- `Zed` (`src/zed/zed.py`) owns the SDK camera handle. `Zed` serializes **all** SDK calls onto the actor thread.
- REST endpoints dispatch by enqueueing command messages (`start_capture` / `stop_capture`).
- The persist writer thread encodes only copied pixel buffers and never touches the SDK.
- The SDK's camera handle is not thread-safe. An SDK call from any other thread (router worker pool, writer) breaks the handle.

## Constraints

### Drive `grab()` on every loop iteration

- `grab()` is the single ingestion point. Inside `grab()`, the SDK fuses IMU and visual frames to advance the positional tracker AND makes the next stereo frame retrievable.
- The tracker needs samples at the camera's native ~30 Hz to hold a stable pose. Feeding the tracker only at the persistence cadence (e.g. 2 Hz) under-samples VIO and produces meter-scale drift across a multi-meter scan.
- The `Zed.run()` loop calls `_advance_tracker` every iteration with a `0.0` queue timeout while a capture is active (see `_queue_timeout`); the loop runs at the SDK's native rate.
- `grab()` blocks until the next frame is available; the blocking is the loop's backpressure.
- The capture interval gates only `_persist_current_frame()`; nothing gates tracker advance, and the two cadences are independent.
- Do not add a path that gates `grab()` on the persistence cadence — such a change has been tried, and the drift makes captures unusable.
- A "drop to 10 Hz / save power" change must keep tracker updates at `grab()`'s rate; tracker updates must never drop below the persistence cadence.

### Off-load blocking actor waits to worker threads

- Camera open is ~4 s of synchronous work waiting on the actor-thread Future. Off-loading to a worker thread keeps the event loop free. Without off-loading, concurrent `/status` polls queue up and time out; the timeouts set the phone-side health monitor to Unreachable on every StartCapture.

### Warm up the tracker before persisting the first frame

- `enable_positional_tracking` starts the tracker in `SEARCHING`.
- The tracker needs a short period of motion plus IMU settle before the tracker's scale and gravity-aligned world frame converge.
- Cold-start poses are the worst-residual frames in every audited session.
- Cold-start poses seed the first sequential pairs the reconstructor builds.
- The first persisted row must come from an `OK` tracker (mechanism: `_begin_persisting_when_stable` in `src/zed/zed.py`).
- The SVO recording still spans the warm-up window, but nothing downstream consumes the recording.
- An abandoned warm-up never reaches `/stop` — the app disables Stop while `stabilizing`.
- No tar is built for an abandoned warm-up. `get_capture_sessions` does not list the orphan session. The orphan session's placeholder meta remains on disk until the operator deletes the placeholder meta.

### Run with `DEPTH_MODE.NEURAL_LIGHT` and `POSITIONAL_TRACKING_MODE.GEN_3`

- The SDK 5.2 default depth mode `NEURAL` dominates per-grab cost on the Jetson. Measurements show `NEURAL` caps `grab()` at ~10 Hz vs the camera's native 30 Hz.
- GEN_3 (introduced SDK 5.2, default since 5.2.0) is a feature-based VSLAM tracker that operates without depth.
- The mode is pinned explicitly in `build_positional_tracking_parameters()` (`src/zed/zed_wrapper.py`), so an SDK bump cannot silently change the tracker mode.
- The depth mode couples to install: `open_camera_probe.py` derives the depth model's TensorRT optimization at install time. A fresh box or an SDK/depth-mode bump otherwise runs a multi-minute TensorRT optimization on the first field start.
- `build_init_parameters()` and `build_positional_tracking_parameters()` (`src/zed/zed_wrapper.py`) are the single source of the service's SDK open and positional-tracking parameters.
- install-zed's camera-open probe runs the same builders inside the container. The probe enables tracking with these exact parameters, so the offline assertion exercises the real open path.
- A model that is not seeded — the depth mode's model, or the positional-tracking model — fails the install's offline assertion, not the first field start. The SDK downloads `positional_tracking_2.2.model` on demand; the box is offline, and the install seeds the positional-tracking model.
- As of SDK 5.2.3, validated offline on the box:
  - GEN_3 works offline once the install seeds the positional-tracking model (`positional_tracking_2.2.model`, loaded by GEN_2 and GEN_3 alike).
  - GEN_2's offline failure mode, "CORRUPTED SDK INSTALLATION", was purely the missing model.
  - The Stereolabs-forum-documented GEN_3 + `enable_imu_fusion` bug does not reproduce with the model present.
- The model seeding and its sha-pin coupling live in `scripts/AGENTS.md`.
- The "Enabling positional tracking" log line emits `mode=… depth_mode=… depth_stabilization=…`. The log line is the verification signal in Loki.

### Start the stack from the systemd unit, not the docker restart policy

- `/dev/video0` and `/dev/video1` must exist on the host before zed-capture's container is created; the Stereolabs SDK opens them directly.
- The nvidia container runtime (in CSV mode) injects Tegra device nodes into the container's tmpfs `/dev` at container-creation time by scanning the host for matching paths. The runtime silently skips nodes that do not yet exist on the host.
- The SDK's later `open("/dev/video0")` then returns `ENOENT` and surfaces as `ERROR_CODE::CAMERA_STREAM_FAILED_TO_START`.
- udev creates the V4L2 nodes only after the GMSL pipeline brings the sensors up (`nvargus-daemon` socket vs `sl_zedx` kernel module + udev are independent paths on independent timers). The V4L2 nodes routinely lag the docker daemon by tens of seconds to minutes.
- If any compose service runs a restart policy other than `no`, dockerd auto-starts a was-running container the moment dockerd itself starts — during daemon init, before and independent of systemd ordering. The auto-start loses the race against udev and bypasses the unit's gate entirely.
- Every compose service runs `restart: "no"`; `placeframe-zed.service` (see the unit) is the sole starter.
- Switching any service back to a boot-time auto-start policy (`unless-stopped`, `always`) reintroduces the V4L2 race.
- Removing the `down` pre-step reintroduces stale-container reuse after a power-cut (the surviving container object has frozen nvidia device injection and a node-less `/dev`).
- With `no`, nothing recovers automatically: a crashed container stays down until `systemctl restart placeframe-zed.service`. The behavior is intentional: a crash or coordinated stack exit surfaces as an outage, and the stack does not silently repair itself.
- `install-zed` deliberately bypasses the unit and runs `docker compose down + up -d` directly, so a fresh-box install can complete before the camera is attached. Routing through the unit would block on `wait_for_zed_camera` and fail the install.
- The SDK reaches the sensors through all four sockets: `argus_socket` is nvargus-daemon; `nvscsock` and `camsock` are the zed_x_daemon (GMSL) sockets; `imu_daemon.sock` is IMU_Daemon's.
- `imu_daemon.sock` is the only socket path compiled into `libsl_zed.so`. Without `imu_daemon.sock`, `Camera.open` fails with "Failed to connect to daemon socket" (ENOENT) and CAMERA MOTION SENSORS NOT DETECTED.

### Treat the box's wall clock as untrusted end-to-end

- The Jetson has no battery-backed RTC and runs offline during field operation. A cold boot starts at the 1970 epoch, and no NTP source refines the clock.
- The app stamps `started_at` in phone time. `started_at` is the authoritative `recorded_at`.
- Re-introducing any `datetime.now()` in the capture-metadata path reintroduces the 1970-capture symptom. A 1970-stamped `recorded_at` propagates through the placeframe API, S3 bucket prefixes, and reconstructor lease objects until an operator notices.
- Nothing on the box requires an accurate wall clock, so the box has no `fake-hwclock`, no clock-restore boot-ordering, and no NTP dependency — `install-zed` provisions none of them.
- Box-side Loki is configured clock-insensitive: the `schema_config` floor is the unix epoch and `reject_old_samples` is off. A 1970 boot therefore neither crashes Box-side Loki nor drops ingest.
- Re-adding a recent `schema_config` floor or `reject_old_samples` to `box.yaml` reintroduces the box-Loki-crashes-at-1970 symptom. Box ingest goes silent, and the phone-side drain returns 502 / empty.
- The drain probes the box clock from the Loki buildinfo response's `Date` header. The drain builds both the query window and the forward cursor in box time. Paging in phone time would never overlap the box's entries and would silently drain nothing the moment the clocks diverge.
- The drain restamps each retrieved entry by `phone_now − box_now` before pushing to the backend. The backend still enforces the backend's own schema floor and would reject 1970-stamped entries.
- The restamp depends on the box emitting a `Date` header on the buildinfo response. Without the `Date` header, the drain tick fails rather than pushing backend-rejected timestamps.
- Within a single boot the restamp is exact.
- Undrained logs survive a box reboot: Loki stores entries on disk in the persistent `aoa-loki` volume. Each reboot restarts the box clock at the 1970 epoch, so the next boot's entries reuse the undrained entries' box-time range. The drain restamps each retrieved entry with the current boot's `phone_now − box_now` offset, so previous-boot entries get the wrong offset. The edge case is accepted because the drain runs continuously while the phone is connected.
- Per-frame `timestamp_ms` in `rig0/frames.csv` still comes from the ZED SDK's clock and is absolute-unreliable. Downstream consumers read `timestamp_ms` only for relative ordering and pair generation.

### The capture output is the hardware seam

- What leaves the box is exactly `rig0/frames.csv` + stereo JPEG pairs + per-rig factory calibration; nothing in that contract is ZED-specific.
- Any stereo rig that satisfies three hardware requirements can replace the ZED X with zero change to the reconstructor or localizer:
  - **global shutter** — rolling shutter produces motion blur that makes captures unusable (confirmed empirically).
  - **factory-exposed stereo intrinsics + extrinsics** — no unit-zero checkerboard step.
  - **hardware-synced stereo** — soft-sync between separate cameras adds reprojection error.
- A device that breaks the contract — a device that exposes only rectified depth, or an un-synced pair — is not a direct replacement and forces reconstructor-side work.

### Keep the tar payload immutable

- Recording artifacts (`rig0/`, `frames.csv`, `manifest.json`, `*.svo2`) live in `CAPTURES_DIRECTORY / <id>/`. The artifacts are write-once after `stop_capture` finishes.
- Mutable metadata (operator-chosen name + `recorded_at`) lives outside that directory in `CAPTURES_DIRECTORY / <id>.meta.json`, so the tar payload remains immutable. The tar payload's on-disk size matches the Content-Length declared by the static-file response for every byte.

### Force `int64` in the OpenAPI schema for int32-overflowing values

- Disk free bytes exceeds int32 on modern storage; force int64 in the OpenAPI schema so generated clients (notably openapi-generator's C#) emit `long`.
- The format hint must go through Pydantic `Field(json_schema_extra=...)` — Litestar's OpenAPI generator reads the `Field(json_schema_extra=...)` path but ignores `pydantic.WithJsonSchema` markers.

## `frames.csv` schema

`placeframe_core.frames_csv` types the wire contract: the header constant, the field order, and the row format. The zed-capture writer serializes through that module (`zed.py` writes `FRAMES_CSV_HEADER` and formats rows via `format_frames_csv_row`); every placeframe-side parse goes through the same module, which rejects a header mismatch loudly at consume time. The `placeframe-core` pin is the exact PyPI prerelease version, matching every other placeframe registry pin.

The module encodes the field layout but not the field semantics:

- `timestamp_ms` comes from the ZED SDK's clock. The value is absolute-unreliable (see "Treat the box's wall clock as untrusted end-to-end"); consumers read it only for relative ordering and pair generation.
- `(tx, ty, tz)` is the SDK's `world_from_rig` translation: the camera0 center in the SDK's gravity-aligned world. Camera0 is the ref sensor with identity rig↔camera0.
- `(qx, qy, qz, qw)` is the SDK's `world_from_rig` rotation quaternion, **xyzw order, scalar last**. The SDK world frame follows the IMAGE/OpenCV convention (+Y down) — the same convention the manifest's `axis_convention` declares.
- The SfM-side `frames.txt` is a different file. The reconstructor writes `frames.txt` from bundle-adjustment output, with Hamilton **wxyz** (scalar-first) quaternion order. Do not conflate `frames.csv` and `frames.txt`.

The phone-side writer is `CaptureManager.cs` in placeframe's npm-published Unity package. That writer hardcodes the header string and does not consume the module. A format change in `placeframe_core.frames_csv` requires a matched change in `CaptureManager.cs`.

## Reading box-side logs from Loki

- Box logs reach the box-side Loki `aoa-loki` (`127.0.0.1:3100`) via OTLP to `aoa-alloy` and carry the label `service_name="zed-capture"`.
- `aoa-alloy` also scrapes every box container's stderr through docker discovery and relabels the container name (compose index stripped) into `service_name`; the scrape drops `zed-capture` because logger-conf already mirrors its stderr to OTLP, so its logs do not land twice.
- `src/logging_config.py` installs the three on-box handlers (stderr → `docker logs`, OTLP, a rotating local `/var/log/zed-capture/app.jsonl`).
- `print()` calls and native ZED SDK stderr (e.g. `NvVideo:` lines) bypass `logging` entirely; they reach `docker logs` and, through `aoa-alloy`'s docker scrape, box-Loki.
- The app drains the stream to the backend Loki via `LogDrainController` (box-time paging and restamp: see "Treat the box's wall clock as untrusted end-to-end").
- The drained stream in backend Loki is empty while the app is not draining.
- The ingestion edge and everything past the ingestion edge belong to placeframe (cross-repo): read the drained stream in placeframe's Grafana or with placeframe's `loki-query` tool, not from this repo.
- **Do not pass `--log-config` to uvicorn.** Litestar's default `LoggingConfig` (used when `logging_config` is `Empty`) calls `dictConfig` at app construction time and replaces the root logger's handlers with a single `QueueHandler`. The single `QueueHandler` provides no file output and no OTLP export. The replacement overwrites what `src/logging_config.py` set up.
- The bug surfaced as `Capturing frame` and other `src.zed.zed` log calls appearing in `docker logs` but not in `app.jsonl`. The decisive evidence was the root logger having only `[<QueueHandler (DEBUG)>]`.
- The only durable fix is to control the logging config in Python — `src/logging_config.py`, imported first by `src/__init__.py` — and pass `logging_config=None` to Litestar via `create_litestar_app`.
- `create_litestar_app`'s internal `configure_logging` call no-ops because `src/logging_config.py` already configured the service.
