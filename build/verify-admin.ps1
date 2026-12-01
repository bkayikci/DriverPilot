<#
.SYNOPSIS
  Yönetici modundaki DriverPilot davranışını HİÇBİR ŞEY KURMADAN / SİLMEDEN doğrular.
  Tek bir UAC onayıyla çalışır, sonucu artifacts\verify-admin.txt dosyasına yazar.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\build\verify-admin.ps1
#>
param([string]$Cli = (Join-Path $PSScriptRoot '..\artifacts\win-x64\dpcli.exe'))

$Cli = (Resolve-Path $Cli).Path
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Cli', "`"$Cli`""
    Get-Content (Join-Path $PSScriptRoot '..\artifacts\verify-admin.txt')
    return
}

$out = Join-Path $PSScriptRoot '..\artifacts\verify-admin.txt'
# dpcli writes UTF-8; Windows PowerShell 5.1 would otherwise decode native output with the OEM code page.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
& {
    "=== DriverPilot yönetici doğrulaması $(Get-Date) ==="
    "`n--- 1) info"; & $Cli info
    # The data folder is created (and locked down) on the first write, e.g. the scan cache/history below.
    "`n--- 2) Sürücü güncellemeleri (DENEME — hiçbir şey kurulmaz)"; & $Cli update --all --dry-run
    "çıkış kodu: $LASTEXITCODE"
    "`n--- 3) C:\ProgramData\DriverPilot ACL (beklenen: SYSTEM/Administrators tam, Users salt okunur, kalıtım kapalı)"
    $acl = Get-Acl "$env:ProgramData\DriverPilot"
    "Sahip: $($acl.Owner)  Kalıtım korumalı: $($acl.AreAccessRulesProtected)"
    $acl.Access | ForEach-Object { "  $($_.IdentityReference): $($_.FileSystemRights) ($($_.AccessControlType))" }
    "`n--- 4) Temizlik analizi (silme yok)"; & $Cli clean
    "`n--- 5) DriverStore deneme"; & $Cli driverstore --clean --dry-run
    "`n--- 6) Hayalet aygıtlar deneme"; & $Cli clean --run --targets ghost-devices --dry-run
    "`n--- 7) Geri yükleme noktaları"; Get-ComputerRestorePoint | Select-Object -Last 3 | Format-Table -AutoSize | Out-String
    "`n=== Bitti ==="
} *>&1 | Out-File $out -Encoding utf8
