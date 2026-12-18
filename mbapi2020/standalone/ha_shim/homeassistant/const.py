"""Constant stand-ins matching the names upstream imports.

The UnitOf* members are plain strings with the exact Home Assistant values,
because ``const.UNITS`` concatenates them (``UnitOfLength.KILOMETERS + "/100"``).
Unknown members fall back to their attribute name through the metaclass.
"""

from __future__ import annotations

__version__ = "2026.1.0"

STATE_UNKNOWN = "unknown"
PERCENTAGE = "%"
EVENT_HOMEASSISTANT_STOP = "homeassistant_stop"
EVENT_HOMEASSISTANT_START = "homeassistant_start"


def __getattr__(name: str) -> str:
    """Return the attribute name for any other plain constant (PEP 562)."""
    if name.startswith("__"):
        raise AttributeError(name)
    return name


class _AutoName(type):
    """Return the attribute name as string for members that are not defined."""

    def __getattr__(cls, name: str) -> str:
        if name.startswith("__"):
            raise AttributeError(name)
        return name


class Platform(metaclass=_AutoName):
    """Integration platforms (SENSOR, BINARY_SENSOR, ...)."""


class EntityCategory(metaclass=_AutoName):
    """Entity categories."""


class UnitOfEnergy(metaclass=_AutoName):
    """Energy units."""

    KILO_WATT_HOUR = "kWh"
    WATT_HOUR = "Wh"
    MEGA_WATT_HOUR = "MWh"


class UnitOfEnergyDistance(metaclass=_AutoName):
    """Energy per distance units."""

    KM_PER_KILO_WATT_HOUR = "km/kWh"
    KILO_WATT_HOUR_PER_100_KM = "kWh/100km"
    MILES_PER_KILO_WATT_HOUR = "mi/kWh"


class UnitOfLength(metaclass=_AutoName):
    """Length units."""

    CENTIMETERS = "cm"
    KILOMETERS = "km"
    METER = "m"
    MILES = "mi"


class UnitOfMass(metaclass=_AutoName):
    """Mass units."""

    GRAMS = "g"
    KILOGRAMS = "kg"


class UnitOfPower(metaclass=_AutoName):
    """Power units."""

    KILO_WATT = "kW"
    WATT = "W"


class UnitOfPressure(metaclass=_AutoName):
    """Pressure units."""

    BAR = "bar"
    KPA = "kPa"
    PSI = "psi"


class UnitOfSpeed(metaclass=_AutoName):
    """Speed units."""

    KILOMETERS_PER_HOUR = "km/h"
    MILES_PER_HOUR = "mph"


class UnitOfTemperature(metaclass=_AutoName):
    """Temperature units."""

    CELSIUS = "°C"
    FAHRENHEIT = "°F"
    KELVIN = "K"


class UnitOfTime(metaclass=_AutoName):
    """Time units."""

    DAYS = "d"
    HOURS = "h"
    MINUTES = "min"
    SECONDS = "s"


class UnitOfVolume(metaclass=_AutoName):
    """Volume units."""

    LITERS = "L"
