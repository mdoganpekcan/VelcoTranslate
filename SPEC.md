# Specification: VelcoTranslate v2.0 — Complete Feature Expansion Roadmap

## 1. Executive Summary & Objective
VelcoTranslate has a solid foundation for real-time PC game OCR subtitle overlay and static game localization patching (Unity BepInEx + XUnity.AutoTranslator, offline NLLB-200 CTranslate2 sidecar, Multi-Model Gemini rotation, and the Obsidian-Anthracite WPF UI).

This specification defines the **v2.0 Feature Expansion Roadmap** across four phases:
1. **In-Game Experience & Overlay Core** (Context-Aware Translation, Subtitle History Drawer, Smart Capture Diagnostics, Snip-to-Translate, Multi-ROI Tracking)
2. **Translation Intelligence & Offline Power** (Local LLM Ollama / LM Studio Integration, Live Provider Health Monitor & Auto-Routing)
3. **Static Patcher & Community Ecosystem** (Per-Profile Glossary Persistence & UI, RPG Maker MV/MZ & Ren'Py Patch Handlers, Shareable `.velcopack` Translation Packs)
4. **Quality of Life & Distribution** (In-App GitHub Releases Update Checker)

---

## 2. Baseline & Already-Implemented Capabilities
To avoid duplicating existing work, v2.0 builds directly on the following already-implemented components:
* **Automatic Profile Detection (`ProfileAutoSwitchTracker`):** `src/VelcoTranslate.Core/Caching/ProfileAutoSwitchTracker.cs` already handles foreground `.exe` matching, self-process exclusion, and 15-second manual override cooldown.
* **Unreal Engine `.locres` Patcher (`UnrealLocresHandler`):** `src/VelcoTranslate.Core/Patching/Handlers/UnrealLocresHandler.cs` already supports reading/injecting `.locres` localization files.
* **Core Glossary Placeholder Engine (`GameGlossary`):** `src/VelcoTranslate.Core/Text/GameGlossary.cs` already supports thread-safe `[[VT_n]]` term protection and restoration.
* **Base OpenAI-Compatible Provider (`OpenAiCompatibleTranslationProvider`):** `src/VelcoTranslate.Core/Translation/OpenAiCompatibleTranslationProvider.cs` already speaks `/v1/chat/completions`.
* **Uncommitted Local Work (Prerequisite Checkpoint):** Subtitle Overlay Redesign (Option B: tight masking, auto font size matching, micro-fit sizing, Chameleon ambient mask, 4 style presets, auto-hide & smart dismissal) and the `/hata-avla` Gemini rotation/thinkingBudget & per-provider timeout budget fix.

---

## 3. Architectural Components & Contracts

### Phase 1 — In-Game Experience & Overlay Core

#### 1.1 Context-Aware Sliding Window Translation
* **Component:** `DialogueContextBuffer` (`src/VelcoTranslate.Core/Text/DialogueContextBuffer.cs`)
  * Thread-safe bounded ring buffer storing recent `(string SourceText, string TranslatedText, DateTimeOffset Timestamp)` entries.
  * Default capacity: `4` recent dialogue pairs; default TTL: `45 seconds` (stale entries are automatically pruned on read).
  * Methods: `Record(string source, string translated)`, `GetRecentContext(DateTimeOffset? now = null)`, `Clear()`.
* **Provider Contract:**
  * Optional interface `IContextAwareTranslationProvider` (`src/VelcoTranslate.Core/Translation/ITranslationProvider.cs`):
    ```csharp
    public interface IContextAwareTranslationProvider : ITranslationProvider
    {
        Task<TranslationResult> TranslateWithContextAsync(
            string text,
            IReadOnlyList<DialogueContextEntry> context,
            string sourceLanguage,
            string targetLanguage,
            CancellationToken ct = default);
    }
    ```
  * Implemented by `GeminiTranslationProvider` and `OpenAiCompatibleTranslationProvider` (compact system/user context block to preserve pronouns, formality *sen/siz*, and scene tone without inflating latency).
* **Profile Setting:** `GameProfile.EnableDialogueContext` (`bool`, default `true`), cleared automatically on profile switch or engine stop.

#### 1.2 Subtitle History Drawer (`F11`)
* **Component:** `SubtitleHistoryBuffer` (`src/VelcoTranslate.Core/Text/SubtitleHistoryBuffer.cs`)
  * Thread-safe ring buffer with default capacity `50` entries (`DateTimeOffset Timestamp`, `string SourceText`, `string TranslatedText`, `string ProviderName`, `long LatencyMs`).
* **Hotkey (`GlobalHotkeyService`):**
  * Add `GlobalHotkeyAction.ToggleHistory` (`VK_F11`) using the existing fixed-size zero-allocation polling & 3-layer hotkey architecture.
* **UI (`SubtitleHistoryWindow.xaml` / `.xaml.cs`):**
  * Obsidian-themed floating drawer (`WDA_EXCLUDEFROMCAPTURE` enabled so OCR never captures it).
  * Live search/filter box, one-click copy per line, clear button, and `Esc`/toggle close.

#### 1.3 Smart Capture Diagnostics & Exclusive Fullscreen Warning
* **Component (`TranslationEngine`):**
  * Tracks consecutive empty/black frames, repeated WGC capture failures, and GDI fallback usage.
  * Raises a debounced `event Action<CaptureDiagnosticNotice>? CaptureDiagnosticWarning` with a `30-second` cooldown per warning type so the user is never spammed.
* **UI (`SubtitleOverlayWindow` & `MainWindow`):**
  * Non-blocking, dismissible advice banner suggesting *Borderless Fullscreen (Çerçevesiz Tam Ekran)* when Exclusive Fullscreen or black-frame capture blocking is detected.

#### 1.4 Snip-to-Translate (`F7`)
* **Hotkey (`GlobalHotkeyService`):**
  * Add `GlobalHotkeyAction.SnipTranslate` (`VK_F7`).
* **One-Shot Selection (`RoiSelectorWindow`):**
  * Support a `SnipOnly` mode that returns the selected screen rectangle without overwriting the profile's saved main ROI.
* **Pipeline & UI (`SnipResultWindow.xaml` / `.xaml.cs`):**
  * Single-shot capture of the snipped rectangle -> OCR (or Vision AI if enabled) -> translation via `TranslationManager` -> display in a clean, dismissible Obsidian card (`Esc`, click-outside, `8s` auto-hide toggle, copy button).

#### 1.5 Multi-ROI Tracking (Primary + Secondary Region)
* **Profile Model (`GameProfile`):**
  * Add `bool EnableSecondaryRoi { get; set; } = false;`, `SubtitleRegion SecondaryRegion`, normalized secondary ROI percents (`SecondaryRoiTopPercent`, `SecondaryRoiBottomPercent`, `SecondaryRoiLeftPercent`, `SecondaryRoiRightPercent`), and secondary overlay coordinates (`SecondaryOverlayX/Y/Width/Height`).
* **Engine (`TranslationEngine`):**
  * Staggered capture scheduling for the secondary ROI when `EnableSecondaryRoi == true`, reusing `ArrayPool<byte>` buffers (zero hot-loop allocations, idle CPU `<= 1%`).
  * Emits `SecondarySubtitleTranslatedRich` / `SecondarySubtitleTimedOut` events independently of the primary subtitle stream.
* **UI (`SubtitleOverlayWindow` & `MainWindow`):**
  * Second independent `SubtitleOverlayWindow` instance bound to the secondary ROI/overlay bounds, with ROI selector support in `MainWindow`.

---

### Phase 2 — Translation Intelligence & Offline Power

#### 2.1 Local LLM (Ollama / LM Studio) Integration
* **Preset & Discovery (`OpenAiCompatibleTranslationProvider`):**
  * Add `LocalLlmPreset` enum: `Custom = 0`, `Ollama = 1` (`http://127.0.0.1:11434/v1`), `LmStudio = 2` (`http://127.0.0.1:1234/v1`).
  * Add `Task<IReadOnlyList<string>> FetchAvailableModelsAsync(CancellationToken ct = default)` querying `GET {BaseUrl}/models`.
  * Add `Task<(bool Success, long LatencyMs, string Message)> TestConnectionAsync(CancellationToken ct = default)`.
  * Implement `IContextAwareTranslationProvider` and respect `GameGlossary` terms.
* **UI (`MainWindow`):**
  * Preset selector (`Ollama`, `LM Studio`, `Özel`), Base URL, Model dropdown populated via *"Modelleri Tara"*, and *"Bağlantıyı Test Et"* status indicator.

#### 2.2 Live Provider Health Monitor & Smart Auto-Routing
* **Component:** `ProviderHealthTracker` (`src/VelcoTranslate.Core/Translation/ProviderHealthTracker.cs`)
  * Thread-safe rolling window of the last `10` translation calls per provider.
  * Computes `AverageLatencyMs`, `SuccessRate`, `ConsecutiveFailures`, and `ProviderHealthStatus` (`Healthy`, `Degraded`, `Cooldown`, `Unavailable`).
* **Auto-Routing (`TranslationManager`):**
  * Records outcomes for primary and fallback calls; when `SmartAutoRoutingEnabled` is active and the primary provider enters `Cooldown` or `Degraded` (`>= 3` consecutive failures), temporarily routes to the healthiest available fallback until cooldown expires.
* **UI (`MainWindow`):**
  * Compact live health pills in the status bar / translation card showing provider status and rolling latency (`ms`).

---

### Phase 3 — Static Patcher & Community Ecosystem

#### 3.1 Per-Profile Game Glossary Persistence & UI
* **Persistence (`GameProfile` & `ProfileStorageService`):**
  * Add `Dictionary<string, string> GlossaryTerms { get; set; } = new();` to `GameProfile`.
  * Automatically sync `profile.GlossaryTerms` into `TranslationManager.Glossary` on load, save, and profile switch.
* **Patcher Integration (`BatchTranslationService`):**
  * Apply `GameGlossary.ProtectTerms` before batch translation and `RestoreTerms` after translation so static patches also honor character names and game terms.
* **UI (`GlossaryEditorDialog.xaml` / `.xaml.cs`):**
  * Obsidian-themed modal editor accessible from `MainWindow` (add/edit/delete term pairs, search, import/export CSV/JSON).

#### 3.2 RPG Maker (MV/MZ) & Ren'Py Patch Handlers
* **`RpgMakerJsonHandler` (`src/VelcoTranslate.Core/Patching/Handlers/RpgMakerJsonHandler.cs`):**
  * Implements `IGamePatchHandler`. Detects `www/data/*.json` (MV) and `data/*.json` (MZ) (`Actors.json`, `Items.json`, `Skills.json`, `Weapons.json`, `Armors.json`, `Enemies.json`, `Map*.json`, `CommonEvents.json`).
  * Extracts dialogue/name/description strings while preserving RPG Maker control codes (`\N[n]`, `\C[n]`, `\V[n]`, `\I[n]`, `\.`, `\|`, `\\`) via `PlaceholderTokenizer` / safe token protection.
* **`RenPyScriptHandler` (`src/VelcoTranslate.Core/Patching/Handlers/RenPyScriptHandler.cs`):**
  * Implements `IGamePatchHandler`. Detects `game/*.rpy` and `game/tl/*.rpy`.
  * Extracts dialogue & `strings:` entries safely while preserving indentation, speaker tags, `[variable]`, `{tag}`, and `%s` placeholders.
* **Registration:** Register both handlers in `GamePatchOrchestrator` (`PatcherView` automatically surfaces them).

#### 3.3 Shareable Translation Packs (`.velcopack`)
* **Component:** `VelcoPackService` (`src/VelcoTranslate.Core/Caching/VelcoPackService.cs`)
  * Versioned, GZip-compressed JSON package format (`.velcopack`, `FormatVersion = 1`) containing metadata (`GameName`, `SourceLanguage`, `TargetLanguage`, `Author`, `CreatedUtc`, `EntryCount`) and `Dictionary<string, string> Entries`.
  * Export from `DiskCacheService` or `SqlitePatchCache`; import with safe merge (overwrite or keep-existing option) into `DiskCacheService` (0 ms instant lookup) and `LruMemoryCache`.
* **UI (`MainWindow` & `PatcherView`):**
  * *"Paket Dışa Aktar (.velcopack)"* and *"Paket İçe Aktar (.velcopack)"* actions with entry count summary.

---

### Phase 4 — Quality of Life & Distribution

#### 4.1 In-App GitHub Releases Update Checker
* **Component:** `UpdateCheckService` (`src/VelcoTranslate.Core/Diagnostics/UpdateCheckService.cs`)
  * Queries `https://api.github.com/repos/mdoganpekcan/VelcoTranslate/releases/latest` with a `5s` timeout and proper `User-Agent` header.
  * Compares semantic versions (`v1.0.0` vs latest tag), fails silently/gracefully when offline, and never blocks app startup.
* **UI (`MainWindow`):**
  * Non-intrusive update badge/banner when a newer release exists (opening the release URL in default browser) + manual *"Güncellemeleri Denetle"* button.

---

## 4. Non-Functional Requirements & Guardrails
* **CPU & Allocation Limits (`AGENTS.md`):**
  * Idle CPU overhead must remain `<= 1%`.
  * Zero hot-loop heap allocations (`byte[]`, `Bitmap`, `new`) in capture/render loops; reuse `ArrayPool<byte>` buffers.
* **Window Affinity & DPI (`AGENTS.md`):**
  * All overlay and floating diagnostic/history/snip windows (`SubtitleOverlayWindow`, `SubtitleHistoryWindow`, `SnipResultWindow`) MUST apply `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)`.
  * Maintain Per-Monitor DPI V2 compatibility using Win32 `ClientToScreen` / `VirtualScreenMapper`.
* **Security & Secret Hygiene:**
  * Zero plaintext API keys in exported profiles, `.velcopack` files, or logs (`SecretRedactor`).
* **Verification & Build Hygiene (`AGENTS.md`):**
  * All unit tests (`dotnet test --filter "Category!=Benchmark&Category!=Integration"`) must pass with `0` failures.
  * Clean Release publish strictly into `publish/` with zero test assemblies (`xunit.*`, `testhost.*`, `coverlet.*`, `Microsoft.TestPlatform.*`) and clean `src/` & `tests/` `bin`/`obj` folders.
