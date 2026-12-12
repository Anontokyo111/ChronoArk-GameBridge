using System.Collections.Generic;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Plain managed DTOs safe to pass across the Unity main thread / background writer boundary.
    /// No UnityEngine.Object or game-assembly types may be referenced here.
    /// </summary>
    internal sealed class GameStateSnapshot
    {
        public int schemaVersion = 1;
        public string gameBuild;
        public string sessionId;
        public string battleId;
        public long sequence;
        public string stateHash;
        public long timestamp;
        public string status;
        public bool inBattle;
        public bool battleEnded;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public BattleTerminalDto battleTerminal;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? victoryRewardReady;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string stageBossVictorySurface;
        internal bool stageBossVictoryPending;
        internal string victoryQueue;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? battleWave;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? waveRewardReady;
        public int? turn;
        public BattlePhaseDto phase;
        public ManaDto mana;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? partyShield;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<BattleRelicDto> relics;
        public TurnActionsDto turnActions;
        public DeckSummaryDto deck;
        public BattleItemInventoryDto battleItems;
        public List<ActorDto> allies = new List<ActorDto>();
        public List<ActorDto> enemies = new List<ActorDto>();
        public List<HandCardDto> hand = new List<HandCardDto>();
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<HandSwapCandidateDto> swapCandidates;

        internal HandSwapCandidateDto FindSwapCandidate(int cardInstanceId)
        {
            return swapCandidates == null ? null : swapCandidates.Find(row => row.cardInstanceId == cardInstanceId);
        }

        internal GameStateSnapshot Clone()
        {
            var copy = new GameStateSnapshot
            {
                schemaVersion = schemaVersion,
                gameBuild = gameBuild,
                sessionId = sessionId,
                battleId = battleId,
                sequence = sequence,
                stateHash = stateHash,
                timestamp = timestamp,
                status = status,
                inBattle = inBattle,
                battleEnded = battleEnded,
                battleTerminal = battleTerminal == null ? null : battleTerminal.Clone(),
                victoryRewardReady = victoryRewardReady,
                stageBossVictorySurface = stageBossVictorySurface,
                victoryQueue = victoryQueue,
                battleWave = battleWave,
                waveRewardReady = waveRewardReady,
                turn = turn,
                phase = phase != null ? phase.Clone() : null,
                mana = mana != null ? mana.Clone() : null,
                partyShield = partyShield,
                relics = relics != null ? relics.ConvertAll(relic => relic.Clone()) : null,
                turnActions = turnActions != null ? turnActions.Clone() : null,
                deck = deck != null ? deck.Clone() : null,
                battleItems = battleItems != null ? battleItems.Clone() : null,
                swapCandidates = swapCandidates != null ? swapCandidates.ConvertAll(row => row.Clone()) : null,
                allies = allies != null ? new List<ActorDto>(allies.Count) : null,
                enemies = enemies != null ? new List<ActorDto>(enemies.Count) : null,
                hand = hand != null ? new List<HandCardDto>(hand.Count) : null
            };
            if (allies != null)
            {
                for (int i = 0; i < allies.Count; i++)
                {
                    copy.allies.Add(allies[i] != null ? allies[i].Clone() : null);
                }
            }
            if (enemies != null)
            {
                for (int i = 0; i < enemies.Count; i++)
                {
                    copy.enemies.Add(enemies[i] != null ? enemies[i].Clone() : null);
                }
            }
            if (hand != null)
            {
                for (int i = 0; i < hand.Count; i++)
                {
                    copy.hand.Add(hand[i] != null ? hand[i].Clone() : null);
                }
            }
            return copy;
        }
    }

    internal sealed class BattleItemInventoryDto
    {
        public int? usedPotions;
        public int? maxPotions;
        public bool potionLimitApplies;
        // Null denotes an unreadable container. Slot values are the native sparse indices.
        public List<BattleItemDto> active;
        public List<BattleItemDto> inventory;

        internal List<BattleItemDto> GetItems(string source)
        {
            if (source == "active") return active;
            if (source == "inventory") return inventory;
            return null;
        }

        internal BattleItemInventoryDto Clone()
        {
            return new BattleItemInventoryDto
            {
                usedPotions = usedPotions,
                maxPotions = maxPotions,
                potionLimitApplies = potionLimitApplies,
                active = active != null ? active.ConvertAll(item => item.Clone()) : null,
                inventory = inventory != null ? inventory.ConvertAll(item => item.Clone()) : null
            };
        }
    }

    internal sealed class BattleItemDto
    {
        public int itemIndex;
        public int instanceId;
        public string key;
        public string name;
        public string description;
        public bool identified;
        public string kind;
        public int stackCount;
        public int? charge;
        public bool countsAsPotion;
        public bool consumedOnUse;
        public string targetTypeKey;
        public string requiredTargetRole;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string usageRestriction;
        public string blockedReason;

        internal BattleItemDto Clone()
        {
            return (BattleItemDto)MemberwiseClone();
        }
    }

    internal sealed class TurnActionsDto
    {
        public bool canEndTurn;
        public int waitCount;
        public int turnUseWaitNum;
        public bool canWait;
        public int discardCount;

        internal TurnActionsDto Clone()
        {
            return new TurnActionsDto
            {
                canEndTurn = canEndTurn,
                waitCount = waitCount,
                turnUseWaitNum = turnUseWaitNum,
                canWait = canWait,
                discardCount = discardCount
            };
        }
    }

    internal sealed class DeckSummaryDto
    {
        public int remainingCount;
        public int usedDeckCount;
        // Sorted multiset by (owner, name, key) so draw order is never disclosed.
        public List<DeckCardCountDto> remainingCards = new List<DeckCardCountDto>();

        internal DeckSummaryDto Clone()
        {
            var copy = new DeckSummaryDto
            {
                remainingCount = remainingCount,
                usedDeckCount = usedDeckCount,
                remainingCards = remainingCards != null ? new List<DeckCardCountDto>(remainingCards.Count) : null
            };
            if (remainingCards != null)
            {
                for (int i = 0; i < remainingCards.Count; i++)
                {
                    copy.remainingCards.Add(remainingCards[i] != null ? remainingCards[i].Clone() : null);
                }
            }
            return copy;
        }
    }

    internal sealed class DeckCardCountDto
    {
        public string key;
        public string name;
        public string owner;
        public int count;

        internal DeckCardCountDto Clone()
        {
            return new DeckCardCountDto
            {
                key = key,
                name = name,
                owner = owner,
                count = count
            };
        }
    }

    internal sealed class BattlePhaseDto
    {
        public bool? actionWindow;
        public bool? delayWait;
        public bool battleFinishing;
        public bool targetSelecting;
        public bool cantTurnEnd;
        public bool nowEndedTurn;
        public bool hasSelectedSkill;

        internal BattlePhaseDto Clone()
        {
            return new BattlePhaseDto
            {
                actionWindow = actionWindow,
                delayWait = delayWait,
                battleFinishing = battleFinishing,
                targetSelecting = targetSelecting,
                cantTurnEnd = cantTurnEnd,
                nowEndedTurn = nowEndedTurn,
                hasSelectedSkill = hasSelectedSkill
            };
        }
    }

    internal sealed class BattleRelicDto
    {
        public int slotIndex;
        public string key;
        public string name;
        public string description;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? battleOnly;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? counter;

        internal BattleRelicDto Clone() { return (BattleRelicDto)MemberwiseClone(); }
    }

    internal sealed class ManaDto
    {
        public int current;
        public int maximum;

        internal ManaDto Clone()
        {
            return new ManaDto
            {
                current = current,
                maximum = maximum
            };
        }
    }

    internal sealed class FixedAbilityDto
    {
        public string skillKey;
        public string name;
        public int? cost;
        public int cooldown;
        public bool usable;
        public bool usedThisTurn;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? spentForBattle;
        public bool inactive;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<string> keywords;

        internal FixedAbilityDto Clone()
        {
            return new FixedAbilityDto
            {
                skillKey = skillKey,
                name = name,
                cost = cost,
                cooldown = cooldown,
                usable = usable,
                usedThisTurn = usedThisTurn,
                spentForBattle = spentForBattle,
                keywords = keywords == null ? null : new List<string>(keywords),
                inactive = inactive
            };
        }
    }

    internal sealed class ActorDto
    {
        public string id;
        public string name;
        public int? hp;
        public int? maxHP;
        public int? healingGauge;
        public bool cantHeal;
        public int? shield;
        public int? overload;
        public int? speed;
        public bool taunt;
        public bool boss;
        public bool dead;
        public FixedAbilityDto fixedAbility;
        public List<StatusEffectDto> buffs = new List<StatusEffectDto>();
        public List<QueuedActionDto> queuedActions;

        internal ActorDto Clone()
        {
            var copy = new ActorDto
            {
                id = id,
                name = name,
                hp = hp,
                maxHP = maxHP,
                healingGauge = healingGauge,
                cantHeal = cantHeal,
                shield = shield,
                overload = overload,
                speed = speed,
                taunt = taunt,
                boss = boss,
                dead = dead,
                fixedAbility = fixedAbility != null ? fixedAbility.Clone() : null,
                buffs = buffs != null ? new List<StatusEffectDto>(buffs.Count) : null,
                queuedActions = queuedActions != null ? new List<QueuedActionDto>(queuedActions.Count) : null
            };
            if (buffs != null)
            {
                for (int i = 0; i < buffs.Count; i++)
                {
                    copy.buffs.Add(buffs[i] != null ? buffs[i].Clone() : null);
                }
            }
            if (queuedActions != null)
            {
                for (int i = 0; i < queuedActions.Count; i++)
                {
                    copy.queuedActions.Add(queuedActions[i] != null ? queuedActions[i].Clone() : null);
                }
            }
            return copy;
        }
    }

    internal sealed class StatusEffectDto
    {
        public string name;
        public int stacks;
        public bool debuff;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string category;

        internal StatusEffectDto Clone()
        {
            return new StatusEffectDto
            {
                name = name,
                stacks = stacks,
                debuff = debuff,
                category = category
            };
        }
    }

    internal sealed class QueuedActionDto
    {
        // Only player-visible countdown/cast speed is exported;
        // enemy skill names and targets are hidden from players in normal gameplay.
        public int? castSpeed;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string castSpeedDisplay;

        internal QueuedActionDto Clone()
        {
            return new QueuedActionDto
            {
                castSpeed = castSpeed,
                castSpeedDisplay = castSpeedDisplay
            };
        }
    }

    internal sealed class HandIconDto
    {
        public int iconGroup;
        public string name;
        public string text;

        internal HandIconDto Clone()
        {
            return (HandIconDto)MemberwiseClone();
        }
    }

    internal sealed class HandCardDto
    {
        public int instanceId;
        public int handIndex;
        public string key;
        public string name;
        public string owner;
        public int? baseCost;
        public int? instanceCost;
        public int? overloadCost;
        public int? displayedCost;
        public int? previewDamage;
        public int? previewHeal;
        public List<string> keywords = new List<string>();
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<HandIconDto> icons;
        public bool masked;

        internal HandCardDto Clone()
        {
            return new HandCardDto
            {
                instanceId = instanceId,
                handIndex = handIndex,
                key = key,
                name = name,
                owner = owner,
                baseCost = baseCost,
                instanceCost = instanceCost,
                overloadCost = overloadCost,
                displayedCost = displayedCost,
                previewDamage = previewDamage,
                previewHeal = previewHeal,
                keywords = masked ? new List<string>() : keywords != null ? new List<string>(keywords) : null,
                icons = masked || icons == null ? null : icons.ConvertAll(icon => icon.Clone()),
                masked = masked
            };
        }
    }

    internal sealed class HandSwapCandidateDto
    {
        public int cardInstanceId;
        public bool enabled;
        public string blockedReason;
        public bool? discardOnly;

        // Used for verification even when the card's display is masked.
        internal bool skipsReplacement;

        internal HandSwapCandidateDto Clone()
        {
            return (HandSwapCandidateDto)MemberwiseClone();
        }
    }
}
