# Android application

The Android Studio project is in `android/`. It uses Kotlin, Jetpack Compose, Android Keystore-backed AES-GCM credential storage, QR pairing through Google Play services, and certificate-pinned HTTPS.

## Build and test

Install Android Studio or the Android command-line SDK, JDK 17 or newer, and accept the Android SDK licenses. From PowerShell:

```powershell
.\gradlew.bat testDebugUnitTest assembleDebug
```

The installable development APK is written to:

```text
app\build\outputs\apk\debug\app-debug.apk
```

It is a debug-signed APK, not a Play Store/release-signed artifact. Release signing must use a private key supplied by the owner and kept outside source control.

## Release signing

The default APK is debug-signed and is not suitable for distribution. To build a release-signed APK, create an owner-controlled keystore outside source control and add `android/keystore.properties` (ignored by git):

```properties
storeFile=C:/secure/remote-pc-release.jks
storePassword=...
keyAlias=remote-pc
keyPassword=...
```

Then run:

```powershell
.\gradlew.bat assembleRelease
```

The signed APK is written to `app\build\outputs\apk\release\`. Without `keystore.properties`, `assembleRelease` produces an unsigned artifact. Never commit the keystore or its passwords.

## Pair and connect

1. Start the Windows app and explicitly enable local control on the trusted Wi-Fi address.
2. Create a temporary pairing QR on Windows.
3. On Android, choose **Add computer with QR code**, check the displayed computer name/address, and request pairing.
4. Approve the phone in the Windows prompt.
5. Use **Refresh** to retrieve current status. Power actions use the paired device credential; shutdown, restart, and sleep require an Android confirmation.
6. Tap **Activity** on a computer card to load its latest authenticated audit records.
7. Use **Rename** to set a phone-local label for a saved computer; **Remove** deletes its saved credential from this phone but does not revoke the server-side pairing.
8. If the laptop's private address changes, the app resolves the Windows mDNS advertisement and updates the saved address only when the advertised certificate fingerprint matches the saved pin. You can also refresh via the stored address at any time.

The QR scanner uses Google Play services. This flow requires an Android device with compatible Play services; the available local emulator image does not include Google Play Store and therefore cannot validate scanning.

## Security and current limits

- The app accepts QR payloads only for RFC1918 private IPv4 addresses on the fixed local-agent port.
- TLS uses the SHA-256 certificate pin shown in the QR; cleartext transport and redirects are disabled.
- Paired device credentials are encrypted with an AES-GCM key held in Android Keystore. Android backup is disabled.
- Removing a computer from Android deletes the phone's local credential only. Revoke that phone in the Windows app to invalidate its server-side credential.
- Recent activity is fetched from the Windows agent over the same authenticated, certificate-pinned channel. It contains operation/outcome metadata only, not credentials.
- A transient network failure during a power command is retried once with the same request ID; the Windows agent returns the persisted result instead of executing the same command twice, including after an agent restart.
- Status refresh automatically retries every 30 seconds while the dashboard is open.
- WorkManager runs a best-effort background check about every 15 minutes when the app is closed, constrained to a connected network. Android Doze and vendor battery optimization can delay it, and it does not show notifications. The dashboard displays the last background-check time and online count when reopened.
- mDNS discovery is unauthenticated and can be blocked by access-point client isolation, multicast filtering, or firewall policy. A spoofed service cannot substitute a different certificate; the pinned TLS handshake fails instead.
- Wake-on-LAN sends a directed-broadcast magic packet using the Windows adapter information from the last successful status refresh. Packet transmission is not proof the laptop woke; Wi-Fi hardware, BIOS/UEFI, adapter, power, and router settings must support it.
- There is no Internet relay, account service, foreground service, push notification, or release signing key in the repository.
