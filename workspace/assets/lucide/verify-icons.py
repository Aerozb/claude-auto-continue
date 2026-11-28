"""Development-only validation of the pinned Lucide sources and generated PNGs."""

import hashlib
import json
from pathlib import Path

import PIL
from PIL import Image


ROOT = Path(__file__).resolve().parent


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def main():
    sources = read_json(ROOT / "SOURCES.json")
    rendered = read_json(ROOT / "RENDERED.json")
    require(digest(ROOT / "LICENSE") == sources["LicenseSHA256"].upper(), "LICENSE hash differs")
    require(rendered["SourceCommit"] == sources["Commit"], "Source commit differs")
    entries = {icon["Name"]: icon for icon in rendered["Icons"]}
    names = {icon["Name"] for icon in sources["Icons"]}
    require(len(entries) == len(rendered["Icons"]), "Duplicate rendered entry")
    require(len(names) == len(sources["Icons"]), "Duplicate source entry")
    require(set(entries) == names, "Manifest icon sets differ")
    require({p.stem for p in (ROOT / "svg").glob("*.svg")} == names, "SVG icon set differs")
    require({p.stem for p in (ROOT / "png").glob("*.png")} == names, "PNG icon set differs")

    total_bytes = 0
    for icon in sources["Icons"]:
        name = icon["Name"]
        record = entries[name]
        svg_path = ROOT / "svg" / (name + ".svg")
        png_path = ROOT / "png" / (name + ".png")
        require(digest(svg_path) == icon["SHA256"].upper() == record["SourceSHA256"].upper(), name + ": SVG hash differs")
        require(digest(png_path) == record["PNGSHA256"].upper(), name + ": PNG hash differs")
        require(png_path.stat().st_size == record["Bytes"], name + ": byte count differs")
        with Image.open(png_path) as image:
            image.load()
            require(image.format == "PNG" and image.mode == "RGBA" and image.size == (96, 96), name + ": PNG format differs")
            channels = image.split()
            require(all(channel.getextrema() == (0, 0) for channel in channels[:3]), name + ": RGB contains a non-black pixel")
            alpha = channels[3]
            require(alpha.getextrema() == (0, 255), name + ": alpha needs both transparent and opaque pixels")
            histogram = alpha.histogram()
            require(sum(histogram[1:255]) > 0, name + ": antialiasing coverage is missing")
            bounds = alpha.getbbox()
            require(bounds is not None and 0 < bounds[0] < bounds[2] < 96 and 0 < bounds[1] < bounds[3] < 96, name + ": visible content touches the canvas edge")
            print(f"PASS {name}: 96x96 RGBA, black RGB, alpha 0..255, bounds={bounds}")
        total_bytes += record["Bytes"]
    print(f"PASS {len(names)} icons; {total_bytes} total PNG bytes; all source/license/output SHA256 hashes match; Pillow {PIL.__version__}")


if __name__ == "__main__":
    main()
