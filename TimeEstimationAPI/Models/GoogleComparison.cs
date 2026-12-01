using System.Text.Json.Serialization;

namespace TimeEstimationAPI.Models;

/// <summary>Route-level comparison with the optional Google Routes provider.</summary>
public sealed record GoogleComparison
{
    public double? GoogleDistanceMeters { get; init; }

    [JsonConverter(typeof(NullableRoundedSecondsJsonConverter))]
    public double? GoogleRouteTimeSeconds { get; init; }

    [JsonConverter(typeof(NullableRoundedSecondsJsonConverter))]
    public double? GoogleVsModelDeltaSeconds { get; init; }

    [JsonConverter(typeof(NullableRoundedSecondsJsonConverter))]
    public double? GoogleVsProviderDeltaSeconds { get; init; }

    [JsonConverter(typeof(NullableRoundedSecondsJsonConverter))]
    public double? GoogleRouteTimeNoTrafficSeconds { get; init; }
}
