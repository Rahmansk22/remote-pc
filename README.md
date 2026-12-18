# Remote PC Control

Android and Windows applications for managing computers on a trusted local Wi-Fi network. The first release is local-network-only; Internet relay, account services, and public port exposure are out of scope.

## Project status

The local-only vertical slice is implemented: the Windows app can explicitly enable a private-LAN HTTPS endpoint, display a short-lived pairing QR, ask the laptop user to approve a phone, protect credentials with DPAPI, and authenticate status/power/activity requests. The Android Compose app can scan the QR, store its credential in Android Keystore-backed encrypted storage, refresh status, send confirmed power requests, view recent activity, rename/remove saved computers, and attempt Wake-on-LAN when adapter information is available. It refreshes computer status while the dashboard is open and uses WorkManager for best-effort periodic checks while the app is closed. Per-user PowerShell install/uninstall scripts and opt-in startup-at-sign-in are also available.

The Windows agent now advertises a `_remotepc._tcp` mDNS service, and Android uses system network service discovery to refresh a saved computer's private address by certificate fingerprint. Command idempotency is persisted with current-user DPAPI across agent restarts, per-device rate limits supplement the per-IP limits, and both certificate rotation and per-phone credential rotation are available from the Windows UI. Android release signing is configured through an owner-supplied `keystore.properties`, and `windows/publish.ps1` can optionally Authenticode-sign a published build.

This is **not yet production-ready**. Physical phone-to-laptop pairing, shutdown/sleep/Wake-on-LAN behavior, and mDNS across real access points have not been validated on supported hardware. The APK is still normally debug-signed unless the owner supplies a release key; the Windows installer remains unsigned unless the owner signs the published files. Remote relay, external security review, and signed MSI/MSIX packaging remain out of scope. See [the security and threat review](docs/security.md) and the platform guides for the verified scope and limitations.

## Repository layout

```text
android/
  app/
    src/main/                 Android app source, resources, and manifest
    src/test/                 Local unit tests
    src/androidTest/          Device and UI tests
  gradle/                     Gradle wrapper configuration
  gradlew.bat                 Reproducible Gradle entry point
windows/
  RemotePc.Agent/             User-session agent and local API
  RemotePc.Agent.Tests/       Windows agent tests
  installer/                  Per-user PowerShell install and uninstall scripts
  publish.ps1                 Publish and optional Authenticode signing helper
docs/
  architecture.md             Component boundaries, data flow, and safeguards
  security.md                 Threat review, residual risks, and hardening checklist
  local-protocol.md           LAN API contract
```

See [Android build and usage](android/README.md), [Windows build and usage](windows/README.md), [the local protocol](docs/local-protocol.md), and [the security review](docs/security.md).

## Build status

Windows tests: `dotnet test .\windows\RemotePc.Control.sln` (36 passed on this machine).

Android tests and debug APK: `.\android\gradlew.bat -p .\android testDebugUnitTest assembleDebug` (5 unit tests passed on this machine). The emulator smoke test installed and launched the APK without a crash. APK location: `android\app\build\outputs\apk\debug\app-debug.apk`.
