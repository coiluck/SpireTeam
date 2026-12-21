param(
    [ValidateSet("local","host","load")] [string]$Mode = "local",
    [int]$Floors = 3, [int]$Seconds = 70, [string]$Seed = "SPIREMATE",
    [string]$GameDir = 'D:\steam\steamapps\common\Slay the Spire 2',
    [string]$Scenario = "normal",
    [ValidateSet("standard","blitz","dread","custom")] [string]$GameMode = "standard",
    [string[]]$Modifiers = @(),
    [ValidateSet("Standard","Blitz","Dread")] [string]$Base = "Standard",
    [ValidateSet("classic","universal")] [string]$Model = "classic",
    [ValidateSet("now","after","mixed","smart","varied","lateSmart")] [string]$Timing = "now",
    [ValidateRange(1,3)] [int]$Mates = 1,
    [ValidateSet("IRONCLAD","SILENT","DEFECT","REGENT","NECROBINDER","FOOL")] [string]$Bot = "IRONCLAD",
    [ValidateSet("IRONCLAD","SILENT","DEFECT","REGENT","NECROBINDER","FOOL")] [string]$Human,
    [string]$ResumeProfile = "",
    [ValidateSet("lab","second")] [string]$Lane = "lab",
    [string]$EngineDir = "",
    [switch]$FromPackage,
    [switch]$Frames,
    [switch]$Capture,
    [switch]$Record,
    [switch]$WithClient,
    [switch]$Solo,
    [switch]$TwoGuests,
    [switch]$ExpectFallback
)
$ErrorActionPreference = 'Stop'
$Bot = $Bot.ToUpperInvariant()
$Model = $Model.ToLowerInvariant()
if ($Record) { $Capture = $true }
$root = Split-Path -Parent $PSScriptRoot
$lab = Join-Path $root ".work\$Lane"
if ($TwoGuests -and $Mode -eq 'local') { throw 'Guests require an online test room' }
$humans = if ($TwoGuests) {3} elseif (($Mode -eq 'host' -and !$Solo) -or $WithClient) {2} else {1}
if ($humans + $Mates -gt 4) { throw 'Standard co-op has four seats' }
if ($Scenario -eq 'tutor' -and $Timing -notin 'after','smart') { throw 'Use -Timing after or smart for tutor.' }
if ($Scenario -eq 'timing' -and $Timing -notin 'after','mixed') { throw 'Use -Timing after or mixed for the waiting scenario.' }
if ($Scenario -in 'energy','gift','closing' -and $Timing -notin 'now','smart') { throw 'Donor needs a recipient with -Timing now or smart.' }
if ($Scenario -eq 'relay' -and ($Timing -notin 'mixed','lateSmart' -or $Mates -lt 2)) { throw 'Use -Timing mixed -Mates 2 for AI support.' }
if ($Scenario -in 'boost','vuln','combo','miss','priority','lateboost','retake','wait','replan' -and $Timing -ne 'smart') { throw 'Use -Timing smart.' }
if ($Scenario -eq 'priority' -and $Mates -lt 2) { throw 'Priority needs two or three AI.' }
if ($Scenario -eq 'lateboost' -and ($Mode -ne 'load' -or !$WithClient -or !$ResumeProfile -or $Mates -ne 1 -or $TwoGuests)) {
    throw 'Resume a stable two-human rooms fixture with one smart Defect at floor 6.'
}
if ($Scenario -eq 'plain' -and $Timing -notin 'smart','now') { throw 'Compare smart with now.' }
$binary = Join-Path $lab "SlayTheSpire2.exe"
$mods = Join-Path $lab 'mods\SpireMate'
$release = Get-Content -LiteralPath "$GameDir\release_info.json" -Raw | ConvertFrom-Json
if (($Bot -eq 'FOOL' -or $Human -eq 'FOOL') -and $release.version -eq 'v0.111.1') {
    throw 'Fool requires the public-beta branch.'
}
if ([IO.Path]::GetFullPath($lab) -eq [IO.Path]::GetFullPath($GameDir)) { throw "Do not run the lab on a real install" }
if ((Test-Path -LiteralPath $lab) -and ((Get-Item -LiteralPath $lab -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe test directory' }
if (-not (Test-Path $binary)) {
    New-Item -Type Directory -Force $mods | Out-Null
    Copy-Item "$GameDir\*.exe","$GameDir\*.dll","$GameDir\*.pck","$GameDir\release_info.json" $lab
    Copy-Item "$GameDir\data_sts2_windows_x86_64" $lab -Recurse
}
if ((Get-FileHash -LiteralPath "$lab\data_sts2_windows_x86_64\sts2.dll").Hash -ne
    (Get-FileHash -LiteralPath "$GameDir\data_sts2_windows_x86_64\sts2.dll").Hash) {
    throw "Lab $Lane belongs to a different game build. Use a separate -Lane."
}
if (Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Where-Object Path -eq $binary) { throw 'Lab is already running' }

$driver = Join-Path $lab "mods\SpireMateHarness"
New-Item -ItemType Directory -Path $driver -Force | Out-Null
$configuration = if ($release.version -eq 'v0.115.0') { 'Beta' } else { 'Release' }
$releaseDriver = Join-Path $PSScriptRoot "Driver\bin\$configuration\net9.0"
Copy-Item "$releaseDriver\SpireMateHarness.dll","$releaseDriver\SpireMateHarness.json" $driver -Force
$env:SPIREMATE_TEST_FIXTURE = '1'
@'
[application]
config/use_custom_user_dir=true
config/custom_user_dir_name="SpireMateLabHost"
[debug]
file_logging/enable_file_logging=false
'@ | Set-Content "$lab\override.cfg" -Encoding ascii
$modelFolder = Join-Path $mods 'models'
New-Item -ItemType Directory -Path $modelFolder -Force | Out-Null
if ($FromPackage) {
    $version = (Get-Content "$root\SpireMate.json" -Raw -Encoding UTF8 | ConvertFrom-Json).version
    $content = Join-Path $root "dist\Steam-$version\content"
    Copy-Item "$content\SpireMate.dll","$content\SpireMateBeta.dll","$content\SpireMate.json","$content\NOTICE.txt" -Destination $mods -Force
    Copy-Item "$content\models\*.safetensors" -Destination $modelFolder -Force
} else {
    Copy-Item "$root\.work\neural\*.safetensors" -Destination $modelFolder -Force
    Copy-Item "$root\bin\Release\net9.0\SpireMate.dll","$root\bin\Beta\net9.0\SpireMateBeta.dll","$root\SpireMate.json" $mods -Force
}
$testId = Get-Date -Format 'MMdd-HHmmss-fff'
$logs = Join-Path $root ".work\logs\$testId"
New-Item -Type Directory -Force $logs | Out-Null
Set-Content "$root\.work\current" $testId
Write-Output "Lab $testId"
$previousFrames = $env:SPIREMATE_FRAME_DIR
if ($Frames) { $env:SPIREMATE_FRAME_DIR = Join-Path $logs "frames\$testId" }
function Start-LabGame([string]$role, [int]$id) {
    $env:APPDATA = Join-Path $logs "profile-$id"
    $profile = "$env:APPDATA\SpireMateLabHost\default\$id"
    New-Item -Type Directory -Force $profile | Out-Null
    if ($ResumeProfile) {
        if ($ResumeProfile -notmatch '^\d{4}-\d{6}-\d{3}$') { throw "Invalid fixture" }
        Copy-Item "$root\.work\logs\$ResumeProfile\profile-$id\SpireMateLabHost\default\$id\*" $profile -Recurse
    }
    '{"schema_version":8,"language":"zhs","mod_settings":{"mods_enabled":true},"volume_master":0,"skip_intro_logo":true,"seen_ea_disclaimer":true,"fps_limit":60,"fullscreen":false}' | Set-Content "$profile\settings.save" -Encoding ascii
    $params = @('--headless','--force-steam=off','--audio-driver','Dummy','--log-file',"$logs\$role.log","--mate-lab=$role","--clientId=$id","--floors=$Floors","--test-seed=$Seed","--scenario=$Scenario","--bot=$Bot","--mates=$Mates","--humans=$humans","--game-mode=$GameMode")
    if ($Modifiers) { $params += "--modifiers=$($Modifiers -join ',')" }
    $params += "--base=$Base"
    if ($Human) { $params += "--human=$($Human.ToUpperInvariant())" }
    $params += "--mate-timing=$Timing"
    $params += "--mate-model=$Model"
    if ($Capture -and $id -eq 1) {
        if ($WithClient) { throw 'Use one isolated game window for view captures.' }
        $env:SPIREMATE_CAPTURE = $logs
        if ($Record) {
            New-Item -ItemType Directory -Path "$logs\film" | Out-Null
            $params += '--mate-film'
        }
        $params = @($params | Where-Object {$_ -ne '--headless'})
        $params += @('--windowed','--resolution','1280x720','--position','-16000,-16000','--single-window','--mate-capture','-wpos','-16000','-16000')
    }
    if ($role -eq "host") { $params += "--fastmp=host_$GameMode" }
    if ($role -like "client*") { $params += '--fastmp=join' }
    if ($role -eq "load") { $params += '--fastmp=load' }
    $quoted = $params | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
    $priorPath = $env:PATH
    try {
        # Package test processes get the Windows paths only. The harness verifier
        # still runs in the developer's normal environment after the game exits.
        if ($FromPackage) { $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot" }
        Start-Process -FilePath $binary -WorkingDirectory $lab -WindowStyle Hidden -ArgumentList $quoted -PassThru
    } finally {
        $env:PATH = $priorPath
    }
}
$oldPath = $env:APPDATA
$env:SPIREMATE_LAB_ENGINE = if ($EngineDir) { [IO.Path]::GetFullPath($EngineDir) } elseif ($ExpectFallback) { Join-Path $logs 'deliberately-missing' } else { $null }
$running = @()
try {
    $running += Start-LabGame $Mode 1
    if ($humans -gt 1) {
        Start-Sleep -Seconds 3
        $running += Start-LabGame client 1001
        if ($TwoGuests) {
            Start-Sleep -Milliseconds 1150
            $running += Start-LabGame client2 1002
        }
    }
    $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end -and ($running | Where-Object { !$_.HasExited })) {
        Start-Sleep -Milliseconds 500
        if ((Test-Path "$logs\finish")) { break }
    }
} finally {
    $env:APPDATA = $oldPath
    if ($Frames) { $env:SPIREMATE_FRAME_DIR = $previousFrames }
    foreach ($process in $running) {
        if (!$process.HasExited -and ($process.Path -eq $binary)) { $process.Kill(); $process.WaitForExit() }
    }
}
Get-ChildItem "$logs\*.log" | ForEach-Object {
    Write-Output $_.Name
    Select-String -Path $_.FullName -Pattern 'SpireMate|Exception|[Dd]esync|[Dd]ivergence' | Select-Object -Last 5 -ExpandProperty Line
}
$checks = @("$root\tests\verify_lab.py", $logs, $Scenario, $humans, $Mates, $Floors, '--build', $release.version, '--timing', $Timing, '--model', $Model)
if ($ExpectFallback) { $checks += '--fallback' }
if ($ResumeProfile) { $checks += @('--resume', (Join-Path $root ".work\logs\$ResumeProfile")) }
if ($Human) { $checks += @('--human', $Human.ToUpperInvariant()) }
if ($Mode -ne 'load') { $checks += @('--bot', $Bot) }
if ($GameMode -eq 'blitz' -or ($GameMode -eq 'custom' -and $Base -eq 'Blitz')) { $checks += '--blitz' }
python @checks
if ($LASTEXITCODE) { throw "Integration check failed for $testId" }
