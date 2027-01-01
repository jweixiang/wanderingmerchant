# Exercise the built DLL directly so PowerShell's parameter binder cannot hide missing arguments.
# Example: ./tests/Verify/verify-cli.ps1 ./tests/Verify/bin/Debug/net9.0/WanderingMerchant.Verify.dll
param([Parameter(Mandatory)][string]$Verifier)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$dll = (Resolve-Path -LiteralPath $Verifier).ProviderPath
$work = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
Push-Location -LiteralPath $work.FullName
try {
    $invalid = @(
        @('--seed', '--gpu'),
        @('--maps', '1', '--report', '--check-gpu'),
        @('--seed'),
        @('--maps', '--spoils-map'),
        @('--maps', '1', '--start', '--gpu'),
        @('--seed', '1', '--ascension', '--check-gpu'),
        @('--seed', '1', '--report'),
        @('--seed', '   '),
        @('--seed', '1', '--report='),
        @('--seed', '1', '--check-gpu', '--gpu')
    )
    foreach ($options in $invalid) {
        # Windows PowerShell 5.1 treats redirected native stderr as error records.
        try {
            $ErrorActionPreference = 'Continue'
            $lines = & dotnet $dll @options 2>&1
        }
        finally { $ErrorActionPreference = 'Stop' }
        if ($LASTEXITCODE -eq 0 -or -not ($lines -match 'Usage: Verify') -or
            ($lines -match '^(PASS|Simulation:|GPU:)') -or (Get-ChildItem -Force)) {
            throw "Invalid command was not rejected before simulation: $options`n$lines"
        }
    }

    foreach ($seed in @(' OI23 ', '--gpu')) {
        $options = if ($seed.StartsWith('--')) { "--seed=$seed" } else { @('--seed', $seed) }
        $options = @($options) + @('--ascension', '1', '--report', 'test report.json')
        $lines = & dotnet $dll @options
        if ($LASTEXITCODE -ne 0 -or $lines[-1] -cne 'PASS') { throw "Valid command failed: $options" }
        $report = Get-Content -LiteralPath 'test report.json' -Raw | ConvertFrom-Json
        if ($report.RawSeed -cne $seed -or $report.PassedActs -ne 3 -or $report.FailedSeeds -ne 0) {
            throw "Invalid report for seed '$seed'."
        }
        if ($seed.StartsWith('--') -and -not $report.Reproduce.Contains("'--seed=$seed'")) {
            throw "Reproduction command lost the literal seed '$seed'."
        }
    }
    # Stub only the wrapper's child process. No OpenCL runtime is needed for these failure cases.
    & {
        function dotnet {
            if ($scenario -ne 'noDevice') { 'GPU: Test GPU, accelerated.' }
            $count = if ($scenario -eq 'zero') { 0 } elseif ($scenario -eq 'tooMany') { 3 } else { 1 }
            $compare = $scenario -eq 'wrongMode'
            if ($scenario -ne 'noCount') { "GPU: 2 searches, $count dispatches, 50 endpoint pairs, compare=$compare." }
            if ($scenario -ne 'noPass') { 'PASS' }
            $global:LASTEXITCODE = if ($scenario -eq 'badExit') { 19 } else { 0 }
        }
        foreach ($scenario in 'noDevice', 'noCount', 'wrongMode', 'tooMany', 'zero', 'noPass', 'badExit', 'ok') {
            $lines = @()
            try {
                $lines = & "$PSScriptRoot/../../scripts/verify-maps.ps1" -Gpu -Seeds 1
                $status = $LASTEXITCODE
            }
            catch {
                if ($_.Exception.Message -notlike 'Missing GPU device*') { throw }
                $status = 1
            }
            if (($scenario -eq 'ok') -ne ($status -eq 0) -or ($status -eq 0) -ne ($lines -contains 'PASS') -or
                ($scenario -eq 'badExit' -and $status -ne 19)) { throw "Unexpected GPU wrapper outcome for $scenario." }
        }
    }
    "CLI regression passed ($($invalid.Count) rejected, 2 accepted, 8 GPU wrapper cases)."
}
finally {
    Pop-Location
    foreach ($file in @('test report.json', '--check-gpu')) {
        $path = Join-Path $work.FullName $file
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
    }
    if (-not (Get-ChildItem -LiteralPath $work.FullName -Force)) { Remove-Item -LiteralPath $work.FullName }
}
