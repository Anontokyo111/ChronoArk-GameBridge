using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        // ==================== Low-Level Native Route Action Primitives Seam (E005) ====================

        internal sealed class DialogueProgressSnapshot
        {
            internal bool isActive;
            internal string speaker;
            internal string maxText;
            internal string currentText;
            internal int textIndex;
            internal bool nowPrinting;
            internal bool isChoice;
            internal int choiceCount;
            internal object nativeHandle;
        }

        internal enum ArkStartRoute
        {
            StageStart_1_1,
            ArkCode_GoArk,
            CharSelect_Init2,
            RogurLikeGameStart
        }

        internal sealed class ArkStartSnapshot
        {
            internal WorldStateReader.ArkFieldSceneKind sceneKind;
            internal bool inBattle;
            internal bool isInArk;
            internal bool atDeparturePortal;
            internal int partyCount;
            internal bool fieldSystemAvailable;
            internal bool hasArkCode;
            internal bool hasCharSelectPrefab;
            internal string stageKey;
            internal bool hasStageMap;
            internal bool inStageOrLoading;
            internal bool charSelectOpen;
            internal bool modeSelectOpen;
            internal bool hopeModeOpen;
            internal object nativeArkHandle;
            internal object runIdentity;

            internal static ArkStartSnapshot FromSceneInput(
                WorldStateReader.ArkFieldSceneInput sceneInput,
                int partyCount,
                bool hasCharSelectPrefab,
                bool charSelectOpen,
                bool modeSelectOpen,
                bool hopeModeOpen,
                object nativeArkHandle)
            {
                WorldStateReader.ArkFieldSceneKind kind = WorldStateReader.ClassifyArkOrFieldScene(sceneInput);
                return new ArkStartSnapshot
                {
                    sceneKind = kind,
                    inBattle = sceneInput != null && sceneInput.inBattle,
                    atDeparturePortal = sceneInput != null && sceneInput.atDeparturePortal,
                    isInArk = (kind == WorldStateReader.ArkFieldSceneKind.ArkReady),
                    partyCount = partyCount,
                    fieldSystemAvailable = sceneInput != null && sceneInput.fieldSystemAvailable,
                    hasArkCode = sceneInput != null && sceneInput.hasArkCode,
                    hasCharSelectPrefab = hasCharSelectPrefab,
                    stageKey = sceneInput != null ? sceneInput.stageKey : null,
                    hasStageMap = sceneInput != null && sceneInput.hasStageMap,
                    inStageOrLoading = (kind == WorldStateReader.ArkFieldSceneKind.OverworldStage
                        || kind == WorldStateReader.ArkFieldSceneKind.FieldLoading),
                    charSelectOpen = charSelectOpen,
                    modeSelectOpen = modeSelectOpen,
                    hopeModeOpen = hopeModeOpen,
                    nativeArkHandle = nativeArkHandle
                };
            }
        }

        internal sealed class RewardStack
        {
            internal readonly string key;
            internal readonly int quantity;

            internal RewardStack(string key, int quantity)
            {
                this.key = key;
                this.quantity = quantity;
            }
        }

        internal sealed class RewardClaimSnapshot
        {
            internal bool rewardActive;
            internal bool rewardContainerReadable;
            internal object rewardPanel;
            internal int? inventoryFreeSlots;
            internal bool allRewardsBlockedByFullBag;
            internal Dictionary<object, RewardStack> rewardStacks = new Dictionary<object, RewardStack>();
            internal string rewardReadError;
            internal int rewardItemCount;
            internal int nonCurrencyItemCount;
            internal int nonCurrencyTotalStack;
            internal int currencyItemCount;
            internal int expectedGoldGain;
            internal int expectedSoulGain;
            internal long? expectedTimeMoneyGain;
            internal Dictionary<string, int> expectedNonCurrencyKeyStacks = new Dictionary<string, int>(StringComparer.Ordinal);
            internal readonly HashSet<string> publicRewardKeys = new HashSet<string>(StringComparer.Ordinal);

            internal void BindVisibleRewards(RewardStateDto visible)
            {
                publicRewardKeys.Clear();
                if (visible == null || visible.items == null) return;
                // Classify the whole batch using public rows first. Otherwise
                // the presence of a known label can reveal whether an unknown
                // item would stack with it under their private keys.
                foreach (var row in visible.items)
                    if (row == null || !row.identified || string.IsNullOrEmpty(row.key)) return;
                foreach (var expected in expectedNonCurrencyKeyStacks)
                {
                    int count = 0;
                    foreach (var row in visible.items)
                        if (row.key == expected.Key) count += row.stackCount;
                    if (count > 0 && count == expected.Value) publicRewardKeys.Add(expected.Key);
                }
            }
            internal List<object> nonCurrencyItemRefs = new List<object>();
            internal int gold;
            internal int soulstones;
            internal int timeMoney;
            internal object timeMoneySave;
            internal int invTotalStack;
            internal Dictionary<string, int> playerKeyStacks = new Dictionary<string, int>(StringComparer.Ordinal);
            internal int matchingNonCurrencyRefsInPlayer;

            internal bool CountTimeMoneyReward(string itemKey, int stackCount)
            {
                if (!string.Equals(itemKey, GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney, StringComparison.Ordinal))
                    return false;

                // AddNewItem credits StackCount directly to the active save, even if the count is zero.
                expectedTimeMoneyGain = expectedTimeMoneyGain.GetValueOrDefault() + stackCount;
                currencyItemCount++;
                return true;
            }
        }

        internal sealed class PreRunCharEntry
        {
            internal int index;
            internal string key;
            internal bool locked;
            internal bool selected;
            internal bool unselectable;
            internal object nativeButton;
        }

        internal sealed class PreRunCharSelectSnapshot
        {
            internal bool isActive;
            internal bool buttonsReadable;
            internal string readError;
            internal int selectedCount;
            internal int requiredCount;
            internal List<string> selectedSlotKeys = new List<string>();
            internal List<PreRunCharEntry> characters = new List<PreRunCharEntry>();
        }

        /// <summary>
        /// Strictly low-level native route-action primitives for dialogue_advance, ark_start_run,
        /// reward_claim_all, and pre_run_toggle_char. Implementations MUST NOT perform completion
        /// verification; production WorldActionExecutor owns all postcondition checks.
        /// </summary>
        internal interface INativeRoutePrimitives
        {
            DialogueProgressSnapshot ReadDialogueState();
            void InvokeDialogueNextRaw(DialogueProgressSnapshot target);

            ArkStartSnapshot ReadArkStartState();
            void InvokeArkStartRaw(ArkStartRoute route, ArkStartSnapshot before);

            RewardClaimSnapshot ReadRewardClaimState(List<object> trackedNonCurrencyRefs);
            void InvokeRewardClaimAllRaw();

            PreRunCharSelectSnapshot ReadPreRunCharSelectState();
            void InvokePreRunToggleCharRaw(PreRunCharEntry target);
        }

        private sealed class UnityNativeRoutePrimitives : INativeRoutePrimitives
        {
            internal static readonly UnityNativeRoutePrimitives Instance = new UnityNativeRoutePrimitives();

            public DialogueProgressSnapshot ReadDialogueState()
            {
                DialogueUI d = (UIManager.inst != null && UIManager.inst.TextDialogue != null && UIManager.inst.TextDialogue.IsUseing)
                    ? UIManager.inst.TextDialogue
                    : WorldStateReader.FindActive<DialogueUI>();
                if (d == null || !d.IsUseing)
                {
                    return new DialogueProgressSnapshot { isActive = false };
                }

                List<ChoiceButton> choiceBtns = WorldStateReader.ReadActiveDialogueChoiceButtons(d);
                int choices = choiceBtns.Count;
                string curText = d.MainText != null ? d.MainText.text : d.SaveText;

                return new DialogueProgressSnapshot
                {
                    isActive = true,
                    speaker = d.Name != null ? d.Name.text : null,
                    maxText = d.MaxText,
                    currentText = curText,
                    textIndex = d.TextIndex,
                    nowPrinting = d.NowPrinting,
                    isChoice = d.UseChoice || (d.ChoiceObject != null && d.ChoiceObject.activeInHierarchy),
                    choiceCount = choices,
                    nativeHandle = d
                };
            }

            public void InvokeDialogueNextRaw(DialogueProgressSnapshot target)
            {
                DialogueUI d = (target != null ? target.nativeHandle as DialogueUI : null)
                    ?? ((UIManager.inst != null && UIManager.inst.TextDialogue != null && UIManager.inst.TextDialogue.IsUseing)
                        ? UIManager.inst.TextDialogue
                        : WorldStateReader.FindActive<DialogueUI>());
                if (d == null || !d.IsUseing)
                {
                    throw new InvalidOperationException("DialogueUI became unavailable before NextClick.");
                }
                d.NextClick(false);
            }

            public ArkStartSnapshot ReadArkStartState()
            {
                bool inBattle = BattleSystem.instance != null
                    && BattleSystem.instance.gameObject.activeInHierarchy
                    && !BattleSystem.instance.BattleEndBool;
                ArkCode ark = WorldStateReader.FindActive<ArkCode>();
                string sceneName = null;
                try { sceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name; } catch (Exception) { }
                bool hasBlockingOverlay = WorldStateReader.HasBlockingOverlayExcludingArkStartUis(inBattle, ark);
                WorldStateReader.ArkFieldSceneInput sceneInput = WorldStateReader.CaptureArkFieldSceneInput(
                    inBattle,
                    hasBlockingOverlay,
                    ark,
                    sceneName);
                int partyCount = (PlayData.TSavedata != null && PlayData.TSavedata.Party != null) ? PlayData.TSavedata.Party.Count : 0;
                bool hasCharSelectPrefab = UIManager.inst != null && UIManager.inst.AR_PartyAddUIV2 != null;
                bool charSelectOpen = WorldStateReader.FindActive<CharSelectMainUIV2>() != null;
                bool modeSelectOpen = WorldStateReader.FindActive<UI_ModeSelect>() != null;
                bool hopeModeOpen = WorldStateReader.FindActive<HopeModeUI>() != null;

                var result = ArkStartSnapshot.FromSceneInput(
                    sceneInput,
                    partyCount,
                    hasCharSelectPrefab,
                    charSelectOpen,
                    modeSelectOpen,
                    hopeModeOpen,
                    ark);
                result.runIdentity = PlayData.TSavedata;
                return result;
            }

            public void InvokeArkStartRaw(ArkStartRoute route, ArkStartSnapshot before)
            {
                switch (route)
                {
                    case ArkStartRoute.StageStart_1_1:
                        if (FieldSystem.instance == null) throw new InvalidOperationException("FieldSystem.instance unavailable.");
                        FieldSystem.instance.StageStart("Stage1_1");
                        return;
                    case ArkStartRoute.ArkCode_GoArk:
                        ArkCode ark = (before != null ? before.nativeArkHandle as ArkCode : null) ?? WorldStateReader.FindActive<ArkCode>();
                        if (ark == null) throw new InvalidOperationException("ArkCode unavailable.");
                        ark.GoArk();
                        return;
                    case ArkStartRoute.CharSelect_Init2:
                        if (UIManager.inst == null || UIManager.inst.AR_PartyAddUIV2 == null)
                            throw new InvalidOperationException("UIManager.AR_PartyAddUIV2 unavailable.");
                        GameObject uiObj = UIManager.InstantiateActiveAddressable(
                            UIManager.inst.AR_PartyAddUIV2,
                            AddressableLoadManager.ManageType.None);
                        CharSelectMainUIV2 cs = uiObj != null ? uiObj.GetComponent<CharSelectMainUIV2>() : null;
                        if (cs == null) throw new InvalidOperationException("Failed to instantiate CharSelectMainUIV2.");
                        ArkCode curArk = (before != null ? before.nativeArkHandle as ArkCode : null) ?? WorldStateReader.FindActive<ArkCode>();
                        cs.Init(2, curArk);
                        return;
                    case ArkStartRoute.RogurLikeGameStart:
                        if (FieldSystem.instance == null) throw new InvalidOperationException("FieldSystem.instance unavailable.");
                        FieldSystem.instance.RogurLikeGameStart();
                        return;
                }
            }

            public RewardClaimSnapshot ReadRewardClaimState(List<object> trackedNonCurrencyRefs)
            {
                RewardInven ui = WorldStateReader.FindActive<RewardInven>();
                SaveManager manager = SaveManager.savemanager;
                // The NowData getter can return a fresh fallback when the manager is unavailable.
                NewSaveData save = manager != null ? manager._NowData : null;
                var bag = PartyInventory.InvenM;
                var slots = bag != null ? bag.InventoryItems : null;
                var snap = new RewardClaimSnapshot
                {
                    rewardActive = ui != null,
                    rewardPanel = ui,
                    inventoryFreeSlots = slots != null && slots.Count > 0 ? (int?)slots.Count(item => item == null) : null,
                    rewardContainerReadable = false,
                    gold = PlayData.TSavedata != null ? PlayData.Gold : 0,
                    soulstones = PlayData.TSavedata != null ? PlayData.Soul : 0,
                    timeMoneySave = save,
                    timeMoney = save != null ? save.TimeMoney : 0
                };

                if (ui != null)
                {
                    if (ui.MyInven == null)
                    {
                        snap.rewardReadError = "RewardInven.MyInven is null";
                    }
                    else if (ui.MyInven.InventoryItems == null)
                    {
                        snap.rewardReadError = "RewardInven.MyInven.InventoryItems is null";
                    }
                    else
                    {
                        snap.rewardContainerReadable = true;
                        var items = ui.MyInven.InventoryItems;
                        snap.allRewardsBlockedByFullBag = snap.inventoryFreeSlots == 0 &&
                            items.Where(item => item != null).All(item => BlockedByFullBag(slots, item, true));
                        for (int i = 0; i < items.Count; i++)
                        {
                            ItemBase it = items[i];
                            if (it == null) continue;
                            snap.rewardItemCount++;
                            if (snap.CountTimeMoneyReward(it.itemkey, it.StackCount)) continue;
                            int stack = it.StackCount > 0 ? it.StackCount : 1;
                            if (string.Equals(it.itemkey, GameDataEditor.GDEItemKeys.Item_Misc_Gold, StringComparison.Ordinal))
                            {
                                snap.currencyItemCount++;
                                snap.expectedGoldGain += stack;
                            }
                            else if (string.Equals(it.itemkey, GameDataEditor.GDEItemKeys.Item_Misc_Soul, StringComparison.Ordinal))
                            {
                                snap.currencyItemCount++;
                                snap.expectedSoulGain += stack;
                            }
                            else
                            {
                                snap.nonCurrencyItemCount++;
                                snap.nonCurrencyTotalStack += stack;
                                snap.nonCurrencyItemRefs.Add(it);
                                snap.rewardStacks[it] = new RewardStack(it.itemkey, stack);
                                if (!string.IsNullOrEmpty(it.itemkey))
                                {
                                    int cur;
                                    snap.expectedNonCurrencyKeyStacks.TryGetValue(it.itemkey, out cur);
                                    snap.expectedNonCurrencyKeyStacks[it.itemkey] = cur + stack;
                                }
                            }
                        }
                    }
                }

                TempSaveData ts = PlayData.TSavedata;
                var visited = new List<object>();
                int totalStack = 0;
                int matchedRefs = 0;
                if (ts != null)
                {
                    ScanPlayerContainer(ts.Inventory, trackedNonCurrencyRefs, visited, snap.playerKeyStacks, ref totalStack, ref matchedRefs);
                    if (PartyInventory.InvenM != null && PartyInventory.InvenM.InventoryItems != null)
                    {
                        ScanPlayerContainer(PartyInventory.InvenM.InventoryItems, trackedNonCurrencyRefs, visited, snap.playerKeyStacks, ref totalStack, ref matchedRefs);
                    }
                    ScanPlayerContainer(ts.ActiveInventory, trackedNonCurrencyRefs, visited, snap.playerKeyStacks, ref totalStack, ref matchedRefs);
                    ScanPlayerContainer(ts.Passive_Itembase, trackedNonCurrencyRefs, visited, snap.playerKeyStacks, ref totalStack, ref matchedRefs);
                }
                snap.invTotalStack = totalStack;
                snap.matchingNonCurrencyRefsInPlayer = matchedRefs;
                return snap;
            }

            public void InvokeRewardClaimAllRaw()
            {
                RewardInven ui = WorldStateReader.FindActive<RewardInven>();
                if (ui == null) throw new InvalidOperationException("RewardInven became unavailable.");
                if (ui.MyInven == null || ui.MyInven.InventoryItems == null)
                {
                    throw new InvalidOperationException("RewardInven container unreadable; refusing ToInventory and Delete.");
                }
                ui.MyInven.ToInventory(false, false);
                if (ui.MyInven == null || ui.MyInven.InventoryItems == null)
                {
                    return;
                }
                int remaining = 0;
                for (int i = 0; i < ui.MyInven.InventoryItems.Count; i++)
                {
                    if (ui.MyInven.InventoryItems[i] != null) remaining++;
                }
                if (remaining == 0)
                {
                    ui.Delete();
                }
            }

            public PreRunCharSelectSnapshot ReadPreRunCharSelectState()
            {
                CharSelectMainUIV2 ui = WorldStateReader.FindActive<CharSelectMainUIV2>();
                if (ui == null)
                {
                    return new PreRunCharSelectSnapshot { isActive = false, buttonsReadable = false };
                }
                var snap = new PreRunCharSelectSnapshot
                {
                    isActive = true,
                    buttonsReadable = false,
                    requiredCount = 2
                };
                if (ui.CharButtons == null)
                {
                    snap.readError = "CharSelectMainUIV2.CharButtons is null";
                    return snap;
                }
                if (ui.Selected != null)
                {
                    for (int i = 0; i < ui.Selected.Count; i++)
                    {
                        if (ui.Selected[i] != null && ui.Selected[i].data != null)
                        {
                            snap.selectedCount++;
                            if (!string.IsNullOrEmpty(ui.Selected[i].data.Key))
                            {
                                snap.selectedSlotKeys.Add(ui.Selected[i].data.Key);
                            }
                        }
                    }
                }
                for (int i = 0; i < ui.CharButtons.Count; i++)
                {
                    CharSelectButtonV2 btn = ui.CharButtons[i];
                    if (btn == null || btn.data == null) continue;
                    snap.characters.Add(new PreRunCharEntry
                    {
                        index = btn.Index,
                        key = btn.data.Key,
                        locked = btn.Lock,
                        selected = btn.Selected,
                        unselectable = btn.isBox || btn.IsGlich,
                        nativeButton = btn
                    });
                }
                snap.buttonsReadable = snap.characters.Count > 0;
                if (!snap.buttonsReadable)
                {
                    snap.readError = "CharSelectMainUIV2.CharButtons has no readable character entries";
                }
                return snap;
            }

            public void InvokePreRunToggleCharRaw(PreRunCharEntry target)
            {
                CharSelectButtonV2 btn = target != null ? target.nativeButton as CharSelectButtonV2 : null;
                if (btn == null)
                {
                    CharSelectMainUIV2 ui = WorldStateReader.FindActive<CharSelectMainUIV2>();
                    if (ui != null && ui.CharButtons != null && target != null)
                    {
                        for (int i = 0; i < ui.CharButtons.Count; i++)
                        {
                            CharSelectButtonV2 cand = ui.CharButtons[i];
                            if (cand != null && cand.data != null
                                && string.Equals(cand.data.Key, target.key, StringComparison.Ordinal))
                            {
                                btn = cand;
                                break;
                            }
                        }
                    }
                }
                if (btn == null)
                {
                    throw new InvalidOperationException("Target CharSelectButtonV2 became unavailable before Click.");
                }
                var ped = new PointerEventData(EventSystem.current) { pointerId = -2, button = PointerEventData.InputButton.Right };
                btn.Click(ped);
            }

            private static void ScanPlayerContainer(
                List<ItemBase> list,
                List<object> trackedRefs,
                List<object> visitedLists,
                Dictionary<string, int> keyStacks,
                ref int totalStack,
                ref int matchedRefs)
            {
                if (list == null) return;
                for (int v = 0; v < visitedLists.Count; v++)
                {
                    if (ReferenceEquals(visitedLists[v], list)) return;
                }
                visitedLists.Add(list);
                for (int i = 0; i < list.Count; i++)
                {
                    ItemBase it = list[i];
                    if (it == null) continue;
                    int stack = it.StackCount > 0 ? it.StackCount : 1;
                    totalStack += stack;
                    if (keyStacks != null && !string.IsNullOrEmpty(it.itemkey))
                    {
                        int cur;
                        keyStacks.TryGetValue(it.itemkey, out cur);
                        keyStacks[it.itemkey] = cur + stack;
                    }
                    if (trackedRefs != null)
                    {
                        for (int t = 0; t < trackedRefs.Count; t++)
                        {
                            if (ReferenceEquals(trackedRefs[t], it))
                            {
                                matchedRefs++;
                                break;
                            }
                        }
                    }
                }
            }
        }
    }
}
