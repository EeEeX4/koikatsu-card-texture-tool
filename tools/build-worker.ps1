# Standalone compression engine. No game installation required.
param(
    [string]$OutRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist/worker'),
    [string]$DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/KoiCardTexTool.Worker/KoiCardTexTool.Worker.csproj'
$version = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version
$name = "KKCardWorker-$version-win-x64"
$destination = Join-Path $OutRoot $name
$zip = "$destination.zip"
if ((Test-Path $destination) -or (Test-Path $zip) -or (Test-Path "$zip.sha256")) {
    throw 'Use a fresh -OutRoot to preserve previous builds.'
}
$engine = $destination
& $DotNet publish $project -c Release -r win-x64 --self-contained true -o $engine
if ($LASTEXITCODE) { throw 'Worker publish failed.' }
foreach ($file in 'KKCardWorker.exe','KKCardWorker.dll','KoiCardTexTool.Core.dll','coreclr.dll') {
    if (!(Test-Path "$engine/$file")) { throw "Missing worker file: $file" }
}
Copy-Item -LiteralPath "$repo/LICENSE","$repo/NOTICE" -Destination $destination
$sdkRoot = Split-Path -Parent (Get-Command $DotNet).Source
foreach ($notice in 'LICENSE.txt','ThirdPartyNotices.txt') {
    Copy-Item -LiteralPath "$sdkRoot/$notice" -Destination "$destination/dotnet-$notice"
}
[IO.Compression.ZipFile]::CreateFromDirectory($destination,$zip)
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
"$hash  $name.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
Write-Host "Created $zip"
