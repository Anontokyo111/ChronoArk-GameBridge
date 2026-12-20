using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TMPro;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Reads live Unity / Chrono Ark battle objects on the Unity main thread
    /// and copies them into plain managed DTOs.
    /// </summary>
    internal sealed class GameStateReader
    {
        private static readonly Regex RichTextTagRegex = new Regex("<[^>]+>", RegexOptions.Compiled);

        private readonly BattleEntityRegistry registry;
        private readonly FixedUseHistory fixedUses = new FixedUseHistory();
        private BattleSystem previousBattle;
        private string currentBattleId;
        private bool wasEnded;
        private TempSaveData encounterRun;
        private FieldSystem encounterField;
        private StageSystem encounterStage;
        private BloodyMist encounterMist;
        private bool firstBossCanHandoff;
        private bool awaitingSecondBoss;
        private bool secondBoss;
        private string stageBossKey;

        internal GameStateReader(BattleEntityRegistry registry)
        {
            this.registry = registry;
        }

        internal BattleEntityRegistry Registry { get { return registry; } }

        internal void Capture(GameStateSnapshot state, BattleSystem battle)
        {
            bool sameEncounter = firstBossCanHandoff && ReferenceEquals(PlayData.TSavedata, encounterRun) &&
                ReferenceEquals(FieldSystem.instance, encounterField) &&
                ReferenceEquals(StageSystem.instance, encounterStage) && ReferenceEquals(encounterRun.bMist, encounterMist);
            if (sameEncounter && (BattleTerminalSettlement.DoubleBattleScheduled(encounterField, encounterMist) ||
                encounterMist.Level4DoubleBoss))
                awaitingSecondBoss = true;

            if (battle == null || !battle.gameObject.activeInHierarchy)
            {
                if (sameEncounter && awaitingSecondBoss)
                {
                    state.battleId = currentBattleId;
                    state.battleWave = 1;
                    state.status = "between_waves";
                    state.battleEnded = true;
                    state.stateHash = ComputeStateHash(state);
                    return;
                }
                if ((battle == null || ReferenceEquals(battle, previousBattle)) && StageBossCleared())
                {
                    // Scene unload can make the battle inactive several frames before FieldSystem clears it.
                    state.battleId = currentBattleId;
                    if (ReferenceEquals(BattleSystem.instance, null) && encounterField.BattleAfterDelegate == null &&
                        UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Field")
                        state.stageBossVictorySurface = "field";
                    else
                        state.stageBossVictoryPending = true;
                }
                else if (battle != null && ReferenceEquals(battle, previousBattle) &&
                    ReferenceEquals(encounterRun, PlayData.TSavedata) && battle.MainQueueData != null &&
                    battle.MainQueueData.Key == EndgameTrueEndingActions.AzarQueue)
                {
                    state.battleId = currentBattleId;
                    state.victoryQueue = battle.MainQueueData.Key;
                }
                else ResetBattleTracking();
                state.battleTerminal = BattleTerminalSettlement.Read(state.sessionId);
                state.status = "outside";
                state.inBattle = false;
                state.battleEnded = state.stageBossVictoryPending || state.stageBossVictorySurface != null;
                state.stateHash = ComputeStateHash(state);
                return;
            }

            state.victoryQueue = battle.MainQueueData != null ? battle.MainQueueData.Key : null;
            bool ended = battle.BattleEndBool;
            bool continuingAzar = state.victoryQueue == EndgameTrueEndingActions.AzarQueue &&
                ReferenceEquals(encounterRun, PlayData.TSavedata);
            if (!ReferenceEquals(previousBattle, battle) || (wasEnded && !ended && !continuingAzar))
            {
                bool handoff = sameEncounter && awaitingSecondBoss && encounterMist.Level4DoubleBoss &&
                    !ReferenceEquals(previousBattle, battle);
                StartNewBattleTracking(battle, handoff);
            }

            if (!ended && stageBossKey == null && battle.BossBattle)
                BindStageBoss(state.victoryQueue);

            state.battleTerminal = BattleTerminalSettlement.Read(state.sessionId);
            wasEnded = ended;
            state.battleId = currentBattleId;
            state.battleEnded = ended;
            state.inBattle = !ended;
            state.battleWave = secondBoss ? (int?)2 : awaitingSecondBoss ? (int?)1 : null;
            BattleTeam allyTeam = battle.AllyTeam;
            var run = PlayData.TSavedata;
            var difficulty = ReadDifficulty(SaveManager.savemanager);
            int? maximum = ended ? null : ReadyMana(battle, run, difficulty);
            if (!ended && !maximum.HasValue)
            {
                state.status = "initializing";
                state.stateHash = ComputeStateHash(state);
                return;
            }
            if (run != null && difficulty.HasValue) state.battleItems = ReadBattleItems(allyTeam, difficulty.Value);

            if (ended)
            {
                state.status = "ended";
                RewardInven reward = WorldStateReader.FindActive<RewardInven>();
                // The native victory path gives the reward inventory the battle's own list.
                // Other events can open the same UI with their own reward list.
                if (!BattleTerminalSettlement.UsesScriptedVictory(state.victoryQueue) &&
                    reward != null && reward.MyInven != null && battle.Reward != null &&
                    battle.Reward.Count > 0 && ReferenceEquals(reward.MyInven.InventoryItems, battle.Reward))
                {
                    MarkBoundReward(state, awaitingSecondBoss);
                }
                else if (StageBossCleared())
                {
                    var unlock = WorldStateReader.ResolveActivePopupRoot() as UnlockWindow;
                    if (unlock != null && unlock.ApplyBtn != null &&
                        WorldStateReader.FindInteractableButtonsUnder(unlock.ApplyBtn.gameObject).Count > 0)
                        state.stageBossVictorySurface = "unlock";
                    if (WorldStateReader.FindActiveDialogue() != null)
                        state.stageBossVictorySurface = "dialogue";
                    state.stageBossVictoryPending = state.stageBossVictorySurface == null;
                }
                state.stateHash = ComputeStateHash(state);
                return;
            }

            state.turn = battle.TurnNum;
            if (battle.PartyBarrierText != null && battle.PartyBarrierText.isActiveAndEnabled)
                state.partyShield = ReadPartyShield(battle.PartyBarrierText.text);
            state.relics = ReadBattleRelics();
            state.phase = new BattlePhaseDto
            {
                actionWindow = BattleActionGate.ReadActionWindow(battle),
                battleFinishing = battle.ClearEnabled,
                targetSelecting = battle.TargetSelecting,
                cantTurnEnd = battle.CantTurnEnd,
                nowEndedTurn = battle.NowEndedTurn,
                hasSelectedSkill = battle.SelectedSkill != null
            };

            state.phase.delayWait = BattleActionGate.ReadDelayWait(battle);

            state.mana = new ManaDto
            {
                current = allyTeam.AP,
                maximum = maximum.Value
            };

            bool canWait = state.phase.actionWindow == true
                && !state.phase.battleFinishing
                && state.phase.delayWait == false
                && allyTeam.WaitCount > 0
                && battle.ActWindow != null
                && battle.ActWindow.Wait != null
                && battle.ActWindow.Wait.gameObject.activeInHierarchy;

            state.turnActions = new TurnActionsDto
            {
                canEndTurn = state.phase.actionWindow == true
                    && !state.phase.battleFinishing
                    && state.phase.delayWait == false
                    && !battle.CantTurnEnd,
                waitCount = allyTeam.WaitCount,
                turnUseWaitNum = allyTeam.TurnUseWaitNum,
                canWait = canWait,
                discardCount = allyTeam.DiscardCount
            };

            state.deck = ReadDeckSummary(allyTeam);

            var actorMap = new Dictionary<BattleChar, ActorDto>(
                BattleEntityRegistry.ReferenceEqualityComparer<BattleChar>.Instance);

            foreach (BattleChar ally in allyTeam.Chars)
            {
                ActorDto dto = BuildActor(ally, isEnemy: false);
                if (dto != null)
                {
                    state.allies.Add(dto);
                    actorMap[ally] = dto;
                }
            }

            List<BattleEnemy> enemies = LivingEnemies(battle.EnemyTeam);
            if (enemies != null)
            {
                foreach (BattleEnemy enemy in enemies)
                {
                    ActorDto dto = BuildActor(enemy, isEnemy: true);
                    if (dto != null)
                    {
                        dto.queuedActions = new List<QueuedActionDto>();
                        state.enemies.Add(dto);
                        actorMap[enemy] = dto;
                    }
                }
            }

            ReadEnemyQueuedActions(battle.EnemyCastSkills, actorMap);

            // IsNowCounting walks both lists on the singleton, even for ordinary cards.
            bool queuesReady = ReferenceEquals(battle, BattleSystem.instance) &&
                CompleteQueue(battle.CastSkills) && CompleteQueue(battle.SaveSkill);
            registry.RetireAbsentMasks(allyTeam.Skills);
            state.swapCandidates = new List<HandSwapCandidateDto>(allyTeam.Skills.Count);
            for (int i = 0; i < allyTeam.Skills.Count; i++)
            {
                Skill skill = allyTeam.Skills[i];
                bool complete;
                HandCardDto card = ReadHandCard(skill, i, queuesReady, out complete);
                card.instanceId = registry.HandId(skill, card.masked);
                HandPresentation.ReadIcons(battle, card, skill, registry);
                state.hand.Add(card);
                if (complete && card.instanceId > 0)
                    state.swapCandidates.Add(ActionEnumerator.EvaluateHandSwap(allyTeam, skill, card));
            }

            state.status = "battle";
            state.stateHash = ComputeStateHash(state);
        }

        internal static int? ReadPartyShield(string renderedText)
        {
            if (string.IsNullOrWhiteSpace(renderedText)) return 0;
            int shield;
            return int.TryParse(renderedText, out shield) && shield >= 0 ? (int?)shield : null;
        }

        // ToolTipWindow appends the temporary item warning after GetDescription.
        // Never use it as a route to reveal an unidentified item.
        internal static string BattleItemText(string description, bool? battleOnly)
        {
            if (battleOnly != true) return description;
            var warning = WorldStateReader.Clean(I2.Loc.ScriptLocalization.UI_Battle_Tooltip.TempItemAlarm);
            if (string.IsNullOrWhiteSpace(warning)) return description;
            return string.IsNullOrEmpty(description) ? warning : description + "\n" + warning;
        }

        private static List<BattleRelicDto> ReadBattleRelics()
        {
            PartyInventory hud = PartyInventory.Ins;
            TempSaveData run = PlayData.TSavedata;
            if (hud == null || !hud.isActiveAndEnabled || hud.Arkitems == null ||
                run == null || run.Passive_Itembase == null) return null;

            var visible = new List<BattleRelicDto>();
            int count = Math.Min(hud.Arkitems.Count, run.Passive_Itembase.Count);
            for (int i = 0; i < count; i++)
            {
                ArkItemView view = hud.Arkitems[i];
                if (view == null || !view.isActiveAndEnabled || view.Icon == null ||
                    !view.Icon.isActiveAndEnabled || view.Icon.sprite == null || view.Icon.color.a <= 0f ||
                    view.Item == null || !ReferenceEquals(view.Item, run.Passive_Itembase[i])) continue;

                WorldItemDto item = WorldStateReader.ReadItem(view.Item, "relic", i, run);
                bool? temporary = item.identified && view.Item.IsBattleTempItem ? (bool?)true : null;
                int? counter = null;
                if (view.StackNum != null && view.StackNum.isActiveAndEnabled && view.StackNum.color.a > 0f)
                    counter = ParseRelicCounter(view.StackNum.text);
                visible.Add(new BattleRelicDto
                {
                    slotIndex = i,
                    key = item.key,
                    name = item.name,
                    description = BattleItemText(item.description, temporary),
                    battleOnly = temporary,
                    counter = counter
                });
            }
            return visible.Count != 0 ? visible : null;
        }

        internal static int? ParseRelicCounter(string text)
        {
            int count;
            return int.TryParse(text, out count) && count >= 0 ? (int?)count : null;
        }

        internal static int? ReadDifficulty(SaveManager manager)
        {
            var data = ReferenceEquals(manager, null) ? null : manager._NowData;
            return data == null ? (int?)null : data.GameOptions.Difficulty;
        }

        internal BattleItemInventoryDto ReadBattleItems(BattleTeam team)
        {
            var difficulty = ReadDifficulty(SaveManager.savemanager);
            return difficulty.HasValue && PlayData.TSavedata != null ? ReadBattleItems(team, difficulty.Value) : null;
        }

        private BattleItemInventoryDto ReadBattleItems(BattleTeam team, int difficulty)
        {
            var items = new BattleItemInventoryDto
            {
                usedPotions = team != null ? (int?)team.UsedPotionNum : null,
                maxPotions = team != null ? (int?)team.MaxPotionNum : null,
                potionLimitApplies = difficulty == 2
            };
            items.active = ReadBattleItemSlots(PartyInventory.Ins != null ? PartyInventory.Ins.ActiveInven : null, true, items);
            items.inventory = ReadBattleItemSlots(PartyInventory.InvenM, false, items);
            return items;
        }

        // Item_Active.ToolTip shows UseField or UseBattle for special items only.
        // A displayed restriction explains availability but never grants use.
        internal static string BattleItemRestriction(bool identified, bool special, bool field, bool battle)
        {
            if (!identified || !special || field == battle) return null;
            return field ? "field_only" : "battle_only";
        }

        private List<BattleItemDto> ReadBattleItemSlots(InventoryManager manager, bool activeSlot, BattleItemInventoryDto inventory)
        {
            List<ItemBase> slots = manager != null ? manager.InventoryItems : null;
            if (slots == null) return null;
            var result = new List<BattleItemDto>();
            for (int i = 0; i < slots.Count; i++)
            {
                Item_Active active = slots[i] as Item_Active;
                Item_Potions potion = slots[i] as Item_Potions;
                Item_Consume consume = slots[i] as Item_Consume;
                bool combatConsume = consume != null && consume.Data != null && consume.Data.active_battle;
                if (active == null && (activeSlot || (potion == null && !combatConsume))) continue;
                var skillItem = (Item_SkillBase)slots[i];
                string kind = active != null ? "active" : potion != null ? "potion" : "consumable";
                WorldItemDto visible = WorldStateReader.BuildRedactedOrIdentifiedItem(skillItem.itemkey,
                    () => StripRichText(skillItem.GetName).Trim(), kind, skillItem.StackCount,
                    () => skillItem.IsIdentify, null, null, null);
                var item = new BattleItemDto
                {
                    itemIndex = i,
                    instanceId = registry.GetOrAssignItemId(skillItem),
                    key = visible.key,
                    name = visible.name,
                    identified = visible.identified,
                    kind = kind,
                    stackCount = skillItem.StackCount
                };
                result.Add(item);
                if (!visible.identified)
                {
                    item.blockedReason = visible.identificationStatus;
                    continue;
                }

                try { item.description = StripRichText(skillItem.GetDescription).Trim(); } catch (Exception) { }
                var skill = skillItem.SkillData;
                item.charge = active != null ? (int?)active.ChargeNow : null;
                if (active != null && active.Data != null)
                    item.usageRestriction = BattleItemRestriction(item.identified, active.Data.Special,
                        active.Data.active_field, active.Data.active_battle);
                item.countsAsPotion = potion != null && !potion.NotCount;
                item.consumedOnUse = skillItem.Consume;
                item.targetTypeKey = skill != null && skill.Target != null ? skill.Target.Key : null;
                item.requiredTargetRole = potion != null && skill != null ? ActionEnumerator.GetBattlePotionTargetRole(skill.Key) : null;
                if (item.stackCount <= 0 || !ReferenceEquals(skillItem.MyManager, manager))
                    item.blockedReason = "BATTLE_ITEM_UNAVAILABLE";
                else if (skill == null || string.IsNullOrEmpty(skill.KeyID) || skill.KeyID == "null")
                    item.blockedReason = "BATTLE_ITEM_NO_BATTLE_SKILL";
                else if (active != null && (active.Data == null || active.Data.Special == activeSlot))
                    item.blockedReason = "BATTLE_ITEM_WRONG_CONTAINER";
                else if (active != null && active.ChargeNow < 1)
                    item.blockedReason = "ACTIVE_ITEM_NO_CHARGE";
                else if (potion != null && inventory.potionLimitApplies && inventory.usedPotions >= inventory.maxPotions)
                    item.blockedReason = "BATTLE_POTION_LIMIT_REACHED";
                else if (!activeSlot && (manager.ItemView || !skillItem.Active))
                    item.blockedReason = "BATTLE_ITEM_UNAVAILABLE";
            }
            return result;
        }

        internal static void MarkBoundReward(GameStateSnapshot state, bool awaitingSecondBoss)
        {
            if (awaitingSecondBoss) state.waveRewardReady = true;
            else state.victoryRewardReady = true;
        }

        private void BindStageBoss(string queue)
        {
            if (encounterRun == null || encounterRun.BossClear || encounterField == null ||
                encounterStage == null || encounterStage.StageData == null ||
                BattleTerminalSettlement.UsesScriptedVictory(queue)) return;
            string key = encounterStage.StageData.Key;
            if (key == GDEItemKeys.Stage_Stage1_1 || key == GDEItemKeys.Stage_Stage1_2 ||
                key == GDEItemKeys.Stage_Stage2_1 || key == GDEItemKeys.Stage_Stage2_2 ||
                key == GDEItemKeys.Stage_Stage3 || key == GDEItemKeys.Stage_Stage_Crimson ||
                key == GDEItemKeys.Stage_Stage_Crimson_2)
                stageBossKey = key;
        }

        private bool StageBossCleared()
        {
            return stageBossKey != null && ReferenceEquals(PlayData.TSavedata, encounterRun) &&
                FieldSystem.instance != null && ReferenceEquals(FieldSystem.instance, encounterField) &&
                StageSystem.instance != null && ReferenceEquals(StageSystem.instance, encounterStage) &&
                encounterStage.StageData != null && encounterStage.StageData.Key == stageBossKey &&
                encounterRun.BossClear;
        }

        private void StartNewBattleTracking(BattleSystem battle, bool handoff)
        {
            previousBattle = battle;
            if (!handoff) currentBattleId = Guid.NewGuid().ToString("N");
            fixedUses.Clear();
            registry.Reset();
            wasEnded = false;
            secondBoss = handoff;
            awaitingSecondBoss = false;
            encounterRun = PlayData.TSavedata;
            encounterField = FieldSystem.instance;
            encounterStage = StageSystem.instance;
            encounterMist = encounterRun != null ? encounterRun.bMist : null;
            stageBossKey = null;
            firstBossCanHandoff = !handoff && encounterField != null && encounterStage != null &&
                encounterMist != null && encounterMist.Level == 4 && !encounterMist.Level4DoubleBoss &&
                encounterField.BossBattle && encounterRun.StageNum == 4;
        }

        private void ResetBattleTracking()
        {
            previousBattle = null;
            currentBattleId = null;
            wasEnded = false;
            firstBossCanHandoff = awaitingSecondBoss = secondBoss = false;
            encounterRun = null;
            encounterField = null;
            encounterStage = null;
            encounterMist = null;
            stageBossKey = null;
            fixedUses.Clear();
            registry.Reset();
        }

        internal static Stat CachedStat(BattleChar actor)
        {
            return ReferenceEquals(actor, null) || actor.Info == null ? null : actor.Info.G_get_stat;
        }

        internal static int? ReadyMana(BattleSystem battle, TempSaveData run, int? difficulty)
        {
            // Track and item descriptions also depend on the active save.
            if (!difficulty.HasValue || battle.AllyTeam == null || battle.AllyTeam.Skills == null ||
                battle.EnemyTeam == null || battle.EnemyTeam.Chars == null) return null;
            return MaximumMana(run, battle.AllyTeam);
        }

        internal static int? MaximumMana(TempSaveData run, BattleTeam team)
        {
            int? mana = WorldStateReader.ReadFieldMana(run);
            if (!mana.HasValue || team == null || team.Chars == null) return null;
            Stat lucy = CachedStat(team.LucyAlly);
            if (lucy == null) return null;
            mana += lucy.MPR;
            foreach (BattleChar member in team.Chars)
            {
                if (ReferenceEquals(member, null) || member.Info == null || member.Dummy || member.IsDead) continue;
                Stat stats = CachedStat(member);
                if (stats == null) return null;
                if (!stats.Vanish) mana += stats.MPR;
            }
            return mana;
        }

        internal static List<BattleEnemy> LivingEnemies(BattleTeam team)
        {
            var result = new List<BattleEnemy>();
            if (team == null || team.Chars == null) return result;
            foreach (BattleChar member in team.Chars)
            {
                var enemy = member as BattleEnemy;
                Stat stats = CachedStat(enemy);
                if (stats != null && !enemy.Dummy && !enemy.IsDead && !stats.Vanish) result.Add(enemy);
            }
            return result;
        }

        internal static bool CompleteBuff(Buff buff)
        {
            return buff != null && buff.BuffData != null && buff.StackInfo != null;
        }

        internal static int Shield(List<Buff> buffs)
        {
            int total = 0;
            if (buffs == null) return total;
            foreach (Buff buff in buffs)
                if (CompleteBuff(buff) && !buff.DestroyBuff && buff.BarrierHP > 0) total += buff.BarrierHP;
            return total;
        }

        internal static bool HasTaunt(BattleEnemy enemy)
        {
            return !ReferenceEquals(enemy, null) && enemy.Buffs != null && enemy.Buffs.Exists(b => CompleteBuff(b) && b.BuffData.TauntStat);
        }

        internal static bool IgnoresTaunt(Skill skill)
        {
            Stat stats = CachedStat(skill.Master);
            if (skill._IgnoreTaunt || (stats != null && stats.IgnoreTaunt) ||
                skill.AllExtendeds.Exists(e => e != null && e.IgnoreTaunt)) return true;
            string key = skill.MySkill.Target.Key;
            return (key == GDEItemKeys.s_targettype_enemy || key == GDEItemKeys.s_targettype_enemy_PlusRandom)
                && stats != null && skill.Master.Buffs != null && skill.Master.Buffs.Exists(b =>
                    CompleteBuff(b) && !b.DestroyBuff && b.BuffData.Key == GDEItemKeys.Buff_B_DarkCross);
        }

        private ActorDto BuildActor(BattleChar actor, bool isEnemy)
        {
            if (actor == null || actor.Info == null || actor.Dummy)
            {
                return null;
            }

            var dto = new ActorDto
            {
                id = registry.GetOrAssignActorId(actor, isEnemy),
                name = actor.Info.Name,
                dead = actor.IsDead
            };

            Stat stats = CachedStat(actor);
            if (stats != null && !stats.HideHP)
            {
                dto.hp = actor.HP;
                dto.maxHP = stats.maxhp;
                dto.healingGauge = actor.Recovery;
                dto.cantHeal = stats.CantHeal;
                if (actor.Buffs != null)
                {
                    dto.shield = Shield(actor.Buffs);
                }
            }
            if (stats != null)
            {
                dto.speed = stats.spd;
            }

            if (!isEnemy)
            {
                dto.overload = actor.Overload;
                BattleAlly ally = actor as BattleAlly;
                if (ally != null)
                {
                    dto.fixedAbility = ReadFixedAbility(ally);
                }
            }
            else
            {
                BattleEnemy enemy = actor as BattleEnemy;
                if (enemy != null)
                {
                    dto.taunt = HasTaunt(enemy);
                    dto.boss = enemy.Boss;
                }
            }

            if (actor.Buffs != null)
            {
                foreach (Buff buff in actor.Buffs)
                {
                    StatusEffectDto visible = ReadVisibleStatus(buff);
                    if (visible != null) dto.buffs.Add(visible);
                }
            }

            return dto;
        }

        internal static bool StatusVisible(Buff buff)
        {
            return CompleteBuff(buff) && !buff.IsHide && !buff.BuffData.Hide;
        }

        internal static StatusEffectDto ReadVisibleStatus(Buff buff)
        {
            if (!StatusVisible(buff)) return null;
            var data = buff.BuffData;
            var tag = data.BuffTag;
            return new StatusEffectDto { name = data.Name, stacks = buff.StackInfo.Count, debuff = data.Debuff,
                category = VisibleDebuffCategory(data.Debuff, tag != null ? tag.Key : null) };
        }

        internal static string VisibleDebuffCategory(bool debuff, string tag)
        {
            if (!debuff || string.IsNullOrEmpty(tag)) return null;
            if (tag == GDEItemKeys.BuffTag_DOT) return "pain";
            if (tag == GDEItemKeys.BuffTag_CrowdControl) return "interference";
            if (tag == GDEItemKeys.BuffTag_Debuff) return "weakening";
            return null;
        }

        // SkillToolTip.Input displays exclusion before one-time use. The live
        // button can differ from the base skill during the King's second phase.
        internal static string UsageKeyword(bool excluded, bool disposable)
        {
            return excluded ? "exclude" : disposable ? "disposable" : null;
        }

        // BasicSkillRefill leaves ThisSkillUse set across turns on disposable
        // and excluded abilities. Follow the button, including any real reset.
        internal sealed class FixedUseHistory
        {
            private readonly Dictionary<object, int> seen = new Dictionary<object, int>();
            internal void Clear() { seen.Clear(); }
            internal bool ThisTurn(object button, int turn, bool used)
            {
                if (button == null) return false;
                if (!used) { seen.Remove(button); return false; }
                int first;
                if (!seen.TryGetValue(button, out first)) seen[button] = first = turn;
                return first == turn;
            }
        }

        private static readonly Func<BasicSkill, bool> FixedButtonActive = button => button.isActiveAndEnabled;

        internal static Skill VisibleFixedSkill(BasicSkill button, Func<BasicSkill, bool> active = null)
        {
            if (button == null || !(active ?? FixedButtonActive)(button)) return null;
            var skill = button.buttonData;
            return skill != null && skill.MySkill != null ? skill : null;
        }

        internal FixedAbilityDto ReadFixedAbility(BattleAlly ally)
        {
            if (ally == null) return null;
            BasicSkill btn = ally.MyBasicSkill;
            Skill sk = VisibleFixedSkill(btn);
            if (sk == null) return null;

            bool extensionsReady = CompleteExtensions(sk);
            var usage = extensionsReady
                ? UsageKeyword(sk.isExcept, sk.Disposable) : null;
            bool used = btn.ThisSkillUse;
            var battle = BattleSystem.instance;
            int turn = battle != null ? battle.TurnNum : 0;
            bool spent = used && turn > 0 && usage != null && ally.BasicSkill != null &&
                CompleteExtensions(ally.BasicSkill) && (ally.BasicSkill.isExcept || ally.BasicSkill.Disposable);
            return new FixedAbilityDto
            {
                keywords = usage == null ? null : new List<string> { usage },
                skillKey = sk.MySkill.Key,
                name = StripRichText(sk.MySkill.Name).Trim(),
                cost = ReadDisplayedCost(btn.MP),
                cooldown = btn.CoolDownNum,
                usable = extensionsReady && sk.MySkill.Target != null && !ReferenceEquals(sk.Master, null) &&
                    sk.Master.Info != null && btn.interactable && !btn.InActive,
                usedThisTurn = fixedUses.ThisTurn(btn, turn, used),
                spentForBattle = spent ? (bool?)true : null,
                inactive = btn.InActive
            };
        }

        internal static void ReadEnemyQueuedActions(
            List<CastingSkill> enemyCastSkills,
            Dictionary<BattleChar, ActorDto> actorMap)
        {
            if (enemyCastSkills == null) return;

            foreach (CastingSkill cast in enemyCastSkills)
            {
                if (!CompleteCast(cast) || cast.Usestate == null) continue;

                ActorDto enemyDto;
                if (!actorMap.TryGetValue(cast.Usestate, out enemyDto) || enemyDto.queuedActions == null)
                {
                    continue;
                }

                var action = ReadPublicCountdown(cast.CastSpeed);
                if (action != null) enemyDto.queuedActions.Add(action);
            }
        }

        internal static QueuedActionDto ReadPublicCountdown(int castSpeed)
        {
            // Match BattleEnemy's countdown labels. The sentinel range has no displayed countdown.
            if (castSpeed >= 900000) return null;
            return new QueuedActionDto
            {
                castSpeed = Math.Min(10, Math.Max(0, castSpeed)),
                castSpeedDisplay = castSpeed >= 10 ? "9+" : null
            };
        }

        internal static bool CompleteExtensions(Skill skill)
        {
            return skill != null && skill.AllExtendeds != null && !skill.AllExtendeds.Contains(null);
        }

        internal static bool CompleteCast(CastingSkill cast)
        {
            return cast != null && CompleteExtensions(cast.skill);
        }

        internal static bool CompleteQueue(List<CastingSkill> queue)
        {
            return queue != null && queue.TrueForAll(CompleteCast);
        }

        internal static bool CompleteHandSkill(Skill skill)
        {
            return CompleteExtensions(skill) && skill.MySkill != null && skill.MySkill.Target != null &&
                skill.MySkill.Effect_Target != null && !ReferenceEquals(skill.Master, null) && skill.Master.Info != null;
        }

        internal static HandCardDto ReadHandCard(Skill skill, int handIndex, bool queuesReady, out bool complete)
        {
            complete = queuesReady && CompleteHandSkill(skill);
            var card = new HandCardDto
            {
                handIndex = handIndex
            };

            if (!complete)
            {
                card.masked = true;
                return card;
            }

            SkillButton button = skill.MyButton;
            if (button == null || !ReferenceEquals(skill, button.Myskill))
            {
                card.masked = true;
                return card;
            }

            string visibleName = VisibleText(button.Name);
            string definitionName = skill.MySkill.Name;
            if (string.IsNullOrEmpty(definitionName) || string.IsNullOrEmpty(visibleName))
            {
                card.masked = true;
                return card;
            }

            string cleanName = StripRichText(visibleName).Trim();
            string cleanDef = StripRichText(definitionName).Trim();
            if (cleanName != cleanDef && cleanName != cleanDef + "+")
            {
                card.masked = true;
                return card;
            }

            card.name = cleanName;
            card.key = skill.MySkill.Key;
            card.baseCost = skill.MySkill.UseAp;
            card.instanceCost = skill._AP;
            // The native button renders the overload-adjusted cost. Recomputing it
            // can initialize UsedApNum on a live countdown skill.
            card.displayedCost = ReadDisplayedCost(button.MP);
            card.overloadCost = card.displayedCost;

            // SkillButton has no bound damage/heal labels. SkillTargetTooltip
            // renders target-specific totals, which cannot identify a hand row.

            if (skill.NotCount) card.keywords.Add("swift");
            if (IgnoresTaunt(skill)) card.keywords.Add("ignore_taunt");
            if (skill.TargetForceHeal) card.keywords.Add("overheal");
            if (skill.BasicOption) card.keywords.Add("basic");
            var usage = UsageKeyword(skill.isExcept, skill.Disposable);
            if (usage != null) card.keywords.Add(usage);
            if (skill.Fatal) card.keywords.Add("fatal");
            if (skill.Track) card.keywords.Add("track");
            if (skill.IsNowCounting) card.keywords.Add("counting");

            if (skill.Master != null && skill.Master.Info != null)
            {
                card.owner = skill.Master.Info.Name;
            }

            return card;
        }

        private static DeckSummaryDto ReadDeckSummary(BattleTeam allyTeam)
        {
            var summary = new DeckSummaryDto
            {
                remainingCount = allyTeam.Skills_Deck != null ? allyTeam.Skills_Deck.Count : 0,
                usedDeckCount = allyTeam.Skills_UsedDeck != null ? allyTeam.Skills_UsedDeck.Count : 0
            };

            if (allyTeam.Skills_Deck == null || allyTeam.Skills_Deck.Count == 0)
            {
                return summary;
            }

            var counts = new Dictionary<string, DeckCardCountDto>(StringComparer.Ordinal);
            foreach (Skill skill in allyTeam.Skills_Deck)
            {
                if (skill == null || skill.MySkill == null) continue;
                string key = skill.MySkill.Key ?? string.Empty;
                string name = StripRichText(skill.MySkill.Name).Trim();
                string owner = (skill.Master != null && skill.Master.Info != null && skill.Master.Info.Name != null)
                    ? skill.Master.Info.Name
                    : string.Empty;
                string composite = owner + "\u001F" + name + "\u001F" + key;

                DeckCardCountDto entry;
                if (!counts.TryGetValue(composite, out entry))
                {
                    entry = new DeckCardCountDto
                    {
                        key = string.IsNullOrEmpty(key) ? null : key,
                        name = string.IsNullOrEmpty(name) ? null : name,
                        owner = string.IsNullOrEmpty(owner) ? null : owner,
                        count = 0
                    };
                    counts[composite] = entry;
                }
                entry.count++;
            }

            var list = new List<DeckCardCountDto>(counts.Values);
            list.Sort((a, b) =>
            {
                int cmp = StringComparer.Ordinal.Compare(a.owner ?? string.Empty, b.owner ?? string.Empty);
                if (cmp != 0) return cmp;
                cmp = StringComparer.Ordinal.Compare(a.name ?? string.Empty, b.name ?? string.Empty);
                if (cmp != 0) return cmp;
                return StringComparer.Ordinal.Compare(a.key ?? string.Empty, b.key ?? string.Empty);
            });
            summary.remainingCards = list;
            return summary;
        }

        internal static string ComputeStateHash(GameStateSnapshot state)
        {
            var sb = new StringBuilder(512);
            sb.Append(state.status ?? string.Empty).Append('|')
              .Append(state.battleId ?? string.Empty).Append('|')
              .Append(state.inBattle ? '1' : '0').Append('|')
              .Append(state.battleEnded ? '1' : '0').Append('|')
              .Append(state.turn.HasValue ? state.turn.Value.ToString() : "n").Append('|');
            if (state.victoryRewardReady == true) sb.Append("victory_reward_ready|");
            if (state.stageBossVictorySurface != null) sb.Append("stage_boss_victory:").Append(state.stageBossVictorySurface).Append('|');
            if (state.battleWave.HasValue) sb.Append("wave:").Append(state.battleWave.Value).Append('|');
            if (state.waveRewardReady == true) sb.Append("wave_reward_ready|");

            if (state.phase != null)
            {
                if (state.phase.battleFinishing) sb.Append("battle_finishing|");
                sb.Append(state.phase.actionWindow.HasValue ? (state.phase.actionWindow.Value ? '1' : '0') : 'n')
                  .Append(state.phase.delayWait.HasValue ? (state.phase.delayWait.Value ? '1' : '0') : 'n')
                  .Append(state.phase.targetSelecting ? '1' : '0')
                  .Append(state.phase.cantTurnEnd ? '1' : '0')
                  .Append(state.phase.nowEndedTurn ? '1' : '0')
                  .Append('|');
            }

            if (state.mana != null)
            {
                sb.Append(state.mana.current).Append('/').Append(state.mana.maximum).Append('|');
            }

            if (state.turnActions != null)
            {
                sb.Append(state.turnActions.waitCount).Append(':').Append(state.turnActions.discardCount).Append('|');
            }

            if (state.partyShield.HasValue) sb.Append("party_shield:").Append(state.partyShield.Value).Append('|');
            if (state.relics != null)
            {
                foreach (var relic in state.relics)
                {
                    sb.Append("relic:").Append(relic.slotIndex).Append(':').Append(relic.key).Append(':').Append(relic.counter).Append('|');
                    if (relic.battleOnly == true) sb.Append("battle_only|");
                }
            }

            AppendActorsToHash(sb, state.allies);
            sb.Append('|');
            AppendActorsToHash(sb, state.enemies);
            sb.Append('|');

            if (state.hand != null)
            {
                for (int i = 0; i < state.hand.Count; i++)
                {
                    HandCardDto c = state.hand[i];
                    sb.Append(c.instanceId).Append(':')
                      .Append(c.key ?? string.Empty).Append(':')
                      .Append(c.displayedCost.HasValue ? c.displayedCost.Value.ToString() : "n").Append(':')
                      .Append(c.masked ? '1' : '0').Append(',');
                    if (!c.masked && c.keywords != null)
                        foreach (var keyword in c.keywords) sb.Append("kw:").Append(keyword).Append('|');
                    if (!c.masked && c.icons != null)
                        foreach (HandIconDto icon in c.icons)
                            sb.Append("icon:").Append(icon.iconGroup).Append(':').Append(icon.name)
                              .Append(':').Append(icon.text).Append('|');
                }
            }

            if (state.swapCandidates != null)
            {
                foreach (HandSwapCandidateDto swap in state.swapCandidates)
                    sb.Append("|swap:").Append(swap.cardInstanceId).Append(':')
                      .Append(swap.blockedReason).Append(':').Append(swap.discardOnly);
            }

            if (state.battleItems != null)
            {
                sb.Append("|items:").Append(state.battleItems.usedPotions).Append('/').Append(state.battleItems.maxPotions)
                  .Append(':').Append(state.battleItems.potionLimitApplies);
                AppendBattleItemsToHash(sb, state.battleItems.active);
                AppendBattleItemsToHash(sb, state.battleItems.inventory);
            }

            using (var sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                var hex = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                {
                    hex.Append(bytes[i].ToString("x2"));
                }
                return hex.ToString();
            }
        }

        private static void AppendBattleItemsToHash(StringBuilder sb, List<BattleItemDto> items)
        {
            sb.Append('|');
            if (items == null)
            {
                sb.Append('?');
                return;
            }
            foreach (BattleItemDto item in items)
            {
                sb.Append(item.itemIndex).Append(':').Append(item.instanceId).Append(':')
                  .Append(item.key).Append(':').Append(item.kind).Append(':').Append(item.identified).Append(':')
                  .Append(item.stackCount).Append(':').Append(item.charge).Append(':')
                  .Append(item.countsAsPotion).Append(':').Append(item.consumedOnUse).Append(':')
                  .Append(item.targetTypeKey).Append(':').Append(item.requiredTargetRole).Append(':').Append(item.blockedReason).Append(',');
            }
        }

        private static void AppendActorsToHash(StringBuilder sb, List<ActorDto> actors)
        {
            if (actors == null) return;
            for (int i = 0; i < actors.Count; i++)
            {
                ActorDto a = actors[i];
                sb.Append(a.id ?? string.Empty).Append(':')
                  .Append(a.hp.HasValue ? a.hp.Value.ToString() : "n").Append('/')
                  .Append(a.maxHP.HasValue ? a.maxHP.Value.ToString() : "n").Append('+')
                  .Append(a.shield.HasValue ? a.shield.Value.ToString() : "n").Append('r')
                  .Append(a.healingGauge.HasValue ? a.healingGauge.Value.ToString() : "n").Append('o')
                  .Append(a.overload.HasValue ? a.overload.Value.ToString() : "n").Append(':')
                  .Append(a.dead ? '1' : '0').Append(a.taunt ? 'T' : 'n').Append(':');
                if (a.fixedAbility != null)
                {
                    sb.Append('f').Append(a.fixedAbility.usedThisTurn ? '1' : '0')
                      .Append(a.fixedAbility.cooldown).Append(':').Append(a.fixedAbility.skillKey).Append(':')
                      .Append(a.fixedAbility.cost).Append(':').Append(a.fixedAbility.inactive ? '1' : '0')
                      .Append(a.fixedAbility.usable ? '1' : '0').Append(':');
                    if (a.fixedAbility.keywords != null)
                        foreach (var keyword in a.fixedAbility.keywords) sb.Append("fixed_kw:").Append(keyword).Append('|');
                    if (a.fixedAbility.spentForBattle == true) sb.Append("fixed_spent|");
                }
                if (a.buffs != null)
                {
                    sb.Append(a.buffs.Count);
                    foreach (var buff in a.buffs)
                        if (buff != null) sb.Append(':').Append(buff.name).Append(':').Append(buff.stacks)
                            .Append(':').Append(buff.debuff).Append(':').Append(buff.category);
                }
                if (a.queuedActions != null)
                {
                    sb.Append('q').Append(a.queuedActions.Count);
                    for (int q = 0; q < a.queuedActions.Count; q++)
                    {
                        sb.Append('_').Append(a.queuedActions[q].castSpeed.HasValue ? a.queuedActions[q].castSpeed.Value.ToString() : "n");
                    }
                }
                sb.Append(',');
            }
        }

        private static string VisibleText(TMP_Text label)
        {
            return label != null && label.isActiveAndEnabled ? label.text : null;
        }

        private static int? ReadDisplayedCost(TMP_Text label)
        {
            int cost;
            return int.TryParse(StripRichText(VisibleText(label)).Trim(), out cost) ? (int?)cost : null;
        }

        private static string StripRichText(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.IndexOf('<') >= 0 ? RichTextTagRegex.Replace(text, string.Empty) : text;
        }
    }
}
