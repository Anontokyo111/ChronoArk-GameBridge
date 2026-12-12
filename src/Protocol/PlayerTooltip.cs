using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal static class PlayerTooltip
    {
        internal static object Inspect(NameValueCollection q, WorldSnapshotDto world,
            Func<DecisionSnapshotDto> readBattle, BattleEntityRegistry registry, BattleEntityRegistry worldOptions = null,
            Func<WorldSnapshotDto> rereadWorld = null, bool actionInFlight = false)
        {
            if (q == null || world == null || string.IsNullOrWhiteSpace(world.sessionId) ||
                q["sessionId"] != world.sessionId || !WorldStateReader.IsValidStateHash(q["stateHash"]))
                return Unavailable();
            bool battle = world.sceneMode == "battle";
            DecisionSnapshotDto decision = battle ? readBattle() : null;
            if (battle && (decision == null || decision.state == null || decision.state.sessionId != world.sessionId ||
                string.IsNullOrWhiteSpace(decision.state.battleId))) return Unavailable();
            if (q["stateHash"] != (battle ? decision.state.stateHash : world.stateHash)) return Unavailable();

            string scope = q["scope"];
            bool preview = q["view"] == "native";
            if (preview && (actionInFlight || (battle ? scope != "buff" && scope != "option" && scope != "hand" && scope != "fixed" :
                rereadWorld == null || (scope != "option" && scope != "character_skill"))))
                return Unavailable();
            if (scope == "character_skill")
            {
                CharStatSkillCardDto card = CharacterSheetTarget(q, world);
                if (card == null || card.skill == null) return Unavailable();
                SkillButton button = VisibleSkillButton(card.skill);
                if (button == null) return Unavailable();
                if (!preview) return SkillText(card.skill, card.name);
                if (BattleSystem.instance != null) return Unavailable();
                return PreviewSkill(card.skill, card.name, button, world, rereadWorld);
            }
            Skill skill;
            if (scope == "option")
            {
                if (!battle && world.sceneMode != "select_skill") return Unavailable();
                var option = battle ? BattleOption(q, decision) : Option(q, world.selectSkill, null);
                if (option == null) return Unavailable();
                // A chained selector can outlive the static ButtonList. Resolve from the
                // same native rows as enumeration and submission, including the second page.
                var list = WorldStateReader.ReadWorldSkillOptions(WorldStateReader.FindActiveSelectSkillList());
                if (list == null || option.optionIndex < 0 || option.optionIndex >= list.Count)
                    return Unavailable();
                skill = list[option.optionIndex];
                var optionsRegistry = battle ? registry : worldOptions;
                if (skill == null || skill.MySkill == null || skill.MySkill.Key != option.key ||
                    optionsRegistry == null || !optionsRegistry.MatchesOption(skill, option.optionId)) return Unavailable();
                if (!preview) return SkillText(skill, option.name);
                if (battle) return PreviewBattleOption(q, skill, option, readBattle, registry);
                return PreviewWorldOption(skill, option, world, rereadWorld);
            }

            if (!battle || decision.actionReadiness == null || !decision.actionReadiness.ready ||
                q["battleId"] != decision.state.battleId) return Unavailable();
            if (scope == "fixed") return InspectFixed(q, decision, readBattle, registry, preview);
            if (scope == "hand")
            {
                int id;
                if (!int.TryParse(q["cardInstanceId"], out id)) return Unavailable();
                var card = decision.state.hand.Find(c => !c.masked && c.instanceId == id);
                if (card == null || registry == null || !registry.TryResolveSkill(id, out skill)) return Unavailable();
                if (preview) return PreviewHand(q, card, skill, decision, readBattle, registry);
                return SkillText(skill, card.name, card);
            }
            if (scope != "buff") return Unavailable();
            int index;
            BattleChar actor;
            var info = decision.state.allies.Concat(decision.state.enemies).FirstOrDefault(a => a.id == q["actorId"]);
            if (info == null || !int.TryParse(q["buffIndex"], out index) || index < 0 ||
                index >= info.buffs.Count || info.buffs[index].name != q["name"] ||
                !registry.TryResolveActor(info.id, out actor)) return Unavailable();
            var buff = actor.Buffs.Where(GameStateReader.StatusVisible).ElementAtOrDefault(index);
            if (buff == null || buff.BuffData.Name != info.buffs[index].name ||
                buff.StackNum != info.buffs[index].stacks) return Unavailable();
            if (preview)
                return PreviewBuff(buff, info.id, info.buffs[index].name, decision.state, readBattle);
            return BuffText(buff, info.id, info.buffs[index].name);
        }

        internal static CharStatSkillCardDto CharacterSheetTarget(NameValueCollection q, WorldSnapshotDto world)
        {
            int owner, slot;
            var sheet = world.charStat;
            if (world.sceneMode != "char_stat" || sheet == null || q["battleId"] != null ||
                !int.TryParse(q["charIndex"], out owner) || owner < 0 || owner != sheet.selectedCharIndex ||
                !int.TryParse(q["slotIndex"], out slot) || slot < -1)
                return null;
            return slot == -1 ? sheet.fixedAbilityCard : sheet.skillCards.Find(card => card.slotIndex == slot);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static object PreviewWorldOption(Skill skill, ModalOptionDto option, WorldSnapshotDto world,
            Func<WorldSnapshotDto> rereadWorld)
        {
            var ui = WorldStateReader.FindActiveSelectSkillList();
            var button = VisibleSkillButton(skill);
            if (ui == null || ui.Hide || ui.Align == null || button == null ||
                !button.transform.IsChildOf(ui.Align.transform) || skill.Master == null ||
                !ReferenceEquals(option.worldSkill, skill) || WorldBookLearning.Recipient(skill) != option.bookLearnerKey ||
                BattleSystem.instance != null) return Unavailable();

            // Recruitment and level-up choices have a real owner but no book callback.
            // Do not infer a book recipient or change the learning verifier.
            if (option.bookLearnerKey == null && (option.worldLearner == null ||
                !ReferenceEquals(option.worldLearner, skill.Master.Info) || button.CharData != skill.Master ||
                button.ClickDelegate == null)) return Unavailable();
            return PreviewSkill(skill, option.name, button, world, rereadWorld, option);
        }

        private static object PreviewSkill(Skill skill, string name, SkillButton button, WorldSnapshotDto world,
            Func<WorldSnapshotDto> rereadWorld, ModalOptionDto option = null)
        {
            // Explicit previews use the native hover. Passive inspection only reads an existing panel.
            if (!SkillPreviewSafety.SafeToRender(skill)) return UnsafePreview();
            button.OnPointerEnter();
            var updated = rereadWorld();
            if (updated == null || updated.stateHash != world.stateHash || updated.sessionId != world.sessionId ||
                (option != null && !SameWorldOption(world.selectSkill, updated.selectSkill, option)))
                return new ErrorResponseDto
                {
                    errorCode = "TOOLTIP_STATE_CHANGED",
                    message = "The world observation changed during preview. Refresh before choosing."
                };
            var native = MatchingSkillPanel(skill);
            return native != null ? ReadPanel(name, native) : Unavailable();
        }

        internal static bool SameWorldOption(ModalSelectionDto before, ModalSelectionDto after, ModalOptionDto option)
        {
            if (before == null || after == null || option == null || option.worldSkill == null ||
                !after.optionsComplete || after.options == null ||
                before.modalSessionId != after.modalSessionId || before.modalRevision != after.modalRevision) return false;
            var current = after.options.Find(o => o.optionId == option.optionId);
            return current != null && current.optionIndex == option.optionIndex && current.key == option.key &&
                current.bookLearnerKey == option.bookLearnerKey && current.owner == option.owner &&
                ReferenceEquals(current.worldLearner, option.worldLearner) && ReferenceEquals(current.worldSkill, option.worldSkill);
        }

        private static object BuffText(Buff buff, string actorId, string name, bool requireNative = false)
        {
            // The game keeps the originating icon in TooltipParant after reparenting the panel to its canvas.
            var panel = ToolTipWindow.ToolTip;
            var owner = ToolTipWindow.TooltipParant;
            var icon = owner != null ? owner.GetComponent<BuffObject>() : null;
            var tip = panel != null ? panel.GetComponent<BuffTooltip>() : null;
            bool open = icon != null && icon.isActiveAndEnabled && ReferenceEquals(icon.MyBuff, buff) &&
                tip != null && tip.isActiveAndEnabled &&
                tip.Desc != null && tip.Desc.isActiveAndEnabled;
            if (requireNative && !open) return Unavailable();
            int? durationTurns = null;
            bool? infiniteDuration = null;
            if (open && tip.Time != null && tip.Time.activeInHierarchy)
            {
                if (tip.InfiniteObj != null && tip.InfiniteObj.activeInHierarchy)
                {
                    infiniteDuration = true;
                }
                else
                {
                    int turns;
                    string rendered = tip.TimeNum != null && tip.TimeNum.isActiveAndEnabled ? tip.TimeNum.text :
                        tip.TimeNum2 != null && tip.TimeNum2.isActiveAndEnabled ? tip.TimeNum2.text : null;
                    if (int.TryParse(rendered, out turns) && turns >= 0) durationTurns = turns;
                }
            }
            var visible = GameStateReader.ReadVisibleStatus(buff);
            if (visible == null) return Unavailable();
            string text = Plain(open ? tip.Desc.text : buff.BuffData.Description);
            if (!open) text = PassiveBody(text);
            return new { scope = "buff", name, actorId, stacks = visible.stacks, category = visible.category,
                source = open ? "native_buff_body" : "base_description",
                text, durationTurns, infiniteDuration, partial = HasTemplate(text), nativeViewHint = open ? null : NativeBuffHint(text) };
        }

        // Some GDE descriptions have no body until the icon is inspected.
        // Keep the fallback verbatim and never render a passive request.
        internal static string NativeBuffHint(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "EMPTY_BASE_DESCRIPTION_TRY_VIEW_NATIVE";
            return HasTemplate(text)
                ? "TEMPLATE_DESCRIPTION_TRY_VIEW_NATIVE" : null;
        }

        internal static bool HasTemplate(string text)
        {
            return text != null && Regex.IsMatch(text, @"(?<![A-Za-z0-9_])&[A-Za-z][A-Za-z0-9_]*(?![A-Za-z0-9_;=])");
        }

        private static object PreviewBuff(Buff buff, string actorId, string name, GameStateSnapshot before,
            Func<DecisionSnapshotDto> readBattle)
        {
            // A caution tooltip consumes the game's one-time caution flag during rendering.
            if (buff.CautionView) return BuffPreviewUnavailable("Native preview could consume a one-time notice.");
            // Buff.Set owns the status icon. SkillButton.Update can copy the same
            // MyBuff onto several cards. Prefer the original only if it passes the
            // same visibility and instance checks as every other candidate.
            var matched = SelectBuffIcon(buff.BuffIconScript, UnityEngine.Object.FindObjectsOfType<BuffObject>()
                .Where(icon => icon != null && icon.isActiveAndEnabled && !icon.fieldobject && icon.SkillEx == null &&
                    ReferenceEquals(icon.MyBuff, buff) && icon.Icon != null && icon.Icon.isActiveAndEnabled &&
                    icon.Icon.raycastTarget && icon.Icon.color.a > 0f && !icon.Icon.canvasRenderer.cull &&
                    icon.Icon.canvasRenderer.GetInheritedAlpha() > 0f));
            if (matched == null) return BuffPreviewUnavailable("No unambiguous visible icon matches the status.");

            matched.OnPointerEnter();
            var latest = readBattle();
            if (latest == null || latest.state == null || latest.state.sessionId != before.sessionId ||
                latest.state.battleId != before.battleId || latest.state.stateHash != before.stateHash)
                return new ErrorResponseDto
                {
                    errorCode = "TOOLTIP_STATE_CHANGED",
                    message = "The battle observation changed during preview. Refresh before choosing."
                };
            if (matched == null || !ReferenceEquals(matched.MyBuff, buff) || ToolTipWindow.TooltipParant != matched.gameObject)
                return BuffPreviewUnavailable("The native panel did not bind to the requested icon.");
            return BuffText(buff, actorId, name, requireNative: true);
        }

        internal static T SelectBuffIcon<T>(T original, IEnumerable<T> visibleMatches) where T : class
        {
            T only = null;
            int count = 0;
            foreach (var icon in visibleMatches)
            {
                if (ReferenceEquals(icon, original)) return icon;
                only = icon;
                count++;
            }
            return count == 1 ? only : null;
        }

        private static ErrorResponseDto BuffPreviewUnavailable(string reason)
        {
            return new ErrorResponseDto { errorCode = "TOOLTIP_UNAVAILABLE",
                message = reason + " Refresh the observation and omit view=native to read the matching or base description." };
        }

        private static ModalOptionDto Option(NameValueCollection q, ModalSelectionDto modal, string battleId)
        {
            int revision;
            if (q["battleId"] != battleId || modal == null || !modal.optionsComplete ||
                string.IsNullOrEmpty(modal.modalSessionId) || modal.modalSessionId != q["modalSessionId"] ||
                !int.TryParse(q["modalRevision"], out revision) || revision != modal.modalRevision ||
                string.IsNullOrEmpty(q["optionId"]) || modal.options == null) return null;
            return modal.options.Find(o => o != null && o.optionId == q["optionId"]);
        }

        internal static ModalOptionDto BattleOption(NameValueCollection q, DecisionSnapshotDto decision)
        {
            if (decision == null || decision.state == null || decision.state.sessionId != q["sessionId"] ||
                decision.state.stateHash != q["stateHash"] || string.IsNullOrEmpty(decision.state.battleId) ||
                decision.modalSelection == null || decision.modalSelection.modalType != "SelectSkillList" ||
                decision.actionReadiness == null || decision.actionReadiness.reason != "MODAL_SKILL_SELECT_OPEN" ||
                decision.actionReadiness.targetSelecting) return null;
            return Option(q, decision.modalSelection, decision.state.battleId);
        }

        private static object PreviewBattleOption(NameValueCollection q, Skill skill, ModalOptionDto option,
            Func<DecisionSnapshotDto> readBattle, BattleEntityRegistry registry)
        {
            if (skill.MySkill.KeyID == GameDataEditor.GDEItemKeys.Skill_S_ProgramMaster_1_Select)
            {
                var selector = WorldStateReader.FindActiveSelectSkillList();
                var button = VisibleSkillButton(skill);
                var ext = skill.AllExtendeds != null && skill.AllExtendeds.Count == 1
                    ? skill.AllExtendeds[0] as S_ProgramMaster_1_Select : null;
                if (ext == null || !FreezeRow(selector, button, skill, option)) return Unavailable();
                var caster = ext.MasterChar;
                var ally = skill.Master;
                return RenderBoundSkill(skill, option.name, button.TooltipTr, ally, 1, () =>
                {
                    var current = BattleOption(q, readBattle());
                    return current != null && current.optionIndex == option.optionIndex && current.key == option.key &&
                        current.owner == option.owner && current.name == option.name &&
                        registry.MatchesOption(skill, current.optionId) && ReferenceEquals(skill.Master, ally) &&
                        FreezeRow(selector, button, skill, current) && SkillPreviewSafety.SafeFreezeOption(skill, button, caster);
                }, freezeOption: button, caster: caster);
            }
            return RenderBattleSkill(skill, option.name, () =>
            {
                var current = BattleOption(q, readBattle());
                return current != null && current.optionIndex == option.optionIndex && current.key == option.key &&
                    registry.MatchesOption(skill, current.optionId);
            });
        }

        private static bool FreezeRow(SelectSkillList selector, SkillButton button, Skill skill, ModalOptionDto option)
        {
            if (selector == null || selector.Align == null || !selector.isActiveAndEnabled ||
                !ReferenceEquals(selector, WorldStateReader.FindActiveSelectSkillList()) ||
                (UIManager.NowActiveUI != null && UIManager.NowActiveUI != selector) ||
                !option.interactable || button == null || !ReferenceEquals(button, VisibleSkillButton(skill)) ||
                button.IsNowCasting || !button.transform.IsChildOf(selector.Align.transform) ||
                !EndgameTrueEndingActions.VisibleUi(button.Name) || button.Name.canvasRenderer.GetInheritedAlpha() <= 0f ||
                skill.Master == null || skill.Master.Info == null || skill.Master.Info.Name != option.owner) return false;
            var rows = WorldStateReader.ReadWorldSkillOptions(selector);
            return rows != null && option.optionIndex >= 0 && option.optionIndex < rows.Count &&
                ReferenceEquals(rows[option.optionIndex], skill);
        }

        private static object PreviewHand(NameValueCollection q, HandCardDto card, Skill skill,
            DecisionSnapshotDto decision, Func<DecisionSnapshotDto> readBattle, BattleEntityRegistry registry)
        {
            if (!HandBinding(q, decision, card) || !HandPresentation.VisibleHandRow(card, skill)) return Unavailable();
            return RenderBattleSkill(skill, card.name, () =>
            {
                Skill after;
                return HandBinding(q, readBattle(), card) && registry.TryResolveSkill(card.instanceId, out after) &&
                    ReferenceEquals(after, skill) && HandPresentation.VisibleHandRow(card, skill);
            }, card);
        }

        internal static bool HandBinding(NameValueCollection q, DecisionSnapshotDto decision, HandCardDto card)
        {
            int id;
            if (decision == null || decision.state == null || decision.actionReadiness == null ||
                !decision.actionReadiness.ready || decision.actionReadiness.targetSelecting ||
                decision.modalSelection != null || card == null || card.masked ||
                !int.TryParse(q["cardInstanceId"], out id) || id <= 0 || card.instanceId != id) return false;
            var state = decision.state;
            if (state.sessionId != q["sessionId"] || state.battleId != q["battleId"] || state.stateHash != q["stateHash"] ||
                state.hand == null || card.handIndex < 0 || card.handIndex >= state.hand.Count) return false;
            var current = state.hand[card.handIndex];
            return current != null && !current.masked && current.handIndex == card.handIndex &&
                current.instanceId == id && current.key == card.key && current.name == card.name;
        }

        internal static FixedAbilityDto FixedBinding(NameValueCollection q, DecisionSnapshotDto decision)
        {
            if (decision == null || decision.state == null || decision.actionReadiness == null ||
                !decision.actionReadiness.ready || decision.actionReadiness.targetSelecting ||
                decision.modalSelection != null || string.IsNullOrEmpty(q["actorId"]) ||
                string.IsNullOrEmpty(q["skillKey"]) || string.IsNullOrEmpty(q["name"])) return null;
            var state = decision.state;
            if (state.sessionId != q["sessionId"] || state.battleId != q["battleId"] ||
                state.stateHash != q["stateHash"] || state.allies == null) return null;
            var rows = state.allies.Where(a => a != null && a.id == q["actorId"]).Take(2).ToArray();
            var fixedSkill = rows.Length == 1 ? rows[0].fixedAbility : null;
            return fixedSkill != null && fixedSkill.skillKey == q["skillKey"] && fixedSkill.name == q["name"]
                ? fixedSkill : null;
        }

        private static object InspectFixed(NameValueCollection q, DecisionSnapshotDto decision,
            Func<DecisionSnapshotDto> readBattle, BattleEntityRegistry registry, bool preview)
        {
            var row = FixedBinding(q, decision);
            BattleChar actor;
            if (row == null || registry == null || !registry.TryResolveActor(q["actorId"], out actor)) return Unavailable();
            var ally = actor as BattleAlly;
            var button = ally != null ? ally.MyBasicSkill : null;
            if (button == null || !EndgameTrueEndingActions.VisibleUi(button)) return Unavailable();
            var skill = button.buttonData;
            var anchor = button.tooltiptrnas;
            if (anchor == null || skill == null || skill.MySkill == null || skill.MySkill.Key != row.skillKey ||
                !ReferenceEquals(skill.Master, ally)) return Unavailable();
            if (!preview)
            {
                var tip = MatchingSkillPanel(skill);
                if (tip != null && ToolTipWindow.TooltipParant == anchor.gameObject) return ReadPanel(row.name, tip);
                return PassiveSkill(skill, row.name, null);
            }
            // BasicSkill.PointerEnter also updates the targeting animation. Only
            // request its tooltip, with the fixed button's own anchor and mode.
            return RenderBoundSkill(skill, row.name, anchor, ally, 0, () =>
            {
                BattleChar current;
                return FixedBinding(q, readBattle()) != null && registry.TryResolveActor(q["actorId"], out current) &&
                    ReferenceEquals(current, ally) && ally != null && ally.MyBasicSkill == button &&
                    EndgameTrueEndingActions.VisibleUi(button) && button.tooltiptrnas == anchor &&
                    ReferenceEquals(button.buttonData, skill) && ReferenceEquals(skill.Master, ally);
            });
        }

        private static ErrorResponseDto UnsafePreview()
        {
            return new ErrorResponseDto { errorCode = "TOOLTIP_UNAVAILABLE",
                message = "Native rendering could modify this skill. Omit view=native for passive inspection." };
        }

        private static object RenderBattleSkill(Skill skill, string name, Func<bool> stillBound, HandCardDto hand = null)
        {
            var button = VisibleSkillButton(skill);
            if (button == null || skill.Master == null || button.CharData == null ||
                BattleSystem.instance == null || BattleSystem.instance.TargetSelecting) return Unavailable();
            if (button.IsNowCasting) return UnsafePreview();
            // Reproduce only the tooltip call of SkillButton.OnPointerEnter. The remainder
            // changes targeting, character selection animation and the AP indicator.
            var anchor = skill.Master.BattleInfo == null ? button.transform : button.TooltipTr;
            return RenderBoundSkill(skill, name, anchor, button.CharData, 1, stillBound, hand);
        }

        private static object RenderBoundSkill(Skill skill, string name, Transform anchor, BattleChar actor,
            int mode, Func<bool> stillBound, HandCardDto hand = null, SkillButton freezeOption = null,
            BattleChar caster = null)
        {
            if (anchor == null || BattleSystem.instance == null || BattleSystem.instance.TargetSelecting)
                return Unavailable();
            if (ReferenceEquals(freezeOption, null) ? !SkillPreviewSafety.SafeToRender(skill) :
                !SkillPreviewSafety.SafeFreezeOption(skill, freezeOption, caster)) return UnsafePreview();
            ToolTipWindow.SkillToolTip(anchor, skill, actor, 0, mode, true, false, false);
            if (!stillBound())
                return new ErrorResponseDto { errorCode = "TOOLTIP_STATE_CHANGED",
                    message = "The battle selection changed during preview. Refresh before choosing." };
            var tip = MatchingSkillPanel(skill);
            return tip != null && anchor != null && ToolTipWindow.TooltipParant == anchor.gameObject ? ReadPanel(name, tip, hand) : Unavailable();
        }

        internal static SkillButton VisibleSkillButton(Skill skill)
        {
            SkillButton button = skill.MyButton;
            if (button == null || !button.isActiveAndEnabled || !ReferenceEquals(button.Myskill, skill) ||
                button.Name == null || !button.Name.isActiveAndEnabled) return null;
            string visibleName = Plain(button.Name.text);
            string definitionName = Plain(skill.MySkill.Name);
            if (string.IsNullOrEmpty(definitionName) || string.IsNullOrEmpty(visibleName) ||
                (visibleName != definitionName && visibleName != definitionName + "+")) return null;
            return button;
        }

        private static SkillToolTip MatchingSkillPanel(Skill skill)
        {
            var panel = ToolTipWindow.ToolTip;
            var tip = panel != null ? panel.GetComponent<SkillToolTip>() : null;
            return tip != null && tip.isActiveAndEnabled && ReferenceEquals(tip.Values.SkillData, skill) ? tip : null;
        }

        private static object SkillText(Skill skill, string name, HandCardDto hand = null)
        {
            if (VisibleSkillButton(skill) == null) return Unavailable();
            var tip = MatchingSkillPanel(skill);
            if (tip != null) return ReadPanel(name, tip, hand);

            // Rendering invokes live AP and extension callbacks even on skills without BuffTags.
            return PassiveSkill(skill, name, hand);
        }

        // SkillToolTip.Input renders target and self statuses outside the main Desc.
        // Read their localized definitions without running Buff.Init, BuffDes or extension callbacks.
        private static readonly System.Reflection.FieldInfo ExtensionBody = typeof(Skill_Extended).GetField(
            "_Des", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        // Input (IL_147e..14ef) appends inline extensions only. The base
        // ExtendedDes returns _Des directly. For simple substitutions preserve
        // the template, never invoke a virtual getter or calculate a stat.
        internal static string InlineBody(Skill_Extended ext)
        {
            if (ext == null || ExtensionBody == null ||
                (ext.Data != null && !string.IsNullOrEmpty(ext.Data.IsIcon_Path))) return null;
            var method = ext.GetType().GetMethod("ExtendedDes", Type.EmptyTypes);
            if (method == null) return null;
            var type = ext.GetType();
            if (method.DeclaringType != typeof(Skill_Extended) &&
                (type.Assembly != typeof(Skill_Extended).Assembly ||
                 !LocalBuffInitializers.HasStatTemplate(type.Module.ModuleVersionId, type.FullName))) return null;
            return PassiveBody(Plain(ExtensionBody.GetValue(ext) as string));
        }

        // Difficulty-dependent clauses are resolved by the native panel only.
        internal static string PassiveBody(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains("<Hard>")) return text;
            return Regex.Replace(text, @"<Hard>.*?(?:</Hard>|\z)", "", RegexOptions.Singleline).Trim();
        }

        private static object PassiveSkill(Skill skill, string name, HandCardDto hand)
        {
            var text = Plain(skill.MySkill.Description);
            text = PassiveBody(text);
            var lines = new List<string>();
            if (skill.AllExtendeds != null)
                foreach (var ext in skill.AllExtendeds)
                {
                    string body = InlineBody(ext);
                    if (!string.IsNullOrWhiteSpace(body) && body != text && !lines.Contains(body)) lines.Add(body);
                }
            // The native totals require live getters. Only use values already on the hand row.
            var target = skill.MySkill.Effect_Target;
            if (target != null && hand == null && string.IsNullOrWhiteSpace(text))
            {
                if (target.DMG_Per != 0 || target.DMG_Base != 0) lines.Add("目标 · 伤害");
                if (target.HEAL_Per != 0 || target.HEAL_Base != 0 || target.HEAL_MaxHpPer != 0)
                    lines.Add("目标 · 治疗");
            }
            foreach (bool self in new[] { false, true })
            {
                var effect = self ? skill.MySkill.Effect_Self : skill.MySkill.Effect_Target;
                if (effect != null && effect.Buffs != null)
                    foreach (var buff in effect.Buffs) AddStatus(skill, lines, self, buff);
                if (skill.AllExtendeds == null) continue;
                foreach (var ext in skill.AllExtendeds)
                {
                    if (ext == null) continue;
                    var tags = self ? ext.SelfBuff : ext.TargetBuff;
                    if (tags == null) continue;
                    foreach (var tag in tags)
                        if (tag != null) AddStatus(skill, lines, self, tag.BuffData);
                }
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                if (lines.Count == 0) return DescribeSkill(name, text, null, hand);
                lines.Insert(0, text);
            }
            return EffectSummary(name, lines, hand);
        }

        private static void AddStatus(Skill skill, List<string> lines, bool self, GameDataEditor.GDEBuffData buff)
        {
            if (buff == null || buff.Hide || string.IsNullOrEmpty(buff.Key)) return;
            var data = new GameDataEditor.GDEBuffData(buff.Key);
            if (data.Hide || data.ClassName != buff.ClassName) return;
            var description = PassiveBody(Plain(data.Description));
            AddStatusLine(lines, self, Plain(data.Name), PassiveStatusText.Format(description, data.ClassName, skill));
        }

        internal static void AddStatusLine(List<string> lines, bool self, string title, string description)
        {
            if (string.IsNullOrWhiteSpace(description) && string.IsNullOrWhiteSpace(title)) return;
            string line = (self ? "自身 · " : "目标 · ") + string.Join("  ",
                new[] { title, description }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!lines.Contains(line)) lines.Add(line);
        }

        internal static object EffectSummary(string name, List<string> lines, HandCardDto hand)
        {
            if (hand != null && hand.masked) return Unavailable();
            var copy = hand != null ? hand.Clone() : null;
            string source = lines.Count > 0 ? "base_effects" : "unavailable";
            if (copy != null)
            {
                if (copy.previewDamage > 0) lines.Add("伤害预览 " + copy.previewDamage);
                if (copy.previewHeal > 0) lines.Add("治疗预览 " + copy.previewHeal);
                if (lines.Count > 0 && source == "unavailable") source = "hand_preview";
            }
            string text = lines.Count > 0 ? string.Join("\n", lines) : null;
            if (copy == null) return new { name, source, text, lines, partial = true, nativeViewHint = NativeBuffHint(text) };
            return new { name, source, text, lines, partial = true, nativeViewHint = NativeBuffHint(text),
                copy.instanceId, copy.keywords, copy.icons };
        }

        internal static string PanelBody(string main, IEnumerable<string> statuses)
        {
            var body = string.Join("\n", new[] { main }.Concat(statuses)
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
            return body.Length > 0 ? body : null;
        }

        private static object ReadPanel(string name, SkillToolTip tip, HandCardDto hand = null)
        {
            var lines = new List<string>();
            foreach (var graphic in tip.GetComponentsInChildren<UnityEngine.UI.Graphic>(false))
            {
                if (!graphic.isActiveAndEnabled) continue;
                var tmp = graphic as TMP_Text;
                var legacy = graphic as UnityEngine.UI.Text;
                string line = Plain(tmp != null ? tmp.text : legacy != null ? legacy.text : null);
                if (!string.IsNullOrEmpty(line)) lines.Add(line);
            }
            var main = tip.Desc != null && tip.Desc.isActiveAndEnabled ? Plain(tip.Desc.text) : null;
            var text = PanelBody(main, tip.GetComponentsInChildren<BuffTooltip>(false)
                .Where(b => b.isActiveAndEnabled && b.Desc != null && b.Desc.isActiveAndEnabled)
                .Select(b => Plain(b.Desc.text)));
            return DescribeSkill(name, text, lines, hand);
        }

        internal static object DescribeSkill(string name, string text, List<string> lines, HandCardDto hand)
        {
            bool partial = HasTemplate(text) || (lines != null && lines.Any(HasTemplate));
            var source = lines == null ? "base_description" : "native_skill_tooltip";
            if (hand == null)
            {
                if (lines == null) return new { name, source, partial, text, nativeViewHint = NativeBuffHint(text) };
                return new { name, source, partial, text, lines };
            }
            if (hand.masked) return Unavailable();
            // Badges are separate hover surfaces, not lines from the main panel.
            var copy = hand.Clone();
            if (lines == null) return new { name, source, partial, text, lines, copy.instanceId, copy.keywords, copy.icons,
                nativeViewHint = NativeBuffHint(text) };
            return new { name, source, partial, text, lines, copy.instanceId, copy.keywords, copy.icons };
        }

        private static string Plain(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            return Regex.Replace(text, @"</?(?:color|size|b|i|u|voffset|align|line-height|cspace|font|material|mark)(?:=[^>]*)?>", "",
                RegexOptions.IgnoreCase).Trim();
        }

        private static ErrorResponseDto Unavailable()
        {
            return new ErrorResponseDto { errorCode = "TOOLTIP_UNAVAILABLE",
                message = "Refresh the snapshot and choose a currently visible tooltip target." };
        }
    }
}
