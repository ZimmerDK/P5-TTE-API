using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TimeEstimationAPI.Models;

namespace TimeEstimationAPI.Services;

/// <summary>Settings for a local or hosted Valhalla instance.</summary>
public sealed class ValhallaOptions
{
    public bool Enabled { get; set; }
    public string Endpoint { get; set; } = "http://localhost:8002/route";
    public string GeocodingUrl { get; set; } = "https://nominatim.openstreetmap.org/search";
}

/// <summary>Gets route distance and duration from Valhalla.</summary>
public sealed class ValhallaService(
    HttpClient httpClient,
    IOptions<ValhallaOptions> options,
    IGeocodingService geocodingService) : IRouteProvider
{
    private readonly ValhallaOptions _options = options.Value;
    public string Name => "Valhalla";

    public async Task<ProviderRouteResult> GetRouteMetadataAsync(
        string source,
        string destination,
        List<string>? waypoints,
        CancellationToken cancellationToken = default,
        IReadOnlyList<RoutePoint>? resolvedLocations = null,
        DateTimeOffset? departureTime = null)
    {
        var locations = resolvedLocations is not null
            ? resolvedLocations.Select(point => (point.Longitude, point.Latitude)).ToList()
            : [];
        if (resolvedLocations is null)
        {
            locations.Add(await GeocodeAsync(source, cancellationToken));
            foreach (var waypoint in waypoints ?? [])
            {
                try
                {
                    locations.Add(await GeocodeAsync(waypoint, cancellationToken));
                }
                catch (InvalidOperationException)
                {
                    throw new InvalidViaLocationException(waypoint);
                }
            }
            locations.Add(await GeocodeAsync(destination, cancellationToken));
        }

        var payload = new
        {
            locations = locations.Select(location => new
            {
                lat = location.Latitude,
                lon = location.Longitude,
                type = "break"
            }),
            costing = "auto",
            units = "kilometers"
        };

        using var response = await httpClient.PostAsJsonAsync(_options.Endpoint, payload, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);

        var summary = document.RootElement.GetProperty("trip").GetProperty("summary");
        var trip = document.RootElement.GetProperty("trip");
        var segments = ParseManeuvers(trip);
        return new ProviderRouteResult
        {
            Provider = Name,
            DistanceMeters = summary.GetProperty("length").GetDouble() * 1000,
            ProviderRouteTimeSeconds = summary.GetProperty("time").GetDouble(),
            TrafficSignalCount = CountSignals(segments),
            MissingFields = ["roadType", "speedLimitKmh", "laneCount"],
            Segments = segments
        };
    }

    private static List<RouteSegment> ParseManeuvers(JsonElement trip)
    {
        if (!trip.TryGetProperty("legs", out var legs))
            return [];

        var segments = new List<RouteSegment>();
        var sequence = 0;
        foreach (var leg in legs.EnumerateArray())
        {
            if (!leg.TryGetProperty("maneuvers", out var maneuvers))
                continue;

            foreach (var maneuver in maneuvers.EnumerateArray())
            {
                var type = maneuver.TryGetProperty("type", out var typeValue)
                    ? typeValue.GetString()
                    : null;
                var isRoundabout = type?.Contains("roundabout", StringComparison.OrdinalIgnoreCase) == true;
                segments.Add(new RouteSegment
                {
                    Sequence = sequence++,
                    LengthMeters = GetDouble(maneuver, "length") * 1000,
                    ProviderSegmentTimeSeconds = GetDouble(maneuver, "time"),
                    RoadType = GetString(maneuver, "travel_type"),
                    IsRoundabout = isRoundabout,
                    IsIntersection = true,
                    MissingData = ["speedLimitKmh", "laneCount", "hasTrafficSignal"]
                });
            }
        }

        return segments;
    }

    private static double GetDouble(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : 0;

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? value.GetString() : null;

    private static int CountSignals(IEnumerable<RouteSegment> segments) =>
        segments.Count(segment => segment.HasTrafficSignal == true);

    private async Task<(double Longitude, double Latitude)> GeocodeAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var point = await geocodingService.GeocodeAsync(_options.GeocodingUrl, query, cancellationToken);
        return (point.Longitude, point.Latitude);
    }
}
