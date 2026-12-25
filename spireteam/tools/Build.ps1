[CmdletBinding()]
param(
    [string]$GameDir = 'D:\steam\steamapps\common\Slay the Spire 2',
    [switch]$Lab,
    [switch]$Package
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
# Only the three managed references and release_info.json are needed for compilation.
$GameDir = (Resolve-Path -LiteralPath $GameDir).ProviderPath
$assembly = Join-Path $GameDir 'data_sts2_windows_x86_64\sts2.dll'
$sha = '395DC11003EA6ABED934D9CE13CEC62C151715B30399A0D7805978A4E3BDBBF0'
$meta = Get-Content -Raw -LiteralPath (Join-Path $GameDir 'release_info.json') | ConvertFrom-Json
if ($meta.version -ne 'v0.115.0' -or $meta.main_assembly_hash -ne 241414375 -or
    (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash -ne $sha) {
    throw "Expected Windows x64 v0.115.0 at $GameDir. Port and test the bindings first."
}
if ($Lab -and $Package) { throw 'Integration builds cannot be shipped.' }
Push-Location $root
try {
    $env:DOTNET_CLI_HOME = Join-Path $root '.work\cli'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
    $env:DOTNET_NOLOGO = '1'
    New-Item -ItemType Directory -Force -Path '.work\refs' | Out-Null
    dotnet build tools/Publicizer/Publicizer.csproj -c Release -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw 'Reference tool compilation failed.' }
    $tool = 'tools/Publicizer/bin/Release/net9.0/Publicizer.dll'
    dotnet $tool $assembly '.work/refs/sts2.dll' --expect-sha256 $sha
    if ($LASTEXITCODE) { throw 'Could not prepare the game reference.' }
    $options = @('-c', 'Release', "-p:GameDir=$GameDir", '-p:UseSharedCompilation=false')
    dotnet build SpireTeam.csproj @options
    if ($LASTEXITCODE) { throw 'SpireTeam compilation failed.' }
    if ($Lab) {
        dotnet $tool 'bin/Release/net9.0/SpireTeam.dll' '.work/refs/SpireTeam.dll'
        if ($LASTEXITCODE) { throw 'Could not prepare the test reference.' }
        dotnet build tests/Driver/SpireTeamHarness.csproj @options
        if ($LASTEXITCODE) { throw 'Could not build the test driver.' }
    }
    if ($Package) {
        python tools/Package.py
        if ($LASTEXITCODE) { throw 'Packaging failed.' }
        python tests/smoke.py
        if ($LASTEXITCODE) { throw 'Package verification failed.' }
    }
} finally {
    Pop-Location
}
