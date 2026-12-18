"""Sensor component enums used by mbapi2020's const.py.

Members resolve to their attribute name when not explicitly defined, which is
enough because the standalone runner never renders entities.
"""

from __future__ import annotations


class _AutoName(type):
    """Metaclass returning the member name for undefined attributes."""

    def __getattr__(cls, name: str) -> str:
        if name.startswith("__"):
            raise AttributeError(name)
        return name


class SensorDeviceClass(metaclass=_AutoName):
    """Sensor device classes."""


class SensorStateClass(metaclass=_AutoName):
    """Sensor state classes."""
