"""One-shot vehicle list for the Teslalogger admin panel.

Logs into Mercedes ME (cached token first, password login second, exactly
like main.py), fetches the master data and prints the account's vehicles
as a JSON array on stdout::

    [{"vin": "...", "licenseplate": "...", "model": "..."}, ...]

Exit codes: 0 on success (also for an empty list), 2 on login/communication
failure. The failure reason goes to stderr as one "Error: ..." line so the
Teslalogger webserver can show it to the user.

The token cache in --data-dir may (and should) be the same directory the
daemon (main.py) uses, so the wizard does not need a fresh Mercedes login.

Usage:
    python standalone/listcars.py --username a@b.c --password s3cret \
        --region Europe --data-dir standalone/mbapi_data
"""

# ruff: noqa: INP001, T201 - standalone script tree, reports with plain prints

from __future__ import annotations

import argparse
import asyncio
import json
import logging
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
REPO_ROOT = HERE.parent

# Same import order as main.py: the shim must win over a real homeassistant.
sys.path.insert(0, str(HERE / "ha_shim"))
sys.path.insert(1, str(REPO_ROOT))

import aiohttp  # noqa: E402

from custom_components.mbapi2020.client import Client  # noqa: E402
from custom_components.mbapi2020.const import VERIFY_SSL  # noqa: E402
from custom_components.mbapi2020.errors import MBAuthError, MBAuthTemporaryError  # noqa: E402
from homeassistant.core import HomeAssistant  # noqa: E402 - shim

# Reuse the fork layer's login/token-cache flow instead of duplicating it.
# main.py only defines functions at import time; its CLI stays inactive.
from main import _close_oauth_sessions, build_entry, login  # noqa: E402

LOGGER = logging.getLogger("mbapi2020.listcars")


def collect_vehicles(masterdata: dict | None) -> list[dict]:
    """Flatten fleets and assigned vehicles exactly like main.load_cars does."""
    vehicles: list[dict] = []
    for fleet in (masterdata or {}).get("fleets", []):
        vehicles.extend(fleet.get("bookedVehicles", []))
    vehicles.extend((masterdata or {}).get("assignedVehicles", []))
    return vehicles


async def run(args: argparse.Namespace) -> list[dict]:
    """Login, read the master data and render the vehicle list."""
    data_dir = Path(args.data_dir)
    config = {
        "username": args.username,
        "password": args.password or "",
        "region": args.region,
        "pin": args.pin or "",
    }

    hass = HomeAssistant(config_dir=data_dir)
    entry = build_entry(config, data_dir / "config_entry.json")
    session = aiohttp.ClientSession(connector=aiohttp.TCPConnector(ssl=VERIFY_SSL))
    client = Client(hass, session, entry, args.region)

    result: list[dict] = []
    try:
        await client.set_rlock_mode()

        token_info = await login(client, config)
        if token_info is None:
            raise RuntimeError(
                "login failed - wrong username/password/region, or the account uses 2FA "
                "which mbapi2020 does not support"
            )

        masterdata = await client.webapi.get_user_info()
        for vehicle in collect_vehicles(masterdata):
            vin = vehicle.get("vin") or vehicle.get("fin") or ""
            if not vin:
                continue
            model = ""
            try:
                capabilities = await client.webapi.get_car_capabilities(vin)
                model = ((capabilities or {}).get("vehicle") or {}).get("modelDescription") or ""
            except (aiohttp.ClientError, MBAuthTemporaryError, MBAuthError, TimeoutError) as err:
                # The model name is a nice-to-have for the dropdown only.
                LOGGER.debug("Could not read capabilities for the vehicle: %s", err)
            result.append(
                {
                    "vin": vin,
                    "licenseplate": vehicle.get("licensePlate", vin),
                    "model": model,
                }
            )
    finally:
        # also closes the session the oauth login flow swapped in (Unclosed connector noise)
        await _close_oauth_sessions(client, session)

    return result


def main() -> None:
    """Parse the command line and print the JSON vehicle list."""
    parser = argparse.ArgumentParser(description="list the Mercedes vehicles of one account as JSON")
    parser.add_argument("--username", required=True, help="Mercedes ME account email")
    parser.add_argument("--password", default="", help="account password (only without a cached token)")
    parser.add_argument("--region", default="Europe", help="Europe | North America | Asia-Pacific | China")
    parser.add_argument("--pin", default="", help="MB PIN (not needed for the read-only listing)")
    parser.add_argument(
        "--data-dir",
        default=str(HERE / "mbapi_data"),
        help="token cache directory; share it with main.py to reuse the cached token",
    )
    args = parser.parse_args()

    logging.basicConfig(level=logging.WARNING, format="%(levelname)-7s %(name)s: %(message)s")
    # Upstream oauth logs token cache states at WARNING - for a fresh account
    # "Refresh token is missing - reauth required" is the normal start of a
    # password login, not an error. listcars reports real failures as its own
    # "Error:" line, so only oauth errors are of interest here.
    logging.getLogger("custom_components.mbapi2020.oauth").setLevel(logging.ERROR)
    # Same as in main.py: accounts without the geofencing service answer 403 on
    # every poll - permanent noise for a one-shot listing, not an error.
    logging.getLogger("custom_components.mbapi2020.webapi").setLevel(logging.WARNING)

    try:
        vehicles = asyncio.run(run(args))
    except Exception as err:  # noqa: BLE001 - every failure becomes one stderr line for the caller
        print(f"Error: {err}", file=sys.stderr)
        sys.exit(2)

    print(json.dumps(vehicles, ensure_ascii=False))


if __name__ == "__main__":
    main()
