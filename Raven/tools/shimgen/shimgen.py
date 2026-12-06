#!/usr/bin/env python3
"""Generate complete "lenient" base classes for RAVEN framework shims from the local SDK stub android.jar.

Usage: shimgen.py <out-src-dir> <mode> <FQCN> <GeneratedSimpleName> <super-FQCN> [interface-FQCN ...]
  mode defaults  every public/protected instance method returns a default (null/0/false) so a hand-written subclass only
                 overrides what it really implements
  mode delegate  every method forwards to getBaseContext() (ContextWrapper semantics)

Only signatures are read (javap); no framework code is copied. Output package: com.xoeris.raven.gen.
"""
import os, re, subprocess, sys

mode = "defaults"
JAR = os.path.join(os.environ.get("ANDROID_HOME", "/opt/android-sdk"), "platforms/android-34/android.jar")
MOD = r"(?:(?:public|protected|private|static|final|abstract|synchronized|native|default|strictfp|transient|volatile)\s+)*"
METHOD = re.compile(r"^\s+(?P<mods>" + MOD + r")(?P<tp><.+?>\s+)?(?P<ret>[\w.$<>\[\]?, &]+?)\s+(?P<name>\w+)\((?P<params>.*?)\)(?P<thr>\s+throws\s+[\w.$, ]+)?;$")


def javap(fqcn):
    return subprocess.run(["javap", "-p", "-cp", JAR, fqcn], capture_output=True, text=True, check=True).stdout.splitlines()


def split_params(s):
    out, depth, cur = [], 0, ""
    for ch in s:
        if ch == "<": depth += 1
        elif ch == ">": depth -= 1
        if ch == "," and depth == 0:
            out.append(cur.strip()); cur = ""
        else:
            cur += ch
    if cur.strip(): out.append(cur.strip())
    return out


def src(t):
    return t.replace("$", ".")


def default_expr(ret):
    if ret == "void": return None
    if ret == "boolean": return "false"
    if ret in ("int", "short", "byte", "char", "long", "float", "double"): return "0"
    return "null"


FINAL_IN_ANCESTORS = set()
SUPER_METHODS = {}   # (name, param types) -> is_abstract, nearest ancestor wins


def collect_super_methods(sup):
    """Non-private instance methods of the stub ancestors: a base forwards to super.m() instead of hiding it with a default."""
    while sup and sup != "java.lang.Object":
        for line in javap(sup):
            m = METHOD.match(line)
            if not m: continue
            mods = m["mods"].split()
            if "private" in mods or "static" in mods: continue
            key = (m["name"], tuple(re.sub(r"<.*?>", "", p) for p in split_params(m["params"])))
            SUPER_METHODS.setdefault(key, "abstract" in mods)
        sup, _, _ = header_info(sup)



def collect_finals(sup):
    """Methods the stub marks final in the base's ancestors: the generated base must not override them."""
    while sup and sup != "java.lang.Object":
        for line in javap(sup):
            m = METHOD.match(line)
            if m and "final" in m["mods"].split() and "static" not in m["mods"].split():
                FINAL_IN_ANCESTORS.add((m["name"], tuple(re.sub(r"<.*?>", "", p) for p in split_params(m["params"]))))
        sup, _, _ = header_info(sup)


def methods(fqcn, want_abstract_only=False):
    """Yield (match, modifiers, params); synthetic bridge overloads (e.g. compareTo(Object)) are dropped."""
    items = list(_methods(fqcn))
    for m, mods, params in items:
        if any(p == "java.lang.Object" for p in params) and any(
                o[0]["name"] == m["name"] and len(o[2]) == len(params) and o[2] != params for o in items) \
                and m["name"] in ("compareTo", "equals", "apply", "accept", "test", "compare"):
            if m["name"] == "equals": yield m, mods, params
            continue
        yield m, mods, params


def _methods(fqcn):
    seen = set()
    for line in javap(fqcn):
        m = METHOD.match(line)
        if not m: continue
        mods = m["mods"].split()
        if "private" in mods: continue
        if "static" in mods and mode != "defaults": continue
        if "public" not in mods and "protected" not in mods and "abstract" not in mods and "default" not in mods:
            continue
        params = split_params(m["params"])
        key = (m["name"], tuple(re.sub(r"<.*?>", "", p) for p in params))
        if key in seen or key in FINAL_IN_ANCESTORS: continue
        seen.add(key)
        yield m, mods, params


def render(m, mods, params, mode):
    vis = "protected" if "protected" in mods else "public"
    tp = m["tp"] or ""
    ret = src(m["ret"].strip())
    plist = ", ".join(f"{src(p)} p{i}" if not p.endswith("...") else f"{src(p)} p{i}" for i, p in enumerate(params))
    thr = src(m["thr"] or "")
    args = ", ".join(f"p{i}" for i in range(len(params)))
    static = "static " if "static" in mods else ""
    head = f"    {vis} {static}{src(tp)}{ret} {m['name']}({plist}){thr} "
    d = default_expr(ret)
    key = (m["name"], tuple(re.sub(r"<.*?>", "", p) for p in params))
    if mode == "defaults" and not static and not params and ret == "android.content.res.Resources.Theme" and m["name"] in ("getTheme", "newTheme"):
        fn = "theme" if m["name"] == "getTheme" else "newTheme"
        return head + f"{{ return (android.content.res.Resources.Theme) com.xoeris.raven.res.ThemeBridge.{fn}(this); }}\n"
    if mode == "defaults" and not static and SUPER_METHODS.get(key) is False:
        call = f"super.{m['name']}({args})"
        return head + ("{ " + call + "; }\n" if ret == "void" else "{ return " + (call if default_expr(ret) in ("false", "0") else f"({ret}) {call}") + "; }\n")
    if mode == "delegate":
        call = f"b.{m['name']}({args})"
        if ret == "void":
            return head + f"{{ android.content.Context b = getBaseContext(); if (b != null) {call}; }}\n"
        return head + f"{{ android.content.Context b = getBaseContext(); return b != null ? {call} : {d}; }}\n"
    return head + ("{ }\n" if d is None else f"{{ return {d}; }}\n")


def header_info(fqcn):
    """(superFQCN or None, [interfaces], is_interface) from the first javap line."""
    first = next(l for l in javap(fqcn) if "class " in l or "interface " in l)
    sup = re.search(r"\bextends ([\w.$]+)", first)
    impls = re.search(r"\bimplements ([^{]+)\{", first)
    ifaces = split_params(impls.group(1)) if impls else []
    return (sup.group(1) if sup else None), [i.strip() for i in ifaces], " interface " in first


FIELD = re.compile(r"^\s+(?P<mods>(?:(?:public|protected|static|final|volatile|transient)\s+)*)(?P<type>[\w.$<>\[\]?, &]+?)\s+(?P<name>\w+)(?:\s*=\s*(?P<val>.+?))?;$")


def fields(fqcn):
    """Public/protected fields of a stub class: constants keep their values, instance fields are redeclared."""
    out = []
    lines = subprocess.run(["javap", "-p", "-constants", "-cp", JAR, fqcn], capture_output=True, text=True, check=True).stdout.splitlines()
    for line in lines:
        if "(" in line: continue
        m = FIELD.match(line)
        if not m: continue
        mods = m["mods"].split()
        if "public" not in mods and "protected" not in mods: continue
        t = src(m["type"].strip())
        if "static" in mods:
            if "final" in mods and m["val"] is not None:
                out.append(f"    {' '.join(mods)} {t} {m['name']} = {m['val']};\n")
        else:
            out.append(f"    {' '.join(x for x in mods if x != 'final')} {t} {m['name']};\n")
    return "".join(out) + ("\n" if out else "")


def ctors(fqcn):
    """[(param types)] for the public/protected constructors of a stub class."""
    out = []
    for line in javap(fqcn):
        m = re.match(r"^\s+(?:public|protected)\s+" + re.escape(fqcn) + r"\((.*?)\)(?:\s+throws [\w.$, ]+)?;$", line)
        if m: out.append([src(p) for p in split_params(m.group(1))])
    return out


def default_arg(t):
    return "false" if t == "boolean" else "0" if t in ("int", "short", "byte", "char", "long", "float", "double") else f"({t}) null"


def base_ctors(fqcn, sup, name):
    """Base constructors mirror the stub class's own, forwarding to an identical super constructor when there is one, else
    calling the smallest super constructor with defaults. Returns None when the super has no accessible constructor."""
    sup_ctors = [] if not sup or sup == "java.lang.Object" else ctors(sup)
    if sup and sup != "java.lang.Object" and not sup_ctors: return None
    own = ctors(fqcn)
    if [] not in own: own = [[]] + own   # hand-written subclasses rely on an implicit super()
    out = ""
    for params in own:
        names = [f"p{i}" for i in range(len(params))]
        decl = ", ".join(f"{t} {n}" for t, n in zip(params, names))
        if not sup_ctors: call = ""
        elif params in sup_ctors: call = f"super({', '.join(names)});"
        else:
            best = min(sup_ctors, key=len)
            call = f"super({', '.join(default_arg(t) for t in best)});"
        out += f"    protected {name}({decl}) {{ {call} }}\n"
    return out + "\n"


def main():
    global mode
    if sys.argv[2] == "auto":
        out, _, fqcn = sys.argv[1:4]
        name = fqcn.split(".")[-1] + "Base"
        sup, ifaces, _is_iface = header_info(fqcn)
        mode = "defaults"
        flatten = []
        call = base_ctors(fqcn, sup, name)
        while call is None:            # inaccessible super: fold its methods/interfaces into this base, extend its super
            flatten.append(sup)
            sup, more, _ = header_info(sup)
            ifaces = ifaces + more
            call = base_ctors(fqcn, sup, name)
        auto_ctor = call
        collect_finals(sup)
        collect_super_methods(sup)
        sup = sup or "java.lang.Object"
        ifaces = list(dict.fromkeys(ifaces))
    else:
        out, mode, fqcn, name, sup, *ifaces = sys.argv[1:]
        auto_ctor = None
        if mode == "defaults": collect_super_methods(sup)
    pkg_dir = os.path.join(out, "com/xoeris/raven/gen")
    os.makedirs(pkg_dir, exist_ok=True)
    body, sigs = [], set()
    ctx_sigs = {(m["name"], len(ps)) for m, _, ps in methods("android.content.Context")} if mode == "delegate" else None
    def add(cls):
        for m, mods, params in methods(cls):
            if ctx_sigs is not None and (m["name"], len(params)) not in ctx_sigs: continue
            sig = (m["name"], tuple(re.sub(r"<.*?>", "", p) for p in params))
            if sig in sigs: continue
            sigs.add(sig)
            body.append(render(m, mods, params, mode))
    add(fqcn)
    for f in (flatten if sys.argv[2] == "auto" else []): add(f)
    for i in ifaces:
        raw = re.sub(r"<.*>", "", i)
        if not raw.startswith("java."): add(raw)   # JDK interfaces: the hand-written class implements them itself
    impl = f" implements {', '.join(src(i) for i in ifaces)}" if ifaces else ""
    ctor_args = {"android.content.ContextWrapper": "null", "android.content.res.Resources": "null, null, null"}
    ctor = f"    protected {name}() {{ super({ctor_args[sup]}); }}\n\n" if sup in ctor_args else ""
    if auto_ctor is not None: ctor = fields(fqcn) + auto_ctor
    abstract_base = "    public abstract android.content.Context getBaseContext();\n\n" if mode == "delegate" else ""
    text = (f"// GENERATED by tools/shimgen/shimgen.py from the SDK stub signatures. Do not edit.\n"
            f"package com.xoeris.raven.gen;\n\n@SuppressWarnings({{\"unchecked\", \"rawtypes\"}})\n"
            f"public abstract class {name} extends {src(sup)}{impl} {{\n{abstract_base}{ctor}" + "\n".join(body) + "}\n")
    with open(os.path.join(pkg_dir, name + ".java"), "w") as f: f.write(text)
    print(f"{name}: {len(body)} methods")


main()
