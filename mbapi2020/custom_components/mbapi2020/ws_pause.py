"""Daily websocket pause that keeps a session below the MB handshake limit."""

from __future__ import annotations

from datetime import UTC, date, datetime, time, timedelta
from typing import TYPE_CHECKING

from homeassistant.core import CALLBACK_TYPE, HomeAssistant
from homeassistant.helpers.event import async_track_point_in_time
from homeassistant.util import dt as dt_util

from .const import (
    CONF_REGION,
    CONF_WS_PAUSE_ENABLED,
    CONF_WS_PAUSE_START_HOUR,
    DEFAULT_WS_PAUSE_START_HOUR,
    LOGGER,
    REGION_CHINA,
    WS_PAUSE_DURATION,
    WS_PAUSE_LEAD,
)

if TYPE_CHECKING:
    from homeassistant.config_entries import ConfigEntry

    from .coordinator import MBAPI2020DataUpdateCoordinator


def pause_enabled(config_entry: ConfigEntry) -> bool:
    """Return whether the daily pause is on; without an explicit option only China uses it."""
    value = config_entry.options.get(CONF_WS_PAUSE_ENABLED)
    if value is None:
        return config_entry.data.get(CONF_REGION) == REGION_CHINA
    return bool(value)


def pause_start_hour(config_entry: ConfigEntry) -> int:
    """Return the local hour the pause is built around (the selector stores it as text)."""
    try:
        hour = int(config_entry.options.get(CONF_WS_PAUSE_START_HOUR, DEFAULT_WS_PAUSE_START_HOUR))
    except (TypeError, ValueError):
        return DEFAULT_WS_PAUSE_START_HOUR
    return hour if 0 <= hour <= 23 else DEFAULT_WS_PAUSE_START_HOUR


def _window_for_day(day: date, start_hour: int, tz) -> tuple[datetime, datetime]:
    """Return the UTC window of the pause that belongs to the given local day.

    The end is computed in UTC, so a daylight saving change never shortens the pause.
    """
    start = datetime.combine(day, time(start_hour), tzinfo=tz).astimezone(UTC) - WS_PAUSE_LEAD
    return start, start + WS_PAUSE_DURATION


def pause_window(now: datetime, start_hour: int) -> tuple[datetime, datetime] | None:
    """Return the pause window (UTC) that contains now, or None outside of a pause."""
    now_utc = now.astimezone(UTC)
    for offset in (1, 0, -1):
        start, end = _window_for_day(now.date() + timedelta(days=offset), start_hour, now.tzinfo)
        if start <= now_utc < end:
            return start, end
    return None


def next_pause_start(now: datetime, start_hour: int) -> datetime:
    """Return the start (UTC) of the next pause after now."""
    now_utc = now.astimezone(UTC)
    for offset in (0, 1, 2):
        start, _ = _window_for_day(now.date() + timedelta(days=offset), start_hour, now.tzinfo)
        if start > now_utc:
            return start
    raise AssertionError("no pause start within two days")  # unreachable: one window per day


class WsPauseScheduler:
    """Stop the websocket once a day for WS_PAUSE_DURATION and serve the cars over REST meanwhile."""

    def __init__(self, hass: HomeAssistant, coordinator: MBAPI2020DataUpdateCoordinator, start_hour: int) -> None:
        """Initialize the scheduler; nothing happens before async_start."""
        self._hass = hass
        self._coordinator = coordinator
        self._start_hour = start_hour
        self._unsub: CALLBACK_TYPE | None = None
        self._stopped = False

    @property
    def _websocket(self):
        return self._coordinator.client.websocket

    def async_start(self) -> None:
        """Enter the pause at once when now lies inside a window, otherwise wait for the next one.

        Called before the first websocket connect, so a start inside the window never makes a handshake.
        """
        now = dt_util.now()
        window = pause_window(now, self._start_hour)
        if window is not None:
            self._set_paused(window[1])
            self._schedule(window[1], self._async_leave_pause)
        else:
            self._schedule(next_pause_start(now, self._start_hour), self._async_enter_pause)

    def async_stop(self) -> None:
        """Cancel the pending switch; called when the entry unloads."""
        self._stopped = True
        if self._unsub is not None:
            self._unsub()
            self._unsub = None

    def _schedule(self, when: datetime, action) -> None:
        if self._stopped:
            return
        LOGGER.debug("Websocket pause: next switch at %s", when)
        self._unsub = async_track_point_in_time(self._hass, action, when)

    def _set_paused(self, until: datetime | None) -> None:
        websocket = self._websocket
        if websocket is not None:
            websocket.paused_until = until
        for car in self._coordinator.client.cars.values():
            car.ws_pause_until = until
            car.publish_updates()

    async def _async_enter_pause(self, _now: datetime) -> None:
        """Close the websocket regardless of ignition or incoming messages and switch to REST."""
        self._unsub = None
        until = dt_util.utcnow() + WS_PAUSE_DURATION
        LOGGER.info("Websocket pause until %s (keeps the session below the MB handshake limit)", until)
        self._set_paused(until)
        self._schedule(until, self._async_leave_pause)
        websocket = self._websocket
        if websocket is not None:
            await websocket.async_stop()
        await self._coordinator.async_request_refresh()

    async def _async_leave_pause(self, _now: datetime) -> None:
        """Connect the websocket again and plan the next pause."""
        self._unsub = None
        LOGGER.info("Websocket pause ended, connecting")
        self._set_paused(None)
        self._schedule(next_pause_start(dt_util.now(), self._start_hour), self._async_enter_pause)
        websocket = self._websocket
        if websocket is None or self._stopped:
            return
        client = self._coordinator.client
        self._hass.async_create_background_task(
            websocket.async_connect(client.on_data), name="mbapi2020.ws_pause_resume"
        )
