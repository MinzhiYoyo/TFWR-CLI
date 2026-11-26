namespace TFWR.Cli.GameRunTime.Core.Unlocks
{
    public static class UnlockStopReasons
    {
        public const string NotAffordable = "not_affordable";
        public const string MaxLevel = "max_level";
        public const string Prerequisite = "prerequisite";
        public const string Dlc = "dlc";
        public const string Unsupported = "unsupported";

        /// <summary>
        /// Mirrors Farm.UnlockOrUpgrade: a level equal to maxUnlockLevel is
        /// already maxed, so maxUnlockLevel = 0 is maxed at level 0.
        /// </summary>
        public static bool IsMaxLevel(int level, int maxLevel)
        {
            return level >= maxLevel;
        }

        /// <summary>
        /// Stop reason before attempting the next purchase. Null means the next
        /// level looks purchasable.
        /// </summary>
        public static string ForNextLevel(int level, int maxLevel, bool affordable)
        {
            if (IsMaxLevel(level, maxLevel))
            {
                return MaxLevel;
            }

            if (!affordable)
            {
                return NotAffordable;
            }

            return null;
        }

        /// <summary>
        /// Attributes a false return from MainSim.UnlockOrUpgrade after the
        /// caller re-read the level and inventory. Anything that is neither
        /// maxed nor unaffordable is treated as an unmet prerequisite.
        /// </summary>
        public static string AfterRejectedPurchase(
            int level,
            int maxLevel,
            bool affordable,
            bool stateKnown)
        {
            if (!stateKnown)
            {
                return Unsupported;
            }

            if (IsMaxLevel(level, maxLevel))
            {
                return MaxLevel;
            }

            if (!affordable)
            {
                return NotAffordable;
            }

            return Prerequisite;
        }
    }
}
