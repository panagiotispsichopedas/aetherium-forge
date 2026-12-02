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
      "model": "realesr-general-x4v3", "normalModel": "normal-rg0-bc1" },
    { "name": "Large",    "match": ["*"],             "cap": 4096, "maxFactor": 4,
      "model": "realesr-general-x4v3", "normalModel": "normal-rg0-bc1" }
  ],
  "minSource": 128,
  "exclude": [ "...see above..." ]
}
```

**Models per group (§9a):** `model` upscales every kind except tangent-space normal maps, which use `normalModel`. A group without `normalModel` (rules written before Q1) uses `model` for normal maps too. The Style **Quality** toggle switches `model` to `texturedat2` (and back to `realesr-general-x4v3`); the Live Estimate shows its time cost for the group (estimated at 300× general-x4v3 until TextureDAT2 is calibrated). A withdrawn model (`realesrgan-x4plus`) is never offered for a new group; a project whose rules still use it is offered, once, to switch to the new defaults, and finished textures re-queue only through the "Re-queue them?" confirmation of Apply.

**Target size:** `target = min(cap, sourceMax × maxFactor)`. Skip if `sourceMax ≥ cap` or `sourceMax < minSource`. Keep the aspect ratio.

**Automatic small/large separation:** besides path patterns, a rule can match on source size (`sourceMax <= 512`) or kind. The Rules screen shows live counts per group before any processing.

### Look (artistic direction per group)

Each group can carry an optional `look` block that steers how the output looks. Every value defaults to neutral. The neutral look runs the frequency-split merge (§9a, Q2): the source's own band comes from the source, the detail above the source Nyquist from the model. `sourceAnchor` 0 with everything else neutral gives the plain model output.

```json
"look": {
  "sourceAnchor": 1.0,
  "aiStrength": 1.0,
  "sharpen": { "amount": 0.0, "radius": 1.0 },
  "denoise": null,
  "brightness": 0.0, "contrast": 1.0, "gamma": 1.0, "saturation": 1.0, "temperature": 0.0,
  "normalStrength": 1.0,
  "specularScale": 1.0,
  "mipSplice": true
}
```

| Control | Applies to | Effect |
|---|---|---|
| `sourceAnchor` (0–1), "Keep original colour & tone" | all kinds that use the model (XY only for normal maps) | Frequency merge `a` (§9a): how much of the band the source can represent comes from a Lanczos upscale of the source instead of the model. 1 keeps the original's colour, tone and local contrast. |
| `aiStrength` (0–1), "New detail" | all kinds that use the model (XY only for normal maps) | Frequency merge `s` (§9a): how much of the band above the source Nyquist comes from the model. Below 1, it tames over-sharpened, "painted" AI detail; 0 gives a plain upscale. |
| `sharpen.amount` (0–5), `sharpen.radius` (0.1–10, Gaussian sigma in pixels) | diffuse, glow, backlight | Unsharp mask after resizing. 0 = off. |
| `denoise` (0–1 or null) | models that support it | Denoise strength for models published with a denoise variant (for example `realesr-general-wdn-x4v3`, blended by weight interpolation at load time). Null = the model's default. |
| `brightness` (−1–1), `contrast` (0.5–2), `gamma` (0.5–2), `saturation` (0–2), `temperature` (−1–1, cool to warm) | diffuse, glow, backlight only | Colour grading in linear light after resizing. Never applied to normal, specular, mask or parallax maps, which encode data, not colour. |
| `normalStrength` (0–4) | normal maps | "How 3D": scales the XY of tangent-space normals before renormalising (§10 step 6). Replaces the group-level `normalStrength`, which stays as an alias for compatibility: a `look` without `normalStrength` takes the group value, and when both are present `look.normalStrength` wins. Both are range-checked. |
| `specularScale` (0–2) | specular maps and the specular alpha of normal maps | "How shiny": scales specular intensity, clamped to 0–1. |
| `mipSplice` (true/false, default true) | all kinds | "Keep original detail at distance": mip levels at or below the source size come from the source's own mips (§9a Q3, §10 step 7). |

**Meaning change (Q2).** Before Q2, `aiStrength` blended the whole model output with a Lanczos upscale. Since Q2 it scales only the model's detail above the source Nyquist ("New detail"), and `sourceAnchor` controls the band below. Old rules and texture looks are read as they are, with no migration (the user approved this on 2026-12-02): an old `aiStrength` value keeps its number under the new meaning, and every finished colour and normal job counts as changed. Those jobs re-queue only through the "Apply to finished textures?" confirm flow.

Order in §10: upscale → frequency merge → resize → sharpen → colour grading (colour kinds) → normal strength (normals) → specular scale → merge alpha → mip chain (§9a Q3) → encode.

The look block is part of the rules JSON, so it is saved with the project and exported with the rules. Values outside these ranges are rejected when the rules are loaded. The job store records a hash of the effective look per job, covering only the controls that apply to the job's kind (and not `denoise` while it is not rendered; `sourceAnchor` and `aiStrength` for every kind except parallax), so editing one control does not mark unrelated kinds as changed. Changing a group's look re-queues its finished jobs only when the user confirms ("Apply to finished textures?").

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

- Defaults (§9a): `realesr-general-x4v3` (BSD-3) for colour and data kinds, `normal-rg0-bc1` (4x-Normal-RG0-BC1, CC-BY-4.0) for normal maps, and `texturedat2` (4xTextureDAT2_otf, CC-BY-4.0) as the opt-in Quality model. `realesrgan-x4plus` is withdrawn. `tools/convert_model.py` converts them with `torch.onnx.export` and dynamic H/W axes: opset 17 for the Real-ESRGAN and ESRGAN networks; DAT builds its window masks per image size, so the script swaps in a tensor-based mask and uses the torch.export-based exporter, which writes opset 18 (ONNX cannot convert DAT's `Pad` down to 17). `--validate` compares with PyTorch at sizes other than the export size.
- More models: the community model database (OpenModelDB) lists texture-oriented models. **Check each model's licence**; some are non-commercial only.
- Models folder: `models\*.onnx` plus an optional `models\<name>.json` sidecar (`displayName`, `scale`, `precision`, `licence`, `recommendedFor: ["diffuse","normal"]`, and since §9a the optional `normalEncoding` (`rg0`), `qualityTier` (`fast`/`quality`) and `attribution`).
- **`rg0` normal models** read and write only R and G: the processor (and the Style preview) sets B to 0 before the model and rebuilds it as `B = sqrt(max(0, 1 − x² − y²))` afterwards; §10 step 6 then applies the normal strength.
- **Model download is part of the UI** (Settings → Models, and a first-run prompt):
  - A model manifest (`models.json`, shipped with the app) lists each downloadable model: name, display name, URL, SHA-256, size, scale, precision, licence, and recommended GPU tier.
  - Converted ONNX models (FP32 and FP16) are published as assets of a `models-vN` GitHub release of this repository, each with its licence. Only models whose licence allows redistribution are hosted (Real-ESRGAN: BSD-3-Clause).
  - The UI shows installed and available models, downloads with progress, Pause/Cancel and resume (HTTP range), and verifies the SHA-256 before moving the file into `%LOCALAPPDATA%\AetheriumForge\models`. Users can delete models and add their own `.onnx` with a sidecar.
  - The download needs the user's confirmation and shows the size and licence first.
- **Discovery contract** (published: [`models-v2`](https://github.com/panagiotispsichopedas/aetherium-forge/releases/tag/models-v2)):
  1. `GET https://api.github.com/repos/panagiotispsichopedas/aetherium-forge/releases?per_page=100` (header `Accept: application/vnd.github+json`, a generic `User-Agent`, no token).
  2. Keep non-draft releases whose tag matches `^models-v(\d+)$` and take the highest number. Never use `/releases/latest`: it can point at a models release or at an app release.
  3. Download that release's `models.json` asset. Fallback when the API is rate-limited (60 requests/hour unauthenticated): `https://github.com/panagiotispsichopedas/aetherium-forge/releases/download/models-v2/models.json`. Cache the manifest with its ETag.
  4. `models.json` has `schemaVersion` (1), `release` and `models[]`. Each model has `name`, `family`, `displayName`, `description`, `architecture`, `parametersMillions`, `fileName`, `url`, `size`, `sha256` (lowercase hex), `sidecarFileName`, `scale`, `precision` (`fp32`/`fp16`), `tier` (`standard`/`low`), `licence`, `licenceFile`, `licenceUrl`, `recommendedFor`, `source`, `input`, `output`, `opset`, `maxAbsDiffVsPyTorch`, and optionally `qualityTier` (`fast`/`quality`), `normalEncoding` (`rg0`) and `attribution` (all three are copied into the installed sidecar). The app ignores fields it does not know and refuses a `schemaVersion` it does not support.
  5. Download to `<name>.onnx.partial` (resume with HTTP `Range`), check the size and SHA-256, then move it into the models folder and write the sidecar (also published as an asset).
  - **Trust boundary:** the SHA-256 values come from `models.json` in the same release as the models, so verification proves a download matches the release, not who published it. Integrity rests on write access to this repository's releases; there is no separate signature. The app accepts only `https://github.com/{owner}/{repo}/releases/download/…` URLs and redirects to GitHub's release-asset hosts.
  - New or updated models go in a new `models-vN` release; published assets are never replaced, so a SHA-256 always identifies one file. Rebuild models with `tools/convert_model.py --validate`.

### GPU auto profile

Runs on first launch, when the GPU or driver changes, or on request (Settings → GPU → Recalibrate). Results are stored per adapter (LUID + driver version) and model.

1. **Enumerate adapters** with DXGI (`IDXGIFactory6::EnumAdapterByGpuPreference`, high performance first). Read the name, LUID, dedicated video memory, and whether it is integrated or software. Pick the discrete adapter with the most dedicated memory by default.
2. **Memory budget** from `IDXGIAdapter3::QueryVideoMemoryInfo` (local segment `Budget − CurrentUsage`).
3. **Precision:** if the FP16 model exists, run a short benchmark of FP16 against FP32 at the same tile and keep the faster. FP16 normally wins on RTX-class GPUs; Pascal (GTX 10xx) normally keeps FP32.
4. **Tile size:** starting from a size estimated from the budget, run one tile, measure peak memory use, and grow or halve until it stays below about 80 % of the budget **and** one tile runs in at most `MaxTileTime` (1.0 s by default, a calibration option; the TDR watchdog resets the device at about 2 s).
   - The reference benchmark's time per input pixel caps the first tile, planned for 80 % of the limit.
   - Every fresh runner first runs once at the smallest tile (shader compilation), so no run at a measured size includes compilation; every run at a measured size is held to the limit itself.
   - A reference run over the limit stops at once and the reference tile shrinks.
   - The search never grows into a tile predicted to exceed 80 % of the limit; a probe over the limit counts as too big.
   - When the throughput runs at the chosen tile are still over the limit, the tile shrinks again on a fresh runner; if even the smallest tile is over it, calibration fails (`TileTooSlowException`). A profile over the limit is never saved.
   - The profile stores `secondsPerTile` per model.
   - At run time the upscaler still halves the tile when the GPU runs out of memory, and recreates the session at half the tile after a lost device (§9a).
5. **Throughput:** record seconds per megapixel. This seeds the ETA (§11).
6. **Default model:** both tiers recommend `realesr-general-x4v3` (§9a). The first-run download also fetches `normal-rg0-bc1`, which the default groups use for normal maps. TextureDAT2 stays opt-in per group (Style → Quality). This only sets the first-run defaults; Style keeps the per-group choice.

DXGI interop lives in a separate `AetheriumForge.Native` project that uses `LibraryImport` with `AllowUnsafeBlocks`, so Core stays free of unsafe code (§4.2).

---

## 9a. Output quality (Q1–Q3)

A measurement study on 2026-12-01 compared the output against vanilla on the reference GTX 1080, using the textures hay01, whroughcap, coffin01, doll_d and _byohstraw01. It found that realesrgan-x4plus works against us:

- It darkens textures by about 4 %.
- Local contrast drops to 0.82 of vanilla.
- It flattens fine normal-map bumps.
- At normal viewing distance the game shows a mip at about vanilla size. That mip keeps only 0.55 of vanilla's detail.

Extra resolution is visible only within about 1 m of a surface. Q1–Q3 fix this. They are planned on `feature/quality` and run as parallel sessions, one PR each into `feature/quality`.

### Quality metrics (shared, owned by Q2)

All metrics are computed on luma, `0.2126 R + 0.7152 G + 0.0722 B`, on 0–1 floats. `V` is vanilla level 0 and `T` is the output level 0.

| Metric | Definition | Target |
|---|---|---|
| Luma shift | `100 × (mean(luma T) / mean(luma V) − 1)` | within ±0.5 % |
| Local contrast | `T` Lanczos-resized to the vanilla size; mean local std (7×7 box) ÷ the same for `V` | ≥ plain-Lanczos ceiling − 0.01 (was 0.95; see Q2) |
| Detail ÷ Lanczos | Laplacian variance at the vanilla size, inside 4×4 blocks only (so DXT block edges don't count): output ÷ a plain Lanczos upscale-then-downscale of `V` | ≥ 0.95 (was 1.0) |
| At distance | `T` box-halved down to the vanilla size (mip emulation); Laplacian variance ÷ `V`'s | ≥ 0.98 after Q3 (0.55 today) |
| SSIM | Gaussian-window SSIM (σ 1.5) of `T` at the vanilla size against `V` | ≥ plain-Lanczos ceiling − 0.01 (was 0.98) |
| Block grid | Mean horizontal gradient on source 4×4 block boundaries ÷ the gradient one source pixel inside | ≤ 1.2; higher means DXT staircase artefacts were sharpened |
| New detail | Share of spectral power above the source Nyquist | reported, no target |

- **Where it lives:** `AetheriumForge.Core` `Imaging/Quality/QualityMetrics`.
- **Dev CLI:** `aetherium-forge quality <project> [--texture <path>]...` decodes the vanilla copy and the finished output and prints the table. It defaults to the five reference textures.
- **Unit tests** use synthetic images only. Vanilla textures are Bethesda's and never go into the repository. Acceptance numbers come from the CLI on the reference PC.

### Q1: model swap and GPU robustness

**Model catalogue, `models-v2`.** Published assets are never replaced, so this is a new release.

| Model | Role | Licence |
|---|---|---|
| realesr-general-x4v3 (+ fp16) | diffuse default (fast) | BSD-3-Clause |
| 4xTextureDAT2_otf | diffuse "Quality" option (close-range groups) | CC-BY-4.0: attribution in `THIRD-PARTY-NOTICES.md`, the sidecar and the release notes |
| 4x-Normal-RG0-BC1 | normal maps | CC-BY-4.0 (OpenModelDB lists CC0, but the author's repository, RunDevelopment/rundev-models, is CC-BY-4.0 and was licensed before the model was added): attribution like TextureDAT2 |

- **realesrgan-x4plus is withdrawn.** It is not in `models-v2`.
  - Once `models-v2` is published and the app reads it, delete the `models-v1` release and its tag. The user approved this on 2026-12-02; there is no app release yet that depends on v1.
  - The fallback URL in §9 changes to `models-v2`.
- Convert with `tools/convert_model.py --validate` (opset 17, dynamic H/W; TextureDAT2 is opset 18, see §9 "Models"). Publish FP16 only where it validates and is faster on the GTX 1080.
- `models.json` stays at `schemaVersion` 1 and gains an optional `qualityTier` (`fast`/`quality`).

**Defaults and rules**

- New projects use `realesr-general-x4v3` for colour kinds in every group.
- Rules gain a per-group `normalModel` (default `normal-rg0-bc1`). When it is missing, it falls back to `model`.
- The Clutter default `normalStrength` goes from 1.4 to 1.0.
- Style gets a per-group **Quality** toggle (diffuse model → TextureDAT2). The Live Estimate shows its time cost. Measured on the GTX 1080 (Q1): under the 1 s per-tile limit TextureDAT2 calibrates to a 64 px tile at about 141 s/MP (0.58 s per tile, no TDR on the reference textures), so the full diffuse queue (about 3,742 MP) takes about 147 h, against about 1.5 h for general-x4v3 (tile 1024, 0.46 s/MP). The study's 49 h used a 256 tile at about 3 s per tile, which is not TDR-safe. A smaller per-model tile overlap would roughly halve the DAT2 cost (follow-up).
- §9 step 6: both tiers recommend general-x4v3.
- **Projects that reference x4plus:** on open, offer once to "Switch to the new default models". On confirm, finished jobs re-queue through the "Apply to finished textures?" flow.
- An installed x4plus is listed under Settings → Models as "withdrawn", with a Delete button. It is never offered for new groups.

**Normal-RG0-BC1:** use the model's R and G, set `B = sqrt(max(0, 1 − x² − y²))`, then apply the normal strength (§10 step 6). Alpha (specular) stays bicubic.

**Tile calibration by time (§9 step 4)**

- Grow the tile while the peak memory stays under about 80 % of the budget **and** one tile runs in ≤ 1.0 s (a setting). The Windows TDR watchdog resets the device at 2 s.
- Store the time per tile in the profile, per model.

**Device-hang recovery:** `887A0006` (DXGI_ERROR_DEVICE_HUNG), `887A0005` (DEVICE_REMOVED) and `887A0007` (DEVICE_RESET).

- Dispose the session, wait about 2 s and recreate it. Halve the tile and retry the same texture.
- Save the smaller tile to the profile and log the adapter, model, tile and texture.
- After 3 hangs on one texture the job becomes `Failed` ("GPU hang") and the run continues.
- When 2 textures in a row failed that way and a third hangs too, the device counts as lost: the run stops with "GPU lost: … restart the app (or the driver)", and that texture returns to `Queued`.
- A session is disposed only after the calls using it return; profile saves after a hang go through one serialised queue.

**Done when:**

- a fresh project on the GTX 1080 defaults to general-x4v3 + Normal-RG0-BC1;
- TextureDAT2 calibrates to a tile that never trips TDR on the reference textures;
- an injected hang (a fake `IUpscaler`) retries at a smaller tile and the run finishes;
- `models-v2` is published, `models-v1` is deleted, and the app downloads, verifies and loads all three models.

### Q2: frequency-split merge (the new meaning of AI strength)

This runs after the upscale and before the resize, at the model's output size.

1. Take the model output `C` and `L` = the Lanczos upscale of the source to the same size.
2. The radial frequency `r` is normalised to the source Nyquist, `max(|fx|/(w_src/2), |fy|/(h_src/2))`.
3. `H` is a raised-cosine low-pass: 1 for `r ≤ 0.7`, 0 for `r ≥ 1.1`. The prototype used 0.6–1.0. A CPU sweep on 2026-12-02 (lo 0.5–0.7 × hi 0.9–1.1 × `sourceAnchor` 1/0.95, on the reference textures) found 0.7–1.1 best: it had the highest worst-case SSIM. `sourceAnchor` below 1 lowered every metric.
4. `out = H·(a·L + (1−a)·C) + (1−H)·(s·C + (1−s)·L)`, where:
   - `a` = **sourceAnchor**, "Keep original colour & tone", 0–1, default 1;
   - `s` = **aiStrength**, now "New detail", 0–1, default 1.

Details:

- Implement it as a per-channel FFT on the padded image, or as an equivalent spatial low-pass pair, whichever is faster within tolerance. Images go up to 8192² at 4× of 2048.
  - **As built** (`Imaging/FrequencyMerge`): it is computed as `out = C + (1−s)·D + (a+s−1)·H(D)` with `D = L − C`, so each channel needs one low-pass.
  - For integer scales `k ≥ 2` it uses the spatial pair (`Imaging/PolyphaseLowPass`), separably: decimate by `m` with a `√H` filter, then interpolate back with `√H`.
    - `m` is the largest divisor of `k` with `k/m ≥ 1.1`, so the grid still holds the whole pass band. For the 4× models, `m = 2`.
    - The pair gives `H(rx)·H(ry)`, which matches the FFT form within 0.25/255 RMS away from the edges.
    - `D` is decimated row by row and is never stored at full size.
  - Other scales use the exact FFT. Its padding mirrors to the next power of two; power-of-two sizes wrap.
  - Benchmark on the reference 5950X, with `s = 1`, including the Lanczos upscale of the source:

    | Scale | FFT (L given) | Spatial pair, whole stage |
    |---|---|---|
    | 1024 → 4096 | 0.29–0.45 s | 0.155 s (≈ 11 % of the general-x4v3 upscale at 1.4 s/MP) |
    | 2048 → 8192 | 1.5–2.3 s | 0.57–0.70 s (≈ 10–12 %) |
  - The Style preview runs the same Core stage through `LookRenderer`, on the planes it already resized to the target. Frequencies are in cycles per image, so the result is the same up to resize rounding: within 0.5 of an 8-bit level in the tests.
- Normal maps: apply it to XY before renormalising. Alpha is untouched.
- The neutral look is now `a = 1, s = 1`, which no longer means plain model output.
  - The look hash of every colour and normal job changes.
  - Finished jobs re-queue only through the confirm flow.
- The §8 order becomes: upscale → **frequency merge** → resize → sharpen → colour grading → normal strength → specular scale → merge alpha → encode.
- The Style 2D and 3D previews render the same stage.
- Q2 also delivers the quality metrics and the `quality` CLI command.

**Done when** (restated on 2026-12-02, decision B), on the reference textures:

- the luma shift is within ±0.5 %;
- local contrast and SSIM are at least the plain-Lanczos ceiling − 0.01;
- detail ÷ Lanczos is ≥ 0.95;
- the stage costs ≤ 15 % of the general-x4v3 upscale time.

The plain-Lanczos ceiling is what a Lanczos upscale of vanilla with no model scores (`QualityReport.LanczosLocalContrast` and `LanczosSsim`). The original absolute targets (contrast ≥ 0.95, SSIM ≥ 0.98) cannot be met on hay01 and doll_d, even with no model at all: the metric's Lanczos round trip itself loses the band near the Nyquist. The `quality` CLI prints the ceiling next to each value.

Measured with general-x4v3 + H 0.7–1.1, `a = s = 1`, on the study's saved model output. Values are contrast / Det/Lz / SSIM, before encode → after BC7; the ceiling is contrast / SSIM.

| Texture | Ceiling | Before encode → after BC7 | Luma % (before → after) |
|---|---|---|---|
| hay01 | 0.942 / 0.978 | 0.947 / 1.041 / 0.974 → 0.945 / 1.031 / 0.974 | −0.00 → −0.08 |
| whroughcap | 0.975 / 0.992 | 0.972 / 0.966 / 0.988 → 0.970 / 0.959 / 0.988 | +0.03 → −0.06 |
| coffin01 | 0.963 / 0.994 | 0.959 / 0.966 / 0.991 → 0.956 / 0.958 / 0.991 | +0.05 → −0.02 |
| doll_d | 0.933 / 0.982 | 0.944 / 1.076 / 0.976 → 0.943 / 1.071 / 0.975 | +0.03 → −0.06 |
| _byohstraw01 | 0.975 / 0.992 | 0.979 / 1.065 / 0.991 → 0.978 / 1.060 / 0.991 | +0.48 → +0.38 |

All five meet the restated targets. BC7 costs about −0.08 % luma, −0.002 contrast, −0.007 Det/Lz and ≤ 0.001 SSIM.

### Q3: mip splice

The encode stage stops using `texconv -m 0` and builds the mip chain itself.

**Levels larger than the source**

- Box-downsample the processed image: in linear light for colour kinds, and renormalised vectors for normals.
- Alpha-tested textures use coverage-preserving alpha scaling.

**Levels at or below the source size**

- Use the decoded vanilla mip chain. Generate from vanilla level 0 when vanilla has no mips.
- Keep this source pluggable: Q6 (a 1× restoration pass) will feed a cleaned-up vanilla image here.

**Encoding**

- Encode with BC7 and assemble one DDS with the full chain. Prefer a single texconv call on an uncompressed DDS that already has its mips. Otherwise encode level by level and write the DDS in `RawDds`.
- Follow texconv's layout exactly for non-square textures and for levels below 4×4.

**Setting:** `mipSplice`, shown as "Keep original detail at distance" (Style → Look → Distance), default on.

- It lives in the look block (`"look": { "mipSplice": false }`). So it is set per group, and like any look control it can also be set at the All and This-texture scopes.
- It is part of every kind's look hash. This is a deliberate one-time change: the neutral hash goes from `971652fd19d635bf` to `e208484cc3ef5d1f` (pinned in `LookSettingsTests`), because default-on really changes the output. Q2's `sourceAnchor` then changes it once more, to `a4d93a910307fe09`.
  - After the upgrade, every job finished before Q3 has a stale hash. Nothing re-encodes on its own: the pipeline only processes Queued jobs.
  - The next Rules Apply or Look Apply lists those jobs in "N finished textures would change. Re-queue them?" (Rules) or "Apply look" (Style). The user decides; "keep" leaves them Done with their old output.
- It does not change the 2D/3D previews, which show level 0.

**As built** (details in §10 steps 7–8):

- `MipChain.Build` (Core `Imaging/MipChain`) builds the chain. `IMipDetailSource` (default `VanillaMipDetailSource`) is the pluggable splice source that Q6 will replace; `TextureProcessor` takes it as an optional constructor argument.
- `ITextureCodec` gains `DecodeMipChainAsync` and `EncodeBc7MipChainAsync`. The default decode returns level 0 only; the default encode accepts only a single level and throws `NotSupportedException` for a longer chain, so a codec can never silently drop levels. `RawDds` reads and writes whole chains.
- texconv keeps an input's stored mips when `-m` equals the input's level count. This was checked with the bundled texconv 2026.5.8.1, also with `-keepcoverage`. So the encode is a single texconv call and the layout is texconv's own.
  - Every chain encode is verified: the output must be a DX10 BC7 DDS with the supplied size and level count, and exactly the bytes of a BC7 chain of those level sizes. Otherwise it fails with `TexconvException` and nothing is committed.
  - Temp folders are deleted on success, failure and cancellation.
- Memory: the decoded source chain (source size, about 1/16 of the output's pixels) is held from decode to post-process; the look is applied to it there, just before the chain is built, and both are released right after. Coverage is kept by our own alpha scaling, not by `-keepcoverage`.
- Measuring "at distance" after Q3: read the stored mip at the vanilla size from the output DDS. Box-halving level 0 no longer emulates what the game shows.

**Done when:**

- the at-distance metric is ≥ 0.98 on the reference textures;
- alpha coverage at every mip is within 2 % of level 0 at the alpha-test threshold;
- the BC7 encode time is within +20 % of today's;
- in a live in-game check by the user (Windhelm and the hay bale, close and far), there is no shimmer, no mip pop and no thinning of alpha cutouts.

### After Q1–Q3

- One forge run of the reference set, then a live in-game check, then `feature/quality` → `develop`.
- Later candidates:
  - Q4: 2× caps for architecture and landscape, plus wrap-padded tiles;
  - Q5: 1:1-texel and in-game-distance previews;
  - Q6: 1× restoration (deblock) at native size;
  - Q7: specular/gloss masks and surface detail for normal maps;
  - Q8: height maps for parallax (Community Shaders/ENB, meshes patched by ParallaxGen);
  - Q9: PBR material sets.


---

## 10. Per-texture processing (reference: prototype `run.py`)

1. **Extract** the DDS from its archive → `work\src\...`.
2. **Decode:** `texconv -nologo -y -ft png -f R8G8B8A8_UNORM -o <dir> <file.dds>` (accepts many files per call).
3. **Split:** RGB → model input. Keep alpha only if `min(alpha) < 255`.
4. **Upscale** RGB with the job's model (tiled, DirectML): the group's `normalModel` for normal maps, else its `model`. For an `rg0` model, B is zeroed before and rebuilt after (§9). A lost device recreates the session at half the tile and saves that tile to the GPU profile; after 3 hangs on one texture the job is `Failed` ("GPU hang") without further attempts and the run continues (§9a).
5. **Resize** to the target size (Lanczos/Mitchell) and keep the aspect ratio.
4a. **Frequency merge** (§9a, Q2) at the model's output size: the source band from a Lanczos upscale of the source, the band above the source Nyquist from the model, weighted by the look's `sourceAnchor` and `aiStrength`. Normal maps merge XY only.
6. **Normal maps:** convert RGB to a vector `v = rgb/127.5 − 1`, multiply XY by the group's normal strength, clamp Z to at least 0.05, normalise, and convert back. Never feed alpha (specular) through the AI; upscale it with bicubic.
   - **Look** (§8): apply the group's other look controls in the order given there (sharpen, colour grading, specular scale). With their neutral defaults this step changes nothing.
7. **Merge alpha** (resized with bicubic) if it was kept, then **build the mip chain** (§9a Q3, `Imaging/MipChain`):
   - Full D3D chain down to 1×1: level `k` is `max(1, w>>k) × max(1, h>>k)`, so a non-square texture keeps halving its long side after the short side reaches 1.
   - Levels larger than the source (in either dimension) are box-downsampled from the previous level: in linear light for colour kinds (diffuse, glow, backlight), as renormalised vectors for normal maps, plain values otherwise.
   - With `look.mipSplice` on (the default), levels at or below the source size come from the `IMipDetailSource`. By default that is the source's own mips, decoded with `-m <source mip count>` so texconv neither drops nor invents mips. Missing source mips are generated from the last one with the same box filter; an output level that matches no source size is resampled (Lanczos-3) from the next larger one. The look's per-pixel controls (colour grading, normal strength, specular scale) are applied to the spliced levels so they match level 0; the frequency merge and sharpening are not. An opaque output forces opaque spliced levels.
   - With `mipSplice` off, every level is box-downsampled from the output.
   - Alpha-tested diffuse maps (diffuse with kept alpha) keep level 0's coverage at threshold 0.5 on every level: each level's alpha is scaled (the DirectXTex `ScaleMipMapsAlphaForCoverage` approach); a level already within 0.5 % is not scaled. Tied alpha values make scaling jump by several pixels on small levels (doll_d 16×16: +3 %), so exactly `round(coverage × pixels)` pixels are then made to pass by flipping the ones nearest the threshold. Finally alphas within 24 steps of the threshold are pushed to 104 or 152, keeping their side, because BC7 alpha error otherwise flips them on small levels (hay01: −8.8 % at 8×8; doll_d +3 % at 16×16 with a margin of 12).
8. **Encode:** write the chain as one uncompressed DX10 DDS holding every level, then run `texconv -nologo -y -f BC7_UNORM -m <level count> -dx10 -o <tmpOut> <chain.dds>`. Asking for exactly the input's level count makes texconv compress the stored mips instead of regenerating them (it regenerates only when the count differs). One call gives one DDS in texconv's own layout, including the 4×4-padded BC7 blocks of the tail levels. BC7 is GPU-accelerated by default; `-gpu N` selects the adapter, `-nogpu` is the fallback. sRGB sources keep `BC7_UNORM_SRGB` with a matching intermediate tag, as before.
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
| **2 · Style** | Rules + Compare | Groups on the left (drag to reorder; first match wins), a large before/after preview in the centre with the sample strip, and a right panel with **Matching** (patterns, size range, kinds), **Output** (model, the Quality toggle with its time cost, normal-map model, largest size, scale) and **Look** (§8 sliders and presets) tabs. Every group setting is edited here and only here, including the model and relief (normal strength). One action bar: Apply, Revert, unsaved-changes indicator, and confirmation before finished textures change. |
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
| **Models** (in Settings, and a first-run prompt) | Installed models (size, precision, licence, recommended tier) and models available from the manifest. An installed withdrawn model (`realesrgan-x4plus`) shows "Withdrawn" with a tooltip and can only be verified or deleted | Download with progress, Pause/Cancel and resume; hash check; delete; add a custom `.onnx` |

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

**Performance tests.** Tests with a wall-clock budget carry `[Trait("Category", "Performance")]`. CI and the release workflow exclude them (`--filter-not-trait "Category=Performance"`) because shared runners make their timing unreliable. Run them locally on an idle machine:

```
dotnet test --solution AetheriumForge.slnx --configuration Release --filter-trait "Category=Performance"
```

Benchmarks that only print timings (for example `FrequencyMergeTests.Benchmark_MergeMethods_PrintsTimings`) are `Explicit`. Run them with `--filter-method "*Benchmark*" --explicit only`.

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
| Q1 | Model swap (§9a): `models-v2` (general-x4v3, TextureDAT2, Normal-RG0-BC1), x4plus withdrawn and `models-v1` deleted, per-group `normalModel` and Quality toggle, time-based tile calibration, device-hang recovery | Fresh projects default to the new models; TextureDAT2 never trips TDR; an injected GPU hang retries at a smaller tile and the run finishes |
| Q2 | Frequency-split merge and quality metrics (§9a), `quality` CLI | On the reference textures: luma shift within ±0.5 %, local contrast and SSIM ≥ the plain-Lanczos ceiling − 0.01, detail ÷ Lanczos ≥ 0.95; merge ≤ 15 % of the upscale time |
| Q3 | Mip splice (§9a): own mip chain, vanilla pixels at and below source size, alpha coverage kept | At-distance detail ≥ 0.98 of vanilla; no shimmer, mip pop or thinning cutouts in game |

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
