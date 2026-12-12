using System;
using System.Collections.Generic;
using GameDataEditor;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        private static void PopulateFieldObjectActions(WorldSnapshotDto snap, bool prepared, ArkCode ark)
        {
            if (snap.fieldObjects == null) return;
            for (int i = 0; i < snap.fieldObjects.Count; i++)
            {
                var fo = snap.fieldObjects[i];
                if (fo.used) continue;
                string label = "Interact " + (fo.name ?? fo.gameObjectName);
                string description = "Walk to and interact with this object";
                switch (fo.arkPassage)
                {
                    case ArkPassage.BedroomExit:
                        label = "Exit Lucy's Bedroom";
                        description = "Go outside to the Ark with the current party";
                        break;
                    case ArkPassage.HallEntrance:
                        if (!prepared) continue;
                        label = "Enter Departure Hall";
                        description = "Cross the outdoor gate with the confirmed party to reach the expedition portal";
                        break;
                    case ArkPassage.ExpeditionPortal:
                        if (!prepared) continue;
                        label = "Depart for Stage 1-1";
                        description = "Activate the expedition portal with the confirmed party";
                        break;
                }
                string blocked = fo.arkPassage == ArkPassage.None ? null
                    : WorldActionExecutor.ArkPassageBlockReason(snap, ark, fo.nativeTarget, fo.arkPassage);
                snap.availableWorldActions.Add(MakeFieldObjectAction(fo.index, label, description, blocked));
            }
        }

        internal static WorldActionDto MakeFieldObjectAction(int index, string label, string description, string blocked)
        {
            return MakeAction("field_interact_object", label, description,
                new Dictionary<string, object> { { "optionIndex", index } }, blocked == null, blocked);
        }

        private static List<FieldObjectDto> ReadFieldObjects(ArkCode ark)
        {
            var list = new List<FieldObjectDto>();
            try
            {
                EventObject[] objs = UnityEngine.Object.FindObjectsOfType<EventObject>();
                if (objs == null) return list;
                for (int i = 0; i < objs.Length; i++)
                {
                    EventObject ev = objs[i];
                    if (ev == null || !ev.gameObject.activeInHierarchy || ev.BUseless) continue;
                    var passage = WorldActionExecutor.IdentifyArkPassage(ark, ev);
                    if (passage != ArkPassage.None && !WorldActionExecutor.ArkPassageVisible(ev)) continue;
                    string label = (ev.ObjectData != null && !string.IsNullOrEmpty(ev.ObjectData.Name))
                        ? Clean(ev.ObjectData.Name)
                        : ev.gameObject.name;
                    Vector3 pos = ev.transform.position;
                    list.Add(new FieldObjectDto
                    {
                        index = list.Count,
                        arkPassage = passage,
                        nativeTarget = ev,
                        name = label,
                        gameObjectName = ev.gameObject.name,
                        x = pos.x,
                        y = pos.y,
                        used = ev.BUseless
                    });
                }
            }
            catch (Exception) { }
            return list;
        }

        internal static void PopulateOverworldTileActions(WorldSnapshotDto snap)
        {
            for (int i = 0; i < snap.overworld.visibleTiles.Count; i++)
            {
                var t = snap.overworld.visibleTiles[i];
                bool isCurrent = snap.overworld.playerX.HasValue && snap.overworld.playerY.HasValue
                    && t.x == snap.overworld.playerX.Value && t.y == snap.overworld.playerY.Value;

                if (t.isTeleportTile && !isCurrent)
                {
                    snap.availableWorldActions.Add(MakeAction(
                        "overworld_teleport_tile",
                        "Fast-Travel (" + t.x + "," + t.y + ") TeleportTile",
                        "Native minimap fast-travel to revealed TeleportTile (movementMode=fast_travel_node)",
                        new Dictionary<string, object> { { "x", t.x }, { "y", t.y } }));
                }
                if (!t.reachable) continue;

                if (EndgameSanctuaryActions.IsKingEntranceTile(snap.overworld.stageKey, t.isBossTile, t.tileType) &&
                    (snap.runMeta == null || !snap.runMeta.bossClear))
                {
                    if (t.endgameInteractable)
                        snap.availableWorldActions.Add(MakeAction("overworld_interact_tile",
                            "Walk & Enter the King Room (" + t.x + "," + t.y + ")",
                            "Walk to the native entrance and enter the King Room.",
                            new Dictionary<string, object> { { "x", t.x }, { "y", t.y } }));
                    continue;
                }

                // A defeated boss tile is entered by walking, even when the player is already
                // reported on its edge or the separate NextStage command is still unavailable.
                if (t.isBossTile && snap.runMeta != null && snap.runMeta.bossClear)
                {
                    if (t.walkable)
                    {
                        snap.availableWorldActions.Add(MakeAction(
                            "overworld_move_tile",
                            "Walk into cleared boss tile (" + t.x + "," + t.y + ")",
                            "Walk to the native entrance inside the cleared boss tile",
                            new Dictionary<string, object> { { "x", t.x }, { "y", t.y } }));
                    }
                    continue;
                }

                if (t.sanctuaryChest != null && !t.endgameInteractable)
                {
                    if (t.walkable && !isCurrent)
                        snap.availableWorldActions.Add(MakeAction("overworld_move_tile",
                            "Walk to (" + t.x + "," + t.y + ") " + t.tileType,
                            "Walk to the revealed tile", new Dictionary<string, object> { { "x", t.x }, { "y", t.y } }));
                    continue;
                }

                if (!IsWalkOnlyTile(t.tileType) && t.hasInteractable && !t.interactableUsed)
                {
                    bool needsKey = t.requiresKey && !t.guardedByMonster &&
                        !snap.inventory.Exists(item => item.key == GDEItemKeys.Item_Misc_Item_Key && item.stackCount > 0);
                    snap.availableWorldActions.Add(MakeAction(
                        "overworld_interact_tile",
                        "Walk & Interact (" + t.x + "," + t.y + ") " + (t.interactableName ?? t.tileType),
                        "Continuously walk along revealed path and interact using native priority (movementMode=walk_and_interact)",
                        new Dictionary<string, object> { { "x", t.x }, { "y", t.y } },
                        !needsKey, needsKey ? "TILE_KEY_REQUIRED" : null));
                }
                else if (t.isBossTile)
                {
                    snap.availableWorldActions.Add(MakeAction(
                        "overworld_interact_tile",
                        "Walk & Enter Boss (" + t.x + "," + t.y + ")",
                        "Continuously walk along revealed path and trigger stage boss encounter (movementMode=walk_and_interact)",
                        new Dictionary<string, object> { { "x", t.x }, { "y", t.y } }));
                }
                else if (t.walkable && !isCurrent)
                {
                    snap.availableWorldActions.Add(MakeAction(
                        "overworld_move_tile",
                        "Walk to (" + t.x + "," + t.y + ") " + t.tileType,
                        "Continuously walk via physics along revealed path to tile (movementMode=walk_path, dist=" + t.distance + ")",
                        new Dictionary<string, object> { { "x", t.x }, { "y", t.y } }));
                }
            }
        }

        private static WorldActionExecutor.OverworldReadiness ReadOverworldReadiness(OverworldMapDto map)
        {
            var readiness = WorldActionExecutor.EvaluateOverworldReadiness(map.fullMapOpen
                ? WorldActionExecutor.OverworldInputMode.FullMap : WorldActionExecutor.OverworldInputMode.Field);
            map.gates = readiness.Gates;
            map.failedGates = readiness.FailedGates;
            if (map.failedGates.Contains("hex_position_bound")) map.mapReady = false;
            return readiness;
        }

        internal static bool IsCrimsonWalkField(OverworldMapDto map)
        {
            // The village has a live player controller but no minimap terrain at spawn.
            return map.stageKey == GameDataEditor.GDEItemKeys.Stage_Stage_Crimson &&
                map.mapReady && !map.fullMapOpen && !map.movementLocked;
        }

        internal static void PublishDirectionalWalk(WorldSnapshotDto snap, bool masterWalkable)
        {
            bool canWalk = masterWalkable ? snap.overworld.mapReady :
                (CampActions.IsCampField(snap) || IsCrimsonWalkField(snap.overworld)) ?
                    WorldActionExecutor.CanPublishFieldDirectionalWalk() :
                snap.overworld.visibleTiles.Count > 0;
            if (!canWalk) return;
            string[] dirs = new[] { "W", "A", "S", "D" };
            for (int d = 0; d < dirs.Length; d++)
            {
                snap.availableWorldActions.Add(MakeAction(
                    "overworld_move_direction",
                    "Walk " + dirs[d],
                    "Physics-driven directional walk (WASD equivalent, movementMode=directional_walk)",
                    new Dictionary<string, object> { { "direction", dirs[d] }, { "durationMs", 350 } }));
            }
        }

        internal static void PopulateOverworldActions(WorldSnapshotDto snap, WorldActionExecutor.OverworldReadiness readiness, bool masterWalkable = false)
        {
            if (snap.overworld == null) return;
            if (!readiness.Ready || (snap.overworld.fullMapOpen && !snap.overworld.mapReady))
            {
                snap.decisionReadiness = "TRANSITIONING";
                return;
            }
            if (snap.overworld.fullMapOpen)
            {
                snap.availableWorldActions.Add(MakeAction("overworld_close_map", "Close Full Map", "Return to the field"));
                foreach (var tile in snap.overworld.visibleTiles)
                {
                    var destination = tile.fastTravelDestination;
                    if (destination == null || (snap.overworld.playerX == destination.x && snap.overworld.playerY == destination.y)) continue;
                    snap.availableWorldActions.Add(MakeAction("overworld_map_fast_travel",
                        "Fast travel via (" + tile.x + "," + tile.y + ") " + tile.mapIcon,
                        "Native map marker lands at (" + destination.x + "," + destination.y + ")",
                        new Dictionary<string, object> { { "x", tile.x }, { "y", tile.y } }));
                }
                return;
            }
            if (WorldActionExecutor.GetFullMap(StageSystem.instance) != null && !snap.overworld.movementLocked)
                snap.availableWorldActions.Add(MakeAction("overworld_open_map", "Open Full Map", "Read the map's native fast-travel options"));
            WorldActionExecutor.PublishEndgameFieldActions(snap);
            CampActions.PublishFieldActions(snap);
            if (WorldActionExecutor.ReadClearedBossDoor(snap) != null)
                snap.availableWorldActions.Add(MakeAction("overworld_open_boss_door", "Open the Cleared Boss Door",
                    "Interact with the unlocked native exit door"));
            if (snap.overworld.canNextStage)
            {
                snap.availableWorldActions.Add(MakeAction("overworld_next_stage", "Proceed to Next Stage", "Advance to the next stage/camp"));
            }
            if (snap.overworld.canOpenCharStat)
            {
                snap.availableWorldActions.Add(MakeAction("open_char_stat", "Open Character Sheet", "Open CharStatV4 to level up or upgrade AP/Draw"));
            }
            if (snap.overworld.nearbyInteractable != null && snap.overworld.nearbyInteractable.usable)
            {
                var nearbyField = FieldSystem.instance;
                EventObject target;
                ArkCode ark;
                ArkPassage passage;
                var route = WorldActionExecutor.ReadNearbyInteractionRoute(snap, nearbyField != null ? nearbyField.Playercontrol : null,
                    out target, out ark, out passage);
                var action = MakeNearbyInteractionAction(snap.overworld.nearbyInteractable.name, route);
                if (action != null) snap.availableWorldActions.Add(action);
            }
            // Explicit directional walking actions (true WASD-equivalent physics movement, never teleports)
            PublishDirectionalWalk(snap, masterWalkable);
            PublishKingApproach(snap);
            PopulateOverworldTileActions(snap);
            CampActions.PublishFacilityApproaches(snap);

            // Usable or equipable inventory items
            TempSaveData save = PlayData.TSavedata;
            FieldSystem field = FieldSystem.instance;
            bool canUseInventory = WorldActionExecutor.CanStartMapInventoryUse(field);
            for (int i = 0; i < snap.inventory.Count; i++)
            {
                var item = snap.inventory[i];
                ItemBase nativeItem = save != null && save.Inventory != null && item.index >= 0 && item.index < save.Inventory.Count
                    ? save.Inventory[item.index] : null;
                bool requiresTarget;
                bool allowsIncapacitated;
                if (item.identified && EndgameSanctuaryActions.IsScroll(item.key))
                {
                    WorldActionExecutor.PublishEndgameScroll(snap, item);
                    continue;
                }
                item.usable = WorldActionExecutor.CanUseMapInventoryItem(nativeItem, out requiresTarget, out allowsIncapacitated) &&
                    canUseInventory && WorldActionExecutor.MapInventoryControl(save.Inventory, item.index, nativeItem) != null;
                if (item.usable)
                {
                    string label = "Use " + (item.name ?? ("Item " + item.index));
                    if (!requiresTarget)
                    {
                        snap.availableWorldActions.Add(MakeAction("use_inventory_item", label, "Use item from inventory",
                            new Dictionary<string, object> { { "itemIndex", item.index } }));
                    }
                    else if (save.Party != null)
                    {
                        foreach (PartyMemberDto member in snap.party)
                        {
                            if (member.index < 0 || member.index >= save.Party.Count) continue;
                            Character target = save.Party[member.index];
                            if (!WorldActionExecutor.CanUseMapInventoryItemOn(nativeItem, target, allowsIncapacitated)
                                || WorldActionExecutor.FindMapItemTarget(field, target) == null)
                                continue;
                            snap.availableWorldActions.Add(MakeAction("use_inventory_item", label + " on " + member.name,
                                "Use inventory item on this party member",
                                new Dictionary<string, object> { { "itemIndex", item.index }, { "charIndex", member.index } }));
                        }
                    }
                }
                if (item.equipable && item.equipLocked == false)
                {
                    foreach (var member in snap.party)
                    {
                        if (!WorldActionExecutor.CanPreviewNativeEquipment(member.index, nativeItem)) continue;
                        for (int slot = 0; slot < member.equipSlotCount; slot++)
                        {
                            var previous = member.equips.Find(e => e.index == slot);
                            if (previous != null && previous.equipLocked != false) continue;
                            string detail = previous == null ? "Empty equipment slot" : "Replace " + previous.name;
                            snap.availableWorldActions.Add(MakeAction("equip_inventory_item",
                                "Equip " + item.name + " on " + member.name, detail,
                                new Dictionary<string, object> { { "itemIndex", item.index },
                                    { "charIndex", member.index }, { "equipSlot", slot } }));
                        }
                    }
                }
            }
        }
    }
}
