using System;
using System.Reflection;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private ResumePartyRefresh pendingPartyRefresh;

        internal bool ResumePartyPending
        {
            get
            {
                // A command deadline does not stop native loading. Retain the guard
                // until the same party refreshes, independent of the receipt lifetime.
                var guard = pendingPartyRefresh;
                if (guard == null) return false;
                if (guard.Ready() || guard.Replaced)
                {
                    pendingPartyRefresh = null;
                    return false;
                }
                return guard.SameRun;
            }
        }

        private ResumePartyRefresh AwaitPartyRefresh(TempSaveData run, string stage)
        {
            pendingPartyRefresh = stage == EndgameTrueEndingActions.UnknownSpaceKey || EndgameTrueEndingActions.ProgramMasterField(stage)
                ? null : new ResumePartyRefresh(run);
            return pendingPartyRefresh;
        }

        // TempSaveData.Load first creates level-one allies, then restores their levels,
        // equipment and party modifiers. AllyWindow.Update refreshes each cached stat
        // independently. Neither equipment presence nor a settled camera proves this.
        private sealed class ResumePartyRefresh
        {
            private static readonly FieldInfo LastUpdate = typeof(Character).GetField("getstat_BeforeFrameCount",
                BindingFlags.Instance | BindingFlags.NonPublic);
            private readonly TempSaveData run;
            private Character[] party;
            private int loadedFrame;

            internal ResumePartyRefresh(TempSaveData run)
            {
                this.run = run;
            }

            internal bool SameRun { get { return ReferenceEquals(PlayData.TSavedata, run); } }
            internal bool Replaced { get { return party != null && !SameRun; } }

            internal bool Ready()
            {
                var field = FieldSystem.instance;
                if (field == null || !SameRun || run.Party == null ||
                    run.Party.Count == 0 || LastUpdate == null) return false;

                bool rebind = party == null || party.Length != run.Party.Count;
                for (int i = 0; !rebind && i < party.Length; i++)
                    rebind = !ReferenceEquals(party[i], run.Party[i]);
                if (rebind)
                {
                    // The load runs synchronously. A main-thread sample cannot land
                    // between PartyAdd and SavePassing_Load.
                    party = run.Party.ToArray();
                    loadedFrame = Time.frameCount;
                }

                for (int i = 0; i < party.Length; i++)
                {
                    Character member = party[i];
                    if (member == null || member.G_get_stat == null ||
                        !FreshPartyStat(loadedFrame, (int)LastUpdate.GetValue(member), member.G_get_stat.maxhp))
                        return false;
                }
                return true;
            }
        }

        internal static bool FreshPartyStat(int loadedFrame, int calculatedFrame, int maxHp)
        {
            return calculatedFrame > loadedFrame && maxHp > 0;
        }
    }
}
