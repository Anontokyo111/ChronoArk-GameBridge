using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecPortalEntry(WorldSnapshotDto before, CommandPayload p, string cmd)
        {
            return p.optionLabel != null || p.x.HasValue || p.y.HasValue
                ? ExecOverworldMoveOrInteract(before, p, false, cmd) : ExecEndgameFieldAction(before, cmd);
        }

        private static EndgameFrame EndgameAfter(WorldSnapshotDto snap, bool ready)
        {
            return snap == null ? null : EndgameFrame.Capture(snap.sessionId, snap.sequence, ready);
        }

        private static bool FieldReady(WorldSnapshotDto snap)
        {
            return snap != null && snap.sceneMode == "overworld" && snap.overworld != null &&
                !snap.overworld.fullMapOpen && snap.overworld.mapReady && EvaluateOverworldReadiness(OverworldInputMode.Field).Ready;
        }

        private static Dialogue ReadNearbyKingDialogue(WorldSnapshotDto snap, PlayerController player)
        {
            var field = FieldSystem.instance;
            var run = PlayData.TSavedata;
            if (snap.overworld == null || snap.overworld.stageKey != EndgameSanctuaryActions.StageKey ||
                field == null || player == null || run == null || !PlayerController.ObjectSelected) return null;
            Dialogue intro;
            var trigger = EndgameSanctuaryActions.ReadKingBattleTarget(field.NowMap, run.BossClear, out intro);
            return trigger != null && player.Coll == trigger && EndgameSanctuaryActions.AtKingEvent(player, trigger)
                ? intro : null;
        }

        private static EventObject NearbyEndgameTarget()
        {
            var field = FieldSystem.instance;
            var player = field != null ? field.Playercontrol : null;
            if (player == null || !player.isActiveAndEnabled || player.DonUpdate ||
                player.Coll == null || !PlayerController.ObjectSelected || !player.Coll.CompareTag("EventObject") ||
                player.Coll.GetComponent<TouchEvent>() != null) return null;
            var target = player.Coll.GetComponent<EventObject>();
            return target != null && target.isActiveAndEnabled && !target.BUseless &&
                !target.Stop && !target.Monster && !target.Lock ? target : null;
        }

        private static bool IsEndgameEvent(WorldSnapshotDto snap, EventObject source)
        {
            if (snap.overworld == null) return false;
            if (snap.overworld.stageKey == EndgameSanctuaryActions.StageKey &&
                EndgameSanctuaryActions.ChestComponent(source) != null) return true;
            if (snap.overworld.stageKey == EndgameTrueEndingActions.UnknownSpaceKey) return true;
            if (!EndgameTrueEndingActions.IsTrueEndingCampStage(snap.overworld.stageKey)) return false;
            var camp = EndgameTrueEndingActions.ReadCamp(EndgameAfter(snap, false));
            var altar = EndgameTrueEndingActions.ReadAltar(camp);
            return (altar != null && altar.MyEventObj == source) || EndgameTrueEndingActions.PortalTarget(camp, source);
        }

        internal enum EndgameFieldRoute { None, Chest, Altar, Portal, Shop, MasterEntrance }

        private static EndgameFieldRoute ReadEndgameFieldRoute(WorldSnapshotDto snap, EndgameFrame frame,
            EventObject target, Camp camp, UseNecklace altar, MasterSDMap location)
        {
            if (!frame.Ready || frame.Run == null || target == null) return EndgameFieldRoute.None;
            if (EndgameSanctuaryActions.ChestInteractionAvailable(frame, target, EndgameSanctuaryActions.KeyCount()))
                return EndgameFieldRoute.Chest;
            var campRoute = ReadTrueEndingCampRoute(frame,
                altar != null && altar.MyEventObj == target && UIManager.inst != null &&
                    WorldStateReader.FindActive<UseNecklaceUI>() == null &&
                    EndgameTrueEndingActions.IsBoundAltar(frame, camp, altar, EndgameTrueEndingActions.VisibleEvent),
                EndgameTrueEndingActions.PortalTarget(camp, target) && EndgameTrueEndingActions.PortalVisible(camp));
            if (campRoute != EndgameFieldRoute.None) return campRoute;
            var unknown = snap.overworld.unknownSpace;
            if (unknown == null || location == null || !EndgameTrueEndingActions.VisibleEvent(target)) return EndgameFieldRoute.None;
            if (unknown.specialShopVisible && location.specialStore.MyEventObj == target &&
                UIManager.inst != null && WorldStateReader.FindActive<BuyWindow>() == null) return EndgameFieldRoute.Shop;
            var field = FieldSystem.instance;
            var trigger = EndgameTrueEndingActions.MasterTrigger(frame.Map as StageMapChange, frame.MapKey);
            return trigger != null && trigger.GetComponent<EventObject>() == target && field != null &&
                EndgameSanctuaryActions.AtKingEvent(field.Playercontrol, trigger)
                ? EndgameFieldRoute.MasterEntrance : EndgameFieldRoute.None;
        }

        internal static EndgameFieldRoute ReadTrueEndingCampRoute(EndgameFrame frame, bool boundAltar, bool boundPortal)
        {
            if (!EndgameTrueEndingActions.IsTrueEndingCampFrame(frame) || !frame.Ready || frame.Run == null)
                return EndgameFieldRoute.None;
            if (boundAltar) return EndgameFieldRoute.Altar;
            return boundPortal ? EndgameFieldRoute.Portal : EndgameFieldRoute.None;
        }

        private static string EndgameFieldCommand(EndgameFieldRoute route)
        {
            switch (route)
            {
                case EndgameFieldRoute.Chest:
                case EndgameFieldRoute.Shop:
                case EndgameFieldRoute.MasterEntrance: return "overworld_interact_nearby";
                case EndgameFieldRoute.Altar: return EndgameTrueEndingActions.NecklaceOpen;
                case EndgameFieldRoute.Portal: return EndgameTrueEndingActions.PortalEnter;
                default: return null;
            }
        }

        internal static void PublishEndgameFieldActions(WorldSnapshotDto snap)
        {
            var frame = EndgameAfter(snap, FieldReady(snap));
            if (frame == null || frame.Run == null) return;
            var map = snap.overworld;
            var camp = EndgameTrueEndingActions.ReadCamp(frame);
            var altar = EndgameTrueEndingActions.ReadAltar(camp);
            if (camp != null)
                map.endgameCamp = new EndgameTrueEndingActions.CampRouteDto
                {
                    necklaceAltarVisible = EndgameTrueEndingActions.IsBoundAltar(frame, camp, altar, EndgameTrueEndingActions.VisibleEvent),
                    masterPortalReady = EndgameTrueEndingActions.PortalVisible(camp)
                };

            var fieldMap = frame.Map as StageMapChange;
            var location = EndgameTrueEndingActions.ReadUnknownSpaceLocation(fieldMap, frame.MapKey);
            map.unknownSpace = EndgameTrueEndingActions.ReadUnknownSpace(fieldMap, location, frame.MapKey,
                location != null ? location.GetComponentsInChildren<StageChest>(false) : null, EndgameTrueEndingActions.VisibleEvent);
            var hex = frame.Map as HexMap;
            if (frame.Ready && map.mapReady && hex != null && hex.MapObject != null)
            {
                int? keys = EndgameSanctuaryActions.KeyCount();
                foreach (var tile in map.visibleTiles)
                    if (tile.sanctuaryChest != null && tile.reachable && tile.sanctuaryChest.canOpen)
                        tile.endgameInteractable = EndgameSanctuaryActions.ChestWalkTarget(frame,
                            hex.MapObject[tile.x, tile.y], keys) != null;
            }

            var target = NearbyEndgameTarget();
            var route = ReadEndgameFieldRoute(snap, frame, target, camp, altar, location);
            if (route != EndgameFieldRoute.None)
                PublishEndgameFieldAction(snap, route, target.GetInstanceID());
        }

        internal static void PublishEndgameFieldAction(WorldSnapshotDto snap, EndgameFieldRoute route, int instanceId)
        {
            string command = EndgameFieldCommand(route);
            if (command == null) return;
            snap.endgameInputInstance = instanceId;
            string label = route == EndgameFieldRoute.Altar ? "Open Necklace Altar" :
                route == EndgameFieldRoute.Portal ? "Enter Unknown Space" :
                route == EndgameFieldRoute.Shop ? "Open Special Store" :
                route == EndgameFieldRoute.MasterEntrance ? "Enter the Master Map" : "Open Sanctuary Chest";
            snap.availableWorldActions.Add(WorldStateReader.MakeAction(command, label, "Interact with the nearby object"));
        }

        internal static bool PublishedEndgameAction(WorldSnapshotDto before, string command,
            Dictionary<string, object> payload)
        {
            return before != null && before.availableWorldActions.Any(action => action.commandType == command &&
                action.enabled && string.IsNullOrEmpty(action.blockedReason) && action.payload.Count == payload.Count &&
                payload.All(pair => action.payload.ContainsKey(pair.Key) && Equals(action.payload[pair.Key], pair.Value)));
        }

        private static WorldTriggerResult EndgameUnavailable(WorldSnapshotDto before)
        {
            return WorldTriggerResult.Reject(409, "ENDGAME_ACTION_UNAVAILABLE",
                "The bound endgame interaction is unavailable in this snapshot.", before);
        }

        private static WorldTriggerResult SettleEndgame(WorldSnapshotDto before, string detail,
            Func<WorldSnapshotDto, bool, CustomSettleDecision> evaluate, bool allowTransition = false)
        {
            var result = WorldTriggerResult.PendingEvaluation(before, detail, evaluate);
            result.settleThroughRequestTimeout = allowTransition;
            result.endgameTransition = allowTransition;
            return result;
        }

        private static EndgameSanctuaryActions.ChestProbe OpenSanctuaryChest(EndgameFrame before, EventObject source,
            Func<bool> atBoundChest)
        {
            if (!ReferenceEquals(before.Run, PlayData.TSavedata) || StageSystem.instance == null ||
                !ReferenceEquals(StageSystem.instance.Map, before.Map) ||
                !EndgameSanctuaryActions.ChestInteractionAvailable(before, source, EndgameSanctuaryActions.KeyCount())) return null;
            return EndgameSanctuaryActions.OpenChest(before, source, EndgameSanctuaryActions.ChestComponent(source),
                EndgameSanctuaryActions.HasChestAppearance, atBoundChest,
                EndgameSanctuaryActions.KeyCount, SingleActiveReward);
        }

        private static CustomSettleDecision EvaluateSanctuaryChest(EndgameSanctuaryActions.ChestProbe probe,
            EventObject source, WorldSnapshotDto latest, bool deadline)
        {
            var reward = SingleActiveReward();
            return probe.Evaluate(EndgameAfter(latest, false), source != null && source.BUseless ? source : null,
                EndgameSanctuaryActions.KeyCount(), reward, reward != null && latest != null &&
                latest.endgameInputInstance == reward.GetInstanceID() && latest.sceneMode == "reward" &&
                latest.rewardDetail != null && latest.rewardDetail.items.Count > 0, deadline);
        }

        private WorldTriggerResult ExecEndgameFieldAction(WorldSnapshotDto before, string command)
        {
            if (!PublishedEndgameAction(before, command, new Dictionary<string, object>())) return EndgameUnavailable(before);
            var frame = EndgameAfter(before, FieldReady(before));
            var target = NearbyEndgameTarget();
            var camp = EndgameTrueEndingActions.ReadCamp(frame);
            var altar = EndgameTrueEndingActions.ReadAltar(camp);
            var map = frame.Map as StageMapChange;
            var location = EndgameTrueEndingActions.ReadUnknownSpaceLocation(map, frame.MapKey);
            var route = ReadEndgameFieldRoute(before, frame, target, camp, altar, location);
            if (EndgameFieldCommand(route) != command) return EndgameUnavailable(before);

            switch (route)
            {
                case EndgameFieldRoute.Chest:
                    var chest = OpenSanctuaryChest(frame, target, () => NearbyEndgameTarget() == target);
                    if (chest == null) return EndgameUnavailable(before);
                    return SettleEndgame(before, "Open Sanctuary chest",
                        (latest, deadline) => EvaluateSanctuaryChest(chest, target, latest, deadline));
                case EndgameFieldRoute.Altar:
                    var open = EndgameTrueEndingActions.AltarProbe.TryOpen(frame, camp, altar, EndgameTrueEndingActions.VisibleEvent,
                        () => NearbyEndgameTarget() == target, WorldStateReader.FindActive<UseNecklaceUI>);
                    if (open == null) return EndgameUnavailable(before);
                    return SettleEndgame(before, "Open necklace altar", (latest, deadline) => open.Evaluate(
                        EndgameAfter(latest, false), latest != null && latest.sceneMode == "use_necklace" ?
                            WorldStateReader.FindActive<UseNecklaceUI>() : null, deadline));
                case EndgameFieldRoute.Portal:
                    return EnterMasterPortal(before, frame, camp, target);
                case EndgameFieldRoute.Shop:
                    var shopBinding = new EndgameFrameBinding(frame);
                    location.specialStore.OpenStore();
                    var shop = WorldStateReader.FindActive<BuyWindow>();
                    return SettleEndgame(before, "Open Unknown Space store", (latest, deadline) =>
                        EndgameTrueEndingActions.EvaluateSpecialStore(shopBinding, EndgameAfter(latest, false),
                            location, shop, WorldStateReader.FindActive<BuyWindow>(),
                            latest != null && latest.sceneMode == "store" && latest.storeDetail != null &&
                                latest.storeDetail.isSpecialShop == true, deadline));
                case EndgameFieldRoute.MasterEntrance:
                    return EnterMasterMap(before, frame);
                default:
                    return EndgameUnavailable(before);
            }
        }

        private static WorldTriggerResult EnterMasterPortal(WorldSnapshotDto before, EndgameFrame frame, Camp camp, EventObject target)
        {
            var portal = EndgameTrueEndingActions.EnterPortal(frame, camp, camp.MasterMapPortal,
                EndgameTrueEndingActions.VisibleFieldObject, () => NearbyEndgameTarget() == target);
            if (portal == null) return EndgameUnavailable(before);
            var binding = new EndgameFrameBinding(frame);
            return SettleEndgame(before, "Enter Unknown Space", (latest, deadline) =>
            {
                bool arrived = before.runMeta != null && StageArrived(before, latest,
                    EndgameTrueEndingActions.UnknownSpaceKey, before.runMeta.stageNum);
                var after = EndgameAfter(latest, arrived && (StageArrivalModal(latest) || FieldReady(latest)));
                var map = after != null ? after.Map as StageMapChange : null;
                var location = EndgameTrueEndingActions.ReadUnknownSpaceLocation(map, after != null ? after.MapKey : null);
                var memory = EndgameTrueEndingActions.EvaluatePortalMemory(binding, after,
                    latest != null && latest.sceneMode == "dialogue" && latest.dialogue != null && IsPortalMemory(camp));
                return memory ?? portal.Evaluate(after, EndgameTrueEndingActions.IsUnknownSpaceMap(map, location,
                    after != null ? after.MapKey : null), deadline);
            }, allowTransition: true);
        }

        private static WorldTriggerResult EnterMasterMap(WorldSnapshotDto before, EndgameFrame frame)
        {
            var binding = new EndgameFrameBinding(frame);
            // The route verified the native selection and overlap on this frame.
            // PlayerController.Update owns Collision dispatch, including the nearby action.
            return SettleEndgame(before, "Enter Master Map", (latest, deadline) =>
                EndgameTrueEndingActions.EvaluateMasterEntrance(binding, EndgameAfter(latest, false),
                    latest != null ? latest.sceneMode : null, deadline), allowTransition: true);
        }

        private static WorldTriggerResult ExecNecklaceSubmit(WorldSnapshotDto before, CommandPayload p)
        {
            if (!p.itemIndex.HasValue || !PublishedEndgameAction(before, EndgameTrueEndingActions.NecklaceSubmit,
                new Dictionary<string, object> { { "itemIndex", p.itemIndex.Value }, { "itemKey", p.itemKey } }))
                return EndgameUnavailable(before);
            var frame = EndgameAfter(before, before.sceneMode == "use_necklace");
            var ui = WorldStateReader.FindActive<UseNecklaceUI>();
            var camp = EndgameTrueEndingActions.ReadCamp(frame);
            var altar = EndgameTrueEndingActions.ReadAltar(camp);
            var manager = PartyInventory.InvenM;
            var probe = EndgameTrueEndingActions.SubmitNecklace(frame, before.useNecklace, camp, altar, ui,
                manager, p.itemIndex.Value, p.itemKey, EndgameTrueEndingActions.VisibleUi);
            if (probe == null) return EndgameUnavailable(before);
            return SettleEndgame(before, "Submit necklace", (latest, deadline) =>
            {
                EndgameTrueEndingActions.ObserveNecklaceApplied(probe, ui);
                var liveManager = PartyInventory.InvenM;
                var activePortal = camp != null && camp.MasterMapPortal != null && camp.MasterMapPortal.activeInHierarchy
                    ? camp.MasterMapPortal : null;
                return probe.Evaluate(EndgameAfter(latest, FieldReady(latest)),
                    liveManager != null ? liveManager.InventoryItems : null, activePortal,
                    altar != null && altar.MyEventObj != null && altar.MyEventObj.BUseless, !WindowActive(ui), deadline);
            }, allowTransition: true);
        }

        private static WorldTriggerResult ExecEndingChoose(WorldSnapshotDto before, CommandPayload p)
        {
            if (!p.optionIndex.HasValue || !PublishedEndgameAction(before, EndgameTrueEndingActions.EndingChoose,
                new Dictionary<string, object> { { "optionIndex", p.optionIndex.Value }, { "optionLabel", p.optionLabel } }))
                return EndgameUnavailable(before);
            var ui = WorldStateReader.FindActiveDialogue();
            var choices = EndgameTrueEndingActions.ReadEndingChoices(ui);
            var conversation = ui != null ? ui._currentDialogue : null;
            var oldEnding = EndgameSanctuaryActions.ReadEndingSurface();
            var save = SaveBinding.Capture();
            var frame = EndgameAfter(before, true);
            var probe = EndgameTrueEndingActions.EndingChoiceProbe.TrySelect(frame, choices,
                EndgameTrueEndingActions.ReadEndingChoices(ui), p.optionIndex.Value, p.optionLabel,
                oldEnding != null ? oldEnding.Handle : null, () => PlayData.TSavedata != null
                    ? (int?)PlayData.TSavedata.MasterAgree : null);
            if (probe == null) return EndgameUnavailable(before);
            return SettleEndgame(before, "Select ending option", (latest, deadline) =>
            {
                var liveUi = WorldStateReader.FindActiveDialogue();
                var after = EndgameAfter(latest, false);
                bool advanced = latest != null && liveUi != null && latest.dialogue != null &&
                    !latest.dialogue.isChoice && latest.dialogue.lineRevision > before.dialogue.lineRevision &&
                    liveUi == ui && conversation != null && liveUi._currentDialogue == conversation;
                var ending = EndgameSanctuaryActions.ReadEndingSurface();
                bool endingProgress = liveUi == null && ending != null && latest != null &&
                    (latest.endingCredits != null || latest.runResult != null && latest.runResult.outcome == "victory");
                if (endingProgress && after.Run == null && save != null && save.StillSelected())
                    after.Run = save.run;
                return probe.Evaluate(after, EndgameTrueEndingActions.ReadEndingChoices(liveUi), advanced,
                    ending, deadline, endingProgress);
            }, allowTransition: true);
        }

        private static ItemObject ReadEndgameScrollSlot(WorldSnapshotDto snap, WorldItemDto row, out EndgameFrame frame,
            out EndgameSanctuaryActions.MapView view)
        {
            view = null;
            frame = EndgameAfter(snap, FieldReady(snap));
            if (frame == null || !frame.Ready || frame.Run == null || !(frame.Map is HexMap) || snap.overworld == null ||
                !snap.overworld.mapReady || frame.MapKey == GameDataEditor.GDEItemKeys.Stage_Stage4_Camp ||
                row == null || !row.identified || !EndgameSanctuaryActions.IsScroll(row.key) ||
                PadSelectsItem()) return null; // Scroll execution always enters PadUse2, including stale layouts.
            var field = FieldSystem.instance;
            var run = PlayData.TSavedata;
            var manager = PartyInventory.InvenM;
            if (field.NowMap == null || field.NowMap.MapName != "stage" || field.TargetSelecting || field.FieldTarget ||
                field.ClickDelegate != null || BattleSystem.instance != null || UIManager.inst == null || UIManager.GetIsdialogue ||
                manager == null || manager.ItemView || manager.Align == null || run.Inventory == null ||
                !ReferenceEquals(run.Inventory, manager.InventoryItems) || row.index < 0 ||
                row.index >= run.Inventory.Count || row.index >= manager.Align.transform.childCount) return null;
            var item = run.Inventory[row.index] as Item_Scroll;
            var slot = manager.Align.transform.GetChild(row.index).GetComponent<ItemSlot>();
            var control = slot != null && slot.Number == row.index && slot.MyManager == manager ? slot.GetItem() : null;
            bool requiresTarget, allowsIncapacitated;
            if (control == null || !control.isActiveAndEnabled || item == null || item.itemkey != row.key ||
                !ReferenceEquals(control.Item, item) || !ReferenceEquals(item.MyManager, manager) ||
                CampAnvilActions.Occurrences(run.Inventory, item) != 1 ||
                !CanUseMapInventoryItem(item, out requiresTarget, out allowsIncapacitated)) return null;
            view = ReadScrollMap(snap.overworld, true);
            return view != null && view.PlayerTile.HasValue ? control : null;
        }

        private static EndgameSanctuaryActions.MapView ReadScrollMap(OverworldMapDto publicMap, bool ready)
        {
            var stage = StageSystem.instance;
            return EndgameSanctuaryActions.ReadMap(stage,
                stage != null && stage.minimap != null ? stage.minimap.MapImages : null, publicMap, ready);
        }

        internal static void PublishEndgameScroll(WorldSnapshotDto snap, WorldItemDto item)
        {
            EndgameFrame frame;
            EndgameSanctuaryActions.MapView view;
            item.usable = CanStartMapInventoryUse(FieldSystem.instance) &&
                ReadEndgameScrollSlot(snap, item, out frame, out view) != null;
            if (item.usable)
            {
                WorldStateReader.BindEndgameItem(snap, item.index, PartyInventory.InvenM.InventoryItems[item.index]);
                snap.availableWorldActions.Add(MakeEndgameScrollAction(item));
            }
        }

        internal static WorldActionDto MakeEndgameScrollAction(WorldItemDto item)
        {
            return WorldStateReader.MakeAction("use_inventory_item", "Use " + item.name,
                "Use the identified scroll", new Dictionary<string, object> { { "itemIndex", item.index }, { "itemKey", item.key } });
        }

        private static WorldTriggerResult ExecEndgameScroll(WorldSnapshotDto before, CommandPayload p, WorldItemDto item)
        {
            if (p.charIndex.HasValue || !PublishedEndgameAction(before, "use_inventory_item",
                new Dictionary<string, object> { { "itemIndex", p.itemIndex.Value }, { "itemKey", p.itemKey } }))
                return EndgameUnavailable(before);
            EndgameFrame frame;
            EndgameSanctuaryActions.MapView view;
            var slot = ReadEndgameScrollSlot(before, item, out frame, out view);
            var probe = slot != null ? EndgameSanctuaryActions.UseScroll(frame, view, FieldSystem.instance.NowMap.MapName,
                PartyInventory.InvenM, slot, item.index, p.itemKey, () => true) : null;
            if (probe == null) return EndgameUnavailable(before);
            return SettleEndgame(before, "Use map scroll", (latest, deadline) =>
            {
                bool ready = FieldReady(latest) && latest.overworld.mapReady;
                var current = PartyInventory.InvenM;
                return probe.Evaluate(EndgameAfter(latest, ready), ReadScrollMap(latest != null ? latest.overworld : null, ready),
                    current != null ? current.InventoryItems : null, deadline);
            });
        }
    }
}
