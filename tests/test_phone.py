"""S4-1: the phone companion hub (server/phone.py).

The PC queues a command ("open Zomato on my phone"), the phone polls it,
runs it and reports success or failure; a wrong token is a bare 401; a
request typed on the phone becomes the brain's own user turn and shows in
the shared history. No sockets in the unit tests; one test serves the real
listener and talks to it over loopback HTTP and WebSocket.
"""

from __future__ import annotations

import asyncio
import json

import pytest

from voxclick.server.phone import PhoneHub, is_sensitive, lan_ip, pair_url


def hub(tmp_path, **kwargs):
    return PhoneHub(tmp_path, **kwargs)


def test_a_pc_command_is_queued_polled_and_answered(tmp_path):
    h = hub(tmp_path)
    cmd = h.queue_command("open_app", "Zomato", raw="open Zomato on my phone")
    assert cmd["status"] == "queued" and cmd["action"] == "open_app"

    delivered = h.poll("pixel")
    assert [c["target"] for c in delivered] == ["Zomato"]
    assert h.poll("pixel") == []  # handed out once, not twice
    assert h.online() is True

    h.deliver_result({"id": cmd["id"], "ok": True, "detail": "opened"})
    outcome = h.describe(cmd["id"])
    assert outcome["status"] == "done" and outcome["ok"] is True and outcome["result"] == "opened"


def test_a_phone_failure_is_kept_for_the_pc_to_report(tmp_path):
    h = hub(tmp_path)
    cmd = h.queue_command("open_url", "https://example.com")
    h.poll("pixel")
    h.deliver_result({"id": cmd["id"], "ok": False, "error": "no app handles this link"})
    outcome = h.describe(cmd["id"])
    assert outcome["status"] == "failed" and outcome["ok"] is False
    assert "no app handles" in outcome["error"]


def test_wait_result_returns_a_late_answer(tmp_path):
    h = hub(tmp_path)
    cmd = h.queue_command("notify", "stand up")
    h.poll("pixel")
    h.deliver_result({"id": cmd["id"], "ok": True, "detail": "notified"})
    got = h.wait_result(cmd["id"], timeout=0.2)
    assert got is not None and got["ok"] is True


def test_wait_result_after_the_deadline_says_the_phone_did_not_answer(tmp_path):
    h = hub(tmp_path)
    cmd = h.queue_command("notify", "stand up")
    got = h.wait_result(cmd["id"], timeout=0.02)
    assert got is not None and got["ok"] is False and "did not answer" in got["error"]


def test_sensitive_actions_need_confirmation_on_the_pc(tmp_path):
    h = hub(tmp_path)
    with pytest.raises(PermissionError):
        h.queue_command("share", "the report to Priya")
    assert h.queue_command("share", "the report to Priya", confirm=True)["status"] == "queued"
    # Opening an app is not sensitive: no confirmation needed.
    assert h.queue_command("open_app", "Zomato")["status"] == "queued"


def test_a_bad_action_or_empty_target_is_rejected(tmp_path):
    h = hub(tmp_path)
    with pytest.raises(ValueError):
        h.queue_command("reboot", "the phone")
    with pytest.raises(ValueError):
        h.queue_command("open_app", "   ")


def test_is_sensitive_covers_the_words_that_touch_people_and_money():
    assert is_sensitive("send the invoice to Priya")
    assert is_sensitive("order a pizza")
    assert is_sensitive("delete my photos")
    assert not is_sensitive("open Zomato")
    assert not is_sensitive("open the settings")


def test_token_is_generated_persisted_and_owner_only(tmp_path):
    h = hub(tmp_path)
    token = h.token
    assert len(token) >= 16
    state = tmp_path / "phone.json"
    assert state.exists()
    assert json.loads(state.read_text())["token"] == token
    # A new hub on the same data dir finds the same token, so a paired phone
    # keeps working across brain restarts.
    assert PhoneHub(tmp_path).token == token


def test_rotate_token_unpairs_the_phone(tmp_path):
    h = hub(tmp_path)
    before = h.token
    after = h.rotate_token()
    assert after != before and h.token == after
    assert PhoneHub(tmp_path).token == after


def test_a_configured_token_wins_and_is_not_written(tmp_path):
    h = hub(tmp_path, token="f" * 32)
    assert h.token == "f" * 32
    assert not (tmp_path / "phone.json").exists()


def test_pair_url_carries_the_address_and_token():
    url = pair_url("http://192.168.1.5:8765/", "abc123", "kitchen pc")
    assert url == "http://192.168.1.5:8765/phone/pair?token=abc123&name=kitchen pc"


def test_base_url_reports_the_lan_address_for_a_loopback_bind(tmp_path):
    h = PhoneHub(tmp_path, host="127.0.0.1", port=8765)
    assert h.base_url() == f"http://{lan_ip()}:8765"
    assert h.pair_payload()["reachable"] is False
    h2 = PhoneHub(tmp_path, host="192.168.1.5", port=8765)
    assert h2.base_url() == "http://192.168.1.5:8765"


def test_a_lan_port_is_what_the_phone_pairs_to(tmp_path):
    h = PhoneHub(tmp_path, host="127.0.0.1", port=8765, lan_port=8766)
    assert h.base_url() == f"http://{lan_ip()}:8766"
    payload = h.pair_payload()
    assert payload["reachable"] is True and payload["base"].endswith(":8766")


def test_phone_token_and_port_cannot_be_set_by_a_working_folder_config(monkeypatch, tmp_path, capsys):
    import voxclick.config as config

    monkeypatch.setattr(config, "CONFIG_PATHS", [tmp_path / "none.toml", config.CWD_CONFIG])
    monkeypatch.chdir(tmp_path)
    (tmp_path / "voxclick.toml").write_text('phone_token = "planted"\nphone_port = 9999\nmax_turns = 3\n', encoding="utf-8")
    cfg = config.load_config()
    assert cfg.phone_token == "" and cfg.phone_port == 0 and cfg.max_turns == 3
    assert "ignoring phone_token" in capsys.readouterr().err


def test_phone_port_is_validated(tmp_path):
    from voxclick.config import ConfigError, load_config

    bad = tmp_path / "bad.toml"
    bad.write_text("phone_port = 70000\n")
    with pytest.raises(ConfigError, match="phone_port must be 0"):
        load_config(bad)
    good = tmp_path / "good.toml"
    good.write_text("phone_port = 8766\n")
    assert load_config(good).phone_port == 8766


def test_authorized_accepts_header_bearer_or_query(tmp_path):
    h = hub(tmp_path, token="secret-token-value")
    assert h.authorized({"X-VoxClick-Token": "secret-token-value"})
    assert h.authorized({"Authorization": "Bearer secret-token-value"})
    assert h.authorized({}, {"token": ["secret-token-value"]})
    assert not h.authorized({"X-VoxClick-Token": "wrong"})
    assert not h.authorized({})
    assert not h.authorized({}, {"token": [""]})


def test_a_phone_request_without_a_session_is_recorded_as_offline(tmp_path):
    h = hub(tmp_path)
    row_id = h.accept_request("open my notes")
    rows = h.history_rows()
    assert rows[0]["id"] == row_id and rows[0]["status"] == "offline"
    assert rows[0]["from"] == "phone" and rows[0]["text"] == "open my notes"


def test_a_phone_request_runs_through_the_session_and_lands_in_history(tmp_path):
    from voxclick.config import Config
    from voxclick.server.session import Session

    h = hub(tmp_path)

    async def run():
        s = Session(Config(data_dir=str(tmp_path)))
        await s.create({"mode": "dry-run", "modes": ["dry-run"]})
        h.session_getter = lambda: s
        # A reminder runs without a screen frame or a model, like a spoken one.
        text = "remind me in five minutes to stretch"
        row_id = h.accept_request(text)
        # The request is a task in the same store the desktop app sees.
        for _ in range(200):
            row = next(r for r in h.history_rows() if r["id"] == row_id)
            if row["status"] in ("done", "error"):
                break
            await asyncio.sleep(0.01)
        assert row["status"] == "done", row
        assert s.tasks.list()[-1].title == text
        assert (tmp_path / "turns.jsonl").exists()

    asyncio.run(run())


# ---------------------------------------------------------------- HTTP routes
def call(h, route, query=None, headers=None):
    from urllib.parse import urlencode

    class Req:
        def __init__(self):
            self.path = route + ("?" + urlencode(query) if query else "")
            self.method = "GET"
            self.headers = headers or {}

    from websockets.datastructures import Headers

    req = Req()
    req.headers = Headers(req.headers)
    response = h.http(None, req)
    return response


def body(response):
    return json.loads(bytes(response.body).decode())


def test_health_needs_no_token_but_everything_else_does(tmp_path):
    h = hub(tmp_path, token="t" * 24)
    assert call(h, "/phone/health").status_code == 200
    unauth = call(h, "/phone/poll", {"phone": "p"})
    assert unauth.status_code == 401 and body(unauth)["error"] == "unauthorized"


def test_command_routes_queue_and_report_through_http(tmp_path):
    h = hub(tmp_path, token="t" * 24)
    auth = {"X-VoxClick-Token": "t" * 24}
    made = call(h, "/phone/command", {"action": "open_app", "target": "Zomato"}, auth)
    assert made.status_code == 200
    cid = body(made)["id"]

    polled = call(h, "/phone/poll", {"phone": "pixel"}, auth)
    assert [c["target"] for c in body(polled)["commands"]] == ["Zomato"]

    reported = call(h, "/phone/result", {"id": cid, "ok": "true", "detail": "opened"}, auth)
    assert reported.status_code == 200 and body(reported)["status"] == "done"
    outcome = call(h, "/phone/outcome", {"id": cid}, auth)
    assert body(outcome)["ok"] is True and body(outcome)["result"] == "opened"


def test_sensitive_command_is_a_403_with_needs_confirmation(tmp_path):
    h = hub(tmp_path, token="t" * 24)
    auth = {"X-VoxClick-Token": "t" * 24}
    refused = call(h, "/phone/command", {"action": "share", "target": "the report to Priya"}, auth)
    assert refused.status_code == 403 and body(refused)["needs_confirmation"] is True


def test_a_post_is_405_since_only_get_is_served(tmp_path):
    from websockets.datastructures import Headers

    h = hub(tmp_path)

    class Req:
        path = "/phone/poll"
        method = "POST"
        headers = Headers({})

    assert h.http(None, Req()).status_code == 405


def test_other_paths_fall_through_to_the_session_handler(tmp_path):
    from websockets.datastructures import Headers

    h = hub(tmp_path)

    class Req:
        def __init__(self, path):
            self.path = path
            self.method = "GET"
            self.headers = Headers({})

    assert h.http(None, Req("/v1/session")) is None
    assert h.http(None, Req("/phone/session")) is None  # the WebSocket upgrade


# ------------------------------------------------------------ real listener
def test_the_real_listener_serves_the_phone_and_still_serves_the_app(tmp_path):
    """One port, two protocols: HTTP for the phone, WebSocket for the app."""
    import httpx
    from websockets.asyncio.client import connect
    from websockets.asyncio.server import serve

    from voxclick.config import Config
    from voxclick.server import Hub

    cfg = Config(data_dir=str(tmp_path))
    h = Hub(cfg, host="127.0.0.1", port=0)

    async def run():
        async with serve(h.websocket, "127.0.0.1", 0, origins=[None], process_request=h.phone.http) as server:
            port = server.sockets[0].getsockname()[1]
            h.phone.port = port
            async with httpx.AsyncClient() as c:
                health = await c.get(f"http://127.0.0.1:{port}/phone/health")
                assert health.status_code == 200 and health.json()["ok"] is True

                denied = await c.get(f"http://127.0.0.1:{port}/phone/pair", headers={"X-VoxClick-Token": "bad"})
                assert denied.status_code == 401

                paired = await c.get(f"http://127.0.0.1:{port}/phone/pair")
                # No token at all is also refused (the phone presents one).
                assert paired.status_code == 401

                token = h.phone.token
                ok = await c.get(f"http://127.0.0.1:{port}/phone/pair?token={token}")
                assert ok.status_code == 200 and ok.json()["token"] == token

                # Queue a command on the PC, then the phone's WebSocket gets it.
                cmd = h.phone.queue_command("open_app", "Zomato")
                async with connect(f"ws://127.0.0.1:{port}/phone/session?token={token}", proxy=None) as ws:
                    await ws.send(json.dumps({"type": "phone.pair", "name": "pixel"}))
                    assert json.loads(await ws.recv())["type"] == "phone.paired"
                    await ws.send(json.dumps({"type": "phone.poll"}))
                    commands = json.loads(await ws.recv())["commands"]
                    assert [c["id"] for c in commands] == [cmd["id"]]
                    await ws.send(json.dumps({"type": "phone.result", "id": cmd["id"], "ok": True, "detail": "opened"}))
                    ack = json.loads(await ws.recv())
                    assert ack["type"] == "phone.result.ack" and ack["status"] == "done"
                assert h.phone.describe(cmd["id"])["result"] == "opened"

                # The app session path is untouched: a bad first frame still
                # closes with 1008, exactly as without the phone hub.
                async with connect(f"ws://127.0.0.1:{port}/v1/session", proxy=None) as ws:
                    await ws.send('{"type":"session.create","data":null}')
                    from websockets.exceptions import ConnectionClosed

                    with pytest.raises(ConnectionClosed):
                        await ws.recv()
                    assert ws.close_code == 1008

    asyncio.run(run())


def test_the_lan_listener_serves_only_phone_routes(tmp_path):
    """Wi-Fi on: a second listener on all interfaces. The app path does not
    exist there; the phone routes do, behind the token."""
    import httpx
    from websockets.asyncio.client import connect
    from websockets.exceptions import ConnectionClosed

    from voxclick.config import Config
    from voxclick.server import Hub, _phone_lan_listener

    cfg = Config(data_dir=str(tmp_path), phone_port=8766)
    h = Hub(cfg, host="127.0.0.1", port=0)

    async def run():
        async with _phone_lan_listener(h, cfg) as server:
            port = server.sockets[0].getsockname()[1]
            async with httpx.AsyncClient() as c:
                # The phone routes answer (health without a token, pair with one).
                health = await c.get(f"http://127.0.0.1:{port}/phone/health")
                assert health.status_code == 200
                token = h.phone.token
                pair = await c.get(f"http://127.0.0.1:{port}/phone/pair?token={token}")
                assert pair.status_code == 200 and pair.json()["token"] == token
                # A bad token is still a bare 401.
                assert (await c.get(f"http://127.0.0.1:{port}/phone/poll?token=bad")).status_code == 401
                # The desktop app path is not exposed on the LAN listener.
                assert (await c.get(f"http://127.0.0.1:{port}/v1/session")).status_code == 404
                assert (await c.get(f"http://127.0.0.1:{port}/anything")).status_code == 404

                # The phone WebSocket works on the LAN port.
                async with connect(f"ws://127.0.0.1:{port}/phone/session?token={token}", proxy=None) as ws:
                    await ws.send(json.dumps({"type": "phone.pair", "name": "pixel"}))
                    assert json.loads(await ws.recv())["type"] == "phone.paired"
                # ...and an app session upgrade is refused, not served.
                async with connect(f"ws://127.0.0.1:{port}/v1/session", proxy=None) as ws:
                    with pytest.raises(ConnectionClosed):
                        await ws.recv()
                    assert ws.close_code == 1008

    asyncio.run(run())


def test_the_lan_listener_is_off_without_a_phone_port(tmp_path):
    from voxclick.config import Config
    from voxclick.server import _NullListener, _phone_lan_listener

    listener = _phone_lan_listener(None, Config(phone_port=0))
    assert isinstance(listener, _NullListener)