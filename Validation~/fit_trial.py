import struct

import numpy as np
import torch
from torch.nn import functional as F

from motion_study import DATA, DEC, ENC, JOINTS, K, MODEL, REST, WIDTHS, source
from train import relative


def fit(x, units):
    w = torch.tensor(WIDTHS[:units//4]).repeat_interleave(4)
    levels = (2.0 ** w - 1) * .5
    enc = ENC[:units].clone().requires_grad_()
    dec = DEC[:, :units+1].clone().requires_grad_()
    optimizer = torch.optim.Adam([enc, dec], lr=1e-5)
    for i in range(400):
        data = x[torch.randint(0, len(x), (256,))]
        latent = F.linear(data, enc[:, 1:], enc[:, 0])
        peaks = F.pad(latent.abs()/levels, (0, -units % 16)).view(len(data), -1, 16).amax(-1)
        step = torch.exp2(torch.ceil(8*torch.log2(peaks.detach())).clamp(-191, 63)/8)
        step = step.repeat_interleave(16, 1)[:, :units]
        quantized = ((latent/step + levels).round().clamp_min(0).minimum(2*levels)-levels)*step
        z = latent + (quantized-latent).detach()
        prediction = F.linear(z, dec[:, 1:], dec[:, 0])
        angle = torch.rad2deg(4*torch.atan2((relative(data)-relative(prediction)).norm(dim=2),
                                            (relative(data)+relative(prediction)).norm(dim=2)))
        ratio = angle/.25
        rate = torch.log2(1 + latent.abs()/step).mean() + 16 * torch.sigmoid(12*(ratio-1)).mean()
        distortion = ratio.square().mean()
        excess = F.relu(ratio-1).square().mean()
        cost = units/K
        loss = .002*rate + distortion + 2*excess + .01*cost
        optimizer.zero_grad()
        loss.backward()
        optimizer.step()
    print("width", units, "R/D/E/C proxy", *[round(float(v), 6) for v in (rate.detach(), distortion.detach(), excess.detach(), cost)])
    assert torch.isfinite(enc).all() and torch.isfinite(dec).all()
    path = MODEL.with_name(f"Trial{units}.andc")
    with path.open("wb") as f:
        f.write(struct.pack("<4sII", b"AND2", JOINTS, units))
        f.write(DATA[12:13+JOINTS+units//4])
        for values in (REST, enc, F.pad(dec, (0, units))):
            f.write(values.detach().numpy().astype(np.dtype("<f4")).tobytes())


if __name__ == "__main__":
    training = source("train")
    for width in (K, K-8):
        fit(training, width)
