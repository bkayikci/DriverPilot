# Değişiklik Günlüğü

Bu projedeki önemli değişiklikler bu dosyada belgelenir. Biçim [Keep a Changelog](https://keepachangelog.com/tr-TR/1.1.0/) esas alınarak hazırlanmıştır; sürüm numaraları [Semantic Versioning](https://semver.org/lang/tr/) kurallarını izler.

## [0.1.2] — 2026-12-11

### Değişenler
- **Kurulum ilerlemesi her kartta:** her güncellemenin kartında o anki adım (Sırada / İndiriliyor %45 / İmza doğrulanıyor / Açılıyor / Kuruluyor) ve indirme çubuğu görünür; bir güncelleme biter bitmez kartında ✓ Kuruldu, ✗ Başarısız ya da Atlandı yazar. Artık İşlem günlüğüne bakmak gerekmez.
- HP, Dell ve Lenovo indirmelerinde de yüzde gösteriliyor.
- İşlem günlüğünde indirme yüzdesi tek satırda güncelleniyor; `dpcli install` her sonucu ✓/✗ ile anında yazıyor.

## [0.1.1] — 2026-12-09

### Düzeltilenler
- **HP SoftPaq kurulumu:** yeni SoftPaq paketleri dosyaları eksiksiz açtığı halde 1168 çıkış kodu döndürüyordu ve tüm HP güncellemeleri "SoftPaq açılamadı" hatasıyla başarısız oluyordu. Paket açıldıysa bu kod artık başarılı sayılıyor ve kuruluma devam ediliyor.
- **Geri yükleme noktası:** Sistem Koruması kapalıysa ya da grup ilkesiyle kapatılmışsa bu, anlaşılır bir mesajla bildiriliyor; boş mesajlı COM/WMI hatalarında HRESULT loglanıyor.

### Değişenler
- Sürücü tarama ve kurulum sırasında ilerleme görünür hale getirildi.
- Proje MIT lisansıyla yayınlandı.

## [0.1.0] — 2026-12-02

İlk önizleme sürümü.

### Eklenenler
- **Donanım envanteri:** WMI ve canlı PnP durumuyla aygıt ve sürücü listesi; Dell / HP / Lenovo platform kimliği, toplama PC ve sanal makine algılama.
- **Sürücü kaynakları:** Windows Update, Dell, HP, Lenovo, NVIDIA, AMD, Intel; ASUS ve MSI anakart BIOS bildirimleri.
- **Kurulum motoru:** geri yükleme noktası, sürücü yedeği, Authenticode + özet doğrulaması, kurulum sonucunun aygıt üzerinden doğrulanması, tek tıkla geri alma.
- **Temizlik:** geçici dosyalar ve önbellekler, eski sürücü paketleri, bağlı olmayan aygıt kayıtları.
- **Performans ve sağlık:** geri alınabilir ayarlar, başlangıç programları, sağlık kontrolleri ve HTML / JSON raporlar.
- **Onarım araçları:** SFC, DISM, Windows Update sıfırlama, DNS, yazıcı kuyruğu, sürücü yedekleme / geri yükleme.
- **MSI BIOS yardımcısı:** paket denetimi, USB hazırlama, güncelleme öncesi / sonrası ayar karşılaştırması.
- **BT araçları:** `dpcli` komut satırı, politika dosyası, zamanlanmış bakım görevi, filo raporu, Program Files kurulumu.

### Bilinen sınırlamalar
- Dosyalar kod imzalı değildir; SmartScreen uyarısı görülebilir.
- Arayüz yalnızca Türkçedir.
- Dell, HP ve Lenovo cihazlarda gerçek kurulum testleri sürmektedir.
- MSI masaüstü anakartlarda BIOS, MSI'nin desteklediği yöntemle (M-Flash) güncellenir; DriverPilot BIOS'a doğrudan yazmaz.
