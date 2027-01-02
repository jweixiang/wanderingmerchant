# The packager and the isolated client must select the same build.
$root = Split-Path -Parent $PSScriptRoot
$manifest = Get-Content -LiteralPath (Join-Path $root 'WanderingMerchant.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$version = $manifest.version
if ($manifest.id -cne 'WanderingMerchant' -or $version -isnot [string] -or
    $version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+(?:-beta\.[1-9][0-9]*)?\z') {
    throw 'Expected WanderingMerchant with version X.Y.Z or X.Y.Z-beta.N.'
}
$outputDir = if ($version.Contains('-')) { 'dist/preview' } else { 'dist' }
[pscustomobject]@{
    Version = $version
    Directory = Join-Path $root $outputDir
    Package = Join-Path $root "$outputDir/WanderingMerchant-$version.zip"
}
