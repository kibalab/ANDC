import argparse
import struct
from pathlib import Path

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F


def read(path):
    with path.open("rb") as file:
        magic, n = struct.unpack("<4sI", file.read(8))
        if magic != b"TNP1" or not 1 <= n <= 54:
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
    v = reference[:, 3:] * q[..., :3] - reference[:, :3] * q[..., 3:]
    v -= torch.linalg.cross(reference[None, :, :3], q[..., :3])
    sign = w
    for i in range(3):
        sign = torch.where(sign == 0, v[..., i:i+1], sign)
    return (v * torch.where(sign < 0, -4.0, 4.0) / (1 + w.abs())).flatten(1)


def relative(x):
    v = x.reshape(len(x), -1, 3) / 4
    s = v.square().sum(-1, keepdim=True)
    return torch.cat((2 * v, 1 - s), -1) / (1 + s)


class Autoencoder(nn.Module):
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
    def save(self, path, ids, reference):
        header = struct.pack("<4sII", b"TNM1", len(ids), self.encoder.out_features)
        bias = self.encoder.bias - self.encoder.weight @ self.center
        data = bytearray(header + ids)
        data.extend(reference.numpy().astype("<f4").tobytes())
        for layer, b in ((self.encoder, bias), (self.decoder, self.decoder.bias)):
            rows = torch.cat((b[:, None], layer.weight), dim=1)
            if not torch.isfinite(rows).all():
                raise ValueError("Training diverged")
            data.extend(rows.cpu().numpy().astype("<f4").tobytes())
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)


@torch.no_grad()
def report(label, x, y):
    cos = (relative(x) * relative(y)).sum(-1).abs()
    degrees = torch.rad2deg(2 * torch.acos(cos.clamp(0, 1)))
    moving = (x.reshape(len(x), -1, 3).std(0, unbiased=False).amax(-1) > 0.01)
    for group, errors in (("all", degrees), ("moving", degrees[:, moving])):
        if errors.numel():
            print(f"{label} {group} bones={errors.shape[1]} mean={errors.mean():.3f} "
                  f"p95={torch.quantile(errors, 0.95):.3f} max={errors.max():.3f} deg")


def main():
    parser = argparse.ArgumentParser(description="Train a TNMC pose model")
    parser.add_argument("poses", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--test", type=Path)
    parser.add_argument("--latent", type=int, choices=range(4, 129, 4))
    parser.add_argument("--steps", type=int, default=3000)
    parser.add_argument("--device", choices=["cpu", "cuda"], default="cpu")
    args = parser.parse_args()
    if args.steps < 1 or args.output.suffix.lower() != ".tnmc":
        parser.error("Use positive steps and an output ending in .tnmc")
    torch.manual_seed(123)
    torch.set_num_threads(4)
    ids, q = read(args.poses)
    reference = torch.linalg.eigh(torch.einsum("bji,bjk->jik", q, q))[1][:, :, -1].contiguous()
    train = project(q, reference)
    if args.latent is None:
        args.latent = min(64, (train.shape[1] - 1) // 4 * 4)
    if not 0 < args.latent < train.shape[1] or train.var(0, unbiased=False).max() < 1e-7:
        parser.error("Training requires motion and a bottleneck narrower than the input")
    if args.test:
        test_ids, test = read(args.test)
        if test_ids != ids or args.test.resolve() == args.poses.resolve():
            parser.error("Use a separate test set with the same bone layout")
        test = project(test, reference)
    model = Autoencoder(train, args.latent).to(args.device)
    train = train.to(args.device)
    optimizer = torch.optim.Adam(model.parameters(), lr=0.001)
    schedule = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, args.steps, eta_min=0.00002)
    for _ in range(args.steps):
        x = train[torch.randint(len(train), (256,), device=train.device)]
        loss = F.mse_loss(model(x), x)
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        optimizer.step()
        schedule.step()
    model = model.cpu().eval()
    model.save(args.output, ids, reference)
    print(f"train frames={len(train)} joints={len(ids)} packet={32 + args.latent} bytes")
    if args.test:
        print(f"test frames={len(test)}")
        with torch.no_grad():
            report("test", test, model(test))


if __name__ == "__main__":
    main()
