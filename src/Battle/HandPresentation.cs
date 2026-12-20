using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal static class HandPresentation
    {
        internal static bool VisibleHandRow(HandCardDto card, Skill skill)
        {
            var battle = BattleSystem.instance;
            if (battle == null || battle.ActWindow == null || battle.ActWindow.Window == null ||
                battle.AllyTeam == null || battle.AllyTeam.Skills == null || card.handIndex >= battle.AllyTeam.Skills.Count ||
                !ReferenceEquals(battle.AllyTeam.Skills[card.handIndex], skill)) return false;
            var button = PlayerTooltip.VisibleSkillButton(skill);
            if (button == null || button.CharData != skill.Master || !EndgameTrueEndingActions.VisibleUi(button.Name) ||
                button.Name.canvasRenderer.GetInheritedAlpha() <= 0f) return false;
            // The native hand uses Skillbutton. SkillbuttonBig belongs to a selector.
            var rows = battle.ActWindow.Window.transform;
            int matches = 0;
            for (int i = 0; i < rows.childCount; i++)
            {
                var row = rows.GetChild(i).GetComponent<SkillButtonMain>();
                if (row != null && row.gameObject.activeInHierarchy && ReferenceEquals(row.Skillbutton, button)) matches++;
            }
            return matches == 1;
        }

        // SkillButton.Update can show extension badges alongside copied status
        // icons. Only the actual rendered extension icons are eligible.
        internal static void ReadIcons(BattleSystem battle, HandCardDto card, Skill skill, BattleEntityRegistry registry)
        {
            if (card.masked || skill == null || skill.MyButton == null || skill.MyButton.SkillBuffList == null ||
                skill.MyButton.SkillBuffList.Count == 0 || skill.AllExtendeds == null ||
                BattleActionGate.ReadActionWindow(battle) != true || battle.TargetSelecting ||
                battle.isPause || battle.PauseManual || UIManager.inst == null ||
                (UIManager.inst.CharstatUI != null && UIManager.inst.CharstatUI.activeInHierarchy) ||
                UIManager.NowActiveUI != null || !VisibleHandRow(card, skill)) return;

            var button = skill.MyButton;
            if (button.SkillBuffCaution == null || !button.SkillBuffCaution.gameObject.activeInHierarchy) return;
            foreach (var icon in button.SkillBuffList)
            {
                if (icon == null || !icon.isActiveAndEnabled || icon.fieldobject || icon.MyBuff != null ||
                    !icon.transform.IsChildOf(button.SkillBuffCaution)) continue;
                var extension = icon.SkillEx;
                if (extension == null || !ReferenceEquals(extension.MySkill, skill) ||
                    extension.BuffIcon != icon.gameObject || !skill.AllExtendeds.Any(e => ReferenceEquals(e, extension)))
                    continue;

                var image = icon.Icon;
                if (image == null || !image.raycastTarget || !EndgameTrueEndingActions.VisibleUi(image) ||
                    image.canvasRenderer.GetInheritedAlpha() <= 0f) continue;
                var sprite = image.overrideSprite != null ? image.overrideSprite : image.sprite;
                if (sprite == null) continue;
                var entry = new HandIconDto { iconGroup = registry.DisplayGroup(sprite) };
                // The default pointer text comes from these three base accessors.
                // Do not run virtual game-specific descriptions on the snapshot path.
                var type = extension.GetType();
                if (extension.Data != null && BaseText(type, "ExtendedName", Type.EmptyTypes))
                    entry.name = WorldStateReader.Clean(extension.ExtendedName());
                if (BaseText(type, "ExtendedDes", Type.EmptyTypes) && BaseText(type, "DescExtended", new[] { typeof(string) }))
                    entry.text = WorldStateReader.Clean(extension.ExtendedDes());
                if (card.icons == null) card.icons = new List<HandIconDto>();
                card.icons.Add(entry);
            }
        }

        private static bool BaseText(Type type, string method, Type[] args)
        {
            var info = type.GetMethod(method, args);
            return info != null && info.DeclaringType == typeof(Skill_Extended);
        }
    }
}
