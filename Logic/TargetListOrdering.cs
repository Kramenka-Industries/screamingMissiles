using System;

namespace AIM9XMod.Logic
{
    /// <summary>
    /// Ordering rules for CombatHUD.targetList / WeaponManager.targetList.
    ///
    /// The list is NOT a LIFO stack: index 0 is the primary (diamond-marked) target.
    ///   - WeaponManager.AddTargetList inserts new selections at index 0.
    ///   - CombatHUD.ShowTargetInfo / DeselectLast read targetList[0].
    ///   - WeaponManager.Fire / FireGuns pass targetList[0] to the weapon.
    ///   - WeaponManager.SalvoFire launches targets in list order 0..n-1, and each launch
    ///     passes its own target into Spawner.SpawnMissile -> IRSeeker.Initialize.
    ///
    /// This type holds the index math only so it can be unit tested without game types.
    /// </summary>
    public static class TargetListOrdering
    {
        /// <summary>Index of the primary / diamond-marked target.</summary>
        public const int PrimaryIndex = 0;

        /// <summary>
        /// Index of the first entry accepted by <paramref name="isValid"/>, scanning from the
        /// primary target outward. Returns -1 when nothing is accepted.
        /// </summary>
        public static int SelectPrimaryIndex(int count, Func<int, bool> isValid)
        {
            if (count <= 0 || isValid == null)
                return -1;

            for (int i = 0; i < count; i++)
            {
                if (isValid(i))
                    return i;
            }

            return -1;
        }

        /// <summary>
        /// Round-robin slot for the given cursor, wrapped into [0, candidateCount).
        /// </summary>
        public static int NextRoundRobinIndex(int cursor, int candidateCount)
        {
            if (candidateCount <= 0)
                return 0;

            int wrapped = cursor % candidateCount;
            if (wrapped < 0)
                wrapped += candidateCount;
            return wrapped;
        }

        /// <summary>
        /// Cursor value to store after using <see cref="NextRoundRobinIndex"/>.
        /// </summary>
        public static int AdvanceRoundRobinCursor(int cursor, int candidateCount)
        {
            if (candidateCount <= 0)
                return 0;

            return (NextRoundRobinIndex(cursor, candidateCount) + 1) % candidateCount;
        }

        /// <summary>
        /// Indices in the order launch assignment should consider them: primary target first.
        /// </summary>
        public static int[] IndicesPrimaryFirst(int count)
        {
            if (count <= 0)
                return new int[0];

            var indices = new int[count];
            for (int i = 0; i < count; i++)
                indices[i] = i;

            return indices;
        }
    }
}
