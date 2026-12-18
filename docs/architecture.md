# Architecture

## Scope

The current build manages explicitly paired Windows computers on a trusted local Wi-Fi network. It provides full local remote-control capabilities (input, media/volume, file browser & transfers, live screen mirroring, app launcher & task manager, and remote PowerShell terminal) gated by explicit Windows-side capability toggles. It does not include an Internet relay, cloud account system, or public listener.

## Components

### Android application

- Kotlin and Jetpack Compose dashboard with a saved computer list.
- Google Play services QR scan; the user reviews the computer identity before requesting pairing.
- HTTPS client pins the QR-provided certificate and signs requests with device-scoped HMAC credentials.
- Device credentials are stored in AES-GCM encrypted preferences under an Android Keystore key; Android backup is disabled.
- Status refresh, lock/sleep/shutdown/restart operations, and authenticated recent activity history; shutdown/restart/sleep require phone confirmation.
- Full Remote Workspace per paired PC with 6 tabs:
  - **Input**: Touchpad (move, tap, double-tap, long-press right-click, scroll), mouse buttons, text typing, and shortcut keys.
  - **Media & Power**: Volume, mute, playback controls, display brightness, and power/Wake-on-LAN actions.
  - **Screen**: Live JPEG desktop view with tap-to-click and quick text input.
  - **Files**: Drive/directory browser, open on PC, download to Android Downloads, upload, new folder, rename, and delete.
  - **Apps & Tasks**: App launcher (built-in + Start Menu shortcuts + custom target) and Task Manager (process list & end task).
  - **Terminal**: Interactive PowerShell execution with working directory tracking.
- Wake-on-LAN sends a local directed-broadcast magic packet using adapter data from the last authenticated status response; packet delivery/wake is best-effort.
- System network service discovery resolves the `_remotepc._tcp` service and refreshes a saved computer's private address only when the advertised certificate fingerprint matches the saved pin.
- WorkManager runs a best-effort status/heartbeat check roughly every 15 minutes while the app is closed, subject to Doze, vendor battery policy, and network availability. It does not run a foreground service and does not display notifications.
- Release signing reads an owner-supplied `keystore.properties`; the repository contains no signing key. Credential rotation is performed by revoking a phone and scanning a new pairing QR.

### Windows agent

- .NET 10 Windows Forms app launched explicitly in the interactive user session.
- Current implementation: local status, confirmed local operations, explicitly enabled private-IPv4 Kestrel HTTPS endpoint, temporary QR pairing, laptop-side approval, DPAPI-protected device and certificate material, revocation, bounded local audit records with authenticated history retrieval, opt-in per-user startup, and tray behavior.
- Explicit per-capability toggles (`Input`, `Media`, `Files`, `Screen`, `AppsAndProcesses`, `Terminal`) persisted locally and editable in the Windows UI; disabled capabilities return `403 Forbidden` even for paired phones.
- Server applies request-size bounds (16 KiB standard, 25 MiB for file uploads), per-IP rate limits plus per-device limits (30/min on control routes, 1200/min on interactive routes), accepts typed allowlisted power actions, and deduplicates identical command retries durably across process restarts.
- Command idempotency records reserve the request before execution and are DPAPI-protected. If the process stops between reservation and completion, the retry is reported as interrupted and the action is not repeated (at-most-once semantics).
- Advertises `_remotepc._tcp.local` over mDNS with the certificate fingerprint and computer name so Android can rediscover a changed private address. mDNS is unauthenticated and advisory; certificate pinning and HMAC authentication still gate every request.
- Certificate rotation generates a new self-signed TLS identity and revokes every paired phone, because each phone pins the old certificate. A per-phone "Re-pair" action revokes one credential and creates a fresh pairing QR.
- A PowerShell per-user installer/uninstaller is provided, along with `windows/publish.ps1` for self-contained publish and optional Authenticode signing. The app remains an interactive user-session agent, not a Windows service. There is no public/relay access.

## Trust and request flow

1. The Windows user explicitly enables the server on a selected RFC1918 private IPv4 interface. No firewall rule is added automatically.
2. The Windows UI displays a five-minute QR with the local IP, port, self-signed TLS certificate fingerprint, and one-use random pairing token.
3. Android validates the payload and displays the computer name/address for user review. It submits a generated device key over TLS pinned to the QR certificate.
4. The Windows user explicitly approves or rejects the phone. On approval, the key is protected with current-user DPAPI; Android stores its copy in Keystore-backed encrypted storage.
5. Each status/command request includes a timestamp, unique request ID, body digest, and HMAC-SHA256 signature. The agent enforces timestamp bounds, replay protection, size limits, IP rate limits, and an allowlisted action before dispatch.
6. Server-side revocation is performed from the Windows UI. Removing only on Android deletes the phone's local copy but does not revoke the server credential.
7. Responses distinguish acceptance from completion. A successful shutdown/restart request is not reported as completed.

## Windows API boundary

The agent exposes typed operations, not a generic command runner. Windows API calls are isolated behind an action service. Android confirms sleep/shutdown/restart; the Windows API rejects arbitrary action names and requires explicit confirmation metadata for shutdown/restart. Wake-on-LAN sends only a bounded magic packet to a private subnet broadcast and cannot guarantee wake capability.

## Operational safeguards

- Remote access is disabled until the Windows user enables it.
- Every new phone requires explicit laptop-side approval; users can pause access and revoke paired phones.
- The listener binds to a private IPv4 address, does not create firewall rules, and does not use UPnP.
- TLS uses QR-provided certificate pinning, with a five-minute one-use pairing flow.
- HMAC signatures, timestamp checks, replay protection, per-IP and per-device rate limits, and bounded request sizes protect status and command routes.
- mDNS advertises only the computer name, port, and certificate fingerprint. It is unauthenticated; a spoofed advertisement cannot pass certificate pinning or request authentication, but it can cause a failed connection attempt.
- Credentials and pairing secrets are not written to audit logs.
- Durable command idempotency is DPAPI-protected and fail-closed when unreadable.
- Power operations distinguish request acceptance from completion.

## Remaining work

1. Validate QR pairing, mDNS rediscovery, background checks, power actions, and Wake-on-LAN on supported physical Android and Windows 10/11 devices and real access points.
2. Supply owner-controlled Android release keys and Authenticode certificates; test the signed artifacts. The repository only contains the signing workflow.
3. Complete an independent threat review and operational hardening review before making any production-ready claim.

Remote relay is intentionally out of scope until the local release is tested and separately threat-modeled. It requires explicit opt-in and must never expose an unsecured Windows listener.

See [the security and threat review](security.md) for residual risks and the deployment checklist.
