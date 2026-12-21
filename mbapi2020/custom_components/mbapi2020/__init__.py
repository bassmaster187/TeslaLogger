"""The MercedesME 2020 integration."""

from __future__ import annotations

import asyncio
from collections.abc import Callable, Coroutine, Sequence
from dataclasses import dataclass
from datetime import datetime
import time
from typing import Any

import aiohttp
import voluptuous as vol

from custom_components.mbapi2020.car import Car, CarAttribute, RcpOptions
from custom_components.mbapi2020.client import command_capability_features
from custom_components.mbapi2020.const import (
    ATTR_MB_MANUFACTURER,
    CONF_ENABLE_CHINA_GCJ_02,
    CONF_FT_DISABLE_CAPABILITY_CHECK,
    CONF_OVERWRITE_PRECONDNOW,
    DOMAIN,
    LOGGER,
    LOGIN_BASE_URI,
    MERCEDESME_COMPONENTS,
    STATE_CONFIRMATION_DURATION,
    UNITS,
    SensorConfigFields as scf,
)
from custom_components.mbapi2020.coordinator import MBAPI2020DataUpdateCoordinator
from custom_components.mbapi2020.errors import MBAuthTemporaryError, WebsocketError
from custom_components.mbapi2020.helper import LogHelper as loghelper
from custom_components.mbapi2020.repairs import (
    assigned_vins,
    async_delete_vehicle_unassigned_issue,
    async_manage_vehicle_unassigned_issues,
    registered_vins,
)
from custom_components.mbapi2020.services import setup_services
from custom_components.mbapi2020.ws_pause import WsPauseScheduler, pause_enabled, pause_start_hour
from homeassistant.config_entries import ConfigEntry
from homeassistant.core import CALLBACK_TYPE, HomeAssistant, callback
from homeassistant.exceptions import (
    ConfigEntryAuthFailed,
    ConfigEntryError,
    ConfigEntryNotReady,
    ServiceValidationError,
)
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers.device_registry import DeviceInfo
from homeassistant.helpers.entity import Entity, EntityDescription
from homeassistant.helpers.entity_platform import AddEntitiesCallback
from homeassistant.helpers.event import async_call_later
from homeassistant.helpers.typing import ConfigType
from homeassistant.helpers.update_coordinator import CoordinatorEntity
from homeassistant.util import slugify

CONFIG_SCHEMA = vol.Schema({DOMAIN: vol.Schema({})}, extra=vol.ALLOW_EXTRA)

# Wall-clock seconds async_setup_entry waits for the first full data set of every car.
INITIAL_DATALOAD_TIMEOUT = 30


async def async_setup(hass: HomeAssistant, config: ConfigType) -> bool:
    """Set up MBAPI2020."""
    LOGGER.debug("Start async_setup - Initializing services.")
    hass.data.setdefault(DOMAIN, {})
    setup_services(hass)

    return True


async def _setup_car(
    hass: HomeAssistant,
    coordinator: MBAPI2020DataUpdateCoordinator,
    config_entry: ConfigEntry,
    car: dict,
    bff_app_config: dict,
) -> None:
    """Fetch the capabilities of a single car and register it with the client.

    Split out of async_setup_entry to keep that function within the configured
    complexity limit; the body is otherwise unchanged.
    """
    # Check if the car has a separate VIN key, if not, use the FIN.
    vin = car.get("vin")
    if vin is None:
        vin = car.get("fin")
        LOGGER.debug(
            "VIN not found in masterdata. Used FIN %s instead.",
            loghelper.Mask_VIN(vin),
        )

    # Car is excluded, we do not add this
    if vin in config_entry.options.get("excluded_cars", ""):
        return

    features: dict[str, bool] = {}
    vehicle_information: dict = {}
    # Initialised up front: the command capabilities call below can fail, and
    # the value is still assigned to the car further down.
    capabilities = None

    try:
        car_capabilities = await coordinator.client.webapi.get_car_capabilities(vin)
        hass.async_add_executor_job(
            coordinator.client.write_debug_json_output,
            car_capabilities,
            f"cai-{loghelper.Mask_VIN(vin)}-",
            True,
        )
        if car_capabilities and "features" in car_capabilities:
            features.update(car_capabilities["features"])
        if car_capabilities and "vehicle" in car_capabilities:
            vehicle_information = car_capabilities["vehicle"]
    except aiohttp.ClientError:
        # For some cars a HTTP401 is raised when asking for capabilities, see github issue #83
        LOGGER.info(
            "Car Capabilities not available for the car with VIN %s.",
            loghelper.Mask_VIN(vin),
        )

    try:
        capabilities = await coordinator.client.webapi.get_car_capabilities_commands(vin)
        hass.async_add_executor_job(
            coordinator.client.write_debug_json_output,
            capabilities,
            f"ca-{loghelper.Mask_VIN(vin)}-",
            True,
        )
        features.update(command_capability_features(capabilities))
    except aiohttp.ClientError:
        # For some cars a HTTP401 is raised when asking for capabilities, see github issue #83
        # We just ignore the capabilities
        LOGGER.info(
            "Command Capabilities not available for the car with VIN %s. Make sure you disable the capability check in the option of this component.",
            loghelper.Mask_VIN(vin),
        )

    rcp_options = RcpOptions()
    rcp_supported = False  # await coordinator.client.webapi.is_car_rcp_supported(vin)
    LOGGER.debug("RCP supported for car %s: %s", loghelper.Mask_VIN(vin), rcp_supported)
    setattr(rcp_options, "rcp_supported", CarAttribute(rcp_supported, "VALID", 0))

    current_car = Car(vin)
    current_car.licenseplate = car.get("licensePlate", vin)
    # Both levels are optional in masterdata, so walk the dicts defensively
    # instead of defaulting to a string and calling .get on it.
    sales_information = car.get("salesRelatedInformation") or {}
    baumuster = sales_information.get("baumuster") or {}
    current_car.baumuster_description = baumuster.get("baumusterDescription", "")
    if not current_car.licenseplate.strip():
        current_car.licenseplate = vin
    current_car.features = features
    current_car.vehicle_information = vehicle_information
    current_car.masterdata = car
    current_car.app_configuration = bff_app_config
    current_car.rcp_options = rcp_options
    current_car.capabilities = capabilities
    current_car.last_message_received = int(round(time.time() * 1000))
    current_car.is_owner = car.get("isOwner")

    if config_entry.options.get(CONF_OVERWRITE_PRECONDNOW, False):
        current_car.features["precondNow"] = True

    coordinator.client.cars[vin] = current_car
    # await coordinator.client.update_poll_states(vin)

    LOGGER.debug("Init - car added - %s", loghelper.Mask_VIN(current_car.finorvin))


async def async_setup_entry(hass: HomeAssistant, config_entry: ConfigEntry):
    """Set up MercedesME 2020 from a config entry."""
    LOGGER.debug("Start async_setup_entry.")

    try:
        coordinator = MBAPI2020DataUpdateCoordinator(hass, config_entry)
        hass.data.setdefault(DOMAIN, {})[config_entry.entry_id] = coordinator

        await coordinator.client.set_rlock_mode()

        try:
            token_info = await coordinator.client.oauth.async_get_cached_token()
        except (aiohttp.ClientError, TimeoutError, MBAuthTemporaryError) as err:
            LOGGER.warning("Can not connect to MB OAuth API %s. Will try again.", LOGIN_BASE_URI)
            LOGGER.debug("Can not connect to MB OAuth API %s. Will try again. %s", LOGIN_BASE_URI, err)
            raise ConfigEntryNotReady from err

        if token_info is None:
            LOGGER.error("Authentication failed. Please reauthenticate.")
            raise ConfigEntryAuthFailed

        bff_app_config = await coordinator.client.webapi.get_config()
        masterdata = await coordinator.client.webapi.get_user_info()
        hass.async_add_executor_job(coordinator.client.write_debug_json_output, bff_app_config, "app", True)
        hass.async_add_executor_job(coordinator.client.write_debug_json_output, masterdata, "md", True)

        vehicles = []

        if not masterdata:
            LOGGER.error("No masterdata found. Please check your account/credentials.")
            raise ConfigEntryNotReady("No masterdata found. Please check your account/credentials.")

        for fleet in masterdata.get("fleets", []):
            company_id = fleet.get("companyId")
            fleet_id = fleet.get("fleetId")
            LOGGER.debug(
                "Fleet %s with company %s found. Collectting car information.",
                fleet.get("fleetName", "unknown fleet name"),
                fleet.get("companyName", "unknown company"),
            )
            fleet_info = await coordinator.client.webapi.get_fleet_info(company_id, fleet_id)
            hass.async_add_executor_job(
                coordinator.client.write_debug_json_output,
                fleet_info,
                f"fleet_{company_id}_{fleet_id}",
                True,
            )

            vehicles.extend(fleet.get("bookedVehicles", []))

        vehicles.extend(masterdata.get("assignedVehicles", []))

        # A car removed from the account keeps its device; point the user to it.
        if (assigned := assigned_vins(masterdata)) is not None:
            async_manage_vehicle_unassigned_issues(hass, config_entry, registered_vins(hass, config_entry), assigned)

        for car in vehicles:
            await _setup_car(hass, coordinator, config_entry, car, bff_app_config)

        await coordinator.async_config_entry_first_refresh()

        if len(coordinator.client.cars) == 0:
            LOGGER.error("No cars found. Please check your account/credentials or excluded VINs.")
            raise ConfigEntryError("No cars found. Please check your account/credentials or excluded VINs.")

        if pause_enabled(config_entry):
            # Before the first connect, so a start inside the pause makes no handshake.
            coordinator.ws_pause = WsPauseScheduler(hass, coordinator, pause_start_hour(config_entry))
            coordinator.ws_pause.async_start()

        hass.loop.create_task(coordinator.ws_connect())

    except aiohttp.ClientError as err:
        LOGGER.warning("Can't connect to MB APIs; Retrying in background: %s", err)
        raise ConfigEntryNotReady from err
    except WebsocketError as err:
        LOGGER.error("Websocket error: %s", err)
        raise ConfigEntryNotReady from err

    try:
        async with asyncio.timeout(INITIAL_DATALOAD_TIMEOUT):
            await coordinator.dataload_complete.wait()
    except TimeoutError:
        # No full data set for every car in time: fill in what REST offers. Missing
        # sensors are created once the websocket delivers their data.
        await asyncio.gather(*(coordinator.client.update_poll_states(vin) for vin in coordinator.client.cars))
        if coordinator.client.websocket.account_blocked:
            LOGGER.warning("Account is blocked. Reload will happen after unblock at midnight (GMT).")
        else:
            LOGGER.warning(
                "No full_update set received via websocket for some/all cars within %s seconds. Not all sensors may be available. Missing sensors will be created after the data will be available.",
                INITIAL_DATALOAD_TIMEOUT,
            )

    # Forward inside the entry setup, so Home Assistant waits for the platforms here.
    coordinator.setup_in_progress = False
    await coordinator.async_forward_platforms()

    return True


async def config_entry_update_listener(hass: HomeAssistant, config_entry: ConfigEntry) -> None:
    """Update listener, called when the config entry options are changed."""
    LOGGER.debug("Start config_entry_update async_reload")
    await hass.config_entries.async_reload(config_entry.entry_id)


async def async_unload_entry(hass: HomeAssistant, config_entry: ConfigEntry):
    """Unload mbapi2020 Home config entry."""
    LOGGER.debug("Start unload component.")
    unload_ok = False

    if hass.data[DOMAIN][config_entry.entry_id].ws_pause is not None:
        hass.data[DOMAIN][config_entry.entry_id].ws_pause.async_stop()

    if len(hass.data[DOMAIN][config_entry.entry_id].client.cars) > 0:
        # Cancel all watchdogs on final shutdown
        websocket = hass.data[DOMAIN][config_entry.entry_id].client.websocket
        # Mark instance as unloaded so any in-flight shutdown task does not re-arm the
        # reconnect watchdog after we have already cancelled it (race during 429 reload).
        websocket._unloaded = True
        websocket._reconnectwatchdog.cancel()
        websocket._watchdog.cancel()
        websocket._pingwatchdog.cancel()
        websocket.component_reload_watcher.cancel()

        # EVENT_HOMEASSISTANT_STOP-Listener deregistrieren, damit alte
        # Instanzen beim HA-Shutdown nicht erneut aufgerufen werden.
        if websocket.ha_stop_handler:
            websocket.ha_stop_handler()
            websocket.ha_stop_handler = None

        await websocket.async_stop()

        websocket._reconnectwatchdog.cancel()
        websocket._watchdog.cancel()
        websocket._pingwatchdog.cancel()
        websocket.component_reload_watcher.cancel()

        hass.data[DOMAIN][config_entry.entry_id].client.websocket = None
        if unload_ok := await hass.config_entries.async_unload_platforms(config_entry, MERCEDESME_COMPONENTS):
            del hass.data[DOMAIN][config_entry.entry_id]
    else:
        # No cars loaded, we destroy the config entry only
        del hass.data[DOMAIN][config_entry.entry_id]
        unload_ok = True

    LOGGER.debug("unload result: %s", unload_ok)
    return unload_ok


async def async_remove_config_entry_device(
    hass: HomeAssistant, config_entry: ConfigEntry, device_entry: dr.DeviceEntry
) -> bool:
    """Remove a config entry from a device."""
    for domain, vin in device_entry.identifiers:
        if domain == DOMAIN:
            async_delete_vehicle_unassigned_issue(hass, config_entry, vin)
    return True


@dataclass(frozen=True, kw_only=True)
class MercedesMeEntityDescription(EntityDescription):
    """Configuration class for MercedesMe entities."""

    attributes: list[str] | None = None
    check_capability_fn: Callable[[Car], Callable[[], Coroutine[Any, Any, bool]]]


class MercedesMeEntity(CoordinatorEntity[MBAPI2020DataUpdateCoordinator], Entity):
    """Entity class for MercedesMe devices."""

    _attr_has_entity_name = True

    def __init__(
        self,
        internal_name: str,
        config: list | EntityDescription,
        vin: str,
        coordinator: MBAPI2020DataUpdateCoordinator,
        should_poll: bool = False,
    ) -> None:
        """Initialize the MercedesMe entity."""

        self._hass = coordinator.hass
        self._coordinator = coordinator
        self._vin = vin
        self._internal_name = internal_name
        self._sensor_config = config
        self._car = self._coordinator.client.cars[self._vin]
        self._feature_name = None
        self._object_name = None
        self._attrib_name = None

        self._flip_result = False
        self._state = None
        self._confirmation_handle: CALLBACK_TYPE | None = None

        # Temporary workaround: If PR get's approved, all entity types should be migrated to the new config classes
        if isinstance(config, EntityDescription):
            self._attributes = config.attributes
            self.entity_description = config
        else:
            self._feature_name = config[scf.OBJECT_NAME.value]
            self._object_name = config[scf.ATTRIBUTE_NAME.value]
            self._attrib_name = config[scf.VALUE_FIELD_NAME.value]
            self._flip_result = config[scf.FLIP_RESULT.value]
            self._attr_device_class = self._sensor_config[scf.DEVICE_CLASS.value]
            self._attr_icon = self._sensor_config[scf.ICON.value]
            self._attr_state_class = self._sensor_config[scf.STATE_CLASS.value]
            self._attr_entity_category = self._sensor_config[scf.ENTITY_CATEGORY.value]
            self._attributes = self._sensor_config[scf.EXTENDED_ATTRIBUTE_LIST.value]
            self._attr_native_unit_of_measurement = self.unit_of_measurement
            self._attr_suggested_display_precision = self._sensor_config[scf.SUGGESTED_DISPLAY_PRECISION.value]
            self._use_chinese_location_data: bool = self._coordinator.config_entry.options.get(
                CONF_ENABLE_CHINA_GCJ_02, False
            )
            self._attr_translation_key = self._internal_name.lower()
            self._attr_name = config[scf.DISPLAY_NAME.value]
            self._name = f"{self._car.licenseplate} {config[scf.DISPLAY_NAME.value]}"

        self._attr_device_info = {"identifiers": {(DOMAIN, self._vin)}}
        self._attr_should_poll = should_poll
        self._attr_unique_id = slugify(f"{self._vin}_{self._internal_name}")

        super().__init__(coordinator)

    def device_retrieval_status(self):
        """Return the retrieval_status of the sensor."""
        if self._internal_name == "car":
            return "VALID"

        return self._get_car_value(self._feature_name, self._object_name, "retrievalstatus", "error")

    @property
    def extra_state_attributes(self):
        """Return the state attributes."""

        state = {"car": self._car.licenseplate, "vin": self._vin}

        if self._attrib_name == "display_value":
            value = self._get_car_value(self._feature_name, self._object_name, "value", None)
            if value:
                state["original_value"] = value

        for item in ["retrievalstatus", "timestamp", "unit"]:
            value = self._get_car_value(self._feature_name, self._object_name, item, None)
            if value:
                state[item] = value if item != "timestamp" else datetime.fromtimestamp(int(value))

        if self._attributes is not None:
            for attrib in sorted(self._attributes):
                if "." in attrib:
                    object_name = attrib.split(".")[0]
                    attrib_name = attrib.split(".")[1]
                else:
                    object_name = self._feature_name
                    attrib_name = attrib
                retrievalstatus = self._get_car_value(object_name, attrib_name, "retrievalstatus", "error")

                if retrievalstatus == "VALID":
                    state[attrib_name] = self._get_car_value(object_name, attrib_name, "display_value", None)
                    if not state[attrib_name]:
                        state[attrib_name] = self._get_car_value(object_name, attrib_name, "value", "error")

                if retrievalstatus == "NOT_RECEIVED":
                    state[attrib_name] = "NOT_RECEIVED"

        if self._internal_name == "car" and isinstance(self._car.vehicle_information, dict):
            for attr_key, info_key in (
                ("mb_os_version", "mbOsVersion"),
                ("head_unit_type", "headUnitType"),
                ("head_unit_software_version_raw", "headUnitSoftwareVersionRaw"),
                ("star_architecture", "starArchitecture"),
                ("tcu_type", "tcuType"),
            ):
                if (info_val := self._car.vehicle_information.get(info_key)) is not None:
                    state[attr_key] = info_val

        return state

    @property
    def device_info(self) -> DeviceInfo:
        """Device information."""
        # MB.OS head units (e.g. GEN20XI3) report headUnitSoftwareVersion as null
        # and put the version into headUnitSoftwareVersionRaw only.
        head_unit_version = (
            self._car.vehicle_information.get("headUnitSoftwareVersion")
            or self._car.vehicle_information.get("headUnitSoftwareVersionRaw")
            or ""
        )
        sw_version = f"{head_unit_version} - {self._car.vehicle_information.get('headUnitType', '')}"
        if mb_os_version := self._car.vehicle_information.get("mbOsVersion"):
            sw_version = f"{sw_version} ({mb_os_version})"
        return DeviceInfo(
            identifiers={(DOMAIN, self._vin)},
            manufacturer=ATTR_MB_MANUFACTURER,
            model=self._car.baumuster_description,
            name=self._car.licenseplate,
            sw_version=sw_version,
            hw_version=f"{self._car.vehicle_information.get('starArchitecture', '')} - {self._car.vehicle_information.get('tcuType', '')}",
        )

    @property
    def unit_of_measurement(self):
        """Return the unit of measurement."""

        if "unit" in self.extra_state_attributes:
            reported_unit: str = self.extra_state_attributes["unit"]
            if reported_unit.upper() in UNITS:
                return UNITS[reported_unit.upper()]

            LOGGER.warning(
                "Unknown unit %s found. Please report via issue https://www.github.com/renenulschde/mbapi2020/issues",
                reported_unit,
            )
            return reported_unit

        if isinstance(self._sensor_config, EntityDescription):
            return None
        return self._sensor_config[scf.UNIT_OF_MEASUREMENT.value]

    def update(self):
        """Get the latest data and updates the states."""
        if not self.enabled:
            return

        if isinstance(self._sensor_config, EntityDescription):
            self._mercedes_me_update()
        else:
            self._state = self._get_car_value(self._feature_name, self._object_name, self._attrib_name, "error")
            self.async_write_ha_state()

    def _mercedes_me_update(self) -> None:
        """Update Mercedes Me entity."""
        raise NotImplementedError

    def _get_car_value(self, feature, object_name, attrib_name, default_value):
        value = None

        if object_name:
            if not feature:
                value = getattr(
                    getattr(self._car, object_name, default_value),
                    attrib_name,
                    default_value,
                )
            else:
                value = getattr(
                    getattr(
                        getattr(self._car, feature, default_value),
                        object_name,
                        default_value,
                    ),
                    attrib_name,
                    default_value,
                )

        else:
            value = getattr(self._car, attrib_name, default_value)

        return value

    def _cancel_confirmation(self) -> None:
        """Cancel the pending reset of an optimistic state, if any."""
        if self._confirmation_handle:
            self._confirmation_handle()
            self._confirmation_handle = None

    def _schedule_confirmation(self, reset_callback: Callable[[Any], Coroutine[Any, Any, None]]) -> None:
        """Reset an optimistic state after STATE_CONFIRMATION_DURATION unless the car confirms it first."""
        self._cancel_confirmation()
        self._confirmation_handle = async_call_later(self.hass, STATE_CONFIRMATION_DURATION, reset_callback)

    def _get_car_attribute(self, feature, object_name):
        """Get the CarAttribute object for this sensor."""
        if object_name:
            if not feature:
                return getattr(self._car, object_name, None)
            feature_obj = getattr(self._car, feature, None)
            if feature_obj:
                return getattr(feature_obj, object_name, None)
        else:
            return getattr(self._car, self._attrib_name, None)

        return None

    def _assert_push_mode(self) -> None:
        """Refuse a command while the car is served over REST instead of the socket.

        Commands go out over the websocket, which delivers nothing in pull mode.
        The services refuse them the same way in resolve_config_entry_id().
        """
        if self._car.data_collection_mode.value == "pull":
            raise ServiceValidationError(
                "The connection to the MB-server is in pull mode currently. Actions can't be executed in this mode."
            )

    def pushdata_update_callback(self):
        """Schedule a state update."""
        self.update()

    @callback
    def _handle_coordinator_update(self) -> None:
        """Handle updated data from the coordinator."""
        self.update()

    async def async_added_to_hass(self):
        """Add callback after being added to hass.

        Show latest data after startup.
        """
        await super().async_added_to_hass()
        if not self._attr_should_poll:
            self._car.add_update_listener(self.pushdata_update_callback)

        self.async_schedule_update_ha_state(True)
        self._handle_coordinator_update()

    async def async_will_remove_from_hass(self):
        """Entity being removed from hass."""
        await super().async_will_remove_from_hass()
        self._car.remove_update_callback(self.pushdata_update_callback)


async def async_setup_described_platform(
    hass: HomeAssistant,
    config_entry: ConfigEntry,
    async_add_entities: AddEntitiesCallback,
    descriptions: Sequence[MercedesMeEntityDescription],
    entity_cls: type[MercedesMeEntity],
    platform_name: str,
) -> None:
    """Add one entity per car and description the car has the capability for.

    The capability check is skipped when it is switched off in the options. An
    entity that fails to build is logged and left out, so one bad description
    does not abort the platform setup for the whole car.
    """
    coordinator: MBAPI2020DataUpdateCoordinator = hass.data[DOMAIN][config_entry.entry_id]
    skip_capability_check: bool = config_entry.options.get(CONF_FT_DISABLE_CAPABILITY_CHECK, False)
    entities: list[MercedesMeEntity] = []

    for car in coordinator.client.cars.values():
        vin_masked = loghelper.Mask_VIN(car.finorvin)
        for description in descriptions:
            if not skip_capability_check and not description.check_capability_fn(car):
                LOGGER.debug(
                    "Skipping %s '%s' for VIN '%s' due to lack of required capability",
                    platform_name,
                    description.key,
                    vin_masked,
                )
                continue
            try:
                entity = entity_cls(description, car.finorvin, coordinator)
            except Exception:  # noqa: BLE001 - skips this one entity; letting it escape would abort
                # platform setup for the whole car
                LOGGER.error(
                    "Error creating %s entity for VIN: '%s', feature: '%s'. Exception:",
                    platform_name,
                    vin_masked,
                    description.key,
                    exc_info=True,
                )
                continue
            LOGGER.debug("Created %s entity for VIN: '%s', feature: '%s'", platform_name, vin_masked, description.key)
            entities.append(entity)

    async_add_entities(entities)
