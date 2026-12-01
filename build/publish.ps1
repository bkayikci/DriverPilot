<#
.SYNOPSIS
  DriverPilot'u dağıtıma hazır, .NET kurulumu gerektirmeyen tek dosyalık exe'ler olarak derler.

.EXAMPLE
  .\build\publish.ps1                 # x64, Release, artifacts\ klasörüne
  .\build\publish.ps1 -Runtime win-arm64
  .\build\publish.ps1 -Sign -CertThumbprint ABC123...   # kod imzalama ile
#>
param(
    [ValidateSet('win-x64', 'win-arm64')] [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release',
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts'),
    [switch]$Sign,
    [string]$CertThumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    # Overrides <Version> from Directory.Build.props (CI passes the tag, e.g. 0.2.0).
    [string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    $local = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
    if (Test-Path $local) { $dotnet = $local } else { throw '.NET 10 SDK bulunamadı.' }
} else { $dotnet = $dotnet.Source }

# MSBuild and WPF break in subtle ways (missing app.xaml resource, uncopied files) when intermediate paths exceed
# 260 characters. If the repo lives deep in the file system, build from a short temporary copy instead.
$Output = [IO.Path]::GetFullPath($Output)
if ($root.Path.Length -gt 80) {
    $short = Join-Path $env:TEMP 'dpb'
    Write-Host "Proje yolu uzun ($($root.Path.Length) karakter); derleme $short içinde yapılacak." -ForegroundColor Yellow
    if (Test-Path $short) { Remove-Item $short -Recurse -Force }
    robocopy $root.Path $short /E /XD bin obj artifacts .git .vs TestResults /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Kaynaklar kopyalanamadı (robocopy $LASTEXITCODE)." }
    $root = Resolve-Path $short
}

$out = Join-Path $Output $Runtime
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

$common = @(
    '-c', $Configuration, '-r', $Runtime, '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none', '-nologo'
)
if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "Geçersiz sürüm: $Version (ör. 0.2.0)" }
    $common += "-p:Version=$Version"
}

Write-Host "Testler çalıştırılıyor..." -ForegroundColor Cyan
& $dotnet test (Join-Path $root 'tests\DriverPilot.Tests') --filter 'Category!=Live' -nologo
if ($LASTEXITCODE -ne 0) { throw 'Testler başarısız; yayın durduruldu.' }

Write-Host "Masaüstü uygulaması derleniyor ($Runtime)..." -ForegroundColor Cyan
& $dotnet publish (Join-Path $root 'src\DriverPilot.App') @common -o $out
if ($LASTEXITCODE -ne 0) { throw 'Uygulama derlenemedi.' }

Write-Host "Komut satırı aracı derleniyor ($Runtime)..." -ForegroundColor Cyan
& $dotnet publish (Join-Path $root 'src\DriverPilot.Cli') @common -o $out
if ($LASTEXITCODE -ne 0) { throw 'CLI derlenemedi.' }

Copy-Item (Join-Path $root 'docs\policy.example.json') (Join-Path $out 'policy.example.json')
Get-ChildItem $out -Filter *.pdb | Remove-Item -Force

if ($Sign) {
    if (-not $CertThumbprint) { throw '-Sign için -CertThumbprint gerekli.' }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object FullName -like '*x64*' | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw 'signtool.exe bulunamadı (Windows SDK gerekli).' }
    foreach ($exe in Get-ChildItem $out -Filter *.exe) {
        & $signtool.FullName sign /sha1 $CertThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $exe.FullName
        if ($LASTEXITCODE -ne 0) { throw "İmzalanamadı: $($exe.Name)" }
    }
}

$zip = Join-Path $Output "DriverPilot-$Runtime.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
Write-Host ""
Write-Host "Hazır:" -ForegroundColor Green
Get-ChildItem $out | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,1)}} | Format-Table -AutoSize
Write-Host "Arşiv: $zip"
