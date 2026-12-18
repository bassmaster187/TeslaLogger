"""Define package errors."""

from __future__ import annotations

from homeassistant.exceptions import ConfigEntryAuthFailed, HomeAssistantError


class MbapiError(HomeAssistantError):
    """Define a base error."""


class WebsocketError(MbapiError):
    """Define an error related to generic websocket errors."""


class RequestError(MbapiError):
    """Define an error related to generic websocket errors."""


class MBAuthError(ConfigEntryAuthFailed):
    """Define an error related to authentication.

    ``error_codes`` holds the codes from a JSON error body (e.g. ``["3008"]``),
    so callers can tell a rejected input apart from rejected credentials.
    """

    error_codes: tuple[str, ...] = ()


class MBInvalidUsernameError(MBAuthError):
    """The login backend rejected the account name as no valid e-mail or phone number."""


class MBAuthTemporaryError(MbapiError):
    """Define an auth server failure that says nothing about the credentials."""


class MBRateLimitedError(MBAuthTemporaryError):
    """The auth server throttled us (HTTP 429).

    Mercedes-Benz China applies an IP/account sliding window on
    ``POST /v1/login``. Retrying immediately only extends the block, so the
    config flow surfaces a "wait, then retry" message instead of "wrong PIN".
    """


class MBAuth2FAError(ConfigEntryAuthFailed):
    """Define an error related to two-factor authentication (2FA)."""


class MBLegalTermsError(ConfigEntryAuthFailed):
    """Define an error related to acceptance of legal terms."""
