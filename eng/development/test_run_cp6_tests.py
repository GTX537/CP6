"""本地测试分区工具的 HTTP 时限契约。"""

import argparse
from contextlib import redirect_stdout
from io import StringIO
import os
from pathlib import Path
import runpy
import sys
import unittest
from unittest.mock import patch


runner = runpy.run_path(str(Path(__file__).with_name("run-cp6-tests.py")))
HTTP = "CP6_TEST_HTTP_TIMEOUT_SECONDS"


class HttpTimeoutTests(unittest.TestCase):
    def test_only_linux_offers_the_option(self):
        for platform in ("linux", "win32", "darwin"):
            with self.subTest(platform=platform), patch.object(sys, "platform", platform), \
                    patch.object(sys, "argv", ["run-cp6-tests.py", "--help"]), redirect_stdout(StringIO()) as help_text:
                with self.assertRaises(SystemExit) as result:
                    runner["main"]()
                self.assertEqual(0, result.exception.code)
                self.assertEqual(platform == "linux", "--http-timeout-seconds" in help_text.getvalue())

    def test_range_matches_owned_test_timeout(self):
        parse = runner["http_timeout_seconds"]
        for value in ("1", "60", "90", "86400"):
            self.assertEqual(int(value), parse(value))
        for value in ("", "0", "-1", "86401", "1.5", " 2", "+3", "1_0"):
            with self.subTest(value=value), self.assertRaises(argparse.ArgumentTypeError):
                parse(value)

    def test_only_explicit_option_changes_request_budget(self):
        run = runner["Run"](Path("sdk/dotnet"), Path("pg"), Path("out"), "Release", 10800, "")
        for inherited, option, expected in ((None, None, None), ("75", None, "75"), ("75", 60, "60"), (None, 90, "90")):
            env = {"CP6_TEST_PROCESS_TIMEOUT_SECONDS": "240", "CP6_TEST_DATABASE_WAIT_SECONDS": "21"}
            if inherited is not None:
                env[HTTP] = inherited
            with self.subTest(inherited=inherited, option=option), patch.object(os, "environ", env):
                runner["configure"](run, option)
                self.assertEqual(expected, env.get(HTTP))
                self.assertEqual("240", env["CP6_TEST_PROCESS_TIMEOUT_SECONDS"])
                self.assertEqual("21", env["CP6_TEST_DATABASE_WAIT_SECONDS"])
                self.assertEqual(10800, run.timeout)


if __name__ == "__main__":
    unittest.main()
