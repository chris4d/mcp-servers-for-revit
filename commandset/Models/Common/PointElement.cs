using Newtonsoft.Json;

namespace RevitMCPCommandSet.Models.Common;

/// <summary>
///     Point-based element
/// </summary>
public class PointElement
{
    public PointElement()
    {
        Parameters = new Dictionary<string, double>();
    }

    /// <summary>
    ///     Element category
    /// </summary>
    [JsonProperty("category")]
    public string Category { get; set; } = "INVALID";

    /// <summary>
    ///     Type ID
    /// </summary>
    [JsonProperty("typeId")]
    public int TypeId { get; set; } = -1;

    /// <summary>
    ///     Location point coordinates
    /// </summary>
    [JsonProperty("locationPoint")]
    public JZPoint LocationPoint { get; set; }

    /// <summary>
    ///     Width
    /// </summary>
    [JsonProperty("width")]
    public double Width { get; set; } = -1;

    /// <summary>
    ///     Depth
    /// </summary>
    [JsonProperty("depth")]
    public double Depth { get; set; }

    /// <summary>
    ///     Height
    /// </summary>
    [JsonProperty("height")]
    public double Height { get; set; }

    /// <summary>
    ///     Base level
    /// </summary>
    [JsonProperty("baseLevel")]
    public double BaseLevel { get; set; }

    /// <summary>
    ///     Base offset
    /// </summary>
    [JsonProperty("baseOffset")]
    public double BaseOffset { get; set; }

    /// <summary>
    ///     Rotation angle (degrees), for non-hosted elements (e.g. furniture)
    /// </summary>
    [JsonProperty("rotation")]
    public double Rotation { get; set; } = 0;

    /// <summary>
    ///     Explicit host wall ElementId; -1 means auto-detection
    /// </summary>
    [JsonProperty("hostWallId")]
    public int HostWallId { get; set; } = -1;

    /// <summary>
    ///     Auto host detection: max distance (mm) from the placement point to a wall's location
    ///     line, measured beyond half the wall width. Default 5 mm.
    /// </summary>
    [JsonProperty("hostCenterlineToleranceMm")]
    public double HostCenterlineToleranceMm { get; set; } = 5.0;

    /// <summary>
    ///     Auto host detection fallback: max distance (mm) to a candidate host element when the
    ///     location-line test finds nothing. Default 1524 mm (5 ft).
    /// </summary>
    [JsonProperty("hostSearchRadiusMm")]
    public double HostSearchRadiusMm { get; set; } = 1524.0;

    /// <summary>
    ///     Face-based families: max distance (mm) from the placement point to a host face.
    ///     Default 1000 mm.
    /// </summary>
    [JsonProperty("hostFaceSearchRadiusMm")]
    public double HostFaceSearchRadiusMm { get; set; } = 1000.0;

    /// <summary>
    ///     Whether to flip the door/window facing orientation
    /// </summary>
    [JsonProperty("facingFlipped")]
    public bool FacingFlipped { get; set; } = false;

    /// <summary>
    ///     Parameterized properties
    /// </summary>
    [JsonProperty("parameters")]
    public Dictionary<string, double> Parameters { get; set; }
}
