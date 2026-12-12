using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Settle = ChronoArkGameBridge.WorldActionExecutor.CustomSettleDecision;

namespace ChronoArkGameBridge
{
    // The integration captures these on the frame owner. Run is an opaque, command-scoped
    // correlation token. Carry it across a save reset only for a witnessed ending handoff.
    internal sealed class EndgameFrame
    {
        internal string Session { get; set; }
        internal long Sequence { get; set; }
        internal object Run { get; set; }
        internal object Map { get; set; }
        internal string MapKey { get; set; }
        internal bool Ready { get; set; }

        internal static EndgameFrame Capture(string session, long sequence, bool ready, object endingRun = null)
        {
            var stage = StageSystem.instance;
            var field = FieldSystem.instance;
            var run = PlayData.TSavedata;
            var hex = stage != null && stage.isActiveAndEnabled ? stage.Map : null;
            return new EndgameFrame
            {
                Session = session, Sequence = sequence, Run = endingRun ?? run,
                Map = hex ?? (object)(field != null ? field.NowMap : null),
                MapKey = hex != null && stage.StageData != null ? stage.StageData.Key :
                    run != null ? run.NowStageMapKey : null,
                Ready = ready
            };
        }
    }

    internal sealed class EndgameFrameBinding
    {
        private readonly string session;
        private readonly long sequence;
        private readonly object run;
        internal readonly object Map;
        internal readonly string MapKey;
        internal bool Valid { get { return !string.IsNullOrEmpty(session) && run != null; } }

        internal EndgameFrameBinding(EndgameFrame before)
        {
            if (before == null) return;
            session = before.Session;
            sequence = before.Sequence;
            run = before.Run;
            Map = before.Map;
            MapKey = before.MapKey;
        }

        internal bool Matches(EndgameFrame after, bool sameMap)
        {
            return Valid && after != null && after.Sequence > sequence && after.Session == session &&
                ReferenceEquals(run, after.Run) &&
                (!sameMap || (Map != null && ReferenceEquals(Map, after.Map) && MapKey == after.MapKey));
        }

        internal static Settle Verified(string evidence, string message, string modal = null)
        {
            return Settle.Succeeded(modal == null ? CommandStatus.Succeeded : CommandStatus.SucceededAwaitingModalChoice,
                evidence, message, null, modalType: modal, evidenceType: evidence);
        }

        internal static Settle Pending(bool deadline, string code, string message)
        {
            if (!deadline) return Settle.Continue();
            var result = Settle.Unknown(504, code, message, code);
            result.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
            return result;
        }
    }

    internal static class EndgameSanctuaryActions
    {
        internal const string StageKey = "Stage4";
        internal const string KingQueue = "Queue_S4_King";
        internal const string KingKey = "S4_King_0";
        internal const string KingEntrance = "O_L_KingRoom";
        internal const string KeyItem = "Item_Key";
        internal const string FreeChest = "O_L_Stage6_NomalChest";
        internal const string KeyedChest = "O_L_Stage6_KeyChest";
        internal const string MappingScroll = "Scroll_Mapping";
        internal const string TeleportScroll = "Scroll_Teleport";

        internal static bool IsChestTile(string type)
        {
            return type == "Stage6Chest" || type == "Stage6ChestKey";
        }

        internal static bool IsScroll(string key)
        {
            return key == MappingScroll || key == TeleportScroll;
        }

        internal static int? KeyCount()
        {
            var inventory = PartyInventory.InvenM;
            var run = PlayData.TSavedata;
            return inventory != null && run != null && run.Inventory != null &&
                ReferenceEquals(inventory.InventoryItems, run.Inventory)
                ? (int?)inventory.FindItem(KeyItem) : null;
        }

        internal static Stage6Chest ChestComponent(EventObject source)
        {
            return source != null ? source.MainBaseEventObject as Stage6Chest : null;
        }

        // A nearby interaction uses the selected event directly. Only the tile
        // route needs a live entrance collider for walking and contact checks.
        internal static Collider2D ChestWalkTarget(EndgameFrame frame, MapTile tile, int? keys)
        {
            if (tile == null || tile.HexTileComponent == null || tile.TileEventObject == null ||
                !ReferenceEquals(tile.TileEventObject.Tile, tile)) return null;
            var point = tile.HexTileComponent.PosEnter;
            return point != null && point.isActiveAndEnabled &&
                ChestInteractionAvailable(frame, tile.TileEventObject, keys) ? point : null;
        }

        internal static bool ChestInteractionAvailable(EndgameFrame frame, EventObject source, int? keys)
        {
            var chest = ReadChest(frame, source, ChestComponent(source), HasChestAppearance, keys);
            return chest != null && chest.canOpen && !source.Stop && !source.Monster && !source.Lock &&
                WorldStateReader.FindActive<RewardInven>() == null;
        }

        // An open tile may be off-camera when the player requests a walk to it.
        internal static bool HasChestAppearance(EventObject source)
        {
            return source.MainObject != null && source.MainObject.activeInHierarchy &&
                source.MainObject.GetComponentsInChildren<SpriteRenderer>(false).Any(HasSprite);
        }

        internal static bool HasSprite(SpriteRenderer sprite)
        {
            return sprite != null && sprite.enabled && sprite.gameObject.activeInHierarchy &&
                sprite.sprite != null && sprite.color.a > 0.01f;
        }

        internal static bool UsesScriptedVictory(string boundQueue)
        {
            return boundQueue == KingQueue;
        }

        internal sealed class ChestDto
        {
            public bool requiresKey;
            public bool canOpen;
        }

        internal static ChestDto DescribeChest(string stage, string objectKey, bool lockAppearanceVisible,
            bool spent, int? visibleKeys)
        {
            if (stage != StageKey || !lockAppearanceVisible || spent ||
                (objectKey != FreeChest && objectKey != KeyedChest)) return null;
            return new ChestDto { requiresKey = objectKey == KeyedChest,
                canOpen = objectKey == FreeChest || visibleKeys > 0 };
        }

        internal static ChestDto ReadChest(EndgameFrame frame, EventObject source, Stage6Chest chest,
            Func<EventObject, bool> rendered, int? visibleKeys)
        {
            if (frame == null || source == null || chest == null || !source.isActiveAndEnabled ||
                !chest.isActiveAndEnabled || chest.MyEventObj != source || !rendered(source)) return null;
            var tile = source.Tile;
            if (tile == null || !ReferenceEquals(tile.MyMap, frame.Map) ||
                !ReferenceEquals(tile.TileEventObject, source) || tile.Info == null || !tile.Info.Open ||
                source.ObjectData == null) return null;
            string key = source.ObjectData.Key;
            bool binding = key == FreeChest && tile.Info.Type is TileTypes.Stage6Chest ||
                key == KeyedChest && tile.Info.Type is TileTypes.Stage6ChestKey;
            return binding ? DescribeChest(frame.MapKey, key, true, source.BUseless, visibleKeys) : null;
        }

        internal static bool IsKingEntranceTile(string stage, bool boss, string tileType)
        {
            return stage == StageKey && boss && tileType != "MiniBoss";
        }

        internal static bool KingEntranceAvailable(bool bossClear, bool usable, bool boundTile,
            bool nativeCallback, bool activeTrigger, bool enteringFromField)
        {
            return !bossClear && usable && boundTile && nativeCallback && activeTrigger && enteringFromField;
        }

        private static bool UsableKingEvent(EventObject source)
        {
            return source != null && source.isActiveAndEnabled && !source.BUseless && !source.Stop &&
                !source.Monster && !source.Lock && !source.Key && source.CompareTag("EventObject");
        }

        private static Collider2D KingEventTrigger(EventObject source)
        {
            return source != null ? source.GetComponents<Collider2D>()
                .FirstOrDefault(collider => collider.isTrigger && collider.isActiveAndEnabled) : null;
        }

        internal static Collider2D ReadKingEntrance(EndgameFrame frame, MapTile tile, StageMapChange current,
            bool bossClear, out StageMapChange destination)
        {
            destination = null;
            if (frame == null || frame.MapKey != StageKey || frame.Map == null || tile == null || tile.Info == null) return null;
            var source = tile.TileEventObject;
            if (!UsableKingEvent(source) || source.ObjectData == null || source.ObjectData.Key != KingEntrance)
                return null;
            var entrance = source.GetComponent<KingRoomEntrance>();
            var change = source.GetComponent<MapChange>();
            if (entrance == null || !entrance.isActiveAndEnabled || change == null || !change.isActiveAndEnabled ||
                change.TargetPos == null) return null;
            var room = change.TargetPos.GetComponentInParent<StageMapChange>();
            var trigger = KingEventTrigger(source);
            // A publicly revealed boss marker is walkable before native tile entry sets Info.Open.
            if (!KingEntranceAvailable(bossClear, true, ReferenceEquals(tile.MyMap, frame.Map) &&
                ReferenceEquals(source.Tile, tile),
                EndgameTrueEndingActions.HasInteraction(source, change, "GoMapBlack"), trigger != null,
                current != null && room != null && current != room && room.GetComponent<KingRoomScript>() != null))
                return null;
            destination = room;
            return trigger;
        }

        internal static bool AtKingEvent(PlayerController player, Collider2D trigger)
        {
            var body = player != null ? player.GetComponent<Collider2D>() : null;
            return body != null && body.isActiveAndEnabled && trigger != null && trigger.isActiveAndEnabled &&
                body.Distance(trigger).isOverlapped;
        }

        internal static Collider2D ReadKingBattleTarget(StageMapChange current, bool bossClear, out Dialogue dialogue)
        {
            dialogue = null;
            var room = current != null ? current.GetComponent<KingRoomScript>() : null;
            if (bossClear || room == null || !room.isActiveAndEnabled || room.BattleObject == null) return null;
            var source = room.BattleObject.GetComponent<EventObject>();
            var intro = room.BattleObject.GetComponent<Dialogue>();
            if (!UsableKingEvent(source) || intro == null || !intro.isActiveAndEnabled ||
                !EndgameTrueEndingActions.HasInteraction(source, intro, "Activate") ||
                !HasNativeCallback(intro.DialogueEnd, room, "Battle")) return null;
            var trigger = KingEventTrigger(source);
            if (trigger == null) return null;
            dialogue = intro;
            return trigger;
        }

        private static bool HasNativeCallback(UnityEngine.Events.UnityEvent callbacks, Component owner, string method)
        {
            if (callbacks == null) return false;
            for (int i = 0; i < callbacks.GetPersistentEventCount(); i++)
                if (callbacks.GetPersistentTarget(i) == owner && callbacks.GetPersistentMethodName(i) == method) return true;
            return false;
        }

        internal static string KingApproachDirection(Vector2 position, Vector2 target)
        {
            Vector2 offset = target - position;
            if (offset.sqrMagnitude < 0.0001f) return null;
            if (Mathf.Abs(offset.x) >= Mathf.Abs(offset.y)) return offset.x > 0f ? "D" : "A";
            return offset.y > 0f ? "W" : "S";
        }

        internal static Settle EvaluateKingOpening(EndgameFrameBinding binding, EndgameFrame after,
            object expected, object observed, string scene, string queue, bool deadline)
        {
            if (binding.Matches(after, true) && expected != null && ReferenceEquals(expected, observed))
            {
                if (scene == "overworld" && after.Ready)
                    return EndgameFrameBinding.Verified("KING_ROOM_ENTERED", "Entered the bound King Room.");
                if (scene == "dialogue")
                    return EndgameFrameBinding.Verified("KING_INTRO_OPENED", "Opened the bound Forgotten King dialogue.", "DialogueUI");
                if (scene == "battle" && queue == KingQueue)
                    return EndgameFrameBinding.Verified("KING_BATTLE_ENTERED", "Entered the bound Forgotten King battle.");
            }
            return EndgameFrameBinding.Pending(deadline, "KING_OPENING_UNVERIFIED",
                "The bound King Room transition, dialogue or battle could not be verified.");
        }

        internal static bool AtBoundContact(object expected, object current, bool inside)
        {
            return expected != null && ReferenceEquals(expected, current) && inside;
        }

        // RewardInven has no source pointer. Capture its exact instance during the synchronous
        // native chest dispatch, with no reward panel present at admission.
        internal sealed class ChestProbe
        {
            private readonly EndgameFrameBinding frame;
            private readonly object source;
            private readonly bool keyed;
            private readonly int? keysBefore;
            private object reward;

            private ChestProbe(EndgameFrameBinding frame, object source, bool keyed, int? keysBefore)
            {
                this.frame = frame;
                this.source = source;
                this.keyed = keyed;
                this.keysBefore = keysBefore;
            }

            internal static ChestProbe TryOpen(EndgameFrame before, ChestDto chest, object source,
                int? keysBefore, Func<bool> stillAtBoundChest, Func<object> activeReward, Action open)
            {
                var frame = new EndgameFrameBinding(before);
                if (!frame.Valid || !before.Ready || frame.Map == null || frame.MapKey != StageKey ||
                    chest == null || !chest.canOpen || source == null ||
                    (chest.requiresKey && !(keysBefore > 0)) || !stillAtBoundChest() || activeReward() != null)
                    return null;
                var probe = new ChestProbe(frame, source, chest.requiresKey, keysBefore);
                open();
                probe.reward = activeReward();
                return probe;
            }

            internal Settle Evaluate(EndgameFrame after, object spentChest, int? keysAfter,
                object activeReward, bool readableReward, bool deadline)
            {
                bool cost = keyed ? keysAfter.HasValue && keysBefore - 1 == keysAfter : keysAfter == keysBefore;
                if (frame.Matches(after, true) && ReferenceEquals(source, spentChest) && cost &&
                    reward != null && ReferenceEquals(reward, activeReward) && readableReward)
                    return EndgameFrameBinding.Verified("SANCTUARY_CHEST_REWARD_READY", "The bound chest opened its reward.", "reward");
                return EndgameFrameBinding.Pending(deadline, "SANCTUARY_CHEST_UNVERIFIED",
                    "The chest, its key cost, and the reward window could not all be verified.");
            }
        }

        internal static ChestProbe OpenChest(EndgameFrame before, EventObject source, Stage6Chest chest,
            Func<EventObject, bool> rendered, Func<bool> canInteractHere,
            Func<int?> keyCount, Func<RewardInven> singleActiveReward)
        {
            int? keys = keyCount();
            ChestDto dto = ReadChest(before, source, chest, rendered, keys);
            return ChestProbe.TryOpen(before, dto, source, keys, canInteractHere, singleActiveReward,
                () => { if (dto.requiresKey) chest.KeyActive(); else chest.Active(); });
        }

        internal sealed class MapView
        {
            internal readonly HashSet<Vector2Int> OpenTiles = new HashSet<Vector2Int>();
            internal readonly HashSet<Vector2Int> RevealedMarkers = new HashSet<Vector2Int>();
            internal object MarkerSource;
            internal Vector2Int? PlayerTile;

            internal MapView(OverworldMapDto publicMap = null)
            {
                if (publicMap != null)
                    RevealedMarkers.UnionWith(publicMap.mapPreviewMarkers.Select(marker => new Vector2Int(marker.x, marker.y)));
            }
        }

        // FalseView evidence comes from the same public preview shown to the player.
        internal static MapView ReadMap(StageSystem stage, MiniHex[,] mapImages, OverworldMapDto publicMap, bool playerTileReady)
        {
            if (stage == null || !stage.isActiveAndEnabled || stage.Map == null || stage.Map.MapObject == null) return null;
            var view = new MapView(publicMap) { MarkerSource = mapImages };
            var tiles = stage.Map.MapObject;
            for (int x = 0; x < tiles.GetLength(0); x++)
            for (int y = 0; y < tiles.GetLength(1); y++)
            {
                var tile = tiles[x, y];
                if (tile == null || tile.Info == null) continue;
                var coordinate = new Vector2Int(x, y);
                if (tile.Info.Open) view.OpenTiles.Add(coordinate);
                if (mapImages == null || x >= mapImages.GetLength(0) || y >= mapImages.GetLength(1)) continue;
                var marker = mapImages[x, y];
                if (marker != null && !marker.FalseView && WorldStateReader.ReadMapMarker(tile, marker, x, y) != null)
                    view.RevealedMarkers.Add(coordinate);
            }
            if (playerTileReady)
            {
                var coordinate = new Vector2Int(Mathf.RoundToInt(stage.PlayerPos.x), Mathf.RoundToInt(stage.PlayerPos.y));
                if (view.OpenTiles.Contains(coordinate)) view.PlayerTile = coordinate;
            }
            return view;
        }

        internal sealed class ScrollProbe
        {
            private readonly EndgameFrameBinding frame;
            private readonly bool mapping;
            private readonly HashSet<Vector2Int> visibleBefore;
            private readonly object markerSource;
            private readonly Vector2Int origin;
            private readonly List<ItemBase> bag;
            private readonly ItemBase item;
            private readonly int index;
            private readonly int stack;

            [ThreadStatic] internal static ScrollProbe Invoking;
            private bool handlerReturned;
            private int pendingTravel;

            internal void HandlerReturned(ItemBase used, object map, bool mappingHandler)
            {
                if (ReferenceEquals(this, Invoking) && ReferenceEquals(used, item) &&
                    ReferenceEquals(map, frame.Map) && mapping == mappingHandler)
                    handlerReturned = true;
            }

            internal System.Collections.IEnumerator TrackTravel(System.Collections.IEnumerator effect)
            {
                pendingTravel++;
                return ObserveTravel(effect);
            }

            private System.Collections.IEnumerator ObserveTravel(System.Collections.IEnumerator effect)
            {
                try
                {
                    while (effect.MoveNext()) yield return effect.Current;
                    pendingTravel--;
                }
                finally
                {
                    var disposable = effect as IDisposable;
                    if (disposable != null) disposable.Dispose();
                }
            }

            private ScrollProbe(EndgameFrameBinding frame, MapView view, List<ItemBase> bag, int index)
            {
                this.frame = frame;
                this.bag = bag;
                this.index = index;
                item = bag[index];
                stack = item.StackCount;
                mapping = item.itemkey == MappingScroll;
                visibleBefore = new HashSet<Vector2Int>(view.OpenTiles);
                visibleBefore.UnionWith(view.RevealedMarkers);
                markerSource = view.MarkerSource;
                origin = view.PlayerTile.Value;
            }

            internal static ScrollProbe TryUse(EndgameFrame before, MapView view, string nativeMapName,
                List<ItemBase> bag, int index, string visibleKey, Func<ItemBase, bool> isBoundAndUsable, Action use)
            {
                var frame = new EndgameFrameBinding(before);
                if (!frame.Valid || !before.Ready || frame.Map == null || string.IsNullOrEmpty(frame.MapKey) ||
                    frame.MapKey == "Stage4_Camp" || nativeMapName != "stage" || view == null ||
                    !view.PlayerTile.HasValue || bag == null || index < 0 || index >= bag.Count ||
                    (visibleKey != MappingScroll && visibleKey != TeleportScroll)) return null;
                var item = bag[index] as Item_Scroll;
                if (item == null || item.itemkey != visibleKey || item.StackCount < 1 ||
                    CampAnvilActions.Occurrences(bag, item) != 1 || !isBoundAndUsable(item)) return null;
                var probe = new ScrollProbe(frame, view, bag, index);
                var previous = Invoking;
                Invoking = probe;
                try { use(); }
                finally { Invoking = previous; }
                return probe;
            }

            internal Settle Evaluate(EndgameFrame after, MapView view, List<ItemBase> liveBag, bool deadline)
            {
                if (handlerReturned && pendingTravel == 0 && frame.Matches(after, true) && after.Ready && view != null && view.PlayerTile.HasValue &&
                    ReferenceEquals(bag, liveBag) && WorldActionExecutor.MapInventoryItemConsumed(bag, index, item, stack))
                {
                    if (mapping && view.PlayerTile.Value == origin &&
                        (view.OpenTiles.Except(visibleBefore).Any() ||
                         (markerSource != null && ReferenceEquals(markerSource, view.MarkerSource) &&
                          view.RevealedMarkers.Except(visibleBefore).Any())))
                        return EndgameFrameBinding.Verified("MAPPING_SCROLL_REVEALED_TILES", "The scroll was consumed and revealed new map tiles.");
                    if (!mapping && view.PlayerTile.Value != origin && view.OpenTiles.Contains(view.PlayerTile.Value))
                        return EndgameFrameBinding.Verified("TELEPORT_SCROLL_RELOCATED", "The scroll was consumed and the player reached another tile.");
                    if (view.PlayerTile.Value == origin)
                        return EndgameFrameBinding.Verified(mapping ? "MAPPING_SCROLL_USED" : "TELEPORT_SCROLL_USED",
                            "The selected scroll completed its native handler and was consumed.");
                }
                return EndgameFrameBinding.Pending(deadline, "ENDGAME_SCROLL_UNVERIFIED",
                    "The selected scroll's consumption and map effect could not both be verified.");
            }
        }

        internal static ScrollProbe UseScroll(EndgameFrame before, MapView view, string nativeMapName,
            InventoryManager inventory, ItemObject slot, int index, string visibleKey, Func<bool> slotReady)
        {
            if (inventory == null || slot == null || !slot.isActiveAndEnabled) return null;
            return ScrollProbe.TryUse(before, view, nativeMapName, inventory.InventoryItems, index, visibleKey,
                item => ReferenceEquals(slot.Item, item) && ReferenceEquals(item.MyManager, inventory) && slotReady(), slot.PadUse2);
        }

        internal sealed class EndingSurface
        {
            internal object Handle;
            internal EEndingType? Result;
            internal EEndingType? CreditsFor;
        }

        internal static EndingSurface ReadCredits()
        {
            return EndgameTrueEndingActions.ReadTrueCredits(WorldStateReader.FindActive<TrueEndCreditUI>(),
                EndgameTrueEndingActions.VisibleUi) ??
                ReadNormalCredits(WorldStateReader.FindActive<CutScene_NomalEndingFast>(), EndgameTrueEndingActions.VisibleUi);
        }

        internal static EndingSurface ReadEndingSurface()
        {
            return ReadResult(WorldStateReader.FindActive<ResultUI>(), EndgameTrueEndingActions.VisibleUi) ?? ReadCredits();
        }

        internal static bool IsKingVictoryDialogue(KingRoomScript room, DialogueUI ui, Func<Component, bool> visible)
        {
            if (room == null || ui == null || !ui.isActiveAndEnabled || !visible(ui) || ui._currentDialogue == null)
                return false;
            var dialogue = ui._currentDialogue;
            return dialogue == room.Dial_NomalBattleEnd || dialogue == room.Dial_LucyStory2BattleEnd ||
                dialogue == room.Dial_LucyStory3BattleEnd || dialogue == room.Dial_LucyStory5BattleEnd;
        }

        internal static EndingSurface ReadResult(ResultUI result, Func<Component, bool> visible)
        {
            if (result == null || !result.isActiveAndEnabled || !visible(result) ||
                result.EndingImage == null || !visible(result.EndingImage) || result.EndingImage.sprite == null ||
                !HasEndingResultArtwork(result.Etype, result.EndingImage.sprite,
                    result.NormalEndingSprite, result.TrueEndingSprite)) return null;
            return new EndingSurface { Handle = result, Result = result.Etype };
        }

        // ResultUI.Init deliberately blanks EndingText for these two results.
        internal static bool HasEndingResultArtwork(EEndingType type, object shown, object normal, object trueEnding)
        {
            return shown != null && !ReferenceEquals(normal, trueEnding) &&
                ((type == EEndingType.Normal && ReferenceEquals(shown, normal)) ||
                 (type == EEndingType.TrueEnd && ReferenceEquals(shown, trueEnding)));
        }

        internal static EndingSurface ReadNormalCredits(CutScene_NomalEndingFast credits, Func<Component, bool> visible)
        {
            return credits != null && credits.isActiveAndEnabled && visible(credits)
                ? new EndingSurface { Handle = credits, CreditsFor = EEndingType.Normal } : null;
        }

        internal sealed class KingProbe
        {
            private readonly EndgameFrameBinding frame;
            private readonly object battle, boss, oldEnding;
            private object credits;

            internal KingProbe(EndgameFrame before, object battle, string queue, object visibleBoss, string bossKey,
                object oldEnding)
            {
                frame = new EndgameFrameBinding(before);
                if (frame.MapKey != StageKey || queue != KingQueue || bossKey != KingKey) return;
                this.battle = battle;
                boss = visibleBoss;
                this.oldEnding = oldEnding;
            }

            // Supply the death/end receipt from P_King's own BattleEndafter path.
            // A generic BattleEnd(false, false) call or empty enemy list is ambiguous.
            private bool defeated;

            internal static KingProbe Bind(EndgameFrame before, BattleSystem battle, BattleEnemy boss,
                Func<BattleEnemy, bool> visible, object oldEnding)
            {
                if (battle == null || boss == null || boss.BattleInfo != battle || boss.Info == null ||
                    battle.MainQueueData == null || !visible(boss)) return null;
                string queue = battle.MainQueueData.Key;
                string bossKey = boss.Info.KeyData;
                return before != null && before.MapKey == StageKey && queue == KingQueue && bossKey == KingKey
                    ? new KingProbe(before, battle, queue, boss, bossKey, oldEnding) : null;
            }

            internal void ObserveKingVictory(object nativeBattle, object nativeBoss)
            {
                if (battle != null && boss != null && ReferenceEquals(battle, nativeBattle) &&
                    ReferenceEquals(boss, nativeBoss)) defeated = true;
            }

            internal void ObserveKingVictory(P_King passive)
            {
                if (passive == null || !passive.EndEnable || passive.BChar == null) return;
                ObserveKingVictory(passive.BChar.BattleInfo, passive.BChar);
            }

            internal Settle Evaluate(EndgameFrame after, EndingSurface ending, bool waitForResult, bool deadline,
                bool boundVictoryDialogueReady = false, bool boundRewardReady = false, bool foregroundUnlock = false)
            {
                if (defeated && frame.Matches(after, false))
                {
                    if (foregroundUnlock && !waitForResult)
                        return EndgameFrameBinding.Verified("FORGOTTEN_KING_UNLOCK_CONFIRMATION_PENDING",
                            "The foreground unlock window awaits confirmation.", "UnlockWindow");
                    if (boundRewardReady && !waitForResult)
                        return EndgameFrameBinding.Verified("FORGOTTEN_KING_REWARD_READY",
                            "The Forgotten King opened its scripted reward.", "reward");
                    if (ending != null && ending.Handle != null && !ReferenceEquals(oldEnding, ending.Handle))
                    {
                        if (ending.Result == EEndingType.Normal)
                            return EndgameFrameBinding.Verified("STANDARD_RUN_CLEAR", "The Forgotten King victory reached the normal run result.");
                        if (ending.CreditsFor == EEndingType.Normal && ending.Result == null)
                        {
                            credits = ending.Handle;
                            if (!waitForResult)
                                return EndgameFrameBinding.Verified("FORGOTTEN_KING_CREDITS_READY", "The Forgotten King victory reached the normal credits.");
                        }
                    }
                    if (boundVictoryDialogueReady && !waitForResult)
                        return EndgameFrameBinding.Verified("FORGOTTEN_KING_VICTORY_DIALOGUE_READY",
                            "The Forgotten King victory reached its dialogue.");
                }
                return EndgameFrameBinding.Pending(deadline, "FORGOTTEN_KING_ENDING_UNVERIFIED", credits == null
                    ? "The bound victory and ending surface could not both be verified."
                    : "The normal credits opened. The run result is still unverified.");
            }
        }
    }
}
