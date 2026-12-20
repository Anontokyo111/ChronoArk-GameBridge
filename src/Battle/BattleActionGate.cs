using System;
using System.Reflection;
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

        // BattleActWindow.On also drives the animator and calls WasteButton.Quit()
        // on a closed turn. Only read the fields used by its return paths.
        private static readonly FieldInfo windowOn = typeof(BattleActWindow).GetField("_On",
            BindingFlags.Instance | BindingFlags.NonPublic);

        internal static bool? ReadActionWindow(BattleSystem battle)
        {
            if (battle == null || battle.ActWindow == null) return null;
            var window = battle.ActWindow;
            if (!ReferenceEquals(BattleSystem.instance, battle) || battle.EnemyCheck ||
                battle.BattleEndBool || window.TurnEndFlag) return false;
            return windowOn == null ? null : windowOn.GetValue(window) as bool?;
        }

        internal static bool? ReadDelayWait(BattleSystem battle)
        {
            // DelayWait also reads a private flag. Check every dependency before its short circuits.
            var ui = UIManager.inst;
            if (battle == null || battle.ActWindow == null || ui == null || ui.TextDialogue == null ||
                battle.EffectDelays == null || battle.DialogueDelays == null ||
                battle.EffectDelaysAfter == null || battle.BattleWaitList == null) return null;
            return battle.DelayWait;
        }

        internal static bool PaidWaitAllowed(int count, int ap, bool hasLucyC)
        {
            return count <= 0 && ap >= 1 && !hasLucyC;
        }

        internal static bool CanPayForWait(BattleTeam team)
        {
            var run = PlayData.TSavedata;
            return team != null && run != null && run.Party != null &&
                PaidWaitAllowed(team.WaitCount, team.AP,
                    run.Party.Exists(c => c == null || c.KeyData == GameDataEditor.GDEItemKeys.Character_LucyC));
        }

        internal static bool IsBattleModalReason(ActionReadinessDto readiness)
        {
            return readiness != null && (readiness.reason == SkillModalReason ||
                readiness.reason == DialogueModalReason || readiness.reason == TutorialModalReason || readiness.reason == ItemModalReason);
        }
        private readonly Func<int> frameSource;
        private int lastObservedFrame;
        private string lastObservedHash;
        private float stableSinceRealtime;
        private int stableFrameCount;

        internal BattleActionGate() : this(() => Time.frameCount) { }

        internal BattleActionGate(Func<int> frameSource)
        {
            this.frameSource = frameSource;
        }

        internal void ResetStability()
        {
            lastObservedHash = null;
            stableSinceRealtime = 0f;
            stableFrameCount = 0;
        }

        internal ActionReadinessDto SampleStability(string hash, float now)
        {
            int frame = frameSource();
            if (!string.IsNullOrEmpty(hash) && hash == lastObservedHash)
            {
                if (frame != lastObservedFrame) stableFrameCount++;
            }
            else
            {
                lastObservedHash = hash;
                stableSinceRealtime = now;
                stableFrameCount = 1;
            }

            lastObservedFrame = frame;
            return new ActionReadinessDto
            {
                stableMs = (int)((now - stableSinceRealtime) * 1000f),
                stableFrames = stableFrameCount
            };
        }

        internal ActionReadinessDto Evaluate(BattleSystem battle, GameStateSnapshot snapshot, int requiredStableMs, int requiredStableFrames)
        {
            var readiness = SampleStability(snapshot != null ? snapshot.stateHash : null, Time.realtimeSinceStartup);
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
            readiness.actionWindow = ReadActionWindow(battle);

            // World commands acknowledge this exact popup, including while BattleEndBool is false.
            if (readiness.inBattle && WorldStateReader.ForegroundUnlock() != null)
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
            string modalState = EvaluateSelectSkillModalState(battle);
            bool hidden = modalState == "HIDDEN";
            if (hidden)
            {
                ResetStability();
                modalState = "UNKNOWN";
            }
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

            readiness.delayWait = ReadDelayWait(battle);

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
                readiness.reason = hidden ? "MODAL_SKILL_SELECT_HIDDEN" : modalBlockReason;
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

            // Publish the native AP route before action enumeration.
            if (snapshot.turnActions != null && snapshot.turnActions.waitCount <= 0 &&
                battle.ActWindow.Wait != null && battle.ActWindow.Wait.gameObject.activeInHierarchy &&
                CanPayForWait(battle.AllyTeam))
                snapshot.turnActions.canWait = true;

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

        internal static string SkillModalState(bool live, bool visible)
        {
            return visible ? "OPEN" : live ? "HIDDEN" : "CLOSED";
        }

        // A deactivated selector drops out of FindObjectsOfType and may temporarily
        // leave AllUI. Keep its identity until native destruction or battle replacement.
        private BattleSystem modalBattle;
        private readonly System.Collections.Generic.List<SelectSkillList> selectors =
            new System.Collections.Generic.List<SelectSkillList>();

        private void RememberSelector(SelectSkillList window)
        {
            if (window != null && !window.Destoryed && !selectors.Contains(window)) selectors.Add(window);
        }

        private string EvaluateSelectSkillModalState(BattleSystem battle)
        {
            try
            {
                if (!ReferenceEquals(modalBattle, battle))
                {
                    selectors.Clear();
                    modalBattle = battle;
                }
                selectors.RemoveAll(window => window == null || window.Destoryed);
                RememberSelector(UIManager.NowActiveUI as SelectSkillList);
                if (UIManager.AllUI != null)
                    foreach (var ui in UIManager.AllUI) RememberSelector(ui as SelectSkillList);

                // ButtonList can outlive CancelButton. Only live windows own the modal.
                var visible = WorldStateReader.FindActiveSelectSkillList();
                RememberSelector(visible);
                if (visible == null)
                    foreach (var window in UnityEngine.Object.FindObjectsOfType<SelectSkillList>())
                        RememberSelector(window);
                return SkillModalState(selectors.Count != 0, visible != null && visible.isActiveAndEnabled &&
                    (visible.ViewPort == null || visible.ViewPort.activeInHierarchy) &&
                    (visible.MainCanvasGroup == null || visible.MainCanvasGroup.alpha > 0 &&
                        visible.MainCanvasGroup.blocksRaycasts));
            }
            catch (System.Exception)
            {
                return "UNKNOWN";
            }
        }
    }
}
