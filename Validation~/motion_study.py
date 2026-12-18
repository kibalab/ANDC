import struct
import sys
import time
from pathlib import Path

import numpy as np
import torch
from torch.nn import functional as F

from entropy import ROOT, packets

sys.path.insert(0, str(ROOT.parent.parent / "Packages/com.kibalab.andc/Tools~"))
from train import angles, project, read, relative

torch.set_num_threads(4)
torch.manual_seed(2026)
MODEL = ROOT.parent / "Assets/Generated/Linear128.andc"
DATA = MODEL.read_bytes()
MAGIC, JOINTS, K = struct.unpack_from("<4sII", DATA)
assert MAGIC == b"AND2"
BASE = 13 + JOINTS
WIDTHS = np.frombuffer(DATA, "u1", K // 4, BASE).astype(int)
WEIGHTS = torch.from_numpy(np.frombuffer(DATA, "<f4", offset=BASE + K // 4).copy())
REST = F.normalize(WEIGHTS[:4*JOINTS].reshape(JOINTS, 4), dim=-1)
ENC = WEIGHTS[4*JOINTS:4*JOINTS+K*(3*JOINTS+1)].reshape(K, -1)
DEC = WEIGHTS[4*JOINTS+K*(3*JOINTS+1):].reshape(JOINTS*3, -1)
assert not DEC[:, K+1:].count_nonzero()
EPS = .24975


def source(split):
    ids, q = read(ROOT / (split + ".andcposes"))
    assert ids == DATA[12:12+JOINTS]
    return project(q, REST)


def latent(split):
    layouts = [WIDTHS, np.maximum(WIDTHS - (np.arange(len(WIDTHS)) >= len(WIDTHS)-8), 2),
               np.maximum(WIDTHS-1, 2), np.minimum(WIDTHS+1, 12)]
    scales = (K + 15) // 16
    rows, sizes, profiles, originals, symbols = [], [], [], [], []
    for packet in packets(split):
        control = packet[8]
        assert not control & 0x90
        saved, profile = control & 3, control >> 5
        widths = layouts[profile].repeat(4).tolist()
        body = int.from_bytes(packet[28:-4], "little")
        exponents = []
        bits = (scales - saved - 1) * 8 // scales if saved else 8
        for i in range(scales):
            e = ((body >> ((8 if saved else 0) + i*bits)) & ((1 << bits)-1))
            exponents.append(e + ((body & 255) if saved else 0))
        p = 8*(scales-saved)
        row, codes = [], []
        for i, w in enumerate(widths):
            mask = (1 << w)-1
            code = (body >> p) & mask
            codes.append(code)
            row.append((code - mask * .5) * 2**((exponents[i//16]-192)/8))
            p += w
        size = (p+7)//8 if profile else ((p+saved*8+31)//32)*4 - saved
        sizes.append(32 + size)
        rows.append(row)
        symbols.append(codes)
        profiles.append(profile)
        originals.append(len(packet))
    return (torch.tensor(rows), np.array(sizes), np.array(profiles), np.array(originals),
            np.array(symbols), layouts)


def rotate(a, b):
    v = a[..., :3] * b[..., 3:] + b[..., :3] * a[..., 3:] + torch.linalg.cross(a[..., :3], b[..., :3])
    w = a[..., 3:] * b[..., 3:] - (a[..., :3] * b[..., :3]).sum(-1, keepdim=True)
    return F.normalize(torch.cat((v, w), dim=-1), dim=-1)


def residuals(split):
    z, size, profiles, original, _, _ = latent(split)
    decoded = relative(F.linear(z, DEC[:, 1:K+1], DEC[:, 0]))
    actual = relative(source(split))
    errors = angles(actual, decoded)
    mask = errors > EPS
    residual = project(actual, decoded).reshape(-1, JOINTS, 3)[mask]
    print(split, "profiles", np.bincount(profiles, minlength=4), "actual mean B", round(original.mean(), 3),
          "latent+header B", round(size.mean(), 3), "corrections", len(residual))
    return residual, mask, actual, decoded, size


def train_books(x, stages=3):
    books = []
    for _ in range(stages):
        book = x[torch.randperm(len(x))[:64]].clone()
        for _ in range(25):
            code = torch.cdist(x, book).argmin(1)
            count = torch.bincount(code, minlength=64)
            sums = torch.zeros_like(book).index_add_(0, code, x)
            book = torch.where(count[:, None] > 0, sums / count.clamp_min(1)[:, None], book)
        books.append(book)
        x = x - book[code]
    return books


def corrections(split, books):
    residual, mask, actual, decoded, base = residuals(split)
    a, b = actual[mask], decoded[mask]
    for method in ("uniform", "rvq"):
        candidate = torch.zeros_like(residual)
        bits = torch.zeros(len(a), dtype=torch.int32)
        active = torch.ones(len(a), dtype=torch.bool)
        costs = torch.zeros_like(mask, dtype=torch.int32)
        out = decoded.clone()
        success = []
        layers = []
        for stage, book in enumerate(books):
            if method == "rvq":
                code = torch.cdist(residual - candidate, book).argmin(1)
                candidate += book[code]
                layers.append(code)
            else:
                scale = np.deg2rad(EPS) * 2**(1-stage)
                xyz = ((residual - candidate) / scale).round().clamp(-2, 1)
                candidate += xyz * scale
                layers.append(((xyz + 2).long() << torch.tensor([0, 2, 4])).sum(1))
            pred = rotate(b, relative(candidate).squeeze(1))
            good = active & (angles(pred, a) <= EPS)
            bits[good] = 6 + 2 + 6 * (stage+1)
            selected = out[mask]
            selected[good] = pred[good]
            out[mask] = selected
            active &= ~good
            success.append(int(good.sum()))
        bits[active] = 6 + 2 + 128
        selected = out[mask]
        selected[active] = a[active]
        out[mask] = selected
        costs[mask] = bits
        sizes = base + ((costs.sum(1).numpy() + 7)//8)
        blocks = []
        indices = mask.nonzero().tolist()
        layer_ids = torch.stack(layers, dim=1).tolist()
        raw = a.numpy().astype("<f4").tobytes()
        stream = [0] * len(base)
        cursors = [0] * len(base)
        for i, ((frame, joint), width) in enumerate(zip(indices, bits.tolist())):
            level = (width-8)//6 if width < 128 else 0
            if level:
                payload = sum(layer_ids[i][j] << (6*j) for j in range(level))
            else:
                payload = int.from_bytes(raw[i*16:i*16+16], "little")
            stream[frame] |= (joint | (level << 6) | (payload << 8)) << cursors[frame]
            cursors[frame] += width
        for i, data in enumerate(stream):
            blocks.append(data.to_bytes((cursors[i]+7)//8, "little"))
            assert len(blocks[-1]) == sizes[i] - base[i]
        restored = decoded.clone()
        for frame, block in enumerate(blocks):
            data = int.from_bytes(block, "little")
            left = 8 * len(block)
            while left >= 8:
                joint, count = data & 63, (data >> 6) & 3
                data >>= 8
                left -= 8
                if not count:
                    restored[frame, joint] = torch.tensor(struct.unpack("<4f", (data % 2**128).to_bytes(16, "little")))
                    data >>= 128
                    left -= 128
                    continue
                direction = torch.zeros(1, 3)
                for j in range(count):
                    symbol = data & 63
                    data >>= 6
                    left -= 6
                    if method == "rvq":
                        direction += books[j][symbol]
                    else:
                        axis = torch.tensor([(symbol >> shift & 3)-2 for shift in (0, 2, 4)])
                        direction += axis * (np.deg2rad(EPS) * 2**(1-j))
                restored[frame, joint] = rotate(decoded[frame, joint], relative(direction)[0, 0])
            assert left >= 0 and data == 0
        assert torch.allclose(out, restored, atol=1e-6)
        err = angles(actual, restored)
        assert err.max() <= .25
        print(method, "B mean/p95/max", round(sizes.mean(), 3), np.percentile(sizes, 95), sizes.max(),
              "hits", success, "raw", int(active.sum()), "mean/max deg", float(err.mean()), float(err.max()))


def external(split):
    sys.path.insert(0, str(ROOT / "offline"))
    import zfpy
    from pysz import sz, szConfig, szErrorBoundMode
    values = source(split)
    tolerance = np.deg2rad(EPS) / np.sqrt(3)
    config = szConfig()
    config.errorBoundMode = szErrorBoundMode.ABS
    config.absErrorBound = tolerance
    for name in ("ZFP", "SZ3"):
        times, sizes, output = [], [], []
        for x in values.numpy():
            t = time.perf_counter_ns()
            if name == "ZFP":
                encoded = zfpy.compress_numpy(x, tolerance=tolerance)
                m = time.perf_counter_ns()
                y = zfpy.decompress_numpy(encoded)
            else:
                encoded, _ = sz.compress(x, config)
                m = time.perf_counter_ns()
                y, _ = sz.decompress(encoded, x.dtype, x.shape)
            end = time.perf_counter_ns()
            times.append(((m-t)/1000, (end-m)/1000))
            sizes.append(32 + len(encoded))
            output.append(y)
        e = angles(relative(values), relative(torch.from_numpy(np.stack(output))))
        print(split, name, "bytes mean/max", np.mean(sizes), max(sizes), "median us", np.median(times, axis=0),
              "mean/max deg", e.mean().item(), e.max().item(), "violations", int((e > .25).sum()))


if __name__ == "__main__":
    if "--external" in sys.argv:
        for split in ("holdout", "challenge"):
            external(split)
    else:
        books = train_books(residuals("train")[0])
        for split in ("holdout", "challenge"):
            corrections(split, books)
