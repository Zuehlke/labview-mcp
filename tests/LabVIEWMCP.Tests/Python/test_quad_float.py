# -*- coding: utf-8 -*-
"""LVmisc.frexpQuadFloat with the patches quad-frexp-large and -small (2026-12-23): the bytes the
UNPATCHED pylabview wrote for ten extended values, and the time - unpatched, the largest value alone took
seconds. That the last bit of some values is lost (7ffe...ff -> ...fe) is upstream's, kept as it is.

    python test_quad_float.py <repo root>
"""
import io
import os
import sys
import time

REPO = sys.argv[1]
sys.path.insert(0, os.path.join(REPO, "tools", "pylabview", "runtime", "app"))
import pylabview.LVmisc as M  # noqa: E402

PINS = [
    ("7ffeffffffffffffffffffffffffffff", "7ffefffffffffffffffffffffffffffe"),
    ("fffeffffffffffffffffffffffffffff", "fffefffffffffffffffffffffffffffe"),
    ("3fff0000000000000000000000000000", "3fff0000000000000000000000000000"),
    ("c000c000000000000000000000000000", "c000c000000000000000000000000000"),
    ("3ffeffffffffffffffffffffffffffff", "3ffeffffffffffffffffffffffffffff"),
    ("00010000000000000000000000000000", "00010000000000000000000000000000"),
    ("80010000000000000000000000000005", "80010000000000000000000000000004"),
    ("00000000000000000000000000000000", "00000000000000000000000000000000"),
    ("00000000000000000000000000000001", "00000000000000000000000000000000"),
    ("4268123456789abcdef0123456789abc", "4268123456789abcdef0123456789abb"),
]
start = time.perf_counter()
for _ in range(10):
    for given, expected in PINS:
        got = M.prepareQuadFloat(M.readQuadFloat(io.BytesIO(bytes.fromhex(given)))).hex()
        if got != expected:
            sys.exit("%s: %s instead of %s" % (given, got, expected))
took = time.perf_counter() - start
if took > 5:
    sys.exit("%d values took %.1f s: is the bundle unpatched?" % (10 * len(PINS), took))
print("OK %.2f s" % took)
