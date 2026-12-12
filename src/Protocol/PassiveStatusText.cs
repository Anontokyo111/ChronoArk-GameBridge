using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;

namespace ChronoArkGameBridge
{
    // SkillToolTip.Input passes Skill.Master to ViewBuffs as the applier.
    // Recognize only a direct return of BuffData.Description.Replace(literal,
    // Usestate_F.Info.Name). Never invoke the mod or construct a temporary buff.
    internal static class PassiveStatusText
    {
        internal static string Format(string text, string className, Skill skill)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains("&") || string.IsNullOrEmpty(className) ||
                skill.Master == null || skill.Master.Info == null) return text;
            try
            {
                return Substitute(text, ChronoArkMod.ModManager.GetType(className), skill.Master.Info.Name);
            }
            catch (Exception) { return text; } // Optional metadata can be missing on Mono.
        }

        // Debug compilers may wrap the expression in nop, stloc.0,
        // br.s +0, ldloc.0, ret. Accept only that exact no-op jump.
        internal static byte[] DirectReturn(byte[] il)
        {
            if (il.Length != 43 || il[0] != OpCodes.Nop.Value ||
                il[38] != OpCodes.Stloc_0.Value || il[39] != OpCodes.Br_S.Value || il[40] != 0 ||
                il[41] != OpCodes.Ldloc_0.Value || il[42] != OpCodes.Ret.Value) return il;
            var direct = new byte[38];
            Array.Copy(il, 1, direct, 0, 37);
            direct[37] = il[42];
            return direct;
        }

        internal static string Substitute(string text, Type type, string owner)
        {
            if (string.IsNullOrWhiteSpace(owner) || type == null || !typeof(Buff).IsAssignableFrom(type))
                return text;
            var method = type.GetMethod("DescExtended", Type.EmptyTypes);
            if (method == null || method.GetBaseDefinition() !=
                typeof(Buff).GetMethod("DescExtended", Type.EmptyTypes).GetBaseDefinition()) return text;
            var body = method.GetMethodBody();
            if (body == null || body.ExceptionHandlingClauses.Count != 0) return text;
            var il = DirectReturn(body.GetILAsByteArray());
            var module = method.Module;
            // Exact instruction boundaries for the straight-line B_Taunt pattern.
            // Resolve tokens in the declaring module, never compare bare token IDs.
            if (il.Length != 38 || il[0] != OpCodes.Ldarg_0.Value ||
                il[1] != OpCodes.Ldfld.Value || il[6] != OpCodes.Callvirt.Value ||
                il[11] != OpCodes.Ldstr.Value || il[16] != OpCodes.Ldarg_0.Value ||
                il[17] != OpCodes.Call.Value || il[22] != OpCodes.Ldfld.Value ||
                il[27] != OpCodes.Ldfld.Value || il[32] != OpCodes.Callvirt.Value ||
                il[37] != OpCodes.Ret.Value) return text;
            if (module.ResolveField(BitConverter.ToInt32(il, 2)) != typeof(Buff).GetField("BuffData") ||
                module.ResolveMethod(BitConverter.ToInt32(il, 7)) != typeof(GameDataEditor.GDEBuffData).GetMethod("get_Description") ||
                module.ResolveMethod(BitConverter.ToInt32(il, 18)) != typeof(Buff).GetMethod("get_Usestate_F") ||
                module.ResolveField(BitConverter.ToInt32(il, 23)) != typeof(BattleChar).GetField("Info") ||
                module.ResolveField(BitConverter.ToInt32(il, 28)) != typeof(Character).GetField("Name") ||
                module.ResolveMethod(BitConverter.ToInt32(il, 33)) != typeof(string).GetMethod("Replace",
                    new[] { typeof(string), typeof(string) })) return text;
            string token = module.ResolveString(BitConverter.ToInt32(il, 12));
            return Regex.IsMatch(token, @"\A&[A-Za-z][A-Za-z0-9_]*\z") ? text.Replace(token, owner) : text;
        }
    }
}
