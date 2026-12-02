# Third-party notices

Aetherium Forge uses, or plans to use, the components below. Each keeps its own licence. Binaries and models are **not** stored in this repository; they are fetched at build or first-run time.

| Component | Use | Licence |
|---|---|---|
| [DirectXTex / texconv](https://github.com/microsoft/DirectXTex) | DDS decode and BC7 encode | MIT |
| [ONNX Runtime + DirectML](https://github.com/microsoft/onnxruntime) | GPU inference | MIT |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) | Desktop UI | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM helpers | MIT |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | Image operations | MIT |
| [K4os.Compression.LZ4](https://github.com/MiloszKrajewski/K4os.Compression.LZ4) | BSA compression | MIT |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | Job store | MIT |
| [Serilog](https://github.com/serilog/serilog) | Logging | Apache-2.0 |
| [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) (realesr-general-x4v3 weights) | Default upscaling model (colour and data textures) | BSD-3-Clause |
| [4xTextureDAT2_otf](https://github.com/Phhofm/models/releases/tag/4xTextureDAT2_otf) | Optional "Quality" upscaling model | CC-BY-4.0 |
| [4x-Normal-RG0-BC1](https://github.com/RunDevelopment/rundev-models/tree/main/normals) | Default normal-map upscaling model | CC-BY-4.0 |
| [spandrel](https://github.com/chaiNNer-org/spandrel) | Loads DAT and old-format ESRGAN checkpoints in `tools/convert_model.py` (not shipped) | MIT |

The models are published as ONNX conversions in the `models-v2` release of this repository; the app downloads them on request.

**Attribution (CC-BY-4.0, https://creativecommons.org/licenses/by/4.0/):**

- *4xTextureDAT2_otf* by Philip Hofmann (Phhofm), https://github.com/Phhofm/models, licensed under CC BY 4.0. Changes: converted from the
  published safetensors weights to ONNX (opset 18, dynamic size); the network and weights are unchanged.
- *4x-Normal-RG0-BC1* by RunDevelopment, https://github.com/RunDevelopment/rundev-models, licensed under CC BY 4.0. Changes: converted
  from the published `.pth` weights to ONNX (opset 17, dynamic size); the network and weights are unchanged. OpenModelDB lists this model
  as CC0; the author's repository licence (CC BY 4.0) is followed here.

realesrgan-x4plus (BSD-3-Clause) was the default until 2026-12; it is withdrawn and no longer published.

Additional models (for example from OpenModelDB) are chosen by the user. Check each model's licence; some are non-commercial only.

Verify each licence when the dependency is added and update this file.
