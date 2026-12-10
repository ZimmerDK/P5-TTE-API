# aSTEP TTE API Contract
This doc defines the HTTP/JSON contract for the aSTEP Travel Time Estimation API (TTE API). It describes the behavior clients can rely on; implementation-specific examples are merely illustrative, not fixed predictions.

## Conventions
- Requests and responses use JSON. 
- JSON property names use lower camel case. 
- Durations are in seconds. Distances and segment lengths are in metres. Coordinates are decimal degrees in `{ "longitude": number, "latitude": number }` order. 
- Date-time values use *ISO 8601*. Time and duration values are rounded to at most five decimal places; other numeric values are not rounded by this rule. 
- Nullable response properties are returned as `null` when no value is available. 
- The API base URL depends on deployment. Local development uses `http://localhost:5073`. 

## Endpoints
| Method | Path | Success response | Purpose |
|---|---|---|---|
| `POST` | `/api/routes/estimate` | `200` `RouteResponse` | Estimate a provider-obtained route or caller-supplied segments. |
| `POST` | `/api/routes/model-only` | `200` `RouteResponse` | Estimate caller-supplied segments without route-provider lookup. |
| `POST` | `/api/routes/provider-data` | `200` `UnifiedRoute` | Obtain route/provider diagnostics without running the model. |
| `GET` | `/health` | `200` `{ "status": "ok" }` | Check API liveness. This does not verify dependent services. |

The `/api/routes/estimate` is the primary endpoint and should be the one called unless there is some reason to exclude the provider or model from the calculations. 


## Request Contract
The three `POST` endpoints accept JSON with the common request properties below. Any properties not used by an endpoint will be ignored by that endpoint.

| Property | JSON type | Presence | Meaning |
|---|---|---|---|
| `source` | string or `null` | Conditional | Origin address/place. Required with `destination` when obtaining a route; on model-only requests it is returned as metadata but does not cause provider lookup. |
| `destination` | string or `null` | Conditional | Destination address/place. Required with `source` when obtaining a route; on model-only requests it is returned as metadata but does not cause provider lookup. |
| `via` | array of strings | Optional; defaults to `[]` | Ordered intermediate waypoints. Blank entries are discarded. |
| `segments` | array of `RouteSegmentInput` | Optional; defaults to `[]` | Caller-supplied ordered segments. When non-empty on `/estimate`, these are used instead of obtaining a provider route. Should only be used for specific use-cases as *source/destination* predictions will be more accurate to map locations and such. |
| `timeZoneId` | string or `null` | Conditional | IANA time-zone ID used when a time zone cannot be derived from route geometry in `source` and `destination`. |
| `departureTime` | ISO 8601 date-time string or `null` | Optional | Local wall-clock time at the route origin. The supplied UTC offset is ignored. |
| `useGoogleMaps` | boolean or `null` | Optional | Per-request Google Routes comparison override. `false` opts out. `true` only enables comparison when it is also enabled in server config. If omitted or `null`, server config applies. |


### Endpoint-specific request requirements
- **`/api/routes/estimate`:** either provide a non-empty `segments` array, or both non-blank `source` and `destination`. If segments are supplied, they take precedence over address routing.
- **`/api/routes/model-only`:** provide a non-empty `segments` array. Address fields do not cause route-provider lookup.
- **`/api/routes/provider-data`:** provide both non-blank `source` and `destination`. This endpoint obtains provider data; caller-supplied `segments` are not used.

An invalid or incomplete endpoint request returns `400 Bad Request`. 
When supplying `segments` manually instead of relying on provider geocoding and routing, the `lengthMeters` property is represented as a number and should be supplied as a positive value for every segment. The current implementation does not distinguish an omitted `lengthMeters` from `0` or reject non-positive lengths, so clients must not rely on the server to enforce this requirement.


### `RouteSegmentInput`
Each item in `segments` has this shape:

| Property | JSON type | Presence | Meaning |
|---|---|---|---|
| `lengthMeters` | number | Required by clients | Segment length in metres. |
| `geometry` | array of `RoutePoint` | Optional; defaults to `[]` | Ordered points along the segment. |
| `roadType` | string or `null` | Optional | Road classification. |
| `speedLimitKmh` | number or `null` | Optional | Speed limit in kilometres per hour. |
| `laneCount` | integer or `null` | Optional | Number of lanes. |
| `isRoundabout` | boolean or `null` | Optional | Whether the segment is part of a roundabout. |
| `hasTrafficSignal` | boolean or `null` | Optional | Whether a traffic signal is associated with the segment. |
| `isIntersection` | boolean or `null` | Optional | Whether the segment represents an intersection. |
| `isBridge` | boolean or `null` | Optional | Whether the segment is a bridge. |
| `isTunnel` | boolean or `null` | Optional | Whether the segment is a tunnel. |
| `density` | number or `null` | Optional | Caller-supplied density feature. |
| `roadDensity` | number or `null` | Optional | Road network density in km/km². |
| `populationDensity` | number or `null` | Optional | Population density in people/km². |
| `builtVolumeDensity` | number or `null` | Optional | Built volume density in m³/m². |

`RoutePoint` is an object with numeric `longitude` and `latitude` properties. Coordinates must be valid longitude/latitude values.


### Time-zone and Departure-time Rules
- When segment geometry is supplied, the API derives the origin time zone from the first available route coordinate. Each segment with geometry is assigned a time zone based on its geometry; a segment without geometry uses the origin time zone.
- When route geometry is unavailable, supply `timeZoneId` as an IANA identifier such as `Europe/Copenhagen`. The API uses the configured development route provider without geocoding, so this also applies to address-based estimates in that configuration.
- `departureTime` is interpreted as local wall-clock time at the origin. Its date and time components are used; any offset in the supplied value is ignored. If omitted, the current time is used.
- A local time that is skipped or occurs twice due to a daylight-saving transition is rejected with `400 Bad Request`.
- A route that crosses time zones returns a time-zone ID and local `enterTime` value for each segment. Model segment estimates are applied sequentially: each predicted duration advances the entry time for the next segment.


## Successful Responses
### `RouteResponse`
Returned by `/api/routes/estimate` and `/api/routes/model-only`.

| Property | JSON type | Meaning |
|---|---|---|
| `modelRouteTimeSeconds` | number | Total model-predicted route duration. |
| `providerRouteTimeSeconds` | number or `null` | Selected provider's route duration, if available. |
| `routeProvider` | string or `null` | Selected route provider, if available. |
| `routeDistanceM` | number | Route distance in metres. |
| `googleComparison` | `GoogleComparison` or `null` | Optional route-level Google comparison. |
| `modelName` | string | Model identifier returned by the model service (or the configured identifier if the service omits one). It might not necessarily be a human-readable algorithm name, but should be. |
| `features` | object | Summary feature values: `viaCount`, `segmentCount`, `departureTime`, `source`, `destination`, `via`, `distanceMeters`, `missingData`, and `missingDataFields`. |
| `route` | `UnifiedRoute` or `null` | Route data used for the estimate. Present for successful estimates. |

`GoogleComparison` contains `googleDistanceMeters`, `googleRouteTimeSeconds`, `googleRouteTimeNoTrafficSeconds`, `googleVsModelDeltaSeconds`, and `googleVsProviderDeltaSeconds`. These values can be `null` when unavailable. A positive delta means Google's estimate is longer (slower); a negative delta means it is shorter (faster). Google data is route-level only and is not returned per model route segment.


### `UnifiedRoute`
Returned as the `route` property of `RouteResponse`, and as the complete success body for `/api/routes/provider-data`.

| Property | JSON type | Meaning |
|---|---|---|
| `source`, `destination` | string | Requested origin and destination. |
| `via` | array of strings | Ordered waypoints. |
| `departureTime` | date-time string | Resolved departure instant. |
| `timeZoneId` | string or `null` | Origin time-zone ID. |
| `distanceMeters` | number or `null` | Route distance. |
| `roadType` | string or `null` | Route-level road type, when available. |
| `speedLimitKmh` | number or `null` | Route-level speed limit, when available. |
| `trafficSignalCount` | integer or `null` | Route-level traffic signal count, when available. |
| `providerRouteTimeSeconds` | number or `null` | Selected provider's route duration. |
| `selectedProvider` | string or `null` | Provider selected for route data. |
| `missingData` | array of strings | Route data fields that were unavailable. |
| `segments` | array of `RouteSegment` | Ordered route segments. |
| `providerData` | array of `RouteProviderData` | Data and availability from configured providers. |

Each `RouteSegment` contains `sequence`, `geometry`, `nodeIds`, `lengthMeters`, `providerSegmentTimeSeconds`, `modelSegmentTimeSeconds`, `enterTime`, `timeZoneId`, `osmWayId`, `roadType`, `speedLimitKmh`, `laneCount`, `isRoundabout`, `hasTrafficSignal`, `isIntersection`, `isBridge`, `isTunnel`, `isOneway`, `density`, `roadDensity`, `populationDensity`, `builtVolumeDensity`, `builtUpFraction`, `contextFeatures`, and `missingData`. Measurements and optional attributes may be `null`; `contextFeatures` is a string-to-number object.

Each `RouteProviderData` contains `provider`, `distanceMeters`, `providerRouteTimeSeconds`, `staticRouteTimeSeconds`, `roadType`, `speedLimitKmh`, `trafficSignalCount`, `isAvailable`, and `missingFields`. Provider-specific segment details are represented by `UnifiedRoute.segments`, not by a `segments` property inside each provider entry.


### Example: Estimate Rrequest and Response
This example uses `/api/routes/estimate` to geocode the addresses, obtain a route from the configured provider, and return a model estimate. The sample response assumes OSRM returned usable route data and Google comparison is enabled on the server, has valid credentials, and returned a route (Setting `useGoogleMaps` to `true` alone does not enable Google if the server config has it disabled).

Request:
```http
POST /api/routes/estimate
Content-Type: application/json
```

```json
{
  "source": "Aalborg Station, Denmark",
  "destination": "Utzon Center, Aalborg, Denmark",
  "via": [],
  "timeZoneId": "Europe/Copenhagen",
  "departureTime": "2027-01-31T14:30:00+01:00",
  "useGoogleMaps": true
}
```

Response (`200 OK`; values are illustrative):
```json
{
  "modelRouteTimeSeconds": 67.6942,
  "providerRouteTimeSeconds": 69,
  "routeProvider": "OSRM",
  "routeDistanceM": 267,
  "googleComparison": {
    "googleDistanceMeters": 271,
    "googleRouteTimeSeconds": 72.5,
    "googleVsModelDeltaSeconds": 4.8058,
    "googleVsProviderDeltaSeconds": 3.5,
    "googleRouteTimeNoTrafficSeconds": 65
  },
  "modelName": "route_time_model_v1",
  "features": {
    "viaCount": 0,
    "segmentCount": 2,
    "departureTime": "2027-01-31T14:30:00+01:00",
    "source": "Aalborg Station, Denmark",
    "destination": "Utzon Center, Aalborg, Denmark",
    "via": [],
    "distanceMeters": 267,
    "missingData": false,
    "missingDataFields": []
  },
  "route": {
    "source": "Aalborg Station, Denmark",
    "destination": "Utzon Center, Aalborg, Denmark",
    "via": [],
    "departureTime": "2027-01-31T14:30:00+01:00",
    "timeZoneId": "Europe/Copenhagen",
    "distanceMeters": 267,
    "roadType": "residential",
    "speedLimitKmh": 50,
    "trafficSignalCount": 1,
    "providerRouteTimeSeconds": 69,
    "selectedProvider": "OSRM",
    "missingData": [],
    "segments": [
      {
        "sequence": 0,
        "geometry": [
          { "longitude": 9.93, "latitude": 57.05 },
          { "longitude": 9.935, "latitude": 57.05 }
        ],
        "nodeIds": [],
        "lengthMeters": 100,
        "providerSegmentTimeSeconds": 35,
        "modelSegmentTimeSeconds": 30.2742,
        "enterTime": "2027-01-31T14:30:00+01:00",
        "timeZoneId": "Europe/Copenhagen",
        "osmWayId": 665,
        "roadType": "residential",
        "speedLimitKmh": 50,
        "laneCount": 2,
        "isRoundabout": false,
        "hasTrafficSignal": true,
        "isIntersection": true,
        "isBridge": false,
        "isTunnel": false,
        "isOneway": null,
        "density": 17.82,
        "roadDensity": null,
        "populationDensity": null,
        "builtVolumeDensity": null,
        "builtUpFraction": null,
        "contextFeatures": {},
        "missingData": []
      },
      {
        "sequence": 1,
        "geometry": [
          { "longitude": 9.935, "latitude": 57.05 },
          { "longitude": 9.94, "latitude": 57.05 }
        ],
        "nodeIds": [],
        "lengthMeters": 167,
        "providerSegmentTimeSeconds": 34,
        "modelSegmentTimeSeconds": 37.420,
        "enterTime": "2027-01-31T14:30:30+01:00",
        "timeZoneId": "Europe/Copenhagen",
        "osmWayId": 666,
        "roadType": "residential",
        "speedLimitKmh": 50,
        "laneCount": 2,
        "isRoundabout": false,
        "hasTrafficSignal": false,
        "isIntersection": false,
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
      }
    ],
    "providerData": [
      {
        "provider": "OSRM",
        "distanceMeters": 267,
        "providerRouteTimeSeconds": 69,
        "staticRouteTimeSeconds": null,
        "roadType": "residential",
        "speedLimitKmh": 50,
        "trafficSignalCount": 1,
        "isAvailable": true,
        "missingFields": []
      },
      {
        "provider": "Google Routes",
        "distanceMeters": 271,
        "providerRouteTimeSeconds": 72.5,
        "staticRouteTimeSeconds": 65,
        "roadType": null,
        "speedLimitKmh": null,
        "trafficSignalCount": null,
        "isAvailable": true,
        "missingFields": [
          "roadType",
          "speedLimitKmh",
          "laneCount"
        ]
      }
    ]
  }
}
```

The response fields and values are model/provider/config dependent; clients must not treat the example values, selected provider, or model name as fixed. The provider may return multiple segments, and `googleComparison` is populated only when comparison data is available.

### Secondary example: Model-only estimate
Use `/api/routes/model-only` when the caller already has ordered segment data and does not want route-provider lookup.

Request:
```http
POST /api/routes/model-only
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

The `200 OK` response uses the same `RouteResponse` schema shown above in the first example. Since no route provider is queried, `providerRouteTimeSeconds`, `routeProvider`, and `googleComparison` are `null`, and `route.providerData` is an empty array. `source` and `destination` are empty strings unless supplied as request metadata.


## Errors
Errors use a *Problem Details*-shaped JSON body. Depending on the failure, it may include `type`, `title`, `status`, `detail`, `instance`, and, for validation problems, an `errors` object keyed by field.

| Status | Meaning |
|---|---|
| `400 Bad Request` | Invalid or incomplete request, including missing route inputs, missing model-only segments, invalid IANA time zone, or an ambiguous/nonexistent local departure time. |
| `502 Bad Gateway` | No usable route provider is available, or the model service is unavailable or returns an invalid prediction. |
| `500 Internal Server Error` | Unexpected server failure. |

For provider-based requests, a provider failure does not necessarily fail the request if another configured provider supplies usable data.


## Local test assets
The repository includes request examples in [`TimeEstimationAPI/TimeEstimationAPI.http`](./TimeEstimationAPI/TimeEstimationAPI.http) and a Postman collection in [`postman/`](./postman/).
