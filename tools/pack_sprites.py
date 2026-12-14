"""
Quiet DeskPet Studio Sprite Packager (tools/pack_sprites.py)

Converts raw generated character images (green-screen #00FF00, solid color, or RGBA)
into clean, pixel-locked RGBA sprites ready for quiet-deskpet/characters/<id>/.

Features:
  - Auto chroma-key (green screen) or solid-bg exterior flood + enclosed-hole cutout + 2px anti-aliased despill
  - Union-bbox tight vertical packing (--tight, default ON): eliminates wasted top/bottom canvas padding
    so every character fills ~98% of the rendered height consistently at 192px (matching 100%-fill packs!)
  - Auto-updates CanvasWidth / CanvasHeight / SeatAnchorX / SeatAnchorY in character.json when --update-config is set
  - Generates dual dark/light 192px QA sheet (qa_192px.png)

Usage:
  python pack_sprites.py --id columbina --input "E:/google/deskpet-art-studio/input_raw/columbina" --bg flood --clean --update-config
"""
import argparse
import json
import os
import sys
from collections import deque
import numpy as np
from PIL import Image, ImageDraw

KNOWN_FRAMES = [
    "idle", "blink", "smile", "smile_warm", "curious", "listening",
    "wave", "drag", "landing", "hair_tuck",
    "poke", "pray", "bread", "feast", "sing", "tea", "moonlight", "eclipse",
    "companion", "sip", "reading", "reading_unveiled", "sleepy", "doze", "waking",
    "peek_left", "peek_right"
]


def detect_bg_mode(arr_rgb):
    h, w, _ = arr_rgb.shape
    corners = np.array([
        arr_rgb[2, 2], arr_rgb[2, w - 3],
        arr_rgb[h - 3, 2], arr_rgb[h - 3, w - 3]
    ], dtype=np.float32)
    med = np.median(corners, axis=0)
    g_excess = med[1] - max(med[0], med[2])
    if g_excess > 80 and med[1] > 150:
        return "green", med
    return "flood", med


def key_green_screen(arr_rgb):
    r = arr_rgb[:, :, 0]
    g = arr_rgb[:, :, 1]
    b = arr_rgb[:, :, 2]
    max_rb = np.maximum(r, b)
    g_excess = g - max_rb

    lo, hi = 18.0, 72.0
    alpha = np.clip((hi - g_excess) / (hi - lo), 0.0, 1.0)

    g_clean = np.where(g_excess > 0.0, max_rb, g)
    semi = (alpha > 0.0) & (alpha < 0.98)
    g_clean = np.where(semi, np.minimum(g_clean, (r + b) * 0.52 + 6.0), g_clean)

    mask0 = alpha <= 0.015
    return (
        np.where(mask0, 0.0, r),
        np.where(mask0, 0.0, g_clean),
        np.where(mask0, 0.0, b),
        np.where(mask0, 0.0, alpha)
    )


def _dilate_bool(mask, radius=1):
    out = mask.copy()
    for _ in range(radius):
        p = np.pad(out, 1, mode="constant", constant_values=False)
        out = (
            p[1:-1, 1:-1] | p[:-2, 1:-1] | p[2:, 1:-1] |
            p[1:-1, :-2] | p[1:-1, 2:] |
            p[:-2, :-2] | p[:-2, 2:] | p[2:, :-2] | p[2:, 2:]
        )
    return out


def key_exterior_flood(arr_rgb, bg_rgb, tol=38.0, hole_core_tol=16.0, hole_min_px=12):
    """
    Solid-background keying with:
      1) Exterior BFS flood-fill from image borders,
      2) Enclosed background pocket removal (hair/arm gaps matching exact bg color),
      3) Soft anti-aliased 2px boundary feathering + background-color unmixing (zero halo).
    """
    h, w, _ = arr_rgb.shape
    dist = np.linalg.norm(arr_rgb - bg_rgb.reshape(1, 1, 3), axis=-1)
    bg_candidate = dist <= tol

    visited = np.zeros((h, w), dtype=bool)
    q = deque()
    for x in range(w):
        if bg_candidate[0, x]:
            visited[0, x] = True
            q.append((0, x))
        if bg_candidate[h - 1, x]:
            visited[h - 1, x] = True
            q.append((h - 1, x))
    for y in range(h):
        if bg_candidate[y, 0] and not visited[y, 0]:
            visited[y, 0] = True
            q.append((y, 0))
        if bg_candidate[y, w - 1] and not visited[y, w - 1]:
            visited[y, w - 1] = True
            q.append((y, w - 1))

    while q:
        cy, cx = q.popleft()
        for ny, nx in ((cy - 1, cx), (cy + 1, cx), (cy, cx - 1), (cy, cx + 1)):
            if 0 <= ny < h and 0 <= nx < w and not visited[ny, nx] and bg_candidate[ny, nx]:
                visited[ny, nx] = True
                q.append((ny, nx))

    core_holes = (dist <= hole_core_tol) & (~visited)
    if np.any(core_holes):
        seen_core = np.zeros((h, w), dtype=bool)
        ys, xs = np.where(core_holes)
        for sy, sx in zip(ys.tolist(), xs.tolist()):
            if seen_core[sy, sx]:
                continue
            comp = []
            cq = deque([(sy, sx)])
            seen_core[sy, sx] = True
            while cq:
                cy, cx = cq.popleft()
                comp.append((cy, cx))
                for ny, nx in ((cy - 1, cx), (cy + 1, cx), (cy, cx - 1), (cy, cx + 1)):
                    if 0 <= ny < h and 0 <= nx < w and not seen_core[ny, nx] and core_holes[ny, nx]:
                        seen_core[ny, nx] = True
                        cq.append((ny, nx))
            if len(comp) >= hole_min_px:
                hq = deque()
                for cy, cx in comp:
                    if not visited[cy, cx]:
                        visited[cy, cx] = True
                        hq.append((cy, cx))
                while hq:
                    cy, cx = hq.popleft()
                    for ny, nx in ((cy - 1, cx), (cy + 1, cx), (cy, cx - 1), (cy, cx + 1)):
                        if 0 <= ny < h and 0 <= nx < w and not visited[ny, nx] and bg_candidate[ny, nx]:
                            visited[ny, nx] = True
                            hq.append((ny, nx))

    alpha = np.where(visited, 0.0, 1.0).astype(np.float32)
    r = arr_rgb[:, :, 0].copy()
    g = arr_rgb[:, :, 1].copy()
    b = arr_rgb[:, :, 2].copy()

    ring = _dilate_bool(visited, radius=2) & (~visited)
    edge_alpha = np.clip((dist - 16.0) / (68.0 - 16.0), 0.0, 1.0)
    alpha = np.where(ring, np.minimum(alpha, edge_alpha), alpha)

    semi = ring & (alpha > 0.02) & (alpha < 0.99)
    safe_a = np.where(semi, alpha, 1.0)
    r = np.where(semi, np.clip((r - (1.0 - safe_a) * bg_rgb[0]) / safe_a, 0.0, 255.0), r)
    g = np.where(semi, np.clip((g - (1.0 - safe_a) * bg_rgb[1]) / safe_a, 0.0, 255.0), g)
    b = np.where(semi, np.clip((b - (1.0 - safe_a) * bg_rgb[2]) / safe_a, 0.0, 255.0), b)

    mask0 = alpha <= 0.02
    r = np.where(mask0, 0.0, r)
    g = np.where(mask0, 0.0, g)
    b = np.where(mask0, 0.0, b)
    alpha = np.where(mask0, 0.0, alpha)
    return r, g, b, alpha


def key_to_premultiplied(src_path, bg_mode="auto"):
    """Load and key an image into premultiplied RGBA PIL Image + raw alpha bbox."""
    im_raw = Image.open(src_path)
    if im_raw.mode == "RGBA" and im_raw.getchannel("A").getextrema()[0] < 10:
        arr = np.asarray(im_raw, dtype=np.float32)
        r_out, g_out, b_out, a_out = arr[:, :, 0], arr[:, :, 1], arr[:, :, 2], arr[:, :, 3] / 255.0
    else:
        arr_rgb = np.asarray(im_raw.convert("RGB"), dtype=np.float32)
        if bg_mode == "green":
            r_out, g_out, b_out, a_out = key_green_screen(arr_rgb)
        elif bg_mode == "flood":
            _, bg_rgb = detect_bg_mode(arr_rgb)
            r_out, g_out, b_out, a_out = key_exterior_flood(arr_rgb, bg_rgb)
        else:
            mode, bg_rgb = detect_bg_mode(arr_rgb)
            r_out, g_out, b_out, a_out = key_green_screen(arr_rgb) if mode == "green" else key_exterior_flood(arr_rgb, bg_rgb)

    rgba_pm = np.stack([r_out * a_out, g_out * a_out, b_out * a_out, a_out * 255.0], axis=-1)
    im_pm = Image.fromarray(np.clip(rgba_pm, 0, 255).astype(np.uint8), mode="RGBA")
    return im_pm


def unpremultiply_canvas(canvas_pm):
    rs_arr = np.asarray(canvas_pm, dtype=np.float32)
    a_rs = rs_arr[:, :, 3] / 255.0
    safe_a = np.where(a_rs > 0.015, a_rs, 1.0)
    out = np.zeros_like(rs_arr)
    out[:, :, 0] = np.where(a_rs > 0.015, np.clip(rs_arr[:, :, 0] / safe_a, 0, 255), 0)
    out[:, :, 1] = np.where(a_rs > 0.015, np.clip(rs_arr[:, :, 1] / safe_a, 0, 255), 0)
    out[:, :, 2] = np.where(a_rs > 0.015, np.clip(rs_arr[:, :, 2] / safe_a, 0, 255), 0)
    out[:, :, 3] = np.where(a_rs > 0.015, rs_arr[:, :, 3], 0)
    return Image.fromarray(out.astype(np.uint8), mode="RGBA")


def place_into_canvas(im_pm, crop_box, target_w, target_h, pad_px=8, align_edge=None):
    """Crop premultiplied RGBA to crop_box (if set), scale cleanly into target_w x target_h, and unpremultiply."""
    src = im_pm.crop(crop_box) if crop_box is not None else im_pm
    src_w, src_h = src.size
    avail_w = max(1, target_w - pad_px * 2)
    avail_h = max(1, target_h - pad_px * 2)
    scale = min(avail_w / float(src_w), avail_h / float(src_h))
    new_w = int(round(src_w * scale))
    new_h = int(round(src_h * scale))
    im_scaled = src.resize((new_w, new_h), Image.Resampling.LANCZOS)

    canvas = Image.new("RGBA", (target_w, target_h), (0, 0, 0, 0))
    ox = (target_w - new_w) // 2
    oy = (target_h - new_h) // 2
    canvas.paste(im_scaled, (ox, oy))
    res = unpremultiply_canvas(canvas)

    if align_edge in ("left", "right"):
        a_mat = np.asarray(res.getchannel("A"))
        col_fill = (a_mat > 128).mean(axis=0)
        hits = np.where(col_fill > 0.25)[0]
        if align_edge == "left" and len(hits) > 0:
            clip_x = int(hits[0])
            cropped = res.crop((clip_x, 0, target_w, target_h))
            shifted = Image.new("RGBA", (target_w, target_h), (0, 0, 0, 0))
            shifted.paste(cropped, (0, 0))
            res = shifted
        elif align_edge == "right" and len(hits) > 0:
            clip_x = int(hits[-1]) + 1
            cropped = res.crop((0, 0, clip_x, target_h))
            shifted = Image.new("RGBA", (target_w, target_h), (0, 0, 0, 0))
            shifted.paste(cropped, (target_w - clip_x, 0))
            res = shifted

        bbox = res.getchannel("A").getbbox()
        if bbox and bbox[3] < target_h:
            dy = target_h - bbox[3]
            shifted = Image.new("RGBA", (target_w, target_h), (0, 0, 0, 0))
            shifted.paste(res, (0, dy))
            res = shifted

    return res


def main():
    ap = argparse.ArgumentParser(description="Quiet DeskPet Sprite Packager")
    ap.add_argument("--id", required=True, help="Character folder ID (e.g. columbina, navia, sandrone)")
    ap.add_argument("--name", default="", help="Display name (e.g. 哥伦比娅)")
    ap.add_argument("--input", required=True, help="Folder containing raw sprites (idle.png, smile.png, ...)")
    ap.add_argument("--out-root", default=r"E:\google\quiet-deskpet\characters", help="Target characters/ root")
    ap.add_argument("--bg", choices=["auto", "green", "flood"], default="auto", help="Background keying mode")
    ap.add_argument("--target-h", type=int, default=640, help="Target output canvas height (default 640, 2.2x-3.3x supersampled)")
    ap.add_argument("--seat-ratio", type=float, default=0.74, help="Seat anchor Y ratio within tight silhouette (0.0-1.0)")
    ap.add_argument("--no-tight", action="store_true", help="Disable union-bbox tight vertical fill (legacy 1086x1448)")
    ap.add_argument("--clean", action="store_true", help="Remove stale PNGs in sprites/ not present in --input")
    ap.add_argument("--update-config", action="store_true", help="Update CanvasWidth/Height/SeatAnchor in existing character.json")
    args = ap.parse_args()

    pack_dir = os.path.join(args.out_root, args.id)
    sprite_out = os.path.join(pack_dir, "sprites")
    os.makedirs(sprite_out, exist_ok=True)

    found = []
    for fname in os.listdir(args.input):
        stem, ext = os.path.splitext(fname)
        if ext.lower() not in (".png", ".jpg", ".jpeg", ".webp"):
            continue
        key = stem.lower()
        if key in KNOWN_FRAMES:
            found.append((key, os.path.join(args.input, fname)))

    if not found:
        print(f"ERROR: No matching sprite files found in {args.input}")
        sys.exit(1)

    if args.clean:
        keep_names = {f"{k}.png" for k, _ in found}
        for existing in os.listdir(sprite_out):
            if existing.lower().endswith(".png") and existing not in keep_names:
                os.remove(os.path.join(sprite_out, existing))
                print(f"CLEANED STALE | {existing}")

    found.sort(key=lambda pair: KNOWN_FRAMES.index(pair[0]))

    # Pass 1: key all frames and compute shared union bbox across all sitting frames
    keyed = {}
    union_bbox = None
    for key, src in found:
        im_pm = key_to_premultiplied(src, bg_mode=args.bg)
        keyed[key] = im_pm
        if not key.startswith("peek_"):
            bb = im_pm.getchannel("A").getbbox()
            if bb:
                if union_bbox is None:
                    union_bbox = list(bb)
                else:
                    union_bbox[0] = min(union_bbox[0], bb[0])
                    union_bbox[1] = min(union_bbox[1], bb[1])
                    union_bbox[2] = max(union_bbox[2], bb[2])
                    union_bbox[3] = max(union_bbox[3], bb[3])

    if args.no_tight or union_bbox is None:
        target_w, target_h = 1086, 1448
        sit_crop = None
        pad_px = 0
        seat_x = target_w // 2
        seat_y = int(round(target_h * args.seat_ratio))
    else:
        ux0, uy0, ux1, uy1 = union_bbox
        uw = ux1 - ux0
        uh = uy1 - uy0
        pad_px = 8
        target_h = args.target_h
        # Compute clean even canvas width matching union silhouette aspect ratio (fills ~98.8% vertically!)
        avail_h = target_h - pad_px * 2
        target_w = int(round((uw / float(uh)) * avail_h)) + pad_px * 2
        if target_w % 2 != 0:
            target_w += 1
        sit_crop = (ux0, uy0, ux1, uy1)
        seat_x = target_w // 2
        seat_y = int(round(pad_px + avail_h * args.seat_ratio))
        print(f"TIGHT_UNION | raw_bbox={tuple(union_bbox)} ({uw}x{uh}) -> canvas={target_w}x{target_h}, seat=({seat_x},{seat_y})")

    rendered = []
    for key, _ in found:
        im_pm = keyed[key]
        if key.startswith("peek_"):
            align = "left" if key == "peek_left" else "right"
            im = place_into_canvas(im_pm, None, target_w, target_h, pad_px=0, align_edge=align)
        else:
            im = place_into_canvas(im_pm, sit_crop, target_w, target_h, pad_px=pad_px, align_edge=None)
        dst = os.path.join(sprite_out, f"{key}.png")
        im.save(dst, "PNG", optimize=True)
        bbox = im.getchannel("A").getbbox()
        fill_pct = ((bbox[3] - bbox[1]) / float(target_h) * 100.0) if bbox else 0.0
        print(f"OK | {key}.png -> {target_w}x{target_h} | bbox={bbox} | fill_h={fill_pct:.1f}%")
        rendered.append((key, im))

    cfg_path = os.path.join(pack_dir, "character.json")
    if not os.path.exists(cfg_path):
        cfg = {
            "Id": args.id,
            "Name": args.name or args.id,
            "Subtitle": "",
            "Author": "avgdaren",
            "SourceNote": "Quiet DeskPet character pack",
            "CanvasWidth": target_w,
            "CanvasHeight": target_h,
            "DefaultHeight": 192,
            "PeekHeight": 112,
            "SeatAnchorX": seat_x,
            "SeatAnchorY": seat_y,
            "CompanionLabel": "小憩",
            "ReadingLabel": "读书",
            "BubbleBgHex": "#F8F6F2",
            "BubbleBorderHex": "#D4C8BC",
            "BubbleTextHex": "#3A322E",
            "WakeLine": "嗯，我在。",
            "QuietLines": ["嗯，我在。", "慢慢来，不着急。"]
        }
        with open(cfg_path, "w", encoding="utf-8") as f:
            json.dump(cfg, f, ensure_ascii=False, indent=2)
        print(f"CREATED | {cfg_path}")
    elif args.update_config:
        with open(cfg_path, "r", encoding="utf-8") as f:
            cfg = json.load(f)
        cfg["CanvasWidth"] = target_w
        cfg["CanvasHeight"] = target_h
        cfg["SeatAnchorX"] = seat_x
        cfg["SeatAnchorY"] = seat_y
        with open(cfg_path, "w", encoding="utf-8") as f:
            json.dump(cfg, f, ensure_ascii=False, indent=2)
        print(f"UPDATED CONFIG | {cfg_path} ({target_w}x{target_h}, seat={seat_x},{seat_y})")
    else:
        print(f"KEPT EXISTING | {cfg_path}")

    # Generate dual dark/light 192px QA sheet using exact aspect ratio
    thumb_h = 192
    thumb_w = int(round(thumb_h * target_w / float(target_h)))
    cols = min(5, max(1, len(rendered)))
    rows = (len(rendered) + cols - 1) // cols
    cell_w = max(168, thumb_w + 20)
    cell_h = 228
    sheet = Image.new("RGB", (cols * cell_w, rows * cell_h * 2), (40, 48, 62))
    draw = ImageDraw.Draw(sheet)
    for bg_idx, bg_col in enumerate([(40, 48, 62), (242, 240, 236)]):
        y_off = bg_idx * rows * cell_h
        draw.rectangle([0, y_off, cols * cell_w, y_off + rows * cell_h], fill=bg_col)
        txt_col = (232, 238, 248) if bg_idx == 0 else (38, 42, 54)
        for i, (key, im) in enumerate(rendered):
            r, c = i // cols, i % cols
            cx = c * cell_w + (cell_w - thumb_w) // 2
            cy = y_off + r * cell_h + 6
            thumb = im.resize((thumb_w, thumb_h), Image.Resampling.LANCZOS)
            sheet.paste(thumb, (cx, cy), thumb)
            if not key.startswith("peek_"):
                sy = cy + int(round(thumb_h * seat_y / float(target_h)))
                draw.line([(cx, sy), (cx + thumb_w, sy)], fill=(130, 175, 240), width=1)
            draw.text((c * cell_w + 10, y_off + r * cell_h + 204), key, fill=txt_col)

    qa_path = os.path.join(pack_dir, "qa_192px.png")
    sheet.save(qa_path, "PNG")
    print(f"QA_SHEET | {qa_path}")


if __name__ == "__main__":
    main()
