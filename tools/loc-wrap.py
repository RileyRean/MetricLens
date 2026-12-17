#!/usr/bin/env python3
# Wraps user-visible string literals of viewer source files in Loc.T / Loc.F (see src/MetricLens.Core/Loc.cs).
# Used once to bring every viewer text under Loc; kept for code written without it (for example a branch merged later):
#   python3 tools/loc-wrap.py src/MetricLens/Views/NewPage.cs [more files]
# It wraps texts in display places (Text =, Content =, ToolTip =, Ui.Note(...), Say(...), ...) and sentences elsewhere,
# turns "a " + x + " b" into Loc.F("a {0} b", x), and leaves log lines, comparisons, keys, file names and paths alone.
# Review its changes (git diff), and its report (loc-wrap-report.txt in the current folder): a text that is also compared
# or used as a key must stay English (use Loc.K where it is defined and Loc.Of where it is shown). Then write the
# template: METRICLENS_WRITE_TEMPLATE=1 dotnet test tests/MetricLens.Tests --filter LocTests
import re, sys, os, json

PUNCT3 = ['>>=', '<<=', '??=', '...']
PUNCT2 = ['==', '!=', '<=', '>=', '&&', '||', '++', '--', '+=', '-=', '*=', '/=', '=>', '??', '?.', '::', '<<', '>>', '%=', '&=', '|=', '^=']

def tokenize(s):
    toks = []  # (kind, start, end, text)
    i, n = 0, len(s)
    while i < n:
        c = s[i]
        if c.isspace():
            i += 1; continue
        if s.startswith('//', i):
            j = s.find('\n', i); j = n if j < 0 else j
            i = j; continue
        if s.startswith('/*', i):
            j = s.find('*/', i + 2); i = n if j < 0 else j + 2; continue
        if c == '@' and i + 1 < n and s[i + 1] == '"':
            j = i + 2
            while j < n:
                if s[j] == '"':
                    if j + 1 < n and s[j + 1] == '"': j += 2; continue
                    break
                j += 1
            toks.append(('vstr', i, j + 1, s[i:j + 1])); i = j + 1; continue
        if c == '$' and i + 1 < n and s[i + 1] in '"@':
            # interpolated: treat as opaque
            j = i + 2
            while j < n and s[j] != '"':
                if s[j] == '\\': j += 1
                j += 1
            toks.append(('istr', i, j + 1, s[i:j + 1])); i = j + 1; continue
        if c == '"':
            j = i + 1
            while j < n and s[j] != '"':
                if s[j] == '\\': j += 1
                j += 1
            toks.append(('str', i, j + 1, s[i:j + 1])); i = j + 1; continue
        if c == "'":
            j = i + 1
            while j < n and s[j] != "'":
                if s[j] == '\\': j += 1
                j += 1
            toks.append(('chr', i, j + 1, s[i:j + 1])); i = j + 1; continue
        if c.isalpha() or c == '_':
            j = i
            while j < n and (s[j].isalnum() or s[j] == '_'): j += 1
            toks.append(('id', i, j, s[i:j])); i = j; continue
        if c.isdigit():
            j = i
            while j < n and (s[j].isalnum() or s[j] in '._'): j += 1
            toks.append(('num', i, j, s[i:j])); i = j; continue
        for p in PUNCT3 + PUNCT2:
            if s.startswith(p, i):
                toks.append(('op', i, i + len(p), p)); i += len(p); break
        else:
            toks.append(('op', i, i + 1, c)); i += 1
    return toks

def unescape(lit):
    body = lit[1:-1]
    out = []; i = 0
    while i < len(body):
        c = body[i]
        if c == '\\':
            e = body[i + 1]
            if e == 'n': out.append('\n')
            elif e == 't': out.append('\t')
            elif e == 'r': out.append('\r')
            elif e == '0': out.append('\0')
            elif e == 'u': out.append(chr(int(body[i + 2:i + 6], 16))); i += 4
            else: out.append(e)
            i += 2
        else:
            out.append(c); i += 1
    return ''.join(out)

def escape(v):
    r = []
    for c in v:
        if c == '\\': r.append('\\\\')
        elif c == '"': r.append('\\"')
        elif c == '\n': r.append('\\n')
        elif c == '\r': r.append('\\r')
        elif c == '\t': r.append('\\t')
        elif ord(c) < 32 or (0xE000 <= ord(c) <= 0xF8FF): r.append('\\u%04X' % ord(c))
        else: r.append(c)
    return '"' + ''.join(r) + '"'

FMT_OK = re.compile(r'^([#0.,%:;\-+ ]*|[NFPEGDnfpegdXx]\d*|R|O|o|s|u|yyyy-MM-dd.*|HH:mm.*|t|d|D|g|G|f|F|mm\\:ss|ss|0\.0+)$')

SKIP_CALLS = {'Info', 'Warn', 'Error', 'FindResource', 'TryFindResource', 'Combine', 'Equals', 'StartsWith', 'EndsWith',
              'Contains', 'IndexOf', 'LastIndexOf', 'Replace', 'Split', 'ToString', 'GetValue', 'OpenSubKey', 'ProcessStartInfo',
              'GetManifestResourceStream', 'Uri', 'Trim', 'TrimStart', 'TrimEnd', 'Parse', 'TryParse', 'ParseExact', 'TryParseExact',
              'GetEnvironmentVariable', 'SetEnvironmentVariable', 'Exception', 'InvalidOperationException', 'ArgumentException',
              'InvalidDataException', 'IOException', 'Matches', 'Match', 'IsMatch', 'Regex', 'FontFamily', 'Typeface',
              'Command', 'Send', 'WriteCommand', 'Mark', 'WriteLine', 'Write', 'AppendLine', 'Append', 'Run', 'Start', 'T', 'F', 'K', 'Of',
              'GetProcessesByName', 'Exists', 'nameof', 'Key', 'SetResourceReference', 'FromString', 'ConvertFromString', 'Br',
              'ShowPage', 'ShowSettings', 'ScrollTo', 'Layout', 'Shot', 'Find', 'Restyle', 'AddSection', 'Rebuild', 'Section0',
              'FileVersionInfo', 'Win32Exception', 'Fail', 'Throw'}
DISPLAY_PROPS = {'Text', 'Content', 'ToolTip', 'Header', 'Title', 'ToolTipText', 'Description', 'Watermark', 'Hint', 'Label', 'Placeholder', 'Status', 'Filter', 'Caption', 'Subtitle', 'Name'}
DISPLAY_CALLS = {'Title', 'Section', 'Note', 'Check', 'Button', 'Tool', 'Row', 'StatTile', 'Advanced', 'Say', 'Show', 'SetTool',
                 'MenuItem', 'ToolStripMenuItem', 'add', 'item', 'Item', 'ShowBalloonTip', 'Card', 'Stack', 'Label', 'Hint', 'Status', 'SearchBox', 'Tile', 'TextBlock', 'Text', 'Caption', 'Heading', 'Head', 'Line'}

def looks_code(v):
    if re.search(r'^(https?://|/|\\\\|[A-Za-z]:\\|--?\w)', v): return True
    if re.search(r'\w\.(json|csv|txt|log|exe|png|md|html|xml|dll|ico|zip|sha256|lock|meta)\b', v) and ' ' not in v.strip(): return True
    if re.fullmatch(r'[\w\-./:%#]*', v) and ' ' not in v: return True
    return False

def prose(v):
    return re.search(r'[A-Za-z]{2,}', v) is not None and ' ' in v.strip()

def has_letters(v):
    return re.search(r'[A-Za-z]{2,}', v) is not None

def enclosing_call(toks, k):
    depth = 0
    j = k - 1
    while j >= 0:
        t = toks[j]
        if t[0] == 'op' and t[3] in ')]}':
            depth += 1
        elif t[0] == 'op' and t[3] in '([{':
            if depth == 0:
                if t[3] == '(' and j > 0 and toks[j - 1][0] == 'id':
                    return toks[j - 1][3], toks[j - 2][3] if j > 1 else '', j
                if t[3] == '{':
                    # object initializer or block: look at the token before for 'new X'
                    return '{', toks[j - 1][3] if j > 0 else '', j
                return t[3], '', j
            depth -= 1
        elif t[0] == 'op' and t[3] == ';' and depth == 0:
            return ';', '', j
        j -= 1
    return '', '', -1

def balanced_end(toks, k):
    # toks[k] is an opening bracket; return index after the matching close
    depth = 0
    j = k
    while j < len(toks):
        t = toks[j]
        if t[0] == 'op' and t[3] in '([{': depth += 1
        elif t[0] == 'op' and t[3] in ')]}':
            depth -= 1
            if depth == 0: return j + 1
        j += 1
    return len(toks)

def parse_term(toks, k):
    # returns end index of a "simple" term starting at k, or -1
    j = k
    if j < len(toks) and toks[j][0] == 'op' and toks[j][3] == '(':
        j = balanced_end(toks, j)
        # a cast such as (int)x: not a term of its own
        if j < len(toks) and (toks[j][0] in ('id', 'num', 'str') or (toks[j][0] == 'op' and toks[j][3] == '(')): return -1
        # allow member access after
    elif j < len(toks) and toks[j][0] in ('id', 'num'):
        if toks[j][3] == 'new': return -1
        j += 1
    else:
        return -1
    while j < len(toks):
        t = toks[j]
        if t[0] == 'op' and t[3] in ('.', '?.') and j + 1 < len(toks) and toks[j + 1][0] == 'id':
            j += 2; continue
        if t[0] == 'op' and t[3] in '([':
            j = balanced_end(toks, j); continue
        break
    return j

def term_ok(toks, a, b):
    for t in toks[a:b]:
        if t[0] in ('vstr', 'istr'): return False
        if t[0] == 'str':
            v = unescape(t[3])
            if has_letters(v) and not FMT_OK.match(v): return False
        if t[0] == 'op' and t[3] in ('=>',): return False
    return True

def process(path, report):
    s = open(path, encoding='utf-8').read()
    toks = tokenize(s)
    edits = []  # (start, end, newtext)
    used = set()
    k = 0
    while k < len(toks):
        t = toks[k]
        if t[0] != 'str' or k in used:
            k += 1; continue
        # skip strings inside a term that's being consumed later? handled by used.
        # build chain: go left over "+ term" pairs
        start = k
        parts = [('lit', k, k + 1)]
        # left
        while start - 1 >= 0 and toks[start - 1][0] == 'op' and toks[start - 1][3] == '+':
            # find term ending at start-2
            e = start - 1
            # find a term that ends at e: scan backwards candidates
            found = None
            for b in range(e - 1, max(-1, e - 60), -1):
                if toks[b][0] == 'str' and b == e - 1:
                    found = b; break
                pe = parse_term(toks, b)
                if pe == e and term_ok(toks, b, e):
                    found = b  # keep looking for longer? take the earliest valid start
            if found is None: break
            # the token before found must not be '.', or an id (e.g. 'new'), to be a true term start
            if found > 0 and not (toks[found - 1][3] in ('(', ',', '=', 'return', '?', ':', '{', '=>', '+=', ';', '??', 'yield', 'in')): break
            if toks[found][0] == 'str':
                parts.insert(0, ('lit', found, found + 1))
            else:
                parts.insert(0, ('term', found, e))
            start = found
        end = k + 1
        while end < len(toks) and toks[end][0] == 'op' and toks[end][3] == '+':
            nk = end + 1
            if nk < len(toks) and toks[nk][0] == 'str':
                parts.append(('lit', nk, nk + 1)); end = nk + 1; continue
            pe = parse_term(toks, nk)
            if pe < 0 or not term_ok(toks, nk, pe): break
            parts.append(('term', nk, pe)); end = pe
        # trim terms at chain edges that are not adjacent to a literal? keep: "x + "a"" fine
        before = toks[start - 1] if start > 0 else ('op', 0, 0, ';')
        after = toks[end] if end < len(toks) else ('op', 0, 0, ';')
        lits = [p for p in parts if p[0] == 'lit']
        for p in lits: used.add(p[1])
        text = ''.join(unescape(toks[p[1]][3]) if p[0] == 'lit' else '\x00' for p in parts)
        plain = text.replace('\x00', '')
        line = s.count('\n', 0, toks[k][1]) + 1
        call, call2, cj = enclosing_call(toks, start)
        prev = before[3]
        prevprev = toks[start - 2][3] if start > 1 else ''
        reason = None
        SAFE_AFTER = (')', ',', ';', '}', ':', '?', ']', '??')
        SAFE_BEFORE = ('(', ',', '=', 'return', '?', ':', '{', '=>', '+=', ';', '??', 'yield', 'in', '[')
        if not has_letters(plain): reason = 'noletters'
        elif len(parts) > 1 and (after[3] not in SAFE_AFTER or before[3] not in SAFE_BEFORE): reason = 'unsafe-chain'
        elif before[3] in ('==', '!=', 'case', '[') or after[3] in ('==', '!=', '=>', ']'): reason = 'compare/key'
        elif call in SKIP_CALLS or call2 in ('Log',): reason = 'call:' + call
        elif call == '[': reason = 'attr/index'
        else:
            # const / static declarations
            linestart = s.rfind('\n', 0, toks[start][1]) + 1
            linetxt = s[linestart:s.find('\n', toks[start][1])]
            if re.search(r'\bconst\b', linetxt): reason = 'const'
            elif re.search(r'\bthrow\b', linetxt): reason = 'throw'
            elif re.search(r'\bLog\.(Info|Warn|Error)\b', linetxt) and call not in DISPLAY_CALLS: reason = 'logline'
        strong = (prev == '=' and prevprev in DISPLAY_PROPS) or call in DISPLAY_CALLS
        if reason is None:
            if looks_code(plain) and not (strong and re.search(r'[A-Za-z]{2,}', plain) and not re.search(r'[\\/]', plain)):
                reason = 'code'
            elif not prose(plain) and not strong:
                reason = 'word'
        if reason is None and re.search(r'\bstatic\b', s[s.rfind('\n', 0, toks[start][1]) + 1:toks[start][1]]):
            reason = 'static'
        if reason:
            report.append((path, line, 'SKIP ' + reason, plain))
            k = end; continue
        terms = [s[toks[p[1]][1]:toks[p[2] - 1][2]] for p in parts if p[0] == 'term']
        if not terms:
            new = 'Loc.T(' + escape(plain) + ')'
        else:
            fmt = []
            i = 0
            for p in parts:
                if p[0] == 'lit':
                    fmt.append(unescape(toks[p[1]][3]).replace('{', '{{').replace('}', '}}'))
                else:
                    fmt.append('{%d}' % i); i += 1
            new = 'Loc.F(' + escape(''.join(fmt)) + ', ' + ', '.join(terms) + ')'
        edits.append((toks[start][1], toks[end - 1][2], new))
        report.append((path, line, 'WRAP', new))
        k = end
    if not edits: return 0
    out = s
    for a, b, new in sorted(edits, reverse=True):
        out = out[:a] + new + out[b:]
    if 'using MetricLens;' not in out and 'namespace MetricLens' not in out:
        pass  # Loc is in namespace MetricLens; viewer namespace MetricLens.Viewer resolves it
    open(path, 'w', encoding='utf-8').write(out)
    return len(edits)

if __name__ == '__main__':
    report = []
    total = 0
    for f in sys.argv[1:]:
        total += process(f, report)
    with open('loc-wrap-report.txt', 'w') as r:
        for p, l, what, txt in report:
            r.write('%s:%d\t%s\t%s\n' % (os.path.relpath(p), l, what, txt.replace('\n', '\\n')))
    print('edits', total)
