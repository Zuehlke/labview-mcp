"""The stamps of a class's PRIVATE DATA CONTROL in an extracted bundle: the VITS tag
`LVClassPrivateDataLastAppliedTimestamp`, written as 0 - never as the class TypeDef's Flag1.

Without it an EXE of LabVIEW 2025 with a class that has a field ends at startup with `Fatal Internal Error
0x0F1903CE` (OMUDClassLinker.cpp), and nothing says so before (issue #333). The reporter added the control's
tags one at a time: this one alone makes the EXE run; `..Timestamp`, `..TabOrder` and
`_ni_LastKnownOwningLVClassCluster` alone do not, and with `..TypeDesc` alone LabVIEW ended during the build.
In the 45 controls LabVIEW wrote for the test fixtures it is the Flag1 (the type's modification time), and v4.3.0 wrote
that: the EXE still ended. With any other value it runs - Flag1 + 1, Flag1 - 1, 0, another class's (the reporter,
LabVIEW 2025 Q3 64-bit). LabVIEW's own controls hold the other tags too; ours do not, and his guess is that equal
values say they are there. docs/lvclass-creation.md, "AN EXE OF LabVIEW 2025".
"""
import os
import struct

APPLIED = b"LVClassPrivateDataLastAppliedTimestamp"
NOT_APPLIED = 0          # no type was modified in 1904, so it is no Flag1
# what LabVIEW keeps of the fields beside it: true of the control it was written for, not of an edited one
OF_THE_OLD_FIELDS = (b"LVClassPrivateDataTabOrder", b"LVClassPrivateDataTimestamp", b"LVClassPrivateDataTypeDesc",
                     b"LVClassPrivateDataDfltDataSize", b"LVClassPrivateDataDfltData")


def parse_vits(data):
    """u32 count, then per tag: u32 length + name, u32 length + flattened variant."""
    n = struct.unpack(">I", data[:4])[0]
    at, out = 4, []
    for _ in range(n):
        ln = struct.unpack(">I", data[at:at + 4])[0]
        name = data[at + 4:at + 4 + ln]
        at += 4 + ln
        vl = struct.unpack(">I", data[at:at + 4])[0]
        out.append((name, data[at + 4:at + 4 + vl]))
        at += 4 + vl
    if at != len(data):
        raise ValueError("VITS is %d bytes, its tags end at %d" % (len(data), at))
    return out


def build_vits(entries):
    b = struct.pack(">I", len(entries))
    for name, var in entries:
        b += struct.pack(">I", len(name)) + name + struct.pack(">I", len(var)) + var
    return b


def u32_variant(version, value):
    """A flattened variant holding one unlabelled U32: version word, one type (5 bytes: U32), the value, no attributes."""
    return version + bytes.fromhex("00000001" "00050007" "0000" "0100" "00") + struct.pack(">I", value) + bytes(4)


def stamp(main, folder):
    """Writes the tag, value 0, into the bundle of `main` (the root of its XML) and drops what described older
    fields. Returns False where the control has no readable VITS, which is then left alone."""
    section = main.find("VITS/Section")
    name = section.get("File") if section is not None else None
    if not name or section.get("Format") != "bin":
        return False
    path = os.path.join(folder, name)
    with open(path, "rb") as f:
        entries = parse_vits(f.read())
    if not entries:
        return False
    version = entries[0][1][:4]         # every tag carries the file's, a pinned one too
    kept = [(n, v) for n, v in entries if n != APPLIED and n not in OF_THE_OLD_FIELDS]
    kept.append((APPLIED, u32_variant(version, NOT_APPLIED)))
    with open(path, "wb") as f:
        f.write(build_vits(kept))
    return True
