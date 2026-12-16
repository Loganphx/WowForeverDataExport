"""Exercise anonymous dashboard reads and per-token upload ownership."""
import argparse
import json
from urllib.error import HTTPError
from urllib.parse import quote
from urllib.request import Request, urlopen

parser = argparse.ArgumentParser()
parser.add_argument("--url", required=True)
root = parser.parse_args().url
guild = "/api/guilds/Stood%20In%20Fire"


def call(path, *, token=None, payload=None, method="GET", status=200):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    body = None if payload is None else json.dumps(payload).encode()
    try:
        response = urlopen(Request(root + path, body, headers, method=method), timeout=5)
    except HTTPError as error:
        response = error
    with response:
        data = response.read()
        assert response.status == status, (path, response.status, data if status != 200 else "")
        return json.loads(data) if data and status == 200 else None


assert call("/api/dashboard")["publicGuild"] == "Stood In Fire"
assert isinstance(call(guild + "/presence"), list)
assert isinstance(call(guild + "/market/prices?itemId=3858"), list)
call(guild + "/characters", status=401)
call(guild + "/reporting/status", status=401)
call("/api/guilds/other/presence", status=401)

label = {"characterName": "Roster Fixture", "realm": "US PvP"}
call("/api/guilds/other/upload-tokens", method="POST", payload=label, status=404)
first = call(guild + "/upload-tokens", method="POST", payload=label)
second = call(guild + "/upload-tokens", method="POST", payload=label)
assert first["token"] != second["token"] and first["characterName"] == label["characterName"]
owner = call(guild + "/reporting/status", token=first["token"])["owner"]
assert owner["characterName"] == label["characterName"] and owner["realm"] == label["realm"] and "token" not in owner
report = {"guid": "Player-public-dashboard-fixture", "realm": "US PvP", "name": label["characterName"], "categories": ["bags"]}
call(guild + "/reporting/characters", method="PUT", payload=report, status=401)
created = call(guild + "/reporting/characters", token=first["token"], method="PUT", payload=report)
character = "/characters/" + quote(created["id"], safe="")
call(guild + character + "/sharing", token=second["token"], status=403)
assert call(guild + "/characters", token=second["token"]) == []
assert "bags" in call(guild + character + "/sharing", token=first["token"])["shared"]
for token in (None, second["token"]):
    view = call(guild + "/inventory/" + quote(created["id"], safe=""), token=token)
    assert {section["category"] for section in view["sections"]} == {"xp", "professions", "recipes", "quests"}
call(guild + "/inventory/missing/appearance", status=404)
call("/api/guilds/other/inventory/missing/appearance", status=401)
call(guild + "/materials?itemId=3858", token=second["token"], status=403)
print("PASS public dashboard, ungated token issuance, named tokens and independent upload ownership")
