# Güvenlik Politikası

DriverPilot sürücü kurar ve sistem ayarlarını değiştirir; bu nedenle güvenlik açıklarını öncelikli olarak ele alıyoruz.

## Desteklenen sürümler

| Sürüm | Destek |
|---|---|
| 0.1.x (en son önizleme) | ✅ Güvenlik düzeltmeleri |
| Daha eski sürümler | ❌ |

## Açık bildirme

Lütfen güvenlik açıklarını **herkese açık issue olarak açmayın.**

Bu deponun **Security → Report a vulnerability** bölümünü (GitHub özel güvenlik açığı bildirimi) kullanın. Bildiriminize mümkünse şunları ekleyin:

- Etkilenen sürüm ve Windows sürümü
- Açığın türü ve etkisi (ör. yetki yükseltme, imza doğrulamasının atlatılması, istenmeyen dosya silme)
- Yeniden üretme adımları veya kavram kanıtı

Bildirimler mümkün olan en kısa sürede değerlendirilir; doğrulanan açıklar için düzeltme yayınlandıktan sonra bildirene (isterse) teşekkür edilir.

## Kapsam

Özellikle ilgilendiğimiz konular:

- Standart kullanıcının DriverPilot üzerinden yönetici veya SYSTEM yetkisi elde etmesi
- İmza, özet (hash) veya güvenilir kaynak denetimlerinin atlatılması
- Temizlik veya geri alma işlemlerinin hedef dışındaki dosya ya da sürücüleri silmesi
- Politika dosyasının yok sayılması

Üretici sunucularındaki (Windows Update, Dell, HP, Lenovo, NVIDIA, AMD, Intel, MSI) içerikle ilgili sorunları doğrudan ilgili üreticiye bildirin.
