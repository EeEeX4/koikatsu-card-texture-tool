# Windows, PowerShell 7, .NET 10 SDK
param(
    [string]$OutRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'),
    [string]$DotNet = 'dotnet',
    [switch]$Lite
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/KoiCardTexTool.Desktop/KoiCardTexTool.Desktop.csproj'
$version = ([xml](Get-Content -Raw "$repo/src/Directory.Build.props")).Project.PropertyGroup.Version
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -cne "v$version") {
    throw "Tag $env:GITHUB_REF_NAME does not match version $version"
}
$name = "KoiCardTexTool-$version-win-x64"
if ($Lite) { $name += '-lite' }
$destination = Join-Path $OutRoot $name
if ((Test-Path -LiteralPath $destination) -and (Get-ChildItem -LiteralPath $destination -Force)) {
    throw "输出目录非空，请通过 -OutRoot 指定新目录，防止混入旧文件或个人预设。"
}
$contained = if ($Lite) { 'false' } else { 'true' }
& $DotNet publish $project -c Release -r win-x64 --self-contained $contained -o $destination
if ($LASTEXITCODE -ne 0) { throw '桌面版构建失败' }
Copy-Item -LiteralPath "$repo/LICENSE","$repo/NOTICE","$repo/CHANGELOG.md" -Destination $destination
$docs = New-Item -ItemType Directory -Path "$destination/docs" -Force
Copy-Item -LiteralPath "$repo/docs/DESKTOP-zh.md","$repo/docs/PLUGIN-zh.md" -Destination $docs
foreach ($language in 'zh','en','ja','ko') {
    Copy-Item -LiteralPath "$repo/docs/MANUAL-$language.md" -Destination $docs
}
Copy-Item -LiteralPath "$repo/README.md" -Destination $destination
$assets = New-Item -ItemType Directory -Path "$destination/assets" -Force
Copy-Item -LiteralPath "$repo/assets/icon.png" -Destination $assets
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
