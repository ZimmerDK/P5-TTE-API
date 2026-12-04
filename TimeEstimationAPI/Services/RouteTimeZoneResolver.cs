using GeoTimeZone;
using TimeEstimationAPI.Models;

namespace TimeEstimationAPI.Services;

public sealed class RouteTimeZoneResolver
{
    public string ResolveTimeZoneId(RoutePoint point)
    {
        if (!double.IsFinite(point.Latitude) ||
            point.Latitude is < -90 or > 90 ||
            !double.IsFinite(point.Longitude) ||
            point.Longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(point), "Route coordinates are outside valid latitude/longitude ranges.");
        }

        var timeZoneId = TimeZoneLookup.GetTimeZone(point.Latitude, point.Longitude).Result;
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new InvalidOperationException("No time zone could be resolved for the route coordinates.");

        _ = GetTimeZoneInfo(timeZoneId);
        return timeZoneId;
    }

    public string ValidateTimeZoneId(string timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new ArgumentException("A timeZoneId is required when route coordinates are unavailable.", nameof(timeZoneId));
        if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZoneId, out _))
            throw new ArgumentException($"The timeZoneId '{timeZoneId}' must be an IANA time zone identifier.", nameof(timeZoneId));

        _ = GetTimeZoneInfo(timeZoneId);
        return timeZoneId;
    }

    public DateTimeOffset ResolveDepartureTime(DateTimeOffset? requestedDepartureTime, string timeZoneId)
    {
        if (!requestedDepartureTime.HasValue)
            return DateTimeOffset.UtcNow;

        var timeZone = GetTimeZoneInfo(timeZoneId);
        var localWallTime = DateTime.SpecifyKind(requestedDepartureTime.Value.DateTime, DateTimeKind.Unspecified);
        if (timeZone.IsInvalidTime(localWallTime))
        {
            throw new ArgumentException(
                $"The departureTime '{localWallTime:O}' does not exist in time zone '{timeZoneId}' because of a daylight-saving transition.",
                nameof(requestedDepartureTime));
        }

        if (timeZone.IsAmbiguousTime(localWallTime))
        {
            throw new ArgumentException(
                $"The departureTime '{localWallTime:O}' occurs twice in time zone '{timeZoneId}' because of a daylight-saving transition.",
                nameof(requestedDepartureTime));
        }

        return new DateTimeOffset(localWallTime, timeZone.GetUtcOffset(localWallTime));
    }

    public string ResolveSegmentTimeZoneId(RouteSegment segment, string fallbackTimeZoneId)
    {
        if (segment.Geometry.Count == 0)
            return fallbackTimeZoneId;

        return ResolveTimeZoneId(GetGeometryMidpoint(segment.Geometry));
    }

    public static TimeZoneInfo GetTimeZoneInfo(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException exception)
        {
            throw new ArgumentException($"The timeZoneId '{timeZoneId}' is not a recognized time zone.", nameof(timeZoneId), exception);
        }
        catch (InvalidTimeZoneException exception)
        {
            throw new ArgumentException($"The timeZoneId '{timeZoneId}' has invalid time zone data.", nameof(timeZoneId), exception);
        }
    }

    private static RoutePoint GetGeometryMidpoint(IReadOnlyList<RoutePoint> geometry)
    {
        if (geometry.Count == 1)
            return geometry[0];

        var lengths = new double[geometry.Count - 1];
        var totalLength = 0d;
        for (var index = 0; index < lengths.Length; index++)
        {
            lengths[index] = DistanceMeters(geometry[index], geometry[index + 1]);
            totalLength += lengths[index];
        }

        var targetLength = totalLength / 2;
        var traversedLength = 0d;
        for (var index = 0; index < lengths.Length; index++)
        {
            if (traversedLength + lengths[index] >= targetLength)
            {
                var fraction = lengths[index] == 0
                    ? 0
                    : (targetLength - traversedLength) / lengths[index];
                var start = geometry[index];
                var end = geometry[index + 1];
                var longitudeDelta = ((end.Longitude - start.Longitude + 540) % 360) - 180;
                var longitude = start.Longitude + longitudeDelta * fraction;
                if (longitude > 180) longitude -= 360;
                if (longitude < -180) longitude += 360;
                return new RoutePoint(
                    longitude,
                    start.Latitude + (end.Latitude - start.Latitude) * fraction);
            }

            traversedLength += lengths[index];
        }

        return geometry[^1];
    }

    private static double DistanceMeters(RoutePoint start, RoutePoint end)
    {
        const double earthRadiusMeters = 6_371_000;
        var startLatitude = DegreesToRadians(start.Latitude);
        var endLatitude = DegreesToRadians(end.Latitude);
        var latitudeDelta = endLatitude - startLatitude;
        var longitudeDelta = DegreesToRadians(end.Longitude - start.Longitude);
        var haversine = Math.Pow(Math.Sin(latitudeDelta / 2), 2) +
            Math.Cos(startLatitude) * Math.Cos(endLatitude) *
            Math.Pow(Math.Sin(longitudeDelta / 2), 2);
        return 2 * earthRadiusMeters * Math.Asin(Math.Sqrt(haversine));
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;
}
