import argparse
import json
import os
from pathlib import Path, PurePosixPath
import re
from urllib.error import HTTPError, URLError
from urllib.request import HTTPRedirectHandler, Request, build_opener
from uuid import uuid4
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]
TOC = "ForeverPool.toc"
API = "https://wow.curseforge.com/api"


def manifest(tag=None):
    toc = (ROOT / TOC).read_text(encoding="utf-8-sig")
    version = re.search(r"^##\s*Version:\s*(\d+\.\d+\.\d+)[ \t]*$", toc, re.MULTILINE)
    interface = re.search(r"^##\s*Interface:\s*(\d+)[ \t]*$", toc, re.MULTILINE)
    if version is None or interface is None:
        raise ValueError(f"{TOC} must declare one numeric version and interface.")
    version = version.group(1)
    if tag is not None and tag != f"v{version}":
        raise ValueError(f"Release tag must match the TOC version: v{version}.")
    number = int(interface.group(1))
    game_version = f"{number // 10000}.{(number // 100) % 100}.{number % 100}"
    files = [PurePosixPath(TOC)]
    for raw in toc.splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        path = PurePosixPath(line.replace("\\", "/"))
        source = ROOT / path
        if path.is_absolute() or ":" in line or ".." in path.parts or path.suffix.lower() != ".lua":
            raise ValueError(f"Unsupported addon TOC entry: {line}")
        if not source.is_file() or not source.resolve().is_relative_to(ROOT):
            raise ValueError(f"Addon TOC references a missing or external file: {line}")
        if path in files:
            raise ValueError(f"Duplicate addon TOC entry: {line}")
        files.append(path)
    if len(files) == 1:
        raise ValueError("The addon manifest has no Lua files.")
    return version, game_version, files


def package(folder, tag):
    version, _, files = manifest(tag)
    output = folder / f"ForeverPool-v{version}.zip"
    folder.mkdir(parents=True, exist_ok=True)
    with ZipFile(output, "w", compression=ZIP_DEFLATED) as archive:
        for path in files:
            archive.write(ROOT / path, (PurePosixPath("ForeverPool") / path).as_posix())
    if target := os.environ.get("GITHUB_OUTPUT"):
        with Path(target).open("a", encoding="utf-8") as stream:
            stream.write(f"path={output.as_posix()}\n")
    print(output)


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def request(path, token, data=None, content_type=None):
    headers = {"X-Api-Token": token, "Accept": "application/json"}
    if content_type:
        headers["Content-Type"] = content_type
    query = Request(API + path, data=data, headers=headers)
    with build_opener(NoRedirect()).open(query, timeout=45) as response:
        return json.load(response)


def select_game_version(versions, name, override):
    if not isinstance(versions, list):
        raise ValueError("CurseForge returned an unexpected game-version response.")
    candidates = {row["id"] for row in versions if isinstance(row, dict) and row.get("name") == name
                  and type(row.get("id")) is int and row["id"] > 0}
    if override:
        if not override.isascii() or not override.isdecimal() or int(override) not in candidates:
            raise ValueError(f"CURSEFORGE_GAME_VERSION_ID must be a game version ID for WoW {name}.")
        return int(override)
    if len(candidates) != 1:
        raise ValueError(f"Expected one CurseForge game version for WoW {name}. Candidate IDs: {sorted(candidates)}.")
    return candidates.pop()


def upload(archive, tag):
    version, game_version, files = manifest(tag)
    project_id = os.environ.get("CURSEFORGE_PROJECT_ID", "").strip()
    token = os.environ.get("CURSEFORGE_API_TOKEN", "").strip()
    if not project_id.isascii() or not project_id.isdecimal() or int(project_id) <= 0 or not token:
        raise ValueError("Set CURSEFORGE_PROJECT_ID and CURSEFORGE_API_TOKEN in GitHub Actions.")
    expected_entries = {(PurePosixPath("ForeverPool") / path).as_posix() for path in files}
    if archive.name != f"ForeverPool-v{version}.zip":
        raise ValueError("The archive name does not match the TOC version.")
    with ZipFile(archive) as built:
        if set(built.namelist()) != expected_entries or built.testzip() is not None:
            raise ValueError("The archive does not match the addon manifest.")

    game_id = select_game_version(request("/game/versions", token), game_version,
                                  os.environ.get("CURSEFORGE_GAME_VERSION_ID", "").strip())
    metadata = json.dumps({
        "displayName": f"Forever Pool {tag}",
        "releaseType": "release",
        "gameVersions": [game_id],
        "changelogType": "markdown",
        "changelog": f"[Source for {tag}](https://github.com/Loganphx/WowForeverDataExport/tree/{tag})",
    }).encode()
    boundary = uuid4().hex
    opening = f"--{boundary}\r\n".encode()
    body = b"".join((
        opening,
        b'Content-Disposition: form-data; name="metadata"\r\n\r\n',
        metadata, b"\r\n", opening,
        f'Content-Disposition: form-data; name="file"; filename="{archive.name}"\r\n'.encode(),
        b"Content-Type: application/zip\r\n\r\n",
        archive.read_bytes(),
        f"\r\n--{boundary}--\r\n".encode(),
    ))
    result = request(f"/projects/{project_id}/upload-file", token, body, f"multipart/form-data; boundary={boundary}")
    if not isinstance(result, dict) or type(result.get("id")) is not int or result["id"] <= 0:
        raise ValueError("CurseForge did not confirm an uploaded file ID. Check the project before retrying.")
    print(f"CurseForge accepted file {result['id']} for project {project_id}.")


def main():
    parser = argparse.ArgumentParser()
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("package")
    build.add_argument("--tag")
    build.add_argument("--output", type=Path, default=Path("deploy/packages"))
    publish = commands.add_parser("upload")
    publish.add_argument("--tag", required=True)
    publish.add_argument("--archive", type=Path, required=True)
    args = parser.parse_args()
    try:
        if args.command == "package":
            package(args.output, args.tag)
        else:
            upload(args.archive, args.tag)
    except HTTPError as error:
        parser.exit(1, f"CurseForge rejected the request (HTTP {error.code}).\n")
    except (URLError, TimeoutError):
        parser.exit(1, "Could not reach CurseForge. If uploading, check the project before retrying.\n")
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
