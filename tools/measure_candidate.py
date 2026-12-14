"""Opt-in Windows pair meter. No launch, process discovery, profile access or raw trace."""
import argparse
from array import array
from contextlib import ExitStack
import ctypes as c
import hashlib
import json
import math
import os
from pathlib import Path
import re
import stat
from statistics import median
import sys
import time

APPS = ("Cerith.TelemetryService.exe", "Cerith.WidgetHost.exe")
ROLES = ("service", "widget")
PROGRAM = {*APPS, "Cerith.Core.dll", "Cerith.WidgetHost.dll", "Cerith.TelemetryService.dll"}
KERNEL = c.WinDLL("kernel32", winmode=0x800) if os.name == "nt" else None
MAX_PAYLOAD_BYTES = 256 * 1024 * 1024


def require(ok):
    if not ok:
        raise ValueError("Check failed")


def local(path, directory=False):
    """Trusted, stationary output slot. Reject links before inspecting any child."""
    path = Path(os.path.abspath(path))
    if os.name == "nt":
        require(re.fullmatch(r"[a-zA-Z]:\\", path.anchor) and ":" not in str(path)[2:])
        require(KERNEL.GetDriveTypeW(str(path.anchor)) == 3)
    for part in (*reversed(path.parents), path):
        info = part.lstat()
        require(not stat.S_ISLNK(info.st_mode) and not getattr(info, "st_file_attributes", 0) & 0x400)
        if part != path or directory:
            require(stat.S_ISDIR(info.st_mode))
        else:
            require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1)
    return path


def verify(slot, manifest, pin):
    """Bind the entire extracted slot to an independently pinned pack-candidate manifest."""
    root = local(slot, directory=True)
    require(re.fullmatch(r"cerith-[0-9a-f]{7}-win-x64\.sha256", manifest.name))
    with local(manifest).open("rb") as stream:
        data = stream.read(65537)
    require(len(data) <= 65536 and hashlib.sha256(data).hexdigest() == pin.lower())
    pins = {}
    for line in data.decode("ascii").splitlines():
        match = re.fullmatch(r"([0-9a-f]{64})  ((?:notices/)?[A-Za-z0-9][A-Za-z0-9_.-]*)", line)
        require(match and match[2] not in pins)
        pins[match[2]] = match[1]
    require(PROGRAM <= pins.keys())
    # Don't enumerate an unrelated folder if the slot argument was mistaken.
    for name in PROGRAM:
        local(root / name)
    files = {}

    def read_names(directory, prefix=""):
        with os.scandir(directory) as entries:
            for entry in entries:
                if not prefix and entry.name == "notices":
                    require(any(name.startswith("notices/") for name in pins))
                    read_names(local(root / "notices", directory=True), "notices/")
                    continue
                name = prefix + entry.name
                require(name in pins and name not in files)
                files[name] = directory / entry.name

    read_names(root)
    require(files.keys() == pins.keys())
    latest, total = 0, 0
    identities = []
    for name, file in files.items():
        with local(file).open("rb") as stream:
            info = os.fstat(stream.fileno())
            birth = getattr(info, "st_birthtime_ns", info.st_ctime_ns)
            total += info.st_size
            require(0 < info.st_size and total <= MAX_PAYLOAD_BYTES)
            identities.append((name, info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, birth))
            if file.name in PROGRAM:
                latest = max(latest, info.st_mtime_ns, birth)
            digest = hashlib.sha256()
            left = info.st_size
            while left:
                chunk = stream.read(min(left, 1024 * 1024))
                require(chunk)
                digest.update(chunk)
                left -= len(chunk)
            require(not stream.read(1) and digest.hexdigest() == pins[name])
    # Reject a slot installed over already-running apphosts. Same units as GetProcessTimes.
    return root, 116444736000000000 + latest // 100, tuple(sorted(identities))


class Memory(c.Structure):
    # PROCESS_MEMORY_COUNTERS_EX (psapi.h), not peak lifetime working set.
    _fields_ = [("size", c.c_uint32), ("faults", c.c_uint32), ("peak", c.c_size_t),
                ("ws", c.c_size_t), ("unused", c.c_size_t * 6), ("private", c.c_size_t)]


class Windows:
    def __init__(self):
        self.k = KERNEL
        self.a = c.WinDLL("advapi32", winmode=0x800)
        self.k.OpenProcess.restype = c.c_void_p
        self.processors = self.k.GetActiveProcessorCount(0xffff)
        require(self.processors > 0)

    def _owner(self, handle):
        token = c.c_void_p()
        require(self.a.OpenProcessToken(handle, 8, c.byref(token)))  # TOKEN_QUERY
        try:
            user = c.create_string_buffer(256)  # TOKEN_USER, SID stays in this buffer
            session, length = c.c_uint32(), c.c_uint32()
            for kind, value in ((1, user), (12, session)):  # TokenUser, TokenSessionId
                require(self.a.GetTokenInformation(token, kind, c.byref(value), c.sizeof(value), c.byref(length)))
            return session.value, user
        finally:
            self.close(token)

    def attach(self, pid, path):
        # PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE. No VM access or process control.
        handle = c.c_void_p(self.k.OpenProcess(0x101000, False, c.c_uint32(pid)))
        require(handle.value)
        try:
            image, length = c.create_unicode_buffer(32768), c.c_uint32(32768)
            require(self.k.QueryFullProcessImageNameW(handle, 0, image, c.byref(length)))
            require(Path(image.value) == path and path.samefile(image.value))
            session, user = self._owner(handle)
            mine, current = self._owner(c.c_void_p(-1))  # current-process pseudo handle
            require(session == mine and self.a.EqualSid(c.c_void_p.from_buffer(user), c.c_void_p.from_buffer(current)))
            return handle
        except BaseException:
            self.close(handle)
            raise

    def close(self, handle):
        self.k.CloseHandle(handle)

    def _times(self, handle):
        fields = [c.c_uint64() for _ in range(4)]
        require(self.k.GetProcessTimes(handle, *(c.byref(x) for x in fields)))
        return [x.value for x in fields]

    def life(self, handle):
        result = self.k.WaitForSingleObject(handle, 0)
        require(result in (0, 258))  # signaled or WAIT_TIMEOUT
        born, ended, _, _ = self._times(handle)
        require(born and (result or ended))
        # A process can exit between the wait and reading its times.
        return born, ended

    def counters(self, handle):
        memory = Memory(c.sizeof(Memory))
        io = (c.c_uint64 * 6)()  # IO_COUNTERS: three operation counts, then transfer bytes
        require(self.k.K32GetProcessMemoryInfo(handle, c.byref(memory), memory.size))
        require(self.k.GetProcessIoCounters(handle, c.byref(io)))
        _, _, kernel, user = self._times(handle)
        return kernel + user, memory.ws, memory.private, *io[3:]


def summarize(first, last, memory, elapsed, processors, regular):
    cpu, read, write, other = (last[i] - first[i] for i in (0, 3, 4, 5))
    require(min(cpu, read, write, other) >= 0)
    return {
        "cpu_pct": round(cpu / (100_000 * elapsed * processors), 5) if elapsed else None,
        "read_bytes": read if elapsed else None, "write_bytes": write if elapsed else None,
        "other_bytes": other if elapsed else None,
        "working_set_first_bytes": first[1], "private_first_bytes": first[2],
        "working_set_last_bytes": last[1], "working_set_peak_bytes": max(memory[0]),
        "private_last_bytes": last[2], "private_peak_bytes": max(memory[1]),
        "working_set_median_bytes": median(memory[0]) if regular else None,
        "private_median_bytes": median(memory[1]) if regular else None,
    }


def recording_summary(segment, counters, retained_in_window, *, lifetime):
    """Reduce scoped QA observations only; never query diagnostics or a database.

    The caller must establish Freshness, full coverage and one service lifetime.
    Lifetime is a caller-local ordinal, not a process ID or an output field.
    Pass None for unavailable observations/tiers, not a stale value or an inventory delta.
    """
    def count(value):
        return type(value) is int and 0 <= value < 2**63

    seconds = segment["observed_s"]
    covered = segment["samples"] > 1 and math.isfinite(seconds) and seconds > 0
    points = () if counters is None else tuple(counters)
    scoped = covered and len(points) > 1 and count(lifetime) and all(
        point is not None and count(point.get("lifetime")) and point["lifetime"] == lifetime for point in points)

    def delta(name):
        if not scoped:
            return None
        values = [point.get(name) for point in points]
        if all(map(count, values)) and all(a <= b for a, b in zip(values, values[1:])):
            return values[-1] - values[0]
        return None

    rates = {}
    for level in ("raw", "minute", "hour"):
        rows = retained_in_window.get(level) if retained_in_window is not None else None
        rates[level] = rows * 60 / seconds if covered and count(rows) else None
    return {"dropped_delta": delta("dropped"), "rejected_delta": delta("rejected"),
            "retained_rows_per_minute": rates}


def observe(slot, manifest, pin, ids, duration, interval, processors, api, clock, sleep, emit):
    """Emit one aggregate for the original verified pair, with no reopened handles."""
    require(len(set(ids)) == len(ids) == 2 and all(0 < pid < 2**32 for pid in ids))
    require(1 <= duration <= 86_400 and 1 <= interval <= 300 and processors > 0)
    candidate = verify(slot, manifest, pin)
    root, installed, _ = candidate
    with ExitStack() as stack:
        handles = []
        for pid, name in zip(ids, APPS):
            handle = api.attach(pid, root / name)
            handles.append(handle)
            stack.callback(api.close, handle)
            born, ended = api.life(handle)
            require(not ended and born >= installed)

        def sample():
            lives = [api.life(h) for h in handles]
            if any(end for _, end in lives):
                return None, lives
            try:
                current = [api.counters(h) for h in handles]
            except (OSError, ValueError):
                lives = [api.life(h) for h in handles]
                if any(end for _, end in lives):
                    return None, lives
                raise
            lives = [api.life(h) for h in handles]
            return (None if any(end for _, end in lives) else current), lives

        first, lives = sample()
        if first is None:
            return 3
        last = first
        memory = [(array("Q", [row[1]]), array("Q", [row[2]])) for row in first]
        start = stamp = clock()
        deadline = start + duration
        count, largest = 1, 0
        while stamp < deadline:
            wait = min(interval, max(0, deadline - clock()))
            if wait:
                sleep(wait)
            current, lives = sample()
            if current is None:
                break
            now = clock()
            require(now > stamp)
            largest = max(largest, now - stamp)
            stamp, last, count = now, current, count + 1
            for (ws, private), reading in zip(memory, last):
                ws.append(reading[1])
                private.append(reading[2])

        require(verify(slot, manifest, pin) == candidate)
        exited = [role for role, (_, end) in zip(ROLES, lives) if end]
        seconds = stamp - start
        row = {"ended": "exit" if exited else "deadline", "exited": exited,
               "samples": count, "processors": processors, "observed_s": round(seconds, 3),
               "longest_interval_s": round(largest, 3)}
        regular = count >= 3 and largest <= 2 * interval
        for i, role in enumerate(ROLES):
            row[role] = summarize(first[i], last[i], memory[i], seconds, processors, regular)
        emit(row)
        return 3 if exited else 0


class Parser(argparse.ArgumentParser):
    def error(self, message):
        raise ValueError("Invalid arguments")  # argparse normally echoes paths or process IDs


def main(argv=None):
    parser = Parser(description=__doc__, prog="measure_candidate", allow_abbrev=False)
    for option in ("service", "widget", "seconds"):
        parser.add_argument("--" + option, type=int, required=True)
    parser.add_argument("--interval", type=int, default=10)
    parser.add_argument("--slot", required=True, type=Path)
    parser.add_argument("--manifest", required=True, type=Path)
    parser.add_argument("--pin", required=True)
    try:
        args = parser.parse_args(argv)
        require(re.fullmatch(r"[a-fA-F0-9]{64}", args.pin))
        api = Windows()
        return observe(args.slot, args.manifest, args.pin, (args.service, args.widget), args.seconds,
                       args.interval, api.processors, api, time.monotonic, time.sleep,
                       lambda row: print(json.dumps(row, separators=(",", ":")), flush=True))
    except KeyboardInterrupt:
        return 130
    except Exception:
        print("Measurement rejected. Check inputs, trusted slot and running pair.", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
