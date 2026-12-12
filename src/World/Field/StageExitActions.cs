using System;
using UnityEngine;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private static Stage1Events ReadTimeShadeBoss(EventObject source)
        {
            return source != null ? source.MainBaseEventObject as Stage1Events : null;
        }

        private static bool IsCampBossStage(string stageKey)
        {
            return stageKey == "Stage1_1" || stageKey == "Stage2_1" || stageKey == "Stage3";
        }

        internal static EventObject ReadClearedBossDoor(WorldSnapshotDto snapshot)
        {
            FieldSystem field = FieldSystem.instance;
            StageSystem stage = StageSystem.instance;
            TempSaveData run = PlayData.TSavedata;
            if (snapshot == null || snapshot.sceneMode != "overworld" || snapshot.overworld == null ||
                snapshot.overworld.movementLocked ||
                stage == null || stage.CanNextStage || run == null || !run.BossClear ||
                field == null || field.Playercontrol == null || field.Playercontrol.Coll == null)
                return null;
            var door = field.Playercontrol.Coll.GetComponent<EventObject>();
            if (door == null || !door.isActiveAndEnabled || door.BUseless || door.GetComponent<TouchEvent>() != null)
                return null;
            if (IsCampBossStage(snapshot.overworld.stageKey))
            {
                var boss = door.MainBaseEventObject as MiniBossObject;
                var action = door.FastModeObject && SaveManager.NowData != null && SaveManager.NowData.GameOptions.FastMode
                    ? door.TargetEvent_FastMode : door.TargetEvent;
                if (boss == null || !boss.BossClear || action == null) return null;
                for (int i = 0; i < action.GetPersistentEventCount(); i++)
                    if (ReferenceEquals(action.GetPersistentTarget(i), boss) &&
                        action.GetPersistentMethodName(i) == "GoCamp")
                        return door;
                return null;
            }
            string name = snapshot.overworld.stageKey == "Stage1_2" ? "S1_BossDoor" :
                snapshot.overworld.stageKey == "Stage2_2" ? "S2_BossDoor" : null;
            return name != null && (door.name == name || door.name == name + "(Clone)") ? door : null;
        }

        private WorldTriggerResult ExecOpenClearedBossDoor(WorldSnapshotDto before)
        {
            EventObject door = ReadClearedBossDoor(before);
            if (door == null)
                return WorldTriggerResult.Reject(409, "BOSS_DOOR_UNAVAILABLE",
                    "The cleared boss door must be in native interaction range.", before);
            StageSystem stage = StageSystem.instance;
            TempSaveData run = PlayData.TSavedata;
            HexMap originalMap = stage.Map;
            bool campBoss = IsCampBossStage(before.overworld.stageKey);
            TriggerEventObjectNative(door);
            var result = VerifyTransition(before, "EventObject.EventTrigger", "CLEARED_BOSS_DOOR_OPENED", "BOSS_DOOR_OPEN_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => latest.sceneMode == "overworld" &&
                    latest.sessionId == before.sessionId && ReferenceEquals(StageSystem.instance, stage) &&
                    ReferenceEquals(PlayData.TSavedata, run) && latest.overworld != null &&
                    latest.overworld.stageKey == before.overworld.stageKey && latest.overworld.canNextStage &&
                    !latest.overworld.movementLocked);
            if (campBoss)
            {
                result = VerifyTransition(before, "EventObject.EventTrigger", "FIELD_NEXT_STAGE_READY", "FIELD_NEXT_STAGE_UNVERIFIED",
                    "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                        latest.sequence > before.sequence && latest.sessionId == before.sessionId &&
                        ReferenceEquals(PlayData.TSavedata, run) && StageSystem.instance != null &&
                        !ReferenceEquals(StageSystem.instance.Map, originalMap) &&
                        EvaluateBossTileAdvance(before, latest, "EventObject.EventTrigger") != null);
            }
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecOverworldNextStage(WorldSnapshotDto before)
        {
            StageSystem stage = StageSystem.instance;
            FieldSystem fs = FieldSystem.instance;
            TempSaveData run = PlayData.TSavedata;
            if (stage == null || fs == null || run == null || before.sceneMode != "overworld" || before.overworld == null ||
                before.runMeta == null || before.overworld.movementLocked)
                return WorldTriggerResult.Reject(409, "NOT_IN_OVERWORLD", "The next stage requires an actionable field.", before);
            if (!stage.CanNextStage) return WorldTriggerResult.Reject(409, "CANNOT_NEXT_STAGE", "Stage exit is not yet unlocked (defeat stage boss first).", before);
            string source = before.overworld.stageKey;
            int expectedStage = before.runMeta.stageNum +
                (source == GameDataEditor.GDEItemKeys.Stage_Stage_Crimson ? 0 : 1);
            HexMap map = stage.Map;
            fs.NextStage();
            var result = VerifyTransition(before, "FieldSystem.NextStage", "FIELD_NEXT_STAGE_READY", "FIELD_NEXT_STAGE_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                    latest.sessionId == before.sessionId && latest.runMeta != null && latest.runMeta.stageNum == expectedStage &&
                    ReferenceEquals(PlayData.TSavedata, run) && StageSystem.instance != null && StageSystem.instance.Map != null &&
                    !ReferenceEquals(StageSystem.instance.Map, map) && latest.overworld != null &&
                    StageArrived(before, latest, FieldAdvanceDestination(source, expectedStage), expectedStage));
            result.settleThroughRequestTimeout = true;
            return result;
        }

        internal static string FieldAdvanceDestination(string source, int expectedNumber)
        {
            return source == GameDataEditor.GDEItemKeys.Stage_Stage_Crimson
                ? GameDataEditor.GDEItemKeys.Stage_Stage_Crimson_2 : CampForNumber(expectedNumber);
        }
    }
}
