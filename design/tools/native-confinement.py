#!/usr/bin/env python3
"""Writes design/data/native-confinement.json from the overnight DN0113 findings (native-confinement-findings.md), for
native-confinement.html: one entry per finding with assembly, class, member, kind, type, reasons and fileLine.

A finding can carry two reasons (a field: not created here; not released in Dispose), so it has a list of reasons; the
markdown's "Counts by why" counts each reason once per finding, and so does the check below. A native callback finding
counts only as "callback signature" (the markdown counts it there, not under "not a private field").
The script fails unless the totals equal the markdown's own tables (kind x assembly, and by reason).
Run: python3 -I design/tools/native-confinement.py
"""
import json, os, re, sys

HERE = os.path.dirname(os.path.abspath(__file__))
SOURCE = os.path.expanduser(
    '~/.claude/projects/-Users-timothystockstill-code-macos-denice-denice/overnight/native-confinement-findings.md')
OUT = os.path.join(os.path.dirname(HERE), 'data', 'native-confinement.json')

KINDS = {'field': 'field', 'property': 'property', 'parameter': 'parameter', 'return type': 'return',
         'record member': 'record member', 'interface member': 'interface member', 'base type': 'base type'}
# Reason as the markdown's "Counts by why" names it -> the label the page uses.
REASONS = {'not a private field (signature)': 'not a private field', 'native callback signature': 'callback signature',
           'not released in Dispose': 'not released in Dispose', 'not created here': 'not created by its own native call'}
FINDING = re.compile(r'^- `(?P<at>[^`]+)` (?P<kind>[a-z ]+?) `(?P<member>[^`]+)` : `(?P<type>[^`]+)`: (?P<why>.*)$')


def fail(msg):
    sys.exit('native-confinement.py: ' + msg)


def reasons_of(why):
    if 'a native callback ([UnmanagedCallersOnly]) is not a P/Invoke declaration' in why:
        return ['callback signature']
    out = []
    if 'only a private field of the one class that creates and releases it may hold a native value' in why:
        out.append('not a private field')
    if why.startswith('not created here') or '; not created here' in why:
        out.append('not created by its own native call')
    if 'not released in Dispose' in why:
        out.append('not released in Dispose')
    if not out:
        fail(f'unknown reason: {why}')
    return out


def table(lines, title):
    """The rows of the markdown table under the heading `title`: [[cell, ...], ...] (header and rule skipped)."""
    at = lines.index(title)
    rows = []
    for line in lines[at + 1:]:
        if line.startswith('|'):
            rows.append([c.strip().strip('*') for c in line.strip().strip('|').split('|')])
        elif rows:
            break
    return rows[0], rows[2:]


def main():
    lines = open(SOURCE, encoding='utf-8').read().split('\n')
    findings, assembly, cls = [], None, None
    for line in lines:
        if line.startswith('### '):
            assembly, cls = line[4:].strip(), None
        elif line.startswith('#### '):
            cls = re.sub(r'\s*\(\d+\)\s*$', '', line[5:].strip())
        elif line.startswith('- `'):
            m = FINDING.match(line)
            if not m or not assembly or not cls:
                fail(f'cannot read: {line}')
            kind = KINDS.get(m['kind'])
            if not kind:
                fail(f'unknown kind {m["kind"]!r}: {line}')
            findings.append({'assembly': assembly, 'class': cls, 'member': m['member'], 'kind': kind, 'type': m['type'],
                             'reasons': reasons_of(m['why']), 'fileLine': m['at'], 'message': m['why']})

    # The markdown's own totals: kind x assembly, then by reason; each must equal what was read.
    head, rows = table(lines, '## Counts by kind and assembly')
    kinds = [KINDS[h] for h in head[1:-1]]
    for row in rows:
        asm, cells, total = row[0], [int(c) for c in row[1:-1]], int(row[-1])
        mine = [f for f in findings if asm == 'all' or f['assembly'] == asm]
        if len(mine) != total:
            fail(f'{asm}: {len(mine)} findings read, the markdown says {total}')
        for k, n in zip(kinds, cells):
            got = sum(1 for f in mine if f['kind'] == k)
            if got != n:
                fail(f'{asm} {k}: {got} read, the markdown says {n}')
    _, rows = table(lines, '## Counts by why')
    by_reason = {}
    for why, n in rows:
        label = REASONS.get(why) or fail(f'unknown reason row {why!r}')
        got = sum(1 for f in findings if label in f['reasons'])
        if got != int(n):
            fail(f'{why}: {got} read, the markdown says {n}')
        by_reason[label] = got
    classes = len({(f['assembly'], f['class']) for f in findings})
    headings = sum(1 for line in lines if line.startswith('#### '))
    if classes != headings:
        fail(f'{classes} classes read, the markdown has {headings} class headings')

    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    json.dump({'rule': 'DN0113', 'generatedBy': 'design/tools/native-confinement.py',
               'source': 'overnight/native-confinement-findings.md', 'findings': len(findings), 'classes': classes,
               'byReason': by_reason, 'items': findings}, open(OUT, 'w', encoding='utf-8'), indent=1)
    print(f'wrote {OUT}: {len(findings)} findings in {classes} classes; by reason {by_reason}')


if __name__ == '__main__':
    main()
