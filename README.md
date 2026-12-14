# Quiet DeskPet · 轻量任务栏坐姿桌宠引擎

![Columbina Preview](docs/preview-columbina.png)

一款极轻量的 Windows 原生桌面陪伴桌宠引擎（基于 Windows 内置 .NET WPF，单文件编译仅约 **50 KB**，零 Electron / 零 Node 运行时依赖，解压即用）。

设计理念：**安静、克制、不挡视线、不吵闹** —— 角色安静坐在你的 Windows 任务栏上沿，支持透明空白处像素级点透、多屏自由拖拽、屏幕两侧边缘半探头收纳、以及零代码扩展的角色包架构。

> **免责声明与开源说明**
> - 本仓库的桌面引擎代码（`src/DeskPet.cs`）采用 **MIT 协议**完全开源免费。
> - 内置示范角色包（`characters/columbina` 等）为**非盈利同人测试与演示用途**，美术采用 AI 辅助生成并参考《原神》官方 Q 版审美风格，角色版权归原著作权方（米哈游 / HoYoverse）所有；**严禁将任何官方 IP 角色包用于商业售卖**。
> - 本引擎支持**零代码换皮**：非常欢迎画师与同好放入自己的手绘透明 PNG 角色包！

---

## 核心特性

- **极轻原生**：Windows 自带 .NET Framework 4.8 WPF 编译，内存占用低、秒开无黑框，附带 `build.ps1` 支持本地一键源码编译自证安全。
- **逐帧透明点透**：按每帧实际透明通道（`alpha ≥ 40/255`）做 Win32 `WM_NCHITTEST` 命中判定，头发、裙摆与脚边的透明空白区域 100% 点透，不挡桌面与任务栏图标。
- **多屏与高 DPI 支持**：原生支持多显示器跨屏自由拖拽、副屏任务栏落坐、共享接缝无阻穿越，以及拖向屏幕外侧边缘触发贴边半探头（带气泡引导提示）。
- **灵动陪伴与本地感知**：点击触发 5 片羽翼轻颤抖动（可一键开关）→ 闲置随机摸鱼啃大列巴/喝茶 → 柔和淡入回弹动作衔接 → 纯本地窗口活动感知（玩游戏/看视频/写文档/听歌/深夜自动回应，全屏自动半透明回避，不联网不截屏）→ 闲置陪伴与打盹；支持单文件无损差分 EXE 打包。
- **一键收起与找回**：全局快捷键 `Ctrl+Alt+H` 或单击系统托盘图标随时隐藏/唤回。
- **角色包热插拔**：把角色文件夹放进 `characters/`，右键菜单「切换角色」即可即时切换，无需重新编译。

---

## 快速使用

1. 前往本仓库 **Releases** 下载压缩包（或直接克隆本仓库）。
2. 双击 **`启动桌宠.bat`**（若首次运行或源码有改动，会自动使用 Windows 自带编译器编译出 `DeskPet.exe` 并启动）。
3. 常用操作：
   - **左键单击**：顺次轮换角色互动动作与克制轻语气泡（每次点击都会触发羽翼轻抖，右键可关）；切到「月下哼歌」会自动唱起配乐《新月的摇篮曲》，再点一下可随时暂停；抱木偶玩偶时单击会讲述原版关于桑多涅（木偶）的台词；**快速双击**可触发特殊彩蛋动作（如哥伦比娅「月神光翼」）；
   - **按住拖动**：跨屏自由移动（唱歌中拖动不中断歌声）；靠近任务栏上沿松手自动轻落坐稳；拖至屏幕最左/最右外侧边缘看到提示后松手自动转为**贴边半探头**（轻点探头恢复原位）；
   - **右键角色 / 托盘图标**：一键播放/停止《新月的摇篮曲》（支持音量调节与单曲循环）、切换角色、固定常驻状态（抱努昂诺塔 / 抱木偶玩偶 / 月神光翼 / 啃大列巴 / 炫曲奇 / 捧红茶 / 哼歌 / 祈祷 / 打盹等）、动作试看、调整高度（144–288px）、透明度、减少动态效果、移动到下一块屏幕、收起到托盘；
   - **`Ctrl+Alt+H`**：随时隐藏到托盘 / 找回桌面。

---

## 制作自己的角色包（零代码换皮）

在 `characters/` 下新建一个文件夹（如 `characters/my-oc/`），放入 `character.json` 与 `sprites/*.png` 即可：

```text
characters/
└── my-oc/
    ├── character.json
    └── sprites/
        ├── idle.png        # 必需：静坐常驻（RGBA 透明底，pack_sprites.py 自动紧裁切）
        ├── blink.png       # 可选：眨眼（110ms）
        ├── smile.png       # 可选：轻笑
        ├── curious.png     # 可选：好奇
        ├── wave.png        # 可选：启动/唤回招手
        ├── drag.png        # 可选：拎起拖拽态
        ├── poke.png        # 可选：互动小动作（通用扩展槽）
        ├── bread.png       # 可选：闲置随机啃大列巴（加权高频摸鱼小动作）
        ├── feast.png       # 可选：茶歇吃甜点（如炫曲奇）
        ├── moonlight.png   # 可选：特殊彩蛋态（如月神光翼，双击可触发）
        ├── tea.png         # 可选：捧茶小憩
        ├── pray.png        # 可选：合十祈祷
        ├── sing.png        # 可选：轻声哼歌
        ├── companion.png   # 可选：闲置一段陪伴（如抱努昂诺塔，默认 8 分钟进入）
        ├── reading.png     # 可选：闲置二段陪伴（如抱木偶玩偶，默认 13 分钟进入）
        ├── reading_unveiled.png # 可选：摘眼罩大眼版（右键可实时切换）
        ├── doze.png        # 可选：闲置三段打盹（默认 20 分钟进入）
        ├── peek_left.png   # 可选：屏幕左下角探头
        └── peek_right.png  # 可选：屏幕右下角探头
    └── wings/              # 可选：分层翅膀动态贴图 + wings.json（Live2D 式轻颤与扑腾）
```

> 只需放入你有的帧即可——引擎会自动识别实际存在的 PNG，缺失的可选帧会平滑跳过，最小只需要 1 张 `idle.png` 就能上桌运行！

---

## 从源码构建

无需安装 Visual Studio 或 .NET SDK（Windows 10 / 11 自带 `.NET Framework 4.8` 编译器）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
```

---

## License

- Engine source code (`src/`, `build.ps1`, scripts): [MIT License](LICENSE)
- Third-party IP demo assets: Non-commercial fan-art demonstration only; all IP rights belong to their respective owners.
