# Tasks: Contextual Vision AI Hybrid Subtitle Localization

- [ ] **Task 1: Core Image Encoding Layer (`ImageEncoder`)**
  - Implement `ImageEncoder.ToJpegBase64(byte[] bgra, int width, int height, int quality = 75)` in `VelcoTranslate.Core.Vision`.
  - Add unit tests in `VisionAndFilterTests.cs` verifying valid JPEG header, non-empty base64 string, and handling of empty/corrupt buffers.
  - Acceptance Criteria: `dotnet test` PASS with zero allocations on invalid input.

- [ ] **Task 2: Gemini Multimodal Vision API Implementation**
  - Complete `GeminiTranslationProvider.TranslateImageAsync` with actual `inline_data` JPEG payload, system instructions, and temperature config.
  - Implement quota decrement and date rollover persistence in `AppSettings`.
  - Add offline unit tests in `GeminiHardeningTests.cs` with `FakeHandler` verifying payload JSON structure, successful response parsing, and error redaction.
  - Acceptance Criteria: Unit tests assert correct JSON multipart format sent to Gemini endpoint.

- [ ] **Task 3: TranslationManager & ITranslationProvider Orchestration**
  - Expose `TranslateImageAsync` in `ITranslationProvider` and implement orchestrator in `TranslationManager`.
  - Add visual caching (cache key based on hash of compressed image or text response).
  - Add unit tests verifying cache hits avoid duplicate Vision HTTP calls.
  - Acceptance Criteria: Second identical image query returns in 0 ms from cache.

- [ ] **Task 4: TranslationEngine Hybrid Execution Flow**
  - Add `VisionAiEnabled` property in `GameProfile`.
  - In `TranslationEngine.OcrCaptureLoopAsync`, when `VisionAiEnabled` is true, pipe changed frame BGRA directly to `TranslationManager.TranslateImageAsync`.
  - Ensure overlay timing, TTS invocation, and self-OCR suppression are properly triggered on Vision success.
  - Add unit tests in `AdvancedFeaturesTests.cs` verifying hybrid flow execution.
  - Acceptance Criteria: `TranslationEngine` fires `SubtitleTranslated` when given valid image frames.

- [ ] **Task 5: UI Controls & Privacy Consent Dialog**
  - Add "Bağlamsal Vision AI Modu" CheckBox in Game Profile settings.
  - Add privacy confirmation dialog before first enabling Vision AI (`VisionPrivacyConsentAccepted = true`).
  - Display daily usage counter badge in UI (`[Vision: X/100]`).
  - Acceptance Criteria: Setting persists across app restart in `AppSettings.json`.

- [ ] **Task 6: Full Verification, Clean Build & Release Packaging**
  - Run full test suite: `dotnet test VelcoTranslate.slnx --filter "Category!=Benchmark&Category!=Integration"`.
  - Clean intermediate `bin` and `obj` folders.
  - Publish Release executable to `publish/VelcoTranslate.App.exe`.
  - Git commit with descriptive message.
  - Acceptance Criteria: 130+ unit tests PASS, single executable produced.
