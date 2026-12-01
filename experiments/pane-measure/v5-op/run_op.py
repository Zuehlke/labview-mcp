"""pylv_apply's route by hand: extract, pylv-conpane --connection, strip compiled code, rebuild."""
import os, subprocess, sys, tempfile
repo, vi, spec = sys.argv[1], sys.argv[2], sys.argv[3]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap
work = tempfile.mkdtemp(prefix="e2e_")
main = lvheap.extract(vi, work)
def run(script, *args):
    r = subprocess.run([sys.executable, "-I", os.path.join(repo, "scripts", script), *args], capture_output=True, text=True)
    print(r.stdout, r.stderr); assert r.returncode == 0, script
run("pylv-conpane.py", work, "--connection=" + spec)
run("pylv-strip-compiled.py", work, os.path.splitext(os.path.basename(main))[0])
lvheap.rebuild(main, vi)
print("rebuilt", vi)
