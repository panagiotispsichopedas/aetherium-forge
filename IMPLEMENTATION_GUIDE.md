# Aetherium Forge — Implementation Guide

AI texture forge for Skyrim Special Edition / Anniversary Edition.
It finds every texture the game still loads from the original game archives, upscales it with an ONNX model on the GPU, and packages the result as a self-contained mod that any mod manager can install. It fills gaps only, so it never overrides textures from installed mods.

Status: M1 (core scan), M2 (imaging), M2b (GPU auto profile, model downloads) and M3 (staged pipeline, CLI host) implemented. M3 check: a 30-minute real run (realesrgan-x4plus, GTX 1080) interrupted by a graceful Ctrl+C, a forced double Ctrl+C and a hard kill, then resumed, ended with 143 Done jobs, exactly 143 complete BC7 outputs (correct size and full mip chain), no orphans or partial files, nothing Running or Failed, empty work and staging folders, and no texconv left running.
M1 (core scan) and M2 (imaging) detail: M2 check: the 5 textures the prototype finished, reprocessed with `realesrgan-x4plus` (FP32, DirectML, GTX 1080), match the prototype's output at 42.2–45.5 dB PSNR, with a mean difference of 0.8–1.1 of 255 levels and a mean normal angle difference of 0.7–0.9°. Upscaling a 2048² texture to 4096² takes about 38 s on that GPU.
M1 detail: On the reference install it queues the same 3,433 vanilla textures as the prototype, with identical targets, plus Creation Club and `_ResourcePack.bsa` textures (base tier, §5 item 3).
Proven prototype: `TextureGapUpscale`, an unpublished local tool (Python + texconv + Real-ESRGAN ncnn). Its scan, classification, post-processing and resume logic are the reference for this guide.

---

## 1. Goals and non-goals

**Goals**
- Mod-manager agnostic: work from what the game actually loads (the Skyrim folder), not from a specific mod manager.
- Automatic discovery of the game, the profile files and the best disk for working files.
- Automatic grouping of textures (large surfaces vs small clutter) with editable rules.
- GPU upscaling through **ONNX Runtime + DirectML** with a selectable model per group.
- Long-running, interruptible jobs: Start, Pause, Resume and Stop, with no lost work beyond the item in progress.
- Output as a complete mod: ESL-flagged plugins + BSA archives + FOMOD metadata, zipped.
- Avalonia UI with lists, filters and live (async) progress.

**Non-goals (v1)**
- PBR / TruePBR materials (Community Shaders only).
- Generating parallax or height maps.
- Faces, bodies and skins (`textures\actors\character\...`): skin mods own those.
- Skyrim LE, VR, the Microsoft Store / Game Pass edition.

---

## 2. Tech stack

| Concern | Choice | Notes |
|---|---|---|
| Runtime | .NET 10 (LTS), C# | `win-x64` only (DirectML is Windows-only) |
| UI | Avalonia 11.x | MVVM via `CommunityToolkit.Mvvm`; Fluent theme; `DataGrid` package for lists |
| Inference | `Microsoft.ML.OnnxRuntime.DirectML` | DirectX 12 GPU; works on NVIDIA, AMD and Intel |
| Images (CPU ops) | `SkiaSharp` (already a dependency of Avalonia) | Decode/encode PNG, resize, pixel access |
| DDS read/write | `texconv.exe` (DirectXTex, MIT) shipped in `tools\` | Decode to RGBA PNG, encode BC7 with mipmaps (GPU-accelerated) |
| BSA compression | `K4os.Compression.LZ4.Streams` | SSE archives use the LZ4 frame format |
| Job store | `Microsoft.Data.Sqlite` | One database per project |
| Logging | `Microsoft.Extensions.Logging` + file sink (e.g. Serilog) | Also streamed to the UI log panel |
| DI / hosting | `Microsoft.Extensions.Hosting` | Services, options, background pipeline |

Check every package version on NuGet at implementation time and pin it in `Directory.Packages.props` (central package management).

---

## 3. Solution layout

```
Aetherium Forge/
├─ AetheriumForge.slnx
├─ global.json                    (SDK pin; Microsoft.Testing.Platform test runner)
├─ Directory.Build.props          (net10.0-windows, win-x64, nullable, TreatWarningsAsErrors, MinVer)
├─ Directory.Packages.props       (central package versions)
├─ assets/                        (icon sources: SVG, ICO, PNG)
├─ tools/                         (texconv.exe; not committed, fetched by a script)
├─ models/                        (ONNX models; not committed)
├─ src/
│  ├─ AetheriumForge.Core/        (no UI; all logic, testable)
│  │  ├─ Discovery/   GameLocator, ProfileLocator, DriveAdvisor
│  │  ├─ Game/        PluginList, IniArchiveList, ResourceGraph
│  │  ├─ Archives/    BsaReader, BsaWriter, TesHash
│  │  ├─ Plugins/     EslPluginWriter
│  │  ├─ Textures/    DdsHeader, TextureClassifier, TextureScanner
│  │  ├─ Rules/       ForgeRules (+ JSON persistence), GroupRule
│  │  ├─ Imaging/     IUpscaler, OnnxDmlUpscaler, TiledRunner, ImageOps, Texconv
│  │  ├─ Pipeline/    ForgePipeline, PauseTokenSource, PipelineProgress
│  │  ├─ Jobs/        JobStore (SQLite), JobState, Project
│  │  └─ Packaging/   ArchivePlanner, ModPackager, FomodWriter
│  └─ AetheriumForge.App/         (Avalonia)
│     ├─ Views/       Scan, Rules, Queue, Run, Compare, Package, Settings
│     ├─ ViewModels/
│     └─ Assets/      aetherium-forge.ico, icon PNGs
└─ tests/
   └─ AetheriumForge.Core.Tests/  (xUnit; archive and hash round-trips, classifier, plugin writer)
```

---

## 4. Discovery

### 4.1 Game folder (best effort, in this order; the user can always override)

1. **Steam**
   - Steam path: `HKCU\Software\Valve\Steam\SteamPath` (fallback `HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath`).
   - Parse `<Steam>\steamapps\libraryfolders.vdf` (KeyValues text). Every library has a `path` and an `apps` list.
   - Find app id **489830** (Skyrim Special Edition). Read `<library>\steamapps\appmanifest_489830.acf` → `installdir`.
   - Game folder = `<library>\steamapps\common\<installdir>`.
2. **Bethesda key**: `HKLM\SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition\installed path`.
3. **GOG**: `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\<gameId>\path`. Verify the GOG id for Skyrim AE before relying on it; you can also scan all subkeys for `gameName` containing "Skyrim".
4. **Epic**: `C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests\*.item` (JSON). Match `DisplayName` containing "Skyrim", then use `InstallLocation`.

Validate each candidate: it must contain `SkyrimSE.exe` and a `Data` folder. Read the executable's file version (for example 1.6.1170) and show it.

### 4.2 Profile files

| What | Where |
|---|---|
| INI files (`Skyrim.ini`, `SkyrimPrefs.ini`, `SkyrimCustom.ini`) | `Documents\My Games\Skyrim Special Edition\` (GOG: `...Skyrim Special Edition GOG`, Epic: `...Skyrim Special Edition EPIC`) |
| `plugins.txt` (active plugins and order) | `%LOCALAPPDATA%\Skyrim Special Edition\plugins.txt` (same GOG/EPIC suffix rule) |
| `Skyrim_Default.ini` | Game folder |

Resolve **Documents** with the Known Folder API (`SHGetKnownFolderPath(FOLDERID_Documents)`), not by building `%USERPROFILE%\Documents`. `Environment.GetFolderPath(SpecialFolder.MyDocuments)` calls that API on Windows, so use it and keep P/Invoke out of Core. Future native interop (DXGI, NVML) goes in a separate `AetheriumForge.Native` project that uses `LibraryImport` with `AllowUnsafeBlocks`. Users often move Documents, often to another drive.

### 4.3 Working disk

- List fixed drives (`DriveInfo.GetDrives()`, `DriveType.Fixed`, `IsReady`) with free space.
- Estimate the space needed from the scan: output ≈ Σ(target² × 1.33) bytes for BC7 with mips, plus temporary space of about `concurrency × largest image × 4 bytes × 3 stages`.
- Default the project folder to the drive with the most free space that fits the estimate. Warn if none fits. Never use the system drive if another one fits.

### 4.4 Mod Organizer 2 (best effort, optional)

MO2 keeps mods outside `Data` and exposes them only while the game runs through its virtual file system, so scanning `Data` sees only the base game. Support MO2 by reading an instance:
- Instance folder → `ModOrganizer.ini` (`mod_directory`, profile).
- `profiles\<profile>\modlist.txt` (lines `+Mod` enabled, `-Mod` disabled; the **top** of the file is the **highest** priority).
- `profiles\<profile>\plugins.txt` (use instead of the AppData one).
- Build the loose-file view by walking enabled mods in priority order, then `overwrite\`.

Detect MO2 if `Data` holds only base-game files while the plugin list references many mods, and offer "Point me to your MO2 instance".

---

## 5. What the game loads (resource graph)

The game resolves each file path in this order. The highest wins.

1. **Loose files** in `Data\` (or the MO2 view). These always win over any archive.
2. **Plugin archives**, in plugin load order (later plugins win): for each active plugin `X.esp/.esm/.esl`, the game loads `X.bsa` and `X - Textures.bsa` if they exist.
3. **INI archives**: `sResourceArchiveList` + `sResourceArchiveList2` (these hold the base game, including `Skyrim - Textures0..8.bsa`). Read `Skyrim_Default.ini`, then `Skyrim.ini`, then `SkyrimCustom.ini` (later overrides earlier). On AE, also add the archives of the Creation Club plugins listed in `Skyrim.ccc` if their plugins exist.

### Active plugins

- `plugins.txt`: lines starting with `#` are comments; lines starting with `*` are active (AE format). Line order is the load order.
- **Implicit plugins**, always loaded first even if not listed: `Skyrim.esm`, `Update.esm`, `Dawnguard.esm`, `HearthFires.esm`, `Dragonborn.esm`, then the CC plugins from `Skyrim.ccc` that exist in Data.
- Fallback when `plugins.txt` is missing: the newest CrashLogger log's `PLUGINS:` section. That's the method the prototype used.

### Gap set = what Aetherium Forge processes

```
gapSet = { p in INI-archive textures (*.dds)
           where no loose file p exists
             and no active plugin archive contains p
             and not excluded by rules }
```

Path comparison is case-insensitive with backslash separators. Normalise every path to lowercase with `\`.

---

## 6. BSA format (SSE, version 105)

### Header (36 bytes)

| Offset | Type | Field |
|---|---|---|
| 0 | char[4] | `BSA\0` |
| 4 | u32 | version = **105** |
| 8 | u32 | folder records offset = 36 |
| 12 | u32 | archive flags |
| 16 | u32 | folder count |
| 20 | u32 | file count |
| 24 | u32 | total folder-name length: Σ(name length + 1). Counts each name's null, **not** its length byte (verified against vanilla archives) |
| 28 | u32 | total file-name length (including nulls) |
| 32 | u16 | content flags (textures = `0x2`) |
| 34 | u16 | padding |

**Archive flags:** `0x1` folder names included, `0x2` file names included, `0x4` compressed by default, `0x100` file names embedded in the data blocks. For textures archives use `0x1 | 0x2 | 0x4` (= 7). Vanilla texture archives use `0x107`: each file's full path is embedded as a bstring before its data, so the reader must skip it.

### Folder records (24 bytes each, sorted by folder hash)

`u64 hash · u32 fileCount · u32 padding · u64 offset`. The offset points to this folder's name/file-record block, **plus `totalFileNameLength`** (a historical quirk; follow it exactly).

### Per-folder block

`u8 nameLength (including null) · char[] name + '\0'`, then `fileCount × { u64 hash · u32 size · u32 offset }`, with files sorted by hash.
- `size` bit `0x40000000` **toggles** compression relative to archive flag `0x4`.
- `offset` is absolute from the start of the file.

**File-name block:** all file names, null-terminated, in the same order as the file records.

**Data block (compressed):** `u32 originalSize` + an **LZ4 frame** (SSE). Uncompressed: raw bytes.

### Hash (TES4 / SSE)

Lowercase the path and use backslashes. Hash folders as the full folder path with no extension. Hash files as the name only.

```
root = name without extension, ext = extension including the dot
h1 = (len(root) > 2 ? root[^2] << 8 : 0) | root[^1] | (len(root) << 16) | (root[0] << 24)
ext ".kf" → h1 |= 0x80;  ".nif" → h1 |= 0x8000;  ".dds" → h1 |= 0x8080;  ".wav" → h1 |= 0x80000000
h2 = 0; for c in root[1 .. len-3]: h2 = h2 * 0x1003F + c   (uint32 wraparound)
h3 = 0; for c in ext: h3 = h3 * 0x1003F + c
hash = ((ulong)(h2 + h3) << 32) | h1
```

**Required test:** read every vanilla `Skyrim - Textures*.bsa`, recompute the hash of every folder and file name, and assert they equal the stored hashes. Don't ship the writer until this round-trip passes 100%.

### Writer rules

- Keep each archive **under about 2 GB**. That's the community-safe limit; offsets are u32.
- Group files by folder and sort folders and files by hash.
- Compress every texture (LZ4 frame, default level). Store an uncompressed block only if compression doesn't shrink it, by flipping the `0x40000000` bit for that file.
- **Validation:** reopen the written archive with `BsaReader`, extract a sample, and byte-compare it with the source DDS.

---

## 7. Plugin writer (ESL-flagged ESP, no records)

One plugin per archive pair. File name: `AetheriumForge - Textures NN.esp`.

TES4 record:

| Field | Value |
|---|---|
| Type | `TES4` |
| Data size | sum of the subrecords below |
| Flags | `0x200` (Light / ESL). Don't set master. |
| FormID | 0 |
| Version control | 0 |
| Internal version | 44 |
| Unknown | 0 |

Subrecords (`char[4] type · u16 size · data`):
- `HEDR` (12 bytes): `float version = 1.70` (compatible with all SE/AE builds; 1.71 needs 1.6.1130+) · `int32 numRecords = 0` · `u32 nextObjectId = 0x800`.
- `CNAM`: author, zero-terminated (`Aetherium Forge`).
- `SNAM`: description, zero-terminated (model, date, texture count, "fills gaps only").

No masters are needed, because the plugin has no records. The game loads `X.bsa` and `X - Textures.bsa` for it, so each plugin can carry two archives of about 2 GB.

**Test:** the file starts with `TES4`, the data size matches, and xEdit opens it without errors (manual check once).

---

## 8. Texture classification and rules

### DDS header

Read the first 148 bytes (decompress only the first block of an archive entry; the prototype reads about 200 bytes through a partial LZ4 decode).
- Height @12, width @16, mip count @28, FourCC @84, caps2 @112 (cubemap = `0x200`).
- If FourCC = `DX10`: DXGI format @128.

### Texture kind (by file-name suffix, before `.dds`)

| Suffix | Kind | Default |
|---|---|---|
| `_n` | Normal (tangent space; alpha = specular) | Upscale + renormalise |
| `_msn` | Model-space normal | Skip |
| `_s` | Specular | Upscale |
| `_g` | Glow | Upscale |
| `_p` | Height / parallax | Upscale (no AI; Lanczos) |
| `_e`, `_em`, `_m`, `_envmask` | Environment / env mask | Skip (`_envmask`: upscale is fine) |
| `_sk` | Skin tint | Skip |
| `_b`, `_bl` | Backlight | Upscale |
| (none) or `_d` | Diffuse | Upscale (alpha kept) |

Also skip cubemaps (caps2 `0x200`).

### Default excluded folders

`textures\actors\character\`, `textures\interface\`, `textures\lod\`, `textures\terrain\` (LOD), `textures\effects\`, `textures\cubemaps\`, `textures\dyndolod\`, `textures\test\`, `textures\shadertests\`.

### Groups (editable rules, evaluated top-down, first match wins)

```json
{
  "groups": [
    { "name": "Clutter",  "match": ["*\\clutter\\*"], "cap": 2048, "maxFactor": 4,
      "model": "realesrgan-x4plus", "normalStrength": 1.4 },
    { "name": "Large",    "match": ["*"],             "cap": 4096, "maxFactor": 4,
      "model": "realesrgan-x4plus", "normalStrength": 1.0 }
  ],
  "minSource": 128,
  "exclude": [ "...see above..." ]
}
```

**Target size:** `target = min(cap, sourceMax × maxFactor)`. Skip if `sourceMax ≥ cap` or `sourceMax < minSource`. Keep the aspect ratio.

**Skipped textures are the user's decision:** `includeSkipped` (optional, omitted when empty) lists the skip reasons to forge anyway: `TooSmall` (below `minSource`), `SkippedKind` (model-space normals, environment maps, skin tints) and `AlreadyAtCap` (forged at their own size: `target = sourceMax`, AI detail without enlarging). Cube maps (`Cubemap`) are not includable: the pipeline handles 2D textures only. The choice lives in Style → Matching → All groups (one checkbox per reason with its live count), because that section already owns the rule-wide settings and Style's Apply re-evaluates the jobs, confirms changes to finished textures and updates the counts, estimate and queue. The Project summary keeps the per-reason counts and links there ("Choose…").

**Automatic small/large separation:** besides path patterns, a rule can match on source size (`sourceMax <= 512`) or kind. The Rules screen shows live counts per group before any processing.

### Look (artistic direction per group)

Each group can carry an optional `look` block that steers how the output looks. Every value defaults to neutral, which gives the plain model output (current behaviour).

```json
"look": {
  "aiStrength": 1.0,
  "sharpen": { "amount": 0.0, "radius": 1.0 },
  "denoise": null,
  "brightness": 0.0, "contrast": 1.0, "gamma": 1.0, "saturation": 1.0, "temperature": 0.0,
  "normalStrength": 1.0,
  "specularScale": 1.0
}
```

| Control | Applies to | Effect |
|---|---|---|
| `aiStrength` (0–1) | all kinds that use the model | Blends the AI output with a plain Lanczos upscale of the source. Below 1, it tames over-sharpened, "painted" AI detail. |
| `sharpen.amount` (0–5), `sharpen.radius` (0.1–10, Gaussian sigma in pixels) | diffuse, glow, backlight | Unsharp mask after resizing. 0 = off. |
| `denoise` (0–1 or null) | models that support it | Denoise strength for models published with a denoise variant (for example `realesr-general-wdn-x4v3`, blended by weight interpolation at load time). Null = the model's default. |
| `brightness` (−1–1), `contrast` (0.5–2), `gamma` (0.5–2), `saturation` (0–2), `temperature` (−1–1, cool to warm) | diffuse, glow, backlight only | Colour grading in linear light after resizing. Never applied to normal, specular, mask or parallax maps, which encode data, not colour. |
| `normalStrength` (0–4) | normal maps | "How 3D": scales the XY of tangent-space normals before renormalising (§10 step 6). Replaces the group-level `normalStrength`, which stays as an alias for compatibility: a `look` without `normalStrength` takes the group value, and when both are present `look.normalStrength` wins. Both are range-checked. |
| `specularScale` (0–2) | specular maps and the specular alpha of normal maps | "How shiny": scales specular intensity, clamped to 0–1. |

Order in §10: upscale → AI-strength blend → resize → sharpen → colour grading (colour kinds) → normal strength (normals) → specular scale → merge alpha → encode.

The look block is part of the rules JSON, so it is saved with the project and exported with the rules. Values outside these ranges are rejected when the rules are loaded. The job store records a hash of the effective look per job, covering only the controls that apply to the job's kind (and not `denoise` while it is not rendered), so editing one control does not mark unrelated kinds as changed. Changing a group's look re-queues its finished jobs only when the user confirms ("Apply to finished textures?").

---

## 9. Upscaling with ONNX Runtime + DirectML

### Session setup

```csharp
var so = new SessionOptions();
so.AppendExecutionProvider_DML(deviceId);              // DXGI adapter index
so.EnableMemoryPattern = false;                        // required by DirectML
so.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;       // required by DirectML
so.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
using var session = new InferenceSession(modelPath, so);
```

- **One session per model**, reused for the whole run. Load lazily.
- Read the scale from the model metadata or by a probe: run a 16×16 input and compare the output size.
- **Precision:** FP32 by default. FP16 models are faster on RTX-class GPUs but slower on Pascal (GTX 10xx), so offer them as an option per model.

### Tiled inference (bounded memory and real pause)

- Tile size 256–512 px (default 384), overlap 16–32 px (default 24).
- Input tensor: NCHW float32, RGB, range 0–1.
- For each tile: extract with overlap → run → crop the overlap from the output (scale × overlap) → write into the output buffer. Optionally feather the seams with a linear blend.
- **Check the pause/cancel token between tiles.** This makes Pause take effect within about one tile (under a second) and Stop finish without corrupt output.
- **Out of video memory:** catch the ORT exception, halve the tile size and retry the image.

### Models

- Default: Real-ESRGAN x4plus (BSD-3). Convert `RealESRGAN_x4plus.pth` (GitHub release) to ONNX with PyTorch, using `torch.onnx.export`, opset 17, and dynamic H/W axes. A one-off script goes in `tools/convert_model.py`.
- More models: the community model database (OpenModelDB) lists texture-oriented models. **Check each model's licence**; some are non-commercial only.
- Models folder: `models\*.onnx` plus an optional `models\<name>.json` sidecar (`displayName`, `scale`, `precision`, `licence`, `recommendedFor: ["diffuse","normal"]`).
- **Model download is part of the UI** (Settings → Models, and a first-run prompt):
  - A model manifest (`models.json`, shipped with the app) lists each downloadable model: name, display name, URL, SHA-256, size, scale, precision, licence, and recommended GPU tier.
  - Converted ONNX models (FP32 and FP16) are published as assets of a `models-vN` GitHub release of this repository, each with its licence. Only models whose licence allows redistribution are hosted (Real-ESRGAN: BSD-3-Clause).
  - The UI shows installed and available models, downloads with progress, Pause/Cancel and resume (HTTP range), and verifies the SHA-256 before moving the file into `%LOCALAPPDATA%\AetheriumForge\models`. Users can delete models and add their own `.onnx` with a sidecar.
  - The download needs the user's confirmation and shows the size and licence first.
- **Discovery contract** (published: [`models-v1`](https://github.com/panagiotispsichopedas/aetherium-forge/releases/tag/models-v1)):
  1. `GET https://api.github.com/repos/panagiotispsichopedas/aetherium-forge/releases?per_page=100` (header `Accept: application/vnd.github+json`, a generic `User-Agent`, no token).
  2. Keep non-draft releases whose tag matches `^models-v(\d+)$` and take the highest number. Never use `/releases/latest`: it can point at a models release or at an app release.
  3. Download that release's `models.json` asset. Fallback when the API is rate-limited (60 requests/hour unauthenticated): `https://github.com/panagiotispsichopedas/aetherium-forge/releases/download/models-v1/models.json`. Cache the manifest with its ETag.
  4. `models.json` has `schemaVersion` (1), `release` and `models[]`. Each model has `name`, `family`, `displayName`, `description`, `architecture`, `parametersMillions`, `fileName`, `url`, `size`, `sha256` (lowercase hex), `sidecarFileName`, `scale`, `precision` (`fp32`/`fp16`), `tier` (`standard`/`low`), `licence`, `licenceFile`, `licenceUrl`, `recommendedFor`, `source`, `input`, `output`, `opset`, `maxAbsDiffVsPyTorch`. The app ignores fields it does not know and refuses a `schemaVersion` it does not support.
  5. Download to `<name>.onnx.partial` (resume with HTTP `Range`), check the size and SHA-256, then move it into the models folder and write the sidecar (also published as an asset).
  - **Trust boundary:** the SHA-256 values come from `models.json` in the same release as the models, so verification proves a download matches the release, not who published it. Integrity rests on write access to this repository's releases; there is no separate signature. The app accepts only `https://github.com/{owner}/{repo}/releases/download/…` URLs and redirects to GitHub's release-asset hosts.
  - New or updated models go in a new `models-vN` release; published assets are never replaced, so a SHA-256 always identifies one file. Rebuild models with `tools/convert_model.py --validate`.

### GPU auto profile

Runs on first launch, when the GPU or driver changes, or on request (Settings → GPU → Recalibrate). Results are stored per adapter (LUID + driver version) and model.

1. **Enumerate adapters** with DXGI (`IDXGIFactory6::EnumAdapterByGpuPreference`, high performance first). Read the name, LUID, dedicated video memory, and whether it is integrated or software. Pick the discrete adapter with the most dedicated memory by default.
2. **Memory budget** from `IDXGIAdapter3::QueryVideoMemoryInfo` (local segment `Budget − CurrentUsage`).
3. **Precision:** if the FP16 model exists, run a short benchmark of FP16 against FP32 at the same tile and keep the faster. FP16 normally wins on RTX-class GPUs; Pascal (GTX 10xx) normally keeps FP32.
4. **Tile size:** starting from a size estimated from the budget, run one tile, measure peak memory use, and grow or halve until it stays below about 80 % of the budget. The upscaler still halves the tile when the GPU runs out of memory at run time.
5. **Throughput:** record seconds per megapixel. This seeds the ETA (§11).
   The profile also stores the free video memory at calibration time (`freeVideoMemoryMiB`) and the tile of the profile it replaced (`previousTileSize`); both are optional, so older `gpu-profiles.json` files still load.

**The app never holds the GPU against itself.** The Style preview keeps its ONNX/DirectML sessions only while it is used: they are released after 60 s idle, when the user leaves Style, before a forge run takes the GPU lock, and before a calibration measures (`IGpuSessionOwner` / `IAppGpuReleaser`). Calibration works from Models & GPU, Settings and the Forge pre-flight (Recalibrate) and is refused only while a forge run is active. A calibration that finds less than half of the dedicated memory free and picks a tile at most half the stored one does not replace the stored profile; the pre-flight flags a profile calibrated on low free memory, one far below its previous tile, or a 64-pixel tile on a 4 GB+ GPU, and offers Recalibrate in place. Memory warnings name this app's own use (a forge run, the Style preview) instead of blaming other processes.
6. **Default model:** low tier (integrated GPU or under 4 GB of dedicated memory) recommends a compact model (for example `realesr-general-x4v3`); otherwise `realesrgan-x4plus`. This only sets the first-run defaults for the groups; the Rules screen keeps the per-group choice.

DXGI interop lives in a separate `AetheriumForge.Native` project that uses `LibraryImport` with `AllowUnsafeBlocks`, so Core stays free of unsafe code (§4.2).

---

## 10. Per-texture processing (reference: prototype `run.py`)

1. **Extract** the DDS from its archive → `work\src\...`.
2. **Decode:** `texconv -nologo -y -ft png -f R8G8B8A8_UNORM -o <dir> <file.dds>` (accepts many files per call).
3. **Split:** RGB → model input. Keep alpha only if `min(alpha) < 255`.
4. **Upscale** RGB with the group's model (tiled, DirectML).
5. **Resize** to the target size (Lanczos/Mitchell) and keep the aspect ratio.
6. **Normal maps:** convert RGB to a vector `v = rgb/127.5 − 1`, multiply XY by the group's normal strength, clamp Z to at least 0.05, normalise, and convert back. Never feed alpha (specular) through the AI; upscale it with bicubic.
   - **Look** (§8): apply the group's look controls in the order given there (AI-strength blend, sharpen, colour grading, specular scale). With the neutral defaults this step changes nothing.
7. **Merge alpha** (resized with bicubic) if it was kept.
8. **Encode:** `texconv -nologo -y -f BC7_UNORM -m 0 -o <tmpOut> <file.png>` (BC7 is GPU-accelerated by default; `-gpu N` selects the adapter, `-nogpu` is the fallback).
9. **Commit atomically:** move the finished DDS from `tmpOut` to `output\textures\...`, then mark the job **Done** in the database. **Only this step makes an item count as finished.**

---

## 11. Pipeline and concurrency

```
[Scan] → JobStore (SQLite)
          │
          ▼
 Producer ─► Channel<Job>(bounded 8) ─► Decode (CPU, N workers)
                                         ─► Channel(bounded 4) ─► Upscale (GPU, 1 worker, tiled)
                                         ─► Channel(bounded 4) ─► PostProcess (CPU, N workers)
                                         ─► Channel(bounded 4) ─► Encode (texconv, 2 workers) ─► Commit
```

- `System.Threading.Channels` with **bounded** capacity, so memory stays flat and the GPU never waits on the CPU.
- Use **one GPU worker per adapter**. DirectML sessions aren't designed for parallel runs on one adapter.
- **Pause:** a `PauseTokenSource` (an async manual-reset gate) checked by the producer, by every stage before each item, and by the upscaler between tiles. Items in progress keep their state in memory and continue after Resume.
- **Stop:** cancel the `CancellationToken`. Each stage finishes or abandons its current item. Abandoned items go back to `Queued`. Temporary files are cleaned on the next start.
- **Crash or power loss:** on start, interrupted jobs (`Running`) return to `Queued`, and the `work\` folder is wiped. `Done`, `Failed` and `Skipped` keep their state; failed jobs are retried only on request (Queue screen → Retry).
- **Progress:** each stage reports `PipelineProgress` (item, stage, percent, tiles done/total, timings) through an `IProgress<T>`/`Channel` that the UI consumes on the dispatcher (throttled to about 10 Hz).
- **ETA:** an exponential moving average of the seconds per megapixel (source) per model, multiplied by the remaining megapixels. This is far more accurate than a per-item average, because sizes vary from 128² to 2048².
- **GPU telemetry** (optional): DXGI `QueryVideoMemoryInfo` for video memory; NVML (NVIDIA) for load if present.

---

## 12. Job store (SQLite)

```sql
CREATE TABLE project (key TEXT PRIMARY KEY, value TEXT);          -- game path, rules JSON, scan date...
CREATE TABLE job (
  id INTEGER PRIMARY KEY,
  path TEXT UNIQUE NOT NULL,         -- textures\...\x.dds (lowercase)
  archive TEXT NOT NULL,             -- source BSA
  src_w INT, src_h INT, format TEXT, kind TEXT,
  grp TEXT, target INT, model TEXT,
  state TEXT NOT NULL,               -- Queued|Running|Done|Failed|Skipped
  attempts INT DEFAULT 0, error TEXT,
  seconds REAL, finished_at TEXT
);
CREATE INDEX job_state ON job(state);
CREATE TABLE run (id INTEGER PRIMARY KEY, started TEXT, ended TEXT, done INT, failed INT);
```

- **Import** from the prototype (`Jobs/PrototypeImporter`, M7): every `<prototype folder>\mod\textures\...` DDS that matches a job becomes `Done`, and `failed.txt` entries become `Failed`. The user may pick the prototype root or its `mod` folder.
  - **Match:** the file's path under `mod` is normalised (`GamePath.Normalize`) and must be a job of the project. The job must be `Queued` or `Failed` (`Done` only with force; `Running` and `Skipped` jobs are never touched). The DDS header must be BC7, its larger side must equal the job's target, and the other side must be within one pixel of the source aspect ratio. The file must be at least as long as its header's BC7 mip chain, so a file the prototype is still writing is skipped as unreadable. Mismatches, unknown paths and unreadable files are reported with a reason and are not imported.
  - **Placement:** the file goes exactly where the pipeline writes it (`output\<path>`). It is a **hard link** when the prototype and the project are on the same volume, else a copy. Either way the project is self-contained, and the prototype folder can be deleted afterwards. Imported jobs get no time and no look hash (the prototype recorded neither), so look-change flows treat them as "different look".
  - **failed.txt:** one game path per line; blank lines are ignored. An entry marks a `Queued` job `Failed` with the error "Failed in the prototype (imported from prototype)" and one attempt. A finished DDS for the same path wins over the entry.
  - **Consistency:** files are staged in `output\.aetherium-tmp\import-<id>` and saved in batches of 64, one transaction per batch. Inside the transaction the rows change first, then only the files of rows that changed are moved into place (previous outputs kept as backups), then it commits; a failed move or commit restores the previous outputs, so files and rows always agree, even if a forge run starts during the import. A cancel discards only the unsaved current batch. A dry run writes nothing. A real import writes a summary to `logs\prototype-import-yyyyMMdd-HHmmss.txt`: imported, linked vs copied, skipped by reason, and every skipped entry.
  - **Lock:** the importer never takes `ProjectLock`; the app already holds it. `aetherium-forge import <project> --prototype <folder> [--force] [--dry-run]` takes it and refuses while the app has the project open. In the app, the Project step has "Import from prototype…": folder picker, dry-run summary, confirm, progress, result banner. It is locked while a scan or forge runs.
- **Rescan** (after the user installs mods): recompute the gap set. Jobs no longer in it become `Skipped (now provided by a mod)`; new gaps are `Queued`.

---

## 12a. Meshes and the texture-to-mesh index (M9a)

M9 adds a 3D preview to the Style page: the real mesh, with the texture applied. M9a is the Core half: a NIF reader and an index of which meshes use which texture. The contracts are in `Core/Meshes/MeshContracts.cs` (`INifReader`, `PreviewMesh`, `MeshPart`, `MeshMaterial`, `ITextureMeshIndex`, `MeshUsage`).

### NIF reader (`Meshes/NifReader`)

Skyrim SE NIFs only: version 20.2.0.7, user version 12, BS version 100. Field layouts follow the niftools `nif.xml`. `Read` never throws on an unknown block: it skips the block by its size and adds a warning. It throws `InvalidDataException` only when the file is not a NIF it can read.

| Block | Support |
|---|---|
| Header | Block types, block type indices (the PhysX bit is masked), block sizes, string table, groups; root references from the footer (block 0 when the footer is missing). |
| `NiNode`, `BSFadeNode`, `BSLeafAnimNode`, and other `NiNode` subclasses (`BSMultiBoundNode`, `BSOrderedNode`, `NiSwitchNode`, `NiLODNode`, `NiBillboardNode`, …) | Transform hierarchy. Each node's transform (translation, 3×3 rotation, uniform scale) is combined from the roots down, so every part comes out in model space. Fields after the `NiNode` part are skipped by block size. |
| `BSTriShape`, `BSMeshLODTriShape`, `BSSubIndexTriShape` | Plain geometry. The `BSVertexDesc` gives the vertex size, the attribute flags and the offsets of the UV, normal, tangent and colour fields. Positions are full floats in Skyrim SE meshes even when the *Full_Precision* flag is clear. Half floats are accepted when the position field is only 8 bytes, which the reader tells from the offset of the first other attribute. Positions stored as NaN (some vanilla effect meshes have them) are set to the origin, with a warning. UVs are half floats. Normals and tangents are bytes mapped from 0..255 to −1..1. The bitangent is split across three fields: X in the position's W, Y in the normal's W byte, Z in the tangent's W byte. Vertex colours are RGBA bytes, and are kept only when shader flag 2 *Vertex_Colors* is set. Triangles are 16-bit. Shapes without normals get normals computed from the faces. LOD and segment data at the end of the block is skipped. |
| Skinned shapes (with a skin instance) | Shown in bind pose without skinning, with a warning. When the shape holds no vertex data, the vertex buffer and triangles come from `NiSkinPartition`: the partition triangles are mapped through the vertex map, and strips are converted to triangles. |
| `BSDynamicTriShape` | Skipped, with a warning. |
| `BSLightingShaderProperty` | Shader flags 1 and 2 (*Model_Space_Normals* is flag 1 bit 12, *Double_Sided* is flag 2 bit 4), UV offset and scale (applied to the UVs), emissive colour and multiple, alpha, glossiness, specular colour and strength, and the `BSShaderTextureSet`. |
| `BSShaderTextureSet` | Up to 8 slots (`TextureSlot`). Paths are canonical: lowercase, backslashes, a leading `data\` or an absolute `…\data\` part removed, and `textures\` added when missing. Empty slots are left out. |
| `NiAlphaProperty` | Blend (flag bit 0), test (flag bit 9), and the threshold. |
| `BSEffectShaderProperty` | The source texture becomes the diffuse texture, with a warning. |
| Collision (`bhk*`), animation (`*Controller`, `*Interpolator`, `NiControllerSequence`, …), particle modifiers and emitters (`NiPSys*`, `BSPSys*`), multi-bounds (`BSMultiBound*`), cameras and extra data (`*ExtraData`, `BSXFlags`, `BSBound`, …) | Skipped without a warning, because they draw nothing. A node transform that is not finite (set by an animation at run time) is replaced by identity, with a warning. |
| Any other block | Skipped by its size. One warning per type with the count. |

Skyrim LE NIFs (BS version 83) are rejected by `Read` with a clear `InvalidDataException`. Their geometry (`NiTriShape` with `NiTriShapeData`) is a separate format and is not drawn yet. The texture pass reads them, though (see below).

### Texture pass (`NifReader.ScanTextures`)

The index does not need the geometry. `ScanTextures(NifRangeReader, randomAccess)` reads the header first (16 KiB, grown when the header is longer). Then it reads only the `BSShaderTextureSet` and `BSEffectShaderProperty` blocks.

- **Loose file:** the blocks are read at their offsets, and blocks less than 64 KiB apart are merged into one read. Geometry bytes are never read.
- **Archive entry:** the entry is LZ4-compressed, so it is read as one prefix that ends at the last texture block.

The pass also reports the block types that a full `Read` would warn about. It accepts Skyrim LE headers and flags the mesh as legacy, because their texture sets use the same layout.

### Index (`Meshes/TextureMeshIndex`)

- **Winners:** meshes are resolved like textures (`Game/ArchiveTiers`, also used by `TextureScanner`). First the base archives (the INI list, then the implicit masters and the Creation Club plugins), then the mod archives in load order, then loose files under `Data\meshes`. The last one wins. Only the winning copy of each path is indexed. Base-archive winners are *vanilla*.
- **Build:** `BuildAsync(profile, progress, ct)` is explicit. It is incremental: a mesh whose origin and stamp are unchanged keeps its rows. The stamp is the texture-pass version, the archive length, the archive write time, and the entry's offset and size; for a loose file it is the version, the file length and the write time. Raising the version makes the next build read every mesh again. New or changed meshes are read in parallel (at most 8 workers, one core left free), in archive and offset order, so reads stay mostly sequential on hard disks. Meshes that no longer win are removed. Everything is written in one transaction. Meshes that cannot be read are kept with their error, so they are not retried until they change.
- **Queries:** `FindMeshesAsync(texture)` lists vanilla meshes first, then Skyrim SE meshes before LE ones, then by slot and path. `LoadMeshAsync(mesh)` returns the winning copy's bytes: a loose file, or the entry from the winning archive. Archives are opened once and kept until the index is disposed.
- **Schema:** the tables are created by `JobStore` (`CREATE TABLE IF NOT EXISTS`, the same upgrade path as `texture_look`), so opening an older `forge.db` adds them:

```sql
CREATE TABLE mesh_file (
  path TEXT PRIMARY KEY,             -- meshes\...\x.nif (canonical)
  origin TEXT NOT NULL,              -- winning archive file name, or 'loose'
  is_vanilla INT NOT NULL,           -- 1 when the winner is a base-game archive
  legacy INT NOT NULL DEFAULT 0,     -- 1 for a Skyrim LE NIF (indexed, not drawable)
  stamp TEXT NOT NULL,               -- change detection for incremental builds
  warning_types TEXT,                -- comma-separated block types a full read warns about
  error TEXT                         -- why the mesh could not be read
);
CREATE TABLE mesh_texture (
  texture TEXT NOT NULL,             -- textures\...\x.dds (canonical)
  mesh TEXT NOT NULL,
  slot INT NOT NULL,                 -- TextureSlot
  PRIMARY KEY (texture, mesh, slot)
) WITHOUT ROWID;
CREATE INDEX mesh_texture_mesh ON mesh_texture(mesh);
```

### CLI

- `aetherium-forge mesh-index [--project <dir>]` builds or refreshes the index of an existing project. It takes the project lock. It prints the number of winning meshes (vanilla and mod), how many were read, unchanged, removed and unreadable, the texture links, the time, missing archives, the block types that the preview skips or only partly supports (by the number of meshes), and the reasons meshes were unreadable.
- `aetherium-forge mesh-info <texture> [--project <dir>]` lists the meshes that use a texture (vanilla first, with slot and origin). It then parses the first mesh and prints its parts, vertex and triangle counts, bounds, material flags, texture slots and warnings. It reads the project without locking it.

Both commands are registered in `CompositionRoot` through `AddMeshPreview()` (`INifReader` and `TextureMeshIndexFactory`).

### Lighting, real meshes and data conventions (M9c)

The user judges an upscale on the real mesh under light they control, so lighting is a core part of the preview, not polish. M9b built the viewport (`AetheriumForge.Rendering`: `MeshViewport`, `OrbitCamera`, the before/after split). M9c adds the lighting controls, loads real meshes with their real textures, and settles the data conventions with measurements on vanilla assets.

**Lighting model.** `LightRig` (immutable, `Rendering/Lighting`) has these parts:

- **Key light:** a directional light with azimuth, elevation, intensity and colour temperature (1,800–10,000 K, Tanner Helland's black-body fit).
- **Ambient:** a hemisphere ambient that blends a sky colour from above into a ground colour from below, times an intensity.
- **Torch:** one point light. It orbits the mesh with an angle, a height and a horizontal distance, and has a falloff radius. The height, distance and radius are in multiples of the mesh's bounding radius, so one rig suits a dagger and a dragon. Its colour is RGB or Kelvin. The falloff is a smooth window that reaches exactly 0 at the radius.
- **Exposure** in stops, and **light follows camera** (the key azimuth turns with the camera yaw).
- **Auto-orbit:** turns the camera, the key light or the torch at a set speed. Turning a light edits the rig, so the panel and the saved rig show where the light really is.
- **Preview-only switches:** specular on/off, a normal-strength multiplier (it scales the tangent-space slope, or blends model-space normals with the geometric normal), and the background (neutral grey, dark, or a sky gradient from the ambient colours).

Shading is a simplified `BSLightingShader` in linear light:

- diffuse × (ambient + key N·L + torch N·L × falloff);
- Blinn-Phong specular, masked by the normal-map alpha;
- emissive;
- alpha test or alpha blend;
- sRGB output.

**Fair comparison.** `SceneLighting.Resolve` turns the rig, the camera yaw and the mesh bounds into the frame's light vectors once per frame. The viewport sets them once and draws both halves in one pass. The shader chooses the before or after texture set per pixel (`gl_FragCoord.x` against the split). The only per-half difference in the code is which textures are bound to units 0–2 (before) and 3–5 (after).

**Lighting panel.** `LightingPanel` (`Rendering/Controls`) is a self-contained control. 9d docks it beside the Style preview with `panel.AttachTo(viewport)`, which shares one rig both ways and feeds the camera state to the gizmo. It contains:

- presets;
- a key-light gizmo and sliders;
- the ambient colours (RGB with swatches);
- the torch;
- the view extras.

The gizmo (`LightGizmo`, maths in `LightGizmoMath`) is an orthographic view of the upper hemisphere from above, turned so that its top is the camera's view direction. The centre is the zenith, the rim is the horizon, and a point at radius r has elevation acos(r). Alt+left drag in the viewport also moves the key light. `MeshPreviewPanel` draws a corner indicator: the key light and the torch in view space, filled when in front of the mesh and a ring when behind it.

**Presets.** The built-in presets are Studio (the default), Exterior noon, Overcast, Dusk, Night (moon), Dungeon torch and Candle-lit interior. Users can save, rename and delete their own presets (`LightPresetLibrary`):

- names are trimmed, at most 60 characters, and unique without regard to case, built-in names included;
- built-in presets are read-only.

Applying a preset takes its lighting (key, ambient, torch, exposure, follow-camera) and keeps the view settings (auto-orbit, specular, normal strength, background).

`AppSettingsLightRigStore` (App) stores the presets as JSON (`LightRigJson`) in the app-level `app.db` setting table:

- `preview.lightPresets` holds the user presets;
- `preview.lastLightRig` holds the rig in use, saved 0.75 s after the last change and restored when the preview opens.

Missing or out-of-range fields load as the Studio value or clamped. An unreadable value loads as "nothing stored".

**Before and after textures.** Each texture slot of each part is resolved separately (`PreviewTextureResolution`, `MeshPreviewTextureLoader`, `MeshTextureSets`):

- **Before** is the copy the game loads (`LoadOrderTextureLocator`). Loose files in Data win over every archive. Among archives, the last one in load order wins: base archives first, then the plugins' archives, as in `ArchiveTiers`. Reads go through `ArchiveTextureSource`, and texconv decodes the files to RGBA.
- **After** is the finished upscaled file at `<project>\output\textures\...` when one exists. Otherwise "after" equals "before", and the preview says "no upscaled version yet".
- A texture that neither the load order nor the output folder has shows a neutral placeholder in both halves.
- Slot 2 is drawn as a glow map only when the file is named `_g` or `_glow`. Other shaders put skin tints or detail maps in that slot.
- An image shared by several parts is uploaded once.

A preview upscale of a single texture for "after" is not part of M9c. 9d adds it to the Style page ("Upscale this mesh's textures", below).

**Defaults found on vanilla assets (M9c).** `MeshConventionProbe` measures each convention. The dev window prints the measurements for any loaded mesh.

| Question | Measurement | Default |
|---|---|---|
| Triangle winding | 1,480 of 1,489 parts of 408 vanilla architecture, clutter, dungeon and furniture meshes are counter-clockwise against their stored normals (0 clockwise) | Counter-clockwise front faces; back faces culled unless the material is two-sided (`CullBackFaces`) |
| Tangent arrays | Over 1,484 parts, the stored "bitangent" array follows dP/dU (mean cosine 0.98) and the stored "tangent" array follows dP/dV (0.96) | The NIF's bitangents are the +U tangents (`NifTangentsSwapped`, `GpuMeshData.Build`) |
| Normal-map green channel | Curl of the slope field: a real height field has none, so the wrong Y sign adds curl. 29 of 31 vanilla `_n` maps (architecture, clutter, dungeons) have less curl with +Y towards the bottom of the image (relative curl ≈0.45 against ≈0.7) | Green down, "DirectX" (`NormalGreenUp = false`); the procedural test textures follow it too |
| `_msn` channel order | Each signed permutation of RGB, fitted against vertex normals on 62 vanilla body, hand and head parts: X = R, Y = B, Z = G wins on 53 parts (mean cosine ≈0.97). The outliers are posed load-screen meshes. | `ModelSpaceSkyrimOrder = true` (the shader reads `.rbg`) |

A visual check on `meshes\architecture\whiterun\wrclutter\wrcoffin01.nif` under a grazing torch agrees: with the default the carving's upper edges catch the light, and with green up the relief reads inverted. The dev window keeps a toggle for each convention.

Known limit: the reader flattens node transforms into the vertices, so a model-space map on a part under a rotated node (posed load-screen art) is shaded in the wrong frame. Skinned parts are drawn in bind pose, and the mesh warnings say so.

**Dev window.** Run `AetheriumForge.exe --dev-3d [--project <dir>]`. The window:

- opens the last project, or the one given;
- reads `forge.db` read-only and copies it with SQLite's backup API to `%LOCALAPPDATA%\AetheriumForge\dev-3d\shadow-<hash>\forge.db`, which holds the mesh index, so the window works while the app holds the project lock;
- finds the meshes that use a texture (vanilla first), loads the chosen one, and shows its warnings, the source of every texture slot and the convention measurements.

`--capture <dir>\shot.png [--mesh <path>]...` saves frames of real meshes under several presets, with the torch, and with each convention flipped, writes a report, and exits.

### The 3D view in Style (M9d)

M9d puts the 3D mesh view into the main app's Style page, beside the 2D texture view, with its settings. The dev window stays as a test harness.

**Preview modes.** The Style preview has a mode switch: **2D texture** (the channel views, Lit 2D, zoom and pan) and **3D mesh**. Both keep the before/after split, and both use the same split value (`CompareViewModel.Split`), so the line stays where it was when the mode changes. The two toolbars have the same height, the 3D side column has a fixed width, and the 3D notice sits over the view, so switching modes or loading a mesh never moves the layout.

**Mesh list.** The texture that the preview shows is the texture whose meshes the 3D view lists. It can come from a group's texture list, Preview random, or a search result. The list shows **every mesh that uses the texture**, vanilla first (★) and Skyrim LE meshes last (`TextureMeshIndex.FindMeshesAsync`), with the file name and its folder. The first mesh is shown at once, and the user can pick another. The one search box under the preview matches finished texture paths and mesh names (`TextureMeshIndex.SearchMeshesAsync`, any part of the path). A mesh result switches to 3D and shows that mesh, so the user never needs to type a texture path to find a mesh. Work runs only while the 3D view is shown: a texture picked in 2D is listed when the user opens 3D.

**Mouse.** By default a left drag **turns the object** about its centre (`MeshViewport.DragRotatesObject`): the lights stay where they are relative to the view, so the light moves across the surface. The shader applies the turn (`uModel`) to positions, normals, tangents and `_msn` normals; lighting stays in world space. "Orbit camera" in the toolbar switches the left drag back to the camera orbit, and Ctrl+drag always does the other one. The whole viewport is hit-testable (`ICustomHitTest`): the GL surface draws nothing Avalonia's hit tester sees, so without it every pointer event went to the border behind the view and only the split line responded. Shift or middle drag pans, the wheel zooms, Alt+drag moves the key light, double-click or F frames the object, and R resets the view and the turn.

**Lighting.** `LightingPanel` is docked in the side column under the mesh list, with presets, the key light, ambient, the torch, auto-orbit, exposure and the background; its rig and presets are kept in `app.db` (`ILightRigStore`), and the last rig is saved when the page closes or 3D mode ends. The convention toggles (normal maps green up, NIF tangents swapped, `_msn` order, back-face culling, the light-direction indicator) are in a collapsed **Advanced** expander under it.

**After, per texture.** `PreviewTextureResolution.Plan` decides, in this order:

1. the finished output file (`<project>\output\textures\...`) when it exists;
2. else an on-demand **preview** upscale made in this session (`AfterTextureSource.Preview`);
3. else the texture as it is ("after" = "before").

The after label of the split says which: "finished upscale", "preview upscale", "partly upscaled" or "not upscaled yet". When no drawn texture of the mesh has an upscaled version, the 3D view's one notice says "No upscaled version yet" with the button **Upscale this mesh's textures**.

**Upscale this mesh's textures.** The action upscales only the textures the shown mesh draws: its diffuse and normal maps that have a job in the project's rules (a group, not skipped), and only those without a finished file or an earlier preview. It goes through the Style preview's own pipeline (`PreviewMeshTextureUpscaler` over `PreviewEngine`): the same GPU work lock and preview gate, the job's target size, the group's model, and the project's applied look (all, group and texture levels) rendered on top. The engine caches the upscaled samples in memory and in the project's `work\preview` folder, which is the temporary preview location; nothing is written to `output`. It shows "Upscaling 1 of 2: x.dds" with a progress bar and a **Cancel** button in a fixed-width slot of the toolbar. It is locked while a forge run is active (with the reason in its tooltip), and a GPU held by another job stops it with that reason in the notice. When it ends (done, cancelled, blocked or failed), the preview's GPU sessions are released at once, as the walkthrough fixes do when the user leaves Style. Applying looks or models drops the previews, since they no longer match.

**Mesh index in the app.** `ProjectMeshService` (App) opens the index in the open project's own `forge.db`, the file the project session holds the lock for; the dev window's shadow copy was only a workaround. It loads the game profile and the texture locator once per project, in the background.

- After a scan, the Scan page starts an incremental build in the background (`IMeshIndexBuilder.StartBuild`). The status bar shows the phase and a progress bar with **Cancel**; a cancelled build keeps the previous index.
- When the index is missing, the 3D view says so and offers **Build the mesh index**. When the build finishes, the 3D view lists the meshes of the shown texture.
- Opening another project stops a build of the old one and closes its index.

On the reference load order the first build reads all 49,153 winning meshes in about a minute; later builds only read changed meshes.

**Fallbacks.**

- A texture that no mesh uses: the 3D view says so and offers **Show in 2D**.
- A mesh that cannot be drawn (Skyrim LE, or data the reader cannot read): the reason shows in the notice, with **Show the next mesh** (or **Show in 2D** after the last mesh).
- texconv missing: the mesh is drawn with neutral textures and the notice says why.

**Check run.** `AetheriumForge.exe --capture-style <dir>\shot.png [--project <dir>] [--texture <path>]... [--mesh <path>]...` opens the main window at 1920×1050, opens the project, builds the index when it is missing, shows each texture's first mesh and each mesh (through the search) in the 3D view, saves the GL frame, the window layer and a report, then drives mouse input through the window's hit test and routed pointer events (drag, Ctrl+drag, Shift+drag, wheel, double-click, split-line drag) and reports what each one changed, and closes. It skips the single-instance guard, so it runs beside an open app, but it cannot open a project that app holds. Picking a texture also starts the 2D preview of that texture, which upscales it on the GPU when it is not cached; use `--mesh` alone to keep the GPU free.

---

## 13. Packaging (any mod manager)

1. **Plan the archives:** sort the finished textures by path and fill archives up to about 1.9 GB each. Two archives per plugin: `AetheriumForge - Textures NN.bsa` and `AetheriumForge - Textures NN - Textures.bsa`.
2. **Write the plugins** (section 7) and the archives (section 6). Validate each archive by reopening it.
3. **FOMOD metadata:** `fomod\info.xml` with `Name`, `Author`, `Version`, `Description`, `Website`. MO2 reads this. Vortex ignores it for a local zip install and names the mod after the zip file (seen in the M6 live check), so the zip name must read well on its own (`Aetherium Forge Textures 1.0.0.zip`).
4. **Readme** (`AetheriumForge - README.txt`) with the model(s), rules, texture count, date, and load-order guidance:
   - "Load these plugins **early**: right after the base game and Creation Club plugins. Loose textures from any mod always win, and so do later mods' archives."
   - "Re-run Aetherium Forge (Rescan → Forge → Package) after installing new texture mods."
   - A Vortex note: check in the Plugins tab that the plugins are enabled (Vortex can show them enabled without writing `Plugins.txt` until it restarts; restart Vortex and re-enable if the game doesn't load them), that Vortex names the mod after the zip, and that its "no source" warning is cleared by setting Source to "Other".
5. **Zip** everything (`System.IO.Compression.ZipFile`, store mode for the archives since they're already compressed). The zip goes to the project folder.
6. **Afterwards:** remind the user to re-run PGPatcher/ParallaxGen (new textures) and TexGen/DynDOLOD (LOD uses textures).

**Licensing note shown in the UI:** output contains derivatives of Bethesda and mod textures and is for personal use only. Don't redistribute it.

**Builder decisions (M6, `PackageBuilder` / `ArchivePlanner`):**
- **Input:** `Done` jobs only. Each job's file is `output\<job path>`. A path outside `output\textures`, inside `.aetherium-tmp`, reached through a junction or symbolic link, or with `.`/`..` or device-name (`con`, `lpt1`, …) segments is left out. `BuildAsync` checks every planned file the same way again before writing. So are missing and zero-length files. Each such group becomes one plan warning that lists up to 5 examples.
- **Split:** files sorted by canonical path (ordinal), filled greedily up to `MaxArchiveBytes` (default 1,900 MiB, at most `int.MaxValue`). A single file over the limit gets its own archive. Archives pair up per plugin in order: `NN.bsa` first, then `NN - Textures.bsa`. The last plugin may have only `NN.bsa`. Numbering starts at `01`.
- **Disk check:** needs about 2 × source bytes + 64 MiB on the project drive (staged archives + zip). Less free space is a warning, not an error. When free space can't be read, `FreeBytesAtOutput` is 0 and the plan carries a warning.
- **Zip:** `<project>\<ModName> <Version>.zip`. Invalid file-name characters become `_`. Entries: `fomod/info.xml` (UTF-8), the readme (UTF-8 with BOM, CRLF), plugins, then archives. `.bsa` entries are stored, everything else is deflated. The zip is written as `<zip>.partial` and moved over any existing zip only on success.
- **Staging:** `<project>\.aetherium-package\`, cleared before a build and removed afterwards, including on failure or cancel. An archive whose `Validated` is false fails the build. Because staging is gone afterwards, `PackageResult.Archives[].Path` is the archive's entry name in the zip, not a file path.
- **Texts:** the plugin SNAM lists at most 3 models (`+N more`) and is capped at 500 characters. Mod name and version must not contain control characters; that rule applies to the CLI and to `PlanAsync`/`BuildAsync`.
- **Lock:** the builder never takes `ProjectLock`. The app already holds it for the open project. `aetherium-forge package [--project] [--name] [--version] [--max-archive-mb]` takes it and refuses while the app has the project open.

---

## 14. UI (Avalonia)

### Structure (approved redesign, applied after the M4/M5 pages merge)

The app follows the workflow, not the build order. The left rail is a **stepper** with each step's status, a project card on top (name, folder, queued and done counts) and a run mini-progress at the bottom that is visible from every page. A status bar shows project, GPU memory and run state.

| Step | Replaces | Contents |
|---|---|---|
| **1 · Project** | Scan | Game detection, project folder, scan and rescan, a trimmed summary (four tiles: Textures to forge, Vanilla textures found, Skipped, Estimated output), "Next: Style". |
| **2 · Style** | Rules + Compare | Groups on the left (drag to reorder; first match wins), a large before/after preview in the centre (2D texture or 3D mesh, §12a M9d) with the sample strip and one search box for textures and meshes, and a right panel with **Matching** (patterns, size range, kinds), **Output** (model, largest size, scale) and **Look** (§8 sliders and presets) tabs. Every group setting is edited here and only here, including the model and relief (normal strength). One action bar: Apply, Revert, unsaved-changes indicator, and confirmation before finished textures change. |
| **3 · Forge** | Run + Queue | **Pre-flight checklist** (project scanned, models installed, GPU calibrated, texconv found, disk space), each failed check with a fix button. Start is disabled until the required checks pass. Below it: overall progress and ETA, stage lanes, and six tabs In progress / Queued / Failed / Done / Skipped / Log (Skipped shows what the rules or the user skipped, so Change model can bring it back). Filters and bulk actions (Retry, Skip, Re-queue, Change model) live in the tabs and are locked with a visible reason while forging. When Start is unavailable, a banner says why and carries the fix button of the first failed required check. The checks re-run (debounced, about 300 ms) when Forge opens, the project or the run's model changes, and a run ends. |
| **4 · Package** | Package | M6 (below). |
| Models & GPU (tool) | Models + Settings | Downloads, calibration, adapter, advanced settings. Also reached from pre-flight fixes. |

**Rules for every page**
- The primary action sits bottom-right in an `ActionBar`. Destructive choices are never the accent or the default.
- Errors, warnings and info use one `StatusBanner` pattern, with a severity that matches the message (a hint or a busy GPU is a warning, a failed run an error). Blocked actions always say why and offer the fix (Style's blocked Apply: Go to Forge, Show the problem or Go to Project; Forge's blocked Start: the failed check's fix).
- While forging, Scan, Rescan, Open project and Apply are locked, with a banner. Leaving a page with unsaved changes asks first, and so does picking another group in Style while the Group look has unsaved edits (No keeps the edited group).
- **Theme:** follows the OS by default. The user can override it in Models & GPU → Settings (or the rail menu): **System / Light / Dark**, applied instantly through `RequestedThemeVariant`.
  - The choice is stored in the app-level settings database `%LOCALAPPDATA%\AetheriumForge\app.db` (SQLite, table `setting(key TEXT PRIMARY KEY, value TEXT)`), not in a project.
  - App preferences that were in `app-settings.json` (recent projects, last project, first-run dismissal) move to the same database, with a one-time import of the old file.
- **Design system:** one `Theme/AetheriumTheme.axaml` resource dictionary (Light and Dark `ThemeDictionaries`, tuned dark-first).
  - Semantic brushes Success, Warning, Danger and Info, kept separate from the ember accent.
  - Type ramp 28/20/15/13/11.
  - Spacing 4/8/12/16/24/32.
  - One card style.
  - Shared controls: `PageHeader`, `ActionBar`, `StatusBanner`, `EmptyState`, `StatTile`, `StageLane`, `ChecklistItem`, `ConfirmFlyout`.
  - No hex colours in views.
- **Accessibility:** `AutomationProperties.Name` on every icon button (a test scans every view, like the hex-colour test); state is never shown by colour alone (banners, checks and steps carry a glyph and a spoken label, inline errors start with ✖).
- **Keys:** `Ctrl+1…4` steps, `Ctrl+Enter` start (Forge), `Space` pause / resume (Forge; not while a text box, list, combo box or slider has the focus, and a focused button keeps its own Space), `Ctrl+S` apply (Style). The main window routes these three to the current page wherever the focus is (`IPageShortcuts`). In the preview (click it or tab to it first), arrows pan, `+`/`-` zoom and `[`/`]` move the split. `Ctrl+R` renders and `Ctrl+Z` undoes a render in Style.
- **First-run walkthrough:** a "Getting started" banner above every page leads a new user Project → Style → Forge: scan, keep the default style (or adjust and apply), fix the failed pre-flight checks, then Start. Each stage has a button to the page that has the next action ("Back to Forge" after a fix opened Models & GPU), so there is no dead end. ✕ or "Finish the guide" dismisses it for good (`walkthrough.dismissed` in app.db).
- **Wording:**
  - "Textures to forge" (not "Gaps").
  - "Largest size" / "Up to ×N" (not "Cap" / "Max factor").
  - "Relief" for normal strength, "Shine" for specular scale (in every UI string, including the Look rows and the look summaries).
  - "Fast preview" (not "draft"). Since phase B the preview renders only on Render, so no draft render is shown to the user.
  - Core APIs and database columns keep their names (`Cap`, `MaxFactor`, `NormalStrength`, `SpecularScale`, the gap set).

### Walkthrough fixes (2026-12-01)

- **One run notice per page.** A page shows at most one run-state notice (the shell's forging banner on Project and Style, "State: Running" on Forge, the Settings banner); every control a run locks explains itself in its disabled tooltip.
- **One formatter.** Counts use the current culture (`DisplayFormat.Count`), every ETA goes through `EtaFormatter` (`DisplayFormat.Eta`).
- **Project:** a project is a folder (`forge.db` with the scan and jobs, `work\`, `output\`; no separate project file). Scan and Prototype import share one row; "Rescan open project" shows only when Scan would target another folder; missing recent projects are hidden and each entry has a ×.
- **Style:** the preview never opens empty (a sample is picked when Style opens; otherwise an empty state says what to do); each group expands to its textures, 100 at a time; a diffuse travels with its `_n` normal map and the **Lit** channel shades it with that normal map (before and after). Results show in the action bar, dismissible and self-hiding.

### Style 3D view (M9d)

- **Mode switch** at the left of the preview toolbar: **2D texture** | **3D mesh** (accent on the active one). The 3D toolbar has the same height as the 2D one: drag mode (Turn object / Orbit camera), Frame and Reset view as icon buttons, the split slider, and a fixed-width slot that holds either **Upscale mesh textures** or its progress and **Cancel**.
- **Layout at 1080p:** the 3D view and a 320 px side column share the centre. The side column holds the mesh list (fixed height, "N meshes use x.dds"), the lighting panel (its own scroll) and the collapsed **Advanced** expander. Nothing in the column changes the outer layout.
- **One notice at most**, over the bottom-right corner of the 3D view, with at most one button: Build the mesh index, Show in 2D, Show the next mesh, or Upscale this mesh's textures. The status line under the preview shows the 2D or the 3D status, in the same place.
- **Status bar:** the mesh index build shows its phase, a small progress bar and **Cancel**; "Mesh index ready: N meshes" hides itself after 15 s.

### Screen contents (as built in M4/M5; the structure above regroups them)

| Screen | Contents | Key interactions |
|---|---|---|
| **Scan** | Detected game (path, version, store), profile files, plugin count, drives with free space and the chosen project folder, plus a "Scan" button | Override paths; the scan runs async with a progress bar; summary cards by group, kind and resolution |
| **Rules** | Group list (pattern, size range, kind, cap, max factor, model, normal strength), exclusions, minimum source size | Live counts and estimated output size and time per group; reset to defaults; import/export JSON |
| **Queue** | Virtualised `DataGrid` of jobs: path, kind, group, source → target, model, state, time, error | Filter (state, group, kind, text), sort, multi-select → Retry / Skip / Re-queue / change model |
| **Run** | Start / Pause / Resume / Stop; overall bar + ETA; per-stage lanes (decode, upscale, post, encode) with the current item and tile progress; throughput; GPU load and video memory; live log tail | Buttons enabled by state machine (Idle → Running ⇄ Paused → Stopping → Idle) |
| **Compare** | Before/after slider for any finished job; zoom 100–400%; channel view (RGB, alpha, normal) | Pick the model per group by testing on samples (a "Preview 10 random from group" button). **Look panel:** sliders for every §8 look control, with a live preview on the sample textures (rendered from a cached upscale, so slider changes don't re-run the AI) and presets (Neutral, Crisp, Soft, Vivid, Deep relief). "Apply to group" writes the look into the rules. |
| **Package** | Archive plan (archives, sizes, plugins), output path, build button, result | Shows the load-order note and the PGPatcher/DynDOLOD reminder |
| **Settings** | GPU adapter and its auto profile (precision, tile, throughput), tile overlap, worker counts, texconv path, models folder, log level | Recalibrate GPU; manual overrides for the profile |
| **Models** (in Settings, and a first-run prompt) | Installed models (size, precision, licence, recommended tier) and models available from the manifest | Download with progress, Pause/Cancel and resume; hash check; delete; add a custom `.onnx` |

**MVVM notes**
- `ObservableCollection` + `DataGrid` virtualisation for about 5,000 rows; update rows in batches (`DispatcherTimer`, about 10 Hz), not per event.
- The pipeline lives in a singleton service. Closing the window asks to Pause or Stop. A tray icon is optional.

---

## 15. Testing strategy

| Test | Type |
|---|---|
| Hash round-trip over the vanilla archives (section 6) | Integration (needs the game, skipped in CI) |
| BSA writer → reader byte-equality on generated archives | Unit |
| ESL writer header bytes | Unit |
| `plugins.txt` / INI parsing (comments, `*`, CC list, overrides) | Unit |
| Gap-set computation on a synthetic resource graph | Unit |
| Classifier (suffix → kind, rule matching, target sizes) | Unit |
| Normal renormalisation (all vectors unit length; strength 1.0 = identity) | Unit |
| Tiled inference = whole-image inference (on a small test model) within tolerance | Integration |
| Pause/Stop/resume (no corrupt output, no duplicates) | Integration with a fake upscaler |

---

## 16. Milestones

| # | Deliverable | Done when |
|---|---|---|
| M1 | Core: discovery, plugin/INI parsing, BSA reader + hash, scanner, classifier, SQLite store | The scan of the reference PC reproduces the prototype manifest (3,433 jobs) |
| M2 | Imaging: texconv wrapper, ONNX DirectML tiled upscaler, post-processing | 5 textures match the prototype's output quality |
| M2b | GPU auto profile (§9): DXGI adapters and memory budget (`AetheriumForge.Native`), precision benchmark, tile calibration, throughput, default model tier; model manifest and download service (hash-verified, resumable) | On the reference GTX 1080 the profile picks an adapter, precision and tile without manual settings; a model downloads, verifies and loads |
| M3 | Pipeline: channels, Pause/Resume/Stop, ETA, crash recovery | A 30-minute run interrupted 3 ways resumes with no corruption |
| M4 | UI: Scan, Queue, Run | Full run controllable from the UI |
| M5 | Rules editor + Compare, including per-group **look** controls (§8) with live preview | Per-group model choice and look (AI strength, sharpen, colour grading, normal strength, specular scale) work end to end, and neutral looks reproduce the M2 output exactly |
| M5b | UI redesign (§14 Structure), in three phases after the M4/M5 merge: **A** design system, rail stepper, run and unsaved-changes guards; **B** Style workspace (Rules + Compare) and Forge workspace (Run + Queue + pre-flight); **C** accessibility, keyboard, wording, first-run walkthrough | A first-time user goes from launch to a running forge without leaving the stepper or hitting a dead end. No hex colours in views. Every icon button has an accessible name. |
| M6 | Packaging: BSA/ESL/FOMOD/zip | The mod installs in Vortex, the game loads it, and xEdit opens the plugins cleanly |
| M7 | Import from prototype (§12), rescan, settings, polish | The prototype's finished textures aren't redone: after `import`, the prototype's 5 finished textures are `Done` in the project, and a second import skips them as already done |
| M9a | 3D preview, Core half (§12a): Skyrim SE NIF reader and texture-to-mesh index in `forge.db`, CLI `mesh-index` and `mesh-info` | The vanilla hay bale parses and binds `textures\clutter\hay\hay01.dds`; the index of the reference load order builds in minutes and lists vanilla meshes first |
| M9d | 3D view in Style (§12a M9d, §14): 2D/3D mode switch, mesh list and search, turn-the-object drag, docked lighting, "Upscale this mesh's textures", mesh index built after a scan | A finished texture shows on its vanilla mesh in the main app with the split, its finished upscale as "after"; a texture with no upscale offers the preview upscale |

---

## 17. Risks and mitigations

| Risk | Mitigation |
|---|---|
| AI distorts normal maps | Renormalise; allow a "Lanczos only" model per group; Compare screen |
| Video memory exhaustion (8 GB cards) | Tiling with automatic tile-size reduction |
| BSA hash or format mistake → game ignores files | Mandatory round-trip test (section 6); validation on write |
| Users installing texture mods later | Rescan + "now provided by a mod" state; README guidance |
| MO2 virtual file system | Explicit MO2 instance support (section 4.4) |
| Model licences | Licence field in the model sidecar, shown in the UI |
| Huge output (about 45 GB for 3,400 textures) | Disk advisor; per-group caps; size estimate before running |
