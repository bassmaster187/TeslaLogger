"""Datetime helpers matching ``homeassistant.util.dt``.

Backed by the local timezone so timestamps land in the file as wall-clock time.
"""

from __future__ import annotations

from datetime import UTC, datetime

DEFAULT_TIME_ZONE = datetime.now().astimezone().tzinfo


def now() -> datetime:
    """Return the current local time with timezone."""
    return datetime.now(UTC).astimezone()


def utcnow() -> datetime:
    """Return the current UTC time with timezone."""
    return datetime.now(UTC)


def as_local(value: datetime) -> datetime:
    """Convert a datetime to local time."""
    if value.tzinfo is None:
        return value.replace(tzinfo=DEFAULT_TIME_ZONE)
    return value.astimezone(DEFAULT_TIME_ZONE)


def as_utc(value: datetime) -> datetime:
    """Convert a datetime to UTC."""
    if value.tzinfo is None:
        return value.replace(tzinfo=UTC)
    return value.astimezone(UTC)


def as_timestamp(value: datetime) -> float:
    """Convert a datetime to an epoch timestamp."""
    return as_local(value).timestamp()


def parse_datetime(value: str | None) -> datetime | None:
    """Parse an ISO datetime string, returning None on failure."""
    if not value:
        return None
    try:
        return datetime.fromisoformat(value)
    except ValueError:
        return None


def parse_date(value: str | None):
    """Parse an ISO date string, returning None on failure."""
    if not value:
        return None
    try:
        return datetime.strptime(value, "%Y-%m-%d").date()
    except ValueError:
        return None
