using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using UnityEngine;
using Sanctuary = ChronoArkGameBridge.EndgameSanctuaryActions;
using TrueEnding = ChronoArkGameBridge.EndgameTrueEndingActions;
using ChronoArkGameBridge;

internal static class EndgameSuiteEntryPoint
{
    public static int Main()
    {
        CommandExecutorDynamicTests.EndgameTests.RunAll();
        return CommandExecutorDynamicTests.Main();
    }
}

public static partial class CommandExecutorDynamicTests
{
    internal static class EndgameTests
    {
        internal static void RunAll()
        {
            Run("Terminal_HarmonyTargetsInShippedGame", TerminalHookSignatures);
            BattleAuditFixesTests.RunAll();
            Run("Lucy_AccelerateNativeDataAndTargets", Accelerate);
            Run("Lucy_AccelerateClonedHandPublication", ClonedAcceleration);
            Run("Lucy_AccelerateSettlement", () => ReadyCard("skill", false));
            Run("Lucy_AccelerateWrongTarget", () => ReadyCard("wrongAcceleration", false));
            Run("Terminal_ExplicitGroupAnchorMayBeLast", GroupAnchor);
            foreach (string shape in new[] { "Misc", "allskill", "all_ally", "all", "self", "random_enemy",
                "enemy", "ally", "otherally", "enemy_PlusRandom", "deathally", "all_enemy", "all_onetarget",
                "external", "oldCast", "wrongSkill", "wrongCaster", "wrongTarget", "wrongHandTarget" })
            {
                string current = shape;
                Run("Terminal_CountingCard_" + current, () => ReadyCard(current));
            }
            foreach (string key in new[] { "Misc", "all_ally", "all", "self", "random_enemy" })
            {
                string current = key;
                Run("Terminal_ImmediateLucy_" + current, () => ReadyCard(current, false));
            }
            Run("Endgame_SanctuaryOnlyExposesRevealedChestRequirements", ChestVisibility);
            Run("Endgame_FreeChestRequiresFreshBoundReadableReward", FreeChest);
            Run("Endgame_KeyChestRequiresOneKeyAndBoundReward", KeyChest);
            Run("Endgame_MappingRequiresConsumptionAndOpenOrNativeMarkerDelta", Mapping);
            Run("Endgame_MappingSettlesFromPublicFalseViewMarkers", MappingPreview);
            Run("Endgame_TeleportRequiresSettledRelocationAndConsumption", Teleport);
            Run("Endgame_MasterCutsceneAndWalkableMapHandoff", MasterHandoff);
            Run("Endgame_ProgramMasterRequiresExactBattleOrStoryMap", ProgramMaster);
            Run("Endgame_Stage3CampTouchPortalAndOrdinaryExit", () =>
            {
                var tile = new VisibleTileDto { reachable = true, walkable = true };
                var portal = CampActions.MakeFacilityApproach(tile, CampActions.TouchExitLabel(true, false, false));
                var normal = CampActions.MakeFacilityApproach(tile, CampActions.TouchExitLabel(false, true, false));
                Assert(portal.commandType == TrueEnding.PortalEnter && portal.label.Contains("Main Story Portal") &&
                    normal.commandType == "overworld_move_tile" && normal.label.Contains("Camp Exit"),
                    "the effective TouchEvent binding distinguishes the two visible exits");
            });
            Run("Endgame_KingDoorPublishesOnlyItsNativeWalkContract", KingDoorPublication);
            Run("Endgame_KingRoomTransitionAndIntroRequireBoundWitnesses", KingOpeningWitnesses);
            Run("Endgame_KingBoundForegroundUnlock", KingUnlock);
            Run("Endgame_HealthRoutesOnlyForegroundUnlock", KingInputRoute);
            Run("Endgame_KingUnlockPreservesBoundSkillWitness", () => ScriptedPlayCard(false, "BOUND_SKILL_USED", queue: Sanctuary.KingQueue));
            Run("Endgame_KingUnlockRequiresCommandWitness", () => ScriptedPlayCard(false, queue: Sanctuary.KingQueue));
            Run("Endgame_TeleportNoHitRequiresExactHandler", ScrollNoHit);
            Run("Endgame_ScrollRejectsMaskedWrongSlotAndNonStage", ScrollGuards);
            Run("Endgame_KingVictoryDialogueCreditsAndNormalResult", King);
            Run("Endgame_KingRejectsPrematureWrongEndingAndStaleRun", KingCounterexamples);
            Run("Endgame_ResultArtworkVerifiesNormalAndTrueEndingWithoutText", EndingArtwork);
            Run("Endgame_NecklaceReaderAcceptsFourVariantsFromVisibleSlots", NecklaceVisibility);
            Run("Endgame_NecklaceSubmissionRejectsWrongMissingOrUnboundItems", NecklaceGuards);
            Run("Endgame_NecklaceExactConsumptionAndBoundPortalActivation", NecklaceSubmission);
            Run("Endgame_PortalRequiresFreshActiveMasterMap", Portal);
            Run("Endgame_AzarEarlyPhaseTransitionsNeverSettleVictory", AzarPhases);
            Run("Endgame_AzarFinalDefeatRequiresNativeBindingAndPostBattle", AzarVictory);
            Run("Endgame_ChoiceReaderRequiresVisibleOwnedReadableButtons", ChoiceReader);
            Run("Endgame_ChoiceClicksExactCurrentOptionAndRejectsStaleBindings", ChoiceGuards);
            Run("Endgame_ChoiceRequiresExactReceiptAndActualProgress", ChoiceSettlement);
            Run("Endgame_ProbeWaitsAcrossFramesAndFailsClosedAtDeadline", FrameSettlement);
            Run("Endgame_NativeILContractsMatchShippedAssembly", NativeContracts);
            Run("Endgame_WorldFramePipelineRoutesSanctuaryChestsAndScrolls", SanctuaryWiring);
            Run("Endgame_Stage3CampPublishesAndSettlesTrueEndingRoute", () => CampEndingWiring("Stage3_Camp"));
            Run("Endgame_Stage4CampPublishesAndSettlesTrueEndingRoute", () => CampEndingWiring("Stage4_Camp"));
            Run("Endgame_TrueEndingRouteRejectsEarlierCampsAndMissingBindings", CampRouteGuards);
            Run("Endgame_WorldFramePipelineRoutesEndingChoice", EndingWiring);
            Run("Endgame_LastBattleAfter1PublishesInteractiveChoicesAlongsideDisabledChoice", FinalEndingChoice);
            Run("Endgame_ChoiceRequiresCurrentNodeAndNativeId", EndingChoiceBinding);
            Run("Endgame_StoryGapsAreNeverArk", StoryGaps);
            Run("Endgame_ProgramMasterFixedAbilityVictoryHandoff", () =>
            {
                ProgramMasterVictoryReceipt(TrueEnding.MasterQueue, field: false, witness: "BOUND_SKILL_USED");
                ProgramMasterVictoryReceipt(TrueEnding.MasterQueue, field: false, witness: null);
            });
            Run("Endgame_ProgramMasterFieldVictoryReceipts", () =>
            {
                ProgramMasterVictoryReceipt(TrueEnding.FinalStoryQueue, true, "BOUND_SKILL_USED");
                ProgramMasterVictoryReceipt(TrueEnding.MasterQueue, true, "BOUND_SKILL_USED", "play_card");
                ProgramMasterVictoryReceipt(TrueEnding.MasterQueue, true, "BOUND_ITEM_CONSUMED", "use_battle_item");
                ProgramMasterVictoryReceipt(TrueEnding.MasterQueue, true, "TURN_END_ENTERED_ENEMY_TURN", "end_turn");
                ProgramMasterVictoryReceipt(TrueEnding.MasterQueue, true, "WAIT_TURN_USED", "wait_turn");
                ProgramMasterVictoryReceipt(TrueEnding.MasterQueue, true, null);
            });
            Run("Endgame_PublicActionsRejectStaleItemKeysAndEndingLabels", PayloadWiring);
            Run("Endgame_BattlePipelineSuppressesScriptedVictoryRewards", BattleWiring);
            Run("Endgame_AzarQueuedEffectCannotVerifyUnexecutedPlayCard", () => ScriptedPlayCard(false));
            Run("Endgame_AzarDialogueWithBoundSkillUseSettlesPlayCard", () => ScriptedPlayCard(true, "BOUND_SKILL_USED"));
            Run("Endgame_AzarDialogueAfterExternalCardRemovalDoesNotSettlePlayCard", () => ScriptedPlayCard(true));
            Run("Endgame_AzarReadyFrameAfterExternalCardRemovalWaitsForDialogue",
                () => ScriptedPlayCard(true, firstPollReady: true));
            Run("Endgame_KingReadyFrameWithBoundSkillUseSettlesPlayCard",
                () => ScriptedPlayCard(true, "BOUND_SKILL_USED", firstPollReady: true, queue: Sanctuary.KingQueue));
            Run("Endgame_AzarTurn3WeaknessScopeHandsOffToModal7",
                () => ScriptedCardModal(TrueEnding.AzarQueue, "SelectSkillList"));
            Run("Endgame_AzarPhaseDialogueExposesItsActionableChoice",
                () => ScriptedCardModal(TrueEnding.AzarQueue, "DialogueUI"));
            Run("Endgame_KingAllAllyCardHandsOffToDialogue",
                () => ScriptedCardModal(Sanctuary.KingQueue, "DialogueUI"));
            Run("Endgame_ProgramMasterBothFormsHandOffToSkillSelection", () =>
            {
                ScriptedCardModal(TrueEnding.MasterQueue, "SelectSkillList");
                ScriptedCardModal(TrueEnding.FinalStoryQueue, "SelectSkillList");
            });
            Run("ProgramMaster_BoundPlayOpensItemChoice", () => ScriptedCardModal(TrueEnding.MasterQueue, "SelectItemUI"));
            Run("ProgramMaster_ItemChoiceCannotProveUnexecutedPlay", () => ScriptedCardModal(TrueEnding.MasterQueue, "SelectItemUI", false));
            Run("Endgame_AzarExternalCardRemovalWithFreshModalRemainsUnverified",
                () => ScriptedCardModal(TrueEnding.AzarQueue, "SelectSkillList", executeSkill: false));
            Run("Endgame_ProgramMasterWrongSkillWithFreshModalRemainsUnverified",
                () => ScriptedCardModal(TrueEnding.MasterQueue, "SelectSkillList", wrongSkill: true));
            Run("Endgame_AzarBoundSkillDoesNotSettlePreExistingModal",
                () => ScriptedCardModal(TrueEnding.AzarQueue, "SelectSkillList", preExistingModal: true));
            Run("Endgame_AzarPlayCardRejectsPrematureVictoryReward", () => CheckPlayCardAfterTerminalFrame(TrueEnding.AzarQueue));
            Run("Endgame_AzarDuelWaitsForHandoffWithoutInferringVictory", AzarDuelDelay);
            Run("Endgame_AzarDuelAfterHudTeardownRequiresBoundDeathReward", AzarDuelHandoff);
            Run("Endgame_ProgramMasterBodyBreakQueueGetsTimeNotVictory", ProgramMasterBodyBreak);
        }

        private static EndgameFrame Frame(string mapKey = Sanctuary.StageKey)
        {
            return new EndgameFrame { Session = "session", Sequence = 5, Ready = true,
                MapKey = mapKey, Map = new object(), Run = new object() };
        }

        private static EndgameFrame Next(EndgameFrame before)
        {
            return new EndgameFrame { Session = before.Session, Sequence = before.Sequence + 1,
                Ready = true, MapKey = before.MapKey, Map = before.Map, Run = before.Run };
        }

        private static void KingDoorPublication()
        {
            var snap = new WorldSnapshotDto
            {
                runMeta = new RunMetaDto(),
                overworld = new OverworldMapDto { stageKey = Sanctuary.StageKey, playerX = 17, playerY = 14 }
            };
            var door = new VisibleTileDto
            {
                x = 18, y = 15, tileType = "Boss", isBossTile = true, walkable = true, reachable = true,
                open = false, endgameInteractable = Sanctuary.KingEntranceAvailable(false, true, true, true, true, true)
            };
            snap.overworld.visibleTiles.Add(door);
            WorldStateReader.PopulateOverworldTileActions(snap);
            Assert(snap.availableWorldActions.Count == 1 && snap.availableWorldActions[0].enabled &&
                snap.availableWorldActions[0].commandType == "overworld_interact_tile" &&
                snap.availableWorldActions[0].label.Contains("King Room"),
                "the publicly revealed door is actionable from an adjacent tile before Info.Open");

            snap.availableWorldActions.Clear();
            snap.overworld.playerX = 18;
            snap.overworld.playerY = 15;
            door.open = true;
            door.endgameInteractable = Sanctuary.KingEntranceAvailable(false, true, true, true, true, false);
            WorldStateReader.PopulateOverworldTileActions(snap);
            Assert(snap.availableWorldActions.Count == 0, "inside the room, the old grid coordinate cannot republish the door");
            Assert(!Sanctuary.KingEntranceAvailable(false, false, true, true, true, true) &&
                !Sanctuary.KingEntranceAvailable(false, true, false, true, true, true) &&
                !Sanctuary.KingEntranceAvailable(false, true, true, false, true, true) &&
                !Sanctuary.KingEntranceAvailable(false, true, true, true, false, true) &&
                !Sanctuary.KingEntranceAvailable(true, true, true, true, true, true),
                "locked, stale, unbound, disabled and already-cleared doors are ineligible");
            Assert(!Sanctuary.AtBoundContact(door, door, false), "a requested entrance cannot run before contact");
            var stoppedAt = new Vector2(132.245f, 50.030f);
            Assert(Sanctuary.KingApproachDirection(stoppedAt, new Vector2(134.13f, 50.030f)) == "D",
                "guidance uses a point on the room trigger in world space, even at grid (18,15)");
        }

        private static void KingOpeningWitnesses()
        {
            var before = Frame();
            var binding = new EndgameFrameBinding(before);
            var after = Next(before);
            var room = new object();
            var dialogue = new object();
            Assert(Sanctuary.EvaluateKingOpening(binding, after, room, room, "overworld", null, false).evidenceType ==
                "KING_ROOM_ENTERED", "the exact native destination verifies entrance without starting battle");
            Assert(!Sanctuary.EvaluateKingOpening(binding, after, room, new object(), "overworld", null, true).ok,
                "a different room cannot verify the entrance");
            Assert(Sanctuary.EvaluateKingOpening(binding, after, dialogue, dialogue, "dialogue", null, false).evidenceType ==
                "KING_INTRO_OPENED", "the room's dialogue proves the intro");
            Assert(!Sanctuary.EvaluateKingOpening(binding, after, dialogue, new object(), "dialogue", null, true).ok &&
                !Sanctuary.EvaluateKingOpening(binding, after, dialogue, dialogue, "battle", "UnrelatedQueue", true).ok &&
                !Sanctuary.EvaluateKingOpening(binding, after, dialogue, null, "battle", Sanctuary.KingQueue, true).ok,
                "an unrelated modal, wrong queue or unbound battle cannot settle");
            Assert(Sanctuary.EvaluateKingOpening(binding, after, dialogue, dialogue, "battle", Sanctuary.KingQueue, false).evidenceType ==
                "KING_BATTLE_ENTERED", "the bound battle requires the Forgotten King queue");
            after.Run = new object();
            Assert(!Sanctuary.EvaluateKingOpening(binding, after, room, room, "overworld", null, true).ok,
                "the old command cannot settle from a different run");
        }

        private static void ChestVisibility()
        {
            Assert(Sanctuary.DescribeChest("Stage4_1", Sanctuary.FreeChest, true, false, 0) == null, "wrong stage");
            Assert(Sanctuary.DescribeChest(Sanctuary.StageKey, Sanctuary.KeyedChest, false, false, 2) == null, "unrevealed lock");
            Assert(Sanctuary.DescribeChest(Sanctuary.StageKey, Sanctuary.KeyedChest, true, true, 2) == null, "spent chest");
            var keyed = Sanctuary.DescribeChest(Sanctuary.StageKey, Sanctuary.KeyedChest, true, false, null);
            Assert(keyed.requiresKey && !keyed.canOpen, "keyed chest fails closed when keys are unreadable");
            Assert(!Sanctuary.DescribeChest(Sanctuary.StageKey, Sanctuary.FreeChest, true, false, null).requiresKey, "free chest");
        }

        private static void FreeChest()
        {
            var before = Frame();
            var after = Next(before);
            var chest = new object();
            var reward = new object();
            object active = reward;
            int calls = 0;
            var dto = Sanctuary.DescribeChest(before.MapKey, Sanctuary.FreeChest, true, false, 0);
            Action open = () => { calls++; active = reward; };
            Assert(Sanctuary.ChestProbe.TryOpen(before, dto, chest, 0, () => true, () => active, open) == null && calls == 0,
                "a preexisting reward blocks the trigger");
            active = null;
            var probe = Sanctuary.ChestProbe.TryOpen(before, dto, chest, 0, () => true, () => active, open);
            Assert(calls == 1 && !probe.Evaluate(after, chest, 0, reward, false, false).done, "raw window is insufficient");
            AssertChestUnknown(probe.Evaluate(after, new object(), 0, reward, true, true), "another spent chest");
            AssertChestUnknown(probe.Evaluate(after, null, 0, reward, true, true), "chest never consumed");
            AssertChestUnknown(probe.Evaluate(after, chest, 0, new object(), true, true), "different reward");
            AssertChestUnknown(probe.Evaluate(after, chest, 0, reward, false, true), "unreadable reward");
            AssertChestUnknown(probe.Evaluate(after, chest, 1, reward, true, true), "free chest changed key count");
            Assert(!probe.Evaluate(before, chest, 0, reward, true, true).ok, "stale frame");
            Assert(probe.Evaluate(after, chest, 0, reward, true, false).modalType == "reward", "fresh bound reward");
        }

        private static void KeyChest()
        {
            var before = Frame();
            var after = Next(before);
            var chest = new object();
            var reward = new object();
            object active = null;
            int calls = 0;
            Action open = () => { calls++; active = reward; };
            var dto = Sanctuary.DescribeChest(before.MapKey, Sanctuary.KeyedChest, true, false, 2);
            Assert(Sanctuary.ChestProbe.TryOpen(before, dto, chest, 0, () => true, () => active, open) == null && calls == 0,
                "revalidate keys even for a previously available command");
            Assert(Sanctuary.ChestProbe.TryOpen(before, dto, chest, 2, () => false, () => active, open) == null && calls == 0,
                "revalidate reachability");
            var probe = Sanctuary.ChestProbe.TryOpen(before, dto, chest, 2, () => true, () => active, open);
            Assert(calls == 1 && !probe.Evaluate(after, chest, 2, reward, true, false).done, "key still present");
            Assert(!probe.Evaluate(after, null, 1, null, false, false).done, "key debit alone waits for the reward");
            AssertChestUnknown(probe.Evaluate(after, chest, 2, reward, true, true), "failed key deduction");
            AssertChestUnknown(probe.Evaluate(after, chest, 1, null, false, true), "key debit without reward");
            AssertChestUnknown(probe.Evaluate(after, chest, 1, new object(), true, true), "key debit with unrelated reward");
            AssertChestUnknown(probe.Evaluate(after, null, 1, reward, true, true), "key debit without chest consumption");
            Assert(!probe.Evaluate(after, chest, 0, reward, true, true).ok, "two keys spent");
            Assert(!probe.Evaluate(after, chest, null, reward, true, true).ok, "unreadable cost");
            Assert(probe.Evaluate(after, chest, 1, reward, true, false).evidenceType == "SANCTUARY_CHEST_REWARD_READY",
                "exactly one key plus reward");
        }

        private static void AssertChestUnknown(WorldActionExecutor.CustomSettleDecision result, string reason)
        {
            Assert(result.done && !result.ok && result.httpStatusCode == 504 &&
                result.status == CommandStatus.OutcomeUnknown && result.lifecyclePhase == "SANCTUARY_CHEST_UNVERIFIED" &&
                !result.effectObserved &&
                result.retryPolicy == "DO_NOT_RETRY_SAME_INTENT", reason);
        }

        private static Sanctuary.MapView View(int x, int y)
        {
            var cell = new Vector2Int(x, y);
            var view = new Sanctuary.MapView { PlayerTile = cell };
            view.OpenTiles.Add(cell);
            return view;
        }

        private static void Mapping()
        {
            var before = Frame();
            var after = Next(before);
            var item = new Item_Scroll { itemkey = Sanctuary.MappingScroll, StackCount = 2 };
            var bag = new List<ItemBase> { item };
            var view = View(1, 1);
            view.MarkerSource = new object();
            var knownMarker = new Vector2Int(2, 2);
            view.RevealedMarkers.Add(knownMarker);
            var probe = Sanctuary.ScrollProbe.TryUse(before, view, "stage", bag, 0, item.itemkey, x => x == item, () => Sanctuary.ScrollProbe.Invoking.HandlerReturned(item, before.Map, true));
            var newView = View(1, 1);
            newView.MarkerSource = view.MarkerSource;
            newView.RevealedMarkers.Add(knownMarker);
            Assert(!probe.Evaluate(after, newView, bag, false).done, "no effect yet");
            item.StackCount--;
            Assert(probe.Evaluate(after, newView, bag, true).evidenceType == "MAPPING_SCROLL_USED", "consumed without any new tile");
            newView.OpenTiles.Add(knownMarker);
            Assert(probe.Evaluate(after, newView, bag, true).evidenceType == "MAPPING_SCROLL_USED", "changing the display mode of an already revealed tile");
            var revealed = new Vector2Int(3, 4);
            newView.RevealedMarkers.Add(revealed);
            Assert(probe.Evaluate(after, newView, bag, false).evidenceType == "MAPPING_SCROLL_REVEALED_TILES",
                "Fogout(false) can reveal minimap markers without changing Open");
            newView.MarkerSource = new object();
            Assert(probe.Evaluate(after, newView, bag, true).evidenceType == "MAPPING_SCROLL_USED", "changing to another minimap view cannot prove reveal");
            newView.RevealedMarkers.Remove(revealed);
            newView.OpenTiles.Add(revealed);
            Assert(probe.Evaluate(after, newView, bag, false).ok, "new Open tile also witnesses reveal");
            after.Map = new object();
            Assert(!probe.Evaluate(after, newView, bag, true).ok, "new tiles on another map are irrelevant");
        }

        private static void MappingPreview()
        {
            var before = Frame();
            var snap = Snapshot("overworld");
            var item = new Item_Scroll { itemkey = Sanctuary.MappingScroll, StackCount = 1 };
            var bag = new List<ItemBase> { item };
            var action = WorldActionExecutor.MakeEndgameScrollAction(VisibleItem(0, item));
            snap.availableWorldActions.Add(action);
            snap.stateHash = WorldStateReader.ComputeWorldStateHash(snap);

            var origin = new Vector2Int(1, 4);
            var miniMap = new object();
            var initialMap = new Sanctuary.MapView(snap.overworld) { PlayerTile = origin, MarkerSource = miniMap };
            initialMap.OpenTiles.Add(origin);
            using (var harness = new WorldFrameHarness("use_inventory_item", latest =>
            {
                var probe = Sanctuary.ScrollProbe.TryUse(before, initialMap, "stage", bag, 0, item.itemkey, _ => true,
                    () => { Sanctuary.ScrollProbe.Invoking.HandlerReturned(item, before.Map, true); bag[0] = null; });
                return WorldActionExecutor.WorldTriggerResult.PendingEvaluation(latest, "Mapping Scroll", (frame, deadline) =>
                {
                    var map = new Sanctuary.MapView(frame.overworld) { PlayerTile = origin, MarkerSource = miniMap };
                    map.OpenTiles.Add(origin);
                    var afterFrame = Next(before);
                    afterFrame.Ready = frame.sequence > snap.sequence;
                    return probe.Evaluate(afterFrame, map, bag, deadline);
                });
            }, snap, published: action))
            {
                harness.Tick(1, 0);
                harness.Tick(2, 16);
                Assert(harness.TerminalWrites == 0, "the map is not ready for a public effect observation");

                var after = Snapshot("overworld");
                Assert(WorldStateReader.ProjectMapMarker(3, 4, false, false, "treasure") == null &&
                    WorldStateReader.ProjectMapMarker(3, 4, false, true, null) == null, "only a displayed marker counts");
                after.overworld.mapPreviewMarkers.Add(WorldStateReader.ProjectMapMarker(3, 4, false, true, "treasure"));
                WorldStateReader.PopulateOverworldTileActions(after);
                after.sequence++;
                after.stateHash = WorldStateReader.ComputeWorldStateHash(after);
                harness.Snapshot = after;
                harness.Tick(3, 32);

                var result = harness.Receipt();
                Assert(result.ok && result.verification.evidenceType == "MAPPING_SCROLL_REVEALED_TILES",
                    "the public FalseView marker witnessed the reveal");
                var mapJson = Newtonsoft.Json.Linq.JObject.Parse(StateSerializer.SerializeObject(result.worldSnapshot.overworld));
                var preview = (Newtonsoft.Json.Linq.JObject)mapJson["mapPreviewMarkers"][0];
                Assert(preview.Count == 3 && (int)preview["x"] == 3 && (int)preview["y"] == 4 &&
                    (string)preview["mapIcon"] == "treasure" && result.worldSnapshot.overworld.visibleTiles.Count == 0 &&
                    result.worldSnapshot.availableWorldActions.Count == 0, "the receipt exposes the marker only");
            }
        }

        private static void Teleport()
        {
            var before = Frame("Stage1_1");
            var after = Next(before);
            var item = new Item_Scroll { itemkey = Sanctuary.TeleportScroll, StackCount = 1 };
            var bag = new List<ItemBase> { item, null };
            System.Collections.IEnumerator travel = null;
            var probe = Sanctuary.ScrollProbe.TryUse(before, View(1, 1), "stage", bag, 0, item.itemkey, x => true, () =>
            {
                travel = Sanctuary.ScrollProbe.Invoking.TrackTravel(new object[] { null }.GetEnumerator());
                Sanctuary.ScrollProbe.Invoking.HandlerReturned(item, before.Map, false);
            });
            Assert(!probe.Evaluate(after, View(2, 1), bag, true).ok, "movement without consumption");
            bag[0] = null;
            bag[1] = item;
            Assert(!probe.Evaluate(after, View(2, 1), bag, true).ok, "moving the selected scroll in the bag is not consumption");
            bag[1] = null;
            Assert(!probe.Evaluate(after, View(1, 1), bag, false).done, "native silent no-op can still return true");
            Assert(travel.MoveNext() && !probe.Evaluate(after, View(2, 1), bag, false).done, "mid-flight coordinates are provisional");
            Assert(!travel.MoveNext() && probe.Evaluate(after, View(1, 1), bag, true).evidenceType == "TELEPORT_SCROLL_USED",
                "completed same-tile travel");
            var arrived = View(2, 1);
            after.Ready = false;
            Assert(!probe.Evaluate(after, arrived, bag, false).done, "arrival must be stable");
            after.Ready = true;
            Assert(probe.Evaluate(after, arrived, bag, false).evidenceType == "TELEPORT_SCROLL_RELOCATED", "bound arrival");
        }

        private static void ScrollNoHit()
        {
            foreach (string witness in new[] { "none", "wrongItem", "wrongMap", "wrongHandler", "exact" })
            {
                var before = Frame();
                var item = new Item_Scroll { itemkey = Sanctuary.TeleportScroll, StackCount = 1 };
                var bag = new List<ItemBase> { item };
                var probe = Sanctuary.ScrollProbe.TryUse(before, View(1, 1), "stage", bag, 0, item.itemkey, _ => true, () =>
                {
                    if (witness != "none")
                        Sanctuary.ScrollProbe.Invoking.HandlerReturned(witness == "wrongItem" ? new Item_Scroll() : item,
                            witness == "wrongMap" ? new object() : before.Map, witness == "wrongHandler");
                    bag[0] = null;
                });
                var result = probe.Evaluate(Next(before), View(1, 1), bag, true);
                Assert(witness == "exact" ? result.evidenceType == "TELEPORT_SCROLL_USED" :
                    result.status == CommandStatus.OutcomeUnknown, witness);
            }
        }

        private static void ProgramMaster()
        {
            var frame = Frame("MasterMap2");
            var binding = new EndgameFrameBinding(frame);
            var after = Next(frame);
            Assert(TrueEnding.EvaluateProgramMaster(binding, after, "battle", TrueEnding.MasterQueue, false, true)
                .evidenceType == "PROGRAM_MASTER_BATTLE_STARTED", "bound Program Master queue");
            Assert(!TrueEnding.EvaluateProgramMaster(binding, after, "battle", "other", false, true).ok, "wrong queue");
            Assert(!TrueEnding.EvaluateProgramMaster(binding, after, "dialogue", null, true, true).ok, "same SD instance");
            after.Map = new object();
            Assert(!TrueEnding.EvaluateProgramMaster(binding, after, "battle", TrueEnding.MasterQueue, false, true).ok,
                "battle in another field");
            Assert(!TrueEnding.EvaluateProgramMaster(binding, after, "dialogue", null, false, true).ok, "wrong story owner");
            foreach (var scene in new[] { "dialogue", "master_cutscene" })
                Assert(TrueEnding.EvaluateProgramMaster(binding, after, scene, null, true, true)
                    .evidenceType == "PROGRAM_MASTER_STORY_STARTED", "bound replacement story map");
        }

        private static void MasterHandoff()
        {
            var sd = Frame(TrueEnding.UnknownSpaceKey);
            var binding = new EndgameFrameBinding(sd);
            var after = Next(sd);
            after.Ready = false;
            var current = new object();
            Assert(!TrueEnding.EvaluateMasterEntrance(binding, after, current, TrueEnding.MasterScene.Cutscene,
                "battle", true).ok, "stale map plus battle cannot prove entry");
            after.Map = current;
            Assert(TrueEnding.EvaluateMasterEntrance(binding, after, current, TrueEnding.MasterScene.Cutscene,
                "master_cutscene", true).evidenceType == "MASTER_MAP_ENTRANCE_ENTERED", "hidden player does not delay entry");
            Assert(TrueEnding.EvaluateMasterEntrance(binding, after, current, TrueEnding.MasterScene.Cutscene,
                "dialogue", true).modalType == "dialogue", "the entrance can open dialogue before battle");
            Assert(TrueEnding.EvaluateMasterEntrance(binding, after, current, TrueEnding.MasterScene.Cutscene,
                "battle", true).status == CommandStatus.Succeeded, "the entrance can reach battle directly");
            Assert(!TrueEnding.EvaluateMasterEntrance(binding, after, current, TrueEnding.MasterScene.Cutscene,
                "store", true).ok, "an unrelated foreground window cannot settle entry");
            var cutscene = new WorldSnapshotDto();
            WorldStateReader.PublishMasterScene(cutscene, TrueEnding.ClassifyMasterScene(sd.MapKey, typeof(MasterMap_Dialogue)), sd.MapKey, 12, false);
            Assert(cutscene.sceneMode == "master_cutscene" && cutscene.availableWorldActions.Count == 0, "cutscene has no WASD");
            Assert(TrueEnding.ClassifyMasterScene("MasterMap2", typeof(MasterSDMap)) == TrueEnding.MasterScene.Loading,
                "the old SD instance cannot make MasterMap2 actionable");
            var azarBattle = new object();
            var azarBoss = new object();
            var azar = new TrueEnding.AzarProbe(after, azarBattle, TrueEnding.AzarQueue, azarBoss, TrueEnding.AzarKey, 3);
            azar.ObserveNativeDefeat(azarBattle, azarBoss, 3);
            var freeModeDestination = Next(after);
            freeModeDestination.MapKey = "MasterMap2";
            freeModeDestination.Map = new object();
            Assert(azar.Evaluate(freeModeDestination, null, null, null, false, true, false).evidenceType ==
                "AZAR_BATTLE_VICTORY", "bound free-mode victory hands off to the second SD map");
            foreach (string key in new[] { sd.MapKey, "MasterMap2" })
            {
                var snap = new WorldSnapshotDto();
                var owner = key == sd.MapKey ? typeof(MasterSDMap) : typeof(MasterSDMap2);
                var scene = TrueEnding.ClassifyMasterScene(key, owner);
                var input = new WorldStateReader.ArkFieldSceneInput { masterScene = scene, gameStarted = true,
                    hasArkCode = true, hasStageSystem = true, hasStageMap = false, unitySceneName = "Field" };
                Assert(WorldStateReader.ClassifyArkOrFieldScene(input) == WorldStateReader.ArkFieldSceneKind.OverworldStage,
                    "the shared Ark source guard recognizes a tileless endgame field");
                WorldStateReader.PublishMasterScene(snap, scene, key, 13, true);
                Assert(snap.sceneMode == "overworld" && snap.overworld.visibleTiles.Count == 0 && snap.overworld.mapReady,
                    "tileless walkable SD map");
                WorldStateReader.PublishDirectionalWalk(snap, true);
                var job = new WorldActionExecutor.LocomotionJob(1000);
                var startMap = new object();
                Assert(!job.ObserveMasterContact(startMap, startMap, false) &&
                    !job.ObserveMasterContact(startMap, new object(), true) &&
                    job.ObserveMasterContact(startMap, startMap, true), "only physical contact on the bound map hands off native input");
                var controller = Blank<PlayerController>();
                bool previousSelection = PlayerController.ObjectSelected;
                try
                {
                    PlayerController.ObjectSelected = true;
                    controller.DonUpdate = true;
                    controller.Movevec = Vector2.left;
                    WorldActionExecutor.ReleaseWalkingInput(controller, job.MasterTriggerReached);
                    Assert(!controller.DonUpdate && PlayerController.ObjectSelected && controller.Movevec == Vector2.zero,
                        "release scripted force and leave native Update able to dispatch Collision");
                }
                finally { PlayerController.ObjectSelected = previousSelection; }
                WorldStateReader.PublishMasterApproach(snap, Vector2.zero, Vector2.left);
                var hint = snap.availableWorldActions.Find(a => Equals(a.payload["direction"], "A"));
                Assert(hint.label.Contains(key == "MasterMap2" ? "Program Master" : "Master Map 3D"),
                    "directional action identifies its destination");
                Assert(snap.availableWorldActions.Count == 4 && snap.availableWorldActions.TrueForAll(
                    a => a.commandType == "overworld_move_direction"), "SD map exposes physical walking");
            }
        }

        private static void KingInputRoute()
        {
            var unlock = Blank<UnlockWindow>();
            Assert(!WorldStateReader.BattleUnlockOwnsInput(true, null, false), "ordinary battle or hidden unlock");
            Assert(!WorldStateReader.BattleUnlockOwnsInput(true, Blank<SelectSkillList>(), false), "different foreground");
            Assert(WorldStateReader.BattleUnlockOwnsInput(true, unlock, false), "foreground unlock owns world input");
            Assert(!WorldStateReader.BattleUnlockOwnsInput(true, unlock, true), "gift contention wins");
            Assert(!WorldStateReader.BattleUnlockOwnsInput(false, unlock, false), "outside battle");
            var first = new WorldSnapshotDto();
            var replacement = new WorldSnapshotDto();
            WorldStateReader.PublishBattleUnlock(first, 42);
            WorldStateReader.PublishBattleUnlock(replacement, 43);
            Assert(WorldStateReader.ComputeWorldStateHash(first) != WorldStateReader.ComputeWorldStateHash(replacement),
                "identical-looking replacements invalidate the MCP binding");
        }

        private static void KingUnlock()
        {
            var before = Frame();
            var battle = new object();
            var boss = new object();
            var probe = new Sanctuary.KingProbe(before, battle, Sanctuary.KingQueue, boss, Sanctuary.KingKey, null);
            var after = Next(before);
            Assert(!probe.Evaluate(after, null, false, false, foregroundUnlock: true).done, "window alone is insufficient");
            probe.ObserveKingVictory(battle, boss);
            Assert(!probe.Evaluate(after, null, false, false).done, "background unlock does not intercept battle");
            var scene = probe.Evaluate(after, null, false, false, foregroundUnlock: true);
            Assert(scene.modalType == "UnlockWindow" && scene.evidenceType == "FORGOTTEN_KING_UNLOCK_CONFIRMATION_PENDING",
                "foreground confirmation before battle ends");
            var snap = new WorldSnapshotDto();
            WorldStateReader.PublishBattleUnlock(snap, 12);
            Assert(snap.sceneMode == "modal_popup" && snap.eventOutcomeWindowInstanceId == 12 &&
                snap.availableWorldActions.Count == 1 && snap.availableWorldActions[0].commandType == "world_cancel_ui",
                "only the bound world confirmation is published");
            int closed = 0;
            Assert(!WorldActionExecutor.ConfirmBoundUnlock(snap, 13, () => closed++) && closed == 0,
                "replacement foreground window rejects the stale confirmation");
            Assert(WorldActionExecutor.ConfirmBoundUnlock(snap, 12, () => closed++) && closed == 1,
                "one confirmation closes one bound window");
        }

        private static void ScrollGuards()
        {
            var before = Frame();
            var view = View(1, 1);
            var item = new Item_Scroll { itemkey = Sanctuary.TeleportScroll, StackCount = 1 };
            var bag = new List<ItemBase> { item };
            Action shouldNotFire = () => { throw new InvalidOperationException("rejected scroll fired"); };
            Assert(Sanctuary.ScrollProbe.TryUse(before, view, "stage", bag, 0, null, x => true, shouldNotFire) == null,
                "masked item");
            Assert(Sanctuary.ScrollProbe.TryUse(before, view, "stage", bag, 0, Sanctuary.MappingScroll, x => true, shouldNotFire) == null,
                "wrong visible item");
            Assert(Sanctuary.ScrollProbe.TryUse(before, view, "ark", bag, 0, item.itemkey, x => true, shouldNotFire) == null, "non-stage map");
            Assert(Sanctuary.ScrollProbe.TryUse(Frame("Stage4_Camp"), view, "stage", bag, 0, item.itemkey, x => true, shouldNotFire) == null,
                "Stage4_Camp Teleport consumes without moving");
            Assert(Sanctuary.ScrollProbe.TryUse(before, view, "stage", bag, 0, item.itemkey, x => false, shouldNotFire) == null,
                "stale native slot");
        }

        private static void King()
        {
            var before = Frame();
            var after = Next(before);
            var battle = new object();
            var boss = new object();
            var probe = new Sanctuary.KingProbe(before, battle, Sanctuary.KingQueue, boss, Sanctuary.KingKey, null);
            probe.ObserveKingVictory(battle, boss);
            Assert(probe.Evaluate(after, null, false, false, true).evidenceType == "FORGOTTEN_KING_VICTORY_DIALOGUE_READY",
                "the visible dialogue can require further player input");
            var credits = new Sanctuary.EndingSurface { Handle = new object(), CreditsFor = EEndingType.Normal };
            Assert(probe.Evaluate(after, credits, false, false).evidenceType == "FORGOTTEN_KING_CREDITS_READY", "credits ready");
            Assert(!probe.Evaluate(after, credits, true, false).done, "credits are not a result");
            var result = new Sanctuary.EndingSurface { Handle = new object(), Result = EEndingType.Normal };
            Assert(probe.Evaluate(after, result, true, false).evidenceType == "STANDARD_RUN_CLEAR", "bound normal result");
        }

        private static void KingCounterexamples()
        {
            var before = Frame();
            var after = Next(before);
            var battle = new object();
            var boss = new object();
            var result = new Sanctuary.EndingSurface { Handle = new object(), Result = EEndingType.Normal };
            var probe = new Sanctuary.KingProbe(before, battle, Sanctuary.KingQueue, boss, Sanctuary.KingKey, result.Handle);
            probe.ObserveKingVictory(new object(), boss);
            Assert(!probe.Evaluate(after, result, false, false, true).done, "unbound death plus dialogue");
            probe.ObserveKingVictory(battle, boss);
            Assert(!probe.Evaluate(after, result, true, false).done, "old result");
            result.Handle = new object();
            result.Result = EEndingType.TrueEnd;
            Assert(!probe.Evaluate(after, result, true, true).ok, "unrelated ending");
            var credits = new Sanctuary.EndingSurface { Handle = new object(), CreditsFor = EEndingType.TrueEnd };
            Assert(!probe.Evaluate(after, credits, false, true).ok, "true credits cannot confirm the normal route");
            result.Result = EEndingType.Normal;
            after.Run = new object();
            Assert(!probe.Evaluate(after, result, true, true).ok, "different run");
        }

        private static void EndingArtwork()
        {
            var normal = new object();
            var trueEnding = new object();
            Assert(Sanctuary.HasEndingResultArtwork(EEndingType.Normal, normal, normal, trueEnding), "normal result icon");
            Assert(Sanctuary.HasEndingResultArtwork(EEndingType.TrueEnd, trueEnding, normal, trueEnding), "true result icon");
            Assert(!Sanctuary.HasEndingResultArtwork(EEndingType.Normal, trueEnding, normal, trueEnding), "pre-init or wrong result sprite");
            Assert(!Sanctuary.HasEndingResultArtwork(EEndingType.Save, normal, normal, trueEnding), "save outcome is not a clear");
            Assert(!Sanctuary.HasEndingResultArtwork(EEndingType.TrueEnd, null, normal, trueEnding), "missing sprite");
        }

        private static WorldItemDto VisibleItem(int slot, ItemBase item)
        {
            return new WorldItemDto { identified = true, index = slot, key = item.itemkey };
        }

        private static void NecklaceVisibility()
        {
            var bag = new List<ItemBase>();
            var rows = new List<WorldItemDto>();
            foreach (string key in new[] { "LucysNecklace", "LucysNecklace2", "LucysNecklace3", "LucysNecklace4", "Other" })
            {
                var item = new Item_Active { itemkey = key, StackCount = 1 };
                rows.Add(VisibleItem(bag.Count, item));
                bag.Add(item);
            }
            rows[2].identified = false;
            var dto = TrueEnding.DescribeNecklaces(bag, rows, true);
            Assert(dto.canSubmit && string.Join(",", dto.eligibleInventorySlots) == "0,1,3", "native variants, exposed slots only");
            Assert(!TrueEnding.DescribeNecklaces(bag, rows, false).canSubmit, "a closed input gate cannot submit");
            Assert(!TrueEnding.DescribeNecklaces(bag, new[] { rows[4] }, true).canSubmit, "wrong item");
        }

        private static void NecklaceGuards()
        {
            var before = Frame("Stage4_Camp");
            var necklace = new Item_Active { itemkey = "LucysNecklace", StackCount = 1 };
            var bag = new List<ItemBase> { necklace };
            var dto = TrueEnding.DescribeNecklaces(bag, new[] { VisibleItem(0, necklace) }, true);
            var ui = new object();
            var portal = new object();
            Action<ItemBase> shouldNotFire = x => { throw new InvalidOperationException("rejected necklace fired"); };
            Assert(TrueEnding.NecklaceProbe.TrySubmit(before, dto, ui, portal, bag, 0, "LucysNecklace2", x => true, shouldNotFire) == null,
                "valid but wrong variant");
            Assert(TrueEnding.NecklaceProbe.TrySubmit(before, dto, ui, portal, bag, 0, necklace.itemkey, x => false, shouldNotFire) == null,
                "unbound UI or slot");
            bag[0] = null;
            Assert(TrueEnding.NecklaceProbe.TrySubmit(before, dto, ui, portal, bag, 0, necklace.itemkey, x => true, shouldNotFire) == null,
                "missing necklace");
        }

        private static void NecklaceSubmission()
        {
            var before = Frame("Stage4_Camp");
            var after = Next(before);
            var item = new Item_Active { itemkey = "LucysNecklace4", StackCount = 1 };
            var bag = new List<ItemBase> { item };
            var dto = TrueEnding.DescribeNecklaces(bag, new[] { VisibleItem(0, item) }, true);
            var ui = new object();
            var portal = new object();
            var probe = TrueEnding.NecklaceProbe.TrySubmit(before, dto, ui, portal, bag, 0, item.itemkey, x => x == item, x => bag[0] = null);
            Assert(!probe.Evaluate(after, bag, portal, true, true, false).done, "inventory delta alone");
            probe.ObserveApplied(new object(), new[] { item }, true);
            probe.ObserveApplied(ui, new[] { new Item_Active { itemkey = item.itemkey } }, true);
            Assert(!probe.Evaluate(after, bag, portal, true, true, false).done, "unknown window and same-key substitute");
            probe.ObserveApplied(ui, new[] { item }, false);
            Assert(!probe.Evaluate(after, bag, portal, true, true, false).done, "staged without Apply");
            probe.ObserveApplied(ui, new[] { item }, true);
            Assert(!probe.Evaluate(after, bag, new object(), true, true, true).ok, "foreign portal");
            Assert(!probe.Evaluate(after, bag, portal, true, false, false).done, "transition still in progress");
            Assert(probe.Evaluate(after, bag, portal, true, true, false).evidenceType == "NECKLACE_PORTAL_ACTIVATED", "bound portal active");
        }

        private static void Portal()
        {
            var before = Frame("Stage4_Camp");
            var portal = new object();
            int calls = 0;
            Assert(TrueEnding.PortalProbe.TryEnter(before, portal, false, () => true, () => calls++) == null && calls == 0, "hidden portal");
            var probe = TrueEnding.PortalProbe.TryEnter(before, portal, true, () => true, () => calls++);
            var after = Next(before);
            after.MapKey = TrueEnding.UnknownSpaceKey;
            Assert(!probe.Evaluate(after, true, false).done, "save key without live map transition");
            after.Map = new object();
            Assert(!probe.Evaluate(after, false, true).ok, "active map component missing");
            Assert(calls == 1 && probe.Evaluate(after, true, false).evidenceType == "UNKNOWN_SPACE_ENTERED", "verified MasterMap");
        }

        private static void AzarPhases()
        {
            Assert(TrueEnding.UsesScriptedVictory(TrueEnding.AzarQueue) &&
                TrueEnding.UsesScriptedVictory(TrueEnding.MasterQueue) && TrueEnding.UsesScriptedVictory(TrueEnding.FinalStoryQueue) &&
                !TrueEnding.UsesScriptedVictory("unrelated") && Sanctuary.UsesScriptedVictory(Sanctuary.KingQueue),
                "scripted queues suppress generic reward settlement even without a visible HUD");
            var before = Frame(TrueEnding.UnknownSpaceKey);
            var after = Next(before);
            var battle = new object();
            var boss = new object();
            for (int phase = 1; phase <= 2; phase++)
            {
                var probe = new TrueEnding.AzarProbe(before, battle, TrueEnding.AzarQueue, boss, TrueEnding.AzarKey, phase);
                probe.ObserveNativeDefeat(battle, boss, phase);
                Assert(!probe.Evaluate(after, null, null, null, false, true, false).done, "empty battle and generic end are insufficient");
                Assert(probe.Evaluate(after, battle, boss, phase, true, false, false).evidenceType == "AZAR_PHASE_DIALOGUE_READY",
                    "bound cutscene dialogue requires progress");
                Assert(probe.Evaluate(after, battle, boss, phase + 1, false, true, false).evidenceType == "AZAR_NEXT_PHASE_READY",
                    "phase advance does not claim victory");
            }
        }

        private static void AzarVictory()
        {
            var before = Frame(TrueEnding.UnknownSpaceKey);
            var after = Next(before);
            var battle = new object();
            var boss = new object();
            var probe = new TrueEnding.AzarProbe(before, battle, TrueEnding.AzarQueue, boss, TrueEnding.AzarKey, 3);
            probe.ObserveNativeDefeat(battle, new object(), 3);
            Assert(!probe.Evaluate(after, null, null, null, false, true, false).done, "wrong terminal enemy");
            probe.ObserveNativeDefeat(battle, boss, 3);
            Assert(!probe.Evaluate(after, null, null, null, false, false, false).done, "no post-battle handoff");
            Assert(!probe.Evaluate(after, new object(), boss, 3, false, true, true).ok, "replacement battle cannot prove this victory");
            Assert(probe.Evaluate(after, null, null, null, false, true, false).evidenceType == "AZAR_BATTLE_VICTORY",
                "native final phase defeat plus post-battle handoff");
        }

        private static TrueEnding.ChoiceCandidate Option(object owner, string label, Action click)
        {
            return new TrueEnding.ChoiceCandidate { Owner = owner, Button = new object(), Option = new object(),
                Label = label, Visible = true, Interactable = true, Decision = 1, Click = click };
        }

        private static void ChoiceReader()
        {
            var owner = new object();
            var window = new object();
            var option = Option(owner, "Rendered option", () => { });
            var hidden = Option(new object(), "Hidden option", () => { });
            hidden.Visible = false;
            var latest = TrueEnding.EndingChoices.Read(window, owner, new[] { option, hidden });
            Assert(latest.Describe().Count == 1 && latest.Describe()[0].label == option.Label, "only the displayed label");
            var unreadable = Option(owner, " ", () => { });
            Assert(TrueEnding.EndingChoices.Read(window, owner, new[] { option, unreadable }) == null, "missing visible label closes gate");
            Assert(TrueEnding.EndingChoices.Read(window, new object(), new[] { option }) == null, "foreign dialogue owner");
            Assert(TrueEnding.EndingChoices.Read(window, owner, new[] { option, option }) == null, "duplicate native button");
        }

        private static void ChoiceGuards()
        {
            var before = Frame("MasterMap_LastBattleAfter1");
            var owner = new object();
            var window = new object();
            int selected = 0;
            var a = Option(owner, "A", () => selected = 1);
            var b = Option(owner, "B", () => selected = 2);
            var choices = TrueEnding.EndingChoices.Read(window, owner, new[] { a, b });
            var reordered = TrueEnding.EndingChoices.Read(window, owner, new[] { b, a });
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(before, choices, reordered, 1, "B", null) == null, "reordered options");
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(before, choices, choices, 9, "B", null) == null, "invalid index");
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(before, choices, choices, 1, null, null) == null, "missing label");
            b.Interactable = false;
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(before, choices, choices, 1, "B", null) == null && selected == 0,
                "disabled option");
            b.Interactable = true;
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(before, choices, choices, 1, "B", null) != null && selected == 2,
                "exact native choice");
        }

        private static void ChoiceSettlement()
        {
            var before = Frame("MasterMap_LastBattleAfter1");
            var after = Next(before);
            var owner = new object();
            var option = Option(owner, "A", () => { });
            var choices = TrueEnding.EndingChoices.Read(new object(), owner, new[] { option });
            var ending = new Sanctuary.EndingSurface { Handle = new object(), Result = EEndingType.TrueEnd };
            var credits = new Sanctuary.EndingSurface { Handle = new object(), CreditsFor = EEndingType.TrueEnd };
            var probe = TrueEnding.EndingChoiceProbe.TrySelect(before, choices, choices, 0, option.Label, ending.Handle);
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(before, null, null, 0, option.Label, null) == null &&
                !probe.Evaluate(after, null, false, credits, true, true).ok,
                "automatic credits without a visible accepted choice do not verify a choice command");
            probe.ObserveOptionAccepted(owner, option.Option, 2);
            Assert(!probe.Evaluate(after, null, true, null, true).ok, "wrong native decision");
            probe.ObserveOptionAccepted(owner, option.Option, 1);
            Assert(!probe.Evaluate(after, choices, true, ending, false).done, "the same option is still presented");
            Assert(!probe.Evaluate(after, null, false, ending, false, true).done, "pre-existing result");
            Assert(probe.Evaluate(after, null, true, null, false).evidenceType == "ENDING_CHOICE_ADVANCED", "native accepted and progressed");
            Assert(probe.Evaluate(after, null, false, credits, false, true).evidenceType == "ENDING_CHOICE_CREDITS_READY", "bound credits");
            ending.Handle = new object();
            Assert(!probe.Evaluate(after, null, false, ending, false).done, "a generic result is not tied to the choice");
            Assert(probe.Evaluate(after, null, false, ending, false, true).evidenceType == "ENDING_CHOICE_RUN_RESULT", "bound result");
        }

        private static void FrameSettlement()
        {
            long now = 0;
            var before = Frame();
            var after = Next(before);
            var engine = new WorldFrameSettlementEngine<WorldActionExecutor.CustomSettleDecision>(() => now);
            int triggers = 0;
            var work = engine.Enqueue(100, lease =>
            {
                lease.Deadline = 3;
                var item = new Item_Scroll { itemkey = Sanctuary.TeleportScroll, StackCount = 1 };
                var bag = new List<ItemBase> { item };
                var probe = Sanctuary.ScrollProbe.TryUse(before, View(0, 0), "stage", bag, 0, item.itemkey,
                    x => true, () => { triggers++; bag[0] = null; });
                return deadline =>
                {
                    var result = probe.Evaluate(after, View(0, 0), bag, deadline);
                    return result.done ? result : null;
                };
            }, (cause, error) => { throw new Exception("unexpected engine abort: " + cause); });
            engine.Step(1);
            now = 2;
            engine.Step(2);
            Assert(!work.Completion.Task.IsCompleted && triggers == 1, "wait across frames with one trigger");
            now = 3;
            engine.Step(3);
            var final = work.Completion.Task.Result;
            Assert(!final.ok && final.retryPolicy == "DO_NOT_RETRY_SAME_INTENT", "consumption without a handler witness remains unknown");
        }

        private static WorldSnapshotDto Snapshot(string scene)
        {
            var snap = FrameSnapshot(scene);
            snap.sequence = 5;
            snap.stateHash = WorldStateReader.ComputeWorldStateHash(snap);
            return snap;
        }

        private static void ThroughWorldFrames(WorldSnapshotDto snap, WorldActionDto action,
            Func<WorldSnapshotDto, bool, WorldActionExecutor.CustomSettleDecision> evaluate, string expected)
        {
            using (var harness = new WorldFrameHarness(action.commandType, before =>
            {
                Assert(WorldActionExecutor.PublishedEndgameAction(before, action.commandType, action.payload),
                    "the exact public action is present in the trigger capture");
                return WorldActionExecutor.WorldTriggerResult.PendingEvaluation(before, "native fixture dispatch", evaluate);
            }, snap, published: action))
            {
                Assert(harness.Request.expectedStateHash == snap.stateHash, "HTTP payload is bound to the Reader hash");
                harness.Tick(1, 1);
                Assert(harness.Result == null && harness.Triggers == 1, "native trigger runs on the frame owner once");
                var after = Snapshot("fixture_after");
                after.sequence = snap.sequence + 1;
                harness.Snapshot = after;
                harness.Tick(2, 2);
                var result = harness.Receipt();
                Assert(result.ok && result.verification.evidenceType == expected, "world frame receipt: " + expected);
                Assert(result.verification.afterSequence > result.verification.beforeSequence, "settled from a fresh capture");
            }
        }

        private static void SanctuaryWiring()
        {
            foreach (bool keyed in new[] { false, true })
                foreach (bool startsAtChest in new[] { true, false })
                    SanctuaryChestWiring(keyed, startsAtChest);

            foreach (string key in new[] { Sanctuary.MappingScroll, Sanctuary.TeleportScroll })
            {
                var snap = Snapshot("overworld");
                var frame = Frame();
                var item = new Item_Scroll { itemkey = key, StackCount = 1 };
                var bag = new List<ItemBase> { item };
                var publicItem = VisibleItem(0, item);
                var action = WorldActionExecutor.MakeEndgameScrollAction(publicItem);
                snap.availableWorldActions.Add(action);
                var view = View(0, 0);
                var probe = Sanctuary.ScrollProbe.TryUse(frame, view, "stage", bag, 0, key, _ => true, () =>
                {
                    Sanctuary.ScrollProbe.Invoking.HandlerReturned(item, frame.Map, key == Sanctuary.MappingScroll);
                    bag[0] = null;
                });
                bool mapping = key == Sanctuary.MappingScroll;
                var moved = mapping ? View(0, 0) : View(1, 0);
                moved.OpenTiles.Add(new Vector2Int(1, 0));
                ThroughWorldFrames(snap, action, (_, deadline) => probe.Evaluate(Next(frame), moved, bag, deadline),
                    mapping ? "MAPPING_SCROLL_REVEALED_TILES" : "TELEPORT_SCROLL_RELOCATED");
            }
        }

        private static void SanctuaryChestWiring(bool keyed, bool startsAtChest)
        {
            var snap = Snapshot("overworld");
            snap.overworld.playerX = startsAtChest ? 3 : 4;
            snap.overworld.playerY = 4;
            var frame = Frame();
            var source = new object();
            object reward = null;
            object consumed = null;
            int keys = 1;
            int dispatches = 0;
            var dto = Sanctuary.DescribeChest(Sanctuary.StageKey, keyed ? Sanctuary.KeyedChest : Sanctuary.FreeChest,
                true, false, keys);
            var tile = new VisibleTileDto { x = 3, y = 4, walkable = true, reachable = true,
                hasInteractable = true, sanctuaryChest = dto };
            snap.overworld.visibleTiles.Add(tile);
            var point = new object();
            Assert(!Sanctuary.AtBoundContact(null, null, true) &&
                !Sanctuary.AtBoundContact(point, new object(), true) &&
                !Sanctuary.AtBoundContact(point, point, false) && Sanctuary.AtBoundContact(point, point, true),
                "a missing or replaced entrance is never a valid chest arrival");
            WorldStateReader.PopulateOverworldTileActions(snap);
            Assert(snap.availableWorldActions.TrueForAll(a => a.commandType != "overworld_interact_tile"),
                "unavailable chest cannot publish the interaction");
            snap.availableWorldActions.Clear();
            tile.endgameInteractable = true;
            WorldStateReader.PopulateOverworldTileActions(snap);
            snap.stateHash = WorldStateReader.ComputeWorldStateHash(snap);

            object liveTile = tile;
            bool insideTile = startsAtChest;
            Func<bool> atChest = () => Sanctuary.AtBoundContact(tile, liveTile, insideTile);
            Func<Sanctuary.ChestProbe> dispatch = () => Sanctuary.ChestProbe.TryOpen(frame, dto, source, keys,
                atChest, () => reward, () =>
                {
                    dispatches++;
                    if (keyed) keys--;
                    reward = new object();
                    consumed = source;
                });
            Assert(!Sanctuary.AtBoundContact(tile, new object(), true), "a replaced tile is not a valid arrival");

            var action = snap.availableWorldActions.Find(a => a.commandType == "overworld_interact_tile");
            using (var harness = new WorldFrameHarness(action.commandType, before =>
            {
                Assert(WorldActionExecutor.PublishedEndgameAction(before, action.commandType, action.payload),
                    "the exact chest tile action is published");
                var probe = dispatch();
                Assert((probe != null) == startsAtChest, "only a player already at the bound tile can dispatch immediately");
                return WorldActionExecutor.WorldTriggerResult.PendingEvaluation(before, "native fixture dispatch",
                    (after, deadline) =>
                    {
                        if (probe == null && atChest()) probe = dispatch();
                        return probe == null
                            ? EndgameFrameBinding.Pending(deadline, "SANCTUARY_CHEST_UNVERIFIED", "Chest not reached.")
                            : probe.Evaluate(Next(frame), consumed, keys, reward, after.sceneMode == "reward", deadline);
                    });
            }, snap, published: action))
            {
                harness.Tick(1, 1);
                Assert(harness.Result == null && dispatches == (startsAtChest ? 1 : 0), "wait for arrival or readable reward");
                insideTile = true;
                harness.Snapshot = Snapshot("reward");
                harness.Snapshot.sequence = snap.sequence + 1;
                harness.Tick(2, 2);
                var result = harness.Receipt();
                Assert(result.ok && result.verification.evidenceType == "SANCTUARY_CHEST_REWARD_READY" &&
                    dispatches == 1 && keys == (keyed ? 0 : 1), "exactly one bound dispatch with the expected key cost");
            }
        }

        private static void CampEndingWiring(string stage)
        {
            var camp = Snapshot("use_necklace");
            var frame = Frame(stage);
            var item = new Item_Active { itemkey = "LucysNecklace3", StackCount = 1 };
            var bag = new List<ItemBase> { item };
            camp.inventory.Add(VisibleItem(0, item));
            camp.useNecklace = TrueEnding.DescribeNecklaces(bag, camp.inventory, true);
            WorldStateReader.PublishNecklaceActions(camp);
            var portal = new object();
            var window = new object();
            var necklace = TrueEnding.NecklaceProbe.TrySubmit(frame, camp.useNecklace, window, portal, bag,
                0, item.itemkey, _ => true, _ => bag[0] = null);
            necklace.ObserveApplied(window, new[] { item }, true);
            ThroughWorldFrames(camp, camp.availableWorldActions[0],
                (_, deadline) => necklace.Evaluate(Next(frame), bag, portal, true, true, deadline), "NECKLACE_PORTAL_ACTIVATED");

            var field = Snapshot("overworld");
            field.overworld.stageKey = stage;
            WorldActionExecutor.PublishEndgameFieldAction(field,
                WorldActionExecutor.ReadTrueEndingCampRoute(frame, true, false), 24);
            var altar = new object();
            int altarCalls = 0;
            var open = TrueEnding.AltarProbe.TryOpen(frame, altar, () => true, () => false, () => altarCalls++);
            Assert(altarCalls == 1 && !open.EvaluateVisibleOwner(Next(frame), new object(), true).ok,
                "the altar must open its own window");
            var openAction = field.availableWorldActions.Find(action => action.commandType == TrueEnding.NecklaceOpen);
            Assert(openAction != null && field.endgameInputInstance == 24, "the nearby altar is published");
            ThroughWorldFrames(field, openAction,
                (_, deadline) => open.EvaluateVisibleOwner(Next(frame), altar, deadline), "NECKLACE_ALTAR_READY");

            field.availableWorldActions.Clear();
            WorldActionExecutor.PublishEndgameFieldAction(field,
                WorldActionExecutor.ReadTrueEndingCampRoute(frame, false, true), 25);
            var portalAction = field.availableWorldActions.Find(action => action.commandType == TrueEnding.PortalEnter);
            Assert(portalAction != null && field.endgameInputInstance == 25, "the nearby portal is published");
            var enter = TrueEnding.PortalProbe.TryEnter(frame, portal, true, () => true, () => { });
            var portalBinding = new EndgameFrameBinding(frame);
            Assert(TrueEnding.EvaluatePortalMemory(portalBinding, Next(frame), false) == null &&
                TrueEnding.EvaluatePortalMemory(portalBinding, frame, true) == null,
                "the portal must open a fresh bound memory dialogue");
            ThroughWorldFrames(field, portalAction,
                (_, deadline) => TrueEnding.EvaluatePortalMemory(portalBinding, Next(frame), true), "MASTER_PORTAL_DIALOGUE_READY");

            var normalExit = Snapshot("overworld");
            normalExit.sequence = field.sequence + 1;
            normalExit.unitySceneName = "Field";
            field.runMeta = new RunMetaDto { stageNum = stage == "Stage3_Camp" ? 5 : 6 };
            field.party.Add(new PartyMemberDto { key = "Hein" });
            normalExit.party = field.party;
            normalExit.overworld.stageKey = stage == "Stage3_Camp" ? "Stage4" : TrueEnding.UnknownSpaceKey;
            normalExit.runMeta = new RunMetaDto { gameStarted = true, stageNum = field.runMeta.stageNum, stageKey = normalExit.overworld.stageKey };
            normalExit.overworld.mapReady = true;
            normalExit.overworld.playerX = 1;
            normalExit.overworld.playerY = 2;
            Assert(WorldActionExecutor.EvaluateWalkTransition(field, normalExit, true, false, false, false, true, null).ok,
                "the ordinary camp exit can settle a normal stage transition");
            Assert((stage == "Stage4_Camp") == WorldActionExecutor.EvaluateWalkTransition(field, normalExit, true, false, false, false, true, null,
                masterPortal: true).ok, "only the Unknown Space destination can settle the portal approach");

            var arrived = Next(frame);
            arrived.MapKey = TrueEnding.UnknownSpaceKey;
            arrived.Map = new object();
            ThroughWorldFrames(field, portalAction, (_, deadline) => enter.Evaluate(arrived, true, deadline), "UNKNOWN_SPACE_ENTERED");
        }

        private static void CampRouteGuards()
        {
            Action unexpected = () => { throw new InvalidOperationException("unbound camp action fired"); };
            foreach (var stage in new[] { "Stage_Camp", "Stage2_Camp", "Stage3_Camp", "Stage4_Camp" })
            {
                var frame = Frame(stage);
                bool trueEndingCamp = stage == "Stage3_Camp" || stage == "Stage4_Camp";
                Assert(TrueEnding.IsTrueEndingCampStage(stage) == trueEndingCamp, "stage eligibility");
                if (!trueEndingCamp)
                {
                    Assert(TrueEnding.ReadCamp(frame) == null, "earlier camps cannot bind native camp objects");
                    Assert(TrueEnding.AltarProbe.TryOpen(frame, new object(), () => true, () => false, unexpected) == null &&
                        TrueEnding.PortalProbe.TryEnter(frame, new object(), true, () => true, unexpected) == null,
                        "earlier camps cannot invoke altar or portal");
                }
                Assert(WorldActionExecutor.ReadTrueEndingCampRoute(frame, !trueEndingCamp, !trueEndingCamp) ==
                    WorldActionExecutor.EndgameFieldRoute.None, "wrong stages and missing objects cannot publish");
                Assert(TrueEnding.AltarProbe.TryOpen(frame, null, () => true, () => false, unexpected) == null &&
                    TrueEnding.PortalProbe.TryEnter(frame, null, true, () => true, unexpected) == null,
                    "missing scene bindings block native triggers");
                Assert(TrueEnding.AltarProbe.TryOpen(frame, new object(), () => true, () => true, unexpected) == null &&
                    TrueEnding.PortalProbe.TryEnter(frame, new object(), false, () => true, unexpected) == null,
                    "preexisting altar window and invisible portal reject the action");
                frame.Map = null;
                Assert(TrueEnding.ReadCamp(frame) == null &&
                    WorldActionExecutor.ReadTrueEndingCampRoute(frame, true, true) == WorldActionExecutor.EndgameFieldRoute.None,
                    "a missing live map blocks publication");
            }
        }

        private static void EndingWiring()
        {
            var frame = Frame(TrueEnding.UnknownSpaceKey);
            var ending = Snapshot("dialogue");
            ending.dialogue = new DialogueStateDto { isChoice = true };
            var owner = new object();
            var option = Option(owner, "Displayed ending option", () => { });
            var choices = TrueEnding.EndingChoices.Read(new object(), owner, new[] { option });
            WorldStateReader.PublishEndingChoice(ending, choices);
            var choice = TrueEnding.EndingChoiceProbe.TrySelect(frame, choices, choices, 0, option.Label, null);
            choice.ObserveOptionAccepted(owner, option.Option, 1);
            ThroughWorldFrames(ending, ending.availableWorldActions[0],
                (_, deadline) => choice.Evaluate(Next(frame), null, true, null, deadline), "ENDING_CHOICE_ADVANCED");
        }

        private static void StoryGaps()
        {
            foreach (var key in new[] { TrueEnding.AfterMasterKey, "MasterMap_PMFirstSee", "MasterMapEnding" })
            {
                var scene = TrueEnding.ClassifyMasterScene(key, null);
                var input = new WorldStateReader.ArkFieldSceneInput { masterScene = scene, gameStarted = true,
                    hasStageSystem = true, hasStageMap = false, unitySceneName = "Field" };
                var snap = new WorldSnapshotDto();
                WorldStateReader.PublishMasterScene(snap, scene, key, 0, false);
                Assert(WorldStateReader.ClassifyArkOrFieldScene(input) == WorldStateReader.ArkFieldSceneKind.FieldLoading &&
                    snap.sceneMode == "master_cutscene" && snap.decisionReadiness == "TRANSITIONING" &&
                    snap.availableWorldActions.Count == 0, "never offer Ark actions between story lines");
            }
            Assert(TrueEnding.ClassifyMasterScene("MasterMap3", typeof(MasterSDMap3)) == TrueEnding.MasterScene.Walkable &&
                TrueEnding.ClassifyMasterScene("MasterMap3", typeof(MasterSDMap2)) == TrueEnding.MasterScene.Loading &&
                TrueEnding.ClassifyMasterScene("MasterMap2", typeof(MasterSDMap3)) == TrueEnding.MasterScene.Loading,
                "the third SD field needs its own active map");
        }

        private static void EndingChoiceBinding()
        {
            var frame = Frame(TrueEnding.AfterMasterKey);
            var window = new object();
            var owner = new object();
            var node = new object();
            var row = Option(owner, "Same label", () => { throw new InvalidOperationException(); });
            row.NativeId = 2;
            var first = TrueEnding.EndingChoices.Read(window, owner, new[] { row }, node);
            var otherNode = TrueEnding.EndingChoices.Read(window, owner, new[] { row }, new object());
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(frame, first, otherNode, 0, row.Label, null) == null,
                "a recycled control and label cannot bind a different node");
            var replacement = Option(owner, row.Label, row.Click);
            replacement.Button = row.Button;
            replacement.Option = row.Option;
            replacement.NativeId = 3;
            var otherId = TrueEnding.EndingChoices.Read(window, owner, new[] { replacement }, node);
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(frame, first, otherId, 0, row.Label, null) == null,
                "the current option id matters even on the same button");
            var snap = Snapshot("dialogue");
            snap.dialogue = new DialogueStateDto { isChoice = true };
            replacement.Interactable = false;
            replacement.Option = null;
            WorldStateReader.PublishEndingChoice(snap, TrueEnding.EndingChoices.Read(window, owner,
                new[] { replacement }, node));
            Assert(snap.endingChoice.Count == 1 && !snap.dialogue.choicesUnreadable &&
                snap.unreadableDecisionReason == "ENDING_CHOICE_NO_ENABLED_OPTION" &&
                snap.availableWorldActions.Count == 0, "all disabled rows remain readable without advertising a decision");
        }

        private static void FinalEndingChoice()
        {
            var frame = Frame("MasterMap_LastBattleAfter1");
            var snap = Snapshot("dialogue");
            snap.dialogue = new DialogueStateDto { isChoice = true, lineRevision = 453 };
            var window = new object();
            var owner = new object();
            int decision = 0;
            var accept = Option(owner, "Accept", () => decision = 1);
            var refuse = Option(owner, "Refuse", () => decision = 2);
            refuse.Decision = 2;
            refuse.DispatchObserved = () => decision == 2;
            var disabled = Option(owner, "Unavailable", () => { throw new InvalidOperationException(); });
            disabled.Option = null; // ChoiceButton.Disable clears the binding and leaves the label visible.
            disabled.Interactable = false;
            var hidden = Option(owner, "", () => { throw new InvalidOperationException(); });
            hidden.Visible = false;

            var choices = TrueEnding.EndingChoices.Read(window, owner, new[] { accept, disabled, refuse, hidden });
            WorldStateReader.PublishEndingChoice(snap, choices);
            Assert(!snap.dialogue.choicesUnreadable && snap.endingChoice.Count == 3 &&
                snap.availableWorldActions.Select(action => action.label).SequenceEqual(new[] { "Accept", "Refuse" }),
                "both readable options are actionable even when another visible option has no native binding");
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(frame, choices, choices, 1, disabled.Label, null) == null &&
                TrueEnding.EndingChoiceProbe.TrySelect(frame, choices, choices, 3, hidden.Label, null) == null,
                "disabled and hidden options cannot dispatch");
            var replacement = Option(owner, refuse.Label, () => { throw new InvalidOperationException(); });
            var newer = TrueEnding.EndingChoices.Read(window, owner, new[] { accept, disabled, replacement });
            Assert(TrueEnding.EndingChoiceProbe.TrySelect(frame, choices, newer, 2, refuse.Label, null) == null,
                "same label with a replaced native button cannot dispatch");
            var probe = TrueEnding.EndingChoiceProbe.TrySelect(frame, choices, choices, 2, refuse.Label, null, () => decision);
            Assert(probe != null && decision == 2, "the selected native option was dispatched");
            ThroughWorldFrames(snap, snap.availableWorldActions[1],
                (_, deadline) => probe.Evaluate(Next(frame), null, true, null, deadline), "ENDING_CHOICE_ADVANCED");

            accept.Label = "";
            var unreadable = Snapshot("dialogue");
            unreadable.dialogue = new DialogueStateDto { isChoice = true, lineRevision = 453 };
            WorldStateReader.PublishEndingChoice(unreadable, TrueEnding.EndingChoices.Read(window, owner, new[] { accept }));
            Assert(unreadable.unreadableDecisionReason == "ENDING_CHOICE_UNREADABLE" &&
                unreadable.availableWorldActions.Count == 0, "missing rendered labels fail closed");
        }

        private static void ProgramMasterBodyBreak()
        {
            var before = MakeSnap(1675, "shield", true, "READY", new List<int>(), battleId: "pm", turn: 1).state;
            before.victoryQueue = TrueEnding.MasterQueue;
            before.enemies.Add(new ActorDto { id = "enemy_1", hp = 1706 });
            var busy = MakeSnap(1763, "damage", false, "ACTION_WINDOW_CLOSED", new List<int>(), battleId: "pm", turn: 1);
            busy.state.enemies.Add(new ActorDto { id = "enemy_1", hp = 709 });
            busy.state.phase = new BattlePhaseDto { delayWait = true, actionWindow = false };
            busy.actionReadiness.pendingDelayCount = 5;
            Assert(CommandExecutor.AwaitProgramMasterDamageQueue(before, busy) &&
                !CommandExecutor.ShowsProgramMasterVictoryTransition(before, busy.state), "R14 queued fragments.");
            busy.actionReadiness.pendingDelayCount = 0;
            Assert(!CommandExecutor.AwaitProgramMasterDamageQueue(before, busy), "No pending effects.");
            busy.actionReadiness.pendingDelayCount = 5;
            busy.state.enemies[0].hp = 1706;
            Assert(!CommandExecutor.AwaitProgramMasterDamageQueue(before, busy), "No damage.");
            busy.state.enemies[0].hp = 709;
            busy.state.battleId = "other";
            Assert(!CommandExecutor.AwaitProgramMasterDamageQueue(before, busy), "Different encounter.");
        }

        private static void AzarDuelHandoff()
        {
            var before = MakeSnap(5796, "duel", true, "READY", new List<int> { 160 }, battleId: "azar", turn: 12).state;
            var after = MakeSnap(6281, "reward", false, "NOT_IN_BATTLE", new List<int>(), battleId: "azar", turn: 12).state;
            before.victoryQueue = TrueEnding.AzarQueue;
            before.enemies.Add(new ActorDto { id = "enemy_1", hp = 1 });
            after.inBattle = false;
            after.battleEnded = true;
            const string used = "BOUND_SKILL_USED";
            var result = BattleTerminalSettlement.FinalDuelProgress(before, after, used, true, true, true);
            Assert(result != null && result.Scene.ok && result.Scene.evidenceType == "AZAR_BATTLE_VICTORY" &&
                result.ActionWitness == used, "The native handoff may outlive the phase display.");
            Assert(BattleTerminalSettlement.FinalDuelProgress(before, after, used, false, true, true) == null &&
                BattleTerminalSettlement.FinalDuelProgress(before, after, used, true, false, true) == null &&
                BattleTerminalSettlement.FinalDuelProgress(before, after, used, true, true, false) == null &&
                BattleTerminalSettlement.FinalDuelProgress(before, after, null, true, true, true) == null,
                "A changed save, no native end, unmatched panel or missing action must never settle.");
            after.inBattle = true;
            Assert(BattleTerminalSettlement.FinalDuelProgress(before, after, used, true, true, true) == null, "Still in combat.");
            after.inBattle = false;
            after.battleId = "other";
            Assert(BattleTerminalSettlement.FinalDuelProgress(before, after, used, true, true, true) == null, "Other battle.");
        }

        private static void AzarDuelDelay()
        {
            var before = MakeSnap(6462, "ready", true, "READY", new List<int> { 160 }, battleId: "azar", turn: 12).state;
            var after = MakeSnap(6594, "closed", false, "ACTION_WINDOW_CLOSED", new List<int>(), battleId: "azar", turn: 12).state;
            before.victoryQueue = TrueEnding.AzarQueue;
            before.enemies.Add(new ActorDto { id = "enemy_1", hp = 1 });
            after.enemies.Add(new ActorDto { id = "enemy_1", hp = 1 });
            after.phase = new BattlePhaseDto { delayWait = true, actionWindow = false };
            var progress = new BattleTerminalSettlement.ScriptedBattleProgress { ActionWitness = "BOUND_SKILL_USED" };
            Assert(!CommandExecutor.AwaitAzarFinalAttack(before, after, progress), "A different card cannot extend the deadline.");
            progress.AzarFinalAttack = true;
            Assert(CommandExecutor.AwaitAzarFinalAttack(before, after, progress) && progress.Scene == null,
                "R13 1 HP before and after the duel justifies waiting only.");
            after.enemies.Clear();
            Assert(CommandExecutor.AwaitAzarFinalAttack(before, after, progress) && progress.Scene == null,
                "The boss disappearing is not sufficient either.");
            progress.ActionWitness = null;
            Assert(!CommandExecutor.AwaitAzarFinalAttack(before, after, progress), "Missing action witness.");
            progress.ActionWitness = "BOUND_SKILL_USED";
            after.phase.actionWindow = true;
            Assert(!CommandExecutor.AwaitAzarFinalAttack(before, after, progress), "Open window.");
            after.phase.actionWindow = false;
            after.battleId = "another";
            Assert(!CommandExecutor.AwaitAzarFinalAttack(before, after, progress), "Different encounter.");
        }

        private static void ProgramMasterVictoryReceipt(string queue, bool field, string witness, string command = "use_fixed_ability")
        {
            var before = MakeSnap(5002, "before", true, "READY", new List<int> { 2 }, battleId: "pm", turn: 7);
            before.state.victoryQueue = queue;
            before.state.enemies.Add(new ActorDto { id = "enemy_1", hp = 232 });
            var oneHp = MakeSnap(5135, "one-hp", false, "DELAY_WAIT_ACTIVE", new List<int> { 2 }, battleId: "pm", turn: 7);
            oneHp.state.enemies.Add(new ActorDto { id = "enemy_1", hp = 1 });
            oneHp.state.phase = new BattlePhaseDto { delayWait = true, actionWindow = false };
            Assert(CommandExecutor.ShowsProgramMasterVictoryTransition(before.state, oneHp.state), "T7 warrants bounded extra observation");
            Assert(BattleTerminalSettlement.ProgramMasterVictoryProgress(command, before.state, oneHp.state, witness,
                true, true, false) == null, "1 HP and a delayed queue are never victory evidence");

            var after = MakeSnap(5157, "handoff", false, "NOT_IN_BATTLE", new List<int> { 2 },
                battleId: field ? null : "pm", status: field ? "outside" : "battle", inBattle: false, battleEnded: !field, turn: 7);
            after.availableActions.stateHash = after.state.stateHash = GameStateReader.ComputeStateHash(after.state);
            Assert(BattleTerminalSettlement.ProgramMasterVictoryProgress(command, before.state, after.state, witness,
                false, !field, field) == null, "a defeat or an unrelated surface cannot verify victory");
            Assert(BattleTerminalSettlement.ProgramMasterVictoryProgress(command, before.state, after.state, witness,
                true, false, false) == null, "native win candidate alone does not verify the handoff");
            string encounter = after.state.battleId;
            after.state.battleId = "different-battle";
            Assert(BattleTerminalSettlement.ProgramMasterVictoryProgress(command, before.state, after.state, witness,
                true, true, true) == null, "another battle cannot verify the handoff");
            after.state.battleId = encounter;

            var dispatcher = new MainThreadDispatcher();
            using (var stop = new System.Threading.ManualResetEventSlim())
            {
                var thread = new System.Threading.Thread(() =>
                {
                    while (!stop.IsSet) { dispatcher.Drain(); System.Threading.Thread.Sleep(2); }
                });
                thread.Start();
                try
                {
                    int polls = 0;
                    var history = new CommandHistoryStore(null);
                    var executor = new CommandExecutor(dispatcher, null, null, null, history,
                        (_, __) => ++polls == 1 ? oneHp : after, null, (_, __, ms, frames, tracker) =>
                        {
                            tracker.SetStage(ExecutionStage.Triggered);
                            return CommandExecutor.TriggerOutcome.Success(before);
                        }, 1000, 5, scriptedProgressOverride: (_, __, snapshot) =>
                            BattleTerminalSettlement.ProgramMasterVictoryProgress(command, before.state, snapshot.state,
                                witness, true, !field, field && ReferenceEquals(snapshot, after)));
                    var request = new CommandRequest { protocolVersion = 1, expectedBattleId = "pm",
                        commandId = "t7-shield-slam", commandType = command,
                        expectedSequence = before.state.sequence, expectedStateHash = before.state.stateHash,
                        timeoutMs = 1000, payload = new CommandPayload { actorId = "ally_1", targetActorId = "enemy_1" } };
                    int status;
                    var result = executor.Execute(request, System.Threading.CancellationToken.None, out status);
                    Assert(result.verification.evidenceType == "PROGRAM_MASTER_BATTLE_VICTORY" &&
                        result.snapshot.state.sequence == 5157, "settles on the later victory frame");
                    Assert(witness != null
                        ? status == 200 && result.status == CommandStatus.Succeeded && result.verification.effectObserved
                        : status == 504 && result.errorCode == "SCRIPTED_BATTLE_ACTION_UNVERIFIED" &&
                            !result.verification.effectObserved, "victory requires its own bound action witness");
                    Assert(after.state.stageBossVictorySurface == null && after.state.battleEnded == !field &&
                        after.actionReadiness.battleEnded == !field, "polls retain their original state");
                    if (field && witness != null)
                    {
                        CommandResultDto stored;
                        Assert(history.TryGet(request.commandId, out stored), "field victory retained");
                        foreach (var receipt in new[] { result, stored })
                        {
                            AssertTerminalExit(receipt, after);
                            Assert(receipt.snapshot.state.stageBossVictorySurface == "field" &&
                                receipt.verification.diffSummary.EndsWith(" actionWitness=" + witness),
                                command + " requires a field handoff and its own witness");
                        }
                    }
                    else Assert(result.snapshot.state.stageBossVictorySurface == null,
                        "no field receipt without both the handoff and the witness");
                }
                finally { stop.Set(); thread.Join(); }
            }
        }

        private static void PayloadWiring()
        {
            var snap = Snapshot("dialogue");
            snap.dialogue = new DialogueStateDto { isChoice = true };
            var owner = new object();
            var choice = Option(owner, "Ending | choice", () => { });
            WorldStateReader.PublishEndingChoice(snap, TrueEnding.EndingChoices.Read(new object(), owner, new[] { choice }));
            Assert(snap.availableWorldActions.Count == 1 && snap.availableWorldActions[0].commandType == TrueEnding.EndingChoose,
                "only confirmed ending choice is offered");
            var payload = new Dictionary<string, object> { { "optionIndex", 0 }, { "optionLabel", "stale" } };
            Assert(!WorldActionExecutor.PublishedEndgameAction(snap, TrueEnding.EndingChoose, payload), "stale label");
            payload["optionLabel"] = choice.Label;
            Assert(WorldActionExecutor.PublishedEndgameAction(snap, TrueEnding.EndingChoose, payload), "current label");
            var request = new CommandRequest { commandType = TrueEnding.EndingChoose,
                payload = new CommandPayload { optionIndex = 0, optionLabel = choice.Label } };
            string original = BridgeProtocol.ComputeRequestFingerprint(request);
            request.payload.optionLabel += "!";
            Assert(original != BridgeProtocol.ComputeRequestFingerprint(request), "idempotency fingerprint binds the label");
            var item = new Item_Scroll { itemkey = Sanctuary.MappingScroll, StackCount = 1 };
            var row = VisibleItem(0, item);
            snap.availableWorldActions.Add(WorldActionExecutor.MakeEndgameScrollAction(row));
            Assert(!WorldActionExecutor.PublishedEndgameAction(snap, "use_inventory_item",
                new Dictionary<string, object> { { "itemIndex", 0 }, { "itemKey", Sanctuary.TeleportScroll } }), "wrong scroll key");
            string hash = WorldStateReader.ComputeWorldStateHash(snap);
            WorldStateReader.BindEndgameItem(snap, 0, item);
            Assert(hash != WorldStateReader.ComputeWorldStateHash(snap), "native binding affects the snapshot guard");
            Assert(!StateSerializer.SerializeObject(snap).Contains("endgameItemInstances"), "native identity must not be public");
        }

        private static void BattleWiring()
        {
            var before = new GameStateSnapshot();
            var after = new GameStateSnapshot { victoryRewardReady = true };
            foreach (var queue in new[] { Sanctuary.KingQueue, TrueEnding.AzarQueue, TrueEnding.MasterQueue, TrueEnding.FinalStoryQueue })
            {
                before.victoryQueue = queue;
                Assert(!BattleTerminalSettlement.CanSettleGenericVictory(before, after), "scripted queue: " + queue);
            }
            before.victoryQueue = "ordinary";
            Assert(BattleTerminalSettlement.CanSettleGenericVictory(before, after), "ordinary reward still settles");
        }

        private static void ScriptedPlayCard(bool cardRemoved, string actionWitness = null,
            bool firstPollReady = false, string queue = TrueEnding.AzarQueue)
        {
            var frame = Frame(TrueEnding.UnknownSpaceKey);
            var battle = new object();
            var boss = new object();
            var probe = new TrueEnding.AzarProbe(frame, battle, TrueEnding.AzarQueue, boss, TrueEnding.AzarKey, 1);
            var dispatcher = new MainThreadDispatcher();
            using (var stop = new System.Threading.ManualResetEventSlim())
            {
                var thread = new System.Threading.Thread(() =>
                {
                    while (!stop.IsSet) { dispatcher.Drain(); System.Threading.Thread.Sleep(5); }
                });
                thread.Start();
                try
                {
                    int polls = 0;
                    var executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
                        (_, __) =>
                        {
                            polls++;
                            bool dialogue = !cardRemoved || polls > 1;
                            // The first sample records removal while the original battle is still active.
                            bool ready = firstPollReady && polls == 1;
                            return MakeSnap(100 + polls, "after-" + polls, ready,
                                dialogue ? "ACTION_WINDOW_CLOSED" : ready ? "READY" : "DELAY_WAIT_ACTIVE",
                                cardRemoved ? new List<int> { 2 } : new List<int> { 1, 2 }, battleId: "b1");
                        }, null, (request, isPlay, ms, frames, tracker) =>
                        {
                            tracker.SetStage(ExecutionStage.Triggered);
                            var before = MakeSnap(100, "before", true, "READY", new List<int> { 1, 2 }, battleId: "b1");
                            before.state.victoryQueue = queue;
                            return CommandExecutor.TriggerOutcome.Success(before);
                        }, 1000, 15, scriptedProgressOverride: (_, __, snapshot) =>
                        {
                            if (snapshot.actionReadiness.ready && actionWitness != null)
                                return new BattleTerminalSettlement.ScriptedBattleProgress { ActionWitness = actionWitness };
                            if (queue == Sanctuary.KingQueue)
                            {
                                var kingFrame = Frame();
                                var king = new Sanctuary.KingProbe(kingFrame, battle, queue, boss, Sanctuary.KingKey, null);
                                king.ObserveKingVictory(battle, boss);
                                return new BattleTerminalSettlement.ScriptedBattleProgress
                                {
                                    Scene = king.Evaluate(Next(kingFrame), null, false, false, foregroundUnlock: true),
                                    ActionWitness = actionWitness
                                };
                            }
                            var scene = probe.Evaluate(Next(frame), battle, boss, 1,
                                snapshot.actionReadiness.reason == "ACTION_WINDOW_CLOSED", false, false);
                            return scene.done ? new BattleTerminalSettlement.ScriptedBattleProgress
                            {
                                Scene = scene,
                                ActionWitness = actionWitness
                            } : null;
                        });

                    int status;
                    var result = executor.Execute(PlayReq("azar-phase-action", 1, timeoutMs: 1000),
                        System.Threading.CancellationToken.None, out status);
                    if (firstPollReady && actionWitness != null)
                    {
                        Assert(status == 200 && result.status == CommandStatus.Succeeded &&
                            result.verification.effectObserved && result.verification.evidenceType == actionWitness &&
                            result.snapshot.state.sequence == 101, "the ready frame settles with a bound skill witness");
                        return;
                    }

                    bool unlock = queue == Sanctuary.KingQueue;
                    Assert(result.verification.evidenceType == (unlock ? "FORGOTTEN_KING_UNLOCK_CONFIRMATION_PENDING" : "AZAR_PHASE_DIALOGUE_READY")
                        && result.snapshot.state.sequence == (cardRemoved ? 102 : 101), "scene progression is surfaced");
                    Assert(actionWitness != null
                        ? status == 200 && result.status == (unlock ? CommandStatus.SucceededAwaitingModalChoice : CommandStatus.Succeeded) && result.verification.effectObserved
                        : status == 504 && result.status == CommandStatus.OutcomeUnknown &&
                          result.errorCode == "SCRIPTED_BATTLE_ACTION_UNVERIFIED" && !result.verification.effectObserved,
                        "scene progression requires independent command execution evidence");
                }
                finally
                {
                    stop.Set();
                    thread.Join(1000);
                }
            }
        }

        private static void TerminalHookSignatures()
        {
            var battle = typeof(BattleSystem);
            var game = battle.Assembly;
            Assert(game.GetName().Name == "Assembly-CSharp", "must use the shipped game types");
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static |
                BindingFlags.Instance | BindingFlags.DeclaredOnly;
            var iter = typeof(System.Collections.IEnumerator);
            Action<Type,string,Type,Type[]> check = (owner, name, result, args) =>
            {
                var method = owner.GetMethod(name, flags, null, args, null);
                Assert(owner.Assembly == game && method != null && method.ReturnType == result, owner + "." + name);
            };
            var none = Type.EmptyTypes;
            foreach (string iterator in new[] { "<ForceAction>d__210", "<LoseBattle>d__224", "<Co_CanDefeatBattleEnd>d__260" })
                check(battle.GetNestedType(iterator, flags), "MoveNext", typeof(bool), none);
            check(battle, "DelayInput", typeof(void), new[] { iter });
            check(battle, "EnemyTurn", iter, new[] { typeof(bool) });
            check(typeof(BattleChar), "SkillUseEffect", typeof(void), new[] { typeof(Skill), typeof(List<BattleChar>) });
            check(typeof(BattleAlly), "UseSkill", typeof(void), new[] { typeof(Skill), typeof(List<Skill>) });
            check(battle, "CastEnqueue", typeof(void), new[] { typeof(BattleChar), typeof(Skill) });
            var roles = new List<string>();
            BattleTerminalSettlement.RegisterSkillObservers((method, callback, role) =>
            {
                Assert(method != null && method.DeclaringType.Assembly == game &&
                    typeof(BattleTerminalSettlement).GetMethod(callback, flags) != null, callback);
                roles.Add(method.DeclaringType.Name + "." + method.Name + "/" + callback + "/" + role);
            });
            Assert(roles.Count == 8 && roles.Contains("BattleChar.SkillUseEffect/UsedSkill/prefix") &&
                roles.Contains("BattleSystem.SkillTargetReturn/ResolvedTargets/postfix") &&
                roles.Contains("BattleAlly.UseSkill/EnterAllyUse/prefix") &&
                roles.Contains("BattleAlly.UseSkill/LeaveAllyUse/finalizer") &&
                roles.Contains("BattleAlly.UseSkillAfter/FinishTargetSelection/prefix") &&
                roles.Contains("BattleAlly.UseSkill/UsedHandSkill/postfix") &&
                roles.Contains("BattleSystem.CastEnqueue/BeforeCast/prefix") &&
                roles.Contains("BattleSystem.CastEnqueue/AfterCast/postfix"), "all skill dispatch hooks are registered");
            check(battle, "StepStartEndBattle", iter, new[] { typeof(BattleSystem.BattleEndType) });
            foreach (string name in new[] { "LoseBattle", "Co_CanDefeatBattleEnd", "tutorialheal" })
                check(battle, name, iter, none);
            check(typeof(Scrolls.Scroll_Mapping), "ScrollUse", typeof(bool), none);
            check(typeof(Scrolls.Scroll_Teleport), "ScrollUse", typeof(bool), none);
            check(typeof(UseItem.TeleportStone), "UseEffect", iter, new[] { typeof(Vector2) });
            check(typeof(P_King), "BattleEndafter", iter, none);
            check(typeof(B_LBossFirst_P), "BattleEndafter", iter, none);
            check(battle, "BattleEnd", typeof(void), new[] { typeof(bool), typeof(bool) });
            check(typeof(PauseWindow), "ReturnToMainDel", typeof(void), none);
            Assert(ActionEnumerator.ClassifyTargetMode("skill") == ActionEnumerator.TargetModeUnsupported &&
                ActionEnumerator.ClassifyTargetMode("choiceskill") == ActionEnumerator.TargetModeUnsupported,
                "Generic skill and choiceskill targets remain unsupported");
        }

        private static void ClonedAcceleration()
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var ptr = typeof(UnityEngine.Object).GetField("m_CachedPtr", flags);
            var battle = Blank<BattleSystem>();
            battle.AllyTeam = Blank<BattleTeam>();
            var caster = Blank<BattleAlly>();
            caster.IsLucy = true;
            ptr.SetValue(caster, new IntPtr(1));
            var registry = new BattleEntityRegistry();
            var hand = new List<HandCardDto>();
            battle.AllyTeam.Skills = new List<Skill>();
            for (int i = 0; i < 4; i++)
            {
                var button = Blank<SkillButton>();
                ptr.SetValue(button, new IntPtr(i + 2));
                var skill = new Skill { Master = caster, MyButton = button };
                button.Myskill = skill;
                button.interactable = i == 1;
                battle.AllyTeam.Skills.Add(skill);
                hand.Add(new HandCardDto { instanceId = registry.GetOrAssignSkillId(skill), handIndex = i, masked = i == 3 });
            }
            var source = battle.AllyTeam.Skills[1];
            var target = battle.AllyTeam.Skills[0];
            var type = Blank<GameDataEditor.GDEs_targettypeData>();
            type.GetType().GetField("_key", flags).SetValue(type, "skill");
            var publisher = new ActionEnumerator(registry);
            Func<SkillButton, bool> active = b => !ReferenceEquals(b, battle.AllyTeam.Skills[2].MyButton);
            foreach (var key in new[] { "S_Lucy_0", "S_Lucy_0_Plus", "S_LucyD_1", "S_Lucy_24", "" })
            {
                var data = source.MySkill = NewSacrificeTestSkill(key, 1).SkillInfo;
                hand[1].key = Guid.NewGuid().ToString();
                data.GetType().GetField("_key", flags).SetValue(data, hand[1].key);
                data.GetType().GetField("_Target", flags).SetValue(data, type);
                source.AllExtendeds = new List<Skill_Extended>();
                var action = publisher.EvaluateCard(battle, hand, source, hand[1], 1, true, "READY",
                    new List<BattleChar>(), active);
                if (key != "S_Lucy_0" && key != "S_Lucy_0_Plus")
                {
                    Assert(!action.supported && action.targetMode == "unsupported", "unknown hand-target clone");
                    continue;
                }
                var wire = StateSerializer.DeserializeObject<AvailableCardActionDto>(StateSerializer.SerializeObject(action.Clone()));
                Assert(wire.cardInstanceId == 2 && wire.targetTypeKey == "skill" && wire.targetMode == "single_hand_card"
                    && wire.valid && wire.supported && wire.feasible && wire.requiresTarget &&
                    wire.candidateCardInstanceIds.SequenceEqual(new[] { 1 }), "publish only the other visible active button");
                Assert(CommandExecutor.PublishedHandTarget(wire, new CommandPayload { cardInstanceId = 2, targetCardInstanceId = 1 },
                    new GameStateSnapshot { hand = hand }) && ActionEnumerator.CanAccelerate(battle, source, target, active),
                    "dispatch revalidates the same cloned definition");
                source.AllExtendeds.Add(new Skill_Extended { ChangedTarget = "Misc" });
                Assert(!ActionEnumerator.CanAccelerate(battle, source, target, active), "changed target invalidates the binding");
            }
        }

        private static void Accelerate()
        {
            var data = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(Environment.GetEnvironmentVariable("GB_TEST_GDATA")));
            var battle = Blank<BattleSystem>();
            var state = MakeSnap(1, "1234567890abcdef", true, "READY", new List<int> { 3, 8, 9 }).state;
            var action = new AvailableCardActionDto { cardInstanceId = 3, candidateCardInstanceIds = new List<int> { 8 } };
            var payload = new CommandPayload { cardInstanceId = 3, targetCardInstanceId = 8 };
            Assert(CommandExecutor.PublishedHandTarget(action.Clone(), payload, state), "Published hand target selectable");
            state.hand[1].masked = true;
            Assert(!CommandExecutor.PublishedHandTarget(action, payload, state), "Reject masked hand target");
            payload.targetCardInstanceId = 9;
            Assert(!CommandExecutor.PublishedHandTarget(action, payload, state), "Reject unpublished hand target");
            payload.targetCardInstanceId = null;
            Assert(!CommandExecutor.PublishedHandTarget(action, payload, state), "Reject missing hand target");
            foreach (var key in new[] { "S_Lucy_0", "S_Lucy_0_Plus" })
            {
                var row = data[key];
                Assert((string)row["User"] == "Lucy" && (string)row["Target"] == "skill" &&
                    (int)row["Counting"] == 0 && ActionEnumerator.CardTargetMode(key, (string)row["Target"]) ==
                    ActionEnumerator.TargetModeSingleHandCard, "Real Lucy hand-target data " + key);
                var ext = (Skill_Extended)Activator.CreateInstance(typeof(Skill).Assembly.GetType((string)row["SkillExtended"][0], true));
                var source = new Skill { AllExtendeds = new List<Skill_Extended> { ext } };
                var target = new Skill();
                Assert(battle.SkillTargetReturn(source, source) && !battle.SkillTargetReturn(source, target),
                    "Native skill target filter rejects self and accepts another card");
                Assert(ActionEnumerator.CardTargetMode(key, "Misc") == ActionEnumerator.TargetModeUnsupported,
                    "Changed target fails closed");
            }
            Assert(ActionEnumerator.CardTargetMode("S_Lucy_24", "skill") == ActionEnumerator.TargetModeUnsupported,
                "Other hand interactions stay unsupported");
        }

        private static void ReadyCard(string shape, bool counting = true)
        {
            bool accelerate = shape == "skill" || shape == "wrongAcceleration";
            bool negative = shape == "external" || shape == "oldCast" || shape.StartsWith("wrong");
            string key = accelerate ? "skill" : shape == "wrongTarget" ? "enemy_PlusRandom" : negative ? "Misc" : shape;
            string mode = accelerate ? ActionEnumerator.CardTargetMode("S_Lucy_0", key) : ActionEnumerator.ClassifyTargetMode(key);
            bool hand = mode == ActionEnumerator.TargetModeNoTargetImmediate;
            var before = MakeSnap(1863, "9b7f9e41d69e5784", true, "READY", new List<int> { 2, 16, 17 });
            var after = MakeSnap(1993, "d2a317c4e52f74e3", true, "READY", new List<int> { 2, 16, 18 });
            before.state.victoryQueue = after.state.victoryQueue = TrueEnding.AzarQueue;
            before.state.mana.current = 1;
            after.state.mana.current = 2;
            before.state.mana.maximum = after.state.mana.maximum = 7;
            bool scope = key == "Misc" && counting;
            before.state.hand[2].key = accelerate ? "S_Lucy_0" : scope ? "249be12c-3122-44ec-8ee3-e6e749ff20e3" : key == "Misc" ? "S_Lucy_3" : "fixture_" + key;
            before.state.hand[2].name = scope ? "弱点追踪镜" : key;
            before.state.hand[2].owner = scope ? "约翰" : "露西";
            before.availableActions.cards[0].cardInstanceId = 17;
            before.availableActions.cards[0].targetTypeKey = key;
            before.availableActions.cards[0].targetMode = mode;
            after.state.hand[2].name = "武器破坏者";
            for (int i = 1; i <= 4; ++i)
            {
                var ally = new ActorDto { id = "ally_" + i };
                ally.buffs.Add(new StatusEffectDto { name = "弱点追踪", stacks = 1 });
                after.state.allies.Add(ally);
            }
            var caster = Blank<BattleAlly>();
            caster.IsLucy = !scope;
            var card = new Skill { Master = caster };
            var selectedCard = new Skill();
            BattleChar target = hand || accelerate ? null : key == "self" ? (BattleChar)caster :
                key == "ally" || key == "all_ally" || key == "otherally" || key == "deathally" ? (BattleChar)Blank<BattleAlly>() : Blank<BattleEnemy>();
            var entry = new CastingSkill { skill = shape == "wrongSkill" ? new Skill { Master = caster } : card,
                Usestate = shape == "wrongCaster" ? Blank<BattleAlly>() : caster,
                Target = shape == "wrongTarget" ? Blank<BattleEnemy>() : target,
                SkillTarget = shape == "wrongHandTarget" ? new Skill() : hand ? card : null };
            var casts = new List<CastingSkill>();
            if (shape == "oldCast") casts.Add(entry);
            var request = PlayReq("r3-54-azar-t1-weakness-mirror-0b3f1aee", 17, 350);
            if (accelerate) request.payload.targetCardInstanceId = 16;
            request.expectedSequence = 1862;
            request.expectedStateHash = before.state.stateHash;
            if (mode == ActionEnumerator.TargetModeSingleChar) request.payload.targetActorId = target is BattleAlly ? "ally_1" : "enemy_1";
            var dispatcher = new MainThreadDispatcher();
            using (var stop = new System.Threading.ManualResetEventSlim())
            {
                var thread = new System.Threading.Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); System.Threading.Thread.Sleep(2); } });
                thread.Start();
                try
                {
                    string accepted = null;
                    var executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
                        (_, __) => after, null, (_, __, ms, frames, tracker) =>
                        {
                            if (counting)
                            {
                                var observation = BattleTerminalSettlement.CastObservation.Begin(request, casts, card,
                                    card, caster, target, hand ? card : null, true, null, null);
                                if (shape != "external" && shape != "oldCast") casts.Add(entry);
                                accepted = observation.Finish(request, casts);
                            }
                            else if (BattleTerminalSettlement.MatchesSkillExecution(card, entry.skill, entry.Usestate, true, null, null)
                                && (!accelerate || BattleTerminalSettlement.MatchesHandTarget(selectedCard,
                                    new List<Skill> { negative ? new Skill() : selectedCard })))
                                accepted = "BOUND_SKILL_USED";
                            tracker.SetStage(ExecutionStage.Triggered);
                            return CommandExecutor.TriggerOutcome.Success(before);
                        }, 1000, 5, scriptedProgressOverride: (_, __, snapshot) => accepted == null ? null :
                            new BattleTerminalSettlement.ScriptedBattleProgress { ActionWitness = accepted });
                    int status;
                    var result = executor.Execute(request, System.Threading.CancellationToken.None, out status);
                    Assert(negative ? status == 504 && result.errorCode == "SCRIPTED_BATTLE_ACTION_UNVERIFIED" &&
                        !result.verification.effectObserved : status == 200 && result.status == CommandStatus.Succeeded &&
                        result.verification.evidenceType == "BOUND_SKILL_USED" && result.modalType == null, shape);
                    if (shape == "wrongTarget")
                        Assert(!BattleTerminalSettlement.MatchesPrimaryTarget(new List<BattleChar> { entry.Target, target }, target),
                            "secondary random hit cannot verify the explicitly selected actor");
                }
                finally { stop.Set(); thread.Join(); }
            }
        }

        private static void GroupAnchor()
        {
            var ids = new[] { "ally_1", "ally_2", "ally_3", "ally_4" };
            Assert(CommandExecutor.ConfirmationAnchor(ids, null) == "ally_1", "Default anchor.");
            Assert(CommandExecutor.ConfirmationAnchor(ids, "ally_4") == "ally_4", "Respect explicit selection.");
            Assert(CommandExecutor.ConfirmationAnchor(ids, "enemy_1") == null, "Do not substitute another actor.");
            var group = new List<BattleChar> { Blank<BattleAlly>(), Blank<BattleAlly>(), Blank<BattleAlly>(), Blank<BattleAlly>() };
            foreach (string key in new[] { "all_ally", "all_enemy", "all" })
            {
                Assert(BattleTerminalSettlement.MatchesPrimaryTarget(group, group[3], key), "Group action " + key);
                Assert(!BattleTerminalSettlement.MatchesPrimaryTarget(group, Blank<BattleAlly>(), key), "Missing member.");
                Assert(!BattleTerminalSettlement.MatchesPrimaryTarget(null, group[0], key), "No hit list.");
            }
            foreach (string key in new[] { "ally", "enemy", "enemy_PlusRandom", "all_onetarget", "random_enemy", null })
                Assert(!BattleTerminalSettlement.MatchesPrimaryTarget(group, group[3], key), "Not a group " + key);
        }

        private static void ScriptedCardModal(string queue, string modalType, bool executeSkill = true,
            bool wrongSkill = false, bool preExistingModal = false)
        {
            bool azar = queue == TrueEnding.AzarQueue;
            bool dialogue = modalType == "DialogueUI";
            string reason = dialogue ? BattleActionGate.DialogueModalReason :
                modalType == "SelectItemUI" ? BattleActionGate.ItemModalReason : BattleActionGate.SkillModalReason;
            string cardName = azar ? "弱点追踪镜" : "Party Buff";
            var before = MakeSnap(3763, "33317364eea5b4c3", true, "READY", new List<int> { 36, 37, 38 }, turn: 3);
            before.state.victoryQueue = queue;
            before.state.mana = new ManaDto { current = 7, maximum = 7 };
            before.state.hand[0].name = cardName;
            before.state.hand[0].displayedCost = 0;
            before.availableActions.cards[0].cardInstanceId = 36;
            before.availableActions.cards[0].targetTypeKey = azar ? "Misc" : "all_ally";
            before.availableActions.cards[0].targetMode = ActionEnumerator.ClassifyTargetMode(
                before.availableActions.cards[0].targetTypeKey);
            before.availableActions.cards[0].validTargetIds = azar ? new List<string>() : new List<string> { "ally_1" };

            var after = MakeSnap(3895, "3b1f44951799e5e0", false, reason, new List<int> { 37, 38, 39 },
                modalType: modalType, turn: 3);
            after.state.mana = new ManaDto { current = 8, maximum = 7 };
            after.state.hand[2].name = "咔嚓！";
            before.state.allies = new List<ActorDto>();
            after.state.allies = new List<ActorDto>();
            for (int i = 1; i <= 4; i++)
            {
                before.state.allies.Add(new ActorDto { id = "ally_" + i });
                var ally = new ActorDto { id = "ally_" + i };
                ally.buffs.Add(new StatusEffectDto { name = azar ? "弱点追踪" : "Party Buff", stacks = 1 });
                after.state.allies.Add(ally);
            }
            var options = Enumerable.Range(1, dialogue ? 1 : 4).Select(i =>
                new ModalOptionDto { optionId = "opt_" + (39 + i), optionIndex = i - 1,
                    name = dialogue ? "继续" : "超·幻影剑的目标", interactable = true }).ToArray();
            var modal = MakeModal("modal_7", 1, options);
            modal.modalType = modalType;
            modal.canCancel = false;
            modal.optionsComplete = true;
            modal.rawOptionCount = options.Length;
            after.modalSelection = modal;
            after.actionReadiness.blockingUiOpen = true;
            after.actionReadiness.delayWait = true;
            if (preExistingModal) before.modalSelection = modal;

            var caster = Blank<BattleAlly>();
            var skill = new Skill { Master = caster };
            var executed = wrongSkill ? new Skill { Master = caster } : skill;
            var request = PlayReq("scripted-card-modal", 36, timeoutMs: 350);
            request.expectedSequence = 3762;
            request.expectedStateHash = before.state.stateHash;
            var phaseDialogue = azar && dialogue ? EndgameFrameBinding.Verified("AZAR_PHASE_DIALOGUE_READY",
                "Azar's battle continues through a visible dialogue.") : null;
            string witness = null;
            var dispatcher = new MainThreadDispatcher();
            using (var stop = new System.Threading.ManualResetEventSlim())
            {
                var thread = new System.Threading.Thread(() =>
                {
                    while (!stop.IsSet) { dispatcher.Drain(); System.Threading.Thread.Sleep(5); }
                });
                thread.Start();
                try
                {
                    var executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
                        (_, __) => after, null, (_, __, ms, frames, tracker) =>
                        {
                            if (executeSkill && BattleTerminalSettlement.MatchesSkillExecution(
                                skill, executed, caster, true, null, null))
                                witness = "BOUND_SKILL_USED";
                            tracker.SetStage(ExecutionStage.Triggered);
                            return CommandExecutor.TriggerOutcome.Success(before);
                        }, 1000, 15, scriptedProgressOverride: (_, __, snapshot) => witness == null ? null :
                            new BattleTerminalSettlement.ScriptedBattleProgress { ActionWitness = witness, Scene = phaseDialogue });
                    int status;
                    var result = executor.Execute(request, System.Threading.CancellationToken.None, out status);
                    if (executeSkill && !wrongSkill && !preExistingModal)
                    {
                        Assert(status == 200 && result.status == CommandStatus.SucceededAwaitingModalChoice &&
                            result.modalType == modalType && ReferenceEquals(result.snapshot.modalSelection, modal) &&
                            result.verification.effectObserved && result.verification.evidenceType == "BOUND_SKILL_USED",
                            "a completed bound card should expose the next modal choice");
                    }
                    else
                    {
                        Assert(status == 504 && result.status == CommandStatus.OutcomeUnknown &&
                            !result.verification.effectObserved, "a modal alone must not settle a card");
                        if (!preExistingModal)
                            Assert(result.errorCode == "SCRIPTED_BATTLE_ACTION_UNVERIFIED", "missing native skill witness");
                    }
                }
                finally
                {
                    stop.Set();
                    thread.Join(1000);
                }
            }
        }

        private static void NativeContracts()
        {
            using (var assembly = AssemblyDefinition.ReadAssembly(typeof(PlayData).Assembly.Location))
            {
                var module = assembly.MainModule;
                Assert(typeof(RandomItemBtn).GetField("Main").FieldType == typeof(SelectItemUI) &&
                    typeof(RandomItemBtn).GetField("itemClickDel").FieldType == typeof(RandomItemBtn.SelectItemClickDel) &&
                    Calls(module, "S_ProgramMaster_LucyUpdate_Main", "Del", "SelectItemUI", "Init") &&
                    Calls(module, "SelectItemUI", "Init", "RandomItemBtn", "Init") &&
                    Calls(module, "RandomItemBtn", "OnPointerClick", "RandomItemBtn/SelectItemClickDel", "Invoke") &&
                    Calls(module, "RandomItemBtn", "OnPointerClick", "UnityEngine.Object", "Destroy"), "bound item choice native contract");
                Assert(Calls(module, "Stage6Chest", "KeyActive", "InventoryManager", "DelItem"), "key consumption");
                Assert(Calls(module, "Stage6Chest", "Active", "InventoryManager", "Reward"), "bound chest reward dispatch");
                Assert(Calls(module, "PlayerController", "Update", "EventObject", "EventTrigger") &&
                    Calls(module, "KingRoomScript", "Battle", "FieldSystem", "BattleStart"),
                    "native room entry interaction and the room's scripted battle use separate dispatches");
                Assert(Calls(module, "MasterSDMap2", "CollisionActive", "MasterSDMap2", "MasterBattle"),
                    "the native SD collision owns the next free-mode battle");
                Assert(Calls(module, "ItemObject", "PadUse2", "ItemBase", "Use") &&
                    Calls(module, "Item_Scroll", "Use", "Scrolls.Scroll_UseDefult", "ScrollUse"),
                    "the native field input calls the concrete scroll handler");
                Assert(Calls(module, "Scrolls.Scroll_Mapping", "ScrollUse", "StageSystem", "Fogout"), "native map reveal");
                Assert(Calls(module, "Scrolls.Scroll_Teleport", "ScrollUse", "UseitemBase", "Use"), "native teleport dispatch");
                Assert(Calls(module, "UseNecklace", "EventOn", "UIManager", "InstantiateActiveAddressable"),
                    "altar opens a bound native window");
                Assert(Calls(module, "UseNecklaceUI", "MoveItem", "InventoryManager", "DelItem"), "native necklace leaves bag");
                Assert(Calls(module, "RE_BlackMarket", "UseButton3", "UIManager", "InstantiateActive"),
                    "Black Market opens the native enforce window");
                Assert(Calls(module, "RE_TrialofWisdom", "UiOn", "UIManager", "InstantiateActive") &&
                    Calls(module, "RE_Casinoroulette", "UseButton1", "UIManager", "InstantiateActiveAddressable"),
                    "both event minigames use the native foreground UI manager");
                Assert(Calls(module, "B_LBossFirst_P", "Dead", "B_LBossFirst_P", "BattleEnd"), "Azar end path");
                Assert(Calls(module, "P_King", "Dead", "P_King", "BattleEnd"), "King end path");
                foreach (string ext in new[] { "Extended_Lucy_0", "Extended_Lucy_0_Plus" })
                    Assert(Calls(module, ext, "SkillTargetSingle", "Skill", "ExtendedAdd_Battle") &&
                        Calls(module, ext, "SkillTargetSingle", "Skill", "ExtendedAdd"), "Acceleration effects " + ext);
                Assert(Calls(module, "Skill", "CloneSkill", "GameDataEditor.GDESkillData", "ShallowClone") &&
                    Calls(module, "GameDataEditor.GDESkillData", "ShallowClone", "System.Guid", "NewGuid") &&
                    Calls(module, "Skill", "CloneSkill", "GameDataEditor.GDESkillData", "set_KeyID"),
                    "native clone separates runtime GUID from definition KeyID");
                Assert(Calls(module, "SkillButton", "Click", "BattleSystem", "SkillTargetAdd"), "Native hand target click");
                var useHandSkill = module.GetType("BattleAlly").Methods.Single(m => m.Name == "UseSkill" &&
                    m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "System.Collections.Generic.List`1<Skill>");
                Assert(useHandSkill.Body.Instructions.Select(i => i.Operand as MethodReference)
                    .Any(m => m != null && m.DeclaringType.FullName == "BattleChar" && m.Name == "SelfEffect"),
                    "the hand-target UseSkill overload executes native self effects before returning");
                Assert(Calls(module, "ChoiceButton", "CallOption", "Dialogue", "CallOption"), "native choice dispatch");
                Assert(Calls(module, "P_Priest", "Turn", "BattleSystem", "DelayInput"), "Oracle queues at turn start");
                Assert(Calls(module, "P_Priest/<_Oracle>d__6", "MoveNext", "BattleSystem", "I_OtherSkillSelect"),
                    "Oracle waits for a native card selection");
                Assert(Calls(module, "B_Witch_P_0", "Turn", "BattleSystem", "DelayInput"), "Witch queues curse insertion");
                Assert(Calls(module, "Extended_Witch_P_0", "TurnEnd", "TutorialSystem", "TutorialFlag"),
                    "first automatic Witch curse opens the tutorial");
                Assert(Calls(module, "TutorialSystem", "TutorialFlag", "TutorialObject", "Init"), "native tutorial window");
                Assert(Calls(module, "BattleSystem", "get_DelayWait", "UIManager", "get_GetIsdialogue"),
                    "native battle waits for dialogue");
            }
        }

        private static bool Calls(ModuleDefinition module, string type, string method, string targetType, string targetMethod)
        {
            foreach (var candidate in module.GetType(type).Methods)
            {
                if (candidate.Name != method || !candidate.HasBody) continue;
                foreach (var instruction in candidate.Body.Instructions)
                {
                    var called = instruction.Operand as MethodReference;
                    if (called != null && called.DeclaringType.FullName == targetType && called.Name == targetMethod) return true;
                }
            }
            return false;
        }
    }
}
