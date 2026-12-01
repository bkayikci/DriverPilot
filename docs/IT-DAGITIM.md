# DriverPilot — IT dağıtım kılavuzu

## 1. Dosyalar

`build\publish.ps1` çıktısı (`artifacts\win-x64\`):

| Dosya | Açıklama |
|---|---|
| `DriverPilot.exe` | Masaüstü uygulaması (tek dosya, .NET kurulumu gerekmez) |
| `dpcli.exe` | Komut satırı aracı (tek dosya) |
| `policy.example.json` | Örnek politika |

Kurulum (yönetici komut isteminde, yayın klasöründen):

```
dpcli install              # C:\Program Files\DriverPilot\, Başlat menüsü kısayolu, "Uygulamalar ve özellikler" kaydı
dpcli uninstall [--purge]  # kaldır (--purge: C:\ProgramData\DriverPilot verilerini de sil)
```

> Haftalık SYSTEM görevi güvenlik nedeniyle yalnızca Program Files altındaki `dpcli.exe` ile oluşturulabilir.
> `C:\ProgramData\DriverPilot` klasörü otomatik olarak yalnızca yöneticilere yazılabilir hale getirilir.

## 2. Politika dosyası

Yönetici olarak çalışırken veri klasörü `C:\ProgramData\DriverPilot\`, standart kullanıcıyla `%LOCALAPPDATA%\DriverPilot\` olur. Politika `policy.json` adıyla bu klasöre konur veya her komuta `--policy <yol>` ile verilir.

```json
{
  "allowBios": false,
  "allowFirmware": true,
  "allowOptional": false,
  "createRestorePoint": true,
  "backupDrivers": true,
  "disabledProviders": [],
  "excludedHardwareIds": ["PCI\\VEN_10EC&DEV_8168"],
  "excludedTitlePatterns": ["(?i)beta"],
  "minimumReleaseAgeDays": 7
}
```

| Alan | Anlamı |
|---|---|
| `allowBios` | BIOS kurulumuna izin ver. Kapalıyken kurulabilir BIOS paketleri (Dell/HP/Lenovo) listelenmez. Hiçbir şey kurmayan bilgi kartları (ör. toplama PC'de "BIOS'u kontrol edin" hatırlatması) yine gösterilir; onları da gizlemek için `"disabledProviders": ["Anakart"]`. |
| `allowOptional` | İsteğe bağlı sürücüleri (çalışan Windows sürücüsünün yerine geçenler) göster/kur. |
| `disabledProviders` | Kapatılacak kaynaklar: `Windows Update`, `Dell`, `HP`, `Lenovo`, `NVIDIA`, `AMD`, `Intel`, `Anakart`. |
| `excludedHardwareIds` | Asla güncellenmeyecek donanım kimlikleri (ör. sorunlu bilinen bir ağ kartı sürücüsü). |
| `excludedTitlePatterns` | Başlıkta bu regex geçen güncellemeler atlanır. |
| `minimumReleaseAgeDays` | Yayınlanalı bu kadar gün olmayan sürücüler önerilmez. Önerilen: 7-14. |

## 3. Sessiz kullanım örnekleri

```
dpcli scan --json > tarama.json
dpcli update --all --json --policy \\sunucu\pay\driverpilot\policy.json
dpcli clean --run --json
dpcli report --out \\sunucu\raporlar\%COMPUTERNAME%.html
```

## 4. Haftalık otomatik bakım

Yönetici komut isteminde:

```
dpcli schedule install --day SUN --time 03:00 --install-updates --policy "C:\ProgramData\DriverPilot\policy.json"
dpcli schedule status
dpcli schedule remove
```

Görev `SYSTEM` hesabıyla, en yüksek yetkiyle çalışır: güvenli temizlik → tarama (veya `--install-updates` ile kurulum) → `C:\ProgramData\DriverPilot\Reports\son-bakim.html` raporu. `--dry-run` ile oluşturulacak komutları önceden görebilirsiniz.

## 5. Intune (Win32 uygulaması)

1. `artifacts\win-x64` klasörünü `IntuneWinAppUtil.exe` ile paketleyin.
2. **Yükleme komutu:** `cmd /c dpcli.exe install && "C:\Program Files\DriverPilot\dpcli.exe" schedule install --day SUN --time 03:00`
3. **Kaldırma komutu:** `"C:\Program Files\DriverPilot\dpcli.exe" uninstall`
4. **Algılama kuralı:** dosya `C:\Program Files\DriverPilot\dpcli.exe` mevcut.

### Proactive Remediation (Düzeltmeler)

- **Algılama betiği:** `dpcli scan --json` çalıştırılır; çıkış kodu `2` ise "güncelleme var" (sorun) kabul edilir.
- **Düzeltme betiği:** `dpcli update --all --json`. Çıkış kodu `3010` ise yeniden başlatma bildirimi gösterin.

```powershell
# detect.ps1
& "C:\Program Files\DriverPilot\dpcli.exe" scan --json | Out-Null
if ($LASTEXITCODE -eq 2) { exit 1 } else { exit 0 }
```

```powershell
# remediate.ps1
& "C:\Program Files\DriverPilot\dpcli.exe" update --all --json
if ($LASTEXITCODE -in 0, 3010) { exit 0 } else { exit 1 }
```

## 6. SCCM / MECM ve GPO

- **SCCM:** Uygulama olarak dağıtın; algılama kuralı yukarıdaki gibi. Bakımı görev dizisinden `dpcli update --all` ile çağırabilirsiniz.
- **GPO:** Bilgisayar başlangıç betiği olarak `dpcli schedule install ...` ekleyin (bir kez çalışması yeterli; görev zaten varsa üzerine yazılır).

## 7. Çıkış kodları

| Kod | Anlamı |
|---|---|
| 0 | Başarılı / her şey güncel |
| 1 | Hata |
| 2 | (scan) güncelleme mevcut |
| 4 | Kısmi hata (bazı güncellemeler kurulamadı) |
| 5 | Yönetici yetkisi gerekli |
| 87 | Geçersiz argüman |
| 1223 | Kullanıcı iptal etti |
| 3010 | Başarılı, yeniden başlatma gerekli |

## 8. Günlükler ve geri alma

- Günlük: `<veri klasörü>\Logs\driverpilot-YYYYMMDD.log`
- Geçmiş: `<veri klasörü>\history.json`. Ayrıca `dpcli history`.
- Sürücü yedekleri: `<veri klasörü>\Backups\`. Geri almak için `dpcli rollback <geçmiş-id>`.
- Tam sürücü yedeği: `dpcli repair driver-backup`. Geri yüklemek için `dpcli restore-drivers <klasör>`.

## 9. Ağ gereksinimleri

Aşağıdaki adreslere HTTPS (443) erişimi gerekir. Kullanmadığınız kaynakları `disabledProviders` ile kapatabilirsiniz.

`*.windowsupdate.com`, `*.update.microsoft.com`, `downloads.dell.com`, `dl.dell.com`, `hpia.hpcloud.hp.com`, `ftp.hp.com`, `ftp.ext.hp.com`, `download.lenovo.com`, `www.nvidia.com`, `gfwsl.geforce.com`, `us.download.nvidia.com`, `www.amd.com`, `drivers.amd.com`, `dsadata.intel.com`, `downloadmirror.intel.com`, `www.asus.com`, `dlcdnets.asus.com`
