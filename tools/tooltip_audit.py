"""Offline only. Audit skill definitions, never feed the catalog to an agent."""
import argparse
import csv
import json
import re
from collections import Counter
from pathlib import Path

PROTOCOL = Path(__file__).resolve().parents[1] / 'src' / 'Protocol'
MODULE = '8c332201-57dd-4e3d-9374-38c16172bf2d'
SHA = 'C4C187948B0B7A2227EE58E38243362222134193EB6A345EFFDDE2F26163191E'
SPECIAL = {'B_Leryn_8', 'B_ProgramMaster_1_Select_T'}
CTOR = ['ldarg.0', 'call System.Void Buff::.ctor()', 'ret']
BASE = ['ldarg.0', 'call System.Void Buff::Init()']
STACK = ['ldarg.0', 'call System.Int32 Buff::get_StackNum()']
STATS = {'ldfld Stat PassiveBase::PlusStat': 'Stat',
         'ldflda PerStat PassiveBase::PlusPerStat': 'PerStat'}


def local_init(ops):
    """Recognize whole straight-line assignments, including both receiver origins."""
    if not ops or ops[-1] != 'ret':
        return False
    i = 2 if ops[:2] == BASE else 0
    while i < len(ops) - 1:
        if ops[i:i+3] in (['ldarg.0', 'ldc.i4.1', 'stfld System.Boolean Buff::NoShowTimeNum_Tooltip'],
                          ['ldarg.0', 'ldc.i4.0', 'stfld System.Boolean Buff::NoShowTimeNum_Tooltip']):
            i += 3
            continue
        if ops[i] != 'ldarg.0' or ops[i + 1] not in STATS:
            return False
        receiver = STATS[ops[i + 1]]
        i += 2
        depth = 0
        while i < len(ops):
            op = ops[i]
            if re.fullmatch(r'ldc\.(r4|i4(\.([0-8]|s|m1))?)', op):
                depth += 1
            elif ops[i:i+2] == STACK:
                depth += 1
                i += 1
            elif op in ('conv.r4', 'neg') and depth:
                pass
            elif op in ('mul', 'add', 'sub') and depth >= 2:
                depth -= 1
            elif depth == 1 and re.fullmatch(
                    rf'stfld System\.(Boolean|Single|Int32) {receiver}::\w+', op):
                i += 1
                break
            else:
                return False
            i += 1
        else:
            return False
    return i == len(ops) - 1


def stat_template(ops):
    # Identify the original string as the source, never execute the substitution.
    return (len(ops) == 15 and ops[:6] == [
        'ldarg.0', 'call System.String Skill_Extended::ExtendedDes()', 'ldstr &a',
        'ldarg.0', 'callvirt BattleChar Passive_Char::get_BChar()',
        'callvirt Stat BattleChar::get_GetStat()'] and
        ops[6].startswith('ldfld System.Single Stat::') and ops[7] == 'ldc.r4' and
        ops[8] in ('mul', 'add') and ops[9:] == [
            'conv.i4', 'stloc.0', 'ldloca.s', 'call System.String System.Int32::ToString()',
            'callvirt System.String System.String::Replace(System.String,System.String)', 'ret'])


def name_substitution(ops):
    # Both stack accessors only read the use state. No stat refresh or extension dispatch.
    return (len(ops) == 10 and ops[:3] == [
        'ldarg.0', 'ldfld GameDataEditor.GDEBuffData Buff::BuffData',
        'callvirt System.String GameDataEditor.GDEBuffData::get_Description()'] and
        ops[3] in ('ldstr', 'ldstr &a') and ops[4] == 'ldarg.0' and
        ops[5] in ('call BattleChar Buff::get_Usestate_F()', 'call BattleChar Buff::get_Usestate_L()') and
        ops[6:] == ['ldfld Character BattleChar::Info', 'ldfld System.String Character::Name',
                    'callvirt System.String System.String::Replace(System.String,System.String)', 'ret'])


def view_description(ops):
    # In this module ViewBuffs passes true, DataToBuff stores View before Init.
    # local_init cannot overwrite it. Only follow an immediate true branch
    # returning the base description. No calls before the branch are allowed.
    if ops[:2] != ['ldarg.0', 'ldfld System.Boolean Buff::View'] or len(ops) < 6:
        return False
    match = re.fullmatch(r'brtrue(?:\.s)? (\d+)', ops[2])
    return bool(match and ops[int(match[1]):] == [
        'ldarg.0', 'call System.String Buff::DescExtended()', 'ret'])


def classify(row, manual):
    name = row['name']
    if row['root'] != 'Buff':
        return 'extension'
    if name in SPECIAL:
        return 'context_only'
    if name in manual:
        return 'reviewed'
    if not row['declared']:
        return 'inherited'
    if row['parent'] != 'Buff' or row['declared'] != name:
        return 'indirect'
    if row['callbacks'] and not (row['callbacks'] == ['DescExtended'] and
                                 (name_substitution(row['description']) or view_description(row['description']))):
        return 'callback'
    if row['ctor'] != CTOR:
        return 'constructor'
    if not local_init(row['init']):
        return 'other_il'
    return 'local'


def generate(meta, classes):
    if meta['module'] != MODULE or meta['sha256'] != SHA:
        raise ValueError('Unreviewed assembly. Review base methods and bindings first.')
    names = sorted(k for k, v in classes.items() if v == 'local')
    if not names or not all(re.fullmatch(r'[\w.]+', s) for s in names):
        raise ValueError('Unexpected type inventory')
    cases = ''.join(f'                case "{n}":\n' for n in names)
    templates = sorted(r['name'] for r in meta['types'] if r['root'] == 'Skill_Extended'
                       and stat_template(r['extended']))
    predicate = ' ||\n                '.join(f'type == "{t}"' for t in templates) or 'false'
    return f"""// Generated by tools/audit_tooltips.ps1 -Mode generate. Do not edit.
// Assembly-CSharp SHA256 {SHA}
namespace ChronoArkGameBridge
{{
    internal static class LocalBuffInitializers
    {{
        private static readonly System.Guid Module = new System.Guid("{MODULE}");

        internal static bool HasStatTemplate(System.Guid module, string type)
        {{
            return module == Module && ({predicate});
        }}

        internal static bool Matches(System.Guid module, string type)
        {{
            if (module != Module) return false;
            switch (type)
            {{
{cases}                    return true;
                default:
                    return false;
            }}
        }}
    }}
}}
"""


def present(value):
    return value not in (False, None, '0', '', 'null')


def skill_rows(data, words, classes, dynamic, inline, tag_methods=None):
    # Static upper bounds only. No live tags, visibility, equipment or owner cache.
    for key, skill in sorted(data.items()):
        if not isinstance(skill, dict) or skill.get('_gdeSchema') != 'Skill':
            continue
        statuses, blocked, added, extensions = set(), set(), set(), set()
        numeric = False
        for field in ('Effect_Target', 'Effect_Self'):
            ref = skill.get(field)
            if not present(ref):
                continue
            effect = data.get(ref, {})
            if effect.get('_gdeSchema') != 'SkillEffect':
                blocked.add('missing_effect')
                continue
            if field == 'Effect_Target':
                numeric = any(present(effect.get(f)) for f in
                              ('DMG_Per', 'DMG_Base', 'HEAL_Per', 'HEAL_Base', 'HEAL_MaxHpPer'))
            for b in effect.get('Buffs', []):
                buff = data.get(b, {})
                if buff.get('_gdeSchema') != 'Buff':
                    blocked.add('missing_buff')
                    continue
                if present(buff.get('Hide')):
                    continue
                if any(words.get(f'Buff/{b}_{suffix}') for suffix in ('Name', 'Description')):
                    statuses.add(b)
                name = buff.get('ClassName')
                if not present(name):
                    continue
                reason = classes.get(name, 'unresolved')
                if reason == 'local':
                    added.add(name)
                elif reason not in ('inherited', 'reviewed'):
                    blocked.add(reason + '/' + name)
        for name in skill.get('SkillExtended', []):
            if name in dynamic or classes.get(name) != 'extension':
                extensions.add(name)
        has_inline = False
        for item in skill.get('SKillExtendedItem', []):
            definition = data.get(item, {})
            name = definition.get('ClassName')
            if name in dynamic or classes.get(name) != 'extension':
                extensions.add(name or item)
            if (name in inline and not present(definition.get('IsIcon')) and
                    words.get(f'SkillExtended/{item}_Des')):
                has_inline = True
        tag_paths = set()
        attached = list(skill.get('SkillExtended', [])) + [
            data.get(k, {}).get('ClassName') for k in skill.get('SKillExtendedItem', [])]
        for name in attached:
            for method in (tag_methods or {}).get(name, []):
                for buff_key in method['keys'] or ['?']:
                    status = data.get(buff_key, {}).get('ClassName')
                    tag_paths.add(f"{name}.{method['method']}/{buff_key}/{classes.get(status, 'unknown')}")
        desc = words.get(f'Skill/{key}_Description', '')
        if desc:
            source = 'template' if re.search(r'&(?:target|name|myname|[a-zA-Z])(?![a-zA-Z;])', desc) else 'description'
        elif has_inline:
            source = 'inline'
        else:
            source = 'status' if statuses else 'numeric' if numeric else 'no_static_body'
        yield dict(key=key, source=source, visible_definitions=len(statuses),
                   init_gate='blocked' if blocked else 'new' if added else 'existing',
                   added='|'.join(sorted(added)), blocked='|'.join(sorted(blocked)),
                   possible_live_tags='|'.join(sorted(tag_paths)),
                   dynamic_or_unknown='|'.join(sorted(extensions)))


def dump(path, rows):
    with path.open('w', encoding='utf-8-sig', newline='') as out:
        writer = csv.DictWriter(out, fieldnames=rows[0].keys())
        writer.writeheader()
        writer.writerows(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('metadata', type=Path)
    parser.add_argument('assets', type=Path)
    parser.add_argument('mode', choices=['report', 'check', 'generate'])
    args = parser.parse_args()
    out = args.metadata.parent
    meta = json.loads(args.metadata.read_text(encoding='utf-8-sig'))
    safety = (PROTOCOL / 'SkillPreviewSafety.cs').read_text(encoding='utf-8-sig')
    body = safety.split('internal static bool ReviewedInit(', 1)[1].split('default:', 1)[0]
    manual = set(re.findall(r'case "([^"]+)"', body))
    classes = {r['name']: classify(r, manual) for r in meta['types']}
    dynamic = {r['name'] for r in meta['types'] if r['callbacks']}
    data = json.loads((args.assets / 'gdata.json').read_text(encoding='utf-8-sig'))
    with (args.assets / 'LangDataDB.csv').open(encoding='utf-8-sig', newline='') as f:
        words = {r['Key']: (r['Chinese'] or '').strip() for r in csv.DictReader(f)}
    inline = {r['name'] for r in meta['types'] if r['root'] == 'Skill_Extended'
              and (not r['extended'] or stat_template(r['extended']))}
    tag_methods = {r['name']: r['tags'] for r in meta['types'] if r['tags']}
    rows = list(skill_rows(data, words, classes, dynamic, inline, tag_methods))
    dump(out / 'skills.csv', rows)
    dump(out / 'types.csv', [dict(name=k, category=v, callback=k in dynamic)
                             for k, v in sorted(classes.items())])
    result = dict(module=meta['module'], sha256=meta['sha256'], types=Counter(classes.values()),
                  skills=len(rows), sources=Counter(r['source'] for r in rows),
                  init_gate=Counter(r['init_gate'] for r in rows),
                  new_empty_base=sum(r['init_gate'] == 'new' and r['source'] not in
                                     ('description', 'template') for r in rows),
                  possible_live_tags=sum(bool(r['possible_live_tags']) for r in rows),
                  dynamic_or_unknown=sum(bool(r['dynamic_or_unknown']) for r in rows))
    report = json.dumps(result, indent=2, sort_keys=True)
    (out / 'summary.json').write_text(report + '\n', encoding='utf-8')
    print(report)
    if args.mode != 'report':
        expected = generate(meta, classes)
        target = PROTOCOL / 'LocalBuffInitializers.cs'
        if args.mode == 'generate':
            target.write_text(expected, encoding='utf-8')
        elif target.read_text(encoding='utf-8-sig') != expected:
            raise SystemExit('Generated initializer list differs. Review before regenerating.')


if __name__ == '__main__':
    main()
