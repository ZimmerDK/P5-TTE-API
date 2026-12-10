**SEE THE [aSTEP TTE API Contract](./API_CONTRACT.md) FOR THE REQUEST AND RESPONSE SCHEMAS, ENDPOINT BEHAVIOUR, AND ERROR SEMANTICS.**
**The below readme is for development purposes, including how to start services, script flags/switches, testing, file structure, etc., so use the above API Contract for clients/users.**

# Travel Time Estimation API
A 5th-semester project API for predicting route travel times using our ML model. It combines map data and routing from OpenStreetMap(OSM) providers (currently only OSRM) with machine learning regression models running in a companion Python service.

## Quickstart
### 1. First-time Setup
Create the '.env' config file and ensure that Python 3.12+ and .NET 10 SDK are installed:
```powershell
python -m venv ml-service\.venv
.\ml-service\.venv\Scripts\python.exe -m pip install -r ml-service\requirements.txt
Copy-Item ml-service\.env.example ml-service\.env
```

Place the trained ML model file (`.joblib` or `.json`) into `ml-service\models\` (e.g. `XGBRegressor.json` for XGBoost) and change the `MODEL_NAME` in `ml-service\.env`.

### 2. Start Services
#### Option A: Launcher Script (`Start-LocalServices.ps1`)
Run the launcher script to start both the Python ML service and the ASP.NET Core API:
```powershell
# Start local API & Python ML service:
.\Start-LocalServices.ps1 -UseOsrm -UseContext

# Hot reload services on command when code updated:
.\Reload-Services.ps1

# Restart only the ASP.NET Core API while keeping the ML service running:
.\Reload-Services.ps1 -ApiOnly

# Stop local services when done:
.\Reload-Services.ps1 -StopOnly
```

Launcher waits for the Python model service to be read/"healthy" before starting the ASP.NET Core API. 
Use `-ApiOnly` when you made changes to only the C# code, so that the ML service doesn't reload. 
The launcher also uses `--no-restore` for local reloads; run `dotnet restore` after changing project dependencies.

##### Launcher script switches
When running the app, these optional switches can enable integrations that are off by default:
- `-UseOsrm` uses the live public OSRM routing and Nominatim geocoding services instead of the placeholder local development route provider. 
- `-UseOverpass` fetches additional OpenStreetMap road tags, such as speed limits and lane counts, through Overpass. 
- `-UseContext` adds spatial density features from the configured Context microservice. Launcher does **not** start that service; configure its URL and make sure it is available. 
- `-UseGoogle` enables an optional Google Routes comparison. It requires a Google Maps API key and may make billable requests; see the Google Routes section below. 

You can combine switches, for example `.\Start-LocalServices.ps1 -UseOsrm -UseOverpass -UseContext -UseGoogle`. These options are also supported by `.\Reload-Services.ps1`.

### Optional Google Routes comparison
Google Maps integration is disabled by default. 
Do not paste the API key into chat, source code, `appsettings.json`, Postman, or a committed file. Put it only in the ignored local `ml-service\.env` file:
```powershell
GoogleMaps__ApiKey=your-key
```

Then enable it explicitly with the launcher:
```powershell
.\Start-LocalServices.ps1 -UseOsrm -UseGoogle
```

The API uses existing OSM/Nominatim geocoding and sends those coordinates to Google's Routes API. 
Google is an additional comparison provider and does not replace OSRM. Response includes optional route-level `googleComparison` metrics, including Google's no-traffic route duration. It does not include Google estimates for individual model segments because Google's route legs do not correspond to the OSM-based segment boundaries the TTE-API uses. 
Leave `-UseGoogle` out to make no Google requests, or change the `UseGoogleMaps` value in an individual JSON request body to `false` to opt out even when Google Maps Routes API is enabled globally:
```json
{
  "source": "Aalborg Station, Denmark",
  "destination": "Karolinelundsvej 45, 9000 Aalborg, Denmark",
  "useGoogleMaps": false
}
```
When `useGoogleMaps` is omitted, the launcher/configuration default is used. Setting it to `false` guarantees that request will not call Google.

For subsequent changes, `.\Reload-Services.ps1` preserves the flags. 
Use `.\Reload-Services.ps1 -ApiOnly` for C# changes without restarting the ML service.
You can override the flags when reloading, e.g. `.\Reload-Services.ps1 -UseContext -UseOverpass`. Use `-UseContext:$false` or `-UseOverpass:$false` to disable a previously enabled flag. 

Each user must use their own Google Cloud / Google Maps Platform API key. 
Google Cloud billing and API quotas are controlled by Google Cloud, not by this API. Enable only the Routes API, restrict the key to the Routes API and your server environment, and configure a budget/quota alert. A budget alert does NOT mean a hard spending cap, so do not enable Google if you require an absolute guarantee of zero billing.

Comparison deltas use `Google – comparison`: positive means Google estimated more seconds, while negative means Google estimated fewer seconds.
Time values and time deltas in API JSON responses are rounded to at most five decimal places. Distance and feature values are not rounded by this setting.

- **ASP.NET Core API**: `http://localhost:5073`
- **Python ML Service**: `http://127.0.0.1:8001`

#### Option B: MANUAL | Run Individually in VS Code Terminals
1. **ASP.NET Core API**:
   ```powershell
   dotnet run --project TimeEstimationAPI\TimeEstimationAPI.csproj --launch-profile http
   ```
2. **Python ML Service**:
   ```powershell
   .\ml-service\.venv\Scripts\python.exe -m uvicorn app:app --host 127.0.0.1 --port 8001
   ```

Use the Postman collection in `postman/` or `TimeEstimationAPI/TimeEstimationAPI.http` to send test requests.

---

## Key Endpoints
| Endpoint | Method | Description |
|---|---|---|
| `/api/routes/estimate` | `POST` | Full flow: fetches a route from the configured provider, extracts road features, and predicts travel time with the ML model. |
| `/api/routes/provider-data` | `POST` | Diagnostic endpoint: returns routing geometry, timings, and OSM tag enrichment without calling the ML model. |
| `/api/routes/model-only` | `POST` | Model test endpoint: accepts explicit segment features and returns ML predictions directly. |
| `/health` | `GET` | Simple health check endpoint for liveness verification. |

### Example Request (`POST /api/routes/estimate`)
```json
{
  "source": "Thulevej 22, 4.tv, 9210 Aalborg SØ, Denmark",
  "destination": "Gallery Hair, Hadsundvej 140A, 9000 Aalborg, Denmark",
  "via": ["Circle K, Hadsundvej 212, 9220 Aalborg, Denmark"],
  "timeZoneId": "Europe/Copenhagen",
  "departureTime": "2027-01-31T14:30:00+01:00",
  "useGoogleMaps": true
}
```

In a request, `"via"` is optional. `"useGoogleMaps` and `"timeZoneId` can both also be omitted, and `"timeZoneId` does **not** override the source departureTime. 

---

## Tests
Run the complete test suite with one command:
```powershell
.\Run-All-Tests.ps1
```

This runs:
| Suite | Coverage |
|---|---|
| API tests | Unit and in-process integration tests |
| ML tests | Python unit and ASGI integration tests |
| Live provider tests | Public OSRM and Nominatim smoke tests, plus one Google Routes request when configured |
| E2E tests | Black-box tests against the local API and ML services |

The script starts and stops the local services required by E2E tests. Use
`-SkipLive`, `-SkipE2E`, or `-KeepServices` when needed.

### Individual suites
```powershell
# API Tests (can filter by test category)
dotnet test .\TimeEstimationAPI.Tests\TimeEstimationAPI.Tests.csproj --filter "Category=Unit"
dotnet test .\TimeEstimationAPI.Tests\TimeEstimationAPI.Tests.csproj --filter "Category=Integration"

# ML tests (install dependencies once) (can filter by category)
.\ml-service\.venv\Scripts\python.exe -m pip install -r .\ml-service\requirements-dev.txt
.\ml-service\.venv\Scripts\python.exe -m pytest .\ml-service\tests -q

# Live providers
dotnet test .\TimeEstimationAPI.LiveTests\TimeEstimationAPI.LiveTests.csproj

# E2E tests (requires .\Start-LocalServices.ps1)
dotnet test .\TimeEstimationAPI.E2ETests\TimeEstimationAPI.E2ETests.csproj
```

Live tests contact public services and may be rate-limited or temporarily unavailable. The Google Routes smoke test reads its API key from `ml-service\.env` or the environment and makes one billable request per live test run when configured, but without a key that test is skipped. Offline Google Routes tests use a saved response fixture and never call Google. That fixture is a fixed response snapshot, i.e. running tests does not update it. 

For .NET category filtering, append `--filter "Category=Unit"` or `--filter "Category=Integration"`; ML tests use `-m unit` or `-m integration`.

---

## Project Structure
- [`TimeEstimationAPI/`](./TimeEstimationAPI/README.md) — ASP.NET Core web API handling routing provider integration, OSM enrichment, and feature formatting.
- [`TimeEstimationAPI/Services/OsrmService.cs`](./TimeEstimationAPI/Services/OsrmService.cs) — OSRM integration and route-step parsing.
- [`TimeEstimationAPI/Services/DevelopmentRouteProvider.cs`](./TimeEstimationAPI/Services/DevelopmentRouteProvider.cs) — Offline provider used for local development.
- [`ml-service/`](./ml-service/README.md) — FastAPI Python service that loads `.joblib` model artifacts and serves HTTP predictions.
- [`Start-LocalServices.ps1`](./Start-LocalServices.ps1) — PowerShell script to launch local services in parallel.
- [`Reload-Services.ps1`](./Reload-Services.ps1) — PowerShell script to hot-reload local services on demand.
- [`postman/`](./postman/) — Postman API request collection.
