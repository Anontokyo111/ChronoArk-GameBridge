using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Status = ChronoArkGameBridge.WorldActionExecutor.AsyncEffectStatus;

namespace ChronoArkGameBridge
{
    // CharEquipInven.AddNewItem discards StartCoroutine's return value. Observe only
    // the known one-yield iterator, without replacing it or advancing it ourselves.
    internal sealed class EquipIteratorObservation
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static Harmony hooks;
        private static FieldInfo ownerField, stateField;
        private static EquipIteratorObservation active;
        private readonly object owner;
        private readonly object incoming;
        private readonly int character;
        private object iterator;
        private bool dispatching = true;
        private Status status = Status.UnobservableHandle;

        internal EquipIteratorObservation(int index, object item, object listener)
        {
            character = index;
            incoming = item;
            owner = listener;
        }

        internal static void Install()
        {
            if (hooks != null) return;
            var type = typeof(EItem.Ilya_Sword_0).GetNestedType("<ItemEquip>d__1", Fields);
            if (type == null) throw new MissingMemberException("Ilya ItemEquip iterator");
            ownerField = type.GetField("<>4__this", Fields);
            stateField = type.GetField("<>1__state", Fields);
            if (ownerField == null || ownerField.FieldType != typeof(EItem.Ilya_Sword_0) ||
                stateField == null || stateField.FieldType != typeof(int))
                throw new MissingFieldException("Ilya ItemEquip iterator layout");
            hooks = new Harmony("LocalResearch.GameBridge.EquipIterator");
            try
            {
                hooks.Patch(type.GetMethod("MoveNext", Fields),
                    prefix: new HarmonyMethod(typeof(EquipIteratorObservation), "BeforeMove"),
                    postfix: new HarmonyMethod(typeof(EquipIteratorObservation), "AfterMove"));
            }
            catch { Uninstall(); throw; }
        }

        internal static void Uninstall()
        {
            active = null;
            if (hooks == null) return;
            try { hooks.UnpatchAll(hooks.Id); }
            finally { hooks = null; }
        }

        // CharEquipInven.AddNewItem collects listeners BEFORE replacing the slot.
        // The callback owner can be outgoing or in another slot. The command
        // identity and the ItemEquip argument still refer to the incoming item.
        internal static int CountListeners(IList<ItemBase> equipped,
            Item_Equip incomingItem, out IP_EquipItem sole)
        {
            sole = null;
            int count = 0;
            if (equipped != null)
            {
                foreach (var slot in equipped)
                {
                    var item = slot as Item_Equip;
                    if (item == null || !(item.ItemScript is IP_EquipItem)) continue;
                    sole = (IP_EquipItem)item.ItemScript;
                    count++;
                }
            }
            if (incomingItem != null && incomingItem.ItemScript is IP_EquipItem)
            {
                sole = (IP_EquipItem)incomingItem.ItemScript;
                count++;
            }
            if (count != 1) sole = null;
            return count;
        }

        internal static void Begin(int index, Item_Equip item, IList<ItemBase> equipped)
        {
            active = null;
            if (hooks != null) active = ForDispatch(index, item, equipped);
        }

        internal static EquipIteratorObservation ForDispatch(int index, Item_Equip item, IList<ItemBase> equipped)
        {
            IP_EquipItem listener;
            if (item != null && equipped != null &&
                CountListeners(equipped, item, out listener) == 1 &&
                listener.GetType() == typeof(EItem.Ilya_Sword_0))
                return new EquipIteratorObservation(index, item, listener);
            return null;
        }

        internal static void EndDispatch()
        {
            if (active != null) active.SealDispatch();
        }

        internal static Status Read(int index, object item)
        {
            return active == null ? Status.UnobservableHandle : active.StatusFor(index, item);
        }

        internal Status StatusFor(int index, object item)
        {
            return index == character && ReferenceEquals(item, incoming) ? status : Status.UnobservableHandle;
        }

        private static void BeforeMove(object __instance, out int __state)
        {
            __state = -1;
            if (active == null) return;
            try { __state = (int)stateField.GetValue(__instance); }
            catch { active.status = Status.Faulted; }
        }

        private static void AfterMove(object __instance, int __state, bool __result)
        {
            if (active == null) return;
            try { active.Record(ownerField.GetValue(__instance), __instance, __state, __result); }
            catch { active.status = Status.Faulted; }
        }

        internal void Record(object script, object instance, int state, bool yielded)
        {
            if (status == Status.Faulted || !ReferenceEquals(owner, script) || instance == null) return;
            if (dispatching)
            {
                if (iterator != null || state != 0 || !yielded) { status = Status.Faulted; return; }
                iterator = instance;
                status = Status.Pending;
            }
            else if (ReferenceEquals(instance, iterator) && status == Status.Pending)
            {
                // A disposed enumerator also returns false, but does not resume at state 1.
                status = state == 1 && !yielded ? Status.Completed : Status.Faulted;
            }
        }

        internal void SealDispatch() { dispatching = false; }
    }
}
