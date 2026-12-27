"""Which network paths a Python process of the server opens: the Python half of the server's
NetworkPaths.cs, with the same rules.

A class, a library or a VI can name `\\\\server\\share\\X.vi` where a neighbouring file belongs, and
os.path.join drops its base for such a component. Asking whether that file EXISTS already makes
Windows sign in to the server with the user's account (security audit, 2026-12-16). So a network
path that nobody allowed does not exist here, and opening it fails like a missing file.

Enforced on the functions every reader ends in - open, os.stat, os.path.exists, os.listdir, ... -
not at each join, so pylabview itself and a script written tomorrow are covered too.

Two ways in, both from the server:
  worker.py   install() once, allow(shares) per request, taken() for the answer
  a process   python netguard.py <script> <argv>, the shares in LABVIEWMCP_NETWORK_SHARES, what was
              not opened as `lvmcp-network-path-not-opened: <path>` lines at the end of stderr
A script started by hand has no list and is not guarded: the paths are its caller's own.
"""
import builtins
import functools
import io
import ntpath
import os
import shutil
import sys

VARIABLE = "LABVIEWMCP_NETWORK_SHARES"
MARKER = "lvmcp-network-path-not-opened: "

_allowed = None     # None: no list, nothing is guarded. Else `\\server\share` / `\\server`, lower case
_refused = []
_installed = False


class NetworkPathRefused(FileNotFoundError):
    """A FileNotFoundError, because every reader here already handles one."""


def share_of(path):
    """`\\\\server\\share` of a path that leaves this machine, else None. A device path that is no
    drive is answered as itself, so no list allows it. NetworkPaths.ShareOf, line by line."""
    if isinstance(path, int) or path is None:
        return None
    try:
        path = os.fsdecode(path)
    except TypeError:
        return None
    if len(path) < 3 or path[0] not in "\\/":
        return None
    p = path.replace("/", "\\")
    if p[:4] in ("\\\\?\\", "\\\\.\\", "\\??\\"):
        rest = p[4:]
        if rest[:4].upper() == "UNC\\":
            rest = rest[4:]
        elif len(rest) >= 2 and rest[0].isascii() and rest[0].isalpha() and rest[1] == ":":
            return None
        else:
            return "\\\\?\\" + rest
    elif p.startswith("\\\\"):
        rest = p[2:]
    else:
        return None
    return "\\\\" + "\\".join([x for x in rest.split("\\") if x][:2])


def allow(shares):
    """The shares of one request; None switches the guard off."""
    global _allowed
    _allowed = None if shares is None else {s.lower() for s in shares}
    del _refused[:]


def taken():
    """What was not opened since allow()."""
    return list(_refused)


def permitted(path):
    if _allowed is None or os.name != "nt":
        return True
    share = share_of(path)
    if share is None:
        return True
    key = share.lower()
    if not key.startswith("\\\\?\\"):
        if key in _allowed or "\\\\" + key[2:].split("\\")[0] in _allowed:
            return True
    elif "\\" not in key[4:]:
        return False            # a local device (`NUL`): not opened, not worth a line
    shown = os.fsdecode(path)[:300]
    if shown not in _refused:
        _refused.append(shown)
    return False


def _guarded(function, paths=1, otherwise=None):
    """`function` with its first `paths` arguments checked. A refused path answers `otherwise`, or
    raises where that is None."""
    @functools.wraps(function)
    def call(*args, **kwargs):
        for path in args[:paths]:
            if not permitted(path):
                if otherwise is not None:
                    return otherwise(path)
                raise NetworkPathRefused(2, "on another machine and not opened (netguard)", os.fsdecode(path))
        return function(*args, **kwargs)
    return call


def install():
    """Puts the guard in front of the file functions of this process. Once; allow() arms it."""
    global _installed
    if _installed or os.name != "nt":
        return
    _installed = True
    builtins.open = io.open = _guarded(io.open)
    for name in ("open", "stat", "lstat", "listdir", "scandir", "mkdir", "rmdir", "remove", "unlink",
                 "chmod", "utime", "access", "startfile", "readlink"):
        original = getattr(os, name, None)
        if original is None:
            continue
        guarded = _guarded(original)
        setattr(os, name, guarded)
        # shutil and pathlib ask these sets which functions take follow_symlinks or dir_fd
        for support in (os.supports_follow_symlinks, os.supports_dir_fd, os.supports_fd):
            if original in support:
                support.add(guarded)
    for name in ("rename", "replace", "link", "symlink"):
        setattr(os, name, _guarded(getattr(os, name), 2))
    # these ask Windows themselves instead of going through os.stat
    for name in ("exists", "lexists", "isfile", "isdir", "islink", "isjunction", "ismount", "isdevdrive"):
        if hasattr(ntpath, name):
            setattr(ntpath, name, _guarded(getattr(ntpath, name), otherwise=lambda path: False))
    ntpath.realpath = _guarded(ntpath.realpath, otherwise=ntpath.abspath)
    # CopyFile2 and CreateFile under shutil do not come back through open()
    for name in ("copyfile", "copy", "copy2", "copytree", "move"):
        setattr(shutil, name, _guarded(getattr(shutil, name), 2))


def main(argv):
    """`python <script> <argv>` with the guard in front of it."""
    script = argv[0]
    here = os.path.dirname(os.path.abspath(__file__))
    directory = os.path.dirname(os.path.abspath(script))
    listed = os.environ.get(VARIABLE)
    sys.modules["netguard"] = sys.modules["__main__"]     # an importer shares this state
    install()
    allow(None if listed is None else [s for s in listed.split("|") if s])
    # the folder python put there is this file's; the script's own belongs in its place
    sys.path[:] = [p for p in sys.path if ntpath.normcase(p) != ntpath.normcase(here)]
    sys.path.insert(0, directory)
    sys.argv = list(argv)
    # the server reads these pipes as UTF-8; Python writes a pipe in the ANSI code page, and the
    # server then showed `Heizl\u00fcfter` as `Heizl\u00b8fter` (2026-12-25)
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(encoding="utf-8")
    try:
        with open(script, "rb") as f:
            code = compile(f.read(), script, "exec")
        exec(code, {"__name__": "__main__", "__file__": script, "__builtins__": builtins})
    finally:
        # flushed first, so the lines stay together at the end
        sys.stdout.flush()
        for path in taken():
            print(MARKER + path, file=sys.stderr)


if __name__ == "__main__":
    main(sys.argv[1:])
