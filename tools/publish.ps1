# Builds a release: publishes the app with .NET included, then builds the Inno Setup installer and its SHA-256
# checksum.
# Output (in .\dist):
#   ReadyInternetRadioAndMusicPlayer\                              the app's files, which the installer installs
#   ReadyInternetRadioAndMusicPlayer-Setup-<version>.exe           installer
#   ReadyInternetRadioAndMusicPlayer-Setup-<version>.exe.sha256    checksum
# Usage:  powershell -ExecutionPolicy Bypass -File tools\publish.ps1
# Needs the .NET 10 SDK and Inno Setup 6. Close the app first: .\dist is emptied before publishing.
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root "dist"
$app = Join-Path $dist "ReadyInternetRadioAndMusicPlayer"
$project = Join-Path $root "src\InternetRadio\InternetRadio.csproj"

[xml]$csproj = Get-Content $project
$version = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw "No <Version> found in $project" }
Write-Output "Version $version"

# The visualizer's presets and textures aren't in the repository (see README, Build it)
if (-not (Test-Path (Join-Path $root "third_party\cream-of-the-crop.zip"))) {
    Write-Warning "third_party\cream-of-the-crop.zip is missing: the visualizer's presets will be left out."
}
if (-not (Test-Path (Join-Path $root "third_party\textures\presets-milkdrop-texture-pack-master\textures"))) {
    Write-Warning "third_party\textures is missing: the visualizer's textures will be left out."
}

if (Test-Path $dist) { Remove-Item (Join-Path $dist "*") -Force -Recurse }
dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=none -o $app -nologo
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found. Install it from https://jrsoftware.org/isdl.php" }

& $iscc "/DAppVersion=$version" (Join-Path $root "installer\ReadyInternetRadioAndMusicPlayer.iss") | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Building the installer failed." }

$setup = Join-Path $dist "ReadyInternetRadioAndMusicPlayer-Setup-$version.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$setup.sha256" -Value "$hash  $(Split-Path $setup -Leaf)" -Encoding ascii -NoNewline

Get-ChildItem $dist -File | Select-Object Name, @{ n = "SizeMB"; e = { [math]::Round($_.Length / 1MB, 1) } }
