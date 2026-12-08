import argparse
import json
import re
import secrets
from pathlib import Path

parser = argparse.ArgumentParser(description="Manage Forever Pool's private member roster.")
parser.add_argument("action", choices=("add", "rotate", "remove"))
parser.add_argument("member", help="Stable member ID, such as logan-phx")
parser.add_argument("--file", type=Path, default=Path("private-roster.json"))
parser.add_argument("--guild", default="Stood In Fire")
args = parser.parse_args()

if not re.fullmatch(r"[A-Za-z0-9_-]{1,64}", args.member):
    parser.error("Member ID must use 1 to 64 letters, digits, hyphens, or underscores.")

roster = json.loads(args.file.read_text(encoding="utf-8")) if args.file.exists() else {"members": [], "characters": []}
entry = next((member for member in roster["members"]
              if (member["guild"], member["id"]) == (args.guild, args.member)), None)

if args.action == "add":
    if entry:
        parser.error("That member already exists. Use rotate for a replacement token.")
    entry = {"guild": args.guild, "id": args.member, "token": secrets.token_urlsafe(32)}
    roster["members"].append(entry)
elif args.action == "rotate":
    if entry is None:
        parser.error("No matching member.")
    entry["token"] = secrets.token_urlsafe(32)
else:
    if entry is None:
        parser.error("No matching member.")
    roster["members"].remove(entry)
    roster["characters"] = [c for c in roster["characters"]
                             if (c["guild"], c["owner"]) != (args.guild, args.member)]

temp = args.file.with_suffix(".tmp")
temp.write_text(json.dumps(roster, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
temp.replace(args.file)
if args.action == "remove":
    print("Member removed. Apply the updated roster on the host to disable access and hide their reports.")
else:
    print(f"Private invite for {args.member}: {entry['token']}")
    print("Apply the updated roster on the host before sending the token privately.")
