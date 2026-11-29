"""Normalize executable engine types and explicitly preserved import metadata.

Rewrite only XML type attributes, without reformatting documents or changing IDs,
references, field values, or paths. Imported.* records preserve settings; they do
not claim that the original editor/package functionality runs in the native engine.
"""
from pathlib import Path
import re
import sys

TYPE_ATTRIBUTE=re.compile(r'''(\btype\s*=\s*)(["'])([^"']+)(\2)''')

def native_type(name):
    if name.startswith('UnityEngine.'):
        return 'Engine.'+name.removeprefix('UnityEngine.')
    if name=='Unity.AI.Navigation.NavMeshSurface':
        return 'Imported.NavigationSurface'
    for upstream,native in [('UnityEditor.Animations.','Imported.Animation.'),
                            ('UnityEditor.Audio.','Imported.Audio.'),
                            ('UnityEditor.','Imported.Editor.'),('Unity.','Imported.Package.')]:
        if name.startswith(upstream):
            return native+name.removeprefix(upstream)
    return name

def normalize(text):
    return TYPE_ATTRIBUTE.sub(lambda m:m[1]+m[2]+native_type(m[3])+m[4],text)

def main():
    root=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parent.parent/'Games'/'YoureHereAgain'/'Assets'/'Game'
    changed=0
    for path in root.rglob('*.xml'):
        before=path.read_bytes()
        encoding='utf-8-sig' if before.startswith(b'\xef\xbb\xbf') else 'utf-8'
        text=before.decode(encoding);after=normalize(text)
        if after!=text:
            path.write_bytes(after.encode(encoding));changed+=1
    print(f'Normalized native/imported type identifiers in {changed} XML files.')

if __name__=='__main__':
    main()
