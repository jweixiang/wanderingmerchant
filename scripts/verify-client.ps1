#Requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$Render,
    [string]$Package,
    [switch]$SkipTutorial,
    [switch]$OpenFromTip,
    [switch]$CheckRestart,
    [string]$GameDir = $(if ($env:STS2_DIR) { Split-Path -Parent $env:STS2_DIR } else { 'E:\Steam\steamapps\common\Slay the Spire 2' }),
    [ValidateRange(1, 3600)][int]$TimeoutSeconds = 180,
    [switch]$Dread,
    [switch]$Challenge,
    [ValidateSet('Full', 'NativeMerchant', 'Gamepad', 'LaterActs', 'Starter', 'CombatExtras')]
    [string]$Scenario = 'Full'
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This smoke test requires Windows.' }
if ($SkipTutorial -and $OpenFromTip) { throw 'Cannot open a skipped tutorial.' }
if ($PSBoundParameters.ContainsKey('Scenario')) { $Challenge = $true }
if ($Scenario -eq 'Gamepad') { $Render = $true }
if ($Challenge -and ($CheckRestart -or $OpenFromTip)) { throw 'The challenge uses its own tutorial and reload sequence.' }
if ($Challenge -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 420 }
if (!$PSBoundParameters.ContainsKey('Package')) {
    $Package = (& "$PSScriptRoot/release-info.ps1").Package
    if (!(Test-Path -LiteralPath $Package -PathType Leaf)) {
        throw "Missing $Package. Run scripts/package.ps1 first or pass -Package."
    }
}
$root = Split-Path -Parent $PSScriptRoot
$game = (Get-Item -LiteralPath $GameDir).FullName
$archive = (Get-Item -LiteralPath $Package).FullName
$qa = Join-Path $root 'tests/ClientSmoke'
$data = 'data_sts2_windows_x86_64'
$exe = 'SlayTheSpire2.exe'
foreach ($file in "$game/$exe", "$game/SlayTheSpire2.pck", "$game/$data/sts2.dll", "$qa/MerchantQA.csproj", "$qa/MerchantQA.json") {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
}

function Assert-LocalDirectory([string]$Path) {
    $dir = Get-Item -LiteralPath $Path -Force
    if (!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a local directory at $Path"
    }
}

$tmp = Join-Path $root 'tmp'
[void][IO.Directory]::CreateDirectory($tmp)
Assert-LocalDirectory $tmp
$id = [guid]::NewGuid().ToString('N')
$work = Join-Path $tmp "client-smoke-$id"
$run = Join-Path $work 'run'
$profile = Join-Path $work 'profile'
$evidence = Join-Path $work 'evidence'
$name = "WMClientSmoke-$id"
$link = Join-Path ([Environment]::GetFolderPath('ApplicationData')) $name
[void](New-Item -Path $work -ItemType Directory)
[void][IO.Directory]::CreateDirectory($evidence)
Write-Output "Evidence: $evidence"

$client = $null
$previousCase = $env:WM_TUTORIAL_CASE
$previousMode = $env:WM_GAME_MODE
$linked = $started = $false
$result = [ordered]@{ passed = $false; render = $Render.IsPresent; exitCode = $null; timedOut = $false }
try {
    $mod = "$run/mods/WanderingMerchant"
    $driver = "$run/mods/MerchantQA"
    [void][IO.Directory]::CreateDirectory($mod)
    [void][IO.Directory]::CreateDirectory($driver)
    $result.zipSHA256 = (Get-FileHash -LiteralPath $archive).Hash
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        # Older packages may lack the separate Chinese README or the license.
        $files = @('WanderingMerchant.dll', 'WanderingMerchant.json', 'README.md')
        foreach ($optional in 'README.zh-CN.md', 'LICENSE') {
            if ($zip.GetEntry("WanderingMerchant/$optional")) { $files += $optional }
        }
        foreach ($file in $files) {
            $entry = $zip.GetEntry("WanderingMerchant/$file")
            if (!$entry) { throw "Missing ZIP entry WanderingMerchant/$file" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, "$mod/$file")
        }
    } finally { $zip.Dispose() }
    $result.dllSHA256 = (Get-FileHash -LiteralPath "$mod/WanderingMerchant.dll").Hash

    Assert-LocalDirectory "$game/$data"
    if (Get-ChildItem -LiteralPath "$game/$data" -Recurse -Force -Attributes ReparsePoint) { throw 'Linked game files are unsupported.' }
    Get-ChildItem -LiteralPath $game -File | Where-Object { $_.Extension -in '.dll', '.exe', '.pck' -or $_.Name -eq 'release_info.json' } |
        Copy-Item -Destination $run
    Copy-Item -LiteralPath "$game/$data" -Destination $run -Recurse

    # Concurrent scenarios must not share generated files or references to other game copies.
    dotnet build "$qa/MerchantQA.csproj" -c ClientSmoke -o "$work/driver" "-p:IntermediateOutputPath=$work/obj/" "-p:MSBuildProjectExtensionsPath=$work/obj/" "-p:Sts2Dir=$run/$data" -p:NuGetAudit=false *> "$evidence/build.log"
    if ($LASTEXITCODE -ne 0) { throw 'MerchantQA build failed. See build.log.' }
    Copy-Item -LiteralPath "$work/driver/MerchantQA.dll", "$qa/MerchantQA.json" -Destination $driver

    @"
[application]
config/use_custom_user_dir=true
config/custom_user_dir_name="$name"
config/name="$name"
[display]
window/size/mode=0
window/size/window_width_override=1600
window/size/window_height_override=900
window/energy_saving/keep_screen_on=false
[audio]
driver/driver="Dummy"
"@ | Set-Content -LiteralPath "$run/override.cfg" -Encoding utf8NoBOM
    [void][IO.Directory]::CreateDirectory("$profile/default/1/modded/profile1/saves")
    @{
        schema_version = 8; language = 'zhs'; mod_settings = @{ mods_enabled = $true; mod_list = @() }
        volume_master = 0; fullscreen = $false; skip_intro_logo = $true; seen_ea_disclaimer = $true
        window_size = @{ X = 1600; Y = 900 }; limit_fps_in_background = $false
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$profile/default/1/settings.save" -Encoding utf8NoBOM
    [void](New-Item -Path $link -ItemType Junction -Target $profile)
    $linked = $true

    $result.gameMode = if ($Dread) { 'Dread' } else { 'Standard' }
    $env:WM_GAME_MODE = $result.gameMode
    $result.tutorial = if ($Challenge) { 'challenge' } elseif ($SkipTutorial) { 'skip' } elseif ($OpenFromTip) { 'merchant' } else { 'accept' }
    if ($Challenge) {
        $result.scenario = $Scenario
        if ($Scenario -ne 'Full') { $result.tutorial = $Scenario.ToLowerInvariant() }
    }
    $cases = @($result.tutorial)
    if ($CheckRestart) { $cases += 'resume' }
    foreach ($case in $cases) {
        $env:WM_TUTORIAL_CASE = $case
        $prefix = if ($case -eq 'resume') { 'restart' } else { 'game' }
        $stdout = Join-Path $evidence "$prefix.stdout"
        $stderr = Join-Path $evidence "$prefix.stderr"
        $options = @('--force-steam=off', '--max-fps', '60', '--audio-driver', 'Dummy', '--log-file', "../evidence/$prefix.log")
        if ($Render) { $options += @('--windowed', '--resolution', '1600x900') } else { $options += '--headless' }
        $redirect = @{ RedirectStandardOutput = $stdout; RedirectStandardError = $stderr }
        $started = $true
        $client = Start-Process -FilePath "$run/$exe" -WorkingDirectory $run -ArgumentList $options -WindowStyle Hidden -PassThru @redirect
        if (!$client.WaitForExit($TimeoutSeconds * 1000)) {
            $result.timedOut = $true
            throw "Client timed out after $TimeoutSeconds seconds."
        }
        $client.WaitForExit()
        $result.exitCode = $client.ExitCode
        $lines = Get-Content -LiteralPath $stdout
        $result.steamSkipped = [bool]($lines -cmatch 'Steam initialization skipped')
        $result.modLoaded = [bool]($lines -cmatch '\[WanderingMerchant\] Loaded v[\d.]+ with [1-9]\d* hooks\.')
        $result.qaPass = $lines -ccontains '[QA] PASS'
        # Godot can catch bridge exceptions without failing the process.
        $result.handleErrors = @(Select-String -LiteralPath $stderr -SimpleMatch 'System.InvalidOperationException: Handle is not initialized.').Count
        $result.managedErrors = @(Select-String -LiteralPath $stderr -Pattern '^ERROR: \S+Exception:').Count
        if ($result.managedErrors -gt 0 -or $result.handleErrors -gt 0 -or $client.ExitCode -ne 0 -or !$result.steamSkipped -or !$result.modLoaded -or !$result.qaPass) {
            throw "Client verification failed ($case). See $stdout and $stderr."
        }
        if ($case -eq 'resume') { $result.restartPassed = $true }
    }
    $result.passed = $true
} finally {
    $env:WM_TUTORIAL_CASE = $previousCase
    $env:WM_GAME_MODE = $previousMode
    if ($client -and !$client.HasExited) {
        $client.Kill($true)
        [void]$client.WaitForExit(10000)
    }
    $result | ConvertTo-Json | Set-Content -LiteralPath "$evidence/result.json"
    if (!$started -or ($client -and $client.HasExited)) {
        if ($linked) {
            $junction = Get-Item -LiteralPath $link -Force
            if ($junction.LinkType -ne 'Junction' -or $junction.Target -ne $profile) { throw 'Unexpected profile junction. Cleanup stopped.' }
            [IO.Directory]::Delete($link, $false)
        }
        if (Test-Path -LiteralPath $run) {
            foreach ($dir in $tmp, $work, $run) { Assert-LocalDirectory $dir }
            if ($run -ne (Join-Path $root "tmp/client-smoke-$id/run") -or
                (Get-ChildItem -LiteralPath $run -Force -Recurse -Attributes ReparsePoint)) { throw 'Unsafe run directory. Cleanup stopped.' }
            Remove-Item -LiteralPath $run -Recurse -Force
        }
    } else { Write-Warning 'Client exit unconfirmed. Retained the isolated run directory and profile link.' }
}
Write-Output "PASS $evidence/result.json"
