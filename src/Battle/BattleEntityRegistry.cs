using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Maintains stable per-battle IDs for Skill and BattleChar instances using reference equality.
    /// Must only be accessed on the Unity main thread.
    /// </summary>
    internal sealed class BattleEntityRegistry
    {
        private readonly Dictionary<Skill, int> skillToId =
            new Dictionary<Skill, int>(ReferenceEqualityComparer<Skill>.Instance);
        private readonly Dictionary<int, Skill> idToSkill = new Dictionary<int, Skill>();

        private readonly Dictionary<BattleChar, string> actorToId =
            new Dictionary<BattleChar, string>(ReferenceEqualityComparer<BattleChar>.Instance);
        private readonly Dictionary<string, BattleChar> idToActor = new Dictionary<string, BattleChar>();

        private readonly Dictionary<ItemBase, int> itemToId =
            new Dictionary<ItemBase, int>(ReferenceEqualityComparer<ItemBase>.Instance);

        // Local equality labels, never native instance IDs or asset names.
        private readonly Dictionary<object, int> displayGroups =
            new Dictionary<object, int>(ReferenceEqualityComparer<object>.Instance);

        internal int DisplayGroup(object displayedSprite)
        {
            int group;
            if (!displayGroups.TryGetValue(displayedSprite, out group))
            {
                group = displayGroups.Count + 1;
                displayGroups.Add(displayedSprite, group);
            }
            return group;
        }

        internal int GetOrAssignItemId(ItemBase item)
        {
            int id;
            if (!itemToId.TryGetValue(item, out id))
            {
                id = itemToId.Count + 1;
                itemToId.Add(item, id);
            }
            return id;
        }

        // Only current masked rows can resolve an anonymous ID for exchange.
        // Modal options and visible cards keep their separate native identity.
        private readonly Dictionary<Skill, int> maskedIds =
            new Dictionary<Skill, int>(ReferenceEqualityComparer<Skill>.Instance);

        internal int HandId(Skill skill, bool masked)
        {
            if (skill == null) return 0;
            int id;
            if (!masked)
            {
                if (maskedIds.TryGetValue(skill, out id))
                {
                    idToSkill.Remove(id);
                    maskedIds.Remove(skill);
                }
                return GetOrAssignSkillId(skill);
            }
            if (!maskedIds.TryGetValue(skill, out id))
            {
                id = nextSkillId++;
                maskedIds.Add(skill, id);
                idToSkill.Add(id, skill);
            }
            return id;
        }

        internal void RetireAbsentMasks(List<Skill> hand)
        {
            if (maskedIds.Count == 0) return;
            foreach (Skill skill in new List<Skill>(maskedIds.Keys))
                if (!hand.Exists(row => ReferenceEquals(row, skill)))
                {
                    idToSkill.Remove(maskedIds[skill]);
                    maskedIds.Remove(skill);
                }
        }

        private int nextSkillId = 1;
        private int nextAllyId = 1;
        private int nextEnemyId = 1;

        // P1-01: Modal session and revision tracking (ordered option identity fingerprint).
        private int nextModalSessionNum = 1;
        private string activeModalSessionId;
        private int activeModalRevision;
        private string activeModalFingerprint;
        private object activeModalWindow;

        internal int Generation { get; private set; }

        internal void Reset()
        {
            Generation++;
            displayGroups.Clear();
            itemToId.Clear();
            skillToId.Clear();
            idToSkill.Clear();
            maskedIds.Clear();
            actorToId.Clear();
            idToActor.Clear();
            nextSkillId = 1;
            nextAllyId = 1;
            nextEnemyId = 1;
            ClearModalSession();
        }

        internal void ClearModalSession()
        {
            activeModalSessionId = null;
            activeModalRevision = 0;
            activeModalFingerprint = null;
            activeModalWindow = null;
        }

        /// <summary>
        /// Updates modal session/revision based on the ordered list of option identities.
        /// Opening a new modal yields a new modalSessionId (revision 1); replacing or reordering
        /// any option increments modalRevision so stale modal commands are deterministically rejected.
        /// </summary>
        internal void SyncModalSession(string orderedFingerprint, out string sessionId, out int revision,
            object nativeWindow = null)
        {
            if (string.IsNullOrEmpty(orderedFingerprint))
            {
                ClearModalSession();
                sessionId = null;
                revision = 0;
                return;
            }

            if (activeModalSessionId == null ||
                (nativeWindow != null && !ReferenceEquals(nativeWindow, activeModalWindow)))
            {
                activeModalSessionId = "modal_" + (nextModalSessionNum++);
                activeModalRevision = 1;
                activeModalFingerprint = orderedFingerprint;
                activeModalWindow = nativeWindow;
            }
            else if (!string.Equals(activeModalFingerprint, orderedFingerprint, System.StringComparison.Ordinal))
            {
                activeModalRevision++;
                activeModalFingerprint = orderedFingerprint;
            }

            sessionId = activeModalSessionId;
            revision = activeModalRevision;
        }

        internal string GetOrAssignActorId(BattleChar actor, bool isEnemy)
        {
            if (actor == null) return null;
            string id;
            if (!actorToId.TryGetValue(actor, out id))
            {
                id = isEnemy
                    ? "enemy_" + (nextEnemyId++)
                    : "ally_" + (nextAllyId++);
                actorToId[actor] = id;
                idToActor[id] = actor;
            }
            return id;
        }

        internal bool TryGetActorId(BattleChar actor, out string actorId)
        {
            actorId = null;
            if (actor == null) return false;
            return actorToId.TryGetValue(actor, out actorId);
        }

        internal bool TryResolveActor(string actorId, out BattleChar actor)
        {
            actor = null;
            if (string.IsNullOrEmpty(actorId)) return false;
            BattleChar found;
            if (!idToActor.TryGetValue(actorId, out found) || found == null)
            {
                return false;
            }
            actor = found;
            return true;
        }

        internal int GetOrAssignSkillId(Skill skill)
        {
            if (skill == null) return 0;
            int id;
            if (!skillToId.TryGetValue(skill, out id))
            {
                id = nextSkillId++;
                skillToId[skill] = id;
                idToSkill[id] = skill;
            }
            return id;
        }

        internal bool MatchesOption(Skill skill, string optionId)
        {
            int id;
            return skill != null && skillToId.TryGetValue(skill, out id) && optionId == "opt_" + id;
        }

        internal bool TryResolveSkill(int instanceId, out Skill skill)
        {
            skill = null;
            if (instanceId <= 0) return false;
            return idToSkill.TryGetValue(instanceId, out skill) && skill != null;
        }

        internal sealed class ReferenceEqualityComparer<T> : IEqualityComparer<T> where T : class
        {
            internal static readonly ReferenceEqualityComparer<T> Instance = new ReferenceEqualityComparer<T>();

            public bool Equals(T x, T y)
            {
                return ReferenceEquals(x, y);
            }

            public int GetHashCode(T obj)
            {
                return RuntimeHelpers.GetHashCode(obj);
            }
        }
    }
}
