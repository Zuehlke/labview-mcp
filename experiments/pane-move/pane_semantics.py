"""Print a VI bundle's two pane copies (CONP, CPC2) by MEANING: per slot the label of the flat
type it names and its flag word - so two saves that only number their flat types differently
compare equal. usage: python -I pane_semantics.py <bundle dir>"""
import os, re, sys

d = sys.argv[1]
main = open(os.path.join(d, [f for f in os.listdir(d) if f.endswith(".xml") and "_" not in f][0]),
            encoding="utf-8").read()
label = {}
for m in re.finditer(r'<!-- FlatTypeID (\d+):[^>]*-->\s*<TypeDesc Type="(\w+)"([^>]*)>', main):
    lab = re.search(r'Label="([^"]*)"', m.group(3))
    label[m.group(1)] = "%s:%s" % (m.group(2), lab.group(1) if lab else "")
for block in ("CONP", "CPC2"):
    cid = re.search(r"<%s>.*?<TypeDesc TypeID=\"(\d+)\"" % block, main, re.S).group(1)
    flat = re.search(r'<TypeDesc Index="%s" FlatTypeID="(\d+)" />' % cid, main).group(1)
    at = re.search(r"<!-- FlatTypeID %s:[^>]*-->" % flat, main).end()
    body = main[at:main.index("</TypeDesc>\n      <!--", at)]
    slots = re.findall(r'<TypeDesc TypeID="(\d+)" Flags="(0x[0-9A-F]+)"', body)
    print(block, " ".join("%d=%s/%s" % (i, label[t], f) for i, (t, f) in enumerate(slots)
                          if not label[t].startswith("Void")))
