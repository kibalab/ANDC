import time

import numpy as np
import torch
from torch import nn

from motion_study import K, latent

TOTAL = 16384
START = 1 << 23


def fit():
    _, _, profiles, _, codes, layouts = latent("train")
    widths = np.stack(layouts).repeat(4, axis=1)
    levels = (2.0 ** widths[profiles] - 1)
    values = torch.tensor(codes/levels - .5, dtype=torch.float32)
    positions = torch.arange(K)
    net = nn.Sequential(nn.Embedding(K, 4), nn.Linear(4, 8), nn.ReLU(), nn.Linear(8, 1), nn.Softplus())
    optimizer = torch.optim.Adam(net.parameters(), lr=.02)
    for _ in range(400):
        std = net(positions).flatten() + .001
        nll = (std.log() + .5 * (values.std(dim=0)/std)**2).mean()
        optimizer.zero_grad()
        nll.backward()
        optimizer.step()
    scales = (net(positions).flatten().detach().numpy() + .001)
    print("neural parameters", sum(p.numel() for p in net.parameters()))
    return widths, scales


def tables(widths, scales):
    tables = []
    for row in widths:
        table = []
        for bits, std in zip(row, scales):
            levels = 1 << int(bits)
            prob = np.exp(-.5 * (np.linspace(-.5, .5, levels)/std)**2)
            scaled = (TOTAL - levels) * prob/prob.sum()
            freq = 1 + np.floor(scaled).astype(int)
            freq[np.argsort(freq-scaled)[:TOTAL-freq.sum()]] += 1
            cdf = np.cumsum(freq) - freq
            table.append((freq.tolist(), cdf.tolist(), np.repeat(np.arange(levels), freq).astype(np.uint16)))
        tables.append(table)
    return tables


def encode(row, table):
    state = START
    tail = bytearray()
    for symbol, (freq, base, _) in zip(reversed(row), reversed(table)):
        f = freq[symbol]
        while state >= (START//TOTAL)*256*f:
            tail.append(state & 255)
            state >>= 8
        state = (state//f)*TOTAL + state%f + base[symbol]
    return state.to_bytes(4, "little") + tail[::-1]


def decode(block, table):
    state = int.from_bytes(block[:4], "little")
    pos, output = 4, []
    for freq, base, lut in table:
        i = state % TOTAL
        code = int(lut[i])
        output.append(code)
        state = (state//TOTAL) * freq[code] + i - base[code]
        while state < START:
            state = 256*state + block[pos]
            pos += 1
    assert state == START and pos == len(block)
    return output


def test(split, widths, options):
    _, _, profiles, original, codes, _ = latent(split)
    payload = (widths.sum(1)+7)//8
    payload[0] = ((payload[0]+(K+15)//16+3)//4)*4 - (K+15)//16
    for label, tableset in options:
        times, sizes = [], []
        for profile, row, n in zip(profiles, codes.tolist(), original):
            table = tableset[profile]
            t = time.perf_counter_ns()
            encoded = encode(row, table)
            u = time.perf_counter_ns()
            actual = decode(encoded, table)
            times.append(((u-t)/1e3, (time.perf_counter_ns()-u)/1e3))
            assert row == actual
            sizes.append(n + min(0, len(encoded)-payload[profile]))
        print(split, label, "B mean/p95/max", np.mean(sizes), np.percentile(sizes, 95), max(sizes),
              "chosen", int((np.asarray(sizes) < original).sum()), "Python us", np.median(times, axis=0))


if __name__ == "__main__":
    widths, scales = fit()
    options = [("static", tables(widths, np.full(K, .2))), ("learned", tables(widths, scales))]
    for split in ("holdout", "challenge"):
        test(split, widths, options)
