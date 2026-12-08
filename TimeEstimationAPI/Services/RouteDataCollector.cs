namespace TimeEstimationAPI.Services;

using TimeEstimationAPI.Models;
using System.Text.Json;
using Microsoft.Extensions.Options;

/// <summary>
/// Obtains route data from the configured providers, enriches its segments with
/// road and traffic context, and combines the results into the route used by the model.
/// </summary>
public sealed class RouteDataCollector(
    IEnumerable<IRouteProvider> providers,
    ILogger<RouteDataCollector> logger,
    OsmTagEnricher osmTagEnricher,
    TrafficContextEnricher contextEnricher,
    IGeocodingService geocodingService,
    RouteTimeZoneResolver timeZoneResolver,
    IOptions<OsmOptions> osmOptions,
    IOptions<GoogleMapsOptions> googleMapsOptions)
{
    /// <summary>Collects route data and records which fields were not available.</summary>
    public async Task<UnifiedRoute> CollectAsync(RouteRequest request, CancellationToken cancellationToken)
    {
        var source = request.Source
            ?? throw new ArgumentException("Source is required when routing from locations.");
        var destination = request.Destination
            ?? throw new ArgumentException("Destination is required when routing from locations.");
        var providerData = new List<RouteProviderData>();
        var configuredGoogleEnabled = googleMapsOptions.Value.Enabled;
        var useGoogleMaps = request.UseGoogleMaps ?? configuredGoogleEnabled;

        // Google Routes is optional comparison data, so it is included only when
        // enabled in config and not explicitly disabled by this request.
        var activeProviders = providers
            .Where(provider =>
                provider is not GoogleRoutesService ||
                (configuredGoogleEnabled && useGoogleMaps))
            .ToArray();
        logger.LogInformation(
            "Google Maps route comparison is {Status} for this request (configured: {Configured}, request override: {RequestOverride}).",
            useGoogleMaps ? "enabled" : "disabled",
            configuredGoogleEnabled,
            request.UseGoogleMaps);
        IReadOnlyList<RoutePoint>? resolvedLocations = null;
        var usesOnlyDevelopmentProvider = activeProviders.Length > 0 &&
            activeProviders.All(provider => provider is DevelopmentRouteProvider);

        // The development stub does not need coordinates, 
        // so geocoding is skipped in that case so local use does not depend on external geocoder.
        if (!usesOnlyDevelopmentProvider)
            resolvedLocations = await ResolveLocationsAsync(source, destination, request.Via, cancellationToken);

        // Interpret a supplied departure time as local wall-clock time at the route origin. 
        // The same zone is also the fallback for segments without geometry.
        var originTimeZoneId = resolvedLocations is { Count: > 0 }
            ? timeZoneResolver.ResolveTimeZoneId(resolvedLocations[0])
            : request.TimeZoneId is not null
                ? timeZoneResolver.ValidateTimeZoneId(request.TimeZoneId)
                : throw new ArgumentException(
                    "Could not resolve the route origin time zone. Provide route coordinates or an IANA timeZoneId.",
                    nameof(request));
        var departureTime = timeZoneResolver.ResolveDepartureTime(request.DepartureTime, originTimeZoneId);
        DateTimeOffset? providerDepartureTime = request.DepartureTime.HasValue ? departureTime : null;

        // Collect providers independently: a known provider failure is recorded
        // as unavailable without preventing another provider from supplying a route.
        foreach (var provider in activeProviders)
        {
            try
            {
                var data = await provider.GetRouteMetadataAsync(
                    source,
                    destination,
                    request.Via,
                    cancellationToken,
                    resolvedLocations,
                    providerDepartureTime);
                // OSRM supplies the route geometry; Overpass supplies the OSM tags.
                if (provider is OsrmService)
                    data.Segments = await osmTagEnricher.EnrichAsync(data.Segments, cancellationToken);

                // OSRM ends every leg with a 0 m "arrive" step. The model still predicts ~25 s for it, so drop it.
                data.Segments = data.Segments.Where(segment => segment.LengthMeters is not 0).ToArray();

                // Split long segments into smaller sub-segments for high-accuracy ML estimation.
                // Motorway pieces are longer, since motorway edges in the training data are ~430 m (median),
                // and the model predicts unrealistically slow motorways for 200 m pieces.
                data.Segments = SplitSegments(data.Segments, 200.0, motorwayMaxSegmentLengthMeters: 600.0);
                data.Segments = await contextEnricher.EnrichAsync(data.Segments, cancellationToken);
                data.Segments = data.Segments.Select(segment => segment with
                {
                    TimeZoneId = timeZoneResolver.ResolveSegmentTimeZoneId(segment, originTimeZoneId)
                }).ToArray();
                providerData.Add(ToProviderData(data));
            }
            // These failures make a provider unusable for this request, but are
            // represented in ProviderData so the remaining providers can still be tried.
            catch (HttpRequestException exception)
            {
                RecordProviderFailure(provider, providerData, "provider-unavailable", exception);
            }
            catch (InvalidOperationException exception)
            {
                RecordProviderFailure(provider, providerData, "provider-invalid-response", exception);
            }
            catch (JsonException exception)
            {
                RecordProviderFailure(provider, providerData, "provider-invalid-json", exception);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                RecordProviderFailure(provider, providerData, "provider-timeout", exception);
            }
        }

        // Prefer OSRM when available; otherwise use the first usable configured
        // provider, such as the development stub or Google Routes when enabled
        // (Google Routes as the primary provider is currently untested).
        var primary = providerData.FirstOrDefault(data => data.Provider == "OSRM" && data.IsAvailable)
            ?? providerData.FirstOrDefault(data => data.IsAvailable)
            ?? throw new RouteProviderUnavailableException(
                "No route provider returned usable data.");

        // Combine provider-reported omissions with required route fields that
        // are absent, so callers can see what data the model did not receive.
        var missingData = new HashSet<string>(primary.MissingFields, StringComparer.OrdinalIgnoreCase);
        if (!primary.DistanceMeters.HasValue) missingData.Add("distanceMeters");
        if (!primary.ProviderRouteTimeSeconds.HasValue)
            missingData.Add("providerRouteTimeSeconds");
        if (!primary.SpeedLimitKmh.HasValue) missingData.Add("speedLimitKmh");
        if (string.IsNullOrWhiteSpace(primary.RoadType)) missingData.Add("roadType");
        if (primary.Segments.Count == 0) missingData.Add("segments");

        return new UnifiedRoute
        {
            Source = source,
            Destination = destination,
            Via = request.Via,
            DepartureTime = departureTime,
            TimeZoneId = originTimeZoneId,
            DistanceMeters = primary.DistanceMeters,
            RoadType = primary.RoadType,
            SpeedLimitKmh = primary.SpeedLimitKmh,
            TrafficSignalCount = primary.TrafficSignalCount,
            ProviderRouteTimeSeconds = primary.ProviderRouteTimeSeconds,
            SelectedProvider = primary.Provider,
            Segments = primary.Segments,
            MissingData = missingData,
            ProviderData = providerData
        };
    }

    private async Task<IReadOnlyList<RoutePoint>> ResolveLocationsAsync(
        string source,
        string destination,
        IReadOnlyList<string> waypoints,
        CancellationToken cancellationToken)
    {
        var locations = new List<RoutePoint>();
        locations.Add(await geocodingService.GeocodeAsync(
            osmOptions.Value.GeocodingUrl, source, cancellationToken));

        // An unresolvable `via` point invalidates this route; 
        // report which waypoint failed rather than exposing the geocoder's lower-level error.
        foreach (var waypoint in waypoints)
        {
            try
            {
                locations.Add(await geocodingService.GeocodeAsync(
                    osmOptions.Value.GeocodingUrl, waypoint, cancellationToken));
            }
            catch (InvalidOperationException)
            {
                throw new InvalidViaLocationException(waypoint);
            }
        }

        locations.Add(await geocodingService.GeocodeAsync(
            osmOptions.Value.GeocodingUrl, destination, cancellationToken));
        return locations;
    }

    // Keep each provider's full result for diagnostics and comparisons, 
    // while excluding provider-specific implementation details from the public route.
    private static RouteProviderData ToProviderData(ProviderRouteResult data) =>
        new()
        {
            Provider = data.Provider,
            DistanceMeters = data.DistanceMeters,
            ProviderRouteTimeSeconds = data.ProviderRouteTimeSeconds,
            StaticRouteTimeSeconds = data.StaticRouteTimeSeconds,
            RoadType = data.RoadType,
            SpeedLimitKmh = data.SpeedLimitKmh,
            TrafficSignalCount = data.TrafficSignalCount,
            IsAvailable = data.IsAvailable,
            MissingFields = data.MissingFields,
            Segments = data.Segments
        };

    private void RecordProviderFailure(
        IRouteProvider provider,
        ICollection<RouteProviderData> providerData,
        string errorCode,
        Exception exception)
    {
        logger.LogWarning(exception, "Route provider {Provider} was unavailable: {ErrorCode}.", provider.Name, errorCode);
        providerData.Add(new RouteProviderData
        {
            Provider = provider.Name,
            IsAvailable = false,
            MissingFields = ["provider"]
        });
    }

    /// <summary>
    /// Splits long route segments into shorter model inputs, 
    /// using <paramref name="maxSegmentLengthMeters"/> (default 200 m) or the optional motorway limit. 
    /// Length and provider duration are divided evenly; road attributes are preserved, 
    /// while endpoint-only features stay on the corresponding first or last piece.
    /// </summary>
    public static IReadOnlyList<RouteSegment> SplitSegments(
        IReadOnlyList<RouteSegment> segments,
        double maxSegmentLengthMeters = 200.0,
        double? motorwayMaxSegmentLengthMeters = null)
    {
        if (segments.Count == 0)
            return segments;

        var result = new List<RouteSegment>();
        var sequence = 0;

        foreach (var segment in segments)
        {
            var length = segment.LengthMeters ?? 0;
            var maxLength = string.Equals(segment.RoadType, "motorway", StringComparison.OrdinalIgnoreCase)
                ? motorwayMaxSegmentLengthMeters ?? maxSegmentLengthMeters
                : maxSegmentLengthMeters;

            // Unchanged segments also receive a fresh, contiguous sequence number.
            if (length <= maxLength || length <= 0)
            {
                result.Add(segment with { Sequence = sequence++ });
                continue;
            }

            var partsCount = (int)Math.Ceiling(length / maxLength);
            var subLength = length / partsCount;
            var subDuration = segment.ProviderSegmentTimeSeconds / partsCount;
            var points = segment.Geometry;

            // Divide the existing geometry by point index; no new boundary coordinates are interpolated when a segment is split.
            for (var i = 0; i < partsCount; i++)
            {
                IReadOnlyList<RoutePoint> subGeometry = [];
                if (points.Count > 0)
                {
                    var startIdx = (int)Math.Floor((double)i * points.Count / partsCount);
                    var endIdx = Math.Min((int)Math.Ceiling((double)(i + 1) * points.Count / partsCount), points.Count);
                    subGeometry = points.Skip(startIdx).Take(Math.Max(1, endIdx - startIdx)).ToArray();
                }

                result.Add(new RouteSegment
                {
                    Sequence = sequence++,
                    LengthMeters = subLength,
                    ProviderSegmentTimeSeconds = subDuration,
                    OsmWayId = segment.OsmWayId,
                    RoadType = segment.RoadType,
                    SpeedLimitKmh = segment.SpeedLimitKmh,
                    LaneCount = segment.LaneCount,
                    IsRoundabout = i == 0 && segment.IsRoundabout == true,
                    HasTrafficSignal = i == partsCount - 1 && segment.HasTrafficSignal == true,
                    IsIntersection = (i == 0 || i == partsCount - 1) && segment.IsIntersection == true,
                    IsBridge = segment.IsBridge,
                    IsTunnel = segment.IsTunnel,
                    Geometry = subGeometry,
                    NodeIds = segment.NodeIds,
                    MissingData = segment.MissingData
                });
            }
        }

        return result;
    }
}
