# Değişiklik Günlüğü

Bu projedeki önemli değişiklikler bu dosyada belgelenir. Biçim [Keep a Changelog](https://keepachangelog.com/tr-TR/1.1.0/) esas alınarak hazırlanmıştır; sürüm numaraları [Semantic Versioning](https://semver.org/lang/tr/) kurallarını izler.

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
