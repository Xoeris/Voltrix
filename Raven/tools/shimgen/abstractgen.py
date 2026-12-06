#!/usr/bin/env python3
"""Generate a concrete class whose abstract methods return defaults: abstractgen.py <out.java> <pkg.Class> <FQ SDK abstract class> [ctor-args-expr]"""
import re, subprocess, sys, os
out, fq, sup = sys.argv[1:4]
J = os.path.join(os.environ.get("ANDROID_HOME", "/opt/android-sdk"), "platforms/android-34/android.jar")
pkg, name = fq.rsplit(".", 1)
lines = subprocess.run(["javap", "-protected", "-cp", J, sup], capture_output=True, text=True, check=True).stdout.splitlines()
body = []
for l in lines:
    m = re.match(r"\s+(public|protected) abstract (?:(?:final|synchronized) )?(?:<[^>]+> )?(\S+) (\w+)\((.*)\)(?: throws [\w.$, ]+)?;", l)
    if not m: continue
    vis, ret, n, params = m.groups()
    ps = [p.strip() for p in re.split(r",\s*(?![^<]*>)", params) if p.strip()] if params else []
    args = ", ".join(f"{p.replace('$', '.')} a{i}" for i, p in enumerate(ps))
    ret = ret.replace("$", ".")
    d = {"void": "", "boolean": "return false;", "int": "return 0;", "long": "return 0;", "float": "return 0;", "double": "return 0;"}.get(ret, "return null;")
    body.append(f"    @Override {vis} {ret} {n}({args}) {{ {d} }}")
ctor = sys.argv[4] if len(sys.argv) > 4 else ""
open(out, "w").write(f"package {pkg};\n\n/** Generated: {sup} with default-returning abstract methods. */\npublic class {name} extends {sup.replace('$', '.')} {{\n{ctor}\n" + "\n".join(body) + "\n}\n")
