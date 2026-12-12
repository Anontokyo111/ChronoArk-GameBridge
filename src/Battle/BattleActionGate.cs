using UnityEngine;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Evaluates whether Chrono Ark is currently in a safe, settled state to accept a battle command.
    /// Must only be called on the Unity main thread.
    /// </summary>
    internal sealed class BattleActionGate
    {
        internal const string BattleFinishingReason = "BATTLE_FINISHING";
        internal const string UnlockPendingReason = "BATTLE_UNLOCK_CONFIRMATION_PENDING";
        internal const string SkillModalReason = "MODAL_SKILL_SELECT_OPEN";
        internal const string DialogueModalReason = "BATTLE_DIALOGUE_OPEN";
        internal const string ItemModalReason = "BATTLE_ITEM_CHOICE_OPEN";
        internal const string TutorialModalReason = "BATTLE_TUTORIAL_OPEN";

        internal static bool IsBattleModalReason(ActionReadinessDto readiness)
        {
            return readiness != null && (readiness.reason == SkillModalReason ||
                readiness.reason == DialogueModalReason || readiness.reason == TutorialModalReason || readiness.reason == ItemModalReason);
        }
        private string lastObservedHash;
        private float stableSinceRealtime;
        private int stableFrameCount;

        internal void ResetStability()
        {
            lastObservedHash = null;
            stableSinceRealtime = 0f;
            stableFrameCount = 0;
        }

        internal ActionReadinessDto Evaluate(BattleSystem battle, GameStateSnapshot snapshot, int requiredStableMs, int requiredStableFrames)
        {
            var readiness = new ActionReadinessDto();

            float now = Time.realtimeSinceStartup;
            string hash = snapshot != null ? snapshot.stateHash : null;
            if (!string.IsNullOrEmpty(hash) && hash == lastObservedHash)
            {
                stableFrameCount++;
            }
            else
            {
                lastObservedHash = hash;
                stableSinceRealtime = now;
                stableFrameCount = 1;
            }

            readiness.stableMs = (int)((now - stableSinceRealtime) * 1000f);
            readiness.stableFrames = stableFrameCount;

            if (battle == null || !battle.gameObject.activeInHierarchy)
            {
                readiness.inBattle = false;
                readiness.reason = "NOT_IN_BATTLE";
                return readiness;
            }

            readiness.battleEnded = battle.BattleEndBool;
            readiness.inBattle = !battle.BattleEndBool;
            readiness.targetSelecting = battle.TargetSelecting;
            readiness.paused = battle.isPause || battle.PauseManual;
            readiness.actionWindow = battle.ActWindow == null ? (bool?)null : battle.ActWindow.On;

            // World commands acknowledge this exact popup, including while BattleEndBool is false.
            var unlock = UIManager.NowActiveUI as UnlockWindow;
            if (readiness.inBattle && unlock != null && WorldStateReader.IsVisibleEventOutcomeWindow(unlock))
            {
                readiness.modalState = "CLOSED"; // No battle selection. The world popup owns input.
                readiness.blockingUiOpen = true;
                readiness.modalType = "UnlockWindow";
                readiness.reason = UnlockPendingReason;
                return readiness;
            }

            bool charStatOpen = UIManager.inst != null
                && UIManager.inst.CharstatUI != null
                && UIManager.inst.CharstatUI.activeInHierarchy;

            // FIX-03: Three-valued modal state (OPEN / CLOSED / UNKNOWN).
            // Never infer CLOSED solely from ButtonList == null or Count == 0; independently verify
            // whether any live non-destroyed SelectSkillList UI instance exists.
            string modalState = EvaluateSelectSkillModalState();
            bool selectSkillOpen = modalState == "OPEN";
            var interaction = BattleModalInteraction.Find();
            if (interaction != null) modalState = "OPEN";
            readiness.modalState = modalState;
            readiness.selectSkillModalOpen = selectSkillOpen;
            readiness.blockingUiOpen = charStatOpen || modalState != "CLOSED";
            if (interaction != null)
            {
                readiness.modalType = interaction.GetType().Name;
            }
            else if (selectSkillOpen)
            {
                readiness.modalType = "SelectSkillList";
            }
            else if (charStatOpen)
            {
                readiness.modalType = "CharstatUI";
            }

            int delayCount = 0;
            if (battle.EffectDelays != null) delayCount += battle.EffectDelays.Count;
            if (battle.EffectDelaysAfter != null) delayCount += battle.EffectDelaysAfter.Count;
            if (battle.DialogueDelays != null) delayCount += battle.DialogueDelays.Count;
            if (battle.BattleWaitList != null) delayCount += battle.BattleWaitList.Count;
            readiness.pendingDelayCount = delayCount;

            if (battle.ActWindow != null && UIManager.inst != null && battle.BattleWaitList != null)
            {
                readiness.delayWait = battle.DelayWait;
            }

            if (readiness.battleEnded)
            {
                readiness.reason = "BATTLE_ENDED";
                return readiness;
            }

            if (snapshot == null || snapshot.status != "battle")
            {
                readiness.reason = "BATTLE_INITIALIZING";
                return readiness;
            }

            if (snapshot.phase != null && snapshot.phase.battleFinishing)
            {
                readiness.reason = BattleFinishingReason;
                return readiness;
            }

            if (readiness.paused)
            {
                readiness.reason = "GAME_PAUSED";
                return readiness;
            }

            if (interaction != null)
            {
                readiness.reason = interaction is DialogueUI ? DialogueModalReason :
                    interaction is SelectItemUI ? ItemModalReason : TutorialModalReason;
                return readiness;
            }

            if (charStatOpen)
            {
                readiness.reason = "CHAR_STAT_UI_OPEN";
                return readiness;
            }

            // HF4 I-03: UNKNOWN is NEVER safe for normal actions (play_card, end_turn, wait_turn, use_fixed_ability).
            string modalBlockReason;
            if (!IsModalStateSafeForNormalAction(modalState, out modalBlockReason))
            {
                readiness.reason = modalBlockReason;
                return readiness;
            }

            if (readiness.actionWindow != true)
            {
                readiness.reason = "ACTION_WINDOW_CLOSED";
                return readiness;
            }

            if (readiness.delayWait != false)
            {
                readiness.reason = "DELAY_WAIT_ACTIVE";
                return readiness;
            }

            if (delayCount > 0)
            {
                readiness.reason = "EFFECT_DELAY_QUEUE_NON_EMPTY";
                return readiness;
            }

            if (readiness.targetSelecting)
            {
                readiness.reason = "TARGET_SELECTING_ACTIVE";
                return readiness;
            }

            if (readiness.stableMs < requiredStableMs || readiness.stableFrames < requiredStableFrames)
            {
                readiness.reason = "STATE_STABILIZING";
                return readiness;
            }

            readiness.ready = true;
            readiness.reason = "READY";
            return readiness;
        }

        internal static bool IsModalStateSafeForNormalAction(string modalState, out string blockReason)
        {
            if (string.Equals(modalState, "CLOSED", System.StringComparison.Ordinal))
            {
                blockReason = null;
                return true;
            }
            if (string.Equals(modalState, "OPEN", System.StringComparison.Ordinal))
            {
                blockReason = SkillModalReason;
                return false;
            }
            blockReason = "MODAL_STATE_UNKNOWN";
            return false;
        }

        private static string EvaluateSelectSkillModalState()
        {
            try
            {
                bool hasLiveUi = false;

                if (UIManager.NowActiveUI is SelectSkillList)
                {
                    SelectSkillList activeSsl = (SelectSkillList)UIManager.NowActiveUI;
                    if (activeSsl != null && !activeSsl.Destoryed)
                    {
                        hasLiveUi = true;
                    }
                }

                if (!hasLiveUi && UIManager.AllUI != null)
                {
                    for (int i = 0; i < UIManager.AllUI.Count; i++)
                    {
                        SelectSkillList ssl = UIManager.AllUI[i] as SelectSkillList;
                        if (ssl != null && !ssl.Destoryed)
                        {
                            hasLiveUi = true;
                            break;
                        }
                    }
                }

                if (!hasLiveUi)
                {
                    SelectSkillList[] found = UnityEngine.Object.FindObjectsOfType<SelectSkillList>();
                    if (found != null)
                    {
                        for (int i = 0; i < found.Length; i++)
                        {
                            if (found[i] != null && !found[i].Destoryed)
                            {
                                hasLiveUi = true;
                                break;
                            }
                        }
                    }
                }

                // CancelButton destroys the native window without clearing the static ButtonList.
                return hasLiveUi ? "OPEN" : "CLOSED";
            }
            catch (System.Exception)
            {
                return "UNKNOWN";
            }
        }
    }
}
