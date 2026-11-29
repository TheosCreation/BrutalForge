import re, pathlib

ROOT = pathlib.Path("Engine/BrutalForge.Runtime")
injected_summary_re = re.compile(r'^(\s*)/// <summary>([A-Z][a-zA-Z0-9]*(?: [A-Z][a-zA-Z0-9]*)*)\.</summary>\s*$')
injected_remarks_re = re.compile(r'^(\s*)/// <remarks>Full reference: <seealso href="[^"]+">Open in Script Reference</seealso>\.</remarks>\s*$')

for cs in ROOT.rglob("*.cs"):
    lines = cs.read_text(encoding="utf-8").splitlines(keepends=True)
    out = []
    i = 0
    n = len(lines)
    removed = 0
    while i < n:
        if i + 1 < n and injected_summary_re.match(lines[i]) and injected_remarks_re.match(lines[i+1]):
            # check if there's an original summary above (in contiguous /// block before i)
            j = i - 1
            while j >= 0 and lines[j].strip().startswith("///"):
                j -= 1
            # lines[j+1 .. i-1] are the preceding /// block
            preceding = "".join(lines[j+1:i])
            has_original_summary = "/// <summary" in preceding and "/// <summary>" in preceding or "<summary>" in preceding
            # more precise: preceding block contains a summary element different from the injected one
            has_original = "/// <summary" in preceding and preceding.strip() != ""
            # ensure preceding is not empty and contains summary
            if has_original:
                # remove injected block
                removed += 1
                i += 2
                continue
        out.append(lines[i])
        i += 1
    if removed:
        cs.write_text("".join(out), encoding="utf-8")
        print(f"cleaned {removed} from {cs}")
print("done")