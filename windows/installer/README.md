# Windows install and uninstall

The installer scripts install a self-contained, per-user Windows build. They do not require administrator rights and do not create firewall rules or enable startup automatically.

## Install

From the repository root, publish the agent:

```powershell
dotnet publish .\windows\RemotePc.Agent\RemotePc.Agent.csproj -c Release -r win-x64 --self-contained true
```

Or use the helper, which can also Authenticode-sign the published files with an owner-controlled certificate:

```powershell
.\windows\publish.ps1
.\windows\publish.ps1 -CertificateThumbprint <thumbprint>
```

Then run the installer:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\windows\installer\install.ps1
```

The app is installed under `%LOCALAPPDATA%\Programs\RemotePcControl` and a Start Menu shortcut is created. The installer refuses a drive root, an unexpected install folder name, overlapping source/destination paths, or a destination junction. Launch the app, then use the in-app checkbox to opt into starting minimized at sign-in. Local control remains disabled until separately enabled in the app.

## Uninstall

Close the agent, then run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\RemotePcControl\uninstall.ps1"
```

The uninstall script removes the app, its Start Menu shortcut, and its per-user startup entry. By default, it keeps `%LOCALAPPDATA%\RemotePcControl` so a reinstall can reuse the DPAPI-protected certificate and pairing database. Run `uninstall.ps1 -RemoveUserData` to remove those credentials and the server certificate as well; paired phones should be revoked before removing user data. The optional `-Force` parameter skips the interactive confirmation and is intended for scripted administration.

These scripts are unsigned. Sign the published agent with an owner-controlled Authenticode certificate before distribution; the scripts themselves can also be Authenticode-signed with `Set-AuthenticodeSignature`. Use them only from a trusted copy of the project and publish source. No signed MSI/MSIX installer is currently provided.
