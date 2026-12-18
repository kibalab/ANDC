import argparse
from collections import deque
from dataclasses import dataclass
import math
import os
from pathlib import Path
import shutil
import socket
import statistics
import struct
import subprocess
import sys
import zlib

ROOT = Path(__file__).resolve().parent
PLAYER = ROOT / "Results/Player/TNMC.exe"
HEADER = struct.Struct("<idffffii?")
MARKERS = struct.Struct("<fff")
HISTORY = 5
ESC = "\x1b["
BG, LINE = "0b1015", "283640"
TEXT, SUB, DIM = "edf3f6", "a6b8c6", "698092"
MINT, BLUE, GOLD, LILAC, RED = "47edba", "70bbff", "ffbc62", "bb9bff", "ff6d76"


@dataclass
class Sample:
    index: int
    seconds: float
    encode: float
    decode: float
    mean: float
    peak: float
    raw: int
    size: int
    valid: bool
    packet: bytes
    source: list
    output: list


def read_frame(pipe):
    fields = HEADER.unpack(pipe.read(HEADER.size))
    size = fields[7]
    if not 0 <= size <= 65535:
        raise ValueError("Invalid telemetry length")
    packet = pipe.read(size)
    joints = list(MARKERS.iter_unpack(pipe.read(42 * MARKERS.size)))
    if len(joints) != 42:
        raise EOFError("Incomplete pose")
    sample = Sample(*fields, packet, joints[:21], joints[21:])
    if sample.valid and zlib.crc32(packet[:-4]) != int.from_bytes(packet[-4:], "little"):
        raise ValueError("Telemetry CRC mismatch")
    return sample


class Stats:
    def __init__(self):
        self.samples = deque()
        self.total = self.accepted = self.violations = 0
        self.start = None

    def append(self, frame):
        if self.start is None:
            self.start = frame.seconds
        self.total += 1
        self.accepted += frame.valid
        self.violations += frame.valid and not frame.peak <= .25
        self.samples.append(frame)
        while self.samples[0].seconds < frame.seconds - HISTORY:
            self.samples.popleft()

    def current(self):
        last = self.samples[-1]
        window = [s for s in self.samples if s.seconds > last.seconds - 1]
        period = last.seconds - window[0].seconds
        rate = (len(window) - 1) / period if period > 0 else 0
        good = [s for s in window if s.valid]
        sent = [s for s in window if s.size]
        ratio = sum(s.raw for s in sent) / sum(s.size for s in sent) if sent else 0
        return (rate, rate * last.raw * .008, sum(s.size for s in window) / len(window) * rate * .008, ratio,
                statistics.median(s.encode for s in window), statistics.median(s.decode for s in good) if good else 0,
                statistics.mean(s.mean for s in good) if good else 0, max((s.peak for s in good), default=0))


def color(rgb, background=False):
    r, g, b = bytes.fromhex(rgb)
    return f"{ESC}{48 if background else 38};2;{r};{g};{b}m"


class Screen:
    def __init__(self, cols, rows):
        self.w, self.h = cols, rows
        self.cells = [[(" ", TEXT)] * cols for _ in range(rows)]

    def put(self, x, y, text, ink=TEXT):
        if 0 <= y < self.h:
            for i, c in enumerate(text, x):
                if 0 <= i < self.w:
                    self.cells[y][i] = (c, ink)

    def right(self, end, y, text, ink=TEXT):
        self.put(end - len(text), y, text, ink)

    def rule(self, y):
        self.put(2, y, "─" * (self.w - 4), LINE)

    def draw(self):
        out = [ESC + "H", color(BG, True)]
        previous = None
        for y, row in enumerate(self.cells):
            if y:
                out.append(f"{ESC}{y+1};1H")
            for ch, ink in row:
                if ch != " " and previous != ink:
                    out.append(color(ink))
                    previous = ink
                out.append(ch)
        return "".join(out)


class Plot:
    DOTS = ((1, 2, 4, 64), (8, 16, 32, 128))

    def __init__(self, screen, x, y, w, h):
        self.screen, self.x, self.y = screen, x, y
        self.w, self.h = w * 2, h * 4
        self.dots = {}

    def point(self, x, y, ink):
        x, y = round(x), round(y)
        if 0 <= x < self.w and 0 <= y < self.h:
            key = x // 2, y // 4
            old, prev = self.dots.get(key, (0, ink))
            bits = (old if prev == ink else 0) | self.DOTS[x % 2][y % 4]
            self.dots[key] = bits, ink

    def line(self, a, b, ink, thick=False):
        x, y = a
        dx, dy = b[0] - x, b[1] - y
        length = max(1, math.ceil(1.5 * math.hypot(dx, dy)))
        for i in range(length + 1):
            u, v = x + dx*i/length, y + dy*i/length
            self.point(u, v, ink)
            if thick:
                self.point(u + (abs(dy) >= abs(dx)), v + (abs(dy) < abs(dx)), ink)

    def circle(self, center, radius, ink):
        for i in range(32):
            a = math.pi * i / 16
            self.point(center[0] + radius * math.cos(a), center[1] + radius * math.sin(a), ink)

    def render(self):
        for (x, y), (mask, ink) in self.dots.items():
            self.screen.put(self.x + x, self.y + y, chr(0x2800 + mask), ink)


def skeleton(screen, x, y, w, h, history, restored, ink):
    plot = Plot(screen, x, y, w, h)
    mid = plot.w / 2
    floor = plot.h - 5
    for row in range(3, floor - 2, 8):
        for col in range(3, plot.w, 8):
            plot.point(col, row, LINE)
    for offset in range(-30, 31, 6):
        plot.line((mid + offset * .65, floor - 2), (mid + offset, floor + 3), LINE)
    for dy in (-2, 0, 3):
        length = mid * (.61 + .04 * dy)
        plot.line((mid - length, floor + dy), (mid + length, floor + dy), LINE)
    source = history[-1].source
    scale = (math.dist(source[1],source[3]) + math.dist(source[3],source[5])) / .81
    k = min((floor - 2) / 1.86, (plot.w - 3) / 1.96) / max(.01, scale)
    yaw = math.atan2(source[14][2] - source[13][2], source[14][0] - source[13][0]) + .18
    cos, sin = math.cos(yaw), math.sin(yaw)

    def project(p):
        a, b, c = p
        return mid + k * (cos*a + sin*c), floor - k * (b - .08*(cos*c-sin*a))

    pts = [project(p) for p in (history[-1].output if restored else source)]
    for joint in (17, 18, 5, 6):
        last = pts[joint]
        for earlier in reversed(history):
            age = history[-1].seconds - earlier.seconds
            if age > .32:
                break
            p = project((earlier.output if restored else earlier.source)[joint])
            if math.dist(p, last) > k*.25:
                break
            trail = ("1d7561" if restored else "335c8a") if age < .14 else LINE
            plot.line(last, p, trail)
            last = p
    for chain in ((0,1,3,5,19), (0,2,4,6,20), (0,7,8,9,10), (13,11,9,12,14),
                  (13,15,17), (14,16,18), (1,2)):
        for a, b in zip(chain, chain[1:]):
            plot.line(pts[a], pts[b], ink, True)
    head = pts[10]
    radius = max(1.5, k*.103)
    center = head[0] + (head[0] - pts[9][0])*.65, head[1] - radius*.68
    plot.circle(center, radius, ink)
    plot.circle(center, radius - 1, ink)
    for i in (0,3,4,5,6,9,13,14,15,16,17,18):
        plot.point(*pts[i], ink)
        plot.circle(pts[i], 1.35 if i in (17,18,0) else 1, ink)
    plot.render()


DIGITS = {
    "0": ("█▀█", "█ █", "█▄█"), "1": (" ▄█", "  █", "  █"), "2": ("▀▀█", "█▀▀", "█▄▄"),
    "3": ("▀▀█", " ▀█", "▄▄█"), "4": ("█ █", "█▄█", "  █"), "5": ("█▀▀", "▀▀█", "▄▄█"),
    "6": ("█▀▀", "█▀█", "█▄█"), "7": ("▀▀█", "  █", "  █"), "8": ("█▀█", "█▀█", "█▄█"),
    "9": ("█▀█", "█▄█", "▄▄█"), ".": (" ", " ", "▄")
}


def metric(s, x, y, title, value, unit, ink, big):
    s.put(x, y, title, SUB)
    if big:
        for i in range(3):
            line = " ".join(DIGITS[c][i] for c in value)
            s.put(x, y + 1 + i, line, ink)
        s.put(x + len(line) + 2, y + 3, unit, ink)
    else:
        s.put(x, y + 1, value + " " + unit, ink)


def bar(s, x, y, width, size, total, ink):
    s.put(x, y, "─"*width, LINE)
    filled, part = divmod(min(width * 8, round(size / total * width * 8)), 8)
    s.put(x, y, "█"*filled + " ▏▎▍▌▋▊▉"[part], ink)


def packet_view(s, x, y, width, height, frame):
    packet = frame.packet
    if not packet:
        s.put(x, y, "REJECTED", RED)
        return
    control = packet[8]
    pose_start = 37 if control == 24 else 28
    mode = "FALLBACK" if control & 16 else "POSE + FIX" if control & 12 else "POSE"
    cols = 16
    gap = 3 if width >= 51 else 2
    offset = 4
    lx = x + (width - gap*cols - offset + 1)//2
    lines = min(max(1, height - 6), (len(packet) + cols - 1)//cols)
    for r in range(lines):
        s.put(lx, y + r, f"{r*cols:02X}", DIM)
        for c in range(cols):
            j = r * cols + c
            if j >= len(packet):
                break
            ink = LILAC if j < 9 else BLUE if j < pose_start else GOLD if j >= len(packet)-4 else MINT
            s.put(lx + offset + c*gap, y + r, f"{packet[j]:02X}", ink)
    legend = (("HDR", LILAC), ("HIPS", BLUE), (mode, MINT), ("CRC", GOLD))
    if lines * cols < len(packet):
        legend += ((f"+{len(packet)-lines*cols}B", DIM),)
    pos = x + (width - sum(len(t)+4 for t, _ in legend) + 2)//2
    for label, ink in legend:
        s.put(pos, y + lines + 1, "■ " + label, ink)
        pos += len(label) + 4
    for i, (name, n, ink) in enumerate((("RAW",frame.raw,BLUE), ("TX",frame.size,MINT))):
        row = y + height - 3 + i*2
        s.put(x, row, name, ink)
        bar(s, x+5, row, width-13, n, frame.raw, ink)
        s.right(x+width, row, f"{n} B", ink)


def scope(s, x, y, w, h, history, fields, low, high):
    plot = Plot(s, x, y, w, h)
    for r in (1, plot.h//2, plot.h - 1):
        for c in range(0, plot.w, 3):
            plot.point(c, r, LINE)
    for attr, ink in fields:
        buckets = [[] for _ in range(plot.w)]
        for sample in history:
            col = plot.w - 1 - int((history[-1].seconds - sample.seconds) * plot.w / HISTORY)
            if 0 <= col < plot.w and sample.valid:
                buckets[col].append(getattr(sample, attr))
        prev = None
        for col, values in enumerate(buckets):
            if not values:
                continue
            z = (statistics.median(values)-low) / (high-low)
            p = col, (plot.h-2)*(1-max(0,min(1,z))) + 1
            if len(fields) == 1:
                for row in range(round(p[1])+2, plot.h, 2):
                    plot.point(col, row, "184239" if ink == MINT else "4b3827")
            if prev:
                plot.line(prev, p, ink)
            prev = p
    plot.render()


def render(stats, width, height, frozen):
    s = Screen(min(width, 170), min(height, 70))
    w, h = s.w, s.h
    if w < 64 or h < 28:
        s.put(1, 1, "TNMC3   Resize to at least 64 x 28", MINT)
        return s.draw()
    frame = stats.samples[-1]
    fps, raw, tx, ratio, enc, dec, error, peak = stats.current()
    wide = w >= 108
    tall = not wide and h >= 49
    big = w >= 112 and h >= 40
    elapsed = int(frame.seconds - stats.start)
    clock = f"{elapsed//3600:02}:{elapsed//60%60:02}:{elapsed%60:02}"
    logo = ["▀█▀ █▄ █ █▄ ▄█ █▀▀ ▀▀█", " █  █ ▀█ █ ▀ █ █    ▀█", " █  █  █ █   █ █▄▄ ▄▄█"]
    for line, t in enumerate(logo):
        s.put(3, line+1, t, MINT)
    s.put(28, 1, "MOTION STREAM BENCHMARK" if w >= 86 else "MOTION LOOPBACK")
    s.put(28, 3, "Linear128  /  Adaptive  /  52 joints  /  CPU" if w >= 110 else "Linear128  CPU", SUB)
    status = "PAUSED" if frozen else "LIVE"
    info = f"{fps:.1f} fps   {clock}" if w >= 78 else clock
    s.right(w-3, 1, info)
    s.right(w-6-len(info), 1, "● " + status, GOLD if frozen else MINT)
    s.right(w-3, 3, f"FRAME  {frame.index:08d}", SUB)
    s.rule(4)
    metrics = [("INPUT RATE", raw, "kbps", BLUE), ("PACKET RATE", tx, "kbps", MINT),
               ("DATA SAVED", 100*(1-1/ratio) if ratio else 0, "%", MINT),
               ("COMPRESSION", ratio, "x", TEXT)]
    for i, (label, v, unit, ink) in enumerate(metrics):
        x = 3 + i*(w-4)//4
        metric(s, x, 6, label, f"{v:.2f}" if i == 3 else f"{v:.1f}", unit, ink, big)
        if i:
            for row in range(6, 10 if big else 8):
                s.put(x-2, row, "│", LINE)
    top = 12 if big else 10
    s.rule(top-1)
    n = min(10, max(6, h//5))
    bottom = h - n - 4
    diagram = top + 2
    end = top + (bottom-top-1)//2 if tall else bottom
    if tall:
        end = min(top + 28, max(end, bottom-20))
    body = end - diagram
    side = (w - 65)//2 if wide else (w-8)//2
    for x, name, ink in ((3, "SOURCE", BLUE), (w-3-side, "DECODED", MINT)):
        s.put(x, top, name, ink)
        s.right(x+side, top, f"{frame.raw} B" if frame.valid or name == "SOURCE" else "HOLD", SUB)
        skeleton(s, x, diagram, side, body, stats.samples, name == "DECODED", ink)
    if wide or tall:
        pw = w-2*side-14 if wide else min(54,w-8)
        px = (w-pw)//2
        py = top if wide else end+1
        s.put(px, py, "TNMC3 PACKET")
        s.right(px+pw, py, f"{frame.size} B", MINT)
        packet_view(s, px, py+2, pw, bottom-py-2, frame)
    if wide:
        for row in range(top, end):
            for col in (4+side,w-5-side):
                s.put(col, row, "│", LINE)
    s.rule(bottom+1)
    labels = ["PACKET SIZE", "CPU TIME / MEDIAN", "ANGULAR ERROR"]
    data = [[(f"{frame.size} B", MINT)], [(f"ENC {enc:.1f}", BLUE), (f"DEC {dec:.1f} µs", MINT)],
            [(f"AVG {error:.3f}°", GOLD), (f"MAX {peak:.3f}°", SUB)]]
    if w < 94:
        data[1] = [(f"{enc:.0f}", BLUE), (f"{dec:.0f} µs", MINT)]
        data[2] = [(f"{error:.3f}°", GOLD)]
    series = [[("size",MINT)], [("encode", BLUE), ("decode", MINT)], [("mean", GOLD)]]
    values = [row.size for row in stats.samples if row.valid] or [0]
    ranges = [(min(values)-1, max(values)+1), (0, max(110,enc*1.6)), (0,.15)]
    for i in range(3):
        x = 3 + i*(w-4)//3
        size = (w-4)//3 - 3
        s.put(x, bottom+3, labels[i], SUB)
        pos = x
        for text, ink in data[i]:
            s.put(pos, bottom+4, text, ink)
            pos += len(text)+2
        scope(s, x, bottom+5, size, n-4, stats.samples, series[i], *ranges[i])
    s.rule(h-3)
    footer = f"{stats.accepted:,}/{stats.total:,} decoded"
    s.put(3, h-2, footer, MINT if stats.accepted == stats.total else RED)
    if w >= 86:
        s.put(len(footer)+6, h-2, f"{stats.violations} over 0.25°", RED if stats.violations else SUB)
    if w >= 112:
        s.put(len(footer)+23, h-2, f"1s stats   {HISTORY}s history", DIM)
    s.right(w-3, h-2, ("Space Resume" if frozen else "Space Pause") + "   R Reset   Q Quit", SUB)
    return s.draw()


def terminal():
    sys.stdout.reconfigure(encoding="utf-8")
    if os.name == "nt" and sys.stdout.isatty():
        import ctypes
        kernel = ctypes.windll.kernel32
        handle = kernel.GetStdHandle(-11)
        mode = ctypes.c_ulong()
        if kernel.GetConsoleMode(handle, ctypes.byref(mode)):
            kernel.SetConsoleMode(handle, mode.value | 4)
            return lambda: kernel.SetConsoleMode(handle, mode.value)


def keypress():
    if os.name == "nt" and sys.stdin.isatty():
        import msvcrt
        if msvcrt.kbhit():
            return msvcrt.getwch().lower()
    return ""


def run(pipe, duration):
    stats = Stats()
    frozen = False
    redraw = .25
    restore = terminal()
    print(ESC+"?1049h"+ESC+"?25l"+ESC+"2J", end="")
    try:
        while True:
            frame = read_frame(pipe)
            key = keypress()
            if key in ("q", "\x1b"):
                break
            if key == " ":
                frozen = not frozen
            if key == "r":
                stats = Stats()
                frozen = False
            stats.append(frame)
            if frame.seconds >= redraw and not frozen:
                size = shutil.get_terminal_size((132, 42))
                print(render(stats, *size, False), end="", flush=True)
                redraw = frame.seconds + 1/24
            if key == " " and frozen:
                print(render(stats, *shutil.get_terminal_size(), True), end="", flush=True)
            if duration and frame.seconds >= duration:
                break
    finally:
        print(ESC+"0m"+ESC+"?25h"+ESC+"?1049l", end="", flush=True)
        if restore:
            restore()
    print(f"TNMC3   {stats.accepted}/{stats.total} frames decoded, {stats.violations} above 0.25 degrees", file=sys.stderr)
    return int(stats.accepted != stats.total or stats.violations != 0)


def main():
    parser = argparse.ArgumentParser(description="Live TNMC3 Unity motion loopback")
    parser.add_argument("--fps", type=int, choices=(30,60,90,120), default=60)
    parser.add_argument("--seconds", type=int, default=0, help="Stop after N seconds; default: until Q")
    args = parser.parse_args()
    if not PLAYER.exists():
        parser.error("Build the Validation~ Player with BuildProbe.Run first.")
    with socket.socket() as server:
        server.bind(("127.0.0.1", 0))
        server.listen(1)
        server.settimeout(20)
        log = ROOT / "Results" / "stream.log"
        cmd = [str(PLAYER), "-batchmode", "-force-d3d11", "-logFile", str(log),
               "-tnmcStream", str(server.getsockname()[1]), str(args.fps)]
        proc = subprocess.Popen(cmd, creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            conn, _ = server.accept()
            with conn, conn.makefile("rb") as pipe:
                conn.settimeout(5)
                return run(pipe, args.seconds)
        except (OSError, struct.error, EOFError) as exc:
            raise SystemExit(f"Unity stream interrupted: {exc}. Check {log}") from exc
        finally:
            try:
                proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                proc.terminate()
                proc.wait()


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        pass
