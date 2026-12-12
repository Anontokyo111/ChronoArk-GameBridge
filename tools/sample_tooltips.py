"""Sample one stable battle decision via public HTTP. Never submit game actions."""
import argparse
from collections import Counter
import json
from pathlib import Path

from bridge_client import GameBridgeClient
from tools.replay_tooltips import require, verify


def targets(snapshot, session):
    s = snapshot['state']
    ready = snapshot['actionReadiness']
    require(s['sessionId'] == session and s['inBattle'] and not s['battleEnded'] and
            not ready['targetSelecting'] and not ready['paused'], 'not a stable battle')
    base = dict(sessionId=session, battleId=s['battleId'], stateHash=s['stateHash'])
    m = snapshot.get('modalSelection')
    if m:
        require(m['modalType'] == 'SelectSkillList' and m['optionsComplete'] and
                ready['modalState'] == 'OPEN', 'not a complete skill selector')
        return [dict(base, scope='option', modalSessionId=m['modalSessionId'],
                     modalRevision=m['modalRevision'], optionId=o['optionId'])
                for o in m['options'] if o['interactable']]
    require(ready['ready'] and ready['modalState'] == 'CLOSED', 'not a player decision')
    rows = [dict(base, scope='hand', cardInstanceId=c['instanceId']) for c in s['hand'] if not c['masked']]
    for ally in s['allies']:
        fixed = ally.get('fixedAbility')
        if fixed and fixed.get('skillKey') and fixed.get('name'):
            rows.append(dict(base, scope='fixed', actorId=ally['id'],
                             skillKey=fixed['skillKey'], name=fixed['name']))
    return rows


def sample(client, folder, session, native=False):
    def save(path, data):
        with (folder / path).open('x', encoding='utf-8') as file:
            json.dump(data, file, ensure_ascii=False, indent=2)

    def health():
        h = client.health()
        require(h['ok'] and h['sessionId'] == session and not h['actionInFlight'], 'session or action changed')
        return h

    folder.mkdir(parents=True, exist_ok=False)
    save('health.json', health())
    rows = targets(client.decision_snapshot(), session)
    require(rows, 'no visible skills')
    stats, bodies = Counter(), {}
    for i, row in enumerate(rows + rows[:1]):
        for mode in (['passive', 'native'] if native else ['passive']):
            health()
            before = client.decision_snapshot()
            require(targets(before, session) == rows, 'decision changed before sampling')
            q = dict(row, view='native') if mode == 'native' else row
            prefix = f'tip-{i:03}-{row["scope"]}-{mode}'
            save(prefix + '-before.json', before)
            code, tip = client.inspect_tooltip(**q)
            receipt = dict(code=code, target=q, tip=tip)
            save(prefix + '-receipt.json', receipt)
            after = client.decision_snapshot()
            save(prefix + '-after.json', after)
            name, result = verify(before, after, receipt, session)
            require(targets(after, session) == rows, 'decision changed after sampling')
            if mode == 'native':
                key = json.dumps(q, sort_keys=True)
                current = (result, tip.get('text'))
                require(bodies.setdefault(key, current) == current, 'native revisit changed')
            stats[mode + '/' + result] += 1
            print(prefix, name, result, tip.get('source', tip.get('errorCode')))
    health()
    save('summary.json', stats)
    return stats


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path, help='new directory for this decision')
    parser.add_argument('--session', required=True)
    parser.add_argument('--native', action='store_true', help='also request native UI previews')
    args = parser.parse_args()
    print(sample(GameBridgeClient(), args.folder, args.session, args.native))
