# Windows agent

## Projects

- `RemotePc.Agent`: .NET 10 per-user Windows Forms application with local status reporting, confirmed power controls, private-LAN HTTPS listener, QR pairing/approval, DPAPI-protected credentials, request authentication, revocation, authenticated activity history, opt-in startup, and tray behavior.
- `RemotePc.Agent.Tests`: unit and local HTTPS integration tests.
- `installer`: per-user PowerShell installation and uninstallation scripts. See [installer guide](installer/README.md).

## Build and test

On Windows with the .NET 10 SDK installed:

```powershell
dotnet build .\RemotePc.Control.sln
dotnet test .\RemotePc.Control.sln
dotnet run --project .\RemotePc.Agent\RemotePc.Agent.csproj
```

When first enabling local control, the app asks for consent and binds only to the selected private IPv4 address on port `47821`. It does not add a firewall rule. If Windows Defender Firewall prompts, allow the app only on a trusted private network. To pair, generate a QR from the Windows app, request pairing on Android, and approve the named phone in the Windows prompt.

Power operations use a strict allowlist; arbitrary commands and executable paths are not accepted. Recent audit activity can be viewed in the Windows app and queried by paired Android devices. The app does not run as a service. Startup is an explicit opt-in and launches the agent minimized to the tray; it does not enable local network access. While local control is enabled, the agent advertises `_remotepc._tcp.local` over mDNS so Android can update a saved private address after DHCP changes it. The advertisement contains only the computer name, port, and TLS certificate fingerprint. Remote Internet access is not implemented. Wake-on-LAN is sent by Android.

Command retries are deduplicated with DPAPI-protected records that survive an agent restart. The cache reserves a request before execution and fails closed if its durable state is unreadable or unwritable.

## Certificate and credential rotation

- **Renew TLS certificate** generates a new self-signed identity, revokes every paired phone, and requires each phone to be removed from Android and paired again with a new QR. Use it if the certificate is compromised, the laptop's network identity changed in a way the certificate cannot cover, or the certificate is near expiry.
- **Re-pair** next to a specific phone revokes that phone's credential and immediately creates a new pairing QR. Remove the old computer entry on Android before scanning.
- Revoking a phone in the Windows app is immediate for new requests. Android removal alone does not revoke the server-side credential.

Published binaries can be generated with:

```powershell
dotnet publish .\RemotePc.Agent\RemotePc.Agent.csproj -c Release -r win-x64 --self-contained true
```

or, from the repository root:

```powershell
.\windows\publish.ps1
```

To Authenticode-sign the published executable and primary assembly, pass an owner-controlled certificate thumbprint:

```powershell
.\windows\publish.ps1 -CertificateThumbprint <thumbprint>
```

The signing script requires `signtool.exe` from the Windows SDK. The repository contains no signing certificate. The PowerShell installer is unsigned and no MSI/MSIX package is provided.
