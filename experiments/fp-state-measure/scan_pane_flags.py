"""Per VI and connector-pane terminal: Required/Recommended/Optional as written in three places -
the fPDCO wrapper's objFlags (0x80 required, 0x200 recommended), and the slot Flags of the Function
type that CONP names and of the one CPC2 names (0x1000 required, 0x0800 recommended).
usage: python -I scan_pane_flags.py <repo> <out.jsonl> <vi> [<vi> ...]"""
import importlib.util
import json
import os
import re
import sys
import tempfile

repo, out_path, vis = sys.argv[1], sys.argv[2], sys.argv[3:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402

spec = importlib.util.spec_from_file_location("conpane", os.path.join(repo, "scripts", "pylv-conpane.py"))
conpane = importlib.util.module_from_spec(spec)
spec.loader.exec_module(conpane)


def need(flags, req, rec):
    return "required" if flags & req else "recommended" if flags & rec else "optional"


def pane_slots(main_text, block):
    m = re.search(r"<%s>.*?<TypeDesc TypeID=\"(\d+)\"" % block, main_text, re.S)
    if not m:
        return None
    top = re.search(r'<TypeDesc Index="%s" FlatTypeID="(\d+)" />' % m.group(1), main_text)
    if not top:
        return None
    _, _, _, children = conpane.locate_flat_function(main_text, int(top.group(1)))
    return int(top.group(1)), [f for _, f, _ in children]


def wrapper_flags(fp_text, uid):
    m = re.search(r'<SL__arrayElement class="fPDCO" uid="%d">\s*<objFlags>(\d+)</objFlags>' % uid, fp_text)
    return int(m.group(1)) if m else 0


with open(out_path, "a", encoding="utf-8") as out:
    for vi in vis:
        try:
            main = lvheap.extract(vi, tempfile.mkdtemp(prefix="panescan_"))
            main_text = open(main, encoding="utf-8").read()
            root_dir = os.path.dirname(main)
            fp_file = re.search(r'<FPHb>.*?File="([^"]+)"', main_text, re.S).group(1)
            fp_text = open(os.path.join(root_dir, fp_file), encoding="utf-8").read()
            _, cons, _ = conpane.read_conpane(fp_text)
            names = conpane.read_dco_names(fp_text)
            conp = pane_slots(main_text, "CONP")
            cpc2 = pane_slots(main_text, "CPC2")
        except (Exception, SystemExit) as e:  # noqa: BLE001
            out.write(json.dumps({"vi": vi, "error": str(e)[:300]}) + "\n")
            continue
        for idx, uid in sorted(cons.items()):
            w = wrapper_flags(fp_text, uid)
            row = {"vi": vi, "conIdx": idx, "label": names.get(uid, "?"),
                   "wrapper": need(w, 0x80, 0x200), "wrapperFlags": hex(w),
                   "conpFlat": conp[0] if conp else None, "cpc2Flat": cpc2[0] if cpc2 else None}
            if conp and idx < len(conp[1]):
                row["conp"] = need(conp[1][idx], 0x1000, 0x0800)
                row["conpFlags"] = hex(conp[1][idx])
            if cpc2 and idx < len(cpc2[1]):
                row["cpc2"] = need(cpc2[1][idx], 0x1000, 0x0800)
                row["cpc2Flags"] = hex(cpc2[1][idx])
            out.write(json.dumps(row) + "\n")
        out.flush()
