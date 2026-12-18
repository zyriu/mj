#!/usr/bin/env python3
"""Patch the DalamudPackager-built latest.zip with Images/Icon.png (macOS/Linux counterpart to bundle_icon.ps1)."""

import os
import sys
import tempfile
import zipfile

STRIP_NAMES = {"images/icon.png", "images\\icon.png"}


def main() -> int:
    if len(sys.argv) != 3:
        print("usage: bundle_icon.py <zip_path> <icon_path>", file=sys.stderr)
        return 2

    zip_path, icon_path = sys.argv[1], sys.argv[2]
    if not os.path.isfile(zip_path):
        print(f"zip not found: {zip_path}", file=sys.stderr)
        return 1
    if not os.path.isfile(icon_path):
        print(f"icon not found: {icon_path}", file=sys.stderr)
        return 1

    dir_name = os.path.dirname(os.path.abspath(zip_path))
    fd, tmp_path = tempfile.mkstemp(dir=dir_name, suffix=".zip")
    os.close(fd)
    try:
        with zipfile.ZipFile(zip_path, "r") as zin, zipfile.ZipFile(
            tmp_path, "w", compression=zipfile.ZIP_DEFLATED
        ) as zout:
            for item in zin.infolist():
                if item.filename.lower() in STRIP_NAMES:
                    continue
                zout.writestr(item, zin.read(item.filename))
            zout.write(icon_path, arcname="Images/Icon.png")
        os.chmod(tmp_path, 0o644)
        os.replace(tmp_path, zip_path)
    finally:
        if os.path.exists(tmp_path):
            os.remove(tmp_path)

    print(f"bundled icon into {zip_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
