#!/usr/bin/env python3
"""Writes design/subsystem-map.json: for every source file of the proposed namespace map, the subsystem tag of
assemblies-architecture-proposed-bare.html it falls under (or none), for assemblies-types.html.

Reads only:
  (a) the overnight namespace map's mapping.csv: per file its assembly, proposed namespace, subsystem and part;
  (b) design/assemblies-architecture-proposed-bare.html: which tags each assembly box draws (the layout is locked).
The tags on the bare page were labelled by hand, so TAGS below says which (assembly, namespace) each drawn tag stands
for. The script fails when a TAGS label is not drawn in that assembly's box, and lists namespaces that have no drawn
tag (their files count as "no tag drawn" on the page, never dropped).
Run: python3 -I design/tools/subsystem-map.py
"""
import csv, json, os, sys
from html.parser import HTMLParser

HERE = os.path.dirname(os.path.abspath(__file__))
DESIGN = os.path.dirname(HERE)
MAPPING = os.path.expanduser(
    '~/.claude/projects/-Users-timothystockstill-code-macos-denice-denice/overnight/namespace-map/mapping.csv')
BARE = os.path.join(DESIGN, 'assemblies-architecture-proposed-bare.html')
OUT = os.path.join(DESIGN, 'subsystem-map.json')

# HAND-KEPT: (assembly, namespace after the assembly name) -> the tag label drawn in that assembly's box on the bare page.
X = 'Denice.CrossPlatform'
TAGS = {}
def tags(asm, pairs):
    for ns, lab in pairs.items():
        TAGS[(asm, ns)] = lab
tags('Denice.Composition', {'ServiceLocator': 'Service Locator'})
tags('Denice.Runtime', {'Recording.RunRecording': 'Run recording', 'Diagnostics.Launch': 'Diagnostics launch',
                        'Updates.UpdateProgress': 'Update progress'})
tags('Denice.Engine', {'WebServer': 'Web server', 'WebServer.ScreenChannel': 'Screen Channel',
                       'WebServer.ScreenProtocol': 'Screen Protocol', 'Diagnostics': 'Diagnostics',
                       'Diagnostics.MachineFacts': 'Machine facts'})
tags('Denice.Scripting', {'Diagnostics.Actions': 'Diagnostics actions', 'ScriptEngine': 'Script engine',
                          'DiagnosticsLanguage': 'Diagnostics Language', 'ScriptActions': 'Script actions'})
# The bare page draws one Settings tag; the map splits it into Catalog, History and Providers.
tags('Denice.Settings', {'Catalog': 'Settings', 'History': 'Settings', 'Providers': 'Settings'})
tags('Denice.Updates', {'Settings.Declarations': 'Settings declarations', 'UpdateCheck': 'Update check',
                        'Download': 'Download', 'SignatureCheck': 'Signature check',
                        'VersionInstall': 'Version install', 'LoaderHandoff': 'Loader handoff'})
tags('Denice.Desktop', {'WebEngine': 'WebEngine', 'WebEngine.Graphics': 'WebEngine.Graphics',
                        'Video.Compositor': 'Video compositor', 'Orb': 'Orb', 'Recording': 'Recording',
                        'Settings.Declarations': 'Settings declarations', 'WebAudio.Mixer': 'WebAudio mixer'})
tags(X, {'WebAudio.Helpers': 'WebAudio helpers', 'FileSystem': 'File system'})
OS_TAGS = {'WebEngine.Host': 'WebEngine host', 'WebEngine.Graphics': 'WebEngine.Graphics',
           'Video.Window': 'Video window', 'Orb.ReduceMotion': 'Orb reduce motion',
           'Recording.Encoder': 'Recording encoder', 'Diagnostics.MachineFacts': 'Machine facts',
           'Updates.SignatureCheck': 'Signature check', 'WebAudio.Capture': 'WebAudio capture',
           'WebAudio.AudioMixerOutput': 'Audio Mixer Output', 'WebAudio.PageSpeech': 'Page speech',
           'FileSystem': 'File system'}
NATIVE_TAGS = {'WebEngine.Graphics': 'WebEngine.Graphics', 'Video.Gpu': 'Video GPU',
               'Recording.VideoEncoding': 'Video encoding', 'WebAudio.Hooks': 'WebAudio hooks'}
# Shared by the three OS boxes: an OS box gets only the labels it draws (Page speech is Linux only; Signature check is
# not drawn for Linux). Each label must be drawn in at least one of them.
SHARED = [([f'{X}.{o}' for o in ('Windows', 'MacOS', 'Linux')], OS_TAGS),
          ([f'{X}.{o}.Native' for o in ('Windows', 'MacOS', 'Linux')], NATIVE_TAGS)]
tags(f'{X}.Posix', {'FileSystem': 'File system'})
# END OF HAND-KEPT BLOCK


class Boxes(HTMLParser):
    """Each assembly box (.asm) with its name (.an) and the tag labels (.sx) drawn directly in it."""
    def __init__(self):
        super().__init__()
        self.open, self.boxes, self.stack, self.buf = [], [], [], None
    def handle_starttag(self, tag, attrs):
        if tag not in ('div', 'span'):
            return
        cls = (dict(attrs).get('class') or '').split()
        kind = next((k for k in ('asm', 'an', 'sx') if k in cls), None)
        self.stack.append(kind)
        if kind == 'asm':
            self.boxes.append([None, []])
            self.open.append(self.boxes[-1])
        elif kind:
            self.buf = ''
    def handle_endtag(self, tag):
        if tag not in ('div', 'span') or not self.stack:
            return
        kind = self.stack.pop()
        if kind == 'asm':
            self.open.pop()
        elif kind == 'an':
            self.open[-1][0] = self.buf.strip()
        elif kind == 'sx':
            self.open[-1][1].append(self.buf.strip())
        if kind in ('an', 'sx'):
            self.buf = None
    def handle_data(self, data):
        if self.buf is not None:
            self.buf += data


def drawn_tags():
    """{assembly: set of tag labels} as the bare page draws them (names without 'Denice.' get it back)."""
    p = Boxes()
    p.feed(open(BARE, encoding='utf-8').read())
    out = {}
    for name, labels in p.boxes:
        full = name if name.startswith(('Denice.', 'denice-')) else 'Denice.' + name
        out.setdefault(full, set()).update(labels)
    return out


def main():
    drawn = drawn_tags()
    for assemblies, table in SHARED:
        for ns, lab in table.items():
            on = [a for a in assemblies if lab in drawn.get(a, set())]
            if not on:
                sys.exit(f'subsystem-map.py: shared label "{lab}" is drawn in none of {assemblies}')
            for a in on:
                TAGS[(a, ns)] = lab
    for (asm, ns), lab in TAGS.items():
        if lab not in drawn.get(asm, set()):
            sys.exit(f'subsystem-map.py: TAGS names "{lab}" in {asm}, but the bare page draws no such tag there')
    files, undrawn = {}, {}
    for row in csv.DictReader(open(MAPPING, encoding='utf-8')):
        asm, ns = row['assembly'], row['new_namespace']
        rest = ns[len(asm) + 1:] if ns.startswith(asm + '.') else ''
        lab = TAGS.get((asm, rest))
        if lab is None and row['subsystem']:
            undrawn.setdefault((asm, ns), 0)
            undrawn[(asm, ns)] += 1
        files[row['file']] = {'assembly': asm, 'namespace': ns, 'subsystem': row['subsystem'] or None,
                              'part': row['part'] or None, 'tag': lab}
    used = {(f['assembly'], f['tag']) for f in files.values() if f['tag']}
    never = sorted(f'{a}: {t}' for a, ts in drawn.items() if a.startswith('Denice.') for t in ts if (a, t) not in used)
    json.dump({'generatedBy': 'design/tools/subsystem-map.py', 'from': 'overnight/namespace-map/mapping.csv',
               'files': dict(sorted(files.items())),
               'undrawnNamespaces': [{'assembly': a, 'namespace': n, 'files': c} for (a, n), c in sorted(undrawn.items())],
               'tagsWithNoFiles': never},
              open(OUT, 'w', encoding='utf-8'), indent=1)
    print(f'wrote {OUT}: {len(files)} files')
    for (a, n), c in sorted(undrawn.items()):
        print(f'  no drawn tag: {n} ({c} files)')
    for t in never:
        print(f'  drawn tag with no mapped file: {t}')


if __name__ == '__main__':
    main()
