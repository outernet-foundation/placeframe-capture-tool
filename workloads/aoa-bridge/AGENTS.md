# AOA Bridge

- USB-host bridge that handshakes a connected Android phone into accessory mode and pipes the accessory bulk-endpoint bytes to the aoa-gateway at `127.0.0.1:9000`.
- The bridge's upstream is the gateway, not zed-capture.
- The gateway terminates h2c and proxies to zed-capture's uvicorn on `127.0.0.1:9001` (`workloads/aoa-gateway/Caddyfile`).
- The phone app speaks HTTP/2 cleartext (h2c, prior-knowledge) directly into the accessory FD. No IP layer exists between phone and bridge.
- The bridge never inspects framing. The bridge is a transparent byte pipe.

## AOA protocol quirks

- AOA protocol documentation: https://source.android.com/docs/core/interaction/accessories/aoa
- `GET_PROTOCOL` (vendor request 51): return value ≥1 means the device supports AOA.
- `SEND_STRING` (request 52) identification strings must match the phone-side `accessory_filter.xml` exactly — manufacturer `Placeframe`, model `ZED-Box`, version `1` (`apps/CaptureTool/Assets/Plugins/Android/placeframe-android.androidlib/res/xml/accessory_filter.xml`). A mismatch means no app dispatch.
- `START` (request 53): the phone re-enumerates with Google's accessory vid/pid `0x18d1`/`0x2d00`+.
- Slow phones (Pixels in low-power) can take >3 s to re-enumerate — the bridge's post-handshake lookup is a bounded retry, not a fixed sleep.
- On unplug, the USB read fails, the upstream socket closes, and the loop returns to polling for new accessories.
- Phone-side counterpart: `AoaAccessoryClient.java` opens the `UsbAccessory` via `UsbManager.openAccessory()` — home doc is `apps/CaptureTool/AGENTS.md`.
- The phone's OkHttp speaks H2 prior-knowledge against the accessory FD via a custom `SocketFactory`.

## Host-side USB handling

- No explicit `setConfiguration()` — the kernel configures the device at enumeration, and an extra `SET_CONFIGURATION` fails with EIO on the accessory+ADB variants (pid `0x2d01` / `0x2d05`).
- The USB port reset at pipe teardown invalidates the phone-side accessory FD. Without the reset, OkHttp's pooled h2c session survives an upstream TCP teardown and desyncs with the next upstream connection, causing a protocol-error feedback loop.

## App dispatch

- Android matches the AOA handshake strings against every installed app's `accessory_filter.xml` and launches the unique match via `USB_ACCESSORY_ATTACHED`.
- Intent-launch carries implicit USB permission for the accessory in the intent.
- Manually opening the app with an accessory already attached uses the explicit-permission path — `UsbManager.requestPermission` with a `PendingIntent`, one-time system dialog.

## Debugging gotchas

- **Do not unbind/rebind the `tegra-xusb` driver.** `echo 3610000.usb | sudo tee /sys/bus/platform/drivers/tegra-xusb/unbind` (and its rebind) crashes the xHCI controller with `Falcon state: 0xffffffff, failed to load firmware: -5`. Recovery requires a physical reboot of the box. Use `journalctl -k` + a physical cable reseat to observe enumeration events instead.
- **Ignore FUSB301 / `usb-role-switch` / OTG diagnostics on the box.** FUSB301 probe failures and `usb2-0-role-switch role=none` log lines come from the micro-USB-B OTG port (the deploy gadget link), not the phone's port. These diagnostics are irrelevant to this pipeline.
- The phone is wired into the box's USB-A 3.0 port, which is always-host (no role switching).
- **Kernel traces over SSH: non-sudo `journalctl -k` works.** Run `ssh user@192.168.55.1 'journalctl -kf -n 0 --since now' | grep -iE "usb|xhci|hub |port|connect|enum|tegra"` (or pipe through the Monitor tool) to stream plug events live.
- `sudo journalctl` over SSH needs a TTY/password and fails silently inside non-interactive commands.
- **Handshake cycles every ~20 s when something is wrong.** Sampling `lsusb` once can fall within the disconnected window of the cycle. The sample then looks like "phone isn't enumerating" when the phone is enumerating. Use the streaming `journalctl` command above instead.
- **Gateway Caddyfile: keep `protocols h1 h2c` — never reduce it to h2c-only.** As of the caddy release behind `AOA_GATEWAY_IMAGE`, a h2c-only listener fails provision ("cannot enable HTTP/2 or H2C without enabling HTTP/1.1") and caddy exits 1. With the gateway's `restart: "no"`, caddy stays dead. The phone then sees 60 s AOA silences forever.
- Caddy implements h2c as a wrapper over its h1 listener, so h1 is the enabler, not a fallback.
- The phone's OkHttp is H2_PRIOR_KNOWLEDGE-only.
- h2 stream multiplexing is load-bearing over the single accessory FD.
