using System;
using System.Collections.Generic;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Enumerates Action Validity (game rules) and Action Feasibility (current executability).
    /// Deliberately performs zero Action Value / heuristic scoring.
    /// Must only be called on the Unity main thread.
    /// </summary>
    internal sealed class ActionEnumerator
    {
        internal const string TargetModeSingleChar = "single_char";

        // BattleChar.Click checks the selected skill's extensions after IsSelect.
        // Mirror the four pure vetoes without invoking hover/click callbacks.
        internal static bool AllowsTargetClick(bool phoenix, int hp, List<Skill_Extended> extensions)
        {
            if (!phoenix || hp > 0 || extensions == null) return true;
            return !extensions.Exists(ext => ext is S_S4_King_P2Start_1 || ext is S_Queen_7 ||
                ext is S_ShadowPriest_12 || ext is S_ShadowPriest_3);
        }

        internal static bool TryReadTargetTypeKey(Skill skill, out string key)
        {
            key = null;
            if (!GameStateReader.CompleteExtensions(skill) || skill.MySkill == null ||
                skill.MySkill.Target == null || ReferenceEquals(skill.Master, null)) return false;
            key = skill.TargetTypeKey;
            return !string.IsNullOrEmpty(key);
        }

        internal static bool CanSelectTarget(BattleChar candidate, Skill skill)
        {
            Stat stats = GameStateReader.CachedStat(candidate);
            if (stats == null || stats.Vanish || skill == null || skill.MySkill == null ||
                ReferenceEquals(skill.Master, null) || skill.Master.Info == null || skill.AllExtendeds == null) return false;
            string type;
            if (!TryReadTargetTypeKey(skill, out type)) return false;
            bool same = skill.Master.Info.Ally == candidate.Info.Ally;
            bool other = !ReferenceEquals(candidate, skill.Master);
            bool allowed;
            if (type == GDEItemKeys.s_targettype_deathally)
                allowed = other && candidate.Info.Incapacitated;
            else if (candidate.IsDead) return false;
            else if (type == GDEItemKeys.s_targettype_self) allowed = ReferenceEquals(skill.Master.Info, candidate.Info);
            else if (type == GDEItemKeys.s_targettype_all) allowed = true;
            else if (type == GDEItemKeys.s_targettype_all_ally || type == GDEItemKeys.s_targettype_ally) allowed = same;
            else if (type == GDEItemKeys.s_targettype_otherally) allowed = same && other;
            else if (type == GDEItemKeys.s_targettype_all_enemy || type == GDEItemKeys.s_targettype_random_enemy) allowed = !same;
            else if (type == GDEItemKeys.s_targettype_all_onetarget) allowed = same || EnemyTarget(candidate, skill, stats);
            else allowed = !same && (type == GDEItemKeys.s_targettype_enemy ||
                type == GDEItemKeys.s_targettype_enemy_PlusRandom) && EnemyTarget(candidate, skill, stats);
            if (!allowed) return false;
            foreach (Skill_Extended ext in skill.AllExtendeds)
                if (!ExtensionAllows(ext, candidate)) return false;
            bool phoenix = candidate.Info != null && candidate.Info.KeyData == GDEItemKeys.Character_Phoenix;
            return AllowsTargetClick(phoenix, phoenix ? candidate.HP : 0, skill.AllExtendeds);
        }

        // Mirror TargetSelectCheck without native interface dispatch or team cache refresh.
        private static bool EnemyTarget(BattleChar candidate, Skill skill, Stat stats)
        {
            if (skill.ForceAction) return true;
            var enemy = candidate as BattleEnemy;
            if (ReferenceEquals(enemy, null)) return false;
            var team = enemy.MyTeam ?? (ReferenceEquals(BattleSystem.instance, null) ? null : BattleSystem.instance.EnemyTeam);
            var enemies = GameStateReader.LivingEnemies(team);
            bool taunt = GameStateReader.HasTaunt(enemy);
            foreach (Skill_Extended ext in skill.AllExtendeds)
            {
                if (ext is Extended_SilverStein_0)
                    return !taunt || !enemies.Exists(e => !GameStateReader.HasTaunt(e));
                if (ext is IP_ForceEnemyTargetSelect) return false;
            }
            if (taunt || stats.IgnoreTaunt_EnemySelf || GameStateReader.IgnoresTaunt(skill)) return true;
            if (team == null || team.Chars == null) return false;
            if (!enemies.Exists(GameStateReader.HasTaunt)) return true;
            // GetBuffs dereferences each entry and the tag of each debuff.
            if (enemy.Buffs == null || enemy.Buffs.Exists(b => !GameStateReader.CompleteBuff(b) ||
                (b.BuffData.Debuff && b.BuffData.BuffTag == null))) return false;
            if (skill.AllExtendeds.Exists(e => e is S_Hein_9) &&
                (enemy.GetBuffs(BattleChar.GETBUFFTYPE.DEBUFF, false, false).Count > 0 ||
                (stats.maxhp > 0 && enemy.Info.Hp <= stats.maxhp * 0.5f))) return true;
            return skill.Master.Buffs != null && skill.Master.Buffs.Exists(b => b is B_Control_11_T && !b.DestroyBuff)
                && (enemy.Buffs.Exists(b => b != null && !b.DestroyBuff && b.BuffData != null &&
                    b.BuffData.Key == GDEItemKeys.Buff_B_Control_P) ||
                    enemy.GetBuffs(BattleChar.GETBUFFTYPE.CC, false, false).Count > 0);
        }

        internal static bool ExtensionAllows(Skill_Extended ext, BattleChar target)
        {
            if (ext == null) return false;
            var method = ext.GetType().GetMethod("TargetSelectExcept", new[] { typeof(BattleChar) });
            if (method == null) return false;
            Type rule = method.DeclaringType;
            if (rule == typeof(Skill_Extended)) return true;
            if (rule == typeof(S_Shiranui_0)) return target.Info.KeyData != GDEItemKeys.Character_AllyDoll;
            if (rule == typeof(S_Shiranui_BonusBase))
            {
                if (((S_Shiranui_BonusBase)ext).isRelicSkill || target.Info.KeyData != GDEItemKeys.Character_AllyDoll)
                    return true;
                var difficulty = GameStateReader.ReadDifficulty(SaveManager.savemanager);
                return difficulty.HasValue && difficulty.Value != 2;
            }
            if (rule == typeof(S_Story_Witch_P_0))
            {
                var battle = BattleSystem.instance;
                bool? open = BattleActionGate.ReadActionWindow(battle);
                return open == false || (open == true && battle.TurnNum < 3 && target.Info.KeyData == GDEItemKeys.Character_Lian);
            }
            if (rule == typeof(TutorialFastheal)) return TutorialAllows(BattleSystem.instance, target);
            if (rule == typeof(S_Momori_1)) return !(target is BattleEnemy) || GameStateReader.HasTaunt((BattleEnemy)target);
            if (rule == typeof(S_Queen_11)) return target.GetBuffs(BattleChar.GETBUFFTYPE.DEBUFF, false, false).Count != 0;
            if (rule == typeof(S_LBossFirst_LucySwordremove)) return target.Info.KeyData == GDEItemKeys.Enemy_LBossFirst_Summons_0;
            if (rule == typeof(S_LbossFirst_NextPhase_Lucy) || rule == typeof(S_LBossFirst_Phase3_LastAttack))
                return target.Info.KeyData == GDEItemKeys.Enemy_LBossFirst;
            string role = rule == typeof(S_Potion_Battle) ? GDEItemKeys.CharRole_Role_DPS :
                rule == typeof(S_Potion_Healer) ? GDEItemKeys.CharRole_Role_Support :
                rule == typeof(S_Potion_Tanker) ? GDEItemKeys.CharRole_Role_Tank : null;
            return role != null && target.Info.GetData != null && target.Info.GetData.Role != null &&
                target.Info.GetData.Role.Key == role;
        }

        private static bool TutorialAllows(BattleSystem battle, BattleChar target)
        {
            if (battle == null || battle.BattleExtended == null || battle.BattleExtended.Count == 0 ||
                battle.AllyTeam == null || battle.AllyTeam.Chars == null) return false;
            var tutorial = battle.BattleExtended[0] as Queue_TutorialBattle1;
            if (tutorial == null) return false;
            int index = 0;
            foreach (var ally in battle.AllyTeam.Chars)
            {
                if (ally == null || ally.Info == null) return false;
                if (ally.IsDead) continue;
                var stats = GameStateReader.CachedStat(ally);
                if (stats == null) return false;
                if (stats.Vanish) continue;
                if (ReferenceEquals(ally, target))
                    return tutorial.Fasthealflag == 0 ? index != 1 && index != 2 :
                        tutorial.Fasthealflag != 1 || (index != 0 && index != 2);
                index++;
            }
            return false;
        }

        internal const string TargetModeNoTargetImmediate = "no_target_immediate";
        internal const string TargetModeNoTargetConfirm = "no_target_confirm";
        internal const string TargetModeSingleHandCard = "single_hand_card";
        internal const string TargetModeAllHandCards = "all_hand_cards";
        internal const string TargetModeUnsupported = "unsupported";
        internal const string ObserverDegraded = "BATTLE_OBSERVER_DEGRADED";

        // Only ordinary counting plays have an independent, synchronous HasNewCardCast
        // witness. Scripted victories and hand-target plays require BOUND_SKILL_USED.
        internal static bool CanObservePlay(BattleSystem battle, GameStateSnapshot state, Skill skill,
            string targetMode, bool observerReady)
        {
            return observerReady || (targetMode != TargetModeSingleHandCard && battle.CastSkills != null &&
                !BattleTerminalSettlement.UsesScriptedVictory(state.victoryQueue) &&
                GameStateReader.CompleteExtensions(skill) && !BattleTerminalSettlement.RequiresRefusalObserver(skill.Master) &&
                skill.Counting > 0);
        }

        private readonly BattleEntityRegistry registry;

        internal ActionEnumerator(BattleEntityRegistry registry)
        {
            this.registry = registry;
        }

        internal AvailableActionsDto Enumerate(
            BattleSystem battle,
            GameStateSnapshot snapshot,
            ActionReadinessDto readiness,
            ModalSelectionDto modal = null)
        {
            var result = new AvailableActionsDto
            {
                battleId = snapshot != null ? snapshot.battleId : null,
                sequence = snapshot != null ? snapshot.sequence : 0,
                stateHash = snapshot != null ? snapshot.stateHash : null,
                ready = readiness != null && readiness.ready,
                readinessReason = readiness != null ? readiness.reason : "UNKNOWN"
            };

            if (snapshot != null && snapshot.swapCandidates != null)
            {
                foreach (HandSwapCandidateDto candidate in snapshot.swapCandidates)
                {
                    HandSwapCandidateDto swap = candidate.Clone();
                    if (!result.ready)
                    {
                        swap.enabled = false;
                        swap.blockedReason = result.readinessReason ?? "NOT_READY";
                    }
                    result.swaps.Add(swap);
                }
            }

            if (battle == null || snapshot == null || !snapshot.inBattle || snapshot.status != "battle" ||
                result.readinessReason == BattleActionGate.BattleFinishingReason)
            {
                result.canEndTurn = false;
                result.endTurnBlockedReason = result.readinessReason;
                if (result.readinessReason == BattleActionGate.BattleFinishingReason)
                    result.waitBlockedReason = result.readinessReason;
                return result;
            }

            if (battle.CantTurnEnd)
            {
                result.canEndTurn = false;
                result.endTurnBlockedReason = "CANT_TURN_END";
            }
            else if (!result.ready)
            {
                result.canEndTurn = false;
                result.endTurnBlockedReason = result.readinessReason;
            }
            else
            {
                result.canEndTurn = true;
                result.endTurnBlockedReason = null;
            }

            if (!result.ready)
            {
                result.canWait = false;
                result.waitBlockedReason = result.readinessReason;
            }
            else if (snapshot.turnActions == null || !snapshot.turnActions.canWait)
            {
                result.canWait = false;
                result.waitBlockedReason = (snapshot.turnActions != null && snapshot.turnActions.waitCount <= 0)
                    ? "WAIT_COUNT_EXHAUSTED"
                    : "WAIT_BUTTON_UNAVAILABLE";
            }
            else
            {
                result.canWait = true;
                result.waitBlockedReason = null;
            }

            if (snapshot.battleItems != null)
            {
                AddBattleItemActions(result, battle, snapshot, snapshot.battleItems.active, "active");
                AddBattleItemActions(result, battle, snapshot, snapshot.battleItems.inventory, "inventory");
            }

            BattleTeam allyTeam = battle.AllyTeam;
            if (allyTeam == null || allyTeam.Skills == null)
            {
                return result;
            }

            List<BattleChar> allCandidates = CollectTargetCandidates(battle);
            AddCardActions(result, battle, snapshot, allCandidates, BattleTerminalSettlement.Health().ready);

            // Enumerate Fixed Abilities (Phase 1)
            if (allyTeam.Chars != null)
            {
                for (int i = 0; i < allyTeam.Chars.Count; i++)
                {
                    BattleAlly ally = allyTeam.Chars[i] as BattleAlly;
                    if (ally == null || ally.Info == null || ally.Dummy || ally.IsDead) continue;
                    AvailableFixedAbilityDto fixedAction = EvaluateFixedAbility(snapshot, ally, result.ready, result.readinessReason, allCandidates);
                    if (fixedAction != null)
                    {
                        result.fixedAbilities.Add(fixedAction);
                    }
                }
            }

            if (modal != null && modal.optionsComplete && modal.unreadableOptionCount == 0 && modal.options != null)
            {
                for (int i = 0; i < modal.options.Count; i++)
                {
                    result.modalActions.Add(modal.options[i].Clone());
                }
            }

            return result;
        }

        internal static HandSwapCandidateDto EvaluateHandSwap(BattleTeam team, Skill skill, HandCardDto card)
        {
            SkillButton button = skill != null ? skill.MyButton : null;
            BattleChar owner = skill != null ? skill.Master : null;
            Stat ownerStat = GameStateReader.CachedStat(owner);
            string blockedReason = null;
            if (team.DiscardCount <= 0)
                blockedReason = "EXCHANGE_COUNT_EXHAUSTED";
            // SkillButton.Update already folds BasicSkill and NoExchange into CanWaste.
            // For a masked row only the public control may supply that restriction.
            else if (!GameStateReader.CompleteHandSkill(skill) || button == null || !ReferenceEquals(button.Myskill, skill) || !SwapButtonReady(button) ||
                !ReferenceEquals(skill.MyTeam, team) || (!card.masked && (skill.BasicSkill || skill.NoExchange)) ||
                owner == null || owner.IsDead || ownerStat == null)
                blockedReason = "CARD_CANNOT_BE_EXCHANGED";

            // SkillButton.Update uses the same conditions to render the discard-only icon.
            bool skipsReplacement = skill != null && (skill.IsWaste || skill.isExcept || (ownerStat != null && ownerStat.Stun));
            return new HandSwapCandidateDto
            {
                cardInstanceId = card.instanceId,
                enabled = blockedReason == null,
                blockedReason = card.masked && blockedReason != null && team.DiscardCount > 0
                    ? "CARD_MASKED_OR_BUTTON_NOT_READY" : blockedReason,
                discardOnly = !card.masked && ownerStat != null ? (bool?)skipsReplacement : null,
                skipsReplacement = skipsReplacement
            };
        }

        internal void AddCardActions(AvailableActionsDto actions, BattleSystem battle, GameStateSnapshot snapshot,
            List<BattleChar> candidates, bool observerReady)
        {
            var skills = battle.AllyTeam.Skills;
            for (int i = 0; i < skills.Count; i++)
            {
                Skill skill = skills[i];
                HandCardDto card = snapshot.hand != null && i < snapshot.hand.Count ? snapshot.hand[i] : null;
                var action = EvaluateCard(battle, snapshot.hand, skill, card, i,
                    actions.ready, actions.readinessReason, candidates);
                if (action.feasible && !CanObservePlay(battle, snapshot, skill, action.targetMode, observerReady))
                {
                    action.feasible = false;
                    action.blockedReason = ObserverDegraded;
                }
                actions.cards.Add(action);
            }
        }

        private static bool SwapButtonReady(SkillButton button)
        {
            return button.isActiveAndEnabled && button.CanWaste && !button.AlreadyWasted &&
                !button.CharStatView && !button.IsNowCasting && button.MainAni != null &&
                button.WasteButton != null && button.transform.parent != null;
        }

        internal static bool IsModalSkillOptionSelectable(Skill skill, bool allowNullButton)
        {
            if (skill == null) return false;
            SkillButton button = skill.MyButton;
            if (button == null) return allowNullButton;
            return button.ClickDelegate != null ? NativeModalButtonTermsPass(skill) : button.interactable;
        }

        internal static bool IsLiveModalSkillOptionSelectable(Skill skill, SelectSkillList ui)
        {
            SkillButton button = skill != null ? skill.MyButton : null;
            bool boundToPanel = button != null && button.isActiveAndEnabled
                && ReferenceEquals(button.Myskill, skill) && ui != null && !ui.Destoryed && !ui.Hide
                && ui.gameObject.activeInHierarchy && ui.Align != null && button.transform.IsChildOf(ui.Align.transform);
            // SelectSkillList installs ClickDelegate on each option. That Click branch checks
            // ButtonSelectTerms(), independently of hand AP, button.interactable, or card masking.
            return CanInvokeModalChoice(boundToPanel, button != null && button.ClickDelegate != null,
                () => NativeModalButtonTermsPass(skill));
        }

        internal static bool CanInvokeModalChoice(bool boundToVisiblePanel, bool hasClickDelegate, Func<bool> readNativeTerms)
        {
            return boundToVisiblePanel && hasClickDelegate && readNativeTerms();
        }

        private static bool NativeModalButtonTermsPass(Skill skill)
        {
            if (skill.AllExtendeds != null)
            {
                foreach (Skill_Extended extension in skill.AllExtendeds)
                    if (extension != null && !extension.ButtonSelectTerms()) return false;
            }
            return true;
        }

        internal ModalSelectionDto EnumerateModalSelection(ActionReadinessDto readiness)
        {
            if (readiness != null && (!readiness.inBattle || readiness.reason == "BATTLE_INITIALIZING" ||
                readiness.reason == BattleActionGate.BattleFinishingReason ||
                readiness.reason == "GAME_PAUSED" || readiness.reason == "CHAR_STAT_UI_OPEN"))
                return null;

            if (readiness != null && (readiness.reason == BattleActionGate.DialogueModalReason ||
                readiness.reason == BattleActionGate.TutorialModalReason || readiness.reason == BattleActionGate.ItemModalReason))
            {
                Action unused;
                return BattleModalInteraction.Read(BattleModalInteraction.Find(), registry, null, out unused);
            }

            bool modalOpen = readiness != null && (readiness.modalState == "OPEN" || readiness.selectSkillModalOpen || readiness.reason == "MODAL_SKILL_SELECT_OPEN");
            if (!modalOpen)
            {
                if (readiness != null && readiness.modalState == "CLOSED")
                {
                    registry.ClearModalSession();
                }
                return null;
            }

            SelectSkillList ui = WorldStateReader.FindActiveSelectSkillList();
            string prompt = ui != null && ui.Text != null && ui.Text.isActiveAndEnabled
                ? WorldStateReader.Clean(ui.Text.text) : null;
            // The native click handler can clear ButtonList after a delegate opens another panel.
            List<Skill> list = WorldStateReader.ReadWorldSkillOptions(ui);
            if (list == null || list.Count == 0)
            {
                // A live panel can exist before its rows are readable.
                string unkSess;
                int unkRev;
                registry.SyncModalSession("EMPTY_OR_NULL_BUTTON_LIST", out unkSess, out unkRev, ui);
                return new ModalSelectionDto
                {
                    modalSessionId = unkSess,
                    modalRevision = unkRev,
                    modalType = readiness.modalType ?? "SelectSkillList",
                    prompt = prompt,
                    canCancel = false,
                    optionsComplete = false,
                    rawOptionCount = 0,
                    unreadableOptionCount = 1,
                    options = new List<ModalOptionDto>()
                };
            }

            bool canCancel = ui != null && !ui.DisableBack && ui.BackUI != null
                && ui.BackUI.isActiveAndEnabled && ui.BackUI.IsInteractable();

            var fp = new System.Text.StringBuilder(128);
            var options = new List<ModalOptionDto>(list.Count);
            int rawOptionCount = list.Count;
            int unreadableCount = 0;
            for (int i = 0; i < list.Count; i++)
            {
                try
                {
                    Skill sk = list[i];
                    if (sk == null || sk.MySkill == null)
                    {
                        unreadableCount++;
                        fp.Append(i).Append(":UNREADABLE|");
                        continue;
                    }
                    int instId = registry.GetOrAssignSkillId(sk);
                    if (instId <= 0)
                    {
                        unreadableCount++;
                        fp.Append(i).Append(":UNREADABLE|");
                        continue;
                    }
                    string optId = "opt_" + instId;
                    fp.Append(i).Append(':').Append(optId).Append(':').Append(sk.MySkill.Key ?? string.Empty).Append('|');
                    options.Add(new ModalOptionDto
                    {
                        optionId = optId,
                        optionIndex = i,
                        key = sk.MySkill.Key,
                        name = sk.MySkill.Name,
                        owner = (sk.Master != null && sk.Master.Info != null) ? sk.Master.Info.Name : null,
                        cost = sk._AP,
                        interactable = IsLiveModalSkillOptionSelectable(sk, ui)
                    });
                }
                catch (Exception)
                {
                    unreadableCount++;
                    fp.Append(i).Append(":UNREADABLE|");
                }
            }

            if (options.Count == 0 && unreadableCount == 0)
            {
                registry.ClearModalSession();
                return null;
            }

            string sessionId;
            int revision;
            registry.SyncModalSession(fp.ToString(), out sessionId, out revision, ui);

            return new ModalSelectionDto
            {
                modalSessionId = sessionId,
                modalRevision = revision,
                modalType = readiness.modalType ?? "SelectSkillList",
                prompt = prompt,
                canCancel = canCancel,
                optionsComplete = (unreadableCount == 0 && options.Count == rawOptionCount),
                rawOptionCount = rawOptionCount,
                unreadableOptionCount = unreadableCount,
                options = options
            };
        }

        internal static string FixedUnavailableReason(FixedAbilityDto ability)
        {
            if (ability != null && ability.spentForBattle == true) return "FIXED_ABILITY_SPENT_FOR_BATTLE";
            if (ability != null && ability.usedThisTurn) return "FIXED_ABILITY_USED_THIS_TURN";
            return "FIXED_ABILITY_NOT_INTERACTABLE";
        }

        internal AvailableFixedAbilityDto EvaluateFixedAbility(
            GameStateSnapshot snapshot,
            BattleAlly ally,
            bool gateReady,
            string gateReason,
            List<BattleChar> allCandidates, Func<BasicSkill, bool> buttonActive = null)
        {
            BasicSkill btn = ally.MyBasicSkill;
            Skill sk = GameStateReader.VisibleFixedSkill(btn, buttonActive);
            if (sk == null) return null;

            string actorId;
            if (!registry.TryGetActorId(ally, out actorId)) return null;
            var actor = snapshot.allies.Find(a => a.id == actorId);

            string targetTypeKey;
            string targetMode = TryReadTargetTypeKey(sk, out targetTypeKey) && sk.Master.Info != null
                ? ClassifyTargetMode(targetTypeKey) : TargetModeUnsupported;

            var dto = new AvailableFixedAbilityDto
            {
                actorId = actorId,
                actorName = ally.Info != null ? ally.Info.Name : actorId,
                skillKey = sk.MySkill.Key,
                name = sk.MySkill.Name,
                cost = actor != null && actor.fixedAbility != null ? actor.fixedAbility.cost : null,
                cooldown = btn.CoolDownNum,
                targetTypeKey = targetTypeKey,
                targetMode = targetMode,
                supported = targetMode != TargetModeUnsupported,
                requiresTarget = targetMode == TargetModeSingleChar
            };

            if (!dto.supported)
            {
                dto.valid = false;
                dto.feasible = false;
                dto.blockedReason = "UNSUPPORTED_TARGET_TYPE:" + (targetTypeKey ?? "null");
                return dto;
            }

            if (targetMode == TargetModeSingleChar || targetMode == TargetModeNoTargetConfirm)
            {
                for (int i = 0; i < allCandidates.Count; i++)
                {
                    BattleChar candidate = allCandidates[i];
                    if (candidate == null || candidate.Dummy) continue;
                    bool selectable = false;
                    try { selectable = CanSelectTarget(candidate, sk); } catch (Exception) { }
                    if (selectable)
                    {
                        string tid;
                        if (registry.TryGetActorId(candidate, out tid))
                        {
                            dto.validTargetIds.Add(tid);
                            AddDirectDamageImmunity(sk, candidate, tid, ref dto.directDamageImmuneTargetIds);
                        }
                    }
                }
            }

            if ((targetMode == TargetModeSingleChar || targetMode == TargetModeNoTargetConfirm)
                && dto.validTargetIds.Count == 0)
            {
                dto.valid = false;
                dto.feasible = false;
                dto.blockedReason = "NO_VALID_TARGETS";
                return dto;
            }

            if (btn.InActive || !btn.interactable)
            {
                dto.valid = false;
                dto.feasible = false;
                dto.blockedReason = FixedUnavailableReason(actor != null ? actor.fixedAbility : null);
                return dto;
            }

            dto.valid = true;
            if (!gateReady)
            {
                dto.feasible = false;
                dto.blockedReason = gateReason;
                return dto;
            }

            if (BattleTerminalSettlement.RequiresRefusalObserver(ally) && !BattleTerminalSettlement.Health().ready)
            {
                dto.feasible = false;
                dto.blockedReason = ObserverDegraded;
                return dto;
            }

            dto.feasible = true;
            dto.blockedReason = null;
            return dto;
        }

        internal AvailableCardActionDto EvaluateCard(
            BattleSystem battle, List<HandCardDto> hand,
            Skill skill,
            HandCardDto cardDto,
            int handIndex,
            bool gateReady,
            string gateReason,
            List<BattleChar> allCandidates, Func<SkillButton, bool> buttonActive = null)
        {
            bool visible = cardDto != null && !cardDto.masked;
            var action = new AvailableCardActionDto
            {
                cardInstanceId = cardDto != null ? cardDto.instanceId : 0,
                handIndex = handIndex,
                key = visible ? cardDto.key : null,
                name = visible ? cardDto.name : null,
                owner = visible ? cardDto.owner : null,
                displayedCost = visible ? cardDto.displayedCost : null,
                masked = !visible
            };

            if (action.masked)
            {
                action.valid = false;
                action.feasible = false;
                action.supported = false;
                action.targetMode = TargetModeUnsupported;
                action.blockedReason = "CARD_MASKED_OR_BUTTON_NOT_READY";
                action.unsupportedReason = "CARD_MASKED";
                return action;
            }

            if (skill == null || skill.MySkill == null)
            {
                action.valid = false;
                action.feasible = false;
                action.supported = false;
                action.targetMode = TargetModeUnsupported;
                action.blockedReason = "SKILL_NULL";
                action.unsupportedReason = "SKILL_NULL";
                return action;
            }

            SkillButton button = skill.MyButton;
            if (button == null || !ReferenceEquals(skill, button.Myskill))
            {
                action.valid = false;
                action.feasible = false;
                action.supported = false;
                action.targetMode = TargetModeUnsupported;
                action.blockedReason = "BUTTON_UNAVAILABLE";
                action.unsupportedReason = "BUTTON_UNAVAILABLE";
                return action;
            }

            if (button.ClickDelegate != null)
            {
                action.valid = false;
                action.feasible = false;
                action.supported = false;
                action.targetMode = TargetModeUnsupported;
                action.blockedReason = "MODAL_CLICK_DELEGATE_ACTIVE";
                action.unsupportedReason = "CLICK_DELEGATE_UNSUPPORTED_IN_V1";
                return action;
            }

            string targetTypeKey;
            action.targetMode = TryReadTargetTypeKey(skill, out targetTypeKey)
                ? CardTargetMode(skill.MySkill, targetTypeKey) : TargetModeUnsupported;
            action.targetTypeKey = targetTypeKey;

            if (action.targetMode == TargetModeUnsupported)
            {
                action.valid = false;
                action.feasible = false;
                action.supported = false;
                action.unsupportedReason = "UNSUPPORTED_TARGET_TYPE:" + (targetTypeKey ?? "null");
                action.blockedReason = action.unsupportedReason;
                return action;
            }

            action.supported = true;
            action.requiresTarget = action.targetMode == TargetModeSingleChar || action.targetMode == TargetModeSingleHandCard;
            if (action.targetMode == TargetModeSingleHandCard)
            {
                action.candidateCardInstanceIds = new List<int>();
                foreach (var candidate in hand)
                {
                    Skill native;
                    if (candidate != null && !candidate.masked && registry.TryResolveSkill(candidate.instanceId, out native)
                        && CanAccelerate(battle, skill, native, buttonActive))
                        action.candidateCardInstanceIds.Add(candidate.instanceId);
                }
                if (action.candidateCardInstanceIds.Count == 0)
                {
                    action.blockedReason = "NO_VALID_TARGETS";
                    return action;
                }
            }

            // Use the same target checks as the final dispatch.
            if (action.targetMode == TargetModeSingleChar || action.targetMode == TargetModeNoTargetConfirm)
            {
                for (int i = 0; i < allCandidates.Count; i++)
                {
                    BattleChar candidate = allCandidates[i];
                    if (candidate == null || candidate.Dummy) continue;
                    bool selectable = false;
                    try
                    {
                        selectable = CanSelectTarget(candidate, skill);
                    }
                    catch (Exception)
                    {
                        selectable = false;
                    }

                    if (selectable)
                    {
                        string actorId;
                        if (registry.TryGetActorId(candidate, out actorId))
                        {
                            action.validTargetIds.Add(actorId);
                            AddDirectDamageImmunity(skill, candidate, actorId, ref action.directDamageImmuneTargetIds);
                        }
                    }
                }
            }

            // Action Validity: rule-level checks (target availability + game's own button.interactable).
            if ((action.targetMode == TargetModeSingleChar || action.targetMode == TargetModeNoTargetConfirm)
                && action.validTargetIds.Count == 0)
            {
                action.valid = false;
                action.feasible = false;
                action.blockedReason = "NO_VALID_TARGETS";
                return action;
            }

            if (skill.Master == null || skill.Master.Dummy)
            {
                action.valid = false;
                action.feasible = false;
                action.blockedReason = "INVALID_SKILL_MASTER";
                return action;
            }

            if (button.IsNowCasting)
            {
                action.valid = false;
                action.feasible = false;
                action.blockedReason = "SKILL_ALREADY_CASTING";
                return action;
            }

            if (!button.interactable)
            {
                action.valid = false;
                action.feasible = false;
                action.blockedReason = DiagnoseUnplayableReason(battle, skill, action.displayedCost);
                return action;
            }

            action.valid = true;

            // Action Feasibility: requires global battle gate readiness.
            if (!gateReady)
            {
                action.feasible = false;
                action.blockedReason = gateReason;
                return action;
            }

            action.feasible = true;
            action.blockedReason = null;
            return action;
        }

        private void AddBattleItemActions(AvailableActionsDto actions, BattleSystem battle, GameStateSnapshot snapshot,
            List<BattleItemDto> items, string source)
        {
            if (items == null) return;
            foreach (BattleItemDto item in items)
            {
                string targetMode = ClassifyBattleItemTargetMode(item.targetTypeKey);
                string blockedReason = item.blockedReason;
                if (blockedReason == null && targetMode == TargetModeUnsupported)
                    blockedReason = "UNSUPPORTED_BATTLE_ITEM_TARGET";
                var action = new AvailableBattleItemDto
                {
                    itemSource = source,
                    itemIndex = item.itemIndex,
                    instanceId = item.instanceId,
                    key = item.key,
                    name = item.name,
                    description = item.description,
                    identified = item.identified,
                    kind = item.kind,
                    targetMode = targetMode,
                    valid = blockedReason == null,
                    feasible = blockedReason == null && actions.ready,
                    blockedReason = blockedReason ?? (actions.ready ? null : actions.readinessReason)
                };
                // Skill.Init/CloneSkill consume RNG and can run extension callbacks.
                // Keep preview read-only and apply the shipped card predicate to the live hand.
                if (action.valid && targetMode == TargetModeSingleChar)
                {
                    foreach (BattleChar candidate in CollectTargetCandidates(battle))
                    {
                        string actorId;
                        if (IsBattleItemActorCandidate(candidate, item.targetTypeKey, item.requiredTargetRole)
                            && registry.TryGetActorId(candidate, out actorId))
                            action.candidateTargetActorIds.Add(actorId);
                    }
                    if (action.candidateTargetActorIds.Count == 0)
                    {
                        action.valid = false;
                        action.feasible = false;
                        action.blockedReason = "NO_VALID_TARGETS";
                    }
                }
                if (action.valid && (targetMode == TargetModeSingleHandCard || targetMode == TargetModeAllHandCards))
                {
                    if (snapshot.hand != null)
                    {
                        foreach (HandCardDto card in snapshot.hand)
                        {
                            Skill native;
                            if (card != null && !card.masked && registry.TryResolveSkill(card.instanceId, out native)
                                && battle.AllyTeam.Skills.Contains(native) && IsBattleItemCardTarget(item.key, native))
                                action.candidateCardInstanceIds.Add(card.instanceId);
                        }
                    }
                    if (action.candidateCardInstanceIds.Count == 0)
                    {
                        action.valid = false;
                        action.feasible = false;
                        action.blockedReason = "NO_VALID_TARGETS";
                    }
                }
                actions.battleItems.Add(action);
            }
        }

        internal static bool IsBattleItemCardTarget(string itemKey, Skill card)
        {
            return IsHandTargetButton(card)
                && IsBattleItemCardEligible(itemKey, card.Master.IsLucy, card.MySkill != null && card.MySkill.Rare);
        }

        // Unity's native Behaviour getter is unavailable in the offline CLR.
        private static readonly Func<SkillButton, bool> NativeButtonActive = button => button.isActiveAndEnabled;

        private static bool IsHandTargetButton(Skill card, Func<SkillButton, bool> buttonActive = null)
        {
            return card != null && card.Master != null && !card.Master.Dummy && !card.BasicSkill
                && card.MyButton != null && ReferenceEquals(card.MyButton.Myskill, card)
                && (buttonActive ?? NativeButtonActive)(card.MyButton)
                && !card.MyButton.IsNowCasting && card.MyButton.ClickDelegate == null;
        }

        internal static bool IsBattleItemCardEligible(string itemKey, bool isLucy, bool rare)
        {
            // Potion_Clone is the only shipped potion with skill/allskill targeting.
            // S_Potion_Clone.SkillTargetSelectExcept excludes Lucy and rare cards.
            return itemKey != GDEItemKeys.Item_Potions_Potion_Clone || (!isLucy && !rare);
        }

        internal static bool IsBattleItemActorCandidate(BattleChar actor, string targetKey, string requiredRole)
        {
            if (GameStateReader.CachedStat(actor) == null || actor.Info.G_get_stat.Vanish) return false;
            if (requiredRole != null && (actor.Info.GetData == null || actor.Info.GetData.Role == null
                || actor.Info.GetData.Role.Key != requiredRole)) return false;
            if (targetKey == GDEItemKeys.s_targettype_deathally) return actor.Info.Ally && actor.Info.Incapacitated;
            if (actor.IsDead) return false;
            if (targetKey == GDEItemKeys.s_targettype_all_onetarget) return true;
            return actor.Info.Ally == (targetKey == GDEItemKeys.s_targettype_ally || targetKey == GDEItemKeys.s_targettype_otherally);
        }

        internal static string GetBattlePotionTargetRole(string skillKey)
        {
            // Installed TargetSelectExcept implementations for the three role-specific potions.
            if (skillKey == GDEItemKeys.Skill_S_Potion_Battle) return GDEItemKeys.CharRole_Role_DPS;
            if (skillKey == GDEItemKeys.Skill_S_Potion_Healer) return GDEItemKeys.CharRole_Role_Support;
            if (skillKey == GDEItemKeys.Skill_S_Potion_Tanker) return GDEItemKeys.CharRole_Role_Tank;
            return null;
        }

        internal static string CardTargetMode(GDESkillData definition, string type)
        {
            // ShallowClone assigns a new GUID to Key. CloneSkill preserves the definition in KeyID.
            return CardTargetMode(string.IsNullOrEmpty(definition.KeyID) ? definition.Key : definition.KeyID, type);
        }

        internal static string CardTargetMode(string key, string type)
        {
            if (key == GDEItemKeys.Skill_S_Lucy_0 || key == GDEItemKeys.Skill_S_Lucy_0_Plus)
                return type == GDEItemKeys.s_targettype_skill ? TargetModeSingleHandCard : TargetModeUnsupported;
            return ClassifyTargetMode(type);
        }

        internal static bool CanAccelerate(BattleSystem battle, Skill source, Skill target,
            Func<SkillButton, bool> buttonActive = null)
        {
            string key;
            return TryReadTargetTypeKey(source, out key) && source.Master.IsLucy
                && CardTargetMode(source.MySkill, key) == TargetModeSingleHandCard
                && source.MySkill.Target != null && source.MySkill.Target.Key == GDEItemKeys.s_targettype_skill
                && source.Counting == 0 && target != null && !ReferenceEquals(source, target)
                && battle.AllyTeam.Skills.Contains(target) && IsHandTargetButton(target, buttonActive)
                && !battle.SkillTargetReturn(source, target);
        }

        internal static string ClassifyBattleItemTargetMode(string key)
        {
            if (key == GDEItemKeys.s_targettype_skill) return TargetModeSingleHandCard;
            if (key == GDEItemKeys.s_targettype_allskill) return TargetModeAllHandCards;
            return ClassifyTargetMode(key);
        }

        // These two displayed icons both describe damage immunity. The second
        // is "King's Will", not an icon named "Invincible". Do not expose
        // generic hidden invincibility flags or infer future phase changes.
        internal static bool KingDamageImmunity(Type type, bool visible, bool removed)
        {
            return visible && !removed &&
                (type == typeof(B_S4_King_P1_Half) || type == typeof(B_S4_King_P2Start_S));
        }

        private static bool VisibleKingImmunity(Buff buff)
        {
            return buff != null && KingDamageImmunity(buff.GetType(), GameStateReader.StatusVisible(buff), buff.DestroyBuff);
        }

        private static void AddDirectDamageImmunity(Skill skill, BattleChar target, string id, ref List<string> immuneTargets)
        {
            BattleChar source = skill.Master;
            if (target.Buffs == null) return;
            // Heavy Armor is a public rule of this specific enemy. Its native callback buff is not a HUD icon.
            var tank = target as BattleEnemy;
            if (tank == null) return;
            bool armor = source != null && source.HP <= 0 && !source.Dummy && !source.IsLucyNoC &&
                tank.Ai is AI_MBoss2_0_0 && target.Buffs.Exists(buff => buff is B_S2_Tank_P && !buff.DestroyBuff);
            if (!armor && !target.Buffs.Exists(VisibleKingImmunity)) return;
            // IsDamage reads the declared effect and extension flags only.
            if (skill.MySkill.Effect_Target == null || !skill.IsDamage) return;
            if (immuneTargets == null) immuneTargets = new List<string>();
            immuneTargets.Add(id);
        }

        internal static string ClassifyTargetMode(string targetTypeKey)
        {
            if (string.IsNullOrEmpty(targetTypeKey))
            {
                return TargetModeUnsupported;
            }

            if (targetTypeKey == GDEItemKeys.s_targettype_Misc
                || targetTypeKey == GDEItemKeys.s_targettype_allskill)
            {
                return TargetModeNoTargetImmediate;
            }

            if (targetTypeKey == GDEItemKeys.s_targettype_all_enemy
                || targetTypeKey == GDEItemKeys.s_targettype_all_ally
                || targetTypeKey == GDEItemKeys.s_targettype_all
                || targetTypeKey == GDEItemKeys.s_targettype_random_enemy
                || targetTypeKey == GDEItemKeys.s_targettype_self)
            {
                return TargetModeNoTargetConfirm;
            }

            if (targetTypeKey == GDEItemKeys.s_targettype_enemy
                || targetTypeKey == GDEItemKeys.s_targettype_enemy_PlusRandom
                || targetTypeKey == GDEItemKeys.s_targettype_ally
                || targetTypeKey == GDEItemKeys.s_targettype_otherally
                || targetTypeKey == GDEItemKeys.s_targettype_all_onetarget
                || targetTypeKey == GDEItemKeys.s_targettype_deathally)
            {
                return TargetModeSingleChar;
            }

            // Explicitly unsupported in Task 005 v1: choiceskill, skill, or unknown modded target types.
            return TargetModeUnsupported;
        }

        private static string DiagnoseUnplayableReason(BattleSystem battle, Skill skill, int? displayedCost)
        {
            if (skill.NotAvailable) return "SKILL_NOT_AVAILABLE";
            if (GameStateReader.CachedStat(skill.Master) != null && skill.Master.Info.G_get_stat.Stun && !skill.CanUseStun)
            {
                return "CASTER_STUNNED";
            }
            if (displayedCost.HasValue && battle.AllyTeam != null && battle.AllyTeam.AP < displayedCost.Value)
            {
                return "INSUFFICIENT_AP";
            }
            return "BUTTON_NOT_INTERACTABLE";
        }

        internal static List<BattleChar> CollectTargetCandidates(BattleSystem battle)
        {
            var list = new List<BattleChar>();
            if (battle.AllyTeam != null && battle.AllyTeam.Chars != null)
            {
                for (int i = 0; i < battle.AllyTeam.Chars.Count; i++)
                {
                    BattleChar ally = battle.AllyTeam.Chars[i];
                    if (ally != null && ally.Info != null && !ally.Dummy) list.Add(ally);
                }
            }

            List<BattleEnemy> enemies = GameStateReader.LivingEnemies(battle.EnemyTeam);
            if (enemies != null)
            {
                for (int i = 0; i < enemies.Count; i++)
                {
                    BattleEnemy enemy = enemies[i];
                    if (enemy != null && !enemy.Dummy) list.Add(enemy);
                }
            }

            return list;
        }
    }
}
