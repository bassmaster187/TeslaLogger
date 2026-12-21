# mbapi2020 standalone – Fork-Ebene für Teslalogger

Dieser Fork führt die Upstream-Integration **ohne Home Assistant** aus und
schreibt alle Fahrzeugsignale als JSON-Dateien ins Dateisystem (eine Datei pro
VIN) – gedacht als Datenquelle für Teslalogger. Es werden **keinerlei Daten an
Home Assistant** gesendet und es gibt **keine Abhängigkeit** von einer
Home-Assistant-Installation.

## Golden rule: Upstream-Code bleibt unangetastet

Unter `custom_components/` wird **keine einzige Zeile** verändert. Die gesamte
Fork-Ebene lebt in diesem Ordner `standalone/` (plus `Dockerfile` und
`AGENTS.md`). Der Upstream-Code wird nur *importiert*; `ha_shim/` liefert die
wenigen `homeassistant.*`-Namen, die `client.py`, `oauth.py`, `websocket.py`
und `repairs.py` zur Laufzeit brauchen.

Dadurch bleibt das Update auf neue Maintainer-Versionen konfliktfrei:

```bash
git fetch upstream
git merge upstream/master      # custom_components/ ist bei uns unverändert
python standalone/selftest.py  # fängt Upstream-API-Änderungen ab
```

Falls der Maintainer neue `homeassistant.*`-Importe einführt, meldet der
Selftest einen konkreten ImportError – dann genügt es, den fehlenden Namen im
Shim zu ergänzen.

## Was gemacht wird

1. Login bei Mercedes ME (`async_login_new`). Der Token wird in
   `mbapi_data/config_entry.json` gecacht und automatisch erneuert – das
   Passwort wird nur für die allererste Anmeldung gebraucht.
2. Mercedes-WebSocket (Push) verbinden, exakt wie die HA-Integration.
3. Nach jedem Push (Car-Objekt `publish_updates`) wird das betroffene VIN als
   „dirty“ markiert.
4. Alle `write_interval` Sekunden werden die dirty Fahrzeuge in
   `mbapi_out/<VIN>.json` zusammengeführt. Zusätzlich pollt der Client im
   `poll_interval` (wie der HA-Coordinator) REST-Nachzüge (z. B. Geofencing).

## Merge-Semantik der JSON-Dateien

- Signale sind keyed als `component.attribute` (z. B. `odometer.odo`) mit
  `value`, `unit`, `retrievalstatus`, `timestamp`, `display_value`.
- Die vorhandene Datei wird zuerst gelesen und auf Signalebene zusammengeführt:
  Ein Signal, das der Wagen nicht erneut sendet, **behält seinen bisherigen
  Wert** – ein gleich gebliebener km-Stand überlebt also auch einen Neustart.
- Neue Werte überschreiben die gespeicherten.
- `keep_valid_on_error: true` (Standard): Ein frischer Messwert, dessen
  `retrievalstatus` nicht `VALID` ist, überschreibt einen gespeicherten
  `VALID`-Wert **nicht**.

## Aufbau

| Datei | Zweck |
|-------|-------|
| `ha_shim/homeassistant/` | minimales Fake-`homeassistant`-Paket (Imports + Laufzeit-Helfer) |
| `main.py` | Einstiegspunkt; spiegelt `async_setup_entry` ohne Entities |
| `json_writer.py` | `JsonSignalWriter`: serialisiert und merged die Per-VIN-Dateien |
| `listcars.py` | Einmal-Auswurf der Fahrzeugliste eines Accounts als JSON (Teslalogger-Admin-Wizard); nutzt denselben Token-Cache wie `main.py` |
| `selftest.py` | Offline-Test: Imports, Client-Aufbau, Merge-Semantik |
| `config.example.yaml` | Konfigurationsvorlage (als `config.yaml` kopieren) |
| `docker-compose.yml` | Betrieb neben Teslalogger mit geteiltem Ausgabe-Volume |
| `requirements.txt` | Laufzeit-Abhängigkeiten |

## Ausführen

```bash
cp standalone/config.example.yaml standalone/config.yaml   # Zugangsdaten eintragen
pip install -r standalone/requirements.txt
python standalone/selftest.py                              # Offline-Plausibilität
python standalone/main.py --config standalone/config.yaml  # sammelt und schreibt JSON
```

Der Prozess läuft dauerhaft (Strg-C beendet ihn sauber und schreibt zuletzt noch
einmal). `standalone/config.yaml`, `mbapi_data/`, `mbapi_out/` und Logs sind
git-ignoriert – niemals Zugangsdaten oder Tokens committen.

### Docker (z. B. auf dem Pi neben Teslalogger)

```bash
docker compose -f standalone/docker-compose.yml up -d --build
```

Das `mbapi_out`-Volume auf ein Verzeichnis zeigen, das Teslalogger lesen kann –
dort landet eine `<VIN>.json` pro Fahrzeug.

## JSON-Aufbau (Beispiel, gekürzt)

```json
{
  "vin": "W1V...",
  "licenseplate": "SU-KI 218E",
  "updated_at": "2026-12-18T17:51:44+01:00",
  "meta": { "licenseplate": "...", "baumuster_description": "...",
            "model": "...", "features": { "dcCharging": true } },
  "signals": {
    "odometer.odo":          {"value": 28282, "unit": "KILOMETERS", "retrievalstatus": "VALID", "timestamp": ...},
    "electric.soc":          {"value": 41,    "unit": "PERCENT",    "retrievalstatus": "VALID", "timestamp": ...},
    "location.positionLat":  {"value": "50,658545", "retrievalstatus": "VALID", "timestamp": ...}
  }
}
```

Signalfamilien: `odometer`, `tires`, `wipers`, `doors`, `windows`, `location`,
`electric`, `auxheat`, `precond`, `binarysensors`, `caralarm`,
`geofence_events` sowie car-level `car.*` (z. B. `car.last_message_received`,
`car.data_collection_mode`). `meta` enthält zusätzlich `model_description`
(z. B. „EQV 300 AVANTGARDE“) und `software_version` (Head-Unit-Version) aus
den CAI-Stammdaten.

## Bewusste Entscheidung: Mercedes-Rohwerte

`unit` enthält die Mercedes-Rohtokens (`KILOMETERS`, `PERCENT`) und Latitude/
Longitude kommen als String mit Komma (`"50,658545"`). Das ist Absicht
(original-treue Daten). Eine Normalisierung (`km`/`%`, Komma→Punkt) ist als
zusätzlicher, merge-sicherer Schalter möglich – bisher aber bewusst nicht aktiv.
