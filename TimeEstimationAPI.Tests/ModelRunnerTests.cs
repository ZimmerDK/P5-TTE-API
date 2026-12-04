using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TimeEstimationAPI.Models;
using TimeEstimationAPI.Services;
using Xunit;

[Trait("Category", "Unit")]
public sealed class ModelRunnerTests
{
    [Fact]
    public async Task PredictAsync_returns_prediction_and_model_name_from_service()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                estimated_travel_time_seconds = 487.0,
                segment_predictions = new double?[] { 67.0, 420.0 },
                model_name = "test-regressor"
            })
        }));
        var runner = CreateRunner(client);

        var result = await runner.PredictAsync(
            new RouteFeatureVector
            {
                SegmentFeatures =
                [
                    new Dictionary<string, object?> { ["length_m"] = 69 },
                    new Dictionary<string, object?> { ["length_m"] = 67 }
                ]
            },
            CancellationToken.None);

        Assert.Equal(487.0, result.ModelRouteTimeSeconds);
        Assert.Equal([67.0, 420.0], result.ModelSegmentTimes);
        Assert.Equal("test-regressor", result.ModelName);
    }

    [Fact]
    public async Task PredictAsync_sends_departure_instant_and_segment_time_zones()
    {
        string? requestBody = null;
        using var client = new HttpClient(new StubHandler(request =>
        {
            requestBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    estimated_travel_time_seconds = 67.0,
                    segment_predictions = new double?[] { 67.0 },
                    model_name = "test-regressor"
                })
            };
        }));
        var runner = CreateRunner(client);
        var departureTime = new DateTimeOffset(2027, 1, 31, 15, 30, 0, TimeSpan.FromHours(1));

        await runner.PredictAsync(
            new RouteFeatureVector
            {
                SegmentFeatures = [new Dictionary<string, object?> { ["length_m"] = 67 }],
                DepartureTime = departureTime,
                SegmentTimeZoneIds = ["Europe/Copenhagen"]
            },
            CancellationToken.None);

        using var document = JsonDocument.Parse(requestBody!);
        Assert.Equal(departureTime, document.RootElement.GetProperty("departureTime").GetDateTimeOffset());
        Assert.Equal("Europe/Copenhagen",
            document.RootElement.GetProperty("segmentTimeZoneIds")[0].GetString());
    }

    [Fact]
    public async Task PredictAsync_maps_non_success_response_to_model_service_error()
    {
        using var client = new HttpClient(new StubHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
            {
                Content = new StringContent("invalid model input")
            }));
        var runner = CreateRunner(client);

        var exception = await Assert.ThrowsAsync<ModelServiceUnavailableException>(() =>
            runner.PredictAsync(new RouteFeatureVector(), CancellationToken.None));

        Assert.Contains("returned HTTP 422", exception.Message);
    }

    [Fact]
    public async Task PredictAsync_maps_invalid_json_to_model_service_error()
    {
        using var client = new HttpClient(new StubHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{not-json")
            }));
        var runner = CreateRunner(client);

        var exception = await Assert.ThrowsAsync<ModelServiceUnavailableException>(() =>
            runner.PredictAsync(new RouteFeatureVector(), CancellationToken.None));

        Assert.Contains("invalid prediction response", exception.Message);
    }

    [Fact]
    public async Task PredictAsync_maps_timeout_to_model_service_error()
    {
        using var client = new HttpClient(new StubHandler(_ =>
            throw new TaskCanceledException("simulated timeout")));
        var runner = CreateRunner(client);

        var exception = await Assert.ThrowsAsync<ModelServiceUnavailableException>(() =>
            runner.PredictAsync(new RouteFeatureVector(), CancellationToken.None));

        Assert.Contains("timed out", exception.Message);
    }

    [Fact]
    public void RouteRequest_reads_per_request_google_opt_out()
    {
        var request = JsonSerializer.Deserialize<RouteRequest>(
            """{"source":"A","destination":"B","useGoogleMaps":false}""");

        Assert.NotNull(request);
        Assert.False(request!.UseGoogleMaps);
    }

    [Fact]
    public void FeatureTransformer_maps_date_time_and_road_types()
    {
        var departure = new DateTimeOffset(2027, 1, 31, 14, 30, 0, TimeSpan.FromHours(1));
        var expectedLocal = departure.ToLocalTime();
        var route = new UnifiedRoute
        {
            Source = "A",
            Destination = "B",
            DepartureTime = departure,
            Segments =
            [
                new RouteSegment
                {
                    Sequence = 0,
                    LengthMeters = 2000,
                    RoadType = "motorway_link",
                    SpeedLimitKmh = 110,
                    LaneCount = 3
                }
            ]
        };

        var vector = new FeatureTransformer().Transform(route);
        var features = Assert.Single(vector.SegmentFeatures);

        Assert.Equal(1, features["is_link"]);
        Assert.Equal(0, features["road_class_id"]);
        Assert.Equal(expectedLocal.Month, features["month_enter_time"]);
        Assert.Equal(expectedLocal.Hour, features["hour_enter_time"]);
        Assert.Equal(expectedLocal.Minute, features["minute_enter_time"]);
        Assert.Equal(expectedLocal.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 1 : 0, features["weekend_enter_time"]);
    }

    [Fact]
    public void FeatureTransformer_uses_each_segments_time_zone_for_time_features()
    {
        var departure = new DateTimeOffset(2027, 1, 31, 14, 30, 0, TimeSpan.FromHours(1));
        var route = new UnifiedRoute
        {
            Source = "A",
            Destination = "B",
            DepartureTime = departure,
            TimeZoneId = "Europe/Copenhagen",
            Segments =
            [
                new RouteSegment { Sequence = 1, TimeZoneId = "America/Chicago" },
                new RouteSegment { Sequence = 0, TimeZoneId = "Europe/Copenhagen" }
            ]
        };

        var vector = new FeatureTransformer().Transform(route);
        var segments = vector.SegmentFeatures.ToArray();

        Assert.Equal(14, segments[0]["hour_enter_time"]);
        Assert.Equal(7, segments[1]["hour_enter_time"]);
        Assert.Equal(31, segments[1]["dayOfMonth_enter_time"]);
        Assert.Equal("Europe/Copenhagen", vector.SegmentTimeZoneIds[0]);
        Assert.Equal("America/Chicago", vector.SegmentTimeZoneIds[1]);
    }

    private static PythonModelRunner CreateRunner(HttpClient client) =>
        new(
            client,
            Options.Create(new RouteModelOptions
            {
                PythonServiceUrl = "https://ml.test",
                PythonServiceTimeoutSeconds = 6
            }),
            NullLogger<PythonModelRunner>.Instance);

    private sealed class StubHandler(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
