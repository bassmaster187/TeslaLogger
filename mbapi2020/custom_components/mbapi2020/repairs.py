"""Repairs platform for MBAPI2020."""

from __future__ import annotations

from typing import Any

import voluptuous as vol

from homeassistant import data_entry_flow
from homeassistant.components.repairs import RepairsFlow
from homeassistant.config_entries import ConfigEntry
from homeassistant.core import HomeAssistant, callback
from homeassistant.helpers import device_registry as dr, issue_registry as ir

from .const import CONF_EXCLUDED_CARS, DOMAIN, LOGGER
from .helper import LogHelper as loghelper

VEHICLE_UNASSIGNED = "vehicle_unassigned"


class RestartRequiredFixFlow(RepairsFlow):
    """Handler for an issue fixing flow."""

    async def async_step_init(self, user_input: dict[str, str] | None = None) -> data_entry_flow.FlowResult:
        """Handle the first step of a fix flow."""

        return await self.async_step_confirm_restart()

    async def async_step_confirm_restart(self, user_input: dict[str, str] | None = None) -> data_entry_flow.FlowResult:
        """Handle the confirm step of a fix flow."""
        if user_input is not None:
            await self.hass.services.async_call("homeassistant", "restart")
            return self.async_create_entry(title="", data={})

        return self.async_show_form(
            step_id="confirm_restart",
            data_schema=vol.Schema({}),
            description_placeholders={"name": DOMAIN},
        )


class VehicleUnassignedFixFlow(RepairsFlow):
    """Delete the device of a vehicle the account can no longer access, or ignore the issue.

    Home Assistant offers its own ignore button only for issues without a fix
    flow, so the flow has to offer it.
    """

    def __init__(self, entry_id: str, vin: str) -> None:
        """Initialise the fix flow for the vehicle of the issue.

        The flow does not set issue_id: the repairs flow manager provides it.
        """
        self.entry_id = entry_id
        self.vin = vin

    async def async_step_init(self, user_input: dict[str, str] | None = None) -> data_entry_flow.FlowResult:
        """Let the user choose between deleting the device and keeping it."""
        return self.async_show_menu(
            step_id="init",
            menu_options=["confirm", "ignore"],
            description_placeholders=self._placeholders(),
        )

    async def async_step_ignore(self, user_input: dict[str, str] | None = None) -> data_entry_flow.FlowResult:
        """Ignore the issue and keep the device.

        The flow ends with an abort, because any other end deletes the issue
        and the next check would raise it again.
        """
        placeholders = self._placeholders()
        issue_id = vehicle_unassigned_issue_id(self.entry_id, self.vin)
        # The issue is gone when the vehicle came back while the dialog was open
        if ir.async_get(self.hass).async_get_issue(DOMAIN, issue_id):
            ir.async_ignore_issue(self.hass, DOMAIN, issue_id, True)
        return self.async_abort(reason="issue_ignored", description_placeholders=placeholders)

    async def async_step_confirm(self, user_input: dict[str, str] | None = None) -> data_entry_flow.FlowResult:
        """Ask for confirmation, then remove the device from the config entry."""
        if user_input is not None:
            if device := vehicle_device(self.hass, self.entry_id, self.vin):
                LOGGER.info("Deleting the device of vehicle %s", loghelper.Mask_VIN(self.vin))
                remove_vehicle_device(self.hass, self.entry_id, device)
            return self.async_create_entry(title="", data={})

        return self.async_show_form(
            step_id="confirm",
            data_schema=vol.Schema({}),
            description_placeholders=self._placeholders(),
        )

    def _placeholders(self) -> dict[str, str] | None:
        """Return the text placeholders of the issue, None when it is gone."""
        issue = ir.async_get(self.hass).async_get_issue(DOMAIN, vehicle_unassigned_issue_id(self.entry_id, self.vin))
        return dict(issue.translation_placeholders or {}) if issue else None


async def async_create_fix_flow(
    hass: HomeAssistant,
    issue_id: str,
    data: dict[str, str | int | float | None] | None = None,
    *args: Any,
    **kwargs: Any,
) -> RepairsFlow | None:
    """Create flow."""
    if issue_id.startswith("restart_required"):
        return RestartRequiredFixFlow()
    if issue_id.startswith(VEHICLE_UNASSIGNED) and data:
        return VehicleUnassignedFixFlow(str(data["entry_id"]), str(data["vin"]))
    return None


def assigned_vins(masterdata: Any) -> set[str] | None:
    """Return the VINs the account can access, or None when the answer is unusable.

    Covers the vehicles assigned to the user and the vehicles booked in a fleet,
    the same lists the setup reads. An error answer has neither list and must
    not be taken for an account without vehicles.
    """
    if not isinstance(masterdata, dict) or not isinstance(masterdata.get("assignedVehicles"), list):
        return None

    vehicles: list[Any] = list(masterdata["assignedVehicles"])
    for fleet in masterdata.get("fleets") or []:
        if isinstance(fleet, dict):
            vehicles.extend(fleet.get("bookedVehicles") or [])

    vins: set[str] = set()
    for car in vehicles:
        if isinstance(car, dict) and (vin := car.get("vin") or car.get("fin")):
            vins.add(vin)
    return vins


def vehicle_unassigned_issue_id(entry_id: str, vin: str) -> str:
    """Return the repair issue id for a vehicle of a config entry."""
    return f"{VEHICLE_UNASSIGNED}_{entry_id}_{vin}"


def vehicle_device(hass: HomeAssistant, entry_id: str, vin: str) -> dr.DeviceEntry | None:
    """Return the device of a vehicle within a config entry, None when there is none."""
    for device in dr.async_entries_for_config_entry(dr.async_get(hass), entry_id):
        if (DOMAIN, vin) in device.identifiers:
            return device
    return None


def remove_vehicle_device(hass: HomeAssistant, entry_id: str, device: dr.DeviceEntry) -> None:
    """Remove the device of a vehicle from a config entry.

    Since Home Assistant 2026.8 a device belongs to exactly one config entry and
    has a config_entry_id; it is removed as a whole. Before that, a vehicle set up
    in two accounts shared one device, which must stay for the other account.
    """
    device_registry = dr.async_get(hass)
    if hasattr(device, "config_entry_id"):
        device_registry.async_remove_device(device.id)
    else:
        device_registry.async_update_device(device.id, remove_config_entry_id=entry_id)


def registered_vins(hass: HomeAssistant, entry: ConfigEntry) -> dict[str, str]:
    """Return the VINs of the devices registered for a config entry, with the device names."""
    vins: dict[str, str] = {}
    for device in dr.async_entries_for_config_entry(dr.async_get(hass), entry.entry_id):
        for domain, identifier in device.identifiers:
            if domain == DOMAIN:
                vins[identifier] = device.name_by_user or device.name or identifier
    return vins


@callback
def async_manage_vehicle_unassigned_issues(
    hass: HomeAssistant,
    entry: ConfigEntry,
    known: dict[str, str],
    assigned: set[str],
) -> None:
    """Raise a repair issue for each known vehicle the account no longer has, clear it for the others.

    known maps the VINs set up in Home Assistant to a display name. A vehicle whose
    device is disabled gets no issue: the user has already decided to keep it unused.
    """
    excluded = entry.options.get(CONF_EXCLUDED_CARS, []) if entry.options else []
    for vin, name in known.items():
        issue_id = vehicle_unassigned_issue_id(entry.entry_id, vin)
        device = vehicle_device(hass, entry.entry_id, vin)
        if vin in assigned or vin in excluded or (device is not None and device.disabled):
            ir.async_delete_issue(hass, DOMAIN, issue_id)
            continue

        LOGGER.warning("Vehicle %s is no longer assigned to the account", loghelper.Mask_VIN(vin))
        ir.async_create_issue(
            hass,
            DOMAIN,
            issue_id,
            is_fixable=True,
            severity=ir.IssueSeverity.WARNING,
            translation_key=VEHICLE_UNASSIGNED,
            translation_placeholders={
                "name": name,
                "vin": loghelper.Mask_VIN(vin),
                "account": entry.title,
            },
            data={"entry_id": entry.entry_id, "vin": vin},
        )


@callback
def async_delete_vehicle_unassigned_issue(hass: HomeAssistant, entry: ConfigEntry, vin: str) -> None:
    """Remove the repair issue of a vehicle, for example after its device was deleted."""
    ir.async_delete_issue(hass, DOMAIN, vehicle_unassigned_issue_id(entry.entry_id, vin))
