using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameDataEditor;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        internal static WorldTriggerResult VerifyNativeChoice(WorldSnapshotDto before, string detail,
            string evidence, Func<bool> closed, Func<bool> effect, bool reversible = false)
        {
            var result = VerifyTransition(before, detail, evidence, "NATIVE_CHOICE_UNVERIFIED",
                reversible ? "REVERSIBLE" : "IRREVERSIBLE",
                reversible ? "REOBSERVE_AND_DECIDE" : "DO_NOT_RETRY_SAME_INTENT",
                latest => latest.sessionId == before.sessionId && closed() && effect());
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private static WorldTriggerResult CancelNativeSkillSelector(WorldSnapshotDto before, SelectSkillList selector)
        {
            if (selector == null || selector.Destoryed)
                return WorldTriggerResult.Reject(409, "SELECT_SKILL_NOT_ACTIVE", "No active skill selector.", before);
            if (selector.DisableBack || selector.BackUI == null || !selector.BackUI.isActiveAndEnabled ||
                !selector.BackUI.IsInteractable())
                return WorldTriggerResult.Reject(409, "CANCEL_UNAVAILABLE", "Skill selection has no enabled Back button.", before);

            var run = PlayData.TSavedata;
            var book = WorldBookLearning.RefundableBook(selector);
            selector.BackUI.onClick.Invoke();
            if (book != null)
                return VerifyTransition(before, "Return skill book", "BOOK_RETURNED", "BOOK_REFUND_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => latest.sessionId == before.sessionId &&
                        ReferenceEquals(PlayData.TSavedata, run) && !WindowActive(selector) && WorldBookLearning.Returned(book),
                    new List<string> { "original_book_returned" });
            return VerifyNativeChoice(before, "SelectSkillList.BackUI", "UI_CANCELLED", () => !WindowActive(selector),
                () => ReferenceEquals(PlayData.TSavedata, run), reversible: true);
        }

        internal static bool ExactChoiceDelta(IEnumerable<string> before, IEnumerable<string> after,
            string removed, string added)
        {
            if (before == null || after == null) return false;
            var expected = before.ToList();
            if (removed != null && !expected.Remove(removed)) return false;
            if (added != null) expected.Add(added);
            return expected.SequenceEqual(after, StringComparer.Ordinal);
        }

        private static Delegate[] SkillChoiceHandlers(Skill skill)
        {
            var button = skill != null ? skill.MyButton : null;
            return button != null && button.ClickDelegate != null
                ? button.ClickDelegate.GetInvocationList() : new Delegate[0];
        }

        private static string ChoiceHandler(Delegate handler)
        {
            return handler.Method.DeclaringType.FullName + "." + handler.Method.Name;
        }

        private static T ReadChoiceField<T>(object instance, string name)
        {
            var field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return field == null ? default(T) : (T)field.GetValue(instance);
        }

        internal static Func<bool> LucyChoice(TempSaveData run, string removed, string added)
        {
            var skills = run.LucySkills;
            if (skills == null || (removed != null && !skills.Contains(removed))) return null;
            var baseline = skills.ToArray();
            return () => ReferenceEquals(run.LucySkills, skills) && ExactChoiceDelta(baseline, skills, removed, added);
        }

        private static bool InParty(TempSaveData run, Character owner)
        {
            return owner != null && run.Party != null && run.Party.Exists(ch => ReferenceEquals(ch, owner));
        }

        private static string SavedSkillKey(CharInfoSkillData data)
        {
            return ReferenceEquals(data, null) || data.SkillInfo == null ? null : data.SkillInfo.KeyID;
        }

        // Character.SkillAdd may remove a sacrifice placeholder and then default skills when auto-forget is enabled.
        internal static void TrimLearnedSkills(List<string> expected, int minimum, string role,
            Func<string, bool> isDefault)
        {
            if (expected.Count <= minimum) return;
            expected.Remove(GDEItemKeys.Skill_S_SacrificeSkill);
            string preferred = role == GDEItemKeys.CharRole_Role_DPS ? GDEItemKeys.Skill_S_DefultSkill_1 :
                role == GDEItemKeys.CharRole_Role_Support ? GDEItemKeys.Skill_S_DefultSkill_0 :
                role == GDEItemKeys.CharRole_Role_Tank ? GDEItemKeys.Skill_S_DefultSkill_2 : null;
            while (expected.Count > minimum && preferred != null)
            {
                var defaults = expected.Where(isDefault).ToList();
                if (defaults.Count == 0) break;
                string remove = defaults.Contains(preferred) ? preferred : defaults[0];
                if (role == GDEItemKeys.CharRole_Role_Tank && defaults.Count > 1)
                {
                    defaults.Remove(preferred);
                    remove = defaults[0];
                }
                expected.Remove(remove);
            }
        }

        private static bool IsDefaultLearnedSkill(string key)
        {
            return new GDESkillData(key).Category.Key == GDEItemKeys.SkillCategory_DefultSkill;
        }

        private static void ExpectLearnedSkill(List<string> expected, GDESkillData added, Character owner, TempSaveData run)
        {
            expected.Add(added.KeyID);
            if (!SaveManager.NowData.GameOptions.DefultSkillDelete && expected.Count > run.SkillMinNum)
                TrimLearnedSkills(expected, run.SkillMinNum, owner.GetData.Role.Key, IsDefaultLearnedSkill);
        }

        private static Func<bool> PartySkillAdded(TempSaveData run, Character owner, Skill skill, bool copyUpgrade)
        {
            if (!InParty(run, owner) || owner.SkillDatas == null) return null;
            var baseline = owner.SkillDatas.ToArray();
            var expected = baseline.Select(SavedSkillKey).ToList();
            if (expected.Any(string.IsNullOrEmpty)) return null;
            ExpectLearnedSkill(expected, skill.MySkill, owner, run);
            string key = skill.MySkill.KeyID;
            var extension = copyUpgrade ? skill.AllExtendeds.LastOrDefault(x => x.Data != null && x.Data.Drop) : null;
            return () => InParty(run, owner) && owner.SkillDatas != null &&
                expected.SequenceEqual(owner.SkillDatas.Select(SavedSkillKey)) &&
                owner.SkillDatas.Any(data => SavedSkillKey(data) == key &&
                    !baseline.Any(old => ReferenceEquals(old, data)) && ReferenceEquals(data.SKillExtended, extension));
        }

        internal static Func<bool> PartySkillEdit(TempSaveData run, Character owner,
            CharInfoSkillData selected, bool fixedSkill)
        {
            if (!InParty(run, owner) || owner.SkillDatas == null || ReferenceEquals(selected, null)) return null;
            var expected = owner.SkillDatas.ToList();
            // CreateSkill copies the saved card. Both native CharacterWindow callbacks match its saved seed.
            int index = expected.FindIndex(data => data == selected);
            if (index < 0) return null;
            expected.RemoveAt(index);
            var expectedKeys = expected.Select(SavedSkillKey).ToArray();
            var previousFixed = owner.BasicSkill;
            string previousKey = SavedSkillKey(previousFixed);
            string key = SavedSkillKey(selected);
            var extension = selected.SKillExtended;
            int selectedSeed = selected.Seed;
            int previousSeed = ReferenceEquals(previousFixed, null) ? 0 : previousFixed.Seed;
            return () =>
            {
                if (!InParty(run, owner) || owner.SkillDatas == null) return false;
                if (!fixedSkill)
                    return ReferenceEquals(owner.BasicSkill, previousFixed) &&
                        expectedKeys.SequenceEqual(owner.SkillDatas.Select(SavedSkillKey)) &&
                        SameSkillInstances(expected, owner.SkillDatas);
                int count = expected.Count;
                return owner.SkillDatas.Count == count + (previousKey == null ? 0 : 1) &&
                    SameSkillInstances(expected, owner.SkillDatas.Take(count)) &&
                    expectedKeys.SequenceEqual(owner.SkillDatas.Take(count).Select(SavedSkillKey)) &&
                    (previousKey == null || SavedSkillKey(owner.SkillDatas[count]) == previousKey &&
                        owner.SkillDatas[count].Seed == previousSeed) &&
                    !ReferenceEquals(owner.BasicSkill, previousFixed) && SavedSkillKey(owner.BasicSkill) == key &&
                    !ReferenceEquals(owner.BasicSkill, null) && owner.BasicSkill.Seed == selectedSeed &&
                    SameExtension(owner.BasicSkill.SKillExtended, extension);
            };
        }

        private static bool SameSkillInstances(IEnumerable<CharInfoSkillData> a, IEnumerable<CharInfoSkillData> b)
        {
            return a.Count() == b.Count() && a.Zip(b, ReferenceEquals).All(same => same);
        }

        private static bool SameExtension(Skill_Extended a, Skill_Extended b)
        {
            return a == null || b == null ? a == b : a.GetType() == b.GetType() &&
                (a.Data == null || b.Data == null ? a.Data == b.Data : a.Data.Key == b.Data.Key);
        }

        private static Func<bool> EventFinished(RandomEventBaseScript script)
        {
            var ui = script.MyUI;
            var landmark = ui != null ? ui.MainEventObject : null;
            return () => ui != null && ReferenceEquals(ui.MainEventObject, landmark) && landmark != null && landmark.BUseless;
        }

        private static Func<bool> FollowupSkillChoice(SelectSkillList original, Delegate handler, Skill skill)
        {
            var target = handler.Target;
            string expected = ChoiceHandler(handler).Replace(".SkillGet", ".RemoveSkill");
            return () =>
            {
                var next = WorldStateReader.FindActiveSelectSkillList();
                var options = WorldStateReader.ReadWorldSkillOptions(next);
                if (next == null || ReferenceEquals(next, original) || options == null ||
                    !options.Any(s => ActionEnumerator.IsLiveModalSkillOptionSelectable(s, next) &&
                        SkillChoiceHandlers(s).Any(h =>
                        ReferenceEquals(h.Target, target) && ChoiceHandler(h) == expected))) return false;
                return target is RE_ReaperStatue
                    ? ReferenceEquals(ReadChoiceField<Skill>(target, "Selectedskill"), skill)
                    : ReadChoiceField<string>(target, "Selectedskill") == skill.MySkill.KeyID;
            };
        }

        private static Func<bool> ReaperReplacement(TempSaveData run, Skill offered, Character owner, Skill chosen)
        {
            var learner = offered != null && offered.Master != null ? offered.Master.Info : null;
            if (!InParty(run, owner) || !InParty(run, learner) || owner.SkillDatas == null || learner.SkillDatas == null)
                return null;
            var ownerExpected = owner.SkillDatas.Select(SavedSkillKey).ToList();
            var learnerExpected = ReferenceEquals(learner, owner) ? ownerExpected : learner.SkillDatas.Select(SavedSkillKey).ToList();
            if (ownerExpected.Any(string.IsNullOrEmpty) || learnerExpected.Any(string.IsNullOrEmpty)) return null;
            var previousFixed = owner.BasicSkill;
            string fixedKey = SavedSkillKey(previousFixed);
            string sacrificed = GDEItemKeys.Skill_S_SacrificeSkill;
            bool replaceFixed = fixedKey == chosen.MySkill.KeyID;
            if (!replaceFixed)
            {
                if (!ownerExpected.Remove(chosen.MySkill.KeyID)) return null;
                ExpectLearnedSkill(ownerExpected, new GDESkillData(sacrificed), owner, run);
            }
            ExpectLearnedSkill(learnerExpected, offered.MySkill, learner, run);
            return () => InParty(run, owner) && InParty(run, learner) &&
                owner.SkillDatas != null && learner.SkillDatas != null &&
                ownerExpected.SequenceEqual(owner.SkillDatas.Select(SavedSkillKey)) &&
                learnerExpected.SequenceEqual(learner.SkillDatas.Select(SavedSkillKey)) &&
                (replaceFixed ? !ReferenceEquals(previousFixed, owner.BasicSkill) && SavedSkillKey(owner.BasicSkill) == sacrificed
                    : ReferenceEquals(previousFixed, owner.BasicSkill));
        }

        private static Func<bool> NewReward(Func<List<ItemBase>, bool> matches)
        {
            var previous = WorldStateReader.FindActive<RewardInven>();
            return () =>
            {
                var reward = WorldStateReader.FindActive<RewardInven>();
                return reward != null && !ReferenceEquals(reward, previous) && reward.MyInven != null &&
                    reward.MyInven.InventoryItems != null &&
                    matches(reward.MyInven.InventoryItems.Where(item => item != null).ToList());
            };
        }

        private static bool SingleReward(List<ItemBase> items, string key, int count)
        {
            return items.Count == 1 && items[0].itemkey == key && items[0].StackCount == count;
        }

        private static Func<bool> SmallChestReward(string skillKey, TempSaveData run)
        {
            switch (skillKey)
            {
                case "S_SmallChest_Effect_2":
                    var previous = WorldStateReader.FindActive<SelectItemUI>();
                    return () =>
                    {
                        var next = WorldStateReader.FindActive<SelectItemUI>();
                        if (next == null || ReferenceEquals(next, previous)) return false;
                        var buttons = CampAnvilActions.ResultButtons(next);
                        return buttons.Count == 2 && buttons.All(button => button.itemClickDel == null &&
                            CampAnvilActions.ResultItem(button) is Item_Equip &&
                            CampAnvilActions.ResultItem(button).ItemClassNum == 3);
                    };
                case "S_SmallChest_Effect_3":
                    return NewReward(items => items.Count == 1 && items[0] is Item_Equip && items[0].ItemClassNum == 4);
                case "S_SmallChest_Effect_4":
                    return NewReward(items => SingleReward(items, GDEItemKeys.Item_Consume_SkillBookInfinity, 1));
                case "S_SmallChest_Effect_5":
                    string scroll = GDEItemKeys.Item_Scroll_Scroll_Enchant;
                    var reward = NewReward(items => SingleReward(items, scroll, 4));
                    return () => reward() && run.IdentifyItems != null && run.IdentifyItems.Contains(scroll);
                default:
                    return null;
            }
        }

        private static WorldTriggerResult CaptureNativeSkillChoice(WorldSnapshotDto before, SelectSkillList selector,
            ModalOptionDto option)
        {
            var run = PlayData.TSavedata;
            var skill = option.worldSkill;
            if (run == null || skill == null || skill.MySkill == null) return null;
            var handlers = SkillChoiceHandlers(skill);
            bool closes = handlers.Any(h => ReferenceEquals(h.Target, selector) &&
                ChoiceHandler(h) == "SelectSkillList.DeleteDel");
            if (!closes) return null;
            var callbacks = handlers.Where(h => !ReferenceEquals(h.Target, selector) ||
                (ChoiceHandler(h) != "SelectSkillList.DeleteDel" && ChoiceHandler(h) != "SelectSkillList.AddCollectionDel")).ToArray();
            if (callbacks.Length > 1) return null;

            var callback = callbacks.SingleOrDefault();
            string native = callback == null ? "SelectSkillList.DeleteDel" : ChoiceHandler(callback);
            string evidence;
            Func<bool> effect = CaptureSkillEffect(selector, option, run, callback, native, out evidence);
            if (effect == null) return null;
            bool preview = evidence == "SKILL_PREVIEW_CLOSED";
            if (preview && handlers.Any(h => ReferenceEquals(h.Target, selector) &&
                ChoiceHandler(h) == "SelectSkillList.AddCollectionDel"))
            {
                var save = SaveManager.NowData;
                var collection = save.unlockList.SkillPreView;
                var baseline = collection.ToArray();
                string key = skill.MySkill.KeyID;
                string added = baseline.Contains(key) ? null : key;
                effect = () => ReferenceEquals(SaveManager.NowData, save) &&
                    ExactChoiceDelta(baseline, save.unlockList.SkillPreView, null, added);
            }
            return VerifyNativeChoice(before, native + " " + option.key, evidence, () => !WindowActive(selector),
                () => ReferenceEquals(PlayData.TSavedata, run) && effect(), preview);
        }

        private static Func<bool> CaptureSkillEffect(SelectSkillList selector, ModalOptionDto option, TempSaveData run,
            Delegate handler, string native, out string evidence)
        {
            var skill = option.worldSkill;
            string key = skill.MySkill.KeyID;
            var owner = option.worldLearner;
            var target = handler == null ? null : handler.Target;
            evidence = "LUCY_SKILL_LEARNED";
            switch (native)
            {
                case "SelectSkillList.DeleteDel":
                case "ArchAngelEvent.Del":
                    evidence = "SKILL_PREVIEW_CLOSED";
                    return () => true;
                case "CharStatV3.SkillAdd":
                case "CharStatV4.LucySkillAdd":
                case "Oblivi.LucySkillAdd":
                case "PItem.DeliciousCarrot.SkillAdd":
                case "RE_StarPillar.LucySkillGet":
                case "RE_BloodFestival.LucySkillGet":
                case "RE_FountainOblivion.LucySkillAdd":
                case "SR_Ones.SkillAdd":
                case "SR_Solo.SkillAdd":
                case "SR_QuickStart.DrawSkillAdd":
                case "Story_AzarSolo.SkillAdd":
                case "StageSystem.Debug_SkillAdd":
                    return LucyChoice(run, null, key);
                case "Event_BookEvent.SkillAdd":
                    var bookEvent = (Event_BookEvent)target;
                    var learnFromEvent = LucyChoice(run, null, key);
                    return learnFromEvent == null ? null : (Func<bool>)(() => learnFromEvent() && !WindowActive(bookEvent));
                case "RE_GarbageDump.LucySkillGet":
                case "RE_abandonedwarehouse.LucySkillGet":
                case "RE_Gardencemetery.LucySkillAdd":
                    var eventFinished = EventFinished((RandomEventBaseScript)target);
                    var learned = LucyChoice(run, null, key);
                    if (learned == null) return null;
                    Func<bool> eventReward;
                    if (native == "RE_Gardencemetery.LucySkillAdd")
                    {
                        evidence = "GRAVEYARD_CURSE_AND_REWARD";
                        eventReward = NewReward(items => SingleReward(items, GDEItemKeys.Item_Misc_Gold, 1200));
                    }
                    else if (native == "RE_GarbageDump.LucySkillGet")
                        eventReward = NewReward(items => items.Count == 1 && items[0] is Item_Equip && items[0].ItemClassNum == 3);
                    else
                        eventReward = NewReward(items => items.All(item => item.itemkey == GDEItemKeys.Item_Misc_Scrap_1) &&
                            items.Sum(item => item.StackCount) == 2);
                    return () => learned() && eventFinished() && eventReward();
                case "RE_EnforceCrystal.LucySkillGet":
                    var eventUi = ((RE_EnforceCrystal)target).MyUI;
                    var curse = LucyChoice(run, null, key);
                    return curse == null || eventUi == null ? null : (Func<bool>)(() => curse() && !WindowActive(eventUi));
                case "RE_BlackMarket.LucySkillAdd":
                case "RE_BlackMarket.CharSkillAdd":
                    bool lucy = native == "RE_BlackMarket.LucySkillAdd";
                    int soul = PlayData.Soul;
                    if (BlackMarketBlockedReason(lucy ? 1 : 0, soul) != null) return null;
                    evidence = lucy ? evidence : "PARTY_SKILL_LEARNED";
                    var bought = lucy ? LucyChoice(run, null, key) : PartySkillAdded(run, owner, skill, true);
                    var marketFinished = EventFinished((RE_BlackMarket)target);
                    return bought == null ? null :
                        (Func<bool>)(() => bought() && PlayData.Soul == soul - BlackMarketSkillCost && marketFinished());
                case "RE_EatingKnowledge.SkillAdd":
                    evidence = "PARTY_SKILL_LEARNED";
                    var eating = (RE_EatingKnowledge)target;
                    var eaten = PartySkillAdded(run, owner, skill, true);
                    var input = eating.MyInven;
                    var scroll = input == null ? null : input.InventoryItems.FirstOrDefault() as Item_Scroll;
                    if (eaten == null || scroll == null) return null;
                    int stack = scroll.StackCount;
                    var eatingFinished = EventFinished(eating);
                    return () => eaten() && eatingFinished() && ReferenceEquals(eating.MyInven, input) &&
                        (stack > 1 ? ReferenceEquals(input.InventoryItems.FirstOrDefault(), scroll) && scroll.StackCount == stack - 1
                            : !input.InventoryItems.Any(item => ReferenceEquals(item, scroll)));
                case "CharacterWindow.SkillAdd":
                case "PItem.OldRule.SkillAdd":
                case "SR_QuickStart.SkillAdd":
                case "StageSystem+<>c.<CheatChack>b__87_0":
                    evidence = "PARTY_SKILL_LEARNED";
                    return PartySkillAdded(run, owner, skill, native != "PItem.OldRule.SkillAdd");
                case "RE_ParosLibrary.SkillGet":
                    evidence = "PARTY_SKILL_LEARNED";
                    var received = PartySkillAdded(run, owner, skill, true);
                    var libraryFinished = EventFinished((RE_ParosLibrary)target);
                    return received == null ? null : (Func<bool>)(() => received() && libraryFinished());
                case "RE_Cathedraloflight.SkillGet":
                case "RE_ReaperStatue.SkillGet":
                    evidence = "SKILL_REPLACEMENT_CHOICE_OPENED";
                    return FollowupSkillChoice(selector, handler, skill);
                case "RE_Cathedraloflight.RemoveSkill":
                    evidence = "LUCY_SKILL_REPLACED";
                    string offered = ReadChoiceField<string>(target, "Selectedskill");
                    var exchanged = string.IsNullOrEmpty(offered) || offered == key ? null : LucyChoice(run, key, offered);
                    var cathedralFinished = EventFinished((RE_Cathedraloflight)target);
                    return exchanged == null ? null : (Func<bool>)(() => exchanged() && cathedralFinished());
                case "RE_ReaperStatue.RemoveSkill":
                    evidence = "PARTY_SKILL_REPLACED";
                    var replaced = ReaperReplacement(run, ReadChoiceField<Skill>(target, "Selectedskill"), owner, skill);
                    var reaperFinished = EventFinished((RE_ReaperStatue)target);
                    return replaced == null ? null : (Func<bool>)(() => replaced() && reaperFinished());
                case "CharacterWindow.ForgetSkillSet":
                case "CharacterWindow.BasicSkillSet":
                    bool setFixed = native == "CharacterWindow.BasicSkillSet";
                    evidence = setFixed ? "FIXED_SKILL_SET" : "PARTY_SKILL_FORGOTTEN";
                    var panel = (CharacterWindow)target;
                    return panel.AllyCharacter == null || !ReferenceEquals(panel.AllyCharacter.Info, owner)
                        ? null : PartySkillEdit(run, owner, skill.CharinfoSkilldata, setFixed);
                case "UseItem.SkillLock.LockSkill":
                    evidence = "PARTY_SKILL_LOCKED";
                    var rule = run.SpRule as SR_AllRandom;
                    var locked = skill.CharinfoSkilldata;
                    if (rule == null || ReferenceEquals(locked, null) || rule.SaveSkill == null) return null;
                    var expectedLocks = rule.SaveSkill.Concat(new[] { locked }).ToArray();
                    return () => ReferenceEquals(run.SpRule, rule) && rule.SaveSkill != null &&
                        SameSkillInstances(expectedLocks, rule.SaveSkill) &&
                        rule.Data_SaveSkill != null && rule.Data_SaveSkill.Count == 0;
                case "RE_EnforceCrystal.SkillSelect":
                    evidence = "SKILL_ENFORCEMENT_CHOICE_OPENED";
                    var crystal = (RE_EnforceCrystal)target;
                    if (!InParty(run, owner) || crystal.State != 0) return null;
                    var previous = WorldStateReader.FindActive<UI_Enforce>();
                    var crystalFinished = EventFinished(crystal);
                    return () =>
                    {
                        var next = WorldStateReader.FindActive<UI_Enforce>();
                        return next != null && !ReferenceEquals(previous, next) && crystalFinished() &&
                            (crystal.State == 1 && ReferenceEquals(crystal.battleC, skill.Master) || crystal.State == 2) &&
                            next.GetComponentsInChildren<EnforceButton>(false).Any(button =>
                                ReferenceEquals(button.MainUI, next) && ReferenceEquals(button.IsSkillFirst, skill));
                    };
                case "HopeStatue.SkillAdd":
                    evidence = "HOPE_STATUE_SKILL_CHOICE_APPLIED";
                    var statue = (HopeStatue)target;
                    var save = statue.MainCampObject != null ? statue.MainCampObject.Save : null;
                    int gold = PlayData.Gold;
                    return save == null || save.Hope_SkillChanged || gold < 400 ? null :
                        (Func<bool>)(() => statue.MainCampObject != null &&
                            ReferenceEquals(statue.MainCampObject.Save, save) && save.Hope_SkillChanged && PlayData.Gold == gold - 400);
                case "UseItem.SmallChest.ItemAdd":
                    evidence = "SMALL_CHEST_REWARD_READY";
                    return SmallChestReward(key, run);
                default:
                    return null;
            }
        }

        private static WorldTriggerResult SelectItemWithNativeCallback(WorldSnapshotDto before, SelectItemUI selector,
            RandomItemBtn button, int index, string expectedStateHash)
        {
            var chosen = CampAnvilActions.ResultItem(button);
            var handlers = button.itemClickDel == null ? null : button.itemClickDel.GetInvocationList();
            int identity;
            var run = PlayData.TSavedata;
            if (run == null || string.IsNullOrEmpty(expectedStateHash) || before.sceneMode != "select_item" ||
                before.selectItem == null || chosen == null || !button.isActiveAndEnabled ||
                !ReferenceEquals(button.Main, selector) || !before.selectItem.itemInstances.TryGetValue(index, out identity) ||
                CampAnvilActions.Identity(chosen) != identity || handlers == null || handlers.Length != 1)
                return WorldTriggerResult.Reject(409, "ITEM_CHOICE_CHANGED",
                    "Refresh and select an item from the current chooser using its stateHash.", before);

            string native = ChoiceHandler(handlers[0]);
            Func<bool> effect = null;
            string evidence = "CRAFTING_ITEM_CHOICE_APPLIED";
            switch (native)
            {
                case "UseItem.DLC_Ticket.AddToSave":
                case "UseItem.DLC_Ticket_Casino.AddToSave":
                    evidence = "DLC_TICKET_ITEM_CHOSEN";
                    effect = TicketItemChoice(chosen, run);
                    break;
                case "UI_CreateItem.ShowItemToOutputInven":
                case "UI_CreateItem.ReturnToUI":
                    effect = CraftingItemChoice((UI_CreateItem)handlers[0].Target, chosen,
                        native == "UI_CreateItem.ShowItemToOutputInven");
                    break;
            }
            if (effect == null)
                return WorldTriggerResult.Reject(409, "ITEM_CHOICE_EVIDENCE_UNAVAILABLE",
                    "Cannot bind this option to an audited native effect.", before);

            try { button.OnPointerClick(); }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "NATIVE_CHOICE_UNVERIFIED",
                    "The native item callback may have changed state: " + ex.GetType().Name, before);
            }
            return VerifyNativeChoice(before, native, evidence, () => !WindowActive(selector),
                () => ReferenceEquals(PlayData.TSavedata, run) && effect());
        }

        private static Func<bool> TicketItemChoice(ItemBase chosen, TempSaveData run)
        {
            var save = SaveManager.NowData;
            if (save == null || save.DLCTicketItems == null) return null;
            var book = chosen as Item_Skill;
            if (book != null && book.SkillData == null) return null;
            string key = book != null ? book.SkillData.KeyID : chosen.itemkey;
            if (string.IsNullOrEmpty(key)) return null;
            var history = save.DLCTicketItems.ToArray();
            List<string> pool = null;
            if (book != null && book.SkillData.User == "Lucy") pool = run.LucySkillList_Legendary;
            else if (chosen is Item_Passive) pool = run.PassiveList;
            else if (chosen is Item_Equip && chosen.ItemClassNum == 3) pool = run.EquipList_Unique;
            else if (chosen is Item_Equip && chosen.ItemClassNum == 4) pool = run.EquipList_Legendary;
            var baseline = pool != null ? pool.ToArray() : null;
            var reward = NewReward(items => items.Count == 1 && ReferenceEquals(items[0], chosen));
            return () => ReferenceEquals(SaveManager.NowData, save) &&
                ExactChoiceDelta(history, save.DLCTicketItems, null, key) &&
                (pool == null || ExactChoiceDelta(baseline, pool, null, key)) && reward();
        }

        private static Func<bool> CraftingItemChoice(UI_CreateItem panel, ItemBase chosen, bool toOutput)
        {
            if (panel == null || panel.OutputInven == null) return null;
            var output = panel.OutputInven;
            var canvas = panel.GetComponent<CanvasGroup>();
            if (canvas == null || canvas.interactable || ReadChoiceField<bool>(panel, "IsMain")) return null;
            var previous = output.InventoryItems == null ? null : output.InventoryItems.ToArray();
            return () => WindowActive(panel) && canvas.interactable && canvas.blocksRaycasts && canvas.alpha == 1 &&
                ReadChoiceField<bool>(panel, "IsMain") && ReferenceEquals(panel.OutputInven, output) &&
                (toOutput
                    ? output.InventoryItems != null && output.InventoryItems.Count == 1 &&
                        ReferenceEquals(output.InventoryItems[0], chosen)
                    : previous == null ? output.InventoryItems == null : CampAnvilActions.MatchSlots(output.InventoryItems, previous));
        }
    }
}
