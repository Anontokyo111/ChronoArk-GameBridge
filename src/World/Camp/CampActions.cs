using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using GameDataEditor;
using Button = UnityEngine.UI.Button;

namespace ChronoArkGameBridge
{
    internal static class CampActions
    {
        internal static bool IsCampStage(string stageKey)
        {
            // The native field flow uses these four keys. GDEStageData.Camp controls map generation.
            return stageKey == GDEItemKeys.Stage_Stage_Camp || stageKey == GDEItemKeys.Stage_Stage2_Camp ||
                stageKey == GDEItemKeys.Stage_Stage3_Camp || stageKey == GDEItemKeys.Stage_Stage4_Camp;
        }

        internal static bool IsCampField(WorldSnapshotDto snapshot)
        {
            return snapshot != null && snapshot.sceneMode == "overworld" && snapshot.overworld != null &&
                IsCampStage(snapshot.overworld.stageKey);
        }

        internal static bool IsCampLeaveScene(WorldSnapshotDto latest, string stageKey, bool recruitPending)
        {
            return latest.overworld != null && latest.overworld.stageKey == stageKey &&
                (latest.sceneMode == "overworld" ||
                    (recruitPending && WorldStateReader.IsPopupSnapshot(latest, typeof(PassiveUnlock).Name)));
        }

        private static EventObject ReadCampInteraction(WorldSnapshotDto snapshot)
        {
            if (!IsCampField(snapshot)) return null;
            FieldSystem field = FieldSystem.instance;
            PlayerController player = field != null ? field.Playercontrol : null;
            if (player == null || !player.isActiveAndEnabled || player.DonUpdate ||
                !PlayerController.ObjectSelected || player.Coll == null || !player.Coll.CompareTag("EventObject"))
                return null;

            // TouchEvent is dispatched directly by PlayerController.OnTriggerStay2D. The bridge
            // should let physics deliver that event once, rather than dispatch it a second time.
            EventObject target = player.Coll.GetComponent<EventObject>();
            return target != null && target.isActiveAndEnabled && !target.BUseless &&
                !target.Stop && !target.Monster && !target.Lock && player.Coll.GetComponent<TouchEvent>() == null
                ? target : null;
        }

        internal static EventObject ReadCampEntrance(WorldSnapshotDto snapshot, out Camp camp)
        {
            camp = null;
            EventObject entrance = ReadCampInteraction(snapshot);
            if (entrance == null) return null;
            Camp owner = entrance.GetComponent<Camp>();
            if (owner == null || !owner.isActiveAndEnabled || owner.Save == null ||
                owner.EnableCamp || WorldStateReader.IsCampUiVisible(owner.UIObject))
                return null;
            camp = owner;
            return entrance;
        }

        internal static EventObject ReadRelicDisplayStand(WorldSnapshotDto snapshot)
        {
            EventObject stand = ReadCampInteraction(snapshot);
            return IsRelicDisplayStand(stand) ? stand : null;
        }

        private static bool IsRelicDisplayStand(EventObject stand)
        {
            return stand != null && (stand.name == "ArkPassive" || stand.name == "ArkPassive(Clone)");
        }

        internal static EventObject ReadCampExit(WorldSnapshotDto snapshot)
        {
            EventObject exit = ReadCampInteraction(snapshot);
            if (exit == null) return null;
            var events = ReadCampEvent(exit);
            if (events == null) return null;
            for (int index = 0; index < events.GetPersistentEventCount(); index++)
            {
                Camp camp = events.GetPersistentTarget(index) as Camp;
                string method = events.GetPersistentMethodName(index);
                if (camp != null && camp.Save != null && camp.CampEnd && !camp.EnableCamp && QueuedRecruitJoined(camp) &&
                    (method == "NextMap" || method == "NextMap_Master" && !EndgameTrueEndingActions.PortalTarget(camp, exit)))
                    return exit;
            }
            return null;
        }

        private static bool QueuedRecruitJoined(Camp camp)
        {
            TempSaveData run = PlayData.TSavedata;
            if (!CampPartyReady(run)) return false;
            if (camp.NewParty == null) return true;
            return camp.PartyAdded &&
                run.Party.Count(member => member != null && member.KeyData == camp.NewParty.Key) == 1;
        }

        internal static void PublishFieldActions(WorldSnapshotDto snapshot)
        {
            Camp camp;
            if (ReadCampEntrance(snapshot, out camp) != null)
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(
                    "camp_open", "Open Camp Menu", "Interact with the camp entrance in the native interaction range"));
            if (ReadRelicDisplayStand(snapshot) != null)
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(
                    "relic_display_open", "Open Relic Display", "Interact with the nearby relic display"));
            if (ReadCampExit(snapshot) != null)
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(
                    "camp_next_stage", "Proceed to Next Stage", "Leave camp and enter next stage"));
            RedWall wall;
            if (ReadRedWildernessWall(snapshot, out wall) != null)
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(
                    "camp_red_wilderness_open", "Open Red Wilderness Passage", "Use the item at the nearby wall"));
            CampAnvil vending;
            if (ReadCampVending(snapshot, out vending) != null)
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(
                    "camp_vending_open", "Interact with Vending Machine", "Open the nearby vending machine dialogue"));
        }

        internal static void PublishFacilityApproaches(WorldSnapshotDto snapshot)
        {
            if (!IsCampField(snapshot)) return;
            var stage = StageSystem.instance;
            var map = stage != null ? stage.Map : null;
            var camp = map != null ? map.MainCamp : null;
            if (camp == null || camp.Save == null || !camp.isActiveAndEnabled) return;

            var field = FieldSystem.instance;
            var camera = field != null ? field.MainCamera : null;
            if (camera == null || !camera.isActiveAndEnabled) return;
            var planes = GeometryUtility.CalculateFrustumPlanes(camera);
            bool exitReady = camp.CampEnd && !camp.EnableCamp && QueuedRecruitJoined(camp);
            var altar = EndgameTrueEndingActions.ReadAltar(camp);
            foreach (var target in camp.GetComponentsInChildren<EventObject>(false))
            {
                if (!target.isActiveAndEnabled || target.BUseless || target.GetComponent<TouchEvent>() != null) continue;
                var visual = target.MainObject != null ? target.MainObject : target.gameObject;
                string name;
                if (target == camp.MyEventObj)
                    name = "Campfire / Camp Menu";
                else if (target.GetComponent<CampAnvil>() != null &&
                    Binds(ReadCampEvent(target), target.GetComponent<Dialogue>(), "Activate"))
                    name = "Camp Vending";
                else if (IsRelicDisplayStand(target))
                    name = "Relic Display";
                else if (camp.CrimsonWall != null && target.gameObject == camp.CrimsonWall.gameObject)
                {
                    name = "Red Wilderness Wall";
                    if (camp.CrimsonWall.MainWall != null)
                        visual = camp.CrimsonWall.MainWall.gameObject;
                }
                else if (altar != null && target == altar.MyEventObj)
                    name = "Necklace Altar";
                else if (EndgameTrueEndingActions.PortalTarget(camp, target))
                    name = MainStoryPortal;
                else if (IsCampExitBinding(ReadCampEvent(target), camp))
                    name = "Camp Exit";
                else
                    continue;
                PublishApproach(snapshot, stage, camera, planes, target.GetComponent<Collider2D>(), visual, name,
                    name != "Camp Exit" || exitReady);
            }
            foreach (var touch in camp.GetComponentsInChildren<TouchEvent>(false))
            {
                if (!touch.isActiveAndEnabled) continue;
                var collider = touch.GetComponent<Collider2D>();
                string exitLabel = TouchExitLabel(Binds(touch.TargetEvent, camp, "NextMap_Master"),
                    Binds(touch.TargetEvent, camp, "NextMap"),
                    EndgameTrueEndingActions.PortalTarget(camp, touch.GetComponent<EventObject>()));
                bool portal = exitLabel == MainStoryPortal;
                bool redPassage = camp.CrimsonWall != null && Binds(touch.TargetEvent, camp.CrimsonWall, "Enter");
                if (exitLabel == null && !redPassage) continue;
                var parent = touch.transform.parent;
                // NextMap is a sprite-less strip across the end of the visible corridor.
                var visual = portal ? (camp.MasterMapPortal != null &&
                    camp.MasterMapPortal.GetComponentsInChildren<SpriteRenderer>(false).Length != 0 ? camp.MasterMapPortal : null) :
                    redPassage && parent != null ? parent.gameObject : null;
                bool redOpen = PlayData.TSavedata != null && PlayData.TSavedata.Crimson_Open;
                if (redPassage && !redOpen) continue;
                PublishApproach(snapshot, stage, camera, planes, collider, visual,
                    redPassage ? "Red Wilderness Entrance" : exitLabel,
                    portal || redPassage || exitReady);
            }
        }

        internal static string TouchExitLabel(bool touchMaster, bool touchNext, bool eventMaster)
        {
            if (touchMaster) return MainStoryPortal;
            if (touchNext) return "Camp Exit";
            return eventMaster ? MainStoryPortal : null;
        }

        private static bool IsCampExitBinding(UnityEngine.Events.UnityEvent events, Camp camp)
        {
            return Binds(events, camp, "NextMap") || Binds(events, camp, "NextMap_Master");
        }

        internal static bool InFieldCamera(Camera camera, GameObject obj, Vector3 point)
        {
            if (camera == null || !camera.isActiveAndEnabled || obj == null || !obj.activeInHierarchy) return false;
            Vector3 view = camera.WorldToViewportPoint(point);
            return view.z >= camera.nearClipPlane && view.z <= camera.farClipPlane &&
                view.x >= 0 && view.x <= 1 && view.y >= 0 && view.y <= 1;
        }

        private static void PublishApproach(WorldSnapshotDto snapshot, StageSystem stage, Camera camera,
            Plane[] planes, Collider2D collider, GameObject visual, string name, bool available)
        {
            if (collider == null || !collider.isActiveAndEnabled || !collider.isTrigger ||
                !collider.CompareTag("EventObject") || !InFieldCamera(camera, collider.gameObject, collider.bounds.center) ||
                (visual != null && !visual.GetComponentsInChildren<SpriteRenderer>(false).Any(sprite =>
                    EndgameSanctuaryActions.HasSprite(sprite) &&
                    (camera.cullingMask & (1 << sprite.gameObject.layer)) != 0 &&
                    GeometryUtility.TestPlanesAABB(planes, sprite.bounds)))) return;

            Vector2 target = collider.bounds.center;
            // Prefer the visible tile next to the trigger's edge, including long exit strips.
            var anchor = snapshot.overworld.visibleTiles.Where(tile => tile.walkable)
                .Select(tile => new { Tile = tile, Distance = DistanceToFacility(stage, tile, collider) })
                .OrderBy(candidate => candidate.Distance).FirstOrDefault();
            if (visual == null && (anchor == null || !anchor.Tile.reachable)) return;
            if (snapshot.fieldObjects == null) snapshot.fieldObjects = new List<FieldObjectDto>();
            snapshot.fieldObjects.Add(new FieldObjectDto
            {
                index = snapshot.fieldObjects.Count, name = name,
                x = (float)Math.Round(target.x, 3), y = (float)Math.Round(target.y, 3)
            });
            if (!available || anchor == null || snapshot.overworld.movementLocked ||
                IsAtFacility(FieldSystem.instance.Playercontrol, collider)) return;

            var action = MakeFacilityApproach(anchor.Tile, name);
            if (action == null) return;
            action.campApproach = collider;
            snapshot.availableWorldActions.Add(action);
        }

        private static float DistanceToFacility(StageSystem stage, VisibleTileDto tile, Collider2D target)
        {
            var native = stage.Map.MapObject[tile.x, tile.y];
            var center = WorldActionExecutor.GetTileCenterWorldPos(stage, native, native.TileObject.transform.position);
            var bounds = target.bounds;
            Vector2 edge = bounds.ClosestPoint(new Vector3(center.x, center.y, bounds.center.z));
            return (center - edge).sqrMagnitude;
        }

        internal static Vector2 FacilityWalkPoint(Collider2D target, Vector2 position)
        {
            var bounds = target.bounds;
            var toward = new Vector3(position.x, position.y, bounds.center.z);
            Vector2 inside = Vector3.Lerp(bounds.ClosestPoint(toward), bounds.center, 0.25f);
            return target.OverlapPoint(inside) ? inside : (Vector2)bounds.center;
        }

        internal const string MainStoryPortal = "Main Story Portal";

        internal static WorldActionDto MakeFacilityApproach(VisibleTileDto tile, string name)
        {
            if (tile == null || !tile.walkable || !tile.reachable) return null;
            return WorldStateReader.MakeAction(name == MainStoryPortal ? EndgameTrueEndingActions.PortalEnter : "overworld_move_tile",
                "Walk to (" + tile.x + "," + tile.y + ") toward " + name,
                "Walk along the visible route into the facility's native interaction range",
                new Dictionary<string, object> { { "x", tile.x }, { "y", tile.y }, { "optionLabel", name } });
        }

        internal static bool IsAtFacility(PlayerController player, Collider2D target)
        {
            return player != null && target != null && target.isActiveAndEnabled &&
                PlayerController.ObjectSelected && player.Coll == target;
        }

        private static UnityEngine.Events.UnityEvent ReadCampEvent(EventObject target)
        {
            var save = WorldStateReader.CurrentSaveData();
            if (target == null || save == null) return null;
            return save.GameOptions.FastMode && target.FastModeObject
                ? target.TargetEvent_FastMode : target.TargetEvent;
        }

        private static bool Binds(UnityEngine.Events.UnityEvent events, UnityEngine.Object owner, string method)
        {
            if (events == null || owner == null) return false;
            for (int i = 0; i < events.GetPersistentEventCount(); i++)
                if (ReferenceEquals(events.GetPersistentTarget(i), owner) &&
                    events.GetPersistentMethodName(i) == method) return true;
            return false;
        }

        internal static EventObject ReadCampVending(WorldSnapshotDto snapshot, out CampAnvil vending)
        {
            vending = null;
            var target = ReadCampInteraction(snapshot);
            if (target == null || snapshot.overworld.interactionPrompt != "interact") return null;
            var source = target.GetComponent<CampAnvil>();
            var dialogue = target.GetComponent<Dialogue>();
            if (source == null || !source.isActiveAndEnabled || !Binds(ReadCampEvent(target), dialogue, "Activate"))
                return null;
            vending = source;
            return target;
        }

        internal static EventObject ReadRedWildernessWall(WorldSnapshotDto snapshot, out RedWall wall)
        {
            wall = null;
            EventObject entrance = ReadCampInteraction(snapshot);
            if (entrance == null || (snapshot.overworld.interactionPrompt != "interact" &&
                snapshot.overworld.interactionPrompt != "key")) return null;
            var candidate = entrance.GetComponent<RedWall>();
            var bag = PartyInventory.InvenM;
            var collider = entrance.GetComponent<BoxCollider2D>();
            if (!IsCampWall(candidate) || collider == null || !collider.enabled ||
                !Binds(ReadCampEvent(entrance), candidate, "ColOne") ||
                PlayData.TSavedata == null || bag == null ||
                (!PlayData.TSavedata.Crimson_Open && bag.FindItem(GDEItemKeys.Item_Misc_RWEnterItem) < 1))
                return null;
            wall = candidate;
            return entrance;
        }

        private static bool IsCampWall(RedWall wall)
        {
            return wall != null && wall.isActiveAndEnabled && wall.MainCamp != null &&
                wall.MainCamp.Save != null && ReferenceEquals(wall.MainCamp.CrimsonWall, wall) &&
                wall.MainCamp.Crimson != null && wall.MainCamp.Crimson.activeInHierarchy;
        }

        internal static Collider2D ReadRedWildernessTouch(WorldSnapshotDto before)
        {
            var run = PlayData.TSavedata;
            if (!IsCampField(before) || run == null || !run.Crimson_Open) return null;
            foreach (var camp in UnityEngine.Object.FindObjectsOfType<Camp>())
            {
                var wall = camp.CrimsonWall;
                if (!IsCampWall(wall)) continue;
                foreach (var touch in camp.Crimson.GetComponentsInChildren<TouchEvent>(false))
                {
                    var collider = touch.GetComponent<Collider2D>();
                    if (collider != null && collider.enabled && collider.CompareTag("EventObject") &&
                        Binds(touch.TargetEvent, collider, "set_enabled") && Binds(touch.TargetEvent, wall, "Enter"))
                        return collider;
                }
            }
            return null;
        }

        internal const int KeyVendingPrice = 400;

        internal static bool KeyVendingPurchaseObserved(int goldBefore, int goldAfter,
            bool sameOwner, string rewardKey, int count)
        {
            return sameOwner && goldBefore - goldAfter == KeyVendingPrice &&
                rewardKey == GDEItemKeys.Item_Misc_Item_Key && count == 1;
        }

        internal static bool RedWildernessReady(WorldSnapshotDto before, WorldSnapshotDto after, bool sameRun)
        {
            return sameRun && IsCampField(before) && before.runMeta != null &&
                WorldActionExecutor.StageArrived(before, after, GDEItemKeys.Stage_Stage_Crimson, before.runMeta.stageNum);
        }

        private const System.Reflection.BindingFlags NativeInstanceField =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        private static readonly System.Reflection.FieldInfo MistOfferLevel =
            typeof(UI_BloodyMistUp).GetField("Level", NativeInstanceField);
        internal static readonly System.Reflection.FieldInfo MistCompletionReady =
            typeof(UI_BloodyMistUpComplete).GetField("On", NativeInstanceField);

        internal static int ReadMistOfferLevel(UI_BloodyMistUp ui)
        {
            return ui != null && MistOfferLevel != null ? (int)MistOfferLevel.GetValue(ui) : -1;
        }

        internal static void PublishBloodyMist(WorldSnapshotDto snapshot, UI_BloodyMistUp offer,
            UI_BloodyMistUpComplete complete)
        {
            snapshot.sceneMode = "bloody_mist";
            var dto = new BloodyMistDto();
            snapshot.bloodyMist = dto;
            if (complete != null)
            {
                dto.phase = "complete";
                dto.targetLevel = complete.Level + 1;
                dto.advantage = VisibleText(complete.AdvantageText);
                dto.penalty = VisibleText(complete.PenaltyText);
                dto.canContinue = CanContinueBloodyMist(complete);
                if (dto.canContinue)
                    snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("bloody_mist_continue",
                        "Continue", "Acknowledge the Blood Mist level upgrade"));
                return;
            }
            dto.phase = "offer";
            dto.targetLevel = ReadMistOfferLevel(offer) + 1;
            dto.levelText = VisibleText(offer.LevelText);
            dto.advantage = VisibleText(offer.AdvantageText);
            dto.penalty = VisibleText(offer.PenaltyText);
            dto.canApply = CanApplyBloodyMist(offer);
            if (dto.canApply)
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("bloody_mist_apply",
                    VisibleText(offer.BtnText), "Apply the displayed Blood Mist level"));
            if (!offer.DisableBack && ReferenceEquals(UIManager.NowActiveUI, offer))
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("world_cancel_ui",
                    "Back", "Close the Blood Mist offer"));
        }

        private static string VisibleText(TMPro.TMP_Text text)
        {
            return text != null && text.isActiveAndEnabled ? WorldStateReader.Clean(text.text) : null;
        }

        internal static bool CanApplyBloodyMist(UI_BloodyMistUp ui)
        {
            if (ui == null || !ui.isActiveAndEnabled || ui.Destoryed || ui.DisableBack ||
                ui.Main == null || ui.Main.MainCampScript == null || ui.Main.MainCampScript.BMist ||
                PlayData.TSavedata == null || !ReferenceEquals(UIManager.NowActiveUI, ui) ||
                string.IsNullOrEmpty(VisibleText(ui.BtnText))) return false;
            var button = ui.BtnText.GetComponentInParent<UnityEngine.UI.Button>();
            int level = ReadMistOfferLevel(ui);
            return (button == null || (button.isActiveAndEnabled && button.IsInteractable())) &&
                level >= 0 && level < 4 &&
                (PlayData.TSavedata.bMist == null ? level == 0 : PlayData.TSavedata.bMist.Level == level);
        }

        internal static bool CanContinueBloodyMist(UI_BloodyMistUpComplete ui)
        {
            return ui != null && ui.isActiveAndEnabled && !ui.Destoryed &&
                MistCompletionReady != null && (bool)MistCompletionReady.GetValue(ui) &&
                ui.PressAnyKey != null && ui.PressAnyKey.activeInHierarchy &&
                ui.Main != null && ui.Main.MainCampScript != null && ReferenceEquals(UIManager.NowActiveUI, ui);
        }

        internal static bool BloodyMistApplied(int target, int? actual, int? completion,
            bool sameOwner, bool offerClosed, bool campApplied)
        {
            return target >= 1 && target <= 4 && actual == target && completion == target &&
                sameOwner && offerClosed && campApplied;
        }

        internal static bool BloodyMistContinueDestination(WorldSnapshotDto latest, Func<bool> campVisible,
            HashSet<int> priorWindowIds, string expectedUnlockItem, Func<string> visibleUnlockItem)
        {
            if (latest.sceneMode == "camp") return campVisible();
            return latest.sceneMode == "modal_popup" && latest.activeUiType == typeof(UnlockWindow).Name &&
                latest.eventOutcomeWindowInstanceId.HasValue &&
                !priorWindowIds.Contains(latest.eventOutcomeWindowInstanceId.Value) &&
                !string.IsNullOrEmpty(expectedUnlockItem) && visibleUnlockItem() == expectedUnlockItem;
        }

        // Only the native window can confirm runtime extension rules. Never rebuild the party here.
        internal static bool HasEnforcementCandidate(IEnumerable<Character> party)
        {
            if (party == null) return false;
            foreach (var member in party)
            {
                if (member == null || member.SkillDatas == null) continue;
                foreach (var saved in member.SkillDatas)
                {
                    // Native equality also excludes a separate copy with the basic skill's seed.
                    if (saved == null || (member.BasicSkill != null && saved == member.BasicSkill) || saved.SKillExtended != null) continue;
                    var data = saved.SkillInfo;
                    if (data == null || data.Category == null || string.IsNullOrEmpty(data.Category.Key) ||
                        data.Category.Key == GDEItemKeys.SkillCategory_DefultSkill ||
                        string.IsNullOrEmpty(data.KeyID) || data.KeyID == GDEItemKeys.Skill_S_SacrificeSkill ||
                        data.User == "LucyCurse") continue;
                    return true;
                }
            }
            return false;
        }

        internal static bool MistUnlocked(NewSaveData save)
        {
            var keys = save == null ? null : save.unlockList.UnlockSpecialRuleKey;
            return keys != null && keys.Contains("BloodyMistLV4");
        }

        internal static bool CampPartyReady(TempSaveData run)
        {
            return run != null && run.Party != null && run.Party.Count > 0 &&
                run.Party.All(member => member != null && !string.IsNullOrEmpty(member.KeyData)) &&
                (run.SpRule == null || run.SpRule.RuleChange != null);
        }

        internal static bool CanUseFacility(CampUI ui, string kind)
        {
            Camp camp = ui != null ? ui.MainCampScript : null;
            TempSaveData run = PlayData.TSavedata;
            if (camp == null || camp.Save == null || !CampPartyReady(run) ||
                UIManager.inst == null || UIManager.inst.TextDialogue == null || UIManager.inst.TextDialogue.IsUseing) return false;
            switch (kind)
            {
                case "use_camp_item":
                case "heal": return ButtonReady(ui.Button_UseCampItem);
                case "recruit":
                    return ButtonReady(ui.Button_AddParty) && !camp.AddParty && !camp.PartyAdded &&
                        run.Party.Count < 4 && (run.StageNum == 1 || run.StageNum == 3) &&
                        (run.SpRule == null || !run.SpRule.RuleChange.CantNewPartymember) &&
                        PlayData.SpalcialRule != GDEItemKeys.SpecialRule_SR_Solo &&
                        PlayData.SpalcialRule != GDEItemKeys.SpecialRule_Story_AzarSolo;
                case "enforce":
                    return ButtonReady(ui.Button_Enforce) && !camp.Enforce && HasEnforcementCandidate(run.Party);
                case "anvil": return ButtonReady(ui.Button_Anvil) && run.AnvilCount > 0;
                case "blood_mist":
                    return ButtonReady(ui.Button_BloodyMist) && !camp.BMist &&
                        (run.bMist == null || (run.StageNum != 5 && (run.bMist.Level != 3 ||
                        MistUnlocked(WorldStateReader.CurrentSaveData()))));
                case "leave":
                    return ButtonReady(ui.Button_End) && !camp.CasualPartyAdd && (camp.CampEnd || camp.EnableCamp);
                default: return false;
            }
        }

        private static bool ButtonReady(GameObject obj)
        {
            if (obj == null || !obj.activeInHierarchy) return false;
            Button button = obj.GetComponent<Button>();
            return button == null || (button.isActiveAndEnabled && button.IsInteractable());
        }

        internal static bool CanUseRecruitUi(CharSelect_CampUI ui)
        {
            if (ui == null || !ui.isActiveAndEnabled || ui.Destoryed || ui.Main == null || ui.Main.Save == null ||
                !ui.Main.AddParty || ui.Main.PartyAdded || ui.Main.NewParty != null) return false;
            CanvasGroup group = ui.GetComponent<CanvasGroup>();
            return group != null && group.interactable && group.blocksRaycasts &&
                ui.RecruitWindow != null && ui.RecruitBtn != null;
        }

        internal static bool CanConfirmRecruit(CharSelect_CampUI ui, CharacterDocument card)
        {
            return CanUseRecruitUi(ui) && card != null && card.isActiveAndEnabled && card.Main == ui &&
                card.Index == 0 && card.data != null && ui.NowSelectedKey == card.data.Key &&
                ui.RecruitWindow.activeInHierarchy && ButtonReady(ui.RecruitBtn.gameObject) &&
                ui.RecruitBtn.GetComponent<Button>() != null;
        }

        internal static CampRecruitDto ReadRecruit(CharSelect_CampUI ui)
        {
            var dto = new CampRecruitDto
            {
                selectedKey = ui.NowSelectedKey,
                recruitWindowOpen = ui.RecruitWindow != null && ui.RecruitWindow.activeInHierarchy
            };
            if (!CanUseRecruitUi(ui) || ui.CharList == null) return dto;
            string[] roster = ReadPartyKeys(PlayData.TSavedata);
            if (roster == null || roster.Length >= 4) return dto;

            // Init removes displayed candidates from CharDatas after creating their documents.
            for (int index = 0; index < ui.CharList.Count; index++)
            {
                CharacterDocument card = ui.CharList[index];
                if (card == null || !card.isActiveAndEnabled || card.Main != ui || card.data == null ||
                    string.IsNullOrEmpty(card.data.Key) || roster.Contains(card.data.Key) ||
                    (dto.recruitWindowOpen && !CanConfirmRecruit(ui, card)))
                    continue;
                dto.characters.Add(new CampRecruitCharacterDto
                {
                    index = index,
                    key = card.data.Key,
                    name = WorldStateReader.Clean(card.data.name)
                });
            }
            return dto;
        }

        internal static CampRecruitCharacterDto ResolveCandidate(CampRecruitDto dto, CommandPayload payload)
        {
            if (dto == null || payload == null ||
                (string.IsNullOrEmpty(payload.characterKey) && !payload.optionIndex.HasValue))
                return null;
            var matches = dto.characters.Where(candidate =>
                (string.IsNullOrEmpty(payload.characterKey) || candidate.key == payload.characterKey) &&
                (!payload.optionIndex.HasValue || candidate.index == payload.optionIndex.Value)).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        internal static string[] ReadPartyKeys(TempSaveData run)
        {
            return run == null || run.Party == null || run.Party.Any(member => member == null) ? null :
                run.Party.Select(member => member.KeyData).ToArray();
        }

        internal static bool PartyMatches(string[] expected, IEnumerable<string> actual)
        {
            return expected != null && actual != null && expected.All(key => !string.IsNullOrEmpty(key)) &&
                expected.SequenceEqual(actual, StringComparer.Ordinal);
        }

        internal static bool RecruitAdded(string[] before, IEnumerable<string> after, string chosen)
        {
            return before != null && !string.IsNullOrEmpty(chosen) && !before.Contains(chosen) &&
                PartyMatches(before.Concat(new[] { chosen }).ToArray(), after);
        }


        internal static CampStateDto ReadFacilities(CampUI ui)
        {
            var dto = new CampStateDto();
            if (ui.MainCampScript != null)
            {
                dto.healed = ui.MainCampScript.Healed;
                dto.bloodMistUpgraded = ui.MainCampScript.BMist;
                dto.crimsonOpen = ui.MainCampScript.CrimsonOpen;
                dto.partyAdded = ui.MainCampScript.PartyAdded;
                dto.enforced = ui.MainCampScript.Enforce;
            }
            if (CanUseFacility(ui, "use_camp_item")) dto.availableFacilities.Add("heal_or_camp_item");
            if (CanUseFacility(ui, "recruit")) dto.availableFacilities.Add("recruit_party");
            if (CanUseFacility(ui, "enforce")) dto.availableFacilities.Add("enforce_skill");
            if (CanUseFacility(ui, "anvil")) dto.availableFacilities.Add("anvil");
            AddIfActive(dto.availableFacilities, ui.Button_LerynPassive, "leryn_passive");
            if (CanUseFacility(ui, "blood_mist")) dto.availableFacilities.Add("blood_mist_upgrade");
            AddIfActive(dto.availableFacilities, ui.Button_FriendShip, "friendship");
            if (CanUseFacility(ui, "leave")) dto.availableFacilities.Add("leave_camp");
            return dto;
        }

        private static void AddIfActive(List<string> list, GameObject go, string label)
        {
            if (go != null && go.activeInHierarchy)
            {
                list.Add(label);
            }
        }

        internal static void PublishRecruitActions(WorldSnapshotDto snap)
        {
            if (snap.campRecruit == null) return;
            for (int i = 0; i < snap.campRecruit.characters.Count; i++)
            {
                var ch = snap.campRecruit.characters[i];
                snap.availableWorldActions.Add(WorldStateReader.MakeAction(
                    "camp_recruit_select",
                    "Recruit " + (ch.name ?? ch.key),
                    "Recruit investigator at camp",
                    new Dictionary<string, object> { { "characterKey", ch.key }, { "optionIndex", ch.index } }));
            }
            if (snap.campRecruit.recruitWindowOpen && CanUseRecruitUi(WorldStateReader.FindActive<CharSelect_CampUI>()))
                snap.availableWorldActions.Add(WorldStateReader.MakeAction("world_cancel_ui", "Cancel", "Close recruit confirmation"));
        }

        internal static void PublishFacilities(WorldSnapshotDto snap)
        {
            if (snap.camp == null) return;
            for (int i = 0; i < snap.camp.availableFacilities.Count; i++)
            {
                string fac = snap.camp.availableFacilities[i];
                if (fac == "heal_or_camp_item")
                {
                    // CampUI IL: Button_UseCampItem opens UI_Camp via CampUI.CampButton() (roast bread / use camp items),
                    // which remains usable AFTER CampUI.Init's automatic 35% campfire heal (MainCampScript.Healed == true).
                    snap.availableWorldActions.Add(WorldStateReader.MakeAction("camp_use_item", "Use Camp Item", "Open camp item panel (roast / use camp item)"));
                }
                else if (fac == "recruit_party")
                {
                    snap.availableWorldActions.Add(WorldStateReader.MakeAction("camp_recruit", "Recruit Investigator", "Open camp party recruitment"));
                }
                else if (fac == "enforce_skill")
                {
                    snap.availableWorldActions.Add(WorldStateReader.MakeAction("camp_enforce", "Enforce Skill", "Enhance a party skill"));
                }
                else if (fac == "anvil")
                {
                    snap.availableWorldActions.Add(WorldStateReader.MakeAction("camp_anvil", "Use Anvil", "Open camp anvil"));
                }
                else if (fac == "blood_mist_upgrade")
                {
                    snap.availableWorldActions.Add(WorldStateReader.MakeAction("camp_blood_mist", "Blood Mist Upgrade (CONFIRM)", "High-risk blood mist upgrade"));
                }
                else if (fac == "friendship")
                {
                    snap.camp.friendshipNotice = "Profile friendship gifts. Opening this facility is not supported.";
                }
                else if (fac == "leave_camp")
                {
                    snap.availableWorldActions.Add(WorldStateReader.MakeAction("camp_leave", "Close Campfire Menu",
                        "Finish campfire actions and return to the same camp map. A pending recruit can join now."));
                }
            }
        }


    }

    internal sealed partial class WorldActionExecutor
    {

        private WorldTriggerResult ExecCampFacility(WorldSnapshotDto before, string kind)
        {
            CampUI ui = WorldStateReader.FindActive<CampUI>();
            if (before.sceneMode != "camp" || ui == null || !WorldStateReader.IsCampUiVisible(ui))
                return WorldTriggerResult.Reject(409, "CAMP_NOT_ACTIVE", "CampUI is not open.", before);
            if (!CampActions.CanUseFacility(ui, kind))
                return WorldTriggerResult.Reject(409, "CAMP_FACILITY_UNAVAILABLE", "The requested camp facility is not available.", before);

            switch (kind)
            {
                case "use_camp_item":
                case "heal":
                    // CampUI IL: Button_UseCampItem calls CampUI.CampButton() -> instantiates UI_Camp (roast / use camp items),
                    // which works AFTER CampUI.Init's automatic 35% campfire heal. (Old HealButton() actually ends camp!)
                    UI_Camp priorPanel = WorldStateReader.FindActive<UI_Camp>();
                    ui.CampButton();
                    return VerifyTransition(before, "CampUI.CampButton", "CAMP_ITEM_PANEL_OPENED", "CAMP_ITEM_OPEN_UNVERIFIED",
                        "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                        latest =>
                        {
                            UI_Camp panel = WorldStateReader.ResolveActivePopupRoot() as UI_Camp;
                            return panel != null && IsCampItemPanelObserved(latest, ui, priorPanel, panel, panel.Main);
                        },
                        new List<string> { "ui_opened:UI_Camp" });
                case "recruit":
                    if (WorldStateReader.FindActive<CharSelect_CampUI>() != null)
                        return WorldTriggerResult.Reject(409, "CAMP_RECRUIT_ALREADY_ACTIVE", "Recruitment is already open.", before);
                    try { ui.PartyAdd(); }
                    catch (Exception ex) { return CampCallFault(before, "CAMP_RECRUIT_OPEN_UNVERIFIED", ex); }
                    return VerifyTransition(before, "CampUI.PartyAdd", "CAMP_RECRUIT_OPENED", "CAMP_RECRUIT_OPEN_UNVERIFIED",
                        "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                        latest =>
                        {
                            CharSelect_CampUI opened = WorldStateReader.FindActive<CharSelect_CampUI>();
                            return latest.sceneMode == "camp_recruit" && latest.campRecruit != null &&
                                latest.campRecruit.characters.Count > 0 && opened != null && opened.Main == ui.MainCampScript;
                        },
                        new List<string> { "ui_opened:CharSelect_CampUI" });
                case "enforce":
                    Camp origin = ui.MainCampScript;
                    try { ui.EnforceButton(); }
                    catch (Exception ex) { return CampCallFault(before, "CAMP_ENFORCE_OPEN_UNVERIFIED", ex); }
                    return VerifyTransition(before, "CampUI.EnforceButton", "CAMP_ENFORCE_OPENED", "CAMP_ENFORCE_OPEN_UNVERIFIED",
                        "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                        {
                            UI_Enforce panel = WorldStateReader.FindActive<UI_Enforce>();
                            return latest.sessionId == before.sessionId && latest.sceneMode == "enforce" &&
                                latest.enforce != null && latest.enforce.options.Any(option => option.effectKey != null &&
                                    !string.IsNullOrEmpty(option.description)) &&
                                panel != null && panel.MainCamp == ui && ui.MainCampScript == origin && origin.Enforce;
                        }, new List<string> { "camp_enforcement_use_consumed", "ui_opened:UI_Enforce" });
                case "anvil":
                    ui.CampAnvilOn();
                    return VerifyTransition(before, "CampUI.CampAnvilOn", "CAMP_ANVIL_OPENED", "CAMP_ANVIL_OPEN_UNVERIFIED",
                        "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                        latest => latest.sceneMode == "camp_anvil" && latest.campAnvil != null,
                        new List<string> { "ui_opened:CampAnvilEvent" });
                case "blood_mist":
                    try { ui.BloodyMistButton(); }
                    catch (Exception ex) { return CampCallFault(before, "CAMP_BLOOD_MIST_OPEN_UNVERIFIED", ex); }
                    return VerifyTransition(before, "CampUI.BloodyMistButton", "CAMP_BLOOD_MIST_OPENED", "CAMP_BLOOD_MIST_OPEN_UNVERIFIED",
                        "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                        {
                            UI_BloodyMistUp panel = WorldStateReader.FindActive<UI_BloodyMistUp>();
                            return panel != null && panel.Main == ui && !WorldStateReader.IsCampUiVisible(ui);
                        }, new List<string> { "ui_opened:UI_BloodyMistUp" });
                case "leave":
                    return LeaveCamp(before, ui);
                default:
                    return WorldTriggerResult.Reject(400, "INVALID_CAMP_FACILITY", "Unknown camp facility: " + kind, before);
            }
        }

        internal static bool IsCampItemPanelObserved(WorldSnapshotDto latest, object camp, object priorPanel,
            object currentPanel, object panelOwner)
        {
            return WorldStateReader.IsPopupSnapshot(latest, typeof(UI_Camp).Name)
                && currentPanel != null && !ReferenceEquals(currentPanel, priorPanel)
                && camp != null && ReferenceEquals(camp, panelOwner);
        }



        private static bool BloodyMistChoiceOwnedBy(ModalSelectionDto modal, object owner)
        {
            return owner != null && modal.optionsComplete && modal.options.All(option =>
            {
                var button = option.worldSkill != null ? option.worldSkill.MyButton : null;
                var callbacks = button != null ? button.ClickDelegate : null;
                return callbacks != null && callbacks.GetInvocationList().Any(callback =>
                    ReferenceEquals(callback.Target, owner) && callback.Method.Name == "BloodyMist3Option");
            });
        }

        private WorldTriggerResult ExecCampVendingOpen(CommandRequest request, WorldSnapshotDto before)
        {
            CampAnvil vending;
            var source = CampActions.ReadCampVending(before, out vending);
            if (source == null || !WorldStateReader.IsValidStateHash(request.expectedStateHash))
                return WorldTriggerResult.Reject(409, "CAMP_VENDING_UNAVAILABLE",
                    "Use the currently interactable camp vending machine.", before);
            var dialogue = source.GetComponent<Dialogue>();
            var prior = vending.EventWindow;
            var run = PlayData.TSavedata;
            try { source.EventTrigger(); }
            catch (Exception ex) { return CampCallFault(before, "CAMP_VENDING_UNVERIFIED", ex); }
            var result = VerifyTransition(before, "Camp vending interaction", "CAMP_VENDING_OPENED",
                "CAMP_VENDING_UNVERIFIED", "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                {
                    if (!ReferenceEquals(run, PlayData.TSavedata) || vending == null) return false;
                    var current = WorldStateReader.FindActiveDialogue();
                    return (latest.sceneMode == "dialogue" && current != null &&
                        ReferenceEquals(current._currentDialogue, dialogue)) ||
                        (latest.sceneMode == "camp_anvil" && !ReferenceEquals(vending.EventWindow, prior) &&
                        WindowActive(vending.EventWindow) &&
                        ReferenceEquals(vending.EventWindow, WorldStateReader.FindActive<CampAnvilEvent>()));
                });
            result.frameSignal = () => WithForeground(vending != null ? (object)Tuple.Create(true, vending.EventWindow) : null);
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecRedWildernessOpen(CommandRequest request, WorldSnapshotDto before)
        {
            RedWall wall;
            var entrance = CampActions.ReadRedWildernessWall(before, out wall);
            if (entrance == null || !WorldStateReader.IsValidStateHash(request.expectedStateHash))
                return WorldTriggerResult.Reject(409, "RED_WILDERNESS_WALL_UNAVAILABLE",
                    "Use the native interaction at the Red Wilderness wall.", before);

            var run = PlayData.TSavedata;
            var inventory = PartyInventory.InvenM;
            int count = inventory.FindItem(GDEItemKeys.Item_Misc_RWEnterItem);
            try { entrance.EventTrigger(); }
            catch (Exception ex) { return CampCallFault(before, "RED_WILDERNESS_WALL_UNVERIFIED", ex); }
            var result = VerifyTransition(before, "RedWall.ColOne", "RED_WILDERNESS_PASSAGE_OPENED",
                "RED_WILDERNESS_WALL_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT",
                latest => latest.sessionId == before.sessionId && ReferenceEquals(PlayData.TSavedata, run) &&
                    ReferenceEquals(PartyInventory.InvenM, inventory) && run.Crimson_Open &&
                    wall != null && wall.MainCol != null && !wall.MainCol.activeInHierarchy &&
                    inventory.FindItem(GDEItemKeys.Item_Misc_RWEnterItem) == Math.Max(0, count - 1),
                new List<string> { "red_wilderness_barrier_opened", "native_wall_item_cost_verified" });
            result.frameSignal = () => wall != null && wall.MainCol != null && !wall.MainCol.activeInHierarchy ? (object)true : null;
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecBloodyMistApply(CommandRequest request, WorldSnapshotDto before)
        {
            var ui = WorldStateReader.FindActive<UI_BloodyMistUp>();
            var run = PlayData.TSavedata;
            if (!WorldStateReader.IsValidStateHash(request.expectedStateHash) ||
                before.sceneMode != "bloody_mist" || before.bloodyMist == null || !before.bloodyMist.canApply ||
                !CampActions.CanApplyBloodyMist(ui) || before.bloodyMist.targetLevel != CampActions.ReadMistOfferLevel(ui) + 1 ||
                WorldStateReader.FindActive<UI_BloodyMistUpComplete>() != null)
                return WorldTriggerResult.Reject(409, "BLOODY_MIST_APPLY_UNAVAILABLE",
                    "Bind to the current Blood Mist offer.", before);

            var main = ui.Main;
            var camp = main.MainCampScript;
            int target = CampActions.ReadMistOfferLevel(ui) + 1;
            try { ui.Apply(); }
            catch (Exception ex) { return CampCallFault(before, "BLOODY_MIST_APPLY_UNVERIFIED", ex); }
            var result = VerifyTransition(before, "UI_BloodyMistUp.Apply", "BLOODY_MIST_LEVEL_APPLIED",
                "BLOODY_MIST_APPLY_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    var complete = WorldStateReader.FindActive<UI_BloodyMistUpComplete>();
                    var close = complete != null ? complete.CloseAction : null;
                    return latest.sceneMode == "bloody_mist" && CampActions.BloodyMistApplied(target,
                        run.bMist != null ? (int?)run.bMist.Level : null,
                        complete != null ? (int?)(complete.Level + 1) : null,
                        ReferenceEquals(PlayData.TSavedata, run) && close != null &&
                            ReferenceEquals(close.Target, ui) && close.Method.Name == "LevelUnlock" &&
                            ReferenceEquals(complete.Main, main),
                        !WindowActive(ui), camp != null && camp.BMist);
                }, new List<string> { "blood_mist_level:" + target, "offer_closed", "bound_completion_opened" });
            result.frameSignal = () => !WindowActive(ui) && run.bMist != null
                ? WithForeground(Tuple.Create(run.bMist.Level, camp != null && camp.BMist)) : null;
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecBloodyMistContinue(CommandRequest request, WorldSnapshotDto before)
        {
            var ui = WorldStateReader.FindActive<UI_BloodyMistUpComplete>();
            // Both input branches schedule this same native closure after the fade.
            var dismiss = typeof(UI_BloodyMistUpComplete).GetMethod("<Update>b__13_0",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (!WorldStateReader.IsValidStateHash(request.expectedStateHash) ||
                before.sceneMode != "bloody_mist" || before.bloodyMist == null || !before.bloodyMist.canContinue ||
                !CampActions.CanContinueBloodyMist(ui) || dismiss == null)
                return WorldTriggerResult.Reject(409, "BLOODY_MIST_CONTINUE_UNAVAILABLE",
                    "Bind to the active Blood Mist completion prompt.", before);

            var run = PlayData.TSavedata;
            var main = ui.Main;
            var previousChoice = WorldStateReader.FindActive<SelectSkillList>();
            var choiceOwner = ui.CloseAction != null ? ui.CloseAction.Target : null;
            int level = ui.Level + 1;
            var previousWindows = level != 3 ? WorldStateReader.ReadActiveEventOutcomeWindowIds(includeInactive: true) : null;
            var unlockItems = level != 3 && choiceOwner is UI_BloodyMistUp
                ? ReadChoiceField<List<ItemBase>>(choiceOwner, "UnlockItems") : null;
            string unlockItem = unlockItems != null && ui.Level >= 0 && ui.Level < unlockItems.Count &&
                unlockItems[ui.Level] != null ? unlockItems[ui.Level].itemkey : null;
            try
            {
                CampActions.MistCompletionReady.SetValue(ui, false);
                dismiss.Invoke(ui, null);
            }
            catch (Exception ex) { return CampCallFault(before, "BLOODY_MIST_CONTINUE_UNVERIFIED", ex); }
            var result = VerifyTransition(before, "UI_BloodyMistUpComplete dismissal", "BLOODY_MIST_COMPLETION_CLOSED",
                "BLOODY_MIST_CONTINUE_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (WindowActive(ui) || !ReferenceEquals(PlayData.TSavedata, run) ||
                        run == null || run.bMist == null || run.bMist.Level != level) return false;
                    if (level != 3)
                        return CampActions.BloodyMistContinueDestination(latest,
                            () => WorldStateReader.IsCampUiVisible(main), previousWindows, unlockItem, () =>
                            {
                                var unlock = WorldStateReader.ResolveActivePopupRoot() as UnlockWindow;
                                return unlock != null && unlock.GetInstanceID() == latest.eventOutcomeWindowInstanceId &&
                                    unlock.isitem != null ? unlock.isitem.itemkey : null;
                            });
                    var choice = WorldStateReader.FindActive<SelectSkillList>();
                    return latest.sceneMode == "select_skill" && latest.selectSkill != null &&
                        latest.selectSkill.options.Count == 2 && choice != null && !ReferenceEquals(choice, previousChoice) &&
                        BloodyMistChoiceOwnedBy(latest.selectSkill, choiceOwner);
                }, new List<string> { "completion_closed", level == 3 ? "bound_level_3_choice_opened" : "camp_restored_or_bound_unlock_opened" });
            result.frameSignal = () => !WindowActive(ui) ? WithForeground((object)true) : null;
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecCampOpen(WorldSnapshotDto before)
        {
            Camp camp;
            EventObject entrance = CampActions.ReadCampEntrance(before, out camp);
            if (entrance == null)
                return WorldTriggerResult.Reject(409, "CAMP_ENTRANCE_UNAVAILABLE", "The camp entrance must be the current native interaction target.", before);

            bool reopening = camp.CampEnd;
            CampUI previous = camp.UIObject;
            try { entrance.EventTrigger(); }
            catch (Exception ex) { return CampCallFault(before, "CAMP_OPEN_UNVERIFIED", ex); }

            WorldTriggerResult result = VerifyTransition(before, "EventObject.EventTrigger", "CAMP_OPENED", "CAMP_OPEN_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest => latest.sceneMode == "camp" && latest.camp != null && camp != null &&
                    (reopening ? camp.CampEnd : camp.EnableCamp) && !ReferenceEquals(camp.UIObject, previous) &&
                    WorldStateReader.IsCampUiVisible(camp.UIObject) && camp.UIObject.MainCampScript == camp,
                new List<string> { reopening ? "camp_reopened" : "native_camp_enabled", "ui_opened:CampUI" });
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecCampNextStage(WorldSnapshotDto before)
        {
            EventObject exit = CampActions.ReadCampExit(before);
            if (exit == null)
                return WorldTriggerResult.Reject(409, "CAMP_EXIT_UNAVAILABLE", "Walk to the native camp exit. An automatic exit triggers when you reach it.", before);
            var run = PlayData.TSavedata;
            string[] party = CampActions.ReadPartyKeys(run);
            if (party == null || party.Length == 0 || before.party == null || before.party.Any(p => p == null) ||
                !CampActions.PartyMatches(party, before.party.Select(member => member.key)))
                return WorldTriggerResult.Reject(409, "CAMP_EXIT_PARTY_UNAVAILABLE", "The party state cannot verify this camp exit.", before);

            var stage = StageSystem.instance;
            var sourceMap = stage != null ? stage.Map : null;
            if (sourceMap == null)
                return WorldTriggerResult.Reject(409, "CAMP_EXIT_UNAVAILABLE", "The native camp map is unavailable.", before);
            try { exit.EventTrigger(); }
            catch (Exception ex) { return CampCallFault(before, "CAMP_EXIT_UNVERIFIED", ex); }

            WorldTriggerResult result = VerifyTransition(before, "EventObject.EventTrigger", "CAMP_NEXT_STAGE_ENTERED", "CAMP_EXIT_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest => ReferenceEquals(PlayData.TSavedata, run) &&
                    StageSystem.instance != null && !ReferenceEquals(StageSystem.instance.Map, sourceMap) &&
                    CampExitFieldReady(before, latest) && CampActions.PartyMatches(party, latest.party == null ? null : latest.party.Select(member => member == null ? null : member.key)),
                new List<string> { "left_camp", "arrived_on_new_field", "party_preserved" });
            var verify = result.customSettleEvaluator;
            result.customSettleEvaluator = (latest, deadline) =>
            {
                if (latest != null && latest.sessionId == before.sessionId && latest.sequence > before.sequence &&
                    latest.sceneMode == "dialogue" && latest.dialogue != null && ReferenceEquals(PlayData.TSavedata, run) &&
                    latest.overworld != null && latest.overworld.stageKey == before.overworld.stageKey &&
                    CampActions.PartyMatches(party, CampActions.ReadPartyKeys(run)) && IsCampExitDialogue(run.StageNum))
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "CAMP_EXIT_DIALOGUE_READY",
                        "Opened the native camp exit dialogue.", result.detail, "DialogueUI", "CAMP_EXIT_DIALOGUE_READY");
                return verify(latest, deadline);
            };
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecCampRecruitSelect(WorldSnapshotDto before, CommandPayload payload)
        {
            CharSelect_CampUI ui = WorldStateReader.FindActive<CharSelect_CampUI>();
            if (before.sceneMode != "camp_recruit" || !CampActions.CanUseRecruitUi(ui))
                return WorldTriggerResult.Reject(409, "CAMP_RECRUIT_NOT_ACTIVE", "Recruitment selection is not active.", before);
            if (payload == null || (string.IsNullOrEmpty(payload.characterKey) && !payload.optionIndex.HasValue))
                return WorldTriggerResult.Reject(400, "MISSING_CHARACTER_KEY", "payload.characterKey or payload.optionIndex is required.", before);

            CampRecruitCharacterDto offered = CampActions.ResolveCandidate(before.campRecruit, payload);
            CampRecruitCharacterDto current = CampActions.ResolveCandidate(CampActions.ReadRecruit(ui), payload);
            if (offered == null || current == null || offered.key != current.key || offered.index != current.index)
                return WorldTriggerResult.Reject(409, "CAMP_RECRUIT_CANDIDATE_UNAVAILABLE", "The selection does not match a displayed recruitment candidate.", before);

            Camp camp = ui.Main;
            string key = current.key;
            TempSaveData run = PlayData.TSavedata;
            string[] roster = CampActions.ReadPartyKeys(run);
            if (roster == null || roster.Length >= 4 || roster.Contains(key))
                return WorldTriggerResult.Reject(409, "CAMP_RECRUIT_PARTY_UNAVAILABLE", "The party cannot accept the selected candidate.", before);

            CharacterDocument card = ui.CharList[current.index];
            bool openedByCommand = !ui.RecruitWindow.activeInHierarchy;
            if (openedByCommand)
            {
                try
                {
                    // The same rotation used by keyboard input synchronously updates the focused
                    // document, selected key and preview. Only the centered card accepts a click.
                    for (int turn = 0; turn < ui.CharList.Count && card.Index != 0; turn++)
                        ui.SetListNextTr();
                    card.OnPointerClick();
                }
                catch (Exception ex) { return CampCallFault(before, "CAMP_RECRUIT_SELECTION_UNVERIFIED", ex); }
            }

            // RecruitWindowOn dispatches the gamepad confirmation layout after three frames.
            int confirmationFrame = Time.frameCount + (openedByCommand ? (GamepadManager.IsPad ? 4 : 1) : 0);
            bool applied = false;
            WorldTriggerResult result = VerifyTransition(before, "CharacterDocument.OnPointerClick + CharSelect_CampUI.Apply",
                "CAMP_RECRUIT_SELECTED", "CAMP_RECRUIT_SELECTION_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT",
                latest => applied && latest.sceneMode == "camp" && !WindowActive(ui) && camp != null && camp.NewParty != null &&
                    camp.NewParty.Key == key && ReferenceEquals(PlayData.TSavedata, run) && !camp.PartyAdded &&
                    CampActions.PartyMatches(roster, CampActions.ReadPartyKeys(run)) &&
                    WorldStateReader.IsCampUiVisible(camp.UIObject) && camp.UIObject.MainCampScript == camp,
                new List<string> { "camp_recruit=" + key, "recruit_registered_for_camp_exit:" + key });
            var verify = result.customSettleEvaluator;
            result.customSettleEvaluator = (latest, timedOut) =>
            {
                if (!timedOut && !applied && latest != null && WorldStateReader.IsValidStateHash(latest.stateHash) &&
                    latest.sceneMode == "camp_recruit" && latest.campRecruit != null &&
                    latest.campRecruit.recruitWindowOpen && latest.campRecruit.selectedKey == key &&
                    Time.frameCount >= confirmationFrame && CampActions.CanConfirmRecruit(ui, card) &&
                    ReferenceEquals(WorldStateReader.FindActive<CharSelect_CampUI>(), ui) &&
                    ReferenceEquals(PlayData.TSavedata, run) && CampActions.PartyMatches(roster, CampActions.ReadPartyKeys(run)))
                {
                    try
                    {
                        applied = true;
                        ui.Apply();
                    }
                    catch (Exception ex)
                    {
                        CustomSettleDecision unknown = CustomSettleDecision.Unknown(500, "CAMP_RECRUIT_SELECTION_UNVERIFIED",
                            "The native recruit confirmation may have changed game state: " + ex.GetType().Name,
                            "CAMP_RECRUIT_SELECTION_UNVERIFIED", "CharSelect_CampUI.Apply");
                        unknown.riskTier = "IRREVERSIBLE";
                        unknown.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
                        return unknown;
                    }
                }
                return verify(latest, timedOut);
            };
            return result;
        }

        private WorldTriggerResult ExecCampRecruitCancel(WorldSnapshotDto before)
        {
            CharSelect_CampUI ui = WorldStateReader.FindActive<CharSelect_CampUI>();
            if (!CampActions.CanUseRecruitUi(ui) || !ui.RecruitWindow.activeInHierarchy)
                return WorldTriggerResult.Reject(409, "CAMP_RECRUIT_CONFIRMATION_NOT_ACTIVE", "Recruitment confirmation is not active.", before);
            try { ui.RecruitWindowOff(); }
            catch (Exception ex) { return CampCallFault(before, "UI_CANCEL_UNVERIFIED", ex); }
            return VerifyTransition(before, "CharSelect_CampUI.RecruitWindowOff", "UI_CANCELLED", "UI_CANCEL_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest => WindowActive(ui) && latest.sceneMode == "camp_recruit" && latest.campRecruit != null &&
                    !latest.campRecruit.recruitWindowOpen,
                new List<string> { "recruit_confirmation_closed" });
        }

        private WorldTriggerResult LeaveCamp(WorldSnapshotDto before, CampUI ui)
        {
            Camp camp = ui.MainCampScript;
            TempSaveData run = PlayData.TSavedata;
            string[] party = CampActions.ReadPartyKeys(run);
            bool requiresEndCoroutine = !camp.CampEnd;
            bool recruitPending = camp.NewParty != null && !camp.PartyAdded;
            string recruitKey = recruitPending ? camp.NewParty.Key : null;
            if (party == null || before.party == null || before.party.Any(member => member == null) ||
                !CampActions.PartyMatches(party, before.party.Select(member => member.key)) ||
                (recruitPending && (string.IsNullOrEmpty(recruitKey) || party.Contains(recruitKey))))
                return WorldTriggerResult.Reject(409, "CAMP_EXIT_PARTY_UNAVAILABLE", "The party state cannot verify this camp exit.", before);

            int maxMembers = run.NowMaxMemberNum;
            string stageKey = before.overworld != null ? before.overworld.stageKey : null;
            // CampUI.InputKeyAction dispatches Escape to HealButton, which runs the native exit coroutine.
            // NewPartyadd can leave the new member's PassiveUnlock open after the field is restored.
            try { ui.HealButton(); }
            catch (Exception ex) { return CampCallFault(before, "CAMP_LEAVE_UNVERIFIED", ex); }

            var facts = new List<string> { "ui_closed:CampUI" };
            if (recruitPending) facts.Add("recruit_joined_party:" + recruitKey);
            var result = VerifyTransition(before, "CampUI.HealButton", "CAMP_LEFT", "CAMP_LEAVE_UNVERIFIED",
                recruitPending ? "IRREVERSIBLE" : "REVERSIBLE",
                recruitPending ? "DO_NOT_RETRY_SAME_INTENT" : "REOBSERVE_AND_DECIDE",
                latest =>
                {
                    if (!CampActions.IsCampLeaveScene(latest, stageKey, recruitPending) ||
                        camp == null || !camp.CampEnd || camp.EnableCamp || WorldStateReader.IsCampUiVisible(ui) ||
                        !ReferenceEquals(PlayData.TSavedata, run)) return false;
                    EventObject entrance = camp.GetComponent<EventObject>();
                    if (requiresEndCoroutine && (entrance == null || entrance.BUseless)) return false;
                    string[] after = CampActions.ReadPartyKeys(run);
                    if (!recruitPending) return CampActions.PartyMatches(party, after);
                    return camp.PartyAdded && run.NowMaxMemberNum == maxMembers + 1 &&
                        CampActions.RecruitAdded(party, after, recruitKey) &&
                        CampActions.RecruitAdded(party, latest.party == null ? null : latest.party.Select(member => member == null ? null : member.key), recruitKey);
                }, facts);
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private static WorldTriggerResult CampCallFault(WorldSnapshotDto before, string code, Exception error)
        {
            return WorldTriggerResult.OutcomeUnknown(500, code,
                "The native camp operation may have changed game state: " + error.GetType().Name, before);
        }
    }
}
