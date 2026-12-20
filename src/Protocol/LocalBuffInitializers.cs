// Lists generated from 24139319 by tools/audit_tooltips.ps1. The generator only
// knows the first build. Preserve the separately audited module gate on regeneration.
// 24139319 SHA256 C4C187948B0B7A2227EE58E38243362222134193EB6A345EFFDDE2F26163191E
// 27371340 SHA256 19608C101B40D7393E8416D76B71ADF96BA0DD86C2572C810328B2F2FD1BF3B4
namespace ChronoArkGameBridge
{
    internal static class LocalBuffInitializers
    {
        private static readonly System.Guid Legacy = new System.Guid("8c332201-57dd-4e3d-9374-38c16172bf2d");
        private static readonly System.Guid Steam27371340 = new System.Guid("11de4614-cf07-457f-bc3a-9752786aec56");

        // Shared only because the generated lists, manual overrides, Leryn factory
        // and freeze selector all matched in both assemblies. Re-audit each path.
        internal static bool IsReviewedModule(System.Guid module)
        {
            return module == Legacy || module == Steam27371340;
        }

        internal static bool HasStatTemplate(System.Guid module, string type)
        {
            return IsReviewedModule(module) && (type == "Extended_Joey_7_3" ||
                type == "Extended_Joey_7_4" ||
                type == "Extended_Joey_7_6" ||
                type == "Extended_Joey_7_7" ||
                type == "Extended_Joey_7_8");
        }

        internal static bool Matches(System.Guid module, string type)
        {
            if (!IsReviewedModule(module)) return false;
            switch (type)
            {
                case "B_AcidFlask":
                case "B_Ballon_P_0":
                case "B_BlackJack_BlockDamage":
                case "B_Blade_0":
                case "B_Blade_1":
                case "B_Blade_2":
                case "B_BloodyMist_ShareDamage":
                case "B_BlueChip_CasinoDLC":
                case "B_BoomBallon_P_0":
                case "B_BrightShield":
                case "B_CamouflageCloak":
                case "B_ClownSuit_0":
                case "B_ClownSuit_1":
                case "B_Control_3":
                case "B_Control_6_T":
                case "B_Control_8":
                case "B_Control_9":
                case "B_DochiHat":
                case "B_DolorousStroke":
                case "B_EnAddDebuff":
                case "B_Featheroflife":
                case "B_Flare":
                case "B_Fugitive_0":
                case "B_GoldenApple":
                case "B_GreatertImmunePotion":
                case "B_GuitarList_0":
                case "B_GuitarList_1":
                case "B_GuitarList_2":
                case "B_GuitarList_P_1":
                case "B_GunmanBoss_Phase2":
                case "B_Gunman_3_T":
                case "B_HealBallon_P_0":
                case "B_Hein_10":
                case "B_Hein_7_S":
                case "B_HolyWater":
                case "B_Horse_0_S":
                case "B_Ilya_6_T":
                case "B_ImmunePotion":
                case "B_LBossFirst_OnlyDefeat":
                case "B_LBossFirst_Phase1EndBarriar":
                case "B_LBossFirst_Phase3_Summon_T_HealStun_T_0":
                case "B_LBossFirst_Summons_CC_Taget":
                case "B_LBossFirst_Summons_CantDraw":
                case "B_LBossFirst_Summons_CantDraw_Lucy":
                case "B_LastStand":
                case "B_Leryn_10":
                case "B_LucyD_1":
                case "B_LucyD_2":
                case "B_Lucy_10":
                case "B_Lucy_33_SwimDLC":
                case "B_MBoss2_0_2_T":
                case "B_MBoss2_0_3_T":
                case "B_MBoss2_1_0_B":
                case "B_MBoss2_1_0_P":
                case "B_MBoss2_1_1_T":
                case "B_MBoss2_1_P":
                case "B_MagicBerry":
                case "B_Mement_1_0_S":
                case "B_Mement_1_T":
                case "B_Mement_5":
                case "B_MissChain_0":
                case "B_MissChain_1_0_T":
                case "B_MissChain_P":
                case "B_MissChain_T_3_0":
                case "B_MissChain_T_4":
                case "B_MissChain_T_5":
                case "B_NearDeath":
                case "B_Outlaw_P_1":
                case "B_Outlaw_P_2":
                case "B_PharosAssassin_0":
                case "B_PharosDPS_T_1":
                case "B_PharosHighPriest_1":
                case "B_Phoenix_2":
                case "B_Phoenix_3":
                case "B_Phoenix_4_0":
                case "B_Phoenix_6_T":
                case "B_Phoenix_7_T":
                case "B_Pierrot_Bat_0_T":
                case "B_Pierrot_Bat_1_T":
                case "B_Pierrot_Bat_2_T":
                case "B_PopcornGirl_4":
                case "B_Potion_Devil_T":
                case "B_Potion_Target_1":
                case "B_Potion_Target_2":
                case "B_Potion_holywater":
                case "B_Potion_weak":
                case "B_Priest_11_T_1":
                case "B_Priest_3_T_0":
                case "B_Priest_4_0":
                case "B_Priest_4_1":
                case "B_Priest_5":
                case "B_Priest_9_T":
                case "B_Prime_10_T":
                case "B_Prime_4_T":
                case "B_Prime_5_T":
                case "B_Public_26_T":
                case "B_Public_30_T":
                case "B_Public_31_T":
                case "B_Public_8":
                case "B_Queen_9_T":
                case "B_Reaper_3":
                case "B_RedChip_CasinoDLC":
                case "B_RemoveStun":
                case "B_S1_Carpenterdoll_P":
                case "B_S1_Carpenterdoll_T":
                case "B_S3_Pope_2_T":
                case "B_S3_Pope_P_2":
                case "B_S3_Wolf_0":
                case "B_S4_Guard_0_0_T":
                case "B_S4_King_Last":
                case "B_S4_King_P1_Half":
                case "B_S4_King_P2Start_S":
                case "B_S4_King_P2_0_T":
                case "B_S4_King_P2_Last":
                case "B_S4_King_P_0":
                case "B_S4_King_minion_0_0_T":
                case "B_ShadowPriest_0_T_0":
                case "B_ShadowPriest_0_T_1":
                case "B_ShadowPriest_11_T":
                case "B_ShadowPriest_7_S":
                case "B_Sizz_6_1_T":
                case "B_Sizz_6_T":
                case "B_SkillEn_Queen_0":
                case "B_SmokeGrande":
                case "B_Sniper_0":
                case "B_SnowGiant_1":
                case "B_SnowGiant_2":
                case "B_Strangth":
                case "B_TW_Red_2_T":
                case "B_Taunt":
                case "B_Tequila":
                case "B_TheVaccine":
                case "B_TrialofStrength":
                case "B_TrialofStrength_Ally":
                case "B_TrialofStrength_TauntEnemy":
                case "B_Trisha_0_T":
                case "B_Trisha_3_S":
                case "B_Trisha_4_T":
                case "B_Trisha_5_S":
                case "B_Trisha_6":
                case "B_Trisha_6_S":
                case "B_Trisha_P_2":
                case "B_WarlockSkull":
                case "B_Whetstone":
                case "B_Wolf_0":
                case "Buff_Reaper_1_T":
                case "CampAPBuff":
                case "CampHPBuff":
                case "Common_Buff_Rest":
                case "ITB_DefendersBanner":
                case "ITB_DestroyersBanner":
                case "P_Animatronics":
                case "P_LBossFirst_OnlyDefeat":
                case "P_S2_MainBoss_0":
                case "P_S2_MainBoss_1":
                case "P_Shiranui":
                case "Protected":
                case "S_Lian_2":
                case "TheLight_1_T":
                case "TheLight_2_T":
                case "TheLight_P_0_1":
                    return true;
                default:
                    return false;
            }
        }
    }
}
