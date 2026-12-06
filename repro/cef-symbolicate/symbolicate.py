#!/usr/bin/env python3
"""Issue #189 throwaway: symbolicate CEF frames of the crashing thread and the main thread with lldb.

usage: symbolicate.py <cef binary> <dSYM> <out dir> <report.ips>...
"""
import json, os, re, subprocess, sys

CEF = "Chromium Embedded Framework"


def load(path):
    # Some reports end without the body's closing brace (working run 47683882459's).
    body = open(path).read().split("\n", 1)[1].rstrip()
    try:
        return json.loads(body)
    except json.JSONDecodeError:
        return json.loads(body + "\n}")


def main():
    binary, dsym, out, reports = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
    os.makedirs(out, exist_ok=True)
    parsed = {}
    lookups = set()
    for r in reports:
        d = load(r)
        imgs = d["usedImages"]
        ci = [i for i, im in enumerate(imgs) if im.get("name") == CEF][0]
        threads = {"crashing": d["faultingThread"], "main": 0}
        parsed[r] = (d, imgs, ci, threads)
        for idx in threads.values():
            for n, fr in enumerate(d["threads"][idx]["frames"]):
                if fr["imageIndex"] == ci:
                    off = fr["imageOffset"] - (0 if n == 0 else 1)
                    lookups.add(off)

    # One lldb session: file address == image offset (dylib __TEXT vmaddr is 0).
    cmds = [f'target create --no-dependents "{binary}"', f'target symbols add "{dsym}"']
    order = sorted(lookups)
    for off in order:
        cmds.append(f"script print('@@@ {off:#x}')")
        cmds.append(f"image lookup -a {off:#x}")
    # Disassembly with source around the faulting pc and the frame-1 call site.
    d0, imgs0, ci0, th0 = next(iter(parsed.values()))
    frames0 = d0["threads"][th0["crashing"]]["frames"]
    pc = frames0[0]["imageOffset"]
    cmds.append("script print('@@@ DISASM')")
    cmds.append(f"disassemble -m -s {pc - 0x60:#x} -e {pc + 0x20:#x}")
    cmds.append(f"image lookup -v -a {pc:#x}")
    cmds.append(f"image lookup -v -a {frames0[1]['imageOffset'] - 1:#x}")
    cmds.append(f"image lookup -v -a {frames0[2]['imageOffset'] - 1:#x}")
    script = os.path.join(out, "lldb-cmds.txt")
    open(script, "w").write("\n".join(cmds) + "\n")
    res = subprocess.run(["lldb", "--batch", "-s", script], capture_output=True, text=True)
    raw = res.stdout + res.stderr
    open(os.path.join(out, "lldb-raw.txt"), "w").write(raw)

    sym = {}
    parts = re.split(r"^@@@ (0x[0-9a-f]+)$", raw.split("@@@ DISASM")[0], flags=re.M)
    for i in range(1, len(parts), 2):
        body = parts[i + 1]
        summ = [l.strip() for l in body.splitlines() if "Summary:" in l or l.strip().startswith(CEF)]
        text = " ".join(body.split("Summary:", 1)[1].split()) if "Summary:" in body else "?"
        sym[int(parts[i], 16)] = text
    open(os.path.join(out, "disasm.txt"), "w").write(raw.split("@@@ DISASM", 1)[-1])

    for r, (d, imgs, ci, threads) in parsed.items():
        lines = [f"# {os.path.basename(r)}", f"exception: {d['exception'].get('subtype')}",
                 f"CEF uuid {imgs[ci]['uuid']} base {imgs[ci]['base']:#x}", ""]
        for label, idx in threads.items():
            th = d["threads"][idx]
            lines.append(f"## {label} thread #{idx} {th.get('name', '')}")
            for n, fr in enumerate(th["frames"]):
                im = imgs[fr["imageIndex"]]
                name = im.get("name", "?")
                if fr["imageIndex"] == ci:
                    off = fr["imageOffset"] - (0 if n == 0 else 1)
                    lines.append(f"{n:3} CEF+{fr['imageOffset']:#x}  {sym.get(off, '?')}")
                else:
                    lines.append(f"{n:3} {name}  {fr.get('symbol', '')}+{fr.get('symbolLocation', '')}")
            lines.append("")
        open(os.path.join(out, os.path.basename(r) + ".txt"), "w").write("\n".join(lines))
        print("\n".join(lines))


main()
