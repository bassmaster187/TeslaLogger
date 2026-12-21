"""Core stand-ins: a small workable ``HomeAssistant`` object.

Unlike the other shim modules this one is used at runtime, not only at import
time: client.py calls ``hass.config.path``, ``hass.async_create_task``,
``hass.async_add_executor_job`` and ``hass.bus.async_listen_once`` for real,
and oauth.py persists token data through ``hass.config_entries``.
"""

from __future__ import annotations

import asyncio
from collections.abc import Callable
import functools
from pathlib import Path
from typing import Any

CALLBACK_TYPE = Callable[..., None]


def callback(func: Callable) -> Callable:
    """Event-loop decorator; a no-op outside real Home Assistant."""
    return func


class Event:
    """Event object passed to bus listeners."""

    def __init__(self, event_type: str, data: dict | None = None) -> None:
        """Initialize the event."""
        self.event_type = event_type
        self.data = data or {}


class ServiceCall:
    """Service call stand-in (never executed by the standalone runner)."""


class Config:
    """``hass.config`` stand-in; paths land in the standalone data dir."""

    def __init__(self, config_dir: str) -> None:
        """Initialize with the standalone data directory."""
        self.config_dir = str(config_dir)

    def path(self, *components: str) -> str:
        """Join the config dir with the given path components."""
        return str(Path(self.config_dir, *components))


class Bus:
    """``hass.bus`` stand-in. Listeners are accepted but never fired."""

    def async_listen(self, event_type: str, listener: Callable, **kwargs) -> Callable[[], None]:
        """Accept a listener and return a no-op deregister callable."""
        return lambda: None

    def async_listen_once(self, event_type: str, listener: Callable) -> Callable[[], None]:
        """Accept a one-shot listener and return a no-op deregister callable."""
        return lambda: None


class NoopServices:
    """``hass.services`` stand-in; registrations are dropped."""

    def async_register(self, domain: str, service: str, handler: Callable, **kwargs) -> None:
        """Drop a service registration."""

    def async_has_service(self, domain: str, service: str) -> bool:
        """Report that no service is registered."""
        return False


class ConfigEntriesStore:
    """``hass.config_entries`` stand-in with persistence support.

    ``async_update_entry`` mutates the entry and calls its ``persist()`` hook
    when present, which the standalone runner wires to a JSON file so the
    Mercedes auth token survives restarts.
    """

    def async_update_entry(
        self,
        entry,
        *,
        data: dict | None = None,
        options: dict | None = None,
        title: str | None = None,
        **kwargs,
    ) -> bool:
        """Update entry data/options and persist the entry."""
        changed = False
        if data is not None:
            entry.data = data
            changed = True
        if options is not None:
            entry.options = options
            changed = True
        if title is not None:
            entry.title = title
            changed = True
        persist = getattr(entry, "persist", None)
        if callable(persist):
            persist()
        return changed

    async def async_forward_entry_setups(self, entry, platforms) -> None:
        """Never forward platforms - the standalone runner creates no entities."""

    async def async_unload_platforms(self, entry, platforms) -> bool:
        """Report platforms as unloaded."""
        return True


class HomeAssistant:
    """Minimal runnable Home Assistant stand-in."""

    def __init__(self, config_dir: str, loop: asyncio.AbstractEventLoop | None = None) -> None:
        """Initialize with the standalone data directory."""
        self.config = Config(config_dir)
        self.data: dict[Any, Any] = {}
        self.loop = loop or asyncio.get_running_loop()
        self.bus = Bus()
        self.config_entries = ConfigEntriesStore()
        self.services = NoopServices()

    def async_create_task(self, target, name: str | None = None, **kwargs) -> asyncio.Task:
        """Schedule a coroutine on the running loop."""
        return asyncio.ensure_future(target)

    def async_create_background_task(self, target, name: str, **kwargs) -> asyncio.Task:
        """Schedule a background coroutine on the running loop."""
        return asyncio.ensure_future(target)

    def async_add_executor_job(self, target: Callable, *args) -> asyncio.Future:
        """Run a blocking callable in the default executor.

        Schedules immediately and returns the future, matching HA: upstream
        calls this both awaited and fire-and-forget, and the fire-and-forget
        calls must still run (an unawaited ``async def`` would not).
        """
        return self.loop.run_in_executor(None, functools.partial(target, *args))
