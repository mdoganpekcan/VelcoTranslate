# Specification: VelcoTranslate Game Profile Management & Auto-Switching

## 1. Executive Summary & Objective
VelcoTranslate currently supports basic profile switching, auto-named creation (`"Özel Oyun N"`), save, and JSON export/import, while `ProfileStorageService` already implements per-profile JSON persistence (`%APPDATA%\VelcoTranslate\Profiles\{id}.json`) and `DeleteAsync`. However, users cannot name profiles on creation, rename existing profiles, duplicate profiles, delete unwanted profiles, or automatically switch profiles when a bound game window is selected or focused.

Additionally, two latent hygiene defects exist in export/import:
1. `OnExportProfileClicked` serializes `GameProfile` directly (risking plaintext API key leakage into exported files).
2. `OnImportProfileClicked` adds imported profiles only in memory without persisting them to disk or preventing `Id` collisions.

This specification defines a clean, zero-dependency **Game Profile Management & Auto-Switching** system (plus configurable Vision AI daily quota limit including Unlimited).

---

## 2. Architectural Components & Contracts

### 2.1 Profile Domain & Manager (`VelcoTranslate.Core.Caching`)
* **Component:** `GameProfileManager` (new pure C# service in `src/VelcoTranslate.Core/Caching/GameProfileManager.cs`, unit-testable without WPF).
* **Template Enum:**
  ```csharp
  public enum ProfileStarterTemplate
  {
      CopyCurrent = 0,
      ModernGameOcr = 1,
      RetroGameVision = 2
  }
  ```
* **Core Operations:**
  * `ValidateProfileName(string name, IEnumerable<GameProfile> existing, string? excludeProfileId = null)`:
    * Trims whitespace, rejects empty/whitespace names, rejects case-insensitive duplicates (excluding `excludeProfileId` during rename), enforces max length (`64` chars).
  * `CreateProfile(string name, ProfileStarterTemplate template, GameProfile? sourceProfile, string? targetProcessName)`:
    * Generates a fresh `Id`, applies template defaults:
      * `CopyCurrent`: deep-clones `sourceProfile` (without copying plaintext API keys), assigns new `Id` and `GameName`.
      * `ModernGameOcr`: `VisionMode = VisionExecutionMode.Off`, `PreprocessPreset = OcrPreprocessPreset.Auto`, `LuminanceThreshold = 185`.
      * `RetroGameVision`: `VisionMode = VisionExecutionMode.SmartHybrid`, `PreprocessPreset = OcrPreprocessPreset.RetroWideColored`, `LuminanceThreshold = 175`.
    * Sets `TargetProcessName` to normalized executable name (without `.exe`, or `"All"` when unbound).
  * `RenameProfile(GameProfile profile, string newName, IEnumerable<GameProfile> existing)`:
    * Validates name and updates `profile.GameName`.
  * `DuplicateProfile(GameProfile source, string newName, IEnumerable<GameProfile> existing)`:
    * Deep-clones `source` with new `Id`, `GameName = newName`, and blank API keys.
  * `CanDeleteProfile(IReadOnlyCollection<GameProfile> profiles)`:
    * Returns `false` when `profiles.Count <= 1` (last-profile deletion guard).
  * `CreateSanitizedExportCopy(GameProfile profile)`:
    * Returns a clone with `GeminiApiKey = ""`, `DeepLApiKey = ""`, `OpenAiApiKey = ""` so exported JSON files never leak secrets.
  * `PrepareImportedProfile(GameProfile imported, IEnumerable<GameProfile> existing)`:
    * Strips any API keys, assigns a fresh `Id` if empty or colliding, and disambiguates duplicate `GameName` (e.g., `"Game (2)"`).
  * `FindMatchingProfileForProcess(string? processName, IReadOnlyList<GameProfile> profiles)`:
    * Case-insensitive match against `TargetProcessName` (ignoring `"All"`, empty, and `.exe` suffix differences).

### 2.2 Process Detection & Auto-Switching (`VelcoTranslate.Core.Interop` + `VelcoTranslate.App`)
* **Component:** `WindowHelper.GetForegroundProcessInfo()` (returns `(nint Hwnd, string ProcessName, string Title)?` via `GetForegroundWindow` + `GetWindowThreadProcessId` + `Process.GetProcessById`, catching access-denied/exited process safely with zero crashes).
* **Auto-Switch Coordinator (`ProfileAutoSwitchTracker` in `VelcoTranslate.Core.Caching`):**
  * Pure, testable state machine with:
    * `IsEnabled` flag (default `true`).
    * Manual override cooldown (e.g., `15 seconds` after user manually picks a profile in `CmbProfiles` so auto-switch never fights manual selection).
    * Deduplication: tracks `_lastMatchedProcessName` and ignores VelcoTranslate's own process (`VelcoTranslate.App`) so focusing VelcoTranslate never switches profiles.
  * **Trigger Points:**
    1. When user selects a target window in `CmbGameWindows` -> immediately look up matching profile by `win.ProcessName`; if found and different from current, switch profile cleanly.
    2. Lightweight `1500 ms` `DispatcherTimer` polling `GetForegroundProcessInfo()` (zero hot-loop allocations, idle CPU impact `<= 0.1%`) -> when a bound game window gains focus, switch to its profile and bind `TargetWindowHwnd` if `AutoSwitchProfileEnabled` is true.

### 2.3 Dark-Themed Profile Editor Dialog (`VelcoTranslate.App.Views`)
* **Component:** `ProfileEditorDialog.xaml` / `ProfileEditorDialog.xaml.cs` (reusable WPF modal dialog matching VelcoTranslate's dark theme `#0B0E14` / `#101520` / `#00E5FF`).
* **Modes:**
  1. **Create Mode (`+ Yeni`)**: Profile Name input + Starter Template selector (`Mevcut Ayarlardan Kopyala` / `Modern Oyun (Yerel OCR)` / `Retro Oyun (Akıllı Hibrit Vision)`) + Process Binding ComboBox (`Bağlı Değil (All)` + currently running windows' process names + editable custom `.exe` name).
  2. **Rename / Edit Binding Mode (`✏️`)**: Pre-filled Profile Name + Process Binding ComboBox (allows renaming AND binding/unbinding `.exe` in one clean dialog).
  3. **Duplicate Mode (`📋`)**: Pre-filled `"{CurrentName} (Kopya)"` + optional Process Binding.

### 2.4 MainWindow Profile Toolbar & Vision Daily Limit UI (`VelcoTranslate.App`)
* **Profile Bar (`MainWindow.xaml`):**
  * `CmbProfiles` + compact action buttons:
    * `+ Yeni` (Create dialog)
    * `✏️` (Rename & `.exe` bind dialog)
    * `📋` (Duplicate dialog)
    * `🗑️` (Delete with confirmation; disabled/blocked if only 1 profile remains)
    * `💾 Kaydet`
    * `📤 Dışa Aktar` (sanitized, no API keys)
    * `📥 İçe Aktar` (sanitized + persisted to disk immediately)
  * Small subtle badge under `CmbProfiles` showing active `.exe` binding (e.g., `Bağlı Süreç: shadowgrounds.exe` or `Bağlı Süreç: Yok (Genel)`) + checkbox `Oyun odaklanınca profili otomatik seç`.
* **Vision AI Daily Limit (`AppSettingsService.cs`, `GeminiTranslationProvider.cs`, `MainWindow.xaml`):**
  * Add `CmbVisionDailyLimit` (`250`, `500`, `1000`, `Sınırsız (0)`), default `500` for new installs.
  * In `GeminiTranslationProvider.TranslateImageAsync`: treat `DailyVisionRequestLimit <= 0` as **Unlimited** (still increment `VisionUsageCount` for visibility, never block on quota).
  * Update `TxtVisionQuotaBadge` to display `Kota: {count}/∞` when `DailyVisionRequestLimit <= 0`, else `Kota: {count}/{limit}`.

---

## 3. Non-Functional Requirements & Guardrails
* **Zero Secret Leaks:** Exported and saved profile JSON files MUST NEVER contain plaintext `GeminiApiKey`, `DeepLApiKey`, or `OpenAiApiKey`.
* **Zero API Key Regression:** Switching, renaming, duplicating, deleting, or auto-switching profiles MUST preserve global encrypted API keys in `_appSettings` and active providers.
* **Low CPU Overhead:** Foreground process check runs at `>= 1500 ms` intervals, skips when VelcoTranslate itself is focused, and keeps idle CPU `<= 1%` per `AGENTS.md`.
* **Test Coverage:** 100% offline unit tests covering `GameProfileManager`, `ProfileAutoSwitchTracker`, sanitized export/import, and unlimited Vision quota (`DailyVisionRequestLimit == 0`).
* **Build Hygiene:** Strict adherence to `AGENTS.md` (clean `publish/`, zero test assemblies in `publish/`, clean `src/` & `tests/` `bin`/`obj`, 0 test failures).
