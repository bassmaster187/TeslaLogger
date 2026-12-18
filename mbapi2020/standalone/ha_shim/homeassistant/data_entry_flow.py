"""Flow stand-ins (repairs.py imports this module at runtime)."""

from __future__ import annotations

from typing import Any

FlowResult = dict[str, Any]


class UnknownFlow(Exception):
    """Raised when a flow id is unknown."""


class FlowInProgressError(Exception):
    """Raised when a flow is already in progress."""


class FlowHandler:
    """Config/repair flow base class stand-in (flows never run)."""

    flow_id: str = ""
    handler: str | None = None

    def async_show_form(self, **kwargs) -> FlowResult:
        """Return a form result."""
        return {"type": "form", **kwargs}

    def async_create_entry(self, **kwargs) -> FlowResult:
        """Return a create-entry result."""
        return {"type": "create_entry", **kwargs}

    def async_abort(self, **kwargs) -> FlowResult:
        """Return an abort result."""
        return {"type": "abort", **kwargs}
