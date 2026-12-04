# 一键打包：产出 Primitives / Core / CadTools / AcadKit 四个 nupkg 到 artifacts\
# 用法：powershell -File build\pack.ps1 [-Version 2.0.1]
param(
    [string]$Version = "",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "artifacts"
New-Item -ItemType Directory -Force -Path $out | Out-Null

$verArgs = @()
if ($Version -ne "") { $verArgs = @("-p:Version=$Version") }

$projects = @(
    "src\AcadKit.Primitives\AcadKit.Primitives.csproj",
    "src\AcadKit.Core\AcadKit.Core.csproj",
    "src\AcadKit.CadTools\AcadKit.CadTools.csproj",
    "src\AcadKit\AcadKit.csproj"
)

foreach ($p in $projects) {
    $full = Join-Path $root $p
    Write-Host "==> dotnet pack $p" -ForegroundColor Cyan
    dotnet pack $full -c $Configuration -o $out @verArgs
    if ($LASTEXITCODE -ne 0) { throw "pack failed: $p" }
}

Write-Host "`nDone. Packages in $out" -ForegroundColor Green
Get-ChildItem $out -Filter *.nupkg | Select-Object Name, Length
