"""DataUpdateCoordinator stand-ins.

The standalone runner does not use the coordinator - it polls the client
directly - but coordinator.py subclasses ``DataUpdateCoordinator[...]`` at
import time, so the names and the constructor have to work.
"""

from __future__ import annotations

from datetime import timedelta
from typing import Any, Generic, TypeVar

_T = TypeVar("_T")


class UpdateFailed(Exception):
    """Raised when a coordinator update fails."""


class DataUpdateCoordinator(Generic[_T]):
    """Coordinator stand-in with the constructor signature upstream calls."""

    def __init__(
        self,
        hass,
        logger,
        *,
        name: str | None = None,
        config_name: str | None = None,
        config_entry=None,
        update_interval: timedelta | None = None,
        **kwargs,
    ) -> None:
        """Store the arguments; no update loop is started."""
        self.hass = hass
        self.logger = logger
        self.name = name
        self.config_entry = config_entry
        self.update_interval = update_interval
        self.last_data: Any = None
        self.last_update_success = True

    def __class_getitem__(cls, item):
        """Allow the generic ``DataUpdateCoordinator[dict]`` subclass syntax."""
        return cls

    async def _async_update_data(self):  # noqa: PLR6301 - stand-in base
        """Return nothing; subclasses override this anyway."""
        return

    async def async_refresh(self) -> None:
        """Skip the refresh."""

    async def async_config_entry_first_refresh(self) -> None:
        """Skip the first refresh."""

    def async_set_update_interval(self, update_interval: timedelta) -> None:
        """Store a new interval (no loop uses it)."""
        self.update_interval = update_interval

    async def async_shutdown(self) -> None:
        """Nothing to shut down."""


class CoordinatorEntity(Generic[_T]):
    """Entity base stand-in for __init__.py's entity classes."""

    def __init__(self, coordinator=None, context: bool = True, **kwargs) -> None:
        """Store the coordinator reference."""
        self.coordinator = coordinator

    async def async_update(self) -> None:
        """Skip the update."""

    def async_write_ha_state(self) -> None:
        """Write nothing - there is no state machine."""
