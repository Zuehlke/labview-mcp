# -*- coding: utf-8 -*-
"""Shared helpers for reading and writing pylabview bundles without LabVIEW.

A pylabview bundle is a MAIN xml (the RSRC catalogue, VCTP type table among it), a front-panel
heap FPHb.xml, a block-diagram heap BDHb.xml and a handful of binary sidecars. Heap objects
point at types with <typeDesc>TypeID(n)</typeDesc>, where n is a HEAP type id:

    heap TypeID n  --DTHP IndexShift-->  consolidated index  --VCTP TopLevel-->  flat TypeDesc

and a flat TypeDesc points at its children by FLAT id. `TypeTree` resolves all of that into one
self-contained element so a part can travel between VIs; `TypeTable` does the reverse when a VI
is composed.
"""
import base64
import copy
import struct
import os
import re
import subprocess
import sys
import zlib
import xml.etree.ElementTree as ET

# scripts\aixml-pylabview since 2026-10-12 (experiments\aixml-without-grpc before), so REPO is the
# source checkout - or, shipped, the folder holding the exe, scripts\, docs\ and pylabview\
HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(HERE, "..", ".."))
PARTS_VARIABLE = "LABVIEWMCP_AIXML_PARTS"


def _pylabview_cmd():
    """The launcher of the bundle this interpreter belongs to - the server runs the composer with
    the bundled python.exe - else the shipped layout's pylabview\\ or a checkout's runtime."""
    for d in (os.path.dirname(sys.executable), os.path.join(REPO, "pylabview"),
              os.path.join(REPO, "tools", "pylabview", "runtime")):
        if os.path.exists(os.path.join(d, "pylabview.cmd")):
            return os.path.join(d, "pylabview.cmd")
    return os.path.join(REPO, "tools", "pylabview", "runtime", "pylabview.cmd")


PYLABVIEW_CMD = _pylabview_cmd()


_LABVIEW_ROOT = re.compile(r"[A-Za-z]:[\\/](?:[^\\/]*[\\/])*?National Instruments[\\/]LabVIEW [^\\/]+[\\/]")
_ABSOLUTE_FILE = re.compile(r"[A-Za-z]:[\\/](?:[^\\/\"<>]*[\\/])*?([^\\/\"<>]+?\.(?:vim?|vit|ctl|xml|llb|lvclass|lvlib))\b",
                            re.IGNORECASE)


def portable_source(text):
    """A part's PROVENANCE as it ships: the LabVIEW installation as `<labview>\\`, any other
    absolute path cut to its file name - a donor in %TEMP% or a scratch folder is nobody else's
    path, and the parts are published with the code since 2026-10-12. Only provenance goes
    through this; a path that is DATA in a part is never touched."""
    text = _LABVIEW_ROOT.sub(lambda m: "<labview>\\", text)
    return _ABSOLUTE_FILE.sub(lambda m: m.group(1), text)


def own_parts():
    """The folder of the composer's OWN tables - hotpoints, event codes, property and refnum
    names, learned from what LabVIEW does - as opposed to the donor parts `--parts` names, which
    may be harvested elsewhere and carry none of them. They ship beside the code, in parts\\, since
    2026-10-12 (the user's decision: the release carries everything the backend needs)."""
    for d in (os.path.join(HERE, "parts"), os.environ.get(PARTS_VARIABLE, "")):
        if d and os.path.isdir(d):
            return d
    return os.path.join(HERE, "parts")

TYPEID_RE = re.compile(r"TypeID\((\d+)\)")

# The five bytes Windows-1252 leaves undefined; Windows maps each to the C1 control of the same
# number, and so does NI's AIXML export.
_CP1252_HOLES = {0x81, 0x8D, 0x8F, 0x90, 0x9D}


def value_text(b):
    """A string VALUE's bytes - a constant, a default, a case item - as NI's export writes them:
    Windows-1252, the five undefined bytes as U+0081 ... U+009D. Measured 2026-10-15 over the cached
    NI exports: 0xD1 is `Ñ` and 0xFF `ÿ` there (MacRoman, which this code used until then, gives
    `—` and `ˇ`), cp1252's own characters (`€`, `—`, ...) occur, and so do U+0081/8D/8F/90/9D.
    It is the station's code page as LabVIEW stores strings; this station's is 1252."""
    try:
        return b.decode("cp1252")
    except UnicodeDecodeError:
        return "".join(chr(x) if x in _CP1252_HOLES else bytes([x]).decode("cp1252") for x in b)


def flattened_bytes(text):
    """A `Type="Bin"` class or library property (NI.LVClass.ParentClassLinkInfo, NI.Lib.Icon) as
    the bytes it stands for: LabVIEW's 6-bit encoding, one character per 6 bits, offset 0x21, most
    significant bits first - LvClass.Decode in the server. Text already XML-unescaped; whitespace
    skipped."""
    out, bits, held = bytearray(), 0, 0
    for ch in text or "":
        if ch.isspace():
            continue
        bits = ((bits << 6) | ((ord(ch) - 0x21) & 0x3F)) & 0xFFFF
        held += 6
        if held >= 8:
            held -= 8
            out.append((bits >> held) & 0xFF)
    return bytes(out)


PATH_KINDS = {b"abs ": 0, b"rel ": 1, b"!pth": 2, b"unc ": 3}


def find_path(data, start=0):
    """Where the next flattened path starts, -1 for none. LabVIEW writes one as PTH0 (a uint16 kind
    and count, components with a one-byte length, Windows-1252) and, where a component is not ASCII,
    as PTH2 (a four-letter kind, a two-byte length each, UTF-8; measured on 2026, 2026-12-24)."""
    return min((p for p in (data.find(t, start) for t in (b"PTH0", b"PTH1", b"PTH2")) if p >= 0), default=-1)


def path_parts(b):
    """A flattened path, either form -> (kind, [components]) with PTH0's kinds; None if it is none."""
    if len(b) < 12 or b[:4] not in (b"PTH0", b"PTH1", b"PTH2"):
        return None
    end = min(len(b), 8 + int.from_bytes(b[4:8], "big"))
    i, comps = 12, []
    if b[:4] == b"PTH0":
        kind, count = struct.unpack(">HH", b[8:12])
        for _ in range(count):
            if i >= end:
                return None
            comps.append(value_text(b[i + 1:i + 1 + b[i]]))
            i += 1 + b[i]
        return kind, comps
    while i + 2 <= end:
        n = int.from_bytes(b[i:i + 2], "big")
        raw = b[i + 2:i + 2 + n]
        try:
            comps.append(raw.decode("utf-8") if b[:4] == b"PTH2" else value_text(raw))
        except UnicodeDecodeError:
            comps.append(value_text(raw))
        i += 2 + n
    return PATH_KINDS.get(b[8:12], 2), comps


def parent_link_info(text):
    """NI.LVClass.ParentClassLinkInfo -> (parent class NAME, flattened PTH0 path bytes or None),
    or (None, None). A class file written before the plain-text Parent item (LabVIEW 2019 and
    older, issue #177) carries its ONE parent only here: the record spells the qualified name,
    owning library first, so the parent is the LAST .lvclass name (LvClass.Ancestors); a PTH0
    path to its file follows - `<vilib>` first for an absolute one, "" per level up for one
    relative to the class file (measured on LabVIEW 2026's Pane Relief Main UI.lvclass and MGI's
    Special Monitor.lvclass)."""
    data = flattened_bytes(text)
    names = re.findall(rb"[\w \-.()\x80-\xff]{2,}\.lvclass", data)
    if not names:
        return None, None
    p = find_path(data)
    path = None
    if p >= 0 and p + 8 <= len(data):
        path = data[p:p + 8 + int.from_bytes(data[p + 4:p + 8], "big")]
    return value_text(names[-1]), path


def value_bytes(s):
    """The inverse of value_text, for the composer."""
    try:
        return s.encode("cp1252")
    except UnicodeEncodeError:
        return b"".join(bytes([ord(c)]) if ord(c) in _CP1252_HOLES else c.encode("cp1252") for c in s)


def lv_text(s):
    """Authored TEXT as pylabview has to be handed it so that LabVIEW on Windows shows `s`.
    pylabview encodes heap text as MacRoman (the skeleton's Encoding), LabVIEW reads the bytes in
    the station's code page, 1252 - so `s` goes to CP1252 bytes first and those bytes are handed
    over as the MacRoman characters that encode to them. Until 2026-11-19 the text went in as it
    was: a ring item `0503 0000h – Toggle bit` showed as `0503 0000h Ð Toggle bit` (the en dash is
    MacRoman 0xD0, CP1252 `Ð`), `Größe 5 °C` as `Grš§e 5 ¡C` - measured by NI's own export of a
    composed ring, a user's report. The reader undoes the same mapping (vi2aixml.heap_text). A
    character CP1252 lacks keeps its compatibility form (NFKD), else becomes `?`. Only for text
    from the document: a donor part's quoted string is already in this form (and may be binary)."""
    if not s:
        return s
    try:
        return value_bytes(s).decode("mac_roman")
    except UnicodeEncodeError:
        pass
    import unicodedata
    out = []
    for ch in s:
        alt = ch
        for cand in (ch, {"−": "-"}.get(ch) or unicodedata.normalize("NFKD", ch), "?"):
            try:
                value_bytes(cand)
                alt = cand
                break
            except UnicodeEncodeError:
                continue
        out.append(alt)
    return value_bytes("".join(out)).decode("mac_roman")


def pylv_to_text(s):
    """The inverse of lv_text: text pylabview rendered as MacRoman, read as the CP1252 LabVIEW on
    Windows wrote. A string MacRoman cannot hold is returned as it is."""
    if not s:
        return s
    try:
        return value_text(s.encode("mac_roman"))
    except UnicodeEncodeError:
        return s


def heap_string(t):
    """A heap string's text as LabVIEW wrote it: unquoted, a byte pylabview could not print
    (`&#xNN;`, a control character) decoded, in CP1252. "" for none ([NULL]). STRICT: pylabview
    decodes control characters only, so a `&#x22;` is seven characters in the file and on the panel."""
    if t in (None, "[NULL]"):
        return ""
    if len(t) > 1 and t.startswith('"') and t.endswith('"'):
        t = t[1:-1]
    return pylv_to_text(re.sub(r"&#x([01][0-9A-Fa-f]);", lambda m: chr(int(m.group(1), 16)), t))


def help_object(ddo):
    """The object that carries a control's description and tip strip: the control's record, or for
    a typedef instance (class typeDef) the BODY inside the holder - the part that is neither its
    label nor its annex. Where VI Server's write put both, measured 2026-12-24."""
    if ddo.get("class") == "typeDef":
        parts = ddo.find("partsList")
        for p in (parts if parts is not None else []):
            if p.get("class") not in (None, "label", "annex"):
                return p
    return ddo


def read_help(ddo):
    """(description, tip strip) of a control's record, "" for none."""
    def texts(obj):
        items = obj.findall("description/strings/SL__arrayElement") if obj is not None else []
        return [heap_string(i.text) for i in items[:2]] + [""] * (2 - len(items[:2]))
    own, body = texts(ddo), texts(help_object(ddo))
    return own[0] or body[0], own[1] or body[1]


def set_help(ddo, description, tip, new_uid):
    """Write a control's DESCRIPTION and TIP STRIP; None leaves one as it is, "" clears it.
    They are ONE cLStrObj, `<description>`, before the record's typeDesc: its strings are the
    description and, second, the tip strip. As LabVIEW 2026 saved them after a VI Server write
    (2026-12-24, eight controls of the ATM's main VI and a probe): an absent description beside a
    tip strip is [NULL], and with no tip strip the list has one string. A quote goes in RAW, as in
    a label: written as `&#x22;`, as descriptions were until that day, LabVIEW showed those seven
    characters. `new_uid` gives the uid of
    an object that has to be made."""
    old = read_help(ddo)
    description = old[0] if description is None else description
    tip = old[1] if tip is None else tip
    obj = help_object(ddo)
    if obj is not ddo:
        for d in ddo.findall("description"):      # the holder's own would hide the body's
            ddo.remove(d)
    d = obj.find("description")
    if d is None:
        if not description and not tip:
            return
        d = ET.Element("description", {"class": "cLStrObj", "uid": str(new_uid())})
        td = obj.find("typeDesc")
        obj.insert(list(obj).index(td) if td is not None else len(obj), d)
    for c in list(d):
        d.remove(c)
    texts = [description, tip] if tip else [description]
    strings = ET.SubElement(d, "strings", {"elements": str(len(texts))})
    for t in texts:
        ET.SubElement(strings, "SL__arrayElement").text = (
            '"%s"' % lv_text(t) if t else "[NULL]")


def _pylabview_argv():
    """How to start pylabview. The bundle's own python.exe on readRSRC.py, exactly what
    pylabview.cmd runs - NOT through `cmd /c`: cmd.exe re-parses the command line, so a path
    holding `&` (`Controls\\Path&Icon.ctl` in the LabVIEW Icon Editor, 2026-10-15) was split
    there into two commands. Only a layout without that pair falls back to the launcher."""
    here = os.path.dirname(PYLABVIEW_CMD)
    python = os.path.join(here, "python.exe")
    script = os.path.join(here, "app", "pylabview", "readRSRC.py")
    if os.name != "nt":
        # macOS and Linux cannot run the bundle's python.exe (a checkout still carries it) and
        # have no cmd: readRSRC.py runs in the interpreter running the composer (measured on
        # LabVIEW 2026 Q3 for macOS, 2026-11-29).
        return [sys.executable, script]
    if os.path.exists(python) and os.path.exists(script):
        # a guarded process starts a guarded one; the script stays last (worker.py reads it there)
        guard = os.path.join(HERE, "netguard.py")
        if os.environ.get("LABVIEWMCP_NETWORK_SHARES") is not None and os.path.exists(guard):
            return [python, guard, script]
        return [python, script]
    return ["cmd", "/c", PYLABVIEW_CMD]


def _pylabview_env():
    """The environment pylabview starts in. On Windows the bundle's python314._pth puts `app` on
    the module path; another interpreter does not read that file, so PYTHONPATH names it."""
    if os.name == "nt":
        return None
    env = dict(os.environ)
    app = os.path.join(os.path.dirname(PYLABVIEW_CMD), "app")
    env["PYTHONPATH"] = os.pathsep.join(x for x in (app, env.get("PYTHONPATH")) if x)
    return env


def _kill_tree(p):
    """End pylabview and what it started. taskkill takes the whole tree on Windows; elsewhere
    pylabview is started without a shell, so the process itself is all there is."""
    if os.name == "nt":
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(p.pid)], capture_output=True)
    else:
        p.kill()


def run_pylabview(args, timeout=120):
    # subprocess.run's own timeout kills only cmd.exe: the python grandchild keeps the pipes open
    # and the second communicate() then waits for ever - a coverage run hung 7 minutes on one
    # vi.lib VI that way (2026-10-10). Kill the whole tree instead.
    p = subprocess.Popen(_pylabview_argv() + args, stdin=subprocess.DEVNULL,
                         stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                         env=_pylabview_env())
    try:
        out, err = p.communicate(timeout=timeout)
    except subprocess.TimeoutExpired:
        _kill_tree(p)
        out, err = p.communicate()
        raise RuntimeError("pylabview timed out after %d s: %s" % (timeout, " ".join(args)))
    return p.returncode, out + err


def _failure_text(out, limit):
    """pylabview's output for an error message: its own SyntaxWarnings dropped (LVheap.py:1757
    filled the whole tail of 6 of 11 failures in the vi.lib sweep, 2026-11-08, hiding the cause)
    and the LAST `Error:` line put first, so a truncated message still names it."""
    lines = out.splitlines()
    keep, skip = [], False
    for ln in lines:
        if "SyntaxWarning" in ln:
            skip = True          # the warning and the source line it quotes after it
            continue
        if skip and ln.startswith((" ", "\t")):
            continue
        skip = False
        keep.append(ln)
    errs = [ln for ln in keep if ln.startswith("Error:") or re.match(r"\w+Error: ", ln)]
    text = "\n".join(keep)[-limit:]
    return (errs[-1] + " | " + text) if errs else text


def extract(vi_path, out_dir, timeout=120):
    """VI -> bundle. Returns the main xml path."""
    os.makedirs(out_dir, exist_ok=True)
    base = os.path.splitext(os.path.basename(vi_path))[0]
    main = os.path.join(out_dir, base + ".xml")
    code, out = run_pylabview(["-x", "-i", vi_path, "-m", main], timeout=timeout)
    if code != 0 or not os.path.exists(main):
        raise RuntimeError("extract failed for %s: %s" % (vi_path, _failure_text(out, 2000)))
    return main


def rebuild(main_xml, vi_path, timeout=120):
    """`timeout`: the caller's budget - a fixed 120 s failed a large cluster VI whose call had
    180 s to spend (a field report of 2026-11-28); the composer passes --rebuild-timeout."""
    code, out = run_pylabview(["-c", "-m", main_xml, "-i", vi_path], timeout=timeout)
    if code != 0 or not os.path.exists(vi_path):
        raise RuntimeError("rebuild failed: %s" % _failure_text(out, 3000))
    return out


class Bundle:
    """Read-only view of an extracted bundle: main tree, both heaps, the type chain. NEVER save
    `main` back: its types are rewritten for reading (numbered refnums and sets/maps inline,
    labels decoded), which pylabview cannot write - a file route that saved it produced VIs
    LabVIEW refused to load (2026-12-10). Edit a fresh ET.parse of the main XML instead, or
    write the type table anew through TypeTable.vctp_section as pylv-set-representation does."""

    def __init__(self, main_xml, collections=True):
        self.main_xml = main_xml
        self.dir = os.path.dirname(main_xml)
        self.main = ET.parse(main_xml).getroot()
        self.fp = self._heap("FPHb")
        self.bd = self._heap("BDHb")
        vctp = self.main.find("VCTP/Section")
        if vctp is None:            # LabVIEW 8.2 (JKI's VI Tester examples): an unexplained TypeError until 2026-12-28
            v = self.main.find("vers/Section/Version")
            raise RuntimeError("this file was saved by LabVIEW %s, which kept its types in another form; open it in the "
                               "current LabVIEW, save it, and read it again" % (v.get("Info") if v is not None else "(unknown version)"))
        self.flat = [td for td in vctp if td.tag == "TypeDesc"]
        for td in self.flat:
            # labels and enum items as LabVIEW wrote them (CP1252), not as pylabview rendered the
            # bytes (MacRoman) - the inverse of lv_text, which vctp_section applies when a type
            # goes back out. Before the collections, which decode their raw label themselves.
            for e in td.iter():
                if e.get("Label"):
                    e.set("Label", pylv_to_text(e.get("Label")))
                if e.tag == "EnumLabel" and e.text:
                    e.text = pylv_to_text(e.text)
        if collections:
            # the reader's view AND the composer's since issue #140: TypeTable writes a Map or Set
            # back as its raw descriptor with the ids of the VI being composed. Until then the
            # composer copied a callee's map as it stood - a sidecar File of the CALLEE's bundle -
            # and the rebuild died with FileNotFoundError on <callee>_VCTP_td*.bin
            self._collections()
            self._numbered_refnums()
        for td in self.flat:
            # a type still RAW names the file it came from, so a composer that cannot carry it
            # into another VI says WHICH callee (issue #140)
            if td.get("Format") == "bin" and td.get("File"):
                td.set("_origin", os.path.basename(main_xml)[:-4] + ".vi")
        self.toplevel = {int(t.get("Index")): int(t.get("FlatTypeID"))
                         for t in vctp.find("TopLevel")}
        dthp = self.main.find("DTHP/Section/TypeDescSlice")
        self.index_shift = int(dthp.get("IndexShift")) if dthp is not None else 0

    def _collections(self):
        """SET and MAP types (0x73, 0x74), which pylabview keeps raw (patch ref-family-non-refnum-raw):
        their bytes are the element's index into this flat list - a map a count and then the key's
        and the value's - and a Pascal label. Rewritten here as Type="Set"/"Map" with TypeID
        children, so tree() inlines them like any other container; measured on NI's Set and Map
        Collection examples, whose export writes set{string} and map{string.word,uint64.count}
        where the reader said ?115 and ?116 (2026-11-06)."""
        # NESTED ones too: a typedef that IS a map holds it inline, Nested="True" (issue #293)
        for td in [e for t in self.flat for e in t.iter("TypeDesc")]:
            kind = {"115": "Set", "116": "Map"}.get(td.get("Type"))
            if kind is None or not td.get("File"):
                continue
            try:
                b = open(os.path.join(self.dir, td.get("File")), "rb").read()
            except OSError:
                continue
            if kind == "Set" and len(b) >= 2:
                idx, pos = [int.from_bytes(b[0:2], "big")], 2
            elif kind == "Map" and len(b) >= 6:
                idx, pos = [int.from_bytes(b[2:4], "big"), int.from_bytes(b[4:6], "big")], 6
            else:
                continue
            if any(i >= len(self.flat) for i in idx):
                continue
            td.set("Type", kind)
            td.set("Format", "inline")
            if td.get("HasLabel") == "1" and pos < len(b):
                n = b[pos]
                td.set("Label", b[pos + 1:pos + 1 + n].decode("cp1252", "replace"))
            for i in idx:
                ET.SubElement(td, "TypeDesc", {"TypeID": str(i)})

    def _numbered_refnums(self):
        """A BARE refnum of a kind pylabview's REFNUM_TYPE does not know (past 34, TDMSFile - the
        TLS configuration is 36), which pylabview keeps raw: the RefType u16 and nothing but the
        Pascal label after it. Rewritten inline as Type="Refnum" RefType="<number>", the form
        TypeTable._numbered_refnum_form writes back out. A raw refnum with anything else in its
        body stays raw - its fields are not known."""
        for td in self.flat:
            if td.get("Type") != "Refnum" or td.get("Format") != "bin" or not td.get("File"):
                continue
            try:
                b = open(os.path.join(self.dir, td.get("File")), "rb").read()
            except OSError:
                continue
            if len(b) < 2:
                continue
            label = None
            if td.get("HasLabel") == "1":
                if len(b) < 3 or len(b) - (3 + b[2]) not in (0, 1):
                    continue
                label = b[3:3 + b[2]].decode("cp1252", "replace")
            elif len(b) != 2:
                continue
            for k in ("Format", "File", "HasLabel"):
                td.attrib.pop(k, None)
            td.set("RefType", str(int.from_bytes(b[0:2], "big")))
            td.set("Format", "inline")
            if label is not None:
                td.set("Label", label)

    def _heap(self, block):
        sec = self.main.find(block + "/Section")
        if sec is None or sec.get("File") is None:
            return None
        return ET.parse(os.path.join(self.dir, sec.get("File"))).getroot()

    def flat_of_heap(self, heap_tid):
        return self.toplevel[self.index_shift + heap_tid - 1]

    def flat_of_consolidated(self, cons):
        return self.toplevel[cons]

    # The READER's hook for linked typedefs: a callable taking a flat TypeDef element and returning
    # the TypeDef as its .ctl on disk holds it now (fully inlined), or None to keep the copy this
    # file embeds. None here - the composer copies a callee's types as they stand.
    typedef_resolver = None

    def tree(self, flat_id, snapshot=False):
        """A flat TypeDesc with every child reference inlined, recursively. A reference past
        the end of the list (NI's Set Collection - Word Counting.vi: a set type) comes back as
        an Unknown type, which the reader reports, instead of ending the whole read.

        A linked TYPEDEF comes back as its .ctl defines it when a typedef_resolver is set, unless
        `snapshot`: then as this file embeds it - the type its saved DATA is flattened against."""
        if not 0 <= flat_id < len(self.flat):
            return ET.Element("TypeDesc", {"Type": "Unknown", "Format": "inline", "ref.TypeID": str(flat_id)})
        return self._inline(self.flat[flat_id], snapshot)

    def _inline(self, src, snapshot=False):
        if not snapshot and self.typedef_resolver is not None and src.get("Type") == "TypeDef":
            disk = self.typedef_resolver(src, self._inline(src, True))
            if disk is not None:
                return disk
        out = ET.Element("TypeDesc", {k: v for k, v in src.attrib.items()})
        for child in src:
            if child.tag != "TypeDesc":
                out.append(copy.deepcopy(child))
                continue
            if child.get("TypeID") is not None:
                sub = self.tree(int(child.get("TypeID")), snapshot)
                for k, v in child.attrib.items():
                    if k != "TypeID":
                        sub.set("ref." + k, v)
                # the REFERENCE's own content - a connector-pane slot's <ThrallSources>, which a
                # class method's `obj out` carries beside HasThrall on its Function - belongs to
                # the slot, not to the type it names: kept as ref.<tag> and written back onto the
                # slot by TypeTable._flat_form. Dropped, a composed caller's Function said
                # HasThrall="13" with no sources, and LabVIEW warned "How could we have read more
                # bytes than the size of the thrall map?" (a class property node, 2026-11-24)
                for c in child:
                    if "ref." + c.tag in REF_CONTENT:
                        sub.set("ref." + c.tag, c.text or "")
                out.append(sub)
            else:
                # An INLINE child - a typedef's wrapped type, Nested="True" - has TypeID children
                # of its own, and they index THIS file's flat list too. Copied as they stood, a
                # harvested LVPositionTypeDef.ctl carried its donor's ids for Left and Top into
                # the composed VI, where 2 and 3 were two strings, and the VI loaded broken
                # (2026-10-10, lvbd_graft_paste.xml; 72 of 1167 parts were affected).
                out.append(self._inline(child, snapshot))
        return out

    def heap_type_tree(self, heap_tid, snapshot=False):
        return self.tree(self.flat_of_heap(heap_tid), snapshot)


class RawTypeError(Exception):
    """A type the composer cannot write into a VI's type table; aixml2vi reports it as UNSUPPORTED."""


# a type REFERENCE's own child elements, carried on the inlined type as ref.<tag> (Bundle._inline)
REF_CONTENT = ("ref.ThrallSources",)

# Map and Set, as lvheap.Bundle(collections=True) names them, -> the raw type code VCTP holds
COLLECTION_CODES = {"Map": "116", "Set": "115"}


class TypeTable:
    """Builds VCTP for a composed VI: flat types deduplicated, one TopLevel index per use."""

    # Flat 0 is Void; the two connector-pane Function types are allocated by the composer.
    def __init__(self):
        self.flat = []          # list of ET elements in VCTP form (children as TypeID refs)
        self.canon = {}         # canonical string -> flat id
        self.toplevel = []      # list of flat ids; index i -> consolidated i+1
        self.add_flat(ET.Element("TypeDesc", {"Type": "Void", "Format": "inline"}))

    def add_flat(self, el):
        key = ET.tostring(el, encoding="unicode")
        if key in self.canon:
            return self.canon[key]
        self.flat.append(el)
        self.canon[key] = len(self.flat) - 1
        return len(self.flat) - 1

    def register(self, tree):
        """Inlined type tree -> flat id."""
        return self.add_flat(self._flat_form(tree))

    def _flat_form(self, tree):
        if tree.get("Type") in COLLECTION_CODES:
            return self._collection_form(tree)
        if tree.get("Type") == "Refnum" and (tree.get("RefType") or "").isdigit() \
                and not any(c.tag == "TypeDesc" for c in tree):
            return self._numbered_refnum_form(tree)
        if tree.get("Format") == "bin" and tree.get("File"):
            # a type pylabview keeps RAW, copied from a callee's bundle: its bytes name flat ids of
            # THAT file and its sidecar is not in this one - written as it stood, the rebuild died
            # with FileNotFoundError on <callee>_VCTP_td*.bin (issue #140)
            raise RawTypeError("type %s%s%s is stored raw by pylabview and cannot be carried into another VI"
                               % (tree.get("Type"), " %r" % tree.get("Label") if tree.get("Label") else "",
                                  " (from %s)" % tree.get("_origin") if tree.get("_origin") else ""))
        el = ET.Element("TypeDesc", {k: v for k, v in tree.attrib.items()
                                     if not k.startswith("ref.")})
        if "Format" not in el.attrib:
            el.set("Format", "inline")
        for child in tree:
            if child.tag == "TypeDesc" and child.get("Type") is not None and child.get("Nested") != "True":
                fid = self.register(child)
                ref = ET.Element("TypeDesc", {"TypeID": str(fid)})
                for k, v in child.attrib.items():
                    if k in REF_CONTENT:
                        ET.SubElement(ref, k[4:]).text = v
                    elif k.startswith("ref."):
                        ref.set(k[4:], v)
                el.append(ref)
            elif child.tag == "TypeDesc" and child.get("Nested") == "True":
                # A typedef's wrapped type is written INLINE, never as a reference - pylabview's
                # TypeDef reader requires a Type on it and refuses a TypeID - but ITS children are
                # references into this VI's list like any other, so they are registered here.
                el.append(self._flat_form(child))
            else:
                el.append(copy.deepcopy(child))
        return el

    def _collection_form(self, tree):
        """A MAP or SET as VCTP holds it: pylabview cannot parse 0x74/0x73, so the descriptor is a
        raw sidecar - a map u16 2, then the key's and the value's FLAT ids, a set the element's -
        and, when labelled, a Pascal label padded to an even length. Measured on NI's Map and Set
        Collection examples (Word Counting: 0002 0004 0005 + "Map of word to occurrence count:" + 00).
        The bytes stay on the element as `_raw` until vctp_section writes them out."""
        kids = [c for c in tree if c.tag == "TypeDesc"]
        want = 2 if tree.get("Type") == "Map" else 1
        if len(kids) != want:
            raise RawTypeError("a %s type needs %d element type(s), found %d" % (tree.get("Type"), want, len(kids)))
        ids = [self.register(k) for k in kids]
        raw = (struct.pack(">H", 2) if want == 2 else b"") + b"".join(struct.pack(">H", i) for i in ids)
        el = ET.Element("TypeDesc", {"Type": COLLECTION_CODES[tree.get("Type")], "Format": "bin"})
        label = tree.get("Label")
        if label:
            b = label.encode("cp1252", "replace")[:255]
            raw += bytes([len(b)]) + b
            if len(raw) % 2:
                raw += b"\0"
            el.set("HasLabel", "1")
        el.set("_raw", raw.hex())
        if tree.get("Nested") == "True":        # a typedef's wrapped type (issue #293)
            el.set("Nested", "True")
        return el

    def _numbered_refnum_form(self, tree):
        """A BARE refnum of a kind pylabview's REFNUM_TYPE does not know (it ends at 34, TDMSFile):
        pylabview keeps one it READS raw, and written inline it came out as a descriptor LabVIEW
        refused - `ConstructEltTD(): type code 108 is invalid`, the VI not loaded (a TLS
        configuration, 2026-12-10). Raw as LabVIEW writes it: the RefType u16, then the Pascal
        label padded to an even length - Connect to TLS Server.vi's three TLS configuration
        types read `00 24` + label, nothing between."""
        raw = struct.pack(">H", int(tree.get("RefType")))
        el = ET.Element("TypeDesc", {"Type": "Refnum", "Format": "bin"})
        label = tree.get("Label")
        if label:
            b = label.encode("cp1252", "replace")[:255]
            raw += bytes([len(b)]) + b
            if len(raw) % 2:
                raw += b"\0"
            el.set("HasLabel", "1")
        el.set("_raw", raw.hex())
        return el

    def use(self, flat_id):
        """A new consolidated index pointing at flat_id; returns the consolidated index."""
        self.toplevel.append(flat_id)
        return len(self.toplevel)

    def vctp_section(self, out_dir=None, base=None):
        """VCTP's section. A raw type (a map or set) is written as its sidecar <base>_VCTP_tdNNNN.bin
        into `out_dir`, which a VI with one requires."""
        sec = ET.Element("Section", {"Index": "0", "Format": "inline"})
        for i, el in enumerate(self.flat):
            el = copy.deepcopy(el)
            for n, e in enumerate(el.iter("TypeDesc")):
                # the type itself, or the one a TYPEDEF wraps: a typedef that is a map or a set
                # kept `_raw` and got no File, and the rebuild died on it (issue #293)
                raw = e.attrib.pop("_raw", None)
                if raw is None:
                    continue
                if out_dir is None:
                    raise RawTypeError("a raw type (a map, a set, a numbered refnum) needs the output folder to write its descriptor")
                fn = "%s_VCTP_td%04d_%04d%s.bin" % (base, i, i, "_n%d" % n if n else "")
                with open(os.path.join(out_dir, fn), "wb") as f:
                    f.write(bytes.fromhex(raw))
                e.set("File", fn)
                # pylabview reads File before HasLabel - keep its own attribute order
                if e.attrib.pop("HasLabel", None):
                    e.set("HasLabel", "1")
            if el.get("File") is None:
                # a label or an enum item is authored text: pylabview writes it as MacRoman,
                # LabVIEW reads it in CP1252 (lv_text) - `Code Größe` was `Code Grš§e`
                # until 2026-11-19. A raw type carries its label as CP1252 bytes already.
                for e in el.iter():
                    if e.get("Label"):
                        e.set("Label", lv_text(e.get("Label")))
                    if e.tag == "EnumLabel" and e.text:
                        e.text = lv_text(e.text)
            sec.append(el)
        top = ET.SubElement(sec, "TopLevel")
        for i, fid in enumerate(self.toplevel, 1):
            ET.SubElement(top, "TypeDesc", {"Index": str(i), "FlatTypeID": str(fid)})
        return sec


def type_key(tree):
    """A short human key for a type tree, used to index parts: NumFloat64, Boolean, String..."""
    t = tree.get("Type")
    if t == "MeasureData":
        return "MeasureData." + (tree.get("Flavor") or "")
    if t == "Array":
        # an array part is only reusable as-is for its own element kind (an array constant's
        # element is a frameless object of that kind), so the key carries it: Array.String,
        # Array2.NumFloat64
        dims = len(tree.findall("Dimension"))
        elem = [c for c in tree if c.tag == "TypeDesc"]
        return "Array%s.%s" % (dims if dims > 1 else "", type_key(elem[0]) if elem else "?")
    if t == "Tag":
        return "Tag." + (tree.get("TagType") or "?")
    if t == "FixedPoint" and tree.get("AllocOv") == "1":
        # a fixed-point number WITH its overflow status is another panel object: LabVIEW's control
        # carries part 117 (the overflow LED) where the plain one has 119, and the plain part
        # retyped loaded as "how did we get here without a BDHeap?". Its StdNumMin/Max/Inc are an
        # object (class 551) whose first field LabVIEW writes EMPTY - pylabview wrote it back as one
        # byte until the stdint-empty-field patch (patches.json, 2026-12-10)
        return "FixedPoint.ov"
    if t == "Refnum":
        # a VI Server, VISA, user-event and class refnum are different objects behind one Type:
        # the parts once filed as plain "Refnum" were four kinds under one key (2026-10-10)
        return "Refnum." + (tree.get("RefType") or "?")
    return t


def tag_refnum_class(tree):
    """The CLASS of a user-defined tag refnum (`NIDAQ`, `nisyscfg`, `Variable`) as a PART KEY
    carries it, or None. A `Refnum.UsrDefndTag` is class-specific inside - its tag ddo names the
    class's DLL and its STR section the typeClass - so one class's part cannot serve another, and
    the parts are filed by class beside the generic key (2026-10-27). A key's last segment maps
    `_` back to `.`, so a class holding `.` or a separator would not round-trip through the file
    name and keeps the generic key. ONE implementation: harvest_parts.py files the part with it
    and aixml2vi.py asks for it, and two copies of this rule would drift."""
    name = tree.get("TypeName") or ""
    return name if name and not any(c in name for c in "./\\") else None


def strip_label(tree):
    t = copy.deepcopy(tree)
    t.attrib.pop("Label", None)
    return t


def all_uids(el):
    return [int(e.get("uid")) for e in el.iter() if e.get("uid") is not None]


def renumber(el, alloc, keep_external=()):
    """Give every uid DEFINED in el a fresh number (an element with children or a class is a
    definition; a bare <X uid=".."/> is a reference). References to uids defined inside el are
    rewritten too; references to anything else are left alone. Returns old->new."""
    defined = {}
    for e in el.iter():
        uid = e.get("uid")
        if uid is None:
            continue
        if e.get("class") is not None or len(e) > 0 or e.text:
            if int(uid) not in defined:
                defined[int(uid)] = alloc()
    for e in el.iter():
        uid = e.get("uid")
        if uid is not None and int(uid) in defined:
            e.set("uid", str(defined[int(uid)]))
    return defined


def set_typeids(el, tids):
    """Replace each type reference typeid_elements() finds - a <typeDesc>, a chart's <histTD> -
    in document order with tids[i]. It walked <typeDesc> alone until 2026-10-11, so a histTD kept
    the donor's number whatever the harvest carried."""
    els = typeid_elements(el)
    if len(tids) < len(els):
        # as strict as the loop it replaces, which indexed tids[i]: a part whose type list is
        # shorter than its references was harvested before the reference kind was known
        raise IndexError("%d type references, %d types" % (len(els), len(tids)))
    for e, tid in zip(els, tids):
        e.text = "TypeID(%d)" % tid
    return len(els)


# Heap tags that name a type the object's own data does not decide, and that harvest and compose
# must carry like a typeDesc. A CHART's histTD (its history buffer: a cluster around a 1024-element
# array of the data type) was missing until 2026-10-11: harvested parts lacked its type, the
# composer left the donor's number in place, it named whatever that number was in the new VI (a
# Boolean in the probe), and loading the VI logged "bad mutex verifier in ThMutexDestroy" and hung
# every later COM call. connectorTM, omidTypeDesc and dataTypeDesc are set explicitly where used.
TYPEID_TAGS = ("typeDesc", "histTD")


def typeid_elements(el):
    return [e for e in el.iter() if e.tag in TYPEID_TAGS and e.text and TYPEID_RE.fullmatch(e.text.strip())]


def set_count(el):
    """Bring every elements="N" attribute in el in line with its children."""
    for e in el.iter():
        if e.get("elements") is not None:
            e.set("elements", str(len([c for c in e if c.tag == "SL__arrayElement"])))


PACKED = "zlib:"


def pack(text):
    """A carried heap object for a trailer: deflated and in base64 where that is shorter. One Timed Loop's data nodes
    are 1 MB as they are and 60 kB so, and an export is read by a model (2026-12-30)."""
    packed = PACKED + base64.b64encode(zlib.compress(text.encode("utf-8"), 9)).decode("ascii")
    return packed if len(packed) < len(text) else text


def unpack(text):
    """What pack() was given."""
    if not text.startswith(PACKED):
        return text
    return zlib.decompress(base64.b64decode(text[len(PACKED):])).decode("utf-8")


def parse_bounds(s):
    return [int(x) for x in s.strip("() ").split(",")]


def fmt_bounds(b):
    return "(%d, %d, %d, %d)" % tuple(b)


def move_to(el, top, left):
    """Move a top-level heap object so its bounds start at (top, left); keep its size."""
    b = el.find("bounds")
    if b is None:
        return
    t, l, bt, r = parse_bounds(b.text)
    b.text = fmt_bounds((top, left, top + (bt - t), left + (r - l)))


def size_of(el):
    b = el.find("bounds")
    if b is None:
        return (0, 0)
    t, l, bt, r = parse_bounds(b.text)
    return (bt - t, r - l)


# The block diagram window's view, in diagram coordinates: pBounds is the region the window
# shows when the VI opens. NI's examples put it round their code; a composed VI kept the
# skeleton's (243, 336, ...) and opened on an empty diagram (the user's screenshot, 2026-10-31).
VIEW_MARGIN = 20


def content_top_left(heap):
    """The top-left of what the top-level diagram shows: nodes, panel terminals, decorations."""
    root = heap.find("root")
    if root is None:
        return None
    tops, lefts = [], []

    def add(text):
        t, l, b, r = parse_bounds(text)
        if b > t or r > l:
            tops.append(t)
            lefts.append(l)

    nodes = root.find("nodeList")
    for node in (nodes if nodes is not None else []):
        if node.get("class") == "sRN":
            terms = node.find("termList")
            for term in (terms if terms is not None else []):
                if term.find("bounds") is not None:
                    add(term.findtext("bounds"))
        elif node.find("bounds") is not None:
            add(node.findtext("bounds"))
    z = root.find("zPlaneList")
    for deco in (z if z is not None else []):
        if deco.get("class") and deco.find("bounds") is not None:
            add(deco.findtext("bounds"))
    return (min(tops), min(lefts)) if tops else None


def view_start(content, size):
    """0, the user's wish, while the code starts within the first quarter of the window;
    otherwise where the code starts - so no code is cut off and none lies out of sight."""
    start = content - VIEW_MARGIN
    return 0 if 0 <= start <= size // 4 else start


def fit_window_view(heap):
    """Put the window's view (pBounds) over the diagram's code, its size kept. True if changed."""
    view = heap.find("pBounds")
    corner = content_top_left(heap)
    if view is None or corner is None:
        return False
    t, l, b, r = parse_bounds(view.text)
    top, left = view_start(corner[0], b - t), view_start(corner[1], r - l)
    text = fmt_bounds((top, left, top + b - t, left + r - l))
    if text == view.text:
        return False
    view.text = text
    return True
