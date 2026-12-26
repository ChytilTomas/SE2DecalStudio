"""Makes Assets/icons.txt.gz from the npm package @mdi/svg (Material Design Icons, Apache 2.0).

    python -I tools/make-icons.py svg-7.4.47.tgz

One icon a line: name <tab> other names, comma separated <tab> categories <tab> SVG path in a 24 x 24 box.
Leaves out deprecated icons and brand logos (other companies' trademarks).
"""
import gzip, json, pathlib, re, sys, tarfile

assets = pathlib.Path(__file__).resolve().parent.parent / "Assets"
with tarfile.open(sys.argv[1]) as package:
    read = lambda name: package.extractfile("package/" + name).read().decode("utf-8")
    lines = []
    for icon in json.loads(read("meta.json")):
        if icon["deprecated"] or "Brand / Logo" in icon["tags"]:
            continue
        svg = read(f"svg/{icon['name']}.svg")
        paths = re.findall(r'<path d="([^"]+)"', svg)
        assert len(paths) == 1 and 'viewBox="0 0 24 24"' in svg, icon["name"]
        fields = [icon["name"], ",".join(icon["aliases"]), ",".join(icon["tags"]), paths[0]]
        assert not any("\t" in f or "\n" in f for f in fields), icon["name"]
        lines.append("\t".join(fields))
    (assets / "icons-LICENSE.txt").write_text(read("LICENSE"), encoding="utf-8", newline="\n")
data = gzip.compress("\n".join(lines).encode("utf-8"), 9, mtime=0)
(assets / "icons.txt.gz").write_bytes(data)
print(len(lines), "icons,", len(data), "bytes")
