import argparse
from collections import deque
from dataclasses import dataclass
import math
import os
from pathlib import Path
import shutil
import socket
import struct
import subprocess
import sys
import zlib

ROOT = Path(__file__).resolve().parent
PLAYER = ROOT / "Results/Player/ANDC.exe"
HEADER = struct.Struct("<idffffii?")
ESC = "\x1b["
BOLD, DIM = "1", "90"
GREEN, CYAN, PINK = "38;5;149", "38;5;80", "38;5;204"


@dataclass(frozen=True)
class Profile:
    model: str
    search: str
    limit: float


BASELINE = Profile("Linear128", "Adaptive", 0.25)
CALIBRATED = Profile("Calibrated128", "Standard", 0.20)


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


def read_frame(pipe):
    frame = Sample(*HEADER.unpack(pipe.read(HEADER.size)))
    if frame.raw <= 0 or not 0 <= frame.size <= 65535:
        raise ValueError("Invalid telemetry length")
    packet = pipe.read(frame.size)
    if len(packet) != frame.size:
        raise EOFError("Incomplete packet")
    if frame.valid and (len(packet) < 4 or zlib.crc32(packet[:-4]) != int.from_bytes(packet[-4:], "little")):
        raise ValueError("Telemetry CRC mismatch")
    return frame


class Timings:
    def __init__(self):
        self.count = 0
        self.mean = self.m2 = self.high = 0
        self.low = math.inf

    def add(self, value):
        self.count += 1
        delta = value - self.mean
        self.mean += delta / self.count
        self.m2 += delta * (value - self.mean)
        self.low = min(self.low, value)
        self.high = max(self.high, value)

    def values(self):
        return self.mean, math.sqrt(self.m2 / self.count), self.low, self.high


class Stats:
    def __init__(self, first_index=1, profile=BASELINE):
        self.profile = profile
        self.encode, self.decode = Timings(), Timings()
        self.next_index = first_index
        self.missing = 0
        self.start = None
        self.elapsed = self.sent = self.violations = 0
        self.sent_raw = self.compressed = 0
        self.error = self.peak = 0

    @property
    def expected(self):
        return self.encode.count + self.missing

    @property
    def failed(self):
        return self.decode.count != self.expected or self.violations != 0

    def add(self, frame):
        if frame.index < self.next_index:
            raise ValueError(f"Duplicate or out-of-order telemetry: expected {self.next_index}, got {frame.index}")
        self.missing += frame.index - self.next_index
        self.next_index = frame.index + 1
        if self.start is None:
            self.start = frame.seconds
        self.elapsed = frame.seconds - self.start
        self.encode.add(frame.encode)
        if frame.size:
            self.sent += 1
            self.sent_raw += frame.raw
            self.compressed += frame.size
        if frame.valid:
            self.decode.add(frame.decode)
            self.error += frame.mean
            self.peak = max(self.peak, frame.peak)
            if not frame.peak <= self.profile.limit:
                self.violations += 1


def report(stats, total, state, color):
    def style(text, code=BOLD):
        return f"{ESC}{code}m{text}{ESC}0m" if color else text

    def timing(name, times):
        values = [f"{v:.2f} µs" for v in times.values()] if times.count else ["-"] * 4
        return f"{name:<10}" + "".join(style(f"{v:>12}", ink)
                                       for v, ink in zip(values, (GREEN, DIM, CYAN, PINK)))

    count = stats.encode.count
    fps = (count - 1) / stats.elapsed if stats.elapsed else 0
    rate = fps * 0.008 / count if count else 0
    source = stats.sent_raw * rate
    tx = stats.compressed * rate
    size = bitrate = error = "-"
    if stats.sent:
        ratio = stats.sent_raw / stats.compressed
        raw = stats.sent_raw / stats.sent
        sent = stats.compressed / stats.sent
        size = f"{raw:.0f} B → {sent:.1f} B".ljust(21) + style(f"{ratio:.2f}x", GREEN)
        if stats.elapsed:
            savings = 100 * (1 - stats.compressed / stats.sent_raw)
            bitrate = f"{source:.1f} → {tx:.1f} kbps".ljust(21) + style(f"{savings:.1f}% saved", GREEN)
    if stats.decode.count:
        error = f"{stats.error / stats.decode.count:.3f}° mean".ljust(21) + f"{stats.peak:.3f}° max"
    minutes, seconds = divmod(int(total.elapsed), 60)
    accepted, attempts = total.decode.count, total.expected
    decoded = style(f"{accepted:,}/{attempts:,}", GREEN if accepted == attempts else PINK)
    bad = style(f"{total.violations:,} over {total.profile.limit:.2f}°", PINK if total.violations else DIM)
    rejected = total.encode.count - total.sent
    invalid = total.sent - accepted
    losses = f"{rejected:,} rejected   {invalid:,} invalid   {total.missing:,} missing"
    return [
        style("&C  Adaptive Neural Data Compression"),
        f"    {total.profile.model}   52 joints   {fps:.1f} fps   " + style(state, DIM),
        "",
        style(f"{'Method':<10}{'Mean':>12}{'StdDev':>12}{'Min':>12}{'Max':>12}"),
        timing("Encode", stats.encode),
        timing("Decode", stats.decode),
        "",
        f"Frame size    {size}",
        f"Bitrate       {bitrate}",
        f"Joint error   {error}",
        style(losses, PINK) if accepted != attempts else "",
        f"{minutes:02}:{seconds:02}   {decoded} frames decoded   {bad}",
    ]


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


def run(pipe, duration, live, profile):
    total = Stats(profile=profile)
    window = deque()
    frozen = False
    redraw = .2
    rows = 0
    restore = terminal()

    def display(stats, state):
        nonlocal rows
        lines = report(stats, total, state, live and "NO_COLOR" not in os.environ)
        if not live:
            print("\n".join(lines))
            return
        width, height = shutil.get_terminal_size()
        if (width < 64 or height < len(lines) + 2) and stats is not total:
            lines = [f"ANDC   {total.decode.count:,} decoded   {state}"]
        move = f"{ESC}{rows}A" if rows else "\n"
        body = "".join(f"\r{ESC}2K  {line}\n" for line in lines)
        print(move + body, end="", flush=True)
        rows = len(lines)

    if live:
        print(ESC + "?25l", end="")
    try:
        while True:
            frame = read_frame(pipe)
            key = keypress()
            if key == "r":
                total = Stats(frame.index, profile)
                window.clear()
                frozen = False
            total.add(frame)
            window.append(frame)
            while window[0].seconds <= frame.seconds - 1:
                window.popleft()
            if key in ("q", "\x1b") or (duration and frame.seconds >= duration):
                break
            if key == " ":
                frozen = not frozen
            if live and (key in (" ", "r") or (not frozen and frame.seconds >= redraw)):
                stats = Stats(window[0].index, profile)
                for sample in window:
                    stats.add(sample)
                display(stats, "paused" if frozen else "last 1s")
                redraw = frame.seconds + .2
        display(total, "overall")
    finally:
        if live:
            print(ESC + "0m" + ESC + "?25h", flush=True)
        if restore:
            restore()
    return int(total.failed)


def main():
    parser = argparse.ArgumentParser(description="Live ANDC Unity motion loopback")
    parser.add_argument("--fps", type=int, choices=(30, 60, 90, 120), default=60)
    parser.add_argument("--seconds", type=int, default=0, help="Stop after N seconds; default: until Q")
    parser.add_argument("--live", action="store_true", help="Keep live ANSI updates when piping output")
    parser.add_argument("--calibrated", action="store_true", help="Use Calibrated128, Standard, 0.20 degrees")
    args = parser.parse_args()
    profile = CALIBRATED if args.calibrated else BASELINE
    if not PLAYER.exists():
        parser.error("Build the Validation~ Player with BuildProbe.Run first.")
    with socket.socket() as server:
        server.bind(("127.0.0.1", 0))
        server.listen(1)
        server.settimeout(20)
        log = ROOT / "Results" / "stream.log"
        cmd = [str(PLAYER), "-batchmode", "-force-d3d11", "-logFile", str(log),
               "-andcStream", str(server.getsockname()[1]), str(args.fps),
               "-andcProfile", profile.model, profile.search, str(profile.limit)]
        proc = subprocess.Popen(cmd, creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            conn, _ = server.accept()
            with conn, conn.makefile("rb") as pipe:
                conn.settimeout(5)
                return run(pipe, args.seconds, args.live or sys.stdout.isatty(), profile)
        except (OSError, struct.error, EOFError, ValueError) as exc:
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
