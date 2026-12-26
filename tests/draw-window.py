"""Draws what `dotnet run -c Release -- window draw=<folder>` wrote, roughly as the game would: python draw-window.py <folder>"""
import json, pathlib, sys
from PIL import Image, ImageDraw, ImageFont

for file in pathlib.Path(sys.argv[1]).glob("*/window.json"):
    d = json.loads(file.read_text(encoding="utf-8"))
    out = Image.new("RGBA", (int(d["w"]), int(d["h"])), "#182028")
    for e in d["items"]:
        layer = Image.new("RGBA", out.size, (0, 0, 0, 0))
        draw, i = ImageDraw.Draw(layer), e["item"]
        box = [round(v) for v in (e["x"], e["y"], e["x"] + e["w"], e["y"] + e["h"])]
        if box[2] <= box[0] or box[3] <= box[1]:
            continue
        if i.get("image"):
            p = Image.open(i["image"]).convert("RGBA").resize((box[2] - box[0], box[3] - box[1]))
            if i.get("tint"):
                a = p.getchannel("A")
                p = Image.new("RGBA", p.size, i["tint"][:7])
                p.putalpha(a)
            p.putalpha(p.getchannel("A").point(lambda a: int(a * e["opacity"])))
            layer.paste(p, box[:2])
        elif "text" in i:
            font = ImageFont.truetype("segoeui.ttf", round(i["size"]))
            x = box[0] + (max(0, (box[2] - box[0] - draw.textlength(i["text"] or "", font)) / 2) if i.get("center") else 0)
            draw.text((x, box[1]), i["text"] or "", font=font, fill=i["color"] or "#E6EEF4")
        else:
            draw.rectangle([box[0], box[1], box[2] - 1, box[3] - 1], fill=i.get("back"), outline=i.get("line") if i.get("thick") else None, width=round(i.get("thick") or 1))
        clip = [max(0, round(v)) for v in (e["cx"], e["cy"], e["cr"], e["cb"])]
        part = layer.crop(clip)
        out.alpha_composite(part, clip[:2])
    out.convert("RGB").save(file.parent.with_suffix(".png"))
    print(file.parent.with_suffix(".png"))
