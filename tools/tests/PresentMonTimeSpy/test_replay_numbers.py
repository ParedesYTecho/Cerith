"""Regression cases for the replay verifier, without starting Intel or Cerith."""
from io import StringIO
import unittest

from check_replay import PID, compare, read_frames, read_gold


def frames(last_time="34", last_interval="16"):
    header = "ProcessID,SwapChainAddress,Dropped,TimeInSeconds,msBetweenDisplayChange\n"
    body = "".join(f"{PID},0x01,0,{i/60},16\n" for i in range(2037))
    return StringIO(f"{header}{body}{PID},0x01,0,{last_time},{last_interval}\n")


class ReplayNumbersTests(unittest.TestCase):
    def setUp(self):
        self.times = list(range(2, 34))
        self.rows = [(i / 60, 16.0) for i in range(2040)]
        self.gold = dict.fromkeys(self.times, 60.0)
        self.answers = [(60.0, 62.5)] * len(self.times)

    def test_decoded_frames_reject_nonfinite_time_before_window_selection(self):
        for value in ("nan", "inf", "-inf"):
            with self.subTest(value=value), self.assertRaisesRegex(RuntimeError, "Invalid decoded"):
                read_frames(frames(last_time=value))

    def test_decoded_frames_reject_nonfinite_interval_even_if_never_selected(self):
        for value in ("nan", "inf", "-inf"):
            with self.subTest(value=value), self.assertRaisesRegex(RuntimeError, "Invalid decoded"):
                read_frames(frames(last_interval=value))

    def test_gold_rejects_nonfinite_timestamps_and_values(self):
        header = "poll-time,PM_METRIC_DISPLAYED_FPS(1%)\n"
        for row in ("nan,62.5", "10,nan", "inf,62.5", "10,inf"):
            with self.subTest(row=row), self.assertRaisesRegex(RuntimeError, "Invalid gold"):
                read_gold(StringIO(header + "1,62.5\n" + row))

    def test_late_nan_in_either_series_never_hides_behind_a_small_max(self):
        for reading in ((float("nan"), 62.5), (60.0, float("nan")), (60.0, float("inf"))):
            answers = [*self.answers[:-1], reading]
            with self.subTest(reading=reading), self.assertRaisesRegex(RuntimeError, "Nonfinite P1 difference"):
                compare(self.times, answers, self.gold, self.rows)

    def test_overflowed_difference_is_not_numeric_evidence(self):
        gold = self.gold | {33: -1e308}
        answers = [*self.answers[:-1], (1e308, 62.5)]
        with self.assertRaisesRegex(RuntimeError, "Nonfinite P1 difference"):
            compare(self.times, answers, gold, self.rows)

    def test_finite_matching_inputs_pass(self):
        self.assertEqual(len(read_frames(frames())), 2038)
        self.assertEqual(read_gold(StringIO("poll-time,PM_METRIC_DISPLAYED_FPS(1%)\n1,60\n")), {1: 60})
        self.assertEqual(compare(self.times, self.answers, self.gold, self.rows), (32, 0.0, 23, 0.0))


if __name__ == "__main__":
    unittest.main()
