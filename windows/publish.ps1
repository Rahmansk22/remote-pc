param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [string]$CertificateThumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repositoryRoot 'windows\RemotePc.Agent\RemotePc.Agent.csproj'
$publishDirectory = Join-Path $repositoryRoot "windows\RemotePc.Agent\bin\$Configuration\net10.0-windows\$Runtime\publish"

dotnet publish $project -c $Configuration -r $Runtime --self-contained true
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$agentExecutable = Join-Path $publishDirectory 'RemotePc.Agent.exe'
if (-not (Test-Path -LiteralPath $agentExecutable -PathType Leaf)) {
    throw "Published agent executable not found: $agentExecutable"
}

if ([string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    Write-Warning 'Published an unsigned agent. Provide -CertificateThumbprint to sign the executable and primary assembly.'
    Write-Output "Unsigned publish: $publishDirectory"
    return
}

$signTool = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty Source

if (-not $signTool) {
    $windowsKits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path -LiteralPath $windowsKits) {
        $signTool = Get-ChildItem -LiteralPath $windowsKits -Filter 'signtool.exe' -Recurse |
            Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1 -ExpandProperty FullName
    }
}

if (-not $signTool) {
    throw 'signtool.exe was not found. Install the Windows SDK or add signtool to PATH.'
}

$filesToSign = @(
    $agentExecutable,
    (Join-Path $publishDirectory 'RemotePc.Agent.dll')
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }

foreach ($file in $filesToSign) {
    & $signTool sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $file
    if ($LASTEXITCODE -ne 0) {
        throw "Signing failed for $file with exit code $LASTEXITCODE."
    }
}

Write-Output "Signed publish: $publishDirectory"
