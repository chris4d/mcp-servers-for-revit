using Autodesk.Revit.DB;

namespace RevitMCPCommandSet.Utils.OffAxis
{
    /// <summary>
    /// Revit 2025+ removed ElementId.IntegerValue (long via .Value).
    /// Supplies an int-returning compat accessor used across the toolkit;
    /// mirrors RevitMCPCommandSet.Utils.ElementIdExtensions.
    /// </summary>
    public static class ElementIdCompatExtensions
    {
#if REVIT2024_OR_GREATER
        public static int GetIntValue(this ElementId id) => (int)id.Value;
#else
        public static int GetIntValue(this ElementId id) => id.IntegerValue;
#endif

        /// <summary>
        /// Builds an ElementId from an int across the Revit 2024 long-ElementId change, so callers
        /// never depend on which constructor the host version exposes.
        /// </summary>
#if REVIT2024_OR_GREATER
        public static ElementId ToElementId(int value) => new ElementId((long)value);
#else
        public static ElementId ToElementId(int value) => new ElementId(value);
#endif
    }
}
