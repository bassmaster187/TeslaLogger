"""Charging sessions the Mercedes-Benz backend keeps per account.

The backend lists every finished charging session of an account, month by
month, with the energy, the price and the place. Only the sessions are read:
the monthly sums the same response carries are the sum of its sessions, so the
entities can build whatever period they like from the sessions alone.

The monthly list does not name the car a session belongs to. With one car in
the account that is no question. With more than one, a second list is read
that does carry the VIN and each session is matched by its start and end time;
a session without a match stays unassigned rather than being guessed.
"""

from __future__ import annotations

import asyncio
from dataclasses import dataclass, replace
from datetime import datetime, timedelta
import logging
from typing import TYPE_CHECKING, Any

from homeassistant.util import dt as dt_util

from .const import (
    CHARGING_TRANSACTIONS_FAILURES_BEFORE_BACKOFF,
    CHARGING_TRANSACTIONS_RETRY_INTERVAL,
    CHARGING_TRANSACTIONS_UPDATE_INTERVAL,
)
from .errors import MBAuthError
from .helper import LogHelper as loghelper

if TYPE_CHECKING:
    from .client import Client

LOGGER = logging.getLogger(__name__)

SESSION_TYPE_HOME = "PRIVATE_HOME"


@dataclass(frozen=True)
class ChargingSession:
    """One finished charging session."""

    start: datetime
    stop: datetime
    energy_kwh: float
    cost: float | None
    currency: str | None
    session_type: str | None
    location_name: str | None = None
    location_address: str | None = None
    location_city: str | None = None
    vin: str | None = None


def _parse_time(value: Any) -> datetime | None:
    """Parse a backend timestamp, None when it is missing or malformed."""
    if not isinstance(value, str):
        return None
    try:
        parsed = datetime.fromisoformat(value)
    except ValueError:
        return None
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=dt_util.UTC)
    return parsed


def _match_key(start: datetime, stop: datetime) -> tuple[datetime, datetime]:
    """Return the key two lists agree on for the same session.

    One list reports seconds, the other may not, so the key is cut to the minute.
    """
    return (start.replace(second=0, microsecond=0), stop.replace(second=0, microsecond=0))


def is_monthly_response(payload: Any) -> bool:
    """Tell a monthly session list from an error body or an empty answer.

    A month without any session has no transactions key at all, so the keys
    that are always present decide.
    """
    return isinstance(payload, dict) and ("transactions" in payload or "registrationDate" in payload)


def parse_sessions(payload: Any) -> list[ChargingSession]:
    """Read the sessions of one monthly list, oldest first.

    The values arrive as single precision floats (3.490000009536743), so energy
    and price are rounded to what the backend actually means. The address of a
    session at home is left out: it is the owner's address and would end up in
    the recorder.
    """
    if not isinstance(payload, dict):
        return []
    by_day = payload.get("transactions")
    if not isinstance(by_day, dict):
        return []

    sessions: list[ChargingSession] = []
    for entries in by_day.values():
        if not isinstance(entries, list):
            continue
        for entry in entries:
            if not isinstance(entry, dict):
                continue
            start = _parse_time(entry.get("startDateTime"))
            stop = _parse_time(entry.get("stopDateTime"))
            energy = entry.get("chargingAmountInKwh")
            if start is None or stop is None or not isinstance(energy, (int, float)):
                continue

            cost = entry.get("grossPrice")
            session_type = entry.get("type")
            location = entry.get("location") if isinstance(entry.get("location"), dict) else {}
            is_home = session_type == SESSION_TYPE_HOME

            sessions.append(
                ChargingSession(
                    start=start,
                    stop=stop,
                    energy_kwh=round(float(energy), 3),
                    cost=round(float(cost), 2) if isinstance(cost, (int, float)) else None,
                    currency=entry.get("currency"),
                    session_type=session_type,
                    location_name=location.get("name"),
                    location_address=None if is_home else location.get("address"),
                    location_city=None if is_home else location.get("city"),
                )
            )

    sessions.sort(key=lambda session: session.stop)
    return sessions


def parse_vin_index(payload: Any) -> dict[tuple[datetime, datetime], str]:
    """Map start and end time of each session in the user transaction list to its VIN.

    Nothing else is read from that list: amounts and prices in it are text
    formatted for the app's language.
    """
    index: dict[tuple[datetime, datetime], str] = {}
    if not isinstance(payload, dict):
        return index
    entries = payload.get("transactions")
    if not isinstance(entries, list):
        return index

    for entry in entries:
        if not isinstance(entry, dict):
            continue
        start = _parse_time(entry.get("startTime"))
        stop = _parse_time(entry.get("endTime"))
        vin = entry.get("vin")
        if start is None or stop is None or not isinstance(vin, str) or not vin:
            continue
        index[_match_key(start, stop)] = vin
    return index


def months_to_fetch(now: datetime) -> list[tuple[int, int]]:
    """Return the previous and the current month as (year, month).

    A session is listed in the month it ended in and shows up some time after
    it ended, so the previous month is read as well.
    """
    previous = now.replace(day=1) - timedelta(days=1)
    return [(previous.year, previous.month), (now.year, now.month)]


class ChargingTransactions:
    """Fetch the charging sessions of the account and keep them per car."""

    def __init__(self, client: Client) -> None:
        """Initialize."""
        self._client = client
        self._sessions: dict[str, list[ChargingSession]] = {}
        self._next_update: datetime | None = None
        self._failures = 0
        self._loaded = False

    @property
    def loaded(self) -> bool:
        """Return if the list was read at least once, so that no sessions means none are listed."""
        return self._loaded

    def sessions_for(self, vin: str) -> list[ChargingSession]:
        """Return the known sessions of a car, oldest first."""
        return self._sessions.get(vin, [])

    def has_sessions(self, vin: str) -> bool:
        """Return if at least one session is known for the car."""
        return bool(self._sessions.get(vin))

    async def async_update(self, now: datetime | None = None) -> bool:
        """Fetch the sessions when the interval has passed, True when they were read."""
        now = now or dt_util.utcnow()
        if self._next_update is not None and now < self._next_update:
            return False
        if not self._client.cars:
            return False

        try:
            payloads = await asyncio.gather(
                *(self._client.webapi.get_charging_transactions(year, month) for year, month in months_to_fetch(now))
            )
        except MBAuthError:
            LOGGER.debug("Charging sessions not fetched, no valid token")
            return False

        # The current month is the last one requested: it decides whether the
        # account offers the list at all.
        if not is_monthly_response(payloads[-1]):
            self._failures += 1
            backoff = self._failures >= CHARGING_TRANSACTIONS_FAILURES_BEFORE_BACKOFF
            self._next_update = now + (
                CHARGING_TRANSACTIONS_RETRY_INTERVAL if backoff else CHARGING_TRANSACTIONS_UPDATE_INTERVAL
            )
            LOGGER.debug("No charging session list received, attempt %s", self._failures)
            return False

        self._failures = 0
        self._next_update = now + CHARGING_TRANSACTIONS_UPDATE_INTERVAL

        sessions = [session for payload in payloads for session in parse_sessions(payload)]
        self._sessions = await self._async_assign(sessions)
        self._loaded = True
        return True

    def _vin_aliases(self) -> dict[str, str]:
        """Map every identifier a car is known by to the key it has in client.cars."""
        aliases: dict[str, str] = {}
        for key, car in self._client.cars.items():
            aliases[key.upper()] = key
            for name in ("fin", "vin"):
                identifier = car.masterdata.get(name) if isinstance(car.masterdata, dict) else None
                if isinstance(identifier, str) and identifier:
                    aliases[identifier.upper()] = key
        return aliases

    async def _async_assign(self, sessions: list[ChargingSession]) -> dict[str, list[ChargingSession]]:
        """Sort the sessions by car."""
        assigned: dict[str, list[ChargingSession]] = {}
        if not sessions:
            return assigned

        cars = list(self._client.cars)
        if len(cars) == 1 and not self._client.excluded_cars:
            assigned[cars[0]] = [replace(session, vin=cars[0]) for session in sessions]
            return assigned

        try:
            index = parse_vin_index(await self._client.webapi.get_user_transactions())
        except MBAuthError:
            index = {}
        aliases = self._vin_aliases()

        unassigned = 0
        for session in sessions:
            reported_vin = index.get(_match_key(session.start, session.stop))
            key = aliases.get(reported_vin.upper()) if reported_vin else None
            if key is None:
                # Either no match, or the session belongs to an excluded car
                unassigned += 1
                continue
            assigned.setdefault(key, []).append(replace(session, vin=key))

        if unassigned:
            LOGGER.debug("%s charging sessions could not be assigned to a car", unassigned)
        for key, car_sessions in assigned.items():
            LOGGER.debug("%s charging sessions assigned to %s", len(car_sessions), loghelper.Mask_VIN(key))
        return assigned
