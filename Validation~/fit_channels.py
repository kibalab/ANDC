import argparse
import struct
from pathlib import Path

import numpy as np


def fit(samples, limit):
    rows, channels = samples.shape
    if rows < 2 or not 4 <= channels <= 256 or not ((samples >= 0) & (samples <= 1)).all():
        raise ValueError("Expected at least two normalized rows of 4..256 control values")
    if limit % 4 or not 8 <= limit <= 132:
        raise ValueError("Use a latent budget of 8..132 bytes in multiples of four")
    train = samples[::(rows + 4095) // 4096]
    codes = np.rint(train * 255).astype(np.int32)
    defaults = np.array([np.bincount(col).argmax() for col in codes.T]) / 255
    cost = (np.abs(train - defaults) > .002).mean(axis=0)
    errors = np.array([(np.abs(train - col[:, None] / 255) > .002).mean(axis=0) for col in codes.T])
    picked = []
    mapping = np.full(channels, -1)
    candidates = []
    for k in range(1, min(channels, limit - 4, 128) + 1):
        gains = np.maximum(0, cost - errors).sum(axis=1)
        gains[picked] = -1
        source = int(gains.argmax())
        picked.append(source)
        mapping[errors[source] < cost] = k - 1
        cost = np.minimum(cost, errors[source])
        if k % 4 == 0:
            overhead = ((k + 15) // 16 + 3) // 4 * 4
            if k + overhead <= limit:
                candidates.append((k + overhead + 2 * cost.sum(), picked.copy(), mapping.copy()))
    _, selected, mapping = min(candidates, key=lambda candidate: candidate[0])
    k = len(selected)
    encoder = np.zeros((k, channels + 1), dtype="<f4")
    decoder = np.zeros((channels, 2 * k + 1), dtype="<f4")
    encoder[:, 0] = -.5 * 255 / 256
    encoder[np.arange(k), np.array(selected) + 1] = 255 / 256
    decoder[:, 0] = np.where(mapping < 0, defaults, .5)
    active = np.flatnonzero(mapping >= 0)
    decoder[active, 1 + mapping[active]] = 256 / 255
    header = struct.pack("<4sIII", b"ANDV", channels, k, 0)
    return header + bytes([8] * (k // 4)) + encoder.tobytes() + decoder.tobytes()


def main():
    parser = argparse.ArgumentParser(description="Fit a channel-copy ANDV predictor for normalized Compact/2 Q8 controls")
    parser.add_argument("input", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--bytes", type=int, default=12)
    args = parser.parse_args()
    if args.output.suffix != ".andc":
        parser.error("Expected an .andc output")
    model = fit(np.loadtxt(args.input, delimiter=",", ndmin=2, dtype=np.float32), args.bytes)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_bytes(model)
    print(f"Selected {struct.unpack_from('<I', model, 8)[0]} control channels")


if __name__ == "__main__":
    main()
