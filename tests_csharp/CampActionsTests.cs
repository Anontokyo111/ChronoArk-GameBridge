using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using ChronoArkGameBridge;
using GameDataEditor;

public static partial class CommandExecutorDynamicTests
{
    private static void Test_EnforcementUsesSavedSkillIdentity()
    {
        // The two keys were observed for the same card in the live camp; the native clone copies the Seed.
        var saved = SavedSkill(501, "S_SilverStein_1");
        var lookalike = SavedSkill(502, "S_SilverStein_1");
        var displayed = SavedSkill(501, "456948d3-7633-4bcd-a769-db6591212529");
        var deck = new List<CharInfoSkillData> { lookalike, saved };
        int index;
        Assert(ReferenceEquals(CampEnforceActions.ResolveSavedTarget(deck, displayed, out index), saved) && index == 1,
            "runtime clone maps to the exact saved skill, even with a different GDE key");
        Assert(CampEnforceActions.ResolveSavedTarget(new List<CharInfoSkillData> { lookalike }, displayed, out index) == null,
            "the same skill definition with a different native identity cannot substitute");
        Assert(CampEnforceActions.ResolveSavedTarget(new List<CharInfoSkillData> { saved, saved }, displayed, out index) == null,
            "an ambiguous native identity must fail closed");
        saved.SKillExtended = (Skill_Extended)FormatterServices.GetUninitializedObject(typeof(SkillEn_TauntTargetDamage));
        Assert(CampEnforceActions.ResolveSavedTarget(deck, displayed, out index) == null,
            "an already enhanced skill must not be accepted again");
    }

    private static CharInfoSkillData SavedSkill(int seed, string key)
    {
        var entry = (CharInfoSkillData)FormatterServices.GetUninitializedObject(typeof(CharInfoSkillData));
        var definition = (GDESkillData)FormatterServices.GetUninitializedObject(typeof(GDESkillData));
        typeof(CharInfoSkillData).GetField("_Seed", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(entry, seed);
        typeof(GDESkillData).GetField("_key", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(definition, key);
        entry.SkillInfo = definition;
        return entry;
    }

    private static void Test_CampStageUsesNativeFieldKeys()
    {
        Assert(CampActions.IsCampStage(GDEItemKeys.Stage_Stage_Camp), "the first camp enables field actions");
        Assert(CampActions.IsCampStage(GDEItemKeys.Stage_Stage2_Camp), "the verified later camp enables field actions");
        Assert(CampActions.IsCampStage(GDEItemKeys.Stage_Stage3_Camp), "the third camp enables field actions");
        Assert(CampActions.IsCampStage(GDEItemKeys.Stage_Stage4_Camp), "the fourth camp enables field actions");
        Assert(!CampActions.IsCampStage(GDEItemKeys.Stage_Stage2_2) && !CampActions.IsCampStage(null),
            "combat fields and uninitialized stages retain their original movement rules");
        foreach (string stage in new[] { "Stage2_1", "Stage2_2", "Stage3" })
        {
            var field = new WorldSnapshotDto
            {
                sceneMode = "overworld", overworld = new OverworldMapDto { stageKey = stage, isCamp = true }
            };
            Assert(!CampActions.IsCampField(field), "the native post-boss camp flag does not make a combat field a camp");
        }
    }

    private static void Test_CampItemTargetBinding()
    {
        var view = new CampItemsDto { modalSessionId = "fire" };
        view.targets.Add(new CampItemTargetDto { itemIndex = 1, stackCount = 2, modalOptionId = "bread" });
        var p = new CommandPayload { modalSessionId = "fire", modalOptionId = "bread", itemIndex = 1 };
        Assert(CampItemActions.Offered(view, p), "current inventory slot");
        p.itemIndex = 0;
        Assert(!CampItemActions.Offered(view, p), "moved item");
        p.itemIndex = 1;
        p.modalOptionId = "other";
        Assert(!CampItemActions.Offered(view, p), "different item");
        p.modalOptionId = "bread";
        view.modalSessionId = "reopened";
        Assert(!CampItemActions.Offered(view, p), "reopened panel");
    }

    private static void Test_CrimsonFieldWithoutMapTerrain()
    {
        var map = new OverworldMapDto { stageKey = "Stage_Crimson", mapReady = true };
        Assert(WorldStateReader.IsCrimsonWalkField(map), "village spawn has no minimap terrain");
        map.fullMapOpen = true;
        Assert(!WorldStateReader.IsCrimsonWalkField(map), "map overlay");
        map.fullMapOpen = false;
        map.movementLocked = true;
        Assert(!WorldStateReader.IsCrimsonWalkField(map), "controller lock");
        map.movementLocked = false;
        map.mapReady = false;
        Assert(!WorldStateReader.IsCrimsonWalkField(map), "scene transition");
        map.mapReady = true;
        map.stageKey = "Stage2_1";
        Assert(!WorldStateReader.IsCrimsonWalkField(map), "unrelated empty map");
    }

    private static void Test_HatchRoadNeedsVisibleGround()
    {
        var ground = WorldStateReader.ProjectMapMarker(6, 8, true, false, "ground");
        Assert(WorldStateReader.HasGroundPath(false, ground), "public ground preserves the route");
        Assert(!WorldStateReader.HasGroundPath(true, ground) &&
            !WorldStateReader.HasGroundPath(false, WorldStateReader.ProjectMapMarker(6, 8, false, false, "ground")) &&
            !WorldStateReader.HasGroundPath(false, WorldStateReader.ProjectMapMarker(6, 8, true, false, "event")),
            "preview, fog and other icons cannot reveal a route");
    }

    private static void Test_CampEntryReadsOnlyVisibleSceneryPaths()
    {
        Assert(WorldStateReader.IsVisibleCampTile(true, false, "DemoEvent_Start", true),
            "the rendered spawn path can precede map reveal at (1,3)");
        Assert(WorldStateReader.IsVisibleCampTile(true, false, "Road", true),
            "the visible corridor can precede the minimap");
        Assert(!WorldStateReader.IsVisibleCampTile(false, true, "Road", true),
            "previous reveal does not expose off-camera camp tiles");
        Assert(!WorldStateReader.IsVisibleCampTile(true, false, "HiddenWall", true) &&
            !WorldStateReader.IsVisibleCampTile(true, false, "Event", true) &&
            !WorldStateReader.IsVisibleCampTile(true, false, "Road", false),
            "the scenery exception cannot expose hidden events or blocked geometry");
    }

    private static void Test_CampApproachRequiresReachableTileAndNativeSelection()
    {
        var current = new VisibleTileDto { x = 3, y = 4, walkable = true, distance = 0 };
        Assert(CampActions.MakeFacilityApproach(current, "Campfire / Camp Menu") == null,
            "visible but unreachable facilities do not advertise a walk");
        current.reachable = true;
        var fire = CampActions.MakeFacilityApproach(current, "Campfire / Camp Menu");
        Assert(fire.commandType == "overworld_move_tile" && fire.label == "Walk to (3,4) toward Campfire / Camp Menu" &&
            (string)fire.payload["optionLabel"] == "Campfire / Camp Menu",
            "an approach can start on the anchor tile and keeps the distinct facility target");
        Assert(CampActions.MakeFacilityApproach(current, CampActions.MainStoryPortal).commandType ==
            EndgameTrueEndingActions.PortalEnter, "the touch portal retains the ending confirmation command");

        var latest = new WorldSnapshotDto
        {
            sceneMode = "overworld", stateHash = "1234567890abcdef", overworld = new OverworldMapDto
            {
                stageKey = "Stage_Camp", playerX = 3, playerY = 4
            }
        };
        Assert(WorldActionExecutor.EvaluateCampApproach(latest, false, true, false, 2, "").done == false,
            "reaching the tile does not prove native interaction range");
        Assert(WorldActionExecutor.EvaluateCampApproach(latest, true, true, false, 2, "").errorCode ==
            "CAMP_FACILITY_NOT_REACHED", "a grounded stop without native selection is a short walk");
        Assert(WorldActionExecutor.EvaluateCampApproach(latest, false, true, true, 2, "").status ==
            CommandStatus.Succeeded, "the exact native selection verifies an approach");
    }

    private static void Test_CampLeaveCanSettleUnderRecruitPassive()
    {
        var latest = new WorldSnapshotDto
        {
            overworld = new OverworldMapDto { stageKey = "Stage2_Camp" },
            sceneMode = "modal_popup",
            activeUiType = typeof(PassiveUnlock).Name
        };
        Assert(CampActions.IsCampLeaveScene(latest, "Stage2_Camp", true),
            "a recruitment passive may cover the restored field");
        Assert(!CampActions.IsCampLeaveScene(latest, "Stage2_Camp", false),
            "a passive popup cannot stand in for ordinary departure");
        Assert(!CampActions.IsCampLeaveScene(latest, "Stage_Camp", true),
            "a different field cannot settle the original camp");
        latest.activeUiType = typeof(UI_EnforceComplete).Name;
        Assert(!CampActions.IsCampLeaveScene(latest, "Stage2_Camp", true),
            "an unrelated popup cannot settle the recruitment path");
        latest.sceneMode = "overworld";
        Assert(CampActions.IsCampLeaveScene(latest, "Stage2_Camp", false),
            "returning to the original field still settles ordinary departure");
    }

    private static void Test_CampRecruitCandidate()
    {
        var shown = new CampRecruitDto();
        shown.characters.Add(new CampRecruitCharacterDto { key = "Sizz", index = 0 });
        shown.characters.Add(new CampRecruitCharacterDto { key = "Azar", index = 2 });

        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { characterKey = "Sizz" }).index == 0,
            "key-only payload resolves a displayed card");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { optionIndex = 2 }).key == "Azar",
            "index-only payload resolves a displayed card");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { characterKey = "Azar", optionIndex = 2 }) != null,
            "both selectors may identify the same card");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { characterKey = "Azar", optionIndex = 0 }) == null,
            "conflicting selectors are rejected");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { characterKey = "Pressel" }) == null,
            "a key outside the displayed cards is rejected");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { optionIndex = 1 }) == null,
            "a missing card at an index is rejected");
    }

    private static void Test_CampRecruitPartyEvidence()
    {
        var before = new[] { "Leryn", "MissChain" };
        Assert(CampActions.RecruitAdded(before, new[] { "Leryn", "MissChain", "Sizz" }, "Sizz"),
            "the exact selected character appended to the original party verifies recruitment");
        Assert(!CampActions.RecruitAdded(before, before, "Sizz"), "registration alone fails");
        Assert(!CampActions.RecruitAdded(before, new[] { "Leryn", "MissChain", "Azar" }, "Sizz"),
            "a different recruit fails");
        Assert(!CampActions.RecruitAdded(before, new[] { "Leryn", "Sizz" }, "Sizz"),
            "replacing an existing member fails");
        Assert(!CampActions.RecruitAdded(before, new[] { "Leryn", "MissChain", "Sizz", "Sizz" }, "Sizz"),
            "duplicate additions fail");
        Assert(!CampActions.RecruitAdded(before, new[] { "Leryn", "MissChain", "Leryn" }, "Leryn"),
            "a previously present character cannot verify a new recruit");
    }
}
