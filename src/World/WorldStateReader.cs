using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Non-combat & meta-flow state reader (Unity main thread only).
    /// Enforces strict Hidden Ground Truth redaction:
    /// - Fogged overworld tiles are omitted (RS-TRAP-02 fixed).
    /// - Unrevealed HiddenWall / HiddenDoor / FakeWall tiles are never disclosed.
    /// - Unidentified scrolls and equips never reveal their true key, name, or description.
    /// - activeStore is only populated while an actual store UI is open (GAP-01 fixed).
    /// </summary>
    internal sealed partial class WorldStateReader
    {
        private static readonly Regex RichTextRegex = new Regex("<[^>]+>", RegexOptions.Compiled);
        // Battle heartbeat resets its registry while outside combat. Bind world options to their own panel.
        internal readonly BattleEntityRegistry ModalRegistry = new BattleEntityRegistry();
        private SelectSkillList previousSelectSkillUi;
        private DialogueUI previousDialogueUi;
        private Dialogue previousConversation;
        private string previousDialogueLine;
        private long dialogueLineRevision;
        private const long UnixEpochTicks = 621355968000000000L;

        private static readonly Direction[] AllDirections = new[]
        {
            Direction.North,
            Direction.NorthEast,
            Direction.East,
            Direction.SouthEast,
            Direction.South,
            Direction.SouthWest,
            Direction.West,
            Direction.NorthWest
        };

        private CharStatV4 observedCharStat;
        private long charStatGeneration;

        internal WorldSnapshotDto Capture(
            string sessionId,
            long sequence,
            WorldWriteProtectionDto writeProtection = null,
            bool resumePartyPending = false)
        {
            var snap = new WorldSnapshotDto
            {
                sessionId = sessionId,
                sequence = sequence,
                timestamp = (DateTime.UtcNow.Ticks - UnixEpochTicks) / 10000L,
                sceneMode = "unknown",
                nonCombatActionsSupported = true,
                writeProtection = writeProtection
            };

            try
            {
                snap.unitySceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            }
            catch (Exception) { }

            try
            {
                if (UIManager.NowActiveUI != null)
                {
                    snap.activeUiType = UIManager.NowActiveUI.GetType().Name;
                }
            }
            catch (Exception) { }

            var windows = new WorldWindows();
            windows.Read(this, snap);

            // Always read run meta, economy, party, inventory when TempSaveData exists.
            snap.activeSaveSlot = ReadActiveSaveSlot();
            ReadRunMetaAndEconomy(snap);
            ReadPartyAndInventory(snap);
            var fieldPlayer = FieldSystem.instance != null ? FieldSystem.instance.Player : null;
            if (fieldPlayer != null) snap.fieldPosition = fieldPlayer.transform.position;

            windows.Publish(this, snap);
            windows.AttachFieldContext(snap);
            ApplyDrawProtection(snap, writeProtection);
            if (resumePartyPending) MarkPartyLoading(snap);
            snap.stateHash = ComputeWorldStateHash(snap);
            return snap;
        }

        internal const string PartyRefreshPending = "RESUME_PARTY_REFRESH_PENDING";

        internal static void MarkPartyLoading(WorldSnapshotDto snap)
        {
            snap.party.Clear();
            if (snap.economy != null) snap.economy.effectiveAp = null;
            if (snap.sceneMode != "overworld" && snap.sceneMode != "char_stat") return;
            snap.decisionReadiness = "TRANSITIONING";
            snap.unreadableDecisionReason = PartyRefreshPending;
            snap.charStat = null;
            snap.availableWorldActions.Clear();
            if (snap.overworld != null) snap.overworld.mapReady = false;
        }

        internal static void ApplyDrawProtection(WorldSnapshotDto snap, WorldWriteProtectionDto writeProtection)
        {
            if (snap.giftItemWindow == null && writeProtection != null && writeProtection.drawWriteBlocked)
            {
                snap.availableWorldActions.Clear();
                var draw = writeProtection.draw;
                if (draw != null && draw.stage == "SELECTION_PENDING" && draw.candidates != null)
                {
                    foreach (DrawCandidateDto candidate in draw.candidates)
                        snap.availableWorldActions.Add(MakeAction("world_select_skill", candidate.name,
                            "Select a candidate from the pending Lucy Draw purchase", new Dictionary<string, object>
                            {
                                { "drawOperationId", draw.operationId },
                                { "drawCandidateSetId", draw.candidateSetId },
                                { "drawCandidateId", candidate.candidateId },
                                { "drawVersion", draw.drawVersion }
                            }));
                }
            }
        }

        internal static bool IsValidStateHash(string hash)
        {
            return !string.IsNullOrWhiteSpace(hash)
                && !string.Equals(hash, "hash_err", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ComputeWorldStateHash(WorldSnapshotDto snap)
        {
            if (snap == null) return string.Empty;
            long savedSeq = snap.sequence;
            long savedTs = snap.timestamp;
            string savedHash = snap.stateHash;
            var dialogue = snap.dialogue;
            var overworld = snap.overworld;
            var gates = overworld != null ? overworld.gates : null;
            var failedGates = overworld != null ? overworld.failedGates : null;
            var tiles = overworld != null ? overworld.visibleTiles : null;
            string renderedText = dialogue != null ? dialogue.text : null;
            try
            {
                snap.sequence = 0;
                snap.timestamp = 0;
                snap.stateHash = null;
                // Typewriter glyphs are presentation updates within the same native line.
                if (dialogue != null && dialogue.nowPrinting && !dialogue.isChoice) dialogue.text = null;
                // Camera motion can change diagnostic gates without changing the available decision.
                if (overworld != null)
                {
                    overworld.gates = null;
                    overworld.failedGates = null;
                    // The minimap fades after the character sheet already owns input.
                    // Keep the rendered art in the observation and in field bindings.
                    if (snap.sceneMode == "char_stat" && snap.charStat != null && !overworld.fullMapOpen && tiles != null)
                        overworld.visibleTiles = tiles.ConvertAll(t => t == null ? null : t.WithoutMiniMapArt());
                }
                string json = StateSerializer.SerializeObject(snap, indented: false);
                if (snap.campAnvil != null)
                    json += StateSerializer.SerializeObject(new[] { snap.campAnvil.materialInstances, snap.campAnvil.eligibleInventoryInstances });
                if (snap.selectItem != null)
                    json += StateSerializer.SerializeObject(snap.selectItem.itemInstances);
                if (snap.endgameInputInstance != 0 || snap.endingChoiceInstances != null)
                    json += StateSerializer.SerializeObject(new[]
                    {
                        new[] { snap.endgameInputInstance }, snap.endingChoiceInstances
                    });
                if (snap.endgameItemInstances != null)
                    json += StateSerializer.SerializeObject(snap.endgameItemInstances);
                if (snap.passiveUnlockInstanceId.HasValue)
                    json += StateSerializer.SerializeObject(snap.passiveUnlockInstanceId.Value);
                if (snap.eventOutcomeWindowInstanceId.HasValue)
                    json += StateSerializer.SerializeObject(snap.eventOutcomeWindowInstanceId.Value);
                using (var sha = SHA256.Create())
                {
                    byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(json));
                    var sb = new StringBuilder(16);
                    for (int i = 0; i < 8 && i < bytes.Length; i++)
                    {
                        sb.Append(bytes[i].ToString("x2"));
                    }
                    return sb.ToString();
                }
            }
            catch (Exception)
            {
                return "hash_err";
            }
            finally
            {
                snap.sequence = savedSeq;
                snap.timestamp = savedTs;
                snap.stateHash = savedHash;
                if (dialogue != null) dialogue.text = renderedText;
                if (overworld != null)
                {
                    overworld.gates = gates;
                    overworld.failedGates = failedGates;
                    overworld.visibleTiles = tiles;
                }
            }
        }

        // ==================== Run Meta, Economy, Party, Inventory ====================

        internal static WorldActionDto MakeAction(
            string commandType,
            string label,
            string description,
            Dictionary<string, object> payload = null,
            bool enabled = true,
            string blockedReason = null)
        {
            return new WorldActionDto
            {
                commandType = commandType,
                label = label,
                description = description,
                payload = payload ?? new Dictionary<string, object>(),
                enabled = enabled,
                blockedReason = blockedReason
            };
        }

        // ==================== Helpers ====================

        internal static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string s = text.IndexOf('<') >= 0 ? RichTextRegex.Replace(text, string.Empty) : text;
            return s.Trim();
        }
    }
}
