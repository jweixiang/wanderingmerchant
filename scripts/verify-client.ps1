#Requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$Render,
    [string]$Package = "$PSScriptRoot/../dist/WanderingMerchant-0.2.1.zip",
    [string]$GameDir = $(if ($env:STS2_DIR) { Split-Path -Parent $env:STS2_DIR } else { 'E:\Steam\steamapps\common\Slay the Spire 2' }),
    [ValidateRange(1, 3600)][int]$TimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This smoke test requires Windows.' }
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
$stdout = Join-Path $evidence 'game.stdout'
$stderr = Join-Path $evidence 'game.stderr'
[void](New-Item -Path $work -ItemType Directory)
[void][IO.Directory]::CreateDirectory($evidence)
Write-Output "Evidence: $evidence"

$client = $null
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

    dotnet build "$qa/MerchantQA.csproj" -c ClientSmoke -o "$work/driver" "-p:Sts2Dir=$run/$data" -p:NuGetAudit=false *> "$evidence/build.log"
    if ($LASTEXITCODE -ne 0) { throw 'MerchantQA build failed. See build.log.' }
    Copy-Item -LiteralPath "$work/driver/MerchantQA.dll", "$qa/MerchantQA.json" -Destination $driver

    @"
[application]
config/use_custom_user_dir=true
config/custom_user_dir_name="$name"
config/name="$name"
[display]
window/size/mode=0
window/size/window_width_override=1152
window/size/window_height_override=648
window/energy_saving/keep_screen_on=false
[audio]
driver/driver="Dummy"
"@ | Set-Content -LiteralPath "$run/override.cfg" -Encoding utf8NoBOM
    [void][IO.Directory]::CreateDirectory("$profile/default/1/modded/profile1/saves")
    @{
        schema_version = 8; language = 'zhs'; mod_settings = @{ mods_enabled = $true; mod_list = @() }
        volume_master = 0; fullscreen = $false; skip_intro_logo = $true; seen_ea_disclaimer = $true
        window_size = @{ X = 1152; Y = 648 }; limit_fps_in_background = $false
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$profile/default/1/settings.save" -Encoding utf8NoBOM
    [void](New-Item -Path $link -ItemType Junction -Target $profile)
    $linked = $true

    $options = @('--force-steam=off', '--max-fps', '60', '--audio-driver', 'Dummy', '--log-file', '../evidence/game.log')
    if ($Render) { $options += @('--windowed', '--resolution', '1152x648') } else { $options += '--headless' }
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
    # Godot catches this bridge exception internally, so a successful run
    # and a zero exit code can still have a broken handle in the engine log.
    # Count stderr only. Godot also mirrors the same errors into game.log.
    $result.handleErrors = @(Select-String -LiteralPath $stderr -SimpleMatch 'System.InvalidOperationException: Handle is not initialized.').Count
    if ($result.handleErrors -gt 0) {
        throw "Godot reported $($result.handleErrors) uninitialized handle error(s). See $stderr"
    }
    if ($client.ExitCode -ne 0 -or !$result.steamSkipped -or !$result.modLoaded -or !$result.qaPass) {
        throw 'Client verification failed. See result.json and game.stdout.'
    }
    $result.passed = $true
} finally {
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
