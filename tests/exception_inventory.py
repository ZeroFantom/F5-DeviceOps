"""Инвентарь обработчиков C#: текстовая эвристика, не Roslyn-анализ.
Сохраняет только файл, строку и классификацию, без текста исходников/секретов.
"""
import json
import re
from collections import Counter
from pathlib import Path
import argparse

ROOT = Path(__file__).resolve().parents[1]
# Preserve newlines and offsets while masking strings and comments.
TOKEN = re.compile(r'//[^\n]*|/\*[\s\S]*?\*/|"{3,}[\s\S]*?"{3,}|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'')
CATCH = re.compile(r'\bcatch\b\s*(?:\(\s*([^)]*)\))?')
def mask(source):
    return TOKEN.sub(lambda m: re.sub(r'[^\n]', ' ', m.group()), source)
def scan(path, source):
    clean = mask(source)
    for m in CATCH.finditer(clean):
        pos = m.end()
        while pos < len(clean) and clean[pos].isspace():
            pos += 1
        filtered = clean[pos:].startswith('when')
        if filtered:
            pos = clean.find('(', pos)
            if pos < 0:
                continue
            depth = 1
            pos += 1
            while pos < len(clean) and depth:
                depth += (clean[pos] == '(') - (clean[pos] == ')')
                pos += 1
        while pos < len(clean) and clean[pos].isspace():
            pos += 1
        if pos >= len(clean) or clean[pos] != '{':
            continue
        end = pos+1
        depth = 1
        while end < len(clean) and depth:
            depth += (clean[end] == '{') - (clean[end] == '}')
            end += 1
        body = clean[pos+1:end-1].strip()
        if not body:
            kind = 'empty'
        elif body == 'throw;':
            kind = 'rethrow'
        elif re.search(r'\b(?:LogWarning|LogError|LogCritical|Report|Record|AuditFailure)\s*\(', body):
            kind = 'diagnostic-candidate'
        else:
            kind = 'manual-review'
        yield dict(file=path,line=clean.count('\n',0,m.start())+1,kind=kind,
                   broad=not m.group(1) or bool(re.match(r'\s*(?:System\.)?Exception\b',m.group(1))),
                   filtered=filtered)

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    fixture = list(scan('fixture','try{}catch{/*ignored*/} try{}catch(IOException){throw;} try{}catch(Exception e) when (Check(e)){log.LogWarning("secret");}'))
    assert [x['kind'] for x in fixture] == ['empty','rethrow','diagnostic-candidate']
    rows = []
    for path in sorted((ROOT/'src').rglob('*.cs')):
        if {'obj','bin'} & set(path.relative_to(ROOT).parts):
            continue
        rows.extend(scan(path.relative_to(ROOT).as_posix(),path.read_text(encoding='utf-8-sig')))
    assert rows, 'No catch blocks found'
    report = {'classification':dict(Counter(r['kind'] for r in rows)),
              'broad':sum(r['broad'] for r in rows),'total':len(rows),'handlers':rows}
    if args.output:
        args.output.parent.mkdir(parents=True,exist_ok=True)
        args.output.write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    print(json.dumps({k:v for k,v in report.items() if k!='handlers'},ensure_ascii=False))
if __name__ == '__main__':
    main()
