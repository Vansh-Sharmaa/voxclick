"""Small plugin system: one registry, named plugins and profiles.

A plugin installs its tools into a :class:`ToolRegistry`. A profile is a named
list of plugins; applying a profile installs each plugin once. This lets tools
(and, through handlers, providers or actions) be added without touching the
agent loop.

Profiles by default: ``core`` = research + mail + calendar; ``power`` = core
plus shell, files and subagents.
"""

from __future__ import annotations

from collections.abc import Callable, Iterable
from dataclasses import dataclass

from .registry import ToolRegistry, ToolSpec

DEFAULT_PROFILES: dict[str, tuple[str, ...]] = {
    "core": ("research", "mail", "calendar"),
    "power": ("research", "mail", "calendar", "shell", "files", "subagents"),
}


@dataclass(frozen=True)
class Plugin:
    name: str
    description: str
    install: Callable[[ToolRegistry], None]


class PluginManager:
    def __init__(
        self,
        registry: ToolRegistry,
        *,
        profiles: dict[str, Iterable[str]] | None = None,
    ) -> None:
        self.registry = registry
        self.profiles: dict[str, tuple[str, ...]] = {
            k: tuple(v) for k, v in (profiles or DEFAULT_PROFILES).items()
        }
        self._plugins: dict[str, Plugin] = {}
        self._applied: set[str] = set()

    def register(self, plugin: Plugin) -> Plugin:
        if not plugin.name:
            raise ValueError("a plugin needs a name")
        self._plugins[plugin.name] = plugin
        return plugin

    def add(self, name: str, description: str, specs: Iterable[ToolSpec] | Callable[[], Iterable[ToolSpec]]) -> Plugin:
        """Register a plugin that installs a fixed (or lazily built) tool list."""

        def install(registry: ToolRegistry) -> None:
            items = specs() if callable(specs) else specs
            for spec in items:
                registry.register(spec, replace=True)

        return self.register(Plugin(name, description, install))

    def available(self) -> list[str]:
        return list(self._plugins)

    @property
    def applied(self) -> tuple[str, ...]:
        return tuple(sorted(self._applied))

    def install(self, name: str) -> bool:
        if name in self._applied:
            return False
        plugin = self._plugins.get(name)
        if plugin is None:
            raise ValueError(f"unknown plugin {name!r}")
        plugin.install(self.registry)
        self._applied.add(name)
        return True

    def apply(self, profile: str | Iterable[str] = "core") -> list[str]:
        """Install every plugin in a profile (or a list of plugin names)."""
        names: Iterable[str]
        if isinstance(profile, str):
            if profile in self.profiles:
                names = self.profiles[profile]
            elif profile in self._plugins:
                names = (profile,)
            else:
                raise ValueError(f"unknown profile {profile!r}")
        else:
            names = profile
        applied: list[str] = []
        for name in names:
            if self.install(name):
                applied.append(name)
        return applied

    def tool_names(self) -> tuple[str, ...]:
        return self.registry.names()
