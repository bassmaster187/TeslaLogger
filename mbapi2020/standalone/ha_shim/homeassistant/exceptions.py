"""Exception stand-ins matching the names upstream imports."""

from __future__ import annotations


class HomeAssistantError(Exception):
    """General Home Assistant error."""


class ServiceValidationError(HomeAssistantError):
    """Raised on invalid service input."""


class ConfigEntryError(HomeAssistantError):
    """Raised on unrecoverable config entry errors."""


class ConfigEntryAuthFailed(HomeAssistantError):
    """Raised when the config entry credentials are no longer valid."""


class ConfigEntryNotReady(HomeAssistantError):
    """Raised when a config entry can not be set up yet."""


class UnknownFlow(HomeAssistantError):
    """Raised when a flow id is unknown."""
