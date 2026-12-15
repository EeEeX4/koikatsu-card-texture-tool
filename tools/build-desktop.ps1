# Windows, PowerShell 7, .NET 10 SDK
param(
    [string]$OutRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'),
    [string]$DotNet = 'dotnet',
    [switch]$Lite
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/KoiCardTexTool.Desktop/KoiCardTexTool.Desktop.csproj'
$version = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version
$name = "KoiCardTexTool-$version-win-x64"
if ($Lite) { $name += '-lite' }
$destination = Join-Path $OutRoot $name
if ((Test-Path -LiteralPath $destination) -and (Get-ChildItem -LiteralPath $destination -Force)) {
    throw "输出目录非空，请通过 -OutRoot 指定新目录，防止混入旧文件或个人预设。"
}
$contained = if ($Lite) { 'false' } else { 'true' }
& $DotNet publish $project -c Release -r win-x64 --self-contained $contained -o $destination
if ($LASTEXITCODE -ne 0) { throw '桌面版构建失败' }
Copy-Item -LiteralPath "$repo/LICENSE","$repo/NOTICE" -Destination $destination
Copy-Item -LiteralPath "$repo/docs/DESKTOP-zh.md" -Destination "$destination/README.md"
$docs = New-Item -ItemType Directory -Path "$destination/docs" -Force
if (Get-ChildItem -LiteralPath $destination -Recurse -File | Where-Object {
    $_.Name -match '^(System\.Windows\.Forms.*|WindowsFormsIntegration|KoiCardTexTool\.Compatibility)\.dll$'
}) { throw 'Unexpected desktop UI dependency' }
if (-not $Lite) {
    $sdkRoot = Split-Path -Parent (Get-Command $DotNet).Source
    foreach ($notice in 'LICENSE.txt','ThirdPartyNotices.txt') {
        $source = Join-Path $sdkRoot $notice
        if (Test-Path -LiteralPath $source) {
            Copy-Item -LiteralPath $source -Destination "$docs/dotnet-$notice"
        }
    }
}
$zip = "$destination.zip"
Compress-Archive -Path "$destination/*" -DestinationPath $zip -Force
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
"$hash  $name.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
Write-Host "已生成 $zip"
