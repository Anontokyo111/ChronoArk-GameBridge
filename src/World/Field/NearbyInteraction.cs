using System;
using UnityEngine;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        internal enum NearbyInteractionRoute
        {
            NotWalkable, NoTarget, Unsupported, ArkPassage, CampOpen, RelicDisplay, BossDoor, CampExit, Store, Event, Endgame, KingBattle
        }

        internal const string UnsupportedNearbyInteraction = "UNSUPPORTED_NEARBY_INTERACTION";

        internal static NearbyInteractionRoute ReadNearbyInteractionRoute(WorldSnapshotDto before, PlayerController player,
            out EventObject target, out ArkCode ark, out ArkPassage passage)
        {
            target = player != null && player.Coll != null ? player.Coll.GetComponent<EventObject>() : null;
            ark = null;
            passage = ArkPassage.None;
            if (before == null || (before.sceneMode != "overworld" && before.sceneMode != "ark"))
                return NearbyInteractionRoute.NotWalkable;
            if (before.sceneMode == "ark")
            {
                ark = WorldStateReader.FindActive<ArkCode>();
                passage = IdentifyArkPassage(ark, target);
                if (passage != ArkPassage.None) return NearbyInteractionRoute.ArkPassage;
            }

            if (target == null || !target.gameObject.activeInHierarchy || target.BUseless)
                return NearbyInteractionRoute.NoTarget;
            if (IsEndgameEvent(before, target)) return NearbyInteractionRoute.Endgame;
            Camp camp;
            if (CampActions.ReadCampEntrance(before, out camp) == target) return NearbyInteractionRoute.CampOpen;
            if (CampActions.ReadRelicDisplayStand(before) == target) return NearbyInteractionRoute.RelicDisplay;
            if (ReadClearedBossDoor(before) == target) return NearbyInteractionRoute.BossDoor;
            if (CampActions.ReadCampExit(before) == target) return NearbyInteractionRoute.CampExit;
            if (ReadNearbyKingDialogue(before, player) != null) return NearbyInteractionRoute.KingBattle;

            var source = target.MainBaseEventObject;
            return ClassifyNearbyEvent(target.Monster && target.MonsterEvent != null, target.Lock && target.unlockEvent != null,
                source != null ? source.GetType() : null, target.ObjectData != null ? target.ObjectData.Key : null);
        }

        internal static NearbyInteractionRoute ClassifyNearbyEvent(bool monster, bool locked, Type sourceType, string eventKey)
        {
            if (monster || locked) return NearbyInteractionRoute.Unsupported;
            if (sourceType != null && typeof(FieldStore).IsAssignableFrom(sourceType)) return NearbyInteractionRoute.Store;
            if (sourceType == typeof(RandomEventObject) || sourceType == typeof(RandomEvent_Changed) ||
                sourceType == typeof(Stage6Chest) || sourceType == typeof(StageCrimsonChest) ||
                eventKey == GameDataEditor.GDEItemKeys.FieldObject_AncientChest)
                return NearbyInteractionRoute.Event;
            return NearbyInteractionRoute.Unsupported;
        }

        private WorldTriggerResult ExecOverworldInteractNearby(WorldSnapshotDto before)
        {
            if (before.sceneMode == "overworld")
            {
                var rejection = CheckFieldTransition(before);
                if (rejection != null) return rejection;
            }
            var fs = FieldSystem.instance;
            var pc = fs != null ? fs.Playercontrol : null;
            EventObject ev;
            ArkCode ark;
            ArkPassage passage;
            var route = ReadNearbyInteractionRoute(before, pc, out ev, out ark, out passage);
            switch (route)
            {
                case NearbyInteractionRoute.Endgame:
                    return ExecEndgameFieldAction(before, "overworld_interact_nearby");
                case NearbyInteractionRoute.KingBattle:
                    return OpenKingDialogue(before, fs, pc, ev);
                case NearbyInteractionRoute.ArkPassage:
                    return ExecArkPassage(before, ark, ev, passage).SettleOnLegacyPath();
                case NearbyInteractionRoute.CampOpen:
                    return ExecCampOpen(before);
                case NearbyInteractionRoute.RelicDisplay:
                    return ExecRelicDisplayOpen(before).SettleOnLegacyPath();
                case NearbyInteractionRoute.BossDoor:
                    return ExecOpenClearedBossDoor(before).SettleOnLegacyPath();
                case NearbyInteractionRoute.CampExit:
                    return ExecCampNextStage(before);
                case NearbyInteractionRoute.NotWalkable:
                    return WorldTriggerResult.Reject(409, "NOT_IN_WALKABLE_SCENE",
                        "overworld_interact_nearby requires overworld or ark sceneMode.", before);
                case NearbyInteractionRoute.NoTarget:
                    return WorldTriggerResult.Reject(409, "NO_NEARBY_INTERACTABLE",
                        "No active usable EventObject is currently inside PlayerController.Coll trigger range.", before);
            }
            var stage = StageSystem.instance;
            var map = stage != null ? stage.Map : null;
            var tile = ev.Tile;
            var run = PlayData.TSavedata;
            Func<bool> sameTarget = () => ev != null && fs != null &&
                ReferenceEquals(FieldSystem.instance, fs) && ReferenceEquals(fs.Playercontrol, pc) &&
                ReferenceEquals(PlayData.TSavedata, run) &&
                (tile == null || stage != null && ReferenceEquals(StageSystem.instance, stage) &&
                    ReferenceEquals(stage.Map, map) && ReferenceEquals(ev.Tile, tile) &&
                    ReferenceEquals(tile.TileEventObject, ev));
            BaseEventObject source = ev.MainBaseEventObject;
            return RouteNearbyInteraction(before, route,
                () =>
                {
                    if (!sameTarget())
                        return WorldTriggerResult.Reject(409, "TARGET_CHANGED", "The nearby store is no longer bound.", before);
                    var store = (FieldStore)source;
                    BuyWindow previousWindow = WorldStateReader.FindActive<BuyWindow>();
                    string via = TriggerEventObjectNative(ev);
                    var result = WorldTriggerResult.PendingEvaluation(before, "movementMode=interact_nearby via=" + via, null);
                    BindStoreOpening(result, () => ReadBoundBuyWindow(store, previousWindow,
                        sameTarget() && ReferenceEquals(ev.MainBaseEventObject, store)), () => result.detail);
                    return result;
                },
                () => TriggerNearbyEvent(before, ev, sameTarget));
        }

        private static WorldTriggerResult OpenKingDialogue(WorldSnapshotDto before, FieldSystem field,
            PlayerController player, EventObject source)
        {
            var intro = ReadNearbyKingDialogue(before, player);
            if (intro == null) return EndgameUnavailable(before);
            var room = field.NowMap;
            var binding = new EndgameFrameBinding(EndgameAfter(before, true));
            source.EventTrigger();
            var result = WorldTriggerResult.PendingEvaluation(before, "Forgotten King dialogue",
                (latest, deadline) => EvaluateKingDialogue(binding, latest, field, room, intro, deadline));
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private static CustomSettleDecision EvaluateKingDialogue(EndgameFrameBinding binding, WorldSnapshotDto latest,
            FieldSystem field, StageMapChange room, Dialogue intro, bool deadline)
        {
            object observed = null;
            string queue = null;
            string scene = latest != null ? latest.sceneMode : null;
            if (field != null && FieldSystem.instance == field && room != null && field.NowMap == room)
            {
                if (scene == "battle")
                {
                    var battle = BattleSystem.instance;
                    if (battle != null && battle.isActiveAndEnabled && !battle.BattleEndBool &&
                        battle.MainQueueData != null && field.BattleAfterDelegate != null &&
                        ReferenceEquals(field.BattleAfterDelegate.Target, room.GetComponent<KingRoomScript>()))
                    {
                        observed = intro;
                        queue = battle.MainQueueData.Key;
                    }
                }
                else if (scene == "dialogue" && latest.dialogue != null)
                {
                    var ui = WorldStateReader.FindActiveDialogue();
                    if (ui != null) observed = ui._currentDialogue;
                }
            }
            return EndgameSanctuaryActions.EvaluateKingOpening(binding, EndgameAfter(latest, false),
                intro, observed, scene, queue, deadline);
        }

        internal static WorldTriggerResult RouteNearbyInteraction(WorldSnapshotDto before, NearbyInteractionRoute route,
            Func<WorldTriggerResult> openStore, Func<WorldTriggerResult> openEvent)
        {
            if (route == NearbyInteractionRoute.Store) return openStore();
            if (route == NearbyInteractionRoute.Event) return openEvent();
            return WorldTriggerResult.Reject(409, UnsupportedNearbyInteraction,
                "The nearby target has no supported interaction settlement.", before);
        }

        private WorldTriggerResult TriggerNearbyEvent(WorldSnapshotDto before, EventObject ev, Func<bool> sameTarget)
        {
            var probe = new ItemEventReceiptProbe(before, ev, sameTarget);
            if (!probe.Arm(ev))
                return WorldTriggerResult.Reject(409, "TARGET_CHANGED", "The nearby event is no longer bound.", before);
            string triggeredHow;
            try { triggeredHow = TriggerEventObjectNative(ev, probe); }
            catch { probe.Detach(); throw; }
            string label = (ev.ObjectData != null && !string.IsNullOrEmpty(ev.ObjectData.Name)) ? ev.ObjectData.Name : ev.gameObject.name;
            string detail = "movementMode=interact_nearby target=" + label + " via=" + triggeredHow;
            var result = WorldTriggerResult.PendingEvaluation(before, detail,
                (after, deadline) => probe.Evaluate(ev, after, deadline, detail));
            result.frameSignal = () => WithForeground(probe.Signal(ev));
            result.frameCleanup = probe.Detach;
            return result;
        }
    }
}
