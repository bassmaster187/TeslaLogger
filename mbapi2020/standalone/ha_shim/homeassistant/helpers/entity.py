"""Entity base classes; the standalone runner never instantiates entities."""

from __future__ import annotations

from typing import Any


class Entity:
    """Base class stand-in."""

    entity_id: str | None = None
    name: str | None = None
    should_poll: bool = True


class EntityDescription:
    """Description container accepting the upstream keyword arguments."""

    def __init__(self, **kwargs: Any) -> None:
        """Store whatever fields the description declares."""
        self.__dict__.update(kwargs)
