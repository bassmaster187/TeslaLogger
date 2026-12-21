"""Config entry stand-ins.

The standalone runner builds one of these from ``config.yaml``; oauth.py
updates ``entry.data["token"]`` through it to keep the Mercedes token alive.
"""

from __future__ import annotations

import asyncio
from collections.abc import Callable
from enum import Enum


class ConfigEntryState(Enum):
    """Config entry states (names match Home Assistant)."""

    NOT_LOADED = "not loaded"
    LOADED = "loaded"
    SETUP_ERROR = "setup error"
    SETUP_RETRY = "setup retry"
    SETUP_IN_PROGRESS = "setup in progress"
    UNLOAD_IN_PROGRESS = "unload in progress"


class ConfigEntryChange(Enum):
    """Config entry change types."""

    UPDATED = "updated"
    REMOVED = "removed"


class ConfigEntry:
    """Config entry stand-in backed by plain dicts."""

    def __init__(
        self,
        *,
        entry_id: str = "mbapi-standalone",
        data: dict | None = None,
        options: dict | None = None,
        title: str = "mbapi2020 standalone",
        version: int = 1,
        unique_id: str | None = None,
        domain: str = "mbapi2020",
        **kwargs,
    ) -> None:
        """Initialize the entry with its data and options."""
        self.entry_id = entry_id
        self.domain = domain
        self.data: dict = dict(data or {})
        self.options: dict = dict(options or {})
        self.title = title
        self.version = version
        self.unique_id = unique_id
        self.state = ConfigEntryState.LOADED
        self.runtime_data = None
        self.disabled_by = None
        self.pref_disable_polling = False

    def add_update_listener(self, listener) -> Callable:
        """Accept a listener and return a no-op unsubscribing callable."""
        return lambda: None

    def async_on_unload(self, func) -> None:
        """Register a cleanup callable (never called by the standalone runner)."""

    def async_create_background_task(self, hass, target, name: str, **kwargs) -> asyncio.Task:
        """Schedule a coroutine on the loop, matching the HA signature."""
        return asyncio.ensure_future(target)

    def as_dict(self) -> dict:
        """Return the JSON-serialisable form used for persistence."""
        return {
            "entry_id": self.entry_id,
            "domain": self.domain,
            "title": self.title,
            "version": self.version,
            "unique_id": self.unique_id,
            "data": self.data,
            "options": self.options,
        }
