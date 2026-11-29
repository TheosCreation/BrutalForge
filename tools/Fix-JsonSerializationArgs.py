import re, pathlib

files=['Engine/BrutalForge.Runtime/UI/Text.cs','Engine/BrutalForge.Runtime/UI/Toggle.cs',
       'Engine/BrutalForge.Runtime/UI/Slider.cs','Engine/BrutalForge.Runtime/UI/Image.cs',
       'Engine/BrutalForge.Runtime/UI/Button.cs']

def convert(match):
    inner=match.group(1)
    strs=re.findall(r'"([^"]*)"', inner)
    # named args like AssetType = "Engine.Sprite" or Options = "left|center|right"
    named=re.findall(r'(\w+)\s*=\s*"([^"]*)"', inner)
    parts=[]
    if len(strs)>=1: parts.append('Type = "%s"' % strs[0])
    if len(strs)>=2: parts.append('Default = "%s"' % strs[1])
    if len(strs)>=3: parts.append('Name = "%s"' % strs[2])
    for k,v in named:
        if k not in ('Type','Default','Name'):
            parts.append('%s = "%s"' % (k,v))
    # AssetType without quotes? handle AssetType = "Engine.Sprite" already captured above
    return '[JsonSerialization(' + ', '.join(parts) + ')]'

for f in files:
    p=pathlib.Path(f)
    s=p.read_text()
    s=re.sub(r'\[JsonSerialization\(([^]]*)\)\]', convert, s)
    p.write_text(s)
print('done')