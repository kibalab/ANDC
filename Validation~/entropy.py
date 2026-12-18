import heapq
import statistics
import struct
import time
import zlib
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parent / "Results"


def packets(split):
    with (ROOT / (split + ".packets")).open("rb") as f:
        while size := f.read(2):
            n, = struct.unpack("<H", size)
            data = f.read(n)
            assert len(data) == n and zlib.crc32(data[:-4]) == int.from_bytes(data[-4:], "little")
            yield data


def frequencies(samples):
    counts = np.ones((129, 256), dtype=np.float64)
    for row in samples:
        for i, v in enumerate(row):
            counts[0, v] += 1
            counts[min(i + 1, 128), v] += 1
    counts[1:] += 512 * counts[0] / counts[0].sum()
    for hist in counts:
        scaled = hist * (4096 - 256) / hist.sum()
        freq = 1 + np.floor(scaled).astype(int)
        freq[np.argsort(freq - scaled)[:4096 - freq.sum()]] += 1
        bases = np.cumsum(freq) - freq
        yield list(zip(freq.tolist(), bases.tolist())), np.repeat(np.arange(256), freq).astype("u1").tobytes()


def ans(row, tables, contextual):
    state = 1 << 23
    tail = bytearray()
    for i in reversed(range(len(row))):
        freq, base = tables[min(i + 1, 128) if contextual else 0][0][row[i]]
        while state >= freq << 19:
            tail.append(state & 255)
            state >>= 8
        state = ((state // freq) << 12) + state % freq + base
    return state.to_bytes(4, "little") + tail[::-1]


def unans(data, n, tables, contextual):
    state, = struct.unpack_from("<I", data)
    p = 4
    out = bytearray()
    for i in range(n):
        codes, lut = tables[min(i + 1, 128) if contextual else 0]
        v = lut[state & 4095]
        out.append(v)
        freq, base = codes[v]
        state = (state >> 12) * freq + (state & 4095) - base
        while state < 1 << 23:
            state = (state << 8) | data[p]
            p += 1
    assert p == len(data) and state == 1 << 23
    return out


def huffman(hist):
    heap = [(freq, (i,)) for i, (freq, _) in enumerate(hist)]
    heapq.heapify(heap)
    codes = [""] * 256
    while len(heap) > 1:
        a, left = heapq.heappop(heap)
        b, right = heapq.heappop(heap)
        for i in left:
            codes[i] = "0" + codes[i]
        for i in right:
            codes[i] = "1" + codes[i]
        heapq.heappush(heap, (a + b, left + right))
    return codes


def bitcodec(words):
    table = {word: i for i, word in enumerate(words)}

    def encode(row):
        bits = "".join(words[i] for i in row)
        return int(bits.ljust((len(bits) + 7) // 8 * 8, "0"), 2).to_bytes((len(bits) + 7) // 8, "big")

    def decode(data, n):
        out = bytearray()
        word = ""
        for b in format(int.from_bytes(data, "big"), f"0{len(data)*8}b"):
            word += b
            if word in table:
                out.append(table[word])
                if len(out) == n:
                    return out
                word = ""
        raise ValueError("incomplete prefix code")
    return encode, decode


def main():
    train = [row[28:-4] for row in packets("train")]
    tables = list(frequencies(train))
    methods = {"Huffman": bitcodec(huffman(tables[0][0]))}
    k = min(range(8), key=lambda k: sum((i >> k) + k + 1 for row in train for i in row))
    methods["Rice" + str(k)] = bitcodec(["1" * (i >> k) + "0" + format(i & ((1 << k)-1), f"0{k}b")
                                         for i in range(256)])
    for mode in (False, True):
        methods["rANS-pos" if mode else "rANS"] = (
            lambda r, c=mode: ans(r, tables, c), lambda b, n, c=mode: unans(b, n, tables, c))
    for split in ("holdout", "challenge"):
        rows = [row[28:-4] for row in packets(split)]
        print(split, len(rows), "mean packet bytes", round(32 + statistics.mean(map(len, rows)), 3))
        for name, (encode, decode) in methods.items():
            sizes, enc, dec = [], [], []
            for row in rows:
                t = time.perf_counter_ns()
                block = encode(row)
                u = time.perf_counter_ns()
                restored = decode(block, len(row))
                v = time.perf_counter_ns()
                assert restored == row
                enc.append((u - t) / 1000)
                dec.append((v - u) / 1000)
                sizes.append(32 + min(1 + len(row), 3 + len(block)))
            print(name, "B min/mean/max", min(sizes), round(statistics.mean(sizes), 3), max(sizes),
                  "Python median us", statistics.median(enc), statistics.median(dec))


if __name__ == "__main__":
    main()
