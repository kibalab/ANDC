import argparse
import struct
from pathlib import Path

import numpy as np
import torch
from torch.nn import functional as F

from adaptive import AdaptiveAutoencoder
from channels import train_controls
from train import angles, project, read, relative


def dataset(path, rotations):
    if path.suffix.lower() == ".andcposes":
        if not rotations:
            raise ValueError("Use --rotations with ANDP data")
        return read(path)
    values = np.load(path, allow_pickle=False) if path.suffix == ".npy" else np.loadtxt(path, delimiter=",", ndmin=2)
    if values.dtype.kind not in "fiu" or values.ndim != 2 or not 4 <= values.shape[1] <= 1024 or len(values) == 0:
        raise ValueError("Expected rows of 4 to 1024 real components")
    x = torch.tensor(values, dtype=torch.float32)
    if not torch.isfinite(x).all():
        raise ValueError("Input must be finite")
    if rotations:
        if x.shape[1] % 4 != 0:
            raise ValueError("Use xyzw quaternions")
        x = x.reshape(len(x), -1, 4)
        if (x.norm(dim=-1) - 1).abs().max() > 0.00004:
            raise ValueError("Use unit rotations")
        x = F.normalize(x, dim=-1)
    return None, x


def main():
    p = argparse.ArgumentParser(description="Train an independent ANDC vector block from rows of float values")
    p.add_argument("data", type=Path)
    p.add_argument("output", type=Path)
    p.add_argument("--test", type=Path, required=True)
    p.add_argument("--method", choices=["neural", "channels"], default="neural",
                   help="Use channels for repeated normalized controls with Compact/2 Q8")
    p.add_argument("--rotations", action="store_true", help="Use at least two unit xyzw quaternions per sample; tolerance is in degrees")
    p.add_argument("--linear", action="store_true", help="Use the closed-form rotation model without quadratic terms")
    p.add_argument("--bytes", type=int, default=32)
    p.add_argument("--rank", type=int)
    p.add_argument("--calibrate", action="store_true", help="Refine a linear rotation basis for shared quantization scales on CPU")
    p.add_argument("--steps", type=int, help="Optimization steps (180 for calibration, 1500 otherwise)")
    p.add_argument("--tolerance", type=float, required=True)
    p.add_argument("--device", choices=["cpu", "cuda"], default="cpu")
    args = p.parse_args()
    if args.method == "channels" and (args.rotations or args.linear or args.calibrate or
                                      args.steps is not None or args.rank is not None or args.device != "cpu"):
        p.error("Channel selection uses normalized numeric arrays on CPU, without neural or rotation options")
    if args.rank is None:
        args.rank = 128
    if args.calibrate and (not args.linear or args.device != "cpu"):
        p.error("Use --calibrate with --linear --rotations on CPU")
    if args.steps is None:
        args.steps = 180 if args.calibrate else 1500
    if args.linear and not args.rotations:
        p.error("The linear preset is calibrated for rotations; use --rotations")
    if args.output.suffix.lower() != ".andc" or len({path.resolve() for path in (args.data, args.test, args.output)}) != 3:
        p.error("Supply an independent evaluation file and an .andc output")
    if args.bytes % 4 or not 4 <= args.bytes <= 200 or args.rank % 4 or not 4 <= args.rank <= 128:
        p.error("Use multiples of four for --bytes (4..200) and --rank (4..128)")
    if not 0 < args.tolerance < float("inf") or args.steps < 1:
        p.error("Use positive finite tolerance and training steps")
    torch.set_num_threads(4)
    torch.manual_seed(123)
    try:
        ids, train = dataset(args.data, args.rotations)
        test_ids, test = dataset(args.test, args.rotations)
    except (ValueError, OSError) as ex:
        p.error(str(ex))
    if train.shape[1:] != test.shape[1:] or ids != test_ids:
        p.error("Evaluation layout differs from training")
    if args.method == "channels":
        try:
            train_controls(train.numpy(), test.numpy(), args)
        except (ValueError, OSError) as ex:
            p.error(str(ex))
        return
    reference = torch.empty(0)
    if args.rotations:
        if train.size(1) < 2:
            p.error("--rotations requires at least two quaternions per sample. For one rotation, use a Quaternion field without training.")
        reference = torch.linalg.eigh(torch.einsum("bji,bjk->jik", train, train))[1][:, :, -1].contiguous()
        train = project(train, reference)
        test = project(test, reference)
    if train.std(0, unbiased=False).max() <= 1e-7:
        p.error("Use varying training data")
    model = AdaptiveAutoencoder(train, args.bytes + 32, 0, args.rank, args.linear,
                                calibration_steps=args.steps if args.calibrate else 0)
    if not args.linear:
        fit(model, train, args)
    export(model.cpu().eval(), train, test, args, reference)


def fit(model, train, args):
    model.to(args.device)
    train = train.to(args.device)
    optimizer = torch.optim.Adam(model.parameters(), lr=0.00002)
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, args.steps)
    for _ in range(args.steps):
        batch = train[torch.randint(len(train), (256,), device=train.device)]
        if args.rotations:
            batch = batch + 0.01 * torch.randn_like(batch)
        loss = F.mse_loss(model(batch), batch)
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        optimizer.step()
        scheduler.step()


def export(model, train, test, args, reference):
    with torch.no_grad():
        k = model.encoder.out_features
        blob = bytearray(struct.pack("<4sIII", b"ANDV", train.shape[1], k, int(args.rotations)))
        blob.extend(model.layout[1:])
        blob.extend(reference.numpy().astype("<f4").tobytes())
        bias = model.encoder.bias - model.encoder.weight @ model.center
        for layer, b in ((model.encoder, bias), (model.decoder, model.decoder.bias)):
            a = torch.cat((b[:, None], layer.weight), dim=1)
            if not (a.abs() < 10000).all():
                raise ValueError("Divergent weights or excessive input scale")
            blob.extend(a.numpy().astype("<f4").tobytes())
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_bytes(blob)
        pred = model(test)
        errors = angles(relative(test), relative(pred)) if args.rotations else (test - pred).abs()
        width = 2
        while width <= 24 and (1 << width) - 1 < 300 / args.tolerance:
            width += 1
        record = 2 + (2 + 3 * width + 7) // 8 if width <= 24 else 18
        sizes = model.base_bytes - 32 + (errors > args.tolerance).sum(1).float() * (record if args.rotations else 6)
        print(f"ANDV inputs={train.shape[1]} latent={k} bytes={model.base_bytes - 32} frames={len(test)}")
        print(f"before corrections mean={errors.mean():.6g} p95={errors.quantile(0.95):.6g} max={errors.max():.6g}")
        print(f"estimated body with corrections mean={sizes.mean():.2f} max={sizes.max():.0f} before fallback")


if __name__ == "__main__":
    main()
