<div align="center">

# DriverPilot

**Marka bağımsız sürücü yönetimi ve bilgisayar bakımı — Windows 10 / 11**

[![Release](https://img.shields.io/github/v/release/bkayikci/DriverPilot?include_prereleases&label=s%C3%BCr%C3%BCm)](https://github.com/bkayikci/DriverPilot/releases)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-0078D6)
![.NET](https://img.shields.io/badge/.NET-10-512BD4)
![Tests](https://img.shields.io/badge/testler-240%20ba%C5%9Far%C4%B1l%C4%B1-2EA043)
[![License: MIT](https://img.shields.io/badge/lisans-MIT-yellow)](LICENSE)

[İndir](https://github.com/bkayikci/DriverPilot/releases/latest) · [IT dağıtım kılavuzu](docs/IT-DAGITIM.md) · [Yol haritası](docs/ROADMAP.md) · [Güvenlik](SECURITY.md) · [Değişiklikler](CHANGELOG.md)

</div>

---

DriverPilot, HP Support Assistant, Lenovo Vantage ve Dell Command | Update'in yaptığı işi **tek bir araçta ve her markada** yapar: donanımı algılar, güncel sürücüleri **yalnızca üreticilerin resmi kaynaklarından** bulur ve güvenli biçimde kurar, gereksiz dosyaları ve eski sürücü kalıntılarını temizler, sistem sağlığını raporlar. Markalı dizüstü ve masaüstü bilgisayarlarda olduğu kadar **toplama (custom) PC'lerde** de çalışır.

| | Ev kullanıcısı | BT ekipleri |
|---|---|---|
| Arayüz | Masaüstü uygulaması (`DriverPilot.exe`), tek tuşla bakım | Komut satırı aracı (`dpcli.exe`), sessiz çalışma |
| Otomasyon | Haftalık arka plan kontrolü ve bildirim | Zamanlanmış görev, JSON çıktı, çıkış kodları |
| Yönetim | Varsayılan ayarlar güvenli | Politika dosyası, Intune / SCCM / GPO ile dağıtım |

> *English summary: DriverPilot is a vendor-neutral driver updater and PC maintenance tool for Windows 10/11. It installs drivers only from official vendor sources (Windows Update, Dell, HP, Lenovo, NVIDIA, AMD, Intel) with restore points, signature checks and one-click rollback, and ships a CLI for IT automation. The UI is currently Turkish.*

## Temel ilkeler

- **Yalnızca resmi kaynaklar.** Sürücüler Windows Update'ten veya üreticinin kendi sunucusundan indirilir; üçüncü taraf sürücü siteleri kullanılmaz.
- **Önce güvenlik.** Her kurulumdan önce sistem geri yükleme noktası ve mevcut sürücünün yedeği alınır; indirilen her dosyanın dijital imzası ve özeti doğrulanır.
- **Her değişiklik geri alınabilir.** Sürücü güncellemeleri, performans ayarları ve başlangıç programı değişiklikleri kayıt altındadır ve tek tıkla geri alınır.
- **Dürüst arayüz.** Reklam, paketlenmiş yazılım, abartılı "1.284 sorun bulundu" sayıları ve korkutma taktikleri yoktur.
- **Veri toplamaz.** Telemetri yoktur; hiçbir bilgi DriverPilot'a ait bir sunucuya gönderilmez. Ağ trafiği yalnızca sürücü kataloglarını ve paketlerini üreticilerden indirmek içindir.

## Özellikler

| Alan | Kapsam |
|---|---|
| **Donanım algılama** | Üretici, model ve platform kimliği (Dell SKU, HP kart kimliği, Lenovo makine tipi), BIOS, anakart, işlemci, ekran kartı ve tüm Tak ve Çalıştır aygıtları. Toplama PC ve sanal makine ayrımı. |
| **Sürücü kaynakları** | Windows Update, Dell, HP (HP Image Assistant referansı), Lenovo, NVIDIA, AMD, Intel, anakart BIOS bildirimleri (ASUS, MSI). |
| **Güvenli kurulum** | Geri yükleme noktası → sürücü yedeği → indirme → Authenticode imza + SHA-256 / MD5 + güvenilir yayıncı kontrolü → sessiz kurulum → aygıt üzerinden doğrulama → geçmiş kaydı → tek tıkla geri alma. |
| **Temizlik** | Geçici dosyalar, çökme dökümleri, hata raporları, gölgelendirici ve küçük resim önbellekleri, Windows Update ve Teslim İyileştirme önbellekleri, sürücü kurulum kalıntıları, Geri Dönüşüm Kutusu, WinSxS. |
| **Eski sürücüler** | Sürücü deposunda yerine yenisi gelmiş ve hiçbir aygıtın kullanmadığı paketler; bağlı olmayan eski aygıt kayıtları. Kullanımdaki paketlere dokunulmaz. |
| **Performans** | Güç planı, başlangıç gecikmesi, Oyun Modu, görsel efektler, öneri ve reklamların kapatılması, GPU zamanlaması, başlangıç programları. Tamamı geri alınabilir. |
| **Sağlık** | Disk doluluğu ve SMART durumu, bellek, bekleyen yeniden başlatma, Microsoft Defender, Windows Update, pil, BIOS yaşı, Secure Boot, sorunlu aygıtlar. HTML / JSON rapor. |
| **Onarım araçları** | DNS temizleme, Grup İlkesi güncelleme, saat eşitleme, SFC, DISM, Windows Update sıfırlama, yazıcı kuyruğu sıfırlama, pil raporu, sürücü yedekleme ve geri yükleme. |
| **BIOS yardımcısı (MSI)** | İndirilen BIOS paketini denetler (resmi kaynak, doğru anakart modeli, sürüm), USB belleğe hazırlayıp bütünlüğünü doğrular ve M-Flash adımlarını gösterir. Güncelleme öncesi ayarları kaydeder, sonrasında sıfırlananları bildirir. BIOS'a kendisi yazmaz. |

## Kurulum

1. [Sürümler](https://github.com/bkayikci/DriverPilot/releases/latest) sayfasından `DriverPilot-win-x64.zip` dosyasını indirin ve bir klasöre çıkarın.
2. `DriverPilot.exe`'yi çalıştırın. .NET kurulumu gerekmez (bağımsız, tek dosya).
3. İsteğe bağlı: Program Files'a kurmak, Başlat menüsüne ve Uygulamalar listesine eklemek için yönetici komut isteminde `dpcli install` çalıştırın.

**Sistem gereksinimleri:** Windows 10 veya Windows 11, x64 (şu ana kadar Windows 11 üzerinde test edilmiştir). Tarama ve analiz için yönetici yetkisi gerekmez; sürücü kurulumu ve sistem klasörlerinin temizliği için uygulama yönetici olarak yeniden başlatılır (tek UAC onayı).

> **Kod imzası hakkında:** 0.x sürümleri henüz kod imzalama sertifikasıyla imzalanmamıştır. Windows SmartScreen ilk çalıştırmada uyarı gösterebilir (**Ek bilgi → Yine de çalıştır**). Kurumsal ortamlarda AppLocker / antivirüs politikaları için BT ekibinizle görüşün. Dosyaların bütünlüğünü sürüm sayfasındaki SHA-256 değerleriyle doğrulayabilirsiniz.

## Masaüstü uygulaması

Uygulama yönetici yetkisi olmadan açılır; tarama ve analiz bu modda çalışır. Değişiklik gerektiren işlemlerde uygulama onay ister ve gerekirse kendini yönetici olarak yeniden başlatır.

```
DriverPilot.exe                    normal başlangıç
DriverPilot.exe --scan             açılışta sürücü taraması
DriverPilot.exe --page cleanup     belirli bir sayfayla aç (dashboard, drivers, cleanup, performance, health, tools, history, settings)
DriverPilot.exe --bios             BIOS yardımcısını aç
```

## Komut satırı (BT ekipleri)

```
dpcli info                          sistem bilgisi
dpcli scan [--json]                 sürücü taraması
dpcli update --all --dry-run        kurulacakları göster, hiçbir şey değiştirme
dpcli update --all                  önerilen güncellemeleri kur
dpcli update --id 1a2b,3c4d         belirli güncellemeleri kur
dpcli rollback <kayıt-id>           bir sürücü güncellemesini geri al
dpcli clean [--run]                 temizlenebilir alanı analiz et / temizle
dpcli driverstore [--clean]         eski sürücü paketleri
dpcli health                        sağlık kontrolü
dpcli report --out rapor.html       makine raporu (.html / .json)
dpcli repair [<kimlik>]             onarım araçları
dpcli bios [check|prepare|settings] BIOS yardımcısı
dpcli schedule install              haftalık bakım görevi (SYSTEM)
dpcli fleet <klasör>                paylaşılan klasördeki raporlardan filo özeti
dpcli install | uninstall           Program Files'a kur / kaldır
```

| Çıkış kodu | Anlamı |
|---|---|
| `0` | Başarılı / güncel |
| `2` | Güncelleme mevcut |
| `4` | Kısmi hata |
| `5` | Yönetici yetkisi gerekli |
| `87` | Geçersiz argüman |
| `3010` | Yeniden başlatma gerekli |
| `1` | Hata |

Politika dosyası, zamanlanmış görev ve Intune / SCCM / GPO ile dağıtım için: **[docs/IT-DAGITIM.md](docs/IT-DAGITIM.md)**.

## Güvenlik modeli

1. İndirmeler yalnızca izin listesindeki üretici alan adlarından ve HTTPS üzerinden yapılır; yönlendirmeden sonraki adres de yeniden denetlenir.
2. Her paket Authenticode imzası ve katalogdaki özetle doğrulanır; imzalayan yayıncı izin listesinde olmalıdır. Dell ve HP katalogları da imza denetiminden geçer.
3. BIOS ve firmware güncellemeleri varsayılan olarak kapalıdır; açıldığında en son, yalnızca şebeke gücünde ve geri yükleme noktası alınabildiyse kurulur.
4. Yükleyiciler zaman aşımında veya iptalde zorla sonlandırılmaz.
5. Temizlik hedefleri sistem kök klasörlerini (C:\, Windows, Program Files, kullanıcı profili) asla kapsayamaz; kullanımdaki sürücü paketleri ve aygıtlar silinmez.
6. Yönetici ve SYSTEM bağlamında kullanılan veri klasörü (`C:\ProgramData\DriverPilot`) yalnızca yöneticilere yazılabilir.
7. Bozuk bir politika dosyası izin verici varsayılana düşmez; işlem durdurulur.

Geliştirme sürecinde iki ayrı kod güvenliği incelemesi yapılmış, tespit edilen 25 bulgunun tamamı giderilmiştir (dış denetim değildir). Güvenlik açığı bildirimi için: **[SECURITY.md](SECURITY.md)**.

## Code signing policy (Kod imzalama politikası)

Sürüm dosyaları GitHub Actions'da, GitHub'ın sunucularında doğrudan bu depodaki kaynak koddan derlenir ([release.yml](.github/workflows/release.yml)); imzalanan her dosya bu derlemenin çıktısıdır.

Free code signing for releases is being requested from the SignPath Foundation program: *Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).* **Başvuru onaylanana kadar sürümler imzasızdır**; imzalı ilk sürüm [CHANGELOG](CHANGELOG.md)'da belirtilecektir. Kurulum ayrıntıları: [docs/KOD-IMZALAMA.md](docs/KOD-IMZALAMA.md).

| Rol | Üyeler |
|---|---|
| Committers and reviewers | [@bkayikci](https://github.com/bkayikci) |
| Approvers | [@bkayikci](https://github.com/bkayikci) |

**Privacy policy:** This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. DriverPilot yalnızca kullanıcı (veya BT yöneticisinin kurduğu zamanlanmış görev) bir tarama ya da kurulum başlattığında, sürücü kataloglarını ve paketlerini üreticilerin sunucularından indirmek için ağa bağlanır; telemetri göndermez.

## Geliştirme

Gereksinim: Windows ve .NET 10 SDK.

```
dotnet build DriverPilot.slnx
dotnet test tests/DriverPilot.Tests --filter "Category!=Live"    # birim testleri
dotnet test tests/DriverPilot.Tests --filter "Category=Live"     # üretici sunucularına bağlanan testler
.\build\publish.ps1                                              # artifacts\win-x64\ altında tek dosyalık exe'ler
```

```
src/DriverPilot.Core      Çekirdek kütüphane (arayüzden bağımsız)
  Inventory/              WMI envanteri, canlı PnP durumu, pnputil, üretici algılama
  Providers/              IDriverProvider, Windows Update, Oem/ (Dell, HP, Lenovo), Vendors/ (NVIDIA, AMD, Intel, anakart)
  Install/                Kurulum motoru, indirme, imza doğrulama, geri yükleme noktası
  Cleanup/  Tuning/  Health/  Repair/  Bios/  Scheduling/  Policy/  History/  Reports/
src/DriverPilot.App       WPF arayüzü (WPF-UI, CommunityToolkit.Mvvm)
src/DriverPilot.Cli       dpcli komut satırı aracı
tests/DriverPilot.Tests   xUnit testleri (üretici kataloglarından alınmış örnek verilerle)
```

Yeni bir sürücü kaynağı eklemek için `IDriverProvider` arayüzünü uygulayıp `ProviderRegistry.Default()` listesine ekleyin.

## Durum

**0.1.2 — önizleme sürümü.** Tarama tüm kaynaklarda çalışır; sürücü kurulumu ve geri alma gerçek donanımda (NVIDIA ekran sürücüsü) doğrulanmıştır. Dell, HP ve Lenovo katalog okuma canlı olarak test edilmiştir; bu markalarda ve AMD / Intel bileşenlerinde gerçek cihaz kurulum testleri sürmektedir. Planlanan çalışmalar: [docs/ROADMAP.md](docs/ROADMAP.md).

## Katkı

Hata bildirimleri ve öneriler için [Issues](https://github.com/bkayikci/DriverPilot/issues) bölümünü kullanın; güvenlik açıkları için lütfen [SECURITY.md](SECURITY.md)'deki yolu izleyin. Kod katkılarında yeni davranışın birim testleriyle birlikte gelmesi beklenir (`dotnet test --filter "Category!=Live"`).

## Lisans

DriverPilot [MIT Lisansı](LICENSE) ile dağıtılır. Yazılım "olduğu gibi" sunulur; sürücü ve BIOS güncellemeleri her zaman bir risk taşır, önemli sistemlerde önce yedek alın.

---

<sub>DriverPilot bağımsız bir projedir; Dell, HP, Lenovo, MSI, ASUS, NVIDIA, AMD, Intel veya Microsoft ile bağlantılı değildir ve bu şirketler tarafından desteklenmemektedir. Anılan marka adları sahiplerine aittir. Sürücü ve BIOS dosyaları DriverPilot tarafından barındırılmaz; her zaman üreticinin kendi sunucusundan indirilir.</sub>
