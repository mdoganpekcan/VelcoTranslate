# AGENTS.md — VelcoTranslate Developer & Agent Instructions

This document defines the strict development, build, and hygiene rules for Jarvis, Antigravity, and all AI coding agents working on **VelcoTranslate**.

---

## 1. Build & Output Protocol (STRICT)

- **Single Build Output:**
  - All executable builds and application distributions MUST strictly be output to:
    `C:\Users\velcr\Documents\GITHUB_PROJECTS\VelcoTranslate\publish`
- **Clean Before Every Build:**
  - Before initiating any build or publish, the `publish` directory MUST be cleaned of stale files.
  - Test runner assemblies (`xunit.*`, `testhost.*`, `coverlet.*`, `Microsoft.TestPlatform.*`) MUST NEVER be deployed into `publish`. Only production runtime dependencies for `VelcoTranslate.App` belong in `publish`.
- **Clean Intermediate Binaries (`bin/` and `obj/`):**
  - To prevent disk bloat, all intermediate `bin/` and `obj/` folders in `src/` and `tests/` must be cleaned after publishing.
- **Process Lock Awareness:**
  - Always check if `VelcoTranslate.App` process is running (`Get-Process -Name VelcoTranslate*`) before wiping or publishing to avoid file lock errors (`IOException`).
- **Standard Publish Command:**
  ```powershell
  # 1. Clean publish folder (when process is not running)
  Remove-Item "publish\*" -Recurse -Force -ErrorAction SilentlyContinue

  # 2. Publish App
  dotnet publish "src\VelcoTranslate.App\VelcoTranslate.App.csproj" -c Release -r win-x64 --self-contained false -o "publish"

  # 3. Clean intermediate bin/obj in source and test folders
  Get-ChildItem -Path "src","tests" -Include bin,obj -Recurse -Directory | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
  ```

---

## 2. Architecture & Performance Standards

- **CPU & Allocation Limits:**
  - Game overlay must maintain low CPU overhead (idle <= 1%).
  - Never allocate arrays (`byte[]`, `Bitmap`, `new` allocations) in high-frequency capture/render loops. Reuse buffers (`ArrayPool<byte>`).
- **Window Display Affinity:**
  - Overlay must set `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)` to prevent capturing its own translated text.
- **DPI Awareness:**
  - Maintain Per-Monitor DPI V2 compatibility. Capture crop coordinates must use Win32 `ClientToScreen` mapping.
- **Quality Gates:**
  - All test suites (`dotnet test --filter "Category!=Benchmark&Category!=Integration"`) must pass with 0 failures before delivering work.
