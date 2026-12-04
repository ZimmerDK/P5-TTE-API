# aSTEP TTE-API Input/Output Guide
This guide describes the main request and response shapes for integrating with the Travel Time Estimation API. Examples use JSON and the local API address; once we deploy, it will be replaced the hosted URL.

## Endpoints
| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/routes/estimate` | Estimate a route from addresses, or estimate caller-supplied segments. |
| `POST` | `/api/routes/model-only` | Estimate caller-supplied segments without querying a route provider. |
| `POST` | `/api/routes/provider-data` | Get route and provider diagnostics without running the model. Requires `source` and `destination`. |
| `GET` | `/health` | Check API liveness. |

It is really only the first endpoint, `/api/routes/estimate`, that you'll want to use tbh. 

## Estimate a route from addresses
Send a source and destination. The API geocodes the locations, gets a route from the configured provider, prepares segment features, and returns both an ML model-predicted estimate and the provider(s) estimate, as well as available route diagnostics.

```http
POST http://localhost:5073/api/routes/estimate
Content-Type: application/json
```

```json
{
  "source": "Aalborg Station, Denmark",
  "destination": "Utzon Center, Aalborg, Denmark",
  "via": [],
  "timeZoneId": "Europe/Copenhagen",
  "departureTime": "2027-01-31T14:30:00+01:00",
  "useGoogleMaps": false
}
```

### Request fields
| Field | Type | Required | Meaning |
|---|---|---:|---|
| `source` | string | Yes for address-based routing | Origin place or address. |
| `destination` | string | Yes for address-based routing | Destination place or address. |
| `via` | string array | No | Optional ordered places to pass through as waypoints. Defaults to an empty list. |
| `departureTime` | ISO 8601 date-time string | No | Local wall-clock departure time at the route origin. If omitted, the current time is used. |
| `timeZoneId` | string | No for address-based routing, Conditional for other cases | IANA time-zone ID (e.g., `Europe/Copenhagen`) when route geometry is unavailable. Geometry is used to determine time zones when present. |
| `useGoogleMaps` | boolean | No | Per-request override for the optional Google Routes comparison. Set to `false` to ensure this request does not call Google. |

The date and time components of `departureTime` are interpreted as local time at the route origin; any offset written in the value is ignored. For example, `2027-01-31T16:30:00+09:00` at a Danish origin means 16:30 in Denmark. Times skipped or repeated during daylight-saving transitions are rejected. For requests without route geometry, provide `timeZoneId`; in other cases, the API will derive the time zone from route coordinates.

If `source` and `destination` are omitted, provide at least one item in `segments` instead (see below). For each caller-supplied segment, `lengthMeters` is required as the segment's length, while the other feature values and geometry are optional. If a segment has no geometry, provide `timeZoneId`.

## Estimate caller-supplied segments
Use `/api/routes/model-only` when you already have ordered road segments and want an estimate without route-provider lookup. The same segment format can be sent to `/api/routes/estimate`.

```http
POST http://localhost:5073/api/routes/model-only
Content-Type: application/json
```

```json
{
  "timeZoneId": "Europe/Copenhagen",
  "departureTime": "2027-01-31T14:30:00+01:00",
  "segments": [
    {
      "lengthMeters": 267,
      "geometry": [
        { "longitude": 9.93, "latitude": 57.05 },
        { "longitude": 9.94, "latitude": 57.05 }
      ],
      "roadType": "residential",
      "speedLimitKmh": 50,
      "laneCount": 2,
      "isRoundabout": false,
      "hasTrafficSignal": true,
      "isIntersection": true,
      "isBridge": false,
      "isTunnel": false,
      "density": 17.76
    }
  ]
}
```

Segments are processed in the order supplied. Coordinates use longitude and latitude in decimal degrees. Length is in metres, speed limit in kilometres per hour, and lane count is an integer. Boolean road properties may be omitted when unknown. Available optional density fields are `density`, `roadDensity`, `populationDensity`, and `builtVolumeDensity`.

## Response

`/api/routes/estimate` and `/api/routes/model-only` return a `RouteResponse`. This example is illustrative; actual estimates and provider data vary by route and configuration.

```json
{
  "modelRouteTimeSeconds": 67.69420,
  "providerRouteTimeSeconds": 69.0,
  "routeProvider": "OSRM",
  "routeDistanceM": 267.0,
  "googleComparison": null,
  "modelName": "route_time_model_v1",
  "features": {
    "viaCount": 0,
    "segmentCount": 1,
    "departureTime": "2027-01-31T14:30:00+01:00",
    "source": "Aalborg Station, Denmark",
    "destination": "Utzon Center, Aalborg, Denmark",
    "via": [],
    "distanceMeters": 267.0,
    "missingData": false,
    "missingDataFields": []
  },
  "route": {
    "source": "Aalborg Station, Denmark",
    "destination": "Utzon Center, Aalborg, Denmark",
    "via": [],
    "departureTime": "2027-01-31T14:30:00+01:00",
    "timeZoneId": "Europe/Copenhagen",
    "distanceMeters": 267.0,
    "roadType": "residential",
    "speedLimitKmh": 50.0,
    "trafficSignalCount": 1,
    "providerRouteTimeSeconds": 69.0,
    "selectedProvider": "OSRM",
    "missingData": [],
    "segments": [
      {
        "sequence": 0,
        "geometry": [
          { "longitude": 9.93, "latitude": 57.05 },
          { "longitude": 9.94, "latitude": 57.05 }
        ],
        "nodeIds": [],
        "lengthMeters": 267.0,
        "providerSegmentTimeSeconds": 69.0,
        "modelSegmentTimeSeconds": 67.12345,
        "enterTime": "2027-01-31T14:30:00+01:00",
        "timeZoneId": "Europe/Copenhagen",
        "osmWayId": null,
        "roadType": "residential",
        "speedLimitKmh": 50.0,
        "laneCount": 2,
        "isRoundabout": false,
        "hasTrafficSignal": true,
        "isIntersection": true,
        "isBridge": false,
        "isTunnel": false,
        "isOneway": null,
        "density": 17.76,
        "roadDensity": null,
        "populationDensity": null,
        "builtVolumeDensity": null,
        "builtUpFraction": null,
        "contextFeatures": {},
        "missingData": []
      }, 
      {
        "sequence": 1, 
        #--||--#
      }
    ],
    "providerData": [
      {
        "provider": "OSRM",
        "distanceMeters": 267.0,
        "providerRouteTimeSeconds": 69.0,
        "staticRouteTimeSeconds": null,
        "roadType": "residential",
        "speedLimitKmh": 50.0,
        "trafficSignalCount": 1,
        "isAvailable": true,
        "missingFields": []
      }
    ]
  }
}
```

### Output fields
| Field | Meaning |
|---|---|
| `modelRouteTimeSeconds` | ML Model's estimated total duration for the route in seconds. |
| `providerRouteTimeSeconds` | Routing provider's route duration in seconds, when available, otherwise `null`. |
| `routeProvider` | Selected routing provider, when available. |
| `routeDistanceM` | Route distance in metres. |
| `modelName` | Name of the model (e.g. XGBRegressor, RandomForestRegressor, etc.) that generated the estimate (server-side choice). |
| `route.segments[]` | Ordered route segments. Each may include its own `modelSegmentTimeSeconds`, provider duration, length, geometry, road features, `enterTime`, and `timeZoneId`. |
| `features.missingData` / `features.missingDataFields` | Whether route data is missing and which fields are missing. |
| `googleComparison` | Optional route-level Google comparison. It's `null` when disabled or no comparison is available. |

Durations are in **seconds**, distances and segment lengths are in **metres**, and time values are **ISO 8601** date-time strings. Time values and time deltas are rounded to at most five decimal places. Segment model estimates are made sequentially: the predicted duration of each segment advances the time used for the next segment. A route that crosses time zones returns a time-zone ID and entry time for each segment.

When present, `googleComparison` contains `googleDistanceMeters`, `googleRouteTimeSeconds`, `googleRouteTimeNoTrafficSeconds`, `googleVsModelDeltaSeconds`, and `googleVsProviderDeltaSeconds`. 
A positive delta means Google's estimate is longer (slower); a negative delta means it is shorter (faster). Google data is optional and is never returned per model segment, as Google and OSM do not share segment boundaries/sizes/locations.

## Provider-data response
`POST /api/routes/provider-data` accepts an address-based request with `source` and `destination`. It returns route/provider diagnostics, including route segments and available provider fields, without running the model. It does not return the `RouteResponse` fields `modelRouteTimeSeconds` or `modelName`.

## Errors
Successful requests return `200 OK`. Invalid or incomplete requests return `400 Bad Request` with a Problem Details response. Unavailable route or model services return `502 Bad Gateway`. Unexpected server failures return `500 Internal Server Error`. Error responses include a short `title`, a `detail`, and the request `instance`; validation responses may also include field-level `errors`.

## Local test files
The repository includes ready-to-send examples in [`TimeEstimationAPI/TimeEstimationAPI.http`](./TimeEstimationAPI/TimeEstimationAPI.http) and a Postman collection in [`postman/`](./postman/) — Postman ~~Per~~ the goat fr fr.
