"""Offline Windows QA. Accepts only the two pinned, public Time Spy fixture files."""
import argparse
import bisect
import csv
import ctypes as C
from ctypes import wintypes as W
import hashlib
import math
import os
from pathlib import Path
import subprocess
import tempfile
import time
import uuid

PID = 19736  # Recorded PID, never passed to a live capture.
ETL_HASH = "b1f60ddf4769a0a182ffbd3b62b2d69212a50367d9e8c4229ade007fdd84482d"
GOLD_HASH = "1210a49a484a257b0b4783c3538cc0806eef6de2ae7569ce189ce9ee9f73854c"
U32, U64, HANDLE = C.c_uint32, C.c_uint64, C.c_void_p
# Exact Intel-signed binaries checked on the replay host, plus their SDK ABI header.
PACKAGE = {
    "PresentMon/PresentMonConsoleApplication/PresentMon-2.6.0-x64.exe": "b2a706bc6ad475749e3b7e3409263aa1e6906d45bdcf993f6dbc0f660188f1af",
    "PresentMonSharedService/PresentMonAPI2.dll": "3164e9fb99e65b120d3c7b2a973239670f3134cf55034bdc89a56278362723da",
    "PresentMonSharedService/PresentMonService.exe": "c3489174d543a59d345cafada6116ae1cb680f8d5bf04e70493835da444ecaa0",
    "PresentMon/SDK/PresentMonAPI.h": "b6826ac4f56885b6be0fcfee9ff762cf7b9c3076a6b390c67fda3af29b78426f",
}
WINDOWS = [(1000.0, 500.0), (10000.0, 0.0)]  # upstream control; Cerith P1


class Element(C.Structure):
    _fields_ = [("metric", C.c_int), ("stat", C.c_int), ("device", U32),
                ("index", U32), ("offset", U64), ("size", U64)]


def pinned(path, digest, what="pinned public fixture"):
    with path.open("rb") as f:
        if hashlib.file_digest(f, "sha256").hexdigest() != digest:
            raise ValueError(f"{path.name}: does not match the {what}; no replay will be started")
    return path.resolve()


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def read_gold(source):
    published = {}
    for row in csv.DictReader(source):
        t = float(row["poll-time"])
        fps = float(row["PM_METRIC_DISPLAYED_FPS(1%)"])
        require(math.isfinite(t) and t >= 0 and math.isfinite(fps) and fps > 0,
                "Invalid gold poll time or P1")
        published[t] = fps
    return published


def read_frames(source):
    csv_rows = list(csv.DictReader(source))
    require(len(csv_rows) == 2038 and len({r["SwapChainAddress"] for r in csv_rows}) == 1 and
            all(r["Dropped"] == "0" and int(r["ProcessID"]) == PID for r in csv_rows),
            "Unexpected offline frame population")
    rows = [(float(r["TimeInSeconds"]), float(r["msBetweenDisplayChange"])) for r in csv_rows]
    # Check before window selection: a NaN timestamp otherwise silently drops its row.
    require(all(math.isfinite(t) and t >= 0 and math.isfinite(ms) and ms >= 0 for t, ms in rows),
            "Invalid decoded present time or display interval")
    return rows


def oracle(rows, t):
    intervals = sorted(ms for present_time, ms in rows if t - 10 < present_time <= t)
    require(intervals, "No decoded intervals in a P1 window")
    # Intel v2.6.0 selects by present-start QPC, interpolates P99 of intervals,
    # then takes its reciprocal. This fixture has no dropped frames.
    rank = (len(intervals) - 1) * 0.99
    lo, hi = math.floor(rank), math.ceil(rank)
    interval = intervals[lo] + (rank - lo) * (intervals[hi] - intervals[lo])
    require(math.isfinite(interval) and interval > 0, "Invalid decoded P99 interval")
    return 1000 / interval


def compare(requested, readings, published, rows):
    pairs = list(zip(requested, readings, strict=True))
    short = [abs(v[0] - published[t]) for t, v in pairs]
    long = [abs(v[1] - oracle(rows, t)) for t, v in pairs if t >= 11]
    require(len(short) == 32 and len(long) == 23, "Wrong number of comparisons")
    # max() does not reliably propagate a NaN later in the list.
    require(all(math.isfinite(error) for error in short + long), "Nonfinite P1 difference")
    short_max, long_max = max(short), max(long)
    require(short_max < .001 and long_max < .001, "P1 outside 0.001 FPS tolerance")
    return len(short), short_max, len(long), long_max


def native_read(service_dir, etl, temp, requested):
    dll = C.CDLL(str(service_dir / "PresentMonAPI2.dll"))
    ptr = C.POINTER
    def bind(name, *arguments):
        f = getattr(dll, name)
        f.argtypes, f.restype = arguments, C.c_int
        return f
    def check(result, name):
        require(result == 0, f"{name}: PM_STATUS {result}")
    open_pipe = bind("pmOpenSessionWithPipe", ptr(HANDLE), C.c_char_p)
    close = bind("pmCloseSession", HANDLE)
    register = bind("pmRegisterDynamicQuery", HANDLE, ptr(HANDLE), ptr(Element), U64, C.c_double, C.c_double)
    free = bind("pmFreeDynamicQuery", HANDLE)
    track = bind("pmStartPlaybackTracking", HANDLE, U32, U32)
    stop = bind("pmStopTrackingProcess", HANDLE, U32)
    poll = bind("pmPollDynamicQueryWithTimestamp", HANDLE, U32, HANDLE, ptr(U32), U64)
    static = bind("pmPollStaticQuery", HANDLE, ptr(Element), U32, HANDLE)
    kernel = C.WinDLL("kernel32", use_last_error=True)
    kernel.WaitNamedPipeW.argtypes = [W.LPCWSTR, W.DWORD]
    kernel.WaitNamedPipeW.restype = W.BOOL
    frequency = C.c_longlong()
    require(kernel.QueryPerformanceFrequency(C.byref(frequency)), "QPC frequency unavailable")
    def clock():
        ticks = C.c_longlong()
        require(kernel.QueryPerformanceCounter(C.byref(ticks)), "QPC unavailable")
        return ticks.value

    # Read the installed public ABI definitions instead of guessing the session clock index.
    sdk = service_dir.parent / "PresentMon/SDK/PresentMonAPI.h"
    fields = sdk.read_text(encoding="utf-8-sig").split("enum PM_METRIC\n")[1].split("};")[0]
    metrics = [s.strip().split(",")[0] for s in fields.splitlines() if s.strip().startswith("PM_METRIC_")]
    fps = metrics.index("PM_METRIC_DISPLAYED_FPS")
    start_metric = metrics.index("PM_METRIC_SESSION_START_QPC")
    require(fps == 11, "Unexpected ABI: DISPLAYED_FPS")
    key = "CerithQA" + uuid.uuid4().hex
    pipe = "\\\\.\\pipe\\" + key
    args = [service_dir / "PresentMonService.exe", "--etl-test-file", etl, "--pace-playback",
            "--control-pipe", pipe, "--shm-name-prefix", key, "--etw-session-name", key,
            "--disable-ipc-log", "--enable-mock-telemetry", "--timed-stop", "44000"]
    session = HANDLE()
    handles = []
    tracking = False
    output = []
    proc = subprocess.Popen(args, cwd=temp, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                            stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        until = time.monotonic() + 8
        while not kernel.WaitNamedPipeW(pipe + "-in", 30):
            require(proc.poll() is None and time.monotonic() < until, "Isolated replay pipe unavailable")
            time.sleep(.04)
        check(open_pipe(C.byref(session), pipe.encode("ascii")), "open replay-only pipe")
        for size, offset in WINDOWS:
            el, h = Element(fps, 5), HANDLE()  # PM_STAT_PERCENTILE_01
            check(register(session, C.byref(h), C.byref(el), 1, size, offset), "register P1")
            handles.append(h)
            require((el.offset, el.size) == (0, 8), "Unexpected P1 result layout")
        check(track(session, PID, 0), "start playback")
        tracking = True
        start = U64()
        until = time.monotonic() + 5
        while not start.value:
            check(static(session, C.byref(Element(start_metric, 0)), PID, C.byref(start)), "read replay clock")
            require(time.monotonic() < until, "No replay clock")
            time.sleep(.025)
        for t in requested:
            target = start.value + round(t * frequency.value)
            wait = (target - clock()) / frequency.value + .14  # let replay deliver frames
            require(-.75 <= wait <= 4, "Replay clock stalled or desynchronised; compare no partial run")
            time.sleep(max(0, wait))
            values = []
            for h in handles:
                # PresentMon pads query rows to 16 B; provide space for 16, expect exactly 1.
                data = C.create_string_buffer(16 * 16)
                n = U32(16)
                check(poll(h, PID, data, C.byref(n), target), "poll replay P1")
                require(n.value == 1, "Expected exactly one recorded chain")
                v = C.c_double.from_buffer(data).value
                require(math.isfinite(v) and v > 0, "Invalid native P1")
                values.append(v)
            output.append(values)
    finally:
        if tracking:
            stop(session, PID)
        for h in handles:
            free(h)
        if session.value:
            close(session)
        if proc.poll() is None:
            proc.terminate()  # This is our private subprocess, never the installed service.
        proc.wait(timeout=5)
    return output


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("etl", type=Path)
    parser.add_argument("gold", type=Path)
    args = parser.parse_args()
    etl, gold = pinned(args.etl, ETL_HASH), pinned(args.gold, GOLD_HASH)
    require(os.name == "nt" and C.sizeof(HANDLE) == 8, "Requires 64-bit Windows/Python")
    installed = Path(os.environ["ProgramFiles"]) / "Intel"
    for relative, expected in PACKAGE.items():
        pinned(installed / relative, expected, "validated Intel PresentMon 2.6.0 x64 installation")
    cli = installed / "PresentMon/PresentMonConsoleApplication/PresentMon-2.6.0-x64.exe"
    with gold.open(encoding="utf-8-sig", newline="") as src:
        published = read_gold(src)
    times = sorted(published)
    requested = []
    for second in range(2, 34):
        i = bisect.bisect_left(times, second)
        requested.append(min(times[i-1:i+1], key=lambda t: abs(t-second)))
    with tempfile.TemporaryDirectory(prefix="CerithPublicReplay-") as temp:
        out = Path(temp) / "frames.csv"
        subprocess.run([cli, "--etl_file", etl, "--process_id", str(PID), "--no_console_stats",
                        "--v1_metrics", "--output_file", out], check=True, timeout=30, cwd=temp,
                       stdout=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
        with out.open(encoding="utf-8-sig", newline="") as src:
            rows = read_frames(src)
        readings = native_read(installed / "PresentMonSharedService", etl, temp, requested)
    short_count, short_max, long_count, long_max = compare(requested, readings, published, rows)
    print(f"Gold 1 s / 500 ms: {short_count} comparisons; max error {short_max:.9g} FPS")
    print(f"Cerith query contract 10 s / 0 ms: {long_count} comparisons; max error {long_max:.9g} FPS")


if __name__ == "__main__":
    main()
