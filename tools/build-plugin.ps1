# PowerShell 7, Windows x64. The game provides compile-time references only.
param(
    [Parameter(Mandatory)][string]$GameRoot,
    [string]$OutRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist/plugins')
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$plugin = Join-Path $repo 'src/KK_CardTexTool'
if ((Get-Content -Raw "$plugin/Maker.cs") -notmatch 'BepInPlugin\(Id, "[^"]+", "([0-9.]+)"\)') { throw 'Missing plugin version' }
$version = $Matches[1]
$name = "KK_CardTexTool-$version-win-x64"
$destination = Join-Path $OutRoot $name
$zip = "$destination.zip"
if ((Test-Path $destination) -or (Test-Path $zip) -or (Test-Path "$zip.sha256")) {
    throw 'Use a fresh -OutRoot to preserve previous builds.'
}
$managed = Join-Path $GameRoot 'Koikatu_Data/Managed'
$refs = @('mscorlib','System','System.Core','UnityEngine','UnityEngine.UI','Assembly-CSharp','Assembly-CSharp-firstpass') |
    ForEach-Object { Join-Path $managed "$_.dll" }
$refs += @('BepInEx/core/BepInEx.dll','BepInEx/core/0Harmony.dll','BepInEx/plugins/KKAPI.dll') |
    ForEach-Object { Join-Path $GameRoot $_ }
foreach ($file in $refs) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing reference: $file" }
}
$output = New-Item -ItemType Directory -Path "$destination/BepInEx/plugins/KK_CardTexTool" -Force
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$arguments = @('-nologo','-noconfig','-target:library','-langversion:4','-nostdlib+','-optimize+','-codepage:65001',
    ('-out:' + (Join-Path $output.FullName 'KK_CardTexTool.dll')))
$arguments += @($refs | ForEach-Object { '-reference:' + (Resolve-Path -LiteralPath $_).Path })
$arguments += @("$plugin/UiLanguage.cs","$plugin/Client.cs","$plugin/Maker.cs","$plugin/Binding.cs") | ForEach-Object { (Resolve-Path $_).Path }
& $compiler @arguments
if ($LASTEXITCODE) { throw 'Maker compilation failed.' }

$tool = Join-Path $destination 'CardTexTool'
New-Item -ItemType Directory -Path $tool | Out-Null
Copy-Item -LiteralPath "$repo/LICENSE","$repo/NOTICE" -Destination $tool
Copy-Item -LiteralPath "$repo/docs/PLUGIN-zh.md" -Destination "$tool/README.txt"
$presets = New-Item -ItemType Directory -Path "$tool/Presets"
Copy-Item -LiteralPath "$plugin/Presets/均衡-1024px.json" -Destination $presets
$binaries = @(Get-ChildItem $destination -File -Recurse | Where-Object { $_.Extension -in '.dll','.exe' })
if ($binaries.Count -ne 1 -or $binaries[0].Name -ne 'KK_CardTexTool.dll') { throw 'Unexpected plugin binary' }
[IO.Compression.ZipFile]::CreateFromDirectory($destination,$zip)
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
"$hash  $name.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
Write-Host "Created $zip"
