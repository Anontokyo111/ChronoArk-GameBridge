using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ChronoArkGameBridge;
using Mono.Cecil;
using Newtonsoft.Json.Linq;

public static partial class CommandExecutorDynamicTests
{
    private static void Test_TooltipAssembly()
    {
        var module = typeof(Skill).Module;
        string expected = module.ModuleVersionId == AuditedTooltipModules[0]
            ? "C4C187948B0B7A2227EE58E38243362222134193EB6A345EFFDDE2F26163191E"
            : "19608C101B40D7393E8416D76B71ADF96BA0DD86C2572C810328B2F2FD1BF3B4";
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var dll = File.OpenRead(module.Assembly.Location))
            Assert(AuditedTooltipModules.Contains(module.ModuleVersionId) &&
                BitConverter.ToString(sha.ComputeHash(dll)).Replace("-", "") == expected,
                "Run against the exact audited Assembly-CSharp binary: " + module.ModuleVersionId);
    }

    private static Skill TemplateSkill(Skill_Extended ext)
    {
        var skill = FreezeFixture<Skill>();
        skill.MySkill = FreezeFixture<GameDataEditor.GDESkillData>();
        skill.AllExtendeds = new List<Skill_Extended> { ext };
        ext.MySkill = skill;
        return skill;
    }

    private static void Test_TooltipReplacements()
    {
        // Compare resolved operands as well as opcodes. No native override is executed.
        using (var game = AssemblyDefinition.ReadAssembly(typeof(Skill).Assembly.Location))
        {
            Func<Type, string[]> body = type =>
            {
                var method = game.MainModule.GetType(type.FullName).Methods.Single(m =>
                    m.Name == "DescExtended" && m.Parameters.Count == 1 &&
                    m.Parameters[0].ParameterType.FullName == "System.String");
                Assert(method.HasBody && !method.Body.HasExceptionHandlers, type.Name);
                return method.Body.Instructions.Select(i => i.OpCode.Name +
                    (i.Operand == null ? "" : " " + i.Operand)).ToArray();
            };
            Assert(body(typeof(Skill_Extended)).SequenceEqual(new[] { "ldarg.1", "ret" }), "Identity base text");
            Action<Skill_Extended, string, string> check = (ext, field, value) =>
            {
                var expected = new List<string> { "ldarg.0", "ldarg.1",
                    "call System.String Skill_Extended::DescExtended(System.String)", "ldstr &a" };
                if (field == null) expected.Add("ldstr " + value);
                else
                {
                    expected.Add("ldarg.0");
                    if (field == "Target_BaseDMG")
                        expected.Add("ldflda SkillBasestat Skill_Extended::SkillBasePlus");
                    var owner = field == "Target_BaseDMG" ? "SkillBasestat" : ext.GetType().FullName;
                    expected.Add("ldflda System.Int32 " + owner + "::" + field);
                    expected.Add("call System.String System.Int32::ToString()");
                }
                expected.Add("callvirt System.String System.String::Replace(System.String,System.String)");
                expected.Add("ret");
                Assert(body(ext.GetType()).SequenceEqual(expected), "Native IL drift: " + ext.GetType().Name);
                var skill = TemplateSkill(ext);
                foreach (var module in AuditedTooltipModules)
                    Assert(PlayerTooltip.PassiveDescription(module, skill, "x &a / &a") == "x " + value + " / " + value,
                        "Reviewed replacement " + ext.GetType().Name + " " + module);
                Assert(PlayerTooltip.PassiveDescription(Guid.Empty, skill, "&a") == "&a", "Unknown module");
            };
            check(FreezeFixture<Extended_Priest_5>(), null, "20%");
            check(FreezeFixture<S_ShadowPriest_3>(), null, "8");
            foreach (var ext in new Skill_Extended[] { FreezeFixture<Extended_Prime_S_0>(), FreezeFixture<Extended_Prime_S_2>() })
            {
                ext.SkillBasePlus.Target_BaseDMG = 26;
                check(ext, "Target_BaseDMG", "26");
            }
            var shield = FreezeFixture<S_Prime_11>();
            shield.LeftNum = 2;
            check(shield, "LeftNum", "2");
            var heal = FreezeFixture<SkillExtended_ShadowPriest_Thurible>();
            heal.HealNum = 17;
            check(heal, "HealNum", "17");
            var king = FreezeFixture<S_S4_King_P2Start_1>();
            king.Per = 31;
            check(king, "Per", "31");
            var sword = FreezeFixture<S_LBossFirst_LucySwordremove>();
            sword.Num = 4;
            check(sword, "Num", "4");
            var wave = FreezeFixture<S_ProgramMaster_0_1>();
            wave.Damage = 18;
            check(wave, "Damage", "18");
            var cleanse = FreezeFixture<Extended_S2_MainBoss_1_Lucy_0>();
            cleanse.Num = 3;
            check(cleanse, "Num", "3");
            var shot = FreezeFixture<S_Gunman_0_1>();
            shot.Damage = 11;
            check(shot, "Damage", "11");
        }
    }

    private static void Test_PassiveTemplateGuards()
    {
        var ext = FreezeFixture<S_Prime_11>();
        var skill = TemplateSkill(ext);
        var empty = TemplateSkill(FreezeFixture<Skill_Extended>());
        empty.AllExtendeds.Clear();
        foreach (var module in AuditedTooltipModules)
            Assert(SkillPreviewSafety.ReviewedDefinition(module, empty), "Reviewed bare skill " + module);
        foreach (var module in new[] { Guid.Empty, new Guid("11de4614-cf07-457f-bc3a-9752786aec57") })
            Assert(!SkillPreviewSafety.ReviewedDefinition(module, empty) &&
                PlayerTooltip.PassiveDescription(module, skill, "&a") == "&a", "No override required to reject " + module);

        var actual = typeof(Skill).Module.ModuleVersionId;
        const string other = "A &amp; B &amount &a_1 x&a &a=3";
        Assert(PlayerTooltip.PassiveDescription(actual, skill, other) == other, "Only a complete token");
        Assert(PlayerTooltip.HasTemplate("伤害a&点") && PlayerTooltip.HasTemplate("命中 b&%") &&
            !PlayerTooltip.HasTemplate("data& x=a&amp; AT&T") &&
            PlayerTooltip.NativeBuffHint("a&") == "TEMPLATE_DESCRIPTION_TRY_VIEW_NATIVE", "Suffix tokens");
        ext.MySkill = empty;
        Assert(PlayerTooltip.PassiveDescription(actual, skill, "&a") == "&a", "Recycled binding");
        ext.MySkill = skill;
        skill.AllExtendeds.Add(ext);
        Assert(PlayerTooltip.PassiveDescription(actual, skill, "&a") == "&a", "Ambiguous callback chain");
        skill.AllExtendeds.RemoveAt(1);
        ext.Data = FreezeFixture<GameDataEditor.GDESkillExtendedData>();
        ext.Data.IsIcon_Path = "badge";
        Assert(PlayerTooltip.PassiveDescription(actual, skill, "&a") == "&a", "Separate icon");
        Assert(PlayerTooltip.PassiveDescription(actual, TemplateSkill(FreezeFixture<S_Leryn_7>()), "&a") == "&a",
            "Unreviewed stat getter");
    }

    private static void Test_PassiveTemplateFallback()
    {
        var ext = FreezeFixture<S_Prime_11>();
        var skill = TemplateSkill(ext);
        skill.Master = ObserverActor<BattleAlly>();
        skill.MySkill.GetType().GetField("_Description", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(skill.MySkill, "<b>&a</b> left<Hard>hidden</Hard>");
        foreach (var hand in new[] { new HandCardDto { instanceId = 31 }, null })
        {
            ext.LeftNum = hand == null ? 2 : 1;
            var result = JObject.FromObject(PlayerTooltip.BoundSkillFallback(skill, "shield", skill.Master, hand, 200));
            Assert((string)result["source"] == "base_description" && (string)result["text"] == ext.LeftNum + " left" &&
                (string)result["nativeViewHint"] == "NATIVE_PREVIEW_REQUIRES_FRESH_STATS" &&
                (hand == null ? result["instanceId"] == null : (int)result["instanceId"] == 31),
                "Fresh instance value without refreshing the actor or claiming a native panel");
        }
    }
}
