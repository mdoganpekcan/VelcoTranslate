# 🎮 VelcoTranslate

![Lisans: MIT](https://img.shields.io/badge/Lisans-MIT-blue.svg)
![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-purple.svg)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-lightgrey.svg)
![Çevrimdışı & Bulut](https://img.shields.io/badge/Çeviri-CTranslate2%20%2B%20Gemini%20%2B%20DeepL-emerald.svg)

**VelcoTranslate**, Türkçe dil desteği olmayan PC oyunları için geliştirilmiş; **Canlı OCR Altyazı Katmanı (Overlay)**, **Çoklu Motor Statik Oyun Yaması**, **Tek Tıkla Unity BepInEx + XUnity Kurulumu** ve **%100 Çevrimdışı CTranslate2 (NLLB-200) Yama Motoru** özelliklerini tek çatı altında birleştiren açık kaynaklı Windows masaüstü uygulamasıdır.

---

## ✨ Öne Çıkan Özellikler

### 1. 👻 Canlı Altyazı Katmanı (Live Ghost Overlay)
* **Çift OCR Motoru:** Windows yerleşik `Windows.Media.Ocr` (WinRT) ve yüksek doğruluklu yerel `RapidOCR` (ONNX) desteği.
* **Hayalet Katman (`WDA_EXCLUDEFROMCAPTURE`):** Fare tıklamalarını doğrudan oyuna geçirir (`WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOPMOST`) ve ekran yakalayıcıdan kendi altyazısını gizler.
* **Daktilo & 3D Arka Plan Koruması:** Akan diyalogları kararlılık kilidiyle sönümler; çerçeve farkı (frame diff) ile değişiklik yoksa CPU/GPU tüketmez.
* **Global Kısayollar:** `[F8]` Başlat/Durdur • `[F9]` Tek Seferlik Çeviri • `[F10]` Katmanı Gizle/Göster.

### 2. 🛠️ Statik Oyun Yaması (Static Game Patcher)
* **Desteklenen Oyun Motorları & Formatlar:**
  * **Frozenbyte** (`.fbz` arşivleri + çok satırlı HTML/PDA/geliştirme blokları — ör. *Shadowgrounds*)
  * **CryEngine** (`.pak` + binary `CryXmlB` — ör. *Sniper Ghost Warrior 2*)
  * **Unreal Engine 3** (`Localization/INT/*.int` — ör. *Outlast*)
  * **Unreal Engine 4 / 5** (`.locres` binary yerelleştirme)
  * **Genel Metin Codec'leri:** JSON, XML (karma içerik & CDATA korumalı), CSV, PO, TXT
* **🛡️ Anti-Cheat Koruması (Fail-Closed):** EasyAntiCheat (EAC), BattlEye, Vanguard, Tencent ACE ve GameGuard imzası tespit edildiğinde dosya yazımını otomatik engeller.
* **↩️ SHA-256 Yedekli Geri Alma:** Her dosya `.velcobak` ve `.velcopatch_manifest.json` ile yedeklenir; tek tıkla orijinale dönülür.

### 3. 🎮 Tek Tıkla Unity BepInEx + XUnity.AutoTranslator Kurulumu
* Mono ve IL2CPP (`x64` / `x86`) Unity oyunlarını PE başlığından otomatik algılar.
* Resmi **BepInEx** ve **XUnity.AutoTranslator** sürümlerini HTTPS ile indirir, Türkçe `AutoTranslatorConfig.ini` ve **Türkçe Yedek Font (`Segoe UI` + `ForceUIResizing`)** yapılandırmasını hazırlar, manifest takibiyle kullanıcı modlarına dokunmadan kaldırılabilir.

### 4. 🧠 %100 Çevrimdışı CTranslate2 + NLLB-200 Motoru
* API anahtarı veya internet gerektirmeden `NLLB-200-distilled-600M (INT8)` modelini izole `%LocalAppData%\VelcoTranslate\OfflineEngine\` altında çalıştırır.
* Yama sırasında otomatik başlar; yama bitince (veya iptal/kapanışta) otomatik durup RAM'i serbest bırakır.

### 5. 🌐 Çoklu Gemini Model Rotasyonu & Canlı Kota Paneli
* Hız limiti veya geçici servis hatası (`HTTP 429` / `503`) geldiğinde beklemeden otomatik olarak yedek ücretsiz Gemini Flash modellerine (`gemini-2.5-flash` → `gemini-2.5-flash-lite` → `gemini-2.0-flash` → ...) geçiş yapar ve canlı kota durumunu gösterir.

### 6. 🔤 Türkçe Font Uyumluluğu
* Saf C# TrueType/OpenType (`cmap` Format 4/12) glif analizörü ile eksik Türkçe karakterleri (`ğ, Ğ, ş, Ş, ı, İ, ö, Ö, ü, Ü, ç, Ç`) tespit eder; isteğe bağlı olarak yedekli sistem fontuyla değiştirir.
* Eski bitmap fontlu oyunlarda (ör. *Shadowgrounds*, *Outlast*) bozuk karakter olmaması için **ASCII Uyumluluk Modu (`ş→s, ğ→g, ı→i`)** otomatik önerilir.

### 7. 🔐 Güvenlik & Gizlilik
* API anahtarları ayar dosyasında düz metin tutulmaz; **Windows Credential Manager** kasasında şifrelenir (ek olarak `VELCO_GEMINI_API_KEY`, `VELCO_DEEPL_API_KEY`, `VELCO_OPENAI_API_KEY` ortam değişkenleri desteklenir).
* Merkezi `SecretRedactor` log dosyalarına yazılmadan önce tüm API anahtarlarını ve token'ları maskeler.

---

## 🏗️ Proje Yapısı

```text
VelcoTranslate/
├── src/
│   ├── VelcoTranslate.Core/       # OCR, Patching, Unity, Fonts, CTranslate2, Security
│   └── VelcoTranslate.App/        # WPF Koyu Tema Arayüzü, Ghost Overlay, PatcherView
├── tools/
│   └── ctranslate2-sidecar/       # Loopback-only (127.0.0.1) CTranslate2 HTTP sidecar
├── tests/
│   └── VelcoTranslate.Tests/      # xUnit Birim Testleri
└── .github/workflows/             # Gitleaks gizli anahtar taraması
```

---

## 🚀 Derleme ve Test

```powershell
# Çevrimdışı birim testlerini çalıştır:
dotnet test --filter "Category!=Benchmark&Category!=Integration"

# Temiz Release derlemesi al (publish/ klasörüne):
dotnet publish "src\VelcoTranslate.App\VelcoTranslate.App.csproj" -c Release -r win-x64 --self-contained false -o "publish"
```

---

## ⚠️ Yasal Uyarı (Legal Disclaimer)

* Bu depo **hiçbir telifli oyun dosyası, oyun arşivi, üçüncü parti ikili araç veya yapay zeka model ağırlığı barındırmaz**.
* **VelcoTranslate**, yalnızca kullanıcının **yasal olarak sahip olduğu** oyunlarda **ticari olmayan kişisel kullanım**, erişilebilirlik ve yerel dil desteği amacıyla geliştirilmiştir.
* Çevrimiçi çok oyunculu veya Anti-Cheat korumalı oyunlarda dosya değişikliği risklidir; VelcoTranslate Anti-Cheat imzası tespit ettiğinde yama işlemini engeller. Üçüncü parti API (Gemini, DeepL, OpenAI) kullanım koşulları ve oyun dosyası değişikliklerinin sorumluluğu kullanıcıya aittir.
* Tüm üçüncü parti marka ve ürün adları (Google Gemini, DeepL, OpenAI, Unity, BepInEx, XUnity.AutoTranslator, Unreal Engine, CryEngine, Frozenbyte, Meta NLLB-200, CTranslate2) kendi hak sahiplerine aittir.

---

## 📄 Lisans

Bu proje [MIT Lisansı](LICENSE) ile lisanslanmıştır.
