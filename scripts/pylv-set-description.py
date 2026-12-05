"""Set a VI's description in an EXTRACTED bundle (pylabview readRSRC -x), in place.

    python -I pylv-set-description.py <main.xml> <description.txt>

The description is read from a UTF-8 file (so no shell touches it) and written into the STRG
resource as LabVIEW stores it: CP1252 bytes, line breaks CRLF. pylabview hands heap and resource
text over as MacRoman characters (lvheap.lv_text says why), so the text goes through the same
mapping the composer uses. A CR cannot travel inside XML element text - the parser turns it into
LF on the rebuild - so the element carries it as a character reference.
Prints `description set (<n> characters)`; exit 2 when the bundle has no STRG section 0.
"""
import os
import sys
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "aixml-pylabview"))
from lvheap import lv_text  # noqa: E402

CR_MARK = ""  # a private-use stand-in, replaced by &#13; after ElementTree has written


def main(argv):
    main_xml, text_file = argv[1], argv[2]
    with open(text_file, encoding="utf-8") as f:
        text = f.read()
    text = text.replace("\r\n", "\n").replace("\r", "\n").replace("\n", "\r\n")
    tree = ET.parse(main_xml)
    node = tree.getroot().find("STRG/Section[@Index='0']/String")
    if node is None:
        print("NO STRG: the bundle has no description section 0", file=sys.stderr)
        return 2
    node.text = lv_text(text).replace("\r", CR_MARK)
    tree.write(main_xml, encoding="utf-8", xml_declaration=True)
    with open(main_xml, encoding="utf-8") as f:
        xml = f.read()
    with open(main_xml, "w", encoding="utf-8", newline="") as f:
        f.write(xml.replace(CR_MARK, "&#13;"))
    print("description set (%d characters)" % len(text))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
