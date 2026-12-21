"""Offline self-test for the standalone fork layer.

Run:  python standalone/selftest.py

Checks 1) that every upstream module the standalone runner needs imports
against the ha_shim without Home Assistant, and 2) that JsonSignalWriter
merges exactly as required: old signals survive, new ones overwrite.
No network access, no Mercedes account needed.
"""

# ruff: noqa: INP001, PLC0415, T201 - the shim path must be active before any
# upstream import, and the selftest reports with plain prints.

from __future__ import annotations

import asyncio
import json
from pathlib import Path
import sys
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE / "ha_shim"))
sys.path.insert(1, str(HERE.parent))


def check_imports() -> None:
    """Import the full upstream stack through the shim."""
    import custom_components.mbapi2020 as pkg  # noqa: F401
    from custom_components.mbapi2020 import _setup_car  # noqa: F401
    from custom_components.mbapi2020.charging_transactions import ChargingTransactions  # noqa: F401
    from custom_components.mbapi2020.client import Client  # noqa: F401
    from custom_components.mbapi2020.const import UNITS, UPDATE_INTERVAL  # noqa: F401
    from custom_components.mbapi2020.coordinator import MBAPI2020DataUpdateCoordinator  # noqa: F401
    from custom_components.mbapi2020.oauth import Oauth  # noqa: F401
    from custom_components.mbapi2020.repairs import assigned_vins  # noqa: F401
    from custom_components.mbapi2020.websocket import Websocket  # noqa: F401

    # Fork-layer one-shot lister for the Teslalogger admin wizard.
    import listcars  # noqa: F401

    assert UNITS["KILOMETERS"] == "km", UNITS["KILOMETERS"]
    assert UNITS["KG_PER_100KM"] == "kg/100km", UNITS["KG_PER_100KM"]


async def check_client_construction() -> None:
    """Build the shim hass + entry + real Client like main.py does."""
    import aiohttp

    from custom_components.mbapi2020.client import Client
    from homeassistant.config_entries import ConfigEntry
    from homeassistant.core import HomeAssistant

    with tempfile.TemporaryDirectory() as tmp:
        hass = HomeAssistant(config_dir=tmp)
        entry = ConfigEntry(data={"username": "x@y.z", "token": None}, options={"pin": "1234"})
        session = aiohttp.ClientSession()
        try:
            client = Client(hass, session, entry, "Europe")
            info = await client.set_rlock_mode()
            assert info["installation_type"] == "standalone"
            assert client.config_entry.options.get("pin") == "1234"
        finally:
            await session.close()


def check_json_merge() -> None:
    """Verify the merge semantics of JsonSignalWriter."""
    from json_writer import JsonSignalWriter

    from custom_components.mbapi2020.car import Car, CarAttribute

    with tempfile.TemporaryDirectory() as tmp:
        out = Path(tmp)
        writer = JsonSignalWriter(out)

        car = Car("VIN123")
        car.licenseplate = "B MB 123"
        car.vehicle_information = {
            "modelDescription": "EQV 300 AVANTGARDE",
            "headUnitSoftwareVersion": "11.0.9 (D)",
        }
        car.odometer = type("O", (), {})()
        car.electric = type("E", (), {})()
        car.odometer.odo = CarAttribute(12345, "VALID", 1)
        car.electric.soc = CarAttribute(80, "VALID", 1)

        cars = {"VIN123": car}
        writer.attach(car)
        writer.flush_sync(cars)

        doc = json.loads((out / "VIN123.json").read_text(encoding="utf-8"))
        assert doc["signals"]["odometer.odo"]["value"] == 12345, doc
        assert doc["signals"]["electric.soc"]["value"] == 80
        assert doc["meta"]["model_description"] == "EQV 300 AVANTGARDE", doc["meta"]
        assert doc["meta"]["software_version"] == "11.0.9 (D)", doc["meta"]

        # Update only the SoC; the odometer is not re-sent and must survive.
        car.electric.soc = CarAttribute(75, "VALID", 2)
        writer.mark_dirty("VIN123")
        writer.flush_sync(cars)
        doc = json.loads((out / "VIN123.json").read_text(encoding="utf-8"))
        assert doc["signals"]["odometer.odo"]["value"] == 12345, "old km stand lost!"
        assert doc["signals"]["electric.soc"]["value"] == 75, "new value not written!"

        # A NOT_RECEIVED report must not clobber the stored VALID value.
        car.odometer.odo = CarAttribute(None, "NOT_RECEIVED", 3)
        writer.mark_dirty("VIN123")
        writer.flush_sync(cars)
        doc = json.loads((out / "VIN123.json").read_text(encoding="utf-8"))
        assert doc["signals"]["odometer.odo"]["value"] == 12345, "VALID value clobbered!"

        # A later VALID report wins again.
        car.odometer.odo = CarAttribute(12350, "VALID", 4)
        writer.mark_dirty("VIN123")
        writer.flush_sync(cars)
        doc = json.loads((out / "VIN123.json").read_text(encoding="utf-8"))
        assert doc["signals"]["odometer.odo"]["value"] == 12350

        # Signals removed from the car object stay in the file (old signals kept).
        del car.odometer.odo
        writer.mark_dirty("VIN123")
        writer.flush_sync(cars)
        doc = json.loads((out / "VIN123.json").read_text(encoding="utf-8"))
        assert doc["signals"]["odometer.odo"]["value"] == 12350, "removed signal lost!"


def main() -> None:
    """Run every check."""
    check_imports()
    print("imports: OK")
    asyncio.run(check_client_construction())
    print("client construction: OK")
    check_json_merge()
    print("json merge: OK")
    print("selftest passed")


if __name__ == "__main__":
    main()
