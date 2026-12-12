using UnityEngine;

namespace ChronoArkGameBridge
{
    // Only the player's motion and existing physical contacts. No lookahead
    // into undiscovered tiles and no replay of the command that began the walk.
    internal sealed class WaypointSteering
    {
        internal enum Step { Forward, Sidestep, Pass, Blocked }

        private float best = float.PositiveInfinity;
        private float stalled;
        private Vector2 anchor, lateral, heading;
        private float legLength;
        private float remaining;
        private Vector2 around;
        private readonly System.Func<Vector2, Vector2> contactNormal;
        internal int Attempts { get; private set; }

        internal WaypointSteering(System.Func<Vector2, Vector2> contactNormal = null)
        {
            this.contactNormal = contactNormal;
        }

        internal Step Next(Vector2 position, Vector2 target, float delta, bool canPass, out Vector2 direction)
        {
            Vector2 offset = target - position;
            float distance = offset.magnitude;
            direction = offset.normalized;
            if (distance + 0.04f <= best)
            {
                best = distance;
                stalled = 0f;
            }
            else if (remaining <= 0f) stalled += delta;

            if (remaining > 0f)
            {
                remaining -= delta;
                if (remaining > 0f && Vector2.Dot(position - anchor, heading) < legLength)
                {
                    direction = heading;
                    return Step.Sidestep;
                }
                remaining = 0f;
                if (around != Vector2.zero && Vector2.Dot(position - anchor, heading) > 0.5f)
                {
                    // Clear the lip before aiming back at the center.
                    anchor = position;
                    heading = around;
                    around = Vector2.zero;
                    legLength = Mathf.Min(2f, Vector2.Dot(offset, heading));
                    if (legLength > 0f)
                    {
                        direction = heading;
                        remaining = 0.27f;
                        return Step.Sidestep;
                    }
                }
                return Step.Forward;
            }

            if (stalled < 0.24f) return Step.Forward;
            // A through tile can be crossed even if its decorative center is solid.
            if (canPass) return Step.Pass;
            if (Attempts == 3 || distance < 0.05f) return Step.Blocked;
            if (Attempts == 0)
            {
                anchor = position;
                lateral = new Vector2(-direction.y, direction.x);
            }
            if (Attempts < 2)
            {
                // Aim to opposite sides of the original obstruction, not of the last try.
                remaining = Attempts == 0 ? 0.18f : 0.32f;
                heading = Attempts == 0 ? lateral : -lateral;
                legLength = 1.05f;
            }
            else
            {
                Vector2 normal = contactNormal == null ? Vector2.zero : contactNormal(direction);
                if (normal == Vector2.zero) return Step.Blocked;
                anchor = position;
                heading = new Vector2(normal.y, -normal.x);
                if (Vector2.Dot(heading, direction) < -0.15f) heading = -heading;
                around = -normal;
                legLength = 1.75f;
                remaining = 0.26f;
            }
            Attempts++;
            stalled = 0f;
            direction = heading;
            return Step.Sidestep;
        }
    }
}
