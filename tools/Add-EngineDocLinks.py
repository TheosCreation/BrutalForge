import re, os, pathlib

ROOT = pathlib.Path("Engine/BrutalForge.Runtime")
SITE = "file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference"

type_re = re.compile(r'^(\s*)public\s+(sealed\s+|abstract\s+|static\s+|partial\s+|readonly\s+)*(class|struct|interface|enum|record)\s+(\w+)')
ns_re = re.compile(r'^\s*namespace\s+([\w.]+)')

def readable(name):
    # split PascalCase into words
    words = re.sub(r'([a-z])([A-Z])', r'\1 \2', name)
    words = re.sub(r'([A-Z]+)([A-Z][a-z])', r'\1 \2', words)
    return words.strip()

def url_for(ns, name):
    full = (ns + "." + name) if ns else name
    return f"{SITE}/{full}.html"

for cs in ROOT.rglob("*.cs"):
    text = cs.read_text(encoding="utf-8")
    lines = text.splitlines(keepends=True)
    # detect namespace
    ns = None
    for ln in lines:
        m = ns_re.match(ln)
        if m:
            ns = m.group(1)
            break
    if ns is None:
        # file-scoped? try 'namespace X;'
        for ln in lines:
            m = re.match(r'\s*namespace\s+([\w.]+)\s*;', ln)
            if m:
                ns = m.group(1); break
    if ns is None:
        continue

    out = []
    i = 0
    n = len(lines)
    while i < n:
        line = lines[i]
        m = type_re.match(line)
        if m and len(m.group(1)) <= 4:
            kind = m.group(3)
            name = m.group(4)
            indent = m.group(1)
            # check if previous non-empty line is a closing summary or summary present
            # find index of last non-empty line before i
            j = i - 1
            while j >= 0 and lines[j].strip() == "":
                j -= 1
            # collect contiguous /// block above
            block_start = j
            while block_start >= 0 and lines[block_start].strip().startswith("///"):
                block_start -= 1
            block = "".join(lines[block_start+1:j+1])
            has_summary = "/// <summary" in block
            window = "".join(lines[i:i+6])
            has_seealso = "Open in Script Reference" in (block + window)

            if not has_summary:
                desc = readable(name)
                link = url_for(ns, name)
                out.append(f"{indent}/// <summary>{desc}.</summary>\n")
                out.append(f"{indent}/// <remarks>Full reference: <seealso href=\"{link}\">Open in Script Reference</seealso>.</remarks>\n")
            elif not has_seealso:
                # find end of summary block to insert seealso after
                # if single-line summary, lines[j] contains </summary>
                if "/// </summary>" in lines[j] or "</summary>" in lines[j]:
                    # insert after j, but we're appending sequentially; handle by appending seealso now before current line
                    link = url_for(ns, name)
                    # ensure we don't duplicate: check lines[j+1]
                    next_line = lines[j+1] if j+1 < n else ""
                    if "Open in Script Reference" not in next_line:
                        out.append(f"{indent}/// <remarks>Full reference: <seealso href=\"{link}\">Open in Script Reference</seealso>.</remarks>\n")
                else:
                    # multi-line summary ending earlier; try to find closing summary line
                    k = j
                    while k >= 0 and "/// </summary>" not in lines[k]:
                        k -= 1
                    if k >= 0 and "Open in Script Reference" not in "".join(lines[k:k+3]):
                        link = url_for(ns, name)
                        # We've already appended lines up to i; need to insert after the closing summary line.
                        # Simpler: append seealso now (it'll land right before current decl, after summary block) - OK.
                        out.append(f"{indent}/// <remarks>Full reference: <seealso href=\"{link}\">Open in Script Reference</seealso>.</remarks>\n")
            out.append(line)
            i += 1
        else:
            out.append(line)
            i += 1

    new_text = "".join(out)
    if new_text != text:
        cs.write_text(new_text, encoding="utf-8")
        print("updated", cs)
print("done")