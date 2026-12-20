using System;
using System.IO;
using ChronoArkMod.Plugin;
using UnityEngine;

namespace ChronoArkGameBridge
{
    [PluginConfig("ChronoArkGameBridge", "LocalResearch", "1.4.2")]
    public sealed class Plugin : ChronoArkPluginMonoBehaviour
    {
        private const float SampleIntervalSeconds = 0.5f;
        private const float HeartbeatLogIntervalSeconds = 30.0f;
        private const float ErrorLogIntervalSeconds = 10.0f;
        private const long UnixEpochTicks = 621355968000000000L;

        private readonly BattleEntityRegistry entityRegistry = new BattleEntityRegistry();
        private readonly BattleActionGate actionGate = new BattleActionGate();
        private readonly MainThreadDispatcher dispatcher = new MainThreadDispatcher();
        private readonly BridgeEventLog eventLog = new BridgeEventLog();
        private readonly WorldStateReader worldReader = new WorldStateReader();
        private readonly string sessionId = Guid.NewGuid().ToString("N");

        private GameStateReader reader;
        private ActionEnumerator enumerator;
        private volatile StateFileWriter writer;
        private CommandHistoryStore commandHistory;
        private WorldActionExecutor worldExecutor;
        private CommandExecutor commandExecutor;
        private LocalHttpServer httpServer;
        private PlayerGrant grant;
        private FileSystemWatcher controlWatcher;

        private string gameBuild;
        private string lastBattleId;
        private string lastStatus;
        private long sequence;
        private float nextSampleTime;
        private float nextSuccessLogTime;
        private float nextErrorLogTime;
        private BattleSystem discoveredBattle;
        private bool shuttingDown;

        private void Start()
        {
            reader = new GameStateReader(entityRegistry);
            enumerator = new ActionEnumerator(entityRegistry);

            try
            {
                int buildId = Steamworks.SteamApps.GetAppBuildId();
                if (buildId > 0)
                {
                    gameBuild = buildId.ToString();
                }
            }
            catch (Exception ex)
            {
                Debug.Log("[ChronoArkGameBridge] 无法读取 Steam build ID: " + ex.Message);
            }

            string outputDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChronoArkGameBridge");

            writer = new StateFileWriter(outputDir);
            commandHistory = new CommandHistoryStore(outputDir);
            var frameClock = System.Diagnostics.Stopwatch.StartNew();
            worldExecutor = new WorldActionExecutor(dispatcher, CaptureWorldSnapshotOnMainThread, Log,
                drawPrimitives: new WorldActionExecutor.UnityDrawPrimitives(),
                drawJournal: new DrawJournal(Path.Combine(outputDir, "draw-journal")),
                frameClock: () => frameClock.ElapsedMilliseconds);
            commandExecutor = new CommandExecutor(
                dispatcher,
                entityRegistry,
                actionGate,
                enumerator,
                commandHistory,
                CaptureDecisionSnapshotOnMainThread,
                Log,
                eventLog,
                worldExecutor);

            string hold = Path.Combine(outputDir, "human-" + sessionId + ".hold");
            commandExecutor.HumanControlRequested = () =>
            {
                try { File.GetAttributes(hold); return true; }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
            };
            // HTTP admission, health and every write sample the marker directly. Latch short pulses
            // between samples, including while Unity has stopped advancing frames.
            try
            {
                Directory.CreateDirectory(outputDir);
                controlWatcher = WatchControlMarker(hold, commandExecutor.InvalidateControl);
            }
            catch (Exception ex) { Log("Control marker watcher unavailable: " + ex.Message); }

            httpServer = new LocalHttpServer(
                dispatcher,
                commandExecutor,
                commandHistory,
                eventLog,
                BuildHealthOnMainThread,
                () => CaptureDecisionSnapshotOnMainThread(0, 1),
                CaptureWorldSnapshotOnMainThread,
                query => PlayerTooltip.Inspect(query, CaptureWorldSnapshotOnMainThread(),
                    () => CaptureDecisionSnapshotOnMainThread(0, 1), entityRegistry, worldReader.ModalRegistry,
                    CaptureWorldSnapshotOnMainThread, commandExecutor.IsActionInFlight || commandExecutor.HumanControl),
                Log);

            if (!BattleTerminalSettlement.Install(() => ++sequence))
                Log("Native battle terminal observation unavailable: " + BattleTerminalSettlement.InstallationError);
            if (!BattleSwapObservation.Install())
                Log("Native exchange branch observation unavailable: " + BattleSwapObservation.InstallationError);
            try { EquipIteratorObservation.Install(); }
            catch (Exception ex) { Log("Equipment iterator observation unavailable: " + ex.GetBaseException().Message); }
            try { WorldActionExecutor.InstallHopeContinueObserver(); }
            catch (Exception ex) { Log("Native Hope Mode Continue observation unavailable: " + ex.GetBaseException().Message); }
            grant = new PlayerGrant(outputDir, sessionId);
            httpServer.Grant = grant;
            httpServer.Start(BridgeProtocol.DefaultHttpPort);

            Log("Mod 初始化成功 v" + BridgeProtocol.ModVersion
                + " state=" + writer.StateFilePath
                + " logs=" + writer.LogFilePath
                + " http=" + (httpServer.IsRunning ? ("http://127.0.0.1:" + httpServer.BoundPort + "/") : "disabled"));
        }

        internal static FileSystemWatcher WatchControlMarker(string path, Action invalidate)
        {
            var watcher = new FileSystemWatcher(Path.GetDirectoryName(path), Path.GetFileName(path));
            try
            {
                watcher.NotifyFilter = NotifyFilters.FileName;
                watcher.Created += (sender, args) => invalidate();
                // A hold already present at admission can disappear during the marker read.
                watcher.Deleted += (sender, args) => invalidate();
                watcher.Renamed += (sender, args) => invalidate();
                watcher.Error += (sender, args) => invalidate();
                watcher.EnableRaisingEvents = true;
                return watcher;
            }
            catch
            {
                watcher.Dispose();
                throw;
            }
        }

        private GameStateSnapshot CreateBaseSnapshot()
        {
            return new GameStateSnapshot
            {
                gameBuild = gameBuild,
                sessionId = sessionId,
                sequence = ++sequence,
                timestamp = (DateTime.UtcNow.Ticks - UnixEpochTicks) / 10000L
            };
        }

        private DecisionSnapshotDto CaptureDecisionSnapshotOnMainThread(int requiredStableMs, int requiredStableFrames)
        {
            GameStateSnapshot snapshot = CreateBaseSnapshot();
            BattleSystem battle = BattleSystem.instance;
            reader.Capture(snapshot, battle);
            ActionReadinessDto readiness = actionGate.Evaluate(battle, snapshot, requiredStableMs, requiredStableFrames);
            ModalSelectionDto modal = enumerator.EnumerateModalSelection(readiness);
            AvailableActionsDto actions = enumerator.Enumerate(battle, snapshot, readiness, modal);

            return new DecisionSnapshotDto
            {
                state = snapshot,
                actionReadiness = readiness,
                availableActions = actions,
                modalSelection = modal
            };
        }

        private WorldSnapshotDto CaptureWorldSnapshotOnMainThread()
        {
            WorldWriteProtectionDto wp = worldExecutor != null ? worldExecutor.GetWriteProtectionState() : null;
            return worldReader.Capture(sessionId, ++sequence, wp,
                worldExecutor != null && worldExecutor.ResumePartyPending);
        }

        private HealthDto BuildHealthOnMainThread()
        {
            GameStateSnapshot snapshot = CreateBaseSnapshot();
            BattleSystem battle = BattleSystem.instance;
            reader.Capture(snapshot, battle);
            WorldWriteProtectionDto wp = worldExecutor != null ? worldExecutor.GetWriteProtectionState() : null;
            bool scriptedWorldInput = snapshot.inBattle && BattleTerminalSettlement.TracksScriptedHandoff(snapshot.victoryQueue) &&
                (WorldStateReader.FindActiveDialogue() != null ||
                    BattleTerminalSettlement.ScriptedRewardVisible(battle, WorldStateReader.FindActive<RewardInven>()));
            var unlock = snapshot.inBattle ? WorldStateReader.ForegroundUnlock() : null;
            bool unlockInput = unlock != null && WorldStateReader.BattleUnlockOwnsInput(snapshot.inBattle, unlock,
                WorldStateReader.GiftContends(WorldStateReader.FindActive<GiftItemWindow>()));

            return new HealthDto
            {
                activeSaveSlot = HealthDto.CanonicalSlotName(WorldStateReader.ReadActiveSaveSlot()),
                writeSlot = grant != null ? grant.Slot : null,
                requiresPlayerGrant = true,
                grantId = grant != null ? grant.GrantId : null,
                gameBuild = gameBuild,
                sessionId = sessionId,
                httpPort = httpServer != null ? httpServer.BoundPort : 0,
                status = snapshot.status,
                // Route the next input only. The battle identity and its receipt remain intact.
                inBattle = snapshot.inBattle && !scriptedWorldInput && !unlockInput,
                battleId = snapshot.battleId,
                sequence = snapshot.sequence,
                battleTerminalObserver = BattleTerminalSettlement.Health(),
                stateHash = snapshot.stateHash,
                humanControl = commandExecutor != null && commandExecutor.HumanControl,
                actionInFlight = commandExecutor != null && commandExecutor.IsActionInFlight,
                activeCommandId = commandExecutor != null ? commandExecutor.ActiveCommandId : null,
                equipWriteBlocked = wp != null && wp.equipWriteBlocked,
                equipReconciliationReason = wp != null ? wp.equipReconciliationReason : null,
                upgradeWriteBlocked = wp != null && wp.upgradeWriteBlocked,
                upgradePendingPhase = wp != null ? wp.upgradePendingPhase : null,
                drawWriteBlocked = wp != null && wp.drawWriteBlocked,
                drawRecoveryRequired = wp != null && wp.drawRecoveryRequired
            };
        }

        private void OnGUI() { if (grant != null) grant.Draw(); }

        private void Update()
        {
            if (grant != null && httpServer != null && httpServer.IsRunning) grant.Tick();
            if (worldExecutor != null) worldExecutor.CheckWalkPermission();
#if DEV_QA_AUTO_GRANT
            if (grant != null && httpServer != null && httpServer.IsRunning && commandExecutor != null &&
                !commandExecutor.HumanControl && !commandExecutor.IsActionInFlight && grant.Slot == null)
                grant.TryQaGrant(WorldStateReader.ReadActiveSaveSlot());
#endif
            dispatcher.Drain();
        }

        private void LateUpdate()
        {
            dispatcher.Drain();

            if (worldExecutor != null) worldExecutor.StepFrameSettlement(Time.frameCount);

            float now = Time.realtimeSinceStartup;
            if (writer == null || now < nextSampleTime)
            {
                return;
            }

            nextSampleTime = now + SampleIntervalSeconds;

            string writerNotice = writer.TakeNotice();
            if (writerNotice != null)
            {
                Debug.Log("[ChronoArkGameBridge] " + writerNotice);
            }

            GameStateSnapshot snapshot = CreateBaseSnapshot();
            try
            {
                BattleSystem battle = BattleSystem.instance;
                if (battle != null && !ReferenceEquals(discoveredBattle, battle))
                {
                    Log("成功发现 BattleSystem");
                }
                discoveredBattle = battle;

                reader.Capture(snapshot, battle);
                // Keep stability tracker warm on background 0.5s ticks as well.
                actionGate.Evaluate(battle, snapshot, 0, 1);

                string currentBattle = snapshot.inBattle ? snapshot.battleId : null;
                if (lastBattleId != currentBattle)
                {
                    if (lastBattleId != null)
                    {
                        Log("离开战斗 battleId=" + lastBattleId);
                        eventLog.Record(snapshot.sequence, "BATTLE_ENDED", null, null, snapshot.stateHash, "Plugin", "OK", "battleId=" + lastBattleId);
                    }
                    if (currentBattle != null)
                    {
                        Log("进入战斗 battleId=" + currentBattle);
                        eventLog.Record(snapshot.sequence, "BATTLE_STARTED", null, null, snapshot.stateHash, "Plugin", "OK", "battleId=" + currentBattle);
                    }
                    lastBattleId = currentBattle;
                }

                bool statusChanged = lastStatus != snapshot.status;
                if (statusChanged || now >= nextSuccessLogTime)
                {
                    Log("成功采集快照 sequence=" + snapshot.sequence +
                        " status=" + snapshot.status +
                        " turn=" + (snapshot.turn.HasValue ? snapshot.turn.Value.ToString() : "null") +
                        " allies=" + snapshot.allies.Count +
                        " enemies=" + snapshot.enemies.Count +
                        " hand=" + snapshot.hand.Count);
                    lastStatus = snapshot.status;
                    nextSuccessLogTime = now + HeartbeatLogIntervalSeconds;
                }
            }
            catch (Exception ex)
            {
                snapshot = new GameStateSnapshot
                {
                    gameBuild = gameBuild,
                    sessionId = sessionId,
                    battleId = snapshot.battleId,
                    sequence = snapshot.sequence,
                    timestamp = snapshot.timestamp,
                    status = "unavailable",
                    inBattle = snapshot.inBattle,
                    battleEnded = snapshot.battleEnded
                };

                if (now >= nextErrorLogTime)
                {
                    Log("采集异常 " + ex);
                    nextErrorLogTime = now + ErrorLogIntervalSeconds;
                }
            }

            writer.Submit(snapshot, false);
        }

        private void OnEnable()
        {
            if (shuttingDown) return;
            dispatcher.ResumeAccepting();
            if (worldExecutor != null) worldExecutor.ResumeFrameSettlement();
        }

        private void OnDisable()
        {
            if (grant != null) grant.Revoke();
            dispatcher.StopAccepting();
            if (worldExecutor != null) worldExecutor.StopFrameSettlement();
        }

        private void OnApplicationQuit()
        {
            Shutdown();
        }

        private void OnDestroy()
        {
            Shutdown();
        }

        private void Shutdown()
        {
            if (shuttingDown) return;
            shuttingDown = true;
            OnDisable();
            if (controlWatcher != null) controlWatcher.Dispose();
            BattleSwapObservation.Uninstall();
            try { EquipIteratorObservation.Uninstall(); }
            catch (Exception ex) { Log("Equipment observer cleanup failed: " + ex.GetBaseException().Message); }
            try { WorldActionExecutor.UninstallHopeContinueObserver(); }
            catch (Exception ex) { Log("Native Hope Mode Continue observer cleanup failed: " + ex.GetBaseException().Message); }
            BattleTerminalSettlement.Uninstall();
            if (httpServer != null)
            {
                httpServer.Stop();
                httpServer = null;
            }

            if (writer == null) return;

            GameStateSnapshot finalSnapshot = CreateBaseSnapshot();
            finalSnapshot.status = "stopped";
            finalSnapshot.inBattle = false;
            finalSnapshot.battleEnded = false;
            finalSnapshot.stateHash = GameStateReader.ComputeStateHash(finalSnapshot);

            if (lastBattleId != null)
            {
                Log("离开战斗 battleId=" + lastBattleId);
                lastBattleId = null;
            }

            Log("Mod 正在退出 sequence=" + finalSnapshot.sequence);
            writer.Submit(finalSnapshot, true);
            writer.WaitForExit(150);
            writer = null;
        }

        private void Log(string message)
        {
            var current = writer;
            LogSafely(message, line => Debug.Log("[ChronoArkGameBridge] " + line),
                current != null ? (Action<string>)current.EnqueueLog : null);
        }

        internal static void LogSafely(string message, Action<string> debug, Action<string> enqueue)
        {
            try { debug(message); }
            catch (Exception) { }
            try { if (enqueue != null) enqueue(message); }
            catch (Exception) { }
        }
    }
}
