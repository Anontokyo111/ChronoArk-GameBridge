using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Plain managed DTOs for non-combat & meta-flow world snapshots (GET /world-snapshot).
    /// Strictly separates Public State from Hidden Ground Truth (fogged tiles, unrevealed hidden walls/doors,
    /// and unidentified scrolls/equips are redacted before serialization).
    /// </summary>
    internal sealed class WorldSnapshotDto
    {
        public int schemaVersion = BridgeProtocol.SchemaVersion;
        public int protocolVersion = BridgeProtocol.ProtocolVersion;
        public string modVersion = BridgeProtocol.ModVersion;
        public string sessionId;
        public long sequence;
        public long timestamp;
        public string stateHash;
        public string sceneMode;
        public string unitySceneName;
        public string activeUiType;
        public bool nonCombatActionsSupported = true;
        public string decisionReadiness = "READY";
        public string unreadableDecisionReason;
        internal UnityEngine.Vector2? fieldPosition;

        public ActiveSaveSlotDto activeSaveSlot;
        public RunMetaDto runMeta;
        public EconomyDto economy;
        public List<PartyMemberDto> party = new List<PartyMemberDto>();
        public List<string> lucySkills = new List<string>();
        public List<WorldItemDto> relics = new List<WorldItemDto>();
        public List<WorldItemDto> inventory = new List<WorldItemDto>();
        public int? inventoryUsedSlots;
        public int? inventoryMaxSlots;
        public int? inventoryFreeSlots;
        public List<WorldItemDto> activeItems = new List<WorldItemDto>();

        public TitleStateDto title;
        public KeepPlayingDto keepPlaying;
        public SaveSelectDto saveSelect;
        public ArkStateDto ark;
        public ModeSelectDto modeSelect;
        public PreRunSelectDto preRun;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public StarterSkillSelectDto starterSkills;
        public OverworldMapDto overworld;
        public CampStateDto camp;
        public RelicDisplayDto relicDisplay;
        public CampRecruitDto campRecruit;
        public CampAnvilDto campAnvil;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public BloodyMistDto bloodyMist;
        public CharStatStateDto charStat;
        public List<WorldItemDto> activeReward;
        public RewardStateDto rewardDetail;
        public List<WorldItemDto> activeStore;
        public StoreStateDto storeDetail;
        public ActiveEventDto activeEvent;
        public FieldEventSelectDto fieldEventSelect;
        public SelectButtonsStateDto selectButtons;
        public SelectItemStateDto selectItem;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public ItemIdentificationDto itemIdentification;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public MidasScrollDto midasScroll;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public CampItemsDto campItems;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public GiftWindowDto giftItemWindow;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public PassiveUnlockDto passiveUnlock;
        internal int? passiveUnlockInstanceId;
        internal int? eventOutcomeWindowInstanceId;
        internal long charStatGeneration;
        public ModalSelectionDto selectSkill;
        public EnforceStateDto enforce;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EnforceResultDto enforceResult;
        public DialogueStateDto dialogue;
        public RunResultDto runResult;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EndgameTrueEndingActions.NecklaceDto useNecklace;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<EndgameTrueEndingActions.EndingOptionDto> endingChoice;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EndingCreditsDto endingCredits;
        internal int endgameInputInstance;
        internal int[] endingChoiceInstances;
        internal Dictionary<int, int> endgameItemInstances;
        public List<FieldObjectDto> fieldObjects;
        public List<SelectButtonOptionDto> fallbackButtons;

        public WorldWriteProtectionDto writeProtection;
        public List<WorldActionDto> availableWorldActions = new List<WorldActionDto>();

        // History contains only the public receipt. Internal execution bindings (campApproach,
        // nativeTarget, skill, button, etc.) stay on the live DTO and are never traversed.
        internal WorldSnapshotDto CloneForHistory()
        {
            return (WorldSnapshotDto)CopyPublicData(this, 0);
        }

        private static readonly ConcurrentDictionary<Type, FieldInfo[]> PublicFields =
            new ConcurrentDictionary<Type, FieldInfo[]>();

        // Preserve boxed payload types (e.g. Int32 tile coordinates) and nested containers
        // without a JSON round trip. World receipts are trees, including action payloads.
        private static object CopyPublicData(object value, int depth)
        {
            if (value == null || value is UnityEngine.Object) return null;
            if (depth > 64) throw new InvalidOperationException("World receipt nesting limit exceeded.");
            Type type = value.GetType();
            if (type.IsPrimitive || type.IsEnum || value is string || value is decimal) return value;

            if (type.IsArray)
            {
                var source = (Array)value;
                var array = Array.CreateInstance(type.GetElementType(), source.Length);
                for (int i = 0; i < source.Length; i++)
                    array.SetValue(CopyPublicData(source.GetValue(i), depth + 1), i);
                return array;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                var list = (IList)Activator.CreateInstance(type);
                foreach (object item in (IList)value) list.Add(CopyPublicData(item, depth + 1));
                return list;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                var map = (IDictionary)Activator.CreateInstance(type);
                foreach (DictionaryEntry entry in (IDictionary)value)
                    map.Add(CopyPublicData(entry.Key, depth + 1), CopyPublicData(entry.Value, depth + 1));
                return map;
            }
            if (type.Assembly != typeof(WorldSnapshotDto).Assembly || !type.Name.EndsWith("Dto", StringComparison.Ordinal))
                throw new InvalidOperationException("Unsupported world receipt type: " + type.Name);

            object copy = Activator.CreateInstance(type);
            foreach (var field in PublicFields.GetOrAdd(type, t => t.GetFields(BindingFlags.Instance | BindingFlags.Public)))
                field.SetValue(copy, CopyPublicData(field.GetValue(value), depth + 1));
            return copy;
        }
    }

    internal sealed class EndingCreditsDto
    {
        public string endingType;
    }

    internal sealed class PassiveUnlockDto
    {
        public string characterText;
        public string passiveName;
        public string description;
    }

    internal sealed class ItemIdentificationDto
    {
        public int sourceItemIndex;
        public string prompt;
        public List<ItemIdentificationTargetDto> targets = new List<ItemIdentificationTargetDto>();
    }

    internal sealed class ItemIdentificationTargetDto
    {
        public int? itemIndex;
        public int? charIndex;
        public int? equipSlot;
        public int? appearance;
    }

    internal sealed class WorldWriteProtectionDto
    {
        public bool equipWriteBlocked;
        public string equipReconciliationReason;
        public bool upgradeWriteBlocked;
        public string upgradePendingPhase;
        public string upgradeOriginCommandId;
        public int? upgradeCharIndex;
        public bool drawWriteBlocked;
        public bool drawRecoveryRequired;
        public DrawEvidenceDto draw;
    }

    internal sealed class WorldActionDto
    {
        internal UnityEngine.Collider2D campApproach;
        public string commandType;
        public string label;
        public string description;
        public Dictionary<string, object> payload = new Dictionary<string, object>();
        public bool enabled = true;
        public string blockedReason;
    }

    internal sealed class RunMetaDto
    {
        public int difficulty;
        public string playMode;
        public bool hopeMode;
        public int hopeModeLevel;
        public int stageNum;
        public string stageKey;
        public string storyGoalDesc;
        public int bloodMistLevel;
        public int? bloodMistLevel3Option;
        public bool? bloodMistLevel4DoubleBoss;
        public bool crimsonOpen;
        public bool goRedWild;
        public bool isShiranuiStory;
        public bool hasSpecialRule;
        public int loopNum;
        public bool bossClear;
        public bool gameStarted;
    }

    internal sealed class EconomyDto
    {
        public int gold;
        public int soulstones;
        public int timeMoney;
        public int maxAp; // Legacy field: raw TempSaveData._AP before modifiers.
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? effectiveAp;
        public int partySpeed;
        public int rerollCount;
        public int anvilCount;
        public int soulUpgradeApCount;
        public int soulUpgradeDrawCount;
        public int soulUpgradeSpdCount;
    }

    internal sealed class CharacterStatsDto
    {
        public int maxHp;
        public float atk;
        public float reg;
        public float def;
        public float hit;
        public float dod;
        public float cri;
        public int spd;
    }

    internal sealed class PartySkillEnhancementDto
    {
        public string skillKey;
        public string name;
        public string effectKey;
        public string effect;
        public int baseCost;
        public int? persistentCostDelta;
    }

    internal sealed class PartyMemberDto
    {
        public int index;
        public string key;
        public string name;
        public int level;
        public int levelUpSoulCost;
        public int hp;
        public int maxHp;
        public bool incapacitated;
        public string passiveName;
        public CharacterStatsDto stats;
        public string fixedAbilityKey;
        public string fixedAbilityName;
        public List<string> skills = new List<string>();
        public List<string> skillKeys = new List<string>();
        [Newtonsoft.Json.JsonIgnore] internal List<string> skillDefinitionKeys = new List<string>();
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<PartySkillEnhancementDto> skillEnhancements;
        public int equipSlotCount;
        public List<WorldItemDto> equips = new List<WorldItemDto>();
    }

    internal sealed class WorldItemDto
    {
        public int index;
        public string key;
        public string name;
        public string itemType;
        public int stackCount;
        public bool identified = false;
        public string identificationStatus;
        public int? chargeNow;
        public int? chargeMax;
        public bool usable;
        public bool equipable;
        public bool? equipLocked;
        public int? price;
        public bool soldOut;
        public string description;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? shelfAppearance;
    }

    internal sealed class TitleStateDto
    {
        public string version;
        public string startText;
        public bool saveLoadOpen;
    }

    internal sealed class KeepPlayingDto
    {
        public bool deleteConfirmationOpen;
        public string stageText;
        public string goldText;
        public string timeText;
        public string challengeText;
    }

    internal sealed class ActiveSaveSlotDto
    {
        public int index;
        public string slotName;
    }

    internal sealed class SaveSlotDto
    {
        public int index;
        public string slotName;
        public bool hasData;
        public string dateText;
        public string loopText;
        public bool isError;
        public bool isActiveSlot;
    }

    internal sealed class SaveSelectDto
    {
        public bool loadConfirmOpen;
        public List<SaveSlotDto> slots = new List<SaveSlotDto>();
    }

    internal sealed class ArkStateDto
    {
        public bool canStartRun;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string area;
        public bool inLucyRoom;
        public bool hasGameStartDoor;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public float? worldX, worldY, eastDoorWorldX, eastDoorWorldY;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string eastDoorDirection;
    }

    internal sealed class FieldObjectDto
    {
        internal ArkPassage arkPassage;
        internal EventObject nativeTarget;
        public int index;
        public string name;
        public string gameObjectName;
        public float x;
        public float y;
        public bool used;
    }

    internal sealed class ModeSelectDto
    {
        public List<string> modes = new List<string>();
    }

    internal sealed class PreRunCharacterDto
    {
        public int index;
        public string key;
        public string name;
        public bool locked;
        public bool selected;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string role;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string passiveName;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string summary;
    }

    internal sealed class StarterSkillSelectDto
    {
        public string characterName;
        public List<StarterSkillOptionDto> options = new List<StarterSkillOptionDto>();
    }

    internal sealed class StarterSkillOptionDto
    {
        internal SkinSkillElement nativeRow;
        public string name;
        public bool selected;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string description;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string costText;
    }

    internal sealed class PreRunDifficultyDto
    {
        public string current;
        public string label;
        public string[] available;
        public bool canChange;
    }

    internal sealed class PreRunSelectDto
    {
        public int totalCharacters;
        public int selectedCount;
        public int requiredCount;
        public PreRunDifficultyDto difficulty;
        public string difficultyText;
        public bool canStart;
        public List<PreRunCharacterDto> characters = new List<PreRunCharacterDto>();
    }

    internal sealed class VisibleMapMarkerDto
    {
        public int x;
        public int y;
        public string mapIcon;
    }

    internal sealed class VisibleTileDto
    {
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EndgameSanctuaryActions.ChestDto sanctuaryChest;
        internal bool endgameInteractable;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public MapTravelDestinationDto fastTravelDestination;
        public int x;
        public int y;
        public string tileType;
        public bool open;
        public bool cursed;
        public bool walkable;
        public bool reachable;
        public int distance;
        public bool isBossTile;
        public bool isTeleportTile;
        public bool hasInteractable;
        public string interactableName;
        public bool interactableUsed;
        public bool guardedByMonster;
        public bool requiresKey;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string mapIcon;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string mapIconTint;

        internal VisibleTileDto WithoutMiniMapArt()
        {
            if (mapIcon == null && mapIconTint == null) return this;
            var copy = (VisibleTileDto)MemberwiseClone();
            copy.mapIcon = null;
            copy.mapIconTint = null;
            return copy;
        }
    }

    internal sealed class NearbyInteractableDto
    {
        public string name;
        public string gameObjectName;
        public bool guardedByMonster;
        public bool lockedByKey;
        public bool usable;
    }

    internal sealed class OverworldMapDto
    {
        internal int fieldMapInstance;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EndgameTrueEndingActions.CampRouteDto endgameCamp;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EndgameTrueEndingActions.UnknownSpaceDto unknownSpace;
        public bool fullMapOpen;
        internal bool nativeArrivalMap, arrivalFocusBound;
        public bool mapReady;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public Dictionary<string, bool> gates;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<string> failedGates;
        public string stageKey;
        public bool isCamp;
        public bool canNextStage;
        public bool clearMap;
        public int? playerX;
        public int? playerY;
        public float? worldX;
        public float? worldY;
        public bool canOpenCharStat;
        public bool movementLocked;
        public string movementLockSource;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string interactionPrompt;
        public NearbyInteractableDto nearbyInteractable;
        public List<VisibleTileDto> visibleTiles = new List<VisibleTileDto>();
        public List<VisibleMapMarkerDto> mapPreviewMarkers = new List<VisibleMapMarkerDto>();
    }

    internal sealed class MapTravelDestinationDto
    {
        public int x;
        public int y;
    }

    internal sealed class RelicDisplayDto
    {
        public int slotCount;
        public int emptySlots;
    }

    internal sealed class CampStateDto
    {
        public bool healed;
        public bool bloodMistUpgraded;
        public bool crimsonOpen;
        public bool partyAdded;
        public bool enforced;
        public List<string> availableFacilities = new List<string>();
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string friendshipNotice;
    }

    internal sealed class CampRecruitCharacterDto
    {
        public int index;
        public string key;
        public string name;
    }

    internal sealed class CampRecruitDto
    {
        public string selectedKey;
        public bool recruitWindowOpen;
        public List<CampRecruitCharacterDto> characters = new List<CampRecruitCharacterDto>();
    }

    internal sealed class BloodyMistDto
    {
        public string phase;
        public int targetLevel;
        public string levelText;
        public string advantage;
        public string penalty;
        public bool canApply;
        public bool canContinue;
    }

    internal sealed class CampAnvilDto
    {
        public string combineInfo;
        public string combinePercent;
        public string combineCount;
        public bool canCombine;
        public string stageBlockedReason;
        public string combineBlockedReason;
        public List<WorldItemDto> materials = new List<WorldItemDto>();
        [Newtonsoft.Json.JsonIgnore] internal Dictionary<int, int> materialInstances = new Dictionary<int, int>();
        [Newtonsoft.Json.JsonIgnore] internal Dictionary<int, int> eligibleInventoryInstances = new Dictionary<int, int>();
    }

    internal sealed class CharStatSkillCardDto
    {
        public int slotIndex;
        public string name;
        public string costText;
        [Newtonsoft.Json.JsonIgnore] internal Skill skill;
    }

    internal sealed class CharStatStateDto
    {
        public int selectedCharIndex;
        public string selectedCharName;
        public string selectedPage;
        public int visibleSkillCount;
        public List<CharStatSkillCardDto> skillCards = new List<CharStatSkillCardDto>();
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public CharStatSkillCardDto fixedAbilityCard;
        public bool fixedAbilityControlAvailable;
        public bool forgetSkillControlAvailable;
        public bool canLevelUp;
        public string levelUpSoulCostText;
        public bool canUpgradeMp;
        public string mpSoulCostText;
        public bool canUpgradeDraw;
        public string drawSoulCostText;
    }

    internal sealed class RewardStateDto
    {
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? confirmOnly;
        public bool cancelConfirmOpen;
        public int itemCount;
        public List<WorldItemDto> items = new List<WorldItemDto>();
        public int? inventoryUsedSlots;
        public int? inventoryMaxSlots;
        public int? inventoryFreeSlots;
    }

    internal sealed class StoreStateDto
    {
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? isSpecialShop;
        public string subMode;
        public int gold;
        public List<WorldItemDto> items = new List<WorldItemDto>();
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public StoreIdentificationDto identification;
    }

    internal sealed class StoreIdentificationDto
    {
        public string priceText;
        public WorldItemDto stagedItem;
    }

    internal sealed class EventOptionDto
    {
        public int index;
        public string text;
        public string tooltip;
        public bool enabled;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? goldCost;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string blockedReason;
    }

    internal sealed class ActiveEventDto
    {
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool selectingPartyTarget;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? itemSlotCount;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? canTakeItem;
        public string title;
        public string helpText;
        public string description;
        public bool canLeave;
        public List<string> options = new List<string>();
        public List<EventOptionDto> optionDetails = new List<EventOptionDto>();
        public List<WorldItemDto> eventInventory = new List<WorldItemDto>();
    }

    internal sealed class FieldEventOptionDto
    {
        public int index;
        public string eventKey;
        public string name;
        public string description;
    }

    internal sealed class FieldEventSelectDto
    {
        public bool canReroll;
        public string remainText;
        public List<FieldEventOptionDto> options = new List<FieldEventOptionDto>();
    }

    internal sealed class SelectButtonOptionDto
    {
        public int index;
        public string text;
        public bool interactable;
    }

    internal sealed class SelectButtonsStateDto
    {
        public bool clickNoCancel;
        public List<SelectButtonOptionDto> options = new List<SelectButtonOptionDto>();
    }

    internal sealed class SelectItemStateDto
    {
        public bool canCancel;
        public List<WorldItemDto> items = new List<WorldItemDto>();
        [Newtonsoft.Json.JsonIgnore] internal Dictionary<int, int> itemInstances = new Dictionary<int, int>();
    }

    internal sealed class EnforceOptionDto
    {
        public int index;
        public string title;
        public string description;
        public string conditional;
        public string characterCondition;
        public string effectKey;
        public int? minCost;
        public int? maxCost;
        [Newtonsoft.Json.JsonIgnore] internal EnforceButton button;
    }

    internal sealed class EnforceResultDto
    {
        public string skillName;
        public string effect;
    }

    internal sealed class EnforceStateDto
    {
        public string title;
        public bool weak;
        public string restriction;
        public List<EnforceOptionDto> options = new List<EnforceOptionDto>();
    }

    internal sealed class DialogueChoiceDto
    {
        public int index;
        public string text;
        public bool interactable = true;
    }

    internal sealed class DialogueStateDto
    {
        public string speaker;
        public string text;
        public bool nowPrinting;
        public bool canSkip;
        public bool skipActive;
        public long lineRevision;
        public bool isChoice;
        public bool choicesUnreadable;
        public List<DialogueChoiceDto> choices = new List<DialogueChoiceDto>();
    }

    internal sealed class RunResultDto
    {
        public string outcome;
        public string endingType;
        public string stageText;
        public string deadCountText;
        public string goldText;
        public string playTimeText;
        public string message;
        public bool canContinue;
    }
}
