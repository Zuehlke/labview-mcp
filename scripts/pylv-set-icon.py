"""Set a VI's icon in an EXTRACTED bundle (pylabview readRSRC -x), in place, as LabVIEW's
Set VI Icon writes it - with no LabVIEW.

    python -I pylv-set-icon.py <main.xml> <icon.png>

The image (32x32; a transparent pixel is white) becomes the three icon resources icl8, icl4 and
ICON, each pixel the nearest colour of LabVIEW's palette - the composer's write_icon, measured
pixel for pixel against LabVIEW on 2026-12-04. LabVIEW's Set VI Icon also REMOVES the icon
editor's layers (the `NI_IconEditor` tag of the VITS resource) and keeps every other tag -
measured 2026-12-05 on a VI carrying `SourceOnly` and `NI_IconEditor`: after the call only
`SourceOnly` was left. Without that step LabVIEW's icon editor would open the OLD layers and save
them back over the new icon. So the script drops that one entry too.

Prints `icon set` and `layers removed` when it removed them; exit 2 for a bundle it cannot edit.
"""
import os
import struct
import sys
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "aixml-pylabview"))
from aixml2vi import write_icon  # noqa: E402

LAYERS = b"NI_IconEditor"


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


def drop_layers(main, bundle_dir):
    """True when the VITS carried the icon editor's layers and they were removed."""
    section = main.find("VITS/Section")
    if section is None:
        return False
    name = section.get("File")
    if section.get("Format") != "bin" or not name:
        # pylabview fails to parse VITS and writes it raw (every VI read on 2026-12-05); a parsed
        # one is left alone unless it names the layers, which this script cannot remove from it
        if LAYERS.decode() in ET.tostring(section, encoding="unicode"):
            raise ValueError("VITS carries icon layers in a parsed section (Format=%s)" % section.get("Format"))
        return False
    path = os.path.join(bundle_dir, name)
    with open(path, "rb") as f:
        entries = parse_vits(f.read())
    kept = [e for e in entries if e[0] != LAYERS]
    if len(kept) == len(entries):
        return False
    with open(path, "wb") as f:
        f.write(build_vits(kept))
    return True


def main(argv):
    main_xml, png = argv[1], argv[2]
    tree = ET.parse(main_xml)
    root = tree.getroot()
    bundle_dir = os.path.dirname(os.path.abspath(main_xml))
    base = os.path.splitext(os.path.basename(main_xml))[0]
    try:
        removed = drop_layers(root, bundle_dir)
        write_icon(png, bundle_dir, base, root)
    except Exception as e:  # noqa: BLE001 - one line for the server, exit 2
        print("CANNOT SET ICON: %s" % e, file=sys.stderr)
        return 2
    tree.write(main_xml, encoding="utf-8", xml_declaration=True)
    print("icon set")
    if removed:
        print("layers removed")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
