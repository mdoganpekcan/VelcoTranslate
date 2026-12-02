# Tasks: VelcoTranslate v2.0 — Feature Expansion Roadmap

## Prerequisite Checkpoint

- [x] **Task 0: Commit Existing Local Work (Subtitle Overlay Redesign + Gemini Timeout Fix)**
  - Verify `dotnet test VelcoTranslate.slnx --filter "Category!=Benchmark&Category!=Integration"` passes (`412/412`).
  - Stage and commit all current uncommitted changes on `main` (Subtitle Overlay Redesign Option B + Gemini rotation/thinkingBudget & per-provider timeout fix) with clean English commit message(s).
  - Acceptance Criteria: `git status` is clean before starting Phase 1; all 412 existing unit tests pass.

---

## Phase 1 — In-Game Experience & Overlay Core

- [x] **Task 1.1: Context-Aware Sliding Window Translation (`VelcoTranslate.Core`)**
  - Create `src/VelcoTranslate.Core/Text/DialogueContextBuffer.cs` (thread-safe ring buffer, default capacity `4`, `45s` TTL).
  - Add `IContextAwareTranslationProvider` in `src/VelcoTranslate.Core/Translation/ITranslationProvider.cs` and implement it in `GeminiTranslationProvider.cs` and `OpenAiCompatibleTranslationProvider.cs`.
  - Add `bool EnableDialogueContext { get; set; } = true;` to `GameProfile.cs` and wire `DialogueContextBuffer` into `TranslationEngine.cs` (auto-clear on profile switch / stop).
  - Acceptance Criteria: Offline unit tests verify ring capacity, 45s TTL pruning, context prompt inclusion in Gemini/OpenAI providers, and zero regression for non-context providers.

- [x] **Task 1.2: Subtitle History Drawer & `F11` Hotkey (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Create `src/VelcoTranslate.Core/Text/SubtitleHistoryBuffer.cs` (capacity `50`, thread-safe).
  - Add `GlobalHotkeyAction.ToggleHistory` (`VK_F11`) to `src/VelcoTranslate.Core/Interop/GlobalHotkeyService.cs` preserving zero-allocation polling.
  - Create `src/VelcoTranslate.App/Views/SubtitleHistoryWindow.xaml` and `.xaml.cs` (Obsidian theme, `WDA_EXCLUDEFROMCAPTURE`, search filter, click-to-copy, clear) and wire `F11` + UI button in `MainWindow`.
  - Acceptance Criteria: Unit tests verify history buffer cap/FIFO ordering and `F11` hotkey debounce; window builds cleanly and excludes itself from screen capture.

- [x] **Task 1.3: Smart Capture Diagnostics & Exclusive Fullscreen Warning (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Add consecutive black-frame / WGC failure / GDI fallback tracking and debounced `CaptureDiagnosticWarning` event (`30s` cooldown) to `src/VelcoTranslate.Core/Engine/TranslationEngine.cs`.
  - Display a non-blocking, dismissible Borderless Fullscreen advice banner in `SubtitleOverlayWindow` and `MainWindow` status area.
  - Acceptance Criteria: Unit tests verify cooldown debouncing and threshold triggering without false positives during normal idle frames.

- [ ] **Task 1.4: Snip-to-Translate (`F7`) Instant Region Translation (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Add `GlobalHotkeyAction.SnipTranslate` (`VK_F7`) to `GlobalHotkeyService.cs`.
  - Add one-shot `SnipOnly` mode to `RoiSelectorWindow` (returns bounds without altering active `GameProfile` ROI).
  - Create `src/VelcoTranslate.App/Views/SnipResultWindow.xaml` and `.xaml.cs` (`WDA_EXCLUDEFROMCAPTURE`, `Esc`/click-outside dismiss, copy button, 8s auto-hide) and wire single-shot capture + OCR/translation in `MainWindow` / `TranslationEngine`.
  - Acceptance Criteria: `F7` hotkey unit tests pass; snipping translates arbitrary screen text without modifying the main subtitle ROI.

- [ ] **Task 1.5: Multi-ROI Tracking (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Add `EnableSecondaryRoi`, `SecondaryRegion`, normalized secondary ROI percents, and secondary overlay bounds to `GameProfile.cs`.
  - Extend `TranslationEngine.cs` with staggered low-CPU secondary capture using pooled `ArrayPool<byte>` buffers and `SecondarySubtitleTranslatedRich` / `SecondarySubtitleTimedOut` events.
  - Manage a second independent `SubtitleOverlayWindow` in `MainWindow.xaml.cs` + secondary ROI toggle & selector button in `MainWindow.xaml`.
  - Acceptance Criteria: Unit tests verify secondary ROI bounds normalization and staggered capture state; zero hot-loop allocations; both overlays exclude themselves from capture.

---

## Phase 2 — Translation Intelligence & Offline Power

- [ ] **Task 2.1: Local LLM (Ollama / LM Studio) Presets & Model Discovery (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Extend `src/VelcoTranslate.Core/Translation/OpenAiCompatibleTranslationProvider.cs` with `LocalLlmPreset` (`Custom`, `Ollama`, `LmStudio`), `FetchAvailableModelsAsync` (`GET /v1/models`), `TestConnectionAsync`, and `IContextAwareTranslationProvider`.
  - Update `MainWindow.xaml` and `.xaml.cs` with Local LLM preset selector, model scan button, and connection test indicator.
  - Acceptance Criteria: Offline mock-HTTP unit tests verify preset URLs, `/v1/models` parsing, context-aware payload, and error handling when local server is offline.

- [ ] **Task 2.2: Live Provider Health Monitor & Smart Auto-Routing (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Create `src/VelcoTranslate.Core/Translation/ProviderHealthTracker.cs` (rolling 10-call window, avg latency, success rate, `Healthy`/`Degraded`/`Cooldown`/`Unavailable` status).
  - Wire health tracking and optional `SmartAutoRoutingEnabled` routing into `TranslationManager.cs`.
  - Add live provider health pills in `MainWindow.xaml` / `.xaml.cs`.
  - Acceptance Criteria: Unit tests verify rolling latency calculation, status transitions after `>= 3` failures, cooldown recovery, and automatic fallback routing.

---

## Phase 3 — Static Patcher & Community Ecosystem

- [ ] **Task 3.1: Per-Profile Glossary Persistence, Patcher Integration & UI (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Add `Dictionary<string, string> GlossaryTerms` to `GameProfile.cs` and sync with `TranslationManager.Glossary` on load, save, and profile switch.
  - Integrate `GameGlossary` protection/restoration into `src/VelcoTranslate.Core/Patching/BatchTranslationService.cs`.
  - Create `src/VelcoTranslate.App/Views/GlossaryEditorDialog.xaml` and `.xaml.cs` (Obsidian theme) and link it from `MainWindow`.
  - Acceptance Criteria: Unit tests verify glossary round-trip persistence in profiles and term preservation in both live `TranslationManager` and `BatchTranslationService`.

- [ ] **Task 3.2: RPG Maker (MV/MZ) & Ren'Py Patch Handlers (`VelcoTranslate.Core`)**
  - Create `src/VelcoTranslate.Core/Patching/Handlers/RpgMakerJsonHandler.cs` supporting `www/data/*.json` & `data/*.json` while preserving `\N[n]`, `\C[n]`, `\V[n]`, `\I[n]`, `\.`, `\|`, `\\`.
  - Create `src/VelcoTranslate.Core/Patching/Handlers/RenPyScriptHandler.cs` supporting `game/*.rpy` & `game/tl/*.rpy` while preserving `[var]`, `{tag}`, `%s`, and indentation.
  - Register both handlers in `src/VelcoTranslate.Core/Patching/GamePatchOrchestrator.cs`.
  - Acceptance Criteria: Offline unit tests verify detection, extraction, control-code/tag preservation, and round-trip injection for both RPG Maker MV/MZ JSON and Ren'Py `.rpy` scripts.

- [ ] **Task 3.3: Shareable `.velcopack` Translation Packs (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Create `src/VelcoTranslate.Core/Caching/VelcoPackService.cs` for GZip-compressed versioned `.velcopack` export/import with metadata and safe merge into `DiskCacheService` / `SqlitePatchCache`.
  - Wire export/import UI buttons in `MainWindow` and `PatcherView`.
  - Acceptance Criteria: Unit tests verify `.velcopack` round-trip compression, invalid/corrupt file rejection, metadata preservation, and 0 ms cache lookup after import.

---

## Phase 4 — Quality of Life & Distribution

- [ ] **Task 4.1: In-App GitHub Releases Update Checker (`VelcoTranslate.Core` + `VelcoTranslate.App`)**
  - Create `src/VelcoTranslate.Core/Diagnostics/UpdateCheckService.cs` querying GitHub Releases (`mdoganpekcan/VelcoTranslate`) with `5s` timeout, semver comparison, and silent offline fallback.
  - Add non-blocking update notification banner and manual check button in `MainWindow`.
  - Acceptance Criteria: Offline mock-HTTP unit tests verify semver comparison (`v1.0.0` < `v1.1.0`, equal/older ignored) and offline/timeout safety.

- [ ] **Task 4.2: Full v2.0 Verification, Clean Release Publish & Checkpoint (`AGENTS.md`)**
  - Run full offline test suite: `dotnet test VelcoTranslate.slnx --filter "Category!=Benchmark&Category!=Integration"`.
  - Execute `AGENTS.md` clean publish protocol to `publish\VelcoTranslate.App.exe` (0 test assemblies in `publish/`, clean `src/` & `tests/` `bin`/`obj`).
  - Update `README.md` if needed and create final Git commit(s).
  - Acceptance Criteria: All unit tests pass (0 failures), clean Release executable verified in `publish\VelcoTranslate.App.exe`.
