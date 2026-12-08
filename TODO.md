# Project TODOs
These are deliberately kept at the repository root so they are easy to find
before changing routing, feature engineering, or model integration.

## Decide what a model segment is
- [ ] Confirm the model's exact segment unit with the ML team.
- [ ] Decide whether one segment means a Valhalla maneuver, Valhalla edge,
      OSM way, road section between intersections, or a project-specific unit.
- [ ] Make OSRM and Valhalla produce that same unit, or document a deliberate
      conversion between their units.
- [ ] Only then treat `RouteSegment` as the final domain name. It is currently
      intentionally neutral because this decision is still open.

## Make Valhalla work locally
- [x] Decide whether Valhalla support is still in scope. If it is not,
      remove `ValhallaService`, its configuration, and the related provider
      selection logic instead of carrying an unverified adapter.
- [ ] Set up and verify a local Valhalla server with a small OSM `.osm.pbf`
      extract and generated Valhalla tiles.
- [ ] Prefer a separate setup script and/or container for downloading map data,
      building tiles, and starting Valhalla. It can live in this GitHub project
      folder, but it should not run as part of the API request path.
- [ ] Capture a real Valhalla response and implement/test an adapter against
      the actual response shape.

## Improve OSM enrichment
- [x] Query OSM way geometry through Overpass and split large route areas into
      smaller bounded requests.
- [x] Match the full OSRM step geometry rather than only its midpoint.
- [x] Preserve provider bridge/tunnel signals when two roads overlap in 2D.
- [x] Expose the matched Overpass `osmWayId` for segment diagnostics.
- [ ] Add mocked OSRM/Overpass tests for parallel urban roads, ramps, and
      bridge/underpass cases.
- [ ] Use a provider-supported way identifier or a full map-matching engine if
      authoritative road identity is required.

## Align model features
- [x] Implement segment-level prediction: one model row and one prediction per
      ordered route segment, with route time equal to their sum.
- [x] Remove unused route-level model compatibility from the Python service and
      .NET client. Prediction now accepts segment rows only.
- [x] Ignore unknown prediction fields while the model contract is provisional;
      continue rejecting requests without usable segment features.
- [x] Remove the local placeholder model. Production predictions now always
      use the configured Python model service; tests inject a deterministic
      test runner instead of shipping fake prediction logic.
- [ ] Decide which legacy feature aliases remain required by trained models.
      The current fields (`matched_length_m`, `hour`, `minute`, `day_of_week`,
      `month`, `density`, `lane_count`, and `internal_intersection`) are not
      dead code: they are still emitted in segment payloads and used by the
      direct model/Postman examples. Remove them only after confirming that
      all deployed models use the newer feature names.
- [ ] Verify the implementation with the ML team's expected multi-segment
      request and confirm the trained model's output semantics.
- [x] Confirm that `matched_length_m` is the map-matched length of each
      individual segment, not the full route length.
- [ ] Confirm the current zero defaults for `density`, `bridge`, and `tunnel`
      against the training pipeline.
- [ ] Replace the provisional feature order, units, clamps, normalization
      divisors, road-type codes, and placeholder environment value in
      `FeatureTransformer` with the ML team's training contract.
- [ ] Confirm whether missing values use zero, imputation, masks, or one flag
      per feature.
- [x] Keep provider duration out of the model input; expose it only as a
      comparison/diagnostic value.
- [x] Stop presenting fallback placeholder values for unavailable speed limits, lane counts, and road types as fetched data. Preserve missing-data provenance while keeping the fixed model feature vector compatible.

## Define time semantics
- [x] Decide that departure-time features use the route's local timezone.
      Interpret the supplied date/time as origin-local wall time and ignore its
      serialized offset; resolve route coordinates to IANA time zones.
- [ ] Verify the training pipeline uses route-local civil time. Its source is
      not present in this repository.
- [x] Give each segment the time it is entered instead of the departure time.
      Convert the running instant to each segment's local time zone.
- [x] Replace the two passes with exact sequential prediction inside the Python
      ML service. Each final segment duration advances the clock before the
      next segment is predicted, with one API-to-ML HTTP request per route.
            - Replace the two passes with exact sequential prediction: predict segment 
            0, add its time to the clock, predict segment 1 at that time, and so on. 
            This is more correct, since each start time then comes from the final 
            predictions of the earlier segments. Done per HTTP call it would be ~600 
            calls for a long route, so do the loop inside the Python ml-service (it 
            would then need to build the `*_enter_time` features from a timestamp). 
- [x] Reject nonexistent or ambiguous local departure times at DST transitions;
      trips that cross a transition advance by elapsed time and remain supported.
- [x] Require an IANA `timeZoneId` for geometry-less model-only segments.