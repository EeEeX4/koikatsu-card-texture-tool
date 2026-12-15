# Build both Windows x64 packages with a single WPF entry point.
param(
    [string]$OutRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'),
    [string]$DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/build-desktop.ps1" -OutRoot $OutRoot -DotNet $DotNet
& "$PSScriptRoot/build-desktop.ps1" -OutRoot $OutRoot -DotNet $DotNet -Lite
