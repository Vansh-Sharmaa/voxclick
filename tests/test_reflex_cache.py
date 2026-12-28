from __future__ import annotations

import asyncio
import json

import httpx

from voxclick.reflex_cache import ReflexCache
from voxclick.tools import ToolBelt, ToolSettings


def test_reflex_cache_ttl_expiry():
    now = [100.0]
    cache = ReflexCache(now_fn=lambda: now[0])
    cache.set("weather", "Delhi", {"temp": 30}, ttl_s=300.0)
    assert cache.get("weather", "  delhi ") == (True, {"temp": 30})
    now[0] = 401.0
    assert cache.get("weather", "delhi") == (False, None)


def test_toolbelt_weather_hits_cache_without_second_network_call():
    calls = [0]

    def handler(request: httpx.Request) -> httpx.Response:
        calls[0] += 1
        if "geocoding-api" in str(request.url):
            return httpx.Response(200, json={"results": [{"name": "Pune", "country": "India", "latitude": 18.5, "longitude": 73.8}]})
        return httpx.Response(
            200,
            json={
                "current": {"temperature_2m": 28, "apparent_temperature": 29, "weather_code": 0, "wind_speed_10m": 5},
                "daily": {"temperature_2m_max": [31], "temperature_2m_min": [20], "precipitation_probability_max": [10]},
            },
        )

    belt = ToolBelt(ToolSettings(), transport=httpx.MockTransport(handler))
    r1 = asyncio.run(belt.weather("Pune"))
    assert calls[0] == 2
    r2 = asyncio.run(belt.weather("  pune "))
    assert calls[0] == 2  # No extra network call
    assert r1 == r2
