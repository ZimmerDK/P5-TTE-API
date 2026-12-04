using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace TimeEstimationAPI.Models;

/// <summary>Describes either an existing route or a route to obtain from a provider.</summary>
public sealed record RouteRequest
{
    [MaxLength(200)]
    public string? Source { get; init; }

    [MaxLength(200)]
    public string? Destination { get; init; }

    /// <summary>User-selected places the provider must route through.</summary>
    [MaxLength(50)]
    public List<string> Via { get; init; } = [];

    /// <summary>
    /// Overrides the configured Google comparison setting for this request.
    /// Set to false to guarantee that this request does not call Google Maps.
    /// </summary>
    [JsonPropertyName("useGoogleMaps")]
    public bool? UseGoogleMaps { get; init; }

    /// <summary>Ordered road segments supplied by the caller.</summary>
    public List<RouteSegmentInput> Segments { get; init; } = [];

    /// <summary>
    /// IANA time zone for routes without geometry. When geometry is supplied, its coordinates determine the segment time zones.
    /// </summary>
    public string? TimeZoneId { get; init; }

    /// <summary>
    /// Local wall-clock time at the route origin. Any offset in the supplied value is ignored;
    /// the route origin's ("source") time zone determines the actual instant.
    /// </summary>
    public DateTimeOffset? DepartureTime { get; init; }
}

public sealed record RouteSegmentInput
{
    /// <summary>Physical length, in meters, of this caller-supplied route segment.</summary>
    public double LengthMeters { get; init; }
    /// <summary>Ordered coordinates along this segment, when available.</summary>
    public IReadOnlyList<RoutePoint> Geometry { get; init; } = [];
    /// <summary>Road classification reported by the caller when known.</summary>
    public string? RoadType { get; init; }
    /// <summary>Posted or inferred speed limit in kilometres per hour.</summary>
    public double? SpeedLimitKmh { get; init; }
    /// <summary>Number of lanes when known.</summary>
    public int? LaneCount { get; init; }
    /// <summary>Whether this segment is part of a roundabout.</summary>
    public bool? IsRoundabout { get; init; }
    /// <summary>Whether a traffic signal is associated with this segment.</summary>
    public bool? HasTrafficSignal { get; init; }
    /// <summary>Whether this segment represents an intersection.</summary>
    public bool? IsIntersection { get; init; }
    public bool? IsBridge { get; init; }
    public bool? IsTunnel { get; init; }
    /// <summary>Primary density value supplied directly or enriched from context service.</summary>
    public double? Density { get; init; }
    /// <summary>Road network density in km per km2.</summary>
    public double? RoadDensity { get; init; }
    /// <summary>Population density in people per km2.</summary>
    public double? PopulationDensity { get; init; }
    /// <summary>Built volume density in m3 per m2.</summary>
    public double? BuiltVolumeDensity { get; init; }
}
