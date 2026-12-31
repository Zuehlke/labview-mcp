# -*- coding: utf-8 -*-
"""linkcache's memory on disk: what several reading processes record is all kept, and nothing is left behind.

    python test_linkcache.py <repo root>

Run by LinkMemoryTests through the bundled interpreter.
"""
import json
import os
import subprocess
import sys
import tempfile
import unittest

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
CODE = os.path.join(REPO, "scripts", "aixml-pylabview")
sys.path.insert(0, CODE)
import linkcache  # noqa: E402

READS = """
import sys; sys.path.insert(0, sys.argv[1]); import linkcache as l
for i in range(20):
    l.begin_read(); l._SKIPS_NEW["%s|%d" % (sys.argv[2], i)] = "x"; l.end_read()
"""


class LinkMemory(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        before = os.environ.get("LABVIEWMCP_CACHE_DIR")
        self.addCleanup(lambda: os.environ.pop("LABVIEWMCP_CACHE_DIR", None) if before is None
                        else os.environ.update(LABVIEWMCP_CACHE_DIR=before))
        os.environ["LABVIEWMCP_CACHE_DIR"] = self.tmp.name
        self.file = os.path.join(self.tmp.name, "reader-link-skips.jsonl")
        linkcache.begin_read()

    def record(self, **pairs):
        linkcache.begin_read()
        linkcache._SKIPS_NEW.update(pairs)
        linkcache.end_read()

    def on_disk(self):
        with open(self.file, encoding="utf-8") as f:
            return [json.loads(line) for line in f][1:]

    def as_another_process(self):
        linkcache._READ.update(path=None, id=None, at=0, lines=0)
        linkcache._SKIPS.clear()
        linkcache.begin_read()
        return dict(linkcache._SKIPS)

    def test_processes_side_by_side_lose_nothing(self):
        # before 2026-12-31 six of them emptied a memory of 8000 records and left copies of it behind
        self.record(old="1")
        ps = [subprocess.Popen([sys.executable, "-I", "-c", READS, CODE, str(k)]) for k in range(5)]
        self.assertEqual([0] * 5, [p.wait() for p in ps])
        self.assertEqual(101, len(self.as_another_process()))
        self.assertEqual([os.path.basename(self.file)], os.listdir(self.tmp.name))

    def test_a_reader_learns_what_was_added_since(self):
        self.record(a="1")
        linkcache.begin_read()
        with open(self.file, "ab") as f:
            f.write(b'["b", "2"]\n["half')
        linkcache.begin_read()
        self.assertEqual({"a": "1", "b": "2"}, linkcache._SKIPS)
        self.record(c="3")          # half a line of a process that was ended goes
        self.assertEqual([["a", "1"], ["b", "2"], ["c", "3"]], self.on_disk())

    def test_a_file_that_cannot_be_read_now_is_not_empty(self):
        self.record(a="1")
        real, linkcache.open = open, self.refused
        try:
            linkcache.begin_read()
            self.assertEqual({"a": "1"}, linkcache._SKIPS)
            linkcache._SKIPS_NEW["b"] = "2"
            linkcache.end_read()
        finally:
            del linkcache.open
        self.assertIs(real, open)
        self.assertEqual({"a": "1"}, self.as_another_process())

    @staticmethod
    def refused(*_, **__):
        raise PermissionError("in use")

    def test_the_file_is_written_anew_with_the_newest_when_it_holds_too_many(self):
        most, linkcache._MAX_SKIPS = linkcache._MAX_SKIPS, 10
        try:
            for i in range(13):
                self.record(**{"k%d" % i: str(i)})
        finally:
            linkcache._MAX_SKIPS = most
        self.assertEqual(["k%d" % i for i in range(3, 13)], [k for k, _ in self.on_disk()])
        self.record(z="1")          # and goes on from there
        self.assertEqual(11, len(self.as_another_process()))


if __name__ == "__main__":
    # not unittest.main(): the resident worker runs a script through exec, where `__main__` is the worker
    suite = unittest.TestLoader().loadTestsFromTestCase(LinkMemory)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
