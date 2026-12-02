#!/usr/bin/env python3
"""Convert super-resolution models (PyTorch .pth / .safetensors) to ONNX for Aetherium Forge (IMPLEMENTATION_GUIDE sections 9 and 9a).

Built in: ``RealESRGAN_x4plus.pth`` (RRDBNet, release v0.1.0) and ``realesr-general-x4v3.pth`` (SRVGGNetCompact,
release v0.2.5.0). These architectures are defined inline, so the script needs only ``torch`` and ``onnx`` (no ``basicsr``).
Any other architecture (for example DAT for 4xTextureDAT2_otf, or old-format ESRGAN checkpoints such as 4x-Normal-RG0-BC1)
is loaded with ``spandrel`` (``--arch spandrel``, or automatically when the checkpoint is not one of the built-in ones).
``--validate`` also needs ``onnxruntime``. The script does not download anything: fetch the weights from the authors' pages
yourself (see THIRD-PARTY-NOTICES.md) and pass the path.

Output:
    <out>.onnx   opset 17, input ``input`` / output ``output`` (NCHW, RGB, 0-1), dynamic H and W,
                 custom metadata ``scale`` = 4.
    <out>.json   sidecar read by ModelCatalog: displayName, scale, precision, licence, recommendedFor.

Usage:
    python tools/convert_model.py RealESRGAN_x4plus.pth
    python tools/convert_model.py RealESRGAN_x4plus.pth --output models/realesrgan-x4plus.onnx
    python tools/convert_model.py RealESRGAN_x4plus.pth --fp16          # writes realesrgan-x4plus-fp16.onnx
    python tools/convert_model.py realesr-general-x4v3.pth --validate   # compact model, checked against PyTorch
    python tools/convert_model.py 4xTextureDAT2_otf.safetensors --arch spandrel --name texturedat2 \
        --display-name "4xTextureDAT2_otf (Quality)" --licence CC-BY-4.0 --recommended-for diffuse --quality-tier quality --validate
    python tools/convert_model.py 4x-Normal-RG0-BC1.pth --arch spandrel --name normal-rg0-bc1 \
        --display-name "4x-Normal-RG0-BC1" --licence CC-BY-4.0 --recommended-for normal --normal-encoding rg0 --validate

Notes:
    * FP16 halves the file size and is faster on RTX-class GPUs, but slower on Pascal (GTX 10xx); FP32 is the default.
    * Copy the .onnx and .json files into %LOCALAPPDATA%\\AetheriumForge\\models.
    * Real-ESRGAN is BSD-3-Clause licensed; check every other model's licence before publishing it (CC-BY needs attribution).
    * DAT (4xTextureDAT2_otf) builds its shifted-window masks in Python for one image size, so the TorchScript exporter bakes the
      export size into the graph. For DAT the script swaps in a tensor-based mask, exports with the torch.export-based exporter
      (needs ``onnxscript``) and dynamic H/W, and ``--validate`` checks sizes other than the export size.
    * ``--normal-encoding rg0`` marks a normal-map model that reads and writes only R and G (B is zero); the app zeroes B before
      the model and rebuilds it as sqrt(1 - x^2 - y^2) afterwards.
"""

from __future__ import annotations

import argparse
import inspect
import json
import sys
from pathlib import Path

import onnx
import torch
from torch import nn
from torch.nn import functional as F

SCALE = 4
OPSET = 17
DEFAULT_NAME = "realesrgan-x4plus"


class ResidualDenseBlock(nn.Module):
    """Five 3x3 convolutions with dense connections and a 0.2-scaled residual (ESRGAN)."""

    def __init__(self, num_feat: int = 64, num_grow_ch: int = 32) -> None:
        super().__init__()
        self.conv1 = nn.Conv2d(num_feat, num_grow_ch, 3, 1, 1)
        self.conv2 = nn.Conv2d(num_feat + num_grow_ch, num_grow_ch, 3, 1, 1)
        self.conv3 = nn.Conv2d(num_feat + 2 * num_grow_ch, num_grow_ch, 3, 1, 1)
        self.conv4 = nn.Conv2d(num_feat + 3 * num_grow_ch, num_grow_ch, 3, 1, 1)
        self.conv5 = nn.Conv2d(num_feat + 4 * num_grow_ch, num_feat, 3, 1, 1)
        self.lrelu = nn.LeakyReLU(negative_slope=0.2, inplace=False)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        x1 = self.lrelu(self.conv1(x))
        x2 = self.lrelu(self.conv2(torch.cat((x, x1), 1)))
        x3 = self.lrelu(self.conv3(torch.cat((x, x1, x2), 1)))
        x4 = self.lrelu(self.conv4(torch.cat((x, x1, x2, x3), 1)))
        x5 = self.conv5(torch.cat((x, x1, x2, x3, x4), 1))
        return x5 * 0.2 + x


class RRDB(nn.Module):
    """Residual-in-residual dense block: three dense blocks and a 0.2-scaled residual."""

    def __init__(self, num_feat: int, num_grow_ch: int = 32) -> None:
        super().__init__()
        self.rdb1 = ResidualDenseBlock(num_feat, num_grow_ch)
        self.rdb2 = ResidualDenseBlock(num_feat, num_grow_ch)
        self.rdb3 = ResidualDenseBlock(num_feat, num_grow_ch)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        out = self.rdb1(x)
        out = self.rdb2(out)
        out = self.rdb3(out)
        return out * 0.2 + x


class RRDBNet(nn.Module):
    """RRDBNet as in basicsr ``rrdbnet_arch`` for scale 4 (no pixel-unshuffle; that is only used for x1 and x2)."""

    def __init__(self, num_in_ch: int = 3, num_out_ch: int = 3, num_feat: int = 64, num_block: int = 23, num_grow_ch: int = 32) -> None:
        super().__init__()
        self.conv_first = nn.Conv2d(num_in_ch, num_feat, 3, 1, 1)
        self.body = nn.Sequential(*[RRDB(num_feat, num_grow_ch) for _ in range(num_block)])
        self.conv_body = nn.Conv2d(num_feat, num_feat, 3, 1, 1)
        self.conv_up1 = nn.Conv2d(num_feat, num_feat, 3, 1, 1)
        self.conv_up2 = nn.Conv2d(num_feat, num_feat, 3, 1, 1)
        self.conv_hr = nn.Conv2d(num_feat, num_feat, 3, 1, 1)
        self.conv_last = nn.Conv2d(num_feat, num_out_ch, 3, 1, 1)
        self.lrelu = nn.LeakyReLU(negative_slope=0.2, inplace=False)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        feat = self.conv_first(x)
        feat = feat + self.conv_body(self.body(feat))
        feat = self.lrelu(self.conv_up1(F.interpolate(feat, scale_factor=2, mode="nearest")))
        feat = self.lrelu(self.conv_up2(F.interpolate(feat, scale_factor=2, mode="nearest")))
        return self.conv_last(self.lrelu(self.conv_hr(feat)))


class SRVGGNetCompact(nn.Module):
    """Compact VGG-style network with PReLU and a pixel-shuffle head (basicsr ``srvgg_arch``), used by realesr-general-x4v3."""

    def __init__(self, num_in_ch: int = 3, num_out_ch: int = 3, num_feat: int = 64, num_conv: int = 32, upscale: int = 4) -> None:
        super().__init__()
        self.upscale = upscale
        body: list[nn.Module] = [nn.Conv2d(num_in_ch, num_feat, 3, 1, 1), nn.PReLU(num_parameters=num_feat)]
        for _ in range(num_conv):
            body += [nn.Conv2d(num_feat, num_feat, 3, 1, 1), nn.PReLU(num_parameters=num_feat)]
        body.append(nn.Conv2d(num_feat, num_out_ch * upscale * upscale, 3, 1, 1))
        self.body = nn.ModuleList(body)
        self.upsampler = nn.PixelShuffle(upscale)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        out = x
        for layer in self.body:
            out = layer(out)
        out = self.upsampler(out)
        return out + F.interpolate(x, scale_factor=self.upscale, mode="nearest")


# Known architectures: default output name, display name and network factory.
ARCHS = {
    "rrdb": (DEFAULT_NAME, "Real-ESRGAN x4plus", lambda: RRDBNet(num_in_ch=3, num_out_ch=3, num_feat=64, num_block=23, num_grow_ch=32)),
    "compact": ("realesr-general-x4v3", "Real-ESRGAN general x4v3 (compact)", lambda: SRVGGNetCompact()),
}


def load_state(weights: Path) -> dict:
    """Loads the official checkpoint (EMA weights when present).

    Always loads with ``weights_only=True``: a full unpickle can run arbitrary code from the checkpoint, so there is no
    fallback to it. torch older than 1.13 has no ``weights_only`` and is rejected.
    """
    if "weights_only" not in inspect.signature(torch.load).parameters:
        raise SystemExit(
            f"torch {torch.__version__} is too old: torch.load has no weights_only parameter, and loading a checkpoint "
            "without it can execute arbitrary code. Install torch 1.13 or later."
        )

    state = torch.load(weights, map_location="cpu", weights_only=True)

    for key in ("params_ema", "params"):
        if isinstance(state, dict) and key in state:
            return state[key]
    return state


def detect_arch(state: dict) -> str:
    """RRDBNet checkpoints have ``conv_first``; SRVGGNetCompact checkpoints have ``body.0`` and no ``conv_first``."""
    return "rrdb" if "conv_first.weight" in state else "compact"


def _dat_region(n, split: int, shift: int) -> torch.Tensor:
    """Region index of each row (or column) for a shifted window: 0 before ``n - split``, 1 before ``n - shift``, else 2."""
    index = torch.arange(n)
    return (index >= n - split).to(torch.int64) + (index >= n - shift).to(torch.int64)


def _dat_windows2img(img_splits_hw: torch.Tensor, h_sp: int, w_sp: int, height, width) -> torch.Tensor:
    """spandrel's ``windows2img`` with integer arithmetic only (the original divides floats and calls ``int``, which fixes the size)."""
    batch = img_splits_hw.shape[0] // ((height // h_sp) * (width // w_sp))
    img = img_splits_hw.view(batch, height // h_sp, width // w_sp, h_sp, w_sp, -1)
    return img.permute(0, 1, 3, 2, 4, 5).contiguous().view(batch, height, width, -1)


def _dat_calculate_mask(self, height, width, dtype=None):
    """Tensor version of DAT's ``calculate_mask``: the same -100/0 masks, built from ``arange`` so the image size stays symbolic."""
    split0, split1 = self.split_size
    shift0, shift1 = self.shift_size
    masks = []
    for h_split, h_shift, w_split, w_shift in ((split0, shift0, split1, shift1), (split1, shift1, split0, shift0)):
        regions = _dat_region(height, h_split, h_shift)[:, None] * 3 + _dat_region(width, w_split, w_shift)[None, :]
        windows = (
            regions.to(dtype or torch.float32)
            .view(1, height // h_split, h_split, width // w_split, w_split, 1)
            .permute(0, 1, 3, 2, 4, 5)
            .contiguous()
            .view(-1, h_split * w_split)
        )
        mask = windows.unsqueeze(1) - windows.unsqueeze(2)
        masks.append(mask.masked_fill(mask != 0, -100.0).masked_fill(mask == 0, 0.0))
    return masks[0], masks[1]


def make_dat_size_independent(model: nn.Module) -> int:
    """Patches a spandrel DAT network so a torch.export trace keeps H and W symbolic; returns the number of patched blocks.

    The outputs are unchanged (the masks are the same values); only how they are computed differs.
    """
    import types

    import spandrel.architectures.DAT.__arch.DAT as dat_arch

    dat_arch.windows2img = _dat_windows2img
    patched = 0
    for module in model.modules():
        if hasattr(module, "calculate_mask") and hasattr(module, "patches_resolution") and min(module.shift_size) > 0:
            module.calculate_mask = types.MethodType(_dat_calculate_mask, module)
            module.patches_resolution = -1  # always build the mask for the actual size
            patched += 1
    return patched


def is_dat(model: nn.Module) -> bool:
    """Returns True for spandrel's DAT network."""
    return type(model).__name__ == "DAT"


def load_spandrel(weights: Path) -> tuple[nn.Module, int]:
    """Loads any architecture spandrel knows. spandrel reads .pth with ``weights_only`` and .safetensors without unpickling."""
    try:
        from spandrel import ModelLoader
    except ImportError as error:
        raise SystemExit("This checkpoint needs spandrel (pip install spandrel): its architecture is not built in.") from error

    descriptor = ModelLoader().load_from_file(str(weights))
    return descriptor.model.eval().float(), int(descriptor.scale)


def load_model(weights: Path, arch: str | None = None) -> tuple[nn.Module, str, int]:
    """Builds the network for ``arch`` (auto-detected when None), loads the checkpoint strictly and returns it with its scale."""
    if arch == "spandrel" or weights.suffix.lower() == ".safetensors":
        model, scale = load_spandrel(weights)
        return model, "spandrel", scale

    state = load_state(weights)
    explicit = arch is not None
    arch = arch or detect_arch(state)
    model = ARCHS[arch][2]()
    try:
        model.load_state_dict(state, strict=True)
    except RuntimeError:
        if explicit:
            raise
        # Not one of the built-in networks (or an old-format checkpoint): let spandrel identify it.
        model, scale = load_spandrel(weights)
        return model, "spandrel", scale
    model.eval()
    return model, arch, SCALE


def validate(model: nn.Module, output: Path, fp16: bool) -> float:
    """Runs the exported model with onnxruntime (CPU) at two sizes other than the export size (so a size baked into the graph
    fails) and returns the max absolute difference against PyTorch FP32."""
    import numpy as np
    import onnxruntime as ort

    reference_model = model.to(device="cpu", dtype=torch.float32)
    session = ort.InferenceSession(str(output), providers=["CPUExecutionProvider"])
    worst = 0.0
    for height, width in ((48, 80), (72, 40)):
        x = torch.rand(1, 3, height, width)
        with torch.no_grad():
            reference = reference_model(x).numpy()
        result = session.run(None, {"input": x.numpy().astype(np.float16 if fp16 else np.float32)})[0].astype(np.float32)
        if result.shape != reference.shape:
            raise RuntimeError(f"shape mismatch: onnx {result.shape} vs torch {reference.shape}")
        worst = max(worst, float(np.abs(result - reference).max()))
    return worst


def export(model: nn.Module, output: Path, fp16: bool, scale: int = SCALE) -> None:
    """Exports with opset 17 and dynamic H/W, then embeds the scale metadata."""
    dtype = torch.float16 if fp16 else torch.float32
    if is_dat(model):
        export_dynamic(model, output, fp16, scale)
        return

    # Tracing runs the model once; older torch builds lack FP16 convolutions on the CPU, so trace FP16 on CUDA when available.
    device = "cuda" if fp16 and torch.cuda.is_available() else "cpu"
    model = model.to(device=device, dtype=dtype)
    dummy = torch.rand(1, 3, 64, 64, dtype=dtype, device=device)

    kwargs = {
        "input_names": ["input"],
        "output_names": ["output"],
        "opset_version": OPSET,
        "do_constant_folding": True,
        "dynamic_axes": {"input": {2: "height", 3: "width"}, "output": {2: "out_height", 3: "out_width"}},
    }
    # torch >= 2.5 has a dynamo exporter (the default from 2.9); dynamic_axes targets the TorchScript exporter.
    if "dynamo" in inspect.signature(torch.onnx.export).parameters:
        kwargs["dynamo"] = False

    output.parent.mkdir(parents=True, exist_ok=True)
    with torch.no_grad():
        torch.onnx.export(model, dummy, str(output), **kwargs)

    onnx_model = onnx.load(str(output))
    for prop in list(onnx_model.metadata_props):
        if prop.key == "scale":
            onnx_model.metadata_props.remove(prop)
    entry = onnx_model.metadata_props.add()
    entry.key = "scale"
    entry.value = str(scale)
    onnx.checker.check_model(onnx_model)
    onnx.save(onnx_model, str(output))


def export_dynamic(model: nn.Module, output: Path, fp16: bool, scale: int) -> None:
    """Exports a DAT network with the torch.export-based exporter and dynamic H/W (see the module notes)."""
    if fp16:
        raise SystemExit("FP16 export is not supported for DAT; publish the FP32 model only.")
    make_dat_size_independent(model)
    height = torch.export.Dim("height", min=16, max=4096)
    width = torch.export.Dim("width", min=16, max=4096)
    output.parent.mkdir(parents=True, exist_ok=True)
    with torch.no_grad():
        torch.onnx.export(
            model.to(device="cpu", dtype=torch.float32),
            (torch.rand(1, 3, 64, 64),),
            str(output),
            opset_version=OPSET,
            input_names=["input"],
            output_names=["output"],
            dynamo=True,
            dynamic_shapes=({2: height, 3: width},),
            optimize=True,
        )

    onnx_model = onnx.load(str(output))
    # The torch.export-based exporter writes Reshape with allowzero=1, which ONNX Runtime's DirectML provider rejects. No shape in this
    # network has a zero dimension, so allowzero=0 computes the same result.
    for node in onnx_model.graph.node:
        if node.op_type == "Reshape":
            for attribute in node.attribute:
                if attribute.name == "allowzero":
                    attribute.i = 0
    for prop in list(onnx_model.metadata_props):
        if prop.key == "scale":
            onnx_model.metadata_props.remove(prop)
    entry = onnx_model.metadata_props.add()
    entry.key = "scale"
    entry.value = str(scale)
    onnx.checker.check_model(onnx_model)
    onnx.save(onnx_model, str(output))  # one self-contained file (the exporter wrote the weights to <name>.onnx.data)
    external = output.with_name(output.name + ".data")
    if external.exists():
        external.unlink()


def write_sidecar(
    output: Path,
    fp16: bool,
    display_name: str,
    scale: int = SCALE,
    licence: str = "BSD-3-Clause",
    recommended_for: list[str] | None = None,
    normal_encoding: str | None = None,
    quality_tier: str | None = None,
    attribution: str | None = None,
) -> Path:
    """Writes the <name>.json sidecar next to the model (read by ModelCatalog; unknown fields are ignored by older builds)."""
    sidecar = output.with_suffix(".json")
    content = {
        "displayName": display_name + (" (FP16)" if fp16 else ""),
        "scale": scale,
        "precision": "fp16" if fp16 else "fp32",
        "licence": licence,
        "recommendedFor": recommended_for or ["diffuse", "normal"],
    }
    if normal_encoding:
        content["normalEncoding"] = normal_encoding
    if quality_tier:
        content["qualityTier"] = quality_tier
    if attribution:
        content["attribution"] = attribution
    sidecar.write_text(json.dumps(content, indent=2) + "\n", encoding="utf-8")
    return sidecar


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Convert a super-resolution .pth/.safetensors to ONNX (opset 17, dynamic H/W).")
    parser.add_argument("weights", type=Path, help="path to the checkpoint, for example realesr-general-x4v3.pth")
    parser.add_argument("--arch", choices=sorted([*ARCHS, "spandrel"]), help="network architecture (default: detected; spandrel for anything not built in)")
    parser.add_argument("--name", help="model name (file stem); default from the built-in architecture, required with spandrel")
    parser.add_argument("--display-name", help="display name written to the sidecar")
    parser.add_argument("--licence", default="BSD-3-Clause", help="SPDX licence written to the sidecar (default BSD-3-Clause)")
    parser.add_argument("--attribution", help="attribution line written to the sidecar (required by CC-BY licences)")
    parser.add_argument("--recommended-for", nargs="+", help="texture kinds written to the sidecar (default: diffuse normal)")
    parser.add_argument("--normal-encoding", choices=["rg0"], help="rg0: the model reads and writes only R and G; the app rebuilds B")
    parser.add_argument("--quality-tier", choices=["fast", "quality"], help="quality tier written to the sidecar")
    parser.add_argument("--output", type=Path, help="output .onnx path (default: <model-name>[-fp16].onnx next to the weights)")
    parser.add_argument("--fp16", action="store_true", help="export FP16 weights and tensors (faster on RTX, slower on GTX 10xx)")
    parser.add_argument("--validate", action="store_true", help="compare the ONNX output with PyTorch using onnxruntime (needs onnxruntime and numpy)")
    args = parser.parse_args(argv)

    if not args.weights.is_file():
        parser.error(f"weights not found: {args.weights}")

    model, arch, scale = load_model(args.weights, args.arch)
    if arch == "spandrel":
        if not args.name:
            parser.error("--name is required for architectures that are not built in")
        name, display_name = args.name, args.display_name or args.name
    else:
        name, display_name, _ = ARCHS[arch]
        name = args.name or name
        display_name = args.display_name or display_name
    output = args.output or args.weights.with_name(name + ("-fp16" if args.fp16 else "") + ".onnx")
    export(model, output, args.fp16, scale)
    sidecar = write_sidecar(
        output, args.fp16, display_name, scale, args.licence, args.recommended_for, args.normal_encoding, args.quality_tier, args.attribution)
    print(f"Wrote {output} and {sidecar} (arch {arch}, scale {scale})")
    if args.validate:
        fresh, _, _ = load_model(args.weights, arch)
        print(f"Max abs difference vs PyTorch FP32: {validate(fresh, output, args.fp16):.6f}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
