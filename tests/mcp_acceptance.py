from acceptance_support import dotnet_executable

import json
import os
import subprocess
import sys
import tempfile
import time
from contextlib import ExitStack
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import Request, urlopen

root = Path(__file__).resolve().parents[1]
dotnet = dotnet_executable()
api_dll = root / "api" / "obj" / "mcp-check" / "ForeverPool.dll"
mcp_dll = root / "mcp" / "bin" / "Debug" / "net8.0" / "ForeverPool.Mcp.dll"
guild = "/api/guilds/Stood%20In%20Fire"
init = {"protocolVersion": "2025-11-25", "capabilities": {}, "clientInfo": {"name": "fixture", "version": "1"}}
tool_names = {"list_characters", "find_material", "find_crafter", "get_inventory", "get_auction_price"}
reader_token = "fixture-mcp-reader-token-004"
uploader_token = "fixture-logan-public-token-001"


def launch(stack, args, *, env, cwd=None, stdio=False):
    process = subprocess.Popen(
        args, cwd=cwd, env=env, text=True, encoding="utf-8",
        stdin=subprocess.PIPE if stdio else subprocess.DEVNULL,
        stdout=subprocess.PIPE if stdio else subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )

    def stop():
        if process.poll() is None:
            process.terminate()
        process.wait(timeout=5)
        for stream in (process.stdin, process.stdout):
            if stream is not None:
                stream.close()

    stack.callback(stop)
    return process


def rpc_message(method, params, request_id):
    message = {"jsonrpc": "2.0", "method": method, "params": params}
    if request_id is not None:
        message["id"] = request_id
    return message


def stdio(process, method, params=None, request_id=1):
    process.stdin.write(json.dumps(rpc_message(method, params or {}, request_id)) + "\n")
    process.stdin.flush()
    if request_id is not None:
        return json.loads(process.stdout.readline())


def connect_stdio(process):
    result = stdio(process, "initialize", init)["result"]
    assert result["protocolVersion"] == init["protocolVersion"]
    stdio(process, "notifications/initialized", request_id=None)
    tools = stdio(process, "tools/list")["result"]["tools"]
    assert {tool["name"] for tool in tools} == tool_names
    assert all(tool["annotations"]["readOnlyHint"] is True for tool in tools)


def call_stdio(process, name, arguments=None):
    return stdio(process, "tools/call", {"name": name, "arguments": arguments or {}})["result"]


def request(url, payload=None, method=None, headers=None, expected=200):
    request_headers = {"Content-Type": "application/json", **(headers or {})}
    data = None if payload is None else json.dumps(payload).encode()
    try:
        response = urlopen(Request(url, data=data, method=method, headers=request_headers), timeout=4)
    except HTTPError as error:
        response = error
    with response:
        body = response.read().decode()
        assert response.status == expected, (response.status, body)
        if not body:
            return None
        if response.headers.get("Content-Type", "").startswith("text/event-stream"):
            body = next(line[6:] for line in body.splitlines() if line.startswith("data: "))
        return json.loads(body)


def wait(action):
    for _ in range(30):
        try:
            return action()
        except OSError:
            time.sleep(.2)
    raise AssertionError("Local service did not become ready.")


with ExitStack() as stack:
    temporary = Path(stack.enter_context(tempfile.TemporaryDirectory()))
    roster = json.loads((root / "fixtures" / "roster.json").read_text())
    roster["members"].append({"guild": "Stood In Fire", "id": "mcp-reader", "token": reader_token, "readOnly": True})
    roster_file = temporary / "roster.json"
    roster_file.write_text(json.dumps(roster))
    private_url = "http://127.0.0.1:5112"
    env = dict(os.environ, LocalAuto="false", FixtureMemory="true", Roster=str(roster_file))
    launch(stack, [dotnet, api_dll, "--urls", private_url], env=env, cwd=root / "api")
    read_headers = {"Authorization": "Bearer " + reader_token}
    wait(lambda: request(private_url + guild + "/mcp/access", headers=read_headers))
    request(private_url + "/mcp", rpc_message("initialize", init, 1), "POST", expected=404)
    subprocess.run([sys.executable, str(root / "tests" / "acceptance.py"), "--url", private_url, "--seed-only"],
                   check=True, env=env)
    attempt = private_url + guild + "/characters/us-pvp%3Asample-a/sharing/bags"
    request(attempt, {"enabled": False, "generation": 2}, "PUT", read_headers, expected=403)
    request(private_url + "/api/guilds/other/inventory/characters", headers=read_headers, expected=403)

    config = dict(env, FOREVER_POOL_MCP_API=private_url, FOREVER_POOL_MCP_READER_TOKEN=reader_token,
                  FOREVER_POOL_MCP_GUILD="Stood In Fire")
    mcp = launch(stack, [dotnet, mcp_dll], stdio=True, env=config)
    connect_stdio(mcp)
    material = call_stdio(mcp, "find_material", {"itemId": 12359})["structuredContent"]["data"]
    assert any(row["result"] == 12 and row["category"] == "bags" for row in material)
    assert any(row["result"] == 8 and row["category"] == "bank" for row in material)
    craft = call_stdio(mcp, "find_crafter", {"query": "Warder"})["structuredContent"]["data"]
    assert any(row["result"] and row["result"][0]["name"].startswith("Warder") for row in craft)
    inventory = call_stdio(mcp, "get_inventory", {"characterId": "us-pvp:sample-a"})["structuredContent"]["data"]
    assert inventory["name"] == "Logan Phx"
    assert stdio(mcp, "tools/call", {"name": "upload", "arguments": {}}).get("error")
    assert call_stdio(mcp, "find_material", {"itemId": -1})["isError"]
    request(attempt, {"enabled": False, "generation": 2}, "PUT",
            {"Authorization": "Bearer " + uploader_token})
    inventory = call_stdio(mcp, "get_inventory", {"characterId": "us-pvp:sample-a"})["structuredContent"]["data"]
    bags = next(item for item in inventory["sections"] if item["category"] == "bags")
    assert bags["status"] == "notShared" and bags["data"] is None
    print("PASS MCP stdio tools, read-only hints, input errors, guild isolation and immediate revocation")

    bad = launch(stack, [dotnet, mcp_dll], stdio=True,
                 env=dict(config, FOREVER_POOL_MCP_READER_TOKEN=uploader_token))
    connect_stdio(bad)
    assert call_stdio(bad, "list_characters")["isError"]
    print("PASS adapter rejects an uploader credential")

    local_url = "http://127.0.0.1:5113"
    local_env = dict(os.environ, LocalAuto="true", LocalPort="5113", LocalGuild="Stood In Fire", LocalStore=str(temporary / "store"))
    launch(stack, [dotnet, api_dll], env=local_env, cwd=root / "api")
    wait(lambda: request(local_url + guild + "/local/status"))
    local_headers = {"X-Forever-Pool-Local": "1"}
    owner = request(local_url + guild + "/local/discover",
                    {"guid": "Player-fixture-local", "name": "Local Test", "realm": "US PvP", "categories": ["gold", "xp", "quests", "market"]},
                    "PUT", local_headers)
    request(local_url + guild + "/characters/US%20PvP%3APlayer-fixture-local/snapshot",
            {"version": 1, "generation": owner["generation"], "sections": {
                "gold": {"observedAt": "2025-01-01T00:00:00Z", "data": 42},
                "xp": {"observedAt": "2025-01-01T00:00:00Z",
                       "data": {"level": 34, "current": 18400, "maximum": 36000}},
                "market": {"observedAt": "2025-01-01T00:00:00Z", "data": [
                    {"itemId": 12359, "market": "us-pvp-Alliance", "source": "Mastercraft", "kind": "lowest-listing",
                     "copper": 4200, "priceObservedAtUnix": 1735686000}]},
                "quests": {"observedAt": "2025-01-01T00:00:00Z", "data": {
                    "partial": False, "entries": [{"questId": 41001, "title": "Fixture Quest", "ready": True}]}}}},
            "PUT", local_headers)
    launch(stack, [dotnet, mcp_dll, "--http"],
           env=dict(local_env, FOREVER_POOL_MCP_API=local_url, FOREVER_POOL_MCP_READER_TOKEN="",
                    FOREVER_POOL_MCP_GUILD="Stood In Fire"))
    http_url = "http://127.0.0.1:5090/mcp"
    headers = {"Accept": "application/json, text/event-stream"}
    assert wait(lambda: request(http_url, rpc_message("initialize", init, 1), "POST", headers))["result"]
    headers["MCP-Protocol-Version"] = init["protocolVersion"]
    request(http_url, rpc_message("notifications/initialized", {}, None), "POST", headers, expected=202)
    tools = request(http_url, rpc_message("tools/list", {}, 2), "POST", headers)["result"]["tools"]
    assert {tool["name"] for tool in tools} == tool_names
    args = {"name": "get_inventory", "arguments": {"characterId": "US PvP:Player-fixture-local"}}
    inventory = request(http_url, rpc_message("tools/call", args, 3), "POST", headers)["result"]["structuredContent"]["data"]
    sections = {item["category"]: item for item in inventory["sections"]}
    assert sections["gold"]["data"] == 42 and sections["xp"]["data"]["level"] == 34
    assert sections["quests"]["data"]["entries"][0]["ready"] is True
    assert sections["equipment"]["status"] == "notShared"
    quote = {"name": "get_auction_price", "arguments": {"itemId": 12359, "market": "us-pvp-Alliance"}}
    prices = request(http_url, rpc_message("tools/call", quote, 5), "POST", headers)["result"]["structuredContent"]["data"]
    assert prices[0]["copper"] == 4200 and prices[0]["priceObservedAt"] is not None
    request(http_url, rpc_message("tools/list", {}, 4), "POST", {**headers, "Origin": "https://example.com"}, expected=403)
    print("PASS token-free companion mode over loopback Streamable HTTP and browser Origin guard")
