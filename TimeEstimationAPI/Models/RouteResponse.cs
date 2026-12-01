using System.Text.Json.Serialization;

namespace TimeEstimationAPI.Models;


/// <summary>Contains a route travel-time estimate and diagnostic features.</summary>
public sealed class RouteResponse
{
    [JsonConverter(typeof(RoundedSecondsJsonConverter))]
    public double ModelRouteTimeSeconds { get; set; }

    [JsonConverter(typeof(NullableRoundedSecondsJsonConverter))]
    public double? ProviderRouteTimeSeconds { get; set; }

    public string? RouteProvider { get; set; }
    public double RouteDistanceM { get; set; }
    public GoogleComparison? GoogleComparison { get; set; }
    public string ModelName { get; set; } = "route_time_model_v1";
    public Dictionary<string, object> Features { get; set; } = new();
    public UnifiedRoute? Route { get; set; }
}
