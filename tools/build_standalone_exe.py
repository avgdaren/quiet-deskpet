"""
Quiet DeskPet Single-File Standalone EXE Packager (tools/build_standalone_exe.py)

Compiles any character pack in characters/<id>/ into a single self-contained Windows .exe
with:
  - Custom multi-resolution character .ico icon embedded into the EXE (Explorer + Tray)
  - 100% bit-exact lossless rectangular delta-patch compression against idle.png (zero visual loss!)
  - Optional transparent 128 kbps stereo MP3 compression via PyAV (if installed)
  - Zero external folders or runtime dependencies; double-click to launch anywhere!

Usage:
  python tools/build_standalone_exe.py --id columbina --exe-name "哥伦比娅桌宠.exe"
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
    except Exception as e:
        print(f"WARN | MP3 transcode skipped ({e}), copying original MP3")
        shutil.copy2(src_mp3, dst_mp3)
        return False


def main():
    ap = argparse.ArgumentParser(description="Build Single-File Standalone Quiet DeskPet EXE")
    ap.add_argument("--id", required=True, help="Character ID under characters/")
    ap.add_argument("--exe-name", default="哥伦比娅桌宠.exe", help="Output standalone EXE filename")
    ap.add_argument("--zip-name", default="哥伦比娅桌宠-v1.1-Win单文件版.zip", help="Output ZIP filename")
    ap.add_argument("--root", default=r"e:\google\quiet-deskpet", help="Quiet DeskPet repo root")
    ap.add_argument("--audio-kbps", type=int, default=128, help="Target MP3 bitrate in kbps (0 to copy original)")
    args = ap.parse_args()

    pack_dir = os.path.join(args.root, "characters", args.id)
    sprite_dir = os.path.join(pack_dir, "sprites")
    cfg_path = os.path.join(pack_dir, "character.json")
    ico_path = os.path.join(pack_dir, "icon.ico")
    src_cs = os.path.join(args.root, "src", "DeskPet.cs")

    if not os.path.exists(os.path.join(sprite_dir, "idle.png")):
        raise FileNotFoundError(f"Missing idle.png in {sprite_dir}")

    with open(cfg_path, "r", encoding="utf-8") as f:
        cfg = json.load(f)

    dist_dir = os.path.join(args.root, "dist")
    stage_dir = os.path.join(dist_dir, os.path.splitext(args.zip_name)[0])
    if os.path.exists(stage_dir):
        shutil.rmtree(stage_dir)
    os.makedirs(stage_dir, exist_ok=True)

    with tempfile.TemporaryDirectory(prefix="qdp_embed_") as tmp:
        res_flags = []

        # 1) Character JSON
        char_tmp = os.path.join(tmp, "emb_character.json")
        shutil.copy2(cfg_path, char_tmp)
        res_flags.append(f"/resource:{char_tmp},emb_character.json")

        # 2) Lossless rectangular delta-patch compression against idle.png
        idle_im = Image.open(os.path.join(sprite_dir, "idle.png")).convert("RGBA")
        idle_arr = np.asarray(idle_im)
        base_w, base_h = idle_im.size

        idle_tmp = os.path.join(tmp, "emb_sprite_idle.png")
        idle_im.save(idle_tmp, "PNG", optimize=True, compress_level=9)
        res_flags.append(f"/resource:{idle_tmp},emb_sprite_idle.png")

        manifest_sprites = [{
            "Name": "idle", "Kind": "full", "Res": "emb_sprite_idle.png",
            "X": 0, "Y": 0, "W": base_w, "H": base_h
        }]
        total_raw_kb = os.path.getsize(os.path.join(sprite_dir, "idle.png")) / 1024.0
        total_emb_kb = os.path.getsize(idle_tmp) / 1024.0
        print(f"IDLE  | idle.png -> full ({os.path.getsize(idle_tmp)/1024:.1f} KB)")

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
                        res_name = f"emb_patch_{name}.png"
                        patch_tmp = os.path.join(tmp, res_name)
                        patch_im.save(patch_tmp, "PNG", optimize=True, compress_level=9)

                        # Bit-exact verification!
                        recomp = idle_arr.copy()
                        recomp[y0:y1, x0:x1] = np.asarray(Image.open(patch_tmp).convert("RGBA"))
                        assert np.array_equal(recomp, arr), f"Bit-exact check FAILED for {name}!"

                        p_kb = os.path.getsize(patch_tmp) / 1024.0
                        total_emb_kb += p_kb
                        res_flags.append(f"/resource:{patch_tmp},{res_name}")
                        manifest_sprites.append({
                            "Name": name, "Kind": "patch", "Res": res_name,
                            "X": x0, "Y": y0, "W": x1 - x0, "H": y1 - y0
                        })
                        print(f"PATCH | {name:10s} ({x1-x0}x{y1-y0} @ {x0},{y0}) -> {p_kb:5.1f} KB  [bit-exact OK]")
                        use_patch = True

            if not use_patch:
                res_name = f"emb_sprite_{name}.png"
                full_tmp = os.path.join(tmp, res_name)
                im.save(full_tmp, "PNG", optimize=True, compress_level=9)
                f_kb = os.path.getsize(full_tmp) / 1024.0
                total_emb_kb += f_kb
                res_flags.append(f"/resource:{full_tmp},{res_name}")
                manifest_sprites.append({
                    "Name": name, "Kind": "full", "Res": res_name,
                    "X": 0, "Y": 0, "W": im.size[0], "H": im.size[1]
                })
                print(f"FULL  | {name:10s} ({im.size[0]}x{im.size[1]}) -> {f_kb:5.1f} KB")

        print(f"SPRITES TOTAL | raw 640px={total_raw_kb:.1f} KB -> lossless delta embedded={total_emb_kb:.1f} KB")

        # 3) Audio (optional)
        has_audio = False
        sing_rel = cfg.get("SingAudioFile", "")
        if sing_rel:
            src_mp3 = os.path.join(pack_dir, sing_rel.replace("/", os.sep))
            if os.path.exists(src_mp3):
                mp3_tmp = os.path.join(tmp, "emb_audio_sing.mp3")
                if args.audio_kbps > 0:
                    transcode_mp3_128k(src_mp3, mp3_tmp, bitrate=args.audio_kbps * 1000)
                else:
                    shutil.copy2(src_mp3, mp3_tmp)
                print(f"AUDIO | {os.path.getsize(src_mp3)/1024:.1f} KB -> {os.path.getsize(mp3_tmp)/1024:.1f} KB ({args.audio_kbps}k)")
                res_flags.append(f"/resource:{mp3_tmp},emb_audio_sing.mp3")
                has_audio = True

        # 3.5) Layered Animated Wings (optional: characters/<id>/wings/wings.json)
        has_wings = False
        wings_dir = os.path.join(pack_dir, "wings")
        wings_cfg_path = os.path.join(wings_dir, "wings.json")
        if os.path.exists(wings_cfg_path):
            with open(wings_cfg_path, "r", encoding="utf-8") as wf:
                wcfg = json.load(wf)
            wcfg_tmp = os.path.join(tmp, "emb_wings.json")
            shutil.copy2(wings_cfg_path, wcfg_tmp)
            res_flags.append(f"/resource:{wcfg_tmp},emb_wings.json")

            cut_file = wcfg.get("CutoutFile", "wing_cutout.png")
            cut_src = os.path.join(wings_dir, cut_file)
            wings_kb = os.path.getsize(wcfg_tmp) / 1024.0
            if os.path.exists(cut_src):
                cut_tmp = os.path.join(tmp, "emb_wing_cutout.png")
                shutil.copy2(cut_src, cut_tmp)
                res_flags.append(f"/resource:{cut_tmp},emb_wing_cutout.png")
                wings_kb += os.path.getsize(cut_tmp) / 1024.0

            w_count = 0
            for ws in wcfg.get("Wings", []):
                wid = ws.get("Id", "")
                wfile = ws.get("File", "")
                wsrc = os.path.join(wings_dir, wfile)
                if wid and os.path.exists(wsrc):
                    res_name = f"emb_wing_{wid}.png"
                    wtmp = os.path.join(tmp, res_name)
                    shutil.copy2(wsrc, wtmp)
                    res_flags.append(f"/resource:{wtmp},{res_name}")
                    wings_kb += os.path.getsize(wtmp) / 1024.0
                    w_count += 1
            if w_count > 0:
                has_wings = True
                print(f"WINGS | {w_count} animated parts + cutout -> {wings_kb:.1f} KB")

        # 4) Manifest JSON
        manifest = {
            "Id": args.id,
            "BaseWidth": base_w,
            "BaseHeight": base_h,
            "HasAudio": has_audio,
            "HasWings": has_wings,
            "Sprites": manifest_sprites
        }
        man_tmp = os.path.join(tmp, "emb_manifest.json")
        with open(man_tmp, "w", encoding="utf-8") as f:
            json.dump(manifest, f, ensure_ascii=False)
        res_flags.append(f"/resource:{man_tmp},emb_manifest.json")

        # 5) Compile single-file standalone EXE with embedded icon & resources via response file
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

    # 6) Run standalone --self-test inside stage_dir (NO characters/ folder!) to verify 100% standalone!
    st = subprocess.run([out_exe, "--self-test"], cwd=stage_dir)
    if st.returncode != 0:
        raise RuntimeError(f"Standalone self-test failed with code {st.returncode}")
    rep_path = os.path.join(stage_dir, "selftest_report.txt")
    with open(rep_path, "r", encoding="utf-8") as f:
        print("=== STANDALONE SELF-TEST ===")
        print(f.read().strip())
    os.remove(rep_path)

    # 7) Write concise friendly usage card next to EXE
    guide = """==========================================
  哥伦比娅 · 桌面陪伴桌宠（v1.1.8 单文件版）
==========================================

【一秒启动】
  直接双击「哥伦比娅桌宠.exe」即可运行，无需安装，零依赖，也不会在桌面乱建配置文件夹！
  ※ 首次运行如 Windows 弹出蓝色安全提示，点「更多信息 → 仍要运行」即可。

【v1.1.8 特色与玩法】
  1. 羽翼抖动效果：平时静坐安安静静，每次左键轻点她、拎起拖拽、或静态自动切换动作时，
     头顶 5 片羽翼都会灵动地随机轻颤抖动！（右键「羽翼抖动效果」可随时开关）
  2. 月神光翼形态：快速双击她，或在右键「切换常驻状态 → 固定月神光翼」展开发光菱格光翼、
     星环月轮与月光蓝花！
  3. 抱木偶玩偶 & 端茶红茶专属台词：
     - 右键「抱木偶睁眼样式」可一键切换「戴眼罩睁眼 / 摘眼罩偷偷睁眼」；抱着木偶玩偶时单击她会顺次讲述 6 句关于桑多涅（木偶）的原版台词；
     - 端着「茶歇红茶」时（点到、闲置随机端茶、或右键固定茶歇红茶时单击）会顺次讲述 5 句关于至冬茶会、桑多涅与阿蕾奇诺的原版彩蛋台词！
  4. 闲置随机摸鱼 & 啃大列巴：静坐发呆时她会不定时随机掏出大列巴嘎吱啃起来，
     或者偷偷吃曲奇、捧热茶、轻轻哼歌；久置还会自动切「抱努昂诺塔 → 抱木偶玩偶 → 打盹」。
  5. 左键单击她：顺次轮换互动动作（轻笑 / 好奇 / 啃大列巴 / 茶歇炫曲奇 / 月下哼歌 /
     合十祈祷 / 茶歇红茶 / 月神光翼）并弹出官方中文轻语气泡；动作间带柔和过渡与微弹衔接。
  6. 听她唱歌：点到「月下哼歌」或右键「♪ 唱一首歌《新月的摇篮曲》」就会边哼边唱；
     再点她一下或右键可随时暂停；右键「歌声设置」可调音量（默认 45% 柔和音量）和单曲循环。
  7. 贴边半探头：按住拖向屏幕最左/最右外侧边缘，看到「松手收至左侧/右侧探头」
     气泡提示时松手即自动贴边探头（轻点探头恢复原位）；支持多屏跨屏拖拽，拖近任务栏自动坐稳。
  8. 透明度与纯本地活动感知（不联网、不截屏）：自动识别玩游戏 / 看视频 / 写文档写代码 / 听歌 / 深夜未睡；
     仅在同屏全屏游戏或全屏视频时才会自动半透明回避（30%），右键「透明度」或「活动感知」均可一键关闭！
  9. 一键收起/找回：全局快捷键 Ctrl + Alt + H，或单击右下角托盘哥伦比娅小图标。

【免责声明】
  非盈利同人测试演示，角色与配乐版权归米哈游 / HoYoverse / HOYO-MiX 所有。
"""
    with open(os.path.join(stage_dir, "使用说明.txt"), "w", encoding="utf-8-sig", newline="\r\n") as f:
        f.write(guide)

    # 8) Package ultra-clean shareable ZIP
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
