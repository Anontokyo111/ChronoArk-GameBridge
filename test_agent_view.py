import copy
import json
import unittest

from agent_view import compact_view
from playagent_telemetry import audit_boundary


def move(x, y):
    return {
        "commandType": "overworld_move_tile",
        "label": f"Walk to ({x},{y}) NormalTile",
        "description": "Continuously walk via physics along revealed path to tile (movementMode=walk_path, dist=1)",
        "enabled": True,
        "payload": {"x": x, "y": y},
    }


class CompactViewTests(unittest.TestCase):
    def test_facility_and_other_annotated_moves_keep_their_exact_actions(self):
        regular = move(2, 3)
        legacy_fire = dict(move(3, 4), label="Walk to (3,4) Road toward Campfire / Camp Menu")
        vending = dict(move(4, 4), label="Walk to (4,4) toward Camp Vending",
                       description="Walk into native interaction range",
                       payload={"x": 4, "y": 4, "optionLabel": "Camp Vending"})
        special_label = dict(move(3, 5), label="Walk to (3,5) RelicDisplay")
        special_description = dict(move(4, 5), description=move(4, 5)["description"] + " Avoid the wall.")
        annotated = [legacy_fire, vending, special_label, special_description]

        view = compact_view({"sceneMode": "overworld", "availableWorldActions": [regular, *annotated]})
        self.assertEqual(view["actions"]["moves"]["coordinates"], [[2, 3]])
        self.assertEqual(view["actions"]["world"], annotated)

    def test_camp_panels_and_visible_facilities_keep_player_facing_details(self):
        facility = {"index": 0, "name": "Relic Display", "x": 8.4, "y": 1.6}
        panels = {
            "camp": {"canHeal": True, "canRecruit": True, "canAnvil": True},
            "campRecruit": {"characters": [{"name": "Joey", "passiveDescription": "Visible passive"}]},
            "campAnvil": {"materials": [{"name": "Relic", "description": "Visible effect"}]},
            "enforce": {"options": [{"name": "Upgrade", "description": "Visible upgrade"}]},
            "relicDisplay": {"slots": [{"index": 0, "name": "Relic"}]},
            "bloodyMist": {"advantage": "Visible benefit", "penalty": "Visible penalty"},
        }
        view = compact_view({"sceneMode": "camp", "fieldObjects": [facility], **panels})
        self.assertEqual(view["world"]["fieldObjects"], [facility])
        self.assertEqual(view["modal"], panels)

    def test_endgame_projection_whitelists_native_surfaces(self):
        option = {"index": 0, "label": "Choose this ending", "interactable": True}
        necklace = {"eligibleInventorySlots": [3], "canSubmit": True}
        result = {"endingType": "TrueEnd", "outcome": "victory", "canContinue": True}
        unknown = {"specialShopVisible": True, "entranceVisible": True, "visibleChests": 0}
        altar = {"necklaceAltarVisible": True, "masterPortalReady": False}
        chest = {"requiresKey": True, "canOpen": False}
        raw = {"sceneMode": "dialogue", "endingChoice": [option],
               "useNecklace": necklace, "runResult": result, "endingCredits": {"endingType": "Normal"},
               "overworld": {"endgameCamp": altar, "unknownSpace": unknown,
                             "visibleTiles": [{"x": 4, "y": 2, "open": True, "sanctuaryChest": chest}]}}
        self.assertEqual(audit_boundary("/world-snapshot", raw), [])
        polluted = copy.deepcopy(raw)
        for panel in (polluted["endingChoice"][0], polluted["useNecklace"], polluted["runResult"],
                      polluted["endingCredits"], polluted["overworld"]["endgameCamp"],
                      polluted["overworld"]["unknownSpace"],
                      polluted["overworld"]["visibleTiles"][0]["sanctuaryChest"]):
            panel["internalIdentity"] = "native"
        view = compact_view(polluted)
        self.assertEqual(view["modal"], {key: raw[key] for key in
                         ("endingChoice", "useNecklace", "runResult", "endingCredits")})
        self.assertEqual(view["map"]["endgameCamp"], altar)
        self.assertEqual(view["map"]["unknownSpace"], unknown)
        tiles = view["map"]["visibleTiles"]
        self.assertEqual(dict(zip(tiles["columns"], tiles["rows"][0]))["sanctuaryChest"], chest)
        self.assertEqual(audit_boundary("/world-snapshot", view), [])

    def test_mapping_scroll_displays_false_view_marker_without_chest_lock_or_actions(self):
        raw = {
            "sceneMode": "overworld",
            "overworld": {"visibleTiles": [], "mapPreviewMarkers": []},
            "availableWorldActions": [],
        }
        self.assertNotIn("mapPreviewMarkers", compact_view(raw)["map"])
        raw["overworld"]["mapPreviewMarkers"].append({
            "x": 3, "y": 4, "mapIcon": "treasure",
            "tileType": "Stage6ChestKey", "requiresKey": True, "hasInteractable": True,
        })
        view = compact_view(raw)
        self.assertEqual(view["map"]["mapPreviewMarkers"], {
            "columns": ["x", "y", "mapIcon"], "rows": [[3, 4, "treasure"]],
        })
        self.assertEqual(view["map"]["visibleTiles"]["rows"], [])
        self.assertEqual(view["actions"], {"world": [], "moves": None})
        self.assertNotIn("Stage6ChestKey", json.dumps(view))

    def test_midgame_battle_keeps_visible_categories_and_filters_native_metadata(self):
        raw = {"state": {"battleId": "encounter", "battleWave": 2, "allies": [{
            "id": "ally_1", "hp": 5, "healingGauge": 11, "buffs": [
                {"name": "Poison", "stacks": 2, "debuff": True, "category": "pain"},
                {"name": "Stun", "stacks": 1, "debuff": True, "category": "interference"},
            ],
        }]}}
        self.assertFalse(audit_boundary("/decision-snapshot", raw))
        polluted = copy.deepcopy(raw)
        buffs = polluted["state"]["allies"][0]["buffs"]
        buffs[0]["internalBuffTag"] = "native_key"
        buffs.append({"name": "Hidden in game", "hidden": True})
        view = compact_view(polluted)
        table = view["battle"]["allies"]
        actor = dict(zip(table["columns"], table["rows"][0]))
        self.assertEqual(actor["buffs"], raw["state"]["allies"][0]["buffs"])
        self.assertEqual(actor["healingGauge"], 11)
        self.assertEqual(view["battle"]["battleWave"], 2)
        self.assertEqual(view["receipt"]["expectedBattleId"], "encounter")
        self.assertFalse(audit_boundary("/decision-snapshot", view))

    def test_midgame_world_preserves_visible_mist_anvil_and_wilderness_actions(self):
        mist = {"phase": "offer", "targetLevel": 4, "levelText": "3 -> 4",
                "advantage": "Visible benefit", "penalty": "Visible penalty", "canApply": True}
        apply = {"commandType": "bloody_mist_apply", "enabled": True, "payload": {}}
        raw = {"sceneMode": "bloody_mist", "bloodyMist": mist, "availableWorldActions": [apply]}
        self.assertFalse(audit_boundary("/world-snapshot", raw))
        view = compact_view(dict(raw, bloodyMist=dict(mist, internalUnlockList=["private"])))
        self.assertEqual(view["modal"], {"bloodyMist": mist})
        self.assertEqual(view["actions"]["world"], [apply])
        self.assertFalse(audit_boundary("/world-snapshot", view))

        relic = {"index": 0, "name": "Visible Relic", "identified": True, "description": "Visible"}
        result = compact_view({"sceneMode": "camp_anvil", "campAnvil": {
            "materials": [relic], "eligibleInventoryInstances": {"1": 16}, "materialInstances": {"0": 9},
        }})
        self.assertEqual(result["modal"]["campAnvil"], {"materials": [relic]})
        world_action = {"commandType": "camp_red_wilderness_open", "enabled": True, "payload": {}}
        result = compact_view({"sceneMode": "overworld", "availableWorldActions": [world_action]})
        self.assertEqual(result["actions"]["world"], [world_action])
        self.assertFalse(audit_boundary("/world-snapshot", result))

    def test_pre_run_preserves_public_details_and_legacy_rows(self):
        visible = {"index": 0, "key": "Priest", "locked": False, "role": "Support",
                   "passiveName": "Foresight", "summary": "Visible character summary"}
        locked = {"index": 1, "name": "Locked", "locked": True}
        legacy = {"index": 2, "key": "MissChain", "selected": True, "locked": False}
        raw = {"sceneMode": "pre_run_char_select", "preRun": {"characters": [
            visible, dict(locked, passiveName="Hidden", role="Attack", summary="Hidden"), legacy]}}
        view = compact_view(raw)
        self.assertEqual(view["modal"]["preRun"]["characters"], [visible, locked, legacy])
        self.assertNotIn("preRun", view["world"])
        self.assertEqual(raw["preRun"]["characters"][1]["passiveName"], "Hidden")

    def test_starter_skill_selection_preserves_visible_options_and_confirm(self):
        picked = {"name": "Starting Skill", "selected": True, "description": "Rendered tooltip", "costText": "0"}
        other = {"name": "Alternate Skill", "selected": False}
        confirm = {"commandType": "skin_skill_confirm", "label": "Confirm", "enabled": True, "payload": {}}
        raw = {"sceneMode": "skin_skill_select", "availableWorldActions": [confirm],
               "starterSkills": {"characterName": "Lucy", "options": [picked, dict(other, internalKey="private")]}}
        view = compact_view(raw)
        self.assertEqual(view["modal"]["starterSkills"], {"characterName": "Lucy", "options": [picked, other]})
        self.assertEqual(view["actions"]["world"], [confirm])
        self.assertNotIn("starterSkills", view["world"])
        old = compact_view({"sceneMode": "skin_skill_select", "availableWorldActions": [confirm]})
        self.assertEqual(old["modal"], {})
        self.assertEqual(old["actions"]["world"], [confirm])

    def test_camp_items_keep_bound_slots(self):
        option = {"modalOptionId": "bread", "itemIndex": 1}
        panel = {"modalSessionId": "fire", "targets": [dict(option, stackCount=2)]}
        action = {"commandType": "camp_item_select", "enabled": True,
                  "payload": dict(option, modalSessionId="fire")}
        view = compact_view({"sceneMode": "modal_popup", "activeUiType": "UI_Camp",
                             "campItems": panel, "availableWorldActions": [action]})
        self.assertEqual(view["modal"]["campItems"], panel)
        self.assertEqual(view["actions"]["world"], [action])

    def test_midas_preserves_window_binding_and_full_action(self):
        target = {"modalOptionId": "row", "charIndex": 1, "equipSlot": 0}
        action = {"commandType": "midas_scroll_select", "enabled": True,
                  "payload": dict(target, modalSessionId="scroll")}
        modal = {"modalSessionId": "scroll", "sourceItemIndex": 4, "prompt": "点金",
                 "targets": [dict(target, name="装备", stackCount=1)]}
        raw = {"sceneMode": "modal_popup", "activeUiType": "UI_Midas", "midasScroll": modal,
               "availableWorldActions": [action], "stateHash": "binding"}
        view = compact_view(raw)
        self.assertEqual(view["modal"]["midasScroll"], modal)
        self.assertEqual(view["actions"]["world"], [action])
        self.assertEqual(view["receipt"]["expectedStateHash"], "binding")

    def test_identification_keeps_slot_and_artwork_without_revealing_an_unknown_item(self):
        raw = {
            "sceneMode": "identify_item", "sessionId": "save", "sequence": 9, "stateHash": "field9",
            "inventory": [{"index": 7, "itemType": "scroll", "key": None,
                           "name": "Unidentified Scroll", "identified": False, "description": None}],
            "itemIdentification": {"sourceItemIndex": 12, "prompt": "鉴定",
                                   "targets": [{"itemIndex": 7, "appearance": 1}]},
            "availableWorldActions": [{"commandType": "identify_item_select", "enabled": True,
                                       "payload": {"itemIndex": 7}}],
        }
        view = compact_view(raw)
        self.assertEqual(view["modal"]["itemIdentification"], raw["itemIdentification"])
        self.assertEqual(view["actions"]["world"], raw["availableWorldActions"])
        item = view["inventory"][0]
        self.assertIsNone(item["key"])
        self.assertFalse(item["identified"])

    def test_world_keeps_all_move_coordinates_tiles_and_exact_other_actions(self):
        tiles = [
            {"x": x, "y": 0, "tileType": "NormalTile", "distance": 1, "open": True, "reachable": True,
             "walkable": True, "cursed": x % 2 != 0, "isBossTile": False, "isTeleportTile": False,
             "hasInteractable": False, "interactableName": None, "interactableUsed": False,
             "guardedByMonster": False, "requiresKey": False}
            for x in range(-20, 21)
        ]
        tiles.append(dict(tiles[0], x=30, isBossTile=True, guardedByMonster=True, requiresKey=True))
        ordinary_moves = [move(tile["x"], tile["y"]) for tile in tiles[:-1]]
        boss_move = dict(move(30, 0), label="Walk into cleared boss tile (30,0)",
                         description="Walk to the native entrance inside the cleared boss tile")
        gated_move = dict(move(31, 0), enabled=False, blockedReason="NOT_READY")
        other_actions = [boss_move, gated_move, {
            "commandType": "overworld_teleport_tile", "payload": {"x": 10, "y": 0}, "enabled": True,
        }]
        raw = {"sceneMode": "overworld", "sessionId": "game-1", "sequence": 92, "stateHash": "world-hash",
               "overworld": {"visibleTiles": tiles, "playerX": 0, "playerY": 0, "movementLocked": False},
               "availableWorldActions": ordinary_moves + other_actions}
        view = compact_view(raw)
        grouped = view["actions"]["moves"]
        self.assertEqual(grouped["commandType"], "overworld_move_tile")
        self.assertEqual([dict(zip(grouped["payloadColumns"], coords)) for coords in grouped["coordinates"]],
                         [action["payload"] for action in ordinary_moves])
        self.assertEqual(view["actions"]["world"], other_actions)
        tile_table = view["map"]["visibleTiles"]
        self.assertEqual([dict(zip(tile_table["columns"], row)) for row in tile_table["rows"]], tiles)
        self.assertEqual(view["receipt"]["expectedSequence"], 92)
        self.assertEqual(view["receipt"]["expectedStateHash"], "world-hash")
        self.assertIsNone(view["receipt"]["expectedBattleId"])
        self.assertLess(len(json.dumps(view)), len(json.dumps(raw)) / 2)

    def test_world_preserves_unreadability_modal_payloads_and_safety(self):
        raw = {
            "sceneMode": "select_item", "activeUiType": "SelectItemUI", "decisionReadiness": "UNREADABLE",
            "unreadableDecisionReason": "DETAIL_MISSING", "nonCombatActionsSupported": True,
            "economy": {"gold": 0}, "party": [], "inventory": [],
            "writeProtection": {"drawWriteBlocked": True, "draw": {"purchaseCommandId": "draw-17"}},
            "selectItem": {"canCancel": False, "items": [
                {"index": 2, "name": "装备一", "description": " "},
                {"index": 3, "name": "装备二", "description": "原生文本"},
            ], "itemInstances": {"2": 12, "3": 13}},
            "selectSkill": {"optionsComplete": False, "rawOptionCount": 3, "unreadableOptionCount": 1},
            "availableWorldActions": [{"commandType": "world_select_item", "payload": {"optionIndex": 2},
                                      "enabled": False, "blockedReason": "DRAW_BLOCKED"}],
        }
        before = copy.deepcopy(raw)
        view = compact_view(raw)
        self.assertEqual(view["readiness"]["unreadableDecisionReason"], "DETAIL_MISSING")
        self.assertEqual(view["safety"], raw["writeProtection"])
        self.assertEqual(view["actions"]["world"], raw["availableWorldActions"])
        self.assertEqual(view["modal"]["selectSkill"], raw["selectSkill"])
        unknown, known = view["modal"]["selectItem"]["items"]
        self.assertIsNone(unknown["description"])
        self.assertEqual(unknown["descriptionStatus"], "UNKNOWN")
        self.assertEqual(known["description"], "原生文本")
        self.assertEqual(view["economy"], {"gold": 0})
        self.assertEqual(view["party"], [])
        self.assertEqual(view["inventory"], [])
        self.assertEqual(raw, before)
        view["safety"]["draw"]["purchaseCommandId"] = "modified"
        self.assertEqual(raw, before)

    def test_all_world_item_lists_distinguish_unknown_descriptions_from_identification(self):
        items = [
            {"index": 1, "key": "equip-1", "identified": True, "identificationStatus": "IDENTIFIED"},
            {"index": 2, "key": None, "identified": False, "identificationStatus": "UNIDENTIFIED", "description": " "},
            {"index": 3, "key": None, "identified": False, "identificationStatus": "IDENTIFICATION_READ_FAILED"},
            {"index": 4, "key": "equip-4", "identified": True, "description": "  原生文本\n"},
        ]
        raw = {
            "sceneMode": "store", "inventory": items, "activeItems": items, "relics": items,
            "party": [{"equips": items}], "activeReward": items, "activeStore": items,
            "rewardDetail": {"items": items}, "storeDetail": {"items": items}, "selectItem": {"items": items},
            "campAnvil": {"materials": items}, "activeEvent": {"eventInventory": items},
        }
        before = copy.deepcopy(raw)
        view = compact_view(raw)
        modal = view["modal"]
        lists = (
            view["inventory"], view["world"]["activeItems"], view["world"]["relics"], view["party"][0]["equips"],
            modal["activeReward"], modal["activeStore"], modal["rewardDetail"]["items"], modal["storeDetail"]["items"],
            modal["selectItem"]["items"], modal["campAnvil"]["materials"], modal["activeEvent"]["eventInventory"],
        )
        for actual in lists:
            self.assertEqual(actual[:3], [dict(item, description=None, descriptionStatus="UNKNOWN") for item in items[:3]])
            self.assertEqual(actual[3], items[3])
        self.assertEqual(raw, before)

    def test_battle_item_description_status_survives_display_deduplication(self):
        item = {"instanceId": 1, "itemIndex": 0, "identified": False, "description": None}
        view = compact_view({
            "state": {"battleItems": {"active": [item], "inventory": None}},
            "availableActions": {"battleItems": [dict(item, itemSource="active")]},
        })
        item = view["battle"]["battleItems"]["active"][0]
        self.assertIsNone(item["description"])
        self.assertEqual(item["descriptionStatus"], "UNKNOWN")
        self.assertFalse(item["identified"])
        self.assertIsNone(view["battle"]["battleItems"]["inventory"])
        action_table = view["actions"]["battleItems"]
        self.assertIn("descriptionStatus", action_table["displayFrom"]["fields"])

    def test_replayed_enemy_countdowns_hide_exact_and_sentinel_values(self):
        view = compact_view({"state": {"enemies": [
            {"id": "e", "queuedActions": [{"castSpeed": 102}, {"castSpeed": 900000}]},
        ]}})
        enemies = view["battle"]["enemies"]
        enemy = dict(zip(enemies["columns"], enemies["rows"][0]))
        self.assertEqual(enemy["queuedActions"], [{"castSpeed": 10, "castSpeedDisplay": "9+"}])
        self.assertEqual(enemy["nextCastSpeedDisplay"], "9+")

    def test_hand_card_target_fields_depend_on_action_table(self):
        actions = compact_view({
            "state": {"inBattle": True, "battleId": "B"},
            "availableActions": {
                "cards": [{"cardInstanceId": 2, "name": "Lucy Accelerate", "targetMode": "single_hand_card"}],
                "battleItems": [{"itemIndex": 7, "targetMode": "single_hand_card"}],
            },
        })["actions"]
        self.assertEqual(actions["targetModePayloadFields"],
                         {"single_char": "targetActorId", "single_hand_card": "cardInstanceId"})
        self.assertEqual(actions["cards"]["targetModePayloadFields"]["single_hand_card"], "targetCardInstanceId")
        self.assertEqual(actions["battleItems"]["targetModePayloadFields"]["single_hand_card"], "cardInstanceId")
        self.assertEqual(actions["targetModePayloadFieldOverridesByCommand"], {
            "play_card": {"single_hand_card": "targetCardInstanceId"},
            "use_battle_item": {"single_hand_card": "cardInstanceId"},
        })

    def test_single_hand_card_target_for_each_command_alone(self):
        for group, command, field in (
            ("cards", "play_card", "targetCardInstanceId"),
            ("battleItems", "use_battle_item", "cardInstanceId"),
        ):
            with self.subTest(group=group):
                actions = compact_view({
                    "state": {"inBattle": True, "battleId": "B"},
                    "availableActions": {group: [{"targetMode": "single_hand_card"}]},
                })["actions"]
                expected = {"single_hand_card": field}
                self.assertEqual(actions[group]["targetModePayloadFields"], expected)
                self.assertEqual(actions["targetModePayloadFieldOverridesByCommand"], {command: expected})

    def test_battle_keeps_public_data_targets_feasibility_and_modal_binding(self):
        raw = {
            "state": {
                "battleId": "battle-123", "stateHash": "battle-hash", "sequence": 12, "inBattle": True,
                "allies": [{"id": "a", "hp": 2, "healingGauge": 8, "cantHeal": False}],
                "enemies": [
                    {"id": "e", "queuedActions": [{"castSpeed": 4, "publicStatus": "原文"}, {"castSpeed": 0}]},
                    {"id": "e2", "queuedActions": [{"castSpeed": None}, {"castSpeed": 2}]},
                    {"id": "e3", "queuedActions": None},
                ],
                "hand": [{"instanceId": 43, "name": "技能：針", "previewDamage": 12, "keywords": ["swift"]}],
            },
            "actionReadiness": {"ready": False, "modalState": "OPEN", "reason": "MODAL_SKILL_SELECT_OPEN"},
            "availableActions": {
                "canEndTurn": False, "canWait": False,
                "cards": [{"cardInstanceId": 43, "name": "技能：針", "valid": True, "feasible": False,
                           "blockedReason": "MODAL_SKILL_SELECT_OPEN", "targetMode": "single_char",
                           "validTargetIds": ["e3", "e"]}],
                "battleItems": [{"itemSource": "inventory", "itemIndex": 7, "targetMode": "single_hand_card",
                                 "candidateCardInstanceIds": [43], "description": "原文", "feasible": False}],
                "modalActions": [{"optionId": "opt", "optionIndex": 3, "interactable": True}],
            },
            "modalSelection": {"modalSessionId": "modal-7", "modalRevision": 19, "canCancel": True,
                               "optionsComplete": False, "rawOptionCount": 4, "unreadableOptionCount": 1},
        }
        view = compact_view(raw)
        self.assertEqual(set(view), set(compact_view({"sceneMode": "title"})))
        self.assertEqual(view["receipt"]["expectedBattleId"], "battle-123")
        self.assertEqual(view["receipt"]["expectedStateHash"], "battle-hash")
        self.assertEqual(view["readiness"], raw["actionReadiness"])
        allies = view["battle"]["allies"]
        self.assertEqual(dict(zip(allies["columns"], allies["rows"][0]))["healingGauge"], 8)
        enemies = view["battle"]["enemies"]
        first, second, third = [dict(zip(enemies["columns"], row)) for row in enemies["rows"]]
        self.assertEqual(first["nextCastSpeed"], 0)
        self.assertEqual(first["queuedActions"], [{"castSpeed": 4, "publicStatus": "原文"}, {"castSpeed": 0}])
        self.assertIsNone(second["nextCastSpeed"])
        self.assertIsNone(third["queuedActions"])
        hand = view["battle"]["hand"]
        self.assertEqual([dict(zip(hand["columns"], row)) for row in hand["rows"]], raw["state"]["hand"])
        cards = view["actions"]["cards"]
        card = dict(zip(cards["columns"], cards["rows"][0]))
        self.assertEqual(cards["displayFrom"], {
            "path": "battle.hand", "rowId": "cardInstanceId", "sourceId": "instanceId", "fields": ["name"],
        })
        self.assertEqual(card["validTargetIds"], ["e3", "e"])
        self.assertFalse(card["feasible"])
        self.assertEqual({key: card[key] for key in cards["payloadColumns"]}, {"cardInstanceId": 43})
        target_fields = view["actions"]["targetModePayloadFields"]
        self.assertEqual(target_fields[card["targetMode"]], "targetActorId")
        items = view["actions"]["battleItems"]
        item = dict(zip(items["columns"], items["rows"][0]))
        self.assertEqual({key: item[key] for key in items["payloadColumns"]}, {"itemSource": "inventory", "itemIndex": 7})
        self.assertEqual(target_fields[item["targetMode"]], "cardInstanceId")
        self.assertEqual(item["description"], "原文")
        self.assertEqual(view["modal"], raw["modalSelection"])
        self.assertNotIn("modalActions", view["actions"])
        self.assertNotIn("modalCancel", view["actions"])
        raw["modalSelection"]["optionsComplete"] = True
        self.assertNotIn("modalCancel", compact_view(raw)["actions"])
        raw["modalSelection"]["unreadableOptionCount"] = 0
        view = compact_view(raw)
        self.assertEqual(view["actions"]["modalActions"][0]["payload"], {
            "modalSessionId": "modal-7", "modalRevision": 19, "modalOptionId": "opt", "modalOptionIndex": 3,
        })
        self.assertEqual(view["actions"]["modalCancel"]["payload"], {
            "modalSessionId": "modal-7", "modalRevision": 19, "modalCancel": True,
        })
        self.assertNotIn("end_turn", view["actions"])


    def test_unreadable_world_skills_exclude_partial_choices_and_cancel_but_keep_bound_draw(self):
        select = dict(commandType="world_select_skill", enabled=True, payload={"optionIndex": 0})
        cancel = dict(commandType="world_cancel_ui", enabled=True, payload={})
        raw = dict(sceneMode="select_skill", decisionReadiness="UNREADABLE_DECISION",
                   selectSkill=dict(optionsComplete=False, canCancel=True, unreadableOptionCount=1),
                   availableWorldActions=[select, cancel])
        self.assertEqual(compact_view(raw)["actions"]["world"], [])
        draw = dict(select, payload=dict(drawOperationId="op", drawCandidateSetId="set",
                                         drawCandidateId="candidate", drawVersion="version"))
        raw["availableWorldActions"].append(draw)
        self.assertEqual(compact_view(raw)["actions"]["world"], [])
        raw["writeProtection"] = {"drawWriteBlocked": True}
        self.assertEqual(compact_view(raw)["actions"]["world"], [draw])
        raw.update(writeProtection=None, availableWorldActions=[select, cancel],
                   selectSkill=dict(optionsComplete=True, canCancel=True))
        self.assertEqual(compact_view(raw)["actions"]["world"], [])
        raw["decisionReadiness"] = "READY"
        self.assertEqual(compact_view(raw)["actions"]["world"], [select, cancel])

    def test_swap_family_uses_hand_display_and_instance_payload(self):
        hand = [
            {"instanceId": 10, "name": "普通牌", "owner": "甲", "handIndex": 0},
            {"instanceId": 20, "name": "眩晕角色的牌", "owner": "乙", "handIndex": 1},
            {"instanceId": 30, "name": "不可交换的牌", "owner": "甲", "handIndex": 2},
        ]
        candidates = [
            {"cardInstanceId": 10, "enabled": True, "blockedReason": None, "discardOnly": False},
            {"cardInstanceId": 20, "enabled": True, "blockedReason": None, "discardOnly": True},
            {"cardInstanceId": 30, "enabled": False, "blockedReason": "CARD_CANNOT_BE_EXCHANGED", "discardOnly": None},
        ]
        raw = {
            "state": {"hand": hand, "swapCandidates": [dict(candidates[0], name=hand[0]["name"]), *candidates[1:]]},
            "availableActions": {"ready": True},
        }
        view = compact_view(raw)
        swaps = view["actions"]["swaps"]
        self.assertEqual(swaps["commandType"], "exchange_card")
        self.assertEqual(swaps["payloadColumns"], ["cardInstanceId"])
        self.assertEqual(swaps["displayFrom"], {
            "path": "battle.hand", "rowId": "cardInstanceId", "sourceId": "instanceId",
            "fields": ["handIndex", "name", "owner"],
        })
        self.assertEqual(swaps["columns"], ["cardInstanceId", "enabled", "blockedReason", "discardOnly"])
        self.assertEqual([dict(zip(swaps["columns"], row)) for row in swaps["rows"]], candidates)
        self.assertNotIn("swapCandidates", view["battle"])
        self.assertEqual(view["battle"]["hand"]["rows"][1][0], 20)
        self.assertIn("swapCandidates", raw["state"])

    def test_swap_family_preserves_legacy_snapshots(self):
        old = {"state": {"hand": [{"instanceId": 43}]}, "availableActions": {"cards": [], "canWait": True}}
        view = compact_view(old)
        self.assertNotIn("swaps", view["actions"])
        self.assertEqual(view["actions"]["cards"]["commandType"], "play_card")
        self.assertEqual(view["actions"]["wait_turn"], {"commandType": "wait_turn", "payload": {}})


class SettlementViewTests(unittest.TestCase):
    def test_outside_terminal_keeps_outside_precondition(self):
        terminal = {"sourceBattleId": "finished", "outcome": "DEFEAT_GAME_OVER"}
        view = compact_view({"state": {"status": "outside", "battleId": None, "battleTerminal": terminal}})
        self.assertEqual(view["battle"]["battleTerminal"], terminal)
        self.assertIsNone(view["receipt"]["expectedBattleId"])

    def test_passive_unlock_preserves_rendered_text_and_dismissal(self):
        visible = {"characterText": "Passive unlocked for Hein", "passiveName": "Rage",
                   "description": "Visible passive description"}
        dismiss = {"commandType": "world_cancel_ui", "enabled": True, "payload": {}}
        view = compact_view({"sceneMode": "modal_popup", "activeUiType": "PassiveUnlock",
                             "nonCombatActionsSupported": True, "passiveUnlock": visible,
                             "stateHash": "popup-hash", "availableWorldActions": [dismiss]})
        self.assertEqual(view["readiness"]["activeUiType"], "PassiveUnlock")
        self.assertEqual(view["modal"], {"passiveUnlock": visible})
        self.assertEqual(view["receipt"]["expectedStateHash"], "popup-hash")
        self.assertEqual(view["actions"]["world"], [dismiss])

    def test_gift_window_shows_only_rendered_entries_and_confirmation(self):
        modal = {"modalSessionId": "gift-1", "mode": "list", "canConfirm": True, "prompt": "Confirm",
                 "rewardDestination": "profile_friendship",
                 "entries": [{"index": 0, "displayName": "Flower", "icon": 1}]}
        action = {"commandType": "gift_item_confirm", "payload": {"modalSessionId": "gift-1"}}
        raw_modal = dict(modal, DataList=["private"], entries=[dict(modal["entries"][0], Data="private")])
        view = compact_view({"sceneMode": "gift_item", "giftItemWindow": raw_modal,
                             "availableWorldActions": [action, {"commandType": "world_cancel_ui"}]})
        self.assertEqual(view["modal"], {"giftItemWindow": modal})
        self.assertEqual(view["actions"]["world"], [action])
        self.assertNotIn("giftItemWindow", view["world"])

if __name__ == "__main__":
    unittest.main()
