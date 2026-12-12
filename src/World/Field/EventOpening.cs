using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        internal static CustomSettleDecision EvaluateBoundEventOpening(WorldSnapshotDto snapshot, bool chooser,
            bool panel, bool reward, bool items, bool dialogue, bool deadline, string detail, bool tileInteraction = false)
        {
            if (snapshot != null && WorldStateReader.IsValidStateHash(snapshot.stateHash))
            {
                if (chooser && snapshot.sceneMode == "field_event_select")
                    return EvaluateFieldEventChooser(snapshot, deadline, true, detail);
                if (panel && snapshot.sceneMode == "event")
                    return EvaluateFieldEventChoice(snapshot, deadline, true, detail);
                if (items && snapshot.sceneMode == "select_item")
                    return EvaluateItemEventChooser(snapshot, deadline, true, detail);
                if (dialogue && snapshot.sceneMode == "dialogue" && snapshot.dialogue != null)
                {
                    string evidence = tileInteraction ? "TILE_EVENT_OPENED" : "FIELD_EVENT_DIALOGUE_OPENED";
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, evidence,
                        "Opened the dialogue dispatched by the bound field event.", detail, "DialogueUI", evidence);
                }
                var opened = EvaluateMapEventReward(snapshot, reward, detail);
                if (opened != null) return opened;
            }
            return deadline ? CustomSettleDecision.Unknown(504, "OUTCOME_UNKNOWN",
                "Could not verify an interface opened by the bound field event.", "ACTION_EVIDENCE_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        internal static bool IsBoundEventDialogue(object previousConversation, object currentConversation,
            bool dispatched, object guardConversation)
        {
            return currentConversation != null && !ReferenceEquals(previousConversation, currentConversation) &&
                (dispatched || ReferenceEquals(guardConversation, currentConversation));
        }

        // AttackMonster sets BattleStartFlag synchronously. BattleStartCo clears it
        // when switching scenes, before the next world snapshot may see the battle.
        internal sealed class GuardEncounter
        {
            private readonly string session;
            private readonly long sequence;
            private readonly object previousBattle;
            private readonly object source;
            private object observedBattle;
            private bool started;

            internal GuardEncounter(string session, long sequence, object source, object previousBattle)
            {
                this.session = session;
                this.sequence = sequence;
                this.source = source;
                this.previousBattle = previousBattle;
            }

            internal void Returned(object guardOwner, bool sameTile, bool wasIdle, bool guardCleared, bool starting)
            {
                started = source != null && ReferenceEquals(guardOwner, source) && sameTile &&
                    wasIdle && guardCleared && starting;
            }

            internal bool ObserveBattle(object battle)
            {
                if (!started || battle == null || ReferenceEquals(previousBattle, battle)) return false;
                if (observedBattle == null) observedBattle = battle;
                return ReferenceEquals(observedBattle, battle);
            }

            internal bool Matches(WorldSnapshotDto latest, bool bound, object battle)
            {
                return bound && latest != null && !string.IsNullOrEmpty(session) &&
                    latest.sessionId == session && latest.sequence > sequence && latest.sceneMode == "battle" &&
                    WorldStateReader.IsValidStateHash(latest.stateHash) && ObserveBattle(battle);
            }
        }

        internal sealed class ItemEventReceiptProbe
        {
            private readonly string session;
            private readonly long sequence;
            private GuardEncounter encounter;
            private readonly EventObject source;
            private readonly Func<bool> sameTile;
            private UnityEngine.Events.UnityEvent normalEvent;
            private UnityEngine.Events.UnityEvent fastEvent;
            private SelectItemUI opened;
            private UI_Camp priorCampItems, openedCampItems;
            private StageCamp_RedWaste campItemOwner;
            private RewardInven openedReward;
            private FieldEventSelect previousChooser;
            private RandomEventUI previousPanel;
            private SelectItemUI previousItems;
            private RewardInven previousReward;
            private Dialogue previousConversation;
            private Dialogue openedConversation;
            private SelectSkillList previousSkills;
            private BuyWindow previousStore;
            private SelectSkillList openedSkills;
            private BuyWindow openedStore;
            private bool battleStarted;
            private Dialogue guardDialogue;
            private bool guarded;
            private bool locked;
            private bool dispatched;

            internal ItemEventReceiptProbe(WorldSnapshotDto before, EventObject source, Func<bool> sameTile)
            {
                session = before.sessionId;
                sequence = before.sequence;
                this.source = source;
                this.sameTile = sameTile;
            }

            internal bool Arm(EventObject triggered)
            {
                if (!ReferenceEquals(triggered, source) || !sameTile() || source == null || source.BUseless)
                    return false;
                previousChooser = WorldStateReader.FindActive<FieldEventSelect>();
                previousPanel = WorldStateReader.FindActive<RandomEventUI>();
                previousItems = WorldStateReader.FindActive<SelectItemUI>();
                priorCampItems = WorldStateReader.FindActive<UI_Camp>();
                previousReward = WorldStateReader.FindActive<RewardInven>();
                var dialogue = WorldStateReader.FindActiveDialogue();
                previousConversation = dialogue != null ? dialogue._currentDialogue : null;
                previousSkills = WorldStateReader.FindActive<SelectSkillList>();
                previousStore = WorldStateReader.FindActive<BuyWindow>();
                // Capture ownerless result UIs during the bound dispatch and require a new instance.
                guarded = source.Monster && source.MonsterEvent != null;
                locked = !guarded && source.Lock && source.unlockEvent != null;
                if (guarded)
                {
                    if (!ReferenceEquals(source.MonsterEvent.MyEventObject, source) ||
                        FieldSystem.instance == null || FieldSystem.instance.BattleStartFlag ||
                        (BattleSystem.instance != null && BattleSystem.instance.gameObject.activeInHierarchy &&
                         !BattleSystem.instance.BattleEndBool)) return false;
                    guardDialogue = source.MonsterEvent.Act;
                }
                if (guarded || locked) return true;
                normalEvent = source.TargetEvent;
                fastEvent = source.TargetEvent_FastMode;
                if (normalEvent != null) normalEvent.AddListener(Observe);
                if (fastEvent != null && !ReferenceEquals(fastEvent, normalEvent)) fastEvent.AddListener(Observe);
                return true;
            }

            private void Observe()
            {
                try
                {
                    if (!sameTile()) return;
                    dispatched = true;
                    openedCampItems = WorldStateReader.FindActive<UI_Camp>();
                    if (openedCampItems != null) campItemOwner = openedCampItems.Main as StageCamp_RedWaste;
                    BoundDialogue();
                    openedReward = WorldStateReader.FindActive<RewardInven>();
                    opened = WorldStateReader.FindActive<SelectItemUI>();
                    openedSkills = WorldStateReader.FindActive<SelectSkillList>();
                    openedStore = WorldStateReader.FindActive<BuyWindow>();
                    var field = FieldSystem.instance;
                    battleStarted = field != null && field.BattleStartFlag;
                }
                catch (Exception) { }
                finally { Detach(); }
            }

            private FieldEventSelect BoundChooser()
            {
                var chooser = WorldStateReader.FindActive<FieldEventSelect>();
                return chooser != null && !ReferenceEquals(previousChooser, chooser) &&
                    ReferenceEquals(chooser.EVObj, source) && source.Tile != null &&
                    ReferenceEquals(chooser.MainTile, source.Tile) ? chooser : null;
            }

            private RandomEventUI BoundPanel()
            {
                var panel = WorldStateReader.FindActive<RandomEventUI>();
                return panel != null && !ReferenceEquals(previousPanel, panel) && !panel.Destoryed &&
                    panel.MainEventData != null && ReferenceEquals(panel.MainEventObject, source) ? panel : null;
            }

            private Dialogue BoundDialogue()
            {
                // The bound UnityEvent can start the conversation later on the shared DialogueUI.
                var dialogue = WorldStateReader.FindActiveDialogue();
                var conversation = dialogue != null ? dialogue._currentDialogue : null;
                if (conversation == null) return null;
                if (openedConversation == null &&
                    IsBoundEventDialogue(previousConversation, conversation, dispatched, guardDialogue))
                    openedConversation = conversation;
                return ReferenceEquals(openedConversation, conversation) ? conversation : null;
            }

            internal void ActivateGuard(MonsterGuardEvent guard)
            {
                var field = FieldSystem.instance;
                var previous = BattleSystem.instance;
                bool idle = guarded && source.Monster && ReferenceEquals(source.MonsterEvent, guard) &&
                    field != null && !field.BattleStartFlag && SaveManager.NowData != null &&
                    SaveManager.NowData.GameOptions.FastMode;
                var owner = guard.MyEventObject;
                encounter = new GuardEncounter(session, sequence, source, previous);
                guard.Activate();
                // MonsterEnd also clears neighbouring guards. Attribute the edge only
                // to the owner of this synchronous dispatch, never to later polling.
                bool bound = source != null && guard != null && ReferenceEquals(source.MonsterEvent, guard) &&
                    ReferenceEquals(guard.MyEventObject, source) && sameTile();
                encounter.Returned(owner, bound, idle, source != null && !source.Monster,
                    field != null && ReferenceEquals(field, FieldSystem.instance) && field.BattleStartFlag);
            }

            internal object Signal(EventObject triggered)
            {
                if (source == null || !ReferenceEquals(triggered, source) || !sameTile()) return null;
                if (openedCampItems != null && !ReferenceEquals(priorCampItems, openedCampItems))
                    return Tuple.Create(openedCampItems.GetInstanceID(), openedCampItems.Inven != null &&
                        openedCampItems.Inven.InventoryItems != null ? openedCampItems.Inven.InventoryItems.Count : -1);
                var chooser = BoundChooser();
                if (chooser != null)
                {
                    int count = chooser.Align != null
                        ? chooser.Align.GetComponentsInChildren<FieldEventSelectButton>(false).Length
                        : chooser.GetComponentsInChildren<FieldEventSelectButton>(false).Length;
                    return count > 0 ? (object)Tuple.Create(chooser.GetInstanceID(), count) : null;
                }
                var panel = BoundPanel();
                if (panel != null) return Tuple.Create(panel.GetInstanceID(), panel.ButtonList != null ? panel.ButtonList.Count : 0);
                if (MatchesReward(triggered) && openedReward.MyInven != null && openedReward.MyInven.InventoryItems != null)
                    return Tuple.Create(openedReward.GetInstanceID(), openedReward.MyInven.InventoryItems.Count);
                var conversation = BoundDialogue();
                if (conversation != null) return conversation.GetInstanceID();
                if (opened != null && !ReferenceEquals(previousItems, opened) &&
                    ReferenceEquals(WorldStateReader.FindActive<SelectItemUI>(), opened))
                    return Tuple.Create(opened.GetInstanceID(), CampAnvilActions.ResultButtons(opened).Count);
                var battle = BattleSystem.instance;
                var camp = source.MainBaseEventObject as Camp;
                bool linked = encounter != null && battle != null && battle.gameObject.activeInHierarchy &&
                    !battle.BattleEndBool && encounter.ObserveBattle(battle);
                return Tuple.Create(locked && !source.Lock, battleStarted || linked,
                    battle != null && battle.isActiveAndEnabled, ItemUsed(),
                    camp != null && WorldStateReader.IsCampUiVisible(camp.UIObject));
            }

            internal CustomSettleDecision Evaluate(EventObject triggered, WorldSnapshotDto latest, bool deadline, string detail,
                bool tileInteraction = false)
            {
                bool bound = source != null && ReferenceEquals(triggered, source) && sameTile();
                var opening = EvaluateBoundEventOpening(latest, bound && BoundChooser() != null, bound && BoundPanel() != null,
                    bound && MatchesReward(triggered), bound && Matches(triggered, latest),
                    bound && BoundDialogue() != null, false, detail, tileInteraction);
                if (opening.done) return opening;
                if (bound && latest != null && WorldStateReader.IsValidStateHash(latest.stateHash))
                {
                    if (dispatched && openedCampItems != null && campItemOwner != null &&
                        ReferenceEquals(openedCampItems, WorldStateReader.ResolveActivePopupRoot()) &&
                        IsCampItemPanelObserved(latest, campItemOwner, priorCampItems, openedCampItems,
                            openedCampItems.Main) && latest.campItems != null)
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "CRIMSON_CAMP_ITEMS_OPENED",
                            "Opened the selected fire's item panel.", detail, "UI_Camp", "CRIMSON_CAMP_ITEMS_OPENED");
                    var battle = BattleSystem.instance;
                    if (encounter != null && battle != null && battle.gameObject.activeInHierarchy &&
                        !battle.BattleEndBool && encounter.Matches(latest, bound, battle))
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "TILE_BATTLE_STARTED",
                            "Entered the selected tile's guard battle. The tile reward and lock are unverified.",
                            detail, null, "TILE_BATTLE_STARTED");
                    if (battleStarted && latest.sceneMode == "battle")
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "TILE_BATTLE_STARTED",
                            "Started the selected tile's encounter.", detail, null, "TILE_BATTLE_STARTED");
                    var camp = source.MainBaseEventObject as Camp;
                    if (latest.sceneMode == "camp" && latest.camp != null && camp != null &&
                        dispatched && WorldStateReader.IsCampUiVisible(camp.UIObject) && camp.UIObject.MainCampScript == camp)
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "CAMP_OPENED",
                            "Opened the selected camp tile's facilities.", detail, "CampUI", "CAMP_OPENED");
                    bool skillChoice = latest.sceneMode == "select_skill" && latest.selectSkill != null &&
                        latest.selectSkill.options.Count > 0 && openedSkills != null &&
                        !ReferenceEquals(openedSkills, previousSkills) && ReferenceEquals(openedSkills, WorldStateReader.FindActive<SelectSkillList>());
                    bool store = latest.sceneMode == "store" && latest.storeDetail != null && openedStore != null &&
                        !ReferenceEquals(openedStore, previousStore) && ReferenceEquals(openedStore, WorldStateReader.FindActive<BuyWindow>());
                    if (skillChoice || store)
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "TILE_EVENT_OPENED",
                            "Opened the interface dispatched by the selected tile.", detail, latest.activeUiType, "TILE_EVENT_OPENED");
                    if (latest.sceneMode == "overworld" && latest.overworld != null && !latest.overworld.movementLocked &&
                        ((locked && !source.Lock) || ItemUsed()))
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "TILE_EVENT_APPLIED",
                            "Verified the selected tile interaction.", detail, null, "TILE_EVENT_APPLIED");
                }
                return deadline ? EvaluateBoundEventOpening(latest, false, false, false, false, false, true, detail) : opening;
            }

            internal void Detach()
            {
                if (normalEvent != null) normalEvent.RemoveListener(Observe);
                if (fastEvent != null && !ReferenceEquals(fastEvent, normalEvent)) fastEvent.RemoveListener(Observe);
                normalEvent = null;
                fastEvent = null;
            }

            private bool ItemUsed()
            {
                var chest = source.GetComponent<ShareEvents>();
                return dispatched && (source.BUseless || (chest != null && chest.HiddenChestInfo != null && chest.HiddenChestInfo.Used));
            }

            internal bool MatchesReward(EventObject triggered)
            {
                return source != null && ReferenceEquals(triggered, source) && sameTile() &&
                    openedReward != null && !ReferenceEquals(previousReward, openedReward) && ReferenceEquals(WorldStateReader.FindActive<RewardInven>(), openedReward);
            }

            internal bool Matches(EventObject triggered, WorldSnapshotDto snapshot)
            {
                if (source == null || !ReferenceEquals(triggered, source) || !sameTile() ||
                    opened == null || ReferenceEquals(previousItems, opened) || !ReferenceEquals(WorldStateReader.FindActive<SelectItemUI>(), opened) ||
                    snapshot == null || snapshot.selectItem == null)
                    return false;
                List<RandomItemBtn> buttons = CampAnvilActions.ResultButtons(opened);
                if (buttons.Count != snapshot.selectItem.items.Count || buttons.Count == 0) return false;
                for (int index = 0; index < buttons.Count; index++)
                {
                    RandomItemBtn button = buttons[index];
                    ItemBase item = CampAnvilActions.ResultItem(button);
                    int identity;
                    if (!button.isActiveAndEnabled || !ReferenceEquals(button.Main, opened) ||
                        item == null || !snapshot.selectItem.itemInstances.TryGetValue(index, out identity) ||
                        CampAnvilActions.Identity(item) != identity)
                        return false;
                }
                return true;
            }
        }
    }
}
