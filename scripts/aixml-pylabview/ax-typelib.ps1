# The members of one ActiveX (COM) interface, read off its registered type library, as JSON - for
# aixml2vi.py's ActiveX Property and Invoke Nodes, which name a member and need its DISPID, its kind
# (method, property get, property put) and its parameters' and return's VARTYPEs, as LabVIEW reads
# them from the same type library.
#   -TypeLib  the type library's GUID (an AutoRef refnum's item 01)
#   -Iid      the interface's GUID (item 04)
# The highest registered version of the type library is loaded, as LabVIEW does with a refnum that
# carries no version. A dual interface's members also say what its vtable half declares - the
# parameter count with lcid and retval (vtParams) and whether either is there. A VT_PTR to a VT_USERDEFINED names the referenced type's GUID and kind
# (an interface the member returns; a coclass as its default interface, named in coclass), a
# VT_USERDEFINED alone likewise (an enum). 2026-12-11.
param([Parameter(Mandatory = $true)][string]$TypeLib, [Parameter(Mandatory = $true)][string]$Iid)
$ErrorActionPreference = 'Stop'
$src = @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using CT = System.Runtime.InteropServices.ComTypes;
public static class LvmcpAxTypeLib {
    [DllImport("oleaut32.dll", PreserveSig = false)]
    static extern CT.ITypeLib LoadRegTypeLib(ref Guid rguid, short wVerMajor, short wVerMinor, int lcid);
    static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""); }
    static string Type(CT.ITypeInfo ti, CT.TYPEDESC td) {
        var vt = td.vt;
        string extra = "";
        CT.TYPEDESC inner = td;
        if (vt == 26 && td.lpValue != IntPtr.Zero) {           // VT_PTR
            inner = (CT.TYPEDESC)Marshal.PtrToStructure(td.lpValue, typeof(CT.TYPEDESC));
            extra = ",\"ptrTo\":" + inner.vt;
        }
        if (inner.vt == 29) {                                  // VT_USERDEFINED
            CT.ITypeInfo rt; ti.GetRefTypeInfo(unchecked((int)inner.lpValue.ToInt64()), out rt);
            IntPtr pa; rt.GetTypeAttr(out pa);
            var ta = (CT.TYPEATTR)Marshal.PtrToStructure(pa, typeof(CT.TYPEATTR));
            string n, d1, d2; int hc; rt.GetDocumentation(-1, out n, out d1, out hc, out d2);
            if (ta.typekind == CT.TYPEKIND.TKIND_COCLASS) {
                // a coclass (Workbooks.Open's Workbook*) is typed as its DEFAULT interface
                for (int k = 0; k < ta.cImplTypes; k++) {
                    CT.IMPLTYPEFLAGS fl; rt.GetImplTypeFlags(k, out fl);
                    if ((fl & CT.IMPLTYPEFLAGS.IMPLTYPEFLAG_FDEFAULT) == 0 || (fl & CT.IMPLTYPEFLAGS.IMPLTYPEFLAG_FSOURCE) != 0) continue;
                    int dh; rt.GetRefTypeOfImplType(k, out dh);
                    CT.ITypeInfo di; rt.GetRefTypeInfo(dh, out di);
                    rt.ReleaseTypeAttr(pa);
                    extra += ",\"coclass\":\"" + ta.guid.ToString().ToUpper() + "\"";
                    rt = di; rt.GetTypeAttr(out pa);
                    ta = (CT.TYPEATTR)Marshal.PtrToStructure(pa, typeof(CT.TYPEATTR));
                    rt.GetDocumentation(-1, out n, out d1, out hc, out d2);
                    break;
                }
            }
            extra += ",\"ref\":\"" + ta.guid.ToString().ToUpper() + "\",\"refKind\":\"" + ta.typekind + "\",\"refName\":\"" + Esc(n) + "\"";
            rt.ReleaseTypeAttr(pa);
        }
        return "{\"vt\":" + vt + extra + "}";
    }
    public static string Dump(string lib, string iid) {
        var g = new Guid(lib);
        short maj = 0, min = 0;
        using (var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("TypeLib\\{" + g.ToString() + "}")) {
            if (k == null) throw new Exception("type library " + lib + " is not registered");
            Version best = null;
            foreach (var v in k.GetSubKeyNames()) {
                var parts = v.Split('.');
                try {
                    var ver = new Version(Convert.ToInt32(parts[0], 16), parts.Length > 1 ? Convert.ToInt32(parts[1], 16) : 0);
                    if (best == null || ver > best) best = ver;
                } catch { }
            }
            if (best == null) throw new Exception("type library " + lib + " has no version");
            maj = (short)best.Major; min = (short)best.Minor;
        }
        CT.ITypeLib tl = LoadRegTypeLib(ref g, maj, min, 0);
        CT.ITypeInfo ti; tl.GetTypeInfoOfGuid(new Guid(iid), out ti);
        IntPtr pa0; ti.GetTypeAttr(out pa0);
        var ta0 = (CT.TYPEATTR)Marshal.PtrToStructure(pa0, typeof(CT.TYPEATTR));
        string iname, e1, e2; int ehc; ti.GetDocumentation(-1, out iname, out e1, out ehc, out e2);
        bool dual = (((int)ta0.wTypeFlags) & 0x40) != 0;
        // a dual interface's vtable half: its members carry the lcid and retval parameters the
        // dispatch half hides, which LabVIEW counts and flags
        var vt = new Dictionary<string, int[]>();
        if (dual) {
            try {
                int href; ti.GetRefTypeOfImplType(-1, out href);
                CT.ITypeInfo vti; ti.GetRefTypeInfo(href, out vti);
                // the vtable interface lists only its OWN members: walk its bases too
                // (IFileSystem3 -> IFileSystem holds FileExists)
                for (int depth = 0; vti != null && depth < 16; depth++) {
                    IntPtr pv; vti.GetTypeAttr(out pv);
                    var tav = (CT.TYPEATTR)Marshal.PtrToStructure(pv, typeof(CT.TYPEATTR));
                    int vsz = Marshal.SizeOf(typeof(CT.ELEMDESC));
                    for (int f = 0; f < tav.cFuncs; f++) {
                        IntPtr pf; vti.GetFuncDesc(f, out pf);
                        var fd = (CT.FUNCDESC)Marshal.PtrToStructure(pf, typeof(CT.FUNCDESC));
                        int lcid = 0, retval = 0;
                        for (int p = 0; p < fd.cParams; p++) {
                            var ed = (CT.ELEMDESC)Marshal.PtrToStructure(new IntPtr(fd.lprgelemdescParam.ToInt64() + p * vsz), typeof(CT.ELEMDESC));
                            int pf2 = (int)ed.desc.paramdesc.wParamFlags;
                            if ((pf2 & 0x4) != 0) lcid = 1;
                            if ((pf2 & 0x8) != 0) retval = 1;
                        }
                        string key = fd.memid + "/" + (int)fd.invkind;
                        if (!vt.ContainsKey(key)) vt[key] = new int[] { fd.cParams, lcid, retval };
                        vti.ReleaseFuncDesc(pf);
                    }
                    int nimpl = tav.cImplTypes;
                    vti.ReleaseTypeAttr(pv);
                    if (nimpl < 1) break;
                    int bref; vti.GetRefTypeOfImplType(0, out bref);
                    CT.ITypeInfo bti; vti.GetRefTypeInfo(bref, out bti);
                    vti = bti;
                }
            } catch { }
        }
        var sb = new System.Text.StringBuilder();
        sb.Append("{\"version\":\"" + maj + "." + min + "\",\"name\":\"" + Esc(iname) + "\",\"dual\":" + (dual ? "true" : "false") +
                  ",\"kind\":\"" + ta0.typekind + "\",\"members\":[");
        int sz = Marshal.SizeOf(typeof(CT.ELEMDESC));
        for (int f = 0; f < ta0.cFuncs; f++) {
            IntPtr pf; ti.GetFuncDesc(f, out pf);
            var fd = (CT.FUNCDESC)Marshal.PtrToStructure(pf, typeof(CT.FUNCDESC));
            string[] names = new string[fd.cParams + 1]; int got;
            ti.GetNames(fd.memid, names, names.Length, out got);
            if (f > 0) sb.Append(",");
            sb.Append("{\"name\":\"" + Esc(names[0]) + "\",\"memid\":" + fd.memid + ",\"invkind\":" + (int)fd.invkind +
                      ",\"flags\":" + fd.wFuncFlags + ",\"ret\":" + Type(ti, fd.elemdescFunc.tdesc) +
                      (vt.ContainsKey(fd.memid + "/" + (int)fd.invkind) ?
                          ",\"vtParams\":" + vt[fd.memid + "/" + (int)fd.invkind][0] + ",\"lcid\":" + vt[fd.memid + "/" + (int)fd.invkind][1] +
                          ",\"retval\":" + vt[fd.memid + "/" + (int)fd.invkind][2] : "") + ",\"params\":[");
            for (int p = 0; p < fd.cParams; p++) {
                var ed = (CT.ELEMDESC)Marshal.PtrToStructure(new IntPtr(fd.lprgelemdescParam.ToInt64() + p * sz), typeof(CT.ELEMDESC));
                if (p > 0) sb.Append(",");
                sb.Append("{\"name\":\"" + Esc(p + 1 < got ? names[p + 1] : "") + "\",\"flags\":" + (int)ed.desc.paramdesc.wParamFlags +
                          ",\"type\":" + Type(ti, ed.tdesc) + "}");
            }
            sb.Append("]}");
            ti.ReleaseFuncDesc(pf);
        }
        // a dispinterface may declare its properties as VARIABLES (its `properties:` section), not as get and put
        // functions: CWPlot3D's ColorMapStyle and 40 others (3D Curve Graph (ActiveX).vi, 2026-12-30)
        bool any = ta0.cFuncs > 0;
        for (int v = 0; v < ta0.cVars; v++) {
            IntPtr pd; ti.GetVarDesc(v, out pd);
            var vd = (CT.VARDESC)Marshal.PtrToStructure(pd, typeof(CT.VARDESC));
            if (vd.varkind == CT.VARKIND.VAR_DISPATCH) {
                string[] names = new string[1]; int got;
                ti.GetNames(vd.memid, names, 1, out got);
                string type = Type(ti, vd.elemdescVar.tdesc);
                string head = "{\"name\":\"" + Esc(names[0]) + "\",\"memid\":" + vd.memid + ",\"flags\":0,";
                sb.Append((any ? "," : "") + head + "\"invkind\":2,\"ret\":" + type + ",\"params\":[]}");
                any = true;
                if ((vd.wVarFlags & 1) == 0)                      // VARFLAG_FREADONLY
                    sb.Append("," + head + "\"invkind\":4,\"ret\":{\"vt\":24},\"params\":[{\"name\":\"\",\"flags\":1,\"type\":" + type + "}]}");
            }
            ti.ReleaseVarDesc(pd);
        }
        sb.Append("]}");
        ti.ReleaseTypeAttr(pa0);
        return sb.ToString();
    }
}
"@
Add-Type -TypeDefinition $src
[Console]::Out.Write([LvmcpAxTypeLib]::Dump($TypeLib, $Iid))
