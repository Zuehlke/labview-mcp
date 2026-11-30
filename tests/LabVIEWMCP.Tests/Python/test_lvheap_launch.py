# -*- coding: utf-8 -*-
"""How lvheap starts pylabview, on Windows and off it.

    python test_lvheap_launch.py <repo root>

Run by PylabviewLaunchTests through the bundled interpreter; it also runs under any Python 3 on
macOS or Linux. Nothing is started, and no LabVIEW is needed. No unittest.mock: the bundled
runtime has no asyncio, which mock imports (measured 2026-11-30).
"""
import contextlib
import os
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd(),
                                "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402


@contextlib.contextmanager
def patched(obj, name, value):
    old = getattr(obj, name)
    setattr(obj, name, value)
    try:
        yield
    finally:
        setattr(obj, name, old)


@contextlib.contextmanager
def environ(key, value):
    old = os.environ.get(key)
    os.environ[key] = value
    try:
        yield
    finally:
        if old is None:
            del os.environ[key]
        else:
            os.environ[key] = old


class Recorder:
    """Stands in for subprocess.run, and for a Popen whose kill() is counted."""
    def __init__(self, pid=4242):
        self.pid, self.calls, self.kills = pid, [], 0

    def run(self, argv, **kw):
        self.calls.append(argv)

    def kill(self):
        self.kills += 1


def bundle(root, python_exe):
    """A pylabview runtime folder: the launcher, readRSRC.py and, when asked, python.exe."""
    os.makedirs(os.path.join(root, "app", "pylabview"))
    for name in ["pylabview.cmd", os.path.join("app", "pylabview", "readRSRC.py")] + \
                (["python.exe"] if python_exe else []):
        open(os.path.join(root, name), "w").close()
    return os.path.join(root, "pylabview.cmd")


class Launch(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.stack = contextlib.ExitStack()
        self.addCleanup(self.stack.close)

    def at(self, python_exe, os_name):
        cmd = bundle(os.path.join(self.tmp.name, "rt"), python_exe)
        self.stack.enter_context(patched(lvheap, "PYLABVIEW_CMD", cmd))
        self.stack.enter_context(patched(os, "name", os_name))

    def test_windows_bundle_runs_its_own_python(self):
        self.at(True, "nt")
        argv = lvheap._pylabview_argv()
        self.assertTrue(argv[0].endswith("python.exe"))
        self.assertTrue(argv[1].endswith("readRSRC.py"))
        self.assertIsNone(lvheap._pylabview_env())

    def test_windows_without_python_exe_falls_back_to_the_launcher(self):
        self.at(False, "nt")
        self.assertEqual(lvheap._pylabview_argv()[:2], ["cmd", "/c"])

    def test_off_windows_runs_this_interpreter_with_app_on_the_path(self):
        self.at(True, "posix")  # a checkout carries python.exe: it must not be picked
        self.stack.enter_context(environ("PYTHONPATH", "elsewhere"))
        argv = lvheap._pylabview_argv()
        self.assertEqual(argv[0], sys.executable)
        self.assertTrue(argv[1].endswith("readRSRC.py"))
        parts = lvheap._pylabview_env()["PYTHONPATH"].split(os.pathsep)
        self.assertEqual(parts[0], os.path.join(self.tmp.name, "rt", "app"))
        self.assertEqual(parts[1], "elsewhere")

    def test_off_windows_a_timeout_ends_the_process_without_taskkill(self):
        p = Recorder()
        with patched(os, "name", "posix"), patched(subprocess, "run", p.run):
            lvheap._kill_tree(p)
        self.assertEqual(p.kills, 1)
        self.assertEqual(p.calls, [])

    def test_windows_timeout_kills_the_tree(self):
        p = Recorder()
        with patched(os, "name", "nt"), patched(subprocess, "run", p.run):
            lvheap._kill_tree(p)
        self.assertEqual(p.calls[0][:3], ["taskkill", "/F", "/T"])
        self.assertEqual(p.calls[0][-1], "4242")
        self.assertEqual(p.kills, 0)


if __name__ == "__main__":
    # the class by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, so sys.modules["__main__"] is the WORKER and main() found no tests
    suite = unittest.TestLoader().loadTestsFromTestCase(Launch)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
