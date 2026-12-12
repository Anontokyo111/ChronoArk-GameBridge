"""Verify captured HTTP observations, not a re-execution of Unity callbacks."""
import argparse
from collections import Counter
import json
from pathlib import Path
import re


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def require(condition, message):
    if not condition:
        raise ValueError(message)


def resolve(snapshot, q):
    state = snapshot.get('state') or snapshot
    for key in ('sessionId', 'stateHash', 'battleId'):
        if key in q or key != 'battleId':
            require(q[key] and state[key] == q[key], key)
    if q['scope'] == 'character_skill':
        char = snapshot['charStat']
        require(char['selectedCharIndex'] == q['charIndex'], 'character')
        row, = [c for c in char['skillCards'] if c['slotIndex'] == q['slotIndex']]
    elif q['scope'] == 'option':
        modal = snapshot['modalSelection']
        for key in ('modalSessionId', 'modalRevision'):
            require(modal[key] == q[key], key)
        row, = [o for o in modal['options'] if o['optionId'] == q['optionId']]
    elif q['scope'] == 'fixed':
        row, = [a['fixedAbility'] for a in state['allies'] if a['id'] == q['actorId']]
        require(row['skillKey'] == q['skillKey'] and row['name'] == q['name'], 'fixed')
    elif q['scope'] == 'hand':
        row, = [c for c in state['hand'] if c['instanceId'] == q['cardInstanceId'] and not c['masked']]
    else:
        raise ValueError('unsupported scope')
    return row


def verify(before, after, receipt, session):
    q, tip = receipt['target'], receipt['tip']
    require(q['sessionId'] == session, 'wrong session')
    row = resolve(before, q)
    require(row == resolve(after, q), 'changed subject')
    require(before.get('modalSelection') == after.get('modalSelection'), 'changed options')
    if 'state' in before:
        for field in ('turn', 'mana', 'partyShield', 'allies', 'enemies', 'hand', 'deck',
                      'battleItems', 'turnActions'):
            require(before['state'].get(field) == after['state'].get(field), 'changed ' + field)
    elif 'charStat' in before:
        require(before['charStat']['skillCards'] == after['charStat']['skillCards'], 'changed skills')
    if receipt['code'] == 409 and tip['errorCode'] == 'TOOLTIP_UNAVAILABLE':
        return row['name'], 'rejected'
    require(receipt['code'] == 200 and tip['name'] == row['name'], 'response binding')
    if q['scope'] == 'hand':
        require(tip['instanceId'] == q['cardInstanceId'], 'wrong instance')
    if q.get('view') == 'native':
        require(tip['source'] == 'native_skill_tooltip' and tip['lines'], 'native source')
    if not (tip.get('text') or '').strip():
        return row['name'], 'empty'
    return row['name'], 'partial' if tip.get('partial') else 'body'


def check_distinct_damage(hand, tip):
    """Only check unambiguous, positive Chinese damage headers on same-name pairs."""
    row, = [c for c in hand if c['instanceId'] == tip['instanceId']]
    expected = row.get('previewDamage')
    if not expected or not any(not c['masked'] and c['name'] == row['name'] and
                               c.get('previewDamage') and c['previewDamage'] != expected for c in hand):
        return False
    match = re.match(r'^伤害\s+([0-9]+)(?=\s|$)', tip['text'])
    if not match:
        return False
    require(int(match[1]) == expected, 'same-name damage differs from hand preview')
    return True


def replay(folder):
    session = read(folder / 'health.json')['sessionId']
    deployment = read(folder / 'deployment.json')
    require(read(folder / 'restored.json')['saves'] == read(folder / 'baseline.json'), 'save mismatch')
    stats, misses, seen, names = Counter(), Counter(), {}, set()
    repeats = damage_checks = 0
    for path in sorted((folder / 'acceptance').rglob('tip-*-receipt.json')):
        def sibling(label):
            return read(path.with_name(path.name.replace('receipt.json', label + '.json')))
        receipt = read(path)
        q = receipt['target']
        try:
            before = sibling('before')
            name, result = verify(before, sibling('after'), receipt, session)
            if result == 'body' and q.get('view') == 'native' and q['scope'] == 'hand':
                damage_checks += check_distinct_damage(before['state']['hand'], receipt['tip'])
        except (ValueError, KeyError, TypeError) as exc:
            raise ValueError(f'{path}: {exc}') from exc
        mode = q.get('view', 'passive')
        stats[mode + '/' + result] += 1
        names.add((q['scope'], name))
        if result in ('empty', 'rejected'):
            misses[(mode, q['scope'], name, result)] += 1
        elif mode == 'native':
            identity = json.dumps(q, sort_keys=True)
            if identity in seen:
                repeats += 1
            text = receipt['tip']['text']
            require(seen.setdefault(identity, text) == text, f'changed body at {path}')
    require(stats, 'no samples')
    return dict(round=folder.name, commit=deployment['commit'],
                dll=deployment['installed']['Assemblies/ChronoArkGameBridge.dll'],
                queries=sum(stats.values()), counts=stats, distinct_scope_names=len(names),
                repeated_native=repeats, same_name_damage_checks=damage_checks,
                misses=[[*k, v] for k, v in misses.items()])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('round', type=Path, nargs='+')
    args = parser.parse_args()
    print(json.dumps([replay(p) for p in args.round], ensure_ascii=False, indent=2))
