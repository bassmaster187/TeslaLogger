"""Entity platform stand-ins (coordinator.py queries the platforms at runtime)."""

from __future__ import annotations

from collections.abc import Callable
from typing import Any

AddEntitiesCallback = Callable[..., Any]


class EntityPlatform:
    """Platform stand-in without entities."""

    domain: str = ""

    def async_add_entities(self, entities, update_before_add: bool = False) -> None:
        """Drop entities - the standalone runner has no state machine."""


def async_get_platforms(hass, integration_name: str) -> list[EntityPlatform]:
    """Report that no platform is set up, which makes upstream skip entity work."""
    return []
