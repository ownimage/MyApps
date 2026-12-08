[CmdletBinding()]
param([switch]$FrameworkDependent)

$ErrorActionPreference = 'Stop'
$dotnet = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
$dotnetPath = if ($dotnet) { $dotnet.Source }
if (!$dotnetPath -or !(& $dotnetPath --list-sdks)) {
    $dotnetPath = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
}
if (!(Test-Path -LiteralPath $dotnetPath -PathType Leaf) -or !(& $dotnetPath --list-sdks)) {
    throw 'Install the .NET 8 SDK before building PCServer.'
}

function Test-PublishSlot([string]$slot) {
    foreach ($name in 'PCServer.exe', 'PCServer.dll') {
        $file = Join-Path (Join-Path $PSScriptRoot $slot) $name
        if (!(Test-Path -LiteralPath $file)) { continue }
        try {
            $stream = [IO.File]::Open($file, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::ReadWrite)
            $stream.Dispose()
        }
        catch [IO.IOException] { return $false }
    }
    return $true
}

function Get-PublishSlot([string]$baseSlot) {
    if (Test-PublishSlot $baseSlot) { return $baseSlot }
    $nextSlot = "$baseSlot-next"
    if (Test-PublishSlot $nextSlot) { return $nextSlot }
    throw "Both $baseSlot build folders are in use. Close PCServer and run the build again."
}

function Publish-PCServer([string]$slot, [string]$selfContained) {
    $output = Join-Path $PSScriptRoot $slot
    & $dotnetPath publish $project -c Release -r win-x64 --self-contained $selfContained -o $output
    if ($LASTEXITCODE -ne 0) { throw "PCServer publish to $slot failed (exit $LASTEXITCODE)." }
    Write-Host "PCServer built at $(Join-Path $output 'PCServer.exe')"
}

$project = Join-Path $PSScriptRoot 'PCServer.csproj'
$liteSlot = Get-PublishSlot 'out-lite'
if (!$FrameworkDependent) {
    $fullSlot = Get-PublishSlot 'out'
    Publish-PCServer $fullSlot 'true'
}
Publish-PCServer $liteSlot 'false'

$config = Join-Path $PSScriptRoot 'config.json'
$oldConfig = Join-Path $env:LOCALAPPDATA 'MyHID\PCServer\settings.json'
if (!(Test-Path -LiteralPath $config) -and !(Test-Path -LiteralPath $oldConfig)) {
    Copy-Item -LiteralPath (Join-Path (Join-Path $PSScriptRoot $liteSlot) 'defaults.json') -Destination $config
}
if (!$FrameworkDependent) {
    Set-Content -LiteralPath (Join-Path $PSScriptRoot 'build-output.txt') -Value $fullSlot -Encoding ASCII
}
