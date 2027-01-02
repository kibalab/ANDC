from pathlib import Path

import numpy as np

folder = Path(__file__).resolve().parent / "Results"
folder.mkdir(exist_ok=True)
lamps = np.arange(128) * (2 * np.pi / 128)
for name, start, count in (("train", 0, 4000), ("test", 4000, 1200)):
    time = np.arange(start, start + count)[:, None] / 60
    levels = 0.5 + 0.22 * np.sin(lamps - time) + 0.13 * np.cos(lamps * 3 + 1.7 * time)
    levels += 0.07 * np.sin(lamps * 5 - time * 0.6) + 0.05 * np.cos(time * 0.4)
    np.savetxt(folder / f"lights-{name}.csv", levels, delimiter=",", fmt="%.8f")
    channels = np.arange(64)
    envelopes = np.maximum(0, np.sin(time * np.array([1.7, 3.2, 2.3, 5.9, 7.1, .49]) + .5)) ** 3
    shapes = .8 * envelopes[:, channels % 6] + .15 * envelopes[:, (channels // 6) % 6]
    np.savetxt(folder / f"shapes-{name}.csv", shapes, delimiter=",", fmt="%.8f")
