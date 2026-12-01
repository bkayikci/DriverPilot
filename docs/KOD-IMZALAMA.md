# Kod imzalama kurulumu (SignPath Foundation)

Bu belge, sürüm dosyalarının SignPath Foundation'ın ücretsiz açık kaynak programıyla nasıl imzalanacağını anlatır. Derleme ve imzalama [`.github/workflows/release.yml`](../.github/workflows/release.yml) iş akışında hazırdır; SignPath ayarları yapılmadığı sürece sürümler **imzasız** yayınlanır.

## 1. Ön koşullar (SignPath Foundation şartları)

Kaynak: <https://signpath.org/terms>

- [x] OSI onaylı açık kaynak lisans (MIT) — [LICENSE](../LICENSE)
- [x] İmzalanacak dosyalar projenin kendi kaynak kodundan, GitHub'ın barındırdığı çalıştırıcılarda derlenir
- [x] Proje sayfasında **"Code signing policy"** bölümü, ekip rolleri ve gizlilik beyanı — [README](../README.md#code-signing-policy-kod-imzalama-politikası)
- [x] İmzalanan dosyalarda ürün adı `DriverPilot`, ürün sürümü her derlemede verilen sürüm (`Directory.Build.props`, `IncludeSourceRevisionInInformationalVersion=false`)
- [x] Proje imzalanacak biçimde zaten yayınlanmış (v0.1.0)
- [ ] **GitHub hesabında iki adımlı doğrulama (MFA) açık** — Settings → Password and authentication
- [ ] SignPath hesabında da MFA açık (hesap oluşturulduktan sonra)

## 2. Başvuru

1. <https://signpath.org/apply> adresinden başvurun. Proje bilgileri:
   - Depo: `https://github.com/bkayikci/DriverPilot`
   - Lisans: MIT
   - Derleme: GitHub Actions (`windows-latest`), `.github/workflows/release.yml`
   - İmzalanacak dosyalar: `DriverPilot.exe`, `dpcli.exe` (Authenticode)
2. Onaylanınca SignPath, kuruluşunuz için bir **organization** ve proje oluşturur. Sertifikada yayıncı olarak **SignPath Foundation** görünür.

## 3. SignPath tarafındaki ayarlar

Kaynak: <https://docs.signpath.io/trusted-build-systems/github>

1. Organization ayarlarında hazır **GitHub.com** trusted build system'i ekleyin ve projeye bağlayın.
2. Projenin **artifact configuration** bölümüne [`.signpath/artifact-configuration.xml`](../.signpath/artifact-configuration.xml) içeriğini yapıştırın.
3. Bir **signing policy** oluşturun (ör. `release-signing`); onaylayıcı (approver) olarak kendinizi ekleyin.
4. İmza isteği gönderebilen bir kullanıcı için **API token** oluşturun.

## 4. GitHub deposundaki ayarlar

Settings → Secrets and variables → Actions:

| Tür | Ad | Değer |
|---|---|---|
| Secret | `SIGNPATH_API_TOKEN` | SignPath API token'ı |
| Variable | `SIGNPATH_ORGANIZATION_ID` | SignPath organization kimliği |
| Variable | `SIGNPATH_PROJECT_SLUG` | Proje kısa adı (ör. `DriverPilot`) |
| Variable | `SIGNPATH_SIGNING_POLICY_SLUG` | İmza politikası kısa adı (ör. `release-signing`) |

`SIGNPATH_API_TOKEN` tanımlandığı anda iş akışı imzalamayı kendiliğinden başlatır.

## 5. Sürüm yayınlama

```
git tag v0.2.0
git push origin v0.2.0
```

İş akışı: testler → derleme (sürüm etiketten alınır) → imzasız dosyaların yüklenmesi → SignPath imza isteği (onaylayıcının SignPath'te onaylaması beklenir, en fazla 10 dk) → imzaların `Get-AuthenticodeSignature` ile doğrulanması → zip + SHA-256 değerleriyle GitHub sürümü. Sürüm notları `CHANGELOG.md`'deki ilgili bölümden alınır; yeni sürüm etiketlemeden önce CHANGELOG'a `## [0.2.0] — tarih` bölümü ekleyin.

## Notlar

- İmza, SmartScreen uyarısını ilk günden kaldırmaz; itibar indirme sayısıyla oluşur. İmza, uyarıda "bilinmeyen yayıncı" yerine yayıncı adını gösterir ve kurumsal ortamlarda yayıncıya göre izin kuralı yazılmasını sağlar.
- Yayıncı adının proje veya kişi adı olması isteniyorsa alternatif: Azure Artifact Signing (eski adı Trusted Signing) ya da bir sertifika sağlayıcısından OV kod imzalama sertifikası. `build/publish.ps1 -Sign -CertThumbprint ...` yerel imzalamayı destekler.
