from pathlib import Path
import os
import shutil


def dotnet_executable():
    # Prefer the machine-wide host on Windows when present. The user-local
    # host can have a different set of installed runtimes.
    if program_files := os.environ.get("ProgramFiles"):
        installed = Path(program_files) / "dotnet" / "dotnet.exe"
        if installed.is_file():
            return str(installed)
    resolved = shutil.which("dotnet")
    if not resolved:
        raise RuntimeError("Install the .NET 8 SDK before running acceptance tests.")
    return resolved
