using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static int passed;
    private static int failed;

    private static void Test_PublicCountdown()
    {
        Assert(GameStateReader.ReadPublicCountdown(-8).castSpeed == 0, "negative countdowns display zero");
        Assert(GameStateReader.ReadPublicCountdown(9).castSpeedDisplay == null, "nine is still exact");
        var longCountdown = GameStateReader.ReadPublicCountdown(102).Clone();
        Assert(longCountdown.castSpeed == 10 && longCountdown.castSpeedDisplay == "9+",
            "long countdowns do not export their precise internal value");
        Assert(GameStateReader.ReadPublicCountdown(900000) == null, "hidden sentinel does not create a queue entry");
    }

    public static int Main()
    {
        Run("WorldEvidence_RegisteredPairsAndRoutes", Test_WorldEvidence);
        Run("Health_ActiveSaveSlot", Test_HealthActiveSaveSlot);
        Run("PlayerGrant_BindsSlotAndRevokes", Test_PlayerGrant);
        Run("PlayerGrant_DefaultAndOccupiedPort", Test_GrantListeners);
        Run("PlayerGrant_NewSessionRotatesKey", Test_GrantRotation);
        RegisterSettlementTests();
        Run("MapEvent_RequiresBoundRewardPanel", Test_MapEventRewardRequiresBoundPanel);
        Run("ItemEvent_RequiresBoundReadableChooser", Test_ItemEventChooserReceipt);
        Run("DirectionalWalk_RejectsOnlyConfirmedNoMovement", Test_DirectionalWalkNoMovement);
        Run("BattleCountdown_ExportsOnlyNativeDisplayRange", Test_PublicCountdown);
        Run("BossSkills_DownedPhoenixNativeClickVeto", Test_BossClickVeto);
        Run("BossSkills_KingDamageImmunityRequiresVisibleLiveStatus", Test_KingImmunity);
        Run("Tooltip_SeparateVisibleStatusBodyFromBadges", Test_SkillEffectSummary);
        Run("Tooltip_InlineExtensionBodyNeverCallsLiveStats", Test_InlineBody);
        Run("HandTooltip_KeepWarningsSeparateFromPanelLines", Test_HandTooltipWarnings);
        Run("BattleItems_PreserveTemporaryScopeInChoicesAndRelics", Test_BattleOnlyItem);
        Run("FixedTooltip_RequiresObservedAllyAndCurrentSkill", Test_FixedTooltip);
        Run("FixedAbility_PersistentUseIsNotRepeatedEachTurn", Test_FixedUseHistory);
        Run("BuffTooltip_FlagUnresolvedTemplateWithoutRendering", Test_StatusHint);
        Run("BossSkills_ExclusionPrecedesOneTimeAndInvalidatesStaleViews", Test_BossSkillUsage);
        Run("BattleSwap_NormalRequiresReplacement", Test_BattleSwapReplacement);
        Run("BattleSwap_DelayedBombChain", Test_BattleSwapDelayedChain);
        Run("BattleSwap_EmptyPilesStillRequireReplacement", Test_BattleSwapEmptyPiles);
        Run("BattleSwap_CantDrawRequiresNativeWitness", Test_BattleSwapCantDraw);
        Run("BattleSwap_OracleRequiresBoundNewModal", Test_BattleSwapOracleModal);
        Run("BattleSwap_ObscuredSummaryStaysPrivateOnPostAndReplay", Test_BattleSwapObscuredReceipt);
        Run("BattleSwap_ReadinessProjectionPreservesStateHash", Test_BattleSwapReadinessProjection);
        Run("BattleSwap_StunnedOwnerDiscardsWithoutReplacement", Test_BattleSwapDiscardOnly);
        Run("BattleSwap_RequiresRemovalAndExactlyOneCount", Test_BattleSwapPartialEvidence);
        Run("BattleSwap_RejectsZeroCountAndUnavailableCard", Test_BattleSwapBlocked);
        Run("CampEnforce_ClonedCardMatchesUniqueUnenhancedSavedEntry", Test_EnforcementUsesSavedSkillIdentity);
        Run("CampStage_UsesNativeFieldKeys", Test_CampStageUsesNativeFieldKeys);
        Run("CampItem_TargetBinding", Test_CampItemTargetBinding);
        Run("CrimsonField_WithoutMapTerrain", Test_CrimsonFieldWithoutMapTerrain);
        Run("HatchRoad_NeedsVisibleGround", Test_HatchRoadNeedsVisibleGround);
        Run("CampEntry_ReadsOnlyVisibleSceneryPaths", Test_CampEntryReadsOnlyVisibleSceneryPaths);
        Run("CampApproach_RequiresReachableTileAndNativeSelection", Test_CampApproachRequiresReachableTileAndNativeSelection);
        Run("CampLeave_CanSettleUnderRecruitPassive", Test_CampLeaveCanSettleUnderRecruitPassive);
        Run("CampRecruit_RequiresDisplayedCandidate", Test_CampRecruitCandidate);
        Run("CampRecruit_RequiresExactAppendedMember", Test_CampRecruitPartyEvidence);
        Run("CampAnvil_RequiresExactInputsAndNewDistinctRewardEquipment", Test_CampAnvilIdentityEvidence);
        Run("CampAnvil_RelicsAlwaysOfferFourNewChoicesAndDeliverExactSelection", Test_CampAnvilRelicRecipe);
        Run("BattleItem_ReceiptsRequireSelectedNativeItemEvidence", Test_BattleItemReceipts);
        Run("BattleItem_SettlementRequiresSameEncounterLaterAndPersistsHistory", Test_BattleItemSettlementBinding);
        Run("BattleItem_TerminalRejectsOtherSession", () => CheckCachedItemEnding("s2", 11, 12, false));
        Run("BattleItem_TerminalRejectsStaleSequence", () => CheckCachedItemEnding("s1", 11, 9, false));
        Run("BattleItem_TerminalCannotPredateConsumption", () => CheckCachedItemEnding("s1", 13, 12, false));
        Run("BattleItem_TerminalAcceptsSameEncounter", () => CheckCachedItemEnding("s1", 11, 12, true));
        Run("BattleConsumable_ExactStackAndRenderedShield", Test_BattleConsumable);
        Run("BattleRelics_RenderedCounterSurvivesSnapshotClone", Test_BattleRelicCounter);
        Run("RelicDisplay_UsesEmptySlotBeforeReplacement", Test_RelicDisplaySlotSelection);
        Run("MidasConversion_RequiresExactStagedItemConsumption", Test_MidasConsumption);
        Run("BlackSmithRefine_RequiresAnEquipmentItemOrRelic", Test_BlackSmithTypes);
        Run("BattleModal_UsesDelegateTermsForVisibleBoundButton", Test_BattleModalUsesNativeDelegateTerms);
        Run("BattleItem_RolePotionTargetsMatchNativeRestrictions", Test_BattlePotionRoles);
        Run("BattleItem_DuplicatePotionFiltersAndRejectsBeforePreparation", Test_DuplicatePotionTargets);
        Run("BookLearning_VerifiesSelectedKeyOnRecipient", Test_BookLearningRecipient);
        Run("UpgradeSkillChoice_AcceptsOnlyNativeAutoTrim", TestLevelUpSkillAutoTrim);
        Run("Tooltip_RejectsMaskedCardAndStaleModalBeforeResolvingNativeObjects", Test_TooltipTargetGuards);
        Run("Tooltip_BindsTheActiveBattleSkillPageAcrossChainedSelections", Test_BattleOptionBinding);
        Run("Tooltip_RecruitmentChoiceDoesNotRequireBookCallback", Test_RecruitmentOption);
        Run("Tooltip_PrefersVisibleOriginalStatusOverHandCopies", Test_BuffIconSelection);
        Run("Tooltip_RecheckHandIdentityAndWindow", Test_HandTooltipBinding);
        Run("Hand_VisibleIconsHaveBattleLocalGroupsAndStableCopies", Test_HandIcons);
        Run("Tooltip_RejectSharedBuffTagWrites", Test_TagPreview);
        Run("Tooltip_AuditedModuleInventory", Test_TooltipModules);
        Run("Tooltip_ActualModuleAndAssemblyHash", Test_TooltipAssembly);
        Run("Tooltip_DirectReplacementIL", Test_TooltipReplacements);
        Run("Tooltip_PassiveTemplateGuards", Test_PassiveTemplateGuards);
        Run("Tooltip_PassiveHandAndFixedCacheMiss", Test_PassiveTemplateFallback);
        Run("Tooltip_OnlyReviewedBattleInitializers", Test_ReviewedInit);
        Run("HumanControl_RejectsWorldAndBattleUnderLease", Test_HumanControl);
        Run("Modal_ObserveDelayedSuccessorAfterSkillSelection", Test_SkillChoiceHandoff);
        Run("Tooltip_RejectsMissingOrInvalidSnapshotBinding", Test_TooltipSnapshotBinding);
        Run("Tooltip_CharacterSheetBindsOwnerAndExactSlot", Test_CharacterSheetTooltipBinding);
        Run("MapInventoryUse_StaleRewardLayout", Test_StaleRewardLayout);
        Run("MapInventoryUse_NativeSelectorContract", Test_NativeSelectorContract);
        Run("PreRun_DifficultyReachability", Test_DifficultyReachability);
        Run("MapInventoryUse_BindsConsumptionToTheOriginalStack", Test_MapInventoryUseStackIdentity);
        Run("MapInventoryUse_RequiresBoundChooserOrTargetReceipt", Test_MapInventoryUseEvidence);
        Run("CharStatSkillEdit_RejectsMissingOrStaleSheetBinding", Test_CharStatSkillEditBinding);

        // Task 005-B baseline tests (12)
        Run("F001_TimeoutBeforeStart_CancelsAndReleasesLease", Test_F001_TimeoutBeforeStart);
        Run("F001_TimeoutWhileRunning_HoldsLeaseUntilComplete", Test_F001_TimeoutWhileRunning);
        Run("F001_CancelVsStart_RaceStress", Test_F001_CancelVsStartRace);
        Run("F002_ExceptionBeforeSideEffect_ReturnsFailed", Test_F002_ExceptionBeforeSideEffect);
        Run("F002_ExceptionAfterSideEffect_ReturnsOutcomeUnknown", Test_F002_ExceptionAfterSideEffect);
        Run("CountingCard_RequiresNewBoundQueueEntry", Test_NewCardCast);
        foreach (string shape in new[] { "tank", "cast", "shield", "draw", "external", "externalReady", "queueBusy", "unknownModal", "enemyClear" })
            Run("PlayCardDeadline_" + shape, () => Test_PlayCardDeadline(shape));
        Run("F003_CardRemoved_ReturnsSucceeded", Test_F003_CardRemoved);
        Run("F003_AfterHandNull_ReturnsOutcomeUnknown", Test_F003_AfterHandNull);
        Run("F003_CardStillInHandWithHashDrift_ReturnsOutcomeUnknown", Test_F003_UnrelatedHashDrift);
        Run("F003_CardStillInHandUnchanged_ReturnsActionNoEffect", Test_F003_NoEffect);
        Run("F005_HistoryStore_DefensiveCloneAndConcurrency", Test_F005_HistoryConcurrency);
        Run("F006_SettlePollException_PreservesDiagnostics", Test_F006_SettlePollException);
        Run("Stage6_ModalSkillSelect_ReturnsSucceededAwaitingModalChoice", Test_Stage6_ModalChoice);

        // Task 005-C regression tests (A2-01 ~ A2-07)
        Run("A201_BattleEndedWithoutConfirmation_ReturnsOutcomeUnknown", Test_A201_BattleEndedWithoutConfirmation);
        Run("A201_BattleSwitchedDuringSettle_ReturnsOutcomeUnknown", Test_A201_BattleSwitchedDuringSettle);
        Run("A201_CardConfirmedInSameBattleThenBattleEnds_ReturnsSucceeded", Test_A201_ConfirmedThenBattleEnds);
        Run("EndTurn_RequiresNativePhaseAndFreshChoice", Test_EndTurn_RequiresNativePhaseAndFreshChoice);
        Run("TurnTransition_SettlesAtActionableNativeModal", Test_TurnTransition_SettlesAtActionableNativeModal);
        Run("A201_EndTurnBattleSwitched_ReturnsOutcomeUnknown", Test_A201_EndTurnBattleSwitched);
        Run("EndTurn_RequiresSameBattleVictoryReward", Test_EndTurn_RequiresSameBattleVictoryReward);
        Run("A201_CheckEffectObserved_EndedOrSwitchedNeverConfirmed", Test_A201_CheckEffectObservedGuards);
        Run("A202_PreClickRejection_StaysRejected", Test_A202_PreClickRejection);
        Run("A202_PostClickPartialFailure_UpgradedToOutcomeUnknown", Test_A202_PostClickPartialFailure);
        Run("A202_PostClickUnknownOutcome_PreservesStageAndCode", Test_A202_PostClickUnknownOutcome);
        Run("A203_InitialHistoryRegistrationFailure_AbortsBeforeNative", Test_A203_InitialRegistrationFailure);
        Run("A203_FinalizeCloneFailure_UsesMinimalFallback", Test_A203_FinalizeCloneFailure);
        Run("A203_DiskAuditFailure_DoesNotAlterOutcome", Test_A203_DiskAuditFailure);
        Run("A203_ThrowingLogCallback_NeverBreaksExecution", Test_A203_ThrowingLogCallback);
        Run("A204_DeepCloneSnapshotIsolation_AndConcurrency", Test_A204_DeepCloneIsolation);
        Run("A205_DiagnosticSnapshotConsistency_Concurrent", Test_A205_DiagnosticConsistency);
        Run("A206_DispatcherShutdownRace_ZeroOrphans", Test_A206_DispatcherShutdownRace);
        Run("A206_NotStartedTimeout_RetrySemanticsConsistent", Test_A206_RetrySemantics);
        Run("A207_SettleCancelledByShutdown_ReturnsShutdownCancelled", Test_A207_ShutdownCancelledDuringSettle);

        // Task 005-D audit fixes (D-01 ~ D-04)
        Run("D01_EvictedAfter200Ids_RefusesReplayAndReturns410", Test_D01_EvictedAfter200Ids);
        Run("D02_HistoryReadCloneFault_FailsClosedNeverReExecutes", Test_D02_HistoryReadCloneFault);
        Run("D03_FinalizeMinimalFallback_PreservesOkConsistency", Test_D03_MinimalFallbackOkConsistency);
        Run("D04_EmergencyHistory_AccessibleViaUnifiedResultQuery", Test_D04_EmergencyHistoryQuery);

        // Task 006 Phase 1 tests
        Run("P1_SelectModalSkill_ClosesModalAndReturnsSucceeded", Test_P1_SelectModalSkill);
        Run("P1_WaitTurn_DecrementsWaitAndReturnsSucceeded", Test_P1_WaitTurn);
        Run("WaitTurn_CountersMustBelongToThisTurn", Test_WaitTurnBinding);
        Run("P1_UseFixedAbility_MarksUsedAndReturnsSucceeded", Test_P1_UseFixedAbility);
        Run("FixedAbility_SharedLockIsNotIndividualUse", Test_FixedAbilitySharedLock);
        Run("BattleItem_OnlyShowRestrictionsPrintedOnIdentifiedSpecialItems", () =>
        {
            Assert(GameStateReader.BattleItemRestriction(true, true, true, false) == "field_only", "UseField");
            Assert(GameStateReader.BattleItemRestriction(true, true, false, true) == "battle_only", "UseBattle");
            Assert(GameStateReader.BattleItemRestriction(true, true, true, true) == null, "Either environment");
            Assert(GameStateReader.BattleItemRestriction(true, true, false, false) == null, "No displayed usage type");
            Assert(GameStateReader.BattleItemRestriction(true, false, true, false) == null, "Equipment has its own prompt");
            Assert(GameStateReader.BattleItemRestriction(false, true, true, false) == null, "Unidentified");
        });
        Run("P1_BridgeEventLog_RecordsAndFilters", Test_P1_EventLog);

        // Task 006-HF regression tests (P1-01, P1-02, P2-01)
        Run("P101_ModalReordered_RejectsWithStaleModalState", Test_P101_ModalReordered_RejectsStale);
        Run("P101_ModalClosedOrWrongSession_RejectsStale", Test_P101_ModalClosedOrWrongSession);
        Run("ModalHandoff_ReusedOptionRequiresNativeWindowClosure", Test_ModalHandoff_ReusedOption);
        Run("P101_ModalValidOptionId_MatchesExactOption", Test_P101_ModalValidOptionId);
        Run("P102_WaitTurn_UnrelatedHashChange_ReturnsOutcomeUnknown", Test_P102_WaitTurn_UnrelatedHashChange);
        Run("P102_WaitTurn_MissingTurnActions_ReturnsOutcomeUnknown", Test_P102_WaitTurn_MissingTurnActions);
        Run("P102_FixedAbility_UnrelatedHashChange_ReturnsOutcomeUnknown", Test_P102_FixedAbility_UnrelatedHashChange);
        Run("P102_FixedAbility_MissingData_ReturnsOutcomeUnknown", Test_P102_FixedAbility_MissingData);
        Run("P102_Modal_MaskedByGamePaused_ReturnsOutcomeUnknown", Test_P102_Modal_MaskedByGamePaused);
        Run("P102_Modal_SameRevisionWithHashDrift_ReturnsOutcomeUnknown", Test_P102_Modal_SameRevisionHashDrift);
        Run("P102_Modal_ChainedNewRevision_ReturnsAwaitingModalChoice", Test_P102_Modal_ChainedNewRevision);
        Run("P201_IdentifyThrows_RedactsKeyAndLogsSafeDiagnostic", Test_P201_IdentifyThrows_Redacts);
        Run("P201_IdentifiedVsUnidentified_BehavesCorrectly", Test_P201_IdentifiedVsUnidentified);
        Run("Equipment_JournalRevealsWithoutWritingIdentificationFlag", Test_EquipmentJournalIdentification);

        // Task 006-HF2 P1-03 modal outcome verification tests
        Run("HF2_P103_SameSessionReorderAfterClick_ReturnsOutcomeUnknown", Test_HF2_P103_SameSessionReorderAfterClick);
        Run("HF2_P103_OptionStillPresentUnchanged_NeverConfirmed", Test_HF2_P103_OptionStillPresentUnchanged);
        Run("HF2_P103_SameSessionOptionConsumed_ReturnsAwaitingModalChoice", Test_HF2_P103_SameSessionOptionConsumed);
        Run("HF2_P103_NewSessionButOptionStillPresent_ReturnsOutcomeUnknown", Test_HF2_P103_NewSessionOptionStillPresent);
        Run("HF2_P103_ModalMetadataMissing_ReturnsOutcomeUnknown", Test_HF2_P103_ModalMetadataMissing);
        Run("HF2_P103_ModalSettlePollException_ReturnsOutcomeUnknown", Test_HF2_P103_ModalSettlePollException);
        Run("HF2R3_Item3_PartialModalRead_TargetUnreadableOtherNormal_ReturnsOutcomeUnknown", Test_HF2R3_Item3_PartialModalRead);

        // Task 006-HF3 FIX-03 modal three-valued state (OPEN / CLOSED / UNKNOWN) tests
        Run("HF3_Fix03_ModalStateUnknown_NeverConfirmsClosed", Test_HF3_Fix03_ModalStateUnknown);
        Run("HF3_Fix03_ModalOpenWithEmptyOrNullButtonList_ReturnsOutcomeUnknown", Test_HF3_Fix03_ModalOpenEmptyButtonList);
        Run("HF3_Fix03_ModalStateNullUnconfirmed_NeverConfirmsClosed", Test_HF3_Fix03_ModalStateNull);

        // Task 006-HF4 I-03 UNKNOWN modal state blocks ALL normal actions
        Run("HF4_I03_ModalStateUnknown_BlocksNormalActions", Test_HF4_I03_ModalStateUnknownBlocksNormalActions);

        // Task 007 / HF5-03 Semantic idempotency conflict protection
        Run("HF5_03_SameCommandIdDifferentSemantics_Returns409Conflict", Test_HF5_03_SameCommandIdDifferentSemantics);

        // Task NEON-E002/E003 P0 & P1: Upgrade async lifecycle & duplicate-charge protection (10)
        Run("E003_LevelUp_ValidUpgrade_StageABAndStageCVerifiedSkillAdd", Test_E003_LevelUp_ValidFullLifecycle);
        Run("E003_LevelUp_InsufficientSoulstones_RejectsZeroSideEffects", Test_E003_LevelUp_InsufficientSoulstones);
        Run("E003_LevelUp_IneligibleConditions_RejectsAllWithZeroSideEffects", Test_E003_LevelUp_IneligibleConditions);
        Run("E003_LevelUp_BypassedPostconditions_ReturnsUnknownAndBlocksRetry", Test_E003_LevelUp_PostconditionViolations);
        Run("E003_LevelUp_NativeEarlyReturn_Rejects409NoPendingLatch", Test_E003_LevelUp_NativeEarlyReturn);
        Run("E003_LevelUp_ExceptionAfterEntry_ReturnsUnknownAndBlocksRetry", Test_E003_LevelUp_ExceptionAfterEntry);
        Run("E003_LevelUp_SkillWindowNeverSpawns_DoesNotReturn200AndBlocksNewCommandId", Test_E003_LevelUp_WindowMissingBlocksDup);
        Run("E003_LevelUp_UnrelatedPopupAppears_DoesNotClaimReadyOrComplete", Test_E003_LevelUp_UnrelatedPopup);
        Run("E003_LevelUp_SkillWindowDelayedAcrossFrames_BecomesReadyAndBlocksDupWhileWaiting", Test_E003_LevelUp_DelayedWindow);
        Run("E003_LevelUp_Difficulty2Lv2_ChainedSecondSkillSelectionAndSkillVerify", Test_E003_LevelUp_Difficulty2DoubleChoice);

        // Task NEON-E002/E003 P0 & P1: Production-driven Equip conservation, lock fail-closed, & async lifecycle (11)
        Run("E003_Equip_EmptySlot_FastPathConfirmedWithHpRescale", Test_E003_Equip_EmptySlotFastPath);
        Run("E003_Equip_ReplaceExisting_FastPathConfirmedSwapsOldBack", Test_E003_Equip_ReplaceFastPath);
        Run("E003_Equip_NonEquipOrInvalidIndex_RejectsZeroSideEffects", Test_E003_Equip_NonEquipOrInvalidIndex);
        Run("EquipmentPreview_DoesNotRequireUiAndMatchesNativeRestrictions", Test_EquipmentPreviewWithoutUi);
        Run("E003_Equip_RoleGenderDuplicateAndUnchangeable_RejectsZeroSideEffects", Test_E003_Equip_Restrictions);
        Run("E003_Equip_OutOfBoundsEquipSlot_RejectsNeverExpandsSlots", Test_E003_Equip_OutOfBoundsSlot);
        Run("E003_Equip_LockStateGetterThrows_SourceAndTargetFailClosed409", Test_E003_Equip_LockStateFailClosed);
        Run("E003_Equip_PostWriteFault_ReplaceAfterInvWrite_ProductionCompensatesBothSlots", Test_E003_Equip_PostWriteFault_Replace);
        Run("E003_Equip_PostWriteFault_EmptySlotAfterInvClear_ProductionCompensatesBothSlots", Test_E003_Equip_PostWriteFault_EmptySlot);
        Run("E003_Equip_CompensationFault_ReplaceAndEmpty_ReturnsUnknownAndBlocksWrites", Test_E003_Equip_CompensationFaults);
        Run("E003_Equip_AsyncListener_CrossFrameCompleteFaultAndUnobservableHandle", Test_E003_Equip_AsyncListenerLifecycle);
        Run("E003_Equip_AsyncListener_DelayedMutationAfterCompensation_DetectedAsUnknown", Test_E003_Equip_DelayedMutationAfterCompensation);

        // Task NEON-E004: Unified World Command Evidence Contract, hash_err Fail-Closed, Attribution & Recovery Loop (7)
        Run("StoreCheckout_AppliesRuleThenMistToSalePrice", () =>
            Assert(WorldStateReader.ApplyStorePercentages(101, -10, 25) == 113, "compound native price with integer truncation"));
        Run("Stage4_StoreBuy_BreadTwo", () => CheckBreadPurchase(2, 437, 160, 1, "Bread", false, 0, 200));
        Run("Stage4_StoreBuy_BreadLast", () => CheckBreadPurchase(1, 437, 160, 1, "Bread", false, 0, 200));
        Run("Stage4_StoreBuy_OnlyOneAffordable", () => CheckBreadPurchase(2, 160, 160, 1, "Bread", false, 0, 200));
        Run("Stage4_StoreBuy_Overcharge", () => CheckBreadPurchase(2, 437, 320, 1, "Bread", false, 0, 500));
        Run("Stage4_StoreBuy_FreeMismatch", () => CheckBreadPurchase(2, 437, 0, 1, "Bread", false, 0, 500));
        Run("Stage4_StoreBuy_Missing", () => CheckBreadPurchase(2, 437, 160, 0, "Bread", false, 0, 500));
        Run("Stage4_StoreBuy_WrongItem", () => CheckBreadPurchase(2, 437, 160, 1, "GoldenBread", false, 0, 500));
        Run("Stage4_StoreBuy_ExtraUnit", () => CheckBreadPurchase(2, 437, 160, 2, "Bread", false, 0, 500));
        Run("Stage4_StoreBuy_ShelfUnchanged", () => CheckBreadPurchase(2, 437, 160, 1, "Bread", true, 0, 500));
        Run("Stage4_StoreBuy_OccupiedDesk", () => CheckBreadPurchase(2, 437, 160, 1, "Bread", false, 1, 409));
        Run("E004_StoreBuy_ValidPurchase_VerifiedDeliveryReturnsSucceeded", Test_E004_StoreBuy_ValidPurchase);
        Run("E004_StoreBuy_SilentNoDeliveryAndUnrelatedHashDrift_NeverClaimsCompleted", Test_E004_StoreBuy_NoDeliveryAndHashDrift);
        Run("E004_StoreBuy_ConsecutiveHashErr_RejectsBeforeNativeCall", Test_E004_StoreBuy_ConsecutiveHashErr);
        Run("E004_CommonDefault_UnverifiedActionWithHashChange_NeverClaimsCompleted", Test_E004_CommonDefault_UnverifiedAction);
        Run("E004_Upgrade_ForeignSameTypeSelectSkillModal_NeverClaimsReadyAndBlocksDup", Test_E004_Upgrade_ForeignSameTypeModal);
        Run("E004_Upgrade_SelectSkillA_ActuallyAddsSkillB_NeverClaimsCompletedAndBlocksDup", Test_E004_Upgrade_SelectAAddsB);
        Run("E004_Equip_ServerWriteProtectionAndControlledRecoveryLoop", Test_E004_Equip_ServerRecoveryLoop);

        // Task NEON-E004-HF: P0 Equip Disappearance Conservation, Null Snapshot Gate, & DLC Ticket Binding (3)
        Run("E004HF_P0_1_EquipDisappeared_RefCountZero_VerifyAndClearStaysBlocked", Test_E004HF_P0_1_EquipDisappearedStaysBlocked);
        Run("E004HF_EdgeA_NullWorldSnapshotWithoutExpectedHash_RejectsBeforeNative", Test_E004HF_EdgeA_NullSnapshotRejects);
        Run("E004HF_EdgeB_NormalStoreItem_UnrelatedDlcTicketFlip_NeverClaimsDelivered", Test_E004HF_EdgeB_DlcTicketBoundToItem);

        // Task NEON-E004-HF2: Async Equip Effect Lock & Recovery Separation (1)
        Run("E004HF2_Equip_UnobservableOrPendingAsyncEffect_LatchesLockAndVerifyClearStaysBlocked", Test_E004HF2_Equip_AsyncRecoverySeparation);

        // Task NEON-E004-HF3: Pre-Poll Equip Lock, Missing Sync-After Stats Guard, & Online Store Price Parity (2)
        Run("E004HF3_Equip_PollThrowsBeforeObserver_And_FirstStatReadFails_BothKeepLock", Test_E004HF3_Equip_PrePollAndStatReadFaults);
        Run("E004HF3_StoreBuy_OnlinePriceParity_ExactOverchargeUnderchargeAndZero", Test_E004HF3_StoreBuy_OnlinePriceParity);

        // Task NEON-E005: Verified Route Actions (dialogue_advance, ark_start_run, reward_claim_all) (6)
        Run("DialogueAdvance_SixSecondCameraPan", () =>
        {
            var route = new FakeRoutePrimitives { DialogueActive = true, MaxText = "First", Speaker = "Azar" };
            using (var h = new WorldFrameHarness("dialogue_advance", null, route.CaptureSnapshot(), route: route))
            {
                h.Tick(1, 0);
                h.Tick(2, 1800);
                Assert(h.Commands.IsActionInFlight, "camera pan remains pending");
                route.MaxText = "Second";
                h.Tick(3, 6100);
                Assert(h.Receipt().verification.evidenceType == "DIALOGUE_PROGRESSED", "new line after six seconds");
            }
        });
        Run("E005_DialogueAdvance_ValidTransitions_IndexPrintChoiceAndClose", Test_E005_DialogueAdvance_Valid);
        Run("E005_DialogueAdvance_NoProgressWithUnrelatedHashDrift_NeverClaimsCompleted", Test_E005_DialogueAdvance_NoProgress);
        Run("DialogueHashKeepsLineAndChoiceBindings", Test_DialogueHashKeepsLineAndChoiceBindings);
        Run("E005_ArkStartRun_ValidTransitions_Stage11AndCharSelect", Test_E005_ArkStartRun_Valid);
        Run("E005_ArkStartRun_NoTransitionWithUnrelatedHashDrift_NeverClaimsCompleted", Test_E005_ArkStartRun_NoTransition);
        Run("RewardClaimAll_AccountsForFullBagAndRejectsMissingReward", TestFullBagRewardSettlement);
        Run("E005_RewardClaimAll_ValidItemsAndCurrency_DeliveredAndClosed", Test_E005_RewardClaimAll_Valid);
        Run("E003_RewardClaimAll_TimeMoneyUsesExactActiveSaveDelta", Test_E003_RewardClaimAll_TimeMoney);
        Run("ProgramMaster_FreezePreviewRequiresBoundCasterAndFreshPair", Test_ProgramMasterFreezePreview);
        Run("E005_RewardClaimAll_PartialSilentNoOpAndVanishedItems_NeverClaimsCompleted", Test_E005_RewardClaimAll_Counterexamples);

        // Task NEON-E005-HF: Source-Scene Gate, Loading vs Stage1_1, Exact Reward Matching, & Typewriter Fix (3)
        Run("E005HF_P0_1_ArkStartRun_NonArkStageRejectsZeroNativeCalls_And_LoadingOnlyIsNotStage11", Test_E005HF_P0_1_ArkStartRun_GateAndLoading);
        Run("E005HF_P0_2_RewardClaimAll_PartialCurrencyAndSwappedItem_NeverClaimsVerified", Test_E005HF_P0_2_RewardClaimAll_ExactMatch);
        Run("E005HF_P1_DialogueAdvance_TypewriterAnimationNoOp_NeverClaimsAdvanced", Test_E005HF_P1_DialogueAdvance_TypewriterNoOp);

        // Task NEON-E005-HF2: Historical Field-Ark Reader/Executor Parity & Reward Container Readability (2)
        Run("E005HF2_ArkSceneParity_HistoricalStep11Step16FieldLoadingAndNonArkStage", Test_E005HF2_ArkSceneParity);
        Run("E005HF2_RewardClaimAll_UnreadableContainerRejectsZeroCalls_Vs_ReadableEmptyPanelCloses", Test_E005HF2_RewardReadability);

        RunDrawTests();
        Run("KT002_PartyMpNativeReceipt", Test_KT002_PartyMpNativeReceipt);
        Run("KT002_PartyMpCounterexamples", Test_KT002_PartyMpCounterexamples);
        Run("KT002_PartyMpCommandExecutorPipelineAndHistoryFallback", Test_KT002_PartyMpCommandExecutorPipelineAndHistoryFallback);

        // Task NEON-E006: Verified pre_run_toggle_char (Character-Key Bound Postconditions & Counterexamples) (2)
        Run("E006_PreRunToggleChar_ValidSelectAndDeselect_VerifiedByKeyAndOthersUnchanged", Test_E006_PreRunToggleChar_Valid);
        Run("E006_PreRunToggleChar_SilentNoOpWrongCharAndBystanderDrift_NeverClaimsSucceeded", Test_E006_PreRunToggleChar_Counterexamples);
        Run("PathMove_UsesSettledTargetAndReportsShortStop", Test_PathMove_TargetAndShortStop);
        Run("PathMove_DeadlineOnlyAcceptsWitnessedStop", Test_PathMove_DeadlineStop);
        Run("FieldRevival_BindsExactChargeAndTargetRecovery", Test_FieldRevivalCharge);
        Run("PlayCardVictory_WaitsOnlyForBoundEnemyClearance", Test_PlayCardVictoryTransition);
        Run("BattleFinishing_ChangesHashAndSurvivesSnapshotCopy", Test_BattleFinishing);
        Run("PathMove_SeparatesEncounterAndLostFieldFromArrival", Test_PathMove_Interruption);
        Run("PathMove_MenuIsNotTheRequestedTile", Test_PathMove_Menu);
        Run("PathMove_RecheckAfterReleasingInput", Test_PathMove_Guard);
        Run("Startup_RequiresReadyFieldAndExactSelectedParty", Test_Startup_FieldAndPartyEvidence);
        Run("BossTile_AfterDefeatOffersPhysicalWalkEvenOnSameGridCoordinate", Test_BossTile_WalkAction);
        Run("BossTile_DistinguishesEntranceAndStageAdvanceFromGridEdge", Test_BossTile_EntranceAndAdvance);
        Run("BossTile_OpeningDialogueRequiresBoundEntrance", Test_BossTile_OpeningDialogue);
        Run("FieldEventChooser_RequiresExactSourceAndReadableOptions", Test_FieldEventChooser_Attribution);
        Run("FieldEventChoice_WaitsForAttributedPanelAfterChooserCloses", Test_FieldEventChoice_Attribution);
        Run("ArchE002_DialogueUnreadableChoice_BlocksAdvanceAndSkip", Test_ArchE002_DialogueUnreadableChoice_BlocksAdvanceAndSkip);
        Run("ArchE002_AlchemistRewardLateItem_FactoredReceiptPreservesDeliveryAndBlocksRetry", Test_ArchE002_AlchemistRewardLateItem_FactoredReceipt);
        Run("ArchE002_PopupWithoutRootHasNoClickableScope", Test_ArchE002_PopupWithoutRoot);
        Run("ArchE002_MultiplePopupsUseOnePublishedScopeAndIndex", Test_ArchE002_PopupParity);
        Run("ArchE002_TransitionReceiptsRespectRetryPolicy", Test_ArchE002_TransitionRetryPolicy);
        Run("ArchE002_CharStatRequiresSelectedCharacterIdentity", Test_ArchE002_CharStatSelection);
        Run("Character_RequireUniquePartyReference", TestPartyIndex);
        Run("Equipment_WornCurseSurvivesScrollWindow", TestWornLock);
        Run("MidasScroll_RejectReboundTargets", TestMidasScroll);
        Run("Character_RejectStaleSequenceWithoutHash", TestStalePartySequence);
        Run("ArchE002_CampItemRequiresNewPanelOwnedByCamp", Test_ArchE002_CampItemPanel);
        Run("P2_F6_Reward_CurrentHashRejectsBeforeEquip", () => CheckEquipInput("reward", null, false));
        Run("P2_F6_Event_CurrentHashRejectsBeforeEquip", () => CheckEquipInput("event", null, false));
        Run("P2_F6_Field_RewardOwnsInput", () => CheckEquipInput("overworld", "RewardInven", false));
        Run("P2_F6_Field_EventOwnsInput", () => CheckEquipInput("overworld", "RandomEventUI", false));
        Run("P2_F6_ActiveSelectorBehindSheet", () => CheckEquipInput("char_stat", "CharStatV4", false, WorldActionExecutor.FieldInput.Blocked));
        Run("P2_F6_Field_Equip", () => CheckEquipInput("overworld", null, true));
        Run("P2_F6_Camp_Equip", () => CheckEquipInput("camp", "CampUI", true));
        Run("P2_F6_CharacterSheet_Equip", () => CheckEquipInput("char_stat", "CharStatV4", true));
        Run("P2_F6_StaleLayout_Equip", () => CheckEquipInput("overworld", null, true, WorldActionExecutor.FieldInput.StaleSelector));
        Run("P2_F6_StaleLayout_CharacterSheet", () => CheckEquipInput("char_stat", "CharStatV4", true, WorldActionExecutor.FieldInput.StaleSelector));
        Run("P2_F6_StaleLayout_Camp", () => CheckEquipInput("camp", "CampUI", true, WorldActionExecutor.FieldInput.StaleSelector));
        Run("P2_F6_Camp_RewardOwnsInput", () => CheckEquipInput("camp", "RewardInven", false));
        Run("P2_F6_CharacterSheet_EventOwnsInput", () => CheckEquipInput("char_stat", "RandomEventUI", false));
        Run("P2_F6_EquipmentPublishedByBothPanelBranches", TestPanelEquipmentPublication);
        Run("A08_EquipmentAndUpgradeLocksAreIndependent", TestWriteProtectedPublication);
        Run("A08_UnknownUpgradeRequiresReconciliation", TestUnknownUpgradePublication);

        Console.WriteLine("SUMMARY: passed=" + passed + " failed=" + failed);
        return failed == 0 ? 0 : 1;
    }

    private static void Test_MapInventoryUseStackIdentity()
    {
        var item = new ItemBase { StackCount = 2 };
        var other = new ItemBase { StackCount = 1 };
        var inventory = new List<ItemBase> { item, other };
        Assert(!WorldActionExecutor.MapInventoryItemConsumed(inventory, 0, item, 2), "unchanged stack must not confirm");
        item.StackCount = 1;
        Assert(WorldActionExecutor.MapInventoryItemConsumed(inventory, 0, item, 2), "exactly one unit from the original stack must confirm");
        inventory[0] = other;
        inventory[1] = item;
        Assert(!WorldActionExecutor.MapInventoryItemConsumed(inventory, 0, item, 2), "replaced stack must not confirm");
        inventory[0] = null;
        Assert(!WorldActionExecutor.MapInventoryItemConsumed(inventory, 0, item, 1), "moving the original item must not confirm");
        inventory[1] = other;
        Assert(WorldActionExecutor.MapInventoryItemConsumed(inventory, 0, item, 1), "last unit gone from inventory must confirm");
    }

    private static void Test_NativeSelectorContract()
    {
        using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(ItemObject).Assembly.Location))
        {
            var il = assembly.MainModule.GetType("ItemObject").Methods.Single(m => m.Name == "PadUse2").Body.Instructions;
            var gate = il.Single(i => i.Operand is Mono.Cecil.MethodReference &&
                ((Mono.Cecil.MethodReference)i.Operand).Name == "TypeExist");
            var owners = (Type[])typeof(WorldActionExecutor).GetField("ItemSelectionOwners",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
            Assert(il.TakeWhile(i => i != gate).Where(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ldtoken)
                .Select(i => ((Mono.Cecil.TypeReference)i.Operand).FullName).OrderBy(n => n)
                .SequenceEqual(owners.Select(t => t.FullName).OrderBy(n => n)), "selector list drifted from PadUse2");
            var settle = il.Single(i => i.Operand is Mono.Cecil.MethodReference &&
                ((Mono.Cecil.MethodReference)i.Operand).FullName == "System.Void InventoryManager::UseItem(InventoryManager,System.Int32)");
            var use = il.TakeWhile(i => i != settle).Last(i => i.Operand is Mono.Cecil.MethodReference &&
                ((Mono.Cecil.MethodReference)i.Operand).FullName == "System.Boolean ItemBase::Use()");
            var deferred = use.Next.Operand as Mono.Cecil.Cil.Instruction;
            Assert(gate.Offset < use.Offset && (use.Next.OpCode == Mono.Cecil.Cil.OpCodes.Brfalse_S ||
                use.Next.OpCode == Mono.Cecil.Cil.OpCodes.Brfalse) && deferred != null && deferred.Offset > settle.Offset &&
                il.SkipWhile(i => i != deferred).Take(5).Any(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Stfld &&
                    ((Mono.Cecil.FieldReference)i.Operand).FullName == "ItemBase FieldSystem::UseingItemObject"),
                "review native deferred item binding before using the stale-layout route");
        }
    }

    private static void Test_StaleRewardLayout()
    {
        var layouts = typeof(GamepadManager).GetField("Layouts",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var original = layouts.GetValue(null);
        try
        {
            var stale = (PadLayout)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(PadLayout));
            stale.LayoutType = typeof(RewardInven);
            layouts.SetValue(null, new List<PadLayout> { stale, null });
            Assert(WorldActionExecutor.PadSelectsItem(),
                "native pad branch diverts to selection even for a stale non-top reward layout");
            var staleInput = WorldActionExecutor.FieldInput.StaleSelector;
            var blocked = WorldActionExecutor.FieldRoute.Blocked;
            Assert(WorldActionExecutor.FieldItemRoute(staleInput, false, true, true) == WorldActionExecutor.FieldRoute.Recovery
                && WorldActionExecutor.FieldItemRoute(staleInput, false, false, true) == blocked
                && WorldActionExecutor.FieldItemRoute(staleInput, false, true, false) == blocked
                && WorldActionExecutor.FieldItemRoute(staleInput, true, false, false) == blocked
                && WorldActionExecutor.FieldItemRoute(WorldActionExecutor.FieldInput.Blocked, false, true, true) == blocked
                && WorldActionExecutor.FieldItemRoute(WorldActionExecutor.FieldInput.Inventory, false, true, true)
                    == WorldActionExecutor.FieldRoute.Pad, "selector ownership, binding and native route");
            int uses = 0, binds = 0, settles = 0;
            WorldActionExecutor.InvokeFieldRecovery(false, () => { uses++; return false; }, () => settles++, () => binds++);
            Assert(uses == 1 && binds == 1 && settles == 0, "deferred use binds once without consuming early");
            WorldActionExecutor.InvokeFieldRecovery(false, () => { uses++; return true; }, () => settles++, () => binds++);
            Assert(uses == 2 && binds == 1 && settles == 1, "immediate use settles once without rebinding");
            WorldActionExecutor.InvokeFieldRecovery(true, () => { Assert(binds == 2, "bind potion first"); uses++; return true; },
                () => settles++, () => binds++);
            Assert(uses == 3 && binds == 2 && settles == 1, "potion must not trigger a second inventory settlement");
            foreach (string script in new[] { "SkillBookCharacter", "SkillBookInfinity", "SkillBookCharacter_Rare",
                "SkillBookLucy", "SkillBookLucy_Rare", "SkillBookSuport" })
            {
                bool book = WorldActionExecutor.IsConsumableSkillBook(script);
                Assert(WorldActionExecutor.FieldItemRoute(staleInput, book, false, true) == WorldActionExecutor.FieldRoute.Book
                    && WorldActionExecutor.FieldItemRoute(WorldActionExecutor.FieldInput.Blocked, book, false, true) == blocked, script);
            }
            Assert(!WorldActionExecutor.IsConsumableSkillBook(null) &&
                !WorldActionExecutor.IsConsumableSkillBook("SmallChest"), "no fallback for unrelated items");
            int calls = 0, commits = 0;
            string detail = "";
            WorldActionExecutor.InvokeFieldBook(() => { calls++; return true; }, () => commits++, ref detail);
            Assert(calls == 1 && commits == 1 && detail.Contains("SKILL_SELECTION_QUEUED"),
                "field book invokes use and native settlement once despite stale layout");
            WorldActionExecutor.InvokeFieldBook(() => { calls++; return false; }, () => commits++, ref detail);
            Assert(calls == 2 && commits == 1 && detail.EndsWith("ITEM_USE_RETURNED_FALSE"),
                "false use neither consumes nor retries");
            Assert(WorldActionExecutor.EvaluateMapInventoryUse(false, true, false, false, false, false, true, true, detail)
                .status == CommandStatus.OutcomeUnknown, "no chooser and unchanged stack remain unknown");
        }
        finally { layouts.SetValue(null, original); }
    }

    private static void Test_DifficultyReachability()
    {
        foreach (int value in new[] { 0, 2 })
        {
            var pre = new PreRunSelectDto { difficulty = WorldStateReader.DescribeDifficulty(value, 2, true) };
            var world = new WorldSnapshotDto { preRun = pre };
            WorldStateReader.PopulatePreRunActions(world);
            var choice = world.availableWorldActions.Single(a => a.commandType == "pre_run_set_difficulty");
            Assert((string)choice.payload["difficulty"] == (value == 0 ? "expert" : "normal"), "publish opposite goal");
            Assert(!WorldStateReader.DescribeDifficulty(value, 4, true).canChange &&
                !WorldStateReader.DescribeDifficulty(value, 2, false).canChange, "native select lock or disabled UI");
        }
    }

    private static void Test_MapInventoryUseEvidence()
    {
        var selectedBook = new Item_Consume();
        var unrelatedBook = new Item_Consume();
        var script = new MapInventoryTestSkillBook { MyItem = selectedBook };
        Action handler = script.SkillAdd;
        Assert(WorldActionExecutor.IsMapSkillBookHandler(handler, selectedBook), "handler must bind to its original consumable");
        Assert(!WorldActionExecutor.IsMapSkillBookHandler(handler, unrelatedBook), "a separate book's handler cannot confirm");

        var unrelatedModal = WorldActionExecutor.EvaluateMapInventoryUse(true, true, false, false, false, false, true, true, null);
        Assert(!unrelatedModal.ok && unrelatedModal.status == CommandStatus.OutcomeUnknown, "book consumption cannot prove chooser opening");
        var boundModal = WorldActionExecutor.EvaluateMapInventoryUse(true, true, true, false, false, false, true, false, null);
        Assert(boundModal.ok && boundModal.status == CommandStatus.SucceededAwaitingModalChoice, "bound book chooser must await a choice");
        var unrelatedHealth = WorldActionExecutor.EvaluateMapInventoryUse(true, false, false, true, false, true, true, true, null);
        Assert(!unrelatedHealth.ok && unrelatedHealth.status == CommandStatus.OutcomeUnknown, "health change cannot replace native target receipt");
        var openTarget = WorldActionExecutor.EvaluateMapInventoryUse(true, false, false, true, true, false, false, true, null);
        Assert(!openTarget.ok, "ongoing target selection cannot be treated as a completed use");
        var applied = WorldActionExecutor.EvaluateMapInventoryUse(true, false, false, true, true, false, true, false, null);
        Assert(applied.ok && applied.evidenceType == "INVENTORY_TARGETED_ITEM_APPLIED", "native receipt and consumption prove use even when a target has full HP");
        var consumed = WorldActionExecutor.EvaluateMapInventoryUse(true, false, false, false, false, false, true, false, null);
        Assert(consumed.ok && consumed.evidenceType == "INVENTORY_ITEM_CONSUMED", "untargeted consumption must confirm");
    }

    private sealed class MapInventoryTestSkillBook : UseitemBase
    {
        internal void SkillAdd() { }
    }

    private static void Test_CharStatSkillEditBinding()
    {
        var dispatcher = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim();
        var thread = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(5); } });
        thread.Start();
        try
        {
            var executor = new WorldActionExecutor(dispatcher,
                () => new WorldSnapshotDto { sceneMode = "overworld", stateHash = "current" }, null);
            var payload = new CommandPayload { charIndex = 0, slotIndex = 0 };
            foreach (string command in new[] { WorldActionExecutor.SetFixedSkillCommand, WorldActionExecutor.ForgetSkillCommand })
            {
                int code;
                var missing = RunWorldCmd(executor, command, payload, out code);
                Assert(code == 409 && missing.errorCode == "CHAR_SKILL_SNAPSHOT_REQUIRED",
                    "skill edit requires a bound snapshot, got " + code + "/" + missing.errorCode + "/" + missing.message);
                var stale = RunWorldCmd(executor, command, payload, out code, expectedStateHash: "stale");
                Assert(code == 409 && stale.errorCode == "STALE_STATE", "skill edit cannot operate on a stale snapshot");
                var wrongScene = RunWorldCmd(executor, command, payload, out code, expectedStateHash: "current");
                Assert(code == 409 && wrongScene.errorCode == "CHAR_SKILL_EDIT_UNAVAILABLE", "skill edit requires the character sheet");
            }
        }
        finally { stop.Set(); thread.Join(1000); }
    }

    private static void Test_PlayCardVictoryTransition()
    {
        var before = new GameStateSnapshot { inBattle = true, battleId = "boss", sessionId = "run", sequence = 9,
            enemies = new List<ActorDto> { new ActorDto() } };
        var after = new GameStateSnapshot { inBattle = true, battleId = "boss", sessionId = "run", sequence = 10,
            phase = new BattlePhaseDto { delayWait = true }, enemies = new List<ActorDto>() };
        Assert(CommandExecutor.ShowsVictoryTransition(before, after), "allow time for the native reward after enemies are removed");
        after.phase.delayWait = false;
        after.phase.battleFinishing = true;
        Assert(CommandExecutor.ShowsVictoryTransition(before, after), "the native outcome can settle with an empty delay queue");
        after.enemies.Add(new ActorDto());
        Assert(!CommandExecutor.ShowsVictoryTransition(before, after), "a remaining enemy is not a victory transition");
        after.enemies.Clear();
        after.sessionId = "other";
        Assert(!CommandExecutor.ShowsVictoryTransition(before, after), "a different session cannot extend the command");
    }

    private static void Test_BattleFinishing()
    {
        var snapshot = new GameStateSnapshot { inBattle = true, status = "battle", phase = new BattlePhaseDto() };
        string playableHash = GameStateReader.ComputeStateHash(snapshot);
        snapshot.phase.battleFinishing = true;
        Assert(snapshot.phase.Clone().battleFinishing, "history must retain the observed finishing flag");
        Assert(GameStateReader.ComputeStateHash(snapshot) != playableHash, "a pre-outcome snapshot must become stale");
    }

    private static void Test_FieldRevivalCharge()
    {
        var necklace = new Item_Active { ChargeMax = 3, ChargeNow = 2, StackCount = 1 };
        var slots = new List<ItemBase> { necklace };
        Assert(WorldActionExecutor.MapInventoryChargeSpent(slots, 0, necklace, 1, 3), "exact charge debit on the original item");
        Assert(!WorldActionExecutor.MapInventoryChargeSpent(slots, 0, necklace, 1, 2), "no charge change is not an application");
        Assert(!WorldActionExecutor.MapInventoryChargeSpent(slots, 0, new Item_Active { ChargeNow = 2 }, 1, 3),
            "a same-type replacement does not prove the original item was used");
        Assert(!WorldActionExecutor.EvaluateMapRevival(true, false, false, "revival").done, "a charge debit without revival stays pending");
        Assert(WorldActionExecutor.EvaluateMapRevival(false, true, true, "revival").status == CommandStatus.OutcomeUnknown,
            "a revived character without exact charge evidence is not attributed to the command");
        Assert(WorldActionExecutor.EvaluateMapRevival(true, true, false, "revival").evidenceType == "INVENTORY_TARGETED_REVIVAL_APPLIED",
            "charge debit and target recovery together verify the action");
    }

    private static void Test_PathMove_DeadlineStop()
    {
        var before = new WorldSnapshotDto { sceneMode = "overworld", sessionId = "walk", sequence = 12,
            overworld = new OverworldMapDto { stageKey = "Stage2_2", playerX = 5, playerY = 3 } };
        var end = new WorldSnapshotDto { sceneMode = "overworld", sessionId = "walk", sequence = 13, stateHash = "fresh",
            overworld = new OverworldMapDto { stageKey = "Stage2_2", playerX = 11, playerY = 8 } };

        var partial = WorldActionExecutor.EvaluateDeadlineWalk(before, end, false, true, true, 11, 7, 33f, "walk");
        Assert(partial.done && partial.status == CommandStatus.Failed && partial.effectObserved &&
            partial.errorCode == "LOCOMOTION_BUDGET_EXHAUSTED" && partial.retryPolicy == "REOBSERVE_AND_DECIDE",
            "same-field stop on a fresh snapshot allows a newly planned action");
        Assert(!WorldActionExecutor.EvaluateDeadlineWalk(before, end, false, false, true, 11, 7, 33f, "walk").done,
            "wait until the player position and grid are stable");
        Assert(WorldActionExecutor.EvaluateDeadlineWalk(before, end, true, true, false, 11, 7, 33f, "walk").status ==
            CommandStatus.OutcomeUnknown, "a replacement field cannot satisfy the original request");
        Assert(WorldActionExecutor.EvaluateDeadlineWalk(before, end, false, true, true, 11, 8, 33f, "walk").ok,
            "arrival verified at the deadline is success");
        var uninvoked = WorldActionExecutor.EvaluateDeadlineWalk(before, end, false, true, true, 11, 8, 33f, "walk", true);
        Assert(!uninvoked.ok && uninvoked.provenFacts.Contains("target_interaction_not_invoked"),
            "reaching the destination at the deadline does not prove invoking its interaction");
        end.overworld.movementLocked = true;
        Assert(!WorldActionExecutor.EvaluateDeadlineWalk(before, end, false, true, true, 11, 7, 33f, "walk").done,
            "a pending movement lock is not a continued-play snapshot");
        end.overworld.movementLocked = false;
        end.sequence = before.sequence;
        Assert(!WorldActionExecutor.EvaluateDeadlineWalk(before, end, false, true, true, 11, 7, 33f, "walk").done,
            "a stale snapshot cannot verify a deadline stop");
        end.sequence++;
        end.overworld.playerX = 5;
        end.overworld.playerY = 3;
        var unchanged = WorldActionExecutor.EvaluateDeadlineWalk(before, end, false, true, true, 11, 7, 0f, "walk");
        Assert(unchanged.errorCode == "LOCOMOTION_TARGET_NOT_REACHED" && !unchanged.effectObserved,
            "a deadline without movement should not invite the example client to repeat the same route");
    }

    private static void Test_PathMove_TargetAndShortStop()
    {
        var recent = new WorldSnapshotDto
        {
            sceneMode = "overworld",
            overworld = new OverworldMapDto { playerX = 11, playerY = 11 }
        };
        var pending = WorldActionExecutor.EvaluatePathMove(recent, false, true, 10, 11, "ARRIVED", 4.41f, "walk");
        if (pending.done) throw new Exception("Physics completion must wait for the native grid position.");

        var shortStop = WorldActionExecutor.EvaluatePathMove(recent, true, true, 10, 11, "BLOCKED_BY_COLLISION", 4.41f, "walk");
        if (shortStop.ok || shortStop.status != CommandStatus.Failed || !shortStop.effectObserved
            || shortStop.evidenceType != "LOCOMOTION_STOPPED_SHORT" || shortStop.errorCode != "LOCOMOTION_TARGET_NOT_REACHED")
            throw new Exception("An observed partial walk must be reported as stopped short.");

        recent.overworld.playerX = 10;
        var arrived = WorldActionExecutor.EvaluatePathMove(recent, false, true, 10, 11, "ARRIVED", 4.41f, "walk");
        if (!arrived.ok || arrived.evidenceType != "LOCOMOTION_TILE_REACHED" || !arrived.detail.Contains("observedTile=(10,11)"))
            throw new Exception("The requested grid position should verify arrival.");
    }

    private static void Test_PathMove_Interruption()
    {
        var recent = new WorldSnapshotDto
        {
            sceneMode = "overworld",
            overworld = new OverworldMapDto { playerX = 10, playerY = 11 }
        };
        var pending = WorldActionExecutor.EvaluatePathMove(recent, false, true, 10, 11, "ENCOUNTER_TRIGGERED", 4f, "walk");
        if (pending.done) throw new Exception("A pending encounter must not be reported as arrival.");

        foreach (string sceneMode in new[] { "battle", "battle_ending" })
        {
            recent.sceneMode = sceneMode;
            foreach (string reason in new[] { "ENCOUNTER_TRIGGERED", "ARRIVED", "MODAL_OPENED",
                "BLOCKED_BY_COLLISION", "WALK_SEGMENT_TIMEOUT" })
            {
                var encounter = WorldActionExecutor.EvaluatePathMove(recent, false, true, 10, 11, reason, 4f, "walk");
                if (!encounter.done || !encounter.ok || encounter.status != CommandStatus.Succeeded
                    || encounter.evidenceType != "LOCOMOTION_ENCOUNTER_TRIGGERED")
                    throw new Exception("Expected an immediate encounter for " + reason + " in " + sceneMode + ".");
            }
        }

        recent.sceneMode = "battle";
        var lost = WorldActionExecutor.EvaluatePathMove(recent, false, false, 10, 11, "ARRIVED", 4f, "walk");
        if (lost.status != CommandStatus.OutcomeUnknown)
            throw new Exception("A replacement field must not satisfy the original walk.");

        recent.sceneMode = "event";
        recent.activeUiType = "EventUI";
        var modal = WorldActionExecutor.EvaluatePathMove(recent, false, true, 10, 11, "ARRIVED", 4f, "walk");
        if (!modal.done || !modal.ok || modal.status != CommandStatus.Succeeded
            || modal.evidenceType != "LOCOMOTION_MODAL_OPENED")
            throw new Exception("Arrival on a passive event tile should settle when its UI opens.");
    }

    private static void Test_PathMove_Menu()
    {
        // Save3, seq 613. The coroutine stopped before StageSystem refreshed PlayerPos.
        var map = new OverworldMapDto { playerX = 14, playerY = 7, movementLocked = true };
        var snap = new WorldSnapshotDto { sceneMode = "char_stat", activeUiType = "CharStatV4", overworld = map };
        string detail = "movementMode=walk_and_interact start=(12,7) stopSample=(13,6)";
        var result = WorldActionExecutor.EvaluatePathMove(snap, false, true, 15, 6, "MODAL_OPENED", 8.47f, detail);
        Assert(result.done && !result.ok && result.httpStatusCode == 409 && result.status == CommandStatus.Failed
            && result.errorCode == "LOCOMOTION_INTERRUPTED" && result.effectObserved && result.modalType == "CharStatV4"
            && result.detail.Contains("observedTile=(14,7) target=(15,6)") && result.retryPolicy == "REOBSERVE_AND_DECIDE",
            "Character panel must expose the observed tile without claiming the boss was reached.");
        snap.sceneMode = "overworld";
        snap.activeUiType = null;
        map.fullMapOpen = true;
        result = WorldActionExecutor.EvaluatePathMove(snap, false, true, 14, 7, "ARRIVED", 0, detail);
        Assert(!result.ok && result.done && !result.effectObserved && result.modalType == "Map_Teleport",
            "Opening the full map alone is not arrival.");
        map.fullMapOpen = false;
        Assert(!WorldActionExecutor.EvaluatePathMove(snap, false, true, 14, 7, "ARRIVED", 1, detail).done,
            "Wait for a transient lock to release.");
        map.movementLocked = false;
        Assert(WorldActionExecutor.EvaluatePathMove(snap, false, true, 14, 7, "ARRIVED", 1, detail).ok,
            "A walk can finish once the player is free.");
        foreach (string reason in new [] { "FIELD_CHANGED", "TARGET_CHANGED" })
            Assert(!WorldActionExecutor.EvaluatePathMove(snap, false, true, 14, 7, reason, 1, detail).ok, "Binding lost.");
    }

    private static void Test_PathMove_Guard()
    {
        for (int mask = 0; mask < 16; mask++)
        {
            bool cancelled = (mask & 1) != 0, same = (mask & 2) != 0, battle = (mask & 4) != 0, blocked = (mask & 8) != 0;
            string stop = WorldActionExecutor.InteractionStopReason(cancelled, same, battle, blocked);
            Assert((stop == null) == (mask == 2), "Native dispatch requires an uninterrupted bound target.");
            if (cancelled) Assert(stop == "WALK_CANCELLED", "Deadline cannot be hidden by an overlay.");
            else if (battle) Assert(stop == "ENCOUNTER_TRIGGERED", "Preserve a native encounter handoff.");
        }
    }

    private static void Test_FieldEventChoice_Attribution()
    {
        var latest = new WorldSnapshotDto { stateHash = "event_hash", sceneMode = "overworld" };
        Assert(!WorldActionExecutor.EvaluateFieldEventChoice(latest, false, false, "select").done,
            "The intermediate map view does not prove the event opened.");

        latest.sceneMode = "event";
        latest.activeEvent = new ActiveEventDto();
        Assert(WorldActionExecutor.EvaluateFieldEventChoice(latest, true, false, "select").status
            == CommandStatus.OutcomeUnknown, "An unrelated event panel must not confirm the choice.");

        latest.fieldEventSelect = new FieldEventSelectDto();
        Assert(!WorldActionExecutor.EvaluateFieldEventChoice(latest, false, true, "select").done,
            "Wait for the old chooser to disappear.");

        latest.fieldEventSelect = null;
        var verified = WorldActionExecutor.EvaluateFieldEventChoice(latest, false, true, "select");
        Assert(verified.ok && verified.evidenceType == "FIELD_EVENT_SELECTION_OPENED",
            "The selected event and its readable panel prove the choice.");
    }

    private static void Test_FieldEventChooser_Attribution()
    {
        var latest = new WorldSnapshotDto
        {
            stateHash = "field_event_hash",
            sceneMode = "field_event_select",
            fieldEventSelect = new FieldEventSelectDto()
        };
        var loading = WorldActionExecutor.EvaluateFieldEventChooser(latest, false, true, "walk");
        Assert(!loading.done, "Wait for the attributed chooser to publish its options.");

        latest.fieldEventSelect.options.Add(new FieldEventOptionDto());
        var wrongSource = WorldActionExecutor.EvaluateFieldEventChooser(latest, true, false, "walk");
        Assert(wrongSource.done && wrongSource.status == CommandStatus.OutcomeUnknown,
            "A chooser opened by any other tile is not completion evidence.");

        var verified = WorldActionExecutor.EvaluateFieldEventChooser(latest, false, true, "walk");
        Assert(verified.done && verified.ok && verified.evidenceType == "LOCOMOTION_FIELD_EVENT_CHOOSER_OPENED",
            "The target chooser with options proves the interaction.");
    }

    private static void Test_BossTile_OpeningDialogue()
    {
        var before = new WorldSnapshotDto { sessionId = "run", sequence = 1, runMeta = new RunMetaDto { stageKey = "Stage3" } };
        var after = new WorldSnapshotDto { sessionId = "run", sequence = 2, stateHash = "fresh",
            sceneMode = "dialogue", dialogue = new DialogueStateDto(), runMeta = new RunMetaDto { stageKey = "Stage3" } };
        Assert(WorldActionExecutor.EvaluateBossOpeningDialogue(before, after, false, "entrance") == null,
            "an unrelated dialogue must not confirm a boss entrance");
        Assert(WorldActionExecutor.EvaluateBossOpeningDialogue(before, after, true, "entrance").evidenceType ==
            "LOCOMOTION_BOSS_DIALOGUE_OPENED", "bound introductory dialogue is a verified boss entrance");
        after.runMeta.stageKey = "Stage4";
        Assert(WorldActionExecutor.EvaluateBossOpeningDialogue(before, after, true, "entrance") == null,
            "a dialogue on another stage is not part of the entrance");
    }

    private static void Test_BossTile_WalkAction()
    {
        var world = new WorldSnapshotDto
        {
            sceneMode = "overworld",
            runMeta = new RunMetaDto(),
            overworld = new OverworldMapDto { playerX = 10, playerY = 8 }
        };
        world.overworld.visibleTiles.Add(new VisibleTileDto { x = 11, y = 8, isBossTile = true, walkable = true, reachable = true });
        WorldStateReader.PopulateOverworldTileActions(world);
        if (world.availableWorldActions.Count != 1 || world.availableWorldActions[0].commandType != "overworld_interact_tile")
            throw new Exception("An undefeated boss should still offer the encounter action.");

        world.availableWorldActions.Clear();
        world.runMeta.bossClear = true;
        world.overworld.playerX = 11;
        WorldStateReader.PopulateOverworldTileActions(world);
        if (world.availableWorldActions.Count != 1 || world.availableWorldActions[0].commandType != "overworld_move_tile")
            throw new Exception("A defeated boss should offer the walk action even if the grid position already matches.");
    }

    private static void Test_BossTile_EntranceAndAdvance()
    {
        var before = new WorldSnapshotDto { runMeta = new RunMetaDto { bossClear = true, stageNum = 0 } };
        var latest = new WorldSnapshotDto
        {
            sceneMode = "overworld",
            unitySceneName = "Field",
            runMeta = new RunMetaDto { stageNum = 0 },
            overworld = new OverworldMapDto { playerX = 11, playerY = 8 }
        };
        var edge = WorldActionExecutor.EvaluatePathMove(latest, true, true, 11, 8, "BLOCKED_BY_COLLISION", 1.4f, "walk", false);
        if (edge.ok || edge.evidenceType != "LOCOMOTION_STOPPED_SHORT")
            throw new Exception("Matching the grid position without reaching the entrance cannot prove arrival.");
        if (WorldActionExecutor.EvaluateBossTileAdvance(before, latest, "walk") != null)
            throw new Exception("Remaining on the original stage does not prove passage.");
        latest.runMeta.stageNum = 1;
        latest.sceneMode = "field_loading";
        if (WorldActionExecutor.EvaluateBossTileAdvance(before, latest, "walk") != null)
            throw new Exception("Loading is not a ready stage.");
        latest.sceneMode = "camp";
        before.sessionId = latest.sessionId = "boss";
        latest.sequence = 1;
        before.party.Add(new PartyMemberDto { key = "Hein" });
        latest.party.Add(new PartyMemberDto { key = "Hein" });
        latest.stateHash = "next-field";
        latest.overworld.mapReady = latest.runMeta.gameStarted = latest.overworld.isCamp = true;
        latest.runMeta.stageKey = latest.overworld.stageKey = "Stage_Camp";
        var passage = WorldActionExecutor.EvaluateBossTileAdvance(before, latest, "walk");
        if (passage == null || !passage.ok || passage.evidenceType != "LOCOMOTION_BOSS_EXIT_ADVANCED")
            throw new Exception("The ready next stage should verify passage.");
    }

    private static void Test_Startup_FieldAndPartyEvidence()
    {
        var selected = new List<string> { "Azar", "Priest" };
        var world = new WorldSnapshotDto
        {
            sceneMode = "field_loading",
            unitySceneName = "Field",
            party = new List<PartyMemberDto> { new PartyMemberDto { key = "Priest" }, new PartyMemberDto { key = "Azar" } }
        };
        if (WorldActionExecutor.ExpeditionFieldReady(world)) throw new Exception("The Field scene can still be loading.");
        world.sceneMode = "ark";
        world.ark = new ArkStateDto();
        if (!WorldActionExecutor.ExpeditionFieldReady(world) || !WorldActionExecutor.PartyMatches(world.party, selected))
            throw new Exception("A ready field with the exact party should pass despite a reorder.");
        world.party[0].key = "Azar";
        if (WorldActionExecutor.PartyMatches(world.party, selected))
            throw new Exception("A duplicate or wrong character must not stand in for the selected party.");
        world.sceneMode = "overworld";
        world.overworld = new OverworldMapDto();
        if (WorldActionExecutor.ExpeditionFieldReady(world))
            throw new Exception("An overworld without authoritative grid coordinates is not ready.");
    }

    private static void Test_BattleModalUsesNativeDelegateTerms()
    {
        int reads = 0;
        Func<bool> allowed = () => { reads++; return true; };
        Assert(ActionEnumerator.CanInvokeModalChoice(true, true, allowed) && reads == 1,
            "A visible bound modal callback follows native extension terms independent of hand mana.");
        Assert(!ActionEnumerator.CanInvokeModalChoice(true, true, () => false),
            "A native ButtonSelectTerms rejection blocks execution and publication.");
        Assert(!ActionEnumerator.CanInvokeModalChoice(false, true, allowed)
            && !ActionEnumerator.CanInvokeModalChoice(true, false, allowed) && reads == 1,
            "Do not run terms for hidden, foreign or unbound modal callbacks.");
    }

    private static void Test_BattlePotionRoles()
    {
        Assert(ActionEnumerator.GetBattlePotionTargetRole(GameDataEditor.GDEItemKeys.Skill_S_Potion_Battle)
            == GameDataEditor.GDEItemKeys.CharRole_Role_DPS, "Fighter potion is DPS-only.");
        Assert(ActionEnumerator.GetBattlePotionTargetRole(GameDataEditor.GDEItemKeys.Skill_S_Potion_Healer)
            == GameDataEditor.GDEItemKeys.CharRole_Role_Support, "Healer potion is support-only.");
        Assert(ActionEnumerator.GetBattlePotionTargetRole(GameDataEditor.GDEItemKeys.Skill_S_Potion_Tanker)
            == GameDataEditor.GDEItemKeys.CharRole_Role_Tank, "Guardian potion is tank-only.");
        Assert(ActionEnumerator.GetBattlePotionTargetRole(GameDataEditor.GDEItemKeys.Skill_S_Potion_Fairy) == null,
            "Ordinary potions must not acquire a role restriction.");
    }

    private static void Test_DuplicatePotionTargets()
    {
        const string clone = "Potion_Clone";
        Assert(ActionEnumerator.IsBattleItemCardEligible(clone, false, false), "common investigator cards are eligible regardless of cost");
        Assert(!ActionEnumerator.IsBattleItemCardEligible(clone, false, true), "rare investigator cards such as S_Prime_8 are excluded");
        Assert(!ActionEnumerator.IsBattleItemCardEligible(clone, true, false), "common Lucy cards are excluded");
        Assert(ActionEnumerator.IsBattleItemCardEligible("other_item", true, true), "the Clone restriction belongs to its own skill");

        foreach (bool nativeStarted in new[] { false, true })
        {
            var dispatcher = new MainThreadDispatcher();
            var before = MakeSnap(100, "h100", true, "READY", new List<int> { 2 });
            var exec = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
                (ms, frames) => before, null, (req, play, ms, frames, tracker) =>
                {
                    tracker.SetStage(nativeStarted ? ExecutionStage.SideEffectPossible : ExecutionStage.Validating);
                    return CommandExecutor.InvalidBattleItemCard(before, nativeStarted);
                }, 1000, 15);
            var request = PlayReq("duplicate-" + nativeStarted, 2);
            request.commandType = "use_battle_item";
            request.payload.itemSource = "inventory";
            request.payload.itemIndex = 8;
            var drain = new Thread(() =>
            {
                if (SpinWait.SpinUntil(() => dispatcher.PendingCount > 0, 1000)) dispatcher.Drain();
            });
            drain.Start();
            int code;
            var receipt = exec.Execute(request, CancellationToken.None, out code);
            drain.Join(1000);
            Assert(receipt.errorCode == "INVALID_TARGET_CARD" &&
                code == (nativeStarted ? 504 : 409) &&
                receipt.status == (nativeStarted ? CommandStatus.OutcomeUnknown : CommandStatus.Rejected) &&
                receipt.verification.accepted == nativeStarted && receipt.verification.executed == nativeStarted,
                "only the pre-preparation refusal is a clean rejection");
        }
    }

    private static void Test_BattleRelicCounter()
    {
        Assert(GameStateReader.ParseRelicCounter("0") == 0 && GameStateReader.ParseRelicCounter("7") == 7,
            "published counts follow the glyphs on the relic HUD");
        Assert(GameStateReader.ParseRelicCounter("") == null && GameStateReader.ParseRelicCounter("-1") == null,
            "an absent or invalid count is not numeric evidence");
        var state = new GameStateSnapshot { relics = new List<BattleRelicDto> {
            new BattleRelicDto { slotIndex = 1, key = "WeatherVane", counter = 7 },
        } };
        var copy = state.Clone();
        state.relics[0].counter = 0;
        Assert(copy.relics[0].counter == 7 && GameStateReader.ComputeStateHash(state) != GameStateReader.ComputeStateHash(copy),
            "receipts retain the old counter and the changed count invalidates the old observation");
    }

    private static void Test_RelicDisplaySlotSelection()
    {
        var equipped = new Item_Passive { itemkey = "relic" };
        var slots = new List<ItemBase> { equipped, null, null };
        Assert(RelicActions.InstallSlot(slots) == 1, "an empty slot takes precedence over replacing a relic");
        slots[1] = slots[2] = new Item_Passive { itemkey = "other" };
        Assert(RelicActions.InstallSlot(slots) == 0, "a full display uses the first replaceable slot");
        Assert(RelicActions.InstallSlot(new List<ItemBase>()) == -1, "no native slot is unavailable");
    }

    private static void Test_BlackSmithTypes()
    {
        Assert(!FieldItemEventActions.CanRefine(null), "the native refine button needs an item");
        Assert(!FieldItemEventActions.CanRefine(new ItemBase()), "miscellaneous items cannot yield replacement choices");
        Assert(!FieldItemEventActions.CanRefine(new Item_Active()), "active items do not take either native replacement branch");
        Assert(FieldItemEventActions.CanRefine(new Item_Passive()), "a movable relic takes the native relic branch");
    }

    private static void Test_MidasConsumption()
    {
        var staged = new ItemBase { itemkey = "test", StackCount = 3 };
        var other = new ItemBase { itemkey = staged.itemkey, StackCount = 3 };
        Assert(!FieldItemEventActions.CanConvert(null), "empty slot never enables conversion");
        Assert(!FieldItemEventActions.ConsumedOne(staged, 4, other), "a matching key does not prove consumption");
        Assert(FieldItemEventActions.ConsumedOne(staged, 4, staged), "exact decrement of the staged stack");
        Assert(!FieldItemEventActions.ConsumedOne(staged, 5, staged), "two units lost cannot verify one conversion");
        Assert(!FieldItemEventActions.ConsumedOne(staged, 4, null), "losing the whole stack is not one conversion");
        Assert(FieldItemEventActions.ConsumedOne(staged, 1, null), "the last unit leaves the slot empty");
    }

    private static void Test_BattleConsumable()
    {
        var before = new GameStateSnapshot { battleId = "b", battleItems = new BattleItemInventoryDto
        {
            usedPotions = 1, active = new List<BattleItemDto>(), inventory = new List<BattleItemDto>()
        } };
        before.battleItems.inventory.Add(new BattleItemDto {
            kind = "consumable", key = "SmallBarrierMachine", itemIndex = 6, instanceId = 2,
            stackCount = 2, consumedOnUse = true
        });
        var after = before.Clone();
        var payload = new CommandPayload { itemSource = "inventory", itemIndex = 6 };
        after.battleItems.inventory[0].stackCount = 1;
        var result = CommandExecutor.CheckBattleItemObserved(payload, before, after);
        Assert(result.Kind == EffectObservationKind.Confirmed && result.EvidenceType == "BATTLE_CONSUMABLE_USED",
            "exactly one non-potion item is spent");
        after.battleItems.inventory[0].stackCount = 0;
        Assert(CommandExecutor.CheckBattleItemObserved(payload, before, after).Kind != EffectObservationKind.Confirmed,
            "two consumables spent cannot settle a single use");
        Assert(GameStateReader.ReadPartyShield("") == 0 && GameStateReader.ReadPartyShield("12") == 12,
            "visible barrier text reads zero or its exact value");
        Assert(GameStateReader.ReadPartyShield("New Text") == null,
            "an unreadable label does not imply a barrier value");
        after.partyShield = 12;
        Assert(after.Clone().partyShield == 12, "barrier survives history snapshots");
    }

    private static void Test_BattleItemReceipts()
    {
        var before = new GameStateSnapshot
        {
            battleId = "A",
            stateHash = "old",
            battleItems = new BattleItemInventoryDto
            {
                active = new List<BattleItemDto>
                {
                    new BattleItemDto { itemIndex = 0, instanceId = 1, key = "necklace", kind = "active", stackCount = 1, charge = 2 }
                },
                inventory = new List<BattleItemDto>
                {
                    new BattleItemDto { itemIndex = 3, instanceId = 2, key = "potion", kind = "potion", stackCount = 1, consumedOnUse = true, countsAsPotion = true },
                    new BattleItemDto { itemIndex = 8, instanceId = 3, key = "potion", kind = "potion", stackCount = 1, consumedOnUse = true, countsAsPotion = true }
                },
                usedPotions = 0
            }
        };
        var potion = new CommandPayload { itemSource = "inventory", itemIndex = 3 };
        var after = before.Clone();
        after.stateHash = "unrelated";
        Assert(CommandExecutor.CheckBattleItemObserved(null, before, after).Kind == EffectObservationKind.NotObserved,
            "Unrelated hash drift must never confirm equipped item use.");
        after.battleItems.active[0].charge = 1;
        Assert(CommandExecutor.CheckBattleItemObserved(null, before, after).Kind == EffectObservationKind.Confirmed,
            "The exact equipped item's one-charge decrement confirms use.");
        after.battleItems.active[0].instanceId = 4;
        Assert(CommandExecutor.CheckBattleItemObserved(null, before, after).Kind != EffectObservationKind.Confirmed,
            "A replacement with the same key and lower charge is not the selected item.");

        after = before.Clone();
        after.battleItems.inventory.RemoveAt(1);
        after.battleItems.usedPotions = 1;
        Assert(CommandExecutor.CheckBattleItemObserved(potion, before, after).Kind != EffectObservationKind.Confirmed,
            "Using the same potion key from a different sparse slot must not confirm.");
        after = before.Clone();
        after.battleItems.inventory.RemoveAt(0);
        Assert(CommandExecutor.CheckBattleItemObserved(potion, before, after).Kind != EffectObservationKind.Confirmed,
            "A disappearing potion stack must be backed by the expected native use count.");
        after.battleItems.usedPotions = 1;
        Assert(CommandExecutor.CheckBattleItemObserved(potion, before, after).Kind == EffectObservationKind.Confirmed,
            "The selected slot's last potion and the native use count prove consumption.");
        after.battleId = "B";
        Assert(CommandExecutor.CheckBattleItemObserved(potion, before, after).Kind == EffectObservationKind.Indeterminate,
            "Never compare item identities across battle IDs.");
        after.battleId = "A";
        after.battleItems.inventory = null;
        Assert(CommandExecutor.CheckBattleItemObserved(potion, before, after).Kind == EffectObservationKind.Indeterminate,
            "An unread inventory cannot prove that the selected potion disappeared.");

        before.hand.Add(new HandCardDto { instanceId = 31, masked = true });
        before.hand.Add(new HandCardDto { instanceId = 32 });
        Assert(!CommandExecutor.IsVisibleBattleItemCardTarget(before, 31)
            && CommandExecutor.IsVisibleBattleItemCardTarget(before, 32)
            && !CommandExecutor.IsVisibleBattleItemCardTarget(before, 33),
            "Item card targets require a visible current hand entry for the exact instance ID.");

        var equippedRequest = new CommandRequest { commandType = "use_battle_item", payload = new CommandPayload { itemIndex = 3 } };
        var potionRequest = new CommandRequest { commandType = "use_battle_item", payload = potion };
        Assert(BridgeProtocol.ComputeRequestFingerprint(equippedRequest) != BridgeProtocol.ComputeRequestFingerprint(potionRequest),
            "Reusing a command ID for the same index in another container must conflict.");

        var actions = new AvailableActionsDto();
        var itemAction = new AvailableBattleItemDto();
        itemAction.candidateTargetActorIds.Add("ally_1");
        itemAction.candidateCardInstanceIds.Add(7);
        actions.battleItems.Add(itemAction);
        var copiedActions = actions.Clone();
        copiedActions.battleItems[0].candidateTargetActorIds.Clear();
        copiedActions.battleItems[0].candidateCardInstanceIds.Clear();
        Assert(itemAction.candidateTargetActorIds.Count == 1 && itemAction.candidateCardInstanceIds.Count == 1,
            "Cloning a battle item action must isolate both target candidate lists.");
    }

    private static DecisionSnapshotDto MakeBattleItemDecisionSnapshot(
        string sessionId,
        string battleId,
        long sequence,
        string stateHash,
        bool itemConsumed,
        bool ready,
        int stableMs = 500)
    {
        var snap = new GameStateSnapshot
        {
            sessionId = sessionId,
            battleId = battleId,
            sequence = sequence,
            stateHash = stateHash,
            status = "battle",
            inBattle = true,
            battleEnded = false,
            turn = 1,
            battleItems = new BattleItemInventoryDto
            {
                usedPotions = itemConsumed ? 1 : 0,
                maxPotions = 3,
                potionLimitApplies = false,
                active = new List<BattleItemDto>(),
                inventory = itemConsumed
                    ? new List<BattleItemDto>()
                    : new List<BattleItemDto>
                    {
                        new BattleItemDto
                        {
                            itemIndex = 2,
                            instanceId = 17,
                            key = "Potion_Test",
                            kind = "potion",
                            stackCount = 1,
                            consumedOnUse = true,
                            countsAsPotion = true,
                            identified = true
                        }
                    }
            }
        };
        return new DecisionSnapshotDto
        {
            state = snap,
            actionReadiness = new ActionReadinessDto
            {
                ready = ready,
                reason = ready ? "READY" : "DELAY_WAIT_ACTIVE",
                inBattle = true,
                battleEnded = false,
                modalState = "CLOSED",
                stableMs = stableMs,
                stableFrames = ready ? 4 : 0
            },
            availableActions = new AvailableActionsDto()
        };
    }

    private static CommandResultDto ExecuteBattleItemSettlementCase(
        string commandId,
        DecisionSnapshotDto before,
        Func<DecisionSnapshotDto> nextPoll,
        int timeoutMs,
        out int httpStatus,
        out CommandExecutor executor,
        out CommandHistoryStore history)
    {
        var dispatcher = new MainThreadDispatcher();
        history = new CommandHistoryStore(null);
        var exec = new CommandExecutor(
            dispatcher,
            null,
            null,
            null,
            history,
            (ms, frames) => nextPoll(),
            null,
            (req, isPlay, preMs, preFrames, tracker) =>
            {
                tracker.SetBeforeSnapshot(before);
                tracker.SetStage(ExecutionStage.Triggered);
                return CommandExecutor.TriggerOutcome.Success(before);
            },
            1000,
            15);
        executor = exec;
        var reqObj = new CommandRequest
        {
            protocolVersion = 1,
            commandId = commandId,
            commandType = "use_battle_item",
            expectedBattleId = before.state.battleId,
            expectedStateHash = before.state.stateHash,
            timeoutMs = timeoutMs,
            payload = new CommandPayload
            {
                itemSource = "inventory",
                itemIndex = 2
            }
        };
        bool stop = false;
        var drain = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                if (dispatcher.PendingCount > 0) dispatcher.Drain();
                else Thread.Sleep(5);
            }
        });
        drain.Start();
        try
        {
            return exec.Execute(reqObj, CancellationToken.None, out httpStatus);
        }
        finally
        {
            Volatile.Write(ref stop, true);
            drain.Join(1000);
        }
    }

    private static void CheckCachedItemEnding(string session, long consumedSeq, long terminalSeq, bool expected)
    {
        var before = MakeBattleItemDecisionSnapshot("s1", "b1", 10, "h10", false, true);
        var consumed = MakeBattleItemDecisionSnapshot("s1", "b1", consumedSeq, "spent", true, false, 0);
        var terminal = MakeBattleItemDecisionSnapshot(session, "b1", terminalSeq, "ended", false, true);
        terminal.state.battleEnded = true;
        terminal.state.inBattle = false;
        int polls = 0, code;
        CommandExecutor executor;
        CommandHistoryStore history;
        var result = ExecuteBattleItemSettlementCase("item-ending-" + session + "-" + consumedSeq + "-" + terminalSeq,
            before, () => ++polls == 1 ? consumed : terminal, 1000, out code, out executor, out history);
        Assert(polls == 2, "Requires consumption before the terminal poll.");
        if (expected)
            Assert(code == 200 && result.ok && result.status == CommandStatus.Succeeded &&
                result.verification.evidenceType == "BATTLE_POTION_USED", "Lost valid cached consumption.");
        else
            Assert(code == 504 && !result.ok && result.status == CommandStatus.OutcomeUnknown &&
                !result.verification.effectObserved, "Stale terminal frame reused cached consumption.");
    }

    private static void Test_BattleItemSettlementBinding()
    {
        DecisionSnapshotDto before = MakeBattleItemDecisionSnapshot("s1", "b1", 10, "h10", false, true);

        // 1. Normal path: same session, same battle, strictly later sequence, item consumed -> 200 SUCCEEDED + history + duplicate + conflict.
        int code;
        CommandExecutor exec;
        CommandHistoryStore history;
        CommandResultDto okRes = ExecuteBattleItemSettlementCase(
            "item-ok",
            before,
            () => MakeBattleItemDecisionSnapshot("s1", "b1", 11, "h11", true, true),
            1000,
            out code,
            out exec,
            out history);
        Assert(code == 200 && okRes.ok && okRes.status == CommandStatus.Succeeded
            && okRes.executionStage == ExecutionStage.Completed
            && okRes.verification != null && okRes.verification.effectObserved
            && okRes.verification.evidenceType == "BATTLE_POTION_USED"
            && okRes.verification.beforeSequence == 10 && okRes.verification.afterSequence == 11,
            "Normal battle item settlement should succeed with BATTLE_POTION_USED evidence.");

        CommandResultDto storedOk;
        ErrorResponseDto lookupErr;
        int lookupCode;
        Assert(exec.TryGetCommandResult("item-ok", out storedOk, out lookupCode, out lookupErr)
            && lookupCode == 200 && storedOk.ok && storedOk.status == CommandStatus.Succeeded
            && storedOk.verification != null && storedOk.verification.evidenceType == "BATTLE_POTION_USED",
            "GET /result should return the recorded SUCCEEDED battle item receipt.");

        int dupCode;
        CommandResultDto dupRes = exec.Execute(new CommandRequest
        {
            protocolVersion = 1,
            commandId = "item-ok",
            commandType = "use_battle_item",
            expectedBattleId = "b1",
            expectedStateHash = "h10",
            payload = new CommandPayload { itemSource = "inventory", itemIndex = 2 }
        }, CancellationToken.None, out dupCode);
        Assert(dupCode == 200 && dupRes.duplicate && dupRes.ok && dupRes.status == CommandStatus.Succeeded,
            "Replaying identical use_battle_item commandId should return duplicate SUCCEEDED receipt.");

        int conflictCode;
        CommandResultDto conflictRes = exec.Execute(new CommandRequest
        {
            protocolVersion = 1,
            commandId = "item-ok",
            commandType = "use_battle_item",
            expectedBattleId = "b1",
            expectedStateHash = "h10",
            payload = new CommandPayload { itemSource = "inventory", itemIndex = 3 }
        }, CancellationToken.None, out conflictCode);
        Assert(conflictCode == 409 && !conflictRes.ok && conflictRes.errorCode == "IDEMPOTENCY_KEY_CONFLICT",
            "Reusing use_battle_item commandId for a different slot must conflict with 409.");

        // 2. Stale sequence with item already spent must NEVER return 200 SUCCEEDED.
        foreach (long staleSeq in new[] { 10L, 9L })
        {
            CommandResultDto staleSpent = ExecuteBattleItemSettlementCase(
                "item-stale-seq-" + staleSeq,
                before,
                () => MakeBattleItemDecisionSnapshot("s1", "b1", staleSeq, "h10-spent", true, true),
                1000,
                out code,
                out exec,
                out history);
            Assert(code == 504 && !staleSpent.ok && staleSpent.status == CommandStatus.OutcomeUnknown
                && staleSpent.errorCode == "EFFECT_INDETERMINATE"
                && staleSpent.errorMessage == "BATTLE_ITEM_BINDING_CHANGED"
                && staleSpent.verification != null && !staleSpent.verification.effectObserved,
                "Stale sequence=" + staleSeq + " must classify as OUTCOME_UNKNOWN, got http=" + code
                    + " status=" + staleSpent.status + " err=" + staleSpent.errorCode + "/" + staleSpent.errorMessage);
            CommandResultDto storedStale;
            Assert(exec.TryGetCommandResult("item-stale-seq-" + staleSeq, out storedStale, out lookupCode, out lookupErr)
                && storedStale.status == CommandStatus.OutcomeUnknown && !storedStale.ok,
                "History must record OUTCOME_UNKNOWN for stale sequence battle item settlement.");
        }

        // 3. Cross-session snapshot (same battleId, different/empty sessionId) with item spent must NEVER return 200 SUCCEEDED.
        foreach (string wrongSession in new[] { "s2", "" })
        {
            string id = "item-wrong-session-" + (string.IsNullOrEmpty(wrongSession) ? "empty" : wrongSession);
            CommandResultDto wrongSessRes = ExecuteBattleItemSettlementCase(
                id,
                before,
                () => MakeBattleItemDecisionSnapshot(wrongSession, "b1", 11, "h11", true, true),
                1000,
                out code,
                out exec,
                out history);
            Assert(code == 504 && !wrongSessRes.ok && wrongSessRes.status == CommandStatus.OutcomeUnknown
                && wrongSessRes.errorCode == "EFFECT_INDETERMINATE"
                && wrongSessRes.errorMessage == "BATTLE_ITEM_BINDING_CHANGED"
                && wrongSessRes.verification != null && !wrongSessRes.verification.effectObserved,
                "Cross-session snapshot sessionId='" + wrongSession + "' must classify as OUTCOME_UNKNOWN, got http=" + code
                    + " status=" + wrongSessRes.status + " err=" + wrongSessRes.errorCode + "/" + wrongSessRes.errorMessage);
        }

        // 4. Stale sequence with item unchanged must NOT classify as 409 FAILED / ACTION_NO_EFFECT after 600ms.
        CommandResultDto staleNoOp = ExecuteBattleItemSettlementCase(
            "item-stale-noop",
            before,
            () => MakeBattleItemDecisionSnapshot("s1", "b1", 10, "h10", false, true, stableMs: 500),
            1200,
            out code,
            out exec,
            out history);
        Assert(code == 504 && !staleNoOp.ok && staleNoOp.status == CommandStatus.OutcomeUnknown
            && staleNoOp.errorCode == "EFFECT_INDETERMINATE"
            && staleNoOp.errorMessage == "BATTLE_ITEM_BINDING_CHANGED",
            "Stale unchanged snapshot must not return ACTION_NO_EFFECT; got http=" + code
                + " status=" + staleNoOp.status + " err=" + staleNoOp.errorCode + "/" + staleNoOp.errorMessage);

        // 5. Transient stale (not ready) poll followed by valid later confirmed poll must still succeed.
        int transientCount = 0;
        CommandResultDto recovered = ExecuteBattleItemSettlementCase(
            "item-transient-stale",
            before,
            () => ++transientCount == 1
                ? MakeBattleItemDecisionSnapshot("s1", "b1", 10, "h10", false, false, stableMs: 0)
                : MakeBattleItemDecisionSnapshot("s1", "b1", 11, "h11", true, true, stableMs: 500),
            1000,
            out code,
            out exec,
            out history);
        Assert(code == 200 && recovered.ok && recovered.status == CommandStatus.Succeeded
            && recovered.verification != null && recovered.verification.effectObserved
            && recovered.verification.evidenceType == "BATTLE_POTION_USED",
            "Transient stale unready poll followed by valid later snapshot should succeed.");

        // 6. Prior confirmed observation in same encounter must NOT settle on a subsequent cross-session poll.
        int crossAfterConfirmCount = 0;
        CommandResultDto crossAfterConfirm = ExecuteBattleItemSettlementCase(
            "item-cross-after-confirm",
            before,
            () => ++crossAfterConfirmCount == 1
                ? MakeBattleItemDecisionSnapshot("s1", "b1", 11, "h11", true, false, stableMs: 0)
                : MakeBattleItemDecisionSnapshot("s2", "b1", 12, "h12", true, true, stableMs: 500),
            1000,
            out code,
            out exec,
            out history);
        Assert(code == 504 && !crossAfterConfirm.ok && crossAfterConfirm.status == CommandStatus.OutcomeUnknown
            && crossAfterConfirm.errorCode == "EFFECT_INDETERMINATE"
            && crossAfterConfirm.errorMessage == "BATTLE_ITEM_BINDING_CHANGED",
            "Cached confirmation must not settle on a subsequent cross-session snapshot.");
    }

    private static void Test_BookLearningRecipient()
    {
        var world = new WorldSnapshotDto();
        world.party.Add(new PartyMemberDto { key = "Joey", skillKeys = new List<string> { "basic", "heal" } });
        world.lucySkills.Add("draw");
        var original = WorldBookLearning.Skills(world, "Joey");
        Assert(WorldBookLearning.HasLearned(original, new List<string> { "heal", "heal" }, "heal"),
            "learning an additional copy may replace a basic skill");
        Assert(!WorldBookLearning.HasLearned(original, new List<string> { "basic", "heal", "attack" }, "heal"),
            "learning another skill must not confirm");
        Assert(WorldBookLearning.Skills(world, "absent") == null && WorldBookLearning.Skills(world, "Lucy")[0] == "draw",
            "recipient must be identified");
    }

    private static void Test_TooltipTargetGuards()
    {
        var world = new WorldSnapshotDto { sceneMode = "battle", sessionId = "s" };
        var battle = new DecisionSnapshotDto {
            state = new GameStateSnapshot { sessionId = "s", stateHash = "h", battleId = "b" },
            actionReadiness = new ActionReadinessDto { ready = true }
        };
        battle.state.hand.Add(new HandCardDto { instanceId = 1, masked = true });
        var query = new System.Collections.Specialized.NameValueCollection {
            { "scope", "hand" }, { "sessionId", "s" }, { "stateHash", "h" }, { "battleId", "b" }, { "cardInstanceId", "1" }
        };
        Assert(PlayerTooltip.Inspect(query, world, () => battle, null) is ErrorResponseDto, "masked card refused");
        world.sceneMode = "select_skill";
        world.stateHash = "h";
        world.selectSkill = new ModalSelectionDto { optionsComplete = true, modalSessionId = "m", modalRevision = 2 };
        query.Remove("battleId");
        query["scope"] = "option";
        query["modalSessionId"] = "m";
        query["modalRevision"] = "1";
        Assert(PlayerTooltip.Inspect(query, world, () => { throw new Exception("unexpected battle read"); }, null)
            is ErrorResponseDto, "stale world modal refused");
    }

    private static void Test_SkillChoiceHandoff()
    {
        var previous = new ModalSelectionDto { modalType = "SelectSkillList", modalSessionId = "modal_10" };
        var gap = new ActionReadinessDto { modalState = "CLOSED", reason = "DELAY_WAIT_ACTIVE", ready = false };
        Assert(CommandExecutor.AwaitSkillChoiceHandoff(previous, gap), "Do not settle between material pages.");
        gap.modalState = "OPEN";
        Assert(!CommandExecutor.AwaitSkillChoiceHandoff(previous, gap), "Let the next choice through.");
        gap.modalState = "UNKNOWN";
        Assert(!CommandExecutor.AwaitSkillChoiceHandoff(previous, gap), "Never grant closure on UNKNOWN.");
        gap.modalState = "CLOSED";
        gap.ready = true;
        Assert(!CommandExecutor.AwaitSkillChoiceHandoff(previous, gap), "Completed chain.");
        gap.ready = false;
        previous.modalType = "SelectItemUI";
        Assert(!CommandExecutor.AwaitSkillChoiceHandoff(previous, gap), "Unrelated modal.");
    }

    private static void Test_StatusHint()
    {
        Assert(PlayerTooltip.NativeBuffHint(null) == "EMPTY_BASE_DESCRIPTION_TRY_VIEW_NATIVE" &&
            PlayerTooltip.NativeBuffHint("Protected by &a.") == "TEMPLATE_DESCRIPTION_TRY_VIEW_NATIVE" &&
            PlayerTooltip.NativeBuffHint("Protected by &target.") == "TEMPLATE_DESCRIPTION_TRY_VIEW_NATIVE" &&
            PlayerTooltip.NativeBuffHint("&myname &name") == "TEMPLATE_DESCRIPTION_TRY_VIEW_NATIVE" &&
            PlayerTooltip.NativeBuffHint("A & B") == null && PlayerTooltip.NativeBuffHint("A &amp; B") == null &&
            PlayerTooltip.NativeBuffHint("Damage +10%") == null,
            "distinguish absent and unresolved descriptions from complete text");
    }

    private static void Test_FixedUseHistory()
    {
        var history = new GameStateReader.FixedUseHistory();
        var potion = new object();
        var protect = new object();
        Assert(!history.ThisTurn(potion, 11, false) && history.ThisTurn(potion, 11, true) &&
            history.ThisTurn(potion, 11, true) && !history.ThisTurn(potion, 12, true) &&
            history.ThisTurn(protect, 12, true) && !history.ThisTurn(protect, 13, true),
            "two observed casts at T11 and T12 are not new casts at T13");
        Assert(!history.ThisTurn(potion, 13, false) && history.ThisTurn(potion, 13, true), "actual button reset");
        history.Clear();
        Assert(history.ThisTurn(potion, 1, true), "new battle");
        var fixedSkill = new FixedAbilityDto { usedThisTurn = true, spentForBattle = true };
        Assert(ActionEnumerator.FixedUnavailableReason(fixedSkill.Clone()) == "FIXED_ABILITY_SPENT_FOR_BATTLE",
            "one-time lock takes precedence");
        fixedSkill.spentForBattle = null;
        Assert(ActionEnumerator.FixedUnavailableReason(fixedSkill) == "FIXED_ABILITY_USED_THIS_TURN", "ordinary use");
    }

    private static void Test_FixedTooltip()
    {
        var query = new System.Collections.Specialized.NameValueCollection {
            { "sessionId", "s" }, { "stateHash", "h" }, { "battleId", "b" }, { "actorId", "ally_2" },
            { "name", "Same" }, { "skillKey", "key" }
        };
        var state = new GameStateSnapshot { sessionId = "s", stateHash = "h", battleId = "b" };
        var snapshot = new DecisionSnapshotDto { state = state, actionReadiness = new ActionReadinessDto { ready = true } };
        var fixedSkill = new FixedAbilityDto { name = "Same", skillKey = "key", inactive = true };
        state.allies.Add(new ActorDto { id = "ally_1", fixedAbility = fixedSkill.Clone() });
        state.allies.Add(new ActorDto { id = "ally_2", fixedAbility = fixedSkill });
        Assert(ReferenceEquals(PlayerTooltip.FixedBinding(query, snapshot), fixedSkill),
            "select the observed ally even for duplicate names and cooldowns");
        var prior = GameStateReader.ComputeStateHash(state);
        fixedSkill.skillKey = "other";
        Assert(PlayerTooltip.FixedBinding(query, snapshot) == null && GameStateReader.ComputeStateHash(state) != prior,
            "same name, replaced skill");
        fixedSkill.skillKey = "key";
        state.stateHash = "changed";
        Assert(PlayerTooltip.FixedBinding(query, snapshot) == null, "stale snapshot");
        state.stateHash = "h";
        snapshot.actionReadiness.targetSelecting = true;
        Assert(PlayerTooltip.FixedBinding(query, snapshot) == null, "do not hover while aiming");
        snapshot.actionReadiness.targetSelecting = false;
        snapshot.modalSelection = new ModalSelectionDto();
        Assert(PlayerTooltip.FixedBinding(query, snapshot) == null, "a modal is in front");
        snapshot.modalSelection = null;
        state.allies.Add(state.allies[1]);
        Assert(PlayerTooltip.FixedBinding(query, snapshot) == null, "ambiguous actor");
    }

    private static void Test_BattleOnlyItem()
    {
        var option = new ModalOptionDto { name = "visible", battleOnly = true };
        var relic = new BattleRelicDto { slotIndex = 1, key = "visible", battleOnly = true };
        var state = new GameStateSnapshot { relics = new List<BattleRelicDto> { relic } };
        var hash = GameStateReader.ComputeStateHash(state);
        var row = option.Clone();
        var copy = relic.Clone();
        option.battleOnly = relic.battleOnly = null;
        Assert(row.battleOnly == true && copy.battleOnly == true && GameStateReader.ComputeStateHash(state) != hash,
            "a temporary selection and its equipped state stay attributable");
        Assert(!StateSerializer.SerializeObject(option).Contains("battleOnly") &&
            !StateSerializer.SerializeObject(relic).Contains("battleOnly"), "no inferred status for other items");
    }

    private sealed class TestCasterText : Buff
    {
        public override string DescExtended() { return BuffData.Description.Replace("&caster", Usestate_F.Info.Name); }
    }

    private sealed class TestOtherText : Buff
    {
        public override string DescExtended() { throw new Exception("Never call this"); }
    }

    private static void Test_InlineBody()
    {
        Assert(PlayerTooltip.PassiveBody("first<Hard>hidden\npart</Hard>last<Hard>tail") == "firstlast",
            "Do not leak difficulty-only clauses before native inspection.");
        var field = typeof(Skill_Extended).GetField("_Des",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        foreach (var type in new[] { typeof(Skill_Extended), typeof(Extended_Joey_7_3), typeof(Extended_Joey_7_4),
            typeof(Extended_Joey_7_6), typeof(Extended_Joey_7_7), typeof(Extended_Joey_7_8), typeof(UnreviewedInline) })
        {
            var ext = (Skill_Extended)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
            field.SetValue(ext, "<b>heal</b> &a");
            bool readable = type == typeof(Skill_Extended) || AuditedTooltipModules.Contains(type.Module.ModuleVersionId);
            Assert(PlayerTooltip.InlineBody(ext) == (readable ? "heal &a" : null),
                "Read the base or reviewed template only, without a battle owner");
            ext.Data = (GameDataEditor.GDESkillExtendedData)System.Runtime.Serialization.FormatterServices
                .GetUninitializedObject(typeof(GameDataEditor.GDESkillExtendedData));
            ext.Data.IsIcon_Path = "badge";
            Assert(PlayerTooltip.InlineBody(ext) == null, "Badge is separate from the main body");
        }
        var json = StateSerializer.SerializeObject(PlayerTooltip.DescribeSkill("test", "heal &a", null, null));
        Assert(json.Contains("TEMPLATE_DESCRIPTION_TRY_VIEW_NATIVE") && json.Contains("\"partial\":true"),
            "Base templates advertise native lookup");
        Assert(PlayerTooltip.HasTemplate("额外恢复 &heal_amount2。") &&
            !PlayerTooltip.HasTemplate("AT&T &amp; A & B"), "mod tokens and ordinary ampersands");
        var direct = typeof(B_Taunt).GetMethod("DescExtended", Type.EmptyTypes).GetMethodBody().GetILAsByteArray();
        var debug = new byte[] { 0 }.Concat(direct.Take(37)).Concat(new byte[] { 10, 43, 0, 6, 42 }).ToArray();
        Assert(PassiveStatusText.DirectReturn(debug).SequenceEqual(direct), "Debug local return");
        debug[40] = 1;
        Assert(PassiveStatusText.DirectReturn(debug).Length == 43, "Reject branch skipping local load");
        Assert(PassiveStatusText.Substitute("优先攻击&target。", typeof(B_Taunt), "甲") == "优先攻击甲。",
            "Verified native caster substitution");
        Assert(PassiveStatusText.Substitute("&target", typeof(Buff), "甲") == "&target" &&
            PassiveStatusText.Substitute("&target", typeof(B_Taunt), "") == "&target",
            "Do not guess semantics or missing names");
        Assert(PassiveStatusText.Substitute("&caster &a", typeof(TestCasterText), "乙") == "乙 &a",
            "Third party literal can differ");
        Assert(PassiveStatusText.Substitute("&caster", typeof(TestOtherText), "乙") == "&caster",
            "Do not invoke or interpret other callbacks");
    }

    private static void Test_SkillEffectSummary()
    {
        var lines = new List<string>();
        PlayerTooltip.AddStatusLine(lines, false, null, " ");
        PlayerTooltip.AddStatusLine(lines, false, "weak", null);
        PlayerTooltip.AddStatusLine(lines, false, "weak", null);
        PlayerTooltip.AddStatusLine(lines, true, "weak", null);
        Assert(lines.Count == 2 && lines[0] != lines[1], "deduplicate within one side only");
        Assert(PlayerTooltip.PanelBody("swift", new[] { null, "swift", "poison", "  " }) == "swift\npoison" &&
            PlayerTooltip.PanelBody(null, new[] { "effect" }) == "effect" &&
            PlayerTooltip.PanelBody(null, new[] { "" }) == null, "include separately rendered buff text");
        var hand = new HandCardDto { previewHeal = 19, instanceId = 15 };
        var summary = StateSerializer.SerializeObject(PlayerTooltip.EffectSummary("ray", lines, hand));
        Assert(summary.Contains("base_effects") && summary.Contains("19") && summary.Contains("partial"), "effect and preview");
        hand.masked = true;
        Assert(PlayerTooltip.EffectSummary("ray", lines, hand) is ErrorResponseDto, "masked row");
        Assert(StateSerializer.SerializeObject(PlayerTooltip.EffectSummary("ray", new List<string>(), null))
            .Contains("unavailable"), "do not manufacture a body");
    }

    private static void Test_HandTooltipWarnings()
    {
        var hand = new HandCardDto { instanceId = 21, icons = new List<HandIconDto> {
            new HandIconDto { name = "visible warning", iconGroup = 7, text = "cost of using the card" } } };
        var lines = new List<string> { "panel only" };
        var tip = PlayerTooltip.DescribeSkill("same", "body", lines, hand);
        hand.icons[0].text = "changed";
        var json = StateSerializer.SerializeObject(tip);
        Assert(json.Contains("cost of using the card") && !json.Contains("changed") &&
            json.Contains("instanceId") && lines.Count == 1, "preserve observed badge facts outside the native lines");
        hand.masked = true;
        Assert(PlayerTooltip.DescribeSkill("same", "body", lines, hand) is ErrorResponseDto,
            "a masked hand row cannot contribute details");
        Assert(!StateSerializer.SerializeObject(PlayerTooltip.DescribeSkill("same", "body", null, null))
            .Contains("icons"), "non-hand selection retains its original shape");
    }

    private static void Test_KingImmunity()
    {
        foreach (var type in new[] { typeof(B_S4_King_P1_Half), typeof(B_S4_King_P2Start_S) })
        {
            Assert(ActionEnumerator.KingDamageImmunity(type, true, false) &&
                !ActionEnumerator.KingDamageImmunity(type, false, false) &&
                !ActionEnumerator.KingDamageImmunity(type, true, true),
                "do not infer the next phase from a hidden or expired icon");
        }
        Assert(!ActionEnumerator.KingDamageImmunity(typeof(Buff), true, false), "not every buff means immunity");
    }

    private static void Test_BossClickVeto()
    {
        var extensions = new List<Skill_Extended> { null };
        Assert(ActionEnumerator.AllowsTargetClick(true, 0, extensions), "no generic ban on a downed Phoenix");
        foreach (var type in new[] { typeof(S_S4_King_P2Start_1), typeof(S_Queen_7),
            typeof(S_ShadowPriest_12), typeof(S_ShadowPriest_3) })
        {
            extensions.Add((Skill_Extended)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type));
            Assert(!ActionEnumerator.AllowsTargetClick(true, 0, extensions) &&
                !ActionEnumerator.AllowsTargetClick(true, -1, extensions) &&
                ActionEnumerator.AllowsTargetClick(true, 1, extensions) &&
                ActionEnumerator.AllowsTargetClick(false, -1, extensions), type.Name + " checks the Phoenix HP boundary");
            extensions.RemoveAt(1);
        }
    }

    private static void Test_BossSkillUsage()
    {
        Assert(GameStateReader.UsageKeyword(false, false) == null &&
            GameStateReader.UsageKeyword(false, true) == "disposable" &&
            GameStateReader.UsageKeyword(true, false) == "exclude" &&
            GameStateReader.UsageKeyword(true, true) == "exclude", "match native tooltip precedence");
        var state = new GameStateSnapshot();
        var skill = new FixedAbilityDto();
        state.allies.Add(new ActorDto { id = "ally_1", fixedAbility = skill });
        var hand = new HandCardDto { instanceId = 7 };
        state.hand.Add(hand);
        var prior = GameStateReader.ComputeStateHash(state);
        skill.keywords = new List<string> { "disposable" };
        var changed = GameStateReader.ComputeStateHash(state);
        Assert(changed != prior, "one-time fixed availability affects the state hash");
        var captured = skill.Clone();
        skill.keywords[0] = "exclude";
        Assert(captured.keywords[0] == "disposable" && changed != GameStateReader.ComputeStateHash(state),
            "the older fixed skill receipt cannot change");
        hand.keywords.Add("exclude");
        var marked = GameStateReader.ComputeStateHash(state);
        hand.keywords[0] = "disposable";
        Assert(GameStateReader.ComputeStateHash(state) != marked, "a visible keyword switch changes the hand");
        hand.masked = true;
        var hidden = GameStateReader.ComputeStateHash(state);
        Assert(hand.Clone().keywords.Count == 0, "masked receipts do not expose keywords");
        hand.keywords.Clear();
        Assert(hidden == GameStateReader.ComputeStateHash(state), "masked keywords cannot influence the hash");
    }

    private static void Test_HandIcons()
    {
        var registry = new BattleEntityRegistry();
        var a = new object();
        var b = new object();
        int group = registry.DisplayGroup(a);
        Assert(group == registry.DisplayGroup(a) && group != registry.DisplayGroup(b), "Display equality.");
        registry.Reset();
        Assert(group == registry.DisplayGroup(b), "Fresh labels in a new battle.");
        var card = new HandCardDto { instanceId = 1, handIndex = 0 };
        var state = new GameStateSnapshot();
        state.hand.Add(card);
        var plain = GameStateReader.ComputeStateHash(state);
        card.icons = new List<HandIconDto> { new HandIconDto { iconGroup = group, name = "label" } };
        var marked = GameStateReader.ComputeStateHash(state);
        Assert(plain != marked, "A visible mark changes decision evidence.");
        var copy = card.Clone();
        card.icons[0].iconGroup++;
        Assert(copy.icons[0].iconGroup == group && GameStateReader.ComputeStateHash(state) != marked,
            "Receipt survives replacement of a mark.");
        card.masked = true;
        var hidden = GameStateReader.ComputeStateHash(state);
        Assert(card.Clone().icons == null, "Do not carry badges over to a masked card.");
        card.icons = null;
        Assert(GameStateReader.ComputeStateHash(state) == hidden, "No hidden badge differences.");
    }

    private static void Test_HumanControl()
    {
        var dispatcher = new MainThreadDispatcher();
        var exec = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
            (ms, frames) => null, null, (req, play, ms, frames, tracker) =>
            { throw new Exception("Must not dispatch"); }, 1000, 15);
        foreach (string kind in new[] { "play_card", "overworld_move_direction", "end_turn" })
        {
            bool held = false;
            exec.HumanControlRequested = () => { held = exec.IsActionInFlight; return true; };
            var req = PlayReq("hold-" + kind, 2);
            req.commandType = kind;
            int code;
            var result = exec.Execute(req, CancellationToken.None, out code);
            Assert(held && code == 409 && result.errorCode == "HUMAN_CONTROL" && !result.retryable &&
                !exec.IsActionInFlight && dispatcher.PendingCount == 0, "Reject before dispatch " + kind);
            exec.HumanControlRequested = () => false;
            var duplicate = exec.Execute(req, CancellationToken.None, out code);
            Assert(duplicate.duplicate && duplicate.errorCode == "HUMAN_CONTROL" && dispatcher.PendingCount == 0,
                "Rejected command cannot run on handback " + kind);
        }
        exec.HumanControlRequested = () => { throw new System.IO.IOException(); };
        Assert(exec.HumanControl, "Unreadable control must not authorize actions");
        exec.HumanControlRequested = () => false;
        Assert(!exec.HumanControl, "Explicit release");
    }

    private sealed class UnreviewedInline : Skill_Extended
    {
        public override string ExtendedDes() { throw new Exception("Must not call extension code."); }
    }

    private static readonly Guid[] AuditedTooltipModules = {
        new Guid("8c332201-57dd-4e3d-9374-38c16172bf2d"),
        new Guid("11de4614-cf07-457f-bc3a-9752786aec56")
    };

    private static void Test_TooltipModules()
    {
        // Use metadata, never construct native buffs or run their initializers.
        using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(Buff).Assembly.Location))
        {
            var types = assembly.MainModule.Types.Select(t => t.FullName).ToArray();
            var cached = new[] { "B_Joey_T_0", "B_Lian_10_S", "B_SilverStein_T_2" };
            var templates = new[] { "Extended_Joey_7_3", "Extended_Joey_7_4", "Extended_Joey_7_6",
                "Extended_Joey_7_7", "Extended_Joey_7_8" };
            foreach (var module in AuditedTooltipModules.Concat(new[] {
                Guid.Empty, new Guid("11de4614-cf07-457f-bc3a-9752786aec57") }))
            {
                bool audited = AuditedTooltipModules.Contains(module);
                Assert(LocalBuffInitializers.IsReviewedModule(module) == audited, "Selector module " + module);
                Assert(SkillPreviewSafety.ReviewedExtension(module, "Leryn_8_Ex", "") == audited,
                    "Nested extension module " + module);
                int localCount = 0, initCount = 0;
                foreach (var type in types)
                {
                    bool local = LocalBuffInitializers.Matches(module, type);
                    bool init = SkillPreviewSafety.ReviewedInit(module, type, true);
                    if (local) localCount++;
                    if (init) initCount++;
                    Assert(!local || (audited && init), "Local initializer " + module + " " + type);
                    Assert(SkillPreviewSafety.ReviewedInit(module, type, false) == (init && !cached.Contains(type)),
                        "Cache requirement " + module + " " + type);
                    Assert(LocalBuffInitializers.HasStatTemplate(module, type) == (audited && templates.Contains(type)),
                        "Inline template " + module + " " + type);
                }
                Assert(localCount == (audited ? 161 : 0) && initCount == (audited ? 183 : 0),
                    "Generated and manual initializer counts " + module);
            }
        }
    }

    private static void Test_ReviewedInit()
    {
        foreach (var module in AuditedTooltipModules) CheckReviewedInit(module);
    }

    private static void CheckReviewedInit(Guid module)
    {
        Assert(SkillPreviewSafety.ReviewedInit(module, "B_SilverStein_6", false), "Temporary stats only.");
        Assert(SkillPreviewSafety.ReviewedInit(module, "S_Lian_2", false) &&
            SkillPreviewSafety.ReviewedInit(module, "B_Taunt", false) &&
            SkillPreviewSafety.ReviewedInit(module, "B_Public_26_T", false) &&
            SkillPreviewSafety.ReviewedInit(module, "Common_Buff_Rest", false) &&
            !SkillPreviewSafety.ReviewedInit(Guid.Empty, "S_Lian_2", true) &&
            !SkillPreviewSafety.ReviewedInit(module, "S_Lian_2_clone", true), "Exact generated entry.");
        Assert(!SkillPreviewSafety.ReviewedInit(module, "B_Mement_P_S", true) &&
            !SkillPreviewSafety.ReviewedInit(module, "B_MissChain_T_3", true) &&
            !SkillPreviewSafety.ReviewedInit(module, "B_ProgramMaster_1_Select_T", true),
            "Team AP and selector-only paths must stay outside general preview.");
        foreach (string type in new[] { "B_Joey_T_0", "B_Lian_10_S" })
            Assert(SkillPreviewSafety.ReviewedInit(module, type, true) &&
                !SkillPreviewSafety.ReviewedInit(module, type, false), "cached stats required for " + type);
        foreach (string type in new[] { "B_Joey_T_7", "B_Joey_T_8", "B_Joey_10_T", "B_Joey_12_T",
            "B_Lian_4_T", "B_Lian_P_0", "B_Lian_P_0_NoApBonus_Ver", "B_Lian_P_1", "B_Lian_2_S", "B_Lian_11_T" })
            Assert(SkillPreviewSafety.ReviewedInit(module, type, false) &&
                !SkillPreviewSafety.ReviewedInit(Guid.Empty, type, false) &&
                !SkillPreviewSafety.ReviewedInit(module, type + "_clone", true), "exact status only " + type);
        Assert(SkillPreviewSafety.ReviewedInit(module, "B_SilverStein_T_2", true), "Cached caster.");
        Assert(!SkillPreviewSafety.ReviewedInit(module, "B_SilverStein_T_2", false), "Stale stats.");
        Assert(!SkillPreviewSafety.ReviewedInit(Guid.Empty, "B_SilverStein_6", true), "Different assembly.");
        Assert(!SkillPreviewSafety.ReviewedInit(module, "B_SilverStein_6_derived", true), "Not reviewed.");
        Assert(!SkillPreviewSafety.ReviewedInit(module, "B_PopcornGirl_3", true), "Spends AP.");
        Assert(!SkillPreviewSafety.ReviewedInit(module, "B_LBossFirst_Phase3_Summon_Revive", true), "Queues an action.");
        foreach (string status in new[] { "B_FanaticBoss_BonusEffect", "B_DarkCross", "LerynMainBuff" })
        {
            Assert(SkillPreviewSafety.ReviewedInit(module, status, false), "Reviewed status " + status);
            Assert(!SkillPreviewSafety.ReviewedInit(Guid.Empty, status, true), "Unknown build " + status);
        }
        Assert(!SkillPreviewSafety.ReviewedInit(module, "B_Leryn_8", true), "Needs nested extension checks.");
        Assert(SkillPreviewSafety.ReviewedExtension(module, "Leryn_8_Ex", null), "Reviewed constructor.");
        Assert(!SkillPreviewSafety.ReviewedExtension(module, "Leryn_8_Ex", "asset"), "Would load a sprite.");
        Assert(!SkillPreviewSafety.ReviewedExtension(module, "Other", null), "Unreviewed constructor.");
        Assert(!SkillPreviewSafety.ReviewedExtension(Guid.Empty, "Leryn_8_Ex", null), "Changed module.");
    }

    private static void Test_TagPreview()
    {
        Assert(SkillPreviewSafety.ChangesSharedTag(GameDataEditor.GDEItemKeys.BuffTag_DOT, 1, 0, 0), "DOT hit bonus.");
        Assert(SkillPreviewSafety.ChangesSharedTag(GameDataEditor.GDEItemKeys.BuffTag_Debuff, 0, -1, 0), "Negative debuff bonus.");
        Assert(SkillPreviewSafety.ChangesSharedTag(GameDataEditor.GDEItemKeys.BuffTag_CrowdControl, 0, 0, 2), "Control bonus.");
        Assert(!SkillPreviewSafety.ChangesSharedTag(GameDataEditor.GDEItemKeys.BuffTag_DOT, 0.5f, 1, 2),
            "Native cast to int and unrelated hit categories.");
    }

    private static void Test_HandTooltipBinding()
    {
        var query = new System.Collections.Specialized.NameValueCollection {
            { "sessionId", "s" }, { "stateHash", "h" }, { "battleId", "b" }, { "cardInstanceId", "21" }
        };
        var card = new HandCardDto { name = "same", key = "k", instanceId = 21, handIndex = 0 };
        var snapshot = new DecisionSnapshotDto {
            state = new GameStateSnapshot { sessionId = "s", stateHash = "h", battleId = "b" },
            actionReadiness = new ActionReadinessDto { ready = true }
        };
        var current = new HandCardDto { name = "same", key = "k", instanceId = 21, handIndex = 0 };
        snapshot.state.hand.Add(current);
        Assert(PlayerTooltip.HandBinding(query, snapshot, card), "Live hand.");
        current.instanceId++;
        Assert(!PlayerTooltip.HandBinding(query, snapshot, card), "Other instance.");
        current.instanceId--;
        current.masked = true;
        Assert(!PlayerTooltip.HandBinding(query, snapshot, card), "Masked.");
        current.masked = false;
        snapshot.actionReadiness.targetSelecting = true;
        Assert(!PlayerTooltip.HandBinding(query, snapshot, card), "Target selection.");
        snapshot.actionReadiness.targetSelecting = false;
        snapshot.modalSelection = new ModalSelectionDto();
        Assert(!PlayerTooltip.HandBinding(query, snapshot, card), "Modal covering the hand.");
        snapshot.modalSelection = null;
        snapshot.state.stateHash = "changed";
        Assert(!PlayerTooltip.HandBinding(query, snapshot, card), "State changed.");
    }

    private static void Test_BuffIconSelection()
    {
        object original = new object(), a = new object(), b = new object();
        Assert(PlayerTooltip.SelectBuffIcon(original, new[] { a, b, original }) == original,
            "A card can mirror the primary status on several hand buttons.");
        Assert(PlayerTooltip.SelectBuffIcon(original, new[] { original, a, b }) == original, "Order independent.");
        Assert(PlayerTooltip.SelectBuffIcon(original, new[] { a, b }) == null, "Ambiguous mirrors without a visible original.");
        Assert(PlayerTooltip.SelectBuffIcon(original, new object[0]) == null, "Hidden status.");
        Assert(PlayerTooltip.SelectBuffIcon(original, new[] { a }) == a, "A unique matching visible icon still works.");
    }

    private static void Test_RecruitmentOption()
    {
        var option = new ModalOptionDto { optionId = "opt_1", key = "k", owner = "recruit" };
        option.worldSkill = (Skill)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Skill));
        option.worldLearner = (Character)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Character));
        var modal = new ModalSelectionDto { modalSessionId = "m1", modalRevision = 1 };
        modal.options.Add(option);
        var after = modal.Clone();
        Assert(!PlayerTooltip.SameWorldOption(modal, after, option), "Detached DTO is not a live row.");
        after.options[0].worldSkill = option.worldSkill;
        after.options[0].worldLearner = option.worldLearner;
        Assert(PlayerTooltip.SameWorldOption(modal, after, option), "No book callback required for same owner.");
        after.options[0].owner = "other";
        Assert(!PlayerTooltip.SameWorldOption(modal, after, option), "Replaced owner.");
        after.options[0].owner = "recruit";
        after.modalSessionId = "m2";
        Assert(!PlayerTooltip.SameWorldOption(modal, after, option), "Next page can reuse skill.");
        after.modalSessionId = "m1";
        after.options[0].bookLearnerKey = "recruit";
        Assert(!PlayerTooltip.SameWorldOption(modal, after, option), "Do not cross into a book workflow.");
    }

    private static void Test_BattleOptionBinding()
    {
        var query = new System.Collections.Specialized.NameValueCollection {
            { "scope", "option" }, { "sessionId", "s" }, { "stateHash", "h" }, { "battleId", "b" },
            { "modalSessionId", "m" }, { "modalRevision", "1" }, { "optionId", "opt_1" }, { "view", "native" }
        };
        var modal = new ModalSelectionDto { modalSessionId = "m", modalRevision = 1, modalType = "SelectSkillList" };
        var choice = new ModalOptionDto { optionId = "opt_1", key = "k" };
        modal.options.Add(choice);
        var snapshot = new DecisionSnapshotDto {
            state = new GameStateSnapshot { sessionId = "s", stateHash = "h", battleId = "b" },
            actionReadiness = new ActionReadinessDto { reason = "MODAL_SKILL_SELECT_OPEN" }, modalSelection = modal
        };
        Assert(ReferenceEquals(PlayerTooltip.BattleOption(query, snapshot), choice), "current panel resolved");
        var world = new WorldSnapshotDto { sceneMode = "battle", sessionId = "s" };
        Assert(PlayerTooltip.Inspect(query, world, () => snapshot, null, actionInFlight: true)
            is ErrorResponseDto, "no native render during action");
        foreach (string key in new[] { "sessionId", "stateHash", "battleId", "modalSessionId", "modalRevision", "optionId" })
        {
            var wrong = new System.Collections.Specialized.NameValueCollection(query);
            wrong[key] = "stale";
            Assert(PlayerTooltip.BattleOption(wrong, snapshot) == null, "stale " + key);
        }
        modal.modalRevision++;
        Assert(PlayerTooltip.BattleOption(query, snapshot) == null, "same skill in next page");
        query["modalRevision"] = "2";
        Assert(PlayerTooltip.BattleOption(query, snapshot) == choice, "new panel resolved");
        snapshot.actionReadiness.targetSelecting = true;
        Assert(PlayerTooltip.BattleOption(query, snapshot) == null, "targeting");
        snapshot.actionReadiness.targetSelecting = false;
        modal.optionsComplete = false;
        Assert(PlayerTooltip.BattleOption(query, snapshot) == null, "incomplete page");
        modal.optionsComplete = true;
        modal.modalType = "SelectItemUI";
        Assert(PlayerTooltip.BattleOption(query, snapshot) == null, "item selection");
    }

    private static void Test_CharacterSheetTooltipBinding()
    {
        var first = new CharStatSkillCardDto { name = "same", slotIndex = 1 };
        var second = new CharStatSkillCardDto { name = "same", slotIndex = 2 };
        var fixedAbility = new CharStatSkillCardDto { name = "fixed", slotIndex = -1 };
        var world = new WorldSnapshotDto
        {
            sceneMode = "char_stat",
            charStat = new CharStatStateDto { selectedCharIndex = 3, fixedAbilityCard = fixedAbility }
        };
        world.charStat.skillCards.Add(first);
        world.charStat.skillCards.Add(second);
        var query = new System.Collections.Specialized.NameValueCollection
        {
            { "charIndex", "3" }, { "slotIndex", "2" }
        };
        Assert(ReferenceEquals(PlayerTooltip.CharacterSheetTarget(query, world), second),
            "same-named cards are bound by slot");
        query["slotIndex"] = "-1";
        Assert(ReferenceEquals(PlayerTooltip.CharacterSheetTarget(query, world), fixedAbility), "fixed display binds separately");
        query["charIndex"] = "2";
        Assert(PlayerTooltip.CharacterSheetTarget(query, world) == null, "another character cannot be inspected via this tab");
        query["charIndex"] = "3";
        query["slotIndex"] = "0";
        Assert(PlayerTooltip.CharacterSheetTarget(query, world) == null, "a card absent from the active tab is refused");
    }

    private static void Test_TooltipSnapshotBinding()
    {
        var world = new WorldSnapshotDto { sceneMode = "battle", sessionId = "s" };
        var query = new System.Collections.Specialized.NameValueCollection {
            { "scope", "hand" }, { "sessionId", "s" }, { "battleId", "b" }, { "cardInstanceId", "1" }
        };
        Func<DecisionSnapshotDto> unexpectedRead = () => { throw new Exception("invalid request read battle"); };
        foreach (string hash in new string[] { null, "", " ", "hash_err", "HASH_ERR" })
        {
            query["stateHash"] = hash;
            Assert(PlayerTooltip.Inspect(query, world, unexpectedRead, null) is ErrorResponseDto, "invalid hash refused");
        }
        query["stateHash"] = "h";
        world.sessionId = null;
        query.Remove("sessionId");
        Assert(PlayerTooltip.Inspect(query, world, unexpectedRead, null) is ErrorResponseDto, "missing session refused");
        world.sessionId = query["sessionId"] = "s";
        Assert(PlayerTooltip.Inspect(query, world, () => null, null) is ErrorResponseDto, "missing decision refused");
        var decision = new DecisionSnapshotDto { state = null };
        Assert(PlayerTooltip.Inspect(query, world, () => decision, null) is ErrorResponseDto, "missing battle state refused");
        decision.state = new GameStateSnapshot { sessionId = "other", stateHash = "h", battleId = "b" };
        decision.state.hand.Add(new HandCardDto { instanceId = 1 });
        decision.actionReadiness = new ActionReadinessDto { ready = true };
        Assert(PlayerTooltip.Inspect(query, world, () => decision, null) is ErrorResponseDto, "wrong battle session refused");
        decision.state.sessionId = "s";
        decision.state.battleId = null;
        query.Remove("battleId");
        Assert(PlayerTooltip.Inspect(query, world, () => decision, null) is ErrorResponseDto, "missing battle ID refused");
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            passed++;
            Console.WriteLine("[PASS] " + name);
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("[FAIL] " + name + ": " + ex.Message);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("Assertion failed: " + message);
    }

    private static DecisionSnapshotDto MakeSnap(
        long seq,
        string hash,
        bool ready,
        string reason,
        List<int> handIds,
        bool nullHand = false,
        string modalType = null,
        string battleId = "b1",
        string status = "battle",
        bool inBattle = true,
        bool battleEnded = false,
        int? turn = 1)
    {
        var snap = new DecisionSnapshotDto
        {
            state = new GameStateSnapshot
            {
                sessionId = "test-session",
                battleId = battleId,
                sequence = seq,
                stateHash = hash,
                status = status,
                inBattle = inBattle,
                battleEnded = battleEnded,
                turn = turn,
                mana = new ManaDto { current = 3, maximum = 3 },
                hand = nullHand ? null : new List<HandCardDto>()
            },
            actionReadiness = new ActionReadinessDto
            {
                ready = ready,
                reason = reason,
                modalType = modalType,
                selectSkillModalOpen = (reason == "MODAL_SKILL_SELECT_OPEN" || modalType == "SelectSkillList"),
                modalState = (reason == "MODAL_SKILL_SELECT_OPEN" || modalType == "SelectSkillList") ? "OPEN" : "CLOSED",
                inBattle = inBattle,
                battleEnded = battleEnded,
                stableMs = 500,
                stableFrames = 10
            },
            availableActions = new AvailableActionsDto
            {
                battleId = battleId,
                sequence = seq,
                stateHash = hash,
                ready = ready,
                canEndTurn = ready,
                cards = new List<AvailableCardActionDto>
                {
                    new AvailableCardActionDto
                    {
                        cardInstanceId = 1,
                        name = "Card1",
                        valid = true,
                        feasible = true,
                        supported = true,
                        validTargetIds = new List<string> { "enemy_1" }
                    }
                }
            }
        };
        if (!nullHand && handIds != null)
        {
            for (int i = 0; i < handIds.Count; i++)
            {
                snap.state.hand.Add(new HandCardDto { instanceId = handIds[i], handIndex = i, name = "Card" + handIds[i] });
            }
        }
        return snap;
    }

    private static CommandRequest PlayReq(string id, int cardId, int timeoutMs = 500)
    {
        return new CommandRequest
        {
            protocolVersion = 1,
            commandId = id,
            commandType = "play_card",
            expectedBattleId = "b1",
            expectedSequence = 100,
            expectedStateHash = "h100",
            timeoutMs = timeoutMs,
            payload = new CommandPayload { cardInstanceId = cardId }
        };
    }

    private static CommandResultDto ExecuteSwap(DecisionSnapshotDto before, DecisionSnapshotDto after, out int code,
        bool cantDraw = false, bool oracleWindow = false, Action<CommandResultDto> checkReplay = null, bool crimsonWindow = false,
        Func<DecisionSnapshotDto> poll = null, int? timeoutMs = 500)
    {
        var dispatcher = new MainThreadDispatcher();
        using (var stop = new ManualResetEventSlim(false))
        {
            var mainThread = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(5); } });
            mainThread.Start();
            try
            {
                var executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
                    (ms, frames) => poll == null ? after : poll(), null, (request, isPlay, ms, frames, tracker) =>
                    {
                        tracker.SetStage(ExecutionStage.Triggered);
                        var trigger = CommandExecutor.TriggerOutcome.Success(before);
                        trigger.readExchangeCantDraw = () => cantDraw;
                        trigger.readExchangeOracleWindow = () => oracleWindow;
                        trigger.readExchangeCrimsonWindow = () => crimsonWindow;
                        return trigger;
                    }, 1000, 15);
                CommandRequest swap = PlayReq("battle-swap", 10);
                swap.commandType = "exchange_card";
                swap.timeoutMs = timeoutMs;
                var receipt = executor.Execute(swap, CancellationToken.None, out code);
                if (checkReplay != null)
                {
                    int replayCode;
                    var replay = executor.Execute(swap, CancellationToken.None, out replayCode);
                    Assert(replayCode == code && replay.duplicate, "expected a replay of the same terminal receipt");
                    checkReplay(replay);
                }
                return receipt;
            }
            finally
            {
                stop.Set();
                mainThread.Join(1000);
            }
        }
    }

    private static DecisionSnapshotDto SwapBaseline(bool discardOnly = false)
    {
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 10, 20 });
        // A replacement can come from the used deck even when the draw pile is empty.
        before.state.deck = new DeckSummaryDto { usedDeckCount = 2 };
        before.state.turnActions = new TurnActionsDto { discardCount = 2 };
        before.state.swapCandidates = new List<HandSwapCandidateDto>
        {
            new HandSwapCandidateDto { cardInstanceId = 10, enabled = true, discardOnly = discardOnly, skipsReplacement = discardOnly }
        };
        return before;
    }

    private static DecisionSnapshotDto SwapResult(int remainingSwaps, params int[] hand)
    {
        var after = MakeSnap(101, "h101", true, "READY", new List<int>(hand));
        after.state.turnActions = new TurnActionsDto { discardCount = remainingSwaps };
        return after;
    }

    private static void Test_BattleSwapDelayedChain()
    {
        var stabilizing = SwapResult(1, 20, 30, 31);
        stabilizing.actionReadiness.ready = false;
        stabilizing.actionReadiness.reason = "STATE_STABILIZING";
        stabilizing.actionReadiness.stableMs = 86;
        int code;
        var early = ExecuteSwap(SwapBaseline(true), stabilizing, out code, timeoutMs: 200);
        Assert(code == 504 && early.status == CommandStatus.OutcomeUnknown && !early.verification.effectObserved,
            "explicit deadline must not accept a still stabilizing hand");
        var ready = SwapResult(1, 20, 30, 31);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = ExecuteSwap(SwapBaseline(true), ready, out code, timeoutMs: null,
            poll: () => clock.ElapsedMilliseconds < 8500 ? stabilizing : ready);
        Assert(code == 200 && result.status == CommandStatus.Succeeded && result.verification.effectObserved &&
            result.verification.evidenceType == "EXCHANGE_CARD_VERIFIED" && clock.ElapsedMilliseconds >= 8500,
            "a default exchange must wait for readiness beyond the previous eight-second limit");
    }

    private static void Test_BattleSwapReplacement()
    {
        var before = SwapBaseline();
        int code;
        var result = ExecuteSwap(before, SwapResult(1, 20, 30), out code);
        Assert(code == 200 && result.status == CommandStatus.Succeeded && result.verification.effectObserved,
            "a new instance must be observed as the replacement");
        result = ExecuteSwap(before, SwapResult(1, 20), out code);
        Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown,
            "with a nonempty used deck, removal and count change alone are incomplete");
    }

    private static void Test_BattleSwapEmptyPiles()
    {
        var before = SwapBaseline();
        before.state.deck.usedDeckCount = 0;
        int code;
        var result = ExecuteSwap(before, SwapResult(1, 20), out code);
        Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown,
            "pre-swap empty piles do not rule out recycling the card being swapped");
    }

    private static void Test_BattleSwapCantDraw()
    {
        var before = SwapBaseline();
        int code;
        var result = ExecuteSwap(before, SwapResult(1, 20), out code, cantDraw: true);
        Assert(code == 200 && result.status == CommandStatus.Succeeded && result.verification.effectObserved,
            "the bound native CantDraw branch permits a swap without a replacement despite nonempty piles");
        result = ExecuteSwap(before, SwapResult(1, 20), out code);
        Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown, "an unwitnessed draw is insufficient");
    }

    private static void Test_BattleSwapOracleModal()
    {
        var before = SwapBaseline();
        var after = SwapResult(1, 20);
        after.actionReadiness.ready = false;
        WithTurnModal(after, "SelectSkillList", BattleActionGate.SkillModalReason, "opt_3");
        int code;
        var result = ExecuteSwap(before, after, out code, oracleWindow: true);
        Assert(code == 200 && result.status == CommandStatus.SucceededAwaitingModalChoice &&
            result.verification.effectObserved && result.verification.evidenceType == "EXCHANGE_CARD_ORACLE_CHOICE",
            "a new selection produced by the exact Oracle continuation settles the swap");
        result = ExecuteSwap(before, after, out code, crimsonWindow: true);
        Assert(code == 200 && result.status == CommandStatus.SucceededAwaitingModalChoice &&
            result.verification.evidenceType == "EXCHANGE_CARD_CRIMSON_CHOICE", "Crimson draw awaits a generated skill");
        result = ExecuteSwap(before, after, out code);
        Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown, "a new unrelated modal cannot settle the swap");
        after.state.hand.Add(new HandCardDto { instanceId = 30 });
        foreach (var type in new[] { "SelectSkillList", "SelectItemUI", "DialogueUI" })
        {
            WithTurnModal(after, type, type == "SelectItemUI" ? BattleActionGate.ItemModalReason :
                type == "DialogueUI" ? BattleActionGate.DialogueModalReason : BattleActionGate.SkillModalReason, "option");
            result = ExecuteSwap(before, after, out code);
            Assert(code == 200 && result.status == CommandStatus.SucceededAwaitingModalChoice &&
                result.modalType == type && result.verification.evidenceType == "EXCHANGE_CARD_VERIFIED", type);
        }
        before.modalSelection = after.modalSelection.Clone();
        result = ExecuteSwap(before, after, out code, oracleWindow: true);
        Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown, "a pre-existing modal session cannot settle the swap");
        before.modalSelection = null;
        after.state.turnActions.discardCount = 2;
        result = ExecuteSwap(before, after, out code, oracleWindow: true);
        Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown, "a bound modal still requires exactly one swap");
    }

    private static void Test_BattleSwapObscuredReceipt()
    {
        Action<CommandResultDto> check = receipt =>
        {
            Assert(receipt.ok && receipt.verification.effectObserved, "the obscured swap is verified");
            Assert(!receipt.verification.diffSummary.Contains("discardOnly"), "the public summary omits the hidden branch");
        };
        foreach (bool skipsReplacement in new[] { false, true })
        {
            var before = SwapBaseline(discardOnly: skipsReplacement);
            before.state.hand[0].masked = true;
            before.state.swapCandidates[0].discardOnly = null;
            var after = skipsReplacement ? SwapResult(1, 20) : SwapResult(1, 20, 30);
            int code;
            check(ExecuteSwap(before, after, out code, checkReplay: check));
            Assert(code == 200, "the original POST succeeds");
        }
    }

    private static void Test_BattleSwapReadinessProjection()
    {
        var before = SwapBaseline();
        var raw = before.state.swapCandidates[0];
        before.state.swapCandidates.Add(new HandSwapCandidateDto { cardInstanceId = 20, blockedReason = "CARD_CANNOT_BE_EXCHANGED" });
        before.state.stateHash = GameStateReader.ComputeStateHash(before.state);
        var actions = new ActionEnumerator(null).Enumerate(null, before.state,
            new ActionReadinessDto { ready = false, reason = "MODAL_SKILL_SELECT_OPEN" });
        Assert(raw.enabled && raw.blockedReason == null &&
            before.state.swapCandidates[1].blockedReason == "CARD_CANNOT_BE_EXCHANGED", "raw candidates retain their own eligibility");
        Assert(actions.swaps.Count == 2 && !actions.swaps[0].enabled &&
            actions.swaps[0].blockedReason == "MODAL_SKILL_SELECT_OPEN" &&
            !ReferenceEquals(raw, actions.swaps[0]), "readiness only affects the action projection");
        Assert(actions.stateHash == GameStateReader.ComputeStateHash(before.state), "returned state still hashes to the advertised value");
    }

    private static void Test_BattleSwapDiscardOnly()
    {
        var before = SwapBaseline(discardOnly: true);
        before.state.deck.usedDeckCount = 0;
        int code;
        var result = ExecuteSwap(before.Clone(), SwapResult(1, 20), out code);
        Assert(code == 200 && result.status == CommandStatus.Succeeded && result.verification.effectObserved,
            "a stunned owner's swap spends one count and needs no replacement");
    }

    private static void Test_BattleSwapPartialEvidence()
    {
        var before = SwapBaseline();
        foreach (var after in new[] { SwapResult(2, 20, 30), SwapResult(1, 10, 20), SwapResult(0, 20, 30) })
        {
            int code;
            var result = ExecuteSwap(before, after, out code);
            Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown && !result.verification.effectObserved,
                "partial or excess swap effects cannot produce success");
        }
    }

    private static void Test_BattleSwapBlocked()
    {
        var before = SwapBaseline();
        var payload = new CommandPayload { cardInstanceId = 10 };
        Assert(CommandExecutor.ValidateExchangeCardRequest(payload, before) == null, "an available candidate passes validation");
        var candidate = before.state.FindSwapCandidate(10);
        candidate.enabled = false;
        candidate.blockedReason = "CARD_CANNOT_BE_EXCHANGED";
        var result = CommandExecutor.ValidateExchangeCardRequest(payload, before);
        Assert(result.httpStatusCode == 409 && result.status == CommandStatus.Rejected && !result.triggered &&
            result.errorCode == "CARD_CANNOT_BE_EXCHANGED",
            "a blocked candidate is rejected before the native click");
        before.state.turnActions.discardCount = 0;
        result = CommandExecutor.ValidateExchangeCardRequest(payload, before);
        Assert(result.httpStatusCode == 409 && result.status == CommandStatus.Rejected && !result.triggered &&
            result.errorCode == "EXCHANGE_COUNT_EXHAUSTED",
            "zero swap count is rejected before the native click");
    }

    private static CommandRequest EndTurnReq(string id, int timeoutMs = 500)
    {
        return new CommandRequest
        {
            protocolVersion = 1,
            commandId = id,
            commandType = "end_turn",
            expectedBattleId = "b1",
            expectedSequence = 100,
            expectedStateHash = "h100",
            timeoutMs = timeoutMs
        };
    }

    private static void Test_F001_TimeoutBeforeStart()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        int invoked = 0;

        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(101, "h101", true, "READY", new List<int>()),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                Interlocked.Increment(ref invoked);
                return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1 }));
            },
            mainThreadCallTimeoutMs: 80,
            settlePollIntervalMs: 20);

        int code;
        CommandResultDto res = exec.Execute(PlayReq("f001-q", 1), CancellationToken.None, out code);
        Assert(code == 504, "expected 504");
        Assert(res.status == CommandStatus.Failed, "expected FAILED");
        Assert(res.errorCode == "MAIN_THREAD_NOT_STARTED_TIMEOUT", "expected MAIN_THREAD_NOT_STARTED_TIMEOUT, got " + res.errorCode);
        Assert(!exec.IsActionInFlight, "lease should be released when cancelled before start");

        disp.Drain();
        Assert(invoked == 0, "cancelled callback must not execute, invoked=" + invoked);
    }

    private static void Test_F001_TimeoutWhileRunning()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var started = new ManualResetEventSlim(false);
        var allowFinish = new ManualResetEventSlim(false);

        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(101, "h101", true, "READY", new List<int>()),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                trk.SetStage(ExecutionStage.SideEffectPossible);
                started.Set();
                allowFinish.Wait(3000);
                return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1 }));
            },
            mainThreadCallTimeoutMs: 100,
            settlePollIntervalMs: 20);

        var mainThread = new Thread(() =>
        {
            Thread.Sleep(20);
            disp.Drain();
        });
        mainThread.Start();

        int code1;
        CommandResultDto res1 = exec.Execute(PlayReq("f001-run-1", 1), CancellationToken.None, out code1);
        Assert(started.IsSet, "callback must have started");
        Assert(code1 == 504, "expected 504");
        Assert(res1.status == CommandStatus.OutcomeUnknown, "expected OUTCOME_UNKNOWN, got " + res1.status);
        Assert(exec.IsActionInFlight, "lease MUST remain held while original callback is still running!");

        int code2;
        CommandResultDto res2 = exec.Execute(PlayReq("f001-run-2", 2), CancellationToken.None, out code2);
        Assert(code2 == 409 && res2.errorCode == "ACTION_IN_FLIGHT", "expected 409 ACTION_IN_FLIGHT, got " + code2 + "/" + res2.errorCode);

        allowFinish.Set();
        mainThread.Join(2000);
        Assert(!exec.IsActionInFlight, "lease must be released once running callback finishes");
    }

    private static void Test_F001_CancelVsStartRace()
    {
        var disp = new MainThreadDispatcher();
        for (int i = 0; i < 40; i++)
        {
            int ran = 0;
            int lateReleased = 0;
            var drainThread = new Thread(() =>
            {
                Thread.SpinWait((i % 7) * 50);
                disp.Drain();
            });
            drainThread.Start();
            DispatchOutcome<int> outcome = disp.InvokeCancellable(() =>
            {
                Interlocked.Increment(ref ran);
                Thread.SpinWait(200);
                return 42;
            }, 1, CancellationToken.None, () => Interlocked.Increment(ref lateReleased));
            drainThread.Join(1000);
            disp.Drain();

            if (outcome.Kind == DispatchResultKind.CancelledBeforeStart)
            {
                Assert(ran == 0, "CancelledBeforeStart must guarantee ran==0");
            }
            else if (outcome.Kind == DispatchResultKind.TimedOutWhileRunning)
            {
                Assert(ran == 1 && lateReleased == 1, "TimedOutWhileRunning must run once and fire late cleanup once");
            }
            else if (outcome.Kind == DispatchResultKind.Completed)
            {
                Assert(ran == 1 && outcome.Value == 42, "Completed must run once with value 42");
            }
        }
    }

    private static void Test_F002_ExceptionBeforeSideEffect()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(100, "h100", true, "READY", new List<int> { 1 }),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                trk.SetStage(ExecutionStage.Validating);
                throw new InvalidOperationException("pre-check failed");
            },
            1000, 20);

        var t = new Thread(() => { Thread.Sleep(15); disp.Drain(); });
        t.Start();
        int code;
        CommandResultDto res = exec.Execute(PlayReq("f002-pre", 1), CancellationToken.None, out code);
        t.Join(1000);
        Assert(code == 500 && res.status == CommandStatus.Failed && res.errorCode == "PRE_EXECUTION_EXCEPTION",
            "expected 500 FAILED PRE_EXECUTION_EXCEPTION, got " + code + "/" + res.status + "/" + res.errorCode);
    }

    private static void Test_F002_ExceptionAfterSideEffect()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(100, "h100", true, "READY", new List<int> { 1 }),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                trk.SetStage(ExecutionStage.SideEffectPossible);
                throw new NullReferenceException("mid-click hook boom");
            },
            1000, 20);

        var t = new Thread(() => { Thread.Sleep(15); disp.Drain(); });
        t.Start();
        int code;
        CommandResultDto res = exec.Execute(PlayReq("f002-post", 1), CancellationToken.None, out code);
        t.Join(1000);
        Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "EXECUTION_EXCEPTION_AFTER_START",
            "expected 504 OUTCOME_UNKNOWN EXECUTION_EXCEPTION_AFTER_START, got " + code + "/" + res.status + "/" + res.errorCode);
        Assert(res.executionStage == ExecutionStage.SideEffectPossible, "expected executionStage SIDE_EFFECT_POSSIBLE");
        Assert(res.errorType == "System.NullReferenceException", "expected errorType preserved");
    }

    private static BattleTerminalSettlement.ScriptedBattleProgress BoundUse(CommandRequest request,
        GameStateSnapshot before, DecisionSnapshotDto after)
    {
        return new BattleTerminalSettlement.ScriptedBattleProgress { ActionWitness = "BOUND_SKILL_USED" };
    }

    private static void Test_NewCardCast()
    {
        var cast = Blank<CastingSkill>();
        var skill = Blank<Skill>();
        var target = Blank<BattleEnemy>();
        skill.Master = Blank<BattleAlly>();
        cast.skill = skill;
        cast.Usestate = skill.Master;
        cast.Target = target;
        var queue = new List<CastingSkill> { cast };
        var empty = new CastingSkill[0];
        Assert(CommandExecutor.HasNewCardCast(empty, queue, skill, target), "new bound cast");
        Assert(!CommandExecutor.HasNewCardCast(queue.ToArray(), queue, skill, target), "preexisting cast");
        Assert(!CommandExecutor.HasNewCardCast(empty, queue, skill, Blank<BattleEnemy>()), "different target");
        Assert(!CommandExecutor.HasNewCardCast(empty, queue, Blank<Skill>(), target), "different card");
        cast.Usestate = Blank<BattleAlly>();
        Assert(!CommandExecutor.HasNewCardCast(empty, queue, skill, target), "different caster");
    }

    private static void Test_PlayCardDeadline(string shape)
    {
        var before = MakeSnap(1549, "887d6e6db251ec51", true, "READY", new List<int> { 1, 3, 14, 15, 18, 19, 20 }, turn: 4);
        var after = MakeSnap(1669, "3b940aeaf7eb4a6a", false, "ACTION_WINDOW_CLOSED", new List<int> { 1, 3, 15, 18, 19, 20 }, turn: 4);
        before.state.mana.current = 2;
        after.state.mana.current = 1;
        var tank = new ActorDto { id = "enemy_1", hp = 18, boss = true };
        var robot = new ActorDto { id = "enemy_2", hp = 33 };
        before.state.enemies.AddRange(new[] { tank, robot });
        after.state.enemies.Add(robot);
        after.state.phase = new BattlePhaseDto { actionWindow = false, delayWait = false };
        var readiness = after.actionReadiness;
        readiness.actionWindow = readiness.delayWait = false;
        readiness.stableMs = 235;
        readiness.stableFrames = 5;
        if (shape == "draw") after.state.hand.Add(new HandCardDto { instanceId = 21 });
        if (shape == "shield" || shape == "draw" || shape == "cast") after.state.enemies.Add(tank);
        if (shape == "shield") { before.state.partyShield = 6; after.state.partyShield = 12; }
        if (shape == "queueBusy") readiness.pendingDelayCount = 1;
        if (shape == "unknownModal") readiness.modalState = "UNKNOWN";
        if (shape == "enemyClear") after.state.enemies.Clear();
        if (shape == "externalReady") { readiness.ready = true; readiness.reason = "READY"; }
        bool used = !shape.StartsWith("external") && shape != "cast";
        bool success = shape == "tank" || shape == "draw" || shape == "shield" || shape == "cast";
        var disp = new MainThreadDispatcher();
        using (var stop = new ManualResetEventSlim())
        {
            var thread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(1); } });
            thread.Start();
            try
            {
                var executor = new CommandExecutor(disp, null, null, null, new CommandHistoryStore(null),
                    (ms, frames) => after, null, (req, play, ms, frames, tracker) =>
                    {
                        var t = CommandExecutor.TriggerOutcome.Success(before);
                        t.cardCastQueued = shape == "cast";
                        return t;
                    }, 1000, 5, scriptedProgressOverride: (req, b, a) => used ? BoundUse(req, b, a) : null);
                var request = PlayReq("cmd-1796698743942-3ce08fb6", 14, 100);
                request.expectedSequence = before.state.sequence;
                request.expectedStateHash = before.state.stateHash;
                request.payload.targetActorId = "enemy_1";
                int code;
                var result = executor.Execute(request, CancellationToken.None, out code);
                Assert(result.verification.effectObserved == success && code == (success ? 200 : 504) &&
                    result.status == (success ? CommandStatus.Succeeded : CommandStatus.OutcomeUnknown), shape);
                if (success) Assert(result.verification.evidenceType == "PLAY_CARD_REMOVED" &&
                    result.verification.diffSummary.Contains(shape == "cast" ? "CAST_ENQUEUED" : "BOUND_SKILL_USED") &&
                    !result.snapshot.actionReadiness.ready && !result.snapshot.availableActions.ready,
                    "completed play must not unlock input");
            }
            finally { stop.Set(); thread.Join(); }
        }
    }

    private static void Test_F003_CardRemoved()
    {
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }).state;
        var after = MakeSnap(105, "h105", true, "READY", new List<int> { 2 }).state;
        EffectObservation obs = CommandExecutor.CheckEffectObserved(true, PlayReq("c", 1), before, after, true);
        Assert(obs.Kind == EffectObservationKind.Confirmed, "expected Confirmed when card removed from non-null hand");
    }

    private static void Test_F003_AfterHandNull()
    {
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }).state;
        var after = MakeSnap(105, "h105", true, "READY", null, nullHand: true).state;
        EffectObservation obs = CommandExecutor.CheckEffectObserved(true, PlayReq("c", 1), before, after);
        Assert(obs.Kind == EffectObservationKind.Indeterminate && obs.IndeterminateReason == "AFTER_HAND_NULL",
            "expected Indeterminate(AFTER_HAND_NULL), got " + obs.Kind);
    }

    private static void Test_F003_UnrelatedHashDrift()
    {
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }).state;
        var after = MakeSnap(105, "h_other_change", true, "READY", new List<int> { 1, 2 }).state;
        EffectObservation obs = CommandExecutor.CheckEffectObserved(true, PlayReq("c", 1), before, after);
        Assert(obs.Kind == EffectObservationKind.Indeterminate && obs.IndeterminateReason == "CARD_STILL_IN_HAND_BUT_STATE_CHANGED",
            "expected Indeterminate on unrelated hash change while card still in hand, got " + obs.Kind);
    }

    private static void Test_F003_NoEffect()
    {
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }).state;
        var after = MakeSnap(105, "h100", true, "READY", new List<int> { 1, 2 }).state;
        EffectObservation obs = CommandExecutor.CheckEffectObserved(true, PlayReq("c", 1), before, after);
        Assert(obs.Kind == EffectObservationKind.NotObserved, "expected NotObserved, got " + obs.Kind);
    }

    private static void Test_F005_HistoryConcurrency()
    {
        var hist = new CommandHistoryStore(null);
        var original = new CommandResultDto { commandId = "h1", status = CommandStatus.Validating, message = "initial" };
        hist.Upsert(original, persistToDisk: false);

        original.status = CommandStatus.Failed;
        CommandResultDto read1;
        Assert(hist.TryGet("h1", out read1) && read1.status == CommandStatus.Validating,
            "mutating original must not mutate stored record");

        read1.status = CommandStatus.Succeeded;
        CommandResultDto read2;
        Assert(hist.TryGet("h1", out read2) && read2.status == CommandStatus.Validating,
            "mutating returned clone must not mutate stored record");
    }

    private static void Test_F006_SettlePollException()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => { throw new InvalidOperationException("poll boom"); },
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1 }));
                },
                1000, 15);

            int code;
            CommandResultDto res = exec.Execute(PlayReq("f006-1", 1, timeoutMs: 500), CancellationToken.None, out code);
            Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown, "expected 504 OUTCOME_UNKNOWN");
            Assert(res.errorCode == "SETTLE_POLL_EXCEPTION", "expected SETTLE_POLL_EXCEPTION, got " + res.errorCode);
            Assert(res.errorType == "System.InvalidOperationException" && res.errorMessage == "poll boom", "expected exception diagnostics");
            Assert(res.lastObservedSequence == 100, "expected lastObservedSequence=100");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_Stage6_ModalChoice()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => WithTurnModal(MakeSnap(105, "h105", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }),
                    "SelectSkillList", BattleActionGate.SkillModalReason, "opt_3"),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                },
                1000, 15, scriptedProgressOverride: BoundUse);

            int code;
            CommandResultDto res = exec.Execute(PlayReq("stage6-modal", 1, timeoutMs: 500), CancellationToken.None, out code);
            Assert(code == 200 && res.ok, "expected 200 ok=true");
            Assert(res.status == CommandStatus.SucceededAwaitingModalChoice, "expected SUCCEEDED_AWAITING_MODAL_CHOICE, got " + res.status);
            Assert(res.modalType == "SelectSkillList", "expected modalType=SelectSkillList");
            Assert(res.snapshot != null && !res.snapshot.actionReadiness.ready, "snapshot readiness must stay false while modal open");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    // ==================== Task 005-C Tests ====================

    private static void Test_A201_BattleEndedWithoutConfirmation()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            // First poll already sees status=ended (empty hand because battle exited) -> MUST NOT report SUCCEEDED!
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(105, "h_ended", false, "BATTLE_ENDED", new List<int>(), battleId: null, status: "ended", inBattle: false, battleEnded: true, turn: null),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                },
                1000, 15);

            int code;
            CommandResultDto res = exec.Execute(PlayReq("a201-end", 1, timeoutMs: 400), CancellationToken.None, out code);
            Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown, "expected 504 OUTCOME_UNKNOWN, got " + code + "/" + res.status);
            Assert(res.errorCode == "BATTLE_ENDED_BEFORE_CONFIRMATION", "expected BATTLE_ENDED_BEFORE_CONFIRMATION, got " + res.errorCode);
            Assert(res.verification != null && !res.verification.effectObserved, "effectObserved must be false");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_A201_BattleSwitchedDuringSettle()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(105, "h_b2", true, "READY", new List<int> { 9 }, battleId: "b2", status: "battle", inBattle: true, battleEnded: false, turn: 1),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }, battleId: "b1"));
                },
                1000, 15);

            int code;
            CommandResultDto res = exec.Execute(PlayReq("a201-switch", 1, timeoutMs: 400), CancellationToken.None, out code);
            Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown, "expected 504 OUTCOME_UNKNOWN");
            Assert(res.errorCode == "BATTLE_SWITCHED_DURING_SETTLE", "expected BATTLE_SWITCHED_DURING_SETTLE, got " + res.errorCode);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_A201_ConfirmedThenBattleEnds()
    {
        CheckPlayCardAfterTerminalFrame(null);
        foreach (string surface in new[] { "unlock", "dialogue", "field" })
            CheckPlayCardAfterTerminalFrame(null, surface);
        CheckPlayCardAfterTerminalFrame(null, "unlock", confirmCard: false);
        CheckPlayCardAfterTerminalFrame(null, "field", terminalSession: "other");
        CheckPlayCardAfterTerminalFrame(null, terminalSession: "other");
    }

    private static void CheckPlayCardAfterTerminalFrame(string scriptedQueue, string surface = null,
        bool confirmCard = true, string terminalSession = null)
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();
        int pollCount = 0;

        try
        {
            // Poll 1: still in same battle b1, card 1 removed from non-null hand (animating enemy death, ready=false).
            // Poll 2: battle ended (status=ended). Poll 1 bound native use and removal to b1.
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) =>
                {
                    int n = Interlocked.Increment(ref pollCount);
                    if (n == 1 && confirmCard)
                    {
                        var clearing = MakeSnap(102, "h102", false, "DELAY_WAIT_ACTIVE", new List<int> { 2 }, battleId: "b1");
                        if (surface != null)
                        {
                            clearing.state.enemies.Clear();
                            clearing.state.phase = new BattlePhaseDto { battleFinishing = true };
                        }
                        return clearing;
                    }
                    var ended = MakeSnap(105, "h_ended", false, "BATTLE_ENDED", new List<int>(),
                        battleId: scriptedQueue != null || surface != null ? "b1" : null,
                        status: surface == "field" ? "outside" : "ended", inBattle: false, battleEnded: true, turn: null);
                    if (surface != null && n == 2 && terminalSession == null)
                        ended.state.stageBossVictoryPending = true;
                    else
                        ended.state.stageBossVictorySurface = surface;
                    if (terminalSession != null) ended.state.sessionId = terminalSession;
                    if (scriptedQueue != null) ended.state.victoryRewardReady = true;
                    return ended;
                },
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }, battleId: "b1");
                    before.state.victoryQueue = scriptedQueue;
                    if (surface != null) before.state.enemies.Add(new ActorDto());
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15, scriptedProgressOverride: BoundUse);

            int code;
            var request = PlayReq("a201-confirm-then-end", 1);
            if (surface != null) request.timeoutMs = null;
            CommandResultDto res = exec.Execute(request, CancellationToken.None, out code);
            if (!confirmCard || terminalSession != null)
            {
                Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown && !res.verification.effectObserved,
                    "a stage boss handoff requires an observed card effect and matching session");
                return;
            }
            if (scriptedQueue != null)
            {
                Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown && !res.verification.effectObserved,
                    "a scripted queue must wait for its own handoff even after a confirmed card effect and a reward frame");
                Assert(res.errorCode == "SCRIPTED_BATTLE_HANDOFF_UNVERIFIED", "scripted handoff remains unverified");
                return;
            }
            Assert(code == 200 && res.ok && res.status == CommandStatus.Succeeded,
                "expected 200 SUCCEEDED after same-battle confirmation, got " + code + "/" + res.status);
            Assert(res.verification != null && res.verification.effectObserved, "effectObserved must be true");
            if (surface != null)
                Assert(pollCount == 3 && res.verification.evidenceType == "STAGE_BOSS_VICTORY_HANDOFF" &&
                    res.snapshot.state.stageBossVictorySurface == surface, "retain the verified handoff in history");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_A201_EndTurnBattleSwitched()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(105, "h_b2", true, "READY", new List<int> { 9 }, battleId: "b2", turn: 2),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1 }, battleId: "b1", turn: 1));
                },
                1000, 15);

            int code;
            CommandResultDto res = exec.Execute(EndTurnReq("a201-endturn-switch", timeoutMs: 400), CancellationToken.None, out code);
            Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown, "expected 504 OUTCOME_UNKNOWN");
            Assert(res.errorCode == "BATTLE_SWITCHED_DURING_SETTLE", "expected BATTLE_SWITCHED_DURING_SETTLE, got " + res.errorCode);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_EndTurn_RequiresNativePhaseAndFreshChoice()
    {
        var before = MakeSnap(100, "before", true, "READY", new List<int> { 1 }, battleId: "b1", turn: 3);
        var after = MakeSnap(103, "choice", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, battleId: "b1", turn: 3);
        before.state.sessionId = after.state.sessionId = "run";
        before.state.phase = new BattlePhaseDto { actionWindow = true };
        after.state.phase = new BattlePhaseDto { actionWindow = false, nowEndedTurn = true };
        WithTurnModal(after, "SelectSkillList", BattleActionGate.SkillModalReason, "opt_2");
        Assert(CommandExecutor.IsEndTurnWaitingForChoice(before, after),
            "a new readable choice can pause the same turn after the native end-turn phase begins");
        after.state.phase.nowEndedTurn = false;
        Assert(!CommandExecutor.IsEndTurnWaitingForChoice(before, after), "a modal alone cannot confirm end turn");
        after.state.phase.nowEndedTurn = true;
        before.modalSelection = after.modalSelection;
        Assert(!CommandExecutor.IsEndTurnWaitingForChoice(before, after), "a preexisting modal cannot confirm end turn");
        before.modalSelection = null;
        after.modalSelection.optionsComplete = false;
        Assert(!CommandExecutor.IsEndTurnWaitingForChoice(before, after), "an unreadable modal stays unconfirmed");
        after.modalSelection.optionsComplete = true;
        after.state.sessionId = "another";
        Assert(!CommandExecutor.IsEndTurnWaitingForChoice(before, after), "a modal in another bridge session cannot settle");
    }

    private static DecisionSnapshotDto WithTurnModal(DecisionSnapshotDto snap, string type, string reason, string optionId)
    {
        snap.actionReadiness.modalState = "OPEN";
        snap.actionReadiness.selectSkillModalOpen = type == "SelectSkillList";
        snap.actionReadiness.modalType = type;
        snap.actionReadiness.reason = reason;
        snap.modalSelection = new ModalSelectionDto
        {
            modalSessionId = "modal_new",
            modalRevision = 1,
            modalType = type,
            optionsComplete = true,
            rawOptionCount = 1,
            options = new List<ModalOptionDto> { new ModalOptionDto { optionId = optionId, interactable = true } }
        };
        return snap;
    }

    private static void Test_TurnTransition_SettlesAtActionableNativeModal()
    {
        using (var stop = new ManualResetEventSlim(false))
        {
            var dispatcher = new MainThreadDispatcher();
            var thread = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(5); } });
            thread.Start();
            try
            {
                foreach (string scenario in new[] { "oracle", "king", "witch_tutorial", "dialogue", "wait", "animation", "wait_animation", "boss_enemy_turn", "boss_same_turn", "fragment" })
                {
                    bool isWait = scenario.StartsWith("wait", StringComparison.Ordinal);
                    bool isAnimation = scenario.EndsWith("animation", StringComparison.Ordinal);
                    string type = scenario == "witch_tutorial" ? "TutorialObject" :
                        scenario == "dialogue" ? "DialogueUI" : "SelectSkillList";
                    string reason = type == "TutorialObject" ? BattleActionGate.TutorialModalReason :
                        type == "DialogueUI" ? BattleActionGate.DialogueModalReason : BattleActionGate.SkillModalReason;
                    string optionId = scenario == "oracle" ? "opt_4" : type == "TutorialObject" ? "tutorial_next_1" :
                        type == "DialogueUI" ? "dialogue_next_7" : "opt_5";

                    var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }, turn: 1);
                    var blocked = MakeSnap(101, "h101", false, "ACTION_WINDOW_CLOSED", new List<int> { 1, 2, 3 },
                        turn: isWait || scenario == "boss_same_turn" || scenario == "king" || scenario == "witch_tutorial" ? 1 : 2);
                    before.state.sessionId = blocked.state.sessionId = "session";
                    before.state.phase = new BattlePhaseDto { actionWindow = true };
                    blocked.state.phase = new BattlePhaseDto { actionWindow = false, delayWait = true, nowEndedTurn = false };
                    before.state.turnActions = new TurnActionsDto { waitCount = 1 };
                    blocked.state.turnActions = new TurnActionsDto { waitCount = isWait ? 0 : 1, turnUseWaitNum = isWait ? 1 : 0 };
                    if (!isAnimation && !scenario.StartsWith("boss_"))
                        WithTurnModal(blocked, type, reason, optionId);
                    if (scenario == "oracle")
                    {
                        blocked.modalSelection.prompt = "Oracle draw";
                        blocked.state.enemies = new List<ActorDto> { new ActorDto(), new ActorDto(), new ActorDto() };
                    }

                    var next = MakeSnap(102, "h102", false, "DELAY_WAIT_ACTIVE", new List<int> { 1, 2, 3 }, turn: blocked.state.turn);
                    var ready = MakeSnap(103, "h103", true, "READY", new List<int> { 1, 2, 3, 4 }, turn: blocked.state.turn);
                    next.state.sessionId = ready.state.sessionId = "session";
                    next.state.phase = new BattlePhaseDto { actionWindow = false, delayWait = true };
                    ready.state.phase = new BattlePhaseDto { actionWindow = true, delayWait = false };
                    string action = null;
                    int selectionPolls = 0;
                    var exec = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
                        (ms, fr) => action == "select_modal_skill" ? (++selectionPolls == 1 ? next : ready) : blocked,
                        null, (req, isPlay, pms, pfr, tracker) =>
                        {
                            action = req.commandType;
                            tracker.SetStage(ExecutionStage.Triggered);
                            var trigger = CommandExecutor.TriggerOutcome.Success(action == "select_modal_skill" ? blocked : before);
                            trigger.endTurnStarted = scenario == "king" || scenario == "witch_tutorial" || scenario.StartsWith("boss_");
                            if (action == "select_modal_skill" && scenario == "fragment")
                                trigger.selectedWindowClosed = () => true;
                            return trigger;
                        }, 1000, 15, scriptedProgressOverride: (_, __, snapshot) => scenario == "boss_same_turn" ?
                            new BattleTerminalSettlement.ScriptedBattleProgress { ActionWitness = "TURN_END_ENTERED_ENEMY_TURN" } : null);

                    var command = EndTurnReq("turn-modal-" + scenario, timeoutMs: 300);
                    if (isWait) command.commandType = "wait_turn";
                    int code;
                    var result = exec.Execute(command, CancellationToken.None, out code);
                    if (scenario == "boss_enemy_turn" || scenario == "boss_same_turn")
                    {
                        string expected = scenario == "boss_same_turn" ? "TURN_END_ENTERED_ENEMY_TURN" : "TURN_ADVANCED";
                        Assert(code == 200 && result.verification.evidenceType == expected && !result.snapshot.actionReadiness.ready,
                            "bound turn end and turn advancement settle while enemy animation holds input");
                        continue;
                    }
                    if (isAnimation)
                    {
                        Assert(code == 504 && result.errorCode == "SETTLE_TIMEOUT" && !result.verification.effectObserved,
                            scenario + ": animation without an action must keep waiting");
                        continue;
                    }
                    Assert(code == 200 && result.status == CommandStatus.SucceededAwaitingModalChoice &&
                        result.modalType == type && result.verification.effectObserved && !result.snapshot.actionReadiness.ready,
                        scenario + ": turn command should yield its actionable modal");

                    command = new CommandRequest
                    {
                        protocolVersion = 1, commandId = "select-turn-modal-" + scenario, commandType = "select_modal_skill",
                        expectedBattleId = blocked.state.battleId, expectedStateHash = blocked.state.stateHash,
                        timeoutMs = 500, payload = new CommandPayload
                        {
                            modalSessionId = blocked.modalSelection.modalSessionId, modalRevision = 1, modalOptionId = optionId
                        }
                    };
                    if (scenario == "fragment")
                    {
                        WithTurnModal(next, "SelectItemUI", BattleActionGate.ItemModalReason, "item_7");
                        next.modalSelection.modalSessionId = "relics";
                        result = exec.Execute(command, CancellationToken.None, out code);
                        Assert(code == 200 && result.status == CommandStatus.SucceededAwaitingModalChoice &&
                            result.modalType == "SelectItemUI", "fragment opens bound relic choice");
                        blocked = next;
                        command.payload.modalSessionId = "relics";
                        command.payload.modalOptionId = "item_7";
                        ModalOptionDto chosen;
                        int errorHttp;
                        string errorCode, message;
                        command.payload.modalOptionIndex = 9;
                        Assert(!CommandExecutor.ValidateModalSelectionRequest(command, blocked, out chosen, out errorHttp,
                            out errorCode, out message), "out-of-range item index must not click");
                        command.payload.modalOptionIndex = 0;
                        command.payload.modalSessionId = "stale";
                        Assert(!CommandExecutor.ValidateModalSelectionRequest(command, blocked, out chosen, out errorHttp,
                            out errorCode, out message), "stale item window must not click");
                        next = MakeSnap(104, "closed", false, "ACTION_WINDOW_CLOSED", new List<int> { 1 });
                        next.state.sessionId = "session";
                        selectionPolls = 0;
                        command.commandId = "choose-relic";
                        command.expectedStateHash = blocked.state.stateHash;
                        command.payload.modalSessionId = "relics";
                        command.payload.modalOptionId = "item_7";
                        Assert(CommandExecutor.CheckModalSelectionObserved(command, blocked, next, false).Kind !=
                            EffectObservationKind.Confirmed, "focus loss cannot verify a bound native item click");
                        result = exec.Execute(command, CancellationToken.None, out code);
                        Assert(code == 200 && result.status == CommandStatus.Succeeded && selectionPolls == 1 &&
                            !result.snapshot.actionReadiness.ready, "bound closure settles inside the enemy animation");
                        continue;
                    }
                    result = exec.Execute(command, CancellationToken.None, out code);
                    Assert(code == 200 && result.status == CommandStatus.Succeeded && selectionPolls == 2 &&
                        result.snapshot.state.phase.actionWindow == true,
                        scenario + ": selection should finish after the native action window reopens");
                }
            }
            finally
            {
                stop.Set();
                thread.Join(1000);
            }
        }
    }

    private static void Test_EndTurn_RequiresSameBattleVictoryReward()
    {
        var dispatcher = new MainThreadDispatcher();
        using (var stop = new ManualResetEventSlim(false))
        {
            var mainThread = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(5); } });
            mainThread.Start();
            try
            {
                foreach (string scenario in new[] { "victory", "boss_handoff", "no_reward", "other_battle", "other_session", "azar_phase", "king" })
                {
                    var history = new CommandHistoryStore(null);
                    int polls = 0;
                    int triggers = 0;
                    var executor = new CommandExecutor(dispatcher, null, null, null, history,
                        (ms, frames) =>
                        {
                            int poll = Interlocked.Increment(ref polls);
                            var snap = MakeSnap(100 + poll, "ended_" + poll, false, "BATTLE_ENDED",
                                new List<int>(), battleId: poll > 1 && scenario == "other_battle" ? "b2" : "b1",
                                status: "ended", inBattle: false, battleEnded: true, turn: null);
                            snap.state.sessionId = poll > 1 && scenario == "other_session" ? "other" : "run";
                            snap.state.victoryRewardReady = poll > 1 && scenario != "no_reward" && scenario != "boss_handoff";
                            if (poll > 1 && scenario == "boss_handoff") snap.state.stageBossVictorySurface = "unlock";
                            return snap;
                        },
                        null,
                        (request, isPlay, ms, frames, tracker) =>
                        {
                            Interlocked.Increment(ref triggers);
                            tracker.SetStage(ExecutionStage.Triggered);
                            var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 }, battleId: "b1");
                            before.state.sessionId = "run";
                            if (scenario == "azar_phase") before.state.victoryQueue = EndgameTrueEndingActions.AzarQueue;
                            if (scenario == "king") before.state.victoryQueue = EndgameSanctuaryActions.KingQueue;
                            return CommandExecutor.TriggerOutcome.Success(before);
                        }, 1000, 10);
                    var command = EndTurnReq("terminal-" + scenario, timeoutMs: 350);
                    int code;
                    var receipt = executor.Execute(command, CancellationToken.None, out code);
                    Assert(polls > 1, "must wait after the initial terminal frame");
                    if (scenario == "boss_handoff")
                    {
                        Assert(code == 200 && receipt.status == CommandStatus.Succeeded &&
                            receipt.verification.evidenceType == "STAGE_BOSS_VICTORY_HANDOFF", "end_turn should verify the bound handoff");
                    }
                    else if (scenario == "victory")
                    {
                        Assert(code == 200 && receipt.status == CommandStatus.Succeeded, "bound reward should confirm end_turn");
                        Assert(receipt.verification.evidenceType == "END_TURN_VICTORY_REWARD_READY", "missing victory evidence");
                        Assert(receipt.snapshot.state.victoryRewardReady == true, "receipt lost reward evidence");
                        var duplicate = executor.Execute(command, CancellationToken.None, out code);
                        Assert(duplicate.duplicate && code == 200 && triggers == 1, "repeated command must reuse the stored receipt");
                    }
                    else
                    {
                        Assert(code == 504 && receipt.status == CommandStatus.OutcomeUnknown && !receipt.retryable,
                            "unattributed ending cannot confirm " + scenario);
                    }
                }
            }
            finally
            {
                stop.Set();
                mainThread.Join(1000);
            }
        }
    }

    private static void Test_A201_CheckEffectObservedGuards()
    {
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }, battleId: "b1").state;
        var endedEmpty = MakeSnap(105, "h_end", false, "BATTLE_ENDED", new List<int>(), battleId: null, status: "ended", inBattle: false, battleEnded: true, turn: null).state;
        var endedStillInHand = MakeSnap(105, "h_end2", false, "BATTLE_ENDED", new List<int> { 1, 2 }, battleId: "b1", status: "ended", inBattle: false, battleEnded: true, turn: 1).state;
        var switched = MakeSnap(105, "h_b2", true, "READY", new List<int> { 2 }, battleId: "b2").state;

        Assert(CommandExecutor.CheckEffectObserved(true, PlayReq("c", 1), before, endedEmpty).Kind == EffectObservationKind.Indeterminate,
            "ended empty hand must be Indeterminate");
        Assert(CommandExecutor.CheckEffectObserved(true, PlayReq("c", 1), before, endedStillInHand).Kind == EffectObservationKind.Indeterminate,
            "ended with card still in hand must be Indeterminate");
        Assert(CommandExecutor.CheckEffectObserved(true, PlayReq("c", 1), before, switched).Kind == EffectObservationKind.Indeterminate,
            "switched battleId must be Indeterminate");
    }

    private static void Test_A202_PreClickRejection()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(100, "h100", true, "READY", new List<int> { 1 }),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                trk.SetStage(ExecutionStage.Validating);
                return CommandExecutor.TriggerOutcome.Reject(409, "TARGET_NOT_SELECTABLE", "Target invalid before click.", false,
                    MakeSnap(100, "h100", true, "READY", new List<int> { 1 }));
            },
            1000, 15);

        var t = new Thread(() => { Thread.Sleep(10); disp.Drain(); });
        t.Start();
        int code;
        CommandResultDto res = exec.Execute(PlayReq("a202-pre", 1), CancellationToken.None, out code);
        t.Join(1000);
        Assert(code == 409 && res.status == CommandStatus.Rejected && res.errorCode == "TARGET_NOT_SELECTABLE",
            "pre-click rejection must stay 409 REJECTED, got " + code + "/" + res.status);
        Assert(res.executionStage == ExecutionStage.Validating, "expected VALIDATING");
    }

    private static void Test_A202_PostClickPartialFailure()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(100, "h100", true, "READY", new List<int> { 1 }),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                // Even if a trigger path attempts to return Reject after SIDE_EFFECT_POSSIBLE,
                // ExecuteUnderLease defense-in-depth MUST upgrade it to 504 OUTCOME_UNKNOWN!
                trk.SetStage(ExecutionStage.SideEffectPossible);
                return CommandExecutor.TriggerOutcome.Reject(409, "TARGET_SELECT_DID_NOT_START", "Click did not open target select.", false,
                    MakeSnap(100, "h100", true, "READY", new List<int> { 1 }));
            },
            1000, 15);

        var t = new Thread(() => { Thread.Sleep(10); disp.Drain(); });
        t.Start();
        int code;
        CommandResultDto res = exec.Execute(PlayReq("a202-post-upgrade", 1), CancellationToken.None, out code);
        t.Join(1000);
        Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "TARGET_SELECT_DID_NOT_START",
            "post-click failure MUST be 504 OUTCOME_UNKNOWN, got " + code + "/" + res.status + "/" + res.errorCode);
        Assert(!res.retryable, "post-click outcome unknown must not be retryable");
        Assert(res.executionStage == ExecutionStage.SideEffectPossible, "stage must remain SIDE_EFFECT_POSSIBLE");
    }

    private static void Test_A202_PostClickUnknownOutcome()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(100, "h100", true, "READY", new List<int> { 1 }),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                trk.SetStage(ExecutionStage.SideEffectPossible);
                return CommandExecutor.TriggerOutcome.Unknown(504, "TARGET_CLICK_REJECTED", "Target click did not consume selection.",
                    MakeSnap(100, "h100", true, "READY", new List<int> { 1 }));
            },
            1000, 15);

        var t = new Thread(() => { Thread.Sleep(10); disp.Drain(); });
        t.Start();
        int code;
        CommandResultDto res = exec.Execute(PlayReq("a202-post-unk", 1), CancellationToken.None, out code);
        t.Join(1000);
        Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "TARGET_CLICK_REJECTED",
            "expected 504 OUTCOME_UNKNOWN TARGET_CLICK_REJECTED");
        Assert(res.executionStage == ExecutionStage.SideEffectPossible, "stage must be SIDE_EFFECT_POSSIBLE");
    }

    private static void Test_A203_InitialRegistrationFailure()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        int nativeInvoked = 0;
        hist.BeforeMemoryUpsertHook = (cid, persist) =>
        {
            if (!persist) throw new InvalidOperationException("simulated memory store failure");
        };

        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(100, "h100", true, "READY", new List<int> { 1 }),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                Interlocked.Increment(ref nativeInvoked);
                return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1 }));
            },
            1000, 15);

        int code;
        CommandResultDto res = exec.Execute(PlayReq("a203-regfail", 1), CancellationToken.None, out code);
        Assert(code == 500 && res.status == CommandStatus.Failed && res.errorCode == "HISTORY_REGISTRATION_FAILED",
            "expected 500 FAILED HISTORY_REGISTRATION_FAILED, got " + code + "/" + res.status + "/" + res.errorCode);
        Assert(nativeInvoked == 0, "native trigger MUST NOT run if initial idempotency registration fails!");
    }

    private static void Test_A203_FinalizeCloneFailure()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        int nativeInvoked = 0;
        // Inject a clone failure ONLY when persisting terminal result (snapshot != null).
        hist.CloneOverride = dto =>
        {
            if (dto.snapshot != null) throw new InvalidOperationException("simulated clone boom");
            return dto.Clone();
        };

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(105, "h105", true, "READY", new List<int> { 2 }),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    Interlocked.Increment(ref nativeInvoked);
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                },
                1000, 15, scriptedProgressOverride: BoundUse);

            int code;
            CommandResultDto res = exec.Execute(PlayReq("a203-clonefail", 1), CancellationToken.None, out code);
            Assert(code == 200 && res.status == CommandStatus.OutcomeUnknown && !res.ok, "success evidence was lost");

            // History must retain an unknown-outcome receipt and prevent redispatch.
            CommandResultDto stored;
            Assert(hist.TryGet("a203-clonefail", out stored), "fallback terminal record must exist in history");
            Assert(stored.status == CommandStatus.OutcomeUnknown, "stored record must remain unknown, got " + stored.status);

            // Re-submitting same commandId MUST NOT re-execute native trigger!
            int code2;
            CommandResultDto res2 = exec.Execute(PlayReq("a203-clonefail", 1), CancellationToken.None, out code2);
            Assert(res2.duplicate && nativeInvoked == 1, "duplicate commandId must not re-execute native trigger");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_A203_DiskAuditFailure()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        hist.DiskPersistOverride = _ => { throw new IOException("disk full"); };

        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(105, "h105", true, "READY", new List<int> { 2 }),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                },
                1000, 15, scriptedProgressOverride: BoundUse);

            int code;
            CommandResultDto res = exec.Execute(PlayReq("a203-diskfail", 1), CancellationToken.None, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.Succeeded,
                "disk audit failure must not alter command outcome");
            CommandResultDto stored;
            Assert(hist.TryGet("a203-diskfail", out stored) && stored.status == CommandStatus.Succeeded,
                "in-memory idempotency record must still be stored");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_A203_ThrowingLogCallback()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(100, "h100", true, "READY", new List<int> { 1 }),
            _ => { throw new InvalidOperationException("logger exploded"); },
            (req, isPlay, pms, pfr, trk) =>
            {
                trk.SetStage(ExecutionStage.SideEffectPossible);
                throw new NullReferenceException("native boom");
            },
            1000, 15);

        var t = new Thread(() => { Thread.Sleep(10); disp.Drain(); });
        t.Start();
        int code;
        CommandResultDto res = exec.Execute(PlayReq("a203-logboom", 1), CancellationToken.None, out code);
        t.Join(1000);
        Assert(code == 504 && res.status == CommandStatus.OutcomeUnknown,
            "throwing logger must not break exception handling, got " + code + "/" + res.status);
    }

    private static void Test_A204_DeepCloneIsolation()
    {
        var hist = new CommandHistoryStore(null);
        DecisionSnapshotDto snap = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 });
        var result = new CommandResultDto
        {
            commandId = "a204-deep",
            status = CommandStatus.Succeeded,
            ok = true,
            verification = new CommandVerificationDto { diffSummary = "orig-diff" },
            snapshot = snap
        };

        hist.Upsert(result, persistToDisk: false);

        // Mutate original nested objects AFTER upsert.
        result.snapshot.state.hand[0].name = "MUTATED_ORIG";
        result.snapshot.state.mana.current = 99;
        result.snapshot.actionReadiness.reason = "MUTATED_REASON";
        result.snapshot.availableActions.cards[0].validTargetIds[0] = "MUTATED_TARGET";
        result.verification.diffSummary = "MUTATED_DIFF";

        CommandResultDto read1;
        Assert(hist.TryGet("a204-deep", out read1), "record must exist");
        Assert(read1.snapshot.state.hand[0].name == "Card1", "hand card must be isolated");
        Assert(read1.snapshot.state.mana.current == 3, "mana must be isolated");
        Assert(read1.snapshot.actionReadiness.reason == "READY", "readiness must be isolated");
        Assert(read1.snapshot.availableActions.cards[0].validTargetIds[0] == "enemy_1", "validTargetIds must be isolated");
        Assert(read1.verification.diffSummary == "orig-diff", "verification must be isolated");

        // Mutate returned copy and re-read.
        read1.snapshot.state.hand[0].name = "MUTATED_READ1";
        read1.snapshot.availableActions.cards[0].validTargetIds.Add("enemy_999");

        CommandResultDto read2;
        Assert(hist.TryGet("a204-deep", out read2), "record must still exist");
        Assert(read2.snapshot.state.hand[0].name == "Card1", "second read must be unaffected by mutating first read");
        Assert(read2.snapshot.availableActions.cards[0].validTargetIds.Count == 1, "list mutation must not leak");
    }

    private static void Test_A205_DiagnosticConsistency()
    {
        var tracker = new CommandExecutor.ExecutionTracker();
        var done = new ManualResetEventSlim(false);
        string mismatch = null;

        var writer = new Thread(() =>
        {
            for (long seq = 1; seq <= 2000; seq++)
            {
                tracker.SetBeforeSnapshot(MakeSnap(seq, "h" + seq, true, "READY", new List<int> { 1 }));
                tracker.SetStage((seq % 2 == 0) ? ExecutionStage.SideEffectPossible : ExecutionStage.Validating);
            }
            done.Set();
        });

        var reader = new Thread(() =>
        {
            while (!done.IsSet)
            {
                ExecutionDiagnosticSnapshot diag = tracker.CaptureDiagnostics();
                if (diag.BeforeSnapshot != null && diag.BeforeSnapshot.state != null)
                {
                    if (!diag.LastObservedSequence.HasValue || diag.LastObservedSequence.Value != diag.BeforeSnapshot.state.sequence)
                    {
                        mismatch = "seq mismatch: snap=" + diag.BeforeSnapshot.state.sequence + " diag=" + diag.LastObservedSequence;
                        break;
                    }
                }
            }
        });

        writer.Start();
        reader.Start();
        writer.Join(3000);
        reader.Join(3000);
        Assert(mismatch == null, "diagnostic snapshot tearing detected: " + mismatch);
    }

    private static void Test_A206_DispatcherShutdownRace()
    {
        var disp = new MainThreadDispatcher();
        int workerCount = 24;
        int executedCount = 0;
        int badOutcomes = 0;
        var startGate = new ManualResetEventSlim(false);
        var threads = new Thread[workerCount];

        for (int i = 0; i < workerCount; i++)
        {
            threads[i] = new Thread(() =>
            {
                startGate.Wait();
                DispatchOutcome<int> outcome = disp.InvokeCancellable(() =>
                {
                    Interlocked.Increment(ref executedCount);
                    return 1;
                }, 500, CancellationToken.None, null);

                if (outcome.Kind != DispatchResultKind.ShuttingDown
                    && outcome.Kind != DispatchResultKind.CancelledBeforeStart
                    && outcome.Kind != DispatchResultKind.Completed)
                {
                    Interlocked.Increment(ref badOutcomes);
                }
            });
            threads[i].Start();
        }

        var stopper = new Thread(() =>
        {
            startGate.Wait();
            Thread.SpinWait(50);
            disp.StopAccepting();
        });
        stopper.Start();

        startGate.Set();
        stopper.Join(2000);
        for (int i = 0; i < workerCount; i++) threads[i].Join(2000);

        Assert(badOutcomes == 0, "unexpected dispatch outcomes during shutdown race: " + badOutcomes);
        Assert(disp.PendingCount == 0, "StopAccepting() must leave zero orphaned items, pending=" + disp.PendingCount);

        // Draining after shutdown must NOT run any cancelled items.
        int beforeDrain = executedCount;
        disp.Drain();
        Assert(executedCount == beforeDrain, "cancelled items must not run on post-shutdown Drain()");
    }

    private static void Test_A206_RetrySemantics()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        int invoked = 0;

        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(105, "h105", true, "READY", new List<int> { 2 }),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                Interlocked.Increment(ref invoked);
                trk.SetStage(ExecutionStage.Triggered);
                return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
            },
            mainThreadCallTimeoutMs: 60,
            settlePollIntervalMs: 15, scriptedProgressOverride: BoundUse);

        // 1. Times out before start -> retryable=true AND retryRequiresNewCommandId=true.
        int code1;
        CommandResultDto res1 = exec.Execute(PlayReq("a206-old-id", 1), CancellationToken.None, out code1);
        Assert(code1 == 504 && res1.errorCode == "MAIN_THREAD_NOT_STARTED_TIMEOUT", "expected MAIN_THREAD_NOT_STARTED_TIMEOUT");
        Assert(res1.retryable && res1.retryRequiresNewCommandId, "must declare retryable=true and retryRequiresNewCommandId=true");

        // Start simulated main thread.
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            // 2. Retrying SAME commandId returns cached FAILED (duplicate=true) and does NOT execute.
            int codeSame;
            CommandResultDto resSame = exec.Execute(PlayReq("a206-old-id", 1), CancellationToken.None, out codeSame);
            Assert(codeSame == 200 && resSame.duplicate && resSame.status == CommandStatus.Failed,
                "same commandId must return cached FAILED duplicate");
            Assert(invoked == 0, "same commandId must not invoke native trigger");

            // 3. Retrying with NEW commandId executes and succeeds cleanly!
            int codeNew;
            CommandResultDto resNew = exec.Execute(PlayReq("a206-new-id", 1), CancellationToken.None, out codeNew);
            Assert(codeNew == 200 && resNew.ok && resNew.status == CommandStatus.Succeeded,
                "new commandId must succeed, got " + codeNew + "/" + resNew.status);
            Assert(invoked == 1, "new commandId must invoke native trigger once");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_A207_ShutdownCancelledDuringSettle()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var cts = new CancellationTokenSource();
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        int polls = 0;
        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) =>
                {
                    if (Interlocked.Increment(ref polls) == 1)
                    {
                        cts.Cancel();
                    }
                    return MakeSnap(101, "h100", false, "DELAY_WAIT_ACTIVE", new List<int> { 1, 2 });
                },
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                },
                1000, 15);

            int code;
            CommandResultDto res = exec.Execute(PlayReq("a207-shutdown", 1, timeoutMs: 2000), cts.Token, out code);
            Assert(code == 503 && res.status == CommandStatus.OutcomeUnknown, "expected 503 OUTCOME_UNKNOWN, got " + code + "/" + res.status);
            Assert(res.errorCode == "SHUTDOWN_CANCELLED", "expected SHUTDOWN_CANCELLED, got " + res.errorCode);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    // ==================== Task 005-D Audit Fixes (D-01 ~ D-04) ====================

    private static void Test_D01_EvictedAfter200Ids()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null); // default 200 entries
        int invoked = 0;

        var exec = new CommandExecutor(
            disp, null, null, null, hist,
            (ms, fr) => MakeSnap(105, "h105", true, "READY", new List<int> { 2 }),
            null,
            (req, isPlay, pms, pfr, trk) =>
            {
                Interlocked.Increment(ref invoked);
                return CommandExecutor.TriggerOutcome.Reject(409, "STALE_STATE", "stale", false,
                    MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
            },
            1000, 10);

        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(2); } });
        mainThread.Start();

        try
        {
            // Submit 205 distinct commandIds so "d01-0" is evicted from the 200-entry snapshot cache.
            for (int i = 0; i < 205; i++)
            {
                int c;
                exec.Execute(PlayReq("d01-" + i, 1), CancellationToken.None, out c);
            }
            int invokedBeforeReplay = invoked;
            Assert(invokedBeforeReplay == 205, "expected 205 invocations, got " + invokedBeforeReplay);

            // Re-submitting evicted "d01-0" MUST refuse replay (409 COMMAND_ID_EVICTED) and NEVER invoke native!
            int replayCode;
            CommandResultDto replayRes = exec.Execute(PlayReq("d01-0", 1), CancellationToken.None, out replayCode);
            Assert(replayCode == 409 && replayRes.status == CommandStatus.Rejected && replayRes.errorCode == "COMMAND_ID_EVICTED",
                "expected 409 REJECTED COMMAND_ID_EVICTED, got " + replayCode + "/" + replayRes.status + "/" + replayRes.errorCode);
            Assert(replayRes.duplicate, "evicted replay must have duplicate=true");
            Assert(invoked == invokedBeforeReplay, "evicted ID must NEVER re-execute native trigger!");

            // Unified /result query for evicted ID must return 410 COMMAND_RESULT_EVICTED (not 404).
            CommandResultDto queried;
            int qCode;
            ErrorResponseDto qErr;
            bool found = exec.TryGetCommandResult("d01-0", out queried, out qCode, out qErr);
            Assert(!found && qCode == 410 && qErr != null && qErr.errorCode == "COMMAND_RESULT_EVICTED",
                "expected 410 COMMAND_RESULT_EVICTED, got " + qCode + "/" + (qErr != null ? qErr.errorCode : "null"));
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_D02_HistoryReadCloneFault()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        int invoked = 0;
        bool failReads = false;

        hist.CloneOverride = dto =>
        {
            if (failReads && dto.snapshot != null)
            {
                throw new InvalidOperationException("simulated read clone fault");
            }
            return dto.Clone();
        };

        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(105, "h105", true, "READY", new List<int> { 2 }),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    Interlocked.Increment(ref invoked);
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                },
                1000, 15, scriptedProgressOverride: BoundUse);

            // 1. First execution succeeds and stores snapshot in history.
            int code1;
            CommandResultDto res1 = exec.Execute(PlayReq("d02-id", 1), CancellationToken.None, out code1);
            Assert(code1 == 200 && res1.ok && invoked == 1, "first run must succeed");

            // 2. Inject read clone fault on existing snapshot record.
            failReads = true;

            // Re-submitting same commandId MUST fail closed (500 HISTORY_READ_FAILED) and NEVER re-execute or overwrite!
            int code2;
            CommandResultDto res2 = exec.Execute(PlayReq("d02-id", 1), CancellationToken.None, out code2);
            Assert(code2 == 500 && res2.errorCode == "HISTORY_READ_FAILED",
                "expected 500 HISTORY_READ_FAILED, got " + code2 + "/" + res2.errorCode);
            Assert(invoked == 1, "read clone fault MUST NOT re-execute native trigger, invoked=" + invoked);

            // Unified query also reports 500 HISTORY_READ_FAILED (not 404).
            CommandResultDto q;
            int qCode;
            ErrorResponseDto qErr;
            Assert(!exec.TryGetCommandResult("d02-id", out q, out qCode, out qErr) && qCode == 500 && qErr.errorCode == "HISTORY_READ_FAILED",
                "expected 500 HISTORY_READ_FAILED on /result");

            // 3. Once read fault clears, original SUCCEEDED record is still intact (never overwritten!).
            failReads = false;
            Assert(exec.TryGetCommandResult("d02-id", out q, out qCode, out qErr) && qCode == 200 && q.status == CommandStatus.Succeeded,
                "original SUCCEEDED record must remain intact");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_D03_MinimalFallbackOkConsistency()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        hist.CloneOverride = dto =>
        {
            if (dto.snapshot != null) throw new InvalidOperationException("clone boom on terminal snapshot");
            return dto.Clone();
        };

        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(105, "h105", true, "READY", new List<int> { 2 }),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                },
                1000, 15, scriptedProgressOverride: BoundUse);

            int code1;
            CommandResultDto res1 = exec.Execute(PlayReq("d03-ok", 1), CancellationToken.None, out code1);
            Assert(code1 == 200 && !res1.ok && res1.status == CommandStatus.OutcomeUnknown, "POST must report lost evidence");

            // Duplicate POST must carry the same unknown outcome.
            int code2;
            CommandResultDto res2 = exec.Execute(PlayReq("d03-ok", 1), CancellationToken.None, out code2);
            Assert(code2 == 200 && !res2.ok && res2.status == CommandStatus.OutcomeUnknown && res2.duplicate,
                "duplicate POST must preserve the unknown outcome");

            // History must report the same unknown outcome.
            CommandResultDto q;
            int qCode;
            ErrorResponseDto qErr;
            Assert(exec.TryGetCommandResult("d03-ok", out q, out qCode, out qErr) && qCode == 200 && !q.ok &&
                q.status == CommandStatus.OutcomeUnknown && !q.duplicate && q.errorCode == res1.errorCode,
                "GET /result must preserve the unknown outcome");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_D04_EmergencyHistoryQuery()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        // Fail BOTH normal terminal upsert (snapshot != null) AND minimal fallback -> triggers emergencyHistory + historyDegraded!
        hist.CloneOverride = dto =>
        {
            if (dto.snapshot != null) throw new InvalidOperationException("primary finalize clone boom");
            return dto.Clone();
        };
        hist.BeforeMinimalFallbackHook = cid => { throw new InvalidOperationException("minimal fallback also failed"); };

        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(105, "h105", true, "READY", new List<int> { 2 }),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                },
                1000, 15, scriptedProgressOverride: BoundUse);

            int code1;
            CommandResultDto res1 = exec.Execute(PlayReq("d04-emg", 1), CancellationToken.None, out code1);
            Assert(code1 == 200 && !res1.ok && res1.status == CommandStatus.OutcomeUnknown &&
                exec.IsHistoryDegraded, "dual fallback failure reports unknown and engages the degraded latch");

            // Unified /result query MUST return the terminal record from emergencyHistory (NOT stale VALIDATING from primary history!).
            CommandResultDto q;
            int qCode;
            ErrorResponseDto qErr;
            Assert(exec.TryGetCommandResult("d04-emg", out q, out qCode, out qErr), "emergency record must be queryable");
            Assert(qCode == 200 && q.status == CommandStatus.OutcomeUnknown && !q.ok,
                "expected 200 SUCCEEDED ok=true from emergencyHistory, got " + qCode + "/" + q.status + "/ok=" + q.ok);

            // New unrelated command must be refused with 503 HISTORY_STORE_DEGRADED.
            int codeNew;
            CommandResultDto resNew = exec.Execute(PlayReq("d04-other", 1), CancellationToken.None, out codeNew);
            Assert(codeNew == 503 && resNew.errorCode == "HISTORY_STORE_DEGRADED", "expected 503 HISTORY_STORE_DEGRADED");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    // ==================== Task 006 Phase 1 Tests ====================

    private static void Test_P1_SelectModalSkill()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var evLog = new BridgeEventLog();
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => MakeSnap(106, "h106", true, "READY", new List<int> { 2, 3 }),
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    DecisionSnapshotDto before = MakeSnap(105, "h105", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }, modalType: "SelectSkillList");
                    before.modalSelection = MakeModal(
                        "modal_1", 1,
                        new ModalOptionDto { optionIndex = 0, optionId = "opt_10", key = "sk_a", name = "Skill A", interactable = true });
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15, evLog);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p1-modal-1",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 105,
                expectedStateHash = "h105",
                payload = new CommandPayload
                {
                    modalSessionId = "modal_1",
                    modalRevision = 1,
                    modalOptionId = "opt_10"
                }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.Succeeded,
                "select_modal_skill must succeed when modal closes, got " + code + "/" + res.status);
            Assert(evLog.GetSince(0, 0).events.Count >= 1, "event log must record command completion");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_WaitTurnBinding()
    {
        var prior = MakeSnap(1561, "before", true, "READY", new List<int>(), turn: 2).state;
        prior.turnActions = new TurnActionsDto { waitCount = 1 };
        foreach (string change in new[] { "session", "battle", "sequence", "turn", "unknown-turn", "none" })
        {
            var after = MakeSnap(1566, "after", true, "READY", new List<int>(), turn: 2).state;
            after.turnActions = new TurnActionsDto { waitCount = 0, turnUseWaitNum = 1 };
            if (change == "session") after.sessionId = "another-session";
            if (change == "battle") after.battleId = null;
            if (change == "sequence") after.sequence = prior.sequence;
            if (change == "turn") after.turn++;
            if (change == "unknown-turn") after.turn = null;
            var obs = CommandExecutor.CheckWaitTurnObserved(prior, after);
            Assert((obs.EvidenceType == "WAIT_TURN_USED") == (change == "none"), "Wait attribution: " + change);
        }
    }

    private static void Test_P1_WaitTurn()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
            before.state.turnActions = new TurnActionsDto { canEndTurn = true, waitCount = 1, turnUseWaitNum = 0, canWait = true };
            DecisionSnapshotDto after = MakeSnap(103, "h103", true, "READY", new List<int> { 1 });
            after.state.turnActions = new TurnActionsDto { canEndTurn = true, waitCount = 0, turnUseWaitNum = 1, canWait = false };

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p1-wait-1",
                commandType = "wait_turn",
                expectedBattleId = "b1",
                expectedSequence = 100,
                expectedStateHash = "h100"
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.Succeeded,
                "wait_turn must succeed when waitCount decrements, got " + code + "/" + res.status);
            CommandResultDto stored;
            Assert(res.verification.evidenceType == "WAIT_TURN_USED" &&
                hist.TryGet(cmdReq.commandId, out stored) && stored.verification.evidenceType == res.verification.evidenceType,
                "Wait counter evidence must survive result lookup.");
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_FixedAbilitySharedLock()
    {
        var before = MakeSnap(100, "before", true, "READY", new List<int>()).state;
        var after = MakeSnap(104, "after", true, "READY", new List<int>()).state;
        var request = new CommandRequest { commandType = "use_fixed_ability", payload = new CommandPayload() };
        for (int i = 1; i <= 4; i++)
        {
            string actor = "ally_" + i;
            before.allies.Add(new ActorDto { id = actor, fixedAbility = new FixedAbilityDto {
                name = "Skill " + i, skillKey = "old_" + i, usable = true } });
            after.allies.Add(new ActorDto { id = actor, fixedAbility = new FixedAbilityDto {
                name = "Skill " + i, skillKey = "new_" + i, usedThisTurn = i == 1, inactive = true } });
            request.payload.actorId = actor;
            var observed = CommandExecutor.CheckFixedAbilityObserved(request, before, after);
            Assert((observed.EvidenceType == "FIXED_ABILITY_USED") == (i == 1), "Only the caster used the skill.");
        }
        after.allies[3].fixedAbility.name = "Replacement";
        after.allies[3].fixedAbility.cooldown = 2;
        Assert(CommandExecutor.CheckFixedAbilityObserved(request, before, after).EvidenceType == null, "Replacement cooldown");
        Assert(CommandExecutor.CheckFixedAbilityObserved(request, before, after, true).Summary.Contains("BOUND_SKILL_USED"),
            "An exact native witness survives button replacement.");
        after.sessionId = "other";
        Assert(CommandExecutor.CheckFixedAbilityObserved(request, before, after, true).EvidenceType == null, "Different session");
    }

    private static void Test_P1_UseFixedAbility()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
            before.state.allies.Add(new ActorDto
            {
                id = "ally_1",
                name = "Azar",
                fixedAbility = new FixedAbilityDto { skillKey = "sk_basic", name = "Basic", usable = true, usedThisTurn = false, cooldown = 0 }
            });
            DecisionSnapshotDto after = MakeSnap(104, "h104", true, "READY", new List<int> { 1 });
            after.state.allies.Add(new ActorDto
            {
                id = "ally_1",
                name = "Azar",
                fixedAbility = new FixedAbilityDto { skillKey = "sk_basic", name = "Basic", usable = false, usedThisTurn = true, cooldown = 1 }
            });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (req, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p1-fixed-1",
                commandType = "use_fixed_ability",
                expectedBattleId = "b1",
                expectedSequence = 100,
                expectedStateHash = "h100",
                payload = new CommandPayload { actorId = "ally_1", targetActorId = "enemy_1" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.Succeeded,
                "use_fixed_ability must succeed when usedThisTurn transitions, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_P1_EventLog()
    {
        var evLog = new BridgeEventLog();
        BridgeEventDto e1 = evLog.Record(10, "BATTLE_STARTED", null, null, "h10", "Plugin", "OK", "b1");
        BridgeEventDto e2 = evLog.Record(15, "COMMAND_COMPLETED", "c1", "h10", "h15", "CommandExecutor", "OK", "play_card");

        EventFeedDto all = evLog.GetSince(0, 0);
        Assert(all.events.Count == 2 && all.latestEventId == e2.eventId, "expected 2 events");
        EventFeedDto filtered = evLog.GetSince(e1.eventId, 12);
        Assert(filtered.events.Count == 1 && filtered.events[0].relatedCommandId == "c1", "expected filtered event c1");
    }

    // ==================== Task 006-HF Reliability Hardening Tests ====================

    private static ModalSelectionDto MakeModal(string sessionId, int rev, params ModalOptionDto[] opts)
    {
        var dto = new ModalSelectionDto
        {
            modalType = "SelectSkillList",
            modalSessionId = sessionId,
            modalRevision = rev,
            canCancel = true,
            options = new List<ModalOptionDto>()
        };
        if (opts != null)
        {
            for (int i = 0; i < opts.Length; i++) dto.options.Add(opts[i]);
        }
        return dto;
    }

    private static void Test_P101_ModalReordered_RejectsStale()
    {
        // Step 1: Observe A, B, C -> SyncModalSession assigns modal_1 rev 1.
        var reg = new BattleEntityRegistry();
        string sess1;
        int rev1;
        reg.SyncModalSession("0:opt_A:skA|1:opt_B:skB|2:opt_C:skC|", out sess1, out rev1);
        Assert(sess1 == "modal_1" && rev1 == 1, "expected modal_1 rev 1, got " + sess1 + "/" + rev1);

        // Step 2: Options reorder to C, A, B -> same session, revision MUST increment to 2!
        string sess2;
        int rev2;
        reg.SyncModalSession("0:opt_C:skC|1:opt_A:skA|2:opt_B:skB|", out sess2, out rev2);
        Assert(sess2 == "modal_1" && rev2 == 2, "reorder must increment revision to 2, got " + sess2 + "/" + rev2);

        DecisionSnapshotDto current = MakeSnap(110, "h110", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        current.modalSelection = MakeModal(
            sess2, rev2,
            new ModalOptionDto { optionIndex = 0, optionId = "opt_C", key = "skC", name = "C", interactable = true },
            new ModalOptionDto { optionIndex = 1, optionId = "opt_A", key = "skA", name = "A", interactable = true },
            new ModalOptionDto { optionIndex = 2, optionId = "opt_B", key = "skB", name = "B", interactable = true });

        // Step 3: Submit stale command built from rev 1 -> MUST reject with 409 STALE_MODAL_STATE!
        var staleReq = new CommandRequest
        {
            protocolVersion = 1,
            commandId = "p101-stale-reorder",
            commandType = "select_modal_skill",
            payload = new CommandPayload
            {
                modalSessionId = sess1,
                modalRevision = rev1,
                modalOptionId = "opt_A"
            }
        };

        ModalOptionDto matched;
        int httpCode;
        string errCode, errMsg;
        bool ok = CommandExecutor.ValidateModalSelectionRequest(staleReq, current, out matched, out httpCode, out errCode, out errMsg);
        Assert(!ok && httpCode == 409 && errCode == "STALE_MODAL_STATE" && matched == null,
            "reordered modal must reject old revision with 409 STALE_MODAL_STATE, got ok=" + ok + " code=" + httpCode + " err=" + errCode);
    }

    private static void Test_ModalHandoff_ReusedOption()
    {
        var registry = new BattleEntityRegistry();
        var firstWindow = new object();
        string firstSession, nextSession;
        int firstRevision, nextRevision;
        registry.SyncModalSession("same-option", out firstSession, out firstRevision, firstWindow);
        registry.SyncModalSession("same-option", out nextSession, out nextRevision, new object());
        Assert(firstSession != nextSession && nextRevision == 1, "native replacement must get a new session without a closed frame");

        var before = MakeSnap(200, "h200", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 });
        var after = MakeSnap(201, "h201", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 });
        before.state.sessionId = after.state.sessionId = "run";
        before.modalSelection = MakeModal(firstSession, firstRevision, new ModalOptionDto { optionId = "opt_A", interactable = true });
        after.modalSelection = MakeModal(nextSession, nextRevision, new ModalOptionDto { optionId = "opt_A", interactable = true });
        var request = new CommandRequest { payload = new CommandPayload
            { modalSessionId = firstSession, modalRevision = firstRevision, modalOptionId = "opt_A" } };

        var unproven = CommandExecutor.CheckModalSelectionObserved(request, before, after);
        Assert(unproven.IndeterminateReason == "MODAL_NEW_SESSION_BUT_OPTION_STILL_PRESENT",
            "metadata rotation alone cannot confirm consumption");
        var proven = CommandExecutor.CheckModalSelectionObserved(request, before, after, selectedWindowClosed: true);
        Assert(proven.EvidenceType == "MODAL_CHOICE_ADVANCED_NATIVE_WINDOW", "closing the clicked root and opening a new one proves the handoff");
        after.modalSelection.options[0].interactable = false;
        Assert(CommandExecutor.CheckModalSelectionObserved(request, before, after, true).IndeterminateReason ==
            "MODAL_NEW_SESSION_BUT_OPTION_STILL_PRESENT", "a non-interactable successor is not ready");
    }

    private static void Test_P101_ModalClosedOrWrongSession()
    {
        var reg = new BattleEntityRegistry();
        string sess1; int rev1;
        reg.SyncModalSession("0:opt_A:skA|", out sess1, out rev1);
        reg.ClearModalSession();
        string sess2; int rev2;
        reg.SyncModalSession("0:opt_A:skA|", out sess2, out rev2);
        Assert(sess2 != sess1 && rev2 == 1, "new modal after close must allocate new sessionId");

        // Replaced session -> 409 STALE_MODAL_STATE
        DecisionSnapshotDto snap2 = MakeSnap(120, "h120", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        snap2.modalSelection = MakeModal(sess2, rev2, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

        var oldSessReq = new CommandRequest
        {
            protocolVersion = 1,
            commandId = "p101-old-sess",
            commandType = "select_modal_skill",
            payload = new CommandPayload { modalSessionId = sess1, modalRevision = 1, modalOptionId = "opt_A" }
        };
        ModalOptionDto matched; int httpCode; string errCode, errMsg;
        bool ok1 = CommandExecutor.ValidateModalSelectionRequest(oldSessReq, snap2, out matched, out httpCode, out errCode, out errMsg);
        Assert(!ok1 && httpCode == 409 && errCode == "STALE_MODAL_STATE", "wrong session must return 409 STALE_MODAL_STATE");

        // Closed modal -> 409 STALE_MODAL_STATE
        DecisionSnapshotDto closedSnap = MakeSnap(121, "h121", true, "READY", new List<int> { 1 });
        bool ok2 = CommandExecutor.ValidateModalSelectionRequest(oldSessReq, closedSnap, out matched, out httpCode, out errCode, out errMsg);
        Assert(!ok2 && httpCode == 409 && errCode == "STALE_MODAL_STATE", "closed modal must return 409 STALE_MODAL_STATE");

        // Missing modalSessionId / modalRevision / modalOptionId -> 400 MISSING_MODAL_SESSION_ID
        var indexOnlyReq = new CommandRequest
        {
            protocolVersion = 1,
            commandId = "p101-index-only",
            commandType = "select_modal_skill",
            payload = new CommandPayload { modalOptionIndex = 0 }
        };
        bool ok3 = CommandExecutor.ValidateModalSelectionRequest(indexOnlyReq, snap2, out matched, out httpCode, out errCode, out errMsg);
        Assert(!ok3 && httpCode == 400 && errCode == "MISSING_MODAL_SESSION_ID",
            "index-only request without modalSessionId/modalRevision must return 400 MISSING_MODAL_SESSION_ID, got " + httpCode + "/" + errCode);
    }

    private static void Test_P101_ModalValidOptionId()
    {
        DecisionSnapshotDto current = MakeSnap(130, "h130", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        current.modalSelection = MakeModal(
            "modal_1", 2,
            new ModalOptionDto { optionIndex = 0, optionId = "opt_C", key = "skC", name = "C", interactable = true },
            new ModalOptionDto { optionIndex = 1, optionId = "opt_A", key = "skA", name = "A", interactable = true });

        var validReq = new CommandRequest
        {
            protocolVersion = 1,
            commandId = "p101-valid",
            commandType = "select_modal_skill",
            payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 2, modalOptionId = "opt_A" }
        };
        ModalOptionDto matched; int httpCode; string errCode, errMsg;
        bool ok = CommandExecutor.ValidateModalSelectionRequest(validReq, current, out matched, out httpCode, out errCode, out errMsg);
        Assert(ok && matched != null && matched.optionId == "opt_A" && matched.optionIndex == 1,
            "valid optionId must match exact option A at index 1");
    }

    private static void Test_P102_WaitTurn_UnrelatedHashChange()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
            before.state.turnActions = new TurnActionsDto { canEndTurn = true, waitCount = 1, turnUseWaitNum = 0, canWait = true };
            // Hash changes (e.g. enemy HP drift), but waitCount & turnUseWaitNum did NOT change!
            DecisionSnapshotDto after = MakeSnap(103, "h103_enemy_hp_changed", true, "READY", new List<int> { 1 });
            after.state.turnActions = new TurnActionsDto { canEndTurn = true, waitCount = 1, turnUseWaitNum = 0, canWait = true };

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p102-wait-drift",
                commandType = "wait_turn",
                expectedBattleId = "b1",
                expectedSequence = 100,
                expectedStateHash = "h100",
                timeoutMs = 150
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "unrelated hash change must NOT confirm wait_turn, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_P102_WaitTurn_MissingTurnActions()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
            before.state.turnActions = new TurnActionsDto { canEndTurn = true, waitCount = 1, turnUseWaitNum = 0, canWait = true };
            // Missing turnActions in after snapshot -> MUST NOT treat missing as -1 < 1!
            DecisionSnapshotDto after = MakeSnap(103, "h103", true, "READY", new List<int> { 1 });
            after.state.turnActions = null;

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p102-wait-missing",
                commandType = "wait_turn",
                expectedBattleId = "b1",
                expectedSequence = 100,
                expectedStateHash = "h100",
                timeoutMs = 150
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "missing turnActions must return OUTCOME_UNKNOWN, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_P102_FixedAbility_UnrelatedHashChange()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
            before.state.allies.Add(new ActorDto
            {
                id = "ally_1",
                name = "Azar",
                fixedAbility = new FixedAbilityDto { skillKey = "sk_basic", name = "Basic", usable = true, usedThisTurn = false, cooldown = 0 }
            });
            // Hash changes, but fixedAbility flags are unchanged!
            DecisionSnapshotDto after = MakeSnap(104, "h104_unrelated", true, "READY", new List<int> { 1 });
            after.state.allies.Add(new ActorDto
            {
                id = "ally_1",
                name = "Azar",
                fixedAbility = new FixedAbilityDto { skillKey = "sk_basic", name = "Basic", usable = true, usedThisTurn = false, cooldown = 0 }
            });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p102-fixed-drift",
                commandType = "use_fixed_ability",
                expectedBattleId = "b1",
                expectedSequence = 100,
                expectedStateHash = "h100",
                timeoutMs = 150,
                payload = new CommandPayload { actorId = "ally_1", targetActorId = "enemy_1" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "unrelated hash change must NOT confirm use_fixed_ability, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_P102_FixedAbility_MissingData()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
            before.state.allies.Add(new ActorDto
            {
                id = "ally_1",
                name = "Azar",
                fixedAbility = new FixedAbilityDto { skillKey = "sk_basic", name = "Basic", usable = true, usedThisTurn = false, cooldown = 0 }
            });
            // Missing fixedAbility in after snapshot -> MUST return OUTCOME_UNKNOWN!
            DecisionSnapshotDto after = MakeSnap(104, "h104", true, "READY", new List<int> { 1 });
            after.state.allies.Add(new ActorDto { id = "ally_1", name = "Azar", fixedAbility = null });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p102-fixed-missing",
                commandType = "use_fixed_ability",
                expectedBattleId = "b1",
                expectedSequence = 100,
                expectedStateHash = "h100",
                timeoutMs = 150,
                payload = new CommandPayload { actorId = "ally_1", targetActorId = "enemy_1" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "missing fixedAbility must return OUTCOME_UNKNOWN, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_P102_Modal_MaskedByGamePaused()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(105, "h105", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_10", key = "sk_a", name = "A", interactable = true });

            // Reason changed to GAME_PAUSED, but selectSkillModalOpen is STILL true!
            DecisionSnapshotDto after = MakeSnap(106, "h106", false, "GAME_PAUSED", new List<int> { 2 }, modalType: "SelectSkillList");
            after.actionReadiness.selectSkillModalOpen = true;
            after.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_10", key = "sk_a", name = "A", interactable = true });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p102-modal-paused",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 105,
                expectedStateHash = "h105",
                timeoutMs = 150,
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_10" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "GAME_PAUSED masking open modal must NOT confirm closure, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_P102_Modal_SameRevisionHashDrift()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(105, "h105", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_10", key = "sk_a", name = "A", interactable = true });

            // Hash drifted, but same modalSessionId and same modalRevision -> MUST NOT claim chained modal!
            DecisionSnapshotDto after = MakeSnap(106, "h106_drift", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }, modalType: "SelectSkillList");
            after.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_10", key = "sk_a", name = "A", interactable = true });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p102-modal-samer",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 105,
                expectedStateHash = "h105",
                timeoutMs = 150,
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_10" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "same modalSessionId+modalRevision with hash drift must return OUTCOME_UNKNOWN, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_P102_Modal_ChainedNewRevision()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(105, "h105", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_10", key = "sk_a", name = "A", interactable = true });

            // Independent modalSessionId change proves a chained modal opened!
            DecisionSnapshotDto after = MakeSnap(106, "h106", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }, modalType: "SelectSkillList");
            after.modalSelection = MakeModal("modal_2", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_20", key = "sk_b", name = "B", interactable = true });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "p102-modal-chained",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 105,
                expectedStateHash = "h105",
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_10" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.SucceededAwaitingModalChoice,
                "new modalSessionId must confirm SUCCEEDED_AWAITING_MODAL_CHOICE, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_P201_IdentifyThrows_Redacts()
    {
        var logs = new List<string>();
        WorldItemDto dto = WorldStateReader.BuildRedactedOrIdentifiedItem(
            "SecretScrollKey_XYZ",
            () => "Secret Scroll Name",
            "scroll",
            1,
            () => { throw new InvalidOperationException("simulated IsIdentify failure"); },
            null,
            null,
            msg => logs.Add(msg));

        Assert(!dto.identified, "throwing IsIdentify must fail closed with identified=false");
        Assert(dto.identificationStatus == "IDENTIFICATION_READ_FAILED",
            "expected IDENTIFICATION_READ_FAILED, got " + dto.identificationStatus);
        Assert(dto.key == null, "real itemkey must NEVER leak on exception, got " + dto.key);
        Assert(dto.name != null && dto.name.IndexOf("Secret", StringComparison.OrdinalIgnoreCase) < 0,
            "redacted name must not leak secret name, got " + dto.name);
        Assert(logs.Count == 1 && logs[0].Contains("IDENTIFICATION_READ_FAILED"), "must log IDENTIFICATION_READ_FAILED");
        Assert(!logs[0].Contains("SecretScrollKey_XYZ") && !logs[0].Contains("Secret Scroll Name"),
            "diagnostic log itself must NEVER leak hidden item identity: " + logs[0]);
    }

    private static void Test_P201_IdentifiedVsUnidentified()
    {
        WorldItemDto idItem = WorldStateReader.BuildRedactedOrIdentifiedItem(
            "eq_sword_1", () => "Iron Sword", "equip", 1, () => true, null, null, null);
        Assert(idItem.identified && idItem.identificationStatus == "IDENTIFIED"
            && idItem.key == "eq_sword_1" && idItem.name == "Iron Sword",
            "identified item must expose key and name");

        WorldItemDto unidItem = WorldStateReader.BuildRedactedOrIdentifiedItem(
            "sc_teleport", () => "Teleport Scroll", "scroll", 2, () => false, null, null, null);
        Assert(!unidItem.identified && unidItem.identificationStatus == "UNIDENTIFIED"
            && unidItem.key == null && unidItem.stackCount == 2
            && unidItem.name != null && unidItem.name.IndexOf("Teleport", StringComparison.OrdinalIgnoreCase) < 0,
            "unidentified item must redact key and name");
    }

    private static void Test_EquipmentJournalIdentification()
    {
        var run = (TempSaveData)System.Runtime.Serialization.FormatterServices
            .GetUninitializedObject(typeof(TempSaveData));
        run.Passive_Itembase = new List<ItemBase>();
        var equip = new Item_Equip
        {
            itemkey = "secret_sword",
            Curse = new EquipCurse(),
            Enchant = new ItemEnchant { Name = "Brilliant" }
        };
        var dictionary = typeof(ItemBase).GetField("KeyDictionary",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        dictionary.SetValue(equip, new Dictionary<string, object> {
            { "name", "Sword" }, { "Description", "Sword description" }
        });

        var redacted = WorldStateReader.ReadItem(equip, "select_item", 0, run);
        Assert(!redacted.identified && redacted.key == null && redacted.description == null && !equip._Isidentify,
            "an equipment modifier must keep the item redacted until the player can identify it");

        run.Passive_Itembase.Add(new ItemBase { itemkey = GameDataEditor.GDEItemKeys.Item_Passive_Librariansjournal });
        for (int i = 0; i < 2; i++)
        {
            var revealed = WorldStateReader.ReadItem(equip, "select_item", 0, run);
            Assert(revealed.identified && revealed.key == "secret_sword" && revealed.name == "Brilliant Sword" &&
                revealed.description == "Sword description", "the journal must reveal the visible item and modifier name");
            Assert(!equip._Isidentify, "reading repeatedly must never mark the source equipment as identified");
        }

        var unknown = WorldStateReader.ReadItem(equip, "select_item", 0, null);
        Assert(!unknown.identified && unknown.key == null && unknown.description == null &&
            unknown.identificationStatus == "IDENTIFICATION_READ_FAILED", "missing run data must fail closed");

        run.Passive_Itembase.Clear();
        Assert(!WorldStateReader.ReadItem(equip, "select_item", 0, run).identified,
            "observing the item with the journal must not persist the revealed flag");
        equip.Enchant.Name = null;
        Assert(WorldStateReader.ReadItem(equip, "select_item", 0, run).identified && !equip._Isidentify,
            "plain equipment is player-visible without requiring the persisted flag");
    }

    // ==================== Task 006-HF2 P1-03 Modal Outcome Verification ====================

    private static void Test_HF2_P103_SameSessionReorderAfterClick()
    {
        // Exact Astra HF2 P1-03 repro:
        // Click did NOT consume opt_A; same modalSessionId reordered A,B,C -> C,A,B (modalRevision 1 -> 2).
        // MUST return 504 OUTCOME_UNKNOWN, NEVER 200 SUCCEEDED_AWAITING_MODAL_CHOICE!
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(200, "h200", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal(
                "modal_1", 1,
                new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true },
                new ModalOptionDto { optionIndex = 1, optionId = "opt_B", key = "skB", name = "B", interactable = true },
                new ModalOptionDto { optionIndex = 2, optionId = "opt_C", key = "skC", name = "C", interactable = true });

            DecisionSnapshotDto after = MakeSnap(201, "h201", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            after.modalSelection = MakeModal(
                "modal_1", 2,
                new ModalOptionDto { optionIndex = 0, optionId = "opt_C", key = "skC", name = "C", interactable = true },
                new ModalOptionDto { optionIndex = 1, optionId = "opt_A", key = "skA", name = "A", interactable = true },
                new ModalOptionDto { optionIndex = 2, optionId = "opt_B", key = "skB", name = "B", interactable = true });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf2-p103-reorder-after-click",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 200,
                expectedStateHash = "h200",
                timeoutMs = 150,
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "same-session reorder incrementing modalRevision MUST return 504 OUTCOME_UNKNOWN, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_HF2_P103_OptionStillPresentUnchanged()
    {
        DecisionSnapshotDto before = MakeSnap(210, "h210", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

        DecisionSnapshotDto after = MakeSnap(211, "h210", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        after.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

        var cmdReq = new CommandRequest
        {
            commandType = "select_modal_skill",
            payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
        };

        EffectObservation obs = CommandExecutor.CheckModalSelectionObserved(cmdReq, before, after);
        Assert(obs.Kind == EffectObservationKind.NotObserved,
            "unchanged modal with option still present must be NotObserved, got " + obs.Kind);
    }

    private static void Test_HF2_P103_SameSessionOptionConsumed()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(220, "h220", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal(
                "modal_1", 1,
                new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true },
                new ModalOptionDto { optionIndex = 1, optionId = "opt_B", key = "skB", name = "B", interactable = true });

            // opt_A genuinely consumed; only opt_B remains in multi-pick modal.
            DecisionSnapshotDto after = MakeSnap(221, "h221", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            after.modalSelection = MakeModal(
                "modal_1", 2,
                new ModalOptionDto { optionIndex = 0, optionId = "opt_B", key = "skB", name = "B", interactable = true });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf2-p103-consumed",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 220,
                expectedStateHash = "h220",
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.SucceededAwaitingModalChoice,
                "genuine option consumption in multi-pick modal should confirm SUCCEEDED_AWAITING_MODAL_CHOICE, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_HF2_P103_NewSessionOptionStillPresent()
    {
        DecisionSnapshotDto before = MakeSnap(230, "h230", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

        // Even if sessionId changed, opt_A is STILL present -> MUST NOT confirm!
        DecisionSnapshotDto after = MakeSnap(231, "h231", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        after.modalSelection = MakeModal("modal_2", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

        var cmdReq = new CommandRequest
        {
            commandType = "select_modal_skill",
            payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
        };

        EffectObservation obs = CommandExecutor.CheckModalSelectionObserved(cmdReq, before, after);
        Assert(obs.Kind == EffectObservationKind.Indeterminate,
            "new session with original option still present must be Indeterminate, got " + obs.Kind);
    }

    private static void Test_HF2_P103_ModalMetadataMissing()
    {
        DecisionSnapshotDto before = MakeSnap(240, "h240", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

        var cmdReq = new CommandRequest
        {
            commandType = "select_modal_skill",
            payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
        };

        // Case 1: modalSelection == null while selectSkillModalOpen == true
        DecisionSnapshotDto missingMeta = MakeSnap(241, "h241", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        missingMeta.modalSelection = null;
        Assert(CommandExecutor.CheckModalSelectionObserved(cmdReq, before, missingMeta).Kind == EffectObservationKind.Indeterminate,
            "null modalSelection while open must be Indeterminate");

        // Case 2: modalSessionId == null
        DecisionSnapshotDto missingSess = MakeSnap(242, "h242", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        missingSess.modalSelection = MakeModal(null, 2, new ModalOptionDto { optionIndex = 0, optionId = "opt_B", key = "skB", name = "B", interactable = true });
        Assert(CommandExecutor.CheckModalSelectionObserved(cmdReq, before, missingSess).Kind == EffectObservationKind.Indeterminate,
            "null modalSessionId must be Indeterminate");

        // Case 3: options == null
        DecisionSnapshotDto missingOpts = MakeSnap(243, "h243", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        missingOpts.modalSelection = new ModalSelectionDto { modalSessionId = "modal_1", modalRevision = 2, modalType = "SelectSkillList", options = null };
        Assert(CommandExecutor.CheckModalSelectionObserved(cmdReq, before, missingOpts).Kind == EffectObservationKind.Indeterminate,
            "null modal options must be Indeterminate");
    }

    private static void Test_HF2_P103_ModalSettlePollException()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(250, "h250", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => { throw new InvalidOperationException("simulated modal read exception"); },
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf2-p103-poll-ex",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 250,
                expectedStateHash = "h250",
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "SETTLE_POLL_EXCEPTION",
                "modal read exception during settle must return 504 OUTCOME_UNKNOWN/SETTLE_POLL_EXCEPTION, got " + code + "/" + res.status + "/" + res.errorCode);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_HF2R3_Item3_PartialModalRead()
    {
        // Astra Round 3 Item 3:
        // Modal still open with 2 raw options; target item (opt_A) is temporarily unreadable,
        // other item (opt_B) reads normally -> optionsComplete=false, rawOptionCount=2, unreadableOptionCount=1.
        // Full CommandExecutor.Execute MUST return 504 OUTCOME_UNKNOWN, NEVER 200 SUCCEEDED_AWAITING_MODAL_CHOICE!
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(260, "h260", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal(
                "modal_1", 1,
                new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true },
                new ModalOptionDto { optionIndex = 1, optionId = "opt_B", key = "skB", name = "B", interactable = true });
            before.modalSelection.optionsComplete = true;
            before.modalSelection.rawOptionCount = 2;
            before.modalSelection.unreadableOptionCount = 0;

            DecisionSnapshotDto afterPartial = MakeSnap(261, "h261", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            afterPartial.modalSelection = MakeModal(
                "modal_1", 2,
                new ModalOptionDto { optionIndex = 1, optionId = "opt_B", key = "skB", name = "B", interactable = true });
            afterPartial.modalSelection.optionsComplete = false;
            afterPartial.modalSelection.rawOptionCount = 2;
            afterPartial.modalSelection.unreadableOptionCount = 1;

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => afterPartial,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf2r3-item3-partial-modal",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 260,
                expectedStateHash = "h260",
                timeoutMs = 150,
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "partial modal read with target unreadable MUST return 504 OUTCOME_UNKNOWN, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    // ==================== Task 006-HF3 FIX-03 Modal Three-Valued State ====================

    private static void Test_HF3_Fix03_ModalStateUnknown()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(270, "h270", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

            // After snapshot has modalState == "UNKNOWN" (e.g. UI read exception) -> MUST NOT report CLOSED!
            DecisionSnapshotDto afterUnknown = MakeSnap(271, "h271", true, "READY", new List<int> { 1 });
            afterUnknown.actionReadiness.selectSkillModalOpen = false;
            afterUnknown.actionReadiness.modalState = "UNKNOWN";
            afterUnknown.modalSelection = null;

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => afterUnknown,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf3-fix03-unknown",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 270,
                expectedStateHash = "h270",
                timeoutMs = 150,
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "modalState=UNKNOWN must NEVER confirm modalClosed, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_HF3_Fix03_ModalOpenEmptyButtonList()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();

        try
        {
            DecisionSnapshotDto before = MakeSnap(280, "h280", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

            // Live SelectSkillList UI still open (modalState=OPEN), but ButtonList became null/empty!
            DecisionSnapshotDto afterEmpty = MakeSnap(281, "h281", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
            afterEmpty.actionReadiness.modalState = "OPEN";
            afterEmpty.modalSelection = new ModalSelectionDto
            {
                modalSessionId = "modal_1",
                modalRevision = 2,
                modalType = "SelectSkillList",
                optionsComplete = false,
                rawOptionCount = 0,
                unreadableOptionCount = 1,
                options = new List<ModalOptionDto>()
            };

            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => afterEmpty,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15);

            var cmdReq = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf3-fix03-empty-btnlist",
                commandType = "select_modal_skill",
                expectedBattleId = "b1",
                expectedSequence = 280,
                expectedStateHash = "h280",
                timeoutMs = 150,
                payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
            };

            int code;
            CommandResultDto res = exec.Execute(cmdReq, CancellationToken.None, out code);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown,
                "live modal with null/empty ButtonList must return 504 OUTCOME_UNKNOWN, got " + code + "/" + res.status);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    private static void Test_HF3_Fix03_ModalStateNull()
    {
        DecisionSnapshotDto before = MakeSnap(290, "h290", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        before.modalSelection = MakeModal("modal_1", 1, new ModalOptionDto { optionIndex = 0, optionId = "opt_A", key = "skA", name = "A", interactable = true });

        DecisionSnapshotDto afterNull = MakeSnap(291, "h291", true, "READY", new List<int> { 1 });
        afterNull.actionReadiness.modalState = null;

        var cmdReq = new CommandRequest
        {
            commandType = "select_modal_skill",
            payload = new CommandPayload { modalSessionId = "modal_1", modalRevision = 1, modalOptionId = "opt_A" }
        };

        EffectObservation obs = CommandExecutor.CheckModalSelectionObserved(cmdReq, before, afterNull);
        Assert(obs.Kind == EffectObservationKind.Indeterminate,
            "missing modalState must NOT confirm closure, got " + obs.Kind);
    }

    private static void Test_HF4_I03_ModalStateUnknownBlocksNormalActions()
    {
        string reason;
        Assert(!BattleActionGate.IsModalStateSafeForNormalAction("UNKNOWN", out reason) && reason == "MODAL_STATE_UNKNOWN",
            "UNKNOWN modalState must block all normal actions with MODAL_STATE_UNKNOWN");
        Assert(!BattleActionGate.IsModalStateSafeForNormalAction(null, out reason) && reason == "MODAL_STATE_UNKNOWN",
            "null modalState must block all normal actions with MODAL_STATE_UNKNOWN");
        Assert(!BattleActionGate.IsModalStateSafeForNormalAction("OPEN", out reason) && reason == "MODAL_SKILL_SELECT_OPEN",
            "OPEN modalState must block all normal actions with MODAL_SKILL_SELECT_OPEN");
        Assert(BattleActionGate.IsModalStateSafeForNormalAction("CLOSED", out reason) && reason == null,
            "CLOSED modalState must allow normal action readiness evaluation");
    }

    private static void Test_HF5_03_SameCommandIdDifferentSemantics()
    {
        var disp = new MainThreadDispatcher();
        var hist = new CommandHistoryStore(null);
        var stop = new ManualResetEventSlim(false);
        var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        mainThread.Start();
        try
        {
            DecisionSnapshotDto before = MakeSnap(300, "h300", true, "READY", new List<int> { 10, 20 });
            DecisionSnapshotDto after = MakeSnap(301, "h301", true, "READY", new List<int> { 20 });
            var exec = new CommandExecutor(
                disp, null, null, null, hist,
                (ms, fr) => after,
                null,
                (r, isPlay, pms, pfr, trk) =>
                {
                    trk.SetStage(ExecutionStage.Triggered);
                    return CommandExecutor.TriggerOutcome.Success(before);
                },
                1000, 15, scriptedProgressOverride: BoundUse);

            var req1 = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf5-03-shared-id",
                commandType = "play_card",
                expectedBattleId = "b1",
                expectedSequence = 300,
                expectedStateHash = "h300",
                payload = new CommandPayload { cardInstanceId = 10 }
            };
            int code1;
            CommandResultDto res1 = exec.Execute(req1, CancellationToken.None, out code1);
            Assert(code1 == 200 && res1.ok && res1.status == CommandStatus.Succeeded, "initial play_card must succeed");

            // Exact same semantic replay -> 200 duplicate=true
            int codeDup;
            CommandResultDto resDup = exec.Execute(req1, CancellationToken.None, out codeDup);
            Assert(codeDup == 200 && resDup.ok && resDup.duplicate, "identical replay must return cached duplicate=true");

            // Same commandId with DIFFERENT commandType (end_turn) -> MUST reject with 409 IDEMPOTENCY_KEY_CONFLICT!
            var reqConflictType = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf5-03-shared-id",
                commandType = "end_turn",
                expectedBattleId = "b1",
                expectedSequence = 300,
                expectedStateHash = "h300"
            };
            int codeConflict1;
            CommandResultDto resConflict1 = exec.Execute(reqConflictType, CancellationToken.None, out codeConflict1);
            Assert(codeConflict1 == 409 && !resConflict1.ok && resConflict1.errorCode == "IDEMPOTENCY_KEY_CONFLICT",
                "reusing commandId for different commandType must return 409 IDEMPOTENCY_KEY_CONFLICT, got " + codeConflict1 + "/" + resConflict1.errorCode);

            // Same commandId & commandType with DIFFERENT payload (cardInstanceId=20) -> MUST reject with 409 IDEMPOTENCY_KEY_CONFLICT!
            var reqConflictPayload = new CommandRequest
            {
                protocolVersion = 1,
                commandId = "hf5-03-shared-id",
                commandType = "play_card",
                expectedBattleId = "b1",
                expectedSequence = 300,
                expectedStateHash = "h300",
                payload = new CommandPayload { cardInstanceId = 20 }
            };
            int codeConflict2;
            CommandResultDto resConflict2 = exec.Execute(reqConflictPayload, CancellationToken.None, out codeConflict2);
            Assert(codeConflict2 == 409 && !resConflict2.ok && resConflict2.errorCode == "IDEMPOTENCY_KEY_CONFLICT",
                "reusing commandId for different payload must return 409 IDEMPOTENCY_KEY_CONFLICT, got " + codeConflict2 + "/" + resConflict2.errorCode);
        }
        finally
        {
            stop.Set();
            mainThread.Join(1000);
        }
    }

    // ==================== Task NEON-E003 Production-Driven Fault Injection Tests ====================
    // Architecture rule (§7.1):
    // Fakes ONLY simulate dumb game containers, controllable frame scheduling, and fault injection.
    // Fakes NEVER perform swap orchestration or compensation/rollback; production WorldActionExecutor
    // executes 100% of commit, failure classification, dual-slot compensation, and conservation checks!

    private sealed class FakeLevelUpPrimitives : WorldActionExecutor.INativeLevelUpPrimitives
    {
        public bool InBattle;
        public bool CharStatActive = true;
        public bool EffectQueueReady = true;
        public int NowSelectNum = 1;
        public int NowCharIndex = 0;

        public int Soul = 3;
        public int MaxLevel = 6;
        public int Difficulty = 1; // 2 triggers 2nd bonus skill selection at LV 2
        public int DelayQueueCount = 0;

        public bool SelectSkillOpen;
        public int SelectSkillOptionCount = 3;
        public int SelectSkillInteractableCount = 3;
        public bool UnrelatedModalOpen;
        public string UnrelatedModalType;

        // Controllable delayed spawn: opens SelectSkillList after N InspectSkillSelectionModal polls.
        public int OpenSelectSkillAfterPolls = 0;
        public int PollCount = 0;
        public bool NeverOpenSelectSkill;
        public bool OpenUnrelatedModalInstead;
        public Func<bool> OnWorldSkillSelect;
        public int WorldSkillSelectCalls;
        public bool SkipSkillAddOnSelect;
        public string SkillRemovedOnSelect;
        public Action<List<string>> AutoTrim;
        public string OverrideAddedSkillKey; // Fault injection: select A, actually add B!
        public bool InjectForeignSameTypeModal; // Fault injection: open interactable SelectSkillList NOT bound to target upgrade!
        public bool ForeignModalIsCharFaceBound;
        public int? ForeignModalCharIndex;
        public string ForeignModalCharKey;

        public int ModalSequence = 0;
        public string ActiveModalInstanceId;
        public bool ActiveModalCharFaceBound;
        public int? ActiveModalBoundCharIndex;
        public string ActiveModalBoundCharKey;
        public object ActiveModalBoundNativeHandle;
        private int lastUpgradedCharIndex = 0;

        public class FakeChar
        {
            public string Key = "Hein";
            public int Level = 1;
            public int UpgradeStoneCost = 1;
            public int InputSoul = 0;
            public int Hp = 20;
            public int MaxHp = 25;
            public int MaxHpGain = 5;
            public bool IsLucy = false;
            public List<string> Skills = new List<string> { "BasicAttack", "BasicHeal" };
        }

        public List<FakeChar> Party = new List<FakeChar>
        {
            new FakeChar { Key = "Hein", Level = 1, UpgradeStoneCost = 1, Hp = 20, MaxHp = 25 },
            new FakeChar { Key = "Joey", Level = 2, UpgradeStoneCost = 2, Hp = 30, MaxHp = 30 }
        };

        public int NativeUpgradeCallCount;
        public Action<FakeChar> CustomUpgradeOverride;
        public bool ThrowAfterEntry;
        public bool EarlyReturnNoMutation;
        private int pendingQueuedSkillModals;

        public bool IsInBattle() { return InBattle; }
        public bool IsCharStatActive() { return CharStatActive; }
        public bool IsFieldEffectQueueReady() { return EffectQueueReady; }

        public WorldActionExecutor.SkillSelectModalObservation InspectSkillSelectionModal()
        {
            PollCount++;
            if (!SelectSkillOpen && pendingQueuedSkillModals > 0 && !NeverOpenSelectSkill)
            {
                if (OpenUnrelatedModalInstead)
                {
                    UnrelatedModalOpen = true;
                    UnrelatedModalType = "PassiveUnlock";
                }
                else if (InjectForeignSameTypeModal)
                {
                    SelectSkillOpen = true;
                    ModalSequence++;
                    ActiveModalInstanceId = "ssl_foreign_" + ModalSequence;
                    ActiveModalCharFaceBound = ForeignModalIsCharFaceBound;
                    ActiveModalBoundCharIndex = ForeignModalCharIndex;
                    ActiveModalBoundCharKey = ForeignModalCharKey;
                    ActiveModalBoundNativeHandle = (ForeignModalCharIndex.HasValue && ForeignModalCharIndex.Value >= 0 && ForeignModalCharIndex.Value < Party.Count)
                        ? Party[ForeignModalCharIndex.Value]
                        : null;
                }
                else if (OpenSelectSkillAfterPolls <= 0 || PollCount >= OpenSelectSkillAfterPolls)
                {
                    SelectSkillOpen = true;
                    pendingQueuedSkillModals--;
                    ModalSequence++;
                    ActiveModalInstanceId = "ssl_upgrade_" + ModalSequence;
                    ActiveModalCharFaceBound = true;
                    ActiveModalBoundCharIndex = lastUpgradedCharIndex;
                    ActiveModalBoundCharKey = Party[lastUpgradedCharIndex].Key;
                    ActiveModalBoundNativeHandle = Party[lastUpgradedCharIndex];
                }
            }
            return new WorldActionExecutor.SkillSelectModalObservation
            {
                selectSkillOpen = SelectSkillOpen,
                modalInstanceId = SelectSkillOpen ? ActiveModalInstanceId : null,
                isCharFaceSkillAddBound = SelectSkillOpen && ActiveModalCharFaceBound,
                boundCharIndex = SelectSkillOpen ? ActiveModalBoundCharIndex : null,
                boundCharKey = SelectSkillOpen ? ActiveModalBoundCharKey : null,
                boundNativeHandle = SelectSkillOpen ? ActiveModalBoundNativeHandle : null,
                optionCount = SelectSkillOpen ? SelectSkillOptionCount : 0,
                interactableOptionCount = SelectSkillOpen ? SelectSkillInteractableCount : 0,
                unrelatedModalOpen = UnrelatedModalOpen,
                unrelatedModalType = UnrelatedModalType,
                delayQueueCount = DelayQueueCount
            };
        }

        public bool TryResolveTarget(int? requestedCharIndex, out WorldActionExecutor.LevelUpTargetSnapshot target, out string errorCode, out string errorMessage)
        {
            target = null; errorCode = null; errorMessage = null;
            if (!CharStatActive) { errorCode = "CHAR_STAT_NOT_ACTIVE"; errorMessage = "CharStatV4 not active"; return false; }
            int idx;
            if (requestedCharIndex.HasValue)
            {
                idx = requestedCharIndex.Value;
                if (idx < 0 || idx >= Party.Count) { errorCode = "INVALID_CHAR_INDEX"; errorMessage = "Out of range"; return false; }
            }
            else
            {
                if (NowSelectNum != 1 || NowCharIndex < 0 || NowCharIndex >= Party.Count)
                {
                    errorCode = "NO_CHAR_SELECTED"; errorMessage = "Not on character tab"; return false;
                }
                idx = NowCharIndex;
            }
            FakeChar ch = Party[idx];
            target = new WorldActionExecutor.LevelUpTargetSnapshot
            {
                resolvedIndex = idx,
                charKey = ch.Key,
                isLucy = ch.IsLucy,
                hasValidCharacter = !ch.IsLucy,
                level = ch.Level,
                maxLevel = MaxLevel,
                upgradeStoneCost = ch.UpgradeStoneCost,
                currentSoul = Soul,
                inputSoul = ch.InputSoul,
                maxHp = ch.MaxHp,
                hp = ch.Hp,
                delayQueueCount = DelayQueueCount,
                difficulty = Difficulty,
                skillCount = ch.Skills.Count,
                nativeHandle = ch
            };
            return true;
        }

        public WorldActionExecutor.NativeLevelUpExecOutcome InvokeNativeUpgradeRaw(WorldActionExecutor.LevelUpTargetSnapshot target)
        {
            NativeUpgradeCallCount++;
            FakeChar ch = (FakeChar)target.nativeHandle;
            if (ThrowAfterEntry)
            {
                return new WorldActionExecutor.NativeLevelUpExecOutcome
                {
                    invokedCleanly = false,
                    sideEffectPossible = true,
                    errorCode = "UPGRADE_EXCEPTION",
                    message = "Simulated native exception inside CharFace.Upgrade()"
                };
            }
            if (EarlyReturnNoMutation)
            {
                return new WorldActionExecutor.NativeLevelUpExecOutcome
                {
                    invokedCleanly = true,
                    sideEffectPossible = true,
                    afterLevel = ch.Level,
                    afterSoul = Soul,
                    afterInputSoul = ch.InputSoul,
                    afterMaxHp = ch.MaxHp,
                    afterHp = ch.Hp,
                    afterDelayQueueCount = DelayQueueCount,
                    selectSkillModalOpen = SelectSkillOpen,
                    passiveUnlockModalOpen = UnrelatedModalOpen
                };
            }
            if (CustomUpgradeOverride != null)
            {
                CustomUpgradeOverride(ch);
            }
            else
            {
                if (ch.Level < MaxLevel && ch.UpgradeStoneCost <= Soul && !InBattle)
                {
                    Soul -= ch.UpgradeStoneCost;
                    ch.InputSoul += ch.UpgradeStoneCost;
                    int prevMax = ch.MaxHp;
                    ch.Level += 1;
                    ch.MaxHp += ch.MaxHpGain;
                    if (ch.MaxHp > prevMax) ch.Hp = Math.Min(ch.MaxHp, ch.Hp + (ch.MaxHp - prevMax));
                    int queued = (Difficulty == 2 && ch.Level == 2) ? 2 : 1;
                    DelayQueueCount += queued;
                    pendingQueuedSkillModals += queued;
                    lastUpgradedCharIndex = target.resolvedIndex;
                    PollCount = 0;
                }
            }
            return new WorldActionExecutor.NativeLevelUpExecOutcome
            {
                invokedCleanly = true,
                sideEffectPossible = true,
                afterLevel = ch.Level,
                afterSoul = Soul,
                afterInputSoul = ch.InputSoul,
                afterMaxHp = ch.MaxHp,
                afterHp = ch.Hp,
                afterDelayQueueCount = DelayQueueCount,
                selectSkillModalOpen = SelectSkillOpen,
                passiveUnlockModalOpen = UnrelatedModalOpen
            };
        }

        public Action<List<string>> CaptureSkillAutoTrim(int charIndex)
        {
            return AutoTrim;
        }

        public bool TryReadCharacterSkills(int charIndex, out int skillCount, out List<string> skillKeys)
        {
            skillCount = -1; skillKeys = null;
            if (charIndex < 0 || charIndex >= Party.Count) return false;
            skillKeys = new List<string>(Party[charIndex].Skills);
            skillCount = skillKeys.Count;
            return true;
        }

        public bool TryExecuteWorldSelectSkillRaw(WorldSnapshotDto before, CommandPayload p, out string selectedSkillKey, out int httpStatusCode, out string errorCode, out string errorMessage)
        {
            selectedSkillKey = null; httpStatusCode = 200; errorCode = null; errorMessage = null;
            WorldSkillSelectCalls++;
            if (OnWorldSkillSelect != null) return OnWorldSkillSelect();
            if (!SelectSkillOpen)
            {
                httpStatusCode = 409; errorCode = "SELECT_SKILL_NOT_ACTIVE"; errorMessage = "No SelectSkillList open";
                return false;
            }
            int idx = p.optionIndex.HasValue ? p.optionIndex.Value : 0;
            if (idx < 0 || idx >= SelectSkillOptionCount)
            {
                httpStatusCode = 400; errorCode = "INVALID_OPTION_INDEX"; errorMessage = "Out of range";
                return false;
            }
            selectedSkillKey = "Skill_Choice_" + idx + "_" + Party[lastUpgradedCharIndex].Skills.Count;
            if (!SkipSkillAddOnSelect)
            {
                string keyToAdd = !string.IsNullOrEmpty(OverrideAddedSkillKey) ? OverrideAddedSkillKey : selectedSkillKey;
                Party[lastUpgradedCharIndex].Skills.Add(keyToAdd);
                if (SkillRemovedOnSelect != null)
                    Party[lastUpgradedCharIndex].Skills.Remove(SkillRemovedOnSelect);
            }
            SelectSkillOpen = false;
            ActiveModalInstanceId = null;
            DelayQueueCount = Math.Max(0, DelayQueueCount - 1);
            PollCount = 0;
            return true;
        }

        public WorldSnapshotDto CaptureSnapshot()
        {
            string mode = SelectSkillOpen ? "select_skill" : (UnrelatedModalOpen ? "modal_popup" : (CharStatActive ? "char_stat" : "overworld"));
            var modal = SelectSkillOpen ? MakeModal(ActiveModalInstanceId, ModalSequence) : null;
            if (modal != null)
            {
                modal.rawOptionCount = SelectSkillOptionCount;
                for (int i = 0; i < modal.rawOptionCount; i++)
                    modal.options.Add(new ModalOptionDto { optionId = "opt_" + i, optionIndex = i,
                        interactable = i < SelectSkillInteractableCount });
            }
            return new WorldSnapshotDto
            {
                sceneMode = mode,
                selectSkill = modal,
                stateHash = mode + ":lv" + Party[0].Level + ":soul" + Soul + ":sk" + Party[0].Skills.Count + ":um" + UnrelatedModalOpen,
                sequence = 1
            };
        }
    }

    private static CommandResultDto RunWorldCmd(WorldActionExecutor exec, string cmdType, CommandPayload payload, out int httpCode, int timeoutMs = 400, string expectedStateHash = null, long? sequence = null)
    {
        var req = new CommandRequest
        {
            protocolVersion = 1,
            commandId = "e004-" + Guid.NewGuid().ToString("N").Substring(0, 8),
            expectedSequence = sequence,
            commandType = cmdType,
            expectedStateHash = expectedStateHash,
            payload = payload ?? new CommandPayload(),
            timeoutMs = timeoutMs
        };
        bool leaseTransferred;
        return exec.Execute(req, 0, CancellationToken.None, null, out httpCode, out leaseTransferred);
    }

    // ---- Upgrade E003 Tests (10) ----

    private static void TestLevelUpSkillAutoTrim()
    {
        const string kept = "S_AlreadyLearned";
        string defaultSkill = GameDataEditor.GDEItemKeys.Skill_S_DefultSkill_1;
        string placeholder = GameDataEditor.GDEItemKeys.Skill_S_SacrificeSkill;
        foreach (string removed in new[] { defaultSkill, placeholder, kept })
        {
            string trimCandidate = removed == placeholder ? placeholder : defaultSkill;
            var native = new FakeLevelUpPrimitives { SkillRemovedOnSelect = removed };
            native.Party[0].Skills = new List<string> { trimCandidate, kept };
            native.AutoTrim = keys => WorldActionExecutor.TrimLearnedSkills(keys, 2,
                GameDataEditor.GDEItemKeys.CharRole_Role_DPS, key => key == defaultSkill);
            using (var h = new WorldFrameHarness("char_stat_level_up", null, native.CaptureSnapshot(),
                levelUp: native, capture: native.CaptureSnapshot))
            {
                h.Tick(1, 0);
                h.Tick(2, 20);
                h.Tick(3, 40);
                Assert(h.Receipt().status == CommandStatus.SucceededAwaitingModalChoice, "native upgrade opens the bound selector");
                var choice = h.World.ExecWorldSelectSkill(native.CaptureSnapshot(), new CommandPayload { optionIndex = 0 });
                if (removed == kept)
                    Assert(choice.outcomeUnknown && choice.errorCode == "UPGRADE_SKILL_ADD_NOT_VERIFIED" &&
                        h.World.PendingUpgradePhase == "UPGRADE_UNKNOWN", "unexpected removal must latch UPGRADE_UNKNOWN");
                else
                    Assert(choice.actionEvidenceVerified && choice.verificationOverride.lifecyclePhase == "UPGRADE_COMPLETED" &&
                        h.World.PendingUpgradePhase == null, "the native trim must settle the upgrade: " + removed);
                Assert(native.WorldSkillSelectCalls == 1 && native.NativeUpgradeCallCount == 1,
                    "the native upgrade and skill choice are each triggered once");
            }
        }
    }

    private static void Test_E003_LevelUp_ValidFullLifecycle()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeLevelUpPrimitives();
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 300);

            int code;
            var res = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.SucceededAwaitingModalChoice,
                "valid upgrade with open SelectSkillList must return 200 SUCCEEDED_AWAITING_MODAL_CHOICE, got " + code + "/" + res.status);
            Assert(res.verification != null && res.verification.lifecyclePhase == "UPGRADE_READY",
                "lifecyclePhase must be UPGRADE_READY, got " + (res.verification != null ? res.verification.lifecyclePhase : "null"));
            Assert(rt.Party[0].Level == 2 && rt.Soul == 2 && rt.Party[0].InputSoul == 1, "level/soul/inputSoul must update");
            Assert(exec.PendingUpgradePhase == "UPGRADE_READY", "tracker must be in UPGRADE_READY");

            // Stage C: world_select_skill independently verifies SkillDatas grew and marks UPGRADE_COMPLETED!
            int selCode;
            var selRes = RunWorldCmd(exec, "world_select_skill", new CommandPayload { optionIndex = 1 }, out selCode);
            Assert(selCode == 200 && selRes.ok && selRes.status == CommandStatus.Succeeded, "skill select must succeed");
            Assert(selRes.verification != null && selRes.verification.lifecyclePhase == "UPGRADE_COMPLETED",
                "lifecyclePhase must be UPGRADE_COMPLETED, got " + (selRes.verification != null ? selRes.verification.lifecyclePhase : "null"));
            Assert(rt.Party[0].Skills.Count == 3 && exec.PendingUpgradePhase == null, "skill added and pending upgrade cleared");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_InsufficientSoulstones()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeLevelUpPrimitives { Soul = 1 };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 200);
            int code;
            var res = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 1 }, out code);
            Assert(code == 409 && !res.ok && res.errorCode == "INSUFFICIENT_SOULSTONES" && rt.NativeUpgradeCallCount == 0,
                "insufficient soulstones must reject 409 zero side effects");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_IneligibleConditions()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeLevelUpPrimitives { Soul = 10 };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 200);
            int code;

            rt.Party[0].Level = 6;
            Assert(RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code).errorCode == "MAX_LEVEL_REACHED" && code == 409, "MAXLV");
            rt.Party[0].Level = 1;
            Assert(RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 99 }, out code).errorCode == "INVALID_CHAR_INDEX" && code == 400, "INVALID_CHAR_INDEX");
            rt.NowSelectNum = 0;
            Assert(RunWorldCmd(exec, "char_stat_level_up", new CommandPayload(), out code).errorCode == "NO_CHAR_SELECTED" && code == 409, "Lucy tab");
            rt.NowSelectNum = 1;
            rt.UnrelatedModalOpen = true; rt.UnrelatedModalType = "PassiveUnlock";
            Assert(RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code).errorCode == "UPGRADE_MODAL_PENDING" && code == 409, "blocking modal");
            rt.UnrelatedModalOpen = false;
            rt.InBattle = true;
            Assert(RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code).errorCode == "CANNOT_LEVEL_UP_IN_BATTLE" && code == 409, "in battle");
            rt.InBattle = false;
            rt.EffectQueueReady = false;
            Assert(RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code).errorCode == "FIELD_SYSTEM_UNAVAILABLE" && code == 409, "no EffectDelays");
            rt.EffectQueueReady = true;
            Assert(rt.NativeUpgradeCallCount == 0, "zero Upgrade() calls across all rejections");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_PostconditionViolations()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeLevelUpPrimitives { Soul = 3 };
            rt.CustomUpgradeOverride = ch => { ch.Level += 1; }; // bypassed soul & queue
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 200);
            int code;
            var res = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code);
            Assert(code == 500 && !res.ok && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "UPGRADE_POSTCONDITION_MISMATCH",
                "bypassed postconditions must return 500 OUTCOME_UNKNOWN");
            // Subsequent retry with NEW commandId must be blocked with 409 UPGRADE_RECONCILIATION_REQUIRED!
            int code2;
            var res2 = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code2);
            Assert(code2 == 409 && res2.errorCode == "UPGRADE_RECONCILIATION_REQUIRED" && rt.NativeUpgradeCallCount == 1,
                "unconfirmed upgrade must block subsequent retry with new commandId");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_NativeEarlyReturn()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeLevelUpPrimitives { EarlyReturnNoMutation = true };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 200);
            int code;
            var res = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code);
            Assert(code == 409 && res.errorCode == "UPGRADE_REJECTED_BY_NATIVE" && exec.PendingUpgradePhase == null,
                "silent native early return must reject 409 without latching pending upgrade");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_ExceptionAfterEntry()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeLevelUpPrimitives { ThrowAfterEntry = true };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 200);
            int code;
            var res = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code);
            Assert(code == 500 && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "UPGRADE_EXCEPTION",
                "exception inside Upgrade() must return 500 OUTCOME_UNKNOWN");
            int code2;
            var res2 = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code2);
            Assert(code2 == 409 && res2.errorCode == "UPGRADE_RECONCILIATION_REQUIRED" && rt.NativeUpgradeCallCount == 1,
                "exception must latch UPGRADE_UNKNOWN and block duplicate charge");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_WindowMissingBlocksDup()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Skill window NEVER appears -> MUST NOT return 200 SUCCEEDED; MUST return OUTCOME_UNKNOWN/UPGRADE_SKILL_SELECT_PENDING
            // and reject a 2nd char_stat_level_up with a NEW commandId to prevent double charging!
            var rt = new FakeLevelUpPrimitives { Soul = 5, NeverOpenSelectSkill = true };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 80);

            int code1;
            var res1 = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code1, timeoutMs: 300);
            Assert(code1 == 504 && !res1.ok && res1.status == CommandStatus.OutcomeUnknown && res1.errorCode == "UPGRADE_SKILL_SELECT_PENDING",
                "missing skill window must NOT return 200; expected 504 UPGRADE_SKILL_SELECT_PENDING, got " + code1 + "/" + res1.status + "/" + res1.errorCode);
            Assert(res1.verification != null && res1.verification.lifecyclePhase == "UPGRADE_TRIGGERED",
                "phase must remain UPGRADE_TRIGGERED");
            Assert(rt.Soul == 4 && rt.Party[0].Level == 2, "initial charge occurred once");

            // Submit a second upgrade with a DIFFERENT commandId while still pending -> MUST reject 409 UPGRADE_ALREADY_PENDING!
            int code2;
            var res2 = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code2, timeoutMs: 300);
            Assert(code2 == 409 && !res2.ok && res2.errorCode == "UPGRADE_ALREADY_PENDING",
                "duplicate upgrade with new commandId must reject 409 UPGRADE_ALREADY_PENDING, got " + code2 + "/" + res2.errorCode);
            Assert(rt.Soul == 4 && rt.NativeUpgradeCallCount == 1, "zero double soulstone charge!");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_UnrelatedPopup()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // PassiveUnlock (unrelated modal) appears instead of SelectSkillList -> MUST NOT misclassify as UPGRADE_READY or 200!
            var rt = new FakeLevelUpPrimitives { Soul = 5, OpenUnrelatedModalInstead = true };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 80);

            int code;
            var res = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code, timeoutMs: 300);
            Assert(code == 504 && !res.ok && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "UPGRADE_SKILL_SELECT_PENDING",
                "unrelated popup must NOT claim UPGRADE_READY/200, got " + code + "/" + res.status + "/" + res.errorCode);
            Assert(res.message.IndexOf("PassiveUnlock", StringComparison.Ordinal) >= 0, "must diagnose unrelated modal");
            Assert(exec.PendingUpgradePhase == "UPGRADE_TRIGGERED", "pending upgrade stays armed");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_DelayedWindow()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Skill window appears on poll #3 (delayed across frames) -> waits cleanly and transitions UPGRADE_TRIGGERED -> UPGRADE_READY!
            var rt = new FakeLevelUpPrimitives { Soul = 5, OpenSelectSkillAfterPolls = 3 };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 300);

            int code;
            var res = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out code, timeoutMs: 400);
            Assert(code == 200 && res.ok && res.status == CommandStatus.SucceededAwaitingModalChoice,
                "delayed skill window appearing within settle window must reach UPGRADE_READY");
            Assert(res.verification != null && res.verification.lifecyclePhase == "UPGRADE_READY", "lifecyclePhase=UPGRADE_READY");
            Assert(rt.PollCount >= 3, "must have waited across multiple polls until window actually opened");

            // Trying to level up again BEFORE selecting skill must reject 409 UPGRADE_ALREADY_PENDING!
            int dupCode;
            var dupRes = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out dupCode);
            Assert(dupCode == 409 && dupRes.errorCode == "UPGRADE_ALREADY_PENDING" && rt.Soul == 4,
                "must reject duplicate upgrade while SelectSkillList is still open");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_LevelUp_Difficulty2DoubleChoice()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // First test: if skill NOT actually added -> returns 500 UPGRADE_SKILL_ADD_NOT_VERIFIED and locks UPGRADE_UNKNOWN!
            var rtMiss = new FakeLevelUpPrimitives { Soul = 5, Difficulty = 2, OpenSelectSkillAfterPolls = 1, SkipSkillAddOnSelect = true };
            var execMiss = new WorldActionExecutor(disp, () => rtMiss.CaptureSnapshot(), null, levelUpPrimitives: rtMiss, settlePollMs: 10, settleMaxWaitMs: 300);
            int codeMissUp;
            var resMissUp = RunWorldCmd(execMiss, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out codeMissUp);
            Assert(codeMissUp == 200 && resMissUp.status == CommandStatus.SucceededAwaitingModalChoice, "setup miss test");
            int failSelCode;
            var failSel = RunWorldCmd(execMiss, "world_select_skill", new CommandPayload { optionIndex = 0 }, out failSelCode);
            Assert(failSelCode == 500 && failSel.status == CommandStatus.OutcomeUnknown && failSel.errorCode == "UPGRADE_SKILL_ADD_NOT_VERIFIED",
                "missing skill addition must return 500 UPGRADE_SKILL_ADD_NOT_VERIFIED");
            Assert(execMiss.PendingUpgradeCompletedChoices == 0 && execMiss.PendingUpgradePhase == "UPGRADE_UNKNOWN",
                "unverified choice must not advance count and must lock UPGRADE_UNKNOWN");

            // Second test: Difficulty 2 upgrading LV 1 -> LV 2 enqueues TWO attributed I_OtherSkillSelect choices (IL verified)!
            var rt = new FakeLevelUpPrimitives { Soul = 5, Difficulty = 2, OpenSelectSkillAfterPolls = 2 };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 300);

            int codeUp;
            var resUp = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out codeUp);
            Assert(codeUp == 200 && resUp.status == CommandStatus.SucceededAwaitingModalChoice && exec.PendingUpgradeExpectedChoices == 2,
                "Difficulty 2 LV 2 must expect 2 skill selections");

            // Complete choice 1/2 -> must chain into 2nd attributed SelectSkillList (UPGRADE_READY)!
            int sel1Code;
            var sel1 = RunWorldCmd(exec, "world_select_skill", new CommandPayload { optionIndex = 0 }, out sel1Code);
            Assert(sel1Code == 200 && sel1.ok && sel1.status == CommandStatus.SucceededAwaitingModalChoice,
                "choice 1/2 must chain into 2nd SelectSkillList, got " + sel1Code + "/" + sel1.status);
            Assert(sel1.verification.lifecyclePhase == "UPGRADE_READY" && exec.PendingUpgradeCompletedChoices == 1,
                "must stay armed awaiting choice 2/2");

            // Trying to level up between choice 1 and choice 2 MUST reject 409 UPGRADE_ALREADY_PENDING!
            int dupCode;
            var dup = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out dupCode);
            Assert(dupCode == 409 && dup.errorCode == "UPGRADE_ALREADY_PENDING" && rt.Soul == 4,
                "must block duplicate level-up between choice 1 and choice 2");

            // Complete choice 2/2 -> Stage C UPGRADE_COMPLETED!
            int sel2Code;
            var sel2 = RunWorldCmd(exec, "world_select_skill", new CommandPayload { optionIndex = 2 }, out sel2Code);
            Assert(sel2Code == 200 && sel2.ok && sel2.status == CommandStatus.Succeeded && sel2.verification.lifecyclePhase == "UPGRADE_COMPLETED",
                "choice 2/2 must finish UPGRADE_COMPLETED, got " + sel2Code + "/" + sel2.status);
            Assert(rt.Party[0].Skills.Count == 4 && exec.PendingUpgradePhase == null,
                "both bonus skills must be verified in SkillDatas and pending lock cleared");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // ---- Production-Driven Dumb-Primitive Equip Harness (ZERO swap/rollback inside Fake!) ----

    private sealed class FakeEquipContainerPrimitives : WorldActionExecutor.INativeEquipPrimitives
    {
        public class FakeItem
        {
            public string Key;
            public bool IsEquip;
            public bool Unchangeable;
            public bool ThrowOnUnchangeableGetter;
            public int BonusMaxHp;
            public int BonusAtk;
            public bool HasIpEquipListener;
        }

        public class FakePartyChar
        {
            public string KeyData = "Hein";
            public bool IsFemale;
            public string RoleKey = "Role_DPS";
            public int BaseMaxHp = 30;
            public int BaseAtk = 10;
            public int AsyncBonusAtk = 0; // mutated across frames by fake IP_EquipItem listener!
            public int Hp = 15;
            public List<FakeItem> Equip = new List<FakeItem> { null, null };
            public bool HasNativeEquipInven = true;
            public int ForceGetStatCalls;

            public int ComputeMaxHp()
            {
                int m = BaseMaxHp;
                if (Equip != null) for (int i = 0; i < Equip.Count; i++) if (Equip[i] != null) m += Equip[i].BonusMaxHp;
                return m;
            }
            public int ComputeAtk()
            {
                int a = BaseAtk + AsyncBonusAtk;
                if (Equip != null) for (int i = 0; i < Equip.Count; i++) if (Equip[i] != null) a += Equip[i].BonusAtk;
                return a;
            }
        }

        public bool InBattle;
        public bool UiManagerAvailable = true;
        public bool OnDropSlotThrows;

        // Exact post-write & compensation fault injection knobs:
        public bool ThrowEquipAddAfterWrite;
        public bool ThrowInventoryPutAfterWrite;   // simulates InventoryManager.AddNewItem writing InventoryItems[i] THEN ItemUpdateFromInven() throwing!
        public bool ThrowInventoryClearAfterWrite; // simulates InventoryManager.DelItem setting InventoryItems[i]=null THEN ItemUpdateFromInven() throwing!
        public bool ThrowOnRestoreEquipSlot;       // simulates compensation failure on equip slot restore
        public bool ThrowOnRestoreInventorySlot;   // simulates compensation failure on inventory source slot restore
        public int FailStatReadOnCallNumber;       // 1-based call count to simulate TryReadCharacterStats failure on Nth read
        private int statReadCallCount;

        // Controllable multi-frame async IP_EquipItem listener simulation:
        public bool SimulateUnobservableHandle;
        public int AsyncListenerCompleteOnFrame = 2; // Frame 1 yields; Frame 2 mutates AsyncBonusAtk & completes/faults
        public int AsyncListenerAtkDelta = 7;
        public bool AsyncListenerThrowsOnFrame2;
        public int CurrentAsyncFrame = 0;
        public bool AsyncListenerRunning;
        public bool AsyncListenerCompleted;
        public bool AsyncListenerFaulted;
        public int AsyncListenerTargetChar = -1;

        public List<FakeItem> Inventory = new List<FakeItem>();
        public List<FakePartyChar> Party = new List<FakePartyChar>();

        public int AddNewItemCalls;
        public int RestoreEquipCalls;
        public int RestoreInventoryCalls;

        public bool IsInBattle() { return InBattle; }
        public bool IsInventoryAvailable() { return Inventory != null; }
        public int GetInventoryCount() { return Inventory != null ? Inventory.Count : 0; }
        public object ReadInventorySlot(int itemIndex) { return (Inventory != null && itemIndex >= 0 && itemIndex < Inventory.Count) ? Inventory[itemIndex] : null; }
        public bool IsEquipItem(object item) { var f = item as FakeItem; return f != null && f.IsEquip; }
        public string GetItemKey(object item) { var f = item as FakeItem; return f != null ? f.Key : null; }

        public bool TryReadUnchangeable(object item, out bool unchangeable, out string error)
        {
            unchangeable = true; error = null;
            var f = item as FakeItem;
            if (f == null) { error = "null item"; return false; }
            if (f.ThrowOnUnchangeableGetter)
            {
                error = "InvalidOperationException: simulated UnChangeable getter failure";
                return false;
            }
            unchangeable = f.Unchangeable;
            return true;
        }

        public bool IsCharacterValid(int charIndex) { return Party != null && charIndex >= 0 && charIndex < Party.Count && Party[charIndex] != null; }
        public int GetPartyCount() { return Party != null ? Party.Count : 0; }
        public bool IsEquipListAvailable(int charIndex) { return IsCharacterValid(charIndex) && Party[charIndex].Equip != null; }
        public int GetEquipSlotCount(int charIndex) { return IsEquipListAvailable(charIndex) ? Party[charIndex].Equip.Count : 0; }
        public object ReadEquipSlot(int charIndex, int slotIndex)
        {
            if (!IsEquipListAvailable(charIndex)) return null;
            var eq = Party[charIndex].Equip;
            return (slotIndex >= 0 && slotIndex < eq.Count) ? eq[slotIndex] : null;
        }

        public bool TryReadCharacterStats(int charIndex, out int hp, out int maxHp, out int atk, out string error)
        {
            hp = 0; maxHp = 0; atk = 0; error = null;
            statReadCallCount++;
            if (FailStatReadOnCallNumber > 0 && statReadCallCount == FailStatReadOnCallNumber)
            {
                error = "Simulated transient stat read failure on call " + statReadCallCount;
                return false;
            }
            if (!IsCharacterValid(charIndex)) { error = "invalid char"; return false; }
            var ch = Party[charIndex];
            hp = ch.Hp; maxHp = ch.ComputeMaxHp(); atk = ch.ComputeAtk();
            return true;
        }

        public bool HasNativeEquipInven(int charIndex) { return IsCharacterValid(charIndex) && Party[charIndex].HasNativeEquipInven; }
        public bool IsUiManagerAvailable() { return UiManagerAvailable; }

        public int CountAsyncEquipListeners(int charIndex, object incomingEquip)
        {
            int c = 0;
            if (IsEquipListAvailable(charIndex))
            {
                var eq = Party[charIndex].Equip;
                for (int i = 0; i < eq.Count; i++) if (eq[i] != null && eq[i].HasIpEquipListener) c++;
            }
            var inc = incomingEquip as FakeItem;
            if (inc != null && inc.HasIpEquipListener) c++;
            return c;
        }

        // Exact IL polarity of CharEquipInven.OnDropSlot: TRUE = BLOCKED, FALSE = ALLOWED!
        public bool TryCheckNativeOnDropSlot(int charIndex, object incomingEquip, out bool blocked, out string error)
        {
            blocked = true; error = null;
            if (OnDropSlotThrows) { error = "InvalidOperationException: simulated OnDropSlot throw"; return false; }
            var ch = Party[charIndex];
            var item = incomingEquip as FakeItem;
            if ((item.Key == "FoxOrb" || item.Key == "FoxOrb_0") && !ch.IsFemale) { blocked = true; return true; }
            if (item.Key == "Guitar" && ch.RoleKey != "Role_Support") { blocked = true; return true; }
            for (int i = 0; i < ch.Equip.Count; i++)
            {
                if (ch.Equip[i] != null && ch.Equip[i].Key == item.Key) { blocked = true; return true; }
            }
            blocked = !item.IsEquip;
            return true;
        }

        // Dumb native primitive: mirrors CharEquipInven.AddNewItem ONLY (ZERO swap, ZERO rollback!).
        public void InvokeNativeEquipAddNewItem(int charIndex, int slotIndex, object equipItem)
        {
            AddNewItemCalls++;
            var ch = Party[charIndex];
            var equip = (FakeItem)equipItem;

            // 1. Launch async listeners (Frame 1 yields) if present.
            if (CountAsyncEquipListeners(charIndex, equip) > 0)
            {
                CurrentAsyncFrame = 1;
                AsyncListenerRunning = true;
                AsyncListenerCompleted = false;
                AsyncListenerFaulted = false;
                AsyncListenerTargetChar = charIndex;
            }

            // 2. Record pre-equip maxHP & ratio via game's real Misc.NumToPer.
            int beforeMaxHp = ch.ComputeMaxHp();
            float hpPer = Misc.NumToPer((float)beforeMaxHp, (float)ch.Hp);

            // 3. Write equip slot.
            ch.Equip[slotIndex] = equip;

            // 4. ForceGetStat + proportional HP rescale via game's real Misc.PerToNum.
            ch.ForceGetStatCalls++;
            int afterMaxHp = ch.ComputeMaxHp();
            if (afterMaxHp != beforeMaxHp)
            {
                float scaled = Misc.PerToNum((float)afterMaxHp, hpPer);
                int newHp = (int)Math.Round((double)scaled);
                if (scaled > 0f && scaled < 1f) newHp = 1;
                ch.Hp = newHp;
                if (ch.Hp >= afterMaxHp) ch.Hp = afterMaxHp;
            }

            if (ThrowEquipAddAfterWrite)
            {
                throw new InvalidOperationException("Simulated ItemUpdateFromInven NRE after writing ch.Equip[slot]!");
            }
        }

        // Dumb native primitive: mirrors InventoryManager.AddNewItem(itemIndex, item) -> writes list THEN refreshes UI!
        public void InvokeNativeInventoryPut(int itemIndex, object item)
        {
            Inventory[itemIndex] = (FakeItem)item; // ACTUAL WRITE HAPPENS FIRST!
            if (ThrowInventoryPutAfterWrite)
            {
                throw new NullReferenceException("Simulated ItemUpdateFromInven NRE AFTER InventoryItems[itemIndex] was written!");
            }
        }

        // Dumb native primitive: mirrors InventoryManager.DelItem(itemIndex) -> clears slot THEN refreshes UI!
        public void InvokeNativeInventoryClear(int itemIndex)
        {
            Inventory[itemIndex] = null; // ACTUAL CLEAR HAPPENS FIRST!
            if (ThrowInventoryClearAfterWrite)
            {
                throw new NullReferenceException("Simulated ItemUpdateFromInven NRE AFTER InventoryItems[itemIndex] was cleared!");
            }
        }

        // Dumb direct compensation primitives (ZERO logic — production WorldActionExecutor orchestrates & verifies!).
        public void RestoreEquipSlotDirect(int charIndex, int slotIndex, object originalItem)
        {
            RestoreEquipCalls++;
            if (ThrowOnRestoreEquipSlot) throw new InvalidOperationException("Simulated fault during RestoreEquipSlotDirect!");
            Party[charIndex].Equip[slotIndex] = (FakeItem)originalItem;
        }

        public void RestoreInventorySlotDirect(int itemIndex, object originalItem)
        {
            RestoreInventoryCalls++;
            if (ThrowOnRestoreInventorySlot) throw new InvalidOperationException("Simulated fault during RestoreInventorySlotDirect!");
            Inventory[itemIndex] = (FakeItem)originalItem;
        }

        public void RestoreCharacterHpAndRecomputeStats(int charIndex, int originalHp)
        {
            Party[charIndex].Hp = originalHp;
            Party[charIndex].ForceGetStatCalls++;
        }

        public void RefreshEquipAndInventoryUiBestEffort(int charIndex) { }

        // Frame-stepping coroutine scheduler for IP_EquipItem tests.
        public void StepAsyncFrame()
        {
            if (!AsyncListenerRunning || AsyncListenerCompleted || AsyncListenerFaulted) return;
            CurrentAsyncFrame++;
            if (CurrentAsyncFrame >= AsyncListenerCompleteOnFrame)
            {
                if (AsyncListenerThrowsOnFrame2)
                {
                    AsyncListenerFaulted = true;
                    AsyncListenerRunning = false;
                }
                else
                {
                    Party[AsyncListenerTargetChar].AsyncBonusAtk += AsyncListenerAtkDelta;
                    AsyncListenerCompleted = true;
                    AsyncListenerRunning = false;
                }
            }
        }

        public WorldActionExecutor.AsyncEffectObservation ObserveAsyncEquipListeners(int charIndex, object equippedItem)
        {
            if (SimulateUnobservableHandle)
            {
                return new WorldActionExecutor.AsyncEffectObservation
                {
                    status = WorldActionExecutor.AsyncEffectStatus.UnobservableHandle,
                    detail = "Native StartCoroutine handle discarded"
                };
            }
            if (AsyncListenerFaulted)
            {
                return new WorldActionExecutor.AsyncEffectObservation
                {
                    status = WorldActionExecutor.AsyncEffectStatus.Faulted,
                    detail = "Frame-2 listener threw exception"
                };
            }
            if (AsyncListenerCompleted)
            {
                return new WorldActionExecutor.AsyncEffectObservation
                {
                    status = WorldActionExecutor.AsyncEffectStatus.Completed,
                    detail = "Frame-2 listener completed"
                };
            }
            if (AsyncListenerRunning)
            {
                return new WorldActionExecutor.AsyncEffectObservation
                {
                    status = WorldActionExecutor.AsyncEffectStatus.Pending,
                    detail = "Frame " + CurrentAsyncFrame + " yielded"
                };
            }
            return new WorldActionExecutor.AsyncEffectObservation { status = WorldActionExecutor.AsyncEffectStatus.None };
        }

        public WorldSnapshotDto CaptureSnapshot()
        {
            string eq = Party.Count > 0 ? ((Party[0].Equip[0] != null ? Party[0].Equip[0].Key : "none") + "," + (Party[0].Equip[1] != null ? Party[0].Equip[1].Key : "none")) : "";
            return new WorldSnapshotDto { sceneMode = "overworld", stateHash = "eq:" + eq + ":hp" + (Party.Count > 0 ? Party[0].Hp : 0) + ":atk" + (Party.Count > 0 ? Party[0].ComputeAtk() : 0), sequence = 1 };
        }
    }

    // ---- Production-Driven Equip E003 Tests (11) ----

    private static void Test_E003_Equip_EmptySlotFastPath()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeEquipContainerPrimitives();
            var ring = new FakeEquipContainerPrimitives.FakeItem { Key = "Equip_HpRing", IsEquip = true, BonusMaxHp = 10, BonusAtk = 3 };
            rt.Inventory.Add(null); rt.Inventory.Add(ring);
            rt.Party.Add(new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 15 });

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;
            var res = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 1, charIndex = 0 }, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.Succeeded, "empty-slot fast path must succeed");
            Assert(res.verification != null && res.verification.lifecyclePhase == "EQUIP_EFFECT_CONFIRMED", "fast path must report EQUIP_EFFECT_CONFIRMED");
            Assert(ReferenceEquals(rt.Party[0].Equip[0], ring) && rt.Inventory[1] == null && rt.Party[0].Equip.Count == 2 && rt.Inventory.Count == 2, "slots & conservation");
            Assert(rt.Party[0].Hp == 20 && rt.Party[0].ComputeMaxHp() == 40 && rt.Party[0].ComputeAtk() == 13, "HP rescaled 15/30->20/40 and atk updated");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_Equip_ReplaceFastPath()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeEquipContainerPrimitives();
            var eqA = new FakeEquipContainerPrimitives.FakeItem { Key = "Equip_A", IsEquip = true, BonusMaxHp = 10 };
            var eqB = new FakeEquipContainerPrimitives.FakeItem { Key = "Equip_B", IsEquip = true, BonusMaxHp = 20 };
            var eqC = new FakeEquipContainerPrimitives.FakeItem { Key = "Equip_C", IsEquip = true, BonusMaxHp = 0, BonusAtk = 5 };
            rt.Inventory.Add(eqC);
            var ch = new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 60 };
            ch.Equip[0] = eqA; ch.Equip[1] = eqB;
            rt.Party.Add(ch);

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;
            var res = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 1 }, out code);
            Assert(code == 200 && res.ok && res.verification.lifecyclePhase == "EQUIP_EFFECT_CONFIRMED", "replace fast path confirmed");
            Assert(ReferenceEquals(ch.Equip[0], eqA) && ReferenceEquals(ch.Equip[1], eqC) && ReferenceEquals(rt.Inventory[0], eqB), "exact swap conservation");
            Assert(ch.ComputeMaxHp() == 40 && ch.Hp == 40, "HP clamped 60/60 -> 40/40");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_Equip_NonEquipOrInvalidIndex()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeEquipContainerPrimitives();
            var bread = new FakeEquipContainerPrimitives.FakeItem { Key = "Bread", IsEquip = false };
            rt.Inventory.Add(bread); rt.Inventory.Add(null);
            rt.Party.Add(new FakeEquipContainerPrimitives.FakePartyChar());
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0 }, out code).errorCode == "NOT_EQUIP_ITEM" && code == 400, "non-equip");
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 1, charIndex = 0 }, out code).errorCode == "EMPTY_INVENTORY_SLOT" && code == 400, "empty");
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 9, charIndex = 0 }, out code).errorCode == "INVALID_ITEM_INDEX" && code == 400, "oob");
            Assert(rt.AddNewItemCalls == 0 && ReferenceEquals(rt.Inventory[0], bread), "zero side effects");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_EquipmentPreviewWithoutUi()
    {
        Func<bool> unread = () => { throw new InvalidOperationException("Unneeded character data"); };
        Assert(WorldActionExecutor.CanPreviewEquipmentRules("ordinary_weapon", 0, unread, unread),
            "Ordinary eligible gear has a candidate even without a bound field equipment widget or role data.");
        Assert(!WorldActionExecutor.CanPreviewEquipmentRules("ordinary_weapon", 1, unread, unread),
            "An already equipped copy blocks all slots for the item on this member.");
        Assert(!WorldActionExecutor.CanPreviewEquipmentRules(GameDataEditor.GDEItemKeys.Item_Equip_FoxOrb, 0, () => false, unread)
            && WorldActionExecutor.CanPreviewEquipmentRules(GameDataEditor.GDEItemKeys.Item_Equip_FoxOrb_0, 0, () => true, unread),
            "Fox Orb variants follow the native gender rule.");
        Assert(!WorldActionExecutor.CanPreviewEquipmentRules(GameDataEditor.GDEItemKeys.Item_Equip_Guitar, 0, unread, () => false)
            && WorldActionExecutor.CanPreviewEquipmentRules(GameDataEditor.GDEItemKeys.Item_Equip_Guitar, 0, unread, () => true),
            "Guitar follows the native support-role rule.");
    }

    private static void Test_E003_Equip_Restrictions()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeEquipContainerPrimitives();
            rt.Inventory.Add(new FakeEquipContainerPrimitives.FakeItem { Key = "FoxOrb", IsEquip = true });
            rt.Inventory.Add(new FakeEquipContainerPrimitives.FakeItem { Key = "Guitar", IsEquip = true });
            rt.Inventory.Add(new FakeEquipContainerPrimitives.FakeItem { Key = "SwordA", IsEquip = true });
            rt.Inventory.Add(new FakeEquipContainerPrimitives.FakeItem { Key = "RingX", IsEquip = true, HasIpEquipListener = true });
            var hein = new FakeEquipContainerPrimitives.FakePartyChar { IsFemale = false, RoleKey = "Role_DPS" };
            hein.Equip[0] = new FakeEquipContainerPrimitives.FakeItem { Key = "SwordA", IsEquip = true, Unchangeable = true };
            rt.Party.Add(hein);

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 1 }, out code).errorCode == "EQUIP_RESTRICTED" && code == 409, "FoxOrb");
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 1, charIndex = 0, equipSlot = 1 }, out code).errorCode == "EQUIP_RESTRICTED" && code == 409, "Guitar");
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 2, charIndex = 0, equipSlot = 1 }, out code).errorCode == "EQUIP_RESTRICTED" && code == 409, "Dup");
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 3, charIndex = 0, equipSlot = 0 }, out code).errorCode == "EQUIP_SLOT_UNCHANGEABLE" && code == 409, "Cursed");
            rt.OnDropSlotThrows = true;
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 3, charIndex = 0, equipSlot = 1 }, out code).errorCode == "EQUIP_CHECK_FAILED" && code == 409, "OnDropSlot throw");
            rt.OnDropSlotThrows = false;
            rt.UiManagerAvailable = false;
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 3, charIndex = 0, equipSlot = 1 }, out code).errorCode == "UI_MANAGER_UNAVAILABLE" && code == 409, "No UIManager");
            rt.UiManagerAvailable = true;
            hein.HasNativeEquipInven = false;
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 3, charIndex = 0, equipSlot = 1 }, out code).errorCode == "EQUIP_INVEN_UNAVAILABLE" && code == 409, "No CharEquipInven");
            hein.HasNativeEquipInven = true;
            rt.InBattle = true;
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 3, charIndex = 0, equipSlot = 1 }, out code).errorCode == "CANNOT_EQUIP_IN_BATTLE" && code == 409, "InBattle");
            Assert(rt.AddNewItemCalls == 0, "zero AddNewItem calls across all restrictions");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_Equip_OutOfBoundsSlot()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeEquipContainerPrimitives();
            var eq = new FakeEquipContainerPrimitives.FakeItem { Key = "Ring_1", IsEquip = true };
            rt.Inventory.Add(eq);
            var ch = new FakeEquipContainerPrimitives.FakePartyChar();
            rt.Party.Add(ch);
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 2 }, out code).errorCode == "INVALID_EQUIP_SLOT" && code == 400, "slot=2");
            Assert(RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = -1 }, out code).errorCode == "INVALID_EQUIP_SLOT" && code == 400, "slot=-1");
            Assert(ch.Equip.Count == 2 && ReferenceEquals(rt.Inventory[0], eq) && rt.AddNewItemCalls == 0, "never expands slots");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // §6 Lock State Fail-Closed: source getter throws & target getter throws -> 409 EQUIP_LOCK_STATE_UNKNOWN, 0 AddNewItem calls!
    private static void Test_E003_Equip_LockStateFailClosed()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeEquipContainerPrimitives();
            var brokenSrc = new FakeEquipContainerPrimitives.FakeItem { Key = "Src_Broken", IsEquip = true, ThrowOnUnchangeableGetter = true };
            var okSrc = new FakeEquipContainerPrimitives.FakeItem { Key = "Src_Ok", IsEquip = true };
            var brokenDst = new FakeEquipContainerPrimitives.FakeItem { Key = "Dst_Broken", IsEquip = true, ThrowOnUnchangeableGetter = true };
            rt.Inventory.Add(brokenSrc); // 0
            rt.Inventory.Add(okSrc);     // 1
            var ch = new FakeEquipContainerPrimitives.FakePartyChar();
            ch.Equip[0] = brokenDst;
            rt.Party.Add(ch);

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;

            // 1. Source UnChangeable getter throws -> 409 EQUIP_LOCK_STATE_UNKNOWN, zero mutations!
            var rSrc = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 1 }, out code);
            Assert(code == 409 && !rSrc.ok && rSrc.errorCode == "EQUIP_LOCK_STATE_UNKNOWN",
                "source lock getter throw must reject 409 EQUIP_LOCK_STATE_UNKNOWN, got " + code + "/" + rSrc.errorCode);
            Assert(rt.AddNewItemCalls == 0 && ReferenceEquals(rt.Inventory[0], brokenSrc) && ch.Equip[1] == null, "zero side effects on source lock throw");

            // 2. Target UnChangeable getter throws -> 409 EQUIP_LOCK_STATE_UNKNOWN, zero mutations!
            var rDst = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 1, charIndex = 0, equipSlot = 0 }, out code);
            Assert(code == 409 && !rDst.ok && rDst.errorCode == "EQUIP_LOCK_STATE_UNKNOWN",
                "target lock getter throw must reject 409 EQUIP_LOCK_STATE_UNKNOWN, got " + code + "/" + rDst.errorCode);
            Assert(rt.AddNewItemCalls == 0 && ReferenceEquals(rt.Inventory[1], okSrc) && ReferenceEquals(ch.Equip[0], brokenDst), "zero side effects on target lock throw");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // §3.3 P0 Post-write fault (REPLACE): Inventory[itemIndex] = oldEq IS WRITTEN, THEN UI refresh throws!
    // Production WorldActionExecutor MUST restore BOTH ch.Equip[slot] = oldEq AND Inventory[itemIndex] = newEq + Hp!
    // (MUTATION TEST TARGET: removing production RestoreInventorySlotDirect causes this test to FAIL immediately!)
    private static void Test_E003_Equip_PostWriteFault_Replace()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeEquipContainerPrimitives { ThrowInventoryPutAfterWrite = true };
            var oldEq = new FakeEquipContainerPrimitives.FakeItem { Key = "Old_Armor", IsEquip = true, BonusMaxHp = 10 };
            var newEq = new FakeEquipContainerPrimitives.FakeItem { Key = "New_Armor", IsEquip = true, BonusMaxHp = 30 };
            rt.Inventory.Add(newEq);
            var ch = new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 20 };
            ch.Equip[0] = oldEq; // maxHp = 40, Hp = 20
            rt.Party.Add(ch);

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;
            var res = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out code);

            Assert(!res.ok && res.status == CommandStatus.Failed && res.errorCode == "EQUIP_ROLLED_BACK_AFTER_FAULT" && !res.retryable,
                "post-write fault with verified dual-slot rollback must return FAILED/EQUIP_ROLLED_BACK_AFTER_FAULT, got " + code + "/" + res.status + "/" + res.errorCode);
            Assert(res.verification != null && res.verification.compensationAttempted && res.verification.compensationVerified && res.verification.lifecyclePhase == "EQUIP_COMPENSATED",
                "must record compensationAttempted=true & compensationVerified=true");
            Assert(rt.RestoreEquipCalls == 1 && rt.RestoreInventoryCalls == 1, "production must have invoked BOTH restore primitives!");
            Assert(ReferenceEquals(ch.Equip[0], oldEq), "equip slot must be restored to oldEq");
            Assert(ReferenceEquals(rt.Inventory[0], newEq), "inventory source slot MUST be restored to newEq (no loss of newEq, no duplicate oldEq!)");
            Assert(ch.Hp == 20 && ch.ComputeMaxHp() == 40, "HP and maxHP must be restored cleanly");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // §3.3 P0 Post-write fault (EMPTY SLOT): Inventory[itemIndex] = null IS WRITTEN, THEN UI refresh throws!
    private static void Test_E003_Equip_PostWriteFault_EmptySlot()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeEquipContainerPrimitives { ThrowInventoryClearAfterWrite = true };
            var newEq = new FakeEquipContainerPrimitives.FakeItem { Key = "New_Ring", IsEquip = true, BonusMaxHp = 10 };
            rt.Inventory.Add(newEq);
            var ch = new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 15 };
            rt.Party.Add(ch);

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;
            var res = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out code);

            Assert(!res.ok && res.status == CommandStatus.Failed && res.errorCode == "EQUIP_ROLLED_BACK_AFTER_FAULT" && !res.retryable,
                "empty-slot post-write fault with verified rollback must return FAILED/EQUIP_ROLLED_BACK_AFTER_FAULT, got " + code + "/" + res.status + "/" + res.errorCode);
            Assert(res.verification != null && res.verification.compensationAttempted && res.verification.compensationVerified,
                "compensationVerified must be true");
            Assert(rt.RestoreEquipCalls == 1 && rt.RestoreInventoryCalls == 1, "production must restore BOTH empty equip slot and inventory slot");
            Assert(ch.Equip[0] == null && ReferenceEquals(rt.Inventory[0], newEq) && ch.Hp == 15 && ch.ComputeMaxHp() == 30,
                "empty equip slot restored to null, newEq restored to inventory[0], HP restored");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // §3.3 P0 Compensation fault (REPLACE & EMPTY SLOT): compensation itself throws -> OUTCOME_UNKNOWN, retryable=false, blocks subsequent writes!
    private static void Test_E003_Equip_CompensationFaults()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Case A: Replace path -> inventory write throws, then RestoreInventorySlotDirect ALSO throws!
            var rtReplace = new FakeEquipContainerPrimitives { ThrowInventoryPutAfterWrite = true, ThrowOnRestoreInventorySlot = true };
            var oldEq = new FakeEquipContainerPrimitives.FakeItem { Key = "Old", IsEquip = true };
            var newEq = new FakeEquipContainerPrimitives.FakeItem { Key = "New", IsEquip = true };
            rtReplace.Inventory.Add(newEq);
            var chA = new FakeEquipContainerPrimitives.FakePartyChar();
            chA.Equip[0] = oldEq;
            rtReplace.Party.Add(chA);

            var execA = new WorldActionExecutor(disp, () => rtReplace.CaptureSnapshot(), null, equipPrimitives: rtReplace);
            int codeA;
            var resA = RunWorldCmd(execA, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeA);
            Assert(codeA == 500 && !resA.ok && resA.status == CommandStatus.OutcomeUnknown && resA.errorCode == "EQUIP_COMPENSATION_FAILED" && !resA.retryable,
                "replace compensation fault must return 500 OUTCOME_UNKNOWN/EQUIP_COMPENSATION_FAILED, got " + codeA + "/" + resA.status + "/" + resA.errorCode);
            Assert(resA.verification != null && resA.verification.compensationAttempted && !resA.verification.compensationVerified && !string.IsNullOrEmpty(resA.verification.compensationError),
                "must preserve compensation failure diagnostics");
            Assert(execA.IsEquipReconciliationRequired, "must latch equip reconciliation requirement");

            // Subsequent write MUST be blocked with 409 EQUIP_RECONCILIATION_REQUIRED!
            int blockCodeA;
            var blockResA = RunWorldCmd(execA, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out blockCodeA);
            Assert(blockCodeA == 409 && blockResA.errorCode == "EQUIP_RECONCILIATION_REQUIRED",
                "unverified compensation must block subsequent equip writes");

            // Case B: Empty-slot path -> inventory clear throws, then RestoreInventorySlotDirect ALSO throws!
            var rtEmpty = new FakeEquipContainerPrimitives { ThrowInventoryClearAfterWrite = true, ThrowOnRestoreInventorySlot = true };
            rtEmpty.Inventory.Add(new FakeEquipContainerPrimitives.FakeItem { Key = "Ring_Lost", IsEquip = true });
            rtEmpty.Party.Add(new FakeEquipContainerPrimitives.FakePartyChar());

            var execB = new WorldActionExecutor(disp, () => rtEmpty.CaptureSnapshot(), null, equipPrimitives: rtEmpty);
            int codeB;
            var resB = RunWorldCmd(execB, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeB);
            Assert(codeB == 500 && !resB.ok && resB.status == CommandStatus.OutcomeUnknown && resB.errorCode == "EQUIP_COMPENSATION_FAILED" && !resB.retryable,
                "empty-slot compensation fault must return 500 OUTCOME_UNKNOWN/EQUIP_COMPENSATION_FAILED");
            Assert(execB.IsEquipReconciliationRequired, "empty-slot compensation fault must latch reconciliation block");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // §5.3 Async IP_EquipItem listener across frames: Frame 1 yield -> Frame 2 stat change + complete / fault / unobservable handle!
    private static void Test_E003_Equip_AsyncListenerLifecycle()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // 1. Cross-frame normal completion: Frame 1 yields, Frame 2 mutates atk (+7) and completes -> EQUIP_EFFECT_CONFIRMED!
            var rtOk = new FakeEquipContainerPrimitives { AsyncListenerCompleteOnFrame = 2, AsyncListenerAtkDelta = 7 };
            var asyncSword = new FakeEquipContainerPrimitives.FakeItem { Key = "Ilya_Sword_0", IsEquip = true, HasIpEquipListener = true };
            rtOk.Inventory.Add(asyncSword);
            rtOk.Party.Add(new FakeEquipContainerPrimitives.FakePartyChar { BaseAtk = 10 });

            var execOk = new WorldActionExecutor(disp, () => rtOk.CaptureSnapshot(), null, equipPrimitives: rtOk, settlePollMs: 15, settleMaxWaitMs: 300);
            var stepper = new Thread(() => { Thread.Sleep(35); disp.Invoke(() => { rtOk.StepAsyncFrame(); return true; }, 500, CancellationToken.None); });
            stepper.Start();
            int codeOk;
            var resOk = RunWorldCmd(execOk, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeOk, timeoutMs: 500);
            stepper.Join(1000);
            Assert(codeOk == 200 && resOk.ok && resOk.verification.lifecyclePhase == "EQUIP_EFFECT_CONFIRMED",
                "cross-frame completing listener must confirm EQUIP_EFFECT_CONFIRMED, got " + codeOk + "/" + resOk.errorCode);
            Assert(rtOk.Party[0].ComputeAtk() == 17, "Frame-2 async stat change (+7 atk -> 17) must be observed");

            // 2. Cross-frame fault: Frame 1 yields, Frame 2 throws -> 500 OUTCOME_UNKNOWN / EQUIP_OUTCOME_UNKNOWN!
            var rtFault = new FakeEquipContainerPrimitives { AsyncListenerCompleteOnFrame = 2, AsyncListenerThrowsOnFrame2 = true };
            rtFault.Inventory.Add(new FakeEquipContainerPrimitives.FakeItem { Key = "Ilya_Sword_0", IsEquip = true, HasIpEquipListener = true });
            rtFault.Party.Add(new FakeEquipContainerPrimitives.FakePartyChar());
            var execFault = new WorldActionExecutor(disp, () => rtFault.CaptureSnapshot(), null, equipPrimitives: rtFault, settlePollMs: 15, settleMaxWaitMs: 300);
            var stepper2 = new Thread(() => { Thread.Sleep(35); disp.Invoke(() => { rtFault.StepAsyncFrame(); return true; }, 500, CancellationToken.None); });
            stepper2.Start();
            int codeFault;
            var resFault = RunWorldCmd(execFault, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeFault, timeoutMs: 500);
            stepper2.Join(1000);
            Assert(codeFault == 500 && !resFault.ok && resFault.status == CommandStatus.OutcomeUnknown && resFault.errorCode == "EQUIP_OUTCOME_UNKNOWN",
                "frame-2 listener exception must return 500 EQUIP_OUTCOME_UNKNOWN, got " + codeFault + "/" + resFault.errorCode);
            Assert(execFault.IsEquipReconciliationRequired, "async fault must block subsequent equip writes");

            // 3. Unobservable native coroutine handle (real Unity behavior!) -> NEVER fakes EQUIP_EFFECT_CONFIRMED; returns EQUIP_EFFECT_PENDING!
            var rtUnobs = new FakeEquipContainerPrimitives { SimulateUnobservableHandle = true };
            rtUnobs.Inventory.Add(new FakeEquipContainerPrimitives.FakeItem { Key = "StickofFaith", IsEquip = true, HasIpEquipListener = true });
            rtUnobs.Party.Add(new FakeEquipContainerPrimitives.FakePartyChar());
            var execUnobs = new WorldActionExecutor(disp, () => rtUnobs.CaptureSnapshot(), null, equipPrimitives: rtUnobs, settlePollMs: 15, settleMaxWaitMs: 300);
            int codeUnobs;
            var resUnobs = RunWorldCmd(execUnobs, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeUnobs, timeoutMs: 500);
            Assert(codeUnobs == 500 && !resUnobs.ok && resUnobs.status == CommandStatus.OutcomeUnknown && resUnobs.errorCode == "EQUIP_EFFECT_PENDING",
                "unobservable handle must report EQUIP_EFFECT_PENDING and NEVER 200 SUCCEEDED, got " + codeUnobs + "/" + resUnobs.errorCode);
            Assert(resUnobs.verification != null && resUnobs.verification.lifecyclePhase == "EQUIP_EFFECT_PENDING", "lifecyclePhase=EQUIP_EFFECT_PENDING");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // §5.3 Delayed callback continues mutating stats AFTER compensation executed!
    private static void Test_E003_Equip_DelayedMutationAfterCompensation()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Async item starts coroutine on Frame 1, THEN inventory write fails -> production restores slots,
            // sees async listener is STILL Pending (cannot certify clean rollback!) -> returns EQUIP_OUTCOME_UNKNOWN,
            // AND when Frame 2 runs the delayed listener mutating atk +7, CheckPostCompensationEquipDrift detects the drift!
            var rt = new FakeEquipContainerPrimitives
            {
                ThrowInventoryPutAfterWrite = true,
                AsyncListenerCompleteOnFrame = 2,
                AsyncListenerAtkDelta = 7
            };
            var oldEq = new FakeEquipContainerPrimitives.FakeItem { Key = "Old_Sword", IsEquip = true };
            var asyncEq = new FakeEquipContainerPrimitives.FakeItem { Key = "Ilya_Sword_0", IsEquip = true, HasIpEquipListener = true };
            rt.Inventory.Add(asyncEq);
            var ch = new FakeEquipContainerPrimitives.FakePartyChar { BaseAtk = 10 };
            ch.Equip[0] = oldEq;
            rt.Party.Add(ch);

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int code;
            var res = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out code);

            Assert(code == 500 && !res.ok && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "EQUIP_OUTCOME_UNKNOWN",
                "compensation while async listener is pending must return 500 EQUIP_OUTCOME_UNKNOWN, got " + code + "/" + res.errorCode);
            Assert(res.verification != null && res.verification.compensationAttempted && !res.verification.compensationVerified,
                "cannot claim compensationVerified=true while launched coroutine is still pending");
            Assert(ReferenceEquals(ch.Equip[0], oldEq) && ReferenceEquals(rt.Inventory[0], asyncEq), "slots restored");

            // Now Frame 2 ticks and the delayed listener mutates atk (10 -> 17) AFTER compensation!
            rt.StepAsyncFrame();
            Assert(ch.ComputeAtk() == 17, "delayed listener mutated atk after compensation");
            bool driftDetected = exec.CheckPostCompensationEquipDrift();
            Assert(driftDetected && exec.IsEquipReconciliationRequired && exec.EquipReconciliationReason.IndexOf("POST_COMPENSATION_ASYNC_DRIFT", StringComparison.Ordinal) >= 0,
                "production must detect post-compensation async stat drift!");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // ==================== Task NEON-E004 Unified Evidence Contract & Counterexample Tests ====================

    private sealed class FakeStorePrimitives : WorldActionExecutor.INativeStorePrimitives
    {
        public sealed class FakeStoreItem
        {
            public string Key;
            public string DlcTicketKind;
            public int UnitPrice;
            public int StackCount = 1;
            public bool SoldOut = false;
        }

        public bool StoreBuyActive = true;
        public int Gold = 500;
        public List<FakeStoreItem> SellItems = new List<FakeStoreItem>();
        public List<FakeStoreItem> Inventory = new List<FakeStoreItem>();
        public int DeskItemCount = 0;
        public int NativeBuyCalls = 0;
        public bool SwimDlcTicketAcquired;
        public bool CasinoDlcTicketAcquired;

        // Fault injection flags:
        public bool KeepShelfStock;
        public string DeliveredKey;
        public int DeliveredQuantity = 1;
        public bool ReturnWithoutDelivery;
        public bool DeductGoldWithoutDelivery;
        public int? OverrideGoldDeduction; // Fault injection: overcharge or undercharge while delivering item!
        public bool FlipSwimDlcTicketOnBuy;
        public bool ForceHashErrSnapshot;
        public bool InjectUnrelatedHashDriftAfterBuy;
        private int snapshotCounter = 0;

        public bool IsStoreBuyActive() { return StoreBuyActive; }
        public int GetActiveStoreItemCount() { return SellItems.Count; }

        public bool TryReadStoreItem(int optionIndex, out WorldActionExecutor.StoreItemSnapshot item, out string error)
        {
            item = null; error = null;
            if (!StoreBuyActive || optionIndex < 0 || optionIndex >= SellItems.Count)
            {
                error = "out of range";
                return false;
            }
            FakeStoreItem f = SellItems[optionIndex];
            int st = f.StackCount > 0 ? f.StackCount : 1;
            item = new WorldActionExecutor.StoreItemSnapshot
            {
                optionIndex = optionIndex,
                itemKey = f.Key,
                dlcTicketKind = f.DlcTicketKind,
                unitPrice = f.UnitPrice,
                stackCount = st,
                soldOut = f.SoldOut,
                nativeItemRef = f
            };
            return true;
        }

        public bool TryReadGold(out int gold, out string error)
        {
            gold = Gold; error = null; return true;
        }

        public bool TryReadDeliverySnapshot(WorldActionExecutor.StoreItemSnapshot target, out WorldActionExecutor.StoreDeliverySnapshot snap, out string error)
        {
            error = null;
            int keyStack = 0;
            for (int i = 0; i < Inventory.Count; i++)
            {
                var it = Inventory[i];
                if (it == null) continue;
                if (target != null && string.Equals(it.Key, target.itemKey, StringComparison.Ordinal))
                {
                    keyStack += it.StackCount;
                }
            }
            FakeStoreItem btn = target != null ? target.nativeItemRef as FakeStoreItem : null;
            bool stillActive = btn != null && SellItems.Contains(btn);
            snap = new WorldActionExecutor.StoreDeliverySnapshot
            {
                gold = Gold,
                targetStock = stillActive ? btn.StackCount : 0,
                matchingKeyTotalStack = keyStack,
                targetSoldOut = btn != null && btn.SoldOut,
                targetStillActiveInSellList = stillActive,
                deskItemCount = DeskItemCount,
                swimDlcTicketAcquired = SwimDlcTicketAcquired,
                casinoDlcTicketAcquired = CasinoDlcTicketAcquired
            };
            return true;
        }

        public void InvokeNativeStoreBuyRaw(WorldActionExecutor.StoreItemSnapshot target)
        {
            NativeBuyCalls++;
            FakeStoreItem btn = (FakeStoreItem)target.nativeItemRef;
            if (FlipSwimDlcTicketOnBuy)
            {
                SwimDlcTicketAcquired = true;
            }
            if (ReturnWithoutDelivery)
            {
                // Native BuyButtonClick returns normally without deducting gold or delivering item.
                return;
            }
            Gold -= OverrideGoldDeduction ?? btn.UnitPrice;
            if (!KeepShelfStock && --btn.StackCount == 0) SellItems.Remove(btn);
            if (DeductGoldWithoutDelivery) return;
            if (btn.DlcTicketKind == "swim")
            {
                SwimDlcTicketAcquired = true;
            }
            else if (btn.DlcTicketKind == "casino")
            {
                CasinoDlcTicketAcquired = true;
            }
            else
            {
                Inventory.Add(new FakeStoreItem { Key = DeliveredKey ?? btn.Key, StackCount = DeliveredQuantity });
            }
            DeskItemCount = 0;
        }

        public WorldSnapshotDto CaptureSnapshot()
        {
            snapshotCounter++;
            string hash;
            if (ForceHashErrSnapshot)
            {
                hash = "hash_err";
            }
            else if (InjectUnrelatedHashDriftAfterBuy && NativeBuyCalls > 0)
            {
                // Simulate unrelated snapshot mutation (e.g. ambient timer/UI flicker) changing stateHash!
                hash = "store_unrelated_drift_" + snapshotCounter;
            }
            else
            {
                hash = "store:g" + Gold + ":inv" + Inventory.Count;
            }
            return new WorldSnapshotDto
            {
                sceneMode = "store",
                stateHash = hash,
                sequence = snapshotCounter
            };
        }
    }

    private static void CheckBreadPurchase(int stock, int gold, int charge, int quantity, string key,
        bool keepStock, int desk, int expectedStatus)
    {
        var st = new FakeStorePrimitives { Gold = gold, OverrideGoldDeduction = charge,
            DeliveredQuantity = quantity, DeliveredKey = key, DeductGoldWithoutDelivery = quantity == 0,
            KeepShelfStock = keepStock, DeskItemCount = desk };
        var bread = new FakeStorePrimitives.FakeStoreItem { Key = "Bread", StackCount = stock, UnitPrice = 160 };
        st.SellItems.Add(bread);
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var exec = new WorldActionExecutor(disp, st.CaptureSnapshot, null, storePrimitives: st, settlePollMs: 15, settleMaxWaitMs: 120);
            int code;
            var r = RunWorldCmd(exec, "store_buy_item", new CommandPayload { optionIndex = 0 }, out code);
            Assert(code == expectedStatus, "unexpected store result " + code + "/" + r.errorCode);
            if (code == 200)
                Assert(r.ok && r.verification.evidenceType == "STORE_BUY_DELIVERY" && st.Gold == gold - 160 &&
                    st.Inventory.Count == 1 && st.Inventory[0].Key == "Bread" && st.Inventory[0].StackCount == 1 &&
                    bread.StackCount == stock - 1 && st.SellItems.Contains(bread) == (stock > 1), "incorrect confirmed purchase");
            else if (code == 500)
                Assert(!r.ok && r.status == CommandStatus.OutcomeUnknown && r.errorCode == "STORE_BUY_DELIVERY_UNVERIFIED", "partial purchase confirmed");
            else
                Assert(st.NativeBuyCalls == 0 && r.errorCode == "STORE_DESK_NOT_EMPTY", "unexpected native checkout");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004_StoreBuy_ValidPurchase()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var st = new FakeStorePrimitives { Gold = 500 };
            var potion = new FakeStorePrimitives.FakeStoreItem { Key = "Item_Potion", UnitPrice = 120, StackCount = 1 };
            st.SellItems.Add(potion);

            var exec = new WorldActionExecutor(disp, () => st.CaptureSnapshot(), null, storePrimitives: st, settlePollMs: 15, settleMaxWaitMs: 120);
            int code;
            var res = RunWorldCmd(exec, "store_buy_item", new CommandPayload { optionIndex = 0 }, out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.Succeeded && res.executionStage == ExecutionStage.Completed,
                "valid store buy must succeed with delivery evidence, got " + code + "/" + res.status + "/" + res.errorCode);
            Assert(res.verification != null && res.verification.effectObserved
                && res.verification.evidenceType == "STORE_BUY_DELIVERY"
                && res.verification.lifecyclePhase == "STORE_BUY_CONFIRMED",
                "must carry explicit STORE_BUY_DELIVERY evidence");
            Assert(st.Gold == 380 && !st.SellItems.Contains(potion) && st.Inventory.Count == 1 &&
                st.Inventory[0].Key == potion.Key && st.Inventory[0].StackCount == 1, "gold deducted & item delivered");
            string receipt = StateSerializer.SerializeObject(res, indented: false);
            Assert(!receipt.Contains(potion.Key) && !receipt.Contains("stack=0->1") &&
                receipt.Contains("store_buy=0_cost=120_quantity=1"), "purchase receipt preserves the public shelf and cost without revealing identity");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004_StoreBuy_NoDeliveryAndHashDrift()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Subcase A: Native purchase returns normally without delivering item (no hash drift).
            var stA = new FakeStorePrimitives { Gold = 500, ReturnWithoutDelivery = true };
            stA.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_Scroll", UnitPrice = 100 });
            var execA = new WorldActionExecutor(disp, () => stA.CaptureSnapshot(), null, storePrimitives: stA, settlePollMs: 15, settleMaxWaitMs: 100);
            int codeA;
            var resA = RunWorldCmd(execA, "store_buy_item", new CommandPayload { optionIndex = 0 }, out codeA);
            Assert(codeA == 500 && !resA.ok && resA.status == CommandStatus.OutcomeUnknown && resA.errorCode == "STORE_BUY_NOT_DELIVERED",
                "silent non-delivery must NOT report SUCCEEDED, got " + codeA + "/" + resA.status + "/" + resA.errorCode);
            Assert(resA.executionStage == ExecutionStage.SideEffectPossible && resA.verification != null && !resA.verification.effectObserved,
                "non-delivery must not mark Completed or effectObserved=true");
            string failedReceipt = StateSerializer.SerializeObject(resA, indented: false);
            Assert(!failedReceipt.Contains("Item_Scroll") && !failedReceipt.Contains("keyStack=") &&
                failedReceipt.Contains("itemDelivered=False"), "failed delivery evidence does not expose the hidden item identity");

            // Subcase B: Native purchase returns normally without delivery + UNRELATED snapshot stateHash change!
            var stB = new FakeStorePrimitives { Gold = 500, ReturnWithoutDelivery = true, InjectUnrelatedHashDriftAfterBuy = true };
            stB.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_Scroll", UnitPrice = 100 });
            var execB = new WorldActionExecutor(disp, () => stB.CaptureSnapshot(), null, storePrimitives: stB, settlePollMs: 15, settleMaxWaitMs: 100);
            int codeB;
            var resB = RunWorldCmd(execB, "store_buy_item", new CommandPayload { optionIndex = 0 }, out codeB);
            Assert(codeB == 500 && !resB.ok && resB.status == CommandStatus.OutcomeUnknown && resB.errorCode == "STORE_BUY_NOT_DELIVERED",
                "unrelated snapshot hash drift must NEVER mask non-delivery, got " + codeB + "/" + resB.status + "/" + resB.errorCode);
            Assert(resB.verification != null && resB.verification.beforeStateHash != resB.verification.afterStateHash,
                "confirm unrelated hash drift actually occurred during settle");

            // Subcase C: Gold deducted & soldOut flipped without delivering item -> STORE_BUY_DELIVERY_UNVERIFIED.
            var stC = new FakeStorePrimitives { Gold = 500, DeductGoldWithoutDelivery = true };
            stC.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_Relic", UnitPrice = 200 });
            var execC = new WorldActionExecutor(disp, () => stC.CaptureSnapshot(), null, storePrimitives: stC, settlePollMs: 15, settleMaxWaitMs: 100);
            int codeC;
            var resC = RunWorldCmd(execC, "store_buy_item", new CommandPayload { optionIndex = 0 }, out codeC);
            Assert(codeC == 500 && !resC.ok && resC.status == CommandStatus.OutcomeUnknown && resC.errorCode == "STORE_BUY_DELIVERY_UNVERIFIED",
                "gold deducted without delivery must report STORE_BUY_DELIVERY_UNVERIFIED, got " + codeC + "/" + resC.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004_StoreBuy_ConsecutiveHashErr()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var st = new FakeStorePrimitives { Gold = 500, ForceHashErrSnapshot = true };
            st.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_A", UnitPrice = 100 });
            var exec = new WorldActionExecutor(disp, () => st.CaptureSnapshot(), null, storePrimitives: st, settlePollMs: 15, settleMaxWaitMs: 100);

            // Consecutive hash_err: both expectedStateHash and current snapshot stateHash are "hash_err"!
            int code1;
            var res1 = RunWorldCmd(exec, "store_buy_item", new CommandPayload { optionIndex = 0 }, out code1, expectedStateHash: "hash_err");
            Assert(code1 == 409 && !res1.ok && res1.status == CommandStatus.Rejected && res1.errorCode == "STATE_HASH_INVALID",
                "consecutive hash_err must fail-closed with 409 STATE_HASH_INVALID, got " + code1 + "/" + res1.errorCode);
            Assert(st.NativeBuyCalls == 0 && st.Gold == 500, "MUST reject BEFORE invoking native buy method!");

            // Even when expectedStateHash is omitted, current snapshot stateHash == "hash_err" must still reject!
            int code2;
            var res2 = RunWorldCmd(exec, "store_buy_item", new CommandPayload { optionIndex = 0 }, out code2, expectedStateHash: null);
            Assert(code2 == 409 && !res2.ok && res2.status == CommandStatus.Rejected && res2.errorCode == "STATE_HASH_INVALID",
                "current hash_err without expectedStateHash must still reject 409 STATE_HASH_INVALID");
            Assert(st.NativeBuyCalls == 0, "zero native buy calls when hash_err");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004_CommonDefault_UnverifiedAction()
    {
        // Exercise the common legacy receipt path directly now that skill cancellation has its own evaluator.
        WorldFrameHarness harness = null;
        using (var h = new WorldFrameHarness("overworld_interact_nearby", before =>
        {
            harness.Snapshot = FrameSnapshot("overworld", 2, 4);
            harness.Snapshot.stateHash = "unrelated-drift";
            return WorldActionExecutor.WorldTriggerResult.Ok(before, "unverified test action").SettleOnLegacyPath();
        }))
        {
            harness = h;
            h.Tick(1, 10);
            Assert(SpinWait.SpinUntil(() => { h.Dispatcher.Drain(); return h.Captures >= 2; }, 3000),
                "the legacy path sampled the changed snapshot");
            var res = h.Receipt();
            Assert(h.HttpStatus == 500 && !res.ok && res.status == CommandStatus.OutcomeUnknown &&
                res.errorCode == "ACTION_EVIDENCE_UNVERIFIED", "unrelated hash drift cannot verify a legacy trigger");
            Assert(res.executionStage == ExecutionStage.SideEffectPossible && res.verification != null
                && !res.verification.effectObserved
                && res.verification.evidenceType == "NONE_UNVERIFIED"
                && res.verification.beforeStateHash != res.verification.afterStateHash,
                "verify hash changed yet common default refused to promote to Completed");
        }
    }

    private static void Test_E004_Upgrade_ForeignSameTypeModal()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Case A: An interactable same-type SelectSkillList opens, NOT bound to CharFace.SkillAdd (e.g. relic/event modal).
            var rtA = new FakeLevelUpPrimitives
            {
                InjectForeignSameTypeModal = true,
                ForeignModalIsCharFaceBound = false
            };
            var execA = new WorldActionExecutor(disp, () => rtA.CaptureSnapshot(), null, levelUpPrimitives: rtA, settlePollMs: 15, settleMaxWaitMs: 100);
            int codeA;
            var resA = RunWorldCmd(execA, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out codeA);
            Assert(codeA == 504 && !resA.ok && resA.status == CommandStatus.OutcomeUnknown && resA.errorCode == "UPGRADE_SKILL_SELECT_PENDING",
                "foreign unattributed SelectSkillList must NEVER mark upgrade ready, got " + codeA + "/" + resA.status + "/" + resA.errorCode);
            Assert(execA.PendingUpgradePhase == "UPGRADE_TRIGGERED", "pendingUpgrade stays armed in UPGRADE_TRIGGERED");

            // Duplicate char_stat_level_up MUST remain blocked so soulstones are never double-charged!
            int dupCodeA;
            var dupResA = RunWorldCmd(execA, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out dupCodeA);
            Assert(dupCodeA == 409 && dupResA.errorCode == "UPGRADE_ALREADY_PENDING" && rtA.NativeUpgradeCallCount == 1,
                "duplicate upgrade must remain blocked when foreign SelectSkillList is open");

            // Selecting on that foreign SelectSkillList must reject with UPGRADE_MODAL_ATTRIBUTION_MISMATCH!
            int selCodeA;
            var selResA = RunWorldCmd(execA, "world_select_skill", new CommandPayload { optionIndex = 0 }, out selCodeA);
            Assert(selCodeA == 409 && selResA.errorCode == "UPGRADE_MODAL_ATTRIBUTION_MISMATCH",
                "world_select_skill must reject unattributed same-type SelectSkillList, got " + selCodeA + "/" + selResA.errorCode);

            // Case B: A CharFace.SkillAdd SelectSkillList opens, but bound to charIndex=1 (Joey) instead of upgraded charIndex=0 (Hein)!
            var rtB = new FakeLevelUpPrimitives
            {
                InjectForeignSameTypeModal = true,
                ForeignModalIsCharFaceBound = true,
                ForeignModalCharIndex = 1,
                ForeignModalCharKey = "Joey"
            };
            var execB = new WorldActionExecutor(disp, () => rtB.CaptureSnapshot(), null, levelUpPrimitives: rtB, settlePollMs: 15, settleMaxWaitMs: 100);
            int codeB;
            var resB = RunWorldCmd(execB, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out codeB);
            Assert(codeB == 504 && !resB.ok && resB.status == CommandStatus.OutcomeUnknown && resB.errorCode == "UPGRADE_SKILL_SELECT_PENDING",
                "SelectSkillList belonging to a different character must NOT mark char 0 upgrade ready, got " + codeB + "/" + resB.errorCode);
            int dupCodeB;
            var dupResB = RunWorldCmd(execB, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out dupCodeB);
            Assert(dupCodeB == 409 && dupResB.errorCode == "UPGRADE_ALREADY_PENDING" && rtB.NativeUpgradeCallCount == 1,
                "duplicate upgrade must stay blocked while wrong-char SelectSkillList is open");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004_Upgrade_SelectAAddsB()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeLevelUpPrimitives
            {
                OverrideAddedSkillKey = "Skill_Wrong_B" // User selects Skill_Choice_0_2 (A), character actually receives Skill_Wrong_B (B)!
            };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, levelUpPrimitives: rt, settlePollMs: 15, settleMaxWaitMs: 150);

            int upCode;
            var upRes = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out upCode);
            Assert(upCode == 200 && upRes.ok && upRes.status == CommandStatus.SucceededAwaitingModalChoice
                && upRes.verification != null && upRes.verification.evidenceType == "UPGRADE_MODAL_ATTRIBUTED",
                "attributed upgrade modal must become ready");

            int selCode;
            var selRes = RunWorldCmd(exec, "world_select_skill", new CommandPayload { optionIndex = 0 }, out selCode);
            Assert(selCode == 500 && !selRes.ok && selRes.status == CommandStatus.OutcomeUnknown && selRes.errorCode == "UPGRADE_SKILL_ADD_NOT_VERIFIED",
                "selecting A when character actually adds B must NOT pass completion verification! got " + selCode + "/" + selRes.status + "/" + selRes.errorCode);
            Assert(rt.Party[0].Skills.Count == 3 && rt.Party[0].Skills[2] == "Skill_Wrong_B", "confirm count grew by 1 with wrong skill B");
            Assert(exec.PendingUpgradePhase == "UPGRADE_UNKNOWN", "pendingUpgrade must transition to UPGRADE_UNKNOWN");

            // Already-charged original upgrade must continue blocking duplicate char_stat_level_up!
            int dupCode;
            var dupRes = RunWorldCmd(exec, "char_stat_level_up", new CommandPayload { charIndex = 0 }, out dupCode);
            Assert(dupCode == 409 && !dupRes.ok && dupRes.errorCode == "UPGRADE_RECONCILIATION_REQUIRED" && rt.NativeUpgradeCallCount == 1,
                "duplicate upgrade must stay blocked after wrong-skill mismatch, got " + dupCode + "/" + dupRes.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004_Equip_ServerRecoveryLoop()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Step 1: Trigger equip compensation failure leaving duplicate reference (oldEq in BOTH equip[0] and inv[0]).
            var rt = new FakeEquipContainerPrimitives
            {
                ThrowInventoryPutAfterWrite = true,
                ThrowOnRestoreInventorySlot = true
            };
            var oldEq = new FakeEquipContainerPrimitives.FakeItem { Key = "Old_Blade", IsEquip = true };
            var newEq = new FakeEquipContainerPrimitives.FakeItem { Key = "New_Blade", IsEquip = true };
            rt.Inventory.Add(newEq);
            var ch = new FakeEquipContainerPrimitives.FakePartyChar();
            ch.Equip[0] = oldEq;
            rt.Party.Add(ch);

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int failCode;
            var failRes = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out failCode);
            Assert(failCode == 500 && !failRes.ok && failRes.errorCode == "EQUIP_COMPENSATION_FAILED", "compensation failure triggers server lock");

            // Server write protection reports equipWriteBlocked = true.
            var wp1 = exec.GetWriteProtectionState();
            Assert(wp1.equipWriteBlocked && !string.IsNullOrEmpty(wp1.equipReconciliationReason), "server must expose equipWriteBlocked=true");

            // Inspect mode confirms writes remain blocked without clearing lock.
            int inspCode;
            var inspRes = RunWorldCmd(exec, "equip_reconcile_verify", new CommandPayload { mode = "inspect", operatorReason = "check" }, out inspCode);
            Assert(inspCode == 409 && inspRes.errorCode == "EQUIP_RECONCILIATION_REQUIRED" && exec.IsEquipReconciliationRequired,
                "inspect mode must report blocked without clearing");

            // Step 2: Attempting verify_and_clear WHILE duplicate reference still exists MUST FAIL!
            int badClearCode;
            var badClearRes = RunWorldCmd(exec, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "premature clear" }, out badClearCode);
            Assert(badClearCode == 409 && !badClearRes.ok && badClearRes.errorCode == "EQUIP_INTEGRITY_NOT_RESTORED",
                "verify_and_clear must refuse to unlock while duplicate item ref exists! got " + badClearCode + "/" + badClearRes.errorCode);
            Assert(exec.GetWriteProtectionState().equipWriteBlocked, "equipWriteBlocked must remain true while defect exists");

            // Step 3: Repair the corrupted duplicate inventory slot (restore clean unique reference state) and clear fault flags.
            rt.Inventory[0] = newEq;
            rt.ThrowInventoryPutAfterWrite = false;
            rt.ThrowOnRestoreInventorySlot = false;

            int clearCode;
            var clearRes = RunWorldCmd(exec, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "operator verified unique refs" }, out clearCode);
            Assert(clearCode == 200 && clearRes.ok && clearRes.status == CommandStatus.Succeeded
                && clearRes.verification != null && clearRes.verification.evidenceType == "EQUIP_RECONCILE_VERIFIED"
                && clearRes.verification.lifecyclePhase == "EQUIP_WRITE_RESTORED",
                "verify_and_clear must succeed after integrity restored, got " + clearCode + "/" + clearRes.errorCode);
            Assert(!exec.GetWriteProtectionState().equipWriteBlocked, "server write protection must now report equipWriteBlocked=false");

            // Step 4: Subsequent equip write succeeds cleanly!
            int eqCode;
            var eqRes = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out eqCode);
            Assert(eqCode == 200 && eqRes.ok && ReferenceEquals(ch.Equip[0], newEq) && ReferenceEquals(rt.Inventory[0], oldEq),
                "subsequent equip write must succeed after verified recovery");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // ==================== Task NEON-E004-HF P0 & Edge-Case Counterexample Tests ====================

    private static void Test_E004HF_P0_1_EquipDisappearedStaysBlocked()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Counterexample P0-1: Empty-slot equip where inventory clear throws after clearing inv[0],
            // AND compensation fails to restore inv[0] -> equip[0] is restored to null while inv[0] stays null!
            // Result: incoming item DISAPPEARED completely (refCount: 1 -> 0), ZERO duplicates exist anywhere,
            // all stats are readable, and there is NO pending async watch!
            var rt = new FakeEquipContainerPrimitives
            {
                ThrowInventoryClearAfterWrite = true,
                ThrowOnRestoreInventorySlot = true
            };
            var vanishedRing = new FakeEquipContainerPrimitives.FakeItem { Key = "Vanished_HpRing", IsEquip = true, BonusMaxHp = 10, BonusAtk = 4 };
            rt.Inventory.Add(vanishedRing);
            var ch = new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 15, BaseAtk = 10 };
            rt.Party.Add(ch);

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, equipPrimitives: rt);
            int failCode;
            var failRes = RunWorldCmd(exec, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out failCode);
            Assert(failCode == 500 && !failRes.ok && failRes.errorCode == "EQUIP_COMPENSATION_FAILED",
                "empty-slot compensation failure must trigger EQUIP_COMPENSATION_FAILED");
            Assert(ch.Equip[0] == null && rt.Inventory[0] == null,
                "confirm vanishedRing disappeared from BOTH equip[0] and inv[0] (refCount 1 -> 0, zero duplicates!)");

            // verify_and_clear MUST FAIL with 409 EQUIP_INTEGRITY_NOT_RESTORED while vanishedRing is missing!
            int badCode;
            var badRes = RunWorldCmd(exec, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "attempt unlock while item vanished" }, out badCode);
            Assert(badCode == 409 && !badRes.ok && badRes.errorCode == "EQUIP_INTEGRITY_NOT_RESTORED",
                "verify_and_clear MUST NOT unlock when original item ref count dropped 1->0! got " + badCode + "/" + badRes.errorCode);
            Assert(badRes.message != null && badRes.message.IndexOf("baseline_incoming_item_conservation_failed", StringComparison.Ordinal) >= 0,
                "error message must pinpoint missing item conservation failure, got: " + badRes.message);
            Assert(exec.GetWriteProtectionState().equipWriteBlocked, "equipWriteBlocked must remain true while item is missing");

            // Also verify: restoring the missing item to inv[0] WITHOUT restoring character HP back to baseline (15) MUST still fail!
            rt.Inventory[0] = vanishedRing;
            ch.Hp = 22; // Corrupted HP relative to baseline 15
            int badStatCode;
            var badStatRes = RunWorldCmd(exec, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "item back but hp wrong" }, out badStatCode);
            Assert(badStatCode == 409 && !badStatRes.ok && badStatRes.errorCode == "EQUIP_INTEGRITY_NOT_RESTORED",
                "verify_and_clear must stay blocked when restored character stats diverge from baseline, got " + badStatCode + "/" + badStatRes.errorCode);
            Assert(exec.GetWriteProtectionState().equipWriteBlocked, "equipWriteBlocked must remain true on stat mismatch");

            // Now restore baseline HP=15 too -> verify_and_clear succeeds cleanly!
            ch.Hp = 15;
            rt.ThrowInventoryClearAfterWrite = false;
            rt.ThrowOnRestoreInventorySlot = false;
            int okCode;
            var okRes = RunWorldCmd(exec, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "item and stats restored" }, out okCode);
            Assert(okCode == 200 && okRes.ok && okRes.status == CommandStatus.Succeeded && !exec.GetWriteProtectionState().equipWriteBlocked,
                "verify_and_clear must succeed only after item conservation, slots, and stats all match baseline");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004HF_EdgeA_NullSnapshotRejects()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var st = new FakeStorePrimitives { Gold = 500 };
            st.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_Potion", UnitPrice = 100 });
            // Snapshot provider returns null AND request omits expectedStateHash!
            var exec = new WorldActionExecutor(disp, () => null, null, storePrimitives: st, settlePollMs: 15, settleMaxWaitMs: 80);

            int code;
            var res = RunWorldCmd(exec, "store_buy_item", new CommandPayload { optionIndex = 0 }, out code, expectedStateHash: null);
            Assert(code == 409 && !res.ok && res.status == CommandStatus.Rejected && res.errorCode == "STATE_HASH_INVALID",
                "null current snapshot without expectedStateHash must fail-closed 409 STATE_HASH_INVALID, got " + code + "/" + res.errorCode);
            Assert(st.NativeBuyCalls == 0 && st.Gold == 500, "MUST reject before calling native store buy");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004HF_EdgeB_DlcTicketBoundToItem()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Counterexample: Buying a NORMAL item (DlcTicketKind=null) that deducts gold & marks soldOut
            // WITHOUT entering inventory, while SwimDlcTicketAcquired flips false->true concurrently!
            var stNormal = new FakeStorePrimitives
            {
                Gold = 500,
                DeductGoldWithoutDelivery = true,
                FlipSwimDlcTicketOnBuy = true
            };
            stNormal.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_NormalPotion", DlcTicketKind = null, UnitPrice = 100 });
            var execNormal = new WorldActionExecutor(disp, () => stNormal.CaptureSnapshot(), null, storePrimitives: stNormal, settlePollMs: 15, settleMaxWaitMs: 80);

            int badCode;
            var badRes = RunWorldCmd(execNormal, "store_buy_item", new CommandPayload { optionIndex = 0 }, out badCode);
            Assert(badCode == 500 && !badRes.ok && badRes.status == CommandStatus.OutcomeUnknown && badRes.errorCode == "STORE_BUY_DELIVERY_UNVERIFIED",
                "normal item MUST NOT claim delivery from unrelated DLC ticket flag flip! got " + badCode + "/" + badRes.status + "/" + badRes.errorCode);

            // Positive control: Buying an actual SwimDLC ticket item succeeds when SwimDlcTicketAcquired flips false->true!
            var stDlc = new FakeStorePrimitives { Gold = 500 };
            stDlc.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_Consume_DLC_Ticket_SwimDLC", DlcTicketKind = "swim", UnitPrice = 100 });
            var execDlc = new WorldActionExecutor(disp, () => stDlc.CaptureSnapshot(), null, storePrimitives: stDlc, settlePollMs: 15, settleMaxWaitMs: 80);

            int okCode;
            var okRes = RunWorldCmd(execDlc, "store_buy_item", new CommandPayload { optionIndex = 0 }, out okCode);
            Assert(okCode == 200 && okRes.ok && okRes.status == CommandStatus.Succeeded && stDlc.SwimDlcTicketAcquired,
                "actual SwimDLC ticket purchase must succeed when SwimDLC flag flips, got " + okCode + "/" + okRes.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004HF2_Equip_AsyncRecoverySeparation()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Case A: UnobservableHandle (real Unity CharEquipInven.AddNewItem pops StartCoroutine handle):
            // Items are conserved, slots are properly swapped, HP is valid — YET delayed native effect is unobservable!
            // Server MUST latch equipWriteBlocked=true AND verify_and_clear MUST refuse to report EQUIP_WRITE_RESTORED!
            var rtUnobs = new FakeEquipContainerPrimitives { SimulateUnobservableHandle = true };
            var oldEq = new FakeEquipContainerPrimitives.FakeItem { Key = "Old_Sword", IsEquip = true };
            var asyncEq = new FakeEquipContainerPrimitives.FakeItem { Key = "Ilya_Sword_0", IsEquip = true, HasIpEquipListener = true, BonusAtk = 4 };
            rtUnobs.Inventory.Add(asyncEq);
            var chA = new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 20, BaseAtk = 10 };
            chA.Equip[0] = oldEq;
            rtUnobs.Party.Add(chA);

            var execA = new WorldActionExecutor(disp, () => rtUnobs.CaptureSnapshot(), null, equipPrimitives: rtUnobs, settlePollMs: 15, settleMaxWaitMs: 80);
            int codeA;
            var resA = RunWorldCmd(execA, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeA);
            Assert(codeA == 500 && !resA.ok && resA.status == CommandStatus.OutcomeUnknown && resA.errorCode == "EQUIP_EFFECT_PENDING",
                "unobservable handle must return 500 EQUIP_EFFECT_PENDING, got " + codeA + "/" + resA.errorCode);
            Assert(ReferenceEquals(chA.Equip[0], asyncEq) && ReferenceEquals(rtUnobs.Inventory[0], oldEq),
                "confirm items are conserved and slots swapped cleanly");
            Assert(chA.Hp > 0 && chA.Hp <= chA.ComputeMaxHp(), "confirm HP is valid");

            // Server MUST latch equip write lock!
            Assert(execA.GetWriteProtectionState().equipWriteBlocked,
                "EQUIP_EFFECT_PENDING (UnobservableHandle) MUST latch server equipWriteBlocked=true!");

            // Subsequent equip write MUST be blocked 409 EQUIP_RECONCILIATION_REQUIRED!
            int dupEqCode;
            var dupEqRes = RunWorldCmd(execA, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out dupEqCode);
            Assert(dupEqCode == 409 && dupEqRes.errorCode == "EQUIP_RECONCILIATION_REQUIRED",
                "subsequent equip write must be blocked while async effect is unobservable");

            // verify_and_clear MUST STAY BLOCKED (409 EQUIP_INTEGRITY_NOT_RESTORED) while handle is unobservable!
            int recCodeA;
            var recResA = RunWorldCmd(execA, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "items look swapped" }, out recCodeA);
            Assert(recCodeA == 409 && !recResA.ok && recResA.errorCode == "EQUIP_INTEGRITY_NOT_RESTORED",
                "verify_and_clear MUST NOT report EQUIP_WRITE_RESTORED while delayed effect is unobservable! got " + recCodeA + "/" + recResA.errorCode);
            Assert(recResA.message != null && recResA.message.IndexOf("baseline_async_effect_unconfirmed", StringComparison.Ordinal) >= 0,
                "must pinpoint unconfirmed async effect, got: " + recResA.message);
            Assert(execA.GetWriteProtectionState().equipWriteBlocked, "equipWriteBlocked must remain true");

            // Case B: Observable Pending listener times out -> latches lock -> verify_and_clear stays blocked while Pending ->
            // once Frame 2 completes the listener (Completed), verify_and_clear unlocks cleanly!
            var rtPend = new FakeEquipContainerPrimitives { AsyncListenerCompleteOnFrame = 2, AsyncListenerAtkDelta = 5 };
            var asyncEqB = new FakeEquipContainerPrimitives.FakeItem { Key = "Ilya_Sword_0", IsEquip = true, HasIpEquipListener = true };
            rtPend.Inventory.Add(asyncEqB);
            rtPend.Party.Add(new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 20, BaseAtk = 10 });

            // The fake listener advances only on StepAsyncFrame, so leave the dispatcher
            // time to deliver the final pending poll even when the worker is rescheduled.
            var execB = new WorldActionExecutor(disp, () => rtPend.CaptureSnapshot(), null,
                equipPrimitives: rtPend, settlePollMs: 100, settleMaxWaitMs: 300);
            int codeB;
            var resB = RunWorldCmd(execB, "equip_inventory_item",
                new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeB, timeoutMs: 1000);
            Assert(codeB == 504 && !resB.ok && resB.errorCode == "EQUIP_EFFECT_PENDING",
                "pending timeout must return 504 EQUIP_EFFECT_PENDING, got " + codeB + "/" + resB.errorCode);
            Assert(execB.GetWriteProtectionState().equipWriteBlocked, "pending timeout must latch equipWriteBlocked=true");

            // Still Pending -> verify_and_clear refuses!
            int pendRecCode;
            var pendRecRes = RunWorldCmd(execB, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "still pending" }, out pendRecCode);
            Assert(pendRecCode == 409 && pendRecRes.errorCode == "EQUIP_INTEGRITY_NOT_RESTORED",
                "verify_and_clear must stay blocked while listener is still Pending");

            // Frame 2 completes the listener -> now verify_and_clear confirms Completed and unlocks!
            rtPend.StepAsyncFrame();
            int doneRecCode;
            var doneRecRes = RunWorldCmd(execB, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "listener completed" }, out doneRecCode);
            Assert(doneRecCode == 200 && doneRecRes.ok && !execB.GetWriteProtectionState().equipWriteBlocked,
                "verify_and_clear must unlock only after async listener reaches Completed, got " + doneRecCode + "/" + doneRecRes.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004HF3_Equip_PrePollAndStatReadFaults()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Subcase A: First settle poll throws BEFORE observer runs -> SETTLE_POLL_EXCEPTION!
            // Pre-poll equip lock MUST ALREADY be latched so subsequent equip writes remain blocked!
            var rtA = new FakeEquipContainerPrimitives { SimulateUnobservableHandle = true };
            var asyncEq = new FakeEquipContainerPrimitives.FakeItem { Key = "Ilya_Sword_0", IsEquip = true, HasIpEquipListener = true };
            rtA.Inventory.Add(asyncEq);
            rtA.Party.Add(new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 20, BaseAtk = 10 });

            int snapCalls = 0;
            var execA = new WorldActionExecutor(
                disp,
                () =>
                {
                    snapCalls++;
                    if (snapCalls == 2) throw new InvalidOperationException("Simulated captureWorldOnMainThread failure before observer!");
                    return rtA.CaptureSnapshot();
                },
                null,
                equipPrimitives: rtA,
                settlePollMs: 15,
                settleMaxWaitMs: 80);

            int codeA;
            var resA = RunWorldCmd(execA, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeA);
            Assert(codeA == 500 && !resA.ok && resA.status == CommandStatus.OutcomeUnknown && resA.errorCode == "SETTLE_POLL_EXCEPTION",
                "first poll throw must return 500 SETTLE_POLL_EXCEPTION, got " + codeA + "/" + resA.errorCode);
            Assert(execA.GetWriteProtectionState().equipWriteBlocked,
                "pre-poll lock MUST stay armed even when settle poll throws before observer runs!");

            int blkCodeA;
            var blkResA = RunWorldCmd(execA, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out blkCodeA);
            Assert(blkCodeA == 409 && blkResA.errorCode == "EQUIP_RECONCILIATION_REQUIRED",
                "subsequent equip write must be blocked after pre-observer SETTLE_POLL_EXCEPTION");

            // Subcase B: First post-equip stat read fails (hasSyncAfterStats=false). Later stats become readable
            // with valid HP (20/30) but WRONG ATK (e.g. BaseAtk corrupted to 7 instead of expected 15) while slots
            // are in isCompletedSwapState -> verify_and_clear MUST refuse to unlock!
            var rtB = new FakeEquipContainerPrimitives { FailStatReadOnCallNumber = 2 }; // call 1 = beforeStats, call 2 = syncAfterStats!
            var sword = new FakeEquipContainerPrimitives.FakeItem { Key = "Atk_Sword", IsEquip = true, BonusAtk = 5 };
            rtB.Inventory.Add(sword);
            var chB = new FakeEquipContainerPrimitives.FakePartyChar { BaseMaxHp = 30, Hp = 20, BaseAtk = 10 };
            rtB.Party.Add(chB);

            var execB = new WorldActionExecutor(disp, () => rtB.CaptureSnapshot(), null, equipPrimitives: rtB);
            int codeB;
            var resB = RunWorldCmd(execB, "equip_inventory_item", new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out codeB);
            Assert(codeB == 500 && !resB.ok && resB.errorCode == "EQUIP_OUTCOME_UNKNOWN",
                "post-equip stat read failure must return 500 EQUIP_OUTCOME_UNKNOWN, got " + codeB + "/" + resB.errorCode);
            Assert(execB.GetWriteProtectionState().equipWriteBlocked, "stat read failure must latch equipWriteBlocked=true");

            // Corrupt ATK while keeping HP valid and slots in isCompletedSwapState!
            chB.AsyncBonusAtk = -5; // Now ComputeAtk() == 10 instead of 15, while Hp==20 <= MaxHp==30!
            int badRecB;
            var badResB = RunWorldCmd(execB, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "hp looks valid" }, out badRecB);
            Assert(badRecB == 409 && !badResB.ok && badResB.errorCode == "EQUIP_INTEGRITY_NOT_RESTORED",
                "verify_and_clear MUST reject completed-swap unlock when hasSyncAfterStats is false! got " + badRecB + "/" + badResB.errorCode);
            Assert(execB.GetWriteProtectionState().equipWriteBlocked, "lock must remain active when completed stats unverified");

            // Only restoring to the exact pre-tx baseline (slots + original stats 20/30, atk=10) unlocks cleanly!
            chB.Equip[0] = null;
            rtB.Inventory[0] = sword;
            chB.AsyncBonusAtk = 0;
            int okRecB;
            var okResB = RunWorldCmd(execB, "equip_reconcile_verify", new CommandPayload { mode = "verify_and_clear", operatorReason = "restored pre-tx baseline" }, out okRecB);
            Assert(okRecB == 200 && okResB.ok && !execB.GetWriteProtectionState().equipWriteBlocked,
                "verify_and_clear must unlock once exact pre-tx baseline slots & stats are restored, got " + okRecB + "/" + okResB.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E004HF3_StoreBuy_OnlinePriceParity()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // 1) Overcharge (expected=100, actual goldDelta=200, item delivered) -> MUST NOT succeed!
            var stOver = new FakeStorePrimitives { Gold = 500, OverrideGoldDeduction = 200 };
            stOver.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_A", UnitPrice = 100 });
            var execOver = new WorldActionExecutor(disp, () => stOver.CaptureSnapshot(), null, storePrimitives: stOver, settlePollMs: 15, settleMaxWaitMs: 80);
            int cOver;
            var rOver = RunWorldCmd(execOver, "store_buy_item", new CommandPayload { optionIndex = 0 }, out cOver);
            Assert(cOver == 500 && !rOver.ok && rOver.status == CommandStatus.OutcomeUnknown && rOver.errorCode == "STORE_BUY_DELIVERY_UNVERIFIED",
                "overcharged purchase must return 500 STORE_BUY_DELIVERY_UNVERIFIED, got " + cOver + "/" + rOver.errorCode);

            // 2) Undercharge (expected=100, actual goldDelta=50, item delivered) -> MUST NOT succeed!
            var stUnder = new FakeStorePrimitives { Gold = 500, OverrideGoldDeduction = 50 };
            stUnder.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_B", UnitPrice = 100 });
            var execUnder = new WorldActionExecutor(disp, () => stUnder.CaptureSnapshot(), null, storePrimitives: stUnder, settlePollMs: 15, settleMaxWaitMs: 80);
            int cUnder;
            var rUnder = RunWorldCmd(execUnder, "store_buy_item", new CommandPayload { optionIndex = 0 }, out cUnder);
            Assert(cUnder == 500 && !rUnder.ok && rUnder.status == CommandStatus.OutcomeUnknown && rUnder.errorCode == "STORE_BUY_DELIVERY_UNVERIFIED",
                "undercharged purchase must return 500 STORE_BUY_DELIVERY_UNVERIFIED, got " + cUnder + "/" + rUnder.errorCode);

            // 3) Valid zero-price item (expected=0, actual goldDelta=0, item delivered) -> MUST SUCCEED!
            var stZero = new FakeStorePrimitives { Gold = 500 };
            stZero.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "Item_Free", UnitPrice = 0 });
            var execZero = new WorldActionExecutor(disp, () => stZero.CaptureSnapshot(), null, storePrimitives: stZero, settlePollMs: 15, settleMaxWaitMs: 80);
            int cZero;
            var rZero = RunWorldCmd(execZero, "store_buy_item", new CommandPayload { optionIndex = 0 }, out cZero);
            Assert(cZero == 200 && rZero.ok && rZero.status == CommandStatus.Succeeded && stZero.Gold == 500,
                "valid zero-price purchase must succeed, got " + cZero + "/" + rZero.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // ==================== Task NEON-E005 Route Actions (dialogue_advance, ark_start_run, reward_claim_all) ====================

    private sealed class FakeRoutePrimitives : WorldActionExecutor.INativeRoutePrimitives
    {
        public sealed class FakeRewardItem
        {
            public string Key;
            public bool Unidentified;
            public bool IsCurrency;
            public int StackCount = 1;
            public int GoldValue;
            public int SoulValue;
        }

        // Dialogue state
        public bool DialogueActive;
        public string Speaker = "Azar";
        public string MaxText = "Line 1";
        public string CurrentText = "Line 1";
        public int TextIndex = 0;
        public bool NowPrinting;
        public bool IsChoice;
        public int ChoiceCount;
        public Action OnDialogueNext;
        public Action OnReadDialoguePoll;

        // Ark state (fed directly through production WorldStateReader.ClassifyArkOrFieldScene!)
        public bool InBattle;
        public bool HasBlockingOverlay;
        public string UnitySceneName = "Field";
        public int PartyCount = 2;
        public bool FieldSystemAvailable = true;
        public bool HasArkCode = true;
        public bool GameStarted;
        public bool HasStageSystem;
        public bool HasStageMap;
        public bool HasCharSelectPrefab = true;
        public string StageKey;
        public bool CharSelectOpen;
        public bool ModeSelectOpen;
        public bool HopeModeOpen;
        public int ArkStartInvokeCount;
        public Action<WorldActionExecutor.ArkStartRoute> OnArkStart;

        // Reward state
        public bool RewardActive;
        public bool RewardContainerReadable = true;
        public string RewardReadError;
        public int RewardClaimInvokeCount;
        public int? RewardFreeSlots;
        public bool AllRewardsBlockedByFullBag;
        public object RewardPanel = new object();
        public List<FakeRewardItem> RewardItems = new List<FakeRewardItem>();
        public List<FakeRewardItem> PlayerInventory = new List<FakeRewardItem>();
        public int Gold = 100;
        public int TimeMoney;
        public object TimeMoneySave = new object();
        public int Soulstones = 2;
        public Action OnRewardClaimAll;

        public sealed class FakePreRunChar
        {
            public int Index;
            public string Key;
            public bool Locked;
            public bool Selected;
            public bool Unselectable;
        }

        // Pre-run char select state
        public bool PreRunActive;
        public bool PreRunButtonsReadable = true;
        public List<FakePreRunChar> PreRunChars = new List<FakePreRunChar>();
        public int PreRunToggleInvokeCount;
        public Action<WorldActionExecutor.PreRunCharEntry> OnPreRunToggle;

        // Unrelated hash drift injection
        public bool InjectUnrelatedHashDrift;
        private int snapTick = 0;

        public WorldStateReader.ArkFieldSceneInput BuildArkSceneInput()
        {
            return new WorldStateReader.ArkFieldSceneInput
            {
                inBattle = InBattle,
                hasBlockingOverlay = HasBlockingOverlay,
                atDeparturePortal = AtPortal,
                hasArkCode = HasArkCode,
                hasStageSystem = HasStageSystem,
                hasStageMap = HasStageMap,
                stageKey = StageKey,
                gameStarted = GameStarted,
                fieldSystemAvailable = FieldSystemAvailable,
                unitySceneName = UnitySceneName
            };
        }

        public WorldActionExecutor.DialogueProgressSnapshot ReadDialogueState()
        {
            if (OnReadDialoguePoll != null) OnReadDialoguePoll();
            return new WorldActionExecutor.DialogueProgressSnapshot
            {
                isActive = DialogueActive,
                speaker = Speaker,
                maxText = MaxText,
                currentText = CurrentText,
                textIndex = TextIndex,
                nowPrinting = NowPrinting,
                isChoice = IsChoice,
                choiceCount = ChoiceCount
            };
        }

        public void InvokeDialogueNextRaw(WorldActionExecutor.DialogueProgressSnapshot target)
        {
            if (OnDialogueNext != null) OnDialogueNext();
        }

        public bool AtPortal = true;
        public WorldActionExecutor.ArkStartSnapshot ReadArkStartState()
        {
            var result = WorldActionExecutor.ArkStartSnapshot.FromSceneInput(
                BuildArkSceneInput(),
                PartyCount,
                HasCharSelectPrefab,
                CharSelectOpen,
                ModeSelectOpen,
                HopeModeOpen,
                null);
            result.runIdentity = this;
            return result;
        }

        public void InvokeArkStartRaw(WorldActionExecutor.ArkStartRoute route, WorldActionExecutor.ArkStartSnapshot before)
        {
            ArkStartInvokeCount++;
            if (OnArkStart != null) OnArkStart(route);
        }

        public WorldActionExecutor.RewardClaimSnapshot ReadRewardClaimState(List<object> trackedNonCurrencyRefs)
        {
            var snap = new WorldActionExecutor.RewardClaimSnapshot
            {
                rewardActive = RewardActive,
                rewardPanel = RewardPanel,
                inventoryFreeSlots = RewardFreeSlots,
                allRewardsBlockedByFullBag = AllRewardsBlockedByFullBag,
                rewardContainerReadable = RewardActive && RewardContainerReadable,
                rewardReadError = RewardReadError,
                gold = Gold,
                soulstones = Soulstones,
                timeMoney = TimeMoney,
                timeMoneySave = TimeMoneySave
            };
            if (RewardActive && RewardContainerReadable)
            {
                for (int i = 0; i < RewardItems.Count; i++)
                {
                    var it = RewardItems[i];
                    if (it == null) continue;
                    snap.rewardItemCount++;
                    if (snap.CountTimeMoneyReward(it.Key, it.StackCount)) continue;
                    if (it.IsCurrency)
                    {
                        snap.currencyItemCount++;
                        if (it.GoldValue > 0 || string.Equals(it.Key, "Gold", StringComparison.Ordinal))
                        {
                            snap.expectedGoldGain += (it.GoldValue > 0 ? it.GoldValue : it.StackCount);
                        }
                        if (it.SoulValue > 0 || string.Equals(it.Key, "Soul", StringComparison.Ordinal))
                        {
                            snap.expectedSoulGain += (it.SoulValue > 0 ? it.SoulValue : it.StackCount);
                        }
                    }
                    else
                    {
                        snap.nonCurrencyItemCount++;
                        snap.nonCurrencyTotalStack += it.StackCount;
                        snap.nonCurrencyItemRefs.Add(it);
                        snap.rewardStacks[it] = new WorldActionExecutor.RewardStack(it.Key, it.StackCount);
                        if (!string.IsNullOrEmpty(it.Key))
                        {
                            int cur;
                            snap.expectedNonCurrencyKeyStacks.TryGetValue(it.Key, out cur);
                            snap.expectedNonCurrencyKeyStacks[it.Key] = cur + it.StackCount;
                        }
                    }
                }
            }
            for (int i = 0; i < PlayerInventory.Count; i++)
            {
                var it = PlayerInventory[i];
                if (it == null) continue;
                snap.invTotalStack += it.StackCount;
                if (!string.IsNullOrEmpty(it.Key))
                {
                    int cur;
                    snap.playerKeyStacks.TryGetValue(it.Key, out cur);
                    snap.playerKeyStacks[it.Key] = cur + it.StackCount;
                }
                if (trackedNonCurrencyRefs != null)
                {
                    for (int t = 0; t < trackedNonCurrencyRefs.Count; t++)
                    {
                        if (ReferenceEquals(trackedNonCurrencyRefs[t], it))
                        {
                            snap.matchingNonCurrencyRefsInPlayer++;
                            break;
                        }
                    }
                }
            }
            return snap;
        }

        public void InvokeRewardClaimAllRaw()
        {
            RewardClaimInvokeCount++;
            if (OnRewardClaimAll != null) OnRewardClaimAll();
        }

        public WorldActionExecutor.PreRunCharSelectSnapshot ReadPreRunCharSelectState()
        {
            var snap = new WorldActionExecutor.PreRunCharSelectSnapshot
            {
                isActive = PreRunActive,
                buttonsReadable = PreRunActive && PreRunButtonsReadable,
                requiredCount = 2
            };
            if (PreRunActive && PreRunButtonsReadable)
            {
                for (int i = 0; i < PreRunChars.Count; i++)
                {
                    var ch = PreRunChars[i];
                    if (ch == null) continue;
                    if (ch.Selected)
                    {
                        snap.selectedCount++;
                        if (!string.IsNullOrEmpty(ch.Key)) snap.selectedSlotKeys.Add(ch.Key);
                    }
                    snap.characters.Add(new WorldActionExecutor.PreRunCharEntry
                    {
                        index = ch.Index,
                        key = ch.Key,
                        locked = ch.Locked,
                        selected = ch.Selected,
                        unselectable = ch.Unselectable,
                        nativeButton = ch
                    });
                }
            }
            return snap;
        }

        public void InvokePreRunToggleCharRaw(WorldActionExecutor.PreRunCharEntry target)
        {
            PreRunToggleInvokeCount++;
            if (OnPreRunToggle != null) OnPreRunToggle(target);
        }

        public WorldSnapshotDto CaptureSnapshot()
        {
            snapTick++;
            string hash = InjectUnrelatedHashDrift
                ? ("route_unrelated_drift_" + snapTick)
                : ("route:d" + TextIndex + ":s" + (StageKey ?? "ark") + ":r" + RewardItems.Count + ":g" + Gold);
            return new WorldSnapshotDto { sceneMode = RewardActive ? "reward" : "overworld", stateHash = hash, sequence = snapTick,
                sessionId = "route", unitySceneName = UnitySceneName,
                rewardDetail = !RewardActive ? null : new RewardStateDto {
                    itemCount = RewardItems.Count,
                    items = RewardItems.Where(i => i != null).Select((i, index) => new WorldItemDto {
                        index = index, key = i.Unidentified ? null : i.Key, stackCount = i.StackCount,
                        identified = !i.Unidentified
                    }).ToList()
                },
                runMeta = new RunMetaDto { gameStarted = HasStageMap, stageKey = StageKey },
                overworld = new OverworldMapDto { mapReady = HasStageMap, stageKey = StageKey, playerX = 4, playerY = 5 },
                party = Enumerable.Range(0, PartyCount).Select(i => new PartyMemberDto { key = "party" + i }).ToList() };
        }
    }

    private static void Test_E005_DialogueAdvance_Valid()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeRoutePrimitives { DialogueActive = true, NowPrinting = true, TextIndex = 0, MaxText = "Hello", CurrentText = "Hel" };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, routePrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 80);

            // 1) Finish printing
            rt.OnDialogueNext = () => { rt.NowPrinting = false; rt.CurrentText = "Hello"; };
            int c1;
            var r1 = RunWorldCmd(exec, "dialogue_advance", new CommandPayload(), out c1);
            Assert(c1 == 200 && r1.ok && r1.verification.evidenceType == "DIALOGUE_PROGRESSED", "print finish must succeed");

            // 2) Advance index & line
            rt.OnDialogueNext = () => { rt.TextIndex = 1; rt.MaxText = "Second line"; rt.CurrentText = "Second line"; };
            int c2;
            var r2 = RunWorldCmd(exec, "dialogue_advance", new CommandPayload(), out c2);
            Assert(c2 == 200 && r2.ok && r2.verification.evidenceType == "DIALOGUE_PROGRESSED", "line advance must succeed");

            // 3) Transition to choice -> succeeds; then calling dialogue_advance while choice active rejects 409 DIALOGUE_AWAITING_CHOICE!
            rt.OnDialogueNext = () => { rt.IsChoice = true; rt.ChoiceCount = 2; };
            int c3;
            var r3 = RunWorldCmd(exec, "dialogue_advance", new CommandPayload(), out c3);
            Assert(c3 == 200 && r3.ok && r3.verification.evidenceType == "DIALOGUE_PROGRESSED", "choice open must succeed");

            int cChoiceRej;
            var rChoiceRej = RunWorldCmd(exec, "dialogue_advance", new CommandPayload(), out cChoiceRej);
            Assert(cChoiceRej == 409 && rChoiceRej.errorCode == "DIALOGUE_AWAITING_CHOICE", "must reject advance while choice active");

            // 4) Close dialogue
            rt.IsChoice = false; rt.ChoiceCount = 0;
            rt.OnDialogueNext = () => { rt.DialogueActive = false; };
            int c4;
            var r4 = RunWorldCmd(exec, "dialogue_advance", new CommandPayload(), out c4);
            Assert(c4 == 200 && r4.ok && r4.verification.lifecyclePhase == "DIALOGUE_CLOSED", "dialogue close must succeed");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E005_DialogueAdvance_NoProgress()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeRoutePrimitives
            {
                DialogueActive = true,
                NowPrinting = false,
                TextIndex = 3,
                MaxText = "Stuck line",
                CurrentText = "Stuck line",
                InjectUnrelatedHashDrift = true,
                OnDialogueNext = () => { /* Silent no-op: dialogue does not advance! */ }
            };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, routePrimitives: rt, settlePollMs: 15, settleMaxWaitMs: 80);

            int code;
            var res = RunWorldCmd(exec, "dialogue_advance", new CommandPayload(), out code);
            Assert(code == 500 && !res.ok && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "DIALOGUE_ADVANCE_UNVERIFIED",
                "silent dialogue no-op with unrelated hash drift MUST NOT succeed, got " + code + "/" + res.errorCode);
            Assert(res.verification != null && res.verification.beforeStateHash != res.verification.afterStateHash,
                "confirm unrelated hash changed yet dialogue_advance refused to claim Completed");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_DialogueHashKeepsLineAndChoiceBindings()
    {
        var state = new WorldSnapshotDto
        {
            sceneMode = "dialogue",
            dialogue = new DialogueStateDto { nowPrinting = true, lineRevision = 1, text = "Hel" }
        };
        string first = WorldStateReader.ComputeWorldStateHash(state);
        state.dialogue.text = "Hello";
        Assert(first == WorldStateReader.ComputeWorldStateHash(state), "glyph animation must not invalidate a dialogue command");
        Assert(state.dialogue.text == "Hello", "display text must remain available in the response");
        state.dialogue.lineRevision++;
        Assert(first != WorldStateReader.ComputeWorldStateHash(state), "a different semantic line must invalidate old bindings");
        state.dialogue.lineRevision--;
        state.dialogue.skipActive = true;
        Assert(first != WorldStateReader.ComputeWorldStateHash(state), "the fast-forward toggle must be bound to current state");
        state.dialogue.isChoice = true;
        state.dialogue.choices.Add(new DialogueChoiceDto { index = 0, text = "First", interactable = true });
        string choice = WorldStateReader.ComputeWorldStateHash(state);
        state.dialogue.choices[0].text = "Second";
        Assert(choice != WorldStateReader.ComputeWorldStateHash(state), "replacing a native choice must invalidate old bindings");
    }

    private static void Test_E005_ArkStartRun_Valid()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var room = new FakeRoutePrimitives { HasArkCode = true, AtPortal = false };
            var early = new WorldActionExecutor(disp, () => room.CaptureSnapshot(), null, routePrimitives: room);
            int code;
            var denied = RunWorldCmd(early, "ark_start_run", new CommandPayload(), out code);
            Assert(denied.errorCode == "ARK_DEPARTURE_HALL_REQUIRED" && room.ArkStartInvokeCount == 0,
                "Bedroom must reject direct selection before native invocation");

            // Case 1: Party >= 2 -> StageStart("Stage1_1") enters Stage1_1
            var rt1 = new FakeRoutePrimitives { UnitySceneName = "Field", HasArkCode = true, PartyCount = 2, FieldSystemAvailable = true };
            rt1.OnArkStart = route =>
            {
                Assert(route == WorldActionExecutor.ArkStartRoute.StageStart_1_1, "must pick StageStart_1_1");
                rt1.HasArkCode = false;
                rt1.HasStageSystem = true;
                rt1.HasStageMap = true;
                rt1.StageKey = "Stage1_1";
            };
            var exec1 = new WorldActionExecutor(disp, () => rt1.CaptureSnapshot(), null, routePrimitives: rt1, settlePollMs: 10, settleMaxWaitMs: 80);
            int c1;
            var r1 = RunWorldCmd(exec1, "ark_start_run", new CommandPayload(), out c1);
            Assert(c1 == 200 && r1.ok && r1.verification.evidenceType == "ARK_STAGE_1_1_CONFIRMED"
                && r1.verification.lifecyclePhase == "ARK_START_STAGE1_1_ENTERED",
                "Stage1_1 transition must succeed with ARK_STAGE_1_1_CONFIRMED, got " + c1 + "/" + r1.errorCode);

            // Case 2: Party < 2 -> ArkCode.GoArk opens CharSelectMainUIV2
            var rt2 = new FakeRoutePrimitives { PartyCount = 0, HasArkCode = true };
            rt2.OnArkStart = route =>
            {
                Assert(route == WorldActionExecutor.ArkStartRoute.ArkCode_GoArk, "must pick ArkCode_GoArk");
                rt2.CharSelectOpen = true;
            };
            var exec2 = new WorldActionExecutor(disp, () => rt2.CaptureSnapshot(), null, routePrimitives: rt2, settlePollMs: 10, settleMaxWaitMs: 80);
            int c2;
            var r2 = RunWorldCmd(exec2, "ark_start_run", new CommandPayload(), out c2);
            Assert(c2 == 200 && r2.ok && r2.verification.evidenceType == "ARK_RUN_TRANSITIONED", "CharSelect transition must succeed");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E005_ArkStartRun_NoTransition()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeRoutePrimitives
            {
                PartyCount = 2,
                FieldSystemAvailable = true,
                InjectUnrelatedHashDrift = true,
                OnArkStart = _ => { /* Silent no-op: stays in Ark! */ }
            };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, routePrimitives: rt, settlePollMs: 15, settleMaxWaitMs: 80);

            int code;
            var res = RunWorldCmd(exec, "ark_start_run", new CommandPayload(), out code);
            Assert(code == 500 && !res.ok && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "ARK_START_UNVERIFIED",
                "ark_start_run no-op with unrelated hash drift MUST NOT succeed, got " + code + "/" + res.errorCode);
            Assert(res.verification != null && res.verification.beforeStateHash != res.verification.afterStateHash,
                "confirm unrelated hash drift did not fool ark_start_run");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static CommandResultDto RunRewardClaimOnFrames(FakeRoutePrimitives route,
        Func<WorldSnapshotDto> capture, out int http)
    {
        const int budgetMs = 80;
        using (var h = new WorldFrameHarness("reward_claim_all", null, route: route,
            settleBudgetMs: budgetMs, capture: capture))
        {
            h.Tick(1, 0);
            h.Tick(2, 10);
            h.Tick(3, budgetMs + 1);
            var result = h.Receipt();
            http = h.HttpStatus;
            return result;
        }
    }

    private static string RewardReceiptDetails(string test, int http, CommandResultDto result)
    {
        var verification = result.verification;
        return string.Format("{0}: HTTP={1}, errorCode={2}, evidenceType={3}, diffSummary={4}",
            test, http, result.errorCode, verification == null ? null : verification.evidenceType,
            verification == null ? null : verification.diffSummary);
    }

    private static void TestFullBagRewardSettlement()
    {
        foreach (string variant in new[] { "precheck", "currencies", "filled_last_slot", "stack_remainder",
            "vanished", "foreign_remainder", "wrong_currency", "free_slot", "hidden", "hidden_partial" })
        {
            var route = new FakeRoutePrimitives { RewardActive = true, RewardFreeSlots = 0, TimeMoney = 52 };
            var book = new FakeRoutePrimitives.FakeRewardItem { Key = "SkillBookCharacter", StackCount = 2 };
            route.RewardItems.Add(book);
            bool precheck = variant == "precheck";
            if (precheck) route.AllRewardsBlockedByFullBag = true;
            else
            {
                route.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Gold", IsCurrency = true, StackCount = 166 });
                route.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Soul", IsCurrency = true, StackCount = 4 });
                route.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney, StackCount = 2 });
            }
            var fitting = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Fits", StackCount = 1 };
            bool hidden = variant.StartsWith("hidden", StringComparison.Ordinal);
            if (hidden) book.Unidentified = fitting.Unidentified = true;
            if (variant == "filled_last_slot" || hidden)
            {
                route.RewardFreeSlots = 1;
                route.RewardItems.Add(fitting);
            }
            route.OnRewardClaimAll = () =>
            {
                route.RewardItems.RemoveAll(item => item != book);
                route.Gold += 166;
                route.Soulstones += 4;
                route.TimeMoney += variant == "wrong_currency" ? 1 : 2;
                if (variant == "vanished") route.RewardItems.Clear();
                if (variant == "foreign_remainder")
                    route.RewardItems[0] = new FakeRoutePrimitives.FakeRewardItem { Key = book.Key, StackCount = book.StackCount };
                if (variant == "free_slot") route.RewardFreeSlots = 1;
                if (variant == "filled_last_slot" || hidden)
                {
                    route.PlayerInventory.Add(fitting);
                    route.RewardFreeSlots = variant == "hidden_partial" ? 1 : 0;
                }
                if (variant == "stack_remainder")
                {
                    book.StackCount--;
                    route.PlayerInventory.Add(new FakeRoutePrimitives.FakeRewardItem { Key = book.Key, StackCount = 1 });
                }
            };
            Func<WorldSnapshotDto> capture = () =>
            {
                var snap = route.CaptureSnapshot();
                snap.sceneMode = "reward";
                snap.inventoryFreeSlots = route.RewardFreeSlots;
                return snap;
            };
            int http;
            var result = RunRewardClaimOnFrames(route, capture, out http);
            string context = RewardReceiptDetails(variant, http, result);
            Assert(route.RewardClaimInvokeCount == (precheck ? 0 : 1), context);
            if (hidden)
            {
                string wire = Newtonsoft.Json.JsonConvert.SerializeObject(result);
                Assert(!wire.Contains(book.Key) && !wire.Contains(fitting.Key), "Hidden receipt identity: " + context);
                Assert(result.verification.provenFacts.Contains("delivered:unidentified"), "Keep delivery evidence.");
                if (variant == "hidden")
                    Assert(http == 200 && result.verification.provenFacts.Contains("remaining:unidentified"), context);
                else Assert(http == 500 && result.errorCode == "REWARD_CLAIM_PARTIAL", context);
                continue;
            }
            if (precheck)
            {
                Assert(http == 409 && result.errorCode == "INVENTORY_FULL" && result.status == CommandStatus.Rejected, context);
            }
            else if (variant == "currencies" || variant == "filled_last_slot" || variant == "stack_remainder")
            {
                Assert(http == 200 && result.ok && result.verification.evidenceType == "REWARD_PARTIAL_INVENTORY_FULL" &&
                    result.verification.provenFacts.Contains("gold_gain:166") &&
                    result.verification.provenFacts.Contains("soul_gain:4") &&
                    result.verification.provenFacts.Contains("time_money_gain:2") &&
                    result.verification.provenFacts.Contains("remaining:SkillBookCharacterx" + book.StackCount), context);
                if (variant == "filled_last_slot") Assert(result.verification.provenFacts.Contains("delivered:Item_Fitsx1"), context);
                if (variant == "stack_remainder") Assert(result.verification.provenFacts.Contains("delivered:SkillBookCharacterx1"), context);
            }
            else Assert(http == 500 && result.status == CommandStatus.OutcomeUnknown &&
                result.errorCode == "REWARD_CLAIM_PARTIAL", context);
        }
    }

    private static void Test_E005_RewardClaimAll_Valid()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeRoutePrimitives { RewardActive = true, Gold = 100, Soulstones = 2 };
            var potion = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Potion", IsCurrency = false, StackCount = 1 };
            var goldDrop = new FakeRoutePrimitives.FakeRewardItem { Key = "Gold", IsCurrency = true, GoldValue = 150 };
            rt.RewardItems.Add(potion);
            rt.RewardItems.Add(goldDrop);
            rt.OnRewardClaimAll = () =>
            {
                rt.PlayerInventory.Add(potion);
                rt.Gold += goldDrop.GoldValue;
                rt.TimeMoney++;
                rt.RewardItems.Clear();
                rt.RewardActive = false;
            };

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, routePrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 80);
            int code;
            var res = RunWorldCmd(exec, "reward_claim_all", new CommandPayload(), out code);
            Assert(code == 200 && res.ok && res.status == CommandStatus.Succeeded
                && res.verification.evidenceType == "REWARD_CLAIM_VERIFIED"
                && res.verification.lifecyclePhase == "REWARD_CLAIM_CONFIRMED",
                "valid reward_claim_all must succeed, got " + code + "/" + res.errorCode);
            Assert(rt.Gold == 250 && rt.PlayerInventory.Contains(potion) && !rt.RewardActive, "all rewards delivered & panel closed");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E003_RewardClaimAll_TimeMoney()
    {
        var cases = new[]
        {
            new { Name = "exact mixed reward", Delta = 2, HasSave = true, LoseSave = false, ReplaceSave = false, MissingItem = false, Open = false, Error = (string)null },
            new { Name = "missing credit", Delta = 0, HasSave = true, LoseSave = false, ReplaceSave = false, MissingItem = false, Open = false, Error = "REWARD_CLAIM_PARTIAL" },
            new { Name = "late unrelated credit", Delta = 0, HasSave = true, LoseSave = false, ReplaceSave = false, MissingItem = false, Open = false, Error = "REWARD_CLAIM_PARTIAL" },
            new { Name = "partial credit", Delta = 1, HasSave = true, LoseSave = false, ReplaceSave = false, MissingItem = false, Open = false, Error = "REWARD_CLAIM_PARTIAL" },
            new { Name = "excess credit", Delta = 3, HasSave = true, LoseSave = false, ReplaceSave = false, MissingItem = false, Open = false, Error = "REWARD_CLAIM_PARTIAL" },
            new { Name = "wrong item", Delta = 2, HasSave = true, LoseSave = false, ReplaceSave = false, MissingItem = true, Open = false, Error = "REWARD_CLAIM_PARTIAL" },
            new { Name = "open panel", Delta = 2, HasSave = true, LoseSave = false, ReplaceSave = false, MissingItem = false, Open = true, Error = "REWARD_CLAIM_PARTIAL" },
            new { Name = "missing before", Delta = 2, HasSave = false, LoseSave = false, ReplaceSave = false, MissingItem = false, Open = false, Error = "REWARD_TIME_MONEY_UNREADABLE" },
            new { Name = "missing after", Delta = 2, HasSave = true, LoseSave = true, ReplaceSave = false, MissingItem = false, Open = false, Error = "REWARD_CLAIM_UNVERIFIED" },
            new { Name = "different save", Delta = 2, HasSave = true, LoseSave = false, ReplaceSave = true, MissingItem = false, Open = false, Error = "REWARD_CLAIM_UNVERIFIED" }
        };
        foreach (var test in cases)
        {
            var rt = new FakeRoutePrimitives { RewardActive = true, TimeMoney = 342, Gold = 369, Soulstones = 0 };
            if (!test.HasSave) rt.TimeMoneySave = null;
            var potion = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Potion", StackCount = 1 };
            rt.RewardItems.Add(potion);
            string timeMoneyKey = GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney;
            for (int i = 0; i < 2; i++)
            {
                rt.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = timeMoneyKey, StackCount = 1 });
            }
            rt.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Gold", IsCurrency = true, StackCount = 194 });
            rt.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Soul", IsCurrency = true, StackCount = 3 });
            rt.OnRewardClaimAll = () =>
            {
                if (!test.MissingItem) rt.PlayerInventory.Add(potion);
                if (test.Delta == 0)
                {
                    rt.PlayerInventory.Add(new FakeRoutePrimitives.FakeRewardItem { Key = timeMoneyKey, StackCount = 2 });
                }
                rt.Gold += 194;
                rt.Soulstones += 3;
                rt.TimeMoney += test.Delta;
                rt.RewardItems.Clear();
                rt.RewardActive = test.Open;
                if (test.LoseSave) rt.TimeMoneySave = null;
                if (test.ReplaceSave) rt.TimeMoneySave = new object();
            };
            Func<WorldSnapshotDto> capture = () =>
            {
                if (test.Name == "late unrelated credit" && rt.RewardClaimInvokeCount > 0) rt.TimeMoney = 344;
                return rt.CaptureSnapshot();
            };
            int code;
            var res = RunRewardClaimOnFrames(rt, capture, out code);
            string context = RewardReceiptDetails(test.Name, code, res);
            Assert(rt.RewardClaimInvokeCount == (test.HasSave ? 1 : 0), context);
            Assert(res.errorCode == test.Error && res.ok == (test.Error == null),
                context + " expected " + (test.Error ?? "success"));
            if (test.Error == null)
            {
                Assert(code == 200 && res.status == CommandStatus.Succeeded
                    && res.verification.evidenceType == "REWARD_CLAIM_VERIFIED"
                    && res.verification.diffSummary.Contains("timeMoney=342->344(delta=2/2)"),
                    context + ": receipt must carry exact native balance delta");
            }
            else if (!test.HasSave)
            {
                Assert(code == 409 && res.status == CommandStatus.Rejected, context + ": rejected before native transfer");
            }
            else
            {
                Assert(code == 500 && res.status == CommandStatus.OutcomeUnknown && !res.verification.effectObserved,
                    context + ": native transfer cannot be certified");
            }
        }
    }

    private static void Test_E005_RewardClaimAll_Counterexamples()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Subcase A: Partial claim (inventory full -> 1 of 2 items remains in RewardInven) -> REWARD_CLAIM_PARTIAL!
            var rtPart = new FakeRoutePrimitives { RewardActive = true };
            var it1 = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_1" };
            var it2 = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_2" };
            rtPart.RewardItems.Add(it1);
            rtPart.RewardItems.Add(it2);
            rtPart.OnRewardClaimAll = () =>
            {
                rtPart.PlayerInventory.Add(it1);
                rtPart.RewardItems.Remove(it1);
                // it2 stays in RewardInven because inventory is full!
            };
            var execPart = new WorldActionExecutor(disp, () => rtPart.CaptureSnapshot(), null, routePrimitives: rtPart, settlePollMs: 10, settleMaxWaitMs: 80);
            int cPart;
            var rPart = RunWorldCmd(execPart, "reward_claim_all", new CommandPayload(), out cPart);
            Assert(cPart == 500 && !rPart.ok && rPart.status == CommandStatus.OutcomeUnknown && rPart.errorCode == "REWARD_CLAIM_PARTIAL",
                "partial reward claim must return 500 REWARD_CLAIM_PARTIAL, got " + cPart + "/" + rPart.errorCode);

            // Subcase B: Silent no-op + unrelated hash drift -> REWARD_CLAIM_UNVERIFIED!
            var rtNoOp = new FakeRoutePrimitives { RewardActive = true, InjectUnrelatedHashDrift = true };
            rtNoOp.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Stuck" });
            rtNoOp.OnRewardClaimAll = () => { /* nothing happens */ };
            var execNoOp = new WorldActionExecutor(disp, () => rtNoOp.CaptureSnapshot(), null, routePrimitives: rtNoOp, settlePollMs: 10, settleMaxWaitMs: 80);
            int cNoOp;
            var rNoOp = RunWorldCmd(execNoOp, "reward_claim_all", new CommandPayload(), out cNoOp);
            Assert(cNoOp == 500 && !rNoOp.ok && rNoOp.status == CommandStatus.OutcomeUnknown && rNoOp.errorCode == "REWARD_CLAIM_UNVERIFIED",
                "silent no-op reward claim with hash drift must return REWARD_CLAIM_UNVERIFIED, got " + cNoOp + "/" + rNoOp.errorCode);

            // Subcase C: A vanished item changes the source ledger and leaves delivery unknown.
            var rtVanish = new FakeRoutePrimitives { RewardActive = true };
            rtVanish.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Vanished" });
            rtVanish.OnRewardClaimAll = () => { rtVanish.RewardItems.Clear(); rtVanish.RewardActive = false; };
            var execVanish = new WorldActionExecutor(disp, () => rtVanish.CaptureSnapshot(), null, routePrimitives: rtVanish, settlePollMs: 10, settleMaxWaitMs: 80);
            int cVan;
            var rVan = RunWorldCmd(execVanish, "reward_claim_all", new CommandPayload(), out cVan);
            Assert(cVan == 500 && !rVan.ok && rVan.status == CommandStatus.OutcomeUnknown && rVan.errorCode == "REWARD_CLAIM_PARTIAL",
                "vanished reward items must NOT report SUCCEEDED, got " + cVan + "/" + rVan.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // ==================== Task NEON-E005-HF Counterexample Tests ====================

    private static void Test_E005HF_P0_1_ArkStartRun_GateAndLoading()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Subcase A: Non-Ark stage (Stage1_2, party=2, FieldSystem available) -> MUST reject 409 NOT_IN_ARK with 0 native calls!
            var rtNonArk = new FakeRoutePrimitives
            {
                UnitySceneName = "Field",
                HasArkCode = false,
                GameStarted = true,
                HasStageSystem = true,
                HasStageMap = true,
                InBattle = false,
                PartyCount = 2,
                FieldSystemAvailable = true,
                StageKey = "Stage1_2"
            };
            var execNonArk = new WorldActionExecutor(disp, () => rtNonArk.CaptureSnapshot(), null, routePrimitives: rtNonArk, settlePollMs: 10, settleMaxWaitMs: 80);
            int cNonArk;
            var rNonArk = RunWorldCmd(execNonArk, "ark_start_run", new CommandPayload(), out cNonArk);
            Assert(cNonArk == 409 && !rNonArk.ok && rNonArk.status == CommandStatus.Rejected && rNonArk.errorCode == "NOT_IN_ARK",
                "ark_start_run from non-Ark stage must reject 409 NOT_IN_ARK, got " + cNonArk + "/" + rNonArk.errorCode);
            Assert(rtNonArk.ArkStartInvokeCount == 0,
                "non-Ark ark_start_run must make ZERO native calls, got " + rtNonArk.ArkStartInvokeCount);

            // Also verify in-battle rejects with 409 CANNOT_START_RUN_IN_BATTLE and 0 native calls!
            var rtBattle = new FakeRoutePrimitives { UnitySceneName = "Field", HasArkCode = false, InBattle = true, PartyCount = 2, FieldSystemAvailable = true };
            var execBattle = new WorldActionExecutor(disp, () => rtBattle.CaptureSnapshot(), null, routePrimitives: rtBattle, settlePollMs: 10, settleMaxWaitMs: 80);
            int cBattle;
            var rBattle = RunWorldCmd(execBattle, "ark_start_run", new CommandPayload(), out cBattle);
            Assert(cBattle == 409 && !rBattle.ok && rBattle.errorCode == "CANNOT_START_RUN_IN_BATTLE" && rtBattle.ArkStartInvokeCount == 0,
                "in-battle ark_start_run must reject 409 CANNOT_START_RUN_IN_BATTLE with 0 calls");

            // Subcase B: Valid Ark start where field loading starts (StageSystem exists, Map==null) WITHOUT finished Stage1_1
            // MUST return 504 OUTCOME_UNKNOWN / ARK_START_LOADING_PENDING (lifecyclePhase=ARK_TRANSITION_STARTED), NEVER 200 Stage1_1!
            var rtLoad = new FakeRoutePrimitives { UnitySceneName = "Field", HasArkCode = true, PartyCount = 2, FieldSystemAvailable = true };
            rtLoad.OnArkStart = route =>
            {
                rtLoad.HasArkCode = false;
                rtLoad.HasStageSystem = true;
                rtLoad.HasStageMap = false; // still loading map!
                rtLoad.StageKey = "Stage1_1"; // even if StageData.Key is set before Map finishes!
            };
            var execLoad = new WorldActionExecutor(disp, () => rtLoad.CaptureSnapshot(), null, routePrimitives: rtLoad, settlePollMs: 15, settleMaxWaitMs: 80);
            int cLoad;
            var rLoad = RunWorldCmd(execLoad, "ark_start_run", new CommandPayload(), out cLoad);
            Assert(cLoad == 504 && !rLoad.ok && rLoad.status == CommandStatus.OutcomeUnknown && rLoad.errorCode == "ARK_START_LOADING_PENDING",
                "loading-only ark_start_run must return 504 OUTCOME_UNKNOWN/ARK_START_LOADING_PENDING, got " + cLoad + "/" + rLoad.status + "/" + rLoad.errorCode);
            Assert(rLoad.verification != null && !rLoad.verification.effectObserved
                && rLoad.verification.lifecyclePhase == "ARK_TRANSITION_STARTED",
                "loading-only must report lifecyclePhase=ARK_TRANSITION_STARTED and effectObserved=false");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E005HF_P0_2_RewardClaimAll_ExactMatch()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Subcase A (Shared E2E Parity Dataset with Python reconciliation test):
            // Reward contains Item_Potion (x1) + Gold (150) + Soul (2).
            // Panel closes after delivering Item_Potion + ONLY 1 gold + 0 soulstones -> MUST return 500 REWARD_CLAIM_PARTIAL!
            var rtPartialCurr = new FakeRoutePrimitives { RewardActive = true, Gold = 100, Soulstones = 2 };
            var potion = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Potion", IsCurrency = false, StackCount = 1 };
            var gold150 = new FakeRoutePrimitives.FakeRewardItem { Key = "Gold", IsCurrency = true, GoldValue = 150 };
            var soul2 = new FakeRoutePrimitives.FakeRewardItem { Key = "Soul", IsCurrency = true, SoulValue = 2 };
            rtPartialCurr.RewardItems.Add(potion);
            rtPartialCurr.RewardItems.Add(gold150);
            rtPartialCurr.RewardItems.Add(soul2);
            rtPartialCurr.OnRewardClaimAll = () =>
            {
                rtPartialCurr.PlayerInventory.Add(potion);
                rtPartialCurr.Gold += 1;       // Partial gold: +1 instead of +150!
                rtPartialCurr.Soulstones += 0; // Missing soulstones: +0 instead of +2!
                rtPartialCurr.RewardItems.Clear();
                rtPartialCurr.RewardActive = false;
            };
            var execPartialCurr = new WorldActionExecutor(disp, () => rtPartialCurr.CaptureSnapshot(), null, routePrimitives: rtPartialCurr, settlePollMs: 10, settleMaxWaitMs: 80);
            int cPart;
            var rPart = RunWorldCmd(execPartialCurr, "reward_claim_all", new CommandPayload(), out cPart);
            Assert(cPart == 500 && !rPart.ok && rPart.status == CommandStatus.OutcomeUnknown && rPart.errorCode == "REWARD_CLAIM_PARTIAL",
                "partial currency (+1/150 gold, +0/2 soul) must return 500 REWARD_CLAIM_PARTIAL, got " + cPart + "/" + rPart.status + "/" + rPart.errorCode);

            // Subcase B: Exact same dataset with FULL exact delivery (Item_Potion x1 + 150 gold + 2 soul) -> MUST succeed!
            var rtFull = new FakeRoutePrimitives { RewardActive = true, Gold = 100, Soulstones = 2 };
            var potionOk = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Potion", IsCurrency = false, StackCount = 1 };
            rtFull.RewardItems.Add(potionOk);
            rtFull.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Gold", IsCurrency = true, GoldValue = 150 });
            rtFull.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Soul", IsCurrency = true, SoulValue = 2 });
            rtFull.OnRewardClaimAll = () =>
            {
                rtFull.PlayerInventory.Add(potionOk);
                rtFull.Gold += 150;
                rtFull.Soulstones += 2;
                rtFull.RewardItems.Clear();
                rtFull.RewardActive = false;
            };
            var execFull = new WorldActionExecutor(disp, () => rtFull.CaptureSnapshot(), null, routePrimitives: rtFull, settlePollMs: 10, settleMaxWaitMs: 80);
            int cFull;
            var rFull = RunWorldCmd(execFull, "reward_claim_all", new CommandPayload(), out cFull);
            Assert(cFull == 200 && rFull.ok && rFull.verification.evidenceType == "REWARD_CLAIM_VERIFIED",
                "full exact delivery of potion+150g+2soul must succeed, got " + cFull + "/" + rFull.errorCode);

            // Subcase C: Swapped / unrelated item counterexample!
            // Reward has Item_Potion (x1). Panel closes and Item_Potion vanishes, while unrelated Item_Other (x1)
            // enters player inventory (global stack delta is +1, matching nonCurrencyTotalStack==1!) -> MUST return 500 REWARD_CLAIM_UNVERIFIED!
            var rtSwap = new FakeRoutePrimitives { RewardActive = true, Gold = 100, Soulstones = 2 };
            var targetPotion = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Potion", IsCurrency = false, StackCount = 1 };
            var unrelatedItem = new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Other", IsCurrency = false, StackCount = 1 };
            rtSwap.RewardItems.Add(targetPotion);
            rtSwap.OnRewardClaimAll = () =>
            {
                rtSwap.PlayerInventory.Add(unrelatedItem); // Wrong item key!
                rtSwap.RewardItems.Clear();
                rtSwap.RewardActive = false;
            };
            var execSwap = new WorldActionExecutor(disp, () => rtSwap.CaptureSnapshot(), null, routePrimitives: rtSwap, settlePollMs: 10, settleMaxWaitMs: 80);
            int cSwap;
            var rSwap = RunWorldCmd(execSwap, "reward_claim_all", new CommandPayload(), out cSwap);
            Assert(cSwap == 500 && !rSwap.ok && rSwap.status == CommandStatus.OutcomeUnknown && rSwap.errorCode == "REWARD_CLAIM_PARTIAL",
                "vanished target item + unrelated item with same total stack delta MUST NOT claim verified, got " + cSwap + "/" + rSwap.status + "/" + rSwap.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E005HF_P1_DialogueAdvance_TypewriterNoOp()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            string fullLine = "Hello World from Chrono Ark";
            int revealed = 3;
            var rt = new FakeRoutePrimitives
            {
                DialogueActive = true,
                Speaker = "Azar",
                MaxText = fullLine,
                CurrentText = fullLine.Substring(0, revealed),
                TextIndex = 0,
                NowPrinting = true,
                OnDialogueNext = () => { /* Silent no-op while typewriter continues printing! */ }
            };
            // On every ReadDialogueState poll, passive typewriter reveals 1 more character while NowPrinting stays true!
            rt.OnReadDialoguePoll = () =>
            {
                if (revealed < fullLine.Length - 1)
                {
                    revealed++;
                    rt.CurrentText = fullLine.Substring(0, revealed);
                    rt.TextIndex = revealed;
                }
            };

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, routePrimitives: rt, settlePollMs: 15, settleMaxWaitMs: 80);
            int code;
            var res = RunWorldCmd(exec, "dialogue_advance", new CommandPayload(), out code);
            Assert(code == 500 && !res.ok && res.status == CommandStatus.OutcomeUnknown && res.errorCode == "DIALOGUE_ADVANCE_UNVERIFIED",
                "passive typewriter MainText animation while NowPrinting stays true MUST NOT claim DIALOGUE_ADVANCED, got " + code + "/" + res.status + "/" + res.errorCode);
            Assert(revealed > 4, "confirm typewriter actually animated CurrentText across polls during settle");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    // ==================== Task NEON-E005-HF2 Historical Ark Parity & Reward Container Readability ====================

    private static void Test_E005HF2_ArkSceneParity()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // 1. Live-verified Field-Ark (Save3 Case 1 + historical e2e_complete_run.jsonl Step 11 L5):
            //    In real Chrono Ark "Field" scene, StageSystem.Awake() sets StageSystem.instance != null
            //    even in Ark hub (Map == null, stageKey == "")! Test BOTH HasStageSystem=true (live Field) and false!
            for (int hasSt = 0; hasSt < 2; hasSt++)
            {
                var rtStep11 = new FakeRoutePrimitives
                {
                    UnitySceneName = "Field",
                    HasArkCode = true,
                    GameStarted = false,
                    HasStageSystem = (hasSt == 1),
                    HasStageMap = false,
                    StageKey = "",
                    FieldSystemAvailable = true,
                    PartyCount = 0
                };
                string readerMode11;
                bool readerPub11 = WorldStateReader.DoesReaderPublishArkStartRun(rtStep11.BuildArkSceneInput(), out readerMode11);
                Assert(readerPub11 && readerMode11 == "ark",
                    "Reader MUST recognize live Field-Ark even when StageSystem.instance!=null (Map==null), hasSt=" + hasSt);

                rtStep11.OnArkStart = route =>
                {
                    Assert(route == WorldActionExecutor.ArkStartRoute.ArkCode_GoArk, "step 11 must invoke ArkCode.GoArk");
                    rtStep11.CharSelectOpen = true;
                };
                var execStep11 = new WorldActionExecutor(disp, () => rtStep11.CaptureSnapshot(), null, routePrimitives: rtStep11, settlePollMs: 10, settleMaxWaitMs: 80);
                int c11;
                var r11 = RunWorldCmd(execStep11, "ark_start_run", new CommandPayload(), out c11);
                Assert(c11 == 200 && r11.ok && rtStep11.ArkStartInvokeCount == 1,
                    "Executor MUST admit live Field-Ark (hasSt=" + hasSt + "), got " + c11 + "/" + r11.errorCode);
            }

            // 2. Historical e2e_complete_run.jsonl Step 16 (L10) with live StageSystem singleton (Map==null, stageKey==""):
            //    sceneMode="ark", unitySceneName="Field", stageKey="", party=2 -> StageStart("Stage1_1") -> overworld!
            //    Test BOTH with ArkCode active AND with ArkCode null + GameStarted=true!
            for (int variant = 0; variant < 2; variant++)
            {
                var rtStep16 = new FakeRoutePrimitives
                {
                    UnitySceneName = "Field",
                    HasArkCode = (variant == 0),
                    GameStarted = true,
                    HasStageSystem = true,
                    HasStageMap = false,
                    StageKey = "",
                    FieldSystemAvailable = true,
                    PartyCount = 2
                };
                string readerMode16;
                bool readerPub16 = WorldStateReader.DoesReaderPublishArkStartRun(rtStep16.BuildArkSceneInput(), out readerMode16);
                Assert(readerPub16 && readerMode16 == "ark",
                    "Reader MUST recognize historical step 16 Field-Ark with StageSystem singleton variant=" + variant);

                rtStep16.OnArkStart = route =>
                {
                    Assert(route == WorldActionExecutor.ArkStartRoute.StageStart_1_1, "step 16 must invoke StageStart(Stage1_1)");
                    rtStep16.HasArkCode = false;
                    rtStep16.HasStageSystem = true;
                    rtStep16.HasStageMap = true;
                    rtStep16.StageKey = "Stage1_1";
                };
                var execStep16 = new WorldActionExecutor(disp, () => rtStep16.CaptureSnapshot(), null, routePrimitives: rtStep16, settlePollMs: 10, settleMaxWaitMs: 80);
                int c16;
                var r16 = RunWorldCmd(execStep16, "ark_start_run", new CommandPayload(), out c16);
                Assert(c16 == 200 && r16.ok && r16.verification.lifecyclePhase == "ARK_START_STAGE1_1_ENTERED" && rtStep16.ArkStartInvokeCount == 1,
                    "Executor MUST admit historical step 16 Field-Ark variant=" + variant + ", got " + c16 + "/" + r16.errorCode);
            }

            // 3. Field loading (initial Field load where StageSystem.Awake already ran without ArkCode/GameStarted,
            //    AND mid-stage load with non-empty StageKey & Map==null): BOTH Reader AND Executor MUST reject!
            var rtFieldLoadA = new FakeRoutePrimitives
            {
                UnitySceneName = "Field",
                HasArkCode = false,
                GameStarted = false,
                HasStageSystem = true,
                HasStageMap = false,
                StageKey = "",
                FieldSystemAvailable = true,
                PartyCount = 2
            };
            string modeLoadA;
            bool pubLoadA = WorldStateReader.DoesReaderPublishArkStartRun(rtFieldLoadA.BuildArkSceneInput(), out modeLoadA);
            Assert(!pubLoadA && modeLoadA == "field_loading", "Reader must classify initial Field load as field_loading (no ark_start_run)");
            var execLoadA = new WorldActionExecutor(disp, () => rtFieldLoadA.CaptureSnapshot(), null, routePrimitives: rtFieldLoadA, settlePollMs: 10, settleMaxWaitMs: 80);
            int cLoadA;
            var rLoadA = RunWorldCmd(execLoadA, "ark_start_run", new CommandPayload(), out cLoadA);
            Assert(cLoadA == 409 && !rLoadA.ok && rLoadA.errorCode == "NOT_IN_ARK" && rtFieldLoadA.ArkStartInvokeCount == 0,
                "Executor must reject initial Field loading with 409 NOT_IN_ARK and 0 native calls, got " + cLoadA + "/" + rLoadA.errorCode);

            var rtFieldLoadB = new FakeRoutePrimitives
            {
                UnitySceneName = "Field",
                HasArkCode = false,
                GameStarted = true,
                HasStageSystem = true,
                HasStageMap = false,
                StageKey = "Stage1_1",
                FieldSystemAvailable = true,
                PartyCount = 2
            };
            string modeLoadB;
            bool pubLoadB = WorldStateReader.DoesReaderPublishArkStartRun(rtFieldLoadB.BuildArkSceneInput(), out modeLoadB);
            Assert(!pubLoadB && modeLoadB == "field_loading", "Reader must classify StageSystem-without-Map as field_loading");
            var execLoadB = new WorldActionExecutor(disp, () => rtFieldLoadB.CaptureSnapshot(), null, routePrimitives: rtFieldLoadB, settlePollMs: 10, settleMaxWaitMs: 80);
            int cLoadB;
            var rLoadB = RunWorldCmd(execLoadB, "ark_start_run", new CommandPayload(), out cLoadB);
            Assert(cLoadB == 409 && !rLoadB.ok && rLoadB.errorCode == "NOT_IN_ARK" && rtFieldLoadB.ArkStartInvokeCount == 0,
                "Executor must reject mid-stage loading with 409 NOT_IN_ARK and 0 native calls");

            // 4. Active non-Ark stage (Stage1_2): BOTH Reader AND Executor MUST reject!
            var rtStage12 = new FakeRoutePrimitives
            {
                UnitySceneName = "Field",
                HasArkCode = false,
                GameStarted = true,
                HasStageSystem = true,
                HasStageMap = true,
                StageKey = "Stage1_2",
                FieldSystemAvailable = true,
                PartyCount = 2
            };
            string modeStage12;
            bool pubStage12 = WorldStateReader.DoesReaderPublishArkStartRun(rtStage12.BuildArkSceneInput(), out modeStage12);
            Assert(!pubStage12 && modeStage12 == "overworld", "Reader must classify Stage1_2 as overworld (no ark_start_run)");
            var execStage12 = new WorldActionExecutor(disp, () => rtStage12.CaptureSnapshot(), null, routePrimitives: rtStage12, settlePollMs: 10, settleMaxWaitMs: 80);
            int cS12;
            var rS12 = RunWorldCmd(execStage12, "ark_start_run", new CommandPayload(), out cS12);
            Assert(cS12 == 409 && !rS12.ok && rS12.errorCode == "NOT_IN_ARK" && rtStage12.ArkStartInvokeCount == 0,
                "Executor must reject Stage1_2 with 409 NOT_IN_ARK and 0 native calls");

            // 5. Non-direct branch (ArkCode_GoArk) unexpectedly landing in Stage1_2 (NOT Stage1_1 and NOT Ark UI):
            //    MUST NOT return 200 SUCCEEDED (aligned with Python ark_start_run schema)!
            var rtWrongStage = new FakeRoutePrimitives
            {
                UnitySceneName = "Field",
                HasArkCode = true,
                PartyCount = 0,
                FieldSystemAvailable = true
            };
            rtWrongStage.OnArkStart = route =>
            {
                rtWrongStage.HasArkCode = false;
                rtWrongStage.HasStageSystem = true;
                rtWrongStage.HasStageMap = true;
                rtWrongStage.StageKey = "Stage1_2"; // unexpected non-Stage1_1 stage!
            };
            var execWrong = new WorldActionExecutor(disp, () => rtWrongStage.CaptureSnapshot(), null, routePrimitives: rtWrongStage, settlePollMs: 10, settleMaxWaitMs: 80);
            int cWrong;
            var rWrong = RunWorldCmd(execWrong, "ark_start_run", new CommandPayload(), out cWrong);
            Assert(cWrong != 200 && !rWrong.ok && rWrong.status == CommandStatus.OutcomeUnknown,
                "non-direct ark_start_run landing in Stage1_2 must NOT report 200 SUCCEEDED, got " + cWrong + "/" + rWrong.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E005HF2_RewardReadability()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Subcase A: Active RewardInven with unreadable container (MyInven == null or InventoryItems == null)
            // MUST reject 409 REWARD_CONTAINER_UNREADABLE with ZERO calls to InvokeRewardClaimAllRaw (no ToInventory / Delete)!
            var rtUnreadable = new FakeRoutePrimitives
            {
                RewardActive = true,
                RewardContainerReadable = false,
                RewardReadError = "RewardInven.MyInven is null"
            };
            rtUnreadable.OnRewardClaimAll = () =>
            {
                rtUnreadable.RewardActive = false; // would have deleted the panel if invoked!
            };
            var execUnreadable = new WorldActionExecutor(disp, () => rtUnreadable.CaptureSnapshot(), null, routePrimitives: rtUnreadable, settlePollMs: 10, settleMaxWaitMs: 80);
            int cUnr;
            var rUnr = RunWorldCmd(execUnreadable, "reward_claim_all", new CommandPayload(), out cUnr);
            Assert(cUnr == 409 && !rUnr.ok && rUnr.status == CommandStatus.Rejected && rUnr.errorCode == "REWARD_CONTAINER_UNREADABLE",
                "unreadable reward container must reject 409 REWARD_CONTAINER_UNREADABLE, got " + cUnr + "/" + rUnr.errorCode);
            Assert(rtUnreadable.RewardClaimInvokeCount == 0 && rtUnreadable.RewardActive,
                "unreadable reward container must make ZERO calls to ToInventory/Delete and leave panel untouched");

            // Subcase B: Readable AND genuinely empty reward panel -> closes cleanly -> 200 SUCCEEDED!
            var rtEmptyOk = new FakeRoutePrimitives
            {
                RewardActive = true,
                RewardContainerReadable = true
            };
            rtEmptyOk.OnRewardClaimAll = () => { rtEmptyOk.RewardActive = false; };
            var execEmptyOk = new WorldActionExecutor(disp, () => rtEmptyOk.CaptureSnapshot(), null, routePrimitives: rtEmptyOk, settlePollMs: 10, settleMaxWaitMs: 80);
            int cEmp;
            var rEmp = RunWorldCmd(execEmptyOk, "reward_claim_all", new CommandPayload(), out cEmp);
            Assert(cEmp == 200 && rEmp.ok && rEmp.verification.evidenceType == "REWARD_CLAIM_VERIFIED" && rtEmptyOk.RewardClaimInvokeCount == 1,
                "readable empty reward panel closing cleanly must succeed, got " + cEmp + "/" + rEmp.errorCode);

            // Subcase C: Readable before claim, becomes unreadable while STILL active after claim -> MUST NOT claim verified!
            var rtAfterUnr = new FakeRoutePrimitives
            {
                RewardActive = true,
                RewardContainerReadable = true
            };
            rtAfterUnr.RewardItems.Add(new FakeRoutePrimitives.FakeRewardItem { Key = "Item_Potion", StackCount = 1 });
            rtAfterUnr.OnRewardClaimAll = () =>
            {
                rtAfterUnr.RewardContainerReadable = false;
                rtAfterUnr.RewardReadError = "InventoryItems became null after ToInventory";
            };
            var execAfterUnr = new WorldActionExecutor(disp, () => rtAfterUnr.CaptureSnapshot(), null, routePrimitives: rtAfterUnr, settlePollMs: 10, settleMaxWaitMs: 80);
            int cAft;
            var rAft = RunWorldCmd(execAfterUnr, "reward_claim_all", new CommandPayload(), out cAft);
            Assert(cAft == 500 && !rAft.ok && rAft.status == CommandStatus.OutcomeUnknown && rAft.errorCode == "REWARD_CLAIM_UNVERIFIED",
                "active panel becoming unreadable after claim must return 500 REWARD_CLAIM_UNVERIFIED, got " + cAft + "/" + rAft.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private sealed class FakePartyMp : WorldActionExecutor.INativePartyMpPrimitives
    {
        internal object Run = new object();
        internal PartyMpStateDto Start = new PartyMpStateDto { soulstones = 3, upgradeCount = 1, effectiveAp = 7 };
        internal PartyMpStateDto End;
        internal int Calls;
        internal bool Unavailable;
        internal bool Raise;
        internal bool SwitchRun;
        internal int? Cost = 3;

        public object ResolveButtonOwner() { return Unavailable ? null : this; }
        public object CurrentRun() { return Run; }
        public PartyMpStateDto ReadState(object run) { return Calls == 0 ? Start : End; }
        public int? ReadCost(int upgradeCount) { return Cost; }
        public void Invoke(object owner)
        {
            Calls++;
            if (SwitchRun) Run = new object();
            if (Raise) throw new InvalidOperationException("simulated native exception");
        }
    }

    private static void Test_KT002_PartyMpNativeReceipt()
    {
        var native = new FakePartyMp
        {
            End = new PartyMpStateDto { soulstones = 0, upgradeCount = 2, effectiveAp = 8 }
        };
        int status;
        var result = ExecutePartyMpTest(native, out status);
        var evidence = result.verification.partyMp;
        Assert(status == 200 && result.ok && result.commandType == "char_stat_upgrade_mp"
            && result.verification.effectObserved && evidence.outcome == "CONFIRMED_APPLIED"
            && evidence.targetScope == "current_run_party" && evidence.expectedCost == 3
            && evidence.before.effectiveAp == 7 && evidence.after.effectiveAp == 8
            && native.Calls == 1, "exact party AP, purchase count and cost must all be observed");
        var cloned = result.Clone();
        cloned.verification.partyMp.after.effectiveAp = 99;
        Assert(evidence.after.effectiveAp == 8, "history receipt must be isolated from caller mutation");
    }

    private static void Test_KT002_PartyMpCounterexamples()
    {
        int status;
        var noOp = new FakePartyMp { End = new PartyMpStateDto { soulstones = 3, upgradeCount = 1, effectiveAp = 7 } };
        var result = ExecutePartyMpTest(noOp, out status);
        Assert(status == 409 && result.status == CommandStatus.Failed
            && result.verification.partyMp.outcome == "CONFIRMED_NOT_APPLIED",
            "world snapshot changes (including unrelated characters) cannot promote a native no-op");

        foreach (var after in new[]
        {
            new PartyMpStateDto { soulstones = 0, upgradeCount = 1, effectiveAp = 7 },
            new PartyMpStateDto { soulstones = 0, upgradeCount = 2, effectiveAp = 7 },
            new PartyMpStateDto { soulstones = 1, upgradeCount = 2, effectiveAp = 8 },
            new PartyMpStateDto { soulstones = 0, upgradeCount = 2, effectiveAp = 9 }
        })
        {
            result = ExecutePartyMpTest(new FakePartyMp { End = after }, out status);
            Assert(status == 500 && !result.ok && result.verification.partyMp.outcome == "CONFIRMED_PARTIAL_EFFECT",
                "wrong or incomplete native delta must be recorded as partial");
        }

        var stale = new FakePartyMp();
        stale.End = stale.Start;
        foreach (var native in new[]
        {
            new FakePartyMp(), stale,
            new FakePartyMp { SwitchRun = true, End = new PartyMpStateDto { soulstones = 0, upgradeCount = 2, effectiveAp = 8 } },
            new FakePartyMp { Raise = true, End = new PartyMpStateDto { soulstones = 0, upgradeCount = 2, effectiveAp = 8 } }
        })
        {
            result = ExecutePartyMpTest(native, out status);
            Assert(status == 500 && !result.ok && result.verification.partyMp.outcome == "UNKNOWN",
                "unreadable, stale, wrong-run or exceptional execution must remain unknown");
        }

        foreach (var native in new[] { new FakePartyMp { Unavailable = true }, new FakePartyMp { Cost = 4 }, new FakePartyMp { Cost = null } })
        {
            result = ExecutePartyMpTest(native, out status);
            Assert(status == 409 && native.Calls == 0, "precondition failure must prevent native call");
        }
        var capped = new FakePartyMp();
        capped.Start.upgradeCount = 5;
        result = ExecutePartyMpTest(capped, out status);
        Assert(status == 409 && capped.Calls == 0, "cap must prevent native call");
        var wrongTarget = new FakePartyMp();
        result = ExecutePartyMpTest(wrongTarget, out status, payload: new CommandPayload { characterKey = "Hein" });
        Assert(status == 409 && result.errorCode == "PARTY_MP_TARGET_MISMATCH" && wrongTarget.Calls == 0,
            "a request for an individual character must not spend party resources");
        var mismatched = new FakePartyMp();
        result = ExecutePartyMpTest(mismatched, out status, "stale");
        Assert(status == 409 && result.errorCode == "STALE_STATE" && mismatched.Calls == 0, "stale state hash must prevent native call");
    }

    private static CommandResultDto ExecutePartyMpTest(FakePartyMp native, out int status, string expectedHash = null,
        CommandPayload payload = null)
    {
        var dispatcher = new MainThreadDispatcher();
        using (var stop = new ManualResetEventSlim(false))
        {
            var worker = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(5); } });
            worker.Start();
            try
            {
                long sequence = 0;
                var exec = new WorldActionExecutor(dispatcher, () =>
                {
                    sequence++;
                    return new WorldSnapshotDto { sequence = sequence, stateHash = "valid" + sequence, sceneMode = "char_stat" };
                }, null, partyMpPrimitives: native);
                return RunWorldCmd(exec, "char_stat_upgrade_mp", payload, out status, expectedStateHash: expectedHash);
            }
            finally { stop.Set(); worker.Join(1000); }
        }
    }

    private static void Test_KT002_PartyMpCommandExecutorPipelineAndHistoryFallback()
    {
        // 1. Normal pipeline via CommandExecutor + WorldActionExecutor (with frame settlement):
        //    validation -> execution -> verification -> classification -> history & idempotency.
        {
            var disp = new MainThreadDispatcher();
            var hist = new CommandHistoryStore(null);
            long seq = 0;
            long now = 0;
            var native = new FakePartyMp
            {
                End = new PartyMpStateDto { soulstones = 0, upgradeCount = 2, effectiveAp = 8 }
            };
            var world = new WorldActionExecutor(
                disp,
                () =>
                {
                    long s = Interlocked.Increment(ref seq);
                    return new WorldSnapshotDto
                    {
                        sessionId = "mp-sess",
                        sequence = s,
                        stateHash = "mp-hash-" + s,
                        sceneMode = "char_stat"
                    };
                },
                null,
                partyMpPrimitives: native,
                frameClock: () => Interlocked.Read(ref now));
            var exec = new CommandExecutor(disp, null, null, null, hist, (ms, fr) => null, null, worldExecutor: world);

            var req = new CommandRequest
            {
                protocolVersion = BridgeProtocol.ProtocolVersion,
                commandId = "mp-pipe-ok",
                commandType = "char_stat_upgrade_mp",
                expectedStateHash = "mp-hash-1",
                payload = new CommandPayload(),
                timeoutMs = 2000
            };

            int http1 = 0;
            CommandResultDto res1 = null;
            var worker = new Thread(() => { res1 = exec.Execute(req, CancellationToken.None, out http1); }) { IsBackground = true };
            worker.Start();
            Assert(SpinWait.SpinUntil(() => world.HasQueuedFrameSettlement, 3000), "char_stat_upgrade_mp should enter frame queue");
            world.StepFrameSettlement(1);
            Interlocked.Exchange(ref now, 20);
            world.StepFrameSettlement(2);
            Assert(worker.Join(3000) && res1 != null, "framed char_stat_upgrade_mp must complete");
            Assert(http1 == 200 && res1.ok && res1.status == CommandStatus.Succeeded
                && res1.executionStage == ExecutionStage.Completed
                && res1.verification != null && res1.verification.effectObserved
                && res1.verification.evidenceType == "PARTY_MP_NATIVE_STATE"
                && res1.verification.lifecyclePhase == "PARTY_MP_CHECKED"
                && res1.verification.partyMp != null && res1.verification.partyMp.outcome == "CONFIRMED_APPLIED"
                && native.Calls == 1,
                "framed pipeline must confirm applied party MP upgrade");

            // History lookup returns identical verified receipt.
            CommandResultDto stored;
            int histHttp;
            ErrorResponseDto histErr;
            Assert(exec.TryGetCommandResult("mp-pipe-ok", out stored, out histHttp, out histErr) && histHttp == 200
                && stored.ok && stored.status == CommandStatus.Succeeded
                && stored.verification != null && stored.verification.partyMp != null
                && stored.verification.partyMp.outcome == "CONFIRMED_APPLIED",
                "history must persist verified partyMp receipt");

            // Replay with identical request returns cached duplicate without re-invoking native action.
            int httpDup;
            CommandResultDto dup = exec.Execute(req, CancellationToken.None, out httpDup);
            Assert(httpDup == 200 && dup.duplicate && dup.ok && dup.status == CommandStatus.Succeeded
                && native.Calls == 1,
                "idempotent replay must not re-execute native MP upgrade");

            // Replay with same commandId and different payload rejects with IDEMPOTENCY_KEY_CONFLICT.
            int httpConflict;
            CommandResultDto conflict = exec.Execute(new CommandRequest
            {
                protocolVersion = BridgeProtocol.ProtocolVersion,
                commandId = "mp-pipe-ok",
                commandType = "char_stat_upgrade_mp",
                expectedStateHash = "mp-hash-2",
                payload = new CommandPayload()
            }, CancellationToken.None, out httpConflict);
            Assert(httpConflict == 409 && !conflict.ok && conflict.errorCode == "IDEMPOTENCY_KEY_CONFLICT"
                && native.Calls == 1,
                "reused commandId with different state binding must conflict");
        }

        // 2. History Upsert failure on post-trigger outcomes (CONFIRMED_APPLIED, CONFIRMED_NOT_APPLIED,
        //    CONFIRMED_PARTIAL_EFFECT) must fail closed consistently across POST, replay, and GET /result.
        var fallbackCases = new[]
        {
            new { Id = "mp-fb-applied", ExpectedHttp = 200, End = new PartyMpStateDto { soulstones = 0, upgradeCount = 2, effectiveAp = 8 } },
            new { Id = "mp-fb-not-applied", ExpectedHttp = 409, End = new PartyMpStateDto { soulstones = 3, upgradeCount = 1, effectiveAp = 7 } },
            new { Id = "mp-fb-partial", ExpectedHttp = 500, End = new PartyMpStateDto { soulstones = 0, upgradeCount = 1, effectiveAp = 7 } }
        };
        foreach (var item in fallbackCases)
        {
            var disp = new MainThreadDispatcher();
            var hist = new CommandHistoryStore(null);
            hist.CloneOverride = dto =>
            {
                if (dto.verification != null) throw new InvalidOperationException("simulated settlement clone fault");
                return dto.Clone();
            };
            using (var stop = new ManualResetEventSlim(false))
            {
                var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
                mainThread.Start();
                try
                {
                    long seq = 0;
                    var native = new FakePartyMp { End = item.End };
                    var world = new WorldActionExecutor(disp, () =>
                    {
                        seq++;
                        return new WorldSnapshotDto { sessionId = "mp-sess", sequence = seq, stateHash = "valid" + seq, sceneMode = "char_stat" };
                    }, null, partyMpPrimitives: native);
                    var exec = new CommandExecutor(disp, null, null, null, hist, (ms, fr) => null, null, worldExecutor: world);

                    var req = new CommandRequest
                    {
                        protocolVersion = BridgeProtocol.ProtocolVersion,
                        commandId = item.Id,
                        commandType = "char_stat_upgrade_mp",
                        expectedStateHash = "valid1",
                        payload = new CommandPayload()
                    };

                    int postHttp;
                    CommandResultDto postRes = exec.Execute(req, CancellationToken.None, out postHttp);
                    Assert(postHttp == item.ExpectedHttp && !postRes.ok
                        && postRes.status == CommandStatus.OutcomeUnknown
                        && postRes.errorCode == "SETTLEMENT_HISTORY_UNAVAILABLE"
                        && postRes.executionStage == ExecutionStage.SideEffectPossible
                        && native.Calls == 1,
                        "POST must degrade to SETTLEMENT_HISTORY_UNAVAILABLE when partyMp evidence cannot be persisted: " + item.Id);

                    int dupHttp;
                    CommandResultDto dupRes = exec.Execute(req, CancellationToken.None, out dupHttp);
                    Assert(dupHttp == 200 && dupRes.duplicate && !dupRes.ok
                        && dupRes.status == CommandStatus.OutcomeUnknown
                        && dupRes.errorCode == "SETTLEMENT_HISTORY_UNAVAILABLE"
                        && dupRes.executionStage == ExecutionStage.SideEffectPossible
                        && native.Calls == 1,
                        "duplicate POST must preserve SETTLEMENT_HISTORY_UNAVAILABLE without re-execution: " + item.Id);

                    CommandResultDto stored;
                    int histHttp;
                    ErrorResponseDto histErr;
                    Assert(exec.TryGetCommandResult(item.Id, out stored, out histHttp, out histErr)
                        && histHttp == 200 && !stored.ok
                        && stored.status == CommandStatus.OutcomeUnknown
                        && stored.errorCode == "SETTLEMENT_HISTORY_UNAVAILABLE"
                        && stored.executionStage == ExecutionStage.SideEffectPossible,
                        "GET /result must match POST and report SETTLEMENT_HISTORY_UNAVAILABLE: " + item.Id);
                }
                finally
                {
                    stop.Set();
                    mainThread.Join(1000);
                }
            }
        }

        // 3. Pre-execution rejection with minimal fallback (e.g. worldSnapshot clone fault) MUST preserve REJECTED
        //    and MUST NOT falsely degrade to SETTLEMENT_HISTORY_UNAVAILABLE.
        {
            var disp = new MainThreadDispatcher();
            var hist = new CommandHistoryStore(null);
            hist.CloneOverride = dto =>
            {
                if (dto.worldSnapshot != null) throw new InvalidOperationException("simulated worldSnapshot clone fault");
                return dto.Clone();
            };
            using (var stop = new ManualResetEventSlim(false))
            {
                var mainThread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
                mainThread.Start();
                try
                {
                    long seq = 0;
                    var native = new FakePartyMp { End = new PartyMpStateDto { soulstones = 0, upgradeCount = 2, effectiveAp = 8 } };
                    var world = new WorldActionExecutor(disp, () =>
                    {
                        seq++;
                        return new WorldSnapshotDto { sessionId = "mp-sess", sequence = seq, stateHash = "valid" + seq, sceneMode = "char_stat" };
                    }, null, partyMpPrimitives: native);
                    var exec = new CommandExecutor(disp, null, null, null, hist, (ms, fr) => null, null, worldExecutor: world);

                    var req = new CommandRequest
                    {
                        protocolVersion = BridgeProtocol.ProtocolVersion,
                        commandId = "mp-fb-reject",
                        commandType = "char_stat_upgrade_mp",
                        expectedStateHash = "stale-hash",
                        payload = new CommandPayload()
                    };

                    int postHttp;
                    CommandResultDto postRes = exec.Execute(req, CancellationToken.None, out postHttp);
                    Assert(postHttp == 409 && !postRes.ok
                        && postRes.status == CommandStatus.Rejected
                        && postRes.errorCode == "STALE_STATE"
                        && postRes.executionStage == ExecutionStage.Validating
                        && native.Calls == 0,
                        "pre-execution rejection must preserve REJECTED/STALE_STATE and avoid native invocation");

                    CommandResultDto stored;
                    int histHttp;
                    ErrorResponseDto histErr;
                    Assert(exec.TryGetCommandResult("mp-fb-reject", out stored, out histHttp, out histErr)
                        && histHttp == 200 && !stored.ok
                        && stored.status == CommandStatus.Rejected
                        && stored.errorCode == "STALE_STATE"
                        && stored.executionStage == ExecutionStage.Validating,
                        "GET /result must preserve pre-execution REJECTED/STALE_STATE");
                }
                finally
                {
                    stop.Set();
                    mainThread.Join(1000);
                }
            }
        }
    }

    // ==================== Task NEON-E006: pre_run_toggle_char Postconditions & Counterexamples ====================

    private static FakeRoutePrimitives MakePreRunFake()
    {
        var rt = new FakeRoutePrimitives { PreRunActive = true, PreRunButtonsReadable = true };
        rt.PreRunChars.Add(new FakeRoutePrimitives.FakePreRunChar { Index = 0, Key = "Hein", Locked = false, Selected = false });
        rt.PreRunChars.Add(new FakeRoutePrimitives.FakePreRunChar { Index = 1, Key = "Joey", Locked = false, Selected = false });
        rt.PreRunChars.Add(new FakeRoutePrimitives.FakePreRunChar { Index = 2, Key = "Sizz", Locked = false, Selected = false });
        rt.PreRunChars.Add(new FakeRoutePrimitives.FakePreRunChar { Index = 3, Key = "Trisha", Locked = true, Selected = false });
        return rt;
    }

    private static void Test_E006_PreRunToggleChar_Valid()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = MakePreRunFake();
            rt.OnPreRunToggle = entry =>
            {
                var ch = (FakeRoutePrimitives.FakePreRunChar)entry.nativeButton;
                ch.Selected = !ch.Selected;
            };
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, routePrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 80);

            // 1) Select Hein (false -> true, selectedCount 0 -> 1, Joey/Sizz/Trisha remain false)
            int cSel;
            var rSel = RunWorldCmd(exec, "pre_run_toggle_char", new CommandPayload { charIndex = 0, characterKey = "Hein" }, out cSel);
            Assert(cSel == 200 && rSel.ok && rSel.status == CommandStatus.Succeeded
                && rSel.verification.evidenceType == "PRE_RUN_CHAR_TOGGLED"
                && rSel.verification.lifecyclePhase == "PRE_RUN_TOGGLE_CONFIRMED",
                "valid select Hein must return 200 PRE_RUN_CHAR_TOGGLED, got " + cSel + "/" + rSel.errorCode);
            Assert(rt.PreRunChars[0].Selected && !rt.PreRunChars[1].Selected && !rt.PreRunChars[2].Selected && !rt.PreRunChars[3].Selected,
                "only Hein should be selected");

            // 2) Deselect Hein (true -> false, selectedCount 1 -> 0, others unchanged)
            int cDesel;
            var rDesel = RunWorldCmd(exec, "pre_run_toggle_char", new CommandPayload { charIndex = 0, characterKey = "Hein" }, out cDesel);
            Assert(cDesel == 200 && rDesel.ok && rDesel.verification.evidenceType == "PRE_RUN_CHAR_TOGGLED",
                "valid deselect Hein must return 200 PRE_RUN_CHAR_TOGGLED, got " + cDesel + "/" + rDesel.errorCode);
            Assert(!rt.PreRunChars[0].Selected, "Hein should be deselected");

            // 3) Pre-invocation guard: charIndex/characterKey mismatch (list reordered!) -> 409 CHAR_SELECT_TARGET_MISMATCH, 0 clicks!
            int callsBefore = rt.PreRunToggleInvokeCount;
            int cMis;
            var rMis = RunWorldCmd(exec, "pre_run_toggle_char", new CommandPayload { charIndex = 0, characterKey = "Joey" }, out cMis);
            Assert(cMis == 409 && !rMis.ok && rMis.errorCode == "CHAR_SELECT_TARGET_MISMATCH" && rt.PreRunToggleInvokeCount == callsBefore,
                "charIndex/characterKey mismatch must reject 409 with 0 native clicks, got " + cMis + "/" + rMis.errorCode);

            // 4) Pre-invocation guard: locked character -> 409 CHARACTER_LOCKED, 0 clicks!
            int cLock;
            var rLock = RunWorldCmd(exec, "pre_run_toggle_char", new CommandPayload { charIndex = 3, characterKey = "Trisha" }, out cLock);
            Assert(cLock == 409 && !rLock.ok && rLock.errorCode == "CHARACTER_LOCKED" && rt.PreRunToggleInvokeCount == callsBefore,
                "locked character must reject 409 CHARACTER_LOCKED with 0 clicks");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_E006_PreRunToggleChar_Counterexamples()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            // Subcase A: Silent no-op + unrelated snapshot hash drift -> MUST return 500 PRE_RUN_TOGGLE_UNVERIFIED!
            var rtNoOp = MakePreRunFake();
            rtNoOp.InjectUnrelatedHashDrift = true;
            rtNoOp.OnPreRunToggle = _ => { /* Click returns without changing any character! */ };
            var execNoOp = new WorldActionExecutor(disp, () => rtNoOp.CaptureSnapshot(), null, routePrimitives: rtNoOp, settlePollMs: 15, settleMaxWaitMs: 250);
            int cNoOp;
            var rNoOp = RunWorldCmd(execNoOp, "pre_run_toggle_char", new CommandPayload { charIndex = 0, characterKey = "Hein" }, out cNoOp);
            Assert(cNoOp == 500 && !rNoOp.ok && rNoOp.status == CommandStatus.OutcomeUnknown && rNoOp.errorCode == "PRE_RUN_TOGGLE_UNVERIFIED",
                "silent no-op with unrelated hash drift must return 500 PRE_RUN_TOGGLE_UNVERIFIED, got " + cNoOp + "/" + rNoOp.errorCode);
            Assert(rNoOp.verification != null && rNoOp.verification.beforeStateHash != rNoOp.verification.afterStateHash,
                "confirm unrelated hash changed yet toggle refused to claim Completed");

            // Subcase B: selectedCount increases 0 -> 1, BUT WRONG CHARACTER (Joey instead of Hein) becomes selected!
            // MUST return 500 OUTCOME_UNKNOWN / PRE_RUN_TOGGLE_MISMATCH!
            var rtWrong = MakePreRunFake();
            rtWrong.OnPreRunToggle = _ =>
            {
                // Clicked Hein, but Joey got selected instead!
                rtWrong.PreRunChars[1].Selected = true;
            };
            var execWrong = new WorldActionExecutor(disp, () => rtWrong.CaptureSnapshot(), null, routePrimitives: rtWrong, settlePollMs: 10, settleMaxWaitMs: 250);
            int cWrong;
            var rWrong = RunWorldCmd(execWrong, "pre_run_toggle_char", new CommandPayload { charIndex = 0, characterKey = "Hein" }, out cWrong);
            Assert(cWrong == 500 && !rWrong.ok && rWrong.status == CommandStatus.OutcomeUnknown && rWrong.errorCode == "PRE_RUN_TOGGLE_MISMATCH",
                "count 0->1 with WRONG character selected MUST return 500 PRE_RUN_TOGGLE_MISMATCH, got " + cWrong + "/" + rWrong.errorCode);

            // Subcase C: Target Hein flipped true, BUT bystander Sizz ALSO drifted to true!
            // MUST return 500 OUTCOME_UNKNOWN / PRE_RUN_TOGGLE_MISMATCH!
            var rtDrift = MakePreRunFake();
            rtDrift.OnPreRunToggle = _ =>
            {
                rtDrift.PreRunChars[0].Selected = true;
                rtDrift.PreRunChars[2].Selected = true; // unintended bystander toggle!
            };
            var execDrift = new WorldActionExecutor(disp, () => rtDrift.CaptureSnapshot(), null, routePrimitives: rtDrift, settlePollMs: 10, settleMaxWaitMs: 250);
            int cDrift;
            var rDrift = RunWorldCmd(execDrift, "pre_run_toggle_char", new CommandPayload { charIndex = 0, characterKey = "Hein" }, out cDrift);
            Assert(cDrift == 500 && !rDrift.ok && rDrift.status == CommandStatus.OutcomeUnknown && rDrift.errorCode == "PRE_RUN_TOGGLE_MISMATCH",
                "bystander selection drift MUST return 500 PRE_RUN_TOGGLE_MISMATCH, got " + cDrift + "/" + rDrift.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_ArchE002_DialogueUnreadableChoice_BlocksAdvanceAndSkip()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            int nextCalls = 0;
            var rt = new FakeRoutePrimitives();
            rt.DialogueActive = true;
            rt.IsChoice = true;
            rt.ChoiceCount = 0; // Mirrors Camp Save blind-spot: isChoice=true, choices=[]
            rt.MaxText = "Save and return to title?";
            rt.OnDialogueNext = () => nextCalls++;
            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, routePrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 60);

            int cAdv;
            var rAdv = RunWorldCmd(exec, "dialogue_advance", new CommandPayload(), out cAdv);
            Assert(cAdv == 409 && !rAdv.ok && rAdv.errorCode == "DIALOGUE_CHOICE_UNREADABLE" && nextCalls == 0,
                "dialogue_advance on unreadable choice must reject 409 DIALOGUE_CHOICE_UNREADABLE with 0 native calls, got " + cAdv + "/" + rAdv.errorCode);

            int cSkip;
            var rSkip = RunWorldCmd(exec, "dialogue_skip", new CommandPayload(), out cSkip);
            Assert(cSkip == 409 && !rSkip.ok && rSkip.errorCode == "DIALOGUE_CHOICE_UNREADABLE" && nextCalls == 0,
                "dialogue_skip on unreadable choice must reject 409 DIALOGUE_CHOICE_UNREADABLE with 0 native calls, got " + cSkip + "/" + rSkip.errorCode);
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_ArchE002_AlchemistRewardLateItem_FactoredReceipt()
    {
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
        t.Start();
        try
        {
            var rt = new FakeRoutePrimitives();
            rt.RewardActive = true;
            var potion = new FakeRoutePrimitives.FakeRewardItem { Key = "WeakPotion", StackCount = 1 };
            var relic = new FakeRoutePrimitives.FakeRewardItem { Key = "RelicBag", StackCount = 1 };
            var latePotion = new FakeRoutePrimitives.FakeRewardItem { Key = "HealerPotion", StackCount = 1 };
            rt.RewardItems.Add(potion);
            rt.RewardItems.Add(relic);
            rt.OnRewardClaimAll = () =>
            {
                // Initial batch (WeakPotion + RelicBag) is cleanly delivered to player inventory,
                // then a 3rd unexpected item appears on the still-open RewardInven (Alchemist's House live pattern).
                rt.PlayerInventory.Add(potion);
                rt.PlayerInventory.Add(relic);
                rt.RewardItems.Clear();
                rt.RewardItems.Add(latePotion);
                rt.RewardActive = true;
            };

            var exec = new WorldActionExecutor(disp, () => rt.CaptureSnapshot(), null, routePrimitives: rt, settlePollMs: 10, settleMaxWaitMs: 60);
            int code;
            var res = RunWorldCmd(exec, "reward_claim_all", new CommandPayload(), out code);
            Assert(code == 500 && !res.ok && res.errorCode == "REWARD_CLAIM_PARTIAL",
                "expected 500 REWARD_CLAIM_PARTIAL when 3rd reward appears late, got " + code + "/" + res.errorCode);
            Assert(res.verification != null
                && res.verification.evidenceType == "FACTORED_PARTIAL_EFFECT"
                && res.verification.riskTier == "IRREVERSIBLE"
                && res.verification.retryPolicy == "DO_NOT_RETRY_SAME_INTENT"
                && res.verification.provenFacts != null
                && res.verification.provenFacts.Contains("initial_batch_delivered")
                && res.verification.provenFacts.Contains("delivered:WeakPotionx1")
                && res.verification.provenFacts.Contains("delivered:RelicBagx1")
                && res.verification.openQuestions != null
                && res.verification.openQuestions.Contains("new_reward_items_appeared_after_claim:count=1"),
                "factored receipt must preserve initial batch delivery facts, surface late-item open question, and block retry");
        }
        finally { stop.Set(); t.Join(1000); }
    }

    private static void Test_ArchE002_PopupWithoutRoot()
    {
        string root = WorldStateReader.SelectPopupRoot<string>(null, null, null, null);
        var snapshot = new WorldSnapshotDto { sceneMode = "unknown" };
        Assert(root == null && !WorldStateReader.IsPopupSnapshot(snapshot, root)
            && !WorldStateReader.IsPopupButtonPublished(snapshot, 0),
            "without a root the snapshot must offer no popup scope or button");
    }

    private static void Test_ArchE002_PopupParity()
    {
        var snapshot = new WorldSnapshotDto
        {
            sceneMode = "modal_popup",
            activeUiType = "PassiveUnlock",
            fallbackButtons = new List<SelectButtonOptionDto>
            {
                new SelectButtonOptionDto { index = 0, text = "Confirm", interactable = true },
                new SelectButtonOptionDto { index = 1, text = "Close", interactable = true }
            }
        };
        string root = WorldStateReader.SelectPopupRoot("PassiveUnlock", "UI_Camp", "HopeModeUI", "Other");
        Assert(WorldStateReader.IsPopupSnapshot(snapshot, root) && WorldStateReader.IsPopupButtonPublished(snapshot, 1),
            "higher-priority popup owns every published index");
        Assert(!WorldStateReader.IsPopupButtonPublished(snapshot, -1) && !WorldStateReader.IsPopupButtonPublished(snapshot, 2),
            "only published indices are accepted");

        root = WorldStateReader.SelectPopupRoot(null, "UI_Camp", "HopeModeUI", "Other");
        Assert(root == "UI_Camp" && !WorldStateReader.IsPopupSnapshot(snapshot, root),
            "an index from the previous popup cannot be used on its replacement");
        root = WorldStateReader.SelectPopupRoot(null, null, "HopeModeUI", "Other");
        Assert(root == "HopeModeUI" && WorldStateReader.IsPopupSnapshot(
            new WorldSnapshotDto { sceneMode = "hope_mode", activeUiType = root }, root),
            "Hope Mode shares the popup contract and outranks the generic root");
    }

    private static void Test_ArchE002_TransitionRetryPolicy()
    {
        var verify = typeof(WorldActionExecutor).GetMethod("VerifyTransition",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var snapshot = new WorldSnapshotDto { sceneMode = "event", stateHash = "event_hash" };
        foreach (string risk in new[] { "IRREVERSIBLE", "REVERSIBLE" })
        {
            string timeoutPolicy = risk == "IRREVERSIBLE" ? "SAFE_TO_RETRY" : "REOBSERVE_AND_DECIDE";
            object trigger = verify.Invoke(null, new object[]
            {
                snapshot, "test event", "EVENT_VERIFIED", "EVENT_UNVERIFIED", risk, timeoutPolicy,
                new Func<WorldSnapshotDto, bool>(latest => true), null, null, null
            });
            var evaluator = (Func<WorldSnapshotDto, bool, WorldActionExecutor.CustomSettleDecision>)
                trigger.GetType().GetField("customSettleEvaluator",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(trigger);
            var decision = evaluator(snapshot, false);
            string expected = risk == "IRREVERSIBLE" ? "DO_NOT_RETRY_SAME_INTENT" : "REOBSERVE_AND_DECIDE";
            Assert(decision.ok && decision.retryPolicy == expected && decision.provenFacts.Contains("EVENT_VERIFIED"),
                "verified transitions must emit a receipt with the correct retry policy");
        }
    }

    private static void TestMidasScroll()
    {
        var window = new MidasScrollDto { modalSessionId = "scroll", sourceItemIndex = 4 };
        var row = new MidasTargetDto { modalOptionId = "option", itemIndex = 7 };
        window.targets.Add(row);
        var request = new CommandPayload { modalSessionId = "scroll", modalOptionId = "option", itemIndex = 7 };
        Assert(MidasScrollActions.Offered(window, request), "Current inventory control.");
        var world = new WorldSnapshotDto { midasScroll = window };
        var hash = WorldStateReader.ComputeWorldStateHash(world);
        window.modalSessionId = "another";
        Assert(!MidasScrollActions.Offered(window, request) && WorldStateReader.ComputeWorldStateHash(world) != hash,
            "Cannot reuse selection after reopening the scroll.");
        window.modalSessionId = "scroll";
        row.modalOptionId = "replacement";
        Assert(!MidasScrollActions.Offered(window, request) && WorldStateReader.ComputeWorldStateHash(world) != hash,
            "Same slot, different item.");
        row.modalOptionId = "option";
        request.charIndex = 2; request.equipSlot = 1;
        Assert(!MidasScrollActions.Offered(window, request), "Mixed bag and equipment slots.");
        row.itemIndex = request.itemIndex = null;
        row.charIndex = 2; row.equipSlot = 1;
        Assert(MidasScrollActions.Offered(window, request), "Worn item.");
        request.charIndex = 1;
        Assert(!MidasScrollActions.Offered(window, request), "Different owner.");
        Assert(!MidasScrollActions.Allowed(GameDataEditor.GDEItemKeys.Item_Active_LucysNecklace4, false) &&
            !MidasScrollActions.Allowed(GameDataEditor.GDEItemKeys.Item_Scroll_Scroll_Midas, false) &&
            !MidasScrollActions.Allowed(GameDataEditor.GDEItemKeys.Item_Consume_Ilya_PassiveConsume, false) &&
            !MidasScrollActions.Allowed("active", true) && MidasScrollActions.Allowed("other", false), "Native exclusions.");
        var gold = new ItemBase { itemkey = GameDataEditor.GDEItemKeys.Item_Misc_Gold, StackCount = 50 };
        var reward = new List<ItemBase> { gold, null };
        Assert(MidasScrollActions.SingleGoldReward(reward, 50) && !MidasScrollActions.SingleGoldReward(reward, 51), "Exact amount.");
        reward.Add(gold);
        Assert(!MidasScrollActions.SingleGoldReward(reward, 50), "Unexpected reward.");
    }

    private static void TestWornLock()
    {
        Assert(EquipmentLock.WornLock(true, () => true), "Worn cursed item after manager change.");
        Assert(!EquipmentLock.WornLock(true, () => false), "Worn but not cursed.");
        Assert(!EquipmentLock.WornLock(false, () => { throw new Exception(); }), "Never inspect a backpack curse.");
        bool failed = false;
        try { EquipmentLock.WornLock(true, () => { throw new InvalidOperationException(); }); }
        catch (InvalidOperationException) { failed = true; }
        Assert(failed, "Do not treat an unreadable lock as unlocked.");
    }

    private static void TestPartyIndex()
    {
        var owner = new object();
        var party = new List<object> { new object(), null, owner };
        Assert(WorldActionExecutor.UniquePartyIndex(party, owner) == 2, "A hidden face cannot shift a party index.");
        Assert(WorldActionExecutor.UniquePartyIndex(party, null) == -1, "Empty face.");
        party[1] = owner;
        Assert(WorldActionExecutor.UniquePartyIndex(party, owner) == -1, "Ambiguous identity.");
        party.RemoveAll(x => ReferenceEquals(x, owner));
        Assert(WorldActionExecutor.UniquePartyIndex(party, owner) == -1, "No longer in party.");
    }

    private static void TestStalePartySequence()
    {
        var dispatcher = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var thread = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(5); } });
        thread.Start();
        try
        {
            var fake = new FakeLevelUpPrimitives();
            var exec = new WorldActionExecutor(dispatcher, () => fake.CaptureSnapshot(), null, levelUpPrimitives: fake);
            foreach (var cmd in new[] { "char_stat_level_up", "equip_inventory_item", "char_stat_upgrade_mp" })
            {
                int code;
                var result = RunWorldCmd(exec, cmd, new CommandPayload { charIndex = 0 }, out code, sequence: 999999);
                Assert(code == 409 && result.errorCode == "STALE_STATE", "Reject stale sequence before " + cmd);
            }
        }
        finally { stop.Set(); thread.Join(); }
    }

    private static void Test_ArchE002_CharStatSelection()
    {
        var snapshot = new WorldSnapshotDto { sceneMode = "char_stat", charStat = new CharStatStateDto
            { selectedCharIndex = 2, selectedPage = "character" } };
        var target = new object();
        Assert(!WorldActionExecutor.IsCharStatSelectionObserved(snapshot, 2, target, null),
            "a party index without native character identity cannot prove selection");
        Assert(!WorldActionExecutor.IsCharStatSelectionObserved(snapshot, 2, target, new object()),
            "matching numbers cannot prove a different character's selection");
        Assert(!WorldActionExecutor.IsCharStatSelectionObserved(snapshot, 1, target, target)
            && WorldActionExecutor.IsCharStatSelectionObserved(snapshot, 2, target, target),
            "the observed party index and selected native character must agree");
        snapshot.charStat.selectedPage = "lucy";
        Assert(!WorldActionExecutor.IsCharStatSelectionObserved(snapshot, 2, target, target),
            "a stale party index and object on the Lucy page cannot prove selection");
        snapshot.charStat.selectedPage = "character";
        snapshot.sceneMode = "modal_popup";
        Assert(!WorldActionExecutor.IsCharStatSelectionObserved(snapshot, 2, target, target),
            "another active scene cannot verify character selection");
    }

    private static void Test_DirectionalWalkNoMovement()
    {
        var before = new WorldSnapshotDto { stateHash = new string('a', 64) };
        var after = new WorldSnapshotDto { stateHash = before.stateHash };
        Assert(WorldActionExecutor.DirectionalWalkStateUnchanged(before, after), "matching readable world states verify no change");
        after.stateHash = new string('b', 64);
        Assert(!WorldActionExecutor.DirectionalWalkStateUnchanged(before, after), "a changed world may indicate a side effect");
        Assert(!WorldActionExecutor.DirectionalWalkStateUnchanged(before, null), "a missing observation cannot verify no change");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("BLOCKED_BY_WALL", true, true, 0f)
            == "BLOCKED_BY_WALL", "a stationary wall stall is a verified rejection");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("DURATION_COMPLETE", true, true, 0f)
            == "NO_MOVEMENT", "normal expiry with no motion is a verified rejection");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("BLOCKED_BY_WALL", true, true, 0.1f) == null,
            "a walk that moved before hitting a wall is not a no-movement rejection");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("DURATION_COMPLETE", true, false, 0f) == null,
            "a field or interaction change is not a no-movement rejection");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("DURATION_COMPLETE", false, true, 0f) == null,
            "cancellation or coroutine disposal is not a no-movement rejection");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("MODAL_OR_LOCK_INTERRUPTED", true, true, 0f) == null,
            "a modal or lock interruption is not a no-movement rejection");
    }

    private static void Test_ArchE002_CampItemPanel()
    {
        var snapshot = new WorldSnapshotDto { sceneMode = "modal_popup", activeUiType = "UI_Camp" };
        var camp = new object();
        var priorPanel = new object();
        var newPanel = new object();
        Assert(WorldActionExecutor.IsCampItemPanelObserved(snapshot, camp, priorPanel, newPanel, camp),
            "a newly observed panel owned by the invoking camp verifies opening");
        Assert(!WorldActionExecutor.IsCampItemPanelObserved(snapshot, camp, priorPanel, priorPanel, camp)
            && !WorldActionExecutor.IsCampItemPanelObserved(snapshot, camp, priorPanel, newPanel, new object())
            && !WorldActionExecutor.IsCampItemPanelObserved(snapshot, camp, priorPanel, null, camp),
            "an old, missing, or differently owned panel cannot verify opening");
        snapshot.activeUiType = "PassiveUnlock";
        Assert(!WorldActionExecutor.IsCampItemPanelObserved(snapshot, camp, priorPanel, newPanel, camp),
            "leaving camp for an unrelated modal must not verify opening");
    }

    private static void TestWriteProtectedPublication()
    {
        var native = Blank<Item_Equip>();
        native.itemkey = "Equip_HpRing";
        var character = Blank<Character>();
        character.Equip = new List<ItemBase> { null };
        var run = Blank<TempSaveData>();
        run.Party = new List<Character> { character };
        var member = new PartyMemberDto { index = 0, level = 1, levelUpSoulCost = 3, equipSlotCount = 1 };
        var item = new WorldItemDto { index = 1, equipable = true, equipLocked = false };
        var prior = PlayData.TSavedata;
        try
        {
            PlayData.TSavedata = run;
            foreach (bool equip in new[] { true, false })
            foreach (bool upgrade in new[] { true, false })
            {
                var snap = new WorldSnapshotDto {
                    sceneMode = "char_stat", party = { member }, economy = new EconomyDto { soulstones = 3 },
                    writeProtection = new WorldWriteProtectionDto {
                        equipWriteBlocked = equip, upgradeWriteBlocked = upgrade,
                        upgradePendingPhase = upgrade ? "UPGRADE_READY" : null
                    }
                };
                WorldStateReader.PublishPartyMemberActions(snap, member);
                WorldStateReader.PublishEquipmentActions(snap, item, native, WorldActionExecutor.FieldInput.Inventory);
                var eq = snap.availableWorldActions.Single(a => a.commandType == "equip_inventory_item");
                var up = snap.availableWorldActions.Single(a => a.commandType == "char_stat_level_up");
                Assert(eq.enabled == !equip && eq.blockedReason == (equip ? "EQUIP_RECONCILIATION_REQUIRED" : null),
                    "equipment availability must follow only the equipment lock");
                Assert(up.enabled == !upgrade && up.blockedReason == (upgrade ? "UPGRADE_ALREADY_PENDING" : null),
                    "upgrade availability must follow only the upgrade lock");
                Assert(snap.availableWorldActions.Single(a => a.commandType == "char_stat_select_char").enabled,
                    "inspection must remain available under either lock");
            }
        }
        finally { PlayData.TSavedata = prior; }
    }

    private static void TestUnknownUpgradePublication()
    {
        var snap = new WorldSnapshotDto {
            economy = new EconomyDto { soulstones = 3 },
            writeProtection = new WorldWriteProtectionDto {
                upgradeWriteBlocked = true, upgradePendingPhase = "UPGRADE_UNKNOWN", upgradeCharIndex = 0
            }
        };
        var other = new PartyMemberDto { index = 1, level = 1, levelUpSoulCost = 3 };
        WorldStateReader.PublishPartyMemberActions(snap, other);
        var up = snap.availableWorldActions.Single(a => a.commandType == "char_stat_level_up");
        Assert(!up.enabled && up.blockedReason == "UPGRADE_RECONCILIATION_REQUIRED"
            && (int)up.payload["charIndex"] == 1, "unknown charges block all characters");
        snap.availableWorldActions.Clear();
        snap.writeProtection = null;
        WorldStateReader.PublishPartyMemberActions(snap, other);
        Assert(snap.availableWorldActions.Single(a => a.commandType == "char_stat_level_up").enabled,
            "legacy snapshots without protection still allow affordable upgrades");
        snap.availableWorldActions.Clear();
        snap.economy.soulstones = 2;
        WorldStateReader.PublishPartyMemberActions(snap, other);
        Assert(!snap.availableWorldActions.Any(a => a.commandType == "char_stat_level_up"),
            "unaffordable upgrades remain absent");
    }

    private static void TestPanelEquipmentPublication()
    {
        // The native panel visibility checks require Unity. Verify both compiled dispatch sites offline.
        using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(WorldStateReader).Assembly.Location))
        {
            var windows = assembly.MainModule.GetType(typeof(WorldStateReader).FullName).NestedTypes.Single(t => t.Name == "WorldWindows");
            var calls = windows.Methods.Single(m => m.Name == "TryPublishFieldWindow").Body.Instructions
                .Where(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Call)
                .Select(i => ((Mono.Cecil.MethodReference)i.Operand).Name).ToList();
            var publishers = calls.Select((name, index) => index).Where(i => calls[i] == "PublishPanelEquipmentActions")
                .Select(i => calls[i - 1]);
            Assert(publishers.SequenceEqual(new[] { "PopulateCharStatActions", "PublishFacilities" }),
                "exactly one equipment publication in each character sheet and camp branch");
        }
    }

    private static void CheckEquipInput(string scene, string ui, bool allowed,
        WorldActionExecutor.FieldInput input = WorldActionExecutor.FieldInput.Inventory)
    {
        var rt = new FakeEquipContainerPrimitives();
        var ring = new FakeEquipContainerPrimitives.FakeItem { Key = "Equip_HpRing", IsEquip = true, BonusMaxHp = 10 };
        var member = new FakeEquipContainerPrimitives.FakePartyChar();
        rt.Party.Add(member);
        rt.Inventory.Add(null);
        rt.Inventory.Add(ring);
        Func<WorldSnapshotDto> capture = () =>
        {
            var world = rt.CaptureSnapshot();
            world.sceneMode = scene;
            world.activeUiType = ui;
            return world;
        };
        var snap = capture();
        var item = new WorldItemDto { index = 1, name = "Ring", equipable = true, equipLocked = false };
        snap.inventory.Add(item);
        snap.party.Add(new PartyMemberDto { index = 0, name = "Hein", equipSlotCount = 2,
            equips = { new WorldItemDto { index = 1, equipLocked = true } } });

        // Exercise the real preview rules with only in-memory character data.
        var native = Blank<Item_Equip>();
        native.itemkey = ring.Key;
        var character = Blank<Character>();
        character.Equip = new List<ItemBase> { null, null };
        var run = Blank<TempSaveData>();
        run.Party = new List<Character> { character };
        run.Inventory = new List<ItemBase> { null, native };
        var prior = PlayData.TSavedata;
        try
        {
            PlayData.TSavedata = run;
            if ((scene == "camp" || scene == "char_stat") && input == WorldActionExecutor.FieldInput.Inventory)
                WorldStateReader.PublishPanelEquipmentActions(snap);
            else
                WorldStateReader.PublishEquipmentActions(snap, item, native, input);
        }
        finally { PlayData.TSavedata = prior; }
        var actions = snap.availableWorldActions.Where(a => a.commandType == "equip_inventory_item").ToList();
        Assert(actions.Count == (allowed ? 1 : 0), "published equipment count");
        if (allowed)
            Assert(actions[0].enabled && (int)actions[0].payload["itemIndex"] == 1 &&
                (int)actions[0].payload["charIndex"] == 0 && (int)actions[0].payload["equipSlot"] == 0,
                "only the unlocked slot should be offered");

        var disp = new MainThreadDispatcher();
        var exec = new WorldActionExecutor(disp, capture, null, equipPrimitives: rt);
        var payload = new CommandPayload { itemIndex = 1, charIndex = 0, equipSlot = 0 };
        if (input == WorldActionExecutor.FieldInput.Inventory)
        {
            var stop = new ManualResetEventSlim(false);
            var thread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(1); } });
            thread.Start();
            try
            {
                int code;
                var result = RunWorldCmd(exec, "equip_inventory_item", payload, out code, expectedStateHash: snap.stateHash);
                Assert(allowed ? code == 200 && result.ok && result.verification.lifecyclePhase == "EQUIP_EFFECT_CONFIRMED"
                    : code == 409 && !result.ok && result.errorCode == "PAD_INPUT_OWNER", "current hash: " + result.errorCode);
            }
            finally { stop.Set(); thread.Join(1000); stop.Dispose(); }
        }
        else
        {
            // Unity's active-object scan is unavailable offline. Supply its classified result at the route boundary.
            var result = exec.ExecEquipInventoryItem(snap, payload, input);
            Assert(allowed ? result.triggered && result.actionEvidenceVerified
                : !result.triggered && result.httpStatusCode == 409 && result.errorCode == "PAD_INPUT_OWNER", "selector route");
        }
        Assert(rt.RestoreEquipCalls == 0 && rt.RestoreInventoryCalls == 0 && !exec.IsEquipReconciliationRequired,
            "no compensation or pending repair");
        Assert(allowed
            ? rt.AddNewItemCalls == 1 && ReferenceEquals(member.Equip[0], ring) && rt.Inventory[1] == null && member.Hp == 20
            : rt.AddNewItemCalls == 0 && member.ForceGetStatCalls == 0 && ReferenceEquals(rt.Inventory[1], ring) &&
                member.Equip[0] == null && member.Hp == 15, "native writes, slot identity and HP");
    }
}
