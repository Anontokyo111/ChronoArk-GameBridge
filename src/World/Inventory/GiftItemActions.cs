using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using GameDataEditor;
using TMPro;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed class GiftWindowDto
    {
        public string modalSessionId, mode, prompt;
        public string rewardDestination = "profile_friendship";
        public List<GiftEntryDto> entries = new List<GiftEntryDto>();
        public bool canConfirm;
    }

    internal sealed class GiftEntryDto
    {
        public int index;
        public string displayName;
        public int? icon;
    }

    internal static class GiftItemActions
    {
        internal const string Confirm = "gift_item_confirm";
        internal sealed class Generation
        {
            internal string token = Guid.NewGuid().ToString("N");
            internal SaveBinding save;
            internal bool used;
        }
        private static readonly ConditionalWeakTable<GiftItemWindow, Generation> generations =
            new ConditionalWeakTable<GiftItemWindow, Generation>();
        internal static Generation Owner(GiftItemWindow ui)
        {
            return generations.GetValue(ui, unused => new Generation { save = SaveBinding.Capture() });
        }
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        internal static T Read<T>(object obj, string name)
        {
            return (T)obj.GetType().GetField(name, Private).GetValue(obj);
        }
        internal static bool Visible(Transform t)
        {
            if (!t.gameObject.activeInHierarchy) return false;
            foreach (var g in t.GetComponentsInParent<CanvasGroup>())
                if (g.isActiveAndEnabled && g.alpha <= 0) return false;
            return true;
        }

        internal static List<string> Inspect(GiftItemWindow ui, GiftWindowDto dto, out FriendShipVendingUI parent)
        {
            parent = Read<FriendShipVendingUI>(ui, "Main");
            var owner = Owner(ui);
            bool list = Read<bool>(ui, "IsListMode");
            dto.modalSessionId = owner.token;
            dto.mode = list ? "list" : "single";
            if (ui.PressAnyKey != null && Visible(ui.PressAnyKey.transform))
            {
                var prompt = ui.PressAnyKey.GetComponentsInChildren<TMP_Text>().FirstOrDefault(
                    t => t.isActiveAndEnabled && !t.canvasRenderer.cull && Visible(t.transform));
                if (prompt != null) dto.prompt = WorldStateReader.Clean(prompt.text);
            }
            var rows = ui.ItemContainer.GetComponentsInChildren<GiftItemEntry>();
            var data = list ? Read<List<GDEItem_FriendshipData>>(ui, "DataList") :
                new List<GDEItem_FriendshipData> { Read<GDEItem_FriendshipData>(ui, "Data") };
            var keys = new List<string>();
            var artwork = new List<Sprite>();
            bool bound = data != null && data.Count == rows.Length && rows.Length > 0;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                var name = row.ItemName;
                bool nameVisible = name != null && name.isActiveAndEnabled && !name.canvasRenderer.cull &&
                    name.color.a > 0 && name.canvasRenderer.GetInheritedAlpha() > 0 && Visible(name.transform);
                // Co_Init and Co_InitList both attach GiftItemEntry to ItemContainer. The single
                // presentation can keep ItemName inactive while displaying ItemIcon.
                int? appearance = ReadGiftArtwork(row.ItemIcon, artwork) ?? ReadGiftArtwork(row.ItemIconEffect, artwork);
                var entry = DescribeEntry(i, nameVisible ? name.text : null, appearance);
                if (entry == null) { bound = false; continue; }
                dto.entries.Add(entry);
                if (bound && data[i] != null && ReferenceEquals(data[i], Read<GDEItem_FriendshipData>(row, "Data")) && !string.IsNullOrEmpty(data[i].Key))
                    keys.Add(data[i].Key);
                else bound = false;
            }
            dto.canConfirm = bound && !owner.used && owner.save != null && owner.save.Matches() &&
                ReferenceEquals(ui, UIManager.NowActiveUI) && !ui.Destoryed && ui.isActiveAndEnabled &&
                UnityEngine.Object.FindObjectsOfType<GiftItemWindow>().Length == 1 &&
                (ReferenceEquals(parent, null) || (parent != null && parent.IsPlay &&
                    ReferenceEquals(Read<GiftItemWindow>(parent, "GiftItemObj"), ui))) &&
                Ready(ui);
            return dto.canConfirm ? keys : null;
        }

        private static int? ReadGiftArtwork(UnityEngine.UI.Image image, List<Sprite> artwork)
        {
            return image != null && Visible(image.transform)
                ? WorldStateReader.ReadVisibleArtwork(image, artwork) : null;
        }

        internal static GiftEntryDto DescribeEntry(int index, string renderedName, int? appearance)
        {
            string label = string.IsNullOrEmpty(renderedName) ? null : WorldStateReader.Clean(renderedName);
            if (string.IsNullOrWhiteSpace(label)) label = null;
            return label == null && !appearance.HasValue ? null
                : new GiftEntryDto { index = index, displayName = label, icon = appearance };
        }

        internal static bool OwnsOrContendsForInput(GiftItemWindow ui)
        {
            if (ReferenceEquals(UIManager.NowActiveUI, ui)) return true;
            // Update reads anyKeyDown even if another UI claims focus. Hide lower writes
            // until that conflict resolves, and publish no entries from the background UI.
            try { return ui.isActiveAndEnabled && Read<bool>(ui, "On"); }
            catch (Exception) { return true; }
        }

        internal static void Publish(WorldSnapshotDto snap, GiftItemWindow ui)
        {
            snap.sceneMode = "gift_item";
            var dto = snap.giftItemWindow = new GiftWindowDto();
            try
            {
                if (!ReferenceEquals(ui, UIManager.NowActiveUI) || !ui.isActiveAndEnabled ||
                    UnityEngine.Object.FindObjectsOfType<GiftItemWindow>().Length != 1 || !Visible(ui.transform)) return;
                FriendShipVendingUI parent;
                Inspect(ui, dto, out parent);
                if (snap.writeProtection != null && snap.writeProtection.drawWriteBlocked) dto.canConfirm = false;
                if (dto.canConfirm) snap.availableWorldActions.Add(WorldStateReader.MakeAction(Confirm, "Confirm", "Claim the displayed friendship gifts for the profile",
                    new Dictionary<string, object> { { "modalSessionId", dto.modalSessionId } }));
            }
            catch (Exception) { dto.canConfirm = false; }
        }

        internal static Dictionary<string, int> Counts(SaveBinding save)
        {
            if (!save.Matches() || save.data.FriendShipItems == null) return null;
            var counts = new Dictionary<string, int>();
            foreach (var row in save.data.FriendShipItems)
            {
                if (string.IsNullOrEmpty(row.Key) || row.Stack < 0 || counts.ContainsKey(row.Key)) return null;
                counts.Add(row.Key, row.Stack);
            }
            return counts;
        }

        internal static bool Exact(Dictionary<string, int> before, Dictionary<string, int> after,
            Dictionary<string, int> expected, out long credited)
        {
            credited = 0;
            if (before == null || after == null || expected == null) return false;
            bool exact = true;
            foreach (string k in before.Keys.Union(after.Keys).Union(expected.Keys))
            {
                int a, b, want;
                bool had = before.TryGetValue(k, out a), has = after.TryGetValue(k, out b);
                expected.TryGetValue(k, out want);
                int delta = b - a;
                if (want > 0 && delta > 0) credited += delta;
                if (delta != want || !has || (!had && want == 0)) exact = false;
            }
            return exact;
        }

        internal static bool Press(Generation owner, Func<bool> ready, Action disable, Action press)
        {
            if (owner.used || !ready()) return false;
            owner.used = true;
            disable();
            press();
            return true;
        }
        // Save() catches serialization failures. Observe its synchronous success logs inside
        // PressKey, after XMLSerialize has disposed both streams, without reading save files.
        internal sealed class SaveWitness
        {
            internal int completed;
            internal bool failed;
            internal void Observe(string message, string trace, LogType type)
            {
                if (message == null) return;
                bool success = message.StartsWith("\uC138\uC774\uBE0C \uC644\uB8CC. \uD30C\uC77C \uD06C\uAE30 : ", StringComparison.Ordinal);
                bool error = message.StartsWith("Failed to serialize data:", StringComparison.Ordinal);
                if (!success && !error) return;
                var frames = new System.Diagnostics.StackTrace().GetFrames();
                if (frames == null || !frames.Any(f => f.GetMethod().DeclaringType == typeof(SaveManager) &&
                    f.GetMethod().Name == "FriendShipItemAdd") || !frames.Any(f =>
                    f.GetMethod().DeclaringType == typeof(GiftItemWindow) && f.GetMethod().Name == "PressKey")) return;
                if (success && type == LogType.Log) completed++;
                if (error) failed = true;
            }
        }

        internal static bool Ready(GiftItemWindow ui)
        {
            var group = ui.GetComponent<CanvasGroup>();
            return Read<bool>(ui, "On") && Read<bool>(ui, "PressStart") && group != null &&
                group.alpha > 0 && !DG.Tweening.DOTween.IsTweening(group, false);
        }

        internal static bool Trigger(GiftItemWindow ui, Generation owner)
        {
            var method = typeof(GiftItemWindow).GetMethod("PressKey", Private);
            var on = typeof(GiftItemWindow).GetField("On", Private);
            return method != null && Press(owner, () => Ready(ui),
                () => on.SetValue(ui, false), () => method.Invoke(ui, null));
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        internal static CustomSettleDecision EvaluateGiftPouchOpen(bool consumed, bool windowBound, bool timedOut, string detail)
        {
            if (!timedOut && (!consumed || !windowBound)) return CustomSettleDecision.Continue();
            var decision = consumed && windowBound
                ? CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "GIFT_WINDOW_OPENED",
                    "The Friendship Pouch was consumed and its gift window opened.", detail, "GiftItemWindow", "GIFT_WINDOW_OPENED")
                : CustomSettleDecision.Unknown(504, "GIFT_POUCH_OPEN_UNVERIFIED",
                    "Could not verify both pouch consumption and its gift window.", "GIFT_POUCH_OPEN_UNVERIFIED", detail);
            decision.riskTier = "IRREVERSIBLE";
            decision.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
            decision.provenFacts = new List<string>();
            if (consumed) decision.provenFacts.Add("inventory_item_consumed");
            if (windowBound) decision.provenFacts.Add("gift_window_opened");
            return decision;
        }

        private WorldTriggerResult ClaimGift(WorldSnapshotDto before, CommandRequest request)
        {
            var reject = WorldTriggerResult.Reject(409, "GIFT_WINDOW_NOT_READY", "Gift window binding unavailable.", before);
            if (before.giftItemWindow == null || !before.giftItemWindow.canConfirm || request.payload == null ||
                request.payload.modalSessionId != before.giftItemWindow.modalSessionId || request.expectedStateHash != before.stateHash)
                return reject;
            var ui = UIManager.NowActiveUI as GiftItemWindow;
            if (ui == null) return reject;
            FriendShipVendingUI parent;
            var dto = new GiftWindowDto();
            var owner = GiftItemActions.Owner(ui);
            List<string> keys;
            try { keys = GiftItemActions.Inspect(ui, dto, out parent); }
            catch (Exception) { return reject; }
            if (keys == null || dto.modalSessionId != request.payload.modalSessionId) return reject;
            var expected = keys.GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count());
            var baseline = GiftItemActions.Counts(owner.save);
            var ledger = ProtectedLedger.Capture(owner.save, false);
            if (baseline == null || ledger == null) return reject;
            bool exception = false;
            var writes = new GiftItemActions.SaveWitness();
            Application.logMessageReceived += writes.Observe;
            try { if (!GiftItemActions.Trigger(ui, owner)) return reject; }
            catch (Exception) { exception = true; }
            finally { Application.logMessageReceived -= writes.Observe; }
            exception = exception || writes.failed || writes.completed != keys.Count;
            long immediateCredit;
            bool immediateExact = GiftItemActions.Exact(baseline, GiftItemActions.Counts(owner.save), expected, out immediateCredit);
            var result = WorldTriggerResult.PendingEvaluation(before, "GiftItemWindow.PressKey", (latest, timeout) =>
            {
                long credited;
                bool exact = GiftItemActions.Exact(baseline, GiftItemActions.Counts(owner.save), expected, out credited);
                bool replaced = UnityEngine.Object.FindObjectsOfType<GiftItemWindow>().Any(w => !ReferenceEquals(w, ui));
                bool closed = ui == null || !ui.gameObject.activeInHierarchy;
                bool conserved = latest != null && latest.sessionId == before.sessionId && ledger.Same(ProtectedLedger.Capture(owner.save, false));
                if (!exact) credited = Math.Max(immediateCredit, credited);
                return GiftDecision(dto.modalSessionId, keys.Count, credited, exact, closed, conserved,
                    ReferenceEquals(parent, null) || (parent != null && !parent.IsPlay), exception, replaced, timeout);
            });
            result.unreadableDecision = GiftDecision(dto.modalSessionId, keys.Count, immediateCredit, immediateExact,
                false, false, false, true, false, true);
            return result;
        }

        internal static CustomSettleDecision GiftDecision(string token, int count, long credited, bool exact,
            bool closed, bool conserved, bool parentReleased, bool exception, bool replaced, bool timeout)
        {
            bool ok = count > 0 && count == credited && !exception && !replaced && exact && conserved && closed && parentReleased;
            if (!ok && !timeout && !exception && !replaced && exact && conserved && !closed) return CustomSettleDecision.Continue();
            var d = ok ? CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "GIFT_CLAIM_SETTLED", "Displayed gifts credited.", null, null, "GIFT_ITEMS_CLAIMED") :
                CustomSettleDecision.Unknown(409, "GIFT_CLAIM_UNVERIFIED", "Gift claim could not be fully verified.", "GIFT_CLAIM_UNVERIFIED");
            d.giftClaim = new GiftClaimDto { modalSessionId = token, expectedCount = count,
                creditedCount = credited, exactDeltaMatched = exact, windowClosed = closed };
            d.riskTier = "IRREVERSIBLE"; d.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
            d.provenFacts = new List<string>(); d.openQuestions = new List<string>();
            if (credited > 0) d.provenFacts.Add("friendship_items_credited:" + credited);
            if (!ok) { d.openQuestions.Add("complete_native_claim"); if (credited > 0) d.evidenceType = "FACTORED_PARTIAL_EFFECT"; }
            return d;
        }
    }
}
