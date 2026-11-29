import re, pathlib, sys

def reformat_line(line):
    s = line.rstrip('\n')
    stripped = s.lstrip()
    indent = s[:len(s)-len(stripped)]
    # skip if not a single-line block ending with }
    if not stripped.endswith('}'):
        return None
    # find control keyword
    m = re.match(r'(if|for|foreach|while|using|lock|switch|try|catch|finally)\s*\(', stripped)
    if not m:
        return None
    brace_idx = stripped.find('{')
    header = stripped[:brace_idx].rstrip()
    # find matching closing brace (last } on line)
    last_brace = stripped.rfind('}')
    if last_brace < brace_idx:
        return None
    body = stripped[brace_idx+1:last_brace]
    trailing = stripped[last_brace+1:].strip()
    if trailing:
        return None  # code after block, skip
    # skip if contains } else {
    if '} else' in body or '}else' in body:
        return None
    # split body into top-level statements
    stmts = []
    cur = []
    depth_paren = 0
    depth_brace = 0
    for ch in body:
        if ch == '(':
            depth_paren += 1
            cur.append(ch)
        elif ch == ')':
            depth_paren -= 1
            cur.append(ch)
        elif ch == '{':
            depth_brace += 1
            cur.append(ch)
        elif ch == '}':
            depth_brace -= 1
            cur.append(ch)
        elif ch == ';' and depth_paren == 0 and depth_brace == 0:
            cur.append(ch)
            stmt = ''.join(cur).strip()
            if stmt:
                stmts.append(stmt)
            cur = []
        else:
            cur.append(ch)
    if cur:
        rest = ''.join(cur).strip()
        if rest:
            stmts.append(rest)
    if len(stmts) < 2:
        return None  # only reformat multi-statement blocks
    # build output
    inner = indent + '    '
    out = [indent + header, indent + '{']
    for st in stmts:
        out.append(inner + st)
    out.append(indent + '}')
    return '\n'.join(out)

def process_text(text):
    lines = text.splitlines(keepends=True)
    out = []
    for line in lines:
        nl = '\n' if line.endswith('\n') else ''
        body = line[:-1] if line.endswith('\n') else line
        new = reformat_line(body)
        if new is not None:
            out.append(new + nl)
        else:
            out.append(line)
    return ''.join(out)

if __name__ == '__main__':
    target = sys.argv[1]
    p = pathlib.Path(target)
    if p.is_dir():
        for cs in p.rglob('*.cs'):
            t = cs.read_text(encoding='utf-8')
            nt = process_text(t)
            if nt != t:
                cs.write_text(nt, encoding='utf-8')
                print('updated', cs)
    else:
        t = p.read_text(encoding='utf-8')
        nt = process_text(t)
        if nt != t:
            p.write_text(nt, encoding='utf-8')
            print('updated', p)
        else:
            print('no changes', p)