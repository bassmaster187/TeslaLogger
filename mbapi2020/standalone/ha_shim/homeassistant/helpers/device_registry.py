"""Device registry stand-ins.

The standalone runner never registers devices, but ``DeviceInfo`` is used in
class definitions and ``dr.async_get`` appears in functions imported at module
level, so the names have to exist.
"""

from __future__ import annotations


class DeviceInfo:
    """Device info container accepting any keyword the entity classes pass."""

    def __init__(self, **kwargs) -> None:
        """Store whatever the entity handed in."""
        self.__dict__.update(kwargs)


def async_get(hass):
    """Return a device registry stand-in."""
    return _DeviceRegistry()


class _DeviceRegistry:
    """Empty device registry stand-in."""

    devices: dict = {}

    def async_get(self, *args, **kwargs):
        """Return None - no device is ever registered."""
        return

    def async_get_or_create(self, config_entry_id=None, identifiers=None, connections=None, **kwargs):
        """Return None - device registration is not needed standalone."""
        return

    def async_remove_device(self, device_id: str) -> None:
        """Drop a device id (nothing was ever stored)."""
