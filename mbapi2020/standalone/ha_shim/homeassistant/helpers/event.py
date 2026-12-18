"""Timer helpers matching the HA event helpers used by client/ws_pause."""

from __future__ import annotations

import asyncio
from collections.abc import Callable
from datetime import datetime


def async_call_later(hass, delay: float, action) -> Callable[[], None]:
    """Run ``action(now)`` after ``delay`` seconds; returns a cancel callable."""

    def _fire() -> None:
        from homeassistant.util import dt as dt_util  # noqa: PLC0415

        result = action(dt_util.now())
        if asyncio.iscoroutine(result):  # coroutine callbacks get scheduled
            hass.async_create_task(result)

    timer = hass.loop.call_later(delay, _fire)
    return timer.cancel


def async_track_point_in_time(hass, action, point_in_time: datetime) -> Callable[[], None]:
    """Run ``action(now)`` at an absolute time; returns a cancel callable."""

    def _fire() -> None:
        result = action(point_in_time)
        if asyncio.iscoroutine(result):
            hass.async_create_task(result)

    delay = (point_in_time - datetime.now(point_in_time.tzinfo)).total_seconds()
    timer = hass.loop.call_later(max(delay, 0.0), _fire)
    return timer.cancel


def async_track_time_interval(hass, action, interval) -> Callable[[], None]:
    """Run ``action(now)`` every ``interval``; returns a cancel callable."""

    def _reschedule() -> None:
        hass.loop.call_later(interval.total_seconds(), _fire)

    def _fire() -> None:
        from homeassistant.util import dt as dt_util  # noqa: PLC0415

        result = action(dt_util.now())
        if asyncio.iscoroutine(result):
            hass.async_create_task(result)
        _reschedule()

    _reschedule()
    return lambda: None
