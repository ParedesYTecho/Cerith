import json
import subprocess
import sys
import unittest
from pathlib import Path


SCRIPT = Path(__file__).resolve().parents[1] / "project_claude_statusline.py"


def run(data, *args):
    return subprocess.run([sys.executable, "-I", "-S", "-B", str(SCRIPT), *args],
                          input=data, capture_output=True, timeout=5, check=False)


class ProjectClaudeStatuslineTests(unittest.TestCase):
    def test_only_the_two_shared_meters_leave_the_process(self):
        result = run(b'''{
            "session_id":"private-canary",
            "model":{"id":"private-canary"},
            "workspace":{"current_dir":"private-canary"},
            "context_window":{"used_percentage":99},
            "rate_limits":{
                "five_hour":{"used_percentage":23.5,"resets_at":1797168600,"id":"private-canary"},
                "seven_day":{"used_percentage":0,"resets_at":1797230000},
                "spend_limit":{"used_percentage":125},
                "seven_day_opus":{"used_percentage":60}
            }
        }''')
        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stderr, b"")
        self.assertEqual(json.loads(result.stdout), {"rate_limits": {
            "five_hour": {"used_percentage": 23.5, "resets_at": 1797168600},
            "seven_day": {"used_percentage": 0, "resets_at": 1797230000},
        }})

    def test_missing_is_not_zero_and_shared_windows_are_independent(self):
        for data in [b"{}", b'{"rate_limits":{"spend_limit":{"used_percentage":125}}}']:
            result = run(data)
            self.assertEqual(result.returncode, 0)
            self.assertEqual(json.loads(result.stdout), {"rate_limits": {}})
        one = b'{"rate_limits":{"seven_day":{"used_percentage":100,"resets_at":1797230000}}}'
        self.assertEqual(json.loads(run(one).stdout), json.loads(one))

    def test_malformed_and_oversized_input_have_fixed_errors(self):
        for data in [
            b'{"session_id":"private-canary",', b"\xff", b"[]", b"[" * 3000 + b"]" * 3000,
            b'{"rate_limits":{},"rate_limits":{}}', b'{"rate_limits":[]}',
            b'{"rate_limits":{"five_hour":false}}', b'{"rate_limits":{"seven_day":{}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":5,"used_percentage":6,"resets_at":10}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":true,"resets_at":10}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":5,"resets_at":true}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":5,"resets_at":1797168600000}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":NaN,"resets_at":10}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":-1,"resets_at":10}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":1e309,"resets_at":10}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":100.1,"resets_at":10}}}',
            b'{"rate_limits":{"five_hour":{"used_percentage":5,"resets_at":10},"seven_day":null}}',
            b"{}" + b" " * (256 * 1024 - 1),
        ]:
            with self.subTest(length=len(data)):
                result = run(data)
                self.assertEqual(result.returncode, 2)
                self.assertEqual(result.stdout, b"")
                self.assertEqual(result.stderr.strip(), b"Invalid Claude status line input.")

    def test_percentages_cannot_round_to_false_endpoints(self):
        for token in [b"1e-13", b"1e-18", b"99.9999999999999"]:
            sample = b'{"rate_limits":{"five_hour":{"used_percentage":' + token + b',"resets_at":10}}}'
            self.assertEqual(run(sample).returncode, 2)
        for token in [b"1e-12", b"99.999999999999", b"0.00000000000e-12"]:
            sample = b'{"rate_limits":{"five_hour":{"used_percentage":' + token + b',"resets_at":10}}}'
            self.assertEqual(run(sample).returncode, 0)

    def test_no_path_argument_or_unbounded_input(self):
        self.assertEqual(run(b"{}", "private-canary").returncode, 2)
        self.assertEqual(run(b"{}" + b" " * (256 * 1024 - 2)).returncode, 0)
