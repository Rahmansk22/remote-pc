param(
    [string]$SourceDirectory = (Join-Path $PSScriptRoot '..\RemotePc.Agent\bin\Release\net10.0-windows\win-x64\publish'),
    [string]$InstallDirectory = (Join-Path $env:LOCALAPPDATA 'Programs\RemotePcControl'),
    [string]$StartMenuBaseDirectory = (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs')
)

$ErrorActionPreference = 'Stop'
$sourcePath = (Resolve-Path -LiteralPath $SourceDirectory).Path
$installPath = [System.IO.Path]::GetFullPath($InstallDirectory)
$agentExecutable = Join-Path $sourcePath 'RemotePc.Agent.exe'
if (-not (Test-Path -LiteralPath $agentExecutable -PathType Leaf)) {
    throw "Published agent executable not found: $agentExecutable"
}

if ($installPath -eq [System.IO.Path]::GetPathRoot($installPath)) {
    throw 'The installation directory cannot be a drive root.'
}
if (-not [System.IO.Path]::GetFileName($installPath).Equals(
    'RemotePcControl',
    [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "The installation directory must be named 'RemotePcControl'."
}

$sourceWithSeparator = $sourcePath.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
$installWithSeparator = $installPath.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
if ($sourcePath.Equals($installPath, [System.StringComparison]::OrdinalIgnoreCase) -or
    $sourcePath.StartsWith($installWithSeparator, [System.StringComparison]::OrdinalIgnoreCase) -or
    $installPath.StartsWith($sourceWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'The source and installation directories must not overlap.'
}

if (Test-Path -LiteralPath $installPath) {
    $existingInstall = Get-Item -LiteralPath $installPath -Force
    if (($existingInstall.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'The installation directory cannot be a symbolic link or junction.'
    }
}

New-Item -ItemType Directory -Path $installPath -Force | Out-Null
Get-ChildItem -LiteralPath $sourcePath -Force | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $installPath -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') `
    -Destination (Join-Path $installPath 'uninstall.ps1') -Force

$startMenuDirectory = Join-Path $StartMenuBaseDirectory 'Remote PC Control'
New-Item -ItemType Directory -Path $startMenuDirectory -Force | Out-Null
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $StartMenuDirectory 'Remote PC Control.lnk'))
$shortcut.TargetPath = Join-Path $installPath 'RemotePc.Agent.exe'
$shortcut.WorkingDirectory = $installPath
$shortcut.Description = 'Remote PC Control Windows Agent'
$shortcut.Save()

Write-Output "Installed Remote PC Control to $installPath"
Write-Output 'Start the app from the Start Menu. Automatic startup remains disabled until selected in the app.'
