# tools

Third-party binaries are **not** committed. Scripts here fetch or build them.

| File | What it does |
|---|---|
| `fetch-tools.ps1` | Installs `texconv.exe` (DirectXTex, MIT) from the pinned `may2026` release and verifies its SHA-256. `-From <path>` copies an existing copy instead; the hash must still match. |
| `convert_model.py` | Converts upscaling checkpoints to ONNX for the upscaler: Real-ESRGAN (`realesr-general-x4v3`, built in) and, through `spandrel`, 4xTextureDAT2_otf and 4x-Normal-RG0-BC1. Needs Python with `torch` and `onnx`; `spandrel` for the others, `onnxscript` for DAT, `onnxruntime` for `--validate`. Usage examples are in the script header. |

```powershell
.\tools\fetch-tools.ps1
```

Models go in `models\` (development) or `%LOCALAPPDATA%\AetheriumForge\models` (default at runtime), each `*.onnx` with an optional `<name>.json` sidecar.
