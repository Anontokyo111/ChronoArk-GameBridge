using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ChronoArkGameBridge
{
    // Observe native branches that can settle a swap without a replacement in hand.
    // Each deferred observation follows the exact iterator created by the preceding native call.
    internal sealed class BattleSwapObservation
    {
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static readonly ConditionalWeakTable<IEnumerator, BattleSwapObservation> owners =
            new ConditionalWeakTable<IEnumerator, BattleSwapObservation>();
        private static Type drawIterator;
        private static Type drawActionIterator, addIterator, crimsonIterator;
        private static Type selectorIterator;
        private static FieldInfo drawTeam;
        private static Harmony patches;
        private static bool installed;
        [ThreadStatic] private static BattleSwapObservation clicking;
        [ThreadStatic] private static BattleSwapObservation selecting;

        private readonly BattleSystem battle;
        private readonly BattleTeam team;
        private readonly SkillButton button;
        private bool cantDraw;
        private SelectSkillList choiceWindow;
        private bool crimson;
        internal bool IsCrimsonWindowOpen { get { return crimson && IsChoiceWindowOpen; } }
        internal bool IsOracleWindowOpen { get { return !crimson && IsChoiceWindowOpen; } }

        internal static string InstallationError { get; private set; }

        private BattleSwapObservation(BattleSystem battle, SkillButton button)
        {
            this.battle = battle;
            team = battle.AllyTeam;
            this.button = button;
        }

        private bool MatchesBattle()
        {
            return installed && battle != null && ReferenceEquals(BattleSystem.instance, battle) &&
                ReferenceEquals(battle.AllyTeam, team);
        }

        internal static BattleSwapObservation Click(BattleSystem battle, SkillButton button)
        {
            var previous = clicking;
            var observation = installed ? new BattleSwapObservation(battle, button) : null;
            clicking = observation;
            try { button.ClickWaste(); }
            finally { clicking = previous; }
            return observation;
        }

        internal bool CantDraw
        {
            get { return cantDraw && MatchesBattle(); }
        }

        private bool IsChoiceWindowOpen
        {
            get
            {
                return choiceWindow != null && MatchesBattle() &&
                    ReferenceEquals(WorldStateReader.FindActiveSelectSkillList(), choiceWindow) &&
                    ReferenceEquals(UIManager.NowActiveUI, choiceWindow);
            }
        }

        internal static bool Install()
        {
            if (installed) return true;
            InstallationError = null;
            try
            {
                drawIterator = typeof(BattleTeam).GetNestedType("<_Draw>d__68", Members);
                drawActionIterator = typeof(BattleTeam).GetNestedType("<_DrawAction>d__75", Members);
                addIterator = typeof(BattleTeam).GetNestedType("<_Add>d__81", Members);
                crimsonIterator = typeof(CrimsonBattle).GetNestedType("<Draw>d__0", Members);
                drawTeam = drawIterator.GetField("<>4__this", Members);
                if (drawTeam == null) throw new MissingFieldException("BattleTeam._Draw iterator team");
                var oracle = typeof(P_Priest).GetNestedType("<_Oracle>d__6", Members);
                selectorIterator = typeof(BattleSystem).GetNestedType("<I_OtherSkillSelect>d__215", Members);
                patches = new Harmony("LocalResearch.GameBridge.Exchange");
                var transpiler = Hook("ObserveBranch");
                patches.Patch(typeof(SkillButton).GetMethod("_Waste", Members), transpiler: transpiler);
                patches.Patch(drawIterator.GetMethod("MoveNext", Members), transpiler: transpiler);
                foreach (var iterator in new[] { drawActionIterator, addIterator, crimsonIterator })
                    patches.Patch(iterator.GetMethod("MoveNext", Members), transpiler: transpiler);
                patches.Patch(oracle.GetMethod("MoveNext", Members), transpiler: transpiler);
                patches.Patch(selectorIterator.GetMethod("MoveNext", Members), prefix: Hook("BeforeSelection"),
                    transpiler: transpiler, finalizer: Hook("AfterSelection"));
                patches.Patch(typeof(SelectSkillList).GetMethod("NewSelectSkillList", Members), postfix: Hook("ObserveWindow"));
                installed = true;
            }
            catch (Exception ex)
            {
                InstallationError = ex.GetBaseException().Message;
                Uninstall();
            }
            return installed;
        }

        internal static void Uninstall()
        {
            installed = false;
            if (patches == null) return;
            try { patches.UnpatchAll(patches.Id); }
            catch (Exception ex) { InstallationError = (InstallationError ?? "") + " Cleanup: " + ex.GetBaseException().Message; }
            finally { patches = null; }
        }

        private static HarmonyMethod Hook(string name)
        {
            return new HarmonyMethod(typeof(BattleSwapObservation).GetMethod(name, Members));
        }

        private static IEnumerable<CodeInstruction> ObserveBranch(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var hooks = new Dictionary<MethodInfo, MethodInfo>();
            Action<MethodInfo, string> add = (native, observer) =>
                hooks.Add(native, typeof(BattleSwapObservation).GetMethod(observer, Members));

            Type declaring = __originalMethod.DeclaringType;
            if (declaring == typeof(SkillButton))
            {
                add(typeof(P_Priest).GetMethod("_Oracle", Members), "BindOracle");
                add(typeof(BattleTeam).GetMethod("Draw", Members, null, new[] { typeof(BattleTeam.DrawInput) }, null), "BindDraw");
            }
            else if (declaring == drawIterator)
            {
                add(typeof(BattleTeam).GetProperty("CantDraw", Members).GetGetMethod(true), "ObserveCantDraw");
                add(typeof(BattleTeam).GetMethod("_DrawAction", Members), "BindSelection");
            }
            else if (declaring == drawActionIterator)
                add(typeof(BattleTeam).GetMethod("_Add", Members), "BindSelection");
            else if (declaring == addIterator)
                add(typeof(IP_Draw).GetMethod("Draw", Members), "BindCrimsonDraw");
            else if (declaring == selectorIterator)
                add(typeof(BattleSystem).GetMethod("OhterSkillSelect", Members), "BindSelectionCall");
            else
                add(typeof(BattleSystem).GetMethod("I_OtherSkillSelect", Members), "BindSelection");

            foreach (var instruction in instructions)
            {
                var op = instruction.opcode;
                var method = instruction.operand as MethodInfo;
                MethodInfo observer;
                if ((op != OpCodes.Call && op != OpCodes.Callvirt) || method == null ||
                    !hooks.TryGetValue(method, out observer))
                {
                    yield return instruction;
                    continue;
                }

                hooks.Remove(method);
                if (declaring == selectorIterator)
                {
                    var loadSelector = new CodeInstruction(OpCodes.Ldarg_0);
                    loadSelector.labels.AddRange(instruction.labels);
                    instruction.labels.Clear();
                    yield return loadSelector;
                    yield return new CodeInstruction(OpCodes.Call, observer);
                    yield return instruction;
                    continue;
                }

                yield return instruction;
                if (method.ReturnType != typeof(void))
                    yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, observer);
            }
            if (hooks.Count != 0) throw new InvalidOperationException("Native exchange call sites changed.");
        }

        private static BattleSwapObservation FindClick(SkillButton button)
        {
            var owner = clicking;
            return owner != null && ReferenceEquals(owner.button, button) && owner.MatchesBattle() ? owner : null;
        }

        private static void BindOracle(IEnumerator oracle, SkillButton button)
        {
            var owner = FindClick(button);
            if (owner != null && oracle != null) owners.Add(oracle, owner);
        }

        private static void BindDraw(SkillButton button)
        {
            var owner = FindClick(button);
            if (owner == null) return;
            // Draw(DrawInput) immediately appends its iterator to EffectDelays.
            var iterator = owner.battle.EffectDelays.LastOrDefault();
            if (iterator != null && iterator.GetType() == drawIterator && ReferenceEquals(drawTeam.GetValue(iterator), owner.team))
                owners.Add(iterator, owner);
        }

        private static void ObserveCantDraw(bool blocked, IEnumerator iterator)
        {
            BattleSwapObservation owner;
            if (blocked && owners.TryGetValue(iterator, out owner) && owner.MatchesBattle())
                owner.cantDraw = true;
        }

        private static void BindCrimsonDraw(IEnumerator draw, IEnumerator parent)
        {
            // IP_Draw runs for every draw listener. Only follow the village modifier.
            if (draw != null && draw.GetType() == crimsonIterator) BindSelection(draw, parent);
        }

        private static void BindSelection(IEnumerator selector, IEnumerator parent)
        {
            BattleSwapObservation owner;
            if (selector != null && owners.TryGetValue(parent, out owner) && owner.MatchesBattle())
            {
                if (parent.GetType() == crimsonIterator) owner.crimson = true;
                owners.Add(selector, owner);
            }
        }

        private static void BeforeSelection(out BattleSwapObservation __state)
        {
            __state = selecting;
            selecting = null;
        }

        private static void BindSelectionCall(IEnumerator selector)
        {
            owners.TryGetValue(selector, out selecting);
        }

        private static void AfterSelection(BattleSwapObservation __state)
        {
            selecting = __state;
        }

        private static void ObserveWindow(SelectSkillList __result)
        {
            if (__result != null && selecting != null && selecting.MatchesBattle())
                selecting.choiceWindow = __result;
        }
    }
}
