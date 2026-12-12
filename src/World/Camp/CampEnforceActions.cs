using System;
using System.Collections.Generic;
using System.Linq;
using I2.Loc;

namespace ChronoArkGameBridge
{
    internal static class CampEnforceActions
    {
        internal static List<EnforceButton> Buttons(UI_Enforce ui)
        {
            var root = ui.ButtonAlign != null ? ui.ButtonAlign : ui.transform;
            return root.GetComponentsInChildren<EnforceButton>(false)
                .Where(button => button != null && button.isActiveAndEnabled && button.MainUI == ui).ToList();
        }

        internal static EnforceStateDto Read(UI_Enforce ui)
        {
            var result = new EnforceStateDto
            {
                title = ui.Title != null ? WorldStateReader.Clean(ui.Title.text) : null,
                weak = ui.Weak,
                restriction = WorldStateReader.Clean(ScriptLocalization.UI_Enforce.Warning)
            };
            foreach (var button in Buttons(ui))
                result.options.Add(Describe(button, result.options.Count));
            return result;
        }

        internal static EnforceOptionDto Describe(EnforceButton button, int index)
        {
            var data = button.MainExtended == null ? null : button.MainExtended.Data;
            var option = new EnforceOptionDto
            {
                index = index,
                button = button,
                title = VisibleText(button.Title),
                description = VisibleText(button.Main),
                conditional = VisibleText(button.Conditional),
                characterCondition = VisibleText(button.Face_Name),
                effectKey = data != null ? data.Key : null
            };
            // These icons encode inclusive limits in the shipped effects' eligibility rules.
            var effect = button.MainExtended;
            if (effect is SkillEn_MPMinus1) option.minCost = 3;
            if (effect is SkillEn_Draw) option.minCost = 2;
            if (effect is SkillEn_MPMinus1NextTurn) option.minCost = 1;
            if (effect is SkillEn_TauntTargetDamage || effect is SkillEn_MP1Twice || effect is SkillEn_Fatal)
                option.maxCost = 2;
            return option;
        }

        internal static EnforceButton TargetEffect(Skill skill)
        {
            if (skill == null || skill.MyButton == null || skill.MyButton.ClickDelegate == null) return null;
            EnforceButton result = null;
            foreach (Delegate callback in skill.MyButton.ClickDelegate.GetInvocationList())
            {
                var button = callback.Target as EnforceButton;
                if (button == null || callback.Method.DeclaringType != typeof(EnforceButton) ||
                    callback.Method.Name != "SkillEnforceButton") continue;
                if (result != null) return null;
                result = button;
            }
            return result;
        }

        internal static EnforceStateDto ReadTarget(SelectSkillList ui, List<Skill> skills)
        {
            var effect = skills.Count > 0 ? TargetEffect(skills[0]) : null;
            if (effect == null || skills.Any(skill => TargetEffect(skill) != effect)) return null;
            var option = Describe(effect, 0);
            // The original button can be covered by the selector. Its title is the visible effect name here.
            string title = VisibleText(ui.Text);
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(option.effectKey) ||
                title != WorldStateReader.Clean(effect.MainExtended.Data.Name)) return null;
            option.description = title;
            return new EnforceStateDto
            {
                title = title,
                weak = effect.Weak,
                restriction = WorldStateReader.Clean(ScriptLocalization.UI_Enforce.Warning),
                options = { option }
            };
        }

        internal static EnforceResultDto ReadResult(UI_EnforceComplete ui)
        {
            return new EnforceResultDto
            {
                skillName = VisibleText(ui.SkillName),
                effect = VisibleText(ui.EnforceText)
            };
        }

        internal static PartySkillEnhancementDto DescribeApplied(CharInfoSkillData data)
        {
            var effect = data.SKillExtended;
            var definition = effect == null ? null : effect.Data;
            if (definition == null || !definition.Drop) return null;
            return new PartySkillEnhancementDto
            {
                skillKey = data.SkillInfo.Key,
                name = WorldStateReader.Clean(data.SkillInfo.Name),
                effectKey = definition.Key,
                effect = WorldStateReader.Clean(definition.Name),
                baseCost = data.SkillInfo.UseAp,
                persistentCostDelta = effect is SkillEn_MPMinus1 ? (int?)-1 : null
            };
        }

        internal static CharInfoSkillData ResolveSavedTarget(List<CharInfoSkillData> skills,
            CharInfoSkillData runtimeEntry, out int index)
        {
            index = -1;
            if (skills == null || runtimeEntry == null) return null;
            // The native callback compares skill entries by Seed. Card clones can have different GDE keys.
            index = skills.FindIndex(entry => entry != null && entry == runtimeEntry);
            if (index < 0 || skills.FindLastIndex(entry => entry != null && entry == runtimeEntry) != index)
                return null;

            var selected = skills[index];
            return selected.SkillInfo != null && !string.IsNullOrEmpty(selected.SkillInfo.Key) &&
                selected.SKillExtended == null ? selected : null;
        }

        internal static EnforceTargetDto DescribeTarget(Skill skill)
        {
            var owner = skill.Master != null ? skill.Master.Info : null;
            var run = PlayData.TSavedata;
            if (!HasPartyOwner(run, owner)) return null;

            int index;
            var entry = ResolveSavedTarget(owner.SkillDatas, skill.CharinfoSkilldata, out index);
            return entry == null ? null : new EnforceTargetDto
            {
                ownerKey = owner.KeyData,
                skillKey = entry.SkillInfo.Key,
                skillIndex = index
            };
        }

        private static bool HasPartyOwner(TempSaveData run, Character owner)
        {
            return owner != null && run != null && run.Party != null &&
                run.Party.Count(member => ReferenceEquals(member, owner)) == 1;
        }

        internal sealed class Application
        {
            private readonly TempSaveData run;
            private readonly Character owner;
            private readonly CharInfoSkillData entry;
            private readonly Skill_Extended effect;
            private readonly string skillKey;
            private readonly string effectKey;

            private Application(TempSaveData run, Character owner, CharInfoSkillData entry, Skill_Extended effect)
            {
                this.run = run;
                this.owner = owner;
                this.entry = entry;
                this.effect = effect;
                skillKey = entry.SkillInfo.Key;
                effectKey = effect.Data.Key;
            }

            internal static Application Capture(Skill skill, EnforceButton button)
            {
                var run = PlayData.TSavedata;
                var owner = skill != null && skill.Master != null ? skill.Master.Info : null;
                var effect = button != null ? button.MainExtended : null;
                if (!HasPartyOwner(run, owner) || skill.MySkill == null || effect == null ||
                    effect.Data == null || string.IsNullOrEmpty(effect.Data.Key)) return null;

                int index;
                var entry = ResolveSavedTarget(owner.SkillDatas, skill.CharinfoSkilldata, out index);
                return entry != null ? new Application(run, owner, entry, effect) : null;
            }

            internal bool Applied()
            {
                return ReferenceEquals(PlayData.TSavedata, run) && HasPartyOwner(run, owner) && owner.SkillDatas != null &&
                    owner.SkillDatas.Count(data => ReferenceEquals(data, entry)) == 1 && entry.SkillInfo != null &&
                    entry.SkillInfo.Key == skillKey && ReferenceEquals(entry.SKillExtended, effect) &&
                    effect.Data != null && effect.Data.Key == effectKey;
            }

            internal string Detail { get { return owner.KeyData + "/" + skillKey + "/" + effectKey; } }
        }

        private static string VisibleText(TMPro.TMP_Text text)
        {
            return text != null && text.isActiveAndEnabled ? WorldStateReader.Clean(text.text) : null;
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        private static ModalOptionDto RequestedWorldSkill(ModalSelectionDto modal, CommandPayload payload)
        {
            return !string.IsNullOrEmpty(payload.modalOptionId)
                ? modal.options.Find(o => o.optionId == payload.modalOptionId)
                : modal.options.Find(o => o.optionIndex == (payload.optionIndex ?? payload.modalOptionIndex));
        }

        private static WorldTriggerResult VerifyEnforcement(WorldSnapshotDto before, CampEnforceActions.Application applied)
        {
            return VerifyTransition(before, applied.Detail, "SKILL_ENFORCEMENT_APPLIED", "SKILL_ENFORCEMENT_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT",
                latest => latest.sessionId == before.sessionId && applied.Applied(),
                new List<string> { "saved_skill_effect:" + applied.Detail });
        }

        private WorldTriggerResult ExecWorldSelectEnforce(WorldSnapshotDto before, CommandPayload payload)
        {
            var ui = WorldStateReader.FindActive<UI_Enforce>();
            if (ui == null || before.enforce == null || before.sceneMode != "enforce")
                return WorldTriggerResult.Reject(409, "ENFORCE_NOT_ACTIVE", "The enhancement effect page is not active.", before);
            if (!payload.optionIndex.HasValue)
                return WorldTriggerResult.Reject(400, "MISSING_OPTION_INDEX", "payload.optionIndex is required.", before);

            var buttons = CampEnforceActions.Buttons(ui);
            int index = payload.optionIndex.Value;
            if (index < 0 || index >= buttons.Count || index >= before.enforce.options.Count)
                return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX", "Enhancement effect index out of range.", before);

            var button = buttons[index];
            var shown = before.enforce.options[index];
            var current = CampEnforceActions.Describe(button, index);
            if (shown.button != button || string.IsNullOrEmpty(shown.effectKey) || current.effectKey != shown.effectKey ||
                string.IsNullOrEmpty(shown.description) || current.description != shown.description)
                return WorldTriggerResult.Reject(409, "ENFORCE_EFFECT_CHANGED", "Refresh the enhancement effect page.", before);

            if (button.IsSkillFirst != null)
            {
                var applied = CampEnforceActions.Application.Capture(button.IsSkillFirst, button);
                if (applied == null)
                    return WorldTriggerResult.Reject(409, "ENFORCEMENT_TARGET_UNAVAILABLE",
                        "Cannot bind the effect to the intended party skill.", before);
                button.Select();
                return VerifyEnforcement(before, applied);
            }

            button.Select();
            return VerifyTransition(before, shown.effectKey, "SKILL_ENFORCEMENT_TARGETS_OPENED",
                "SKILL_ENFORCEMENT_TARGETS_UNVERIFIED", "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                {
                    var targets = latest.selectSkill;
                    return latest.sessionId == before.sessionId && latest.sceneMode == "select_skill" &&
                        targets != null && targets.optionsComplete && targets.enforcement != null &&
                        targets.enforcement.options[0].button == button && targets.enforcement.options[0].effectKey == shown.effectKey;
                });
        }
    }
}
