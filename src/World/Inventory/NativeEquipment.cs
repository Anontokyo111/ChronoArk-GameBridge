using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal static class EquipmentLock
    {
        // Scroll windows can leave MyManager pointing at a plain inventory,
        // disabling ItemBase.UnChangeable's CharEquipInven branch. Determine
        // wear from the actual party lists, independently of the current tab.
        internal static bool Read(ItemBase item, TempSaveData run)
        {
            if (item.UnChangeable) return true;
            var equipment = item as Item_Equip;
            if (equipment == null) return false;
            if (run == null || run.Party == null) throw new InvalidOperationException("Party unavailable.");
            bool worn = run.Party.Any(member => member != null && member.Equip != null &&
                member.Equip.Exists(slot => ReferenceEquals(slot, item)));
            return WornLock(worn, () => equipment.IsCurse);
        }

        internal static bool WornLock(bool worn, Func<bool> readCurse)
        {
            return worn && readCurse();
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        // ==================== Low-Level Native Equip Primitives Seam ====================

        internal enum AsyncEffectStatus
        {
            None,
            Pending,
            Completed,
            Faulted,
            UnobservableHandle
        }

        internal sealed class AsyncEffectObservation
        {
            internal AsyncEffectStatus status;
            internal string detail;
        }

        /// <summary>
        /// Strictly low-level native equip primitives. Implementations MUST NOT perform swap
        /// orchestration or compensation logic; production WorldActionExecutor owns commit,
        /// failure classification, dual-slot compensation, and conservation verification.
        /// </summary>
        internal interface INativeEquipPrimitives
        {
            bool IsInBattle();
            bool IsInventoryAvailable();
            int GetInventoryCount();
            object ReadInventorySlot(int itemIndex);
            bool IsEquipItem(object item);
            string GetItemKey(object item);
            bool TryReadUnchangeable(object item, out bool unchangeable, out string error);

            bool IsCharacterValid(int charIndex);
            int GetPartyCount();
            bool IsEquipListAvailable(int charIndex);
            int GetEquipSlotCount(int charIndex);
            object ReadEquipSlot(int charIndex, int slotIndex);
            bool TryReadCharacterStats(int charIndex, out int hp, out int maxHp, out int atk, out string error);

            bool HasNativeEquipInven(int charIndex);
            bool IsUiManagerAvailable();
            int CountAsyncEquipListeners(int charIndex, object incomingEquip);
            bool TryCheckNativeOnDropSlot(int charIndex, object incomingEquip, out bool blocked, out string error);

            void InvokeNativeEquipAddNewItem(int charIndex, int slotIndex, object equipItem);
            void InvokeNativeInventoryPut(int itemIndex, object item);
            void InvokeNativeInventoryClear(int itemIndex);

            void RestoreEquipSlotDirect(int charIndex, int slotIndex, object originalItem);
            void RestoreInventorySlotDirect(int itemIndex, object originalItem);
            void RestoreCharacterHpAndRecomputeStats(int charIndex, int originalHp);
            void RefreshEquipAndInventoryUiBestEffort(int charIndex);

            AsyncEffectObservation ObserveAsyncEquipListeners(int charIndex, object equippedItem);
        }

        internal static bool CanPreviewNativeEquipment(int charIndex, ItemBase item)
        {
            TempSaveData save = PlayData.TSavedata;
            if (!(item is Item_Equip) || save == null || save.Party == null
                || charIndex < 0 || charIndex >= save.Party.Count)
                return false;

            Character member = save.Party[charIndex];
            if (member == null || member.Equip == null) return false;
            try
            {
                // Match CharEquipInven.OnDropSlot's character-data checks without resolving
                // the widget. The live write path may bind it lazily via EquipUpdate.
                int matchingStack = 0;
                foreach (ItemBase equipped in member.Equip)
                    if (equipped != null && equipped.itemkey == item.itemkey) matchingStack += equipped.StackCount;

                return CanPreviewEquipmentRules(item.itemkey, matchingStack,
                    () => Misc.IsFemale(member.KeyData),
                    () => member.GetData != null && member.GetData.Role != null
                        && member.GetData.Role.Key == GameDataEditor.GDEItemKeys.CharRole_Role_Support);
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool CanPreviewEquipmentRules(string itemKey, int matchingStack,
            Func<bool> isFemale, Func<bool> isSupport)
        {
            if (string.IsNullOrEmpty(itemKey) || matchingStack != 0) return false;
            if (itemKey == GameDataEditor.GDEItemKeys.Item_Equip_FoxOrb
                || itemKey == GameDataEditor.GDEItemKeys.Item_Equip_FoxOrb_0)
                return isFemale();
            if (itemKey == GameDataEditor.GDEItemKeys.Item_Equip_Guitar)
                return isSupport();
            return true;
        }

        private sealed class UnityNativeEquipPrimitives : INativeEquipPrimitives
        {
            internal static readonly UnityNativeEquipPrimitives Instance = new UnityNativeEquipPrimitives();

            public bool IsInBattle()
            {
                return BattleSystem.instance != null;
            }

            public bool IsInventoryAvailable()
            {
                return PartyInventory.InvenM != null && PartyInventory.InvenM.InventoryItems != null;
            }

            public int GetInventoryCount()
            {
                return IsInventoryAvailable() ? PartyInventory.InvenM.InventoryItems.Count : 0;
            }

            public object ReadInventorySlot(int itemIndex)
            {
                if (!IsInventoryAvailable()) return null;
                var list = PartyInventory.InvenM.InventoryItems;
                return (itemIndex >= 0 && itemIndex < list.Count) ? list[itemIndex] : null;
            }

            public bool IsEquipItem(object item)
            {
                Item_Equip eq = item as Item_Equip;
                if (eq == null) return false;
                try { return eq.GetisEquip; } catch (Exception) { return false; }
            }

            public string GetItemKey(object item)
            {
                ItemBase raw = item as ItemBase;
                return raw != null ? raw.itemkey : null;
            }

            public bool TryReadUnchangeable(object item, out bool unchangeable, out string error)
            {
                unchangeable = true;
                error = null;
                ItemBase raw = item as ItemBase;
                if (raw == null)
                {
                    error = "Item reference is null or not ItemBase.";
                    return false;
                }
                try
                {
                    // Fail-Closed: NEVER convert a getter exception into unchangeable=false!
                    unchangeable = EquipmentLock.Read(raw, PlayData.TSavedata);
                    return true;
                }
                catch (Exception ex)
                {
                    unchangeable = true;
                    error = ex.GetType().Name + ": " + ex.Message;
                    return false;
                }
            }

            public bool IsCharacterValid(int charIndex)
            {
                TempSaveData ts = PlayData.TSavedata;
                return ts != null && ts.Party != null && charIndex >= 0 && charIndex < ts.Party.Count && ts.Party[charIndex] != null;
            }

            public int GetPartyCount()
            {
                TempSaveData ts = PlayData.TSavedata;
                return (ts != null && ts.Party != null) ? ts.Party.Count : 0;
            }

            public bool IsEquipListAvailable(int charIndex)
            {
                if (!IsCharacterValid(charIndex)) return false;
                return PlayData.TSavedata.Party[charIndex].Equip != null;
            }

            public int GetEquipSlotCount(int charIndex)
            {
                if (!IsEquipListAvailable(charIndex)) return 0;
                return PlayData.TSavedata.Party[charIndex].Equip.Count;
            }

            public object ReadEquipSlot(int charIndex, int slotIndex)
            {
                if (!IsEquipListAvailable(charIndex)) return null;
                var eq = PlayData.TSavedata.Party[charIndex].Equip;
                return (slotIndex >= 0 && slotIndex < eq.Count) ? eq[slotIndex] : null;
            }

            public bool TryReadCharacterStats(int charIndex, out int hp, out int maxHp, out int atk, out string error)
            {
                hp = 0; maxHp = 0; atk = 0; error = null;
                if (!IsCharacterValid(charIndex))
                {
                    error = "Character unavailable.";
                    return false;
                }
                try
                {
                    Character ch = PlayData.TSavedata.Party[charIndex];
                    Stat st = ch.get_stat;
                    hp = ch.Hp;
                    maxHp = st != null ? st.maxhp : ch.BeforeMaxHP;
                    atk = st != null ? (int)Math.Round(st.atk) : 0;
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.GetType().Name + ": " + ex.Message;
                    return false;
                }
            }

            public bool HasNativeEquipInven(int charIndex)
            {
                AllyWindow aw;
                return ResolveCharEquipInven(charIndex, out aw) != null;
            }

            public bool IsUiManagerAvailable()
            {
                return UIManager.inst != null;
            }

            public int CountAsyncEquipListeners(int charIndex, object incomingEquip)
            {
                int count = 0;
                if (IsEquipListAvailable(charIndex))
                {
                    var eqList = PlayData.TSavedata.Party[charIndex].Equip;
                    for (int i = 0; i < eqList.Count; i++)
                    {
                        Item_Equip existing = eqList[i] as Item_Equip;
                        if (existing != null && existing.ItemScript is IP_EquipItem) count++;
                    }
                }
                Item_Equip inc = incomingEquip as Item_Equip;
                if (inc != null && inc.ItemScript is IP_EquipItem) count++;
                return count;
            }

            public bool TryCheckNativeOnDropSlot(int charIndex, object incomingEquip, out bool blocked, out string error)
            {
                blocked = true;
                error = null;
                try
                {
                    AllyWindow aw;
                    CharEquipInven equipInven = ResolveCharEquipInven(charIndex, out aw);
                    if (equipInven == null)
                    {
                        error = "CharEquipInven unavailable.";
                        return false;
                    }
                    ItemBase raw = incomingEquip as ItemBase;
                    if (raw == null)
                    {
                        error = "Incoming item is not ItemBase.";
                        return false;
                    }
                    // Native CharEquipInven.OnDropSlot returns TRUE when blocked, FALSE when allowed.
                    blocked = equipInven.OnDropSlot(raw);
                    return true;
                }
                catch (Exception ex)
                {
                    blocked = true;
                    error = ex.GetType().Name + ": " + ex.Message;
                    return false;
                }
            }

            public void InvokeNativeEquipAddNewItem(int charIndex, int slotIndex, object equipItem)
            {
                AllyWindow aw;
                CharEquipInven equipInven = ResolveCharEquipInven(charIndex, out aw);
                if (equipInven == null) throw new InvalidOperationException("CharEquipInven unavailable.");
                ItemBase raw = equipItem as ItemBase;
                if (raw == null) throw new InvalidOperationException("Item is not ItemBase.");
                equipInven.AddNewItem(slotIndex, raw);
            }

            public void InvokeNativeInventoryPut(int itemIndex, object item)
            {
                if (!IsInventoryAvailable()) throw new InvalidOperationException("PartyInventory.InvenM unavailable.");
                PartyInventory.InvenM.AddNewItem(itemIndex, item as ItemBase);
            }

            public void InvokeNativeInventoryClear(int itemIndex)
            {
                if (!IsInventoryAvailable()) throw new InvalidOperationException("PartyInventory.InvenM unavailable.");
                PartyInventory.InvenM.DelItem(itemIndex);
            }

            public void RestoreEquipSlotDirect(int charIndex, int slotIndex, object originalItem)
            {
                if (!IsEquipListAvailable(charIndex)) throw new InvalidOperationException("Character.Equip unavailable during compensation.");
                PlayData.TSavedata.Party[charIndex].Equip[slotIndex] = originalItem as ItemBase;
            }

            public void RestoreInventorySlotDirect(int itemIndex, object originalItem)
            {
                if (!IsInventoryAvailable()) throw new InvalidOperationException("PartyInventory.InvenM unavailable during compensation.");
                PartyInventory.InvenM.InventoryItems[itemIndex] = originalItem as ItemBase;
            }

            public void RestoreCharacterHpAndRecomputeStats(int charIndex, int originalHp)
            {
                if (!IsCharacterValid(charIndex)) throw new InvalidOperationException("Character unavailable during compensation.");
                Character ch = PlayData.TSavedata.Party[charIndex];
                ch.Hp = originalHp;
                ch.ForceGetStat();
            }

            public void RefreshEquipAndInventoryUiBestEffort(int charIndex)
            {
                try
                {
                    CharStatV4 charStat = WorldStateReader.FindActive<CharStatV4>();
                    if (charStat != null) charStat.UpdateCharEquip();
                }
                catch (Exception) { }
                try
                {
                    if (PartyInventory.Ins != null) PartyInventory.Ins.UpdateInvenUI();
                }
                catch (Exception) { }
            }

            public AsyncEffectObservation ObserveAsyncEquipListeners(int charIndex, object equippedItem)
            {
                // Verified by IL (CharEquipInven.AddNewItem IL_00a9..IL_00ae):
                // UIManager.inst.StartCoroutine(cb.ItemEquip(equip)) return handle is discarded (pop).
                // Therefore, in live Unity without a coroutine hook, async listener completion is genuinely unobservable.
                // Never fabricate a completed signal!
                int count = CountAsyncEquipListeners(charIndex, equippedItem);
                if (count == 0)
                {
                    return new AsyncEffectObservation { status = AsyncEffectStatus.None };
                }
                return new AsyncEffectObservation
                {
                    status = AsyncEffectStatus.UnobservableHandle,
                    detail = "CharEquipInven.AddNewItem discards StartCoroutine handle for " + count + " IP_EquipItem listener(s)."
                };
            }

            private static CharEquipInven ResolveCharEquipInven(int charIndex, out AllyWindow allyWin)
            {
                allyWin = null;
                TempSaveData ts = PlayData.TSavedata;
                if (ts == null || ts.Party == null || charIndex < 0 || charIndex >= ts.Party.Count) return null;
                Character ch = ts.Party[charIndex];
                if (ch == null || ch.Equip == null) return null;

                FieldSystem fs = FieldSystem.instance;
                if (fs != null && fs.PartyWindow != null && charIndex < fs.PartyWindow.Count)
                {
                    AllyWindow aw = fs.PartyWindow[charIndex];
                    if (aw != null && aw.MyInven != null)
                    {
                        allyWin = aw;
                        if (aw.Info != ch) aw.Info = ch;
                        if (aw.MyInven.Info != ch || !ReferenceEquals(aw.MyInven.InventoryItems, ch.Equip) || !aw.MyInven.Equip)
                        {
                            try { aw.EquipUpdate(); } catch (Exception) { }
                        }
                        if (aw.MyInven.Info == ch && ReferenceEquals(aw.MyInven.InventoryItems, ch.Equip) && aw.MyInven.Equip)
                        {
                            return aw.MyInven;
                        }
                    }
                }

                CharStatV4 charStat = WorldStateReader.FindActive<CharStatV4>();
                if (charStat != null)
                {
                    CharFace face = ResolvePartyFace(charStat, charIndex);
                    if (face != null && face.Equip != null)
                    {
                        if (face.Equip.Info == ch && ReferenceEquals(face.Equip.InventoryItems, ch.Equip) && face.Equip.Equip)
                        {
                            return face.Equip;
                        }
                    }
                }

                return null;
            }
        }
    }
}
