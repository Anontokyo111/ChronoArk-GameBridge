"""Synthetic IL and asset fixtures. No game install needed."""
import unittest
from copy import deepcopy

from tools import replay_tooltips, sample_tooltips, tooltip_audit as audit


class TooltipReplayTests(unittest.TestCase):
    def setUp(self):
        self.q = dict(sessionId='s', stateHash='h', battleId='b', scope='hand',
                      cardInstanceId=2, view='native')
        self.before = dict(state=dict(sessionId='s', stateHash='h', battleId='b', hand=[
            dict(instanceId=i, name='same', masked=False) for i in (1, 2)]))
        self.receipt = dict(code=200, target=self.q, tip=dict(
            instanceId=2, name='same', source='native_skill_tooltip', text='body', lines=['line']))

    def test_same_name_is_not_same_instance(self):
        self.assertEqual(replay_tooltips.verify(self.before, self.before, self.receipt, 's'), ('same', 'body'))
        self.receipt['tip']['instanceId'] = 1
        with self.assertRaises(ValueError):
            replay_tooltips.verify(self.before, self.before, self.receipt, 's')

    def test_red_wilderness_same_name_counter_and_regular_generation(self):
        # R52, one stable hand, two different modifiers. A stale body with the
        # correct instanceId must fail too.
        hand = [dict(instanceId=i, name='眩晕重击', masked=False, previewDamage=amount)
                for i, amount in [(28, 9), (33, 18)]]
        for i, amount in [(33, 18), (28, 9), (33, 18)]:
            tip = dict(instanceId=i, text=f'伤害 {amount} (135%)')
            self.assertTrue(replay_tooltips.check_distinct_damage(hand, tip))
        with self.assertRaises(ValueError):
            replay_tooltips.check_distinct_damage(hand, dict(instanceId=28, text='伤害 18 (135%)'))

    def test_changed_mana_is_not_hidden_by_a_stable_hash(self):
        after = deepcopy(self.before)
        after['state']['mana'] = 42
        with self.assertRaises(ValueError):
            replay_tooltips.verify(self.before, after, self.receipt, 's')

    def test_reject_mutated_hand_even_if_hash_stays_the_same(self):
        after = deepcopy(self.before)
        after['state']['hand'][0]['masked'] = True
        with self.assertRaises(ValueError):
            replay_tooltips.verify(self.before, after, self.receipt, 's')

    def test_empty_and_rejected_are_never_counted_as_bodies(self):
        self.receipt['tip']['text'] = None
        self.assertEqual(replay_tooltips.verify(self.before, self.before, self.receipt, 's')[1], 'empty')
        denied = dict(target=self.q, code=409, tip=dict(errorCode='TOOLTIP_UNAVAILABLE'))
        self.assertEqual(replay_tooltips.verify(self.before, self.before, denied, 's')[1], 'rejected')

    def test_sampler_limits_itself_to_current_unmasked_surface(self):
        d = self.before
        d['state'].update(inBattle=True, battleEnded=False, allies=[])
        d['state']['hand'][0]['masked'] = True
        d['actionReadiness'] = dict(targetSelecting=False, paused=False, ready=True, modalState='CLOSED')
        self.assertEqual([r['cardInstanceId'] for r in sample_tooltips.targets(d, 's')], [2])
        d['modalSelection'] = dict(modalType='SelectSkillList', optionsComplete=True, modalSessionId='m',
                                   modalRevision=1, options=[dict(optionId='o', interactable=True)])
        d['actionReadiness']['modalState'] = 'OPEN'
        self.assertEqual([r['scope'] for r in sample_tooltips.targets(d, 's')], ['option'])
        d['modalSelection']['optionsComplete'] = False
        with self.assertRaises(ValueError):
            sample_tooltips.targets(d, 's')
        with self.assertRaises(ValueError):
            sample_tooltips.targets(d, 'another')


class TooltipAuditTests(unittest.TestCase):
    def setUp(self):
        self.local = ['ldarg.0', 'ldfld Stat PassiveBase::PlusStat', 'ldc.r4',
                      'stfld System.Single Stat::def']
        self.row = dict(name='Local', root='Buff', parent='Buff', declared='Local',
                        ctor=audit.CTOR, init=audit.BASE + self.local + ['ret'], callbacks=[], description=[])

    def test_accept_complete_local_stat_assignments(self):
        stack = ['ldarg.0', 'ldflda PerStat PassiveBase::PlusPerStat'] + audit.STACK + [
            'ldc.i4.2', 'mul', 'stfld System.Int32 PerStat::Damage']
        for body in ([], audit.BASE, self.local, audit.BASE + self.local + stack):
            self.assertTrue(audit.local_init(body + ['ret']))

    def test_reject_side_effects_and_unknown_il(self):
        for bad in ('callvirt System.Void BattleTeam::Draw()', 'stsfld System.Single Stat::def',
                    'ldsfld Stat Other::stat', 'br.s', 'unsupported-body', 'dup', 'ret'):
            for i in range(len(self.local) + 1):
                ops = self.local[:i] + [bad] + self.local[i:] + ['ret']
                self.assertFalse(audit.local_init(ops), ops)
        for body in (self.local[1:], self.local[:-1], self.local + audit.BASE,
                     self.local[:2] + ['mul'] + self.local[2:],
                     self.local[:3] + ['stfld System.Single Other::def'],
                     self.local[:3] + ['ldc.r4', self.local[3]]):
            self.assertFalse(audit.local_init(body + ['ret']))

    def test_runtime_exceptions_are_never_promoted(self):
        self.assertEqual(audit.classify(self.row, set()), 'local')
        for change in (dict(parent='Wrapper'), dict(ctor=[]), dict(callbacks=['.cctor']),
                       dict(callbacks=['BuffStat']), dict(callbacks=['DescExtended']),
                       dict(declared='Other')):
            self.assertNotEqual(audit.classify(dict(self.row, **change), set()), 'local')
        for name in audit.SPECIAL | {'CachedStats'}:
            row = dict(self.row, name=name, declared=name)
            self.assertNotEqual(audit.classify(row, {'CachedStats'}), 'local')

    def test_name_substitution_must_only_read_the_stack_owner(self):
        ops = ['ldarg.0', 'ldfld GameDataEditor.GDEBuffData Buff::BuffData',
               'callvirt System.String GameDataEditor.GDEBuffData::get_Description()',
               'ldstr', 'ldarg.0', 'call BattleChar Buff::get_Usestate_F()',
               'ldfld Character BattleChar::Info', 'ldfld System.String Character::Name',
               'callvirt System.String System.String::Replace(System.String,System.String)', 'ret']
        row = dict(self.row, callbacks=['DescExtended'], description=ops)
        self.assertEqual(audit.classify(row, set()), 'local')
        for i in range(len(ops)):
            mutated = ops[:i] + ['callvirt Stat BattleChar::get_GetStat()'] + ops[i+1:]
            self.assertEqual(audit.classify(dict(row, description=mutated), set()), 'callback')

    def test_assembly_identity_required_for_generation(self):
        for module, sha in [('other', audit.SHA), (audit.MODULE, 'wrong')]:
            with self.assertRaises(ValueError):
                audit.generate(dict(module=module, sha256=sha), {'Local': 'local'})

    def test_only_follow_immediate_view_branch_to_base_description(self):
        ops = ['ldarg.0', 'ldfld System.Boolean Buff::View', 'brtrue.s 4', 'ret',
               'ldarg.0', 'call System.String Buff::DescExtended()', 'ret']
        self.assertTrue(audit.view_description(ops))
        for branch in ('brtrue.s 3', 'brfalse.s 4', 'brtrue 5', 'brtrue.s 44'):
            self.assertFalse(audit.view_description(ops[:2] + [branch] + ops[3:]))
        self.assertFalse(audit.view_description(['call Other::Method()'] + ops))
        self.assertFalse(audit.local_init(['ldarg.0', 'ldc.i4.0', 'stfld System.Boolean Buff::View', 'ret']))

    def test_runtime_tags_are_possible_even_on_skills_without_static_effects(self):
        data = dict(card=dict(_gdeSchema='Skill', SkillExtended=['Ext']), buff=dict(ClassName='Other'))
        tags = {'Ext': [dict(method='FixedUpdate', keys=['buff'])]}
        row, = audit.skill_rows(data, {}, {'Other': 'other_il'}, set(), set(), tags)
        self.assertEqual(row['possible_live_tags'], 'Ext.FixedUpdate/buff/other_il')
        self.assertEqual(row['source'], 'no_static_body')

    def test_follow_actual_bindings_and_skip_hidden_effects(self):
        data = dict(card=dict(_gdeSchema='Skill', Effect_Target='effect', Effect_Self='other'),
                    effect=dict(_gdeSchema='SkillEffect', Buffs=['hidden', 'alias', 'alias']),
                    hidden=dict(_gdeSchema='Buff', Hide=True, ClassName='danger'),
                    alias=dict(_gdeSchema='Buff', Hide='0', ClassName='Local'),
                    other=dict(_gdeSchema='SkillEffect', Buffs=[]))
        words = {'Buff/alias_Name': 'visible', 'Buff/hidden_Name': 'secret'}
        def read():
            return next(audit.skill_rows(data, words, {'Local': 'local'}, set(), set()))
        self.assertEqual(read()['visible_definitions'], 1)
        self.assertEqual(read()['init_gate'], 'new')
        data['other']['Buffs'] = ['missing']
        self.assertEqual(read()['init_gate'], 'blocked')
        data['alias']['Hide'] = True
        self.assertEqual(read()['source'], 'no_static_body')

    def test_icon_and_unreviewed_template_are_not_inline(self):
        data = dict(card=dict(_gdeSchema='Skill', SKillExtendedItem=['ext']),
                    ext=dict(ClassName='Ext', IsIcon=''))
        def source(allowed):
            return next(audit.skill_rows(data, {'SkillExtended/ext_Des': 'body'},
                                         {'Ext': 'extension'}, set(), allowed))['source']
        self.assertEqual(source(set()), 'no_static_body')
        self.assertEqual(source({'Ext'}), 'inline')
        data['ext']['IsIcon'] = 'badge'
        self.assertEqual(source({'Ext'}), 'no_static_body')
