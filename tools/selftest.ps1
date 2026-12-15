# Run .NET 10 core and headless WPF tests. Optional inputs are copied before use.
param(
    [string]$Card,
    [string]$OutfitCard,
    [string]$CharaCard,
    [string]$DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& $DotNet test "$root/tests/KoiCardTexTool.Tests" -c Release
if ($LASTEXITCODE -ne 0) { throw 'Core tests failed' }
$samples = @($OutfitCard, $CharaCard | Where-Object { $_ })
if ($Card -and $samples.Count -lt 2) { $samples = @($Card) + $samples }
& $DotNet run --project "$root/tests/KoiCardTexTool.Desktop.Tests" -c Release -- @samples
if ($LASTEXITCODE -ne 0) { throw 'Desktop tests failed' }
