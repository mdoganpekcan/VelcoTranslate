# Specification: VelcoTranslate Contextual Vision AI Hybrid Subtitle Localization

## 1. Executive Summary & Objective
Traditional OCR pipelines (WinRT OCR, RapidOCR) struggle with stylized, retro, sci-fi, and pixel fonts (e.g. *Shadowgrounds*, retro sci-fi titles) due to severed character glyphs, broken stems, and non-standard kerning. While heuristic normalizers patch specific known tokens, they cannot dynamically scale across all retro games.

The **Contextual Vision AI Hybrid Engine** bridges this gap by introducing multimodal visual translation powered by Google Gemini Vision (e.g. `gemini-2.5-flash`, `gemini-3.5-flash-lite`). It accepts cropped image frames directly from the capture engine, bypassing OCR parsing failures entirely, and translates in-game subtitles directly from pixels to colloquial Turkish.

---

## 2. Architectural Components & Contracts

### 2.1 Image Encoding & Payload Layer (`VelcoTranslate.Core.Vision`)
- **Component:** `ImageEncoder.ToJpegBase64(byte[] bgra32, int width, int height, int quality = 75)`
- **Design:** Zero-copy or pooled memory stream converting raw BGRA buffers into lightweight JPEG (< 15 KB).
- **Performance Budget:** Encoding latency < 3 ms on CPU.

### 2.2 Multimodal Provider (`GeminiTranslationProvider`)
- Complete the implementation of `TranslateImageAsync(string base64Image, string sourceLanguage, string targetLanguage, CancellationToken ct)`.
- **Payload Schema:**
  ```json
  {
    "contents": [
      {
        "parts": [
          {
            "inline_data": {
              "mime_type": "image/jpeg",
              "data": "<BASE64_BYTES>"
            }
          },
          {
            "text": "You are a professional video game localizer. Read the dialogue or subtitle text visible in this game screenshot and translate it into natural, colloquial Turkish. Return ONLY the translated Turkish text. If no text or only HUD numbers are visible, return nothing."
          }
        ]
      }
    ],
    "generationConfig": {
      "temperature": 0.2,
      "maxOutputTokens": 200
    }
  }
  ```
- **Security & Privacy:**
  - Header-based API key transport (`x-goog-api-key`), API keys redacted from logs.
  - Privacy consent requirement (`VisionPrivacyConsentAccepted`).
  - Persistent daily quota tracker (`DailyVisionRequestLimit`, default 100).

### 2.3 Translation Orchestrator (`TranslationManager`)
- Interface update: Add `Task<TranslationResult> TranslateImageAsync(byte[] bgraPixels, int width, int height, string sourceLanguage, string targetLanguage, CancellationToken ct)`.
- Caching: Hash the visual mask/pixels (e.g. perceptual hash or fast xxHash) to query SQLite/Memory cache before firing HTTP requests.

### 2.4 Hybrid Pipeline Integration (`TranslationEngine`)
- **Execution Modes:**
  1. `OcrOnly` (Standard high-frequency loop).
  2. `VisionHybrid` (Triggered on significant visual frame change via `FrameDiffDetector` when OCR produces low confidence or user designates retro profile).
  3. `VisionOnDemand` (Dedicated hotkey/snip triggering instant visual translation).
- **Loop Flow in Hybrid Mode:**
  1. Capture region BGRA -> check `FrameDiffDetector.HasSignificantChange()`.
  2. If changed -> Encode JPEG base64.
  3. Dispatch to `TranslationManager.TranslateImageAsync()`.
  4. Emit `SubtitleTranslatedWithBounds` -> Subtitle overlay window renders Turkish text.

### 2.5 UI / Settings Integration (`VelcoTranslate.App`)
- Toggle in Game Profile: `EnableVisionAi (Hibrit Vision AI Modu)`.
- Daily Quota Counter indicator on HUD/Settings: `[Vision: 14/100]`.
- First-run Privacy Consent Prompt: Dialog explaining image transmission to Google Gemini API.

---

## 3. Non-Functional Requirements & Guardrails
- **Zero UI Freezes:** All network and encoding operations must run strictly on background thread pool (`ConfigureAwait(false)`).
- **Latency Budget:** Full visual translation roundtrip < 800 - 1200 ms via Gemini Flash.
- **Fail-Safe Fallback:** If Vision API times out (watchdog 3.5s) or quota is exceeded, gracefully fall back to local OCR without crashing.
- **Test Coverage:** 100% offline unit tests using `FakeHandler` verifying consent blocks, quota exhaustion, payload serialization, and image encoding.
