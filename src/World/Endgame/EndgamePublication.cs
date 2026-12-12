using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        internal static void PublishEndingChoice(WorldSnapshotDto snap, EndgameTrueEndingActions.EndingChoices choices)
        {
            // The ordinary dialogue choice must never bypass confirmation for this owner.
            snap.dialogue.choices.Clear();
            snap.endingChoice = choices != null ? choices.Describe() : new List<EndgameTrueEndingActions.EndingOptionDto>();
            snap.dialogue.choicesUnreadable = snap.endingChoice.Count == 0;
            if (snap.dialogue.choicesUnreadable)
            {
                snap.decisionReadiness = "UNREADABLE_DECISION";
                snap.unreadableDecisionReason = "ENDING_CHOICE_UNREADABLE";
            }
            else if (!snap.endingChoice.Exists(option => option.interactable))
            {
                snap.decisionReadiness = "UNREADABLE_DECISION";
                snap.unreadableDecisionReason = "ENDING_CHOICE_NO_ENABLED_OPTION";
            }
            foreach (var option in snap.endingChoice)
                if (option.interactable)
                    snap.availableWorldActions.Add(MakeAction(EndgameTrueEndingActions.EndingChoose, option.label,
                        "Select the displayed ending option", new Dictionary<string, object>
                        { { "optionIndex", option.index }, { "optionLabel", option.label } }));
        }

        private static void PublishNecklaceWindow(WorldSnapshotDto snap, UseNecklaceUI ui)
        {
            snap.sceneMode = "use_necklace";
            snap.endgameInputInstance = ui.GetInstanceID();
            var frame = EndgameFrame.Capture(snap.sessionId, snap.sequence, true);
            var camp = EndgameTrueEndingActions.ReadCamp(frame);
            snap.useNecklace = EndgameTrueEndingActions.ReadNecklaceUi(frame, camp,
                EndgameTrueEndingActions.ReadAltar(camp), ui, PartyInventory.InvenM,
                snap.inventory, EndgameTrueEndingActions.VisibleUi);
            PublishNecklaceActions(snap);
            if (snap.useNecklace != null && snap.useNecklace.canSubmit)
                foreach (var index in snap.useNecklace.eligibleInventorySlots)
                    BindEndgameItem(snap, index, PartyInventory.InvenM.InventoryItems[index]);
            if (EndgameTrueEndingActions.CanCancelNecklace(ui))
                snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Back", "Close the necklace window"));
            if (snap.availableWorldActions.Count == 0) snap.decisionReadiness = "TRANSITIONING";
        }

        internal static void BindEndgameItem(WorldSnapshotDto snap, int index, ItemBase item)
        {
            if (snap.endgameItemInstances == null) snap.endgameItemInstances = new Dictionary<int, int>();
            snap.endgameItemInstances[index] = CampAnvilActions.Identity(item);
        }

        internal static void PublishNecklaceActions(WorldSnapshotDto snap)
        {
            if (snap.useNecklace == null || !snap.useNecklace.canSubmit) return;
            foreach (int index in snap.useNecklace.eligibleInventorySlots)
            {
                var row = snap.inventory.Find(item => item.index == index && item.identified &&
                    EndgameTrueEndingActions.IsNecklace(item.key));
                if (row != null)
                    snap.availableWorldActions.Add(MakeAction(EndgameTrueEndingActions.NecklaceSubmit, "Offer " + row.name,
                        "Submit this necklace to activate the portal", new Dictionary<string, object>
                        { { "itemIndex", index }, { "itemKey", row.key } }));
            }
        }

        internal static WorldActionDto MakeNearbyInteractionAction(string name, WorldActionExecutor.NearbyInteractionRoute route)
        {
            if (route == WorldActionExecutor.NearbyInteractionRoute.KingBattle)
                return MakeAction("overworld_interact_nearby", "Speak to the Forgotten King",
                    "Open the native dialogue that leads to the Forgotten King battle.");
            if (route == WorldActionExecutor.NearbyInteractionRoute.NoTarget ||
                route == WorldActionExecutor.NearbyInteractionRoute.NotWalkable ||
                route == WorldActionExecutor.NearbyInteractionRoute.Endgame) return null;
            bool supported = route != WorldActionExecutor.NearbyInteractionRoute.Unsupported;
            return MakeAction("overworld_interact_nearby", "Interact Nearby: " + (name ?? "Object"),
                "Interact with adjacent EventObject currently in physical trigger range (Space/F equivalent)",
                enabled: supported, blockedReason: supported ? null : WorldActionExecutor.UnsupportedNearbyInteraction);
        }

        internal static void PublishMasterApproach(WorldSnapshotDto snap, Vector2 position, Vector2 target)
        {
            string direction = EndgameSanctuaryActions.KingApproachDirection(position, target);
            var walk = snap.availableWorldActions.Find(action => action.commandType == "overworld_move_direction" &&
                Equals(action.payload["direction"], direction));
            if (walk == null) return;
            var destination = EndgameTrueEndingActions.ProgramMasterField(snap.overworld.stageKey)
                ? "Program Master encounter" : "Master Map 3D entrance";
            walk.label = "Walk " + direction + " toward the " + destination;
            walk.description = "Enter the " + destination + " by walking into its trigger.";
        }

        private static void PublishKingApproach(WorldSnapshotDto snap)
        {
            var field = FieldSystem.instance;
            if (snap.overworld.stageKey != EndgameSanctuaryActions.StageKey || snap.runMeta == null ||
                field == null || field.Player == null || !WorldActionExecutor.CanPublishFieldDirectionalWalk()) return;
            Dialogue intro;
            var trigger = EndgameSanctuaryActions.ReadKingBattleTarget(field.NowMap, snap.runMeta.bossClear, out intro);
            if (trigger == null || EndgameSanctuaryActions.AtKingEvent(field.Playercontrol, trigger)) return;
            Vector2 position = field.Player.transform.position;
            string direction = EndgameSanctuaryActions.KingApproachDirection(position, trigger.bounds.ClosestPoint(position));
            var walk = snap.availableWorldActions.Find(action => action.commandType == "overworld_move_direction" &&
                Equals(action.payload["direction"], direction));
            if (walk != null)
            {
                walk.label = "Walk " + direction + " toward the Forgotten King";
                walk.description = "Walk into the native trigger to open the Forgotten King dialogue.";
            }
        }
    }
}
