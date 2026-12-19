#!/usr/bin/env python3
"""Writes design/data/callback-handoffs.json from the DN0117 (callback hand-off) results of a three-RID build.

Input: a folder with one subfolder per RID (osx-arm64, win-x64, linux-x64), each holding one SARIF log per production
project, named <Assembly>.sarif, written by
  dotnet build src/<Assembly>/<Assembly>.csproj -c Release --no-dependencies --no-incremental
    -p:DenicePlatformRid=<rid> -p:ErrorLog=<folder>/<rid>/<Assembly>.sarif
DN0117 is Info (report only), so it is read from the SARIF logs. One entry per callback parameter (or native return) per
OS, with its classification (a-d, or ? when the check could not classify it), the receivers it reaches raw, the uses the
check saw, and file:line. Each receiver carries its own classification: (d) outside the owner, (c) a method of the owner. Counts are per classification, per assembly and per class, per OS and over all OSes (an entry
counted once per distinct assembly/class/callback/parameter).
The script fails on any DN0117 message it cannot read, and on a RID folder with no SARIF logs.
Run: python3 -I design/tools/callback-handoffs.py <sarif-folder> <repo-root>
"""
import json, os, re, sys
from collections import Counter, defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(os.path.dirname(HERE), 'data', 'callback-handoffs.json')
RIDS = {'osx-arm64': 'macOS', 'win-x64': 'Windows', 'linux-x64': 'Linux'}
LETTERS = ['a', 'b', 'c', 'd', '?']
LABELS = {'a': 'stays at the boundary', 'b': 'converted to a managed value', 'c': 'kept inside owner, not converted',
          'd': 'leaks to managed code', '?': 'not classified'}
MESSAGE = re.compile(r"^(?P<place>parameter|return) '(?P<name>[^']+)' \((?P<type>.+)\) of callback '(?P<callback>[^']+)': "
                     r"\((?P<letter>[abcd?])\) (?P<label>[^|]+?) \| receivers: (?P<receivers>.*?) \| uses: (?P<uses>.*)$")
RECEIVER = re.compile(r'^(.+) \(([cd])\)$')


def fail(msg):
    sys.exit('callback-handoffs.py: ' + msg)


def results(sarif):
    """(message, uri, line) for every DN0117 result in a SARIF 1.0 or 2.1 log."""
    log = json.load(open(sarif, encoding='utf-8-sig'))
    for run in log.get('runs', []):
        for result in run.get('results', []):
            if result.get('ruleId') != 'DN0117':
                continue
            message = result.get('message')
            message = message.get('text') if isinstance(message, dict) else message
            location = (result.get('locations') or [{}])[0]
            physical = location.get('physicalLocation') or {}
            uri = (physical.get('artifactLocation') or {}).get('uri') or (location.get('resultFile') or {}).get('uri') or ''
            region = physical.get('region') or (location.get('resultFile') or {}).get('region') or {}
            yield message, uri, region.get('startLine', 0)


def relative(uri, repo):
    path = re.sub(r'^file://', '', uri)
    return os.path.relpath(path, repo) if path.startswith('/') else path


def counts(items):
    by_letter = Counter(i['classification'] for i in items)
    by_assembly, by_class = defaultdict(Counter), defaultdict(Counter)
    for i in items:
        by_assembly[i['assembly']][i['classification']] += 1
        by_class[i['assembly'] + '.' + i['class']][i['classification']] += 1
    full = lambda c: {k: c.get(k, 0) for k in LETTERS} | {'total': sum(c.values())}
    callbacks = {(i['assembly'], i['callback']) for i in items}
    flagged = lambda letter: {(i['assembly'], i['callback']) for i in items if i['classification'] == letter}
    return {
        'callbacks': len(callbacks),
        'values': len(items),
        'callbacksWithC': len(flagged('c')),
        'callbacksWithD': len(flagged('d')),
        'byClassification': full(by_letter),
        'byAssembly': {k: full(v) for k, v in sorted(by_assembly.items())},
        'byClass': {k: full(v) for k, v in sorted(by_class.items())},
    }


def main():
    if len(sys.argv) != 3:
        fail('usage: callback-handoffs.py <sarif-folder> <repo-root>')
    folder, repo = sys.argv[1], os.path.abspath(os.path.expanduser(sys.argv[2]))
    items, built = [], {}
    for rid, os_name in RIDS.items():
        logs = sorted(f for f in os.listdir(os.path.join(folder, rid)) if f.endswith('.sarif'))
        if not logs:
            fail(f'no SARIF logs for {rid}')
        built[rid] = [f[:-len('.sarif')] for f in logs]
        for log in logs:
            assembly = log[:-len('.sarif')]
            for message, uri, line in results(os.path.join(folder, rid, log)):
                m = MESSAGE.match(message or '')
                if not m:
                    fail(f'cannot read: {message}')
                if LABELS[m['letter']] != m['label']:
                    fail(f'label does not match the letter: {message}')
                owner, _, callback = m['callback'].rpartition('.')
                receivers = [] if m['receivers'] == 'none' else [RECEIVER.match(r).groups() for r in m['receivers'].split(' ; ')]
                items.append({'os': os_name, 'rid': rid, 'assembly': assembly, 'class': owner, 'callback': m['callback'],
                              'parameter': m['name'] if m['place'] == 'parameter' else '(return)', 'type': m['type'],
                              'classification': m['letter'], 'label': m['label'],
                              'receiver': ' ; '.join(name for name, _ in receivers),
                              'receivers': [{'name': name, 'classification': letter} for name, letter in receivers],
                              'uses': m['uses'].split(' ; '),
                              'fileLine': f'{relative(uri, repo)}:{line}'})
    items.sort(key=lambda i: (i['assembly'], i['class'], i['callback'], i['fileLine'], i['parameter'], i['rid']))

    key = lambda i: (i['assembly'], i['callback'], i['parameter'], i['fileLine'])
    distinct = list({key(i): i for i in items}.values())
    receivers = defaultdict(list)
    for i in distinct:
        for r in i['receivers']:
            receivers[(r['classification'], r['name'])].append({'callback': i['callback'], 'parameter': i['parameter'], 'fileLine': i['fileLine']})
    data = {
        'rule': 'DN0117',
        'generatedBy': 'design/tools/callback-handoffs.py',
        'classifications': LABELS,
        'built': built,
        'all': counts(distinct),
        'perOs': {RIDS[rid]: counts([i for i in items if i['rid'] == rid]) for rid in RIDS},
        'receiversOutsideOwner': [{'receiver': r, 'from': v} for (c, r), v in sorted(receivers.items()) if c == 'd'],
        'receiversInsideOwner': [{'receiver': r, 'from': v} for (c, r), v in sorted(receivers.items()) if c == 'c'],
        'notClassified': [i for i in distinct if i['classification'] == '?'],
        'items': items,
    }
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    json.dump(data, open(OUT, 'w', encoding='utf-8'), indent=1)
    a = data['all']
    print(f"wrote {OUT}: {a['callbacks']} callbacks, {a['values']} native values; {a['byClassification']}")


if __name__ == '__main__':
    main()
