# Yol Haritası

DriverPilot'un hedefi: marka bağımsız çalışan, donanımı algılayan, güncel sürücüleri **yalnızca resmi kaynaklardan** güvenle kuran, kalıntıları temizleyen ve güvenli performans iyileştirmeleri sunan; hem ev kullanıcısına (masaüstü uygulaması) hem BT ekiplerine (komut satırı, sessiz mod, politika) hitap eden bir Windows aracı.

## Durum — sürüm 0.1.0

| Alan | Durum | Not |
|---|---|---|
| Envanter + Windows Update | ✅ | Tarama 20–40 sn; önem sınıflandırması |
| Kurulum motoru | ✅ | Geri yükleme noktası, yedek, imza / özet doğrulaması, aygıt üzerinden sonuç doğrulaması, geri alma. Gerçek donanımda kurulum ve geri alma doğrulandı. |
| Temizlik | ✅ | Önbellekler, eski sürücü paketleri, bağlı olmayan aygıt kayıtları |
| Dell / HP / Lenovo | 🟡 | Katalog okuma canlı test edildi; gerçek cihazlarda kurulum testi sürüyor |
| NVIDIA / AMD / Intel | ✅ | Bileşen üreticisi kaynakları |
| Anakart BIOS | 🟡 | ASUS: sürüm bildirimi. MSI: üretici listesi otomatik erişime kapalı; BIOS yaşı hatırlatması + BIOS yardımcısı (paket denetimi, USB hazırlama, ayar karşılaştırması). Gigabyte / ASRock: henüz yok |
| Performans ve sağlık | ✅ | Geri alınabilir ayarlar, başlangıç programları, sağlık kontrolleri, raporlar |
| BT modu | ✅ | `dpcli`, JSON, çıkış kodları, politika, zamanlanmış görev, filo raporu |
| Kurulum paketi / kod imzalama | 🟡 | Tek dosya exe + `dpcli install`. Kod imzalama sertifikası henüz yok |
| Merkezi panel | 🟡 | Sunucusuz filo özeti (`dpcli fleet`); web paneli yok |

## Sıradaki adımlar

1. **Kod imzalama** — SmartScreen ve antivirüs uyarılarını azaltmak için.
2. **Gerçek Dell / HP / Lenovo cihaz testleri** — OEM araçları (DCU, HPIA, Thin Installer) ve doğrudan katalog kurulumu.
3. **Kurulum paketi ve otomatik güncelleme** — MSI / MSIX, uygulamanın kendini güncellemesi.
4. **İngilizce arayüz** — metinlerin kaynak dosyalarına taşınması.
5. **Gigabyte / ASRock** anakart BIOS bildirimleri.
6. **Merkezi panel** — filodaki bilgisayarların rapor gönderdiği web arayüzü (isteğe bağlı).

## Konumlandırma

| Ürün | Tür | Güçlü yanı | Sınırlaması |
|---|---|---|---|
| HP Support Assistant / HP Image Assistant | OEM | Resmi SoftPaq kataloğu, sessiz CLI | Yalnızca HP |
| Lenovo Vantage / System Update | OEM | Model kataloğu, PowerShell modülü | Yalnızca Lenovo |
| Dell Command \| Update | OEM | Güçlü CLI, imzalı katalog | Yalnızca Dell |
| Intel DSA / AMD Adrenalin / NVIDIA App | Bileşen üreticisi | Kendi bileşenleri için en güncel sürücü | Yalnızca kendi bileşeni |
| Üçüncü taraf sürücü güncelleyiciler | Ticari | Geniş veritabanı | Kaynak şeffaflığı düşük; birçoğu antivirüslerce PUA olarak işaretleniyor |
| Microsoft PC Manager | Temizlik | Resmi, ücretsiz | Sürücü yönetimi yok |
| Driver Store Explorer | Açık kaynak | Sürücü deposu yönetimi | Yalnızca sürücü deposu, teknik |

DriverPilot'un ayrıştığı noktalar:

1. Resmi OEM katalogları, Windows Update ve bileşen üreticilerini **tek araçta** birleştirir; toplama PC'lerde de çalışır.
2. BT ekipleri için tüm markalarda **aynı komut satırı ve aynı JSON rapor**.
3. Şeffaflık: her sürücünün kaynağı görünür, her işlem geri alınabilir, reklam ve korkutma taktiği yoktur.

## Mimari

```
┌────────────────────────── Arayüz (WPF + Fluent) ──────────────────────────┐
│ Genel bakış | Sürücüler | Temizlik | Performans | Sağlık | Onarım | Geçmiş │
└───────────────┬─────────────────────────────────────────┬─────────────────┘
        ┌───────▼────────┐                       ┌────────▼────────┐
        │ dpcli (BT)     │                       │ Zamanlanmış     │
        │ scan/update/…  │                       │ görevler        │
        └───────┬────────┘                       └────────┬────────┘
                └──────────────┬──────────────────────────┘
                        ┌──────▼──────┐
                        │    CORE     │  modeller, iş akışları, günlük, politika, geçmiş
                        └──┬───┬───┬──┘
       ┌───────────────────┘   │   └────────────────────┐
┌──────▼───────┐   ┌───────────▼──────────┐   ┌─────────▼──────────┐
│  Envanter    │   │ Sürücü sağlayıcıları │   │ Bakım modülleri    │
│  WMI / PnP   │   │ Windows Update       │   │ Temizlik, ayarlar, │
│  pnputil     │   │ Dell, HP, Lenovo     │   │ sağlık, onarım,    │
└──────────────┘   │ NVIDIA, AMD, Intel   │   │ BIOS yardımcısı    │
                   │ Anakart BIOS         │   └────────────────────┘
                   └──────────┬───────────┘
                   ┌──────────▼───────────┐
                   │ Kurulum motoru       │  geri yükleme noktası, yedek,
                   │                      │  imza doğrulama, geri alma
                   └──────────────────────┘
```

**Teknoloji:** C# / .NET 10, WPF + WPF-UI, CommunityToolkit.Mvvm, System.Management (WMI), Windows Update Agent COM API, pnputil, xUnit.

**Sürücü eşleştirme:** Dell → SystemSKU, HP → anakart ürün kimliği, Lenovo → makine tipi (modelin ilk 4 karakteri), toplama PC → anakart üreticisi + model; aygıt düzeyinde HardwareID / CompatibleID.

## Riskler ve önlemler

| Risk | Önlem |
|---|---|
| Yanlış sürücü → mavi ekran veya çalışmayan aygıt | Yalnızca resmi kaynak, HardwareID eşleşmesi, geri yükleme noktası + geri alma |
| BIOS güncellemesinde güç kesintisi | Varsayılan kapalı, şebeke gücü şartı, geri yükleme noktası şartı; MSI'de üreticinin M-Flash yöntemi |
| SmartScreen / antivirüs uyarıları | Kod imzalama, paketlenmiş yazılım yok, şeffaf metinler |
| OEM katalog biçimlerinin değişmesi | Sağlayıcı başına ayrı modül ve katalog ayrıştırma testleri |
| Toplama PC'lerde resmi API eksikliği | Windows Update + bileşen üreticileri; anakart için bildirim modu |
| Üretici içeriğinin yeniden dağıtımı | Dosyalar barındırılmaz; her zaman üreticinin sunucusundan indirilir |

## Kaynaklar

- [Dell Command | Update CLI](https://www.dell.com/support/manuals/de-ch/command-update/dellcommandupdate_rg/dell-command-update-cli-commands)
- [Dell Driver Pack Catalog](https://www.dell.com/support/kbdoc/en-us/000122176/driver-pack-catalog)
- [HP Client Management Script Library](https://ftp.hp.com/pub/caps-softpaq/cmit/hp-cmsl.html)
- [HP Image Assistant](https://developers.hp.com/node/98376)
- [Lenovo.Client.Scripting](https://www.powershellgallery.com/packages/Lenovo.Client.Scripting/)
- [Windows Update Agent API — IUpdateSearcher::Search](https://learn.microsoft.com/en-us/windows/win32/api/wuapi/nf-wuapi-iupdatesearcher-search)
- [How devices and driver packages are uninstalled](https://learn.microsoft.com/windows-hardware/drivers/install/how-devices-and-driver-packages-are-uninstalled)
- [Malwarebytes — Driver updaters](https://www.malwarebytes.com/?p=62697)
