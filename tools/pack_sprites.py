"""
Quiet DeskPet Studio Sprite Packager (tools/pack_sprites.py)

Converts raw generated character images (green-screen #00FF00, solid color, or RGBA)
into clean, aligned 1086x1448 RGBA sprites ready for quiet-deskpet/characters/<id>/.

Usage:
  python pack_sprites.py --id navia --name "娜维娅" --input "E:/google/deskpet-art-studio/input_raw/navia"
  python pack_sprites.py --id columbina --input "E:/google/deskpet-art-studio/input_raw/columbina" --bg green
"""
import argparse
import json
import os
import sys
from collections import deque
import numpy as np
from PIL import Image, ImageDraw

TARGET_W, TARGET_H = 1086, 1448
KNOWN_FRAMES = [
    "idle", "blink", "smile", "smile_warm", "curious", "listening",
    "wave", "drag", "landing", "hair_tuck",
    "companion", "tea", "sip", "reading", "sleepy", "doze", "waking",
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

    # Despill green fringe on edge & semi-transparent pixels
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

    # Remove genuine enclosed background pockets (e.g. gaps between hair locks/limbs)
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

    # Soft anti-aliasing + background-color unmixing on 2px perimeter bordering bg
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


def process_sprite(src_path, bg_mode="auto", align_edge=None):
    im_raw = Image.open(src_path)
    if im_raw.mode == "RGBA":
        a_ext = im_raw.getchannel("A").getextrema()
        if a_ext[0] < 10:
            # Already has real alpha transparency! Just resize cleanly with premultiplied Lanczos
            arr = np.asarray(im_raw, dtype=np.float32)
            r_out, g_out, b_out, a_out = arr[:, :, 0], arr[:, :, 1], arr[:, :, 2], arr[:, :, 3] / 255.0
        else:
            arr_rgb = np.asarray(im_raw.convert("RGB"), dtype=np.float32)
            mode, bg_rgb = (bg_mode, np.array([0, 255, 0], dtype=np.float32)) if bg_mode != "auto" else detect_bg_mode(arr_rgb)
            r_out, g_out, b_out, a_out = key_green_screen(arr_rgb) if mode == "green" else key_exterior_flood(arr_rgb, bg_rgb)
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

    # Fit cleanly into exact 1086x1448 preserving aspect ratio (no stretching)
    src_w, src_h = im_pm.size
    scale = min(TARGET_W / float(src_w), TARGET_H / float(src_h))
    new_w = int(round(src_w * scale))
    new_h = int(round(src_h * scale))
    im_scaled = im_pm.resize((new_w, new_h), Image.Resampling.LANCZOS)

    canvas = Image.new("RGBA", (TARGET_W, TARGET_H), (0, 0, 0, 0))
    ox = (TARGET_W - new_w) // 2
    oy = (TARGET_H - new_h) // 2
    canvas.paste(im_scaled, (ox, oy))

    rs_arr = np.asarray(canvas, dtype=np.float32)
    a_rs = rs_arr[:, :, 3] / 255.0
    safe_a = np.where(a_rs > 0.015, a_rs, 1.0)
    out = np.zeros_like(rs_arr)
    out[:, :, 0] = np.where(a_rs > 0.015, np.clip(rs_arr[:, :, 0] / safe_a, 0, 255), 0)
    out[:, :, 1] = np.where(a_rs > 0.015, np.clip(rs_arr[:, :, 1] / safe_a, 0, 255), 0)
    out[:, :, 2] = np.where(a_rs > 0.015, np.clip(rs_arr[:, :, 2] / safe_a, 0, 255), 0)
    out[:, :, 3] = np.where(a_rs > 0.015, rs_arr[:, :, 3], 0)
    res = Image.fromarray(out.astype(np.uint8), mode="RGBA")

    if align_edge in ("left", "right"):
        a_mat = np.asarray(res.getchannel("A"))
        col_fill = (a_mat > 128).mean(axis=0)
        hits = np.where(col_fill > 0.35)[0]
        if align_edge == "left" and len(hits) > 0:
            clip_x = int(hits[0])
            cropped = res.crop((clip_x, 0, TARGET_W, TARGET_H))
            shifted = Image.new("RGBA", (TARGET_W, TARGET_H), (0, 0, 0, 0))
            shifted.paste(cropped, (0, 0))
            res = shifted
        elif align_edge == "right" and len(hits) > 0:
            clip_x = int(hits[-1]) + 1
            cropped = res.crop((0, 0, clip_x, TARGET_H))
            shifted = Image.new("RGBA", (TARGET_W, TARGET_H), (0, 0, 0, 0))
            shifted.paste(cropped, (TARGET_W - clip_x, 0))
            res = shifted

        bbox = res.getchannel("A").getbbox()
        if bbox and bbox[3] < TARGET_H:
            dy = TARGET_H - bbox[3]
            shifted = Image.new("RGBA", (TARGET_W, TARGET_H), (0, 0, 0, 0))
            shifted.paste(res, (0, dy))
            res = shifted

    return res


def main():
    ap = argparse.ArgumentParser(description="Quiet DeskPet Sprite Packager")
    ap.add_argument("--id", required=True, help="Character folder ID (e.g. columbina, navia, sandrone)")
    ap.add_argument("--name", default="", help="Display name (e.g. 哥伦比娅)")
    ap.add_argument("--input", required=True, help="Folder containing raw sprites (idle.png/jpg, blink.png/jpg, ...)")
    ap.add_argument("--out-root", default=r"E:\google\quiet-deskpet\characters", help="Target characters/ root")
    ap.add_argument("--bg", choices=["auto", "green", "flood"], default="auto", help="Background keying mode")
    ap.add_argument("--seat-y", type=int, default=1080, help="Seat anchor Y on 1086x1448 canvas")
    ap.add_argument("--clean", action="store_true", help="Remove stale PNGs in sprites/ not present in --input")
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
        print(f"Expected filenames like: {', '.join(KNOWN_FRAMES[:8])} (.png/.jpg/.webp)")
        sys.exit(1)

    if args.clean:
        keep_names = {f"{k}.png" for k, _ in found}
        for existing in os.listdir(sprite_out):
            if existing.lower().endswith(".png") and existing not in keep_names:
                os.remove(os.path.join(sprite_out, existing))
                print(f"CLEANED STALE | {existing}")

    found.sort(key=lambda pair: KNOWN_FRAMES.index(pair[0]))
    rendered = []
    for key, src in found:
        align = "left" if key == "peek_left" else ("right" if key == "peek_right" else None)
        im = process_sprite(src, bg_mode=args.bg, align_edge=align)
        dst = os.path.join(sprite_out, f"{key}.png")
        im.save(dst, "PNG", optimize=True)
        bbox = im.getchannel("A").getbbox()
        print(f"OK | {key}.png -> {dst} | bbox={bbox}")
        rendered.append((key, im))

    # Scaffold character.json only if not already present
    cfg_path = os.path.join(pack_dir, "character.json")
    if not os.path.exists(cfg_path):
        cfg = {
            "Id": args.id,
            "Name": args.name or args.id,
            "Subtitle": "",
            "Author": "avgdaren",
            "SourceNote": "Quiet DeskPet character pack",
            "CanvasWidth": TARGET_W,
            "CanvasHeight": TARGET_H,
            "DefaultHeight": 192,
            "PeekHeight": 112,
            "SeatAnchorX": 543,
            "SeatAnchorY": args.seat_y,
            "CompanionLabel": "小憩",
            "BubbleBgHex": "#F8F6F2",
            "BubbleBorderHex": "#D4C8BC",
            "BubbleTextHex": "#3A322E",
            "WakeLine": "嗯，我在。",
            "QuietLines": ["嗯，我在。", "慢慢来，不着急。"]
        }
        with open(cfg_path, "w", encoding="utf-8") as f:
            json.dump(cfg, f, ensure_ascii=False, indent=2)
        print(f"CREATED | {cfg_path}")
    else:
        print(f"KEPT EXISTING | {cfg_path}")

    # Generate dual dark/light 192px QA sheet right in pack_dir/qa_192px.png
    cols = min(5, max(1, len(rendered)))
    rows = (len(rendered) + cols - 1) // cols
    cell_w, cell_h = 160, 224
    sheet = Image.new("RGB", (cols * cell_w, rows * cell_h * 2), (40, 48, 62))
    draw = ImageDraw.Draw(sheet)
    for bg_idx, bg_col in enumerate([(40, 48, 62), (242, 240, 236)]):
        y_off = bg_idx * rows * cell_h
        draw.rectangle([0, y_off, cols * cell_w, y_off + rows * cell_h], fill=bg_col)
        txt_col = (232, 238, 248) if bg_idx == 0 else (38, 42, 54)
        for i, (key, im) in enumerate(rendered):
            r, c = i // cols, i % cols
            cx = c * cell_w + (cell_w - 144) // 2
            cy = y_off + r * cell_h + 6
            thumb = im.resize((144, 192), Image.Resampling.LANCZOS)
            sheet.paste(thumb, (cx, cy), thumb)
            if not key.startswith("peek_"):
                sy = cy + int(round(192 * args.seat_y / float(TARGET_H)))
                draw.line([(cx, sy), (cx + 144, sy)], fill=(130, 175, 240), width=1)
            draw.text((c * cell_w + 10, y_off + r * cell_h + 202), key, fill=txt_col)

    qa_path = os.path.join(pack_dir, "qa_192px.png")
    sheet.save(qa_path, "PNG")
    print(f"QA_SHEET | {qa_path}")


if __name__ == "__main__":
    main()
