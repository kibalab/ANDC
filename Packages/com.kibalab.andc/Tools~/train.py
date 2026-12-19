import argparse
import struct
from pathlib import Path

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

from adaptive import AdaptiveAutoencoder


def read(path):
    with path.open("rb") as file:
        magic, n = struct.unpack("<4sI", file.read(8))
        if magic != b"ANDP" or not 1 <= n <= 54:
            raise ValueError(f"Invalid pose header: {path}")
        ids = file.read(n)
        if len(set(ids)) != n or ids != bytes(sorted(ids)) or not all(1 <= i <= 54 for i in ids):
            raise ValueError("Invalid humanoid layout")
        data = file.read()
        if not data or len(data) % (16 * n):
            raise ValueError("Incomplete pose data")
        x = torch.from_numpy(np.frombuffer(data, dtype="<f4").copy()).reshape(-1, n, 4)
        if not torch.isfinite(x).all() or (x.norm(dim=-1) - 1).abs().max() > 0.001:
            raise ValueError("Expected unit quaternions")
        return ids, F.normalize(x, dim=-1)


def project(q, reference):
    w = (q * reference).sum(-1, keepdim=True)
    v = reference[..., 3:] * q[..., :3] - reference[..., :3] * q[..., 3:]
    v -= torch.linalg.cross(reference[..., :3].expand_as(v), q[..., :3])
    sign = w
    for i in range(3):
        sign = torch.where(sign == 0, v[..., i:i+1], sign)
    return (v * torch.where(sign < 0, -4.0, 4.0) / (1 + w.abs())).flatten(1)


def relative(x):
    v = x.reshape(len(x), -1, 3) / 4
    s = v.square().sum(-1, keepdim=True)
    return torch.cat((2 * v, 1 - s), -1) / (1 + s)


class Autoencoder(nn.Module):
    layout = b""

    def __init__(self, x, k):
        super().__init__()
        d = x.shape[1]
        self.encoder = nn.Linear(d, k)
        self.decoder = nn.Linear(k * 2, d)
        self.register_buffer("center", x.mean(0))
        centered = x - self.center
        values, axes = torch.linalg.eigh(centered.T @ centered / len(x))
        scale = (4 * values[-k:].clamp_min(0).sqrt()).clamp_min(0.25)
        with torch.no_grad():
            self.encoder.weight.copy_((axes[:, -k:] / scale).T)
            self.encoder.bias.zero_()
            self.decoder.weight.zero_()
            self.decoder.weight[:, :k].copy_(axes[:, -k:] * scale)
            self.decoder.bias.copy_(self.center)

    def forward(self, x):
        latent = torch.tanh(self.encoder(x - self.center))
        quantized = torch.round(latent * 127) / 127
        z = latent + (quantized - latent).detach()
        return self.decoder(torch.cat((z, z.square()), dim=1))


@torch.no_grad()
def save(model, path, ids, reference):
    magic = b"AND2" if model.layout else b"AND1"
    header = struct.pack("<4sII", magic, len(ids), model.encoder.out_features)
    bias = model.encoder.bias - model.encoder.weight @ model.center
    data = bytearray(header + ids + model.layout)
    data.extend(reference.numpy().astype("<f4").tobytes())
    for layer, b in ((model.encoder, bias), (model.decoder, model.decoder.bias)):
        rows = torch.cat((b[:, None], layer.weight), dim=1)
        if not torch.isfinite(rows).all():
            raise ValueError("Training diverged")
        data.extend(rows.cpu().numpy().astype("<f4").tobytes())
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


def angles(a, b):
    d = (a - b).norm(dim=-1)
    s = (a + b).norm(dim=-1)
    return torch.rad2deg(4 * torch.atan2(torch.minimum(d, s), torch.maximum(d, s)))


def report(label, x, degrees):
    moving = (x.reshape(len(x), -1, 3).std(0, unbiased=False).amax(-1) > 0.01)
    for group, errors in (("all", degrees), ("moving", degrees[:, moving])):
        if errors.numel():
            print(f"{label} {group} bones={errors.shape[1]} mean={errors.mean():.3f} "
                  f"p95={torch.quantile(errors, 0.95):.3f} max={errors.max():.3f} deg")


@torch.no_grad()
def evaluate(model, test, packet, slots):
    source = relative(test)
    decoded = relative(model(test))
    degrees = angles(source, decoded)
    report("base", test, degrees)
    if not slots:
        return
    residual = project(source, decoded).reshape(len(test), -1, 3)
    peak = residual.abs().amax(-1, keepdim=True)
    bands = torch.tensor([1 / 64, 1 / 8, 0.5, 4])
    scale = 127 / bands[torch.bucketize(peak, bands[:-1])]
    quantized = (residual * scale).round().clamp(-127, 127) / scale
    selected, indices = degrees.topk(slots, dim=1)
    mask = torch.zeros_like(degrees, dtype=torch.bool).scatter_(1, indices, selected > 1.5)
    remaining = angles(relative(residual), relative(quantized))
    report("corrected", test, torch.where(mask, remaining, degrees))
    average = packet - 4 * slots + 4 * mask.sum().item() / len(test)
    print(f"estimated packet mean={average:.2f} bytes at 1.5 deg threshold")


def main():
    parser = argparse.ArgumentParser(description="Train an ANDC pose model")
    parser.add_argument("poses", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--extra-poses", type=Path, action="append", default=[],
                        help="Add another training capture with the same joint order (repeatable)")
    parser.add_argument("--test", type=Path)
    size = parser.add_mutually_exclusive_group()
    size.add_argument("--latent", type=int, choices=range(4, 129, 4), help="Legacy AND1 latent width")
    size.add_argument("--packet-bytes", type=int, default=96, help="AND2 packet ceiling including corrections")
    parser.add_argument("--corrections", type=int, choices=range(9))
    parser.add_argument("--linear", action="store_true", help="Fit a motion basis without the quadratic decoder")
    calibration = parser.add_mutually_exclusive_group()
    calibration.add_argument("--calibrate", action="store_true", help="Refine the linear basis and gains for shared quantization scales on CPU")
    calibration.add_argument("--budget-angle", type=float, help="Optimize estimated correction pressure for a Compact/2 angular bound in degrees")
    parser.add_argument("--steps", type=int, help="Optimization steps (120 for budget, 180 for calibration, 3000 otherwise)")
    parser.add_argument("--device", choices=["cpu", "cuda"], default="cpu")
    args = parser.parse_args()
    budget = args.budget_angle is not None
    if (args.calibrate or budget) and (not args.linear or args.device != "cpu"):
        parser.error("Calibration requires --linear on CPU")
    if budget and not .00025 < args.budget_angle <= 180:
        parser.error("Use an angle greater than .00025 and at most 180 degrees")
    if args.steps is None:
        args.steps = 120 if budget else 180 if args.calibrate else 3000
    if args.steps < 1 or args.output.suffix.lower() != ".andc":
        parser.error("Use positive steps and an output ending in .andc")
    torch.manual_seed(123)
    torch.set_num_threads(4)
    paths = [args.poses, *args.extra_poses]
    if args.test:
        paths.append(args.test)
    if len({path.resolve() for path in paths}) != len(paths):
        parser.error("Training and evaluation captures must be distinct files")
    ids, q = read(args.poses)
    if args.extra_poses:
        samples = [q]
        for path in args.extra_poses:
            extra_ids, extra = read(path)
            if extra_ids != ids:
                parser.error(f"Mismatched training joint layout: {path}")
            samples.append(extra)
        q = torch.cat(samples)
    reference = torch.linalg.eigh(torch.einsum("bji,bjk->jik", q, q))[1][:, :, -1].contiguous()
    train = project(q, reference)
    if (args.latent and args.latent >= train.shape[1]) or train.var(0, unbiased=False).max() < 1e-7:
        parser.error("Training requires motion and a bottleneck narrower than the input")
    if args.latent and (args.corrections is not None or args.linear):
        parser.error("Corrections and linear models require AND2")
    corrections = 0 if args.latent else (1 if args.corrections is None else args.corrections)
    if len(ids) < 2 or corrections > len(ids):
        parser.error("Use at least two non-Hips joints and no more correction slots than joints")
    if args.packet_bytes % 4 or not 36 + 4 * corrections <= args.packet_bytes <= 264:
        parser.error("Use a multiple of four with room for the header, latent and corrections (max 264)")
    if args.test:
        test_ids, test = read(args.test)
        if test_ids != ids:
            parser.error("Use a separate test set with the same bone layout")
        test = project(test, reference)
    if args.latent:
        model = Autoencoder(train, args.latent)
        packet = 32 + args.latent
    else:
        model = AdaptiveAutoencoder(train, args.packet_bytes, corrections, linear=args.linear,
                                    calibration_steps=args.steps if args.calibrate or budget else 0,
                                    budget_angle=args.budget_angle)
        packet = model.base_bytes + 4 * corrections
    if not args.linear:
        fit(model, train, args)
    model = model.cpu().eval()
    save(model, args.output, ids, reference)
    print(f"train frames={len(train)} joints={len(ids)} latent={model.encoder.out_features} fixed packet={packet} bytes")
    if budget:
        print(f"Compact/2 training target: {args.packet_bytes} bytes at {args.budget_angle} deg; verify actual lengths in the Player")
    if args.test:
        print(f"test frames={len(test)}")
        evaluate(model, test, packet, 0 if budget else corrections)


def fit(model, train, args):
    model = model.to(args.device)
    train = train.to(args.device)
    rate = 0.001 if args.latent else 0.00002
    optimizer = torch.optim.Adam(model.parameters(), lr=rate)
    schedule = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, args.steps, eta_min=rate * 0.02)
    for _ in range(args.steps):
        x = train[torch.randint(len(train), (256,), device=train.device)]
        if not args.latent:
            x = x + 0.01 * torch.randn_like(x)
        loss = F.mse_loss(model(x), x)
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        optimizer.step()
        schedule.step()


if __name__ == "__main__":
    main()
