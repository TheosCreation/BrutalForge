import re, pathlib

def split_top_level(s):
    parts=[]; cur=[]; dp=0; db=0
    for ch in s:
        if ch=='(':
            dp+=1; cur.append(ch)
        elif ch==')':
            dp-=1; cur.append(ch)
        elif ch=='{':
            db+=1; cur.append(ch)
        elif ch=='}':
            db-=1; cur.append(ch)
        elif ch==';' and dp==0 and db==0:
            cur.append(ch); parts.append(''.join(cur).strip()); cur=[]
        else:
            cur.append(ch)
    if cur:
        r=''.join(cur).strip()
        if r: parts.append(r)
    return parts

for cs in pathlib.Path('Engine/BrutalForge.Runtime').rglob('*.cs'):
    lines=cs.read_text(encoding='utf-8').splitlines(keepends=True)
    out=[]; i=0; n=len(lines); changed=False
    while i<n:
        line=lines[i]
        stripped=line.strip()
        # candidate: not a control header, has >=2 top-level semicolons, and next non-empty line is '}'
        j=i+1
        while j<n and lines[j].strip()=='':
            j+=1
        next_is_close = j<n and lines[j].strip()=='}'
        if (not re.match(r'\s*(if|for|foreach|while|using|lock|switch|try|catch|finally)\s*\(', stripped)
            and stripped.count(';')>=2 and next_is_close):
            indent=line[:len(line)-len(line.lstrip())]
            stmts=split_top_level(stripped)
            if len(stmts)>=2:
                for st in stmts:
                    out.append(indent+st+('\n' if not st.endswith('\n') else ''))
                # ensure newline
                if not out[-1].endswith('\n'):
                    out[-1]+='\n'
                changed=True
                i+=1
                continue
        out.append(line)
        i+=1
    if changed:
        cs.write_text(''.join(out), encoding='utf-8')
        print('updated', cs)
print('done')