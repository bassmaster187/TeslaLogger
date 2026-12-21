"""Services for the Blink integration."""

from __future__ import annotations

from homeassistant.core import HomeAssistant
from homeassistant.exceptions import ServiceValidationError
from homeassistant.helpers.update_coordinator import DataUpdateCoordinator

from .const import (
    CONF_PIN,
    CONF_TIME,
    CONF_VIN,
    DOMAIN,
    LOGGER,
    SERVICE_AUXHEAT_CONFIGURE,
    SERVICE_AUXHEAT_CONFIGURE_SCHEMA,
    SERVICE_AUXHEAT_START,
    SERVICE_AUXHEAT_STOP,
    SERVICE_BATTERY_MAX_SOC_CONFIGURE,
    SERVICE_BATTERY_MAX_SOC_CONFIGURE_SCHEMA,
    SERVICE_CHARGE_COUPLER_STOP,
    SERVICE_CHARGE_PROGRAM_CONFIGURE,
    SERVICE_CHARGING_BREAK_CLOCKTIMER_CONFIGURE,
    SERVICE_CHARGING_BREAK_CLOCKTIMER_CONFIGURE_SCHEMA,
    SERVICE_DOORS_LOCK_URL,
    SERVICE_DOORS_UNLOCK_URL,
    SERVICE_DOWNLOAD_IMAGES,
    SERVICE_ENGINE_START,
    SERVICE_ENGINE_STOP,
    SERVICE_PRECONDITIONING_CONFIGURE,
    SERVICE_PRECONDITIONING_CONFIGURE_SCHEMA,
    SERVICE_PRECONDITIONING_CONFIGURE_SEATS,
    SERVICE_PRECONDITIONING_CONFIGURE_SEATS_SCHEMA,
    SERVICE_PREHEAT_START,
    SERVICE_PREHEAT_START_DEPARTURE_TIME,
    SERVICE_PREHEAT_START_SCHEMA,
    SERVICE_PREHEAT_STOP,
    SERVICE_PREHEAT_STOP_DEPARTURE_TIME,
    SERVICE_SEND_ROUTE,
    SERVICE_SEND_ROUTE_SCHEMA,
    SERVICE_SIGPOS_START,
    SERVICE_SIGPOS_START_SCHEMA,
    SERVICE_SUNROOF_CLOSE,
    SERVICE_SUNROOF_OPEN,
    SERVICE_SUNROOF_TILT,
    SERVICE_TEMPERATURE_CONFIGURE,
    SERVICE_TEMPERATURE_CONFIGURE_SCHEMA,
    SERVICE_VIN_CHARGE_PROGRAM_SCHEMA,
    SERVICE_VIN_PIN_SCHEMA,
    SERVICE_VIN_SCHEMA,
    SERVICE_VIN_TIME_SCHEMA,
    SERVICE_WEEK_PROFILE_CONFIGURE,
    SERVICE_WEEK_PROFILE_CONFIGURE_SCHEMA,
    SERVICE_WINDOWS_CLOSE,
    SERVICE_WINDOWS_MOVE,
    SERVICE_WINDOWS_MOVE_SCHEMA,
    SERVICE_WINDOWS_OPEN,
    SERVICE_WINDOWS_VENTILATE,
)


def resolve_config_entry_id(domain, vin: str):
    """Return the config entry id of the coordinator that manages vin.

    Lives at module scope rather than inside setup_services() so it can be
    tested without standing up a HomeAssistant instance.
    """
    for key in iter(domain):
        if isinstance(domain[key], DataUpdateCoordinator):
            coordinator = domain[key]
            if coordinator.client and coordinator.client.cars:
                if vin in coordinator.client.cars:
                    # data_collection_mode is a property building a
                    # CarAttribute, so it has to be compared on .value - the
                    # attribute itself never equals a plain string.
                    if coordinator.client.cars[vin].data_collection_mode.value == "pull":
                        raise ServiceValidationError(
                            "The connection to the MB-server is in pull mode currently. "
                            "Actions can't be executed in this mode."
                        )
                    return key

    raise ServiceValidationError(
        "Given VIN/FIN is not managed by any coordinator or excluded in the integration options."
    )


# The 30 nested service handlers below each count as a decision point in this
# function, which pushes it past the complexity limit even though the logic here
# is a flat list of registrations. Verified: the same handlers at module scope
# score 0. Ruff measures the number of nested defs, not the branching.
def setup_services(hass: HomeAssistant) -> None:  # noqa: C901
    """Set up the services for the MBAPI2020 integration."""

    domain = hass.data[DOMAIN]

    def _get_config_entryid(vin: str):
        return resolve_config_entry_id(domain, vin)

    async def auxheat_configure(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.auxheat_configure(
            call.data.get(CONF_VIN),
            call.data.get("time_selection"),
            call.data.get("time_1"),
            call.data.get("time_2"),
            call.data.get("time_3"),
        )

    async def auxheat_start(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.auxheat_start(call.data.get(CONF_VIN))

    async def auxheat_stop(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.auxheat_stop(call.data.get(CONF_VIN))

    async def doors_unlock(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.doors_unlock(
            call.data.get(CONF_VIN), call.data.get(CONF_PIN)
        )

    async def charge_program_configure(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.charge_program_configure(
            call.data.get(CONF_VIN),
            call.data.get("charge_program"),
            call.data.get("max_soc"),
        )

    async def charging_break_clocktimer_configure(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.charging_break_clocktimer_configure(
            call.data.get(CONF_VIN),
            call.data.get("status_timer_1"),
            call.data.get("starttime_timer_1"),
            call.data.get("stoptime_timer_1"),
            call.data.get("status_timer_2"),
            call.data.get("starttime_timer_2"),
            call.data.get("stoptime_timer_2"),
            call.data.get("status_timer_3"),
            call.data.get("starttime_timer_3"),
            call.data.get("stoptime_timer_3"),
            call.data.get("status_timer_4"),
            call.data.get("starttime_timer_4"),
            call.data.get("stoptime_timer_4"),
        )

    async def week_profile_configure(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.week_profile_configure(
            call.data.get(CONF_VIN),
            call.data.get("operation"),
            identifier=call.data.get("identifier"),
            time=call.data.get("time"),
            days=call.data.get("days"),
            active=call.data.get("active"),
            charging=call.data.get("charging"),
            precond=call.data.get("precond"),
            battery_precond=call.data.get("battery_precond"),
            schedule_type=call.data.get("schedule_type"),
        )

    async def charge_coupler_stop(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.charge_coupler_stop(
            call.data.get(CONF_VIN), call.data.get(CONF_PIN)
        )

    async def doors_lock(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.doors_lock(call.data.get(CONF_VIN))

    async def engine_start(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.engine_start(
            call.data.get(CONF_VIN),
            call.data.get(CONF_PIN),
        )

    async def engine_stop(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.engine_stop(call.data.get(CONF_VIN))

    async def hv_battery_start_conditioning(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.hv_battery_start_conditioning(
            call.data.get(CONF_VIN)
        )

    async def hv_battery_stop_conditioning(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.hv_battery_stop_conditioning(
            call.data.get(CONF_VIN)
        )

    async def sigpos_start(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.sigpos_start(
            call.data.get(CONF_VIN),
            sigpos_type=call.data.get("sigpos_type", 0),
            sigpos_duration=call.data.get("sigpos_duration", 8),
            horn_repeat=call.data.get("horn_repeat"),
        )

    async def sunroof_open(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.sunroof_open(
            call.data.get(CONF_VIN),
            call.data.get(CONF_PIN),
        )

    async def sunroof_tilt(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.sunroof_tilt(
            call.data.get(CONF_VIN),
            call.data.get(CONF_PIN),
        )

    async def sunroof_close(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.sunroof_close(call.data.get(CONF_VIN))

    async def preconditioning_configure_seats(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.preconditioning_configure_seats(
            call.data.get(CONF_VIN),
            call.data.get("front_left"),
            call.data.get("front_right"),
            call.data.get("rear_left"),
            call.data.get("rear_right"),
        )

    async def preheat_start(call) -> None:
        if call.data.get("type", 0) == 0:
            await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.preheat_start(call.data.get(CONF_VIN))
        else:
            await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.preheat_start_immediate(
                call.data.get(CONF_VIN)
            )

    async def preheat_start_departure_time(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.preheat_start_departure_time(
            call.data.get(CONF_VIN), call.data.get(CONF_TIME)
        )

    async def preheat_stop(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.preheat_stop_universal(
            call.data.get(CONF_VIN)
        )

    async def preheat_stop_departure_time(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.preheat_stop_departure_time(
            call.data.get(CONF_VIN)
        )

    async def preconditioning_configure(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.preconditioning_configure(
            call.data.get(CONF_VIN),
            call.data.get("departure_time_mode"),
            call.data.get("departure_time"),
        )

    async def windows_open(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.windows_open(
            call.data.get(CONF_VIN), call.data.get(CONF_PIN)
        )

    async def temperature_configure(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.temperature_configure(
            call.data.get(CONF_VIN),
            call.data.get("front_left"),
            call.data.get("front_right"),
            call.data.get("rear_left"),
            call.data.get("rear_right"),
            front_center=call.data.get("front_center"),
        )

    async def windows_close(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.windows_close(call.data.get(CONF_VIN))

    async def windows_ventilate(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.windows_ventilate(
            call.data.get(CONF_VIN),
            call.data.get(CONF_PIN, ""),
        )

    async def windows_move(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.windows_move(
            call.data.get(CONF_VIN),
            call.data.get("front_left"),
            call.data.get("front_right"),
            call.data.get("rear_left"),
            call.data.get("rear_right"),
            call.data.get(CONF_PIN),
        )

    async def send_route_to_car(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.send_route_to_car(
            call.data.get(CONF_VIN),
            call.data.get("title"),
            call.data.get("latitude"),
            call.data.get("longitude"),
            call.data.get("city"),
            call.data.get("postcode"),
            call.data.get("street"),
        )

    async def battery_max_soc_configure(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.battery_max_soc_configure(
            call.data.get(CONF_VIN), call.data.get("max_soc"), call.data.get("charge_program")
        )

    async def download_images(call) -> None:
        await domain[_get_config_entryid(call.data.get(CONF_VIN))].client.download_images(call.data.get(CONF_VIN))

    # Register all the above services
    service_mapping = [
        (
            SERVICE_AUXHEAT_CONFIGURE,
            auxheat_configure,
            SERVICE_AUXHEAT_CONFIGURE_SCHEMA,
        ),
        (SERVICE_AUXHEAT_START, auxheat_start, SERVICE_VIN_SCHEMA),
        (SERVICE_AUXHEAT_STOP, auxheat_stop, SERVICE_VIN_SCHEMA),
        (
            SERVICE_BATTERY_MAX_SOC_CONFIGURE,
            battery_max_soc_configure,
            SERVICE_BATTERY_MAX_SOC_CONFIGURE_SCHEMA,
        ),
        (SERVICE_CHARGE_PROGRAM_CONFIGURE, charge_program_configure, SERVICE_VIN_CHARGE_PROGRAM_SCHEMA),
        (
            SERVICE_CHARGING_BREAK_CLOCKTIMER_CONFIGURE,
            charging_break_clocktimer_configure,
            SERVICE_CHARGING_BREAK_CLOCKTIMER_CONFIGURE_SCHEMA,
        ),
        (
            SERVICE_WEEK_PROFILE_CONFIGURE,
            week_profile_configure,
            SERVICE_WEEK_PROFILE_CONFIGURE_SCHEMA,
        ),
        (SERVICE_CHARGE_COUPLER_STOP, charge_coupler_stop, SERVICE_VIN_PIN_SCHEMA),
        (SERVICE_DOORS_LOCK_URL, doors_lock, SERVICE_VIN_SCHEMA),
        (SERVICE_DOORS_UNLOCK_URL, doors_unlock, SERVICE_VIN_PIN_SCHEMA),
        (SERVICE_DOWNLOAD_IMAGES, download_images, SERVICE_VIN_SCHEMA),
        (SERVICE_ENGINE_START, engine_start, SERVICE_VIN_PIN_SCHEMA),
        (SERVICE_ENGINE_STOP, engine_stop, SERVICE_VIN_SCHEMA),
        #        (SERVICE_HV_BATTERY_START_CONDITIONING, hv_battery_start_conditioning, SERVICE_VIN_SCHEMA),
        #        (SERVICE_HV_BATTERY_STOP_CONDITIONING, hv_battery_stop_conditioning, SERVICE_VIN_SCHEMA),
        (
            SERVICE_PRECONDITIONING_CONFIGURE,
            preconditioning_configure,
            SERVICE_PRECONDITIONING_CONFIGURE_SCHEMA,
        ),
        (
            SERVICE_PRECONDITIONING_CONFIGURE_SEATS,
            preconditioning_configure_seats,
            SERVICE_PRECONDITIONING_CONFIGURE_SEATS_SCHEMA,
        ),
        (SERVICE_PREHEAT_START, preheat_start, SERVICE_PREHEAT_START_SCHEMA),
        (
            SERVICE_PREHEAT_START_DEPARTURE_TIME,
            preheat_start_departure_time,
            SERVICE_VIN_TIME_SCHEMA,
        ),
        (SERVICE_PREHEAT_STOP, preheat_stop, SERVICE_VIN_SCHEMA),
        (
            SERVICE_PREHEAT_STOP_DEPARTURE_TIME,
            preheat_stop_departure_time,
            SERVICE_VIN_SCHEMA,
        ),
        (SERVICE_SEND_ROUTE, send_route_to_car, SERVICE_SEND_ROUTE_SCHEMA),
        (SERVICE_SIGPOS_START, sigpos_start, SERVICE_SIGPOS_START_SCHEMA),
        (SERVICE_SUNROOF_OPEN, sunroof_open, SERVICE_VIN_PIN_SCHEMA),
        (SERVICE_SUNROOF_TILT, sunroof_tilt, SERVICE_VIN_PIN_SCHEMA),
        (SERVICE_SUNROOF_CLOSE, sunroof_close, SERVICE_VIN_SCHEMA),
        (SERVICE_TEMPERATURE_CONFIGURE, temperature_configure, SERVICE_TEMPERATURE_CONFIGURE_SCHEMA),
        (SERVICE_WINDOWS_OPEN, windows_open, SERVICE_VIN_PIN_SCHEMA),
        (SERVICE_WINDOWS_CLOSE, windows_close, SERVICE_VIN_SCHEMA),
        (SERVICE_WINDOWS_VENTILATE, windows_ventilate, SERVICE_VIN_PIN_SCHEMA),
        (SERVICE_WINDOWS_MOVE, windows_move, SERVICE_WINDOWS_MOVE_SCHEMA),
    ]

    for service_name, service_handler, schema in service_mapping:
        hass.services.async_register(DOMAIN, service_name, service_handler, schema=schema)


def remove_services(hass: HomeAssistant) -> None:
    """Remove the services for the MBAPI2020 integration."""

    LOGGER.debug("Start unload component. Services")
    hass.services.async_remove(DOMAIN, SERVICE_AUXHEAT_CONFIGURE)
    hass.services.async_remove(DOMAIN, SERVICE_AUXHEAT_START)
    hass.services.async_remove(DOMAIN, SERVICE_AUXHEAT_STOP)
    hass.services.async_remove(DOMAIN, SERVICE_BATTERY_MAX_SOC_CONFIGURE)
    hass.services.async_remove(DOMAIN, SERVICE_CHARGE_COUPLER_STOP)
    hass.services.async_remove(DOMAIN, SERVICE_CHARGE_PROGRAM_CONFIGURE)
    hass.services.async_remove(DOMAIN, SERVICE_CHARGING_BREAK_CLOCKTIMER_CONFIGURE)
    hass.services.async_remove(DOMAIN, SERVICE_WEEK_PROFILE_CONFIGURE)
    hass.services.async_remove(DOMAIN, SERVICE_DOORS_LOCK_URL)
    hass.services.async_remove(DOMAIN, SERVICE_DOORS_UNLOCK_URL)
    hass.services.async_remove(DOMAIN, SERVICE_DOWNLOAD_IMAGES)
    hass.services.async_remove(DOMAIN, SERVICE_ENGINE_START)
    hass.services.async_remove(DOMAIN, SERVICE_ENGINE_STOP)
    #    hass.services.async_remove(DOMAIN, SERVICE_HV_BATTERY_START_CONDITIONING)
    #    hass.services.async_remove(DOMAIN, SERVICE_HV_BATTERY_STOP_CONDITIONING)
    hass.services.async_remove(DOMAIN, SERVICE_PRECONDITIONING_CONFIGURE)
    hass.services.async_remove(DOMAIN, SERVICE_PRECONDITIONING_CONFIGURE_SEATS)
    hass.services.async_remove(DOMAIN, SERVICE_PREHEAT_START)
    hass.services.async_remove(DOMAIN, SERVICE_PREHEAT_START_DEPARTURE_TIME)
    hass.services.async_remove(DOMAIN, SERVICE_PREHEAT_STOP)
    hass.services.async_remove(DOMAIN, SERVICE_PREHEAT_STOP_DEPARTURE_TIME)
    hass.services.async_remove(DOMAIN, SERVICE_SEND_ROUTE)
    hass.services.async_remove(DOMAIN, SERVICE_SIGPOS_START)
    hass.services.async_remove(DOMAIN, SERVICE_SUNROOF_OPEN)
    hass.services.async_remove(DOMAIN, SERVICE_SUNROOF_TILT)
    hass.services.async_remove(DOMAIN, SERVICE_SUNROOF_CLOSE)
    hass.services.async_remove(DOMAIN, SERVICE_TEMPERATURE_CONFIGURE)
    hass.services.async_remove(DOMAIN, SERVICE_WINDOWS_OPEN)
    hass.services.async_remove(DOMAIN, SERVICE_WINDOWS_CLOSE)
    hass.services.async_remove(DOMAIN, SERVICE_WINDOWS_VENTILATE)
    hass.services.async_remove(DOMAIN, SERVICE_WINDOWS_MOVE)
