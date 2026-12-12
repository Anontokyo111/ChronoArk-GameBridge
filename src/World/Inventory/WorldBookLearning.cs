using System;
using System.Collections.Generic;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        internal static WorldTriggerResult VerifyBookChoice(WorldSnapshotDto before, ModalOptionDto option,
            List<string> baseline, Func<bool> sameRecipient)
        {
            string owner = option.bookLearnerKey;
            string key = option.WorldSkillDefinitionKey;
            return WorldTriggerResult.PendingEvaluation(before, "learn " + key + " on " + owner,
                (latest, finalPoll) =>
                {
                    bool closed = latest != null && (latest.selectSkill == null ||
                        latest.selectSkill.modalSessionId != before.selectSkill.modalSessionId);
                    if (closed && before.sessionId == latest.sessionId &&
                        WorldStateReader.IsValidStateHash(latest.stateHash) && sameRecipient() &&
                        WorldBookLearning.HasLearned(baseline, WorldBookLearning.Skills(latest, owner, definitionKeys: true), key))
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "BOOK_SKILL_LEARNED",
                            "Selected book skill learned by " + owner, owner + " gained " + key, null, "BOOK_SKILL_LEARNED");
                    return finalPoll ? CustomSettleDecision.Unknown(409, "BOOK_LEARNING_UNVERIFIED",
                        "Cannot confirm selected skill on the intended recipient.", "BOOK_CHOICE_SUBMITTED")
                        : CustomSettleDecision.Continue();
                });
        }
    }

    internal static class WorldBookLearning
    {
        // The skill choice UI is shared with upgrades, events and Lucy Draw.
        // Bind book receipts only to the game's own skill-book selection callbacks.
        internal static string Recipient(Skill skill)
        {
            if (skill == null || skill.MyButton == null || skill.MyButton.ClickDelegate == null) return null;
            foreach (Delegate callback in skill.MyButton.ClickDelegate.GetInvocationList())
            {
                Type type = callback.Method.DeclaringType;
                string method = callback.Method.Name;
                if ((type == typeof(Item_Skill) && method == "LucySkillAdd") ||
                    (method == "SkillAdd" && (type == typeof(UseItem.SkillBookLucy) ||
                    type == typeof(UseItem.SkillBookLucy_Rare)))) return "Lucy";
                if (method == "SkillAdd" && (type == typeof(Item_Skill) ||
                    type == typeof(UseItem.SkillBookCharacter) || type == typeof(UseItem.SkillBookCharacter_Rare) ||
                    type == typeof(UseItem.SkillBookInfinity) || type == typeof(UseItem.SkillBookSuport)))
                    return skill.Master != null && skill.Master.Info != null ? skill.Master.Info.KeyData : null;
            }
            return null;
        }

        internal static Item_Skill RefundableBook(SelectSkillList selector)
        {
            var choices = WorldStateReader.ReadWorldSkillOptions(selector);
            if (choices == null) return null;
            foreach (var skill in choices)
            {
                if (skill == null || skill.MyButton == null || skill.MyButton.ClickDelegate == null) continue;
                foreach (Delegate callback in skill.MyButton.ClickDelegate.GetInvocationList())
                {
                    var book = callback.Target as Item_Skill;
                    if (book != null) return book;
                }
            }
            return null;
        }

        internal static bool Returned(Item_Skill book)
        {
            var inventory = PartyInventory.InvenM;
            if (inventory != null && inventory.InventoryItems.Exists(i => ReferenceEquals(i, book))) return true;
            var reward = WorldStateReader.FindActive<RewardInven>();
            return reward != null && reward.MyInven != null &&
                reward.MyInven.InventoryItems.Exists(i => ReferenceEquals(i, book));
        }

        internal static bool SameLearner(ModalOptionDto option)
        {
            if (option.bookLearnerKey == "Lucy") return true;
            var run = PlayData.TSavedata;
            return run != null && run.Party != null && run.Party.Exists(ch =>
                ReferenceEquals(ch, option.worldLearner) && ch.KeyData == option.bookLearnerKey);
        }

        internal static List<string> Skills(WorldSnapshotDto state, string owner, bool definitionKeys = false)
        {
            if (state == null || string.IsNullOrEmpty(owner)) return null;
            if (owner == "Lucy") return state.lucySkills;
            var matches = state.party.FindAll(p => p.key == owner);
            if (matches.Count != 1) return null;
            // Character books use UseSoulStone; Character.SavePassing_Save persists the definition key.
            return definitionKeys ? matches[0].skillDefinitionKeys : matches[0].skillKeys;
        }

        internal static bool HasLearned(List<string> before, List<string> after, string key)
        {
            // Learning may also remove a basic skill according to the player's settings.
            return before != null && after != null && !string.IsNullOrEmpty(key) &&
                after.FindAll(k => k == key).Count == before.FindAll(k => k == key).Count + 1;
        }
    }
}
