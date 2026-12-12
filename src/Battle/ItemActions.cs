using System;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        private TriggerOutcome TriggerBattleItem(
            CommandPayload payload, DecisionSnapshotDto before, BattleSystem battle, ExecutionTracker tracker)
        {
            string source = payload != null && payload.itemSource != null ? payload.itemSource : "active";
            int index = payload != null && payload.itemIndex.HasValue ? payload.itemIndex.Value : 0;
            if ((source != "active" && source != "inventory") || index < 0
                || (source == "inventory" && !payload.itemIndex.HasValue))
                return TriggerOutcome.Reject(400, "INVALID_BATTLE_ITEM_SLOT",
                    "Use itemSource active or inventory and a non-negative itemIndex.", false, before);

            BattleItemDto selected = FindBattleItem(before.state.battleItems, source, index);
            InventoryManager manager = source == "active"
                ? (PartyInventory.Ins != null ? PartyInventory.Ins.ActiveInven : null)
                : PartyInventory.InvenM;
            var slots = manager != null ? manager.InventoryItems : null;
            var item = slots != null && index < slots.Count ? slots[index] as Item_SkillBase : null;
            if (selected == null || item == null || registry.GetOrAssignItemId(item) != selected.instanceId)
                return TriggerOutcome.Reject(409, "BATTLE_ITEM_UNAVAILABLE", "The specified native inventory slot has no battle item.", false, before);
            if (selected.blockedReason != null)
                return TriggerOutcome.Reject(409, selected.blockedReason, "The selected battle item cannot be used.", false, before);
            if (battle.UseingItem != null || battle.AllyTeam.DummyChar == null
                || (source == "inventory" && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "Battle")
                || (FieldSystem.instance != null && FieldSystem.instance.BattleStartFlag))
                return TriggerOutcome.Reject(409, "BATTLE_ITEM_NOT_READY", "The native item selection is unavailable.", false, before);

            string mode = ActionEnumerator.ClassifyBattleItemTargetMode(selected.targetTypeKey);
            if (mode == ActionEnumerator.TargetModeUnsupported)
                return TriggerOutcome.Reject(409, "UNSUPPORTED_BATTLE_ITEM_TARGET", "The item uses an unsupported native target type.", false, before);

            string targetId = payload != null ? payload.targetActorId : null;
            int? targetCardId = payload != null ? payload.cardInstanceId : null;
            BattleChar actorTarget = null;
            Skill cardTarget = null;
            if (mode == ActionEnumerator.TargetModeSingleChar)
            {
                if (string.IsNullOrEmpty(targetId))
                    return TriggerOutcome.Reject(400, "MISSING_TARGET_ACTOR_ID", "This battle item requires targetActorId.", false, before);
                if (!registry.TryResolveActor(targetId, out actorTarget) || actorTarget.Dummy
                    || !ActionEnumerator.IsBattleItemActorCandidate(actorTarget, selected.targetTypeKey, selected.requiredTargetRole))
                    return TriggerOutcome.Reject(409, "INVALID_TARGET", "The battle item target is unavailable.", false, before);
            }
            else if (mode == ActionEnumerator.TargetModeSingleHandCard
                && (!targetCardId.HasValue || !registry.TryResolveSkill(targetCardId.Value, out cardTarget)
                    || !battle.AllyTeam.Skills.Contains(cardTarget)
                    || !IsVisibleBattleItemCardTarget(before.state, targetCardId.Value)
                    || !ActionEnumerator.IsBattleItemCardTarget(selected.key, cardTarget)))
            {
                return InvalidBattleItemCard(before, false);
            }
            if ((!string.IsNullOrEmpty(targetId) && mode != ActionEnumerator.TargetModeSingleChar)
                || (targetCardId.HasValue && mode != ActionEnumerator.TargetModeSingleHandCard))
                return TriggerOutcome.Reject(400, "UNEXPECTED_BATTLE_ITEM_TARGET", "The target field does not match the item's native target mode.", false, before);

            if (mode == ActionEnumerator.TargetModeAllHandCards)
            {
                cardTarget = battle.AllyTeam.Skills.Find(candidate =>
                    ActionEnumerator.IsBattleItemCardTarget(selected.key, candidate)
                    && IsVisibleBattleItemCardTarget(before.state, registry.GetOrAssignSkillId(candidate)));
                if (cardTarget == null)
                    return InvalidBattleItemCard(before, false);
            }

            // Reuse the native item-skill setup and confirmation handlers. Skill preparation
            // invokes native extensions, so any failure after it starts is indeterminate.
            actionGate.ResetStability();
            tracker.SetStage(ExecutionStage.SideEffectPossible);
            var skill = new Skill();
            skill.Init(item.SkillData, battle.AllyTeam.DummyChar, battle.AllyTeam);
            skill = skill.CloneSkill();
            if (item is Item_Potions && SaveManager.Difficalty == 2)
                skill.ExtendedAdd(new PotionDescEx());

            if (skill.TargetTypeKey != selected.targetTypeKey)
                return TriggerOutcome.Unknown(504, "BATTLE_ITEM_TARGET_CHANGED", "A skill extension changed the item's advertised targeting mode.", before);
            if (mode == ActionEnumerator.TargetModeNoTargetConfirm)
            {
                if (skill.TargetTypeKey == GameDataEditor.GDEItemKeys.s_targettype_self)
                {
                    actorTarget = skill.Master;
                }
                else
                {
                    actorTarget = FindBattleItemAnchor(battle.AllyTeam.Chars, skill)
                        ?? FindBattleItemAnchor(battle.EnemyList, skill);
                }
                if (actorTarget == null)
                    return TriggerOutcome.Unknown(504, "NO_VALID_TARGETS", "No selectable native confirmation target for this item.", before);
            }
            if (actorTarget != null && !ActionEnumerator.CanSelectTarget(actorTarget, skill))
                return TriggerOutcome.Unknown(504, "INVALID_TARGET", "The native item skill cannot select the target.", before);

            if ((mode == ActionEnumerator.TargetModeSingleHandCard || mode == ActionEnumerator.TargetModeAllHandCards)
                && (!ActionEnumerator.IsBattleItemCardTarget(selected.key, cardTarget)
                    || (mode == ActionEnumerator.TargetModeSingleHandCard && battle.SkillTargetReturn(skill, cardTarget))))
                return InvalidBattleItemCard(before, true);
            if (item is Item_Potions && !SaveManager.NowData.unlockList.FoundConsumable.Contains(item.itemkey))
                SaveManager.NowData.unlockList.FoundConsumable.Add(item.itemkey);
            battle.ActionAlly = null;
            BattleTerminalSettlement.BindSkill(skill);
            battle.UseingItem = item;
            battle.TargetSelect(skill);
            if (mode != ActionEnumerator.TargetModeNoTargetImmediate)
            {
                if (!battle.TargetSelecting || !ReferenceEquals(battle.SelectedSkill, skill)
                    || !ReferenceEquals(battle.UseingItem, item))
                {
                    if (ReferenceEquals(battle.UseingItem, item)) battle.TargetSelectCancel();
                    return TriggerOutcome.Unknown(504, "ITEM_TARGET_SELECT_DID_NOT_START",
                        "The item did not open its native target selection.", before);
                }
                if (actorTarget != null) actorTarget.Click();
                else cardTarget.MyButton.Click();
                if (battle.TargetSelecting && ReferenceEquals(battle.SelectedSkill, skill))
                {
                    battle.TargetSelectCancel();
                    return TriggerOutcome.Unknown(504, "ITEM_TARGET_CLICK_REJECTED",
                        "The native target did not accept the item action.", before);
                }
            }
            tracker.SetStage(ExecutionStage.Triggered);
            return TriggerOutcome.Success(before);
        }

        internal static TriggerOutcome InvalidBattleItemCard(DecisionSnapshotDto before, bool preparationStarted)
        {
            const string message = "The battle item cannot select the specified hand card.";
            return preparationStarted
                ? TriggerOutcome.Unknown(504, "INVALID_TARGET_CARD", message, before)
                : TriggerOutcome.Reject(409, "INVALID_TARGET_CARD", message, false, before);
        }

        private static BattleChar FindBattleItemAnchor<T>(System.Collections.Generic.IEnumerable<T> actors, Skill skill)
            where T : BattleChar
        {
            if (actors == null) return null;
            foreach (BattleChar candidate in actors)
            {
                if (candidate != null && !candidate.Dummy && ActionEnumerator.CanSelectTarget(candidate, skill)) return candidate;
            }
            return null;
        }

        internal static bool IsVisibleBattleItemCardTarget(GameStateSnapshot state, int instanceId)
        {
            return state != null && state.hand != null
                && state.hand.Exists(card => card != null && card.instanceId == instanceId && !card.masked);
        }

        private static BattleItemDto FindBattleItem(BattleItemInventoryDto inventory, string source, int index)
        {
            var items = inventory != null ? inventory.GetItems(source) : null;
            return items != null ? items.Find(item => item.itemIndex == index) : null;
        }

        internal static EffectObservation CheckBattleItemObserved(
            CommandPayload payload, GameStateSnapshot before, GameStateSnapshot after)
        {
            string source = payload != null && payload.itemSource != null ? payload.itemSource : "active";
            int index = payload != null && payload.itemIndex.HasValue ? payload.itemIndex.Value : 0;
            BattleItemInventoryDto previous = before != null ? before.battleItems : null;
            BattleItemInventoryDto current = after != null ? after.battleItems : null;
            BattleItemDto selected = FindBattleItem(previous, source, index);
            if (selected == null || current == null || current.GetItems(source) == null
                || string.IsNullOrEmpty(before.battleId) || before.battleId != after.battleId)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "BATTLE_ITEM_RECEIPT_UNAVAILABLE", ErrorCode = "EFFECT_INDETERMINATE" };
            }

            BattleItemDto remaining = current.GetItems(source).Find(item => item.instanceId == selected.instanceId);
            bool sameSlot = remaining != null && remaining.itemIndex == index && remaining.key == selected.key;
            bool chargeSpent = selected.charge.HasValue && selected.charge > 0
                && sameSlot && remaining.charge == selected.charge - 1
                && remaining.stackCount == selected.stackCount - (selected.consumedOnUse ? 1 : 0);
            bool countSpent = false;
            if (selected.consumedOnUse && previous.active != null && previous.inventory != null
                && current.active != null && current.inventory != null)
            {
                bool exactStack = sameSlot && remaining.stackCount == selected.stackCount - 1;
                bool removedLast = remaining == null && selected.stackCount == 1
                    && !current.active.Exists(item => item.instanceId == selected.instanceId)
                    && !current.inventory.Exists(item => item.instanceId == selected.instanceId)
                    && FindBattleItem(current, source, index) == null;
                countSpent = (exactStack || removedLast)
                    && CountBattleItemKey(previous, selected) - CountBattleItemKey(current, selected) == 1;
            }

            bool confirmed;
            switch (selected.kind)
            {
                case "potion":
                    confirmed = countSpent && previous.usedPotions.HasValue &&
                        current.usedPotions == previous.usedPotions + (selected.countsAsPotion ? 1 : 0);
                    break;
                case "active":
                    confirmed = selected.consumedOnUse ? countSpent && (chargeSpent || remaining == null) : chargeSpent;
                    break;
                default:
                    confirmed = selected.kind == "consumable" && countSpent;
                    break;
            }
            if (confirmed)
            {
                return new EffectObservation { Kind = EffectObservationKind.Confirmed,
                    EvidenceType = selected.kind == "consumable" ? "BATTLE_CONSUMABLE_USED" :
                        selected.kind == "potion" ? "BATTLE_POTION_USED" : "BATTLE_ACTIVE_ITEM_USED",
                    Summary = "battle_item_consumed source=" + source + " slot=" + index + " key=" + selected.key };
            }
            if (!sameSlot || remaining.charge != selected.charge || remaining.stackCount != selected.stackCount
                || (selected.kind == "potion" && previous.usedPotions != current.usedPotions))
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "BATTLE_ITEM_RECEIPT_CONFLICT", ErrorCode = "EFFECT_INDETERMINATE" };
            }
            return new EffectObservation { Kind = EffectObservationKind.NotObserved, Summary = "selected_battle_item_receipt_not_observed" };
        }

        private static int CountBattleItemKey(BattleItemInventoryDto inventory, BattleItemDto selected)
        {
            int total = 0;
            foreach (BattleItemDto item in inventory.active)
                if (item.key == selected.key && item.kind == selected.kind) total += item.stackCount;
            foreach (BattleItemDto item in inventory.inventory)
                if (item.key == selected.key && item.kind == selected.kind) total += item.stackCount;
            return total;
        }
    }
}
