"""Repair issue registry stand-in; issues are logged, never shown."""

from __future__ import annotations

import logging

LOGGER = logging.getLogger(__name__)


class IssueSeverity:
    """Severity names matching the HA issue registry."""

    ERROR = "error"
    WARNING = "warning"
    CRITICAL = "critical"


def async_create_issue(hass, domain: str, issue_id: str, *, translations_key: str | None = None, **kwargs) -> None:
    """Log the issue instead of creating it - there is no UI to show it in."""
    LOGGER.debug("Repair issue skipped (no UI): %s/%s %s", domain, issue_id, translations_key)


def async_delete_issue(hass, domain: str, issue_id: str) -> None:
    """Drop a previously skipped issue."""


def async_get(hass):
    """Return a registry stand-in with no issues."""
    return _Registry()


class _Registry:
    """Empty issue registry stand-in."""

    issues: dict = {}

    def async_create_issue(self, domain: str, issue_id: str, **kwargs) -> None:
        """Log the issue instead of creating it."""
        LOGGER.debug("Repair issue skipped (no UI): %s/%s", domain, issue_id)

    def async_delete_issue(self, domain: str, issue_id: str) -> None:
        """Drop a previously skipped issue."""

    def async_get_issue(self, domain: str, issue_id: str):
        """Return None - no issue is ever stored."""
        return
