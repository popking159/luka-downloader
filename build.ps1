param(
    [switch]$SkipTests,
    [string]$Version = "1.00.00"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

Write-Host "=== Luka Downloader Build v$Version ===" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host "[1/5] Running tests..." -ForegroundColor Yellow
    dotnet test LukaDownloader.slnx -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

Write-Host "[2/5] Publishing self-contained win-x64 app..." -ForegroundColor Yellow
$pubDir = Join-Path $root "dist\LukaDownloader"
if (Test-Path $pubDir) { Remove-Item -Recurse -Force $pubDir }
$pubVersion = ($Version.Split('.') | ForEach-Object { [int]$_ }) -join '.'
dotnet publish src/LukaDownloader.App/LukaDownloader.App.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:Version=$pubVersion -p:InformationalVersion=$Version `
    -o $pubDir
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

# Bundle extension folder next to executable for easy browser setup
Copy-Item -Recurse -Force (Join-Path $root "extension") (Join-Path $pubDir "extension")

Write-Host "[3/5] Packaging Chrome & Firefox browser extensions..." -ForegroundColor Yellow
$extTempChrome = Join-Path $root "dist\_ext_chrome"
$extTempFirefox = Join-Path $root "dist\_ext_firefox"
foreach ($d in @($extTempChrome, $extTempFirefox)) {
    if (Test-Path $d) { Remove-Item -Recurse -Force $d }
    New-Item -ItemType Directory -Force -Path $d | Out-Null
}

Copy-Item -Recurse -Force (Join-Path $root "extension\*") $extTempChrome
Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $extTempChrome "manifest.firefox.json")
$chromeZip = Join-Path $root "dist\luka-extension-chrome.zip"
if (Test-Path $chromeZip) { Remove-Item -Force $chromeZip }
Compress-Archive -Path "$extTempChrome\*" -DestinationPath $chromeZip -Force

Copy-Item -Recurse -Force (Join-Path $root "extension\*") $extTempFirefox
Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $extTempFirefox "manifest.json")
Move-Item -Force (Join-Path $extTempFirefox "manifest.firefox.json") (Join-Path $extTempFirefox "manifest.json")
$ffZip = Join-Path $root "dist\luka-extension-firefox.zip"
$ffXpi = Join-Path $root "dist\luka-extension-firefox.xpi"
foreach ($f in @($ffZip, $ffXpi)) { if (Test-Path $f) { Remove-Item -Force $f } }
Compress-Archive -Path "$extTempFirefox\*" -DestinationPath $ffZip -Force
Move-Item -Force $ffZip $ffXpi

Remove-Item -Recurse -Force $extTempChrome, $extTempFirefox

Write-Host "[4/5] Building Inno Setup installer (if ISCC is installed)..." -ForegroundColor Yellow
$isccPath = $null
$isccCmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
if ($isccCmd) {
    $isccPath = $isccCmd.Source
} else {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    $isccPath = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if ($isccPath) {
    & $isccPath "/DMyAppVersion=$Version" (Join-Path $root "installer\LukaDownloader.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup build failed." }
} else {
    Write-Host "ISCC.exe not found; skipping Setup EXE compilation." -ForegroundColor DarkYellow
}

Write-Host "[5/5] Generating SHA256SUMS.txt and version.json..." -ForegroundColor Yellow
$distDir = Join-Path $root "dist"
$sumLines = @()
Get-ChildItem -Path $distDir -File | Where-Object { $_.Name -notin @("SHA256SUMS.txt", "version.json") } | ForEach-Object {
    $hash = (Get-FileHash -Algorithm SHA256 -Path $_.FullName).Hash.ToLowerInvariant()
    $sumLines += "$hash  $($_.Name)"
}
Set-Content -Path (Join-Path $distDir "SHA256SUMS.txt") -Value $sumLines -Encoding UTF8

$versionObj = @{
    version = $Version
    releaseDate = (Get-Date).ToUniversalTime().ToString("o")
    url = "https://github.com/popking159/luka-downloader/releases/latest"
}
$versionObj | ConvertTo-Json | Set-Content -Path (Join-Path $distDir "version.json") -Encoding UTF8

Write-Host "=== Build complete! Outputs in dist\ ===" -ForegroundColor Green
