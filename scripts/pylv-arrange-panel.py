"""ARRANGE A FRONT PANEL as LabVIEW's Edit - Clean Up Panel does it (the Arrange FP algorithm), in an
EXTRACTED bundle (pylabview readRSRC -x), in place - with no LabVIEW.

    python -I pylv-arrange-panel.py <main.xml>

A PORT of NI's own G code, read 2026-12-06 from LabVIEW 2026's
resource\\dialog\\QuickDrop\\plugins\\_Arrange VIWin SubVIs (Arrange VIWin - Arrange FP.vi and its
subVIs; docs/panel-layout.md), and checked object for object against LabVIEW's result on probe VIs:

- the GRID: 12 px (the VI's FP Align Grid), margins 2 grid units, spacing 3 (LabVIEW.ini
  ArrangeVIW.FPObj.* would override - none is set on this station, and the file is not read here);
- the CONNECTOR PANE decides: the controls on it, sorted by their terminal's rectangle (left, top,
  right, bottom). A new terminal LEFT EDGE starts a new COLUMN; a column's controls line up on
  their MASTER part's left edge (the body a label sits over), at the column's left bound plus the
  largest master offset rounded up to the grid; the next column's bound is the grid line at least
  3 grid units right of the widest control of this one (Compute Bound on Grid);
- ROWS by the terminal's TOP edge: terminals at the pane's top (top 0) are the top row, terminals
  reaching its bottom (bottom 32) the BOTTOM ROW - so `error in` and `error out` always sit on one
  height, at the bottom - and every other top edge one middle row; a row's controls line up on
  their master part's top edge, 3 grid units below the row above;
- every other visible object (a control not on the pane, a free label, a decoration) moves as one
  block, its layout kept, to 2 grid units from the left and 3 below the arranged controls;
- the WINDOW then fits the content plus 2 grid units, at least LabVIEW's minimum FP window
  (715 x 200 px window bounds), at the default 15 px gaps from the screen's top left. Panel Bounds
  come out (25, 94) and width >= 663 on Windows 11, as LabVIEW wrote them on every probe.

What LabVIEW does to a COMPOSED file on load is done first, so the arrangement sees the sizes LabVIEW
sees: an object's box is the union of its visible parts (`Total Bounds Rect`). A control is MOVED
as the composer moves one (aixml2vi.move_obj: a cluster's fields in its own frame by the opposite).

REFUSES (exit 2, `CANNOT ARRANGE (<kind>): ...`): a tab control or splitter (LabVIEW's algorithm
answers it with a modal dialog and the server leaves such a panel alone); a turned or flipped
connector pane; a pane pattern whose geometry is not in docs/connector-pane-patterns.tsv.

Prints one JSON object: {"arranged": n, "moved": [{label, from, to}], "panelBounds": {...}}.
"""
import json
import os
import re
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402

GEOMETRY_TSV = os.path.join(HERE, "..", "docs", "connector-pane-patterns.tsv")

# Get FP Objects Arrangement Info.vi: grid size from the VI (FP Align Grid, 12 by default), factors
GRID, H_MARGIN, H_SPACING, V_MARGIN, V_SPACING = 12, 2, 3, 2, 3
# Get Window Gaps.vi / Get Min Window Dimensions.vi (FP): left and top gap 15, minimum window 715 x 200
LEFT_GAP, TOP_GAP, MIN_WINDOW_RIGHT, MIN_WINDOW_BOTTOM = 15, 15, 715, 200
# Window Bounds less Panel Bounds on Windows 11 / LabVIEW 2026, as Arrange FP's own window measured
# them: the frame left of the content 10 px, above it 79 (title, menu and tool bar), right of it the
# 17 px scroll bar and 20 px frame (horizontal margins 37 in all)
FRAME_LEFT, FRAME_TOP, H_MARGINS, V_MARGINS = 10, 79, 37, 106
HIDDEN = 0x8                 # objFlags: a hidden part or a hidden control (FP_HIDDEN_BIT)
ON_PANE = 0x10000            # fPDCO objFlags: the control sits on the connector pane
PANE_BOTTOM = 32             # Get FP Controls Rows.vi: "bottom of the bottom row terminals"


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def bounds(e):
    return lvheap.parse_bounds(e.findtext("bounds")) if e is not None and e.find("bounds") is not None else None


def bound_on_grid(location, factor):
    """Compute Bound on Grid.vi: the grid line `factor` grid units beyond `location` - one more
    when `location` is not on the grid itself."""
    q, r = divmod(location, GRID)
    return GRID * (q + (factor if r == 0 else factor + 1))


def round_up(n):
    """n rounded up to the grid (Space FP Controls.vi / Align 1 Row of FP Controls.vi)."""
    r = n % GRID
    return n if r == 0 else n + GRID - r


def load_geometry(con_id):
    if not os.path.exists(GEOMETRY_TSV):
        raise Refusal("paneGeometry", "%s is missing - it ships beside the scripts folder" % GEOMETRY_TSV)
    with open(GEOMETRY_TSV, encoding="utf-8") as f:
        for line in f:
            cols = line.rstrip("\n").split("\t")
            if line.startswith("#") or len(cols) < 9 or cols[0] != str(con_id) or cols[8] in ("", "-"):
                continue
            slots = {}
            for field in cols[8].split(";"):
                idx, rect = field.split(":", 1)
                slots[int(idx)] = tuple(int(v) for v in rect.split(","))   # left, top, right, bottom
            return slots
    raise Refusal("paneGeometry", "the slot geometry of pane pattern %d was never measured" % con_id)


class Obj:
    """One top-level panel object: its element (moved), its ddo (bounds), Total and Master
    rectangles relative to the ddo's top-left, as LabVIEW reads them after load."""

    def __init__(self, el):
        self.el = el
        self.ddo = el.find("ddo") if el.find("ddo") is not None else el
        self.is_control = el.find("ddo") is not None
        self.label = aixml2vi.vi_label(self.ddo) if self.ddo.find("partsList") is not None else ""
        self.flags = int(el.findtext("objFlags") or 0)
        b = bounds(self.ddo)
        self.top, self.left = (b[0], b[1]) if b else (0, 0)
        parts = [p for p in (self.ddo.find("partsList") if self.ddo.find("partsList") is not None else [])
                 if p.find("bounds") is not None]
        visible = [lvheap.parse_bounds(p.findtext("bounds")) for p in parts
                   if not int(p.findtext("objFlags") or 0) & HIDDEN]
        if self.is_control and visible:
            self.total = (min(v[0] for v in visible), min(v[1] for v in visible),
                          max(v[2] for v in visible), max(v[3] for v in visible))
        else:
            self.total = (0, 0, b[2] - b[0], b[3] - b[1]) if b else (0, 0, 0, 0)
        # the MASTER part: the one the label hangs from (its masterPart), else the whole object
        master_id = next((p.findtext("masterPart") for p in parts
                          if p.get("class") == "label" and p.findtext("partID") == "16"), None)
        master = next((p for p in parts if p.findtext("partID") == master_id), None)
        self.master = lvheap.parse_bounds(master.findtext("bounds")) if master is not None else self.total

    def visible(self):
        return not (self.is_control and int(self.ddo.findtext("objFlags") or 0) & HIDDEN)

    # absolute rectangles (top, left, bottom, right)
    def total_abs(self):
        t, l, b, r = self.total
        return (self.top + t, self.left + l, self.top + b, self.left + r)

    def master_abs(self):
        t, l, b, r = self.master
        return (self.top + t, self.left + l, self.top + b, self.left + r)

    def master_off(self):
        """(Master Top - Total Top, Master Left - Total Left)"""
        return self.master[0] - self.total[0], self.master[1] - self.total[1]

    def set_position(self, top=None, left=None):
        """Write `Position` - the top-left of Total Bounds - as VI Server does: the object moves."""
        tt, tl = self.top + self.total[0], self.left + self.total[1]
        dy = 0 if top is None else top - tt
        dx = 0 if left is None else left - tl
        if dy or dx:
            aixml2vi.move_obj(self.ddo, dy, dx)
            self.top += dy
            self.left += dx

    def normalise(self):
        """The box LabVIEW computes on load: the union of the visible parts."""
        if self.is_control:
            t, l, b, r = self.total
            self.ddo.find("bounds").text = lvheap.fmt_bounds((self.top, self.left, self.top + b, self.left + r))


class Arrange:
    def __init__(self, main_xml):
        self.main_xml = main_xml
        self.bundle = lvheap.Bundle(main_xml)
        # the main XML as pylabview wrote it, for WRITING: lvheap.Bundle is a read-only view that
        # rewrites raw types for reading (a TLS configuration refnum, RefType 36, inline; sets and
        # maps; labels decoded) - saved back, pylabview lost their bytes and LabVIEW refused to load
        # the VI (load error 1, t243/t250/t252 of the branch acceptance project, 2026-12-10)
        self.main_raw = ET.parse(main_xml).getroot()
        base = os.path.splitext(os.path.basename(main_xml))[0]
        self.fp_path = os.path.join(os.path.dirname(os.path.abspath(main_xml)), base + "_FPHb.xml")
        self.fp_tree = ET.parse(self.fp_path)
        self.fp = self.fp_tree.getroot()
        self.moved = []

    def objects(self):
        pane = self.fp.find("root/paneHierarchy")
        if pane is None or pane.get("class") != "pane":
            raise Refusal("tabOrSplitter", "the front panel is split into panes (a splitter bar)")
        for e in self.fp.iter():
            if e.get("class") in ("tabControl", "splitter"):
                raise Refusal("tabOrSplitter", "the front panel holds a %s - LabVIEW's Clean Up Panel "
                              "refuses it with a modal dialog" % e.get("class"))
        z = pane.find("zPlaneList")
        return [Obj(e) for e in (z if z is not None else []) if bounds(e.find("ddo") if e.find("ddo") is not None else e)]

    def pane_controls(self, objs):
        """(object, terminal rectangle) of every control on the connector pane - Filter FP Conn
        Pane Controls.vi drops the invisible ones (HiddenControlsVisibleWhileEditing is off)."""
        text = ET.tostring(self.fp, encoding="unicode")
        m = re.search(r"<conId>(\d+)</conId>", text)
        if m is None:
            return [], set()
        if re.search(r"<permutation>\s*0*[1-9A-Fa-f][0-9A-Fa-f]*\s*</permutation>", text):
            raise Refusal("paneTurned", "the connector pane is turned or flipped; its terminal "
                          "rectangles are not the measured upright ones")
        slots = load_geometry(int(m.group(1)))
        on_pane, out = set(), []
        for o in objs:
            if not o.is_control or not o.flags & ON_PANE:
                continue
            con = int(o.el.findtext("conNum") or 0)
            if con < 0:      # flagged, but on no slot - as composed Booleans were until 2026-12-15
                continue
            on_pane.add(id(o))
            if con in slots and o.visible():
                left, top, right, bottom = slots[con]
                out.append((o, (left, top, right, bottom)))
        return out, on_pane

    @staticmethod
    def top_delta(controls):
        """Compute Top Row Vertical Delta.vi: the largest master-top offset of the top-row controls."""
        return max([0] + [o.master_off()[0] for o, r in controls if r[1] == 0])

    def space_column(self, column, left_bound, delta):
        """Space FP Controls.vi: one column, master left edges aligned; answers its right edge."""
        off = max([0] + [o.master_off()[1] for o, _ in column])
        master_left = left_bound + round_up(off)
        y = GRID * V_MARGIN
        right = 0
        for i, (o, _) in enumerate(column):
            mt, ml = o.master_off()
            top = y + delta - mt if i == 0 else y
            o.set_position(top=top, left=master_left - ml)
            master_top = o.master_abs()[0]
            if master_top % GRID:
                o.set_position(top=top + GRID - master_top % GRID)
            t = o.total_abs()
            y = t[2] + GRID * V_SPACING
            right = max(right, t[3])
        return right

    def align_row(self, row, top_bound):
        """Align 1 Row of FP Controls.vi: master top edges on one line; answers the row's bottom."""
        off = max([0] + [o.master_off()[0] for o in row])
        master_top = top_bound + round_up(off)
        bottom = 0
        for o in row:
            o.set_position(top=master_top - o.master_off()[0])
            bottom = max(bottom, o.total_abs()[2])
        return bottom

    @staticmethod
    def max_bottom(objs):
        """Get FP Controls Max Bottom.vi: 0 for none."""
        return max((o.total_abs()[2] for o in objs), default=0)

    def run(self):
        objs = self.objects()
        for o in objs:
            o.normalise()
        controls, on_pane = self.pane_controls(objs)
        before = {id(o): (o.total_abs()[0], o.total_abs()[1]) for o in objs}

        # Arrange FP Controls Columns.vi - sorted by the terminal rectangle (Order FP Conn Pane
        # Controls.vi sorts the clusters {Left, Top, Right, Bottom}, then the reference)
        ordered = sorted(controls, key=lambda c: (c[1][0], c[1][1], c[1][2], c[1][3]))
        delta = self.top_delta(ordered)
        left_bound = GRID * H_MARGIN
        column = []
        for o, r in ordered:
            if column and r[0] != column[-1][1][0]:
                left_bound = bound_on_grid(self.space_column(column, left_bound, delta), H_SPACING)
                column = []
            column.append((o, r))
        if column:
            self.space_column(column, left_bound, delta)

        # Arrange FP Controls Rows.vi - Get FP Controls Rows.vi sorts by (top, left)
        by_row = sorted(controls, key=lambda c: (c[1][1], c[1][0]))
        top_row = [o for o, r in by_row if r[1] == 0]
        bottom_row = [o for o, r in by_row if r[1] != 0 and r[3] == PANE_BOTTOM]
        middle = [(o, r) for o, r in by_row if r[1] != 0 and r[3] != PANE_BOTTOM]
        bottom = self.max_bottom(top_row)
        if middle:
            top_bound = bound_on_grid(bottom, V_SPACING)
            row = []
            for o, r in middle:
                if row and r[1] != row[-1][1][1]:
                    top_bound = bound_on_grid(self.align_row([x for x, _ in row], top_bound), V_SPACING)
                    row = []
                row.append((o, r))
            bottom = self.align_row([x for x, _ in row], top_bound)
        self.align_row(bottom_row, bound_on_grid(bottom, V_SPACING))

        # Arrange Other FP Objects.vi - everything else that shows moves as one block
        arranged = [o for o, _ in controls]
        max_bottom = self.max_bottom(arranged)
        others = [o for o in objs if id(o) not in on_pane and o.visible()]
        if others:
            top = max_bottom + GRID * (V_MARGIN if max_bottom == 0 else V_SPACING)
            min_top = min(o.total_abs()[0] for o in others)
            min_left = min(o.total_abs()[1] for o in others)
            for o in others:
                t = o.total_abs()
                o.set_position(top=t[0] + top - min_top, left=t[1] + GRID * H_MARGIN - min_left)

        # Resize FP.vi / Compute Window Bounds.vi - the content plus the margins, at least the
        # minimum window (whose Right and Bottom are compared as coordinates, as NI's code does)
        right = max([0] + [o.total_abs()[3] for o in objs])
        low = max([0] + [o.total_abs()[2] for o in objs])
        width, height = right + GRID * H_MARGIN, low + GRID * V_MARGIN
        win_right = max(width + LEFT_GAP + H_MARGINS, MIN_WINDOW_RIGHT)
        win_bottom = max(height + TOP_GAP + V_MARGINS, MIN_WINDOW_BOTTOM)
        panel = {"left": LEFT_GAP + FRAME_LEFT, "top": TOP_GAP + FRAME_TOP,
                 "width": win_right - LEFT_GAP - H_MARGINS, "height": win_bottom - TOP_GAP - V_MARGINS}
        self.write_window(panel)

        for o in objs:
            t = o.total_abs()
            if (t[0], t[1]) != before[id(o)]:
                self.moved.append({"label": o.label, "from": list(before[id(o)]), "to": [t[0], t[1]]})
        return {"arranged": len(controls), "moved": self.moved, "panelBounds": panel}

    def write_window(self, panel):
        """Panel Bounds as the composer writes a window (aixml2vi.set_panel_window), the panel area's
        top-left kept where the file had it (only its size counts; LabVIEW's own is (46, 0))."""
        pb = self.fp.find("pBounds")
        keep = lvheap.parse_bounds(pb.text)[:2] if pb is not None else (0, 0)
        geo = dict(panel)
        win = aixml2vi.read_panel_window(self.fp)
        if win is None or "scrollBars" not in win:
            raise Refusal("panelWindow", "the panel shows one scroll bar only; its size is not known")
        aixml2vi.set_panel_window(self.fp, self.main_raw, geo)
        sb = aixml2vi.WINDOW_SCROLL_BAR if win["scrollBars"] else 0
        rect = lvheap.fmt_bounds((keep[0], keep[1], keep[0] + panel["height"] + sb, keep[1] + panel["width"] + sb))
        self.fp.find("pBounds").text = rect
        self.fp.find("root/paneHierarchy/bounds").text = rect

    def save(self):
        self.fp_tree.write(self.fp_path, encoding="utf-8", xml_declaration=True)
        ET.ElementTree(self.main_raw).write(self.main_xml, encoding="utf-8", xml_declaration=True)


def main(argv):
    try:
        arrange = Arrange(argv[1])
        answer = arrange.run()
        arrange.save()
    except Refusal as r:
        print("CANNOT ARRANGE (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(answer))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
