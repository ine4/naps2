"""Run with Python 3 after installing smartscan. Never starts the scanner."""
import json
import re
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
import zipfile

CLI = shutil.which("smartscan")
FIXTURE = Path(__file__).resolve().parents[1] / "NAPS2.Sdk.Tests/Resources/autocrop_table.jpg"


def run(*args, stdin=None):
    return subprocess.run([CLI, *args], input=stdin, capture_output=True, timeout=180,
                          encoding="utf-8")


class CliTests(unittest.TestCase):
    def test_arguments(self):
        self.assertEqual(run("--help").returncode, 0)
        result = run("scan", "--json")
        self.assertEqual(result.returncode, 2)
        self.assertFalse(json.loads(result.stdout)["ok"])
        self.assertEqual(run("process", "missing.pdf").returncode, 1)

    def test_auto_crop_retains_full_original(self):
        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder) / "crop.zip"
            job = run("process", FIXTURE, "--auto-crop", "-o", output, "--json")
            self.assertEqual(job.returncode, 0, job.stderr)
            self.assertEqual(json.loads(job.stdout)["pages"], 1)
            with zipfile.ZipFile(output) as archive:
                def dimensions(name):
                    match = re.search(rb"/MediaBox\s*\[0 0 ([\d.]+) ([\d.]+)\]", archive.read(name))
                    self.assertIsNotNone(match)
                    return tuple(map(float, match.groups()))

                width, height = dimensions("original.pdf")
                self.assertAlmostEqual(width, 612, delta=1)
                self.assertAlmostEqual(height, 840, delta=1)
                cropped_width, cropped_height = dimensions("processed.pdf")
                self.assertTrue(.8 * width < cropped_width < width)
                self.assertTrue(.3 * height < cropped_height < .5 * height)
                self.assertIn(b"|", archive.read("markdown/page-0001.md"))

    def test_stdio_and_worker(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / "test page ü.jpg"
            shutil.copyfile(FIXTURE, source)
            result = run("process", source)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("|", result.stdout)
            output = Path(folder) / "test result.zip"
            request = ["process", str(source), "-o", str(output)]
            jobs = ["invalid", json.dumps(request), json.dumps(request),
                    json.dumps(["process", str(source)])]
            worker = run("worker", stdin="\n".join(jobs) + "\n")
            self.assertEqual(worker.returncode, 0, worker.stderr)
            bad, saved, conflict, last = map(json.loads, worker.stdout.splitlines())
            self.assertEqual(bad["code"], 2)
            self.assertEqual(saved["pages"], 1)
            self.assertEqual(conflict["code"], 1)
            self.assertEqual(last["markdown"], result.stdout.rstrip("\n"))
            with zipfile.ZipFile(output) as z:
                for name in ("original.pdf", "processed.pdf"):
                    self.assertTrue(z.read(name).startswith(b"%PDF"))
                self.assertEqual(z.read("markdown/page-0001.md").decode(), last["markdown"])


if __name__ == "__main__":
    unittest.main()
