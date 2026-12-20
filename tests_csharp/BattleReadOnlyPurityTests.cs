using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ChronoArkGameBridge;
using GameDataEditor;
using Mono.Cecil;
using Mono.Cecil.Cil;

public static partial class CommandExecutorDynamicTests
{
    internal static class BattleReadOnlyPurityTests
    {
        internal static void RunAll()
        {
            Run("Purity_NativeSideEffects", NativeIL);
            Run("Purity_PackagedReaders", BridgeIL);
            Run("Purity_CachedStatAndMana", Mana);
            Run("Purity_LivingEnemyOrder", Enemies);
            Run("Purity_ShieldsAndTaunt", Buffs);
            Run("Purity_SelectWithoutDispatch", Targets);
            Run("Purity_TransitionDependencies", TransitionDependencies);
            Run("Purity_IncompleteCastsAndCards", IncompleteCastsAndCards);
            Run("Purity_MissingFixedButton", MissingFixedButton);
            Run("Purity_MaskLifetime", Masks);
            Run("Purity_MaskedActions", MaskedActions);
            Run("Purity_ExchangeNativeIdentity", ExchangeIdentity);
            Run("Purity_PhoenixCountingCard", () => PhoenixActions(false));
            Run("Purity_PhoenixFixedAbility", () => PhoenixActions(true));
        }

        private static void NativeIL()
        {
            using (var asm = AssemblyDefinition.ReadAssembly(typeof(BattleSystem).Assembly.Location))
            {
                Action<string, string, string> edge = (type, name, expected) =>
                {
                    var method = asm.MainModule.GetType(type).Methods.Single(m => m.Name == name);
                    Assert(method.Body.Instructions.Any(i => i.Operand is MemberReference &&
                        ((MemberReference)i.Operand).Name == expected &&
                        (i.OpCode == OpCodes.Stfld || i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt)),
                        type + "." + name + " -> " + expected);
                };
                edge("BattleChar", "get_GetStat", "get_get_stat");
                edge("Character", "get_get_stat", "GetStatUpdate");
                foreach (string field in new[] { "_Isidentify", "Hp", "Recovery" })
                    edge("Character", "GetStatUpdate", field);
                foreach (string getter in new[] { "get_TargetDamageView", "get_TargetHeal", "get_IgnoreTaunt" })
                    edge("Skill", getter, "get_GetStat");
                edge("BattleTeam", "get_MAXAP", "get_AP");
                edge("PlayData", "get_AP", "get_Passive");
                edge("PlayData", "get_Passive", "Clear");
                edge("BattleSystem", "get_EnemyList", "_lastEnemyTeamHash");
                edge("BattleTeam", "get_AliveChars", "Clear");
                edge("BattleChar", "get_BarrierHP", "get_Barriers");
                edge("BattleChar", "get_Barriers", "Clear");
                edge("BattleEnemy", "get_istaunt", "_Istaunt");
                edge("BattleSystem", "IsSelect", "TargetSelectExcept");
                edge("S_Shiranui_0", "TargetSelectExcept", "EnemyTargetAIOnly");
            }
        }

        private static void BridgeIL()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..",
                "LocalResearch_ChronoArkGameBridge", "Assemblies", "ChronoArkGameBridge.dll");
            var forbidden = new HashSet<string> {
                "BattleChar.get_GetStat", "Character.get_get_stat", "Character.GetStatUpdate",
                "Skill.get_TargetDamageView", "Skill.get_TargetHeal", "Skill.get_IgnoreTaunt",
                "BattleTeam.get_MAXAP", "PlayData.get_AP", "PlayData.get_Passive",
                "BattleSystem.get_EnemyList", "BattleTeam.get_AliveChars", "BattleChar.get_BarrierHP",
                "BattleChar.get_Barriers", "BattleEnemy.get_istaunt", "BattleEnemy.get_TauntNoTarget",
                "BattleSystem.IsSelect", "BattleSystem.TargetSelectCheck", "Skill_Extended.TargetSelectExcept"
            };
            foreach (string file in new[] { path, typeof(GameStateReader).Assembly.Location })
            using (var asm = AssemblyDefinition.ReadAssembly(file))
            foreach (Type reader in new[] { typeof(GameStateReader), typeof(ActionEnumerator) })
            {
                var root = asm.MainModule.GetType(reader.FullName);
                Assert(root != null && root.Methods.Count > 0, reader.Name);
                foreach (var type in asm.MainModule.GetTypes().Where(t => t == root || t.FullName.StartsWith(root.FullName + "/")))
                foreach (var method in type.Methods.Where(m => m.HasBody))
                foreach (var call in method.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>())
                    Assert(!forbidden.Contains(call.DeclaringType.Name + "." + call.Name) &&
                        call.Name != "TargetSelectExcept", method.FullName + " -> " + call.FullName);
            }
        }

        // Match Unity's managed null check without invoking the native runtime.
        private static void MarkLive(UnityEngine.Object value)
        {
            typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(value, new IntPtr(1));
        }

        private static T Actor<T>() where T : BattleChar
        {
            var actor = Blank<T>();
            MarkLive(actor);
            actor.Info = Blank<Character>();
            actor.Info.G_get_stat = Blank<Stat>();
            actor.Info.Ally = actor is BattleAlly;
            actor.Buffs = new List<Buff>();
            return actor;
        }

        private static void Mana()
        {
            var run = Blank<TempSaveData>();
            run._AP = 3;
            run.Passive_Itembase = new List<ItemBase>();
            run.FieldBuffs = new List<Buff>();
            run.SoulUpgrade.AP = 1;
            var team = Blank<BattleTeam>();
            team.LucyAlly = Actor<BattleAlly>();
            team.LucyAlly.Info.G_get_stat.MPR = 2;
            var ally = Actor<BattleAlly>();
            team.Chars = new List<BattleChar> { null, Blank<BattleAlly>(), ally };
            Assert(!GameStateReader.MaximumMana(null, team).HasValue, "missing run");
            run.Passive_Itembase = null;
            Assert(!GameStateReader.MaximumMana(run, team).HasValue, "passives loading");
            run.Passive_Itembase = new List<ItemBase>();
            run.FieldBuffs = null;
            Assert(!GameStateReader.MaximumMana(run, team).HasValue, "field buffs loading");
            run.FieldBuffs = new List<Buff>();
            var lucy = team.LucyAlly;
            team.LucyAlly = null;
            Assert(!GameStateReader.MaximumMana(run, team).HasValue, "Lucy loading");
            team.LucyAlly = lucy;
            ally.Info.G_get_stat.MPR = -1;
            ally.Info.Hp = 7;
            ally.Recovery = 8;
            Assert(GameStateReader.MaximumMana(run, team) == 5, "base, upgrade, Lucy and member");
            var battle = Blank<BattleSystem>();
            battle.AllyTeam = team;
            team.Skills = new List<Skill>();
            Assert(!GameStateReader.ReadyMana(battle, run, 2).HasValue, "missing opposing team");
            battle.EnemyTeam = Blank<EnemyTeam>();
            Assert(!GameStateReader.ReadyMana(battle, run, 2).HasValue, "missing opponent list");
            battle.EnemyTeam.Chars = new List<BattleChar>();
            Assert(!GameStateReader.ReadyMana(battle, run, null).HasValue &&
                GameStateReader.ReadyMana(battle, run, 2) == 5, "no battle snapshot without difficulty");
            ally.Info.G_get_stat.Vanish = true;
            Assert(GameStateReader.MaximumMana(run, team) == 6, "vanished member excluded");
            ally.Info.G_get_stat = null;
            Assert(!GameStateReader.MaximumMana(run, team).HasValue && ally.Info.G_get_stat == null &&
                ally.Info.Hp == 7 && ally.Recovery == 8 && run._AP == 3, "no lazy refresh");
        }

        private static void Enemies()
        {
            var team = Blank<EnemyTeam>();
            var first = Actor<BattleEnemy>();
            var last = Actor<BattleEnemy>();
            var dead = Actor<BattleEnemy>();
            dead.Info.Incapacitated = true;
            var gone = Actor<BattleEnemy>();
            gone.Info.G_get_stat.Vanish = true;
            var missing = Actor<BattleEnemy>();
            missing.Info.G_get_stat = null;
            team.Chars = new List<BattleChar> { first, dead, null, gone, Blank<BattleEnemy>(), missing, Actor<BattleAlly>(), last };
            var battle = Blank<BattleSystem>();
            MarkLive(team.Chars[4]);
            battle.EnemyTeam = team;
            battle.AllyTeam = Blank<BattleTeam>();
            var ally = Actor<BattleAlly>();
            battle.AllyTeam.Chars = new List<BattleChar> { null, Blank<BattleAlly>(), ally };
            MarkLive(battle.AllyTeam.Chars[1]);
            var candidates = ActionEnumerator.CollectTargetCandidates(battle);
            Assert(candidates.Count == 3 && ReferenceEquals(candidates[0], ally) &&
                ReferenceEquals(candidates[2], last), "skip incomplete actors on both sides");
            var result = GameStateReader.LivingEnemies(team);
            Assert(result.Count == 2 && ReferenceEquals(first, result[0]) && ReferenceEquals(last, result[1])
                && team.Chars.Count == 8, "filter on a local copy in native order");
        }

        private static void Buffs()
        {
            var enemy = Actor<BattleEnemy>();
            foreach (int n in new[] { 3, -2, 5, 9 })
            {
                var buff = Blank<Buff>();
                buff.BuffData = Blank<GDEBuffData>();
                buff.StackInfo = new List<StackBuff>();
                buff.BarrierHP = n;
                buff.DestroyBuff = n == 9;
                enemy.Buffs.Add(buff);
            }
            Assert(GameStateReader.Shield(enemy.Buffs) == 8 && !GameStateReader.HasTaunt(enemy), "active positive barriers");
            var data = enemy.Buffs[0].BuffData;
            typeof(GDEBuffData).GetField("_TauntStat", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(data, true);
            Assert(GameStateReader.HasTaunt(enemy) && enemy.Buffs.Count == 4, "taunt from buff data");
            enemy.Buffs[0].StackInfo = null;
            enemy.Buffs[2].BuffData = null;
            enemy.Buffs.Add(null);
            Assert(!GameStateReader.HasTaunt(enemy) && GameStateReader.Shield(enemy.Buffs) == 0 &&
                GameStateReader.Shield(null) == 0 && GameStateReader.ReadVisibleStatus(null) == null &&
                GameStateReader.ReadVisibleStatus(enemy.Buffs[0]) == null &&
                GameStateReader.ReadVisibleStatus(enemy.Buffs[2]) == null, "partial buffs cannot contribute");
            enemy.Buffs[0].StackInfo = new List<StackBuff> { new StackBuff(), new StackBuff() };
            Assert(GameStateReader.ReadVisibleStatus(enemy.Buffs[0]).stacks == 2, "restored stack count");
        }

        private sealed class UnknownRule : Skill_Extended
        {
            public override bool TargetSelectExcept(BattleChar target) { throw new Exception("dispatched"); }
        }

        private static void Targets()
        {
            var caster = Actor<BattleAlly>();
            var target = Actor<BattleEnemy>();
            var team = target.MyTeam = Blank<BattleTeam>();
            team.Chars = new List<BattleChar> { target };
            var ext = Blank<S_Shiranui_0>();
            var skill = new Skill { Master = caster, MySkill = Blank<GDESkillData>(),
                AllExtendeds = new List<Skill_Extended> { ext } };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = Blank<GDEs_targettypeData>();
            type.GetType().GetField("_key", flags).SetValue(type, GDEItemKeys.s_targettype_enemy);
            skill.MySkill.GetType().GetField("_Target", flags).SetValue(skill.MySkill, type);
            Assert(ActionEnumerator.CanSelectTarget(target, skill) && !ActionEnumerator.CanSelectTarget(caster, skill),
                "only opposing target");
            target.Info.KeyData = GDEItemKeys.Character_AllyDoll;
            Assert(!ActionEnumerator.CanSelectTarget(target, skill) && !ext.EnemyTargetAIOnly, "veto without write");
            target.Info.KeyData = "ordinary";
            skill.AllExtendeds.Add(new UnknownRule());
            Assert(!ActionEnumerator.CanSelectTarget(target, skill), "unknown veto fails closed");
            skill.AllExtendeds.Clear();
            var guard = Actor<BattleEnemy>();
            var taunt = Blank<Buff>();
            taunt.StackInfo = new List<StackBuff>();
            taunt.BuffData = Blank<GDEBuffData>();
            typeof(GDEBuffData).GetField("_TauntStat", flags).SetValue(taunt.BuffData, true);
            guard.Buffs.Add(taunt);
            guard.MyTeam = team;
            team.Chars.Add(guard);
            Assert(!ActionEnumerator.CanSelectTarget(target, skill) && ActionEnumerator.CanSelectTarget(guard, skill),
                "taunt directs single attacks to guard");
            caster.Info.G_get_stat.IgnoreTaunt = true;
            Assert(ActionEnumerator.CanSelectTarget(target, skill), "cached taunt bypass");
            caster.Info.G_get_stat.IgnoreTaunt = false;
            type.GetType().GetField("_key", flags).SetValue(type, GDEItemKeys.s_targettype_all_enemy);
            Assert(ActionEnumerator.CanSelectTarget(target, skill), "area attack ignores taunt");
            target.Info.G_get_stat.Vanish = true;
            Assert(!ActionEnumerator.CanSelectTarget(target, skill), "vanished");
            target.Info.G_get_stat = null;
            Assert(!ActionEnumerator.CanSelectTarget(target, skill), "unknown");
        }

        private static void TransitionDependencies()
        {
            var manager = Blank<SaveManager>();
            Assert(!GameStateReader.ReadDifficulty(null).HasValue && !GameStateReader.ReadDifficulty(manager).HasValue &&
                manager._NowData == null, "missing save must not create defaults");
            manager._NowData = Blank<NewSaveData>();
            manager._NowData.GameOptions.Difficulty = 2;
            Assert(GameStateReader.ReadDifficulty(manager) == 2, "cached difficulty");
            var battle = Blank<BattleSystem>();
            var ui = Blank<UIManager>();
            battle.BattleWaitList = new List<UnityEngine.GameObject>();
            battle.ActWindow = Blank<BattleActWindow>();
            battle.EffectDelays = new List<System.Collections.IEnumerator>();
            battle.DialogueDelays = new List<System.Collections.IEnumerator>();
            battle.EffectDelaysAfter = new List<System.Collections.IEnumerator>();
            MarkLive(battle);
            MarkLive(battle.ActWindow);
            MarkLive(ui);
            var previous = UIManager.inst;
            try
            {
                UIManager.inst = null;
                Assert(!BattleActionGate.ReadDelayWait(battle).HasValue, "no UI");
                UIManager.inst = ui;
                Assert(!BattleActionGate.ReadDelayWait(battle).HasValue, "missing dialogue stays unknown");
                ui.TextDialogue = Blank<DialogueUI>();
                MarkLive(ui.TextDialogue);
                Assert(BattleActionGate.ReadDelayWait(battle) == false, "empty queues with idle dialogue");
                ui.TextDialogue.IsUseing = true;
                Assert(BattleActionGate.ReadDelayWait(battle) == true, "active dialogue blocks");
                ui.TextDialogue.IsUseing = false;
                foreach (var name in new[] { "EffectDelays", "DialogueDelays", "EffectDelaysAfter", "BattleWaitList" })
                {
                    var field = typeof(BattleSystem).GetField(name);
                    var list = field.GetValue(battle);
                    field.SetValue(battle, null);
                    Assert(!BattleActionGate.ReadDelayWait(battle).HasValue && field.GetValue(battle) == null, name);
                    field.SetValue(battle, list);
                }
            }
            finally { UIManager.inst = previous; }
        }

        private static void IncompleteCastsAndCards()
        {
            var cast = Blank<CastingSkill>();
            var queue = new List<CastingSkill> { null, cast };
            Assert(!GameStateReader.CompleteQueue(null) && !GameStateReader.CompleteQueue(queue), "missing cast");
            queue.RemoveAt(0);
            Assert(!GameStateReader.CompleteQueue(queue), "cast without skill");
            var skill = cast.skill = new Skill { MySkill = Blank<GDESkillData>(),
                AllExtendeds = new List<Skill_Extended>() };
            var actor = cast.Usestate = Actor<BattleEnemy>();
            var map = new Dictionary<BattleChar, ActorDto>(BattleEntityRegistry.ReferenceEqualityComparer<BattleChar>.Instance);
            map[actor] = new ActorDto { queuedActions = new List<QueuedActionDto>() };
            var empty = Blank<CastingSkill>();
            empty.Usestate = actor;
            string key;
            bool complete;
            Action masked = () =>
            {
                bool valid;
                var card = GameStateReader.ReadHandCard(skill, 4, true, out valid);
                Assert(!valid && card.masked && card.handIndex == 4 && card.key == null &&
                    !ActionEnumerator.CanSelectTarget(actor, skill), "partial hand row cannot target or swap");
            };
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(GDESkillData).GetField("_Effect_Target", flags).SetValue(skill.MySkill, Blank<GDESkillEffectData>());
            skill.Master = Actor<BattleAlly>();
            masked();
            Assert(!ActionEnumerator.TryReadTargetTypeKey(skill, out key), "missing target");
            var target = Blank<GDEs_targettypeData>();
            target.GetType().GetField("_key", flags).SetValue(target, GDEItemKeys.s_targettype_enemy);
            typeof(GDESkillData).GetField("_Target", flags).SetValue(skill.MySkill, target);
            Assert(GameStateReader.CompleteHandSkill(skill) && GameStateReader.CompleteQueue(queue) &&
                ActionEnumerator.TryReadTargetTypeKey(skill, out key) && key == GDEItemKeys.s_targettype_enemy,
                "complete skill reads native target");
            Assert(GameStateReader.ReadHandCard(skill, 0, false, out complete).masked && !complete,
                "missing CastSkills or SaveSkill masks even a complete skill");
            skill.Master = null;
            masked();
            skill.Master = Actor<BattleAlly>();
            skill.AllExtendeds.Add(null);
            masked();
            Assert(!GameStateReader.CompleteQueue(queue) && !ActionEnumerator.TryReadTargetTypeKey(skill, out key),
                "null extension blocks countdown and target getter");
            GameStateReader.ReadEnemyQueuedActions(new List<CastingSkill> { null, empty, cast }, map);
            Assert(map[actor].queuedActions.Count == 0, "no invented countdown");
            skill.AllExtendeds = null;
            masked();
        }

        private static void MissingFixedButton()
        {
            var ally = Actor<BattleAlly>();
            ally.BasicSkill = new Skill { MySkill = Blank<GDESkillData>() };
            var registry = new BattleEntityRegistry();
            var button = Blank<BasicSkill>();
            MarkLive(button);
            button.buttonData = ally.BasicSkill;
            Assert(GameStateReader.VisibleFixedSkill(button, b => false) == null &&
                ReferenceEquals(GameStateReader.VisibleFixedSkill(button, b => true), ally.BasicSkill),
                "only a visible bound control publishes its skill");
            button.buttonData = null;
            Assert(GameStateReader.VisibleFixedSkill(button, b => true) == null, "empty binding");
            registry.GetOrAssignActorId(ally, false);
            Assert(new GameStateReader(registry).ReadFixedAbility(ally) == null &&
                new ActionEnumerator(registry).EvaluateFixedAbility(new GameStateSnapshot(), ally, true,
                    "READY", new List<BattleChar>()) == null, "base skill without a control is not public");
        }

        private static void PhoenixActions(bool fixedAbility)
        {
            var previous = BattleSystem.instance;
            var installed = typeof(BattleTerminalSettlement).GetField("installed", BindingFlags.NonPublic | BindingFlags.Static);
            var prior = installed.GetValue(null);
            try
            {
                var registry = new BattleEntityRegistry();
                var publisher = new ActionEnumerator(registry);
                var battle = BattleSystem.instance = BattleFixtureObject<BattleSystem>(1);
                battle.AllyTeam = Blank<BattleTeam>();
                battle.CastSkills = new List<CastingSkill>();
                var skill = BattleFixtureSkill(GDEItemKeys.s_targettype_Misc);
                skill.Counting = 1;
                skill.BasicSkill = fixedAbility;
                battle.AllyTeam.Skills = new List<Skill> { skill };
                var ally = (BattleAlly)skill.Master;
                ally.Info = Blank<Character>();
                ally.Info.KeyData = GDEItemKeys.Character_Phoenix;
                ally.MyBasicSkill = BattleFixtureObject<BasicSkill>(4);
                ally.MyBasicSkill.buttonData = skill;
                ally.MyBasicSkill.interactable = true;
                string actorId = registry.GetOrAssignActorId(ally, false);
                int id = registry.GetOrAssignSkillId(skill);
                var before = MakeSnap(100, "h100", true, "READY", new List<int> { id });
                var request = PlayReq("phoenix-guard", id);
                if (fixedAbility)
                {
                    request.commandType = "use_fixed_ability";
                    request.payload = new CommandPayload { actorId = actorId };
                }
                Action<bool, string> publish = (healthy, expectedReason) =>
                {
                    installed.SetValue(null, healthy);
                    var actions = before.availableActions;
                    var targets = new List<BattleChar>();
                    bool feasible, valid;
                    string reason;
                    if (fixedAbility)
                    {
                        actions.fixedAbilities.Clear();
                        var action = publisher.EvaluateFixedAbility(before.state, ally, actions.ready,
                            actions.readinessReason, targets, b => true);
                        actions.fixedAbilities.Add(action);
                        feasible = action.feasible;
                        valid = action.valid && action.supported;
                        reason = action.blockedReason;
                    }
                    else
                    {
                        actions.cards.Clear();
                        publisher.AddCardActions(actions, battle, before.state, targets, BattleTerminalSettlement.Health().ready);
                        var action = actions.cards.Single();
                        feasible = action.feasible;
                        valid = action.valid && action.supported;
                        reason = action.blockedReason;
                    }
                    Assert(valid && feasible == (expectedReason == null) && reason == expectedReason &&
                        battle.CastSkills.Count == 0 && skill.Counting == 1, "observer capability " + reason + " vs " + expectedReason);
                };
                publish(false, ActionEnumerator.ObserverDegraded);
                DispatchBattleFixture(request, before, registry, 409, ActionEnumerator.ObserverDegraded);
                publish(true, null);
                installed.SetValue(null, false);
                // A healthy publication followed by a degraded dispatch must still stop before Click.
                DispatchBattleFixture(request, before, registry, 409, ActionEnumerator.ObserverDegraded);
                before.availableActions.ready = false;
                before.availableActions.readinessReason = "ACTION_WINDOW_CLOSED";
                publish(false, "ACTION_WINDOW_CLOSED");
                before.availableActions.ready = true;
                ally.Info.KeyData = GDEItemKeys.Character_Lian;
                publish(false, null);
                int checks = 0;
                request.CheckGrant = () => ++checks == 1;
                DispatchBattleFixture(request, before, registry, 403, "PLAYER_GRANT_REQUIRED");
                Assert(checks == 2, "ordinary caster reaches the final write guard");
            }
            finally
            {
                installed.SetValue(null, prior);
                BattleSystem.instance = previous;
            }
        }

        private static void ExchangeIdentity()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..",
                "LocalResearch_ChronoArkGameBridge", "Assemblies", "ChronoArkGameBridge.dll");
            using (var asm = AssemblyDefinition.ReadAssembly(path))
            {
                var executor = asm.MainModule.GetType(typeof(CommandExecutor).FullName);
                Assert(!executor.Methods.Any(m => m.Name == "ReadSimulatedExchange"),
                    "offline entities cannot supply evidence in the package");
                var trigger = executor.Methods.Single(m => m.Name == "ValidateAndTriggerOnMainThread");
                var calls = trigger.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToList();
                int bind = calls.FindIndex(m => m.Name == "BindExchangeHand");
                int click = calls.FindIndex(m => m.DeclaringType.Name == "BattleSwapObservation" && m.Name == "Click");
                Assert(bind >= 0 && click > bind, "copy the native hand before the swap can change it");
                var read = executor.Methods.Single(m => m.Name == "ReadExchangeHand");
                Assert(!read.Body.Instructions.Any(i => i.OpCode == OpCodes.Stsfld ||
                    i.Operand is FieldReference && ((FieldReference)i.Operand).DeclaringType.Name == "HandCardDto"),
                    "the native comparison cannot use published rows or persist the binding globally");
            }
        }

        private static void Masks()
        {
            var registry = new BattleEntityRegistry();
            var skill = new Skill();
            int original = registry.HandId(skill, false);
            int alias = registry.HandId(skill, true);
            Skill resolved;
            Assert(alias != original && alias == registry.HandId(skill, true) &&
                registry.TryResolveSkill(alias, out resolved) && ReferenceEquals(skill, resolved), "stable exchange alias");
            Assert(registry.HandId(skill, false) == original && !registry.TryResolveSkill(alias, out resolved), "revealed");
            int again = registry.HandId(skill, true);
            registry.RetireAbsentMasks(new List<Skill>());
            Assert(again != alias && !registry.TryResolveSkill(again, out resolved), "left hand");
            int next = registry.HandId(skill, true);
            registry.Reset();
            Assert(!registry.TryResolveSkill(next, out resolved), "battle ended");
        }

        private static void MaskedActions()
        {
            var row = new HandCardDto { masked = true, instanceId = 31, key = "hidden", displayedCost = 4 };
            var actions = new ActionEnumerator(new BattleEntityRegistry());
            var team = Blank<BattleTeam>();
            team.DiscardCount = 1;
            foreach (var skill in new[] { null, new Skill { IsWaste = true } })
            {
                var action = actions.EvaluateCard(null, null, skill, row, 0, true, null, null);
                var swap = ActionEnumerator.EvaluateHandSwap(team, skill, row);
                Assert(!action.feasible && action.key == null && action.displayedCost == null &&
                    action.blockedReason == "CARD_MASKED_OR_BUTTON_NOT_READY" &&
                    swap.cardInstanceId == 31 && !swap.discardOnly.HasValue && swap.blockedReason == action.blockedReason,
                    "hidden properties do not explain the restriction");
            }
            row.masked = false;
            Assert(actions.EvaluateCard(null, null, null, row, 0, true, null, null).blockedReason == "SKILL_NULL",
                "visible diagnostics retained");
        }
    }
}
