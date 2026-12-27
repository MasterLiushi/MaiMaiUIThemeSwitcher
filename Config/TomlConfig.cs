using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MaiMaiUIThemeSwitcher.Config
{
    public sealed class ModConfig
    {
        // [general]
        public bool Enabled { get; set; }
        public string SelectedTheme { get; set; }
        public string ThemesDir { get; set; }
        public bool HotReloadOnEntry { get; set; }

        // [options]
        public bool SkipIdenticalTextures { get; set; }
        public bool SkipMismatchedAspectSprites { get; set; }
        public bool ReplaceAnimatedBackgrounds { get; set; }
        public bool ReplaceChangeScreen { get; set; }
        public bool ReplaceGameNotes { get; set; }
        public bool ReplaceFlatButtons { get; set; }
        public bool ReplaceCommonMonitor { get; set; }
        public List<string> ExcludePrefixes { get; set; }

        // [audio]
        public bool ReplaceAudio { get; set; }
        public bool ReplaceBgm { get; set; }
        public bool ReplaceJingle { get; set; }
        public bool ReplaceUiSe { get; set; }
        public bool ReplaceGameSe { get; set; }

        // [debug]
        public bool VerboseLog { get; set; }

        public ModConfig()
        {
            Enabled = true;
            SelectedTheme = "Default";
            ThemesDir = "UIThemes";
            HotReloadOnEntry = true;
            SkipIdenticalTextures = true;
            SkipMismatchedAspectSprites = true;
            ReplaceAnimatedBackgrounds = true;
            ReplaceChangeScreen = true;
            ReplaceGameNotes = false;
            ReplaceFlatButtons = true;
            ReplaceCommonMonitor = true;
            ReplaceAudio = true;
            ReplaceBgm = true;
            ReplaceJingle = true;
            ReplaceUiSe = true;
            ReplaceGameSe = false;
            ExcludePrefixes = new List<string>
            {
                "process/advertise/",
                "process/poweron/",
                "process/startup/",
                "process/warning/"
            };
            VerboseLog = false;
        }

        public const string DefaultFileName = "UIThemeSwitcher.toml";

        public static string GetDefaultTomlTemplate()
        {
            return
@"# MaiMai UI 主题切换器 局外配置文件 (MelonLoader Mod)
# 启动游戏时主界面（Advertise）保持本体 1.70 原样，
# 刷卡或选择游客确认加入游戏后自动切换为此处选定的版本 UI，局结束返回主界面自动还原。
# 修改保存本文件后，只要 hot_reload_on_entry = true，下次刷卡即可生效，无需重启游戏。

[general]
# 是否启用 UI 主题切换
enabled = true

# 当前要切换的主题文件夹名称（位于 themes_dir 目录下）
# 例如：""1.30（Festival"" 或 ""1.55（PrismPlus""
# 设为 ""Default"" 或 """" 表示不切换，保持本体 1.70 默认 UI
selected_theme = ""Default""

# 存放外挂版本 assets 的根目录（支持相对游戏目录路径或绝对路径）
# 每个版本子文件夹中需要包含以下 3 个 UI 文件（直接从对应版本 Sinmai_Data 复制即可）：
#   - globalgamemanagers
#   - resources.assets
#   - resources.assets.resS
# 如需同步切换该版本的 BGM / 音效，只需把对应版本的以下 2 个音频文件放入同一文件夹：
#   - Mai2Cue.acb
#   - Mai2Cue.awb
themes_dir = ""UIThemes""

# 每次玩家刷卡/游客加入游戏时自动重新读取本 TOML 配置（支持局外实时切换）
hot_reload_on_entry = true

[options]
# 是否自动跳过与本体 1.70 像素完全一致的贴图（强烈建议保持 true，节省 80%+ 显存与加载时间）
skip_identical_textures = true

# 是否自动跳过长宽比差异过大的旧版贴图（如 TRACK 栏 1.30 272x76 vs 1.70 260x52，防止文字与数字重叠错位）
skip_mismatched_aspect_sprites = true

# 是否自动构建并替换目标版本的完整动态主背景(UI_CMN_BG)与上屏动态背景(UI_CMN_SubBG)
replace_animated_backgrounds = true

# 是否自动构建并替换目标版本的过场转场幕布动画(ChangeScreen_01 / Sub_ChangeScreen)
replace_change_screen = true

# 是否替换游玩音符/判定贴图（GameNoteImageContainer）；设为 false 可保持 1.70 音符样式
replace_game_notes = false

# 是否替换常驻通用扁平按钮缓存（确认/取消/跳过/游客等）
replace_flat_buttons = true

# 是否替换常驻 CommonMonitor 界面（上屏玩家信息、曲目栏、Track 计数等）
replace_common_monitor = true

# 排除替换的资源路径前缀（小写，命中时始终保留本体 1.70 原版素材）
exclude_prefixes = [
    ""process/advertise/"",
    ""process/poweron/"",
    ""process/startup/"",
    ""process/warning/""
]

[audio]
# 是否同步劫持并切换音频（从对应版本目录读取 Mai2Cue.acb + Mai2Cue.awb；缺失时自动保持 1.70 原版音频）
# 仅在刷卡/游客进入游戏后生效，返回主界面自动卸载并还原 1.70 原版音频；1.70 新增曲目/模式音频自动回退原版
replace_audio = true

# 是否替换 BGM（进入选歌、结算、收藏品、跑图结算、段位等 BGM）
replace_bgm = true

# 是否替换过场/结算 Jingle（GameStart、NextTrack、MapGet、GameOver 等）
replace_jingle = true

# 是否替换菜单与界面音效（按键确认、切换、结算判定等 SE）
replace_ui_se = true

# 是否替换游玩打歌判定音效（SE_GAME_*）；默认 false 保持 1.70 打击手感
replace_game_se = false

[debug]
# 是否输出详细调试日志（命中/回退统计）
verbose_log = false
";
        }

        public static ModConfig LoadOrCreate(string filePath, Action<string> logWarning = null)
        {
            if (!File.Exists(filePath))
            {
                try
                {
                    var dir = Path.GetDirectoryName(filePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                    File.WriteAllText(filePath, GetDefaultTomlTemplate(), new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    if (logWarning != null) logWarning("Failed to write default TOML config: " + ex.Message);
                }
                return new ModConfig();
            }

            return ParseToml(File.ReadAllText(filePath, Encoding.UTF8), logWarning);
        }

        public static ModConfig ParseToml(string content, Action<string> logWarning = null)
        {
            var cfg = new ModConfig();
            var lines = content.Replace("\r\n", "\n").Split('\n');
            string currentSection = "";

            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripComment(lines[i]).Trim();
                if (string.IsNullOrEmpty(line))
                    continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    currentSection = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant();
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;

                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string rawVal = line.Substring(eq + 1).Trim();

                // Support multi-line array values: key = [ ... ]
                if (rawVal.StartsWith("[") && !IsBalancedArray(rawVal))
                {
                    var sb = new StringBuilder(rawVal);
                    while (i + 1 < lines.Length && !IsBalancedArray(sb.ToString()))
                    {
                        i++;
                        sb.Append(' ');
                        sb.Append(StripComment(lines[i]).Trim());
                    }
                    rawVal = sb.ToString();
                }

                try
                {
                    ApplyKeyValue(cfg, currentSection, key, rawVal);
                }
                catch (Exception ex)
                {
                    if (logWarning != null)
                        logWarning(string.Format("TOML parse warning at [{0}].{1}: {2}", currentSection, key, ex.Message));
                }
            }

            return cfg;
        }

        private static void ApplyKeyValue(ModConfig cfg, string section, string key, string rawVal)
        {
            string fullKey = string.IsNullOrEmpty(section) ? key : (section + "." + key);
            switch (fullKey)
            {
                case "general.enabled":
                case "enabled":
                    cfg.Enabled = ParseBool(rawVal);
                    break;
                case "general.selected_theme":
                case "selected_theme":
                    cfg.SelectedTheme = ParseString(rawVal);
                    break;
                case "general.themes_dir":
                case "themes_dir":
                    cfg.ThemesDir = ParseString(rawVal);
                    break;
                case "general.hot_reload_on_entry":
                case "hot_reload_on_entry":
                    cfg.HotReloadOnEntry = ParseBool(rawVal);
                    break;
                case "options.skip_identical_textures":
                case "skip_identical_textures":
                    cfg.SkipIdenticalTextures = ParseBool(rawVal);
                    break;
                case "options.skip_mismatched_aspect_sprites":
                case "skip_mismatched_aspect_sprites":
                    cfg.SkipMismatchedAspectSprites = ParseBool(rawVal);
                    break;
                case "options.replace_animated_backgrounds":
                case "replace_animated_backgrounds":
                    cfg.ReplaceAnimatedBackgrounds = ParseBool(rawVal);
                    break;
                case "options.replace_change_screen":
                case "replace_change_screen":
                    cfg.ReplaceChangeScreen = ParseBool(rawVal);
                    break;
                case "options.replace_game_notes":
                case "replace_game_notes":
                    cfg.ReplaceGameNotes = ParseBool(rawVal);
                    break;
                case "options.replace_flat_buttons":
                case "replace_flat_buttons":
                    cfg.ReplaceFlatButtons = ParseBool(rawVal);
                    break;
                case "options.replace_common_monitor":
                case "replace_common_monitor":
                    cfg.ReplaceCommonMonitor = ParseBool(rawVal);
                    break;
                case "options.exclude_prefixes":
                case "exclude_prefixes":
                    cfg.ExcludePrefixes = ParseStringArray(rawVal);
                    break;
                case "audio.replace_audio":
                case "options.replace_audio":
                case "replace_audio":
                    cfg.ReplaceAudio = ParseBool(rawVal);
                    break;
                case "audio.replace_bgm":
                case "options.replace_bgm":
                case "replace_bgm":
                    cfg.ReplaceBgm = ParseBool(rawVal);
                    break;
                case "audio.replace_jingle":
                case "options.replace_jingle":
                case "replace_jingle":
                    cfg.ReplaceJingle = ParseBool(rawVal);
                    break;
                case "audio.replace_ui_se":
                case "options.replace_ui_se":
                case "replace_ui_se":
                    cfg.ReplaceUiSe = ParseBool(rawVal);
                    break;
                case "audio.replace_game_se":
                case "options.replace_game_se":
                case "replace_game_se":
                    cfg.ReplaceGameSe = ParseBool(rawVal);
                    break;
                case "debug.verbose_log":
                case "verbose_log":
                    cfg.VerboseLog = ParseBool(rawVal);
                    break;
            }
        }

        private static string StripComment(string line)
        {
            bool inDouble = false;
            bool inSingle = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '\\' && inDouble)
                {
                    i++;
                    continue;
                }
                if (c == '"' && !inSingle) inDouble = !inDouble;
                else if (c == '\'' && !inDouble) inSingle = !inSingle;
                else if (c == '#' && !inDouble && !inSingle)
                    return line.Substring(0, i);
            }
            return line;
        }

        private static bool IsBalancedArray(string s)
        {
            bool inDouble = false;
            bool inSingle = false;
            int depth = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && inDouble) { i++; continue; }
                if (c == '"' && !inSingle) inDouble = !inDouble;
                else if (c == '\'' && !inDouble) inSingle = !inSingle;
                else if (!inDouble && !inSingle)
                {
                    if (c == '[') depth++;
                    else if (c == ']') depth--;
                }
            }
            return depth <= 0;
        }

        private static bool ParseBool(string raw)
        {
            string s = raw.Trim().ToLowerInvariant();
            if (s == "true" || s == "1") return true;
            if (s == "false" || s == "0") return false;
            throw new FormatException("Invalid boolean: " + raw);
        }

        private static string ParseString(string raw)
        {
            string s = raw.Trim();
            if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'')
                return s.Substring(1, s.Length - 2);

            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                var sb = new StringBuilder(s.Length - 2);
                for (int i = 1; i < s.Length - 1; i++)
                {
                    char c = s[i];
                    if (c == '\\' && i + 1 < s.Length - 1)
                    {
                        char n = s[++i];
                        switch (n)
                        {
                            case '\\': sb.Append('\\'); break;
                            case '"': sb.Append('"'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            default: sb.Append(n); break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            return s;
        }

        private static List<string> ParseStringArray(string raw)
        {
            var list = new List<string>();
            string s = raw.Trim();
            if (!s.StartsWith("[") || !s.EndsWith("]"))
                return list;

            string inner = s.Substring(1, s.Length - 2);
            bool inDouble = false;
            bool inSingle = false;
            int start = 0;

            for (int i = 0; i <= inner.Length; i++)
            {
                bool end = (i == inner.Length);
                char c = end ? ',' : inner[i];
                if (!end && c == '\\' && inDouble) { i++; continue; }
                if (!end && c == '"' && !inSingle) inDouble = !inDouble;
                else if (!end && c == '\'' && !inDouble) inSingle = !inSingle;
                else if (end || (c == ',' && !inDouble && !inSingle))
                {
                    string item = inner.Substring(start, i - start).Trim();
                    if (!string.IsNullOrEmpty(item))
                        list.Add(ParseString(item).Replace('\\', '/').ToLowerInvariant());
                    start = i + 1;
                }
            }

            return list;
        }
    }
}
