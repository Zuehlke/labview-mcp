# -*- coding: utf-8 -*-
"""Write the AIXML of a throwaway helper VI that makes a LOOK DONOR: a new VI holding one
front-panel object per palette style id, created by LabVIEW itself with New VI Object and saved.

    make_look_donor.py <helper.xml> [style id ...]

Generate the helper (lvai_generate_vi, measureDiagram false), run it with lvai_run_vi_and_read_values
(`path` = where the donor is saved), then cut the parts off the donor:

    harvest_parts.py --clean parts "<donor>.vi"

which files every object whose style id is in aixml2vi.CONTROL_LOOKS under `fpdco/<class>@<id>/...`.
With no ids it makes every look of CONTROL_LOOKS. This is how the look parts of 2026-12-08 were made
(issue #186): the Modern palette objects exist in no .ctl, and NI's examples hold few of them (a scan
of 600 found no Stop Button), so LabVIEW draws them. A style id is the value LabVIEW's own New VI
Object style ring gives the name (read off that ring in an export of NI's Creating New VI From
Scratch.vi), and it is the object's annex rsrcID in the saved file.
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import aixml2vi  # noqa: E402


def helper_xml(styles):
    lines = ['<?xml version="1.0" encoding="UTF-8"?>',
             '<VI _name="Make Look Donor.vi" description="Throwaway helper: creates one front-panel object '
             'per palette style id with New VI Object in a new VI and saves it.">',
             '<Control _name="path" type="path" connection="required" uid="pth" uid_parent="root" value="" '
             'outputs="value:pth.value"/>',
             '<Indicator _name="error out" type="cluster{bool.status,int32.code,string.source}" '
             'connection="recommended" uid="eo" uid_parent="root" value="[false,0,]" inputs="value:save.error out"/>',
             '<Node _name="New VI" uid="nv" uid_parent="root" outputs="error out:nv.error out,vi refnum:nv.vi refnum" '
             'inputs="type specifier VI Refnum (for type only):,password:,not connected:,error in (no error):,'
             'vi type (standard vi):,template:,application refnum:"/>',
             '<Constant type="ref{LV.Control}" uid="cls" uid_parent="root" value="" outputs="value:cls.value"/>']
    err = "nv.error out"
    for i, s in enumerate(styles):
        x, y = 20 + (i % 5) * 160, 20 + (i // 5) * 120
        lines += [
            '<Constant _name="style %d" type="int32" uid="s%d" uid_parent="root" value="%d" outputs="value:s%d.value"/>'
            % (s, i, s, i),
            '<Constant _name="location %d" type="cluster{int16.Horizontal,int16.Vertical}" uid="p%d" '
            'uid_parent="root" value="[%d,%d]" outputs="value:p%d.value"/>' % (i, i, x, y, i),
            # the owner is the VI itself: the object goes onto its front panel
            '<Node _name="New VI Object" uid="o%d" uid_parent="root" inputs="bounds:,auto wire? (F):,path:,'
            'vi object class:cls.value,error in (no error):%s,position/next to:p%d.value,style:s%d.value,'
            'owner refnum:nv.vi refnum" outputs="error out:o%d.error out,object refnum:o%d.object refnum"/>'
            % (i, err, i, i, i, i),
            '<Node _name="Close Reference" uid="c%d" uid_parent="root" inputs="error in (no error):o%d.error out,'
            'reference:o%d.object refnum" outputs="error out:c%d.error out"/>' % (i, i, i, i)]
        err = "c%d.error out" % i
    lines += ['<Node _name="Invoke Node" uid="sv" uid_parent="root" target="Save.Instrument" type="{LV.VI}" '
              'inputs="reference:nv.vi refnum,error in (no error):%s,Path to saved file:pth.value,Save a Copy:,'
              'Without Diagram:" outputs="reference out:sv.reference out,error out:sv.error out"/>' % err,
              '<Node _name="Close Reference" uid="save" uid_parent="root" inputs="error in (no error):sv.error out,'
              'reference:sv.reference out" outputs="error out:save.error out"/>',
              '<FreeLabel comment="One object per palette style id" uid="fl" uid_parent="root"/>',
              '</VI>']
    return "\n".join(lines) + "\n"


def main(argv):
    styles = [int(a) for a in argv[1:]] or [rid for _, rid in aixml2vi.CONTROL_LOOKS.values()]
    with open(argv[0], "w", encoding="utf-8") as f:
        f.write(helper_xml(styles))
    print("%d style(s): %s" % (len(styles), " ".join(map(str, styles))))


if __name__ == "__main__":
    main(sys.argv[1:])
