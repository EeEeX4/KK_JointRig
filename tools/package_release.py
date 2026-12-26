"""Package the built KK_JointRig or KKS_JointRig DLL and four localized quick guides."""
import argparse
from pathlib import Path
from tempfile import NamedTemporaryFile
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--diagnostics", type=Path, help="Optional detailed Dump guide")
    parser.add_argument("--kks", action="store_true", help="Package Koikatsu Sunshine with KKS-specific installation notes")
    args = parser.parse_args()
    if args.output.suffix.lower() != ".zip":
        parser.error("Output must be a .zip file")

    name = "KKS_JointRig" if args.kks else "KK_JointRig"
    guide_dir = ROOT / ("docs/KKS/1.0" if args.kks else "docs/1.0")
    chinese_dir = guide_dir if args.kks else ROOT
    files = {
        "LICENSE": (ROOT / "LICENSE").read_bytes(),
        f"BepInEx/plugins/{name}/{name}.dll": (ROOT / "bin" / f"{name}.dll").read_bytes()
    }
    for guide in [chinese_dir / "使用说明.txt", guide_dir / "Guide.en.txt",
                  guide_dir / "ガイド.ja.txt", guide_dir / "사용설명서.ko.txt"]:
        contents = guide.read_text(encoding="utf-8-sig")
        if not contents.strip():
            parser.error("Empty guide: " + guide.name)
        files[guide.name] = contents.replace("\n", "\r\n").encode("utf-8-sig")
    if args.diagnostics:
        files["Dump说明.md"] = args.diagnostics.read_bytes()

    args.output.parent.mkdir(parents=True, exist_ok=True)
    # On Windows a private temporary directory can leave a moved ZIP with
    # owner-only permissions. Create the file in the destination itself.
    with NamedTemporaryFile(dir=args.output.parent, prefix=".kneerig-", delete=False) as tmp:
        archive = Path(tmp.name)
    try:
        with ZipFile(archive, "w", ZIP_DEFLATED) as z:
            for name, data in files.items():
                z.writestr(name, data)
        with ZipFile(archive) as z:
            for name, data in files.items():
                if z.read(name) != data:
                    raise ValueError(name)
        archive.replace(args.output)
    finally:
        archive.unlink(missing_ok=True)


if __name__ == "__main__":
    main()
