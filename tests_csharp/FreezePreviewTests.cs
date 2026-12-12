using System;
using System.Reflection;
using System.Runtime.Serialization;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static T FreezeFixture<T>() where T : class
    {
        return (T)FormatterServices.GetUninitializedObject(typeof(T));
    }

    private static void Test_ProgramMasterFreezePreview()
    {
        var ally = FreezeFixture<BattleAlly>();
        var boss = FreezeFixture<BattleEnemy>();
        var other = FreezeFixture<BattleEnemy>();
        ally.Info = FreezeFixture<Character>();
        boss.Info = FreezeFixture<Character>();
        other.Info = FreezeFixture<Character>();
        var skill = FreezeFixture<Skill>();
        skill.Master = ally;
        var ext = FreezeFixture<S_ProgramMaster_1_Select>();
        ext.MySkill = skill;
        ext.MasterChar = boss;
        var source = FreezeFixture<S_ProgramMaster_1>();
        source.MyChar = boss.Info;
        source.MySkill = FreezeFixture<Skill>();
        source.MySkill.Master = boss;
        bool invoked = false;
        SkillButton.SkillClickDel ui = delegate(SkillButton _) { invoked = true; };
        SkillButton.SkillClickDel click = ui;
        click += source.Del;
        click += ui;
        Assert(SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, click) && !invoked,
            "Reading a combined selector callback must not execute a click.");
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, ui),
            "A generic selector is not a freeze handoff.");
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, click + click),
            "Reject duplicate freeze callbacks.");
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, other, boss, click),
            "A stale displayed recipient cannot borrow the original option.");
        ext.MasterChar = other;
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, ally, other, click) &&
            !SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, click),
            "The description caster and the click source must still be the same boss.");
        ext.MasterChar = boss;
        ext.MySkill = FreezeFixture<Skill>();
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, click), "Reject a recycled extension.");

        var last = typeof(Character).GetField("getstat_BeforeFrameCount", BindingFlags.Instance | BindingFlags.NonPublic);
        ally.Info.G_get_stat = FreezeFixture<Stat>();
        boss.Info.G_get_stat = FreezeFixture<Stat>();
        ally.Info.G_get_stat.maxhp = 12;
        boss.Info.G_get_stat.maxhp = 99;
        last.SetValue(ally.Info, 1);
        last.SetValue(boss.Info, 1);
        Assert(SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "Both caches are 179 frames old.");
        last.SetValue(boss.Info, 0);
        Assert(!SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "The caster would refresh.");
        last.SetValue(boss.Info, 1);
        last.SetValue(ally.Info, 0);
        Assert(!SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "The displayed ally would refresh.");
        last.SetValue(ally.Info, 1);
        ally.Info.G_get_stat.maxhp = 0;
        Assert(!SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "Uninitialized max HP.");
        ally.Info.G_get_stat.maxhp = 12;
        boss.Info.G_get_stat = null;
        Assert(!SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "Missing caster stats.");
        Assert(!SkillPreviewSafety.ReviewedInit(typeof(Buff).Module.ModuleVersionId, "B_ProgramMaster_1_Select_T", true),
            "The generic hand, fixed ability and world preview paths must still refuse this override.");
    }
}
