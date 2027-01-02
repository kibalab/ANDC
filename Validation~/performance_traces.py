import argparse
import json
from collections import defaultdict
from pathlib import Path

import numpy as np


CHANNELS = ("DIM", "COLORRGB1", "COLORRGB2", "COLORRGB3")
TRAIN = ("dancestep", "darkstar", "dont_talk", "feizhu", "houlai", "jellykindom",
         "qianliwanli", "sanshengwanwu", "show0", "show2", "show4", "show6", "viva")
TEST = ("in_the_city", "kingold", "lovelikehoney", "madong", "show9")
CONFIRM = ("yancheng", "wenzhou", "show3", "shenglong")


def lighting(folder, names):
    rows = []
    for name in names:
        cues = json.loads((folder / (name + ".json")).read_bytes())
        updates = []
        attributes = defaultdict(set)
        timed = (item for item in cues if item.get("time") is not None)
        for cue in sorted(timed, key=lambda item: float(item["time"])):
            change = {}
            for entry in cue["CueDatas"]:
                channel = entry.get("attribute_name")
                if channel not in CHANNELS or "value" not in entry:
                    continue
                fixture = int(entry["fixture_id"])
                value = entry["value"]
                if value in ("DefaultLink", "Release"):
                    level = np.nan
                else:
                    level = float(value) / 100
                    if not 0 <= level <= 1:
                        raise ValueError(f"{name}: invalid {channel}")
                    attributes[fixture].add(channel)
                change[fixture, channel] = level
            updates.append(change)

        fixtures = sorted(k for k, v in attributes.items() if len(v) == len(CHANNELS))
        start = len(rows)
        for index in range(0, len(fixtures) - 31, 32):
            keys = [(f, c) for f in fixtures[index:index + 32] for c in CHANNELS]
            state = np.full(128, np.nan, dtype=np.float32)
            previous = None
            for change in updates:
                for i, key in enumerate(keys):
                    if key in change:
                        state[i] = change[key]
                if not np.isfinite(state).all() or np.array_equal(previous, state):
                    continue
                previous = state.copy()
                rows.append(previous)
        print(name, len(rows) - start)
    return np.stack(rows)


def facial(folder):
    clips = []
    for path in sorted(folder.glob("*.npy")):
        values = np.load(path, allow_pickle=False)
        if values.ndim != 2 or values.shape[1] != 51 or not ((values >= 0) & (values <= 1)).all():
            raise ValueError(f"Invalid face coefficients: {path}")
        clips.append(values.astype(np.float32))
    return np.concatenate(clips)


def export(name, train, test, confirm=None):
    seen = {row.tobytes() for row in train}
    keep = [row.tobytes() not in seen for row in test]
    if not any(keep):
        raise ValueError(f"{name}: no independent samples")
    root = Path(__file__).resolve().parent / "Results"
    root.mkdir(exist_ok=True)
    print(f"{name}: train={len(train)} test={sum(keep)} overlaps={len(test) - sum(keep)}")
    parts = {"train": train, "test": test[keep]}
    if confirm is not None:
        seen.update(row.tobytes() for row in test)
        keep = [row.tobytes() not in seen for row in confirm]
        if not any(keep):
            raise ValueError(f"{name}: no independent confirmation samples")
        parts["confirm"] = confirm[keep]
        print(f"{name}: confirm={sum(keep)} overlaps={len(confirm) - sum(keep)}")
    for split, values in parts.items():
        np.savetxt(root / f"{name}-{split}.csv", values, delimiter=",", fmt="%.9g")


def main():
    parser = argparse.ArgumentParser(description="Prepare offline, noncommercial performance validation traces")
    parser.add_argument("folder", type=Path)
    parser.add_argument("kind", choices=("lighting", "facial"))
    parser.add_argument("--confirm", action="store_true")
    args = parser.parse_args()
    if args.kind == "lighting":
        export("musilux", lighting(args.folder, TRAIN), lighting(args.folder, TEST),
               lighting(args.folder, CONFIRM) if args.confirm else None)
    else:
        export("susu", facial(args.folder / "20250826"), facial(args.folder / "20250805"),
               facial(args.folder / "20250814") if args.confirm else None)


if __name__ == "__main__":
    main()
