# Local control protocol

This document describes the local API implemented by the Windows agent and Android client. It is a same-network control channel; there is no remote relay or public Internet listener.

## Listener and pairing

- The Windows user must explicitly enable access. The listener binds to the selected RFC1918 private IPv4 address on TCP port `47821`; it does not create firewall rules, use UPnP, or listen on public interfaces. Pause stops the listener.
- The agent presents a self-signed TLS certificate. Its SHA-256 fingerprint is included in the QR payload, and Android pins that exact certificate while retaining hostname/IP verification.
- The QR includes protocol version, computer name, private IPv4 address, port, certificate fingerprint, a cryptographically random 256-bit pairing token, and expiry. It expires after five minutes and the token is consumed by one valid pairing request.
- Android displays the computer identity before sending the request. Windows displays the phone name and ID and requires explicit approval. The phone polls a random, unguessable approval ID to learn the result.
- Android protects its device list with AES-GCM under an Android Keystore key. Windows protects paired-device records and the PFX with current-user DPAPI. Windows revocation deletes the server-side credential.
- The listener's global rate limit is 1500 requests/minute per remote IP. Control routes (`/v1/status`, `/v1/activity`, `/v1/commands`) have a 30 requests/minute per-device limit, while interactive routes (`/v1/input`, `/v1/media`, `/v1/screen`, `/v1/files/*`, `/v1/apps/*`, `/v1/processes/*`, `/v1/terminal/exec`) have a 1200 requests/minute per-device limit keyed by the signed device ID. Pair creation is limited to 4 requests/5 minutes per remote IP. Standard JSON request bodies are capped at 16 KiB, and `/v1/files/upload` is capped at 25 MiB.
- While local control is enabled, the agent advertises `_remotepc._tcp.local` over mDNS with a TXT record containing `cert` (the SHA-256 TLS fingerprint), `name`, and `v=1`. Android resolves this service and updates a saved computer's private address only when the certificate fingerprint matches the saved pin. mDNS is advisory and unauthenticated; the pinned TLS certificate and HMAC still authenticate every request.

Routes:

| Method | Path | Purpose |
|---|---|---|
| POST | `/v1/pair/request` | Submit a temporary-token pairing request |
| GET | `/v1/pair/result/{approvalId}` | Poll for laptop approval |
| POST | `/v1/status` | Return computer name, Windows version, battery level, networks, capabilities, and capture time |
| POST | `/v1/activity` | Return up to 50 recent audit records for an authenticated paired device |
| POST | `/v1/commands` | Run an allowlisted local power operation |
| POST | `/v1/input` | Simulate mouse movement/clicks/scroll or keyboard keys/text (`Input` toggle) |
| POST | `/v1/media` | Volume, mute, media playback, and brightness controls (`Media` toggle) |
| POST | `/v1/screen` | Capture JPEG desktop frame (`Screen` toggle) |
| POST | `/v1/files/list` | List drives or directory entries (`Files` toggle) |
| POST | `/v1/files/open` | Open a file or folder on the Windows desktop (`Files` toggle) |
| POST | `/v1/files/download` | Download a file up to 25 MiB (`Files` toggle) |
| POST | `/v1/files/upload` | Upload a file up to 25 MiB to `?dir=...&name=...` (`Files` toggle) |
| POST | `/v1/files/mkdir` | Create a directory (`Files` toggle) |
| POST | `/v1/files/rename` | Rename a file or directory (`Files` toggle) |
| POST | `/v1/files/delete` | Delete a file or directory (`Files` toggle) |
| POST | `/v1/apps/list` | List built-in and Start Menu app shortcuts (`AppsAndProcesses` toggle) |
| POST | `/v1/apps/launch` | Launch an app, file, or URL (`AppsAndProcesses` toggle) |
| POST | `/v1/processes/list` | List running processes (`AppsAndProcesses` toggle) |
| POST | `/v1/processes/kill` | Terminate a process by PID (`AppsAndProcesses` toggle) |
| POST | `/v1/terminal/exec` | Execute a PowerShell command with 15s timeout & 64 KiB output cap (`Terminal` toggle) |

Commands are `LOCK_PC`, `SLEEP_PC`, `SHUTDOWN_PC`, and `RESTART_PC`. The agent rejects any other value. Shutdown/restart additionally require the client to confirm the operation. Wake-on-LAN is a directed-broadcast UDP magic packet from Android, based on the MAC/broadcast pair returned by the last authenticated status response; it does not use a Windows API route or prove the machine woke. Responses distinguish request acceptance from completion; acceptance does not prove that the machine has finished shutting down or restarting.

## Authenticated request format

The agent accepts a status/command request only for a currently paired device over the pinned TLS connection. Each request includes the device ID, Unix timestamp in seconds, a new GUID request ID in 32-character `N` format, SHA-256 body digest, and HMAC-SHA256 signature. Values are sent in `X-RPC-Device-Id`, `X-RPC-Timestamp`, `X-RPC-Request-Id`, `X-RPC-Body-Sha256`, and `X-RPC-Signature` headers.

The signature is the uppercase hexadecimal HMAC-SHA256 over this UTF-8 canonical string:

```text
UPPERCASE_METHOD
PATH_AND_QUERY
UNIX_TIMESTAMP_SECONDS
REQUEST_ID
UPPERCASE_SHA256_BODY_HEX
```

The HMAC key must contain at least 256 bits. Timestamps outside a two-minute clock-skew window are rejected. Request IDs are replay-protected through the timestamp's validity window. Status/activity requests reject every replay. A command retry is accepted only when it uses the same device, request ID, method, path, and body; its cached result is returned without re-executing the action. Command idempotency records are persisted with current-user DPAPI and survive an agent restart. A request is reserved before execution; if the process stops between reservation and completion, a retry receives an interrupted-request failure and the action is not repeated. The cache is bounded and retains results for four minutes. Both replay and command caches fail closed at capacity rather than evicting live entries, and the command cache also fails closed when its persisted state cannot be read or written.

The signed body digest binds the signature to the exact request bytes. The implemented HTTP layer caps request bodies at 16 KiB, pins the peer certificate on Android, applies IP-based rate limits, and rejects unknown commands before dispatch.

## Implementation status

Implemented and tested in code: canonical signing, fixed-time signature and digest comparisons, timestamp validation, device-ID binding, bounded replay tracking, identical command retry authentication, durable in-process/across-restart command deduplication, temporary pairing/approval, DPAPI-protected Windows persistence, authenticated status/activity APIs, per-IP and per-device rate limiting, mDNS advertisement, certificate rotation, per-phone re-pairing, and local HTTPS integration. The audit log rotates after reaching its configured limit. Android unit tests verify the HMAC test vector and mDNS identity matching.

Not yet validated end to end: physical Android-to-Windows pairing, mDNS across consumer access points with client isolation/multicast filtering, background WorkManager execution under vendor battery policies, real shutdown/sleep/Wake-on-LAN behavior, and signed release artifacts using owner keys. There is no remote relay, push notification, foreground service, or general-purpose remote shell. Wake-on-LAN packet generation is implemented but has not been validated against supported laptop hardware.
