r"""
Quiet DeskPet Single-File Standalone EXE Packager (tools/build_standalone_exe.py)

Compiles one or multiple character packs in characters/<id>/ into a single self-contained Windows .exe
with:
  - Custom multi-resolution character .ico icon embedded into the EXE (Explorer + Tray)
  - 100% bit-exact lossless rectangular delta-patch compression against idle.png (zero visual loss!)
  - Full layered animated parts (Columbina 5 wings + Sandrone 3D-spinning golden wind-up key)
  - Optional transparent 128 kbps stereo MP3 compression via PyAV (if installed)
  - Zero external folders or runtime dependencies; double-click to launch anywhere!

Usage:
  Single character:
    python tools/build_standalone_exe.py --id columbina --exe-name "哥伦比娅桌宠.exe"
  Dual-Pet Tea Party bundle:
    python tools/build_standalone_exe.py --ids columbina,sandrone --exe-name "少偶双人茶会桌宠.exe" --zip-name "少偶双人茶会桌宠-v2.0-Win单文件版.zip"
"""
import argparse
import json
import os
import shutil
import subprocess
import tempfile
import zipfile
import numpy as np
from PIL import Image

CSC_EXE = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
FW_DIR = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
WPF_DIR = os.path.join(FW_DIR, "WPF")


def transcode_mp3_128k(src_mp3, dst_mp3, bitrate=128000):
    """Transcode MP3 cleanly to 128 kbps 44.1 kHz stereo via PyAV (falls back to copy)."""
    try:
        import av
        in_c = av.open(src_mp3)
        in_stream = in_c.streams.audio[0]
        out_c = av.open(dst_mp3, mode="w", format="mp3")
        out_stream = out_c.add_stream("libmp3lame", rate=44100)
        out_stream.bit_rate = bitrate
        out_stream.layout = "stereo"
        resampler = av.AudioResampler(format="fltp", layout="stereo", rate=44100)
        for frame in in_c.decode(in_stream):
            for rf in resampler.resample(frame):
                for pkt in out_stream.encode(rf):
                    out_c.mux(pkt)
        for rf in resampler.resample(None):
            for pkt in out_stream.encode(rf):
                out_c.mux(pkt)
        for pkt in out_stream.encode(None):
            out_c.mux(pkt)
        out_c.close()
        in_c.close()
        return True
    except Exception:
        pass
    try:
        import imageio_ffmpeg
        ff = imageio_ffmpeg.get_ffmpeg_exe()
        r = subprocess.run(
            [ff, "-y", "-i", src_mp3, "-vn", "-ar", "44100", "-ac", "2", "-b:a", f"{bitrate // 1000}k", dst_mp3],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        if r.returncode == 0 and os.path.exists(dst_mp3):
            return True
    except Exception as e:
        print(f"WARN | MP3 transcode skipped ({e}), copying original MP3")
    shutil.copy2(src_mp3, dst_mp3)
    return False


def embed_pack(pack_id, root_dir, tmp_dir, audio_kbps, multi_mode):
    pack_id = pack_id.strip().lower()
    pack_dir = os.path.join(root_dir, "characters", pack_id)
    sprite_dir = os.path.join(pack_dir, "sprites")
    cfg_path = os.path.join(pack_dir, "character.json")

    if not os.path.exists(os.path.join(sprite_dir, "idle.png")):
        raise FileNotFoundError(f"Missing idle.png in {sprite_dir}")

    with open(cfg_path, "r", encoding="utf-8") as f:
        cfg = json.load(f)

    def rname(suffix):
        return f"emb_{pack_id}_{suffix}" if multi_mode else f"emb_{suffix}"

    res_flags = []

    # 1) Character JSON
    char_rn = rname("character.json")
    char_tmp = os.path.join(tmp_dir, char_rn)
    shutil.copy2(cfg_path, char_tmp)
    res_flags.append(f"/resource:{char_tmp},{char_rn}")

    # 2) Lossless rectangular delta-patch compression against idle.png
    idle_im = Image.open(os.path.join(sprite_dir, "idle.png")).convert("RGBA")
    idle_arr = np.asarray(idle_im)
    base_w, base_h = idle_im.size

    idle_rn = rname("sprite_idle.png")
    idle_tmp = os.path.join(tmp_dir, idle_rn)
    idle_im.save(idle_tmp, "PNG", optimize=True, compress_level=9)
    res_flags.append(f"/resource:{idle_tmp},{idle_rn}")

    manifest_sprites = [{
        "Name": "idle", "Kind": "full", "Res": idle_rn,
        "X": 0, "Y": 0, "W": base_w, "H": base_h
    }]
    total_raw_kb = os.path.getsize(os.path.join(sprite_dir, "idle.png")) / 1024.0
    total_emb_kb = os.path.getsize(idle_tmp) / 1024.0
    print(f"[{pack_id}] IDLE  | idle.png -> full ({os.path.getsize(idle_tmp)/1024:.1f} KB)")

    for fn in sorted(os.listdir(sprite_dir)):
        if not fn.lower().endswith(".png"):
            continue
        name = os.path.splitext(fn)[0].lower()
        if name == "idle":
            continue

        src_png = os.path.join(sprite_dir, fn)
        total_raw_kb += os.path.getsize(src_png) / 1024.0
        im = Image.open(src_png).convert("RGBA")
        arr = np.asarray(im)

        use_patch = False
        if im.size == (base_w, base_h) and not name.startswith("peek_"):
            diff_mask = np.any(arr != idle_arr, axis=-1)
            ys, xs = np.where(diff_mask)
            if len(xs) > 0:
                x0, y0, x1, y1 = int(xs.min()), int(ys.min()), int(xs.max()) + 1, int(ys.max()) + 1
                area_ratio = ((x1 - x0) * (y1 - y0)) / float(base_w * base_h)
                if area_ratio < 0.65:
                    patch_im = im.crop((x0, y0, x1, y1))
                    res_name = rname(f"patch_{name}.png")
                    patch_tmp = os.path.join(tmp_dir, res_name)
                    patch_im.save(patch_tmp, "PNG", optimize=True, compress_level=9)

                    recomp = idle_arr.copy()
                    recomp[y0:y1, x0:x1] = np.asarray(Image.open(patch_tmp).convert("RGBA"))
                    assert np.array_equal(recomp, arr), f"Bit-exact check FAILED for {pack_id}/{name}!"

                    p_kb = os.path.getsize(patch_tmp) / 1024.0
                    total_emb_kb += p_kb
                    res_flags.append(f"/resource:{patch_tmp},{res_name}")
                    manifest_sprites.append({
                        "Name": name, "Kind": "patch", "Res": res_name,
                        "X": x0, "Y": y0, "W": x1 - x0, "H": y1 - y0
                    })
                    print(f"[{pack_id}] PATCH | {name:16s} ({x1-x0}x{y1-y0} @ {x0},{y0}) -> {p_kb:5.1f} KB [OK]")
                    use_patch = True

        if not use_patch:
            res_name = rname(f"sprite_{name}.png")
            full_tmp = os.path.join(tmp_dir, res_name)
            im.save(full_tmp, "PNG", optimize=True, compress_level=9)
            f_kb = os.path.getsize(full_tmp) / 1024.0
            total_emb_kb += f_kb
            res_flags.append(f"/resource:{full_tmp},{res_name}")
            manifest_sprites.append({
                "Name": name, "Kind": "full", "Res": res_name,
                "X": 0, "Y": 0, "W": im.size[0], "H": im.size[1]
            })
            print(f"[{pack_id}] FULL  | {name:16s} ({im.size[0]}x{im.size[1]}) -> {f_kb:5.1f} KB")

    print(f"[{pack_id}] SPRITES TOTAL | raw={total_raw_kb:.1f} KB -> lossless delta={total_emb_kb:.1f} KB")

    # 3) Audio (optional)
    has_audio = False
    sing_rel = cfg.get("SingAudioFile", "")
    if sing_rel:
        src_mp3 = os.path.join(pack_dir, sing_rel.replace("/", os.sep))
        if os.path.exists(src_mp3):
            audio_rn = rname("audio_sing.mp3")
            mp3_tmp = os.path.join(tmp_dir, audio_rn)
            if audio_kbps > 0:
                transcode_mp3_128k(src_mp3, mp3_tmp, bitrate=audio_kbps * 1000)
            else:
                shutil.copy2(src_mp3, mp3_tmp)
            print(f"[{pack_id}] AUDIO | {os.path.getsize(src_mp3)/1024:.1f} KB -> {os.path.getsize(mp3_tmp)/1024:.1f} KB ({audio_kbps}k)")
            res_flags.append(f"/resource:{mp3_tmp},{audio_rn}")
            has_audio = True

    # 3.5) Layered Animated Wings / Clockwork Key (optional)
    has_wings = False
    wings_dir = os.path.join(pack_dir, "wings")
    wings_cfg_path = os.path.join(wings_dir, "wings.json")
    if os.path.exists(wings_cfg_path):
        with open(wings_cfg_path, "r", encoding="utf-8") as wf:
            wcfg = json.load(wf)
        wcfg_rn = rname("wings.json")
        wcfg_tmp = os.path.join(tmp_dir, wcfg_rn)
        shutil.copy2(wings_cfg_path, wcfg_tmp)
        res_flags.append(f"/resource:{wcfg_tmp},{wcfg_rn}")

        cut_file = wcfg.get("CutoutFile", "wing_cutout.png")
        cut_src = os.path.join(wings_dir, cut_file)
        wings_kb = os.path.getsize(wcfg_tmp) / 1024.0
        if os.path.exists(cut_src):
            cut_rn = rname("wing_cutout.png")
            cut_tmp = os.path.join(tmp_dir, cut_rn)
            shutil.copy2(cut_src, cut_tmp)
            res_flags.append(f"/resource:{cut_tmp},{cut_rn}")
            wings_kb += os.path.getsize(cut_tmp) / 1024.0

        w_count = 0
        for ws in wcfg.get("Wings", []):
            wid = ws.get("Id", "")
            wfile = ws.get("File", "")
            wsrc = os.path.join(wings_dir, wfile)
            if wid and os.path.exists(wsrc):
                res_name = rname(f"wing_{wid}.png")
                wtmp = os.path.join(tmp_dir, res_name)
                shutil.copy2(wsrc, wtmp)
                res_flags.append(f"/resource:{wtmp},{res_name}")
                wings_kb += os.path.getsize(wtmp) / 1024.0
                w_count += 1
        if w_count > 0:
            has_wings = True
            print(f"[{pack_id}] PARTS | {w_count} animated parts + cutout -> {wings_kb:.1f} KB")

    # 4) Manifest JSON
    manifest = {
        "Id": pack_id,
        "BaseWidth": base_w,
        "BaseHeight": base_h,
        "HasAudio": has_audio,
        "HasWings": has_wings,
        "Sprites": manifest_sprites
    }
    man_rn = rname("manifest.json")
    man_tmp = os.path.join(tmp_dir, man_rn)
    with open(man_tmp, "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False)
    res_flags.append(f"/resource:{man_tmp},{man_rn}")

    return res_flags


def main():
    ap = argparse.ArgumentParser(description="Build Single-File Standalone Quiet DeskPet EXE (single or multi-character)")
    ap.add_argument("--id", help="Single character ID under characters/")
    ap.add_argument("--ids", help="Comma-separated character IDs for multi-character bundle (e.g. columbina,sandrone)")
    ap.add_argument("--exe-name", default="少偶双人茶会桌宠.exe", help="Output standalone EXE filename")
    ap.add_argument("--zip-name", default="少偶双人茶会桌宠-v2.0-Win单文件版.zip", help="Output ZIP filename")
    ap.add_argument("--root", default=r"e:\google\quiet-deskpet", help="Quiet DeskPet repo root")
    ap.add_argument("--audio-kbps", type=int, default=128, help="Target MP3 bitrate in kbps (0 to copy original)")
    args = ap.parse_args()

    if args.ids:
        pack_ids = [x.strip() for x in args.ids.split(",") if x.strip()]
    elif args.id:
        pack_ids = [args.id.strip()]
    else:
        raise ValueError("Specify either --id or --ids")

    multi_mode = len(pack_ids) > 1
    primary_id = pack_ids[0]
    ico_path = os.path.join(args.root, "characters", primary_id, "icon.ico")
    src_cs = os.path.join(args.root, "src", "DeskPet.cs")

    dist_dir = os.path.join(args.root, "dist")
    stage_dir = os.path.join(dist_dir, os.path.splitext(args.zip_name)[0])
    if os.path.exists(stage_dir):
        shutil.rmtree(stage_dir)
    os.makedirs(stage_dir, exist_ok=True)

    with tempfile.TemporaryDirectory(prefix="qdp_embed_") as tmp:
        res_flags = []
        if multi_mode:
            packs_tmp = os.path.join(tmp, "emb_packs.json")
            with open(packs_tmp, "w", encoding="utf-8") as pf:
                json.dump(pack_ids, pf, ensure_ascii=False)
            res_flags.append(f"/resource:{packs_tmp},emb_packs.json")

        for pid in pack_ids:
            res_flags.extend(embed_pack(pid, args.root, tmp, args.audio_kbps, multi_mode))

        # Compile single-file standalone EXE with embedded icon & resources via response file
        out_exe = os.path.join(stage_dir, args.exe_name)
        rsp_path = os.path.join(tmp, "build.rsp")
        rsp_lines = [
            "/nologo",
            "/target:winexe",
            "/optimize+",
            "/utf8output",
            f'/out:"{out_exe}"',
            f'/r:"{os.path.join(WPF_DIR, "PresentationCore.dll")}"',
            f'/r:"{os.path.join(WPF_DIR, "PresentationFramework.dll")}"',
            f'/r:"{os.path.join(WPF_DIR, "WindowsBase.dll")}"',
            f'/r:"{os.path.join(FW_DIR, "System.Xaml.dll")}"',
            f'/r:"{os.path.join(FW_DIR, "System.Windows.Forms.dll")}"',
            f'/r:"{os.path.join(FW_DIR, "System.Drawing.dll")}"',
            f'/r:"{os.path.join(FW_DIR, "System.Web.Extensions.dll")}"',
        ]
        if os.path.exists(ico_path):
            rsp_lines.append(f'/win32icon:"{ico_path}"')
        for rf in res_flags:
            rsp_lines.append(f'"{rf}"')
        rsp_lines.append(f'"{src_cs}"')

        with open(rsp_path, "w", encoding="utf-8") as f:
            f.write("\r\n".join(rsp_lines))

        proc = subprocess.run([CSC_EXE, f"@{rsp_path}"], capture_output=True, text=True)
        if proc.returncode != 0:
            print("CSC STDOUT:", proc.stdout)
            print("CSC STDERR:", proc.stderr)
            raise RuntimeError(f"csc.exe failed with code {proc.returncode}")

    exe_mb = os.path.getsize(out_exe) / (1024 * 1024)
    print(f"EXE_BUILT | {out_exe} | {exe_mb:.2f} MB")

    # Run standalone --self-test inside stage_dir (NO characters/ folder!) to verify 100% standalone!
    st = subprocess.run([out_exe, "--self-test"], cwd=stage_dir)
    if st.returncode != 0:
        raise RuntimeError(f"Standalone self-test failed with code {st.returncode}")
    rep_path = os.path.join(stage_dir, "selftest_report.txt")
    with open(rep_path, "r", encoding="utf-8") as f:
        print("=== STANDALONE SELF-TEST ===")
        print(f.read().strip())
    os.remove(rep_path)

    # Write concise friendly usage card next to EXE
    if multi_mode:
        guide = f"""======================================================
  哥伦比娅 × 桑多涅（木偶）· 双人茶会桌宠（v2.0 单文件版）
======================================================

【一秒启动】
  直接双击「{args.exe_name}」即可运行，无需安装、零依赖，也不会在桌面乱建文件夹！
  ※ 首次运行如 Windows 弹出蓝色安全提示，点「更多信息 → 仍要运行」即可。

【v2.0 双人茶会核心玩法】
  1. 一键开启双人同屏茶会：
     右键桌宠 →「☕ 开启双人茶会（同屏请出）→ 请出 桑多涅」，
     哥伦比娅与桑多涅即会面对面坐在任务栏上，开启原版语音隔空互动！
  2. 专属机械/羽翼动态件：
     - 哥伦比娅：头顶 5 片羽翼分层轻颤，支持啃大列巴、炫曲奇、摘眼罩柔紫睁眼、
       以及内置原声《新月的摇篮曲》轻哼播放；
     - 桑多涅（木偶）：官方蓝宝石齿轮瞳 + 背后金色大发条 3D 绕轴持续旋转
       （点她、害羞、被哥伦比娅夸或凑太近时，发条会瞬间哒哒狂转！），
       支持草莓小蛋糕、茶会多重奏马卡龙、调试发条机关、害羞摆手等 18 帧全手绘动作。
  3. 四大双人联动彩蛋：
     - 双向互抱对方玩偶：哥伦比娅抱木偶玩偶 / 桑多涅偷偷抱少女玩偶时，另一位会自动同步抱起对方玩偶并吐槽；
     - 拖近贴贴害羞：把其中一位拖到紧挨着另一位旁边松手，触发桑多涅害羞发条暴走 + 傲娇回怼；
     - 双星环合体展开：双击任意一方展开「月神光翼」或「金色齿轮星环」，另一方同步展开星环呼应；
     - 原版台词隔空接话：哥伦比娅聊到发条、阿蕾奇诺、茶会或哼起《新月的摇篮曲》时，
       桑多涅会精准接上原版台词（含「哥——伦——比——娅——！！！！！！」与闭眼端茶静听）。
  4. 安静克制不打扰：
     - 像素级透明点透，空白区域 100% 不挡桌面与窗口操作；
     - 拖向屏幕左/右外侧边缘松手即自动弹性滑出「贴边半探头」；
     - 纯本地活动感知（不联网不截屏），全屏打游戏/看视频自动半透明 30% 回避；
     - 全局快捷键 Ctrl + Alt + H 或点击右下角托盘图标一键收起/唤回两位桌宠。

【开源仓库与免责声明】
  - 开源引擎与后续更新（MIT 开源免费，支持零代码换图）：https://github.com/avgdaren/quiet-deskpet
  - 本软件为非盈利同人测试演示，角色、台词与配乐版权归米哈游 / HoYoverse / HOYO-MiX 所有，严禁商用。
"""
    else:
        guide = f"""==========================================
  Quiet DeskPet · 轻量桌面陪伴桌宠（单文件版）
==========================================

【一秒启动】
  直接双击「{args.exe_name}」即可运行，无需安装，零依赖！
  ※ 首次运行如 Windows 弹出蓝色安全提示，点「更多信息 → 仍要运行」即可。

【开源与免责声明】
  开源仓库：https://github.com/avgdaren/quiet-deskpet
  非盈利同人测试演示，角色与配乐版权归原著作权方所有。
"""
    with open(os.path.join(stage_dir, "使用说明.txt"), "w", encoding="utf-8-sig", newline="\r\n") as f:
        f.write(guide)

    zip_path = os.path.join(dist_dir, args.zip_name)
    if os.path.exists(zip_path):
        os.remove(zip_path)
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for fn in sorted(os.listdir(stage_dir)):
            full = os.path.join(stage_dir, fn)
            if os.path.isfile(full):
                zf.write(full, os.path.join(os.path.basename(stage_dir), fn))

    zip_mb = os.path.getsize(zip_path) / (1024 * 1024)
    print(f"ZIP_READY | {zip_path} | size={zip_mb:.2f} MB")


if __name__ == "__main__":
    main()
