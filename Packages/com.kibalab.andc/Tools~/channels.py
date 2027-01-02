import struct

import numpy as np


def fit(samples, limit, tolerance=.002):
    if not 1 / 510 <= tolerance < 1 / 254:
        raise ValueError("Channel selection requires 8-bit packing on [0,1]; use --tolerance 0.002")
    rows, channels = samples.shape
    if rows < 2 or not 4 <= channels <= 256 or not ((samples >= 0) & (samples <= 1)).all():
        raise ValueError("Expected at least two normalized rows of 4..256 control values")
    if limit % 4 or not 8 <= limit <= 132:
        raise ValueError("Use a latent budget of 8..132 bytes in multiples of four")
    train = samples[::(rows + 4095) // 4096].astype(np.float32, copy=False)
    codes = np.rint(train * 255).astype(np.int32)
    defaults = np.array([np.bincount(col).argmax() for col in codes.T]) / 255
    cost = (np.abs(train - defaults) > tolerance).mean(axis=0)
    errors = np.array([(np.abs(train - col[:, None] / 255) > tolerance).mean(axis=0) for col in codes.T])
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
            overhead = 4 * ((k + 63) // 64)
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


def estimate(model, heldout, tolerance):
    _, channels, k, _ = struct.unpack_from("<4sIII", model)
    latent_bytes = k + 4 * ((k + 63) // 64)
    weights = np.frombuffer(model, dtype="<f4", offset=16 + k // 4)
    split = k * (channels + 1)
    encoder = weights[:split].reshape(k, channels + 1)
    decoder = weights[split:].reshape(channels, 2 * k + 1)
    sizes = []
    fallbacks = 0
    for start in range(0, len(heldout), 4096):
        rows = heldout[start:start + 4096]
        latent = rows @ encoder[:, 1:].T + encoder[:, 0]
        for i in range(0, k, 16):
            block = latent[:, i:i + 16]
            peak = np.abs(block).max(axis=1, keepdims=True) * (2 / 255)
            exponent = np.ceil(8 * np.log2(np.maximum(peak, np.float32(2 ** -24))))
            step = np.exp2(np.maximum(exponent, -191) / 8)
            code = np.clip(np.rint(block / step + 127.5), 0, 255)
            block[:] = (code - 127.5) * step
        predicted = latent @ decoder[:, 1:k + 1].T + decoder[:, 0]
        corrections = (np.abs(rows.astype(np.float64) - predicted) > np.float32(tolerance)).sum(axis=1)
        body = latent_bytes + 2 * corrections
        packed = (body > channels) | (latent_bytes + 6 * corrections > 4 * channels)
        fallbacks += int(packed.sum())
        sizes.append(13 + np.where(packed, channels, body))
    return np.concatenate(sizes), fallbacks


def train_controls(samples, heldout, args):
    if not ((heldout >= 0) & (heldout <= 1)).all():
        raise ValueError("Evaluation values must be normalized to [0,1]")
    model = fit(samples, args.bytes, args.tolerance)
    sizes, fallbacks = estimate(model, heldout, args.tolerance)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_bytes(model)
    _, channels, k, _ = struct.unpack_from("<4sIII", model)
    p99 = np.quantile(sizes, .99, method="inverted_cdf")
    print(f"ANDV inputs={channels} selected={k} latent_bytes={k + 4 * ((k + 63) // 64)} frames={len(sizes)}")
    print(f"estimated Compact/2 Q8 packet bytes mean={sizes.mean():.2f} p99={p99} max={sizes.max()} "
          f"packed_fallbacks={fallbacks}/{len(sizes)}")
