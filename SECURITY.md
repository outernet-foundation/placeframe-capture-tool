# Security policy

## Reporting a vulnerability

Report vulnerabilities through GitHub private vulnerability reporting on this repository. Open the Security tab and choose "Report a vulnerability". Never open a public issue for a suspected vulnerability.

## Scope

In scope:

- Vulnerabilities in the phone app.
- Vulnerabilities in the box workloads.
- Vulnerabilities in their published artifacts.

Out of scope — paired-version policy, not vulnerabilities:

- Shared phone↔box contracts ship the phone app and the box together as a matched pair. A mismatch between phone and box versions is unsupported, not a vulnerability.

## Supported versions

The prerelease channel is the real channel. Only the newest prerelease APK is supported, matched to the server prerelease set per the [compatibility matrix](https://outernet-foundation.github.io/placeframe-docs/Platform/compatibility/).

| Version | Supported |
|---|---|
| Newest prerelease APK | Yes |
| Any earlier APK build | No |
