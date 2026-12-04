using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using TimeEstimationAPI.Models;
using TimeEstimationAPI.Services;
using Xunit;

[Trait("Category", "Integration")]
public sealed class ApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    private readonly WebApplicationFactory<Program> _factory;

    public ApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
        _client = CreateClient(new TestModelRunner());
    }

    private HttpClient CreateClient(ITravelTimeModelRunner modelRunner) =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ITravelTimeModelRunner>();
                services.AddSingleton(modelRunner);
            });
        }).CreateClient();

    [Fact]
    public async Task Health_returns_ok()
    {
        var response = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", document.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Estimate_counts_waypoints_from_request()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/estimate", new
        {
            source = "A",
            destination = "B",
            via = new[] { "C", "D" },
            timeZoneId = "Europe/Copenhagen",
            departureTime = "2027-01-31T14:30:00+01:00",
        });

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, document.RootElement.GetProperty("features").GetProperty("viaCount").GetInt32());
        Assert.True(document.RootElement.GetProperty("route").GetProperty("segments").GetArrayLength() >= 3);
    }

    [Fact]
    public async Task Estimate_returns_unified_route_and_model_estimate()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/estimate", new
        {
            source = "Stockholm",
            destination = "Gothenburg",
            via = Array.Empty<string>(),
            timeZoneId = "Europe/Stockholm",
            departureTime = "2027-01-31T14:30:00+01:00",
        });

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.True(root.GetProperty("modelRouteTimeSeconds").GetDouble() > 0);
        Assert.Equal("Stockholm", root.GetProperty("route").GetProperty("source").GetString());
        Assert.Equal("development-stub", root.GetProperty("route")
            .GetProperty("providerData")[0].GetProperty("provider").GetString());
        Assert.True(root.GetProperty("route").GetProperty("segments").GetArrayLength() > 0);
        Assert.Contains("providerRouteTimeSeconds", root.GetProperty("features")
            .GetProperty("missingDataFields").EnumerateArray().Select(value => value.GetString()));
    }

    [Fact]
    public async Task Estimate_rejects_missing_endpoints()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/estimate", new
        {
            source = "",
            destination = "",
            via = Array.Empty<string>(),
            departureTime = "2027-01-31T14:30:00+01:00",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void RouteRequest_reads_per_request_google_opt_out()
    {
        var request = JsonSerializer.Deserialize<RouteRequest>(
            """{"source":"A","destination":"B","useGoogleMaps":false}""");

        Assert.NotNull(request);
        Assert.False(request!.UseGoogleMaps);
        Assert.Null(request.DepartureTime);
    }

    [Fact]
    public async Task Estimate_accepts_an_ordered_segment_route()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/estimate", new
        {
            segments = new[]
            {
                new
                {
                    lengthMeters = 1000,
                    speedLimitKmh = 50,
                    laneCount = 2,
                    isRoundabout = false,
                    hasTrafficSignal = true,
                    isIntersection = true
                },
                new
                {
                    lengthMeters = 500,
                    speedLimitKmh = 30,
                    laneCount = 1,
                    isRoundabout = true,
                    hasTrafficSignal = false,
                    isIntersection = true
                }
            },
            timeZoneId = "Europe/Copenhagen",
            departureTime = "2027-01-31T14:30:00+01:00",
        });

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("route").GetProperty("segments").GetArrayLength());
        Assert.All(root.GetProperty("route").GetProperty("segments").EnumerateArray(),
            segment => Assert.Equal(1, segment.GetProperty("modelSegmentTimeSeconds").GetDouble()));
        Assert.Equal(2, root.GetProperty("modelRouteTimeSeconds").GetDouble());
    }

    [Fact]
    public async Task Provider_data_returns_route_without_model_prediction()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/provider-data", new
        {
            source = "Stockholm",
            destination = "Gothenburg",
            via = Array.Empty<string>(),
            timeZoneId = "Europe/Stockholm",
            departureTime = "2027-01-31T14:30:00+01:00",
        });

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.True(root.GetProperty("segments").GetArrayLength() > 0);
        Assert.False(root.TryGetProperty("modelRouteTimeSeconds", out _));
    }

    [Fact]
    public async Task Model_estimate_accepts_explicit_segments_without_provider_routing()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = new[]
            {
                new
                {
                    lengthMeters = 1000,
                    roadType = "residential",
                    speedLimitKmh = 50,
                    laneCount = 2,
                    isRoundabout = false,
                    hasTrafficSignal = true,
                    isIntersection = true,
                    isBridge = false,
                    isTunnel = false
                }
            },
            timeZoneId = "Europe/Copenhagen",
            departureTime = "2027-01-31T14:30:00+01:00",
        });

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.True(root.GetProperty("modelRouteTimeSeconds").GetDouble() > 0);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("providerRouteTimeSeconds").ValueKind);
    }

    [Fact]
    public async Task Model_estimate_returns_segment_entry_times_from_final_sequential_predictions()
    {
        var departure = new DateTimeOffset(2027, 1, 31, 23, 59, 0, TimeSpan.FromHours(1));
        var runner = new TestModelRunner([67, 420], 487);
        using var client = CreateClient(runner);
        var response = await client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = new[]
            {
                new { lengthMeters = 1000 },
                new { lengthMeters = 500 }
            },
            timeZoneId = "Europe/Copenhagen",
            departureTime = departure
        });

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var segments = document.RootElement.GetProperty("route").GetProperty("segments");

        Assert.Equal(departure, segments[0].GetProperty("enterTime").GetDateTimeOffset());
        Assert.Equal(departure.AddSeconds(67), segments[1].GetProperty("enterTime").GetDateTimeOffset());
        Assert.Equal(1, runner.PredictionCalls);
    }

    [Fact]
    public async Task Model_estimate_interprets_departure_clock_in_origin_time_zone()
    {
        var runner = new TestModelRunner([67], 67);
        using var client = CreateClient(runner);
        var response = await client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = new[] { new { lengthMeters = 1000 } },
            timeZoneId = "Europe/Copenhagen",
            departureTime = "2027-01-31T16:30:00+09:00"
        });

        response.EnsureSuccessStatusCode();
        Assert.NotNull(runner.LastFeatureVector);
        Assert.Equal(new DateTimeOffset(2027, 1, 31, 16, 30, 0, TimeSpan.FromHours(1)),
            runner.LastFeatureVector!.DepartureTime);
        Assert.Equal(16, runner.LastFeatureVector.SegmentFeatures[0]["hour_enter_time"]);
    }

    [Fact]
    public async Task Model_estimate_resolves_origin_time_zone_from_segment_geometry()
    {
        var runner = new TestModelRunner([67], 67);
        using var client = CreateClient(runner);
        var response = await client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = new[]
            {
                new
                {
                    lengthMeters = 1000,
                    geometry = new[] { new { longitude = -97.7431, latitude = 30.2672 } }
                }
            },
            departureTime = "2027-01-31T16:30:00+09:00"
        });

        response.EnsureSuccessStatusCode();
        Assert.NotNull(runner.LastFeatureVector);
        Assert.Equal(new DateTimeOffset(2027, 1, 31, 16, 30, 0, TimeSpan.FromHours(-6)),
            runner.LastFeatureVector!.DepartureTime);
        Assert.Equal("America/Chicago", runner.LastFeatureVector.SegmentTimeZoneIds[0]);
        Assert.Equal(16, runner.LastFeatureVector.SegmentFeatures[0]["hour_enter_time"]);
    }

    [Fact]
    public async Task Model_estimate_requires_a_time_zone_when_model_only_segments_have_no_geometry()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = new[] { new { lengthMeters = 1000 } }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("timeZoneId is required", document.RootElement.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("2027-03-28T02:30:00+01:00")]
    [InlineData("2027-10-31T02:30:00+02:00")]
    public async Task Model_estimate_rejects_nonexistent_or_ambiguous_origin_departure_times(string departureTime)
    {
        var response = await _client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = new[] { new { lengthMeters = 1000 } },
            timeZoneId = "Europe/Copenhagen",
            departureTime
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("daylight-saving transition", document.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void GeocodingService_generates_correct_fallback_candidates()
    {
        var service = new GeocodingService(new HttpClient(), NullLogger<GeocodingService>.Instance);

        var candidates1 = service.GenerateCandidateQueries("Salling Aarhus, Søndergade 27, 8000 Aarhus");
        Assert.Equal("Salling Aarhus, Søndergade 27, 8000 Aarhus", candidates1[0]);
        Assert.Contains("Søndergade 27, 8000 Aarhus", candidates1);
        Assert.True(
            Array.IndexOf(candidates1.ToArray(), "Søndergade 27, 8000 Aarhus")
            < Array.IndexOf(candidates1.ToArray(), "Salling Aarhus, Søndergade 27"));
        Assert.Contains("Salling Aarhus, 8000 Aarhus", candidates1);
        Assert.DoesNotContain("8000 Aarhus", candidates1);

        var candidates2 = service.GenerateCandidateQueries("Lynge Kirke, Lynge Bygade 18B, 3540 Lynge");
        Assert.Equal("Lynge Kirke, Lynge Bygade 18B, 3540 Lynge", candidates2[0]);
        Assert.Contains("Lynge Bygade 18B, 3540 Lynge", candidates2);
        Assert.Contains("Lynge Kirke, 3540 Lynge", candidates2);
        Assert.DoesNotContain("3540 Lynge", candidates2);

        var candidates3 = service.GenerateCandidateQueries("Colosseum, Piazza del Colosseo 1, 00184 Roma RM, Italy");
        Assert.Equal("Colosseum, Piazza del Colosseo 1, 00184 Roma RM, Italy", candidates3[0]);
        Assert.Contains("Piazza del Colosseo 1, 00184 Roma RM, Italy", candidates3);

        // Address with floor/unit specifier (4.tv) and country
        var candidates4 = service.GenerateCandidateQueries("Thulevej 44, 4.tv, 9210 Aalborg SØ, Denmark");
        Assert.Equal("Thulevej 44, 4.tv, 9210 Aalborg SØ, Denmark", candidates4[0]);
        Assert.Contains("Thulevej 44, 9210 Aalborg SØ, Denmark", candidates4);
        Assert.Contains("Thulevej 44 4.tv, 9210 Aalborg SØ, Denmark", candidates4);
        Assert.Contains("Thulevej 44, 9210 Aalborg SØ", candidates4);
        // Must NOT drop street name to fall back to postal code, city, or country
        Assert.DoesNotContain("9210 Aalborg SØ, Denmark", candidates4);
        Assert.DoesNotContain("9210 Aalborg SØ", candidates4);
        Assert.DoesNotContain("Denmark", candidates4);

        // US address with suite and country
        var candidates5 = service.GenerateCandidateQueries("100 Main Street, Apt 4B, New York, NY 10001, USA");
        Assert.Contains("100 Main Street, New York, NY 10001, USA", candidates5);
        Assert.DoesNotContain("New York, NY 10001, USA", candidates5);
        Assert.DoesNotContain("USA", candidates5);
    }

    [Fact]
    public async Task Model_estimate_rejects_an_empty_segment_list()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = Array.Empty<object>(),
            departureTime = "2027-01-31T14:30:00+01:00"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Invalid request", document.RootElement.GetProperty("title").GetString());
        Assert.Contains("At least one segment", document.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Model_estimate_rejects_null_segments()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/routes/model-only",
            new { segments = (object?)null });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Estimate_treats_null_segments_as_an_empty_route_input()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/estimate", new
        {
            source = "A",
            destination = "B",
            segments = (object?)null,
            timeZoneId = "Etc/UTC"
        });

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("development-stub",
            document.RootElement.GetProperty("route").GetProperty("providerData")[0]
                .GetProperty("provider").GetString());
    }

    [Fact]
    public async Task Model_estimate_returns_bad_gateway_when_model_returns_wrong_segment_count()
    {
        using var client = CreateClient(new TestModelRunner([1], 1));
        var response = await client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = new[]
            {
                new { lengthMeters = 1000 },
                new { lengthMeters = 500 }
            },
            timeZoneId = "Europe/Copenhagen"
        });

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Model service unavailable", document.RootElement.GetProperty("title").GetString());
        Assert.Equal(
            "The Python model service could not be reached or returned an invalid response.",
            document.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Model_estimate_returns_bad_gateway_when_model_returns_missing_segment_prediction()
    {
        using var client = CreateClient(new TestModelRunner([null], 0));
        var response = await client.PostAsJsonAsync("/api/routes/model-only", new
        {
            segments = new[] { new { lengthMeters = 1000 } },
            timeZoneId = "Europe/Copenhagen"
        });

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Model service unavailable", document.RootElement.GetProperty("title").GetString());
        Assert.Equal(
            "The Python model service could not be reached or returned an invalid response.",
            document.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Estimate_removes_blank_via_locations_before_processing()
    {
        var response = await _client.PostAsJsonAsync("/api/routes/estimate", new
        {
            source = "A",
            destination = "B",
            via = new[] { "", "C", "  " },
            timeZoneId = "Europe/Copenhagen",
            departureTime = "2027-01-31T14:30:00+01:00"
        });

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, document.RootElement.GetProperty("features").GetProperty("viaCount").GetInt32());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Response_rounds_time_values_but_preserves_distance_precision_and_route_level_google_comparison()
    {
        var response = new RouteResponse
        {
            ModelRouteTimeSeconds = 34.00356789,
            ProviderRouteTimeSeconds = 5463.36625678,
            RouteDistanceM = 67.12345678,
            GoogleComparison = new GoogleComparison
            {
                GoogleDistanceMeters = 420.12345678,
                GoogleRouteTimeSeconds = 69.12345678,
                GoogleVsModelDeltaSeconds = -6.78901234,
                GoogleVsProviderDeltaSeconds = 1.23456789,
                GoogleRouteTimeNoTrafficSeconds = 67.12345678
            },
            Route = new UnifiedRoute
            {
                Source = "A",
                Destination = "B",
                DistanceMeters = 67.12345678,
                ProviderRouteTimeSeconds = 5463.36625678,
                Segments =
                [
                    new RouteSegment
                    {
                        Sequence = 0,
                        LengthMeters = 67.12345678,
                        ProviderSegmentTimeSeconds = 34.00356789,
                        ModelSegmentTimeSeconds = 69.12345678
                    }
                ],
                ProviderData =
                [
                    new RouteProviderData
                    {
                        Provider = "OSRM",
                        DistanceMeters = 67.12345678,
                        ProviderRouteTimeSeconds = 5463.36625678,
                        StaticRouteTimeSeconds = 420.12345678,
                        IsAvailable = true
                    }
                ]
            }
        };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(response, options));
        var root = document.RootElement;
        var route = root.GetProperty("route");
        var google = root.GetProperty("googleComparison");

        Assert.Equal("34.00357", root.GetProperty("modelRouteTimeSeconds").GetRawText());
        Assert.Equal("5463.36626", root.GetProperty("providerRouteTimeSeconds").GetRawText());
        Assert.Equal("67.12345678", root.GetProperty("routeDistanceM").GetRawText());
        Assert.Equal("69.12346", google.GetProperty("googleRouteTimeSeconds").GetRawText());
        Assert.Equal("-6.78901", google.GetProperty("googleVsModelDeltaSeconds").GetRawText());
        Assert.Equal(
            "34.00357",
            route.GetProperty("segments")[0].GetProperty("providerSegmentTimeSeconds").GetRawText());
        Assert.Equal(
            "69.12346",
            route.GetProperty("segments")[0].GetProperty("modelSegmentTimeSeconds").GetRawText());
        Assert.Equal(
            "5463.36626",
            route.GetProperty("providerData")[0].GetProperty("providerRouteTimeSeconds").GetRawText());
        Assert.Equal(
            "67.12345678",
            route.GetProperty("segments")[0].GetProperty("lengthMeters").GetRawText());
        Assert.False(root.TryGetProperty("googleFullRouteData", out _));
        Assert.False(google.TryGetProperty("segments", out _));
    }

    private sealed class TestModelRunner(
        IReadOnlyList<double?>? segmentTimes = null,
        double? routeTime = null) : ITravelTimeModelRunner
    {
        public int PredictionCalls { get; private set; }
        public RouteFeatureVector? LastFeatureVector { get; private set; }

        public Task<ModelPrediction> PredictAsync(
            RouteFeatureVector featureVector,
            CancellationToken cancellationToken)
        {
            PredictionCalls++;
            LastFeatureVector = featureVector;
            return Task.FromResult(new ModelPrediction(
                routeTime ?? featureVector.Sequence.Length,
                segmentTimes ?? Enumerable.Repeat<double?>(1, featureVector.Sequence.Length).ToArray(),
                "test-model"));
        }
    }
}
