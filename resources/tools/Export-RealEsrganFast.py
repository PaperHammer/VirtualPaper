"""Maintainer-only ONNX export; application builds never run Python or download weights.

Usage: python Export-RealEsrganFast.py checkpoint.pth output.onnx
Requires torch and onnx. The shipped FP32 export used torch 2.12.0, opset 14.
SRVGGNetCompact follows Real-ESRGAN v0.2.5.0, BSD-3-Clause:
https://github.com/xinntao/Real-ESRGAN/blob/v0.2.5.0/realesrgan/archs/srvgg_arch.py
Original license: doc/legal/licenses/Real-ESRGAN.LICENSE.txt
Checkpoint: https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesr-general-x4v3.pth
"""
import argparse
import hashlib
from pathlib import Path

import onnx
import torch
from torch import nn


class SRVGGNetCompact(nn.Module):
    def __init__(self):
        super().__init__()
        self.body = nn.ModuleList([nn.Conv2d(3, 64, 3, 1, 1), nn.PReLU(64)])
        for _ in range(32):
            self.body.extend([nn.Conv2d(64, 64, 3, 1, 1), nn.PReLU(64)])
        self.body.append(nn.Conv2d(64, 48, 3, 1, 1))
        self.upsampler = nn.PixelShuffle(4)

    def forward(self, image):
        result = image
        for layer in self.body:
            result = layer(result)
        return self.upsampler(result) + nn.functional.interpolate(image, scale_factor=4, mode="nearest")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkpoint", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    expected = "8dc7edb9ac80ccdc30c3a5dca6616509367f05fbc184ad95b731f05bece96292"
    if hashlib.sha256(args.checkpoint.read_bytes()).hexdigest() != expected:
        raise ValueError("The checkpoint does not match the reviewed x4v3 source.")
    if args.output.exists():
        raise FileExistsError(args.output)
    weights = torch.load(args.checkpoint, map_location="cpu", weights_only=True)
    model = SRVGGNetCompact().eval()
    model.load_state_dict(weights.get("params_ema", weights.get("params", weights)), strict=True)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with torch.no_grad():
        torch.onnx.export(model, torch.zeros(1, 3, 32, 32), str(args.output), opset_version=14,
            input_names=["input"], output_names=["output"], dynamo=False,
            dynamic_axes={"input": {0: "batch_size", 2: "in_height", 3: "in_width"},
                          "output": {0: "batch_size", 2: "out_height", 3: "out_width"}})
    onnx.checker.check_model(onnx.load(args.output))
    print(f"{args.output}: {args.output.stat().st_size} bytes; SHA256={hashlib.sha256(args.output.read_bytes()).hexdigest()}")


if __name__ == "__main__":
    main()
