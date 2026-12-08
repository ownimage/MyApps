[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$dotnet = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
$dotnetPath = if ($dotnet) { $dotnet.Source }
if (!$dotnetPath -or !(& $dotnetPath --list-sdks)) {
    $dotnetPath = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
}
if (!(Test-Path -LiteralPath $dotnetPath -PathType Leaf) -or !(& $dotnetPath --list-sdks)) {
    throw 'Install the .NET 8 SDK before building PCServer.'
}

$root = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$project = Join-Path $root 'PCServer.csproj'
$output = Join-Path $root 'out'
$nonce = [Guid]::NewGuid().ToString('N')
$stage = Join-Path $root ".publish-$nonce"
$backup = Join-Path $root ".previous-$nonce"

function Assert-BuildDirectory([string]$path) {
    if (!(Test-Path -LiteralPath $path)) { return }
    $item = Get-Item -LiteralPath $path -Force
    if (!$item.PSIsContainer -or $item.Parent.FullName -ne $root -or
        ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected build directory: $path"
    }
}

function Remove-BuildDirectory([string]$path) {
    Assert-BuildDirectory $path
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
}

Assert-BuildDirectory $output
try {
    & $dotnetPath publish $project -c Release -r win-x64 --self-contained false -o $stage
    if ($LASTEXITCODE -ne 0) { throw "PCServer publish failed (exit $LASTEXITCODE)." }

    $portableConfig = Join-Path $output 'config.json'
    if (Test-Path -LiteralPath $portableConfig -PathType Leaf) {
        Copy-Item -LiteralPath $portableConfig -Destination (Join-Path $stage 'config.json')
    }

    if (Test-Path -LiteralPath $output) {
        try { Move-Item -LiteralPath $output -Destination $backup }
        catch { throw "Could not replace $output. Close the copy of PCServer using it. $($_.Exception.Message)" }
    }
    try { Move-Item -LiteralPath $stage -Destination $output }
    catch {
        if (Test-Path -LiteralPath $backup) { Move-Item -LiteralPath $backup -Destination $output }
        throw
    }
}
finally { Remove-BuildDirectory $stage }

foreach ($previous in (Get-ChildItem -LiteralPath $root -Directory -Force -Filter '.previous-*')) {
    if ($previous.Name -notmatch '^\.previous-[0-9a-f]{32}$') { continue }
    try { Remove-BuildDirectory $previous.FullName }
    catch { Write-Warning "Could not clean up the previous build at $($previous.FullName). The next build will retry. $($_.Exception.Message)" }
}

$config = Join-Path $root 'config.json'
$oldConfig = Join-Path $env:LOCALAPPDATA 'MyHID\PCServer\settings.json'
if (!(Test-Path -LiteralPath $config) -and !(Test-Path -LiteralPath $oldConfig)) {
    Copy-Item -LiteralPath (Join-Path $output 'defaults.json') -Destination $config
}
Write-Host "PCServer built at $(Join-Path $output 'PCServer.exe')"
