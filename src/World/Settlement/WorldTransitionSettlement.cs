using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed class SaveBinding
    {
        internal SaveManager manager;
        internal NewSaveData data;
        internal TempSaveData run;
        internal SaveSlotData slot;
        internal int number;

        internal static SaveBinding Capture()
        {
            var m = SaveManager.savemanager;
            if (m == null || m._NowData == null || PlayData.TSavedata == null || m._NowSaveSlot == null) return null;
            return new SaveBinding { manager = m, data = m._NowData, run = PlayData.TSavedata,
                slot = m._NowSaveSlot, number = m._NowSaveSlot.SaveSlotNum };
        }

        internal bool StillSelected()
        {
            var m = SaveManager.savemanager;
            return m != null && ReferenceEquals(m, manager) && ReferenceEquals(m._NowData, data) &&
                ReferenceEquals(m._NowSaveSlot, slot) && slot != null && slot.SaveSlotNum == number;
        }

        internal bool Matches()
        {
            return Matches(Capture());
        }

        internal bool Matches(SaveBinding current)
        {
            return current != null && !ReferenceEquals(manager, null) && data != null && slot != null && run != null &&
                ReferenceEquals(manager, current.manager) && ReferenceEquals(data, current.data) &&
                ReferenceEquals(run, current.run) && ReferenceEquals(slot, current.slot) && number == current.number;
        }
    }

    internal sealed class ProtectedLedger
    {
        private readonly List<object> values = new List<object>();
        internal bool Same(ProtectedLedger other)
        {
            if (other == null || values.Count != other.values.Count) return false;
            for (int i = 0; i < values.Count; i++)
            {
                object a = values[i], b = other.values[i];
                if (ReferenceEquals(a, b)) continue;
                if (a == null || (!(a is string) && !a.GetType().IsValueType) || !a.Equals(b)) return false;
            }
            return true;
        }

        internal static ProtectedLedger Capture(SaveBinding save, bool gifts)
        {
            if (save == null || !save.Matches()) return null;
            try
            {
                var ledger = CaptureRun(save.run, save.data, gifts);
                var v = ledger.values;
                ledger.Items(PlayData.StoreItems);
                if (PartyInventory.InvenM != null) ledger.Items(PartyInventory.InvenM.InventoryItems);
                if (PartyInventory.Ins != null && PartyInventory.Ins.ActiveInven != null)
                    ledger.Items(PartyInventory.Ins.ActiveInven.InventoryItems);
                if (BattleSystem.instance != null) ledger.Items(BattleSystem.instance.Reward);
                if (FieldSystem.instance != null)
                {
                    v.Add(FieldSystem.instance.Usingitem);
                    ledger.Items(new List<ItemBase> { FieldSystem.instance.UseingItemObject });
                }
                foreach (var reward in SceneObjects<RewardInven>())
                { v.Add(reward); ledger.Items(reward.MyInven.InventoryItems); }
                foreach (var anvil in SceneObjects<CampAnvilEvent>())
                { v.Add(anvil); ledger.Items(anvil.InventoryItems); }
                foreach (var ev in SceneObjects<RandomEventUI>())
                {
                    if (ev.MainInven == null && !FieldItemEventActions.UsesInputSlot(ev)) continue;
                    v.Add(ev);
                    ledger.Items(ev.MainInven.InventoryItems);
                }
                return ledger;
            }
            catch (Exception) { return null; }
        }

        internal static ProtectedLedger CaptureRun(TempSaveData r, NewSaveData data, bool gifts)
        {
            var ledger = new ProtectedLedger();
            var v = ledger.values;
            v.AddRange(new object[] { r._Gold, r._Soul, r._AP, r.SoulUpgrade, r.ArkKeyOn, data.TimeMoney, data.SaveMoney,
                r.ReRollCount, r.AnvilCount, r._PartySpeed, r.PartyPlusStat, data._lucyBasicSkillKey });
            ledger.Stats(r.PartyPlusStat);
            v.Add(r.UseItemKeys.Count);
            v.AddRange(r.UseItemKeys);
            if (gifts)
            {
                v.Add(data.FriendShipItems.Count);
                foreach (var item in data.FriendShipItems) { v.Add(item.Key); v.Add(item.Stack); }
            }
            ledger.Strings(data.VendingItems);
            ledger.Strings(data.VendingBuyItems);
            ledger.Items(r.Inventory);
            ledger.Items(r.ActiveInventory);
            ledger.Items(r.Passive_Itembase);
            v.Add(r.Party.Count);
            foreach (var member in r.Party) ledger.Member(member);
            ledger.Member(r.LucyInfo);
            v.Add(r.LucySkills.Count);
            v.AddRange(r.LucySkills);
            ledger.Buffs(r.FieldBuffs);
            ledger.Buffs(r.LucyBuffs);
            return ledger;
        }

        private static IEnumerable<T> SceneObjects<T>() where T : Component
        {
            return Resources.FindObjectsOfTypeAll<T>().Where(c => c.gameObject.scene.IsValid() && c.gameObject.scene.isLoaded)
                .OrderBy(c => c.GetInstanceID());
        }

        private void Strings(List<string> entries)
        {
            values.Add(entries.Count);
            values.AddRange(entries);
        }

        private void Stats(Stat stat)
        {
            values.Add(stat);
            if (stat == null) throw new InvalidOperationException("Protected stats unavailable.");
            foreach (var field in typeof(Stat).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                values.Add(field.GetValue(stat));
            var mp = stat.PlusMPUse;
            if (mp != null) values.AddRange(new object[] { mp.PlusMP_Deck, mp.PlusMP_Fixed, mp.PlusMP_OnlyHand, mp.PlusMP_Skills, mp.PlusMP_UsedDeck });
        }

        private void Buffs(List<Buff> buffs)
        {
            values.Add(buffs.Count);
            foreach (var b in buffs)
            {
                values.AddRange(new object[] { b, b.BuffData, b.LifeTime, b.BarrierHP, b.DestroyBuff, b.StackInfo.Count });
                foreach (var stack in b.StackInfo) { values.Add(stack); values.Add(stack.RemainTime); }
            }
        }

        private void Member(Character c)
        {
            values.AddRange(new object[] { c, c.KeyData, c.Hp, c.Incapacitated, c._LV, c.InputSoul, c.OriginStat, c.BeforeMaxHP });
            Stats(c.OriginStat);
            Items(c.Equip);
            Buffs(c.Buffs_Field);
            if (c.SavePassing.Buffs != null)
            {
                values.Add(c.SavePassing.Buffs.Count);
                foreach (var buff in c.SavePassing.Buffs)
                {
                    values.Add(buff.Key);
                    values.Add(buff.BarrierHP);
                    values.Add(buff.Stack.Count);
                    foreach (var stack in buff.Stack) values.Add(stack);
                }
            }
            else values.Add(null);
            values.Add(c.SkillDatas.Count);
            foreach (var skill in c.SkillDatas) Skill(skill);
            Skill(c.BasicSkill);
        }

        private void Skill(CharInfoSkillData skill)
        {
            values.Add(skill);
            if (skill != null) values.AddRange(new object[] { skill.SkillInfo, skill.SKillExtended,
                skill.SKillExtended == null ? null : skill.SKillExtended.Data });
        }

        private void Items(List<ItemBase> items)
        {
            values.Add(items.Count);
            foreach (var item in items)
            {
                values.Add(item);
                if (item == null) continue;
                values.Add(item.itemkey);
                values.Add(item.StackCount);
                var active = item as Item_Active;
                if (active != null) values.AddRange(new object[] { active._ChargeNow, active.ChargeLeftBattle, active.ChargeMax });
                var relic = item as Item_Passive;
                if (relic != null) values.Add(relic.UseStackNum);
                var equip = item as Item_Equip;
                if (equip != null)
                {
                    values.AddRange(new object[] { equip.Enchant, equip.Curse, equip._Isidentify });
                    if (equip.Enchant != null) values.AddRange(new object[] { equip.Enchant.Key, equip.Enchant.CurseEnchant });
                }
            }
        }
    }

    // Renderers can report visibility while a full-screen fade covers the display.
    // Read only three scanlines at end-of-frame, and keep no pixels in the snapshot.
    internal sealed class HandoffPresentation
    {
        private bool pending, visible;
        private object owner;
        private Vector3 position;
        internal int Frame { get; private set; }

        internal bool Matches(object current, Vector3 pos)
        {
            return visible && ReferenceEquals(owner, current) && position.Equals(pos);
        }

        internal void Request(UIManager ui, object current, Vector3 pos)
        {
            if (pending || current == null || ui == null) return;
            pending = true;
            ui.StartCoroutine(Sample(current, pos, UIManager.NowActiveUI));
        }

        private System.Collections.IEnumerator Sample(object current, Vector3 pos, UI foreground)
        {
            yield return new WaitForEndOfFrame();
            Texture2D strip = null;
            visible = false;
            Frame = Time.frameCount;
            owner = current;
            position = pos;
            try
            {
                int width = Screen.width, height = Screen.height;
                if (ReferenceEquals(foreground, UIManager.NowActiveUI) && RenderTexture.active == null && width >= 4 && height >= 4)
                {
                    strip = new Texture2D(width, 3, TextureFormat.RGB24, false);
                    for (int i = 0; i < 3; i++)
                        strip.ReadPixels(new Rect(0, (i + 1) * height / 4, width, 1), 0, i, false);
                    visible = HasContrast(strip.GetPixels32());
                }
            }
            catch (Exception) { visible = false; }
            finally
            {
                pending = false;
                if (strip != null) UnityEngine.Object.Destroy(strip);
            }
        }

        internal static bool HasContrast(Color32[] pixels)
        {
            if (pixels == null || pixels.Length == 0) return false;
            int low = 255, high = 0;
            foreach (var pixel in pixels)
            {
                int light = Math.Max((int)pixel.r, Math.Max((int)pixel.g, pixel.b));
                low = Math.Min(low, light);
                high = Math.Max(high, light);
                if (high - low >= 16) return true;
            }
            return false;
        }
    }

    internal sealed class HandoffStability
    {
        private int frame;
        private long sequence;
        private object owner;
        private Vector3 position;
        internal int Count { get; private set; }

        internal HandoffStability(int frame, long sequence)
        {
            this.frame = frame;
            this.sequence = sequence;
        }

        internal bool Observe(bool readable, object current, Vector3 pos, int nextFrame, long nextSeq)
        {
            if (!readable || current == null || !ReferenceEquals(owner, current) || !pos.Equals(position))
                Count = 0;
            owner = current;
            position = pos;
            if (nextSeq <= sequence || nextFrame <= frame) return false;
            frame = nextFrame;
            sequence = nextSeq;
            if (readable && current != null) Count++;
            return Count >= 2;
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        // A foreground decision can own input after arrival. Keep field-input readiness unchanged.
        internal static bool NativeArrivalFocus(UI popup, DialogueUI dialogue, RewardInven arrivalReward = null)
        {
            var owner = dialogue != null ? dialogue.gameObject : popup != null ? popup.gameObject : null;
            if (owner == null || !owner.activeInHierarchy || (dialogue != null && popup != null &&
                popup.gameObject != owner) || IsOverworldInterrupted(FieldSystem.instance, dialogue != null, arrivalReward)) return false;
            // Multiple PlayerStops can coexist. Only the foreground owner's stop may be discounted.
            bool ownsStop = false;
            if (PlayerStop.AllPlayerStops != null)
                foreach (var stop in PlayerStop.AllPlayerStops)
                {
                    if (stop == null || !stop.isActiveAndEnabled || (dialogue != null && stop == dialogue.DialoguePlayerStop)) continue;
                    if (!stop.transform.IsChildOf(owner.transform)) return false;
                    ownsStop = true;
                }
            return arrivalReward == null || (ReferenceEquals(popup, arrivalReward) && ownsStop);
        }

        // StageSystem.StageStart can open a Soul reward before field input resumes.
        // Verify only the handoff. The player still has to claim the reward separately.
        private static bool ParkArrivalReward(WorldSnapshotDto s)
        {
            var reward = s.rewardDetail;
            return s.overworld.stageKey == "Stage2_2" && s.runMeta != null && s.runMeta.stageNum == 3 &&
                s.runMeta.stageKey == s.overworld.stageKey && s.overworld.movementLocked &&
                s.activeUiType == null && reward != null && !reward.cancelConfirmOpen && reward.confirmOnly != true &&
                reward.itemCount == 1 && reward.items != null && reward.items.Count == 1 &&
                reward.items[0] != null && reward.items[0].key == GameDataEditor.GDEItemKeys.Item_Misc_Soul &&
                reward.items[0].stackCount > 0 &&
                s.availableWorldActions.Any(a => a != null && a.enabled && a.commandType == "reward_claim_all");
        }

        internal static bool StageArrivalModal(WorldSnapshotDto s)
        {
            if (s == null || s.overworld == null || s.decisionReadiness != "READY" ||
                !s.overworld.arrivalFocusBound || s.overworld.fullMapOpen || s.overworld.failedGates == null ||
                s.overworld.failedGates.Any(g => g != "no_movement_lock" && !(g == "no_interruption" &&
                    (s.sceneMode == "dialogue" || s.sceneMode == "reward"))) ||
                s.overworld.gates == null || !s.overworld.gates.ContainsKey("camera_settled") ||
                !s.overworld.gates["camera_settled"] || s.availableWorldActions == null) return false;
            if (s.sceneMode == "reward") return ParkArrivalReward(s);
            if (s.sceneMode == "dialogue" && s.dialogue != null &&
                (s.activeUiType == null || s.activeUiType == "DialogueUI"))
                return s.availableWorldActions.Any(a => a != null && a.enabled &&
                    a.commandType == (s.dialogue.isChoice ? "dialogue_choose" : "dialogue_advance"));
            if (s.sceneMode != "modal_popup" || string.IsNullOrEmpty(s.activeUiType)) return false;
            if (s.activeUiType == "UnlockWindow" && s.eventOutcomeWindowInstanceId.HasValue &&
                s.availableWorldActions.Any(a => a != null && a.enabled && a.commandType == "world_cancel_ui")) return true;
            return s.availableWorldActions.Any(a => {
                object index;
                return a != null && a.enabled && a.commandType == "ui_click_button" && a.payload != null &&
                    a.payload.TryGetValue("optionIndex", out index) && index is int &&
                    WorldStateReader.IsPopupButtonPublished(s, (int)index);
            });
        }

        internal static bool StageArrived(WorldSnapshotDto before, WorldSnapshotDto after, string target, int number)
        {
            if (before == null || after == null || string.IsNullOrEmpty(target) || string.IsNullOrEmpty(before.sessionId) ||
                after.sessionId != before.sessionId || after.sequence <= before.sequence ||
                !WorldStateReader.IsValidStateHash(after.stateHash) || after.unitySceneName != "Field" ||
                after.decisionReadiness != "READY" || after.runMeta == null || !after.runMeta.gameStarted ||
                after.runMeta.stageKey != target || after.runMeta.stageNum != number ||
                (before.overworld != null && before.overworld.stageKey == target) ||
                before.party == null || before.party.Count == 0 || before.party.Any(p => p == null || string.IsNullOrEmpty(p.key)) ||
                after.party == null || after.party.Any(p => p == null) ||
                !before.party.Select(p => p.key).SequenceEqual(after.party.Select(p => p.key))) return false;
            var map = after.overworld;
            if (map == null || map.stageKey != target || map.fullMapOpen ||
                (!(map.playerX.HasValue && map.playerY.HasValue) && !(target == EndgameTrueEndingActions.UnknownSpaceKey &&
                    map.worldX.HasValue && map.worldY.HasValue))) return false;
            if (!map.mapReady && (map.visibleTiles == null || map.visibleTiles.Count == 0) && !map.nativeArrivalMap) return false;
            if (after.sceneMode == "reward" && (!CampActions.IsCampField(before) ||
                before.activeSaveSlot == null || after.activeSaveSlot == null ||
                string.IsNullOrEmpty(before.activeSaveSlot.slotName) ||
                before.activeSaveSlot.slotName != after.activeSaveSlot.slotName ||
                before.activeSaveSlot.index != after.activeSaveSlot.index)) return false;
            if (StageArrivalModal(after)) return true;
            return !map.movementLocked && (after.sceneMode == "overworld" && after.activeUiType == null ||
                after.sceneMode == "camp" && map.isCamp);
        }

        // Native FieldSystem.CampfireMap and StageStart choose these keys from StageNum.
        internal static string CampForNumber(int n)
        {
            switch (n) {
                case 1: case 2: return "Stage_Camp";
                case 3: case 4: return "Stage2_Camp";
                case 5: return "Stage3_Camp";
                case 6: return "Stage4_Camp";
                default: return null;
            }
        }

        private static string FieldAfterCamp(int n)
        {
            switch (n) {
                case 1: return "Stage1_2";
                case 2: return "Stage2_1";
                case 3: return "Stage2_2";
                case 4: return "Stage3";
                case 5: return "Stage4";
                case 6: return EndgameTrueEndingActions.UnknownSpaceKey;
                default: return null;
            }
        }

        private static bool HasRenderedGraphic(GameObject root)
        {
            return root.GetComponentsInChildren<UnityEngine.UI.Graphic>().Any(g => g.isActiveAndEnabled &&
                !g.canvasRenderer.cull && g.color.a > 0 && g.canvasRenderer.GetInheritedAlpha() > 0);
        }

        internal static bool AllowsCharStatHandoff(string command, bool managerOwned, bool foreground)
        {
            return managerOwned && foreground && (command == "char_stat_close" || command == "close_char_stat");
        }

        // Only the native, manager-owned CharstatClose path opts in. Generic buttons never get here.
        private WorldTriggerResult CloseBoundCharStat(WorldSnapshotDto before, CommandRequest request, CharStatV4 source)
        {
            var save = SaveBinding.Capture();
            var ledger = ProtectedLedger.Capture(save, true);
            string id = request.commandId, fingerprint = BridgeProtocol.ComputeRequestFingerprint(request);
            string sourceToken = before.sessionId + "/charstat/" + source.GetInstanceID() + "/" + before.charStatGeneration;
            var stability = new HandoffStability(Time.frameCount, before.sequence);
            var sourceScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var presentation = new HandoffPresentation();
            if (ledger == null || before.charStatGeneration <= 0 || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(before.sessionId))
                return WorldTriggerResult.Reject(409, "ACTION_EVIDENCE_UNVERIFIED", "Source binding or protected ledger unavailable.", before);
            UIManager.CharstatClose();
            var result = WorldTriggerResult.PendingEvaluation(before, "CharstatClose", (latest, timeout) =>
            {
                var ui = UIManager.inst;
                var owner = UIManager.NowActiveUI;
                var stage = StageSystem.instance;
                var field = FieldSystem.instance;
                var after = ProtectedLedger.Capture(save, true);
                if (latest == null || latest.sessionId != before.sessionId || latest.charStatGeneration != before.charStatGeneration ||
                    (source != null && source.isActiveAndEnabled) || id != request.commandId ||
                    fingerprint != BridgeProtocol.ComputeRequestFingerprint(request) || after == null)
                    return CustomSettleDecision.Unknown(409, "ACTION_EVIDENCE_UNVERIFIED", "Save or conservation check failed.", "UNVERIFIED");
                if (!ledger.Same(after))
                {
                    var changed = CustomSettleDecision.Unknown(409, "ACTION_EVIDENCE_UNVERIFIED",
                        "Protected state changed during the UI transition.", "PARTIAL_HANDOFF");
                    if (source == null || !source.isActiveAndEnabled)
                    {
                        changed.evidenceType = "FACTORED_PARTIAL_EFFECT";
                        changed.provenFacts = new List<string> { "bound_source_closed", "protected_ledger_changed" };
                        changed.openQuestions = new List<string> { "destination_and_cause_of_delta" };
                        changed.riskTier = "REVERSIBLE";
                        changed.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
                    }
                    return changed;
                }
                bool clear = ui != null && ui.LoadingObejct != null && !ui.LoadingObejct.activeInHierarchy &&
                    ui.BlackOut != null && !ui.BlackOut.activeInHierarchy && ui.FadeColorAni != null &&
                    !HasRenderedGraphic(ui.FadeColorAni.gameObject) && ui.FadePlayerstop != null &&
                    !ui.FadePlayerstop.isActiveAndEnabled && (source == null || !source.isActiveAndEnabled);
                bool visibleUi = owner != null && !owner.Destoryed && owner.isActiveAndEnabled &&
                    !ReferenceEquals(owner, source) && HasRenderedGraphic(owner.gameObject);
                bool visibleField = owner == null && latest.sceneMode == "overworld" && stage != null && stage.Map != null &&
                    field != null && field.Player != null && field.Player.activeInHierarchy &&
                    field.Player.GetComponentsInChildren<Renderer>().Any(r => r.enabled && r.isVisible);
                object destination = null;
                Vector3 pos = Vector3.zero;
                string kind = null, token = null;
                if (visibleUi)
                {
                    destination = owner;
                    pos = owner.transform.position;
                    kind = owner.GetType().Name;
                    token = "ui/" + owner.GetInstanceID();
                }
                else if (visibleField)
                {
                    destination = stage.Map;
                    pos = field.Player.transform.position;
                    kind = "overworld";
                    token = "map/" + stage.GetInstanceID();
                }
                else if (clear && owner == null)
                {
                    var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                    var camera = Camera.main;
                    if (scene != sourceScene && scene.isLoaded && camera != null && camera.isActiveAndEnabled &&
                        camera.targetTexture == null && !string.IsNullOrEmpty(scene.name))
                    {
                        var planes = GeometryUtility.CalculateFrustumPlanes(camera);
                        var rendered = UnityEngine.Object.FindObjectsOfType<Renderer>().Where(r =>
                            r.gameObject.scene == scene && r.enabled && r.isVisible &&
                            (camera.cullingMask & (1 << r.gameObject.layer)) != 0 && GeometryUtility.TestPlanesAABB(planes, r.bounds))
                            .OrderBy(r => r.GetInstanceID()).FirstOrDefault();
                        destination = rendered;
                        pos = camera.transform.position;
                        kind = "scene";
                        token = "scene/" + scene.handle;
                    }
                }
                if (stability.Observe(clear && presentation.Matches(destination, pos), destination, pos, presentation.Frame, latest.sequence))
                {
                    var d = CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "SETTLED_HANDOFF", "Destination settled.", null, null, "WORLD_SETTLED_HANDOFF");
                    d.handoff = new WorldHandoffDto { sourceToken = sourceToken, destinationKind = kind,
                        destinationToken = before.sessionId + "/" + token, stableFrames = stability.Count,
                        saveBindingMatched = true, conservationComplete = true, unexpectedDeltaCount = 0 };
                    d.riskTier = "REVERSIBLE"; d.retryPolicy = "REOBSERVE_AND_DECIDE";
                    d.provenFacts = new List<string> { "source_closed", "destination_stable", "protected_ledgers_unchanged" };
                    d.openQuestions = new List<string>();
                    return d;
                }
                if (clear && !timeout) presentation.Request(ui, destination, pos);
                return timeout ? CustomSettleDecision.Unknown(409, "ACTION_EVIDENCE_UNVERIFIED", "Destination did not settle.", "UNVERIFIED") : CustomSettleDecision.Continue();
            });
            result.unreadableDecision = CustomSettleDecision.Unknown(409, "ACTION_EVIDENCE_UNVERIFIED", "Settlement observation unavailable.", "UNVERIFIED");
            return result;
        }
    }
}
