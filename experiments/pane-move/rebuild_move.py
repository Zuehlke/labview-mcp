"""copy a bundle, run pylv-conpane with args, strip compiled code, rebuild into out_vi.
usage: rebuild_move.py <repo> <src_bundle_dir> <out_vi> <conpane args...>"""
import os, shutil, subprocess, sys, tempfile
repo, src, out_vi, args = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap
work = tempfile.mkdtemp(prefix="mv_")
for f in os.listdir(src):
    shutil.copy(os.path.join(src, f), work)
def run(script, *a):
    r = subprocess.run([sys.executable, "-I", os.path.join(repo, "scripts", script), *a], capture_output=True, text=True)
    print(r.stdout.strip(), r.stderr.strip()); assert r.returncode == 0, script
if args:
    run("pylv-conpane.py", work, *args)
run("pylv-strip-compiled.py", work, "pm")
os.makedirs(os.path.dirname(out_vi), exist_ok=True)
lvheap.rebuild(os.path.join(work, "pm.xml"), out_vi)
print("rebuilt", out_vi)
