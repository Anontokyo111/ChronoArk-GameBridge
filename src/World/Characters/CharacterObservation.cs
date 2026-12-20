using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        private static CharStatStateDto ReadCharStat(CharStatV4 ui)
        {
            var dto = new CharStatStateDto
            {
                selectedCharIndex = -1,
                selectedPage = ui.NowSelectNum == 0 ? "lucy" : ui.NowSelectNum == 1 ? "character" : "unknown",
                canLevelUp = ui.LevelUpBtn != null && ui.LevelUpBtn.gameObject.activeInHierarchy && ui.LevelUpBtn.interactable,
                levelUpSoulCostText = ui.LevelSoulNum != null ? Clean(ui.LevelSoulNum.text) : null,
                canUpgradeMp = ui.IncreaseManaBtn != null && ui.IncreaseManaBtn.gameObject.activeInHierarchy && ui.IncreaseManaBtn.interactable,
                mpSoulCostText = ui.IncreaseManaSoulStoneText != null ? Clean(ui.IncreaseManaSoulStoneText.text) : null,
                canUpgradeDraw = ui.AddDrawSkillBtn != null && ui.AddDrawSkillBtn.gameObject.activeInHierarchy && ui.AddDrawSkillBtn.interactable,
                drawSoulCostText = ui.AddDrawSkillSoulStoneText != null ? Clean(ui.AddDrawSkillSoulStoneText.text) : null
            };
            try
            {
                CharFace face = WorldActionExecutor.ReadSelectedPartyFace(ui);
                TempSaveData save = PlayData.TSavedata;
                if (face != null && save != null && save.Party != null)
                {
                    Character character = face.AllyCharacter.Info;
                    dto.selectedCharIndex = WorldActionExecutor.UniquePartyIndex(save.Party, character);
                    if (dto.selectedCharIndex >= 0)
                    {
                        dto.selectedCharName = Clean(character.Name);
                        dto.visibleSkillCount = WorldActionExecutor.CountVisibleCharacterSkills(ui, character);
                        if (WorldActionExecutor.ReadSkillEditCharacter(ui) != null)
                            WorldActionExecutor.ReadCharacterSheetCards(ui, character, dto);
                        dto.fixedAbilityControlAvailable = ui.BasicBtnOn && WorldActionExecutor.IsReadyButton(ui.BasicBtn);
                        dto.forgetSkillControlAvailable = ui.ForgetBtnOn && WorldActionExecutor.IsReadyButton(ui.ForgetBtn);
                    }
                }
            }
            catch (Exception) { }
            return dto;
        }

        internal static void PublishPartyMemberActions(WorldSnapshotDto snap, PartyMemberDto p)
        {
            snap.availableWorldActions.Add(MakeAction(
                "char_stat_select_char",
                "Inspect " + (p.name ?? p.key),
                "Select character tab",
                new Dictionary<string, object> { { "charIndex", p.index } }));
            if (snap.economy == null || p.level >= Character.MAXLV || p.levelUpSoulCost <= 0
                || snap.economy.soulstones < p.levelUpSoulCost) return;

            string blockedReason = null;
            if (snap.writeProtection != null && snap.writeProtection.upgradeWriteBlocked)
                blockedReason = snap.writeProtection.upgradePendingPhase == "UPGRADE_UNKNOWN"
                    ? "UPGRADE_RECONCILIATION_REQUIRED" : "UPGRADE_ALREADY_PENDING";
            snap.availableWorldActions.Add(MakeAction(
                "char_stat_level_up",
                "Level Up " + (p.name ?? p.key) + " (" + p.levelUpSoulCost + " Soul)",
                "Level up party member via native CharFace.Upgrade() and open skill selection",
                new Dictionary<string, object> { { "charIndex", p.index } },
                blockedReason == null, blockedReason));
        }

        private static void PopulateCharStatActions(WorldSnapshotDto snap, CharStatV4 panel)
        {
            for (int i = 0; i < snap.party.Count; i++)
            {
                var p = snap.party[i];
                if (WorldActionExecutor.ResolvePartyFace(panel, p.index) == null) continue;
                PublishPartyMemberActions(snap, p);
            }
            if (snap.charStat != null)
            {
                if (snap.charStat.canUpgradeMp)
                {
                    snap.availableWorldActions.Add(MakeAction("char_stat_upgrade_mp", "Upgrade Max AP", "Increase party max AP with soulstones"));
                }
                if (snap.charStat.canUpgradeDraw)
                {
                    snap.availableWorldActions.Add(MakeAction("char_stat_upgrade_draw", "Add Lucy Draw Skill", "Spend soulstones to learn a Lucy draw skill"));
                }
            }
            Character character = WorldActionExecutor.ReadSkillEditCharacter(panel);
            TempSaveData save = PlayData.TSavedata;
            int selectedIndex = character != null && save != null && save.Party != null
                ? WorldActionExecutor.UniquePartyIndex(save.Party, character) : -1;
            if (selectedIndex >= 0 && character.SkillDatas != null)
            {
                for (int slot = 0; slot < character.SkillDatas.Count; slot++)
                {
                    bool canFix = WorldActionExecutor.CanEditVisibleSkill(panel, character, slot, forget: false);
                    bool canForget = WorldActionExecutor.CanEditVisibleSkill(panel, character, slot, forget: true);
                    if (!canFix && !canForget) continue;
                    string name = Clean(character.SkillDatas[slot].SkillInfo.Name);
                    if (canFix)
                        snap.availableWorldActions.Add(MakeAction(WorldActionExecutor.SetFixedSkillCommand,
                            "Set " + name + " as Fixed Ability", "Choose this skill in the native fixed ability panel",
                            new Dictionary<string, object> { { "charIndex", selectedIndex }, { "slotIndex", slot } }));
                    if (canForget)
                        snap.availableWorldActions.Add(MakeAction(WorldActionExecutor.ForgetSkillCommand,
                            "Forget " + name, "Remove this skill through the native skill panel",
                            new Dictionary<string, object> { { "charIndex", selectedIndex }, { "slotIndex", slot } }));
                }
            }
            if (panel != null && panel.DeleteFunc == null)
                snap.availableWorldActions.Add(MakeAction("char_stat_close", "Close Character Sheet", "Close CharStatV4"));
        }
    }
}
