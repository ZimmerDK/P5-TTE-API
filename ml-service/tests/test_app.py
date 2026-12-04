import os
import sys
from pathlib import Path

import numpy as np
import pytest
from fastapi.testclient import TestClient

sys.path.insert(0, str(Path(__file__).parents[1]))
import app as service


class PredictingModel:
    feature_names_in_ = np.array(["length_m", "speed_limit_kmh"])

    def __init__(self, values):
        self.values = values
        self.received = None

    def predict(self, model_input):
        self.received = model_input
        return np.asarray(self.values)


@pytest.fixture
def client():
    test_client = TestClient(service.app)
    yield test_client
    test_client.close()


@pytest.mark.integration
def test_health_reports_service_liveness(client):
    response = client.get("/health")

    assert response.status_code == 200
    assert response.json() == {"status": "ok"}


@pytest.mark.integration
def test_predict_selects_model_features_and_sums_segment_predictions(client):
    model = PredictingModel([67.0, 6.7])
    service.app.state.model = model

    response = client.post(
        "/predict",
        json={
            "modelName": "ignored-by-service",
            "segmentFeatures": [
                {"length_m": 69, "speed_limit_kmh": 50, "unexpected": 420},
                {"length_m": 67},
            ],
        },
    )

    assert response.status_code == 200
    assert response.json() == {
        "estimated_travel_time_seconds": 73.7,
        "segment_predictions": [67.0, 6.7],
        "model_name": "XGBRegressor",
    }
    received = model.received
    assert received is not None
    assert list(received.columns) == ["length_m", "speed_limit_kmh"]
    assert received.iloc[1].to_dict() == {
        "length_m": 67,
        "speed_limit_kmh": 0,
    }


@pytest.mark.integration
def test_predicts_each_segment_at_its_sequential_local_entry_time(client, monkeypatch):
    class TimeRecordingModel:
        feature_names_in_ = np.array([
            "length_m",
            "hour_enter_time",
            "minute_enter_time",
            "dayOfMonth_enter_time",
            "dayOfWeek_enter_time",
            "weekend_enter_time",
        ])

        def __init__(self):
            self.received = []

        def predict(self, model_input):
            self.received.append(model_input.iloc[0].to_dict())
            return np.asarray([67.0])

    model = TimeRecordingModel()
    monkeypatch.setattr(service.app.state, "model", model, raising=False)
    monkeypatch.setattr(service.app.state, "model_config", None, raising=False)

    response = client.post(
        "/predict",
        json={
            "departureTime": "2027-03-28T00:59:30+00:00",
            "segmentTimeZoneIds": ["Europe/Copenhagen", "America/Chicago"],
            "segmentFeatures": [{"length_m": 69}, {"length_m": 420}],
        },
    )

    assert response.status_code == 200
    assert response.json()["segment_predictions"] == [67.0, 67.0]
    assert model.received[0]["hour_enter_time"] == 1
    assert model.received[0]["minute_enter_time"] == 59
    assert model.received[0]["dayOfWeek_enter_time"] == 6
    assert model.received[0]["weekend_enter_time"] == 1
    # The first prediction crosses Denmark's spring-forward gap. The next local time is
    # 03:00 in Copenhagen, and the same instant is still the previous evening in Chicago.
    assert model.received[1]["hour_enter_time"] == 20
    assert model.received[1]["minute_enter_time"] == 0
    assert model.received[1]["dayOfMonth_enter_time"] == 27


@pytest.mark.integration
def test_sequential_prediction_handles_a_long_route_in_one_request(client, monkeypatch):
    class CountingModel:
        feature_names_in_ = np.array(["length_m"])

        def __init__(self):
            self.call_count = 0

        def predict(self, model_input):
            self.call_count += 1
            return np.asarray([1.0])

    model = CountingModel()
    monkeypatch.setattr(service.app.state, "model", model, raising=False)
    monkeypatch.setattr(service.app.state, "model_config", None, raising=False)

    response = client.post(
        "/predict",
        json={
            "departureTime": "2027-01-31T22:59:00+00:00",
            "segmentTimeZoneIds": ["Europe/Copenhagen"] * 600,
            "segmentFeatures": [{"length_m": 67}] * 600,
        },
    )

    assert response.status_code == 200
    assert response.json()["estimated_travel_time_seconds"] == 600.0
    assert len(response.json()["segment_predictions"]) == 600
    assert model.call_count == 600


@pytest.mark.integration
def test_sequential_prediction_applies_time_factor_before_advancing_clock(client, monkeypatch):
    class LogTimeModel:
        feature_names_in_ = np.array(["length_m", "hour_enter_time", "weekend_enter_time"])

        def __init__(self):
            self.hours = []

        def predict(self, model_input):
            self.hours.append(int(model_input.iloc[0]["hour_enter_time"]))
            return np.asarray([np.log(67.0)])

    model = LogTimeModel()
    weekday_factors = [1.0] * 24
    weekend_factors = [1.0] * 24
    weekend_factors[23] = 2.0
    weekday_factors[0] = 3.0
    monkeypatch.setattr(service.app.state, "model", model, raising=False)
    monkeypatch.setattr(
        service.app.state,
        "model_config",
        {
            "target_transform": "log_time",
            "time_factor": {"weekday": weekday_factors, "weekend": weekend_factors},
        },
        raising=False,
    )

    response = client.post(
        "/predict",
        json={
            "departureTime": "2027-01-31T22:59:00+00:00",
            "segmentTimeZoneIds": ["Europe/Copenhagen", "Europe/Copenhagen"],
            "segmentFeatures": [{"length_m": 69}, {"length_m": 420}],
        },
    )

    assert response.status_code == 200
    assert response.json()["segment_predictions"] == pytest.approx([134.0, 201.0])
    assert model.hours == [23, 0]


@pytest.mark.integration
def test_predict_rejects_empty_segment_features(client):
    service.app.state.model = PredictingModel([67.0])

    response = client.post("/predict", json={"segmentFeatures": []})

    assert response.status_code == 400
    assert response.json()["detail"] == "At least one segment is required."


@pytest.mark.integration
def test_predict_reports_model_input_errors_as_unprocessable_entity(client):
    class RejectingModel:
        feature_names_in_ = np.array(["length_m"])

        def predict(self, _):
            raise ValueError("invalid feature value")

    service.app.state.model = RejectingModel()

    response = client.post(
        "/predict",
        json={"segmentFeatures": [{"length_m": "not-a-number"}]},
    )

    assert response.status_code == 422
    assert "Model input was rejected: invalid feature value" in response.json()["detail"]


@pytest.mark.integration
def test_predict_rejects_non_finite_model_output(client):
    service.app.state.model = PredictingModel([np.nan])

    response = client.post(
        "/predict",
        json={"segmentFeatures": [{"length_m": 67}]},
    )

    assert response.status_code == 500
    assert response.json()["detail"] == "Model returned no finite prediction."


@pytest.mark.integration
def test_sequential_prediction_rejects_negative_segment_duration(client, monkeypatch):
    service.app.state.model = PredictingModel([-67.0])
    monkeypatch.setattr(service.app.state, "model_config", None, raising=False)

    response = client.post(
        "/predict",
        json={
            "departureTime": "2027-01-31T22:59:00+00:00",
            "segmentTimeZoneIds": ["Europe/Copenhagen"],
            "segmentFeatures": [{"length_m": 69}],
        },
    )

    assert response.status_code == 500
    assert response.json()["detail"] == "Model returned a negative segment duration."


@pytest.mark.integration
def test_predict_rejects_mismatched_segment_time_zone_count(client):
    service.app.state.model = PredictingModel([67.0])

    response = client.post(
        "/predict",
        json={
            "departureTime": "2027-01-31T22:59:00+00:00",
            "segmentTimeZoneIds": [],
            "segmentFeatures": [{"length_m": 69}],
        },
    )

    assert response.status_code == 422
    assert "must match the number of segments" in response.json()["detail"]


@pytest.mark.integration
def test_predict_returns_service_unavailable_when_model_is_not_loaded(client):
    service.app.state.model = None

    response = client.post(
        "/predict",
        json={"segmentFeatures": [{"length_m": 67}]},
    )

    assert response.status_code == 503
    assert response.json()["detail"] == "Model is not loaded."


@pytest.mark.integration
def test_prediction_request_rejects_empty_model_name(client):
    response = client.post(
        "/predict",
        json={"modelName": "", "segmentFeatures": [{"length_m": 67}]},
    )

    assert response.status_code == 422


@pytest.mark.integration
def test_model_info_reports_loaded_model_and_features(client, monkeypatch):
    service.app.state.model = PredictingModel([67.0])
    monkeypatch.setenv("MODEL_PATH", os.path.join("fixtures", "model.joblib"))

    response = client.get("/model-info")

    assert response.status_code == 200
    assert response.json()["modelType"] == "PredictingModel"
    assert response.json()["modelFeatures"] == ["length_m", "speed_limit_kmh"]


@pytest.mark.integration
def test_model_info_returns_service_unavailable_when_model_is_not_loaded(client):
    service.app.state.model = None

    response = client.get("/model-info")

    assert response.status_code == 503
    assert response.json()["detail"] == "Model is not loaded."


@pytest.mark.integration
def test_predict_uses_first_prediction_when_model_returns_one_value(client):
    service.app.state.model = PredictingModel([67.0])

    response = client.post(
        "/predict",
        json={
            "segmentFeatures": [
                {"length_m": 69},
                {"length_m": 67},
            ]
        },
    )

    assert response.status_code == 200
    assert response.json()["estimated_travel_time_seconds"] == 67.0
    assert response.json()["segment_predictions"] == []


@pytest.mark.unit
def test_select_features_fills_missing_configured_values_with_zero():
    selected = service._select_features(
        {"length_m": 67},
        ["length_m", "speed_limit_kmh"],
    )

    assert selected == {"length_m": 67, "speed_limit_kmh": 0}


@pytest.mark.unit
def test_to_seconds_applies_target_transform_and_segment_time_factor(monkeypatch):
    monkeypatch.delenv("MODEL_INPUT_MODE", raising=False)
    weekday_factors = [1.0] * 24
    weekend_factors = [1.0] * 24
    weekday_factors[8] = 2.0
    weekend_factors[9] = 3.0

    seconds = service._to_seconds(
        np.log(np.array([67.0, 420.0])),
        [
            {"hour_enter_time": 8, "weekend_enter_time": 0},
            {"hour_enter_time": 9, "weekend_enter_time": 1},
        ],
        {
            "target_transform": "log_time",
            "time_factor": {"weekday": weekday_factors, "weekend": weekend_factors},
        },
    )

    assert seconds == pytest.approx([134.0, 1260.0])


@pytest.mark.unit
def test_model_path_rejects_an_unsupported_model_name(monkeypatch):
    monkeypatch.delenv("MODEL_PATH", raising=False)
    monkeypatch.setenv("MODEL_NAME", "UnsupportedModel")

    with pytest.raises(RuntimeError, match="Unsupported MODEL_NAME"):
        service._model_path()
