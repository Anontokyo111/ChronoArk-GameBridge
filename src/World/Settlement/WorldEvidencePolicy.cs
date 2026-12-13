using System;
using System.Collections.Generic;

namespace ChronoArkGameBridge
{
    // Protocol v1 direct world receipts only. Other domains (draw, boss handoffs,
    // partial rewards) have their own evidence and lifecycle rules.
    internal static class WorldEvidencePolicy
    {
        private static readonly Dictionary<string, string[]> Direct =
            new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "pre_run_set_difficulty", new[] { "PRE_RUN_DIFFICULTY_CHANGED", "ALREADY_SATISFIED" } },
            { "camp_item_select", new[] { "CAMP_ITEM_CONSUMED" } },
            { "discard_inventory_item", new[] { "INVENTORY_ITEM_DISCARDED" } },
            { "reward_claim_item", new[] { "REWARD_ITEM_CLAIMED", "ANVIL_RELIC_DELIVERED" } },
            { "event_take_item", new[] { "EVENT_ITEM_TAKEN" } },
            { "field_interact_object", new[] { "HUB_OBJECT_INTERACTED", "ARK_STAGE_1_1_ENTERED", "ARK_BEDROOM_EXIT_SETTLED", "ARK_DEPARTURE_HALL_ENTERED" } },
            { "overworld_teleport_tile", new[] { "TELEPORT_TILE_ARRIVED", "TELEPORT_TILE_BATTLE_STARTED", "TELEPORT_TILE_INTERACTION_OPENED" } },
            { "overworld_map_fast_travel", new[] { "MAP_FAST_TRAVEL_ARRIVED", "MAP_FAST_TRAVEL_BATTLE_STARTED", "MAP_FAST_TRAVEL_INTERACTION_OPENED" } }
        };

        internal static bool Accepts(string command, bool observed, string evidence, string phase)
        {
            if (string.IsNullOrWhiteSpace(command) || !observed || string.IsNullOrWhiteSpace(evidence) || string.IsNullOrWhiteSpace(phase)) return false;
            string[] allowed;
            if (!Direct.TryGetValue(command, out allowed)) return true;
            return phase == evidence && Array.IndexOf(allowed, evidence) >= 0;
        }

        internal static IEnumerable<string> Pairs()
        {
            foreach (var item in Direct)
                foreach (var evidence in item.Value) yield return item.Key + "\t" + evidence;
        }
    }
}
