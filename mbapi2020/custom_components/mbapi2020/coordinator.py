"""DataUpdateCoordinator class for the MBAPI2020 Integration."""

from __future__ import annotations

import asyncio
import logging
from typing import Any

from awesomeversion import AwesomeVersion

from homeassistant.config_entries import ConfigEntry
from homeassistant.const import __version__ as HAVERSION
from homeassistant.core import HomeAssistant, callback
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.entity_platform import async_get_platforms
from homeassistant.helpers.update_coordinator import DataUpdateCoordinator

from .car import Car
from .client import Client
from .const import CONF_REGION, DOMAIN, MERCEDESME_COMPONENTS, UPDATE_INTERVAL, VERIFY_SSL
from .errors import MbapiError
from .helper import LogHelper as loghelper

LOGGER = logging.getLogger(__name__)

# Version threshold for config_entry setting in options flow
# See: https://github.com/home-assistant/core/pull/127980
HA_DATACOORDINATOR_CONTEXTVAR_VERSION_THRESHOLD = "2025.07.99"


class MBAPI2020DataUpdateCoordinator(DataUpdateCoordinator[dict[str, Any]]):
    """DataUpdateCoordinator class for the MBAPI2020 Integration."""

    def __init__(self, hass: HomeAssistant, config_entry: ConfigEntry) -> None:
        """Initialize."""

        self.hass: HomeAssistant = hass
        self.config_entry: ConfigEntry = config_entry
        self.initialized: bool = False
        self.entry_setup_complete: bool = False
        # Daily websocket pause (ws_pause.WsPauseScheduler), None when switched off.
        self.ws_pause = None
        self._entry_setup_lock = asyncio.Lock()
        # Set once the websocket (or a fallback) delivered the initial car data.
        self.dataload_complete = asyncio.Event()
        # While async_setup_entry runs, it forwards the platforms itself.
        self.setup_in_progress: bool = True
        session = async_get_clientsession(hass, VERIFY_SSL)

        # Find the right way to migrate old configs
        region = config_entry.data.get(CONF_REGION, None)
        if region is None:
            region = "Europe"

        self.client = Client(hass, session, config_entry, region)

        if AwesomeVersion(HAVERSION) < HA_DATACOORDINATOR_CONTEXTVAR_VERSION_THRESHOLD:
            super().__init__(hass, LOGGER, name=DOMAIN, update_interval=UPDATE_INTERVAL)
        else:
            super().__init__(hass, LOGGER, name=DOMAIN, config_entry=config_entry, update_interval=UPDATE_INTERVAL)

    async def _async_update_data(self) -> dict[str, Car]:
        """Update data via library."""

        if self.entry_setup_complete:
            try:
                for vin in self.client.cars:
                    await self.client.update_poll_states(vin)
            except Exception as err:
                raise MbapiError from err

            await self._async_update_charging_transactions()

        return {}  # self.client.cars

    async def _async_update_charging_transactions(self) -> None:
        """Read the charging sessions of the account and create their sensors.

        The sensors of a car only exist once the backend lists a session for
        it, so a fresh list is followed by the check for missing sensors.
        """
        if not await self.client.charging_transactions.async_update():
            return

        for vin in list(self.client.cars):
            if self.client.charging_transactions.has_sessions(vin):
                await self.check_missing_sensors_for_vin(vin)

    async def on_dataload_complete(self):
        """Signal that the initial car data is loaded and create the entities.

        While async_setup_entry is still running, only the event is set: the
        setup forwards the platforms itself, so Home Assistant waits for them
        inside the entry setup. Later calls (fallback timer after a setup
        timeout) forward the platforms here.
        """
        self.client._dataload_complete_fired = True
        self.dataload_complete.set()

        if self.setup_in_progress:
            LOGGER.debug("Car data load complete - entity creation follows in the entry setup")
            return

        await self.async_forward_platforms()

    async def async_forward_platforms(self):
        """Create the entities once.

        The lock is required because this can be called concurrently from the
        entry setup and from the fallback timer in the client. Home Assistant
        does not guard against forwarding an entry twice while the entry setup
        is still in progress, so a second call would raise
        "Config entry ... has already been setup!" for every platform.
        """
        async with self._entry_setup_lock:
            if not self.entry_setup_complete:
                LOGGER.info("Car Load complete - start sensor creation")
                await self.hass.config_entries.async_forward_entry_setups(self.config_entry, MERCEDESME_COMPONENTS)
                self.entry_setup_complete = True

            self.client._dataload_complete_fired = True

    async def ws_connect(self):
        """Register handlers and connect to the websocket."""
        await self.client.attempt_connect(self.on_dataload_complete, self)

    @callback
    async def check_missing_sensors_for_vin(self, vin: str):
        """Check for newly available sensors after vep_updates."""
        if not self.entry_setup_complete:
            return

        from .binary_sensor import create_missing_binary_sensors_for_car  # noqa: PLC0415
        from .sensor import create_missing_sensors_for_car  # noqa: PLC0415

        car = self.client.cars.get(vin)
        if not car:
            return

        platforms = async_get_platforms(self.hass, "mbapi2020")
        sensor_platform = None
        binary_sensor_platform = None
        for platform in platforms:
            if platform.domain == "sensor":
                sensor_platform = platform
            elif platform.domain == "binary_sensor":
                binary_sensor_platform = platform

        total_count = 0

        if sensor_platform and hasattr(sensor_platform, "async_add_entities"):
            count = await create_missing_sensors_for_car(car, self, sensor_platform.async_add_entities)
            total_count += count

        if binary_sensor_platform and hasattr(binary_sensor_platform, "async_add_entities"):
            count = await create_missing_binary_sensors_for_car(car, self, binary_sensor_platform.async_add_entities)
            total_count += count

        if total_count > 0:
            LOGGER.info("Added %d missing sensors/binary_sensors for %s", total_count, loghelper.Mask_VIN(vin))
