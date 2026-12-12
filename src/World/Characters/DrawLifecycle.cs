using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed class DrawStateDto
    {
        public int soulstones;
        public int purchaseCount;
        public List<string> lucySkills;
    }

    internal sealed class DrawCandidateDto
    {
        public string candidateId;
        public string instanceGuid;
        public string nativeSkillKey;
        public string name;
    }

    internal sealed class DrawEvidenceDto
    {
        public string requestId;
        public string purchaseCommandId;
        public string operationId;
        public string actionType;
        public string targetCharacter;
        public string stage;
        public string candidateSetId;
        public string candidateId;
        public string candidateInstanceGuid;
        public string nativeSkillKey;
        public string drawVersion;
        public string sessionId;
        public DrawStateDto before;
        public DrawStateDto after;
        public int expectedCost;
        public string expectedEffect;
        public string observedEffect;
        public string verificationStatus;
        public long evidenceSequence;
        public string reason;
        public List<DrawCandidateDto> candidates;

        internal DrawEvidenceDto Clone()
        {
            var clone = (DrawEvidenceDto)MemberwiseClone();
            clone.before = CopyState(before);
            clone.after = CopyState(after);
            if (candidates != null)
            {
                clone.candidates = new List<DrawCandidateDto>();
                foreach (DrawCandidateDto item in candidates)
                    clone.candidates.Add(new DrawCandidateDto
                    {
                        candidateId = item.candidateId, instanceGuid = item.instanceGuid,
                        nativeSkillKey = item.nativeSkillKey, name = item.name
                    });
            }
            return clone;
        }

        private static DrawStateDto CopyState(DrawStateDto state)
        {
            return state == null ? null : new DrawStateDto
            {
                soulstones = state.soulstones, purchaseCount = state.purchaseCount,
                lucySkills = new List<string>(state.lucySkills)
            };
        }
    }

    // Command history is session-scoped. These durable markers prevent Draw replay after a restart.
    internal sealed class DrawJournal
    {
        private readonly string directory;
        internal readonly bool recoveryRequired;

        internal DrawJournal(string directory)
        {
            this.directory = directory;
            try
            {
                Directory.CreateDirectory(directory);
                recoveryRequired = Directory.GetFiles(directory, "*.open").Length != 0;
            }
            catch (Exception) { recoveryRequired = true; }
        }

        internal bool Reserve(string commandId)
        {
            string path;
            using (var sha = SHA256.Create())
                path = Path.Combine(directory, BitConverter.ToString(sha.ComputeHash(
                    Encoding.UTF8.GetBytes(commandId))).Replace("-", "") + ".used");
            try
            {
                CreateMarker(path);
                return true;
            }
            catch (IOException)
            {
                if (File.Exists(path)) return false;
                throw;
            }
        }

        internal void Begin(string operationId, string commandId, string sessionId)
        {
            WriteMarker(Path.Combine(directory, operationId + ".open"), FileMode.CreateNew,
                new { stage = "PURCHASE_SUBMITTED", operationId, commandId, sessionId });
        }

        internal void RecordSelection(string operationId, string commandId, string candidateId)
        {
            WriteMarker(Path.Combine(directory, operationId + ".open"), FileMode.Append,
                new { stage = "SELECTION_SUBMITTED", operationId, commandId, candidateId });
        }

        internal void Complete(string operationId)
        {
            File.Move(Path.Combine(directory, operationId + ".open"),
                Path.Combine(directory, operationId + ".done"));
        }

        private static void CreateMarker(string path)
        {
            WriteMarker(path, FileMode.CreateNew, new { reserved = true });
        }

        private static void WriteMarker(string path, FileMode mode, object record)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(StateSerializer.SerializeObject(record, indented: false) + "\n");
            using (var file = new FileStream(path, mode, FileAccess.Write, FileShare.Read,
                4096, FileOptions.WriteThrough))
            {
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true);
            }
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        private readonly INativeDrawPrimitives drawPrimitives;
        private readonly DrawJournal drawJournal;
        private DrawOperation drawOperation;
        private volatile bool drawWriteBlocked;
        private bool drawRecoveryRequired;
        internal bool IsDrawWriteBlocked { get { return drawWriteBlocked; } }

        internal sealed class DrawNativeState
        {
            internal object run;
            internal DrawStateDto values;
            internal int? quote;
        }

        internal sealed class DrawCandidate
        {
            internal object skill;
            internal object button;
            internal object ownerPage;
            internal string guid;
            internal string key;
            internal string name;
            internal bool canClick;

            internal DrawCandidate Clone() { return (DrawCandidate)MemberwiseClone(); }
        }

        internal sealed class DrawModal
        {
            internal object handle;
            internal bool mandatory;
            internal bool hasDrawDelegate;
            internal List<DrawCandidate> candidates = new List<DrawCandidate>();
        }

        internal interface INativeDrawPrimitives
        {
            DrawNativeState ReadState();
            object ReadPurchasePage();
            DrawModal ReadModal();
            void Purchase(object page);
            void Select(object button);
        }

        private sealed class DrawOperation
        {
            internal string id = Guid.NewGuid().ToString("N");
            internal string setId = Guid.NewGuid().ToString("N");
            internal string version = Guid.NewGuid().ToString("N");
            internal string purchaseId;
            internal string sessionId;
            internal string stage = "PURCHASE_SUBMITTED";
            internal object page;
            internal DrawNativeState paid;
            internal DrawModal modal;
            internal List<DrawCandidateDto> candidates = new List<DrawCandidateDto>();
        }

        private DrawEvidenceDto DescribePendingDraw()
        {
            if (drawOperation == null) return null;
            var op = drawOperation;
            var view = new DrawEvidenceDto
            {
                purchaseCommandId = op.purchaseId, operationId = op.id, candidateSetId = op.setId,
                targetCharacter = "Lucy", stage = op.stage, drawVersion = op.version,
                sessionId = op.sessionId
            };
            if (op.stage == "SELECTION_PENDING")
            {
                try
                {
                    var current = drawPrimitives.ReadState();
                    var modal = drawPrimitives.ReadModal();
                    if (SamePaidState(op.paid, current) && SameModal(op, modal))
                        view.candidates = op.candidates.FindAll(c => modal.candidates.Exists(
                            item => item.guid == c.instanceGuid && item.canClick));
                    else view.stage = "SELECTION_UNVERIFIED";
                }
                catch (Exception) { view.stage = "SELECTION_UNVERIFIED"; }
            }
            return view.Clone();
        }

        private WorldTriggerResult PurchaseDraw(CommandRequest request, WorldSnapshotDto before)
        {
            if (drawPrimitives == null || drawJournal == null)
                return WorldTriggerResult.Reject(503, "DRAW_UNAVAILABLE", "Draw journal is unavailable.", before);

            var payload = request.payload ?? new CommandPayload();
            if (payload.charIndex.HasValue || !string.IsNullOrEmpty(payload.characterKey)
                || HasDrawSelectionFields(payload))
                return WorldTriggerResult.Reject(400, "DRAW_TARGET_INVALID", "Draw purchase targets current-run Lucy.", before);
            if (pendingUpgrade != null || before.sceneMode != "char_stat" || drawPrimitives.ReadModal() != null)
                return WorldTriggerResult.Reject(409, "DRAW_PURCHASE_CONFLICT", "A purchase requires an unblocked character sheet.", before);
            if (string.IsNullOrEmpty(request.expectedStateHash))
                return WorldTriggerResult.Reject(400, "DRAW_STATE_REQUIRED", "Draw purchase requires expectedStateHash.", before);

            var page = drawPrimitives.ReadPurchasePage();
            var start = drawPrimitives.ReadState();
            if (page == null || !ValidState(start) || !start.quote.HasValue || start.quote.Value < 0
                || start.values.purchaseCount >= 8 || start.values.soulstones < start.quote.Value
                || string.IsNullOrEmpty(before.sessionId))
                return WorldTriggerResult.Reject(409, "DRAW_PURCHASE_INELIGIBLE", "Draw button, price, balance or native state is unavailable.", before);

            var op = new DrawOperation { purchaseId = request.commandId, sessionId = before.sessionId, page = page };
            try
            {
                if (!drawJournal.Reserve(request.commandId))
                    return WorldTriggerResult.Reject(409, "DRAW_REQUEST_ALREADY_RECORDED", "Draw request was previously reserved.", before);
                drawJournal.Begin(op.id, op.purchaseId, op.sessionId);
            }
            catch (Exception)
            {
                drawWriteBlocked = drawRecoveryRequired = true;
                return WorldTriggerResult.Reject(503, "DRAW_JOURNAL_UNAVAILABLE", "Draw intent could not be safely recorded.", before);
            }

            drawOperation = op;
            drawWriteBlocked = true;
            bool purchaseReturned = false;
            try
            {
                drawPrimitives.Purchase(page);
                purchaseReturned = true;
            }
            catch (Exception) { }

            var after = TryReadDrawState();
            var evidence = CreateDrawEvidence(request, before, op, start, after, start.quote.Value);
            if (!ValidState(after) || !ReferenceEquals(start.run, after.run))
                return DrawUncertain(before, op, evidence, false, "PURCHASE_STATE_UNREADABLE");

            bool paid = (long)start.values.soulstones - after.values.soulstones == start.quote.Value
                && (long)after.values.purchaseCount - start.values.purchaseCount == 1
                && SameSkills(start.values.lucySkills, after.values.lucySkills, null);
            if (!paid)
            {
                bool changed = !SamePaidState(start, after);
                return DrawUncertain(before, op, evidence, changed, "PURCHASE_DELTA_NOT_EXACT");
            }

            DrawModal modal = TryReadDrawModal();
            if (!purchaseReturned || !ValidDrawModal(modal, page))
                return DrawUncertain(before, op, evidence, true, "PAID_WITHOUT_ATTRIBUTED_SELECTION");

            op.modal = new DrawModal
            {
                handle = modal.handle, mandatory = modal.mandatory, hasDrawDelegate = modal.hasDrawDelegate,
                candidates = modal.candidates.ConvertAll(candidate => candidate.Clone())
            };
            op.paid = after;
            foreach (DrawCandidate candidate in modal.candidates)
                op.candidates.Add(new DrawCandidateDto
                {
                    candidateId = Guid.NewGuid().ToString("N"), instanceGuid = candidate.guid,
                    nativeSkillKey = candidate.key, name = candidate.name
                });

            op.stage = "SELECTION_PENDING";
            evidence.candidates = op.candidates;
            evidence.stage = op.stage;
            evidence.observedEffect = "EXACT_PURCHASE_AND_SELECTION";
            evidence.verificationStatus = "PURCHASE_CONFIRMED";
            evidence.reason = "EXACT_NATIVE_PURCHASE";
            return WorldTriggerResult.Verified(before, "Draw purchase verified; selection pending.",
                DrawVerification(evidence, true));
        }

        private WorldTriggerResult SelectDraw(CommandRequest request, WorldSnapshotDto before)
        {
            var op = drawOperation;
            var p = request.payload ?? new CommandPayload();
            if (op == null || op.stage != "SELECTION_PENDING")
                return WorldTriggerResult.Reject(409, "DRAW_SELECTION_UNAVAILABLE", "No attributed Draw selection can be executed.", before);
            if (p.modalCancel == true || p.optionIndex.HasValue || p.modalOptionIndex.HasValue
                || p.charIndex.HasValue || !string.IsNullOrEmpty(p.characterKey)
                || !string.IsNullOrEmpty(p.modalSessionId) || p.modalRevision.HasValue || !string.IsNullOrEmpty(p.modalOptionId)
                || p.drawOperationId != op.id || p.drawCandidateSetId != op.setId
                || p.drawVersion != op.version)
                return WorldTriggerResult.Reject(409, "DRAW_BINDING_MISMATCH", "Expected the Draw operation, candidate set and version.", before);

            var chosen = op.candidates.Find(c => c.candidateId == p.drawCandidateId);
            if (chosen == null)
                return WorldTriggerResult.Reject(409, "DRAW_CANDIDATE_MISMATCH", "Candidate is not part of this purchase.", before);

            var start = TryReadDrawState();
            var evidence = CreateDrawEvidence(request, before, op, start, null, 0);
            evidence.candidateId = chosen.candidateId;
            evidence.candidateInstanceGuid = chosen.instanceGuid;
            evidence.nativeSkillKey = chosen.nativeSkillKey;
            evidence.candidates = op.candidates;
            var modal = TryReadDrawModal();
            if (before.sessionId != op.sessionId || !SamePaidState(op.paid, start) || !SameModal(op, modal))
                return DrawUncertain(before, op, evidence, false, "SELECTION_ATTRIBUTION_LOST", false);

            var selected = modal.candidates.Find(c => c.guid == chosen.instanceGuid);
            if (selected == null || !selected.canClick)
                return WorldTriggerResult.Reject(409, "DRAW_CANDIDATE_UNAVAILABLE", "Candidate is not currently clickable.", before);

            try
            {
                if (!drawJournal.Reserve(request.commandId))
                    return WorldTriggerResult.Reject(409, "DRAW_REQUEST_ALREADY_RECORDED", "Draw request was previously reserved.", before);
                drawJournal.RecordSelection(op.id, request.commandId, chosen.candidateId);
            }
            catch (Exception)
            {
                return DrawUncertain(before, op, evidence, false, "SELECTION_JOURNAL_UNAVAILABLE", false);
            }

            op.stage = "SELECTION_SUBMITTED";
            bool selectionReturned = false;
            try
            {
                drawPrimitives.Select(selected.button);
                selectionReturned = true;
            }
            catch (Exception) { }

            op.stage = "LEARNING_VERIFYING";
            var after = TryReadDrawState();
            evidence.after = ValidState(after) && ReferenceEquals(start.run, after.run) ? after.values : null;
            if (evidence.after == null)
                return DrawUncertain(before, op, evidence, false, "LEARNING_STATE_UNREADABLE");

            bool unchangedEconomy = after.values.soulstones == start.values.soulstones
                && after.values.purchaseCount == start.values.purchaseCount;
            bool exactSkill = SameSkills(start.values.lucySkills, after.values.lucySkills, chosen.nativeSkillKey);
            if (!selectionReturned || !unchangedEconomy || !exactSkill)
                return DrawUncertain(before, op, evidence,
                    !unchangedEconomy || (!exactSkill && !SamePaidState(start, after)),
                    "LEARNING_DELTA_NOT_VERIFIED");

            // Skill addition is synchronous, but Unity can retire the original chooser on a later frame.
            // Keep the same command lease and write protection during read-only settling.
            evidence.stage = "LEARNING_VERIFYING";
            evidence.observedEffect = "EXACT_SELECTED_SKILL_ADDED";
            evidence.verificationStatus = "AWAITING_MODAL_CLOSE";
            evidence.reason = "EXACT_DELTA_AWAITING_MODAL_CLOSE";
            return WorldTriggerResult.PendingEvaluation(before, "Draw learning verified; checking chooser closure.",
                (snapshot, timedOut) => ObserveDrawLearning(snapshot, timedOut, op, after, evidence),
                DrawVerification(evidence, false));
        }

        private CustomSettleDecision ObserveDrawLearning(WorldSnapshotDto snapshot, bool timedOut,
            DrawOperation op, DrawNativeState applied, DrawEvidenceDto evidence)
        {
            if (snapshot == null || !WorldStateReader.IsValidStateHash(snapshot.stateHash)
                || snapshot.sequence <= evidence.evidenceSequence)
                return timedOut ? DrawSettleUnknown(op, evidence, "LEARNING_SETTLE_SNAPSHOT_UNAVAILABLE")
                    : CustomSettleDecision.Continue();

            var current = TryReadDrawState();
            if (!ValidState(current))
                return timedOut ? DrawSettleUnknown(op, evidence, "LEARNING_STATE_UNREADABLE")
                    : CustomSettleDecision.Continue();
            if (snapshot.sessionId != op.sessionId || !SamePaidState(applied, current))
                return DrawSettleUnknown(op, evidence, "LEARNING_STATE_CHANGED_DURING_SETTLE");

            DrawModal visible;
            try { visible = drawPrimitives.ReadModal(); }
            catch (Exception)
            {
                return timedOut ? DrawSettleUnknown(op, evidence, "LEARNING_MODAL_UNREADABLE")
                    : CustomSettleDecision.Continue();
            }

            if (visible != null && !ReferenceEquals(visible.handle, op.modal.handle))
                return DrawSettleUnknown(op, evidence, "LEARNING_MODAL_REPLACED");
            if (visible != null || snapshot.selectSkill != null
                || (snapshot.sceneMode != "char_stat" && snapshot.sceneMode != "overworld"))
                return timedOut ? DrawSettleUnknown(op, evidence, "LEARNING_MODAL_STILL_OPEN")
                    : CustomSettleDecision.Continue();

            try { drawJournal.Complete(op.id); }
            catch (Exception) { return DrawSettleUnknown(op, evidence, "LEARNING_JOURNAL_UNAVAILABLE"); }

            drawOperation = null;
            drawWriteBlocked = false;
            evidence.stage = "COMPLETED";
            evidence.verificationStatus = "LEARNING_CONFIRMED";
            evidence.reason = "EXACT_NATIVE_LEARNING";
            var completed = CustomSettleDecision.Succeeded(CommandStatus.Succeeded, evidence.stage,
                "Draw selection and learning verified.", "Exact selected skill added and native chooser closed.",
                evidenceType: "DRAW_NATIVE_STATE");
            completed.riskTier = "IRREVERSIBLE";
            completed.provenFacts = BuildDrawProvenFacts(evidence);
            completed.provenFacts.Add("learning_modal_closed");
            completed.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
            completed.drawEvidence = evidence.Clone();
            return completed;
        }

        private static List<string> BuildDrawProvenFacts(DrawEvidenceDto evidence)
        {
            var facts = new List<string>();
            if (evidence == null) return facts;
            if (!string.IsNullOrEmpty(evidence.operationId)) facts.Add("draw_operation:" + evidence.operationId);
            if (evidence.observedEffect == "EXACT_PURCHASE_AND_SELECTION")
            {
                facts.Add("soulstones_paid:" + evidence.expectedCost);
                facts.Add("draw_selection_modal_opened");
            }
            if (evidence.observedEffect == "EXACT_SELECTED_SKILL_ADDED" && !string.IsNullOrEmpty(evidence.nativeSkillKey))
            {
                facts.Add("skill_written:" + evidence.nativeSkillKey);
            }
            return facts;
        }

        private static CustomSettleDecision DrawSettleUnknown(DrawOperation op, DrawEvidenceDto evidence, string reason)
        {
            op.stage = evidence.stage = evidence.verificationStatus = "UNKNOWN";
            evidence.reason = reason;
            var unknown = CustomSettleDecision.Unknown(500, "DRAW_UNVERIFIED", reason, evidence.stage);
            unknown.evidenceType = "DRAW_NATIVE_STATE";
            unknown.riskTier = "IRREVERSIBLE";
            unknown.provenFacts = BuildDrawProvenFacts(evidence);
            unknown.openQuestions = new List<string> { reason };
            unknown.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
            unknown.drawEvidence = evidence.Clone();
            return unknown;
        }

        private static bool HasDrawSelectionFields(CommandPayload p)
        {
            return p.drawOperationId != null || p.drawCandidateSetId != null
                || p.drawCandidateId != null || p.drawVersion != null;
        }

        private WorldTriggerResult GuardDraw(CommandRequest request, WorldSnapshotDto before)
        {
            var p = request.payload ?? new CommandPayload();
            bool drawSelection = request.commandType == "world_select_skill" && HasDrawSelectionFields(p);
            if (drawRecoveryRequired)
                return WorldTriggerResult.Reject(409, "DRAW_RECOVERY_REQUIRED", "A Draw intent requires operator disposition.", before);
            if (drawOperation != null && !drawSelection)
                return WorldTriggerResult.Reject(409, "DRAW_WRITE_BLOCKED", "Only the bound Draw selection can proceed.", before);
            if (drawSelection && drawOperation == null)
                return WorldTriggerResult.Reject(409, "DRAW_SELECTION_UNAVAILABLE", "No pending Draw purchase.", before);
            if (drawOperation == null && drawPrimitives != null && before.sceneMode == "select_skill")
            {
                var modal = drawPrimitives.ReadModal();
                if (modal == null || modal.hasDrawDelegate || modal.candidates.Count == 0)
                    return WorldTriggerResult.Reject(409, "DRAW_SELECTION_UNOWNED", "Skill selection lacks a Bridge Draw purchase.", before);
            }
            return null;
        }

        private DrawNativeState TryReadDrawState()
        {
            try { return drawPrimitives.ReadState(); }
            catch (Exception) { return null; }
        }

        private DrawModal TryReadDrawModal()
        {
            try { return drawPrimitives.ReadModal(); }
            catch (Exception) { return null; }
        }

        private static bool ValidState(DrawNativeState state)
        {
            return state != null && state.run != null && state.values != null
                && state.values.soulstones >= 0 && state.values.purchaseCount >= 0
                && state.values.lucySkills != null && state.values.lucySkills.TrueForAll(k => !string.IsNullOrWhiteSpace(k));
        }

        private static bool SamePaidState(DrawNativeState a, DrawNativeState b)
        {
            return ValidState(a) && ValidState(b) && ReferenceEquals(a.run, b.run)
                && a.values.soulstones == b.values.soulstones && a.values.purchaseCount == b.values.purchaseCount
                && SameSkills(a.values.lucySkills, b.values.lucySkills, null);
        }

        private static bool SameSkills(List<string> before, List<string> after, string added)
        {
            var expected = new List<string>(before);
            var actual = new List<string>(after);
            if (added != null) expected.Add(added);
            if (expected.Count != actual.Count) return false;
            expected.Sort(StringComparer.Ordinal);
            actual.Sort(StringComparer.Ordinal);
            for (int i = 0; i < expected.Count; i++)
                if (!string.Equals(expected[i], actual[i], StringComparison.Ordinal)) return false;
            return true;
        }

        private static bool ValidDrawModal(DrawModal modal, object page)
        {
            if (modal == null || modal.handle == null || !modal.mandatory || !modal.hasDrawDelegate
                || modal.candidates.Count != 3) return false;

            var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DrawCandidate item in modal.candidates)
            {
                Guid ignored;
                if (item.skill == null || item.button == null || !ReferenceEquals(item.ownerPage, page)
                    || !Guid.TryParseExact(item.guid, "D", out ignored) || !guids.Add(item.guid)
                    || string.IsNullOrWhiteSpace(item.key)
                    || string.Equals(item.guid, item.key, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }

        private static bool SameModal(DrawOperation op, DrawModal current)
        {
            if (!ValidDrawModal(current, op.page) || !ReferenceEquals(op.modal.handle, current.handle)) return false;
            foreach (DrawCandidate candidate in op.modal.candidates)
                if (!current.candidates.Exists(other => ReferenceEquals(candidate.skill, other.skill)
                    && ReferenceEquals(candidate.button, other.button)
                    && candidate.guid == other.guid && candidate.key == other.key)) return false;
            return true;
        }

        private static DrawEvidenceDto CreateDrawEvidence(CommandRequest request, WorldSnapshotDto snapshot,
            DrawOperation op, DrawNativeState before, DrawNativeState after, int cost)
        {
            bool purchase = request.commandType == "char_stat_upgrade_draw";
            return new DrawEvidenceDto
            {
                requestId = request.commandId, purchaseCommandId = op.purchaseId, operationId = op.id,
                actionType = request.commandType, targetCharacter = "Lucy", candidateSetId = op.setId,
                drawVersion = op.version, sessionId = op.sessionId, evidenceSequence = snapshot.sequence,
                before = ValidState(before) ? before.values : null,
                after = ValidState(before) && ValidState(after) && ReferenceEquals(before.run, after.run) ? after.values : null,
                expectedCost = cost,
                expectedEffect = purchase ? "PAY_AND_OPEN_SELECTION" : "ADD_SELECTED_LUCY_SKILL"
            };
        }

        private static CommandVerificationDto DrawVerification(DrawEvidenceDto evidence, bool confirmed, bool invoked = true)
        {
            var facts = BuildDrawProvenFacts(evidence);
            List<string> questions = null;
            if (!confirmed && evidence != null && !string.IsNullOrEmpty(evidence.reason))
            {
                questions = new List<string> { evidence.reason };
            }
            else if (evidence != null && evidence.stage == "SELECTION_PENDING")
            {
                questions = new List<string> { "awaiting_player_draw_skill_choice" };
            }
            return new CommandVerificationDto
            {
                accepted = invoked, executed = invoked, effectObserved = confirmed,
                evidenceType = "DRAW_NATIVE_STATE", lifecyclePhase = evidence.stage,
                beforeSequence = evidence.evidenceSequence,
                riskTier = "IRREVERSIBLE",
                provenFacts = facts.Count > 0 ? facts : null,
                openQuestions = questions,
                retryPolicy = (invoked && (confirmed || facts.Count > 0 || (evidence != null && evidence.observedEffect == "NONFINAL_NATIVE_DELTA")))
                    ? "DO_NOT_RETRY_SAME_INTENT"
                    : "REOBSERVE_AND_DECIDE",
                draw = evidence.Clone()
            };
        }

        private static WorldTriggerResult DrawUncertain(WorldSnapshotDto before, DrawOperation op,
            DrawEvidenceDto evidence, bool partial, string reason, bool invoked = true)
        {
            op.stage = evidence.stage = partial ? "PARTIAL" : "UNKNOWN";
            evidence.verificationStatus = evidence.stage;
            evidence.observedEffect = partial ? "NONFINAL_NATIVE_DELTA" : "UNVERIFIED";
            evidence.reason = reason;
            return WorldTriggerResult.OutcomeUnknown(500, partial ? "DRAW_PARTIAL" : "DRAW_UNVERIFIED", reason,
                before, DrawVerification(evidence, false, invoked));
        }

        internal sealed class UnityDrawPrimitives : INativeDrawPrimitives
        {
            public DrawNativeState ReadState()
            {
                TempSaveData run = PlayData.TSavedata;
                if (run == null || run.LucySkills == null) return null;
                int count = run.SoulUpgrade.SkillDraw;
                var prices = PlayData.DrawUpgradeNum;
                return new DrawNativeState
                {
                    run = run, quote = prices != null && count >= 0 && count < prices.Length ? (int?)prices[count] : null,
                    values = new DrawStateDto
                    {
                        soulstones = PlayData.Soul, purchaseCount = count, lucySkills = new List<string>(run.LucySkills)
                    }
                };
            }

            public object ReadPurchasePage()
            {
                var battle = BattleSystem.instance;
                if (battle != null && battle.gameObject.activeInHierarchy) return null;
                var page = WorldStateReader.FindActive<CharStatV4>();
                return page != null && page.AddDrawSkillBtn != null && page.AddDrawSkillBtn.isActiveAndEnabled
                    && page.AddDrawSkillBtn.IsInteractable() ? page : null;
            }

            public DrawModal ReadModal()
            {
                var modal = WorldStateReader.FindActiveSelectSkillList();
                if (modal == null) return null;
                var result = new DrawModal { handle = modal, mandatory = modal.DisableBack };
                var list = SelectSkillList.ButtonList;
                if (list == null || list.Count == 0) return result;

                foreach (Skill skill in list)
                {
                    if (skill == null || skill.MyButton == null) continue;
                    var button = skill.MyButton;
                    int owners = 0;
                    int closers = 0;
                    object owner = null;
                    if (button.ClickDelegate != null)
                    {
                        foreach (Delegate callback in button.ClickDelegate.GetInvocationList())
                        {
                            if (callback.Method.DeclaringType == typeof(CharStatV4) && callback.Method.Name == "LucySkillAdd")
                            {
                                result.hasDrawDelegate = true;
                                owners++;
                                owner = callback.Target;
                            }
                            if (ReferenceEquals(callback.Target, modal) && callback.Method.DeclaringType == typeof(SelectSkillList)
                                && callback.Method.Name == "DeleteDel") closers++;
                        }
                    }

                    if (skill.MySkill == null || !ReferenceEquals(button.Myskill, skill)) continue;
                    result.candidates.Add(new DrawCandidate
                    {
                        skill = skill, button = button, ownerPage = owners == 1 && closers == 1 ? owner : null,
                        guid = skill.MySkill.Key, key = skill.MySkill.KeyID, name = skill.MySkill.Name,
                        canClick = button.isActiveAndEnabled && button.interactable
                    });
                }
                return result;
            }

            public void Purchase(object page) { ((CharStatV4)page).DrawUpgrade(); }
            public void Select(object button) { ((SkillButton)button).Click(); }
        }
    }
}
