"""Set a VI's description in an EXTRACTED bundle (pylabview readRSRC -x), in place.

    python -I pylv-set-description.py <main.xml> <description.txt>

The description is read from a UTF-8 file (so no shell touches it) and written into the STRG
resource as LabVIEW stores it: CP1252 bytes, line breaks CRLF. pylabview hands heap and resource
text over as MacRoman characters (lvheap.lv_text says why), so the text goes through the same
mapping the composer uses. A CR cannot travel inside XML element text - the parser turns it into
LF on the rebuild - so the element carries it as a character reference.
A VI that never had a description has NO STRG block at all (the CLD ATM template, saved by
LabVIEW 17; measured 2026-12-06 - this script exited 2 on it until then). The block is then
created where LabVIEW's own save puts it: after BDPW, before ICON (read from the same VI after
LabVIEW's route had set its description). Prints `description set (<n> characters)`, with
`, STRG created` when it made the block; exit 2 only when the bundle has no RSRC root.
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
    root = tree.getroot()
    if root.tag != "RSRC":
        print("NO RSRC: %s is not a pylabview bundle's main XML" % main_xml, file=sys.stderr)
        return 2
    created = False
    node = root.find("STRG/Section[@Index='0']/String")
    if node is None:
        node, created = ensure_strg(root), True
    # A description with line breaks comes out of the extract as <Chunk> children under
    # EOLN="CRLF", and the rebuild reads ONLY the chunks when there is one: text set beside them
    # was dropped and the old description went back into the file (issue #196). Drop both and
    # write the chunk-less form with &#13;, which the rebuild reads as it stands.
    for child in list(node):
        node.remove(child)
    node.attrib.pop("EOLN", None)
    node.text =lv_text(text).replace("\r", CR_MARK)
    tree.write(main_xml, encoding="utf-8", xml_declaration=True)
    with open(main_xml, encoding="utf-8") as f:
        xml = f.read()
    with open(main_xml, "w", encoding="utf-8", newline="") as f:
        f.write(xml.replace(CR_MARK, "&#13;"))
    print("description set (%d characters)%s" % (len(text), ", STRG created" if created else ""))
    return 0


def ensure_strg(root):
    """The String element of STRG section 0, creating what is missing - the block in LabVIEW's
    position (after BDPW, else before ICON, else at the end)."""
    strg = root.find("STRG")
    if strg is None:
        strg = ET.Element("STRG")
        children = list(root)
        tags = [c.tag for c in children]
        if "BDPW" in tags:
            at = tags.index("BDPW") + 1
        elif "ICON" in tags:
            at = tags.index("ICON")
        else:
            at = len(children)
        root.insert(at, strg)
        # keep the bundle's indentation: copy the whitespace tails of a neighbour
        strg.text = "\n    "
        strg.tail = children[at - 1].tail if at > 0 else "\n  "
        if at > 0:
            children[at - 1].tail = "\n  "
    section = strg.find("Section[@Index='0']")
    if section is None:
        section = ET.SubElement(strg, "Section", {"Index": "0", "Format": "inline"})
        section.text = "\n      "
        section.tail = "\n  "
    string = section.find("String")
    if string is None:
        string = ET.SubElement(section, "String")
        string.tail = "\n    "
    return string


if __name__ == "__main__":
    sys.exit(main(sys.argv))
