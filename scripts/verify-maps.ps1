[CmdletBinding(DefaultParameterSetName = 'Batch')]
param(
    [Parameter(ParameterSetName = 'Batch')]
    [ValidateRange(1, 2147483647)]
    [int]$Seeds = 100,

    [Parameter(ParameterSetName = 'Batch')]
    [ValidateRange(1, 2147483647)]
    [int]$StartSeed = 1,

    [Parameter(Mandatory, ParameterSetName = 'Single')]
    [ValidateScript({ -not [string]::IsNullOrWhiteSpace($_) -and -not $_.StartsWith('--') })]
    [string]$Seed,

    [ValidateScript({ -not [string]::IsNullOrWhiteSpace($_) -and -not $_.StartsWith('--') })]
    [string]$ReportPath,

    [ValidateRange(0, 10)]
    [int]$Ascension = 0,

    [switch]$Gpu,
    [switch]$CheckGpu,
    [switch]$SpoilsMap
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../tests/Verify/Verify.csproj'
$options = if ($PSCmdlet.ParameterSetName -eq 'Single') {
    @('--seed', $Seed)
} else {
    @('--maps', $Seeds, '--start', $StartSeed)
}
$options += @('--ascension', $Ascension)
if ($Gpu -and $CheckGpu) { throw 'Choose either -Gpu or -CheckGpu.' }
if ($Gpu) { $options += '--gpu' }
if ($CheckGpu) { $options += '--check-gpu' }
if ($SpoilsMap) { $options += '--spoils-map' }
if ($ReportPath) {
    $options += @('--report', $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportPath))
}

# Keep verification separate from the Release packaging target.
if ($Gpu -or $CheckGpu) {
    # A report may be flushed before GPU validation and shutdown. Require both
    # the requested mode's runtime evidence and a successful process exit.
    $mode = if ($CheckGpu) { 'compare with game' } else { 'accelerated' }
    $deviceSeen = $dispatchSeen = $passed = $false
    dotnet run --project $project -c GpuVerify -p:Optimize=true -- @options | ForEach-Object {
        if ($_ -cmatch "^GPU: \S.*, $mode\.$") { $deviceSeen = $true }
        if ($_ -cmatch '^GPU: ([1-9]\d*) searches, ([1-9]\d*) dispatches, ([1-9]\d*) endpoint pairs, compare=(True|False)\.$') {
            $dispatchSeen = [long]$Matches[1] -ge [long]$Matches[2] -and [long]$Matches[3] -ge [long]$Matches[2] -and
                $Matches[4] -ceq $CheckGpu.IsPresent.ToString()
        }
        $passed = $_ -ceq 'PASS'
        if (-not $passed) { $_ }
    }
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if (-not ($deviceSeen -and $dispatchSeen -and $passed)) {
        throw "Missing GPU device, dispatch counts, or final PASS for $mode."
    }
    'PASS'
} else {
    dotnet run --project $project -c Debug -- @options
}
exit $LASTEXITCODE
