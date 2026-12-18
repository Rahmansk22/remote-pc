# Security and threat review

This is a local-network-only control channel. It is not production-ready, and this document is an engineering threat review rather than an independent audit. The intent is to state the trust boundaries, implemented controls, and residual risks so deployment decisions are explicit.

## Assets

- Windows TLS private key and self-signed certificate (DPAPI, current user).
- Paired-device HMAC keys (DPAPI on Windows, Android Keystore-backed AES-GCM on the phone).
- Temporary pairing token and approval ID (memory only).
- The ability to lock, sleep, shut down, or restart the Windows user session.
- Audit metadata (operation and outcome, no credential material).

## Trust boundaries

1. **Phone → laptop LAN.** The channel is HTTPS with a pinned self-signed certificate on TCP 47821. Android validates the certificate fingerprint from the QR and refuses cleartext or redirects.
2. **Laptop user → agent UI.** Pairing requires explicit approval in the interactive session. Remote access is disabled until the user enables it and binds a selected RFC1918 private IPv4 address.
3. **Agent → Windows APIs.** Power actions remain allowlisted. High-privilege capabilities (input simulation, media/brightness, file browser/transfers, screen capture, app/process management, and PowerShell terminal) are **disabled by default** and gated by explicit per-capability toggles in the Windows UI. Disabled capabilities return `403 Forbidden` even to paired devices.
4. **mDNS → saved address refresh.** mDNS is unauthenticated. It is used only to refresh a saved private address when the advertised certificate fingerprint matches the saved pin; the pinned TLS handshake and HMAC still decide trust.
5. **Android background worker → stored credentials.** WorkManager uses the same Keystore-backed credential store and certificate-pinned client as the foreground app. Background metadata contains only timing and online/offline state.

## Implemented controls

| Area | Control |
|---|---|
| Listener scope | Private IPv4 or loopback only; user-selected address; no automatic firewall rule, UPnP, or public bind |
| TLS | Self-signed certificate pinned by SHA-256 fingerprint; hostname/IP SAN retained; redirects and cleartext disabled |
| Pairing | Five-minute one-use random token; QR identity review; explicit laptop approval; random unguessable approval ID |
| Request auth | HMAC-SHA256 over method, path, timestamp, request ID, and body digest; 256-bit keys; two-minute clock skew |
| Replay | Timestamp-window replay tracking; identical command retries only; bounded, fail-closed caches |
| Idempotency | DPAPI-protected command reservation and result records; survives restart; at-most-once on interrupted execution |
| Rate limits | 60 requests/minute per IP globally; 30 requests/minute per authenticated device; 4 pair requests/5 minutes per IP |
| Body limits | 16 KiB request and response bounds; Kestrel limit plus explicit streaming checks |
| Credential storage | Windows DPAPI current-user; Android AES-GCM under Android Keystore; Android backup disabled |
| Rotation | TLS certificate renewal revokes all phones; per-phone re-pair revokes one credential and issues a new QR |
| Audit | Bounded rotating log; operation/outcome only; no keys, tokens, or signed bodies |
| Discovery | mDNS advertises name, port, and certificate fingerprint only; no pairing token or secret |

## Residual risks

- **Physical validation is incomplete.** Pairing, mDNS, background checks, power operations, and Wake-on-LAN have not been exercised on a representative set of phones, laptops, and access points.
- **mDNS is spoofable and blockable.** A hostile LAN peer can advertise a conflicting service or suppress discovery. Certificate pinning causes a mismatch to fail rather than connect insecurely, but discovery denial-of-service remains possible.
- **Access-point isolation and multicast filtering** can make discovery fail. The app falls back to the last saved address; the user may need to re-pair after an address change.
- **Background checks are best-effort.** Doze, vendor battery managers, and network policy can delay or skip WorkManager runs. The app does not use a foreground service or push notifications.
- **No client certificate / hardware-backed attestation.** Android uses a software HMAC key protected by Keystore, not a hardware-backed key with attestation. A rooted or fully compromised phone can extract usable credentials.
- **Windows account compromise.** DPAPI protects material at rest against other users, but code running as the same interactive user can read it. There is no separate service account or TPM-bound key.
- **Five-year self-signed certificate.** There is no automated expiry warning beyond the certificate details in the UI; rotation is manual and revokes all phones.
- **Rate-limit state is in memory.** Limits reset when the agent restarts. Global and per-device limits still bound sustained abuse, but a restart clears the current window.
- **Audit log is local and tamperable** by the same user account. It is not a remote append-only audit system.
- **Unsigned distribution by default.** The repository contains release-signing configuration but no keys. Debug APKs and unsigned scripts must not be treated as trusted production artifacts.
- **Power operations are destructive by design.** Shutdown/restart require explicit confirmation and report acceptance, not completion. An authorized phone can still intentionally power off the laptop.
- **No remote relay review.** Internet relay is out of scope and must not be added by exposing the local listener directly.

## Rotation and incident response

1. **Lost or stolen phone:** revoke the phone in the Windows UI immediately. If the laptop certificate may also be exposed, renew the TLS certificate and re-pair every remaining phone.
2. **Suspected device key compromise:** use **Re-pair** for that phone, remove the old entry on Android, and scan the new QR. Check activity history for unexpected operations.
3. **Suspected TLS key compromise:** use **Renew TLS certificate**, then remove and re-pair all phones. Treat the old fingerprint as untrusted.
4. **Lost Android phone with no server access:** the server-side credential still exists until revoked from Windows. Revocation is authoritative; deleting the Android app alone is not.
5. **Suspicious LAN activity:** pause local control, inspect the activity log, rotate credentials, and review router isolation/multicast policy before re-enabling.

## Deployment checklist

- [ ] Use a trusted private Wi-Fi network; do not enable the listener on guest, public, or untrusted networks.
- [ ] Allow the app through Windows Defender Firewall only on the private profile, only if the network requires it.
- [ ] Pair only while the laptop user can see and approve the prompt.
- [ ] Keep the laptop and phone OS and app builds current.
- [ ] Test shutdown/restart/sleep and Wake-on-LAN on the actual hardware before relying on them.
- [ ] Verify mDNS discovery after a DHCP address change; if blocked, document the manual re-pair procedure.
- [ ] Sign Android and Windows artifacts with owner-controlled keys before distribution.
- [ ] Revoke phones before retiring or resetting a device.
- [ ] Re-run this threat review before adding relay, file transfer, screen capture, or a Windows service.

## Production-readiness statement

The current build is a hardened local prototype. Do not describe it as production-ready until physical-device testing, signed distribution, access-point/mDNS validation, and an independent security review are complete.
