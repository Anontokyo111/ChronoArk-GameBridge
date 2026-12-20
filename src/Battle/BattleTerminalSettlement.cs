using System;
using System.Collections;
using System.Diagnostics;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    // Keep the Harmony-typed signature off the observer used in degraded mode.
    internal static class BattleTerminalHarmonyHooks
    {
        internal static IEnumerable<HarmonyLib.CodeInstruction> MarkCommit(
            IEnumerable<HarmonyLib.CodeInstruction> instructions, MethodBase __originalMethod)
        {
            return BattleTerminalSettlement.MarkCommit(instructions, __originalMethod);
        }
    }

    // Hooks are observers only. A missing or incompatible Harmony runtime leaves the ordinary
    // battle-ended classifier in force; no terminal game method is invoked by this module.
    internal static class BattleTerminalSettlement
    {
        private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static readonly object gate = new object();
        private static Func<long> nextSequence;
        private static bool installed;
        private const string HarmonyId = "LocalResearch.GameBridge.Terminal";
        private static object patchOwner;
        private static Type forceIterator;
        private static FieldInfo forceSkill, forceBattle;
        private static readonly long publicationLifetime = 15 * Stopwatch.Frequency;
        internal static string InstallationError { get; private set; }
        private sealed class Lease
        {
            internal BattleSystem battle;
            internal Skill skill, handTarget;
            internal BattleChar anchor, caster;
            internal TargetResolution pendingTargets;
            internal string targetType;
            internal SaveBinding save;
            internal CommandRequest request;
            internal GameStateSnapshot before;
            internal BattleEntityRegistry registry;
            internal int generation;
            internal string commandId, fingerprint, accepted;
            internal long trigger;
            internal int candidate;
            internal bool won, phoenixRefused;
            internal object coroutine;
            internal IEnumerator queuedForce;
            internal BattleTerminalDto terminal;
            internal long publishedAt;
            internal ScriptedVictory scripted;
            internal StageBossVictory stageBoss;
            internal FinalDuel duel;
        }
        private static Lease active;
        private static Lease lastCommitted;
        [ThreadStatic] private static bool invoking;
        [ThreadStatic] private static object executingForce;
        private struct AllyUseScope
        {
            internal TargetResolution targets;
            internal Lease owner;
            internal bool enteredAfter;
        }
        [ThreadStatic] private static AllyUseScope useScope;
        private static TargetResolution allyUse { get { return useScope.targets; } }
        internal static T Invoke<T>(Func<T> trigger)
        {
            invoking = true;
            try { return trigger(); }
            finally { invoking = false; }
        }

        internal static BattleTerminalObserverHealth Health()
        {
            return new BattleTerminalObserverHealth { ready = installed, mode = installed ? "harmony" : "degraded",
                error = installed ? null : (InstallationError ?? "Exact defeat observation is not installed.") };
        }

        internal static bool Install(Func<long> sequence)
        {
            nextSequence = sequence;
            if (installed) return true;
            InstallationError = null;
            try
            {
                var h = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("HarmonyLib.Harmony", false))
                    .FirstOrDefault(t => t != null) ?? Type.GetType("HarmonyLib.Harmony, 0Harmony", false);
                if (h == null)
                    throw new InvalidOperationException("Harmony is unavailable. Native snapshots cannot prove the bound defeat commit.");
                var hm = h.Assembly.GetType("HarmonyLib.HarmonyMethod", true);
                var harmony = patchOwner = Activator.CreateInstance(h, HarmonyId);
                var patch = h.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters()[0].ParameterType == typeof(MethodBase));
                var parameters = patch.GetParameters();
                Action<MethodInfo,string,string> observe = (method, callback, role) =>
                {
                    if (method == null) throw new MissingMethodException(callback);
                    var args = new object[parameters.Length];
                    args[0] = method;
                    args[Array.FindIndex(parameters, p => p.Name == role)] =
                        Activator.CreateInstance(hm, typeof(BattleTerminalSettlement).GetMethod(callback, Methods));
                    patch.Invoke(harmony, args);
                };
                var battle = typeof(BattleSystem);
                forceIterator = battle.GetNestedType("<ForceAction>d__210", Methods);
                if (forceIterator == null) throw new MissingMemberException("BattleSystem.ForceAction iterator");
                forceSkill = forceIterator.GetField("skill", Methods);
                forceBattle = forceIterator.GetField("<>4__this", Methods);
                if (forceSkill == null || forceBattle == null) throw new MissingMemberException("ForceAction iterator binding");
                var forceMove = forceIterator.GetMethod("MoveNext", Methods);
                // Harmony pairs __state across patches from this declaring type, including on exceptions.
                var forceArgs = new object[parameters.Length];
                forceArgs[0] = forceMove;
                forceArgs[Array.FindIndex(parameters, p => p.Name == "prefix")] =
                    Activator.CreateInstance(hm, typeof(BattleTerminalSettlement).GetMethod("EnterForce", Methods));
                forceArgs[Array.FindIndex(parameters, p => p.Name == "finalizer")] =
                    Activator.CreateInstance(hm, typeof(BattleTerminalSettlement).GetMethod("LeaveForce", Methods));
                patch.Invoke(harmony, forceArgs);
                observe(battle.GetMethod("DelayInput", Methods), "QueuedForce", "postfix");
                observe(battle.GetMethod("EnemyTurn", Methods), "EnemyTurn", "prefix");
                RegisterSkillObservers(observe);
                observe(typeof(P_Phoenix).GetMethod("PhoenixPassiveDontAct", Methods, null,
                    new[] { typeof(Skill) }, null), "PhoenixDecision", "postfix");
                observe(battle.GetMethod("StepStartEndBattle", Methods), "Candidate", "prefix");
                foreach (var pair in new[] { new[] { "LoseBattle", "<LoseBattle>d__224" },
                    new[] { "Co_CanDefeatBattleEnd", "<Co_CanDefeatBattleEnd>d__260" } })
                {
                    observe(battle.GetMethod(pair[0], Methods), "CreatedCoroutine", "postfix");
                    var move = battle.GetNestedType(pair[1], Methods).GetMethod("MoveNext", Methods);
                    var transpiler = CommitTranspiler();
                    var args = new object[patch.GetParameters().Length];
                    args[0] = move;
                    args[Array.FindIndex(parameters, p => p.Name == "transpiler")] = Activator.CreateInstance(hm, transpiler);
                    patch.Invoke(harmony, args);
                }
                observe(typeof(Scrolls.Scroll_Mapping).GetMethod("ScrollUse"), "ScrollReturned", "postfix");
                observe(typeof(Scrolls.Scroll_Teleport).GetMethod("ScrollUse"), "ScrollReturned", "postfix");
                observe(typeof(UseItem.TeleportStone).GetMethod("UseEffect"), "TeleportEffectCreated", "postfix");
                observe(typeof(P_King).GetMethod("BattleEndafter", Methods), "KingHandoff", "postfix");
                observe(typeof(B_LBossFirst_P).GetMethod("BattleEndafter", Methods), "AzarHandoff", "postfix");
                observe(battle.GetMethod("BattleEnd", Methods), "ScriptedBattleEnd", "postfix");
                observe(battle.GetMethod("tutorialheal", Methods), "Disqualify", "prefix");
                observe(typeof(PauseWindow).GetMethod("ReturnToMainDel", Methods), "Disqualify", "prefix");
                installed = true;
            }
            catch (Exception ex)
            {
                InstallationError = ex.GetBaseException().Message;
                Uninstall();
            }
            return installed;
        }

        internal static void RegisterSkillObservers(Action<MethodInfo,string,string> observe)
        {
            observe(typeof(BattleSystem).GetMethod("SkillTargetReturn", Methods, null,
                new[] { typeof(Skill), typeof(BattleChar), typeof(BattleChar) }, null), "ResolvedTargets", "postfix");
            var ally = typeof(BattleAlly).GetMethod("UseSkill", Methods, null,
                new[] { typeof(Skill), typeof(List<BattleChar>) }, null);
            observe(ally, "EnterAllyUse", "prefix");
            observe(ally, "LeaveAllyUse", "finalizer");
            observe(typeof(BattleAlly).GetMethod("UseSkillAfter", Methods, null,
                new[] { typeof(Skill) }, null), "FinishTargetSelection", "prefix");
            observe(typeof(BattleChar).GetMethod("SkillUseEffect", Methods), "UsedSkill", "prefix");
            // SkillTargetAdd(Skill), including Misc cards, runs this overload through SelfEffect.
            observe(typeof(BattleAlly).GetMethod("UseSkill", Methods, null,
                new[] { typeof(Skill), typeof(List<Skill>) }, null), "UsedHandSkill", "postfix");
            var enqueue = typeof(BattleSystem).GetMethod("CastEnqueue", Methods, null, new[] { typeof(BattleChar), typeof(Skill) }, null);
            observe(enqueue, "BeforeCast", "prefix");
            observe(enqueue, "AfterCast", "postfix");
        }

        internal static void Uninstall()
        {
            lock (gate)
            {
                active = null;
                lastCommitted = null;
                handedOff = new ConditionalWeakTable<RewardInven, RewardOwner>();
                installed = false;
            }
            var owner = patchOwner;
            if (owner == null) return;
            patchOwner = null;
            try
            {
                var self = owner.GetType().GetMethod("UnpatchSelf", Type.EmptyTypes);
                if (self != null) self.Invoke(owner, null);
                else owner.GetType().GetMethod("UnpatchAll", new[] { typeof(string) }).Invoke(owner, new object[] { HarmonyId });
            }
            catch (Exception ex) { InstallationError += " Patch cleanup failed: " + ex.GetBaseException().Message; }
        }

        internal static void Begin(CommandRequest request, GameStateSnapshot before, BattleSystem battle, BattleEntityRegistry registry)
        {
            if (!installed) return;
            lock (gate)
            {
                active = null;
                lastCommitted = null;
                var save = SaveBinding.Capture();
                if (save == null || before == null || !before.turn.HasValue || string.IsNullOrEmpty(before.sessionId) ||
                    string.IsNullOrEmpty(before.battleId) || !ReferenceEquals(battle, BattleSystem.instance)) return;
                active = new Lease { request = request, commandId = request.commandId, before = before, battle = battle, registry = registry,
                    generation = registry.Generation, save = save, fingerprint = BridgeProtocol.ComputeRequestFingerprint(request),
                    stageBoss = StageBossVictory.Bind(request.commandType, before, battle, save),
                    scripted = ScriptedVictory.Bind(before, battle) };
            }
        }

        internal static bool RequiresRefusalObserver(BattleChar caster)
        {
            return caster != null && caster.Info != null && caster.Info.KeyData == GDEItemKeys.Character_Phoenix;
        }

        internal static bool CanObserveRefusal(BattleChar caster, CommandRequest request)
        {
            if (!RequiresRefusalObserver(caster)) return true;
            lock (gate) return installed && Bound(active) && ReferenceEquals(active.request, request);
        }

        internal static bool UsesScriptedVictory(string queue)
        {
            return EndgameSanctuaryActions.UsesScriptedVictory(queue) || EndgameTrueEndingActions.UsesScriptedVictory(queue);
        }

        internal static bool TracksScriptedHandoff(string queue)
        {
            return queue == EndgameTrueEndingActions.AzarQueue || queue == EndgameSanctuaryActions.KingQueue ||
                EndgameTrueEndingActions.IsProgramMasterQueue(queue);
        }

        // King and Azar queue BattleEndafter behind a NonUICheck reward. The window
        // outlives the triggering command. Never retain its command lease or registry.
        private static ConditionalWeakTable<RewardInven, RewardOwner> handedOff =
            new ConditionalWeakTable<RewardInven, RewardOwner>();

        internal sealed class RewardOwner
        {
            internal SaveBinding save;
            internal BattleSystem battle;
            internal FieldSystem field;
            internal string queue;
            internal InventoryManager inventory;
            internal List<ItemBase> items;

            internal bool Matches(SaveBinding current, BattleSystem fight, FieldSystem location,
                string key, InventoryManager container, List<ItemBase> contents)
            {
                return save.Matches(current) && ReferenceEquals(battle, fight) && ReferenceEquals(field, location)
                    && queue == key && ReferenceEquals(inventory, container) && ReferenceEquals(items, contents)
                    && contents != null && contents.Any(item => item != null);
            }
        }

        internal static bool ScriptedRewardVisible(BattleSystem battle, RewardInven reward)
        {
            if (battle == null || battle.MainQueueData == null || !TracksScriptedHandoff(battle.MainQueueData.Key) ||
                reward == null || !EndgameTrueEndingActions.VisibleUi(reward)) return false;
            var foreground = UIManager.NowActiveUI;
            if (EndgameTrueEndingActions.IsProgramMasterQueue(battle.MainQueueData.Key))
                return (foreground == null || foreground == reward) && reward.MyInven != null &&
                    battle.Reward != null && battle.Reward.Count > 0 &&
                    ReferenceEquals(reward.MyInven.InventoryItems, battle.Reward);
            if (foreground != null && foreground != reward) return false;
            lock (gate)
            {
                RewardOwner owner;
                if (handedOff.TryGetValue(reward, out owner))
                    return reward.MyInven != null && !reward.Destoryed && owner.Matches(SaveBinding.Capture(),
                        battle, FieldSystem.instance, battle.MainQueueData.Key, reward.MyInven, reward.MyInven.InventoryItems);
                return foreground == reward || active != null && ReferenceEquals(active.battle, battle) &&
                    active.scripted != null && ReferenceEquals(active.scripted.ScriptedReward, reward);
            }
        }

        internal static bool CanSettleGenericVictory(GameStateSnapshot before, GameStateSnapshot after)
        {
            return !UsesScriptedVictory(before.victoryQueue) && after.victoryRewardReady == true;
        }

        private sealed class ScriptedVictory
        {
            internal BattleEnemy Boss;
            internal FieldSystem Field;
            internal KingRoomScript KingRoom;
            internal EndgameSanctuaryActions.KingProbe King;
            internal B_LBossFirst_P AzarPassive;
            internal EndgameTrueEndingActions.AzarProbe Azar;
            internal RewardInven RewardBefore, ScriptedReward;
            internal object NativeHandoff;
            internal bool NativeBattleEnded;
            internal bool BossClearBefore;

            internal static ScriptedVictory Bind(GameStateSnapshot before, BattleSystem battle)
            {
                if (!TracksScriptedHandoff(before.victoryQueue)) return null;
                if (EndgameTrueEndingActions.IsProgramMasterQueue(before.victoryQueue))
                    return new ScriptedVictory { Field = FieldSystem.instance, BossClearBefore = PlayData.TSavedata.BossClear };
                if (battle.EnemyList == null) return null;
                bool king = before.victoryQueue == EndgameSanctuaryActions.KingQueue;
                string key = king ? EndgameSanctuaryActions.KingKey : EndgameTrueEndingActions.AzarKey;
                var boss = battle.EnemyList.Find(enemy => enemy != null && enemy.Info != null && enemy.Info.KeyData == key &&
                    ReferenceEquals(enemy.BattleInfo, battle));
                if (boss == null) return null;
                var result = new ScriptedVictory { Boss = boss, Field = FieldSystem.instance,
                    RewardBefore = WorldStateReader.FindActive<RewardInven>() };
                var frame = EndgameFrame.Capture(before.sessionId, before.sequence, true);
                if (king)
                {
                    var ending = EndgameSanctuaryActions.ReadEndingSurface();
                    result.KingRoom = WorldStateReader.FindActive<KingRoomScript>();
                    result.King = EndgameSanctuaryActions.KingProbe.Bind(frame, battle, boss,
                        enemy => enemy.MyUIObject != null && enemy.MyUIObject.gameObject.activeInHierarchy,
                        ending != null ? ending.Handle : null);
                }
                else if (boss.Buffs != null)
                {
                    var passives = boss.Buffs.OfType<B_LBossFirst_P>().Take(2).ToArray();
                    result.AzarPassive = passives.Length == 1 ? passives[0] : null;
                    result.Azar = EndgameTrueEndingActions.AzarProbe.Bind(frame, battle, boss,
                        result.AzarPassive, EndgameSanctuaryActions.HasSprite);
                }
                return result;
            }

            internal void RecordHandoff(Lease lease, object coroutine)
            {
                if (coroutine == null || NativeHandoff != null) return;
                NativeHandoff = coroutine;
                var reward = WorldStateReader.FindActive<RewardInven>();
                if (ReferenceEquals(RewardBefore, reward)) return;
                ScriptedReward = reward;
                RetainRewardOwner(lease);
            }

            // An unlock or dialogue may cover the new reward at the exact handoff.
            // Record its identity now, but leave foreground checks to each observation.
            internal void RetainRewardOwner(Lease lease)
            {
                var window = ScriptedReward;
                if (NativeHandoff == null || window == null || window.Destoryed || window.MyInven == null ||
                    window.MyInven.InventoryItems == null || !window.MyInven.InventoryItems.Any(item => item != null) ||
                    !ReferenceEquals(Field, FieldSystem.instance) || !Bound(lease)) return;
                handedOff.GetValue(window, w => new RewardOwner { save = lease.save, battle = lease.battle,
                    field = Field, queue = lease.before.victoryQueue, inventory = w.MyInven,
                    items = w.MyInven.InventoryItems });
            }

            internal bool RewardReady()
            {
                return ScriptedReward != null && ReferenceEquals(WorldStateReader.FindActive<RewardInven>(), ScriptedReward) &&
                    ScriptedReward.MyInven != null && ScriptedReward.MyInven.InventoryItems != null &&
                    ScriptedReward.MyInven.InventoryItems.Any(item => item != null) &&
                    EndgameTrueEndingActions.VisibleUi(ScriptedReward) && WorldStateReader.FindActiveDialogue() == null;
            }
        }

        private static void ScrollReturned(UseitemBase __instance, bool __result)
        {
            var probe = EndgameSanctuaryActions.ScrollProbe.Invoking;
            if (probe != null && __result && StageSystem.instance != null)
                probe.HandlerReturned(__instance.MyItem, StageSystem.instance.Map,
                    __instance is Scrolls.Scroll_Mapping);
        }

        private static void TeleportEffectCreated(ref IEnumerator __result)
        {
            var probe = EndgameSanctuaryActions.ScrollProbe.Invoking;
            if (probe != null && __result != null) __result = probe.TrackTravel(__result);
        }

        private static void KingHandoff(P_King __instance, IEnumerator __result)
        {
            lock (gate)
            {
                var scripted = active != null ? active.scripted : null;
                if (scripted == null || scripted.King == null || !Bound(active) || active.candidate < 0 ||
                    !__instance.EndEnable || !ReferenceEquals(__instance.BChar, scripted.Boss)) return;
                scripted.King.ObserveKingVictory(__instance);
                scripted.RecordHandoff(active, __result);
            }
        }

        // The last duel is targeted at BattleEvent_LBFirst.Boss. The phase
        // sprite and HUD buffs can disappear while the death script is running.
        // Capture the native participants before input instead of asking the
        // rendered phase reader to rediscover them after the animation.
        private sealed class FinalDuel
        {
            internal BattleChar boss;
            internal B_LBossFirst_P passive;
            internal FieldSystem field;
            internal RewardInven window;
            internal InventoryManager inventory;
            internal List<ItemBase> items;

            internal static FinalDuel Bind(Lease lease)
            {
                if (lease.request.commandType != "play_card" ||
                    lease.before.victoryQueue != EndgameTrueEndingActions.AzarQueue ||
                    lease.skill == null || lease.skill.MySkill == null ||
                    lease.skill.MySkill.KeyID != GDEItemKeys.Skill_S_LBossFirst_Phase3_LastAttack) return null;
                var target = lease.anchor;
                var source = BattleEvent_LBFirst.MainP;
                if (target == null || target.Info == null || target.Info.KeyData != EndgameTrueEndingActions.AzarKey ||
                    !ReferenceEquals(target.BattleInfo, lease.battle) || !ReferenceEquals(BattleEvent_LBFirst.Boss, target) ||
                    source == null || source.Phase != 3 || !ReferenceEquals(source.BChar, target) ||
                    WorldStateReader.FindActive<RewardInven>() != null) return null;
                return new FinalDuel { boss = target, passive = source, field = FieldSystem.instance };
            }

            internal void Observe(Lease lease, B_LBossFirst_P source, IEnumerator next)
            {
                if (next == null || !ReferenceEquals(passive, source) || source.Phase != 3 ||
                    !ReferenceEquals(boss, source.BChar) || !ReferenceEquals(field, FieldSystem.instance) ||
                    lease.accepted != "BOUND_SKILL_USED" || !ReferenceEquals(window, null)) return;
                // BattleEndafter is created immediately after InventoryManager.Reward.
                // Its five-item list is local to the death coroutine, not battle.Reward.
                var reward = WorldStateReader.FindActive<RewardInven>();
                if (reward == null || reward.MyInven == null || reward.MyInven.InventoryItems == null) return;
                window = reward;
                inventory = reward.MyInven;
                items = inventory.InventoryItems;
            }

            internal ScriptedBattleProgress Read(Lease lease, GameStateSnapshot after)
            {
                if (window == null || inventory == null || !ReferenceEquals(field, FieldSystem.instance) ||
                    !ReferenceEquals(window.MyInven, inventory) || !ReferenceEquals(inventory.InventoryItems, items) ||
                    !ReferenceEquals(WorldActionExecutor.SingleActiveReward(), window) || window.Destoryed ||
                    !EndgameTrueEndingActions.VisibleUi(window) || WorldStateReader.FindActiveDialogue() != null ||
                    (UIManager.NowActiveUI != null && UIManager.NowActiveUI != window)) return null;
                return FinalDuelProgress(lease.before, after, lease.accepted, lease.save.Matches(),
                    ReferenceEquals(lease.battle, BattleSystem.instance) && lease.battle.BattleEndBool,
                    items.Any(item => item != null));
            }
        }

        internal static ScriptedBattleProgress FinalDuelProgress(GameStateSnapshot before, GameStateSnapshot after,
            string witness, bool sameSave, bool nativeEnd, bool boundReward)
        {
            if (!sameSave || !nativeEnd || !boundReward || witness != "BOUND_SKILL_USED" ||
                !SameEncounterLater(before, after) || !before.inBattle || before.battleEnded ||
                before.victoryQueue != EndgameTrueEndingActions.AzarQueue || after.inBattle || !after.battleEnded) return null;
            return new ScriptedBattleProgress { ActionWitness = witness,
                Scene = EndgameFrameBinding.Verified("AZAR_BATTLE_VICTORY",
                    "The final duel ended the bound battle and the death script's reward is visible.") };
        }

        private static void AzarHandoff(B_LBossFirst_P __instance, IEnumerator __result)
        {
            lock (gate)
            {
                var scripted = active != null ? active.scripted : null;
                if (active != null && active.duel != null && active.candidate == 0 && Bound(active))
                    active.duel.Observe(active, __instance, __result);
                if (scripted == null || scripted.Azar == null || !Bound(active) || active.candidate < 0 ||
                    !ReferenceEquals(__instance, scripted.AzarPassive) || __instance.Phase != 3) return;
                scripted.Azar.ObserveNativeDefeat(__instance);
                scripted.RecordHandoff(active, __result);
            }
        }

        // ClearBattle starts the field coroutine before the battle singleton goes away.
        // Capture both witnesses here, even if no command poll sees the ended battle.
        private sealed class StageBossVictory
        {
            private FieldSystem field;
            private StageSystem stage;
            private GDEStageData stageData;
            private string stageKey, sessionId, battleId, witness;

            internal static StageBossVictory Bind(string command, GameStateSnapshot before, BattleSystem battle, SaveBinding save)
            {
                if ((command != "wait_turn" && command != "play_card" && command != "use_fixed_ability") ||
                    !before.inBattle || before.battleEnded || battle == null || !battle.BossBattle ||
                    save.run.BossClear || UsesScriptedVictory(before.victoryQueue)) return null;
                var stage = StageSystem.instance;
                var field = FieldSystem.instance;
                if (field == null || stage == null || stage.StageData == null || string.IsNullOrEmpty(stage.StageData.Key))
                    return null;
                return new StageBossVictory { field = field, stage = stage, stageData = stage.StageData,
                    stageKey = stage.StageData.Key, sessionId = before.sessionId, battleId = before.battleId };
            }

            private bool SameStage(Lease lease)
            {
                return lease.before.sessionId == sessionId && lease.before.battleId == battleId &&
                    field != null && ReferenceEquals(field, FieldSystem.instance) &&
                    stage != null && ReferenceEquals(stage, StageSystem.instance) &&
                    ReferenceEquals(stageData, stage.StageData) && stageData.Key == stageKey && lease.save.run.BossClear;
            }

            internal void ObserveEnd(Lease lease, bool defeat)
            {
                witness = !defeat && lease.won && lease.candidate == 0 && !lease.phoenixRefused &&
                    lease.accepted == RequiredActionWitness(lease.request.commandType) && Bound(lease) && SameStage(lease)
                    ? lease.accepted : null;
            }

            internal ScriptedBattleProgress Read(Lease lease, CommandRequest request, GameStateSnapshot after)
            {
                // GameStateReader publishes "field" only in the active Field scene on a cleared ordinary stage.
                if (witness == null || !ReferenceEquals(request, lease.request) || string.IsNullOrEmpty(lease.commandId) ||
                    witness != RequiredActionWitness(request.commandType) || lease.candidate != 0 || !lease.won ||
                    lease.terminal != null || lease.phoenixRefused || !ReferenceEquals(BattleSystem.instance, null) ||
                    lease.generation != lease.registry.Generation || !lease.save.Matches() || !SameStage(lease) ||
                    field.BattleAfterDelegate != null || !SameEncounterLater(lease.before, after) ||
                    after.inBattle || !after.battleEnded || after.stageBossVictoryPending ||
                    after.victoryRewardReady == true || after.waveRewardReady == true || after.battleTerminal != null)
                    return null;
                return new ScriptedBattleProgress { ActionWitness = witness, NativeVictory = true };
            }
        }

        private static void ScriptedBattleEnd(BattleSystem __instance, bool __1)
        {
            lock (gate)
            {
                if (active == null || !ReferenceEquals(__instance, active.battle) || active.candidate < 0) return;
                if (active.stageBoss != null) active.stageBoss.ObserveEnd(active, __1);
                var scripted = active.scripted;
                if (scripted == null) return;
                bool programMaster = EndgameTrueEndingActions.IsProgramMasterQueue(active.before.victoryQueue);
                if (programMaster ? !__1 && active.candidate == 0 && active.won && Bound(active) :
                    scripted.NativeHandoff != null && CalledFrom(scripted.NativeHandoff.GetType(), "MoveNext"))
                    scripted.NativeBattleEnded = true;
            }
        }

        internal sealed class ScriptedBattleProgress
        {
            internal WorldActionExecutor.CustomSettleDecision Scene;
            internal string ActionWitness;
            internal bool NativeVictory, PhoenixRefused;
            internal bool ProgramMasterFieldHandoff;
            internal bool AzarFinalAttack;
        }

        internal static ScriptedBattleProgress ReadScriptedProgress(CommandRequest request,
            GameStateSnapshot before, DecisionSnapshotDto after)
        {
            if ((request.commandType != "play_card" && request.commandType != "use_fixed_ability" &&
                request.commandType != "end_turn" && request.commandType != "wait_turn" && !TracksScriptedHandoff(before.victoryQueue)) || after == null || after.state == null) return null;
            lock (gate)
            {
                var l = active;
                if (l == null || !ReferenceEquals(l.before, before) || l.commandId != request.commandId ||
                    l.fingerprint != BridgeProtocol.ComputeRequestFingerprint(request) || l.candidate < 0) return null;

                if (after.state.stageBossVictorySurface == "field" && !UsesScriptedVictory(before.victoryQueue))
                    return l.stageBoss != null ? l.stageBoss.Read(l, request, after.state) : null;

                if (l.phoenixRefused && Bound(l))
                    return new ScriptedBattleProgress { PhoenixRefused = true };
                bool programMaster = EndgameTrueEndingActions.IsProgramMasterQueue(before.victoryQueue);
                bool actionBound = (request.commandType == "play_card" || request.commandType == "use_fixed_ability")
                    && l.accepted == "BOUND_SKILL_USED" ||
                    request.commandType == "end_turn" && l.accepted == "TURN_END_ENTERED_ENEMY_TURN" ||
                    request.commandType == "wait_turn" && l.accepted == "WAIT_TURN_USED";
                var action = actionBound && l.candidate == 0 && Bound(l)
                    ? new ScriptedBattleProgress { ActionWitness = l.accepted, NativeVictory = l.won } : null;
                if (action != null && before.victoryQueue == EndgameTrueEndingActions.AzarQueue &&
                    request.commandType == "play_card" && l.skill != null && l.skill.MySkill != null)
                    action.AzarFinalAttack = l.skill.MySkill.KeyID == GDEItemKeys.Skill_S_LBossFirst_Phase3_LastAttack;
                if (l.duel != null && l.candidate == 0 && after.state.battleEnded)
                {
                    var result = l.duel.Read(l, after.state);
                    if (result != null) return result;
                }
                var scripted = l.scripted;
                if (scripted == null) return action;
                if (!ReferenceEquals(scripted.Field, FieldSystem.instance)) return null;
                if (l.generation != l.registry.Generation && (!scripted.NativeBattleEnded || after.state.inBattle))
                    return null;
                var battle = BattleSystem.instance;
                if (battle != null && !ReferenceEquals(battle, l.battle)) return null;
                if (programMaster)
                    return l.save.Matches() ? ReadProgramMasterHandoff(l, battle, after.state) ?? action : null;
                var ending = scripted.King != null || scripted.NativeBattleEnded
                    ? EndgameSanctuaryActions.ReadEndingSurface() : null;
                if (!l.save.Matches())
                {
                    // The result may clear the run, while the native King handoff and save slot remain bound.
                    if (!scripted.NativeBattleEnded || ending == null || !l.save.StillSelected() ||
                        PlayData.TSavedata != null && PlayData.TSavedata.GameStarted)
                        return null;
                }
                var state = after.state;
                bool ready = after.actionReadiness != null && after.actionReadiness.ready;
                var frame = EndgameFrame.Capture(state.sessionId, state.sequence, ready, l.save.run);
                var ui = WorldStateReader.FindActiveDialogue();
                bool rewardReady = scripted.RewardReady() && ScriptedRewardVisible(l.battle, scripted.ScriptedReward);
                WorldActionExecutor.CustomSettleDecision scene;
                if (scripted.King != null)
                {
                    scene = scripted.King.Evaluate(frame, ending, false, false,
                        EndgameSanctuaryActions.IsKingVictoryDialogue(scripted.KingRoom, ui, EndgameTrueEndingActions.VisibleUi),
                        rewardReady, ReferenceEquals(battle, l.battle) && state.inBattle &&
                        after.actionReadiness != null && after.actionReadiness.reason == BattleActionGate.UnlockPendingReason);
                }
                else if (scripted.Azar != null)
                {
                    var visible = EndgameTrueEndingActions.ReadAzarPhase(battle, scripted.Boss, scripted.AzarPassive,
                        EndgameSanctuaryActions.HasSprite);
                    bool fieldReady = scripted.NativeBattleEnded && !state.inBattle &&
                        (ui != null || ending != null || WorldActionExecutor.CanPublishFieldDirectionalWalk());
                    scene = scripted.Azar.Evaluate(frame, battle, battle != null ? scripted.Boss : null,
                        visible != null ? (int?)visible.phase : null,
                        EndgameTrueEndingActions.IsAzarPhaseDialogue(scripted.Boss, ui, EndgameTrueEndingActions.VisibleUi),
                        rewardReady || fieldReady, false);
                }
                else return action;

                if (!scene.done || !scene.ok) return action;
                scripted.RetainRewardOwner(l);
                string witness = l.accepted;
                if (request.commandType == "use_battle_item" && witness == "BOUND_SKILL_USED" && ItemSpent(l))
                    witness = "BOUND_ITEM_CONSUMED";
                return new ScriptedBattleProgress { Scene = scene,
                    NativeVictory = l.won || scripted.NativeHandoff != null,
                    ActionWitness = witness == RequiredActionWitness(request.commandType) ? witness : null };
            }
        }

        private static ScriptedBattleProgress ReadProgramMasterHandoff(Lease lease, BattleSystem battle, GameStateSnapshot after)
        {
            if (!lease.won || after.inBattle) return null;
            var scripted = lease.scripted;
            bool sameBattle = ReferenceEquals(battle, lease.battle);
            bool victorySurface = sameBattle && after.battleEnded &&
                (!scripted.BossClearBefore && lease.save.run.BossClear ||
                    ScriptedRewardVisible(lease.battle, WorldStateReader.FindActive<RewardInven>()));
            bool fieldHandoff = scripted.NativeBattleEnded && ReferenceEquals(battle, null) &&
                scripted.Field != null && scripted.Field.BattleAfterDelegate == null && IsFieldSceneActive();
            string witness = lease.accepted;
            if (lease.request.commandType == "use_battle_item" && witness == "BOUND_SKILL_USED" && ItemSpent(lease))
                witness = "BOUND_ITEM_CONSUMED";
            return ProgramMasterVictoryProgress(lease.request.commandType, lease.before, after, witness, lease.won,
                victorySurface, fieldHandoff);
        }

        // Keep the Unity internal call outside the managed settlement path used by offline fixtures.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool IsFieldSceneActive()
        {
            return UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Field";
        }

        internal static ScriptedBattleProgress ProgramMasterVictoryProgress(string command, GameStateSnapshot before,
            GameStateSnapshot after, string witness, bool nativeWin, bool victorySurface, bool fieldHandoff)
        {
            if (!EndgameTrueEndingActions.IsProgramMasterQueue(before.victoryQueue) || !before.inBattle ||
                before.battleEnded || !nativeWin || after.inBattle || before.sessionId != after.sessionId ||
                string.IsNullOrEmpty(before.sessionId) || string.IsNullOrEmpty(before.battleId) ||
                after.sequence <= before.sequence ||
                (!string.IsNullOrEmpty(after.battleId) && after.battleId != before.battleId) ||
                !(after.battleEnded && after.battleId == before.battleId && victorySurface || fieldHandoff))
                return null;

            return new ScriptedBattleProgress
            {
                Scene = EndgameFrameBinding.Verified("PROGRAM_MASTER_BATTLE_VICTORY",
                    "The bound Program Master battle reached its victory handoff."),
                ProgramMasterFieldHandoff = fieldHandoff,
                NativeVictory = nativeWin, ActionWitness = witness == RequiredActionWitness(command) ? witness : null
            };
        }

        internal static void BindSkill(Skill skill, BattleChar anchor = null, string targetType = null, Skill handTarget = null)
        {
            lock (gate)
            {
                if (active == null) return;
                active.skill = skill;
                active.caster = skill != null ? skill.Master : null;
                active.pendingTargets = null;
                active.anchor = anchor;
                active.handTarget = handTarget;
                active.targetType = targetType;
                active.duel = FinalDuel.Bind(active);
            }
        }
        internal static void Cancel() { lock (gate) active = null; }
        private static void Disqualify()
        {
            lock (gate)
            {
                if (active == null) return;
                active.candidate = -1;
                active.terminal = null;
                active.coroutine = null;
                lastCommitted = null;
            }
        }

        private static bool Bound(Lease l)
        {
            return l != null && l.terminal == null && ReferenceEquals(BattleSystem.instance, l.battle)
                && l.save.Matches() && l.generation == l.registry.Generation;
        }
        private static bool CalledFrom(Type owner, string method)
        {
            var frames = new StackTrace().GetFrames();
            return frames != null && frames.Any(f => f.GetMethod() != null && f.GetMethod().DeclaringType == owner && f.GetMethod().Name == method);
        }

        internal static bool OwnsSkillExecution(bool synchronous, object queued, object executing)
        {
            return executing == null ? synchronous : ReferenceEquals(queued, executing);
        }

        private static void QueuedForce(IEnumerator __0)
        {
            lock (gate)
            {
                if (!invoking || !Bound(active) || active.candidate != 0 || active.skill == null ||
                    __0 == null || __0.GetType() != forceIterator ||
                    !ReferenceEquals(forceBattle.GetValue(__0), active.battle) ||
                    !ReferenceEquals(forceSkill.GetValue(__0), active.skill) ||
                    active.battle.EffectDelays == null ||
                    !active.battle.EffectDelays.Any(entry => ReferenceEquals(entry, __0))) return;
                if (active.queuedForce != null && !ReferenceEquals(active.queuedForce, __0))
                    Disqualify();
                else
                    active.queuedForce = __0;
            }
        }

        private static void EnterForce(object __instance, out object __state)
        {
            __state = executingForce;
            executingForce = __instance;
        }

        private static void LeaveForce(object __state) { executingForce = __state; }
        // WaitAct calls EnemyTurn(false) after charging the team and before starting the coroutine.
        internal static bool WaitCommitted(GameStateSnapshot before, int turn, int wait, int used, int ap)
        {
            var counters = before.turnActions;
            if (before.turn != turn || counters == null || used != counters.turnUseWaitNum + 1) return false;
            return counters.waitCount > 0 ? wait == counters.waitCount - 1 :
                wait == counters.waitCount && before.mana != null && before.mana.current >= 1 &&
                ap == before.mana.current - 1;
        }

        private static void PhoenixDecision(P_Phoenix __instance, Skill __0, bool __result)
        {
            // UseSkillAfter has already charged costs. Never invoke the native random check again.
            if (!__result || __0 == null || !useScope.enteredAfter) return;
            lock (gate)
            {
                if (!BoundActorSkill(__0.Master, __0) || active.accepted != null ||
                    active.caster.Info == null || !ReferenceEquals(active.caster.Info.Passive, __instance) ||
                    !ReferenceEquals(useScope.owner, active)) return;
                active.phoenixRefused = true;
            }
        }

        private static void EnemyTurn(BattleSystem __instance, bool __0)
        {
            lock (gate)
            {
                if (!invoking || !Bound(active) || active.candidate != 0 || active.won ||
                    !ReferenceEquals(__instance, active.battle)) return;
                if (__0 && active.request.commandType == "end_turn" && CalledFrom(typeof(BattleSystem), "TurnEnd"))
                    active.accepted = "TURN_END_ENTERED_ENEMY_TURN";
                var team = __instance.AllyTeam;
                if (!__0 && active.request.commandType == "wait_turn" && team != null &&
                    CalledFrom(typeof(WaitButton), "WaitAct") && WaitCommitted(active.before, __instance.TurnNum,
                        team.WaitCount, team.TurnUseWaitNum, team.AP))
                    active.accepted = "WAIT_TURN_USED";
            }
        }
        // Native SkillTargetAdd resolves the clicked actor, then passes that exact list to
        // BattleAlly.UseSkill. Only its successful Curse_confusion branch reassigns Target
        // from a second SkillTargetReturn. Observe both lists without re-running selection.
        private sealed class TargetResolution
        {
            internal Lease owner;
            internal object force;
            internal List<BattleChar> targets;
            internal BattleChar hit;
            internal bool selectionFinished;

            internal bool IsCurrent(Lease lease)
            {
                return ReferenceEquals(owner, lease) && ReferenceEquals(force, executingForce);
            }

            internal bool Matches(Lease lease, List<BattleChar> actual)
            {
                return IsCurrent(lease) && ReferenceEquals(targets, actual) &&
                    actual.Count == 1 && ReferenceEquals(actual[0], hit);
            }
        }

        private static bool BoundActorSkill(BattleChar caster, Skill skill)
        {
            return Bound(active) && active.candidate == 0 && active.handTarget == null &&
                ReferenceEquals(active.caster, caster) &&
                MatchesSkillExecution(active.skill, skill, caster, invoking, active.queuedForce, executingForce);
        }

        private static void ResolvedTargets(BattleSystem __instance, Skill __0, BattleChar __1,
            BattleChar __2, List<BattleChar> __result)
        {
            if ((!invoking && executingForce == null) || __0 == null || !ReferenceEquals(__2, null)) return;
            lock (gate)
            {
                if (allyUse != null && (allyUse.selectionFinished || !allyUse.IsCurrent(active))) return;
                // SkillTargetReturn branches on the base key. A ChangedTarget override
                // alone cannot establish which native resolution branch ran.
                if (!BoundActorSkill(__0.Master, __0) || !ReferenceEquals(active.battle, __instance) ||
                    ReferenceEquals(active.anchor, null) || active.targetType != __0.TargetTypeKey ||
                    active.targetType != __0.MySkill.Target.Key ||
                    !CommandExecutor.IsResolvedSingleTarget(__instance, active.targetType, __1, __result)) return;
                if (allyUse != null)
                {
                    allyUse.targets = __result;
                    allyUse.hit = __result[0];
                }
                else if (ReferenceEquals(__1, active.anchor) && ReferenceEquals(__instance.SelectedSkill, __0) &&
                    ReferenceEquals(__instance.ActionAlly, active.caster))
                {
                    active.pendingTargets = new TargetResolution { owner = active, force = executingForce,
                        targets = __result, hit = __result[0] };
                }
            }
        }

        private static void EnterAllyUse(BattleAlly __instance, Skill __0, List<BattleChar> __1, out AllyUseScope __state)
        {
            __state = useScope;
            useScope = new AllyUseScope();
            lock (gate)
            {
                if (!BoundActorSkill(__instance, __0)) return;
                useScope.owner = active;
                if (active.pendingTargets == null) return;
                if (active.pendingTargets.Matches(active, __1)) useScope.targets = active.pendingTargets;
                active.pendingTargets = null;
            }
        }

        // UseSkillAfter runs extension callbacks that can query targets again.
        // It ends selection but does not prove execution (Phoenix can still skip).
        private static void FinishTargetSelection(BattleAlly __instance, Skill __0)
        {
            if (useScope.owner == null) return;
            lock (gate)
            {
                if (!ReferenceEquals(useScope.owner, active) || !BoundActorSkill(__instance, __0)) return;
                useScope.enteredAfter = true;
                if (allyUse != null && allyUse.IsCurrent(active)) allyUse.selectionFinished = true;
            }
        }

        // Nested calls and exceptions must never lend their resolution to another invocation.
        private static void LeaveAllyUse(AllyUseScope __state) { useScope = __state; }

        private static void UsedSkill(BattleChar __instance, Skill __0, List<BattleChar> __1)
        {
            lock (gate)
            {
                if (!BoundActorSkill(__instance, __0)) return;
                string id = active.request.payload != null ? active.request.payload.targetActorId : null;
                BattleChar target;
                if (!string.IsNullOrEmpty(id))
                {
                    if (!active.registry.TryResolveActor(id, out target)) return;
                    if (active.targetType != null && (!ReferenceEquals(active.anchor, target) ||
                        active.targetType != __0.TargetTypeKey)) return;
                    if (!MatchesPrimaryTarget(__1, target, active.targetType) &&
                        (allyUse == null || !allyUse.selectionFinished || !allyUse.Matches(active, __1))) return;
                }
                active.accepted = "BOUND_SKILL_USED";
            }
        }

        // A counting card commits by inserting a new CastingSkill. UseSkillAfter alone also
        // runs on non-executing branches, and a previously queued cast can reuse the same skill.
        internal sealed class CastObservation
        {
            private object binding;
            private CastingSkill[] prior;
            private Skill skill, handTarget;
            private BattleChar actor;

            internal static CastObservation Begin(object binding, List<CastingSkill> queue, Skill bound, Skill selected,
                BattleChar caster, BattleChar actor, Skill handTarget, bool synchronous, object queued, object executing)
            {
                if (binding == null || queue == null || !MatchesSkillExecution(bound, selected, caster, synchronous, queued, executing))
                    return null;
                return new CastObservation { binding = binding, prior = queue.ToArray(), skill = selected,
                    actor = actor, handTarget = handTarget };
            }

            internal string Finish(object currentBinding, List<CastingSkill> queue)
            {
                return ReferenceEquals(binding, currentBinding) && CommandExecutor.HasNewCardCast(prior, queue,
                    skill, actor, handTarget) ? "BOUND_SKILL_USED" : null;
            }
        }

        private static void BeforeCast(BattleSystem __instance, BattleChar __0, Skill __1, out CastObservation __state)
        {
            __state = null;
            lock (gate)
            {
                if (!Bound(active) || active.candidate != 0 || active.handTarget != null || active.request.commandType != "play_card" ||
                    !ReferenceEquals(__instance, active.battle)) return;
                string id = active.request.payload.targetActorId;
                BattleChar explicitTarget;
                if (!string.IsNullOrEmpty(id) && (!active.registry.TryResolveActor(id, out explicitTarget) ||
                    !ReferenceEquals(explicitTarget, __0))) return;
                __state = CastObservation.Begin(active, __instance.CastSkills, active.skill, __instance.SelectedSkill,
                    __instance.ActionAlly, __0, __1, invoking, active.queuedForce, executingForce);
            }
        }

        private static void AfterCast(BattleSystem __instance, CastObservation __state)
        {
            if (__state == null) return;
            lock (gate)
            {
                if (!Bound(active) || active.candidate != 0 || !ReferenceEquals(active.battle, __instance)) return;
                var witness = __state.Finish(active, __instance.CastSkills);
                if (witness != null) active.accepted = witness;
            }
        }

        internal static bool MatchesPrimaryTarget(List<BattleChar> targets, BattleChar expected, string type = null)
        {
            if (ReferenceEquals(expected, null) || targets == null || targets.Count == 0) return false;
            // SkillTargetReturn enumerates the group in team order. The actor
            // clicked to confirm is not necessarily the first affected actor.
            if (type == GDEItemKeys.s_targettype_all_ally || type == GDEItemKeys.s_targettype_all_enemy ||
                type == GDEItemKeys.s_targettype_all)
                return targets.Any(t => ReferenceEquals(t, expected));
            return ReferenceEquals(targets[0], expected);
        }

        internal static bool MatchesHandTarget(Skill target, List<Skill> actual)
        {
            return target != null && actual != null && actual.Count == 1 && ReferenceEquals(actual[0], target);
        }

        private static void UsedHandSkill(BattleAlly __instance, Skill __0, List<Skill> __1)
        {
            lock (gate)
            {
                if (!Bound(active) || active.candidate != 0) return;
                if (active.handTarget == null) UsedSkill(__instance, __0, null);
                else if (MatchesHandTarget(active.handTarget, __1) &&
                    MatchesSkillExecution(active.skill, __0, __instance, invoking, active.queuedForce, executingForce))
                    active.accepted = "BOUND_SKILL_USED";
            }
        }

        internal static bool MatchesSkillExecution(Skill bound, Skill executed, BattleChar caster,
            bool synchronous, object queued, object executing)
        {
            return executed != null && ReferenceEquals(executed, bound) &&
                !ReferenceEquals(caster, null) && ReferenceEquals(caster, executed.Master) &&
                OwnsSkillExecution(synchronous, queued, executing);
        }
        private static void Candidate(BattleSystem __instance, BattleSystem.BattleEndType __0)
        {
            lock (gate)
            {
                if (!Bound(active) || !ReferenceEquals(__instance, active.battle)) return;
                if (__0 == BattleSystem.BattleEndType.ClearBattle && active.candidate == 0 &&
                    CalledFrom(typeof(BattleSystem), "WinCheck"))
                {
                    if (active.request.commandType == "use_battle_item" && active.accepted != null && ItemSpent(active))
                        active.accepted = "BOUND_ITEM_CONSUMED";
                    active.won = true;
                    return;
                }
                if (active.candidate != 0 || active.won || ((int)__0 != 1 && (int)__0 != 2) || !CalledFrom(typeof(BattleSystem), "WinCheck"))
                { if (active.candidate != 0) Disqualify(); else active = null; return; }
                active.candidate = (int)__0;
                active.trigger = nextSequence();
                if (active.request.commandType == "use_battle_item" && active.accepted != null && ItemSpent(active))
                    active.accepted = "BOUND_ITEM_CONSUMED";
            }
        }
        private static bool ItemSpent(Lease l)
        {
            try
            {
                var current = new GameStateSnapshot { battleId = l.before.battleId,
                    battleItems = new GameStateReader(l.registry).ReadBattleItems(l.battle.AllyTeam) };
                return CommandExecutor.CheckBattleItemObserved(l.request.payload, l.before, current).Kind == EffectObservationKind.Confirmed;
            }
            catch (Exception) { return false; }
        }

        internal static bool DoubleBattleScheduled(FieldSystem field, BloodyMist mist)
        {
            return field != null && HasDoubleBattleCallback(field.BattleAfterDelegate, mist);
        }

        internal static bool HasDoubleBattleCallback(Delegate callbacks, object mist)
        {
            return callbacks != null && mist != null && callbacks.GetInvocationList().Any(callback =>
                ReferenceEquals(callback.Target, mist) && callback.Method.DeclaringType == typeof(BloodyMist) &&
                callback.Method.Name == "DoubleBattle");
        }

        internal static bool SameEncounterLater(GameStateSnapshot before, GameStateSnapshot after)
        {
            return before != null && after != null && !string.IsNullOrEmpty(before.battleId) &&
                before.battleId == after.battleId && !string.IsNullOrEmpty(before.sessionId) &&
                before.sessionId == after.sessionId && after.sequence > before.sequence;
        }

        internal static string FirstWaveActionWitness(CommandRequest request, GameStateSnapshot before)
        {
            lock (gate)
            {
                if (active == null || !active.won || !ReferenceEquals(active.before, before) ||
                    active.request.commandId != request.commandId ||
                    active.fingerprint != BridgeProtocol.ComputeRequestFingerprint(request)) return null;
                if (request.commandType == "use_battle_item" && active.accepted != "BOUND_ITEM_CONSUMED") return null;
                return active.accepted;
            }
        }

        internal static bool IsFirstWaveProgress(GameStateSnapshot before, GameStateSnapshot after)
        {
            return SameEncounterLater(before, after) && before.battleWave.GetValueOrDefault(1) == 1 &&
                (after.battleWave == 2 || after.battleWave == 1 && after.battleEnded);
        }

        internal static bool Pending(string id, bool ended)
        {
            lock (gate) return active != null && active.request.commandId == id &&
                (active.candidate > 0 || (ended && active.candidate < 0));
        }

        private static void CreatedCoroutine(BattleSystem __instance, System.Collections.IEnumerator __result)
        {
            lock (gate)
            {
                if (!Bound(active) || active.coroutine != null || !ReferenceEquals(__instance, active.battle) || __result == null ||
                    !CalledFrom(typeof(BattleSystem).GetNestedType("<StepStartEndBattle>d__258", Methods), "MoveNext")) return;
                string name = __result.GetType().Name;
                if ((active.candidate == 1 && name == "<LoseBattle>d__224") ||
                    (active.candidate == 2 && name == "<Co_CanDefeatBattleEnd>d__260")) active.coroutine = __result;
            }
        }

        internal static MethodInfo CommitTranspiler()
        {
            return typeof(BattleTerminalHarmonyHooks).GetMethod("MarkCommit", Methods);
        }

        // Add an observer immediately AFTER the verified native call. Observing the factory,
        // the entry to MoveNext, or an unrelated nested GameEnd call cannot produce a receipt.
        internal static IEnumerable<T> MarkCommit<T>(IEnumerable<T> instructions, MethodBase __originalMethod)
        {
            bool gameOver = __originalMethod.DeclaringType.Name == "<LoseBattle>d__224";
            var native = gameOver ? typeof(DataCollectMgr).GetMethod("GameEnd", Methods, null, new[] { typeof(bool) }, null) :
                typeof(BattleSystem).GetMethod("BattleEnd", Methods, null, new[] { typeof(bool), typeof(bool) }, null);
            var opcode = typeof(T).GetField("opcode");
            var operand = typeof(T).GetField("operand");
            var ctor = typeof(T).GetConstructor(new[] { typeof(OpCode), typeof(object) });
            var body = instructions.ToList();
            int matches = 0;
            for (int i = 0; i < body.Count; i++)
            {
                var instruction = body[i];
                yield return instruction;
                if (!Equals(operand.GetValue(instruction), native) || !(OpCodes.Call.Equals(opcode.GetValue(instruction)) ||
                    OpCodes.Callvirt.Equals(opcode.GetValue(instruction)))) continue;
                if (i < 2 || (gameOver ? !OpCodes.Ldc_I4_0.Equals(opcode.GetValue(body[i-1])) :
                    !OpCodes.Ldc_I4_1.Equals(opcode.GetValue(body[i-1])) || !OpCodes.Ldc_I4_1.Equals(opcode.GetValue(body[i-2]))))
                    throw new InvalidOperationException("Native defeat commit arguments changed.");
                matches++;
                yield return (T)ctor.Invoke(new object[] { OpCodes.Ldarg_0, null });
                yield return (T)ctor.Invoke(new object[] { gameOver ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_2, null });
                yield return (T)ctor.Invoke(new object[] { OpCodes.Call, typeof(BattleTerminalSettlement).GetMethod("Commit", Methods) });
            }
            if (matches != 1) throw new InvalidOperationException("Expected one native defeat commit.");
        }

        private static void Commit(object coroutine, int type)
        {
            lock (gate)
            {
                var l = active;
                if (l == null || l.terminal != null || l.candidate != type || l.accepted == null ||
                    l.coroutine == null || !ReferenceEquals(l.coroutine, coroutine) ||
                    (BattleSystem.instance != null && !ReferenceEquals(BattleSystem.instance, l.battle)) ||
                    !l.save.Matches() || l.registry.Generation != l.generation) return;
                if (l.request.commandType == "use_battle_item")
                {
                    if (l.accepted != "BOUND_ITEM_CONSUMED" && !ItemSpent(l)) return;
                    l.accepted = "BOUND_ITEM_CONSUMED";
                }
                l.terminal = Record(l.request, l.before, l.fingerprint, l.accepted, l.candidate, type, l.trigger, nextSequence());
                if (l.terminal != null) lastCommitted = new Lease { terminal = l.terminal.Clone(), save = l.save,
                    battle = l.battle, registry = l.registry, generation = l.generation, publishedAt = Stopwatch.GetTimestamp() };
            }
        }

        internal static BattleTerminalDto Record(CommandRequest request, GameStateSnapshot before, string fingerprint,
            string accepted, int candidate, int committed, long trigger, long terminal)
        {
            if (committed != candidate || (committed != 1 && committed != 2) || trigger <= before.sequence ||
                terminal <= trigger || string.IsNullOrEmpty(before.battleId) || !before.turn.HasValue ||
                string.IsNullOrEmpty(before.sessionId) || string.IsNullOrEmpty(request.commandId) ||
                fingerprint != BridgeProtocol.ComputeRequestFingerprint(request)) return null;
            if (accepted == null || accepted != RequiredActionWitness(request.commandType)) return null;
            return new BattleTerminalDto { commandId = request.commandId, requestFingerprint = fingerprint,
                sessionId = before.sessionId, sourceBattleId = before.battleId, sourceTurn = before.turn.Value,
                actionEvidenceType = accepted, nativeEndType = committed,
                outcome = committed == 1 ? "DEFEAT_GAME_OVER" : "DEFEAT_NO_GAME_OVER",
                triggerSeq = trigger, terminalSeq = terminal };
        }

        private static string RequiredActionWitness(string commandType)
        {
            switch (commandType)
            {
                case "wait_turn": return "WAIT_TURN_USED";
                case "end_turn": return "TURN_END_ENTERED_ENEMY_TURN";
                case "play_card":
                case "use_fixed_ability": return "BOUND_SKILL_USED";
                case "use_battle_item": return "BOUND_ITEM_CONSUMED";
                default: return null;
            }
        }

        internal static BattleTerminalDto Read(string session)
        {
            lock (gate)
            {
                var l = CurrentPublication(Stopwatch.GetTimestamp());
                if (l == null) return null;
                if (!l.save.Matches() || l.terminal.sessionId != session ||
                    (BattleSystem.instance != null && BattleSystem.instance.gameObject.activeInHierarchy &&
                     (!ReferenceEquals(BattleSystem.instance, l.battle) || l.generation != l.registry.Generation)))
                {
                    lastCommitted = null;
                    return null;
                }
                return l.terminal.Clone();
            }
        }

        internal static bool PublicationExpired(long published, long now)
        {
            return now - published >= publicationLifetime;
        }

        private static Lease CurrentPublication(long now)
        {
            if (lastCommitted != null && PublicationExpired(lastCommitted.publishedAt, now))
                lastCommitted = null;
            return lastCommitted;
        }

        internal static void ClearAfterOtherCommand(string commandId)
        {
            lock (gate)
                if (lastCommitted != null && lastCommitted.terminal.commandId != commandId)
                    lastCommitted = null;
        }

        internal static BattleTerminalDto Consume(CommandRequest request, GameStateSnapshot before, GameStateSnapshot after)
        {
            lock (gate)
            {
                if (active == null) return null;
                var result = Take(ref active.terminal, request, before, after);
                if (result != null) active = null;
                return result;
            }
        }

        internal static BattleTerminalDto Take(ref BattleTerminalDto record, CommandRequest request, GameStateSnapshot before, GameStateSnapshot after)
        {
            var t = after.battleTerminal;
            if (record == null || t == null || record.terminalSeq != t.terminalSeq || after.victoryRewardReady == true ||
                IsFirstWaveProgress(before, after) ||
                (!string.IsNullOrEmpty(after.battleId) && after.battleId != before.battleId) || record.commandId != request.commandId ||
                record.requestFingerprint != BridgeProtocol.ComputeRequestFingerprint(request) || record.sourceBattleId != before.battleId ||
                record.sessionId != before.sessionId || record.sessionId != after.sessionId || record.sourceTurn != before.turn ||
                record.triggerSeq <= before.sequence || record.terminalSeq <= record.triggerSeq || record.terminalSeq > after.sequence) return null;
            var result = record.Clone();
            record = null;
            return result;
        }
    }
}
