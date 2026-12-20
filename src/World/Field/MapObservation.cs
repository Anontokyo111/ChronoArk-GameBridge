using System;
using System.Collections.Generic;
using GameDataEditor;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        internal static string ReadFieldInteractionPrompt(FieldSystem field)
        {
            var player = field != null ? field.Playercontrol : null;
            if (player == null || !player.isActiveAndEnabled || player.DonUpdate || !PlayerController.ObjectSelected ||
                player.Coll == null || !player.Coll.CompareTag("EventObject")) return null;
            var target = player.Coll.GetComponent<EventObject>();
            if (target == null || !target.isActiveAndEnabled || target.BUseless) return null;

            var emoji = player.Emoji;
            if (emoji == null || !emoji.isActiveAndEnabled || emoji.EmojiAni == null ||
                !emoji.EmojiAni.isActiveAndEnabled || !emoji.EmojiAni.GetBool("Switch")) return null;
            var sprite = emoji.EmojiSprite;
            var camera = field.MainCamera;
            if (sprite == null || !sprite.enabled || !sprite.gameObject.activeInHierarchy ||
                !sprite.isVisible || sprite.color.a <= 0.01f || sprite.sprite == null ||
                camera == null || !camera.isActiveAndEnabled ||
                (camera.cullingMask & (1 << sprite.gameObject.layer)) == 0) return null;

            var position = camera.WorldToViewportPoint(sprite.bounds.center);
            if (position.z < camera.nearClipPlane || position.z > camera.farClipPlane ||
                position.x < 0 || position.x > 1 || position.y < 0 || position.y > 1) return null;
            if (sprite.sprite == player.Interactsprite) return "interact";
            if (sprite.sprite == player.Key) return "key";
            return null;
        }

        private static void ReadFieldPosition(OverworldMapDto dto, FieldSystem field)
        {
            var player = field != null ? field.Player : null;
            if (player != null)
            {
                dto.worldX = (float)Math.Round(player.transform.position.x, 3);
                dto.worldY = (float)Math.Round(player.transform.position.y, 3);
            }
            dto.interactionPrompt = ReadFieldInteractionPrompt(field);
        }

        internal static OverworldMapDto ReadOverworldSummary(StageSystem stage)
        {
            return new OverworldMapDto
            {
                stageKey = stage.StageData != null ? stage.StageData.Key : null,
                // GDEStageData.Camp selects a boss that leads to camp.
                isCamp = stage.StageData != null && CampActions.IsCampStage(stage.StageData.Key),
                canNextStage = stage.CanNextStage,
                // The native ClearMap getter also opens the door.
                clearMap = stage.CanNextStage,
                canOpenCharStat = PlayData.TSavedata == null || PlayData.TSavedata.CanOpenCharStat
            };
        }

        private static OverworldMapDto ReadOverworld(StageSystem stage)
        {
            var dto = ReadOverworldSummary(stage);
            HexMap hex = stage.Map;
            if (hex == null || hex.MapObject == null) return dto;

            var chestFrame = dto.stageKey == EndgameSanctuaryActions.StageKey
                ? EndgameFrame.Capture(null, 0, false) : null;
            int? keys = chestFrame != null ? EndgameSanctuaryActions.KeyCount() : null;
            var field = FieldSystem.instance;
            var save = PlayData.TSavedata;
            bool playerReady = false;

            try
            {
                // StageSystem.PlayerPos is the authoritative native HexMap grid coordinate.
                // (HexMap.IsoToHexPos converts isometric grid coords, NOT Unity world-space positions.)
                dto.playerX = Mathf.RoundToInt(stage.PlayerPos.x);
                dto.playerY = Mathf.RoundToInt(stage.PlayerPos.y);
                var player = field != null ? field.Player : null;
                var pc = field != null ? field.Playercontrol : null;
                if (player != null)
                {
                    Vector3 wp = player.transform.position;
                    dto.worldX = (float)Math.Round(wp.x, 3);
                    dto.worldY = (float)Math.Round(wp.y, 3);
                }
                if (pc != null)
                {
                    if (!pc.enabled)
                    {
                        dto.movementLocked = true;
                        dto.movementLockSource = "PlayerController.disabled";
                    }
                    if (PlayerStop.AllPlayerStops != null)
                    {
                        for (int pi = 0; pi < PlayerStop.AllPlayerStops.Count; pi++)
                        {
                            PlayerStop ps = PlayerStop.AllPlayerStops[pi];
                            if (ps != null && ps.enabled && ps.gameObject.activeInHierarchy)
                            {
                                dto.movementLocked = true;
                                dto.movementLockSource = ps.gameObject.name;
                                break;
                            }
                        }
                    }
                    playerReady = player != null && player.activeInHierarchy && pc.isActiveAndEnabled;
                }
                if (pc != null && pc.isActiveAndEnabled && pc.Coll != null && pc.Coll.enabled)
                {
                    dto.nearbyInteractable = ReadNearbyInteractable(pc.Coll.GetComponent<EventObject>(), chestFrame, keys);
                }
            }
            catch (Exception) { }

            MiniHex[,] miniImages = (stage.minimap != null) ? stage.minimap.MapImages : null;
            Map_Teleport fullMap = stage.minimap != null ? stage.minimap.TeleportMap : null;
            dto.fullMapOpen = fullMap != null && fullMap.isActiveAndEnabled;
            MiniHex[,] displayImages = dto.fullMapOpen
                ? fullMap.MapImages : miniImages;
            int mw = miniImages != null ? miniImages.GetLength(0) : 0;
            int mh = miniImages != null ? miniImages.GetLength(1) : 0;

            int w = hex.MapObject.GetLength(0);
            int h = hex.MapObject.GetLength(1);
            var revealedSet = new HashSet<long>();
            var walkableSet = new HashSet<long>();
            var fieldCamera = FieldSystem.instance != null ? FieldSystem.instance.MainCamera : null;
            bool campActive = dto.isCamp && hex.MainCamp != null && hex.MainCamp.isActiveAndEnabled;
            bool campPresented = campActive && playerReady;
            dto.nativeArrivalMap = campActive && hex.StageData != null && hex.StageData.Key == dto.stageKey;
            var redWall = campPresented ? hex.MainCamp.CrimsonWall : null;
            var obstacle = redWall != null && redWall.MainCol != null
                ? redWall.MainCol.GetComponent<BoxCollider2D>() : null;
            bool wallClosed = obstacle != null && obstacle.isActiveAndEnabled;

            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++)
                {
                    MapTile tile = hex.MapObject[x, y];
                    if (tile == null || tile.Info == null) continue;

                    // RS-TRAP-02: Strict fog-of-war redaction.
                    MiniHex miniTile = x < mw && y < mh ? miniImages[x, y] : null;
                    MiniHex displayTile = displayImages != null &&
                        x < displayImages.GetLength(0) && y < displayImages.GetLength(1)
                        ? displayImages[x, y] : null;
                    if (!tile.Info.Open && ((miniTile != null && miniTile.FalseView) ||
                        (displayTile != null && displayTile.FalseView)))
                    {
                        var preview = displayTile != null && displayTile.FalseView ? ReadMapMarker(tile, displayTile, x, y) : null;
                        if (preview != null) dto.mapPreviewMarkers.Add(preview);
                        continue;
                    }

                    TileType tt = tile.Info.Type;
                    string typeName = tt != null ? tt.GetType().Name : "Unknown";

                    // Hidden-info redaction #2: Unrevealed HiddenWall, FakeWall, HiddenDoor are never disclosed.
                    TileTypes.HiddenWall hw = tt as TileTypes.HiddenWall;
                    if (hw != null && !hw.IsView && !hw.IsUnlocked) continue;
                    if (typeName == "FakeWall") continue;
                    // A plain ground marker can connect two roads before the hatch is revealed.
                    // Keep only the path and never publish the underlying event in that case.
                    bool groundOnly = typeName == "HiddenDoor" &&
                        (!tile.Info.Open || !IsTileEventVisible(ReadTileEvent(tile)));
                    if (groundOnly)
                    {
                        if (!HasGroundPath(displayTile != null && displayTile.FalseView,
                            ReadMapMarker(tile, displayTile, x, y))) continue;
                        typeName = "Road";
                    }
                    if (typeName == "Block" || typeName == "Border") continue;

                    bool walkable = IsWalkableTile(tt);
                    bool miniRevealed = miniTile != null && miniTile.On && !miniTile.FalseView;
                    bool revealed = tile.Info.Open || miniRevealed || (tile.Info.MiniMap_On && !tile.Info.MiniMap_FalseView && !tile.Info.Fog);
                    if (dto.isCamp)
                    {
                        // These fixed paths sit under the camp prefab. Their hex sight and minimap
                        // flags are populated separately from the scenery the player can already see.
                        Vector3 center = GetCampTileCenter(stage, tile);
                        // The native Crimson entrance lies beyond the transverse MainCol wall.
                        if (wallClosed && center.y > obstacle.bounds.center.y) continue;
                        if (!IsVisibleCampTile(campPresented && CampActions.InFieldCamera(fieldCamera, tile.TileObject,
                            center), revealed, typeName, walkable)) continue;
                    }
                    else if (!revealed) continue;
                    long key = PackCoord(x, y);
                    revealedSet.Add(key);
                    if (walkable) walkableSet.Add(key);

                    bool isBossTile = (stage.BossTile != null && ReferenceEquals(stage.BossTile, tile))
                        || (tt is TileTypes.Boss);
                    var vTile = new VisibleTileDto
                    {
                        x = x,
                        y = y,
                        tileType = typeName,
                        open = tile.Info.Open,
                        cursed = !groundOnly && tile.Info.Cursed,
                        walkable = walkable,
                        distance = -1,
                        reachable = false,
                        isBossTile = isBossTile,
                        isTeleportTile = string.Equals(typeName, "TeleportTile", StringComparison.Ordinal) && tile.Info.Open
                    };

                    if (displayTile != null && displayTile.On && !displayTile.FalseView)
                    {
                        var visibleMarker = ReadMapMarker(tile, displayTile, x, y);
                        vTile.mapIcon = visibleMarker != null ? visibleMarker.mapIcon : null;
                        if (vTile.mapIcon != null)
                            vTile.mapIconTint = "#" + ColorUtility.ToHtmlStringRGBA(displayTile.MyImage.color);
                        if (!groundOnly && dto.fullMapOpen && vTile.mapIcon != null)
                        {
                            MiniHex marker;
                            vTile.fastTravelDestination = WorldActionExecutor.ReadMapTravelDestination(stage, x, y, out marker);
                        }
                    }

                    // On an uncleared Boss/MiniBoss tile, never expose its underlying NextStage portal EventObject
                    // as a regular interactable (doing so would bypass the Stage Boss encounter!).
                    EventObject evObj = groundOnly ? null : ReadTileEvent(tile);
                    bool kingEntrance = EndgameSanctuaryActions.IsKingEntranceTile(dto.stageKey, isBossTile, typeName);
                    if (kingEntrance)
                    {
                        StageMapChange destination;
                        vTile.endgameInteractable = EndgameSanctuaryActions.ReadKingEntrance(chestFrame, tile,
                            field != null ? field.NowMap : null, save == null || save.BossClear, out destination) != null;
                    }
                    if (chestFrame != null && EndgameSanctuaryActions.IsChestTile(typeName))
                    {
                        if (tile.Info.Open)
                            vTile.sanctuaryChest = EndgameSanctuaryActions.ReadChest(chestFrame, evObj,
                                EndgameSanctuaryActions.ChestComponent(evObj), EndgameSanctuaryActions.HasChestAppearance, keys);
                        if (vTile.sanctuaryChest == null)
                        {
                            // The floor marker can be revealed before the chest appearance is open.
                            vTile.tileType = "Tile";
                            dto.visibleTiles.Add(vTile);
                            continue;
                        }
                    }
                    if (IsTileEventVisible(evObj) && (!dto.isCamp || EndgameTrueEndingActions.VisibleEvent(evObj)) &&
                        (!isBossTile || (!kingEntrance && stage.CanNextStage)))
                    {
                        vTile.hasInteractable = true;
                        vTile.interactableUsed = evObj.BUseless || (hw != null && hw.Used);
                        vTile.guardedByMonster = evObj.Monster;
                        // Native map generation creates an AncientChest for the plain ItemEvent type.
                        // StageChest.Open spends its key independently of EventObject.Key.
                        vTile.requiresKey = vTile.sanctuaryChest != null ? vTile.sanctuaryChest.requiresKey :
                            (evObj.Lock && evObj.unlockEvent != null) ||
                            (!evObj.BUseless && evObj.ObjectData != null &&
                             evObj.ObjectData.Key == GDEItemKeys.FieldObject_AncientChest);
                        if (evObj.ObjectData != null)
                        {
                            vTile.interactableName = Clean(evObj.ObjectData.Name);
                        }
                        else if (tt is TileTypes.HiddenWall)
                        {
                            vTile.interactableName = "Hidden Chest";
                        }
                    }

                    dto.visibleTiles.Add(vTile);
                }
            }

            if (dto.playerX.HasValue && dto.playerY.HasValue)
            {
                int playerX = dto.playerX.Value;
                int playerY = dto.playerY.Value;
                dto.mapReady = IsOverworldMapReady(hex.MapObject, playerX, playerY, playerReady, dto.fullMapOpen);
                // Compute legal BFS reachability across revealed walkable tiles from player position.
                var dist = ComputeReachableDistances(hex, playerX, playerY, revealedSet, walkableSet);
                for (int i = 0; i < dto.visibleTiles.Count; i++)
                {
                    VisibleTileDto vt = dto.visibleTiles[i];
                    int d;
                    if (dist.TryGetValue(PackCoord(vt.x, vt.y), out d))
                    {
                        vt.reachable = true;
                        vt.distance = d;
                    }
                }
            }

            return dto;
        }

        internal static bool IsVisibleCampTile(bool inCamera, bool revealed, string typeName, bool walkable)
        {
            return inCamera && (revealed || (walkable &&
                (typeName == "DemoEvent_Start" || typeName == "Road" || typeName == "DebugRoad" || typeName == "Start")));
        }

        private static Vector3 GetCampTileCenter(StageSystem stage, MapTile tile)
        {
            if (tile.TileObject == null) return Vector3.zero;
            Vector3 position = tile.TileObject.transform.position;
            Vector2 center = WorldActionExecutor.GetTileCenterWorldPos(stage, tile, position);
            return new Vector3(center.x, center.y, position.z);
        }

        internal static bool IsWalkOnlyTile(string typeName)
        {
            switch (typeName)
            {
                case "TeleportTile":
                case "DemoEvent_Start":
                case "Start":
                case "Road":
                case "DebugRoad":
                case "LightTile":
                case "Monster":
                case "BattleTile":
                case "CurseTile":
                    return true;
                default:
                    return false;
            }
        }

        internal static bool IsWalkableTile(TileType type)
        {
            var hidden = type as TileTypes.HiddenWall;
            return hidden != null ? hidden.IsUnlocked : type == null || (!type.Wall && !type.FakeWall);
        }

        internal static EventObject ReadTileEvent(MapTile tile)
        {
            var type = tile != null && tile.Info != null ? tile.Info.Type : null;
            if (tile == null || (type != null && IsWalkOnlyTile(type.GetType().Name))) return null;
            var hidden = type as TileTypes.HiddenWall;
            if (hidden != null)
            {
                if (!hidden.IsUnlocked || tile.HexTileComponent == null) return null;
                var chest = Array.Find(tile.HexTileComponent.GetComponentsInChildren<ShareEvents>(false),
                    candidate => ReferenceEquals(candidate.HiddenChestInfo, hidden));
                return chest != null ? chest.GetComponent<EventObject>() : null;
            }
            var source = tile.TileEventObject;
            return source != null && source.GetComponent<TouchEvent>() == null ? source : null;
        }

        private static NearbyInteractableDto ReadNearbyInteractable(EventObject source, EndgameFrame frame, int? keys)
        {
            if (!VisibleNearbyEvent(source)) return null;
            var chest = frame != null ? EndgameSanctuaryActions.ChestComponent(source) : null;
            var appearance = chest != null ? EndgameSanctuaryActions.ReadChest(frame, source, chest,
                EndgameSanctuaryActions.HasChestAppearance, keys) : null;
            if (chest != null && appearance == null) return null;
            return new NearbyInteractableDto
            {
                name = NearbyLabel(source.ObjectData != null ? source.ObjectData.Name : null),
                gameObjectName = null,
                guardedByMonster = source.Monster && source.MonsterEvent != null,
                lockedByKey = appearance != null ? appearance.requiresKey : source.Lock && source.unlockEvent != null,
                usable = !source.BUseless
            };
        }

        internal static string NearbyLabel(string publicName)
        {
            var label = Clean(publicName);
            return string.IsNullOrWhiteSpace(label) ? "Interactable" : label;
        }

        private static bool VisibleNearbyEvent(EventObject source)
        {
            if (!IsTileEventVisible(source) || source.Tile == null || source.Tile.Info == null ||
                !source.Tile.Info.Open || !ReferenceEquals(ReadTileEvent(source.Tile), source)) return false;
            var type = source.Tile.Info.Type;
            return type != null && !type.FakeWall && EndgameTrueEndingActions.VisibleEvent(source);
        }

        internal static bool IsTileEventVisible(EventObject source)
        {
            if (source == null || !source.isActiveAndEnabled) return false;
            var hatch = source.MainBaseEventObject as global::HiddenDoor;
            if (hatch == null) hatch = source.GetComponentInParent<global::HiddenDoor>();
            return hatch == null || hatch.col == null || hatch.col.enabled;
        }

        internal static bool IsOverworldMapReady(MapTile[,] tiles, int playerX, int playerY, bool playerReady,
            bool fullMapOpen = false)
        {
            if ((!fullMapOpen && !playerReady) || tiles == null || playerX < 0 || playerX >= tiles.GetLength(0)
                || playerY < 0 || playerY >= tiles.GetLength(1)) return false;

            MapTile playerTile = tiles[playerX, playerY];
            return playerTile != null && playerTile.Info != null;
        }

        internal static VisibleMapMarkerDto ReadMapMarker(MapTile tile, MiniHex marker, int x, int y)
        {
            // Fogout(false) activates the native map marker without opening the underlying tile.
            if (tile == null || marker == null || !ReferenceEquals(marker.MyTile, tile) ||
                !EndgameTrueEndingActions.VisibleUi(marker) || !EndgameTrueEndingActions.VisibleUi(marker.MyImage))
                return null;
            string icon = ReadMapIcon(marker.Master, ReadVisibleSprite(marker.MyImage));
            return ProjectMapMarker(x, y, marker.On, marker.FalseView, icon);
        }

        internal static bool HasGroundPath(bool preview, VisibleMapMarkerDto marker)
        {
            return !preview && marker != null && marker.mapIcon == "ground";
        }

        internal static VisibleMapMarkerDto ProjectMapMarker(int x, int y, bool on, bool falseView, string icon)
        {
            return (on || falseView) && icon != null
                ? new VisibleMapMarkerDto { x = x, y = y, mapIcon = icon } : null;
        }

        private static string ReadMapIcon(MiniMap map, Sprite sprite)
        {
            if (map == null || sprite == null) return null;
            if (sprite == map.IBattle) return "battle";
            if (sprite == map.IBoss) return "boss";
            if (sprite == map.IStart) return "start";
            if (sprite == map.IEvent) return "event";
            if (sprite == map.IGhost) return "ghost";
            if (sprite == map.ITeleport) return "teleport";
            if (sprite == map.ILight) return "light";
            if (sprite == map.IStore) return "store";
            if (sprite == map.ITreasure) return "treasure";
            return sprite == map.INomal ? "ground" : null;
        }

        internal static Dictionary<long, int> ComputeReachableDistances(
            HexMap hex,
            int startX,
            int startY,
            HashSet<long> revealedSet,
            HashSet<long> walkableSet)
        {
            var dist = new Dictionary<long, int>();
            if (hex == null || hex.MapObject == null) return dist;
            int w = hex.MapObject.GetLength(0);
            int h = hex.MapObject.GetLength(1);
            if (startX < 0 || startX >= w || startY < 0 || startY >= h) return dist;

            long startKey = PackCoord(startX, startY);
            dist[startKey] = 0;
            var queue = new Queue<long>();
            queue.Enqueue(startKey);

            while (queue.Count > 0)
            {
                long cur = queue.Dequeue();
                int cx = (int)(cur >> 16);
                int cy = (int)(cur & 0xFFFF);
                int cd = dist[cur];
                MapTile curTile = hex.MapObject[cx, cy];
                if (curTile == null) continue;

                // Can only expand FROM start tile or walkable tiles.
                if (cur != startKey && !walkableSet.Contains(cur)) continue;

                for (int d = 0; d < AllDirections.Length; d++)
                {
                    MapTile nb = null;
                    try { nb = curTile.NeighborTile(AllDirections[d]); } catch (Exception) { }
                    if (nb == null || nb.Info == null) continue;
                    int nx = Mathf.RoundToInt(nb.Pos.x);
                    int ny = Mathf.RoundToInt(nb.Pos.y);
                    if (nx < 0 || nx >= w || ny < 0 || ny >= h) continue;
                    long nKey = PackCoord(nx, ny);
                    if (!revealedSet.Contains(nKey) || dist.ContainsKey(nKey)) continue;
                    dist[nKey] = cd + 1;
                    queue.Enqueue(nKey);
                }
            }
            return dist;
        }

        internal static long PackCoord(int x, int y)
        {
            return (((long)x) << 16) | ((long)y & 0xFFFF);
        }
    }
}
