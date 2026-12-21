"""Run mbapi2020 without Home Assistant and dump car data as JSON files.

Entry point of the standalone fork layer. It mirrors the setup order of
custom_components/mbapi2020/__init__.py (async_setup_entry) but drives the
upstream client directly instead of creating entities, and writes every
update into <output_dir>/<VIN>.json through JsonSignalWriter.

Usage:
    python standalone/main.py --config standalone/config.yaml

Nothing inside custom_components/ is modified, so upstream merges cleanly.
"""

# ruff: noqa: INP001 - standalone script tree, intentionally not a package

from __future__ import annotations

import argparse
import asyncio
import json
import logging
import os
from pathlib import Path
import sys
import time

HERE = Path(__file__).resolve().parent
REPO_ROOT = HERE.parent

# The ha_shim package must win over a real homeassistant installation, and the
# repo root makes custom_components.mbapi2020 importable without installing it.
sys.path.insert(0, str(HERE / "ha_shim"))
sys.path.insert(1, str(REPO_ROOT))

import aiohttp  # noqa: E402
from json_writer import JsonSignalWriter  # noqa: E402 - fork layer
import yaml  # noqa: E402

from custom_components.mbapi2020 import _setup_car  # noqa: E402 - upstream, reused as-is
from custom_components.mbapi2020.client import Client  # noqa: E402
from custom_components.mbapi2020.const import (  # noqa: E402
    CONF_DEBUG_FILE_SAVE,
    CONF_EXCLUDED_CARS,
    CONF_FT_DISABLE_CAPABILITY_CHECK,
    CONF_PIN,
    CONF_REGION,
    DOMAIN,
    UPDATE_INTERVAL,
    VERIFY_SSL,
)
from custom_components.mbapi2020.errors import (  # noqa: E402
    MBAuth2FAError,
    MBAuthError,
    MBAuthTemporaryError,
    MBLegalTermsError,
    WebsocketError,
)
from custom_components.mbapi2020.helper import LogHelper as loghelper  # noqa: E402
from homeassistant.config_entries import ConfigEntry  # noqa: E402 - shim
from homeassistant.core import HomeAssistant  # noqa: E402 - shim

LOGGER = logging.getLogger(f"{DOMAIN}.standalone")

INITIAL_DATALOAD_TIMEOUT = 30
RECONNECT_DELAY = 60


def load_config(path: Path) -> dict:
    """Read the YAML configuration file."""
    with path.open(encoding="utf-8") as current_file:
        config = yaml.safe_load(current_file) or {}
    if not config.get("username"):
        raise SystemExit("config.yaml needs at least 'username'.")
    return config


def build_entry(config: dict, entry_file: Path) -> ConfigEntry:
    """Create the config entry, reusing the stored token/device_guid.

    The entry replaces Home Assistant's config entry store: oauth.py updates
    entry.data["token"] through hass.config_entries, and persist() writes the
    token back to disk so restarts do not need a fresh login.
    """
    stored: dict = {}
    if entry_file.exists():
        try:
            with entry_file.open(encoding="utf-8") as current_file:
                stored = json.load(current_file)
        except (OSError, json.JSONDecodeError) as err:
            LOGGER.warning("Could not read %s, starting a fresh login: %s", entry_file, err)

    entry = ConfigEntry(
        entry_id="mbapi-standalone",
        title=f"{config['username']} (Region: {config.get('region', 'Europe')})",
        unique_id=f"{config['username']}-{config.get('region', 'Europe')}",
        data={
            "username": config["username"],
            "password": config.get("password", ""),
            "token": (stored.get("data") or {}).get("token"),
            "device_guid": (stored.get("data") or {}).get("device_guid"),
        },
        options={
            CONF_REGION: config.get("region", "Europe"),
            CONF_PIN: config.get("pin", ""),
            CONF_EXCLUDED_CARS: config.get("excluded_cars", []),
            CONF_FT_DISABLE_CAPABILITY_CHECK: config.get("cap_check_disabled", False),
            CONF_DEBUG_FILE_SAVE: config.get("debug_save", False),
        },
    )

    def _persist() -> None:
        entry_file.parent.mkdir(parents=True, exist_ok=True)
        # The pid keeps the temp name unique: the wizard (listcars.py) and the daemon
        # share this directory, and two concurrent writers must not steal each other's
        # temp file before the atomic replace - that lost race showed up in the field
        # as a confusing "[Errno 2] No such file or directory: *.json.tmp -> *.json".
        tmp = entry_file.with_name(f"{entry_file.name}.{os.getpid()}.tmp")
        try:
            with tmp.open("w", encoding="utf-8") as current_file:
                json.dump(entry.as_dict(), current_file, indent=2, ensure_ascii=False)
            tmp.replace(entry_file)
        finally:
            if tmp.exists():
                tmp.unlink(missing_ok=True)

    entry.persist = _persist
    _persist()
    return entry


async def login(client: Client, config: dict) -> dict | None:
    """Get a valid token: cached/refreshed first, interactive login second."""
    try:
        token_info = await client.oauth.async_get_cached_token()
    except (aiohttp.ClientError, TimeoutError, MBAuthTemporaryError) as err:
        LOGGER.warning("Can not reach the MB OAuth API yet: %s", err)
        return None

    if token_info is not None:
        return token_info

    if not config.get("password"):
        LOGGER.error("No usable token and no 'password' in config.yaml - cannot log in.")
        return None

    try:
        return await client.oauth.async_login_new(config["username"], config["password"])
    except MBAuth2FAError as err:
        LOGGER.error("Login failed: %s - accounts with 2FA are not supported.", err)
        return None
    except MBLegalTermsError as err:
        LOGGER.error("Login failed: %s", err)
        return None
    except MBAuthError as err:
        LOGGER.error("Login failed: %s", err)
        return None


async def load_cars(hass: HomeAssistant, client: Client, entry: ConfigEntry) -> list[str]:
    """Fetch the account's vehicle list and register every car with the client."""
    bff_app_config = await client.webapi.get_config()
    masterdata = await client.webapi.get_user_info()

    vehicles: list[dict] = []
    for fleet in (masterdata or {}).get("fleets", []):
        fleet_vehicles = fleet.get("bookedVehicles", [])
        vehicles.extend(fleet_vehicles)
    vehicles.extend((masterdata or {}).get("assignedVehicles", []))

    if not vehicles:
        LOGGER.error("No cars found. Please check your account/credentials or excluded_cars.")

    for car in vehicles:
        await _setup_car(hass, _CoordinatorShim(client), entry, car, bff_app_config)

    return list(client.cars)


class _CoordinatorShim:
    """_setup_car only needs ``coordinator.client``; no HA coordinator is used."""

    def __init__(self, client: Client) -> None:
        """Wrap the upstream client."""
        self.client = client


def _store_sessions(writer: JsonSignalWriter, client: Client) -> None:
    """Hand the per-car charging sessions of the account to the JSON writer."""
    writer.set_sessions(
        {vin: client.charging_transactions.sessions_for(vin) for vin in client.cars}
    )


async def run(config: dict) -> None:
    """Run the standalone collector until interrupted."""
    data_dir = Path(config.get("data_dir", HERE / "mbapi_data"))
    output_dir = Path(config.get("output_dir", HERE / "mbapi_out"))
    poll_interval = float(config.get("poll_interval", UPDATE_INTERVAL.total_seconds()))
    write_interval = float(config.get("write_interval", 15))
    region = config.get("region", "Europe")

    hass = HomeAssistant(config_dir=data_dir)
    entry = build_entry(config, data_dir / "config_entry.json")
    session = aiohttp.ClientSession(connector=aiohttp.TCPConnector(ssl=VERIFY_SSL))
    client = Client(hass, session, entry, region)
    writer = JsonSignalWriter(
        output_dir,
        keep_valid_on_error=bool(config.get("keep_valid_on_error", True)),
        include_capabilities=bool(config.get("include_capabilities", False)),
    )

    dataload_complete = asyncio.Event()
    connect_task = None

    async def _on_dataload_complete() -> None:
        """Upstream fires this once every car delivered a full data set."""
        dataload_complete.set()
        writer.attach_all(client.cars)
        await writer.flush(hass, client.cars)

    try:
        await client.set_rlock_mode()

        token_info = await login(client, config)
        if token_info is None:
            raise SystemExit("Login failed - fix config.yaml and restart.")

        await load_cars(hass, client, entry)
        for vin in client.cars:
            LOGGER.info("Car set up: %s (%s)", loghelper.Mask_VIN(vin), client.cars[vin].licenseplate)
        writer.attach_all(client.cars)

        # The account's finished charging sessions carry the energy per session;
        # ChargingTransactions gates its own hourly fetch.
        await client.charging_transactions.async_update()
        _store_sessions(writer, client)

        connect_task = hass.loop.create_task(_websocket_loop(client, _on_dataload_complete))
        try:
            await asyncio.wait_for(dataload_complete.wait(), INITIAL_DATALOAD_TIMEOUT)
        except TimeoutError:
            LOGGER.warning(
                "No full data set for every car within %s s - filling in what REST offers.",
                INITIAL_DATALOAD_TIMEOUT,
            )
            await asyncio.gather(*(client.update_poll_states(vin) for vin in client.cars))

        await writer.flush(hass, client.cars)

        last_reauth_attempt = 0.0
        last_poll = 0.0
        while True:
            await asyncio.sleep(write_interval)
            writer.attach_all(client.cars)
            await writer.flush(hass, client.cars)

            if not dataload_complete.is_set():
                continue

            # Poll like the HA coordinator does, on its own interval.
            now = time.monotonic()
            if now - last_poll < poll_interval:
                continue
            last_poll = now
            try:
                for vin in list(client.cars):
                    await client.update_poll_states(vin)
                if await client.charging_transactions.async_update():
                    LOGGER.info(
                        "Charging sessions re-read: %s",
                        ", ".join(
                            f"{loghelper.Mask_VIN(vin)} "
                            f"{len(client.charging_transactions.sessions_for(vin))}"
                            for vin in client.cars
                        ) or "none",
                    )
                _store_sessions(writer, client)
            except (aiohttp.ClientError, TimeoutError, MBAuthError, MBAuthTemporaryError) as err:
                LOGGER.warning("Polling failed: %s", err)
                if now - last_reauth_attempt > 300:
                    last_reauth_attempt = now
                    new_token = await login(client, config)
                    if new_token is None:
                        LOGGER.error("Re-auth failed; the websocket keeps retrying on its own.")
    except (KeyboardInterrupt, asyncio.CancelledError):
        LOGGER.info("Interrupted, shutting down.")
    finally:
        if connect_task is not None:
            connect_task.cancel()
        await writer.flush(hass, client.cars)
        await _close_oauth_sessions(client, session)


async def _close_oauth_sessions(client: Client, session: aiohttp.ClientSession) -> None:
    """Close the aiohttp session plus the one the login flow replaced it with.

    custom_components/mbapi2020/oauth.py swaps in its own ClientSession during
    the interactive login; without closing it the interpreter shutdown ends with
    a noisy "ERROR asyncio: Unclosed connector".
    """
    oauth_session = getattr(client.oauth, "_session", None)
    if oauth_session is not None and oauth_session is not session and not oauth_session.closed:
        await oauth_session.close()
    if not session.closed:
        await session.close()


async def _websocket_loop(client: Client, on_dataload_complete) -> None:
    """Keep the upstream websocket alive, reconnecting after hard failures."""
    while True:
        try:
            await client.attempt_connect(on_dataload_complete, None)
            # async_connect only returns when its reader/queue tasks ended.
            # For a parked car this is the normal lifecycle (upstream closes the
            # websocket to avoid throttling) - real connect errors log as error.
            LOGGER.debug("Websocket handler ended - reconnecting in %s s", RECONNECT_DELAY)
            await asyncio.sleep(RECONNECT_DELAY)
        except (WebsocketError, aiohttp.ClientError, MBAuthError) as err:
            LOGGER.error("Websocket connect failed: %s - retrying in %s s", err, RECONNECT_DELAY)
            await asyncio.sleep(RECONNECT_DELAY)


def main() -> None:
    """Parse the command line and start the async runner."""
    parser = argparse.ArgumentParser(description="mbapi2020 standalone JSON collector")
    parser.add_argument("--config", default=str(HERE / "config.yaml"), help="path to config.yaml")
    args = parser.parse_args()

    config = load_config(Path(args.config))

    logging.basicConfig(
        level=getattr(logging, str(config.get("log_level", "INFO")).upper(), logging.INFO),
        format="%(levelname)-7s %(name)s: %(message)s",  # Teslalogger prepends its own timestamp
    )
    # The upstream client logs websocket frames verbosely at DEBUG level.
    # Accounts without the geofencing service get a 403 on every poll cycle,
    # which upstream logs at INFO - that is permanent noise, not an error.
    # (Upstream modules log under their module name, not under DOMAIN.)
    logging.getLogger("custom_components.mbapi2020.webapi").setLevel(logging.WARNING)

    try:
        asyncio.run(run(config))
    except SystemExit as err:
        LOGGER.error("%s", err)
        sys.exit(1)


if __name__ == "__main__":
    main()
