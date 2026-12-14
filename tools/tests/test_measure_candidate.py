"""Synthetic files and counters only. No installed candidate or user profile."""
import hashlib
import io
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from tools import measure_candidate as meter


class Pair:
    """Two synthetic process handles. Only the original service exits."""
    def __init__(self):
        self.now = 0
        self.opened = []
        self.closed = []
        self.samples = 0

    def attach(self, pid, path):
        if self.now or pid != (123456 if path.name == meter.APPS[0] else 654321):
            raise ValueError("private path or PID")
        item = len(self.opened)
        self.opened.append((pid, path.name))
        return item

    def close(self, handle):
        self.closed.append(handle)

    def counters(self, handle):
        self.samples += 1
        return (int(self.now * 5_000_000), 20 + self.now, 40 + self.now,
                12 * self.now, 5 * self.now, self.now)

    def life(self, handle):
        baseline = 200_000_000_000_000_000  # synthetic FILETIME after fixture creation
        if handle == 0:
            return baseline + 10, baseline + 30 if self.now >= 4 else 0
        return baseline + 12, 0

    def wait(self, seconds):
        self.now += seconds


class MeterTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        base = Path(temp.name)
        self.slot = base / "slot"
        self.slot.mkdir()
        self.manifest = base / "cerith-1234abc-win-x64.sha256"
        entries = []
        for name in (*meter.APPS, "Cerith.Core.dll", "Cerith.TelemetryService.dll", "Cerith.WidgetHost.dll"):
            payload = name.encode("ascii")
            (self.slot / name).write_bytes(payload)
            entries.append(hashlib.sha256(payload).hexdigest() + "  " + name)
        self.manifest.write_bytes(("\r\n".join(entries) + "\r\n").encode("ascii"))
        self.pin = hashlib.sha256(self.manifest.read_bytes()).hexdigest()
        self.fake = Pair()
        self.rows = []

    def observe(self, duration=6, ids=(123456, 654321)):
        return meter.observe(self.slot, self.manifest, self.pin, ids, duration, 2, 2,
                             self.fake, lambda: self.fake.now, self.fake.wait, self.rows.append)

    def test_exit_ends_the_original_pair_without_reopening_handles(self):
        self.assertEqual(self.observe(duration=80), 3)
        self.assertEqual(len(self.rows), 1)
        row = self.rows[0]
        self.assertEqual(row["ended"], "exit")
        self.assertEqual(row["samples"], 2)
        self.assertEqual(row["service"]["cpu_pct"], 25)
        self.assertEqual(row["widget"]["working_set_peak_bytes"], 22)
        self.assertEqual(row["service"]["private_last_bytes"], 42)
        self.assertEqual(row["service"]["read_bytes"], 24)
        self.assertEqual(row["service"]["write_bytes"], 10)
        self.assertEqual(row["service"]["other_bytes"], 2)
        self.assertEqual(row["exited"], ["service"])
        self.assertEqual(row["observed_s"], 2)
        self.assertCountEqual(self.fake.closed, [0, 1])
        self.assertEqual(self.fake.now, 4)
        self.assertEqual(self.fake.opened, [(123456, meter.APPS[0]), (654321, meter.APPS[1])])
        self.assertNotRegex(json.dumps(self.rows), r"123456|654321|\.exe|slot|[\\/]")

    def test_sample_median_and_elapsed_cpu_with_a_short_final_interval(self):
        self.fake.life = lambda _: (200_000_000_000_000_000, 0)
        real = self.fake.counters

        def uneven(handle):
            _, _, _, *io = real(handle)
            index = (0, 2, 4, 5).index(self.fake.now)
            cpu = 80_000_000 if index == 0 else 120_000_000
            return cpu, (10, 90, 8, 24)[index], (12, 100, 8, 13)[index], *io
        self.fake.counters = uneven
        self.observe(duration=5)
        row = self.rows[0]["widget"]
        self.assertEqual(row["cpu_pct"], 40)  # 4 CPU seconds / 5 elapsed / 2 processors
        self.assertEqual((row["working_set_median_bytes"], row["private_median_bytes"]), (17, 12.5))
        self.assertEqual((row["working_set_peak_bytes"], row["private_peak_bytes"]), (90, 100))

    def test_recording_counters_do_not_bridge_lifetimes(self):
        self.observe()
        measures = [{"lifetime": 0, "dropped": 7}, {"lifetime": 1, "dropped": 9}]
        self.assertIsNone(meter.recording_summary(self.rows[0], measures, {}, lifetime=1)["dropped_delta"])
        measures[0]["lifetime"] = 1
        self.assertEqual(meter.recording_summary(self.rows[0], measures, {}, lifetime=1)["dropped_delta"], 2)

    def test_delayed_sample_is_not_a_reliable_median(self):
        self.fake.life = lambda _: (200_000_000_000_000_000, 0)
        self.fake.wait = lambda seconds: setattr(self.fake, "now", 6 if not self.fake.now else self.fake.now + seconds)
        self.observe(duration=10)
        self.assertEqual(self.rows[0]["samples"], 4)
        self.assertIsNone(self.rows[0]["service"]["private_median_bytes"])
        self.assertEqual(self.rows[0]["service"]["private_peak_bytes"], 50)

    def test_recording_uses_scoped_counts_not_database_growth_or_a_loss_estimate(self):
        self.fake.life = lambda _: (200_000_000_000_000_000, 0)
        self.observe(duration=120)
        counts = [{"lifetime": 0, "dropped": 1, "rejected": 0}, {"lifetime": 0, "dropped": 1, "rejected": 3}]
        # Raw observations have expired. Total inventory shrank, but no drop was observed.
        rows = {"raw": None, "minute": 5, "hour": 0, "total_change": -400}
        self.assertEqual(meter.recording_summary(self.rows[0], counts, rows, lifetime=0), {
            "dropped_delta": 0, "rejected_delta": 3,
            "retained_rows_per_minute": {"raw": None, "minute": 2.5, "hour": 0}})

    def test_missing_regressing_and_unscoped_counters_never_become_zero(self):
        self.observe()
        for middle in (None, -1, 3, 5, True, 4.0):
            counts = [{"lifetime": 0, "dropped": value} for value in (4, middle, 4)]
            result = meter.recording_summary(self.rows[0], counts, {"raw": -8, "minute": False}, lifetime=0)
            self.assertIsNone(result["dropped_delta"])
            self.assertIsNone(result["rejected_delta"])
            self.assertEqual(result["retained_rows_per_minute"], dict.fromkeys(("raw", "minute", "hour")))
        for counts in (None, [], [None, None], [{"lifetime": 0, "dropped": 4}], [{"dropped": 4}] * 2):
            unknown = meter.recording_summary(self.rows[0], counts, None, lifetime=0)
            self.assertIsNone(unknown["dropped_delta"])
            self.assertIsNone(unknown["retained_rows_per_minute"]["minute"])

    def test_no_elapsed_observation_means_no_counter_or_tier_rate(self):
        self.fake.wait = lambda _: setattr(self.fake, "now", 4)
        self.observe()
        counts = [{"lifetime": 0, "dropped": 0}] * 2
        result = meter.recording_summary(self.rows[0], counts, {"raw": 0}, lifetime=0)
        self.assertIsNone(result["dropped_delta"])
        self.assertIsNone(result["retained_rows_per_minute"]["raw"])

    def test_rejects_mixed_payload_or_wrong_pin_before_any_measurement(self):
        pin = self.pin
        self.pin = "0" * 64
        with self.assertRaises(ValueError):
            self.observe()
        self.pin = pin
        (self.slot / "Cerith.Core.dll").write_bytes(b"mixed")
        with self.assertRaises(ValueError):
            self.observe()
        self.assertEqual(self.fake.samples, 0)

    def test_wrong_role_or_duplicate_pid_never_sampled(self):
        for ids in ((123456, 123456), (123456, 8), (0, 12)):
            with self.assertRaises(ValueError):
                self.observe(ids=ids)
        self.assertEqual(self.fake.samples, 0)
        self.assertEqual(len(self.fake.opened), len(self.fake.closed))

    def test_short_final_interval_is_measured_not_extrapolated(self):
        self.assertEqual(self.observe(duration=3), 0)
        row = self.rows[0]
        self.assertEqual((row["samples"], row["service"]["cpu_pct"]), (3, 25))
        self.assertEqual(row["service"]["write_bytes"], 15)

    def test_refuses_a_process_older_than_the_pinned_slot(self):
        self.fake.life = lambda _: (5, 0)
        with self.assertRaises(ValueError):
            self.observe()
        self.assertEqual(self.fake.samples, 0)

    def test_refuses_changed_slot_without_emitting_that_segment(self):
        def change(seconds):
            self.fake.now += seconds
            (self.slot / "Cerith.WidgetHost.dll").write_bytes(b"changed while running")
        self.fake.wait = change
        with self.assertRaises(ValueError):
            self.observe()
        self.assertEqual(self.rows, [])
        self.assertCountEqual(self.fake.closed, [0, 1])

    def test_changed_slot_metadata_does_not_pass_for_a_pinned_running_pair(self):
        path = self.slot / "Cerith.WidgetHost.dll"
        def change(seconds):
            self.fake.now += seconds
            info = path.stat()
            os.utime(path, ns=(info.st_atime_ns, info.st_mtime_ns + 1_000_000_000))
        self.fake.wait = change
        with self.assertRaises(ValueError):
            self.observe()
        self.assertEqual(self.rows, [])

    def test_rejects_oversized_payload_before_any_process_attach(self):
        with patch.object(meter, "MAX_PAYLOAD_BYTES", self.manifest.stat().st_size // 8):
            with self.assertRaises(ValueError):
                self.observe()
        self.assertFalse(self.fake.opened)

    def test_exit_before_second_read_means_no_rate_or_transfer_measurement(self):
        self.fake.wait = lambda _: setattr(self.fake, "now", 4)
        self.observe()
        self.assertEqual(self.rows[0]["samples"], 1)
        self.assertIsNone(self.rows[0]["service"]["cpu_pct"])
        self.assertIsNone(self.rows[0]["widget"]["read_bytes"])

    def test_exit_during_a_pair_read_does_not_commit_a_partial_sample(self):
        read = self.fake.counters
        def partial(handle):
            if self.fake.now == 2 and handle == 1:
                self.fake.now = 4
                raise OSError("raw path should never leave the observer")
            return read(handle)
        self.fake.counters = partial
        self.assertEqual(self.observe(), 3)
        self.assertEqual(self.rows[0]["samples"], 1)
        self.assertIsNone(self.rows[0]["service"]["cpu_pct"])
        self.assertCountEqual(self.fake.closed, [0, 1])

    def test_refuses_an_extra_file_before_opening_either_process(self):
        (self.slot / "unexpected.bin").write_bytes(b"extra")
        with self.assertRaises(ValueError):
            self.observe()
        self.assertFalse(self.fake.opened)

    def test_pinned_notice_is_accepted_but_an_installer_receipt_is_not(self):
        notice = self.slot / "notices" / "sample.txt"
        notice.parent.mkdir()
        notice.write_bytes(b"fixture")
        with self.manifest.open("ab") as manifest:
            manifest.write(hashlib.sha256(b"fixture").hexdigest().encode("ascii") + b"  notices/sample.txt\r\n")
        self.pin = hashlib.sha256(self.manifest.read_bytes()).hexdigest()
        self.assertEqual(self.observe(duration=3), 0)
        self.fake = Pair()
        (self.slot / ".cerith-qa.sha256").write_bytes(b"fixture")
        with self.assertRaises(ValueError):
            self.observe()
        self.assertFalse(self.fake.opened)

    def test_argument_errors_do_not_echo_inputs(self):
        with patch("sys.stdout", new_callable=io.StringIO) as stdout, patch("sys.stderr", new_callable=io.StringIO) as stderr:
            self.assertNotEqual(meter.main(["--service", "private-123456", "--slot", "private-folder"]), 0)
        self.assertNotRegex(stdout.getvalue() + stderr.getvalue(), "private|123456")

    def test_no_replacement_or_pids_from_stdin(self):
        args = ["--service", "123456", "--widget", "654321", "--seconds", "5",
                "--slot", str(self.slot), "--manifest", str(self.manifest), "--pin", self.pin, "--restart-wait", "1"]
        with patch.object(meter, "Windows") as api, patch("sys.stderr", new_callable=io.StringIO) as stderr:
            self.assertEqual(meter.main(args), 2)
            self.assertFalse(api.called)
            self.assertNotRegex(stderr.getvalue(), "123456|654321|restart-wait")

    def test_unknown_name_stops_enumeration_before_opening_any_process(self):
        from contextlib import contextmanager
        from types import SimpleNamespace

        @contextmanager
        def unexpected(_):
            def entries():
                yield SimpleNamespace(name="foreign.txt")
                self.fail("continued enumeration after an unexpected entry")
            yield entries()

        with patch.object(meter.os, "scandir", unexpected):
            with self.assertRaises(ValueError):
                self.observe()
        self.assertFalse(self.fake.opened)
