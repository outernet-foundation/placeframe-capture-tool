# Placeframe Capture Tool

The capture tool for [Placeframe](https://github.com/outernet-foundation/placeframe) is a Unity Android app for capturing and submitting map data to a Placeframe backend, and for validating reconstructed localization maps by localizing against them.

## Getting the App

Download the APK from the [releases list](https://github.com/outernet-foundation/placeframe-capture-tool/releases). Use the full list rather than GitHub's latest view. The latest view excludes prereleases, and until a stable line is cut the prerelease channel is the real channel, so the latest view points at builds the channel has moved past.

You will need an ARCore-compatible Android phone and a Placeframe backend deployment to point the app at (see the [Deployment section of the docs](https://outernet-foundation.github.io/placeframe-docs/Deployment/)).

## Using It

With the app, you capture your environment, submit the capture for localization map reconstruction, then validate the finished map by localizing against it. The step-by-step walkthrough (logging in, capturing, submitting, and watching the point cloud track) lives in the [Capture section of the docs](https://outernet-foundation.github.io/placeframe-docs/Capture/capture-tool/), not here.

## Building from Source

Requirements:

- [uv](https://docs.astral.sh/uv/getting-started/installation/)
- Unity 6000.0.66f1, with Android build support
- An Android phone attached to your machine via `adb`

To build the APK and install it on the attached phone, run from the repo root:

```
uv run install --build --project CaptureTool
```

For a build-only sanity check:

```
uv run build-unity --project CaptureTool --platform AndroidMobile
```

## Acknowledgements

Built in association with [The Outernet](https://outernet.nyc) and made possible by a generous donation from The Robert Halper Foundation.

Powered by [epjecha](https://github.com/epjecha)'s awesome [Stateful](https://github.com/epjecha/StatefulUnity), [ObserveThing](https://github.com/outernet-foundation/ObserveThing), and [Nessle](https://github.com/outernet-foundation/Nessle) Unity packages, which provide reactive state management and declarative UI in Unity.
