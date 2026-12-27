# MaiMaiUIThemeSwitcher

适用于 **Sinmai 1.70（Magical / Ver.DX1.70+）** 的 **MelonLoader** 外挂版本 UI 与音频切换 Mod。

**无需拆包、无需 Unity Editor、无需任何离线重打包脚本**——只需将任意历史版本的原始游戏资产文件放入 `UIThemes/<版本名>/` 目录并在局外 TOML 配置文件中选择版本，即可在刷卡/游客进入游戏后无缝切换为对应版本的完整动态 UI 与原版 BGM/音效。

> **已实测通过版本范围：`1.20` ～ `1.65` 全系列**（包括 1.20 UNiVERSE、1.25 UNiVERSE PLUS、1.30 FESTiVAL、1.35 FESTiVAL PLUS、1.40 BUDDiES、1.45 BUDDiES PLUS、1.50 PRiSM、1.55 PRiSM PLUS、1.60 CiRCLE、1.65 CiRCLE PLUS）。

---

## 核心特性

1. **主界面原汁原味，入局自动切换**
   - 启动游戏及 `AdvertiseProcess`（主界面/吸引画面）与等待刷卡界面期间，**100% 保持本体 1.70 原版 UI 与音频**。
   - 玩家刷卡或选择游客确认加入（`EntryMonitor.DecideEntry` / `DecideEntryFreedom` / `DoneEntry.Init`）后瞬间切换为选定版本的 UI 与音频。
   - 一局结束返回主界面（`AdvertiseProcess`）时，依据快照**无损还原**全部常驻 UI、遮罩、动画与音频库，恢复 1.70 原貌。
2. **局外 TOML 配置，支持热重载**
   - 通过游戏根目录 `UIThemeSwitcher.toml` 选择主题版本与细粒度选项。
   - 默认开启 `hot_reload_on_entry = true`，在主界面期间修改保存 TOML 后，下一局刷卡即可直接切换版本，无需重启游戏。
3. **原生动态背景（完整兼容 2D 与 3D 版本）**
   - 直接从目标版本原始 `resources.assets` 动态合成自包含 Unity 2018.4 UnityFS AssetBundle 并缓存（`_maitheme_visual_v6.ab`）：
     - **下屏主动态背景（`UI_CMN_BG`）**：自动启用 1080×1080 `RectMask2D` 裁切、接管 BPM 同步动画与全部子 `Animator`。
     - **上屏副动态背景（`UI_CMN_SubBG`）**：挂入原版 1080×452 遮罩画布后方（不遮挡玩家背景框/名牌），自动联动游玩时暂停/恢复动画。
     - **1.60 / 1.65 3D 部件原生支持**：自动追踪打包 3D `Mesh` / `MeshFilter` / `MeshRenderer` / `Material` / `Shader` / `Light`，迁移 `BGController` & `SubBGController` 字段布局，并自动修正 1.60 的 `Layer 9/10` → 1.70 `CMN_BG(12)` / `CMN_SubBG(13)` 相机层位偏移。
4. **基础版 / PLUS 版原味转场、结算与歌曲载入动画**
   - 自动读取版本特征码识别**基础版**（`1.30 / 1.40 / 1.50 / 1.60` → `ChangeScreen_01` + `Sub_01`）与 **PLUS 版**（`1.35 / 1.45 / 1.55 / 1.65` → `ChangeScreen_02` + `Sub_02`）。
   - 动态提取并替换 **结算背景动画（`UI_Background` 含 `FadeIn_B..SSS` / `Clear_Loop_B..SSS`）**、**全部 14 个评价等级动画（`D` ～ `SSS+`）** 与 **歌曲载入滚动城镇动画（`TrackStart` + `BG_Loop`）**。
   - 自动跳过 1.70 专属模式（宴谱、段位、完美挑战、万花筒、Festa 等），防止新版功能异常。
5. **同步 CRI Atom 音频劫持（可选）**
   - 将对应版本的 `Mai2Cue.acb` 与 `Mai2Cue.awb` 放入同一主题文件夹即可同步切换 BGM、过场/结算 Jingle 与菜单 SE（默认关闭打歌判定音效以保持 1.70 手感，可在 TOML 中自由开关）。
   - 加载到独立 `SoundCtrl` 音色库槽位，按 **Cue 名称** 精确映射；1.70 新增曲目/模式音频自动回退本体原版，返航主界面时强停并安全卸载。
6. **高兼容与低显存占用**
   - 启动时与本体 1.70 对比内容哈希，自动跳过像素完全一致的贴图（节省 ~80% 显存与加载时间），仅按需流式读取有变化的贴图（BC7 / DXT5 / DXT1 / RGBA32）。
   - 内置 6% 长宽比保护，防止跨版本改版尺寸的底板/数字栏出现重叠错位；旧版不存在的新素材自动保留 1.70 原版。

---

## 安装与部署

> ⚠️ **本仓库仅包含 Mod 本体代码，不包含任何游戏原始素材或 MelonLoader 文件。请自行从合法拥有的各版本游戏目录中提取所需文件。**

### 1. 环境要求
- 目标游戏：**Sinmai 1.70（Unity 2018.4.7f1）**
- Mod 加载器：**MelonLoader v0.6.x / v0.7.x（Mono / net35）**
- 兼容 **AquaMai**（含单人模式 `SinglePlayer` 等）与 **MuNet**。

### 2. 部署目录结构

将编译得到的 `MaiMaiUIThemeSwitcher.dll` 放入游戏 `Mods/` 目录，并在游戏根目录放置 `UIThemeSwitcher.toml`（首次运行若不存在也会自动生成）与 `UIThemes/` 文件夹：

```text
<游戏根目录>/
├── Sinmai.exe
├── Sinmai_Data/
├── MelonLoader/
├── Mods/
│   └── MaiMaiUIThemeSwitcher.dll
├── UIThemeSwitcher.toml
└── UIThemes/
    ├── 1.30/                        # 文件夹名可自定义（如 Festival、1.30 等）
    │   ├── globalgamemanagers       # [必需] 从对应版本 Sinmai_Data 复制
    │   ├── resources.assets         # [必需] 从对应版本 Sinmai_Data 复制
    │   ├── resources.assets.resS    # [必需] 从对应版本 Sinmai_Data 复制
    │   ├── Mai2Cue.acb              # [可选] 音频文件，放入即同步切换 BGM/SE
    │   └── Mai2Cue.awb              # [可选] 音频文件，需与 Mai2Cue.acb 成对放入
    ├── 1.55/
    │   ├── globalgamemanagers
    │   ├── resources.assets
    │   ├── resources.assets.resS
    │   ├── Mai2Cue.acb
    │   └── Mai2Cue.awb
    └── 1.65/
        └── ...
```

- 每个主题文件夹**只需复制上述 3 个 UI 文件**（以及可选的 2 个音频文件），**无需**复制 `Managed/`、`level0`、`StreamingAssets` 等其他文件。
- 首次刷卡切入某个主题时，Mod 会在该主题目录下自动生成 `_maitheme_visual_v6.ab` 和 `.stamp` 缓存文件，后续启动秒级加载。

### 3. 配置 `UIThemeSwitcher.toml`

编辑游戏根目录的 `UIThemeSwitcher.toml`，将 `selected_theme` 改为 `UIThemes/` 下的目标文件夹名：

```toml
[general]
enabled = true
selected_theme = "1.30"        # 改为 "Default" 或 "" 则恢复 1.70 默认 UI
themes_dir = "UIThemes"        # 支持相对游戏目录路径或绝对路径
hot_reload_on_entry = true     # 每次刷卡进入时自动重读配置

[options]
skip_identical_textures = true         # 跳过与 1.70 完全一致的贴图（推荐 true）
skip_mismatched_aspect_sprites = true  # 跳过长宽比差异 >6% 的贴图，防文字/底板错位
replace_animated_backgrounds = true    # 替换主屏/上屏动态背景（含 3D 部件）、结算与载入动画
replace_change_screen = true           # 替换上下屏过场转场动画（自动区分基础版/PLUS版）
replace_game_notes = false             # 是否替换打歌音符贴图（默认 false）
replace_flat_buttons = true            # 替换常驻通用扁平按钮缓存
replace_common_monitor = true          # 替换常驻上屏通用界面
exclude_prefixes = [
    "process/advertise/",
    "process/poweron/",
    "process/startup/",
    "process/warning/"
]

[audio]
replace_audio = true           # 音频劫持总开关（无 Mai2Cue 文件时自动回退 1.70）
replace_bgm = true             # 替换 BGM（入场、选歌、结算、跑图、段位等）
replace_jingle = true          # 替换过场与结算 Jingle
replace_ui_se = true           # 替换菜单与界面音效
replace_game_se = false        # 是否替换打歌判定音效（SE_GAME_*，默认 false）

[debug]
verbose_log = false            # 开启后在 MelonLoader/Latest.log 输出详细调试诊断
```

---

## 从源码编译

本项目刻意保持 **C# 5 语法兼容**，无论是否安装 .NET SDK / Visual Studio 均可直接编译。

### 方式一：使用 PowerShell 脚本（仅需 Windows 自带 .NET Framework 4.x `csc.exe`）

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -GameDir "F:\Path\To\Sinmai_1.70"
```

或者分别指定 `MelonLoader\net35` 与 `Sinmai_Data\Managed` 目录：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 `
  -MelonDir "F:\Path\To\Sinmai_1.70\MelonLoader\net35" `
  -ManagedDir "F:\Path\To\Sinmai_1.70\Sinmai_Data\Managed"
```

### 方式二：使用 .NET SDK / MSBuild / Visual Studio

```powershell
dotnet build MaiMaiUIThemeSwitcher.csproj -c Release -p:GameDir="F:\Path\To\Sinmai_1.70"
```

编译产物输出至 `bin\Release\MaiMaiUIThemeSwitcher.dll`。

---

## 项目结构

```text
MaiMaiUIThemeSwitcher/
├── MaiMaiUIThemeSwitcherMod.cs     # MelonMod 入口与生命周期注册
├── MaiMaiUIThemeSwitcher.csproj    # SDK 风格项目文件
├── build.ps1                       # 零 SDK 依赖的 Windows csc.exe 一键编译脚本
├── UIThemeSwitcher.toml            # 默认配置文件模板
├── Config/
│   └── TomlConfig.cs               # 零外部依赖 TOML 解析器与默认模板生成
├── Assets/
│   ├── UnityAssetsReader.cs        # Unity 2018.4 (Format 17) 原生资产索引与 .resS 流式读取
│   ├── ThemeAssetPack.cs           # 差异对比、按需 GPU Texture2D/Sprite 构建与宽高比保护
│   └── VisualBundleBuilder.cs      # 运行时 UnityFS v6 AssetBundle 合成器（2D/3D/Clip/Shader 本地化）
├── Runtime/
│   ├── ThemeController.cs          # 会话状态机、前缀阻断资源路由与无损恢复调度
│   ├── BackgroundSwapper.cs        # 主/副动态背景、3D 层位重映射、转场、结算与载入动画替换
│   ├── VisualPrefabHydrator.cs     # 托管组件字段水合兜底器
│   ├── UiSwapper.cs                # UI 组件层级替换与常驻缓存快照恢复
│   └── AudioSwapper.cs             # CRI Atom 独立槽位加载、Cue 名称映射与播放路由
└── Patches/
    └── GameHooks.cs                # Harmony 补丁集合（生命周期、资源、转场、结算、音频）
```

---

## 免责声明

- 本项目仅供技术学习与研究用途，与 SEGA Corporation 无任何关联。
- 本仓库不包含任何受版权保护的游戏资产、音频或专有二进制文件。
