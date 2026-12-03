using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TimeEstimationAPI.Models;
using TimeEstimationAPI.Services;
using Xunit;

[Trait("Category", "Provider")]
[Trait("Category", "Integration")]
[Trait("Category", "Live")]
public sealed class LiveProviderTests
{
    [Fact]
    public async Task Public_osrm_returns_a_route_for_known_coordinates()
    {
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "TimeEstimationAPI.LiveTests/1.0 (local opt-in)");
        var service = new OsrmService(
            client,
            Options.Create(new OsmOptions
            {
                RoutingUrl = "https://router.project-osrm.org/route/v1/driving"
            }),
            new FixedGeocodingService(
                new RoutePoint(10.2039, 56.1629),
                new RoutePoint(10.2039, 56.1700)));

        var result = await service.GetRouteMetadataAsync("synthetic source", "synthetic destination", null);

        Assert.True(result.DistanceMeters > 0);
        Assert.True(result.ProviderRouteTimeSeconds > 0);
        Assert.NotEmpty(result.Segments);
    }

    [Fact]
    public async Task Public_nominatim_returns_coordinates_for_a_known_place()
    {
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TimeEstimationAPI.Tests/1.0 (local opt-in)");
        var service = new GeocodingService(client, NullLogger<GeocodingService>.Instance);

        var point = await service.GeocodeAsync(
            "https://nominatim.openstreetmap.org/search",
            "Aalborg, Denmark");

        Assert.InRange(point.Latitude, 57.0, 57.1);
        Assert.InRange(point.Longitude, 9.7, 10.2);
    }

    [GoogleRoutesFact]
    public async Task Google_routes_api_returns_route_data_for_Aalborg_route()
    {
        var configuration = GoogleRoutesTestConfiguration.Build();
        var apiKey = configuration["GoogleMaps:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("The Google Routes live-test key disappeared after test discovery.");

        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        var departureTime = DateTimeOffset.UtcNow.AddDays(1);
        var service = new GoogleRoutesService(
            client,
            Options.Create(new GoogleMapsOptions
            {
                Enabled = true,
                ApiKey = apiKey,
                RoutesUrl = configuration["GoogleMaps:RoutesUrl"]
                    ?? "https://routes.googleapis.com/directions/v2:computeRoutes"
            }),
            Options.Create(new OsmOptions()),
            new FixedGeocodingService(
                new RoutePoint(9.9460390, 57.0213570),
                new RoutePoint(9.9578180, 57.0283500)));

        var result = await service.GetRouteMetadataAsync(
            "Thulevej 44, 4.tv, 9210 Aalborg SØ, Denmark",
            "Gallery Hair, Hadsundvej 140A, 9000 Aalborg, Denmark",
            ["Circle K, Hadsundvej 212, 9220 Aalborg, Denmark"],
            resolvedLocations:
            [
                new RoutePoint(9.9460390, 57.0213570),
                new RoutePoint(9.9673010, 57.0203030),
                new RoutePoint(9.9578180, 57.0283500)
            ],
            departureTime: departureTime);

        Assert.Equal("Google Routes", result.Provider);
        Assert.True(result.DistanceMeters > 0);
        Assert.True(result.ProviderRouteTimeSeconds > 0);
        Assert.True(result.StaticRouteTimeSeconds > 0);
        Assert.NotEmpty(result.Segments);
        Assert.All(result.Segments, segment =>
        {
            Assert.True(segment.LengthMeters > 0);
            Assert.True(segment.ProviderSegmentTimeSeconds > 0);
        });
    }

    private sealed class FixedGeocodingService(
        RoutePoint source,
        RoutePoint destination) : IGeocodingService
    {
        public Task<RoutePoint> GeocodeAsync(
            string geocodingUrl,
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(query == "synthetic source" ? source : destination);

        public IReadOnlyList<string> GenerateCandidateQueries(string rawQuery) => [rawQuery];
    }
}
