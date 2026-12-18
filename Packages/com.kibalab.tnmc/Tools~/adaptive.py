import torch
from torch import nn


def allocate(sigma, body_bytes, floor=0.005, linear=False):
    rank = max(4, (int((sigma > 0.001).sum()) + 3) // 4 * 4)
    k = min(128, len(sigma) // 4 * 4, rank)
    if linear:
        while k > 0 and 3 * k + 8 * ((k + 15) // 16) > 8 * body_bytes:
            k -= 4
    else:
        k = min(k, body_bytes // 2 * 4)
    if k < 4:
        raise ValueError("Not enough room for an adaptive latent group")
    groups = k // 4
    budget = (body_bytes - (k + 15) // 16) * 2
    importance = sigma[:k].reshape(groups, 4).mean(1).clamp_min(floor).pow(0.8)
    widths = torch.full((groups,), 2, dtype=torch.long)
    for _ in range(min(groups * 12, budget) - groups * 2):
        priority = importance / (2 ** widths - 1)
        widths[priority.masked_fill(widths >= 12, -1).argmax()] += 1
    return widths


class AdaptiveAutoencoder(nn.Module):
    def __init__(self, x, packet_bytes, corrections, rank_limit=None, linear=False):
        super().__init__()
        self.register_buffer("center", x.mean(0))
        centered = x - self.center
        samples = centered
        if linear:
            samples = centered.double()
            motion = samples.norm(dim=1, keepdim=True)
            samples *= (motion / motion.mean().clamp_min(1e-12)).sqrt()
        values, axes = torch.linalg.eigh(samples.T @ samples / len(x))
        sigma = values.flip(0).clamp_min(0).sqrt()
        floor = 0.05 if linear else 0.005
        widths = allocate(sigma[:rank_limit], packet_bytes - 32 - 4 * corrections, floor, linear)
        self.layout = bytes([corrections, *widths.tolist()])
        k = 4 * len(widths)
        self.base_bytes = 32 + (int(widths.sum()) * 4 + 8 * ((k + 15) // 16) + 31) // 32 * 4
        self.register_buffer("levels", ((2 ** widths - 1) * 0.5).repeat_interleave(4))
        self.encoder = nn.Linear(x.shape[1], k)
        self.decoder = nn.Linear(2 * k, x.shape[1])
        with torch.no_grad():
            directions = axes.flip(1)[:, :k]
            gain = (self.levels / sigma[:k].clamp_min(floor)).sqrt() if linear else 1
            self.encoder.weight.copy_((directions * gain).T)
            self.encoder.bias.zero_()
            self.decoder.weight.zero_()
            self.decoder.weight[:, :k].copy_(directions / gain)
            self.decoder.bias.copy_(self.center)

    def quantize(self, x):
        scaled = (x.abs() / self.levels).detach()
        blocks = nn.functional.pad(scaled, (0, -scaled.shape[1] % 16)).view(len(x), -1, 16)
        peak = blocks.amax(-1)
        step = torch.exp2(torch.ceil(8 * torch.log2(peak)).clamp(-191, 63) / 8)
        step = step.repeat_interleave(16, 1)[:, :x.shape[1]]
        code = torch.minimum((x / step + self.levels).round().clamp_min(0), 2 * self.levels)
        return (code - self.levels) * step

    def forward(self, x):
        latent = self.encoder(x - self.center)
        z = latent + (self.quantize(latent) - latent).detach()
        return self.decoder(torch.cat((z, z.square()), dim=1))
