"""Repairs component stand-in (repairs.py subclasses RepairsFlow)."""

from __future__ import annotations

from homeassistant.data_entry_flow import FlowHandler


class RepairsFlow(FlowHandler):
    """Repair flow base class; repair flows never run in standalone mode."""

    async def async_step_init(self, user_input=None):
        """Abort immediately - there is no UI."""
        return self.async_abort(reason="not_supported")
