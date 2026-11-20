# 🎮 VelcoTranslate

> **Gerçek Zamanlı, Düşük Gecikmeli ve Ücretsiz PC Oyun Altyazı Çeviri Overlay Uygulaması**  
> Türkçe dil desteği olmayan PC oyunlarında altyazıları ekrandan anlık okuyup (< 250–350 ms), donanımı yormadan (CPU < %2, GPU ≈ %0, RAM < 80 MB) oyunun üzerine Türkçe yansıtır.

---

## ⚡ Temel Özellikler

* **🚀 Sıfır GPU Yükü & WinRT OCR:** Windows 10/11 yerleşik `Windows.Media.Ocr` motoru ile tamamen yerel ve çevrimdışı OCR (15–30 ms).
* **🛡️ 3D Hareketli Arka Plan Koruması (Luminance Threshold & Frame Diff):** Beyaz ve sarı/amber altyazılar renk eşiğiyle filtrelenir; 3D arka plan siyaha bastırılır. Altyazı değişmediyse OCR hiç tetiklenmez.
* **✍️ Daktilo (Typewriter) Koruması:** RPG oyunlarında harf harf beliren akan altyazıları Levenshtein benzerlik algoritması ve 140 ms kararlılık kilidiyle sönümler.
* **👻 Hayalet Katman (Ghost Overlay & `WDA_EXCLUDEFROMCAPTURE`):**
  * `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOPMOST` ile fare tıklamaları doğrudan oyuna geçer.
  * `WDA_EXCLUDEFROMCAPTURE` sayesinde altyazı katmanı ekran yakalayıcıdan gizlenir (kendi kendini okumaz).
* **🌐 Çoklu Çeviri Motoru:**
  * Birincil: Ücretsiz Google Translate Web API
  * Otomatik Yedek: MyMemory Web Fallback
  * Opsiyonel AI: OpenAI / OmniRoute / Gemini uyumlu endpoint desteği
  * v1.5 Hazırlığı: Lokal CTranslate2 / MarianMT HTTP sidecar entegrasyonu
* **💾 0 ms Önbellek:** Bellek içi LRU Cache + disk önbelleği ile tekrarlanan oyun diyalogları 0 ms gecikmeyle anında ekrana gelir.
* **🎯 Sürükle-Seç ROI:** Oyun ekranında altyazı kutusunu fareyle çizip kaydetme.
* **⌨️ Global Kısayollar:**
  * `[F8]` Canlı çeviriyi Başlat / Durdur
  * `[F9]` Tek Seferlik Çevir (Oyun içi kitaplar, mektuplar ve eşya açıklamaları için)
  * `[F10]` Katmanı Gizle / Göster

---

## 🏗️ Mimari & Proje Yapısı

```
VelcoTranslate/
├── src/
│   ├── VelcoTranslate.Core/       # OCR, Luminance, Levenshtein, Providers, Caching
│   └── VelcoTranslate.App/        # WPF Modern Dark UI, Overlay, ROI Selector, Hotkeys
├── tests/
│   └── VelcoTranslate.Tests/      # xUnit Otomatik Birim Testleri (14/14 PASS)
└── VelcoTranslate.sln
```

---

## 🚀 Çalıştırma ve Derleme

```powershell
# Bağımlılıkları derle ve testleri çalıştır:
dotnet test

# Uygulamayı çalıştır:
dotnet run --project src/VelcoTranslate.App/VelcoTranslate.App.csproj
```
