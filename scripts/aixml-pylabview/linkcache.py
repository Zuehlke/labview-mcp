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
#
# THE FILE is one line per record, only ever appended to under a lock. Until 2026-12-31 it was one JSON object, read,
# merged and replaced after every read: a read that could not open it beside another process's replace took it for
# EMPTY and wrote that back - six processes lost all of 8000 records - and a replace refused because somebody was
# reading left its copy behind (89 of them, 208 MB, on this station).
import hashlib  # noqa: E402
import json  # noqa: E402
import os  # noqa: E402
import time  # noqa: E402

_DIGESTS = {}        # per read: normcased path -> content digest, or None
_SKIPS = {}          # "holder|holder digest|linked" -> linked digest at the recorded skip
_SKIPS_NEW = {}      # this read's records, appended to the file at end_read
_READ = {"path": None, "id": None, "at": 0, "lines": 0}    # how much of which file _SKIPS holds
_MAX_SKIPS = 50000
_LOCK_AT = 0x7FFFFF00       # a byte far behind the end: Windows' locks keep others from READING what they cover


def _memory_file():
    base = os.environ.get("LABVIEWMCP_CACHE_DIR") or os.path.join(os.path.expanduser("~"), ".labviewmcp", "cache")
    return os.path.join(base, "reader-link-skips.jsonl")


def _lock(fd, on):
    """The lock on the open file, or its release; the system releases it too when the process ends."""
    if os.name == "nt":
        import msvcrt
        os.lseek(fd, _LOCK_AT, os.SEEK_SET)
        msvcrt.locking(fd, msvcrt.LK_NBLCK if on else msvcrt.LK_UNLCK, 1)
    else:
        import fcntl
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB if on else fcntl.LOCK_UN)


def _refresh(f):
    """What the open file holds beyond what is known already. Its first line names it: another name, or a shorter
    file, is one written anew. Only whole lines count - the last may be on its way."""
    path = os.path.normcase(os.path.abspath(f.name))
    f.seek(0)
    name = f.readline()
    if not name.endswith(b"\n"):
        name = b""
    size = os.fstat(f.fileno()).st_size
    if path != _READ["path"] or name != _READ["id"] or size < _READ["at"]:
        _SKIPS.clear()
        _READ.update(path=path, id=name, at=len(name), lines=0)
    f.seek(_READ["at"])
    data = f.read()
    data = data[:data.rfind(b"\n") + 1]
    _READ["at"] += len(data)
    for line in data.splitlines():
        _READ["lines"] += 1
        try:
            pair, linked = json.loads(line)
            _SKIPS[pair] = linked
        except (ValueError, TypeError):
            pass


def begin_read():
    """Forget the last read's digests and learn what other processes recorded since."""
    _DIGESTS.clear()
    _SKIPS_NEW.clear()
    path = _memory_file()
    try:
        with open(path, "rb") as f:
            _refresh(f)
    except FileNotFoundError:
        _SKIPS.clear()
        _READ.update(path=None, id=None, at=0, lines=0)
    except OSError:
        pass        # not readable now is not empty: what is known stays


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


def _line(pair, linked):
    return (json.dumps([pair, linked]) + "\n").encode("utf-8")


def end_read():
    """Append this read's records. One that cannot be written now is made again by a later read."""
    if not _SKIPS_NEW:
        return
    path = _memory_file()
    fresh = dict(_SKIPS_NEW)
    _SKIPS_NEW.clear()
    try:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with os.fdopen(os.open(path, os.O_RDWR | os.O_CREAT | getattr(os, "O_BINARY", 0)), "r+b", buffering=0) as raw:
            until = time.monotonic() + 2
            while True:
                try:
                    _lock(raw.fileno(), True)
                    break
                except OSError:
                    if time.monotonic() > until:
                        return
                    time.sleep(0.005)
            try:
                _append(raw, path, fresh)
            finally:
                _lock(raw.fileno(), False)
    except OSError:
        pass


def _append(raw, path, fresh):
    """The records behind the last whole line; the file written anew when it is new or holds too many."""
    with open(path, "rb") as f:
        _refresh(f)
    _SKIPS.update(fresh)
    if _READ["id"] and _READ["lines"] + len(fresh) <= _MAX_SKIPS * 6 // 5:
        out, at = b"".join(_line(*r) for r in fresh.items()), _READ["at"]
    else:
        # the newest that fit; a reader beside this meets the new first line and starts over
        _READ.update(id=b'{"links": "%s"}\n' % os.urandom(8).hex().encode(), lines=0)
        out, at = _READ["id"] + b"".join(_line(*r) for r in list(_SKIPS.items())[-_MAX_SKIPS:]), 0
    raw.truncate(at)        # and with it half a line of a process that was ended
    raw.seek(at)
    view = memoryview(out)
    while view:
        view = view[raw.write(view):]
    _READ["at"] = at + len(out)
    _READ["lines"] += len(fresh) if at else min(len(_SKIPS), _MAX_SKIPS)
