using System;
using System.Linq;

namespace ChronoArkGameBridge
{
    internal static class SkillPreviewSafety
    {
        internal static bool SafeToRender(Skill skill)
        {
            return SafeToRender(skill, null);
        }

        // Only the live selector can supply this exact target-effect object. No
        // exception is inherited by buffs attached to extensions or self effects.
        private static bool SafeToRender(Skill skill, GameDataEditor.GDEBuffData freeze)
        {
            // Native AP initializes UsedApNum on countdown instances. Input can also
            // add hit bonuses to BuffTag objects shared by multiple extensions.
            if (skill == null || skill.MySkill == null || skill.AllExtendeds == null ||
                (BattleSystem.instance != null && skill.IsNowCounting)) return false;
            bool battle = BattleSystem.instance != null;
            if (battle && (!SafeBattleEffects(skill.MySkill.Effect_Target, skill.Master, freeze) ||
                           !SafeBattleEffects(skill.MySkill.Effect_Self, skill.Master))) return false;
            float dot = 0, debuff = 0, control = 0;
            foreach (var ext in skill.AllExtendeds)
            {
                if (ext == null || ext.PlusSkillStat == null || ext.TargetBuff == null || ext.SelfBuff == null)
                    return false;
                dot += ext.PlusSkillStat.HIT_DOT;
                debuff += ext.PlusSkillStat.HIT_DEBUFF;
                control += ext.PlusSkillStat.HIT_CC;
            }
            foreach (var ext in skill.AllExtendeds)
            {
                foreach (var tag in ext.TargetBuff.Concat(ext.SelfBuff))
                {
                    if (tag == null || tag.BuffData == null || tag.BuffData.BuffTag == null) return false;
                    if (battle && !SafeBattleBuff(tag.BuffData, skill.Master)) return false;
                    if (ChangesSharedTag(tag.BuffData.BuffTag.Key, dot, debuff, control)) return false;
                }
            }
            return true;
        }

        private static bool SafeBattleEffects(GameDataEditor.GDESkillEffectData effect, BattleChar owner,
            GameDataEditor.GDEBuffData freeze = null)
        {
            return effect == null || effect.Buffs == null ||
                effect.Buffs.All(b => SafeBattleBuff(b, owner, freeze != null && ReferenceEquals(b, freeze)));
        }

        // SkillToolTip.ViewBuffs invokes Init even for a temporary display object.
        // Some overrides change team AP or enqueue an action regardless of View.
        private static bool SafeBattleBuff(GameDataEditor.GDEBuffData data, BattleChar owner, bool freeze = false)
        {
            if (data == null) return false;
            if (data.Hide) return true;
            // ViewBuffs constructs a fresh definition by key before calling
            // DataToBuff. Check that same class without creating a live Buff.
            if (string.IsNullOrEmpty(data.Key)) return false;
            var resolved = new GameDataEditor.GDEBuffData(data.Key);
            if (resolved.Hide || !string.Equals(data.ClassName, resolved.ClassName, StringComparison.Ordinal))
                return false;
            // ViewBuffs passes a null target. DataToBuff then uses the caster as
            // BChar. Even Buff.Init can dispatch IP_BuffUpdate to live equipment.
            if (owner == null || owner.Info == null || owner.Info.Equip == null ||
                owner.Info.Equip.OfType<Item_Equip>().Any(e =>
                    e.ItemScript is IP_BuffUpdate || e.Curse is IP_BuffUpdate)) return false;
            if (string.IsNullOrEmpty(data.ClassName)) return true;
            var type = ChronoArkMod.ModManager.GetType(data.ClassName);
            if (type == null || type.Assembly != typeof(Buff).Assembly || !typeof(Buff).IsAssignableFrom(type))
                return false;
            var init = type.GetMethod("Init", Type.EmptyTypes);
            if (init == null) return false;
            if (init.DeclaringType == typeof(Buff)) return true;
            if (Mod_StatChangeMod.Main == null || Mod_StatChangeMod.Main.UseMod) return false;
            if (init.DeclaringType != type || type.Module.ModuleVersionId != ReviewedModule) return false;
            // This override calls Buff.Init then sets Stun on the display buff only.
            if (freeze) return type == typeof(B_ProgramMaster_1_Select_T);
            if (type.FullName == "B_Leryn_8") return ReviewedHandExtension();
            return ReviewedInit(type.Module.ModuleVersionId, type.FullName,
                (type.FullName == "B_SilverStein_T_2" || type.FullName == "B_Joey_T_0" ||
                 type.FullName == "B_Lian_10_S") && CachedStats(owner.Info));
        }

        // B_Leryn_8.Init creates a local extension through DataToExtended.
        // Only the inspected empty constructor chain is allowed. Do not invoke
        // the factory to test it or permit an addressable load on this path.
        private static bool ReviewedHandExtension()
        {
            var definition = new GameDataEditor.GDESkillExtendedData(GameDataEditor.GDEItemKeys.SkillExtended_Leryn_8_Ex);
            if (string.IsNullOrEmpty(definition.ClassName)) return false;
            var type = ChronoArkMod.ModManager.GetType(definition.ClassName);
            return type != null && type.Assembly == typeof(Buff).Assembly &&
                ReviewedExtension(type.Module.ModuleVersionId, type.FullName, definition.Image_Path);
        }

        internal static bool ReviewedExtension(Guid module, string type, string imagePath)
        {
            return module == ReviewedModule && type == "Leryn_8_Ex" && string.IsNullOrEmpty(imagePath);
        }

        private static readonly System.Reflection.FieldInfo LastUpdate = typeof(Character).GetField(
            "getstat_BeforeFrameCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private static bool CachedStats(Character owner)
        {
            return CachedStats(owner, UnityEngine.Time.frameCount);
        }

        private static bool CachedStats(Character owner, int frame)
        {
            return LastUpdate != null && owner != null && owner.G_get_stat != null && owner.G_get_stat.maxhp > 0 &&
                (int)LastUpdate.GetValue(owner) + 180 > frame;
        }

        internal static bool FreshFreezePair(Character ally, Character caster, int frame)
        {
            return !ReferenceEquals(ally, caster) && CachedStats(ally, frame) && CachedStats(caster, frame);
        }

        // The option belongs to the ally. DescExtended reads the enemy's ATK,
        // whereas the tooltip entry point reads the displayed ally's GetStat.
        internal static bool SafeFreezeOption(Skill skill, SkillButton button, BattleChar caster)
        {
            var battle = BattleSystem.instance;
            if (battle == null || battle.MainQueueData == null ||
                battle.MainQueueData.Key != EndgameTrueEndingActions.MasterQueue ||
                typeof(S_ProgramMaster_1_Select).Module.ModuleVersionId != ReviewedModule ||
                skill == null || skill.MySkill == null ||
                skill.MySkill.KeyID != GameDataEditor.GDEItemKeys.Skill_S_ProgramMaster_1_Select ||
                skill.AllExtendeds == null || skill.AllExtendeds.Count != 1 ||
                button == null || button.ClickDelegate == null || !ReferenceEquals(button.Myskill, skill) ||
                !ReferenceEquals(skill.MyButton, button)) return false;

            var ext = skill.AllExtendeds[0] as S_ProgramMaster_1_Select;
            var ally = skill.Master;
            if (ally == null || caster == null || !(caster is BattleEnemy) ||
                ally.Info == null || caster.Info == null || !ally.Info.Ally || caster.Info.Ally ||
                caster.Info.KeyData != GameDataEditor.GDEItemKeys.Enemy_ProgramMaster ||
                !ReferenceEquals(ally.BattleInfo, battle) || !ReferenceEquals(caster.BattleInfo, battle) ||
                !ReferenceEquals(skill.MyTeam, battle.AllyTeam) ||
                !ReferenceEquals(ally.MyTeam, battle.AllyTeam) || !ReferenceEquals(caster.MyTeam, battle.EnemyTeam) ||
                battle.AllyTeam == null || battle.EnemyTeam == null ||
                battle.AllyTeam.Chars == null || !battle.AllyTeam.Chars.Any(c => ReferenceEquals(c, ally)) ||
                battle.EnemyTeam.Chars == null || !battle.EnemyTeam.Chars.Any(c => ReferenceEquals(c, caster)) ||
                !FreezeBinding(skill, ext, button.CharData, caster, button.ClickDelegate) ||
                !FreshFreezePair(ally.Info, caster.Info, UnityEngine.Time.frameCount)) return false;

            // CloneSkill gives the effect a new GUID. Check its actual payload.
            var target = skill.MySkill.Effect_Target;
            var self = skill.MySkill.Effect_Self;
            if (target == null || target.Buffs == null || target.Buffs.Count != 1 ||
                (self != null && self.Buffs != null && self.Buffs.Count != 0)) return false;
            var buff = target.Buffs[0];
            return buff != null && !buff.Hide &&
                buff.Key == GameDataEditor.GDEItemKeys.Buff_B_ProgramMaster_1_Select_T &&
                buff.ClassName == "B_ProgramMaster_1_Select_T" && SafeToRender(skill, buff);
        }

        internal static bool FreezeBinding(Skill skill, S_ProgramMaster_1_Select ext, BattleChar displayed,
            BattleChar caster, SkillButton.SkillClickDel click)
        {
            if (skill == null || ext == null || ext.GetType() != typeof(S_ProgramMaster_1_Select) ||
                ReferenceEquals(caster, null) || ReferenceEquals(displayed, null) || ReferenceEquals(caster, displayed) ||
                !ReferenceEquals(skill.Master, displayed) || !ReferenceEquals(ext.MySkill, skill) ||
                !ReferenceEquals(ext.MasterChar, caster) || click == null) return false;
            // The selector combines its own handlers with the original Del callback.
            // Reading Passive_Char.BChar instead would refresh the game's owner cache.
            int matches = 0;
            foreach (var handler in click.GetInvocationList())
            {
                var source = handler.Target as S_ProgramMaster_1;
                if (source == null) continue;
                if (source.GetType() != typeof(S_ProgramMaster_1) || handler.Method.Name != "Del" ||
                    source.MySkill == null || !ReferenceEquals(source.MySkill.Master, caster) ||
                    !ReferenceEquals(source.MyChar, caster.Info)) return false;
                matches++;
            }
            return matches == 1;
        }

        // 24139319. These exact overrides only initialize the temporary buff
        // and its own stats. Never opt in subclasses or another game assembly.
        private static readonly Guid ReviewedModule = new Guid("8c332201-57dd-4e3d-9374-38c16172bf2d");

        internal static bool ReviewedInit(Guid module, string type, bool cachedStats)
        {
            if (module != ReviewedModule) return false;
            switch (type)
            {
                case "B_Joey_T_0": // DescExtended reads HIT_DOT.
                case "B_Lian_10_S": // DescExtended reads ATK.
                case "B_SilverStein_T_2":
                    return cachedStats;
                case "B_Joey_T_7":
                case "B_Joey_T_8":
                case "B_Joey_10_T":
                case "B_Joey_12_T":
                case "B_Lian_4_T":
                case "B_Lian_P_0":
                case "B_Lian_P_0_NoApBonus_Ver":
                case "B_Lian_P_1":
                case "B_Lian_2_S":
                case "B_Lian_11_T":
                case "B_SilverStein_T_2_1":
                case "B_SilverStein_3_T":
                case "B_SilverStein_3_T_0":
                case "B_SilverStein_6":
                case "B_SilverStein_7_S":
                case "B_SilverStein_11_T":
                case "B_FanaticBoss_BonusEffect": // OnePassive
                case "B_DarkCross": // IgnoreTaunt
                case "LerynMainBuff": // Strength
                    return true;
                default:
                    return LocalBuffInitializers.Matches(module, type);
            }
        }

        internal static bool ChangesSharedTag(string key, float dot, float debuff, float control)
        {
            return (key == GameDataEditor.GDEItemKeys.BuffTag_DOT && (int)dot != 0) ||
                (key == GameDataEditor.GDEItemKeys.BuffTag_Debuff && (int)debuff != 0) ||
                (key == GameDataEditor.GDEItemKeys.BuffTag_CrowdControl && (int)control != 0);
        }
    }
}
