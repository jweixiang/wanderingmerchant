[CmdletBinding()]
param(
    [ValidateRange(1, 100000)]
    [int]$Seeds = 10
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
}
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    # Only use fixed paths below the project. Do not redirect a release or its
    # archived directory through an existing junction or symbolic link.
    foreach ($relative in 'tmp', 'tmp/releases', 'dist', 'dist/preview', 'dist/WanderingMerchant') {
        $dir = Join-Path $root $relative
        if (Test-Path -LiteralPath $dir) {
            $item = Get-Item -LiteralPath $dir -Force
            if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Expected a local release directory: $dir."
            }
        }
    }
    $work = Join-Path $root "tmp/releases/$([guid]::NewGuid().ToString('N'))"
    $stage = Join-Path $work 'stage'
    [void][IO.Directory]::CreateDirectory($work)
    # Even a copied source tree with preserved timestamps must replace the old DLL.
    dotnet build tests/Verify/Verify.csproj -c Release -t:Rebuild "-p:WanderingMerchantStage=$stage"
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
    dotnet run --project tests/Verify -c Release --no-build -- $Seeds
    if ($LASTEXITCODE -ne 0) { throw 'Release verification failed.' }

    $manifest = Get-Content -LiteralPath 'WanderingMerchant.json' -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($manifest.id -cne 'WanderingMerchant' -or $manifest.version -notmatch '^\d+\.\d+\.\d+$') {
        throw 'Invalid release manifest ID or version.'
    }
    $package = Join-Path $root "dist/WanderingMerchant-$($manifest.version).zip"
    $preview = Join-Path $root "dist/preview/WanderingMerchant-$($manifest.version)-preview.zip"
    $folder = Join-Path $root 'dist/WanderingMerchant'
    $readmes = @('README.md', 'README.zh-CN.md')
    $files = @('WanderingMerchant.dll', 'WanderingMerchant.json', 'LICENSE') + $readmes
    if (Compare-Object $files @(Get-ChildItem -LiteralPath $stage -Force -Name) -CaseSensitive) {
        throw "Unexpected contents of $stage."
    }
    $dll = Join-Path $stage 'WanderingMerchant.dll'
    $version = [Reflection.AssemblyName]::GetAssemblyName($dll).Version
    if ($version -ne [version]"$($manifest.version).0") { throw 'DLL and manifest versions differ.' }
    foreach ($readme in $readmes) {
        $intro = Get-Content -LiteralPath $readme -Encoding UTF8 -TotalCount 5
        if (-not ($intro -match "(?<![\d.])$([regex]::Escape($manifest.version))(?![\d.])")) {
            throw "$readme does not identify the release version in its first five lines."
        }
    }

    # Preserve superseded ZIPs outside dist, including the old same-version preview.
    [void][IO.Directory]::CreateDirectory((Join-Path $root 'dist'))
    $temporary = Join-Path $work 'candidate.zip'
    $previous = Join-Path $work 'previous.zip'
    $previousFolder = Join-Path $work 'previous-folder'
    $switched = $false
    $zip = [System.IO.Compression.ZipFile]::Open($temporary, 'Create')
    try {
        foreach ($name in $files) {
            $path = Join-Path $stage $name
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $path, "WanderingMerchant/$name")
        }
    } finally { $zip.Dispose() }
    if ([IO.File]::Exists($package)) {
        [IO.File]::Replace($temporary, $package, $previous)
    } else {
        [IO.File]::Move($temporary, $package)
    }
    try {
        # Read the final archive, not the build output, and run in a fresh process.
        $zipHash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
        [IO.Compression.ZipFile]::ExtractToDirectory($package, $work)
        $hashes = [ordered]@{}
        foreach ($name in $files) {
            $extracted = Join-Path $work "WanderingMerchant/$name"
            $source = if ($name -eq 'WanderingMerchant.dll') { "bin/Release/net9.0/$name" } else { $name }
            $hashes[$name] = (Get-FileHash -LiteralPath $extracted -Algorithm SHA256).Hash
            foreach ($path in @($source, (Join-Path $stage $name))) {
                if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hashes[$name]) {
                    throw "ZIP entry differs from $path."
                }
            }
        }
        $extractedDll = Join-Path $work 'WanderingMerchant/WanderingMerchant.dll'
        dotnet run --project tests/ReleaseReplay -c Release -- $extractedDll $hashes['WanderingMerchant.dll']
        if ($LASTEXITCODE -ne 0) { throw 'First-meeting replay failed.' }
        if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $zipHash) {
            throw 'ZIP changed during replay.'
        }
        # Keep the entire prior tree, including any additional files. Only the
        # verified files in stage are eligible for the new distribution.
        if ([IO.Directory]::Exists($folder)) {
            [IO.Directory]::Move($folder, $previousFolder)
        }
        [IO.Directory]::Move($stage, $folder)
        $switched = $true
        foreach ($name in $files) {
            if ((Get-FileHash -LiteralPath (Join-Path $folder $name) -Algorithm SHA256).Hash -ne $hashes[$name]) {
                throw "Published file differs from ZIP: $name."
            }
        }
        if ([IO.File]::Exists($preview)) {
            [IO.File]::Move($preview, (Join-Path $work (Split-Path -Leaf $preview)))
        }
    } catch {
        try {
            if ($switched) { [IO.Directory]::Move($folder, $stage) }
            if ([IO.Directory]::Exists($previousFolder)) {
                [IO.Directory]::Move($previousFolder, $folder)
            }
        } finally {
            if ([IO.File]::Exists($previous)) {
                [IO.File]::Replace($previous, $package, $temporary)
            } else {
                [IO.File]::Move($package, $temporary)
            }
        }
        throw
    }
    Write-Output "Replay and archived files: $work"
    foreach ($name in $files) { Write-Output "$name SHA256 $($hashes[$name])" }
    Write-Output "ZIP SHA256 $zipHash"
    Write-Output $package
} finally {
    Pop-Location
}
