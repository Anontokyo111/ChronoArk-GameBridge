using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        // ==================== Low-Level Native Level-Up Primitives Seam ====================

        internal sealed class LevelUpTargetSnapshot
        {
            internal int resolvedIndex;
            internal string charKey;
            internal bool isLucy;
            internal bool hasValidCharacter;
            internal int level;
            internal int maxLevel;
            internal int upgradeStoneCost;
            internal int currentSoul;
            internal int inputSoul;
            internal int maxHp;
            internal int hp;
            internal int delayQueueCount;
            internal int difficulty;
            internal int skillCount;
            internal object nativeHandle;
            internal Character owner;
        }

        internal sealed class NativeLevelUpExecOutcome
        {
            internal bool invokedCleanly;
            internal bool sideEffectPossible;
            internal string errorCode;
            internal string message;
            internal int afterLevel;
            internal int afterSoul;
            internal int afterInputSoul;
            internal int afterMaxHp;
            internal int afterHp;
            internal int afterDelayQueueCount;
            internal bool selectSkillModalOpen;
            internal bool passiveUnlockModalOpen;
            internal int? passiveUnlockInstanceId;
        }

        internal sealed class SkillSelectModalObservation
        {
            internal bool selectSkillOpen;
            internal string modalInstanceId;
            internal bool isCharFaceSkillAddBound;
            internal int? boundCharIndex;
            internal string boundCharKey;
            internal object boundNativeHandle;
            internal int optionCount;
            internal int interactableOptionCount;
            internal bool unrelatedModalOpen;
            internal string unrelatedModalType;
            internal int delayQueueCount;
        }

        internal interface INativeLevelUpPrimitives
        {
            bool IsInBattle();
            bool IsCharStatActive();
            bool IsFieldEffectQueueReady();
            SkillSelectModalObservation InspectSkillSelectionModal();
            bool TryResolveTarget(int? requestedCharIndex, out LevelUpTargetSnapshot target, out string errorCode, out string errorMessage);
            NativeLevelUpExecOutcome InvokeNativeUpgradeRaw(LevelUpTargetSnapshot target);
            bool TryReadCharacterSkills(int charIndex, out int skillCount, out List<string> skillKeys);
            Action<List<string>> CaptureSkillAutoTrim(int charIndex);
            bool TryExecuteWorldSelectSkillRaw(WorldSnapshotDto before, CommandPayload p, out string selectedSkillKey, out int httpStatusCode, out string errorCode, out string errorMessage);
        }

        private sealed class UnityNativeLevelUpPrimitives : INativeLevelUpPrimitives
        {
            internal static readonly UnityNativeLevelUpPrimitives Instance = new UnityNativeLevelUpPrimitives();

            public bool IsInBattle()
            {
                return BattleSystem.instance != null;
            }

            public bool IsCharStatActive()
            {
                return WorldStateReader.FindActive<CharStatV4>() != null;
            }

            public bool IsFieldEffectQueueReady()
            {
                return FieldSystem.instance != null && FieldSystem.instance.EffectDelays != null;
            }

            public SkillSelectModalObservation InspectSkillSelectionModal()
            {
                var obs = new SkillSelectModalObservation
                {
                    delayQueueCount = (FieldSystem.instance != null && FieldSystem.instance.EffectDelays != null)
                        ? FieldSystem.instance.EffectDelays.Count
                        : 0
                };
                SelectSkillList ssl = WorldStateReader.FindActiveSelectSkillList();
                if (ssl != null)
                {
                    obs.selectSkillOpen = true;
                    obs.modalInstanceId = "ssl_" + ssl.GetInstanceID();
                    List<Skill> list = WorldStateReader.ReadWorldSkillOptions(ssl);
                    if (list != null)
                    {
                        obs.optionCount = list.Count;
                        int interactable = 0;
                        for (int i = 0; i < list.Count; i++)
                        {
                            Skill sk = list[i];
                            if (sk != null && sk.MyButton != null && sk.MyButton.gameObject.activeInHierarchy)
                            {
                                interactable++;
                                // Inspect ClickDelegate invocation list (IL verified: SelectSkillList.NewSelectSkillList
                                // combines CharFace.SkillAdd onto SkillButton.ClickDelegate).
                                if (!obs.isCharFaceSkillAddBound && sk.MyButton.ClickDelegate != null)
                                {
                                    try
                                    {
                                        Delegate[] inv = sk.MyButton.ClickDelegate.GetInvocationList();
                                        for (int d = 0; d < inv.Length; d++)
                                        {
                                            CharFace cf = inv[d].Target as CharFace;
                                            if (cf != null && inv[d].Method != null
                                                && string.Equals(inv[d].Method.Name, "SkillAdd", StringComparison.Ordinal))
                                            {
                                                obs.isCharFaceSkillAddBound = true;
                                                obs.boundNativeHandle = cf;
                                                if (cf.AllyCharacter != null && cf.AllyCharacter.Info != null)
                                                {
                                                    Character boundCh = cf.AllyCharacter.Info;
                                                    obs.boundCharKey = boundCh.KeyData;
                                                    TempSaveData ts = PlayData.TSavedata;
                                                    if (ts != null && ts.Party != null)
                                                    {
                                                        for (int pi = 0; pi < ts.Party.Count; pi++)
                                                        {
                                                            if (ReferenceEquals(ts.Party[pi], boundCh))
                                                            {
                                                                obs.boundCharIndex = pi;
                                                                break;
                                                            }
                                                        }
                                                    }
                                                }
                                                break;
                                            }
                                        }
                                    }
                                    catch (Exception) { }
                                }
                            }
                        }
                        obs.interactableOptionCount = interactable;
                    }
                    return obs;
                }

                PassiveUnlock pu = WorldStateReader.FindActive<PassiveUnlock>();
                if (pu != null)
                {
                    obs.unrelatedModalOpen = true;
                    obs.unrelatedModalType = "PassiveUnlock";
                    return obs;
                }
                UI_EnforceComplete enf = WorldStateReader.FindActive<UI_EnforceComplete>();
                if (enf != null)
                {
                    obs.unrelatedModalOpen = true;
                    obs.unrelatedModalType = "UI_EnforceComplete";
                    return obs;
                }
                return obs;
            }

            public bool TryResolveTarget(int? requestedCharIndex, out LevelUpTargetSnapshot target, out string errorCode, out string errorMessage)
            {
                target = null;
                errorCode = null;
                errorMessage = null;

                CharStatV4 ui = WorldStateReader.FindActive<CharStatV4>();
                if (ui == null)
                {
                    errorCode = "CHAR_STAT_NOT_ACTIVE";
                    errorMessage = "CharStatV4 is not active.";
                    return false;
                }

                CharFace face = null;
                if (requestedCharIndex.HasValue)
                {
                    face = ResolvePartyFace(ui, requestedCharIndex.Value);
                    if (face == null)
                    {
                        errorCode = "INVALID_CHAR_INDEX";
                        errorMessage = "Character index " + requestedCharIndex.Value + " is out of range for CharStatV4 party faces.";
                        return false;
                    }
                }
                else
                {
                    face = ReadSelectedPartyFace(ui);
                    if (face == null)
                    {
                        errorCode = "NO_CHAR_SELECTED";
                        errorMessage = "No party character is selected in CharStatV4 (specify payload.charIndex or switch off Lucy tab).";
                        return false;
                    }
                }

                if (face.IsLucy || face.AllyCharacter == null || face.AllyCharacter.Info == null)
                {
                    errorCode = "INVALID_CHAR_STATE";
                    errorMessage = "Selected CharFace does not bind to a valid party Character.";
                    return false;
                }

                if (PlayData.TSavedata == null || SaveManager.NowData == null)
                {
                    errorCode = "SAVE_DATA_UNAVAILABLE";
                    errorMessage = "PlayData.TSavedata or SaveManager.NowData is unavailable.";
                    return false;
                }
                if (UIManager.inst == null)
                {
                    errorCode = "UI_MANAGER_UNAVAILABLE";
                    errorMessage = "UIManager.inst is unavailable.";
                    return false;
                }

                Character ch = face.AllyCharacter.Info;
                int resolvedIdx = UniquePartyIndex(PlayData.TSavedata.Party, ch);
                if (resolvedIdx < 0 || (requestedCharIndex.HasValue && requestedCharIndex.Value != resolvedIdx) ||
                    !ReferenceEquals(ResolvePartyFace(ui, resolvedIdx), face))
                {
                    errorCode = "INVALID_CHAR_STATE";
                    errorMessage = "The character face is not bound to a unique party member.";
                    return false;
                }
                int cost;
                int soul;
                int maxHp;
                int difficulty = 0;
                try
                {
                    cost = ch.UpgradeStoneNum;
                    soul = PlayData.Soul;
                    maxHp = ch.get_stat != null ? ch.get_stat.maxhp : ch.BeforeMaxHP;
                    difficulty = SaveManager.Difficalty;
                }
                catch (Exception ex)
                {
                    errorCode = "UPGRADE_STATE_UNAVAILABLE";
                    errorMessage = "Failed to read authoritative upgrade state: " + ex.Message;
                    return false;
                }

                target = new LevelUpTargetSnapshot
                {
                    resolvedIndex = resolvedIdx,
                    owner = ch,
                    charKey = ch.KeyData,
                    isLucy = face.IsLucy,
                    hasValidCharacter = true,
                    level = ch.LV,
                    maxLevel = Character.MAXLV,
                    upgradeStoneCost = cost,
                    currentSoul = soul,
                    inputSoul = ch.InputSoul,
                    maxHp = maxHp,
                    hp = ch.Hp,
                    delayQueueCount = (FieldSystem.instance != null && FieldSystem.instance.EffectDelays != null)
                        ? FieldSystem.instance.EffectDelays.Count
                        : 0,
                    difficulty = difficulty,
                    skillCount = ch.SkillDatas != null ? ch.SkillDatas.Count : 0,
                    nativeHandle = face
                };
                return true;
            }

            public NativeLevelUpExecOutcome InvokeNativeUpgradeRaw(LevelUpTargetSnapshot target)
            {
                CharFace face = target != null ? target.nativeHandle as CharFace : null;
                var ui = WorldStateReader.FindActive<CharStatV4>();
                if (face == null || face.AllyCharacter == null || target.owner == null ||
                    !ReferenceEquals(face.AllyCharacter.Info, target.owner) ||
                    !ReferenceEquals(ResolvePartyFace(ui, target.resolvedIndex), face) ||
                    (ItemObject.itemBeingDragged != null && ItemObject.itemBeingDragged.DragItemData != null))
                {
                    return new NativeLevelUpExecOutcome
                    {
                        invokedCleanly = false,
                        sideEffectPossible = false,
                        errorCode = "INVALID_CHAR_STATE",
                        message = "Native CharFace handle became unavailable before upgrade."
                    };
                }

                Character ch = face.AllyCharacter.Info;
                bool enteredUpgrade = false;
                try
                {
                    face.Click();
                    if (!ReferenceEquals(ReadSelectedPartyFace(ui), face) ||
                        !ReferenceEquals(ResolvePartyFace(ui, target.resolvedIndex), face) ||
                        !ReferenceEquals(face.AllyCharacter.Info, ch) || ch.LV != target.level ||
                        ch.UpgradeStoneNum != target.upgradeStoneCost || PlayData.Soul != target.currentSoul)
                        return new NativeLevelUpExecOutcome
                        {
                            errorCode = "STALE_STATE",
                            message = "Upgrade selection, level or soul cost changed before charging."
                        };
                    face.Level = ch.LV;
                    enteredUpgrade = true;
                    face.Upgrade();

                    var passiveUnlock = target.level == 1 ? WorldStateReader.FindActive<PassiveUnlock>() : null;
                    int afterMaxHp = ch.BeforeMaxHP;
                    try { if (ch.get_stat != null) afterMaxHp = ch.get_stat.maxhp; } catch (Exception) { }

                    return new NativeLevelUpExecOutcome
                    {
                        invokedCleanly = true,
                        sideEffectPossible = true,
                        afterLevel = ch.LV,
                        afterSoul = PlayData.Soul,
                        afterInputSoul = ch.InputSoul,
                        afterMaxHp = afterMaxHp,
                        afterHp = ch.Hp,
                        afterDelayQueueCount = (FieldSystem.instance != null && FieldSystem.instance.EffectDelays != null)
                            ? FieldSystem.instance.EffectDelays.Count
                            : 0,
                        selectSkillModalOpen = WorldStateReader.FindActiveSelectSkillList() != null,
                        passiveUnlockModalOpen = passiveUnlock != null,
                        passiveUnlockInstanceId = passiveUnlock != null && passiveUnlock.DisableBack
                            ? (int?)passiveUnlock.GetInstanceID() : null
                    };
                }
                catch (Exception ex)
                {
                    return new NativeLevelUpExecOutcome
                    {
                        invokedCleanly = false,
                        sideEffectPossible = enteredUpgrade,
                        errorCode = "UPGRADE_EXCEPTION",
                        message = "CharFace.Upgrade() threw " + ex.GetType().Name + ": " + ex.Message
                    };
                }
            }

            public bool TryReadCharacterSkills(int charIndex, out int skillCount, out List<string> skillKeys)
            {
                skillCount = -1;
                skillKeys = null;
                TempSaveData ts = PlayData.TSavedata;
                if (ts == null || ts.Party == null || charIndex < 0 || charIndex >= ts.Party.Count) return false;
                Character ch = ts.Party[charIndex];
                if (ch == null || ch.SkillDatas == null) return false;
                skillKeys = new List<string>(ch.SkillDatas.Count);
                for (int i = 0; i < ch.SkillDatas.Count; i++)
                {
                    CharInfoSkillData sd = ch.SkillDatas[i];
                    skillKeys.Add(sd != null && sd.SkillInfo != null
                        ? (string.IsNullOrEmpty(sd.SkillInfo.KeyID) ? sd.SkillInfo.Key : sd.SkillInfo.KeyID) : null);
                }
                skillCount = ch.SkillDatas.Count;
                return true;
            }

            public Action<List<string>> CaptureSkillAutoTrim(int charIndex)
            {
                var run = PlayData.TSavedata;
                if (SaveManager.savemanager == null || SaveManager.NowData.GameOptions.DefultSkillDelete ||
                    run == null || run.Party == null || charIndex < 0 || charIndex >= run.Party.Count)
                    return null;
                int minimum = run.SkillMinNum;
                var owner = run.Party[charIndex];
                var role = owner.GetData.Role;
                string roleKey = role != null ? role.Key : null;
                return keys =>
                {
                    if (ReferenceEquals(run, PlayData.TSavedata) && run.Party != null &&
                        charIndex < run.Party.Count && ReferenceEquals(owner, run.Party[charIndex]))
                        TrimLearnedSkills(keys, minimum, roleKey, IsDefaultLearnedSkill);
                };
            }

            public bool TryExecuteWorldSelectSkillRaw(WorldSnapshotDto before, CommandPayload p, out string selectedSkillKey, out int httpStatusCode, out string errorCode, out string errorMessage)
            {
                selectedSkillKey = null;
                httpStatusCode = 200;
                errorCode = null;
                errorMessage = null;

                SelectSkillList ui = WorldStateReader.FindActiveSelectSkillList();
                if (ui == null)
                {
                    httpStatusCode = 409;
                    errorCode = "SELECT_SKILL_NOT_ACTIVE";
                    errorMessage = "Out-of-battle SelectSkillList is not active.";
                    return false;
                }

                if (p.modalCancel == true)
                {
                    if (ui.DisableBack || ui.BackUI == null || !ui.BackUI.isActiveAndEnabled || !ui.BackUI.IsInteractable())
                    {
                        httpStatusCode = 409;
                        errorCode = "CANCEL_UNAVAILABLE";
                        errorMessage = "No enabled Back button.";
                        return false;
                    }
                    ui.BackUI.onClick.Invoke();
                    selectedSkillKey = "CancelButton";
                    return true;
                }

                List<Skill> list = WorldStateReader.ReadWorldSkillOptions(ui);
                if (list == null || list.Count == 0)
                {
                    httpStatusCode = 409;
                    errorCode = "NO_SKILL_OPTIONS";
                    errorMessage = "The active SelectSkillList has no readable card rows.";
                    return false;
                }

                int idx = -1;
                if (!string.IsNullOrEmpty(p.modalOptionId) && before != null && before.selectSkill != null && before.selectSkill.options != null)
                {
                    for (int i = 0; i < before.selectSkill.options.Count; i++)
                    {
                        if (string.Equals(before.selectSkill.options[i].optionId, p.modalOptionId, StringComparison.Ordinal))
                        {
                            idx = before.selectSkill.options[i].optionIndex;
                            break;
                        }
                    }
                }
                if (!string.IsNullOrEmpty(p.modalOptionId) && idx < 0 ||
                    p.modalSessionId != null && (before.selectSkill == null || before.selectSkill.modalSessionId != p.modalSessionId) ||
                    p.modalRevision.HasValue && (before.selectSkill == null || before.selectSkill.modalRevision != p.modalRevision))
                {
                    httpStatusCode = 409;
                    errorCode = "STALE_MODAL_OPTION";
                    errorMessage = "Refresh the current skill selector.";
                    return false;
                }
                if (idx < 0 && p.optionIndex.HasValue) idx = p.optionIndex.Value;
                if (idx < 0 && p.modalOptionIndex.HasValue) idx = p.modalOptionIndex.Value;
                if (idx < 0 || idx >= list.Count)
                {
                    httpStatusCode = 400;
                    errorCode = "INVALID_OPTION_INDEX";
                    errorMessage = "Skill option index out of range.";
                    return false;
                }

                Skill sk = list[idx];
                ModalOptionDto shown = before.selectSkill == null ? null : before.selectSkill.options.Find(o => o.optionIndex == idx);
                if (shown == null || !shown.interactable || !before.selectSkill.optionsComplete || sk == null ||
                    sk.MySkill == null || sk.MySkill.Key != shown.key || sk.MyButton == null ||
                    !ActionEnumerator.IsLiveModalSkillOptionSelectable(sk, ui) ||
                    !ReferenceEquals(shown.worldSkill, sk) || WorldBookLearning.Recipient(sk) != shown.bookLearnerKey)
                {
                    httpStatusCode = 409;
                    errorCode = "SKILL_BUTTON_UNAVAILABLE";
                    errorMessage = "Selected skill button is unavailable.";
                    return false;
                }
                selectedSkillKey = shown.WorldSkillDefinitionKey;
                sk.MyButton.Click();
                return true;
            }
        }
    }
}
