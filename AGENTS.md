# Development Context

## ⚠️ ABSOLUTE RULE: Never commit or push

**NEVER run `git add`/`git commit`/`git push` (any form of checkin or push) in this repository — ever.**
A push to the `NET8` branch automatically triggers `.github/workflows/RPI_dotnet8-Beta.yml`, which builds and uploads `RPI-NET8-beta.zip` to teslalogger.de and raises the beta version — i.e. it **directly updates ~8000 live Teslalogger installations**. A bad commit can brick all of them.

- Leave all changes uncommitted in the working tree; the user reviews, commits and pushes personally.
- This also forbids: `git push --tags`, triggering GitHub Actions workflows (workflow_dispatch), uploading zips/version files to teslalogger.de, and pushing Docker images.
- Local builds (`dotnet build`) and local testing are fine; anything that reaches the fleet requires explicit per-action user approval.

## Build & Run

- **Solution**: `TeslaLoggerNET8.sln` (the active .NET 8 solution). `TeslaFi-Import.sln` is legacy.
- **Build**: `dotnet build TeslaLoggerNET8.sln`
- **Run (VS Code)**: Debug config in `.vscode/launch.json` uses preLaunchTask `build TeslaLoggerNET8`.
- **Run (CLI)**: `dotnet run --project TeslaLogger/TeslaLoggerNET8.csproj`

## Docker

- **Start**: `docker compose up -d`
- **Config**: `.env` controls ports (`TESLALOGGER_PORT=5010`, `GRAFANA_PORT=3000`, `WEBSERVER_PORT=8888`), `APPDATA_PATH`, and `TZ`.
- **Services**: `teslalogger` (main app), `database` (MariaDB), `grafana`, `webserver` (nginx), `watchtower`.
- **MariaDB creds**: user `teslalogger`, password `teslalogger`, database `teslalogger`.
- **Grafana**: `http://localhost:3000` / admin / teslalogger
- **Admin panel**: `http://localhost:8888/admin/`
- **Debugging webserver from host**: Change `GetTeslaloggerURL()` in `www/admin/tools.php` and `teslaloggerstream.php` to use `host.docker.internal` (Windows).
- **DB init slowness**: MariaDB may take 10-30 min on slow hardware. Wait for `running /docker-entrypoint-initdb.d/sqlschema.sql` in logs before the app connects.
- **Docker rebuilds**: Release CI builds 3 images (`Dockerfile`, `Dockerfile-Webserver`, `Dockerfile-Grafana`) for `linux/amd64,linux/arm64`.

## Update Tracking (teslalogger.de)

- Update steps are reported by the client to `https://teslalogger.de/update_log.php` and land in the `teslalogger_update_log` table on teslalogger.de (schema + analysis queries: `C:\dev\TeslaloggerHomepage\teslalogger_update_log.sql`).
- Read-only DB access for analysis (LAN tunnel `192.168.1.20:3307`): credentials are in the **global** `~/.config/opencode/AGENTS.md` — never commit them here, this repo is public on GitHub.

## Tests

- **Project**: `UnitTestsTeslalogger\UnitTestsTeslaloggerNET8.csproj` (MSTest + NUnit + Playwright).
- **Run all**: `dotnet test UnitTestsTeslalogger\UnitTestsTeslaloggerNET8.csproj`
- **CI filter**: `--filter "UnitTestsGeocode|UnitTestGrafana|UnitTestBase|UnitTestTelemetryParser|UnitTestCO2"` (some tests need DB).
- **Playwright UI tests**: `PlaywrightGeofencingTests.cs`, `PlaywrightFatalErrorTests.cs` — require Chrome (`PLAYWRIGHT_HEADLESS=1` for headless) and a running Teslalogger (Admin `http://localhost:8888/admin/`, API `http://localhost:5010/`, override with `TESLALOGGER_ADMIN_URL` / `TESLALOGGER_API_URL`). They report `Inconclusive` when the app is unreachable. Screenshots: `TestResults/PlaywrightScreenshots/`. Admin panel protected by a password: set `TESLALOGGER_ADMIN_USER` / `TESLALOGGER_ADMIN_PASSWORD`.
- **Caution**: Tests may modify local data. Back up before running.

## Translations

- **ALWAYS translate a new or changed text into every language.** When a `t("...")` string is added or changed in an admin page, add the key to **all 15 files** `TeslaLogger/bin/language-*.txt` (cn, da, de, en, es, fr, it, nl, no, pl, pt, ru, sv, ta, tr) with a real translation in that language. Never leave the value empty, never reuse the English or German text as a placeholder, and never rely on the English fallback — the fallback only covers keys that genuinely do not exist in a file, not missing translations.
- The key is always the **English source text** exactly as written in `t("...")`; the part after `=` is the translation. `language-en.txt` repeats the key as its value.
- Insert the line inside the section comment of the page that uses it (e.g. `#geoadd.php`), keep the file's existing position order, and do not reformat anything else: these files are UTF-8 **with BOM** and the git repo stores them with **LF** endings (BOM files are exempt from `core.autocrlf` conversion). A CRLF working copy shows every line as modified — check `git diff --stat` after editing: only the added lines may appear. If a file drifted to CRLF, normalize back (`\r\n` → `\n`, BOM must stay).
- Values containing a leading/trailing space must be quoted (`Key="Value"`), embedded quotes are written as `"_QQ_"`. The parser is `explode("=")` on the first `=`, so keys must not contain `=`.
- Verify after editing: each language file must return the new key, e.g. `Select-String -Path TeslaLogger\bin\language-*.txt -Pattern '^New key='` — 15 hits expected.
- The running webserver container serves `/tmp/language-*.txt`, so `docker cp` the changed files into `teslalogger-webserver:/tmp/` to preview them without a rebuild.

## Code Style

- **Write every source comment in English** — C#, PHP, Python, JavaScript, YAML, Dockerfile, shell. Applies to comments you add or change; do not mass-translate the existing German comments in legacy code, and never translate the user-visible text of a page (that goes through `t("English source")` plus the 15 `language-*.txt` files, see Translations).

## Admin Panel Dialogs

- **Every dialog uses the shared dialog element** `#tl_confirm_dialog` — markup in `www/admin/menu.php` (rendered by `menu()` on every page), styles `tl-dialog`, `tl-dialog-card`, `tl-dialog-title`, `tl-dialog-text`, `tl-dialog-actions` in `www/admin/static/teslalogger_ui.css`. Do **not** introduce jQuery UI `.dialog()` for new dialogs — the existing `#dialog-*` helpers in `settings.php` are legacy.
- JS entry points (defined in the `<script>` block of `menu.php`): `confirmAction(title, question, target, okText, reload, redirect)` for a dialog that runs a page request, `infoAction(title, text)` for a pure information dialog (OK only closes it). Escape closes both.
- Pass translated texts as `json_encode(get_text("..."), JSON_HEX_APOS | JSON_HEX_QUOT)` inside a single-quoted HTML attribute, never `<?php t("...") ?>` inline in an `onClick="..."` string — an apostrophe or quote in a translation breaks the attribute.
- The OK/Cancel buttons are one shared element: set the OK label on every call (`confirmAction` resets it to "Yes", `infoAction` to "OK"), otherwise a previous dialog's label sticks.
- Example: `password.php` shows "New Lucid" / "New Mercedes" only under Docker; on a Raspberry Pi build both call `infoAction` instead. Docker detection on the PHP side is `isDockerNET8()` in `www/admin/tools.php` (marker file `/var/tmp/dockernet8`, created by `Dockerfile-Webserver`; `isDocker()` is the older mono-Docker marker `/tmp/teslalogger-DOCKER`).

## Grafana-Dashboard-Übersetzung

- Aktuelle Dashboards liegen in `TeslaLogger/GrafanaDashboards13/` — `UpdateGrafana` lädt sie zur Laufzeit von dort (`/etc/teslalogger/git/TeslaLogger/GrafanaDashboards13`, `UpdateTeslalogger.cs:2324`). Der Legacy-Ordner `TeslaLogger/Grafana/` ist veraltet (z. B. fehlt im alten `Speed Consumption.json` das neuere Panel „Verbrauch und Temperatur nach Datum").
- **Der deutsche Text im Dashboard ist der Übersetzungsschlüssel.** `UpdateGrafana` hat pro Datei einen Zweig (`f.EndsWith("Speed and Temperature.json")` bzw. `UpdateTeslalogger.cs:2429/2622/2946` — Fahrenheit-/Miles-/Standard-Varianten), der `ReplaceTitleTag`/`ReplaceLanguageTags(keys[], dictLanguage, true)` aufruft (Impl. ~3453–3499) und `"deutsch"` → `"übersetzt"` in gequoteten JSON-Strings ersetzt.
- **Neuen deutschen Text in ein Dashboard eintragen = 4 Berührungspunkte** (sonst wird er nie übersetzt bzw. der Test schlägt fehl):
  1. Dashboard-JSON in `GrafanaDashboards13/` (z. B. Panel-`description`)
  2. `ReplaceLanguageTags`-Schlüssel-Array im jeweiligen Zweig von `UpdateTeslalogger.cs`
  3. `keys`-Array des passenden Tests in `UnitTestsTeslalogger/UnitTestBase.cs` (z. B. `SpeedAndTemperatureDashboardTranslations` ~1443–1550)
  4. Echte Übersetzung in allen 15 `TeslaLogger/bin/language-*.txt` (git-getrackt, nicht ignoriert → wird mit committet ausgeliefert)
- Schlüssel-Regeln: über alle 4 Stellen **byte-identisch** (Statt En-Gedankenstrich `.` verwenden); darf kein `=` enthalten (Parser `explode("=")` am ersten `=`); leading/trailing spaces → Wert in Anführungszeichen; eingebettete Quotes → `_QQ_`.
- Die Unit-Tests lesen Sprachdateien und Dashboards **aus dem Source-Tree** (aufwärts Suche ab `AppContext.BaseDirectory`, Helfer `GetLanguageFilePath`/`GetDashboardPath` ~1328–1361) → reine Datei-Edits sind ohne Build testbar; nur C#-Änderungen brauchen `dotnet build`. Test: `dotnet test UnitTestsTeslalogger\UnitTestsTeslaloggerNET8.csproj --filter "FullyQualifiedName~SpeedAndTemperatureDashboardTranslations"`.
- Lokale Vorschau: JSON per `docker cp` nach `teslalogger-grafana:/var/lib/grafana/dashboards/` kopieren — Provisioning scannt alle 10 s; per Grafana-API verifizieren.
- PowerShell-Fallstricken: pwsh 7 liest BOM-lose `.ps1` als UTF-8 (nicht-ASCII-Literale sicher); die Konsole zeigt Umlaute teils als `?` — immer Datei-Bytes prüfen, nicht Konsolenoutput.

## Project Structure

| Directory | Purpose |
|---|---|
| `TeslaLogger/` | Main app — `Program.cs` entry point, `WebServer.cs` (HttpListener), PHP admin pages in `www/admin/` |
| `Logfile/` | Logging utility library |
| `srtm/` | SRTM elevation data |
| `OSMMapGenerator/` | Map image generation |
| `KafkaConnector/` | Kafka integration |
| `MQTTClient/` | MQTT client library |
| `TeslaFi-Import/` | TeslaFi CSV importer (mono/.NET Framework) |
| `Teslamate-Import/` | Teslamate data importer |
| `KML_Import/` | KML import tool |
| `TLUpdate/` | Online update logic |
| `UnitTestsTeslalogger/` | Unit + integration tests |
| `C:\dev\telemetryconnector` | **External project** — the fleet telemetry server (separate repo, not in this solution) |

## Telemetry Connector (external project)

Location: `C:\dev\telemetryconnector` (own git repo, own `AGENTS.md`). This is the fleet telemetry server the `TelemetryConnectionWS.cs` clients connect to (login via WS, server pushes fleet telemetry config to Tesla Fleet API, streams Kafka data back).

- **Solution**: `telemetryconnector.sln` — main project `telemetryconnector.csproj` (net8.0, Exe, version in csproj) + `telemetryconnector.Tests/` (xunit).
- **Build**: `dotnet build telemetryconnector.sln` in `C:\dev\telemetryconnector`.
- **Tests**: `dotnet test telemetryconnector/telemetryconnector.Tests` — currently only `IsRavenTests.cs`.
- **Run (Docker)**: `docker compose up -d` — port `4500:4500`, volume `./bin/Debug/net8.0:/app`; `Dockerfile` builds librdkafka from source (Confluent.Kafka native dep).
- **Entry point**: `Program.cs` — loads `appsettings.json` (Kafka `BootstrapServers`, `GroupID`, `KafkaSubscribe` topics, `waitForClients`, `DEBUG_LOG_VIN`) and `fleet_telemetry_config_*.txt`, starts WS server + Kafka consumer.
- **`TelemetryServer.cs`** — WebSocket server. `Handle_Login` maps VIN→client, picks config variant (free/paid + `2`/`3` firmware suffix, `raven-` prefix), `SendConfigAsync` pushes config to Tesla `api/1/vehicles/fleet_telemetry_config` using the client's `accesstoken` + `regionurl`. On Tesla 401 `token expired (401)` it sends a `LoginRespone` error message to clients ≥1.60.2.0 and disposes the client (close without handshake). `SentConfig` (per-VIN) only tracks successfully sent configs. Seit connector 1.1.30 bremnt `SendConfigThrottle.cs` pro VIN: mindestens 60 s zwischen zwei Config-POSTs, nach Fehlschlägen (4xx/5xx) gestaffelt 10 min → max. 60 min; ein unterdrückter Versuch löst auch kein `Dispose()` aus, der WebSocket bleibt stehen.
- **`KafkaConnector.cs`** — consumes `tesla_telemetry_V`, `tesla_telemetry_alerts`, `tesla_telemetry_errors`; protobuf payloads (protos in `protos/`, C# generated by Grpc.Tools at build time) forwarded to WS clients by VIN.
- **`WebserverMapping.cs`** — HTTP: `/ws`, `/status`, `/metrics`, `/clients`, `/SendConfigResponses`, `/SendConfigResponse/{vin}`, `/SignalCounter`, `/SignalCounter/{vin}`, `/UpdateSubscriptions`.
- **Client-side Gegenstück** (`TeslaLogger/TelemetryConnectionWS.cs`, `TelemetryParser.handleLoginResponse`): Verbindung, die der Server binnen 15 s abreißt → Reconnect-Pause 5 s → max. 5 min (`ReconnectBackoffSec`); nach `token expired` wird nur neu verbunden, wenn das Token wirklich ein anderes ist, und ab der zweiten Ablehnung in Folge vor dem Relogin pausiert (`BackoffMs`, 60 s → max. 30 min).
- **Gotchas**: Kafka needs SSH tunnel (`Tunnel_Rootserver_Kafka.bat`) or `BootstrapServers`; `cert/fullchain.pem` required at startup; `waitForClients: true` blocks consumer start; `hsSubscription` whitelist forces `free` config; subscription list + Tasker token updates come from `rootserver.teslalogger.de`. Config-Varianten: `fleet_telemetry_config_free3.txt` enthält **keine** OutsideTemp/InsideTemp/TPMS-Felder (im Gegensatz zu `paid3`) — nach Abo-Ablaufen (Whitelist via `subscription-all.php`, 5 Tage Kulanz nach `stripe_subscription.period_end`) schaltet der Server auf `free3` um → Temperaturdaten und Dashboard-Temperatur-Linien enden an diesem Datum.

## Architecture Notes

- **DB schema**: `TeslaLogger/sqlschema.sql` — initialized into MariaDB on first Docker run.
- **Settings**: `settings.json` at runtime, `ApplicationSettings.settings` (Designer) at build time.
- **Car threads**: Each Tesla/Lucid car runs on its own `Thread` (see `Program.StartCarThread`).
- **Background tasks**: Housekeeping, geofence updates, DB migrations, telemetry sharing all run in background threads/tasks.
- **Multi-platform**: Runs on Windows, Linux (Raspberry Pi), and Docker. `Tools.RunOnLinux()` and `Tools.IsDocker()` branch logic.
- **Exception tracking**: Exceptionless integration (configurable via settings).

## Import Tools

- **TeslaFi**: `TeslaFi-Import/README.md` — mono-based, reads CSV, writes to DB.
- **Teslamate**: `Teslamate-Import/` — separate importer.
- Import stops at first Teslalogger data point. Geocoding runs after import (slow, rate-limited).

## CI/CD

- **Release** (`.github/workflows/dotnet8.yml`): .NET 8 build → Docker images → Docker Hub. Triggered on `NET8` branch.
- **Desktop** (`.github/workflows/dotnet-desktop.yml`): .NET Framework 4.8 build on `windows-2022`. Runs filtered unit tests.

## Gotchas

- No global `dotnet.json` or `.editorconfig` — project files use SDK-style with legacy properties mixed in.
- `.runsettings-old` exists but no active `.runsettings` — test results go to `TestResults/` by default.
- `packages/` directory exists (legacy NuGet restore). Modern restores go to `~/.nuget/packages`.
- Solution items include Grafana dashboard JSON files and `sqlschema.sql`.
- `TeslaLogger.csproj` (non-NET8) and `TeslaLogger.sln` still exist but are not the active build targets.
- `.vs/` directory — Visual Studio solution state, ignore in non-Windows environments.
