# -*- coding: utf-8 -*-
"""The reader's caches of LINKED FILES - a typedef's .ctl, a subVI's connector pane - kept across
reads.

vi2aixml.py runs as __main__ in the server's resident worker, freshly for every read, so a cache
in its own globals was empty again on the next read: reading one DQMH library ten times read each
.ctl ten times. An imported module stays loaded for the worker's life (worker.py replaces a worker
after 300 calls), so the caches live here. Every key holds the file's path, size and write time
(vi2aixml._file_key) and the link-check mode, so a changed file is a new key and read again.

A FULL link check keeps its entries for ONE read only (drop_full_check_entries): path, size and
write time do not tell two files apart that were swapped with their time kept, and a full check
promises to read every linked file as it is now (issue #227).
"""

# (normcased path, mtime_ns, size, full check) -> vi2aixml._ctl_typedef's answer
TYPEDEFS = {}

# (normcased path, mtime_ns, size, full check) -> vi2aixml.callee_pane's answer
CALLEE_PANES = {}


def drop_full_check_entries():
    """Forget every entry a full link check made, before the next full check reads anew."""
    for cache in (TYPEDEFS, CALLEE_PANES):
        for key in [k for k in cache if k[-1]]:
            del cache[key]


# --- what an earlier read saw (issue #269) -------------------------------------------------------
# The date shortcut (vi2aixml.newer_than) skips a linked file written BEFORE the file holding its
# copy. A replacement with an OLDER write time slips through: Windows' CopyFile, `copy` and
# shutil.copy2 carry write, creation AND change time over (measured 2026-12-21), so no file time
# tells it. What does: the CONTENT. A skip is recorded per (holder, holder content, linked file)
# with the linked file's content; the next read of the same holder skips again only while that
# content is unchanged, and reads the file otherwise. Kept on disk, so a new process knows it too.
# A replacement made before the reader EVER saw the pair is still taken on the date alone: the
# full link check reads it.
import hashlib  # noqa: E402
import json  # noqa: E402
import os  # noqa: E402

_DIGESTS = {}        # per read: normcased path -> content digest, or None
_SKIPS = {}          # "holder|holder digest|linked" -> linked digest at the recorded skip
_SKIPS_NEW = {}      # this read's records, merged into the file at end_read
_MAX_SKIPS = 50000


def _memory_file():
    base = os.environ.get("LABVIEWMCP_CACHE_DIR") or os.path.join(os.path.expanduser("~"), ".labviewmcp", "cache")
    return os.path.join(base, "reader-link-skips.json")


def _load():
    try:
        with open(_memory_file(), encoding="utf-8") as f:
            data = json.load(f)
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def begin_read():
    """Forget the last read's digests and load what every read so far recorded."""
    _DIGESTS.clear()
    _SKIPS_NEW.clear()
    _SKIPS.clear()
    _SKIPS.update(_load())


def digest(path):
    """A file's content digest, once per read (a few ms for a VI)."""
    key = os.path.normcase(os.path.abspath(path))
    if key not in _DIGESTS:
        try:
            h = hashlib.sha256()
            with open(path, "rb") as f:
                for block in iter(lambda: f.read(1 << 20), b""):
                    h.update(block)
            _DIGESTS[key] = h.hexdigest()[:24]
        except OSError:
            _DIGESTS[key] = None
    return _DIGESTS[key]


def _pair(linked, holder):
    dh = digest(holder)
    if dh is None:
        return None
    return "%s|%s|%s" % (os.path.normcase(os.path.abspath(holder)), dh, os.path.normcase(os.path.abspath(linked)))


def changed_since_skip(linked, holder):
    """Whether `linked` was skipped by date for this very `holder` before and has other content
    now (True), was skipped with this content (False), or was never recorded (None)."""
    pair = _pair(linked, holder)
    if pair is None or pair not in _SKIPS:
        return None
    return _SKIPS[pair] != digest(linked)


def record_skip(linked, holder):
    """Remember that `linked`, with its content now, was taken as current for `holder`."""
    pair, d = _pair(linked, holder), digest(linked)
    if pair is not None and d is not None and _SKIPS.get(pair) is None:
        _SKIPS[pair] = _SKIPS_NEW[pair] = d


def end_read():
    """Merge this read's records into the file another read or process may have written since."""
    if not _SKIPS_NEW:
        return
    path = _memory_file()
    try:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        data = _load()
        data.update(_SKIPS_NEW)
        if len(data) > _MAX_SKIPS:
            data = dict(list(data.items())[-_MAX_SKIPS:])
        tmp = "%s.%d.tmp" % (path, os.getpid())
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(data, f)
        os.replace(tmp, path)
    except OSError:
        pass
    _SKIPS_NEW.clear()
