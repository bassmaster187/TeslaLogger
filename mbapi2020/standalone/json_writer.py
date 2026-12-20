"""Write the Mercedes car data as JSON files to the filesystem.

This class is standalone-only; upstream never imports it. One file per VIN:

    <output_dir>/<VIN>.json

File layout::

    {
      "vin": "...",
      "licenseplate": "...",
      "updated_at": "2026-12-18T12:00:00+01:00",
      "meta":    {"model": "...", "features": {...}},
      "signals": {
        "odometer.odo": {"value": 12345, "unit": "km",
                         "retrievalstatus": "VALID", "timestamp": 1766000000},
        "electric.soc": {...}
      },
      "charging_sessions": [
        {"start": "2026-12-20T01:30:00+01:00", "stop": "2026-12-20T05:00:00+01:00",
         "energy_kwh": 10.4, "cost": 3.2, "currency": "EUR",
         "type": "PRIVATE_HOME", "location": "..."}
      ]
    }

``charging_sessions`` is the account's finished charging history from the
Mercedes backend (the list the app shows). Unlike the signals it is replaced
wholly on every write, never merged.

Merge rules (the requirement "keep old signals, overwrite with new ones"):

* The file is read first and merged on signal level, so values survive restarts.
* A signal the car did not send keeps its previous value untouched - if the
  odometer did not change, the previously stored km value stays in the file.
* New signals are added; signals that only exist in the old file are kept.
* By default a fresh signal whose retrievalstatus is not VALID does not
  overwrite a previous VALID value (config: keep_valid_on_error).
"""

# ruff: noqa: INP001 - standalone script tree, intentionally not a package

from __future__ import annotations

from collections.abc import Callable
from datetime import date, datetime
import json
import logging
from pathlib import Path
from typing import Any

from custom_components.mbapi2020.car import Car, CarAttribute

LOGGER = logging.getLogger(__name__)

# Car attributes that hold signals; the attribute name becomes the signal prefix.
COMPONENTS = [
    "odometer",
    "tires",
    "wipers",
    "doors",
    "windows",
    "location",
    "electric",
    "auxheat",
    "precond",
    "binarysensors",
    "caralarm",
    "geofence_events",
]

# Car level CarAttribute properties worth exporting.
CAR_LEVEL_ATTRIBUTES = [
    "last_message_received",
    "data_collection_mode",
    "full_updatemessages_received",
    "partital_updatemessages_received",
    "last_command_type",
    "last_command_state",
    "last_command_error_code",
    "last_command_error_message",
]


def _jsonable(value: Any) -> Any:
    """Convert a value to something json.dump can serialize."""
    if value is None or isinstance(value, (bool, int, float, str)):
        return value
    if isinstance(value, (datetime, date)):
        return value.isoformat()
    if isinstance(value, dict):
        return {str(k): _jsonable(v) for k, v in value.items()}
    if isinstance(value, (list, tuple, set)):
        return [_jsonable(v) for v in value]
    return str(value)


def _serialize_attribute(attr: CarAttribute) -> dict:
    """Render one CarAttribute as a signal dict."""
    return {
        "value": _jsonable(attr.value),
        "unit": _jsonable(attr.unit),
        "retrievalstatus": attr.retrievalstatus,
        "timestamp": _jsonable(attr.timestamp),
        "display_value": _jsonable(attr.display_value),
    }


class JsonSignalWriter:
    """Merge the Car objects into per-VIN JSON files on disk."""

    def __init__(
        self,
        output_dir: str | Path,
        keep_valid_on_error: bool = True,
        include_capabilities: bool = False,
    ) -> None:
        """Initialize the writer.

        keep_valid_on_error: do not replace a stored VALID signal with a new
        one whose retrievalstatus reports an error; the previous value stays.
        include_capabilities: also export the (large) command capability dict.
        """
        self._output_dir = Path(output_dir)
        self._keep_valid_on_error = keep_valid_on_error
        self._include_capabilities = include_capabilities
        self._dirty: set[str] = set()
        self._attached: set[str] = set()
        # Finished charging sessions per VIN, handed in by main.py from
        # client.charging_transactions; None/empty until the backend list was read.
        self._sessions: dict[str, list] = {}

    def set_sessions(self, sessions_by_vin: dict[str, list]) -> None:
        """Replace the charging sessions written into the car documents."""
        self._sessions = dict(sessions_by_vin)

    def attach(self, car: Car) -> None:
        """Register the dirty-marking listener on a car and mark it once."""
        if car.finorvin in self._attached:
            return
        self._attached.add(car.finorvin)
        car.add_update_listener(self._make_listener(car.finorvin))
        self._dirty.add(car.finorvin)

    def attach_all(self, cars: dict[str, Car]) -> None:
        """Register listeners for every car, skipping the already attached ones."""
        for vin, car in cars.items():
            if vin not in self._attached:
                self.attach(car)

    def _make_listener(self, vin: str) -> Callable[[], None]:
        """Build the update listener callback for one car."""

        def _listener() -> None:
            self._dirty.add(vin)

        return _listener

    def mark_dirty(self, vin: str) -> None:
        """Schedule one car for the next flush."""
        self._dirty.add(vin)

    def build_document(self, car: Car) -> dict:
        """Collect every current signal of a car into a fresh document."""
        signals: dict[str, dict] = {}
        for component_name in COMPONENTS:
            component = getattr(car, component_name, None)
            if component is None:
                continue
            for attr_name, attr_value in vars(component).items():
                if attr_name == "name":
                    continue
                if isinstance(attr_value, CarAttribute):
                    signals[f"{component_name}.{attr_name}"] = _serialize_attribute(attr_value)

        for attr_name in CAR_LEVEL_ATTRIBUTES:
            attr_value = getattr(car, attr_name, None)
            if isinstance(attr_value, CarAttribute):
                signals[f"car.{attr_name}"] = _serialize_attribute(attr_value)

        meta: dict[str, Any] = {
            "licenseplate": car.licenseplate,
            "baumuster_description": car.baumuster_description,
            "features": _jsonable(car.features),
        }
        vehicle_information = car.vehicle_information or {}
        model = vehicle_information.get("model") or {}
        meta["model"] = model.get("model") or vehicle_information.get("modelDescription", "")
        # Extras for Teslalogger: the marketing name (e.g. "EQV 300 AVANTGARDE") and the
        # head unit software version - both come from the CAI master data, not the signals.
        meta["model_description"] = vehicle_information.get("modelDescription", "")
        meta["software_version"] = (
            vehicle_information.get("headUnitSoftwareVersion")
            or vehicle_information.get("headUnitSoftwareVersionRaw")
            or ""
        )
        if self._include_capabilities:
            meta["capabilities"] = _jsonable(car.capabilities)

        document: dict[str, Any] = {
            "vin": car.finorvin,
            "licenseplate": car.licenseplate,
            "updated_at": datetime.now().astimezone().isoformat(timespec="seconds"),
            "meta": meta,
            "signals": signals,
        }

        # Finished charging sessions from the account's Mercedes backend list; they
        # carry the energy per session that no car signal provides.
        sessions = self._sessions_for(car)
        if sessions is not None:
            document["charging_sessions"] = sessions

        return document

    def _sessions_for(self, car: Car) -> list[dict[str, Any]] | None:
        """Render the known charging sessions of a car, None when none are loaded."""
        sessions = self._sessions.get(car.finorvin)
        if not sessions:
            return None
        return [
            {
                "start": _jsonable(session.start),
                "stop": _jsonable(session.stop),
                "energy_kwh": session.energy_kwh,
                "cost": session.cost,
                "currency": session.currency,
                "type": session.session_type,
                "location": session.location_name,
            }
            for session in sessions
        ]

    def _path_for(self, vin: str) -> Path:
        """Return the output file for one VIN, sanitized for the filesystem."""
        safe = "".join(c if c.isalnum() or c in "-_." else "_" for c in vin)
        return self._output_dir / f"{safe}.json"

    def _read_previous(self, path: Path) -> dict | None:
        """Load the previous document, None when missing or unreadable."""
        try:
            with path.open(encoding="utf-8") as current_file:
                data = json.load(current_file)
            return data if isinstance(data, dict) else None
        except FileNotFoundError:
            return None
        except (OSError, json.JSONDecodeError) as err:
            LOGGER.warning("Could not read %s, starting a fresh file: %s", path, err)
            return None

    def merge(self, previous: dict | None, fresh: dict) -> dict:
        """Merge the fresh document onto the stored one.

        Old signals survive whenever the new run has nothing (better) for them,
        every stored key that the fresh run does not touch keeps its place.
        """
        if not previous:
            return fresh

        merged = dict(previous)
        merged_meta = dict(previous.get("meta") or {})
        merged_meta.update(fresh.get("meta") or {})
        merged["meta"] = merged_meta

        old_signals: dict = dict(previous.get("signals") or {})
        new_signals: dict = fresh.get("signals") or {}

        for key, new_signal in new_signals.items():
            old_signal = old_signals.get(key)
            if (
                self._keep_valid_on_error
                and old_signal is not None
                and old_signal.get("retrievalstatus") == "VALID"
                and new_signal.get("retrievalstatus") != "VALID"
            ):
                LOGGER.debug(
                    "Keeping the stored VALID value for %s, the new report says %s",
                    key,
                    new_signal.get("retrievalstatus"),
                )
                continue
            old_signals[key] = new_signal

        merged["signals"] = old_signals
        merged["vin"] = fresh.get("vin") or previous.get("vin")
        merged["licenseplate"] = fresh.get("licenseplate") or previous.get("licenseplate")
        merged["updated_at"] = fresh["updated_at"]
        # charging sessions are a complete backend list: replace, never merge.
        if "charging_sessions" in fresh:
            merged["charging_sessions"] = fresh["charging_sessions"]
        else:
            merged.pop("charging_sessions", None)
        return merged

    def flush_sync(self, cars: dict[str, Car]) -> None:
        """Merge-write every dirty car; blocking, run it in an executor."""
        if not self._dirty:
            return
        self._output_dir.mkdir(parents=True, exist_ok=True)

        for vin in list(self._dirty):
            self._dirty.discard(vin)
            car = cars.get(vin)
            if car is None:
                continue
            path = self._path_for(vin)
            document = self.merge(self._read_previous(path), self.build_document(car))
            tmp_path = path.with_suffix(".json.tmp")
            try:
                with tmp_path.open("w", encoding="utf-8") as current_file:
                    json.dump(document, current_file, indent=2, ensure_ascii=False)
                tmp_path.replace(path)
            except OSError as err:
                self._dirty.add(vin)
                LOGGER.error("Writing %s failed: %s", path, err)

    async def flush(self, hass, cars: dict[str, Car]) -> None:
        """Merge-write every dirty car in the executor."""
        await hass.async_add_executor_job(self.flush_sync, cars)
