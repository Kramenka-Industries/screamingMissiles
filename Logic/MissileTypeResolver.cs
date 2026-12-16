namespace AIM9XMod.Logic
{
    public enum MissileType
    {
        IRM_S1,
        IRM_S2,
        MMR_S3
    }

    /// <summary>
    /// Maps weapon identifiers to mod missile families.
    ///
    /// Identifiers arrive from several places in the game and must all map to the same family:
    ///   - Missile prefab / GameObject names: "AAM1", "AAM3", "SAM_IR1"
    ///   - WeaponInfo asset names:            "AAM1_info", "AAM3_info", "info_SAM_IR1"
    ///   - Display names:                     "MMR-S3", "IRM-S2", "IRM-S1"
    ///   - Modded / QoL variants:             "P_AAM1", "AAM3_single_stealth", "IRMS1_triple"
    ///
    /// Matching is substring based on the normalized (trimmed, upper-cased) name so prefab
    /// suffixes such as "(Clone)" or "_info" never change the resolved family.
    /// </summary>
    public static class MissileTypeResolver
    {
        /// <summary>
        /// Resolve a weapon identifier. Returns true when the identifier matched a known family;
        /// unknown identifiers resolve to IRM_S1 via <see cref="Resolve"/>.
        /// </summary>
        public static bool TryResolve(string weaponName, out MissileType type)
        {
            if (string.IsNullOrWhiteSpace(weaponName))
            {
                type = MissileType.IRM_S1;
                return false;
            }

            string normalized = weaponName.Trim().ToUpperInvariant();

            if (ContainsAny(normalized, "AAM1", "MMR-S3", "MMR_S3", "MMRS3", "MMR S3"))
            {
                type = MissileType.MMR_S3;
                return true;
            }

            if (ContainsAny(normalized, "AAM3", "IRM-S2", "IRM_S2", "IRMS2", "IRM S2"))
            {
                type = MissileType.IRM_S2;
                return true;
            }

            if (ContainsAny(normalized, "SAM_IR1", "IRM-S1", "IRM_S1", "IRMS1", "IRM S1"))
            {
                type = MissileType.IRM_S1;
                return true;
            }

            type = MissileType.IRM_S1;
            return false;
        }

        public static MissileType Resolve(string weaponName)
        {
            MissileType type;
            TryResolve(weaponName, out type);
            return type;
        }

        private static bool ContainsAny(string normalizedName, params string[] tokens)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                if (normalizedName.Contains(tokens[i]))
                    return true;
            }

            return false;
        }
    }
}
