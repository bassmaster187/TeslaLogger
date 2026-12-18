"""Binary sensor component enum used by mbapi2020's const.py."""

from __future__ import annotations


class _AutoName(type):
    """Metaclass returning the member name for undefined attributes."""

    def __getattr__(cls, name: str) -> str:
        if name.startswith("__"):
            raise AttributeError(name)
        return name


class BinarySensorDeviceClass(metaclass=_AutoName):
    """Binary sensor device classes."""
