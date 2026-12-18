param(
    [switch]$RemoveUserData,
    [switch]$Force,
    [string]$StartMenuBaseDirectory = (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs')
)

$ErrorActionPreference = 'Stop'
$installPath = [System.IO.Path]::GetFullPath($PSScriptRoot)
if (-not [System.IO.Path]::GetFileName($installPath).Equals(
    'RemotePcControl',
    [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to uninstall from an unexpected directory: $installPath"
}

$agentExecutable = Join-Path $installPath 'RemotePc.Agent.exe'
if (-not (Test-Path -LiteralPath $agentExecutable -PathType Leaf)) {
    throw "The agent executable was not found in '$installPath'."
}
$runningAgent = Get-Process -Name 'RemotePc.Agent' -ErrorAction SilentlyContinue |
    Where-Object {
        try {
            $_.Path -and [System.IO.Path]::GetFullPath($_.Path).Equals(
                $agentExecutable,
                [System.StringComparison]::OrdinalIgnoreCase)
        }
        catch [System.ComponentModel.Win32Exception] {
            $false
        }
        catch [System.InvalidOperationException] {
            $false
        }
    } |
    Select-Object -First 1
if ($runningAgent) {
    throw 'Close Remote PC Control before uninstalling it.'
}

$confirmation = 'yes'
if (-not $Force) {
    $confirmation = (Read-Host "Remove the application from '$installPath'? (y/N)")
    if ($null -eq $confirmation) {
        Write-Output 'Uninstall cancelled.'
        exit 0
    }

    $confirmation = $confirmation.Trim().ToLowerInvariant()
}

if ($confirmation -notin @('y', 'yes')) {
    Write-Output 'Uninstall cancelled.'
    exit 0
}

$runKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey(
    'Software\Microsoft\Windows\CurrentVersion\Run',
    $true)
if ($runKey) {
    $runKey.DeleteValue('RemotePcControlAgent', $false)
    $runKey.Dispose()
}

$startMenuDirectory = Join-Path $StartMenuBaseDirectory 'Remote PC Control'
if (Test-Path -LiteralPath $startMenuDirectory) {
    Remove-Item -LiteralPath $startMenuDirectory -Recurse -Force
}

if ($RemoveUserData) {
    $dataPath = Join-Path $env:LOCALAPPDATA 'RemotePcControl'
    if (Test-Path -LiteralPath $dataPath) {
        Remove-Item -LiteralPath $dataPath -Recurse -Force
    }
}

Remove-Item -LiteralPath $installPath -Recurse -Force
if (-not $RemoveUserData) {
    Write-Output 'Application removed. DPAPI-protected device and certificate data was kept.'
    Write-Output 'Run this script with -RemoveUserData to delete that data as well.'
}
