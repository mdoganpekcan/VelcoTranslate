# Tasks: Game Profile Management, Auto-Switching & Configurable Vision Limit

- [x] **Task 1: Core Profile Manager & Auto-Switch State Machine (`VelcoTranslate.Core`)**
  - Create `src/VelcoTranslate.Core/Caching/GameProfileManager.cs` with `ProfileStarterTemplate` (`CopyCurrent`, `ModernGameOcr`, `RetroGameVision`), `ValidateProfileName`, `CreateProfile`, `RenameProfile`, `DuplicateProfile`, `CanDeleteProfile`, `CreateSanitizedExportCopy`, `PrepareImportedProfile`, and `FindMatchingProfileForProcess`.
  - Create `src/VelcoTranslate.Core/Caching/ProfileAutoSwitchTracker.cs` handling foreground process matching, self-process exclusion (`VelcoTranslate.App`), deduplication, and 15-second manual-override cooldown.
  - Add `WindowHelper.GetForegroundProcessInfo()` in `src/VelcoTranslate.Core/Interop/WindowHelper.cs` safely resolving foreground `Hwnd`, `ProcessName`, and `Title`.
  - Acceptance Criteria: Offline unit tests verify name validation, all 3 starter templates, last-profile deletion guard, sanitized export/import (no API keys), and auto-switch cooldown/self-exclusion logic.

- [x] **Task 2: Configurable & Unlimited Vision AI Daily Limit (`VelcoTranslate.Core`)**
  - Update `AppSettings.DailyVisionRequestLimit` default to `500` (keeping existing user values intact) and add `bool AutoSwitchProfileEnabled { get; set; } = true;` in `src/VelcoTranslate.Core/Caching/AppSettingsService.cs`.
  - Update `GeminiTranslationProvider.TranslateImageAsync` in `src/VelcoTranslate.Core/Translation/GeminiTranslationProvider.cs` so `DailyVisionRequestLimit <= 0` acts as **Unlimited** (never blocks on quota while still tracking daily count).
  - Acceptance Criteria: Offline unit tests in `GeminiHardeningTests.cs` verify `DailyVisionRequestLimit == 0` allows unlimited Vision calls while `DailyVisionRequestLimit > 0` still enforces the cap.

- [x] **Task 3: Dark-Themed `ProfileEditorDialog` (`VelcoTranslate.App`)**
  - Create `src/VelcoTranslate.App/Views/ProfileEditorDialog.xaml` and `ProfileEditorDialog.xaml.cs` matching VelcoTranslate's dark UI palette (`#0B0E14`, `#101520`, `#00E5FF`).
  - Support Create (Name + Starter Template + `.exe` process selector), Rename/Edit Binding (Name + `.exe` process selector), and Duplicate (Name + `.exe` process selector) modes with inline validation feedback.
  - Acceptance Criteria: Compiles cleanly with zero warnings, enforces non-empty/unique names before closing with `DialogResult = true`.

- [x] **Task 4: MainWindow Profile CRUD, Auto-Switch Timer & Vision Limit UI (`VelcoTranslate.App`)**
  - Update `src/VelcoTranslate.App/MainWindow.xaml` and `MainWindow.xaml.cs`:
    - Add `✏️` (Rename/Edit Binding), `📋` (Duplicate), and `🗑️` (Delete with confirmation & last-profile guard) buttons alongside `+ Yeni`, `💾 Kaydet`, `📤 Dışa Aktar`, `📥 İçe Aktar`.
    - Wire `+ Yeni` to `ProfileEditorDialog` (Create mode), persist immediately to disk, and sync UI.
    - Fix `OnExportProfileClicked` to export `CreateSanitizedExportCopy` (zero API key leakage) and `OnImportProfileClicked` to sanitize, disambiguate, and immediately persist via `_profileStorage.SaveAsync`.
    - Display active process binding badge (`Bağlı Süreç: ...`) and `Oyun odaklanınca profili otomatik seç` toggle; wire `CmbGameWindows` selection + lightweight `1500 ms` `DispatcherTimer` to `ProfileAutoSwitchTracker`.
    - Add `CmbVisionDailyLimit` (`250`, `500`, `1000`, `Sınırsız`) in the Vision AI card, persist in `AppSettings`, and render `Kota: X/∞` when unlimited.
  - Acceptance Criteria: All profile CRUD operations preserve global encrypted API keys; auto-switching respects manual override cooldown and logs `[TRACE][PROFILE]` transitions.

- [x] **Task 5: Full Verification, Clean Release Publish & Git Checkpoint (`AGENTS.md`)**
  - Run full offline test suite: `dotnet test VelcoTranslate.slnx --filter "Category!=Benchmark&Category!=Integration"`.
  - Follow `AGENTS.md` strict publish protocol: verify no `VelcoTranslate*` process lock, clean `publish/`, publish `Release` `win-x64`, clean `src/` & `tests/` `bin`/`obj`, verify `publish/VelcoTranslate.App.exe` exists and 0 test assemblies exist in `publish/`.
  - Commit on `master` with descriptive English commit message (do not push).
  - Acceptance Criteria: All unit tests PASS (0 failures), clean Release executable produced in `publish/VelcoTranslate.App.exe`.
