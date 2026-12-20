using System;
using System.Collections.Generic;
using GameDataEditor;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        private static void ReadRunMetaAndEconomy(WorldSnapshotDto snap)
        {
            TempSaveData ts = PlayData.TSavedata;
            var meta = new RunMetaDto();
            var econ = new EconomyDto();

            var manager = SaveManager.savemanager;
            if (manager != null) ReadSaveMeta(manager._NowData, meta, econ);

            try
            {
                FieldSystem fs = FieldSystem.instance;
                if (fs != null && fs.GoalDesc != null && fs.GoalDesc.isActiveAndEnabled)
                {
                    meta.storyGoalDesc = Clean(fs.GoalDesc.text);
                }
            }
            catch (Exception) { }

            if (ts != null)
            {
                meta.playMode = ts.NowPlayMode.ToString();
                meta.hopeMode = ts.HopeMode;
                meta.hopeModeLevel = ts.HopeModeLevel;
                meta.stageNum = ts.StageNum;
                meta.stageKey = ts.NowStageMapKey;
                meta.crimsonOpen = ts.Crimson_Open;
                meta.goRedWild = ts.GoRedWild;
                meta.isShiranuiStory = ts.IsShiranuiStory;
                meta.hasSpecialRule = ts.SpRule != null;
                meta.bossClear = ts.BossClear;
                meta.gameStarted = ts.GameStarted;

                ReadPublicMist(meta, ts.bMist);

                econ.gold = ts._Gold;
                econ.soulstones = ts._Soul;
                econ.maxAp = ts._AP;
                if (FieldSystem.instance != null && BattleSystem.instance == null && ts.Party != null && ts.Party.Count > 0)
                    econ.effectiveAp = ReadFieldMana(ts);
                econ.partySpeed = ts._PartySpeed;
                econ.rerollCount = ts.ReRollCount;
                econ.anvilCount = ts.AnvilCount;
                econ.soulUpgradeApCount = ts.SoulUpgrade.AP;
                econ.soulUpgradeDrawCount = ts.SoulUpgrade.SkillDraw;
                econ.soulUpgradeSpdCount = ts.SoulUpgrade.SPD;

                if (ts.LucySkills != null)
                {
                    for (int i = 0; i < ts.LucySkills.Count; i++)
                    {
                        if (!string.IsNullOrEmpty(ts.LucySkills[i]))
                        {
                            snap.lucySkills.Add(ts.LucySkills[i]);
                        }
                    }
                }
            }

            snap.runMeta = meta;
            snap.economy = econ;
        }

        internal static void ReadPublicMist(RunMetaDto meta, BloodyMist mist)
        {
            if (mist == null) return;
            meta.bloodMistLevel = mist.Level;
            // BloodyMist3Option commits 0 or 1. The initial -1 is not a choice.
            meta.bloodMistLevel3Option = mist.Level >= 3 && (mist.Level3_Option == 0 || mist.Level3_Option == 1)
                ? (int?)mist.Level3_Option : null;
            // DoubleBattle sets this flag when the second encounter begins.
            meta.bloodMistLevel4DoubleBoss = mist.Level >= 4 && mist.Level4DoubleBoss ? (bool?)true : null;
        }

        internal static void ReadSaveMeta(NewSaveData data, RunMetaDto meta, EconomyDto econ)
        {
            if (data == null) return;
            meta.difficulty = data.GameOptions.Difficulty;
            // The native getter persists this floor even when called by a snapshot.
            meta.loopNum = Math.Max(499, data.LoopNum);
            econ.timeMoney = data.TimeMoney;
        }

        // CharStatV4.ManaAlignShow uses PlayData.AP. Its Passive getter clears and
        // rebuilds a shared list. Read the same field operands without touching it.
        // BattleTeam.MAXAP has additional live actor bonuses and its own clamp.
        internal static int? ReadFieldMana(TempSaveData run)
        {
            if (run == null || run.Passive_Itembase == null || run.FieldBuffs == null) return null;
            int ap = run._AP;
            foreach (var item in run.Passive_Itembase)
            {
                if (item == null) continue;
                var passive = item as Item_Passive;
                if (passive == null || passive.ItemScript == null || passive.ItemScript.PlusStat == null) return null;
                ap += passive.ItemScript.PlusStat.MPR;
            }
            foreach (var buff in run.FieldBuffs)
            {
                if (buff == null || buff.PlusStat == null) return null;
                ap += buff.PlusStat.MPR;
            }
            if (run.SpRule != null)
            {
                if (run.SpRule.RuleChange == null) return null;
                ap += run.SpRule.RuleChange.PlusMana;
            }
            return ap + run.SoulUpgrade.AP;
        }

        private static void ReadPartyAndInventory(WorldSnapshotDto snap)
        {
            TempSaveData ts = PlayData.TSavedata;
            if (ts == null) return;

            if (ts.Party != null)
            {
                for (int i = 0; i < ts.Party.Count; i++)
                {
                    Character ch = ts.Party[i];
                    if (ch == null) continue;

                    // get_stat can recompute and rescale HP. Only observe the native HUD cache.
                    Stat st = ch.G_get_stat;
                    int upgCost = 0;
                    try { upgCost = ch.UpgradeStoneNum; } catch (Exception) { }

                    var member = new PartyMemberDto
                    {
                        index = i,
                        key = ch.KeyData,
                        name = Clean(ch.Name),
                        level = ch.LV,
                        levelUpSoulCost = upgCost,
                        hp = ch.Hp,
                        maxHp = st != null ? st.maxhp : ch.BeforeMaxHP,
                        incapacitated = ch.Incapacitated,
                        passiveName = Clean(ch.PassiveName)
                    };

                    if (st != null)
                    {
                        member.stats = new CharacterStatsDto
                        {
                            maxHp = st.maxhp,
                            atk = st.atk,
                            reg = st.reg,
                            def = st.def,
                            hit = st.hit,
                            dod = st.dod,
                            cri = st.cri,
                            spd = st.spd
                        };
                    }

                    if (ch.BasicSkill != null && ch.BasicSkill.SkillInfo != null)
                    {
                        member.fixedAbilityKey = ch.BasicSkill.SkillInfo.Key;
                        member.fixedAbilityName = Clean(ch.BasicSkill.SkillInfo.Name);
                    }

                    if (ch.SkillDatas != null)
                    {
                        for (int s = 0; s < ch.SkillDatas.Count; s++)
                        {
                            CharInfoSkillData sd = ch.SkillDatas[s];
                            if (sd != null && sd.SkillInfo != null)
                            {
                                member.skills.Add(Clean(sd.SkillInfo.Name));
                                member.skillKeys.Add(sd.SkillInfo.Key);
                                member.skillDefinitionKeys.Add(string.IsNullOrEmpty(sd.SkillInfo.KeyID)
                                    ? sd.SkillInfo.Key : sd.SkillInfo.KeyID);
                                var enhancement = CampEnforceActions.DescribeApplied(sd);
                                if (enhancement != null)
                                {
                                    if (member.skillEnhancements == null)
                                        member.skillEnhancements = new List<PartySkillEnhancementDto>();
                                    member.skillEnhancements.Add(enhancement);
                                }
                            }
                        }
                    }

                    if (ch.Equip != null)
                    {
                        member.equipSlotCount = ch.Equip.Count;
                        for (int e = 0; e < ch.Equip.Count; e++)
                        {
                            WorldItemDto itemDto = ReadItem(ch.Equip[e], "equip", e, ts);
                            if (itemDto != null) member.equips.Add(itemDto);
                        }
                    }

                    snap.party.Add(member);
                }
            }

            var bag = PartyInventory.InvenM;
            var slots = bag != null && bag.InventoryItems != null ? bag.InventoryItems : ts.Inventory;
            ReadItemList(slots, snap.inventory, "inventory");
            if (slots != null && slots.Count > 0)
            {
                snap.inventoryMaxSlots = slots.Count;
                snap.inventoryFreeSlots = slots.FindAll(item => item == null).Count;
                snap.inventoryUsedSlots = snap.inventoryMaxSlots - snap.inventoryFreeSlots;
            }
            ReadItemList(ts.ActiveInventory, snap.activeItems, "active");
            ReadItemList(ts.Passive_Itembase, snap.relics, "relic");
        }

        private static void ReadItemList(List<ItemBase> source, List<WorldItemDto> target, string defaultType)
        {
            if (source == null) return;
            for (int i = 0; i < source.Count; i++)
            {
                WorldItemDto dto = ReadItem(source[i], defaultType, i, PlayData.TSavedata);
                if (dto != null) target.Add(dto);
            }
        }

        internal static WorldItemDto ReadItem(ItemBase item, string defaultType, int index, TempSaveData run)
        {
            if (item == null) return null;

            Item_Scroll scroll = item as Item_Scroll;
            Item_Equip equip = item as Item_Equip;
            Item_Active active = item as Item_Active;
            Item_Consume consume = item as Item_Consume;
            Item_Passive passive = item as Item_Passive;

            string resolvedType = active != null ? "active"
                : (scroll != null ? "scroll"
                : (equip != null ? "equip"
                : (consume != null ? "consume"
                : (passive != null ? "relic" : defaultType))));
            int? chargeNow = active != null ? (int?)active.ChargeNow : null;
            int? chargeMax = active != null ? (int?)active.ChargeMax : null;

            WorldItemDto dto = BuildRedactedOrIdentifiedItem(
                item.itemkey,
                () =>
                {
                    string name = item.GetName;
                    // The native name includes the enchant after the journal reveals this item.
                    if (equip != null && !equip._Isidentify && !equip.SpecificStatHide
                        && !string.IsNullOrEmpty(equip.Enchant.Name))
                        name = equip.Enchant.Name + " " + name;
                    return Clean(name);
                },
                resolvedType,
                Math.Max(1, item.StackCount),
                () => equip != null ? ReadEquipmentIdentification(equip, run) : item.IsIdentify,
                chargeNow,
                chargeMax,
                null);

            dto.index = index;
            if (equip != null)
            {
                if (!dto.identified)
                {
                    // Inventory restrictions can reveal the hidden key. Only a worn slot
                    // exposes an inability to remove the item.
                    if (defaultType == "equip")
                    {
                        try { dto.equipLocked = EquipmentLock.Read(equip, run); }
                        catch (Exception) { }
                    }
                    return dto;
                }
                try { dto.equipable = equip.GetisEquip; dto.equipLocked = EquipmentLock.Read(equip, run); } catch (Exception) { }
            }
            try { dto.usable = item is Item_Skill || consume != null || scroll != null || item.Consume; }
            catch (Exception) { dto.usable = item is Item_Skill || consume != null || scroll != null; }
            if (dto.identified)
            {
                try { dto.description = Clean(StaticItemDescription(item)); } catch (Exception) { }
                if (equip != null && string.IsNullOrWhiteSpace(dto.description))
                    dto.description = ReadVisibleEquipmentStats(equip);
            }
            return dto;
        }

        // ItemBase reads this dictionary, but virtual overrides instantiate use scripts
        // or call DescExtended. Accept only existing strings, never arbitrary ToString.
        private static readonly System.Reflection.FieldInfo ItemFields = typeof(ItemBase).GetField(
            "KeyDictionary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        internal static string StaticItemDescription(ItemBase item)
        {
            var consume = item as Item_Consume;
            if (consume != null && consume.Data != null) return consume.Data.Description;
            var active = item as Item_Active;
            if (active != null && active.Data != null) return active.Data.Description;
            var fields = ItemFields == null ? null : ItemFields.GetValue(item) as Dictionary<string, object>;
            object value;
            return fields != null && fields.TryGetValue("Description", out value) ? value as string : null;
        }

        private static bool ReadEquipmentIdentification(Item_Equip equip, TempSaveData run)
        {
            if (equip.GetType() != typeof(Item_Equip) || run == null || run.Passive_Itembase == null
                || equip.Curse == null || equip.Enchant == null)
                throw new InvalidOperationException("Equipment identification is unavailable.");

            // Item_Equip.IsIdentify writes _Isidentify when this relic is present.
            // Check the same data to report the native result without changing the item.
            return EquipmentModifiersIdentified(equip, run);
        }

        internal static bool EquipmentModifiersIdentified(Item_Equip equip, TempSaveData run)
        {
            return equip._Isidentify ||
                (equip.Curse != null && equip.Enchant != null &&
                    string.IsNullOrEmpty(equip.Curse.Name) && string.IsNullOrEmpty(equip.Enchant.Name)) ||
                (run != null && run.Passive_Itembase != null && run.Passive_Itembase.Exists(relic =>
                    relic != null && relic.itemkey == GDEItemKeys.Item_Passive_Librariansjournal));
        }

        private static string ReadVisibleEquipmentStats(Item_Equip equip)
        {
            try
            {
                EquipBase script = equip.ItemScript;
                if (script == null || equip.SpecificStatHide) return null;

                // The native tooltip omits this block when stats are hidden. Its default
                // DescInit only formats these two fields. Skip custom implementations.
                var formatter = script.GetType().GetMethod("DescInit", Type.EmptyTypes);
                if (formatter == null || formatter.DeclaringType != typeof(PassiveBase)) return null;
                return Clean(Misc.StatString(script.PlusStat, script.PlusPerStat));
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// P2-01: Strict fail-closed item identification helper.
        /// Defaults identified=false; ONLY reveals rawKey/rawName when readIsIdentify() succeeds and returns true.
        /// </summary>
        internal static WorldItemDto BuildRedactedOrIdentifiedItem(
            string rawKey,
            Func<string> readName,
            string itemType,
            int stackCount,
            Func<bool> readIsIdentify,
            int? chargeNow,
            int? chargeMax,
            Action<string> diagnosticLog)
        {
            bool identified;
            try
            {
                identified = readIsIdentify != null && readIsIdentify();
            }
            catch (Exception ex)
            {
                if (diagnosticLog != null)
                {
                    diagnosticLog("IDENTIFICATION_READ_FAILED itemType=" + (itemType ?? "unknown") + " ex=" + ex.GetType().Name);
                }
                return UnreadableItem(itemType, stackCount);
            }

            if (!identified)
            {
                return new WorldItemDto
                {
                    key = null,
                    name = RedactedItemName(itemType),
                    itemType = itemType,
                    stackCount = Math.Max(1, stackCount),
                    identified = false,
                    identificationStatus = "UNIDENTIFIED"
                };
            }

            string resolvedName = null;
            if (readName != null)
            {
                try { resolvedName = readName(); } catch (Exception) { resolvedName = null; }
            }

            return new WorldItemDto
            {
                key = rawKey,
                name = !string.IsNullOrEmpty(resolvedName) ? resolvedName : rawKey,
                itemType = itemType,
                stackCount = Math.Max(1, stackCount),
                identified = true,
                identificationStatus = "IDENTIFIED",
                chargeNow = chargeNow,
                chargeMax = chargeMax
            };
        }

        private static WorldItemDto UnreadableItem(string itemType, int stackCount)
        {
            return new WorldItemDto
            {
                key = null,
                name = RedactedItemName(itemType),
                itemType = itemType,
                stackCount = Math.Max(1, stackCount),
                identified = false,
                identificationStatus = "IDENTIFICATION_READ_FAILED"
            };
        }

        private static string RedactedItemName(string itemType)
        {
            if (itemType == "scroll") return "Unidentified Scroll";
            if (itemType == "equip") return "Unidentified Equipment";
            return "Unidentified Item";
        }

        // ==================== Scene-Specific Readers ====================
    }
}
