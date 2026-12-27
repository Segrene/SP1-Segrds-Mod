"""Restore the two original WPF resources from the public SPLauncher 0.3 ZIP."""
import hashlib
from pathlib import Path
import sys
from zipfile import ZipFile


ARCHIVE = "b784ec9c2ae689bd1a6ebe98e07f47220501f686c29f8f08424843caa74b0a03"
RESOURCES = {
    "Flight.jpg": (324279, 306842, "d19d9dcb8fca600407cd04381a81225b98638fc1852824ab32d12e092e5e64c5"),
    "Launcher.ico": (631126, 5726, "d6c73402d5d7d9d17692c091b5fdd82534d46129e622af7f6f55bee5a8424e30"),
}


def main():
    if len(sys.argv) != 2:
        raise SystemExit("Pass the path to SPLauncher-0.3-win64.zip.")
    archive = Path(sys.argv[1])
    # Use the fixed release layout. Never launch the program or load its assembly.
    with archive.open("rb") as stream:
        if hashlib.sha256(stream.read()).hexdigest() != ARCHIVE:
            raise SystemExit("Expected the original SPLauncher 0.3 Windows x64 ZIP.")
        stream.seek(0)
        with ZipFile(stream) as package:
            data = package.read("SPLauncher.exe")
    assets = Path(__file__).resolve().parent / "Assets"
    assets.mkdir(exist_ok=True)
    for name, (offset, size, expected) in RESOURCES.items():
        payload = data[offset:offset + size]
        if hashlib.sha256(payload).hexdigest() != expected:
            raise SystemExit("Unexpected resource data for " + name)
        path = assets / name
        if path.exists():
            if path.read_bytes() != payload:
                raise SystemExit("Preserving your existing file: " + str(path))
            continue
        with path.open("xb") as output:
            output.write(payload)
        print("Restored " + name)


if __name__ == "__main__":
    main()
