using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Settle = ChronoArkGameBridge.WorldActionExecutor.CustomSettleDecision;

namespace ChronoArkGameBridge
{
    internal static class EndgameTrueEndingActions
    {
        internal const string UnknownSpaceKey = "MasterMap";
        internal const string AfterMasterKey = "MasterMap_LastBattleAfter1";
        internal const string AzarQueue = "LBossFirst_Queue";
        internal const string AzarKey = "LBossFirst";
        internal const string MasterQueue = "LastBoss_MasterBattle_1";
        internal const string FinalStoryQueue = "LastBoss_MasterBattle_2_StoryOnly";

        internal const string NecklaceOpen = "endgame_necklace_open";
        internal const string NecklaceSubmit = "endgame_necklace_submit";
        internal const string PortalEnter = "endgame_master_portal_enter";
        internal const string EndingChoose = "endgame_ending_choose";

        internal static bool IsCommand(string command)
        {
            return command == NecklaceOpen || command == NecklaceSubmit || command == PortalEnter || command == EndingChoose;
        }

        internal static bool VisibleUi(Component component)
        {
            if (component == null || !component.gameObject.activeInHierarchy ||
                component is Behaviour && !((Behaviour)component).isActiveAndEnabled) return false;
            var graphic = component as UnityEngine.UI.Graphic;
            return (graphic == null || (!graphic.canvasRenderer.cull && graphic.color.a > 0.01f)) &&
                GiftItemActions.Visible(component.transform);
        }

        internal static bool VisibleFieldObject(GameObject obj)
        {
            if (obj == null || !obj.activeInHierarchy) return false;
            var field = FieldSystem.instance;
            var camera = field != null ? field.MainCamera : null;
            if (camera == null || !camera.isActiveAndEnabled) return false;
            return obj.GetComponentsInChildren<SpriteRenderer>(false).Any(sprite =>
            {
                if (!EndgameSanctuaryActions.HasSprite(sprite) || !sprite.isVisible ||
                    (camera.cullingMask & (1 << sprite.gameObject.layer)) == 0) return false;
                var pos = camera.WorldToViewportPoint(sprite.bounds.center);
                return pos.z >= camera.nearClipPlane && pos.z <= camera.farClipPlane &&
                    pos.x >= 0 && pos.x <= 1 && pos.y >= 0 && pos.y <= 1;
            });
        }

        internal static bool VisibleEvent(Component component)
        {
            var source = component as EventObject;
            var eventScript = component as BaseEventObject;
            if (source == null && eventScript != null) source = eventScript.MyEventObj;
            if (component == null) return false;
            if (VisibleFieldObject(source != null && source.MainObject != null ? source.MainObject : component.gameObject))
                return true;
            var field = FieldSystem.instance;
            var player = field != null ? field.Playercontrol : null;
            return source != null && player != null && player.Coll != null &&
                player.Coll.GetComponent<EventObject>() == source && WorldStateReader.ReadFieldInteractionPrompt(field) != null;
        }

        internal sealed class CampRouteDto
        {
            public bool necklaceAltarVisible;
            public bool masterPortalReady;
        }

        internal static bool IsTrueEndingCampStage(string stageKey)
        {
            return stageKey == "Stage3_Camp" || stageKey == "Stage4_Camp";
        }

        internal static bool IsTrueEndingCampFrame(EndgameFrame frame)
        {
            return frame != null && frame.Map != null && IsTrueEndingCampStage(frame.MapKey);
        }

        internal static Camp ReadCamp(EndgameFrame frame)
        {
            if (!IsTrueEndingCampFrame(frame)) return null;
            var camps = UnityEngine.Object.FindObjectsOfType<Camp>().Where(camp => camp != null &&
                camp.isActiveAndEnabled && (camp.UseNecklaceObj != null || camp.MasterMapPortal != null)).Take(2).ToArray();
            return camps.Length == 1 ? camps[0] : null;
        }

        internal static UseNecklace ReadAltar(Camp camp)
        {
            return camp != null && camp.UseNecklaceObj != null
                ? camp.UseNecklaceObj.GetComponentInChildren<UseNecklace>(true) : null;
        }

        internal static bool PortalVisible(Camp camp)
        {
            return camp != null && VisibleFieldObject(camp.MasterMapPortal);
        }

        internal static bool PortalTarget(Camp camp, EventObject source)
        {
            return camp != null && camp.MasterMapPortal != null && source != null &&
                (source.gameObject == camp.MasterMapPortal || source.transform.IsChildOf(camp.MasterMapPortal.transform) ||
                    source.MainObject == camp.MasterMapPortal) && HasInteraction(source, camp, "NextMap_Master");
        }

        internal static MasterSDMap ReadUnknownSpaceLocation(StageMapChange map, string key)
        {
            if (key != UnknownSpaceKey || map == null) return null;
            var parent = map.GetComponentInParent<MasterSDMap>();
            return parent != null ? parent : map.GetComponentInChildren<MasterSDMap>();
        }

        // GoMasterFinal3DMap_LastBattleAfter(1) hides the player and activates
        // Story2 directly. No walkable map is published before that dialogue.
        internal static bool ActivePostMasterStory(TempSaveData run)
        {
            var field = FieldSystem.instance;
            var map = field != null ? field.NowMap : null;
            if (run == null || run.NowStageMapKey != AfterMasterKey || map == null ||
                !map.gameObject.activeInHierarchy) return false;
            var story = map.GetComponent<MasterFinalMap_Dialogue_LastBattleAfter>();
            var ui = WorldStateReader.FindActiveDialogue();
            return story != null && story.isActiveAndEnabled && story.StoryNum == 1 &&
                story.Story2 != null && ui != null && ui.isActiveAndEnabled &&
                ui._currentDialogue == story.Story2;
        }

        internal static bool HasEndingOwner(DialogueUI ui)
        {
            return ui != null && ui._currentDialogue != null &&
                ui._currentDialogue.GetComponent<EndingChoiceScript>() != null;
        }

        internal static EndingChoices ReadEndingChoices(DialogueUI ui)
        {
            return HasEndingOwner(ui) ? ReadEndingChoices(ui,
                ui._currentDialogue.GetComponent<EndingChoiceScript>(), VisibleUi) : null;
        }

        // Consult the bound queue before the ordinary reward classifier, even during
        // a cutscene when the boss, phase and battle HUD cannot be read.
        internal static bool UsesScriptedVictory(string boundQueue)
        {
            return boundQueue == AzarQueue || IsProgramMasterQueue(boundQueue);
        }

        internal static bool IsProgramMasterQueue(string queue)
        {
            return queue == MasterQueue || queue == FinalStoryQueue;
        }

        internal static bool IsNecklace(string key)
        {
            return key == "LucysNecklace" || key == "LucysNecklace2" ||
                key == "LucysNecklace3" || key == "LucysNecklace4";
        }

        internal sealed class NecklaceDto
        {
            public List<int> eligibleInventorySlots = new List<int>();
            public bool canSubmit;
        }

        internal static NecklaceDto DescribeNecklaces(List<ItemBase> bag, IEnumerable<WorldItemDto> visibleItems, bool canSubmit)
        {
            if (bag == null || visibleItems == null) return null;
            var dto = new NecklaceDto();
            foreach (var row in visibleItems)
            {
                if (row == null || !row.identified || row.index < 0 || row.index >= bag.Count ||
                    dto.eligibleInventorySlots.Contains(row.index)) continue;
                ItemBase item = bag[row.index];
                if (item is Item_Active && item.itemkey == row.key && IsNecklace(row.key) && item.StackCount == 1 &&
                    CampAnvilActions.Occurrences(bag, item) == 1) dto.eligibleInventorySlots.Add(row.index);
            }
            dto.canSubmit = canSubmit && dto.eligibleInventorySlots.Count != 0;
            return dto;
        }

        internal static bool IsBoundAltar(EndgameFrame frame, Camp camp, UseNecklace altar,
            Func<Component, bool> visible)
        {
            return IsTrueEndingCampFrame(frame) &&
                camp != null && camp.isActiveAndEnabled && altar != null && altar.isActiveAndEnabled &&
                altar.Main == camp && altar.MyEventObj != null && !altar.MyEventObj.BUseless && visible(altar) &&
                camp.MasterMapPortal != null && !camp.MasterMapPortal.activeInHierarchy;
        }

        internal sealed class AltarProbe
        {
            private readonly EndgameFrameBinding frame;
            private readonly object altar;

            private AltarProbe(EndgameFrameBinding frame, object altar)
            {
                this.frame = frame;
                this.altar = altar;
            }

            internal static AltarProbe TryOpen(EndgameFrame before, Camp camp, UseNecklace altar,
                Func<Component, bool> visible, Func<bool> canInteractHere, Func<UseNecklaceUI> visibleUi)
            {
                if (!IsBoundAltar(before, camp, altar, visible)) return null;
                return TryOpen(before, altar, canInteractHere, () => visibleUi() != null, altar.EventOn);
            }

            internal static AltarProbe TryOpen(EndgameFrame before, object boundAltar,
                Func<bool> canInteractHere, Func<bool> windowAlreadyOpen, Action open)
            {
                var frame = new EndgameFrameBinding(before);
                if (!frame.Valid || !before.Ready || !IsTrueEndingCampFrame(before) || boundAltar == null ||
                    !canInteractHere() || windowAlreadyOpen()) return null;
                var probe = new AltarProbe(frame, boundAltar);
                open();
                return probe;
            }

            internal Settle Evaluate(EndgameFrame after, UseNecklaceUI visibleUi, bool deadline)
            {
                return EvaluateVisibleOwner(after, OwnsNecklaceUi(altar as UseNecklace, visibleUi) ? visibleUi.Main : null, deadline);
            }

            internal Settle EvaluateVisibleOwner(EndgameFrame after, object visibleUiOwner, bool deadline)
            {
                if (frame.Matches(after, true) && ReferenceEquals(altar, visibleUiOwner))
                    return EndgameFrameBinding.Verified("NECKLACE_ALTAR_READY", "The camp altar opened its necklace window.", "use_necklace");
                return EndgameFrameBinding.Pending(deadline, "NECKLACE_ALTAR_UNVERIFIED", "The bound necklace window was not verified.");
            }
        }

        private static bool OwnsNecklaceUi(UseNecklace altar, UseNecklaceUI ui)
        {
            return altar != null && ui != null && ui.isActiveAndEnabled && ui.Main == altar &&
                ui.MyInven != null && ui.MyInven.Main == ui;
        }

        internal static NecklaceDto ReadNecklaceUi(EndgameFrame frame, Camp camp, UseNecklace altar, UseNecklaceUI ui,
            InventoryManager inventory, IEnumerable<WorldItemDto> visibleItems, Func<Component, bool> visible)
        {
            if (!IsTrueEndingCampFrame(frame) || camp == null || !camp.isActiveAndEnabled || altar == null || altar.Main != camp ||
                !OwnsNecklaceUi(altar, ui) || !visible(ui) || inventory == null ||
                !(frame.Run is TempSaveData) || !ReferenceEquals(((TempSaveData)frame.Run).Inventory, inventory.InventoryItems) ||
                ReferenceEquals(inventory, ui.MyInven)) return null;
            if (inventory.InventoryItems == null) return null;
            return DescribeNecklaces(inventory.InventoryItems, visibleItems.Where(row => row != null &&
                row.index >= 0 && row.index < inventory.InventoryItems.Count && inventory.InventoryItems[row.index] != null &&
                ReferenceEquals(inventory.InventoryItems[row.index].MyManager, inventory)),
                MoveNecklace != null && CanSubmitNecklace(camp, ui) && ui.MyInven.InventoryItems != null &&
                !ui.MyInven.InventoryItems.Any(item => item != null));
        }

        internal static bool CanCancelNecklace(UseNecklaceUI ui)
        {
            return ui != null && UIManager.NowActiveUI == ui && VisibleUi(ui) && !ui.DontDestroy &&
                ui.CancelBtn != null && ui.CancelBtn.isActiveAndEnabled && ui.CancelBtn.IsInteractable();
        }

        private static bool CanSubmitNecklace(Camp camp, UseNecklaceUI ui)
        {
            return UIManager.NowActiveUI == ui && camp.MasterMapPortal != null && !camp.MasterMapPortal.activeInHierarchy &&
                !ui.NecklaceApply && !ui.DontDestroy &&
                ui.CancelBtn != null && ui.CancelBtn.isActiveAndEnabled && ui.CancelBtn.IsInteractable();
        }

        internal sealed class NecklaceProbe
        {
            private readonly EndgameFrameBinding frame;
            private readonly object ui, portal;
            private readonly List<ItemBase> bag;
            private readonly ItemBase necklace;
            private bool applied;

            private NecklaceProbe(EndgameFrameBinding frame, object ui, object portal, List<ItemBase> bag, ItemBase necklace)
            {
                this.frame = frame;
                this.ui = ui;
                this.portal = portal;
                this.bag = bag;
                this.necklace = necklace;
            }

            internal static NecklaceProbe TrySubmit(EndgameFrame before, NecklaceDto dto, object ui, object portal,
                List<ItemBase> bag, int index, string visibleKey, Func<ItemBase, bool> stillBound, Action<ItemBase> submit)
            {
                var frame = new EndgameFrameBinding(before);
                if (!frame.Valid || !before.Ready || !IsTrueEndingCampFrame(before) || dto == null ||
                    !dto.canSubmit || !dto.eligibleInventorySlots.Contains(index) || ui == null || portal == null ||
                    bag == null || index < 0 || index >= bag.Count) return null;
                var item = bag[index];
                if (!(item is Item_Active) || item.itemkey != visibleKey || !IsNecklace(visibleKey) ||
                    item.StackCount != 1 || CampAnvilActions.Occurrences(bag, item) != 1 || !stillBound(item)) return null;
                var probe = new NecklaceProbe(frame, ui, portal, bag, item);
                submit(item);
                return probe;
            }

            // Co_Apply hides and destroys the altar UI. It does not clear its temporary item list.
            // Observe the item in that exact list and the applied flag before the UI is destroyed.
            internal void ObserveApplied(object nativeUi, IEnumerable<ItemBase> staged, bool necklaceApplied)
            {
                if (ReferenceEquals(ui, nativeUi) && necklaceApplied && staged != null &&
                    CampAnvilActions.Occurrences(staged, necklace) == 1) applied = true;
            }

            internal Settle Evaluate(EndgameFrame after, List<ItemBase> liveBag, object activePortal,
                bool altarSpent, bool windowClosed, bool deadline)
            {
                if (applied && frame.Matches(after, true) && after.Ready && ReferenceEquals(bag, liveBag) &&
                    CampAnvilActions.Occurrences(bag, necklace) == 0 && ReferenceEquals(portal, activePortal) &&
                    altarSpent && windowClosed)
                    return EndgameFrameBinding.Verified("NECKLACE_PORTAL_ACTIVATED", "The altar accepted the necklace and activated its portal.");
                return EndgameFrameBinding.Pending(deadline, "NECKLACE_SUBMISSION_UNVERIFIED",
                    "The selected necklace and the bound portal could not both be verified.");
            }
        }

        private static readonly MethodInfo MoveNecklace = typeof(UseNecklaceUI).GetMethod("MoveItem",
            BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(ItemBase) }, null);

        internal static NecklaceProbe SubmitNecklace(EndgameFrame before, NecklaceDto dto, Camp camp,
            UseNecklace altar, UseNecklaceUI ui, InventoryManager inventory, int index, string visibleKey,
            Func<Component, bool> visible)
        {
            if (MoveNecklace == null || camp == null || altar == null || altar.Main != camp || inventory == null ||
                !OwnsNecklaceUi(altar, ui) || !visible(ui) || !CanSubmitNecklace(camp, ui) ||
                ReferenceEquals(inventory, ui.MyInven) || ui.MyInven.InventoryItems == null ||
                ui.MyInven.InventoryItems.Any(item => item != null)) return null;
            // This is the same handler installed by Start for native gamepad item selection.
            // It removes the bag item, creates the altar inventory and starts the On animation.
            return NecklaceProbe.TrySubmit(before, dto, ui, camp.MasterMapPortal, inventory.InventoryItems, index,
                visibleKey, item => ReferenceEquals(item.MyManager, inventory),
                item => MoveNecklace.Invoke(ui, new object[] { item }));
        }

        internal static void ObserveNecklaceApplied(NecklaceProbe probe, UseNecklaceUI ui)
        {
            if (probe != null && ui != null && ui.MyInven != null)
                probe.ObserveApplied(ui, ui.MyInven.InventoryItems, ui.NecklaceApply);
        }

        internal sealed class PortalProbe
        {
            private readonly EndgameFrameBinding frame;

            private PortalProbe(EndgameFrameBinding frame) { this.frame = frame; }

            internal static PortalProbe TryEnter(EndgameFrame before, object portal, bool visible,
                Func<bool> canInteractHere, Action enter)
            {
                var frame = new EndgameFrameBinding(before);
                if (!frame.Valid || !before.Ready || !IsTrueEndingCampFrame(before) ||
                    portal == null || !visible || !canInteractHere()) return null;
                var probe = new PortalProbe(frame);
                enter();
                return probe;
            }

            internal Settle Evaluate(EndgameFrame after, bool unknownSpaceMapActive, bool deadline)
            {
                if (frame.Matches(after, false) && after.Ready && after.MapKey == UnknownSpaceKey && after.Map != null &&
                    !ReferenceEquals(frame.Map, after.Map) && unknownSpaceMapActive)
                    return EndgameFrameBinding.Verified("UNKNOWN_SPACE_ENTERED", "The camp portal reached the active Unknown Space map.");
                return EndgameFrameBinding.Pending(deadline, "UNKNOWN_SPACE_ENTRY_UNVERIFIED",
                    "The active Unknown Space map was not verified.");
            }
        }

        internal static PortalProbe EnterPortal(EndgameFrame before, Camp camp, GameObject portal,
            Func<GameObject, bool> visible, Func<bool> canInteractHere)
        {
            if (camp == null || !camp.isActiveAndEnabled || portal == null || camp.MasterMapPortal != portal ||
                !portal.activeInHierarchy) return null;
            return PortalProbe.TryEnter(before, portal, visible(portal), canInteractHere, camp.NextMap_Master);
        }

        internal static bool IsUnknownSpaceMap(StageMapChange map, MasterSDMap location, string nativeSaveMapKey)
        {
            return nativeSaveMapKey == UnknownSpaceKey && map != null && map.isActiveAndEnabled &&
                location != null && location.isActiveAndEnabled &&
                (location.gameObject == map.gameObject || location.transform.IsChildOf(map.transform) ||
                    map.transform.IsChildOf(location.transform));
        }

        internal static Settle EvaluatePortalMemory(EndgameFrameBinding frame, EndgameFrame after, bool boundMemoryVisible)
        {
            return boundMemoryVisible && frame.Matches(after, true)
                ? EndgameFrameBinding.Verified("MASTER_PORTAL_DIALOGUE_READY", "The camp portal started its memory dialogue.", "dialogue")
                : null;
        }

        internal enum MasterScene { Other, Loading, Walkable, Cutscene }

        internal static bool ProgramMasterField(string key)
        {
            return key == "MasterMap2" || key == "MasterMap3";
        }

        internal static Behaviour ProgramMasterOwner(StageMapChange map, string key)
        {
            if (map == null) return null;
            if (key == "MasterMap2") return map.GetComponentInChildren<MasterSDMap2>();
            if (key == "MasterMap3") return map.GetComponentInChildren<MasterSDMap3>();
            return null;
        }

        // GoMasterFinal3DMap_2 replaces NowMap without changing NowStageMapKey.
        // BattleStartCo hides FieldMap, so only the battle callback may bind an inactive child.
        internal static Behaviour ProgramMasterStoryOwner(StageMapChange map, string key, bool inBattle)
        {
            if (map == null || (!inBattle && !map.isActiveAndEnabled)) return null;
            if (key == "MasterMap2") return map.GetComponentInChildren<MasterFinalMap_Dialogue_LastBattleAfter>(inBattle);
            if (key == "MasterMap3") return map.GetComponentInChildren<MasterMapFinal_StoryOnly2>(inBattle);
            return null;
        }

        internal static MasterScene ReadMasterScene(StageMapChange map, string key)
        {
            Behaviour owner = null;
            if (map != null && map.isActiveAndEnabled)
            {
                if (ProgramMasterField(key))
                {
                    owner = ProgramMasterStoryOwner(map, key, false);
                    if (owner == null) owner = ProgramMasterOwner(map, key);
                }
                else if (key == UnknownSpaceKey)
                {
                    owner = map.GetComponentInChildren<MasterMap_Dialogue>();
                    if (owner == null) owner = ReadUnknownSpaceLocation(map, key);
                }
            }
            return ClassifyMasterScene(key, owner != null && owner.isActiveAndEnabled ? owner.GetType() : null);
        }

        internal static MasterScene ClassifyMasterScene(string key, Type activeOwner)
        {
            if (key == UnknownSpaceKey)
            {
                if (activeOwner == typeof(MasterMap_Dialogue)) return MasterScene.Cutscene;
                return activeOwner == typeof(MasterSDMap) ? MasterScene.Walkable : MasterScene.Loading;
            }
            // During gaps between story dialogues the field still reports
            // GameStarted, but there is no Ark and no new investigation to start.
            if (key == AfterMasterKey || key == "MasterMap_PMFirstSee" || key == "MasterMapEnding")
                return MasterScene.Cutscene;
            if (ProgramMasterField(key))
            {
                var story = key == "MasterMap2" ? typeof(MasterFinalMap_Dialogue_LastBattleAfter) : typeof(MasterMapFinal_StoryOnly2);
                if (activeOwner == story) return MasterScene.Cutscene;
                var expected = key == "MasterMap2" ? typeof(MasterSDMap2) : typeof(MasterSDMap3);
                return activeOwner == expected ? MasterScene.Walkable : MasterScene.Loading;
            }
            return MasterScene.Other;
        }

        internal static Collider2D MasterTrigger(StageMapChange map, string key)
        {
            if (ReadMasterScene(map, key) != MasterScene.Walkable)
                return null;
            Component owner = key == UnknownSpaceKey ? (Component)ReadUnknownSpaceLocation(map, key) :
                ProgramMasterOwner(map, key);
            foreach (var source in owner.GetComponentsInChildren<EventObject>())
            {
                if (!source.isActiveAndEnabled || !source.Collision || source.BUseless || source.Stop ||
                    source.Lock || source.Monster || !source.CompareTag("EventObject") ||
                    !HasInteraction(source, owner, key == UnknownSpaceKey ? "GoMasterMap" : "CollisionActive")) continue;
                var trigger = source.GetComponent<Collider2D>();
                if (trigger != null && trigger.isActiveAndEnabled && trigger.isTrigger) return trigger;
            }
            return null;
        }

        internal static bool ProgramMasterStoryBound(string key, Behaviour owner, string scene, Dialogue current)
        {
            if (!ProgramMasterField(key) || ReferenceEquals(owner, null) ||
                ClassifyMasterScene(key, owner.GetType()) != MasterScene.Cutscene)
                return false;
            var final = owner as MasterMapFinal_StoryOnly2;
            var first = owner as MasterFinalMap_Dialogue_LastBattleAfter;
            if (!ReferenceEquals(first, null) && first.StoryNum != 0) return false;
            var main = !ReferenceEquals(final, null) ? final.MainDialogue : first.Story1;
            return !ReferenceEquals(main, null) && (scene != "dialogue" || ReferenceEquals(main, current));
        }

        internal static string BoundProgramMasterQueue(string queue, object owner, Delegate callback)
        {
            if (owner == null || callback == null || !ReferenceEquals(callback.Target, owner) ||
                callback.GetInvocationList().Length != 1) return null;
            if (queue == MasterQueue && (owner is MasterSDMap2 || owner is MasterSDMap3) &&
                callback.Method.Name == "BattleAfterDel") return queue;
            if (queue == FinalStoryQueue && owner is MasterMapFinal_StoryOnly2 &&
                callback.Method.Name == "BattleAfterDialogue") return queue;
            return null;
        }

        internal static Settle EvaluateProgramMaster(EndgameFrameBinding binding, EndgameFrame after,
            string scene, string boundQueue, bool storyMap, bool deadline)
        {
            if (ProgramMasterField(binding.MapKey) && binding.Map != null && binding.Matches(after, false) &&
                after.MapKey == binding.MapKey && after.Map != null)
            {
                bool sameMap = ReferenceEquals(after.Map, binding.Map);
                if (scene == "battle" && ((sameMap && boundQueue == MasterQueue) ||
                    (!sameMap && binding.MapKey == "MasterMap3" && storyMap && boundQueue == FinalStoryQueue)))
                    return EndgameFrameBinding.Verified("PROGRAM_MASTER_BATTLE_STARTED", "Entered the Program Master battle.");
                if (!sameMap && storyMap && (scene == "master_cutscene" || scene == "dialogue"))
                    return EndgameFrameBinding.Verified("PROGRAM_MASTER_STORY_STARTED", "Entered the Program Master story.",
                        scene == "dialogue" ? "dialogue" : null);
            }
            return EndgameFrameBinding.Pending(deadline, "PROGRAM_MASTER_ENTRY_UNVERIFIED", "Program Master entry was not verified.");
        }

        internal sealed class UnknownSpaceDto
        {
            public bool specialShopVisible;
            public bool entranceVisible;
            public int visibleChests;
        }

        internal static UnknownSpaceDto ReadUnknownSpace(StageMapChange map, MasterSDMap location,
            string nativeSaveMapKey, IEnumerable<StageChest> chests, Func<Component, bool> visible)
        {
            if (!IsUnknownSpaceMap(map, location, nativeSaveMapKey)) return null;
            var shop = location.specialStore;
            var shopEvent = shop != null ? shop.MyEventObj : null;
            var chestsOnMap = chests ?? Enumerable.Empty<StageChest>();
            return new UnknownSpaceDto
            {
                specialShopVisible = shop != null && shop.isActiveAndEnabled &&
                    shopEvent != null && shopEvent.isActiveAndEnabled && !shopEvent.BUseless && visible(shopEvent) &&
                    HasInteraction(shopEvent, shop, "OpenStore"),
                entranceVisible = location.GetComponentsInChildren<EventObject>(false).Any(source =>
                    source.isActiveAndEnabled && !source.BUseless && visible(source) &&
                    HasInteraction(source, location, "GoMasterMap")),
                // The shipped MasterSDMap prefab has no chest. If the active map supplies
                // one, only count its rendered and explicitly bound StageChest interaction.
                visibleChests = chestsOnMap.Where(chest => chest != null && chest.isActiveAndEnabled &&
                    chest.transform.IsChildOf(map.transform) && chest.MyEventObj != null && !chest.MyEventObj.BUseless &&
                    visible(chest.MyEventObj) && HasInteraction(chest.MyEventObj, chest, "Open")).Distinct().Count()
            };
        }

        internal static bool IsBoundUnknownSpaceShop(MasterSDMap location, BuyWindow ui, Func<Component, bool> visible)
        {
            return location != null && location.isActiveAndEnabled && location.specialStore != null &&
                ui != null && ui.isActiveAndEnabled && ui.sMain == location.specialStore && visible(ui);
        }

        internal static Settle EvaluateSpecialStore(EndgameFrameBinding frame, EndgameFrame after,
            MasterSDMap location, BuyWindow opened, BuyWindow current, bool readable, bool deadline)
        {
            if (frame.Matches(after, true) && readable && ReferenceEquals(opened, current) &&
                IsBoundUnknownSpaceShop(location, opened, VisibleUi))
                return EndgameFrameBinding.Verified("UNKNOWN_SPACE_STORE_READY", "The bound special store opened.", "store");
            return EndgameFrameBinding.Pending(deadline, "UNKNOWN_SPACE_STORE_UNVERIFIED", "The special store did not become readable.");
        }

        internal static Settle EvaluateMasterEntrance(EndgameFrameBinding frame, EndgameFrame after,
            string scene, bool deadline)
        {
            var field = FieldSystem.instance;
            var current = field != null ? field.NowMap : null;
            return EvaluateMasterEntrance(frame, after, current, ReadMasterScene(current, after != null ? after.MapKey : null),
                scene, deadline);
        }

        internal static Settle EvaluateMasterEntrance(EndgameFrameBinding frame, EndgameFrame after,
            object current, MasterScene destination, string scene, bool deadline)
        {
            if (frame.Matches(after, false) && frame.MapKey == UnknownSpaceKey && after.MapKey == UnknownSpaceKey &&
                current != null && ReferenceEquals(current, after.Map) && !ReferenceEquals(frame.Map, current) &&
                destination == MasterScene.Cutscene &&
                (scene == "master_cutscene" || scene == "dialogue" || scene == "battle"))
                return EndgameFrameBinding.Verified("MASTER_MAP_ENTRANCE_ENTERED", "The entrance reached the Master Map sequence.",
                    scene == "dialogue" ? "dialogue" : null);
            return EndgameFrameBinding.Pending(deadline, "MASTER_MAP_ENTRY_UNVERIFIED", "The Master Map sequence was not verified.");
        }

        internal static bool HasInteraction(EventObject source, Component owner, string method)
        {
            if (source == null || owner == null) return false;
            var save = SaveManager.NowData;
            bool fast = save != null && save.GameOptions.FastMode && source.FastModeObject;
            return HasCallback(fast ? source.TargetEvent_FastMode : source.TargetEvent, owner, method);
        }

        private static bool HasCallback(UnityEngine.Events.UnityEvent callbacks, Component owner, string method)
        {
            if (callbacks == null) return false;
            for (int i = 0; i < callbacks.GetPersistentEventCount(); i++)
                if (callbacks.GetPersistentTarget(i) == owner && callbacks.GetPersistentMethodName(i) == method) return true;
            return false;
        }

        internal sealed class AzarPhaseDto
        {
            public int phase;
        }

        internal static AzarPhaseDto ReadAzarPhase(BattleSystem battle, BattleEnemy boss, B_LBossFirst_P passive,
            Func<SpriteRenderer, bool> rendered)
        {
            if (battle == null || boss == null || passive == null || boss.BattleInfo != battle || passive.BChar != boss ||
                battle.MainQueueData == null || battle.MainQueueData.Key != AzarQueue ||
                boss.Info == null || boss.Info.KeyData != AzarKey) return null;
            var component = boss.MyComponent as C_LastBoss;
            var sprite = boss.Monsmap != null ? boss.Monsmap.MainSprite : null;
            if (component == null || sprite == null || !sprite.enabled || sprite.sprite == null || !rendered(sprite))
                return null;
            var phase2 = component.Phase2 != null ? component.Phase2.GetComponent<SpriteRenderer>() : null;
            var phase3 = component.Phase3 != null ? component.Phase3.GetComponent<SpriteRenderer>() : null;
            if (phase2 == null || phase3 == null || phase2.sprite == null || phase3.sprite == null ||
                phase2.sprite == phase3.sprite) return null;
            // Phase1End2 can already write 2 before Phase2Start swaps the visible sprite.
            int visiblePhase = sprite.sprite == phase3.sprite ? 3 : sprite.sprite == phase2.sprite ? 2 : 1;
            return passive.Phase == visiblePhase ? new AzarPhaseDto { phase = visiblePhase } : null;
        }

        internal static bool IsAzarPhaseDialogue(BattleEnemy boss, DialogueUI ui, Func<Component, bool> visible)
        {
            var component = boss != null ? boss.MyComponent as C_LastBoss : null;
            if (component == null || ui == null || !ui.isActiveAndEnabled || !visible(ui) || ui._currentDialogue == null)
                return false;
            var dialogue = ui._currentDialogue;
            return dialogue == component.Phase1AfterDialogue || dialogue == component.Phase2AfterDialogue ||
                dialogue == component.Phase2AttackDIalogue;
        }

        internal sealed class AzarProbe
        {
            private readonly EndgameFrameBinding frame;
            private readonly object battle, boss;
            private readonly int priorPhase;
            private bool finalDefeat;

            internal AzarProbe(EndgameFrame before, object battle, string queue, object boss, string bossKey, int visiblePhase)
            {
                frame = new EndgameFrameBinding(before);
                if (queue != AzarQueue || bossKey != AzarKey || visiblePhase < 1 || visiblePhase > 3) return;
                this.battle = battle;
                this.boss = boss;
                priorPhase = visiblePhase;
            }

            internal static AzarProbe Bind(EndgameFrame before, BattleSystem battle, BattleEnemy boss,
                B_LBossFirst_P passive, Func<SpriteRenderer, bool> rendered)
            {
                if (!new EndgameFrameBinding(before).Valid) return null;
                var current = ReadAzarPhase(battle, boss, passive, rendered);
                return current != null ? new AzarProbe(before, battle, AzarQueue, boss, AzarKey, current.phase) : null;
            }

            // The integration samples the phase on the exact boss at the native Dead/BattleEndafter path.
            // Phase1End, Phase2Start and Turn keep the same battle and can run dialogue and delays.
            internal void ObserveNativeDefeat(object nativeBattle, object nativeBoss, int phase)
            {
                if (battle != null && boss != null && phase == 3 && ReferenceEquals(battle, nativeBattle) &&
                    ReferenceEquals(boss, nativeBoss)) finalDefeat = true;
            }

            internal void ObserveNativeDefeat(B_LBossFirst_P defeatedPassive)
            {
                if (defeatedPassive == null || defeatedPassive.BChar == null) return;
                ObserveNativeDefeat(defeatedPassive.BChar.BattleInfo, defeatedPassive.BChar, defeatedPassive.Phase);
            }

            // These observations describe the scene. The current command has a separate execution witness.
            internal Settle Evaluate(EndgameFrame after, object activeBattle, object activeBoss, int? visiblePhase,
                bool boundDialogueReady, bool boundPostBattleReady, bool deadline)
            {
                if (battle != null && boss != null && frame.Matches(after, false))
                {
                    if (finalDefeat && boundPostBattleReady &&
                        (activeBattle == null || ReferenceEquals(battle, activeBattle)))
                        return EndgameFrameBinding.Verified("AZAR_BATTLE_VICTORY", "Azar's final phase was defeated and its post-battle sequence is ready.");
                    if (ReferenceEquals(battle, activeBattle) && ReferenceEquals(boss, activeBoss))
                    {
                        if (boundDialogueReady && !finalDefeat)
                            return EndgameFrameBinding.Verified("AZAR_PHASE_DIALOGUE_READY", "Azar's battle continues through a visible dialogue.");
                        if (!finalDefeat && after.Ready && visiblePhase > priorPhase && visiblePhase <= 3)
                            return EndgameFrameBinding.Verified("AZAR_NEXT_PHASE_READY", "Azar's next battle phase is ready.");
                    }
                }
                return EndgameFrameBinding.Pending(deadline, "AZAR_PHASE_OR_VICTORY_UNVERIFIED",
                    "No bound Azar phase or post-battle transition was verified.");
            }
        }

        internal sealed class EndingOptionDto
        {
            public int index;
            public string label;
            public bool interactable;
        }

        internal static EndgameSanctuaryActions.EndingSurface ReadTrueCredits(TrueEndCreditUI credits,
            Func<Component, bool> visible)
        {
            return credits != null && credits.isActiveAndEnabled && visible(credits)
                ? new EndgameSanctuaryActions.EndingSurface { Handle = credits, CreditsFor = EEndingType.TrueEnd }
                : null;
        }

        // Keep native identities within this binding. Only index and rendered label leave the reader.
        internal sealed class ChoiceCandidate
        {
            internal object Owner, Button, Option;
            internal int NativeId = -1;
            internal string Label;
            internal int? Decision;
            internal bool Visible, Interactable;
            internal Action Click;
            internal Func<bool> DispatchObserved;
        }

        internal sealed class EndingChoices
        {
            internal readonly object Window, Owner, Node;
            private readonly ChoiceCandidate[] options;

            private EndingChoices(object window, object owner, ChoiceCandidate[] options, object node)
            {
                Window = window;
                Owner = owner;
                Node = node;
                this.options = options;
            }

            internal static EndingChoices Read(object window, object owner, IEnumerable<ChoiceCandidate> candidates,
                object node = null)
            {
                if (window == null || owner == null || candidates == null) return null;
                var visible = candidates.Where(option => option != null && option.Visible).ToArray();
                if (visible.Length == 0 || visible.Any(option =>
                    !ReferenceEquals(owner, option.Owner) || option.Button == null ||
                    option.Interactable && option.Option == null || string.IsNullOrWhiteSpace(option.Label)) ||
                    visible.GroupBy(option => option.Button).Any(group => group.Count() != 1) ||
                    visible.Where(option => option.Option != null).GroupBy(option => option.Option)
                        .Any(group => group.Count() != 1)) return null;
                return new EndingChoices(window, owner, visible, node);
            }

            internal List<EndingOptionDto> Describe()
            {
                return options.Select((option, index) => new EndingOptionDto
                {
                    index = index, label = option.Label, interactable = option.Interactable && option.Click != null
                }).ToList();
            }

            internal int[] NativeInstances()
            {
                return new[] { ((DialogueUI)Window).GetInstanceID(), ((EndingChoiceScript)Owner).GetInstanceID(),
                    System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Node) }.Concat(options.SelectMany(option => new[]
                {
                    ((ChoiceButton)option.Button).GetInstanceID(),
                    option.Option == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(option.Option),
                    option.NativeId
                })).ToArray();
            }

            internal ChoiceCandidate Bind(EndingChoices latest, int index, string renderedLabel)
            {
                if (latest == null || !ReferenceEquals(Window, latest.Window) || !ReferenceEquals(Owner, latest.Owner) ||
                    !ReferenceEquals(Node, latest.Node) ||
                    options.Length != latest.options.Length || index < 0 || index >= options.Length ||
                    options[index].Label != renderedLabel) return null;
                for (int i = 0; i < options.Length; i++)
                    if (!ReferenceEquals(options[i].Button, latest.options[i].Button) ||
                        !ReferenceEquals(options[i].Option, latest.options[i].Option) ||
                        options[i].NativeId != latest.options[i].NativeId ||
                        options[i].Interactable != latest.options[i].Interactable ||
                        options[i].Label != latest.options[i].Label || options[i].Decision != latest.options[i].Decision)
                        return null;
                var selected = latest.options[index];
                return selected.Interactable && selected.Option != null && selected.Click != null ? selected : null;
            }

            internal bool ContainsOption(object option)
            {
                return options.Any(candidate => ReferenceEquals(candidate.Option, option));
            }
        }

        internal static EndingChoices ReadEndingChoices(DialogueUI ui, EndingChoiceScript owner,
            Func<Component, bool> visible)
        {
            if (owner == null || !owner.isActiveAndEnabled || ui == null || !ui.isActiveAndEnabled ||
                UIManager.inst == null || UIManager.inst.TextDialogue != ui || !ui.IsUseing ||
                !visible(ui) || !ui.UseChoice || !ui.ChoiceStart || ui.NowPrinting ||
                ui.ChoiceLIst == null || !visible(ui.ChoiceLIst) ||
                ui._currentDialogue == null || ui._currentDialogue.gameObject != owner.gameObject) return null;
            // ChoiceObject is the prefab. StartDialogue populates ChoiceLIst from
            // the cached options. GetNodeOptions would run prerequisites again.
            var buttons = WorldStateReader.ReadActiveDialogueChoiceButtons(ui);
            var cache = typeof(DialogueUI).GetField("_currentNodeOptions", BindingFlags.Instance | BindingFlags.NonPublic);
            var node = typeof(Dialogue).GetField("_currentNode", BindingFlags.Instance | BindingFlags.NonPublic);
            var current = cache == null ? null : cache.GetValue(ui) as List<ConversationOption>;
            var ownerNode = node == null ? null : node.GetValue(ui._currentDialogue) as Dialogical.DialogueNode;
            if (current == null || ownerNode == null || ownerNode.options == null) return null;
            var displayed = current.Where(o => o != null && !o.Hidden).ToArray();
            if (displayed.Length != buttons.Count) return null;
            for (int row = 0; row < buttons.Count; row++)
            {
                var option = buttons[row].option;
                var cached = displayed[row];
                // Disable clears the control's option, retaining its label and cached entry.
                if (cached.isDisabled ? option != null : !ReferenceEquals(cached, option)) return null;
                if (cached.id < 0 || cached.id >= ownerNode.options.Count ||
                    ownerNode.options[cached.id] == null) return null;
            }
            return EndingChoices.Read(ui, owner, buttons.Select(button =>
            {
                var option = button.option;
                string postEvent = option != null ? option.postEvent : null;
                return new ChoiceCandidate
                {
                    Owner = button.currentDialogue == ui._currentDialogue ? owner : null,
                    Button = button,
                    Option = option,
                    NativeId = option == null ? -1 : option.id,
                    Label = ReadEndingChoiceLabel(button, visible),
                    Decision = postEvent == "MasterAgree" ? 1 : postEvent == "MasterDisagree" ? 2 : (int?)null,
                    Visible = visible(button) && (option == null || !option.Hidden),
                    Interactable = option != null && button.isActiveAndEnabled && button.MyAni != null && button.transform.parent != null &&
                        button.transform.parent.GetComponent<Animator>() != null &&
                        WorldStateReader.IsDialogueChoiceInteractable(button) && !option.isDisabled &&
                        button.GetComponentsInParent<UnityEngine.UI.Button>().All(control =>
                            visible(control) && control.IsInteractable()) &&
                        button.GetComponentsInParent<CanvasGroup>().All(group => !group.isActiveAndEnabled ||
                            group.interactable && group.blocksRaycasts),
                    Click = button.CallOption,
                    DispatchObserved = () => button != null && button.EndFlag
                };
            }), ownerNode);
        }

        private static string ReadEndingChoiceLabel(ChoiceButton button, Func<Component, bool> visible)
        {
            // StartDialogue assigns the localized label to the instance's text before displaying the list.
            if (button.text != null)
                return visible(button.text) ? WorldStateReader.Clean(button.text.text) : null;
            var labels = button.GetComponentsInChildren<TMPro.TMP_Text>(false).Where(text => visible(text))
                .Select(text => WorldStateReader.Clean(text.text))
                .Concat(button.GetComponentsInChildren<UnityEngine.UI.Text>(false).Where(text => visible(text))
                    .Select(text => WorldStateReader.Clean(text.text)))
                .Where(label => !string.IsNullOrWhiteSpace(label)).Distinct().Take(2).ToArray();
            return labels.Length == 1 ? labels[0] : null;
        }

        internal sealed class EndingChoiceProbe
        {
            private readonly EndgameFrameBinding frame;
            private readonly object owner, option, oldEnding;
            private readonly int? decision;
            private bool accepted;

            private EndingChoiceProbe(EndgameFrameBinding frame, object owner, ChoiceCandidate target, object oldEnding)
            {
                this.frame = frame;
                this.owner = owner;
                option = target.Option;
                decision = target.Decision;
                this.oldEnding = oldEnding;
            }

            internal static EndingChoiceProbe TrySelect(EndgameFrame before, EndingChoices expected, EndingChoices latest,
                int index, string label, object oldEnding, Func<int?> readNativeDecision = null)
            {
                var frame = new EndgameFrameBinding(before);
                if (!frame.Valid || !before.Ready || expected == null) return null;
                var target = expected.Bind(latest, index, label);
                if (target == null) return null;
                var probe = new EndingChoiceProbe(frame, expected.Owner, target, oldEnding);
                target.Click();
                if (target.DispatchObserved != null && target.DispatchObserved())
                    probe.ObserveOptionAccepted(expected.Owner, target.Option,
                        readNativeDecision != null ? readNativeDecision() : null);
                return probe;
            }

            // Use the selected option's Dialogue.CallOption dispatch as the receipt.
            // For a direct MasterAgree/MasterDisagree post event, also check the written value.
            internal void ObserveOptionAccepted(object nativeOwner, object nativeOption, int? nativeDecision)
            {
                if (ReferenceEquals(owner, nativeOwner) && ReferenceEquals(option, nativeOption) &&
                    (!decision.HasValue || decision == nativeDecision)) accepted = true;
            }

            internal Settle Evaluate(EndgameFrame after, EndingChoices latestChoices, bool boundDialogueAdvanced,
                EndgameSanctuaryActions.EndingSurface ending, bool deadline, bool boundEndingProgress = false)
            {
                if (accepted && frame.Matches(after, false) &&
                    (latestChoices == null || !latestChoices.ContainsOption(option)))
                {
                    if (boundEndingProgress && ending != null && ending.Handle != null && !ReferenceEquals(oldEnding, ending.Handle))
                    {
                        if (ending.Result == EEndingType.Normal || ending.Result == EEndingType.TrueEnd)
                            return EndgameFrameBinding.Verified("ENDING_CHOICE_RUN_RESULT", "The selected ending reached its run result.");
                        if (ending.CreditsFor == EEndingType.Normal || ending.CreditsFor == EEndingType.TrueEnd)
                            return EndgameFrameBinding.Verified("ENDING_CHOICE_CREDITS_READY", "The selected ending reached its credits.");
                    }
                    if (boundDialogueAdvanced)
                        return EndgameFrameBinding.Verified("ENDING_CHOICE_ADVANCED", "The selected ending option advanced its dialogue.");
                }
                return EndgameFrameBinding.Pending(deadline, "ENDING_CHOICE_UNVERIFIED", "The bound ending choice did not produce verified progress.");
            }
        }
    }
}
