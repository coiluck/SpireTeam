[CmdletBinding()]
param(
    [string]$GameDir = 'D:\steam\steamapps\common\Slay the Spire 2',
    [Parameter(Mandatory=$true)][string]$BetaGameDir,
    [switch]$Lab,
    [switch]$Package
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
# Both builds are required to ship one package. Only the three managed
# references and release_info.json are needed in each directory for compilation.
$profiles = @(
    @{ Game = $BetaGameDir; Beta = $true; Version = 'v0.115.0'; Hash = 241414375; Output = 'Beta'; Name = 'SpireMateBeta';
       Refs = '.work\refs\beta'; Sha = '395DC11003EA6ABED934D9CE13CEC62C151715B30399A0D7805978A4E3BDBBF0' },
    @{ Game = $GameDir; Beta = $false; Version = 'v0.111.1'; Hash = 28247836; Output = 'Release'; Name = 'SpireMate';
       Refs = '.work\refs'; Sha = '3FB1FA1BF0249087B706A5D0F062A60579E2F5B08DF4EE477DDD6F2607F654D5' }
)
foreach ($profile in $profiles) {
    $profile.Game = (Resolve-Path -LiteralPath $profile.Game).ProviderPath
    $profile.Assembly = Join-Path $profile.Game 'data_sts2_windows_x86_64\sts2.dll'
    $meta = Get-Content -Raw -LiteralPath (Join-Path $profile.Game 'release_info.json') | ConvertFrom-Json
    if ($meta.version -ne $profile.Version -or $meta.main_assembly_hash -ne $profile.Hash -or
        (Get-FileHash -LiteralPath $profile.Assembly -Algorithm SHA256).Hash -ne $profile.Sha) {
        throw "Expected Windows x64 $($profile.Version) at $($profile.Game). Port and test the bindings first."
    }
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
    # Compile beta first so the primary assembly can reference its entry point.
    foreach ($profile in $profiles) {
        $refs = $profile.Refs
        $name = $profile.Name
        $config = $profile.Output
        New-Item -ItemType Directory -Force -Path $refs | Out-Null
        dotnet $tool $profile.Assembly "$refs/sts2.dll" --expect-sha256 $profile.Sha
        if ($LASTEXITCODE) { throw "Could not prepare $name game reference." }
        $options = @('-c', 'Release', "-p:GameDir=$($profile.Game)", "-p:Beta=$($profile.Beta)", '-p:UseSharedCompilation=false')
        dotnet build SpireMate.csproj @options
        if ($LASTEXITCODE) { throw "$name compilation failed." }
        if ($Lab) {
            dotnet $tool "bin/$config/net9.0/$name.dll" "$refs/$name.dll"
            if ($LASTEXITCODE) { throw "Could not prepare $name test reference." }
            dotnet build tests/Driver/SpireMateHarness.csproj @options
            if ($LASTEXITCODE) { throw "Could not build the $name driver." }
        }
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
