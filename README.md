# 🎮 VelcoTranslate v2.0.0

![Sürüm: v2.0.0](https://img.shields.io/badge/Sürüm-v2.0.0-00E5FF.svg)
![Lisans: MIT](https://img.shields.io/badge/Lisans-MIT-blue.svg)
![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-purple.svg)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-lightgrey.svg)
![Çevrimdışı & Bulut](https://img.shields.io/badge/Çeviri-Ollama%20%2B%20CTranslate2%20%2B%20Gemini%20%2B%20DeepL-emerald.svg)

**VelcoTranslate**, Türkçe dil desteği olmayan PC oyunları için geliştirilmiş; **Canlı OCR Altyazı Katmanı (Overlay)**, **Yerel LLM (Ollama / LM Studio)**, **Çoklu Motor Statik Oyun Yaması**, **Tek Tıkla Unity BepInEx + XUnity Kurulumu** ve **%100 Çevrimdışı CTranslate2 (NLLB-200) Yama Motoru** özelliklerini modern **Obsidian-Anthracite** arayüzde birleştiren açık kaynaklı Windows masaüstü uygulamasıdır.

---

## ✨ v2.0.0 Öne Çıkan Özellikler

### 1. 👻 Canlı Altyazı Katmanı (Live Ghost Overlay)
* **4 Modern Altyazı Stili & Akıllı Maskeleme:** `ObsidianCinema`, `NetflixClean`, `SoftMask` ve `Custom` presetleri; satır bazlı dar maskeleme, oyun fontu boyutunu otomatik eşleme, mikro-sığdırma (`±px`) ve arka plan rengine uyum sağlayan **Chameleon Adaptive Mask**.
* **Multi-ROI (Çoklu Bölge Takibi):** Alt yazı bölgesiyle birlikte üst görev/ipucu/HUD kutusu için **2. bağımsız bölge** ve ikinci overlay penceresi.
* **Bağlam Hafızalı Çeviri:** Son `4` repliği (`45 sn` TTL) LLM/Gemini sağlayıcılarına bağlam olarak vererek zamir ve hitap (*sen/siz*) tutarlılığını korur.
* **Anlık Bölge Çevirisi (`[F7]` Snip-to-Translate):** Ana altyazı kutusunu bozmadan envanter, mektup veya PDA yazılarını tek kısayolla anlık seçip çevirir.
* **Diyalog Geçmişi Çekmecesi (`[F11]`):** Son `50` çeviriyi canlı arama ve tek tıkla kopyalama ile gösterir (`WDA_EXCLUDEFROMCAPTURE` ile OCR'dan gizlenir).
* **Akıllı Sorun Teşhisi:** *Exclusive Fullscreen* kaynaklı siyah kare veya yakalama hatası algılandığında *Çerçevesiz Tam Ekran (Borderless)* önerisi sunar.
* **Global Kısayollar:** `[F7]` Anlık Alan Çevirisi • `[F8]` Başlat/Durdur • `[F9]` Bölge Seç • `[F10]` Katmanı Gizle/Göster • `[F11]` Diyalog Geçmişi.

### 2. 🦙 Yerel LLM (Ollama / LM Studio) & Akıllı Sağlayıcı Sağlığı
* **Otomatik Model Tarama & Doğrulanmış Arama Kutusu:** Tek tıkla Ollama (`11434`) veya LM Studio (`1234`) bağlantısı, `/v1/models` taraması ve yalnızca kurulu modellerden güvenli arama/seçim.
* **Donanıma Göre Önerilen Modeller & Tek Tık Kurulum (`ollama pull`):**
  * `translategemma:4b` *(Önerilen — Oyun İçi • 4–8 GB VRAM • ~3.3 GB)*
  * `gemma3:4b` *(Dengeli — Genel • 6–8 GB VRAM • ~3.3 GB)*
  * `translategemma:12b` *(Yüksek Kalite — Toplu Yama • 12+ GB VRAM • ~8.1 GB)*
* **Canlı Sağlayıcı Sağlığı & Otomatik Rota:** Son `10` isteğin ortalama gecikmesi ve başarı oranını izler; ardışık `3` hata veren sağlayıcıyı `30 sn` yedeğe alarak otomatik rotasyon yapar.

### 3. 🛠️ Statik Oyun Yaması (Static Game Patcher)
* **Desteklenen Oyun Motorları & Formatlar:**
  * **RPG Maker MV / MZ** (`www/data/*.json`, `data/*.json` — `\N[n]`, `\C[n]` kodları korumalı)
  * **Ren'Py** (`game/*.rpy`, `game/tl/*.rpy` — `[var]`, `{tag}`, `%s` ve girinti korumalı)
  * **Frozenbyte** (`.fbz` arşivleri + çok satırlı HTML/PDA/geliştirme blokları — ör. *Shadowgrounds*)
  * **CryEngine** (`.pak` + binary `CryXmlB` — ör. *Sniper Ghost Warrior 2*)
  * **Unreal Engine 3** (`Localization/INT/*.int` — ör. *Outlast*)
  * **Unreal Engine 4 / 5** (`.locres` binary yerelleştirme)
  * **Genel Metin Codec'leri:** JSON, XML (karma içerik & CDATA korumalı), CSV, PO, TXT
* **Geniş Sağlayıcı Seçimi:** Yama ekranında Gemini, Yerel LLM (toplu yama destekli), Çevrimdışı CTranslate2, DeepL ve Google Web için özel alt paneller.
* **🛡️ Anti-Cheat Koruması (Fail-Closed):** EasyAntiCheat (EAC), BattlEye, Vanguard, Tencent ACE ve GameGuard imzası tespit edildiğinde dosya yazımını otomatik engeller.
* **↩️ SHA-256 Yedekli Geri Alma:** Her dosya `.velcobak` ve `.velcopatch_manifest.json` ile yedeklenir; tek tıkla orijinale dönülür.

### 4. 🎮 Tek Tıkla Unity BepInEx + XUnity.AutoTranslator Kurulumu
* Mono ve IL2CPP (`x64` / `x86`) Unity oyunlarını PE başlığından otomatik algılar.
* Resmi **BepInEx** ve **XUnity.AutoTranslator** sürümlerini HTTPS ile indirir, Türkçe `AutoTranslatorConfig.ini` ve **Türkçe Yedek Font (`Segoe UI` + `ForceUIResizing`)** yapılandırmasını hazırlar.

### 5. 🧠 %100 Çevrimdışı CTranslate2 + NLLB-200 Motoru
* API anahtarı veya internet gerektirmeden `NLLB-200-distilled-600M (INT8)` modelini izole `%LocalAppData%\VelcoTranslate\OfflineEngine\` altında çalıştırır.

### 6. 📦 `.velcopack` Paketleri, Profil Sözlüğü & Güncelleyici
* **Paylaşılabilir `.velcopack` Paketleri:** GZip sıkıştırmalı çeviri önbelleği dışa/içe aktarma (`0 ms` anında çeviri).
* **Profil Bazlı Sözlük (`GlossaryEditorDialog`):** Karakter ve oyun terimlerini korur; hem canlı çeviride hem statik yamada uygulanır.
* **Uygulama İçi Güncelleme Kontrolü:** GitHub Releases üzerinden bloklamayan sürüm kontrolü.

### 7. 🌐 Çoklu Gemini Model Rotasyonu & Güvenlik
* `HTTP 429` / `503` veya zaman aşımı durumunda `gemini-2.5-flash`, `gemini-2.5-flash-lite`, `gemini-2.0-flash`, `gemini-flash-lite-latest` havuzunda otomatik rotasyon ve izole fallback bütçesi.
* API anahtarları **Windows Credential Manager** kasasında şifrelenir; `SecretRedactor` loglarda tüm anahtarları maskeler.

---

## 🏗️ Proje Yapısı

```text
VelcoTranslate/
├── src/
│   ├── VelcoTranslate.Core/       # OCR, Patching, Unity, Fonts, CTranslate2, LocalLLM, Security
│   └── VelcoTranslate.App/        # Obsidian WPF Arayüzü, Ghost Overlay, PatcherView, Dialogs
├── tools/
│   └── ctranslate2-sidecar/       # Loopback-only (127.0.0.1) CTranslate2 HTTP sidecar
├── tests/
│   └── VelcoTranslate.Tests/      # 439+ xUnit Birim Testi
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
* Tüm üçüncü parti marka ve ürün adları (Google Gemini, DeepL, OpenAI, Ollama, Unity, BepInEx, XUnity.AutoTranslator, Unreal Engine, CryEngine, Frozenbyte, RPG Maker, Ren'Py, Meta NLLB-200, CTranslate2) kendi hak sahiplerine aittir.

---

## 📄 Lisans

Bu proje [MIT Lisansı](LICENSE) ile lisanslanmıştır.
