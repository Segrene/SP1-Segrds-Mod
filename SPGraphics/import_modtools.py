"""Import the official SP1 ModTools into a clean checkout without opening Unity."""
import hashlib
import io
from pathlib import Path
import sys
import tarfile


PACKAGE_SHA256 = "9be35d48ec1572cbf2ac354fbf55a08e83c5039468336caa213d283d1572e801"


def main():
    if len(sys.argv) != 2:
        raise SystemExit("Pass the path to SimplePlanes_ModTools.unitypackage.")
    package = Path(sys.argv[1]).read_bytes()
    if hashlib.sha256(package).hexdigest() != PACKAGE_SHA256:
        raise SystemExit("Different ModTools package. Check the version or import it manually in Unity.")
    project = Path(__file__).resolve().parent / "SPGraphicsMod"
    root = project / "Assets" / "Jundroo"
    if root.exists() or root.with_suffix(".meta").exists():
        raise SystemExit("ModTools already present. This importer requires a clean checkout.")
    files = {}
    with tarfile.open(fileobj=io.BytesIO(package), mode="r:gz") as archive:
        for entry in archive.getnames():
            if not entry.endswith("/pathname"):
                continue
            path = archive.extractfile(entry).read().decode("utf-8").strip()
            target = (project / path).resolve()
            if root != target and root not in target.parents:
                raise SystemExit("Unexpected ModTools asset path.")
            for part, suffix in (("asset", ""), ("asset.meta", ".meta")):
                member = entry[:-len("pathname")] + part
                if member in archive.getnames():
                    files[Path(str(target) + suffix)] = archive.extractfile(member).read()
    if len(files) != 29:
        raise SystemExit("Incomplete ModTools package.")
    for path, data in files.items():
        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open("xb") as output:
            output.write(data)
    print("Imported the local SimplePlanes ModTools into Assets/Jundroo.")


if __name__ == "__main__":
    main()
