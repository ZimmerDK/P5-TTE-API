using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TimeEstimationAPI.Models;
using TimeEstimationAPI.Services;
using Xunit;

[Trait("Category", "Provider")]
[Trait("Category", "Unit")]
public sealed class ProviderTests
{
    // Makes sure we can turn a normal OSRM response into the route data we use.
    [Fact]
    public async Task OsrmService_parses_steps_and_intersections()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            JsonResponse("""
            {
              "routes": [{
                "distance": 150.5, "duration": 30,
                "legs": [{
                  "steps": [{
                    "distance": 100, "duration": 20,
                    "geometry": {"coordinates": [[10.0, 55.0], [10.001, 55.001]]},
                    "intersections": [{"location": [10.0, 55.0], "lanes": [1, 2], "traffic_signal": true}],
                    "maneuver": {"type": "depart"}
                  }, {
                    "distance": 50.5, "duration": 10,
                    "geometry": {"coordinates": [[10.001, 55.001], [10.002, 55.002]]},
                    "intersections": [{"location": [10.001, 55.001]}],
                    "maneuver": {"type": "roundabout"}
                  }]
                }]
              }]
            }
            """)));
        var service = new OsrmService(
            httpClient,
            Options.Create(new OsmOptions { RoutingUrl = "https://osrm.test/route/v1/driving" }),
            new StubGeocodingService());

        var result = await service.GetRouteMetadataAsync("A", "B", null);

        Assert.Equal(150.5, result.DistanceMeters);
        Assert.Equal(30, result.ProviderRouteTimeSeconds);
        Assert.Equal(2, result.Segments.Count);
        Assert.Equal(2, result.Segments[0].LaneCount);
        Assert.True(result.Segments[0].HasTrafficSignal);
        Assert.True(result.Segments[1].IsRoundabout);
        Assert.Equal(2, result.Segments[0].Geometry.Count);
    }

    [Fact]
    public async Task OsrmService_includes_ordered_via_points_in_route_request()
    {
        HttpRequestMessage? capturedRequest = null;
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            capturedRequest = request;
            return JsonResponse("""
            {
              "routes": [{
                "distance": 300, "duration": 60,
                "legs": [{"steps": []}, {"steps": []}]
              }]
            }
            """);
        }));
        var service = new OsrmService(
            httpClient,
            Options.Create(new OsmOptions { RoutingUrl = "https://osrm.test/route/v1/driving" }),
            new MappingGeocodingService(new Dictionary<string, RoutePoint>
            {
                ["source"] = new(10, 55),
                ["via-1"] = new(10.1, 55.1),
                ["via-2"] = new(10.2, 55.2),
                ["destination"] = new(10.3, 55.3)
            }));

        await service.GetRouteMetadataAsync(
            "source", "destination", ["via-1", "via-2"]);

        Assert.NotNull(capturedRequest);
        Assert.Contains(
            "/10,55;10.1,55.1;10.2,55.2;10.3,55.3?",
            capturedRequest!.RequestUri!.ToString());
    }

    [Fact]
    public async Task GeocodingService_skips_empty_results_without_json_element_error()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            JsonResponse("[]")));
        var service = new GeocodingService(
            httpClient,
            NullLogger<GeocodingService>.Instance);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.GeocodeAsync(
                "https://nominatim.test/search",
                "unknown place"));

        Assert.Contains("unknown place", exception.Message);
    }

    [Fact]
    public async Task GeocodingService_reads_numeric_coordinates()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            JsonResponse("""[{"lon":10.1,"lat":55.2}]""")));
        var service = new GeocodingService(
            httpClient,
            NullLogger<GeocodingService>.Instance);

        var point = await service.GeocodeAsync(
            "https://nominatim.test/search",
            "numeric place");

        Assert.Equal(new RoutePoint(10.1, 55.2), point);
    }

    [Fact]
    public async Task GeocodingService_rejects_malformed_json()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{not-json")
            }));
        var service = new GeocodingService(
            httpClient,
            NullLogger<GeocodingService>.Instance);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GeocodeAsync("https://nominatim.test/search", "malformed place"));

        Assert.Contains("malformed place", exception.Message);
    }

    [Fact]
    public async Task OsrmService_reports_http_failures()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var service = new OsrmService(
            httpClient,
            Options.Create(new OsmOptions { RoutingUrl = "https://osrm.test/route/v1/driving" }),
            new StubGeocodingService());

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.GetRouteMetadataAsync("A", "B", null));
    }

    [Fact]
    public async Task OsrmService_rejects_a_response_without_routes()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            JsonResponse("""{"routes": []}""")));
        var service = new OsrmService(
            httpClient,
            Options.Create(new OsmOptions { RoutingUrl = "https://osrm.test/route/v1/driving" }),
            new StubGeocodingService());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetRouteMetadataAsync("A", "B", null));

        Assert.Contains("no routes", exception.Message);
    }

    [Fact]
    public async Task OsrmService_propagates_request_cancellation()
    {
        using var httpClient = new HttpClient(new CancellationAwareHandler());
        var service = new OsrmService(
            httpClient,
            Options.Create(new OsmOptions { RoutingUrl = "https://osrm.test/route/v1/driving" }),
            new StubGeocodingService());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetRouteMetadataAsync("A", "B", null, cancellation.Token));
    }

    [Fact]
    public async Task OsrmService_reports_invalid_non_empty_via_location()
    {
        var service = new OsrmService(
            new HttpClient(new StubHttpMessageHandler(_ =>
                throw new InvalidOperationException("The route request should not be sent."))),
            Options.Create(new OsmOptions { RoutingUrl = "https://osrm.test/route/v1/driving" }),
            new FailingGeocodingService("bad via"));

        var exception = await Assert.ThrowsAsync<InvalidViaLocationException>(
            () => service.GetRouteMetadataAsync("source", "destination", ["bad via"]));

        Assert.Contains("bad via", exception.Message);
    }

    [Fact]
    public async Task GoogleRoutesService_sends_ordered_via_points_and_parses_recorded_route()
    {
        HttpRequestMessage? capturedRequest = null;
        string? capturedBody = null;
        var departureTime = DateTimeOffset.UtcNow.AddDays(1);
        var fixturePath = Path.Combine(
            AppContext.BaseDirectory,
            "TestData",
            "google-routes-response.json");
        var fixtureResponse = await File.ReadAllTextAsync(fixturePath);
        var apiKey = Guid.NewGuid().ToString("N");
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            capturedRequest = request;
            capturedBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse(fixtureResponse);
        }));
        var service = new GoogleRoutesService(
            httpClient,
            Options.Create(new GoogleMapsOptions
            {
                Enabled = true,
                ApiKey = apiKey
            }),
            Options.Create(new OsmOptions
            {
                GeocodingUrl = "https://nominatim.test/search"
            }),
            new MappingGeocodingService(new Dictionary<string, RoutePoint>
            {
                ["Thulevej 44, 4.tv, 9210 Aalborg SØ, Denmark"] = new(9.9460390, 57.0213570),
                ["Circle K, Hadsundvej 212, 9220 Aalborg, Denmark"] = new(9.9673010, 57.0203030),
                ["Gallery Hair, Hadsundvej 140A, 9000 Aalborg, Denmark"] = new(9.9578180, 57.0283500)
            }));

        var result = await service.GetRouteMetadataAsync(
            "Thulevej 44, 4.tv, 9210 Aalborg SØ, Denmark",
            "Gallery Hair, Hadsundvej 140A, 9000 Aalborg, Denmark",
            ["Circle K, Hadsundvej 212, 9220 Aalborg, Denmark"],
            departureTime: departureTime);

        Assert.Equal(2988, result.DistanceMeters);
        Assert.Equal(614, result.ProviderRouteTimeSeconds);
        Assert.Equal(606, result.StaticRouteTimeSeconds);
        var segment = Assert.Single(result.Segments);
        Assert.Equal(2989, segment.LengthMeters);
        Assert.Equal(614, segment.ProviderSegmentTimeSeconds);
        Assert.NotNull(capturedRequest);
        Assert.Equal(HttpMethod.Post, capturedRequest!.Method);
        Assert.Equal("https://routes.googleapis.com/directions/v2:computeRoutes", capturedRequest.RequestUri!.ToString());
        Assert.Equal(apiKey, capturedRequest.Headers.GetValues("X-Goog-Api-Key").Single());
        var fieldMask = capturedRequest.Headers.GetValues("X-Goog-FieldMask").Single();
        Assert.Contains("routes.staticDuration", fieldMask);
        Assert.DoesNotContain("navigationInstruction", fieldMask);
        Assert.DoesNotContain("travelAdvisory", fieldMask);
        using var requestDocument = System.Text.Json.JsonDocument.Parse(capturedBody!);
        var requestRoot = requestDocument.RootElement;
        Assert.Equal("DRIVE", requestRoot.GetProperty("travelMode").GetString());
        Assert.Equal("TRAFFIC_AWARE", requestRoot.GetProperty("routingPreference").GetString());
        Assert.Equal(departureTime, requestRoot.GetProperty("departureTime").GetDateTimeOffset());
        var origin = requestRoot.GetProperty("origin").GetProperty("location").GetProperty("latLng");
        Assert.Equal(57.0213570, origin.GetProperty("latitude").GetDouble());
        Assert.Equal(9.9460390, origin.GetProperty("longitude").GetDouble());
        var destination = requestRoot.GetProperty("destination").GetProperty("location").GetProperty("latLng");
        Assert.Equal(57.0283500, destination.GetProperty("latitude").GetDouble());
        Assert.Equal(9.9578180, destination.GetProperty("longitude").GetDouble());
        var via = Assert.Single(requestRoot.GetProperty("intermediates").EnumerateArray());
        Assert.True(via.GetProperty("via").GetBoolean());
        var viaLocation = via.GetProperty("location").GetProperty("latLng");
        Assert.Equal(57.0203030, viaLocation.GetProperty("latitude").GetDouble());
        Assert.Equal(9.9673010, viaLocation.GetProperty("longitude").GetDouble());
    }

    [Fact]
    public async Task GoogleRoutesService_throws_when_api_key_is_missing()
    {
        var service = new GoogleRoutesService(
            new HttpClient(),
            Options.Create(new GoogleMapsOptions { Enabled = true, ApiKey = "" }),
            Options.Create(new OsmOptions()),
            new StubGeocodingService());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetRouteMetadataAsync("A", "B", null));

        Assert.Contains("ApiKey is not configured", exception.Message);
    }

    [Fact]
    public async Task GoogleRoutesService_handles_error_responses_from_api()
    {
        var apiKey = Guid.NewGuid().ToString("N");
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("API Key Invalid")
            }));

        var service = new GoogleRoutesService(
            httpClient,
            Options.Create(new GoogleMapsOptions { Enabled = true, ApiKey = apiKey }),
            Options.Create(new OsmOptions()),
            new StubGeocodingService());

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.GetRouteMetadataAsync("A", "B", null));

        Assert.Contains("401", exception.Message);
    }

    [Fact]
    public async Task GoogleRoutesService_throws_when_response_contains_no_routes()
    {
        string? capturedBody = null;
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            capturedBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("""{"routes":[]}""");
        }));
        var service = new GoogleRoutesService(
            httpClient,
            Options.Create(new GoogleMapsOptions
            {
                Enabled = true,
                ApiKey = Guid.NewGuid().ToString("N")
            }),
            Options.Create(new OsmOptions()),
            new StubGeocodingService());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetRouteMetadataAsync("A", "B", null));

        Assert.Contains("no routes", exception.Message);
        using var requestDocument = System.Text.Json.JsonDocument.Parse(capturedBody!);
        Assert.False(requestDocument.RootElement.TryGetProperty("departureTime", out _));
    }

    [Fact]
    public async Task GoogleRoutesService_rejects_departure_time_in_past()
    {
        var service = new GoogleRoutesService(
            new HttpClient(),
            Options.Create(new GoogleMapsOptions { Enabled = true, ApiKey = Guid.NewGuid().ToString("N") }),
            Options.Create(new OsmOptions()),
            new StubGeocodingService());

        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.GetRouteMetadataAsync(
                "A",
                "B",
                null,
                departureTime: DateTimeOffset.UtcNow.AddDays(-1)));

        Assert.Contains("future departureTime", exception.Message);
    }

    [Fact]
    public async Task GoogleRoutesService_rejects_departure_time_more_than_365_days_ahead()
    {
        var service = new GoogleRoutesService(
            new HttpClient(),
            Options.Create(new GoogleMapsOptions { Enabled = true, ApiKey = Guid.NewGuid().ToString("N") }),
            Options.Create(new OsmOptions()),
            new StubGeocodingService());

        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.GetRouteMetadataAsync(
                "A",
                "B",
                null,
                departureTime: DateTimeOffset.UtcNow.AddDays(366)));

        Assert.Contains("365 days", exception.Message);
    }

    [Fact]
    public async Task TrafficContextEnricher_parses_context_metrics_and_applies_to_segments()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            JsonResponse("""
            {
              "roads": {
                "radii": {
                  "500": { "road_density_km_per_km2": 4.5 }
                }
              },
              "features": {
                "500": {
                  "population_density_people_km2": 1250.0,
                  "built_volume_density_m3_per_m2": 3.2,
                  "built_up_fraction": 0.45
                }
              }
            }
            """)));
        httpClient.BaseAddress = new Uri("https://context.test/");

        var enricher = new TrafficContextEnricher(
            httpClient,
            Options.Create(new ContextOptions
            {
                Enabled = true,
                RadiusMeters = 500,
                FeatureKey = "road_density"
            }),
            NullLogger<TrafficContextEnricher>.Instance);

        var segments = new[]
        {
            new RouteSegment
            {
                Sequence = 0,
                Geometry = [new RoutePoint(10.0, 55.0), new RoutePoint(10.002, 55.002)],
                MissingData = ["density", "speedLimitKmh"]
            }
        };

        var result = await enricher.EnrichAsync(segments, CancellationToken.None);

        var enriched = Assert.Single(result);
        Assert.Equal(4.5, enriched.RoadDensity);
        Assert.Equal(1250.0, enriched.PopulationDensity);
        Assert.Equal(3.2, enriched.BuiltVolumeDensity);
        Assert.Equal(0.45, enriched.BuiltUpFraction);
        Assert.Equal(4.5, enriched.Density);
        Assert.DoesNotContain("density", enriched.MissingData);
        Assert.Contains("speedLimitKmh", enriched.MissingData);
    }

    [Fact]
    public async Task TrafficContextEnricher_falls_back_gracefully_when_context_service_fails()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        httpClient.BaseAddress = new Uri("https://context.test/");

        var enricher = new TrafficContextEnricher(
            httpClient,
            Options.Create(new ContextOptions { Enabled = true }),
            NullLogger<TrafficContextEnricher>.Instance);

        var segments = new[]
        {
            new RouteSegment
            {
                Sequence = 0,
                Geometry = [new RoutePoint(10.0, 55.0)]
            }
        };

        var result = await enricher.EnrichAsync(segments, CancellationToken.None);

        var enriched = Assert.Single(result);
        Assert.Equal(0.0, enriched.Density);
        Assert.Equal(0.0, enriched.RoadDensity);
    }

    [Fact]
    public async Task TrafficContextEnricher_skips_http_call_when_density_already_populated()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            throw new InvalidOperationException("HTTP call should not be made")));
        httpClient.BaseAddress = new Uri("https://context.test/");

        var enricher = new TrafficContextEnricher(
            httpClient,
            Options.Create(new ContextOptions { Enabled = true }),
            NullLogger<TrafficContextEnricher>.Instance);

        var segments = new[]
        {
            new RouteSegment
            {
                Sequence = 0,
                Density = 10.0,
                RoadDensity = 10.0,
                PopulationDensity = 50.0
            }
        };

        var result = await enricher.EnrichAsync(segments, CancellationToken.None);

        var enriched = Assert.Single(result);
        Assert.Equal(10.0, enriched.Density);
    }

    // Checks that useful road details from Overpass get applied to the right segment.
    [Fact]
    public async Task OsmTagEnricher_applies_matching_way_tags()
    {
        HttpRequestMessage? capturedRequest = null;
        string? capturedQuery = null;
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            capturedRequest = request;
            capturedQuery = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("""
            {
              "elements": [{
                "type": "way",
                "id": 12345,
                "geometry": [{"lon": 10.0, "lat": 55.0}, {"lon": 10.001, "lat": 55.001}],
                "tags": {
                  "highway": "primary", "maxspeed": "80",
                  "lanes": "2", "bridge": "yes"
                }
              }]
            }
            """);
        }));
        var service = new OsmTagEnricher(
            httpClient,
            Options.Create(new OsmOptions
            {
                UseOverpass = true,
                OverpassUrl = "https://overpass.test/api/interpreter",
                FallbackOverpassUrl = string.Empty,
                OverpassApiKey = "test-key"
            }),
            NullLogger<OsmTagEnricher>.Instance,
            new MemoryCache(Options.Create(new MemoryCacheOptions())));

        var result = await service.EnrichAsync(
        [
            new RouteSegment
            {
                Sequence = 0,
                Geometry =
                [
                    new RoutePoint(10.0, 55.0),
                    new RoutePoint(10.001, 55.001)
                ],
                LengthMeters = 100,
                MissingData = ["roadType", "speedLimitKmh", "laneCount"]
            }
        ], CancellationToken.None);

        var segment = Assert.Single(result);
        Assert.Equal(12345, segment.OsmWayId);
        Assert.Equal("primary", segment.RoadType);
        Assert.Equal(80, segment.SpeedLimitKmh);
        Assert.Equal(2, segment.LaneCount);
        Assert.True(segment.IsBridge);
        Assert.NotNull(capturedRequest);
        Assert.Equal("https://api.overpass.ch/v1/interpreter", capturedRequest!.RequestUri!.ToString());
        Assert.Equal("test-key", capturedRequest.Headers.GetValues("X-API-Key").Single());
        Assert.Contains("(around:50", WebUtility.UrlDecode(capturedQuery));
    }

    [Fact]
    public async Task OsmTagEnricher_preserves_missing_fields_when_disabled()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            throw new InvalidOperationException("Overpass should not be called when disabled.")));
        var service = new OsmTagEnricher(
            httpClient,
            Options.Create(new OsmOptions { UseOverpass = false }),
            NullLogger<OsmTagEnricher>.Instance,
            new MemoryCache(Options.Create(new MemoryCacheOptions())));
        var segment = new RouteSegment
        {
            Sequence = 0,
            LengthMeters = 100,
            ProviderSegmentTimeSeconds = 10,
            MissingData = ["roadType", "speedLimitKmh", "laneCount"]
        };

        var result = await service.EnrichAsync([segment], CancellationToken.None);

        var enriched = Assert.Single(result);
        Assert.Null(enriched.RoadType);
        Assert.Null(enriched.SpeedLimitKmh);
        Assert.Null(enriched.LaneCount);
        Assert.Contains("roadType", enriched.MissingData);
        Assert.Contains("speedLimitKmh", enriched.MissingData);
        Assert.Contains("laneCount", enriched.MissingData);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void FeatureTransformer_maps_missing_road_type_to_unknown_class()
    {
        var route = new UnifiedRoute
        {
            Source = "A",
            Destination = "B",
            Segments =
            [
                new RouteSegment
                {
                    Sequence = 0,
                    LengthMeters = 100,
                    MissingData = ["roadType", "speedLimitKmh", "laneCount"]
                }
            ],
            MissingData = ["roadType", "speedLimitKmh"]
        };

        var vector = new FeatureTransformer().Transform(route);
        var features = Assert.Single(vector.SegmentFeatures);

        Assert.Equal(7, features["road_class_id"]);
        Assert.Equal(0, features["lanes"]);
        Assert.Equal(0d, features["speed_limit_kmh"]);
        Assert.Equal(0, features["lane_count"]);
        Assert.Equal(1d, vector.Sequence[0][^1]);
    }

    [Fact]
    public async Task TrafficContextEnricher_preserves_radius_specific_context_features_for_model_rows()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            JsonResponse("""
            {
              "roads": {"radii": {
                "100": {
                  "road_density_km_per_km2": 1.5,
                  "intersection_density_per_km2": 2.5,
                  "four_plus_intersection_density_per_km2": 0.5
                },
                "500": {
                  "road_density_km_per_km2": 6.7,
                  "intersection_density_per_km2": 7.7,
                  "four_plus_intersection_density_per_km2": 1.5
                }
              }},
              "features": {
                "100": {
                  "population_density_people_km2": 67,
                  "built_up_fraction": 0.67,
                  "built_volume_density_m3_per_m2": 6.7
                },
                "500": {
                  "population_density_people_km2": 420,
                  "built_up_fraction": 0.42,
                  "built_volume_density_m3_per_m2": 69
                }
              },
              "settlement": {"available": true, "code": 6}
            }
            """)))
        {
            BaseAddress = new Uri("http://context.test/")
        };
        var enricher = new TrafficContextEnricher(
            httpClient,
            Options.Create(new ContextOptions { RadiusMeters = 100 }),
            NullLogger<TrafficContextEnricher>.Instance);
        var enriched = await enricher.EnrichAsync(
            [new RouteSegment
            {
                Sequence = 0,
                Geometry = [new RoutePoint(10, 55)]
            }],
            CancellationToken.None);
        var route = new UnifiedRoute
        {
            Source = "A",
            Destination = "B",
            Segments = enriched
        };
        var features = Assert.Single(new FeatureTransformer().Transform(route).SegmentFeatures);

        Assert.Equal(420d, features["pop_density_500m"]);
        Assert.Equal(0.42d, features["built_up_fraction_500m"]);
        Assert.Equal(69d, features["built_volume_density_500m"]);
        Assert.Equal(6.7d, features["road_density_500m"]);
        Assert.Equal(7.7d, features["intersection_density_500m"]);
        Assert.Equal(1.5d, features["four_plus_intersection_density_500m"]);
        Assert.Equal(6d, features["settlement_code"]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void FeatureTransformer_clamps_out_of_range_segment_values()
    {
        var route = new UnifiedRoute
        {
            Source = "A",
            Destination = "B",
            Segments =
            [
                new RouteSegment
                {
                    Sequence = 0,
                    LengthMeters = -10,
                    SpeedLimitKmh = 200,
                    LaneCount = 20
                }
            ]
        };

        var vector = new FeatureTransformer().Transform(route);
        var features = Assert.Single(vector.SegmentFeatures);

        Assert.Equal(0d, vector.Sequence[0][0]);
        Assert.Equal(1d, vector.Sequence[0][1]);
        Assert.Equal(0d, features["length_m"]);
        Assert.Equal(200d, features["speed_limit_kmh"]);
        Assert.Equal(20, features["lanes"]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void RouteDataCollector_applies_the_extended_limit_only_to_motorways()
    {
        var result = RouteDataCollector.SplitSegments(
        [
            new RouteSegment { Sequence = 0, LengthMeters = 1200, RoadType = "motorway" },
            new RouteSegment { Sequence = 1, LengthMeters = 450, RoadType = "motorway_link" }
        ], maxSegmentLengthMeters: 200, motorwayMaxSegmentLengthMeters: 600);

        Assert.Equal(5, result.Count);
        Assert.All(result.Take(2), segment => Assert.Equal(600, segment.LengthMeters));
        Assert.All(result.Skip(2), segment => Assert.Equal(150, segment.LengthMeters));
    }

    // Long provider segments should get split up, while their total time and length stay the same.
    [Fact]
    [Trait("Category", "Unit")]
    public void RouteDataCollector_splits_long_segments_preserving_duration()
    {
        var result = RouteDataCollector.SplitSegments(
        [
            new RouteSegment
            {
                Sequence = 7,
                LengthMeters = 450,
                ProviderSegmentTimeSeconds = 30,
                RoadType = "primary"
            }
        ], 200);

        Assert.Equal(3, result.Count);
        Assert.Equal([0, 1, 2], result.Select(segment => segment.Sequence));
        Assert.All(result, segment => Assert.Equal(150, segment.LengthMeters));
        Assert.All(result, segment => Assert.Equal(10, segment.ProviderSegmentTimeSeconds));
        Assert.All(result, segment => Assert.Equal("primary", segment.RoadType));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void RouteDataCollector_keeps_a_segment_at_the_maximum_length_unsplit()
    {
        var result = RouteDataCollector.SplitSegments(
        [
            new RouteSegment { LengthMeters = 200, ProviderSegmentTimeSeconds = 12 }
        ], 200);

        var segment = Assert.Single(result);
        Assert.Equal(200, segment.LengthMeters);
        Assert.Equal(12, segment.ProviderSegmentTimeSeconds);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void RouteDataCollector_distributes_just_over_maximum_length_evenly()
    {
        var result = RouteDataCollector.SplitSegments(
        [
            new RouteSegment { LengthMeters = 201, ProviderSegmentTimeSeconds = 12 }
        ], 200);

        Assert.Equal(2, result.Count);
        Assert.All(result, segment => Assert.Equal(100.5, segment.LengthMeters));
        Assert.All(result, segment => Assert.Equal(6, segment.ProviderSegmentTimeSeconds));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void RouteDataCollector_keeps_zero_length_segments_without_splitting()
    {
        var result = RouteDataCollector.SplitSegments(
        [
            new RouteSegment { LengthMeters = 0, ProviderSegmentTimeSeconds = 0 }
        ], 200);

        var segment = Assert.Single(result);
        Assert.Equal(0, segment.LengthMeters);
    }

    private static HttpResponseMessage JsonResponse(string content) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(
                System.Text.Json.JsonSerializer.Deserialize<object>(content)!)
        };

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }

    private sealed class CancellationAwareHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromCanceled<HttpResponseMessage>(cancellationToken);
    }

    private sealed class StubGeocodingService : IGeocodingService
    {
        public Task<RoutePoint> GeocodeAsync(
            string geocodingUrl,
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(query == "A"
                ? new RoutePoint(10, 55)
                : new RoutePoint(10.002, 55.002));

        public IReadOnlyList<string> GenerateCandidateQueries(string rawQuery) => [rawQuery];
    }

    private sealed class MappingGeocodingService(
        IReadOnlyDictionary<string, RoutePoint> points) : IGeocodingService
    {
        public Task<RoutePoint> GeocodeAsync(
            string geocodingUrl,
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(points[query]);

        public IReadOnlyList<string> GenerateCandidateQueries(string rawQuery) => [rawQuery];
    }

    private sealed class FailingGeocodingService(string failingQuery) : IGeocodingService
    {
        public Task<RoutePoint> GeocodeAsync(
            string geocodingUrl,
            string query,
            CancellationToken cancellationToken = default) =>
            query == failingQuery
                ? throw new InvalidOperationException("Location could not be geocoded.")
                : Task.FromResult(new RoutePoint(10, 55));

        public IReadOnlyList<string> GenerateCandidateQueries(string rawQuery) => [rawQuery];
    }
}
