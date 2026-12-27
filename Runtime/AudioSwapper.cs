using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Mai2.Mai2Cue;
using MaiMaiUIThemeSwitcher.Config;
using MAI2.Util;
using Manager;

namespace MaiMaiUIThemeSwitcher.Runtime
{
    /// <summary>
    /// Synchronizes CRI Atom audio hijacking with the UI theme session lifecycle:
    ///   - Startup / Advertise / Entry waiting: 100% native 1.70 Mai2Cue audio.
    ///   - OnPlayerEntered (card scan / guest join): loads UIThemes/<ThemeName>/Mai2Cue.acb + .awb
    ///     into a dedicated SoundCtrl bank slot (never overwriting Default / Music / Voice banks),
    ///     matches cues strictly by Cue Name (so 1.70-only cues seamlessly fall back to 1.70),
    ///     and immediately hands over currently playing BGM (e.g. BGM_ENTRY).
    ///   - OnReturnToAdvertise / SoundCtrl.Terminate: force-stops all themed players and cleanly
    ///     unloads the custom CRI Atom bank so 1.70 audio resumes with zero leaks.
    /// </summary>
    public static class AudioSwapper
    {
        // Dedicated SoundCtrl._acbs dictionary slot (far outside SoundManager.AcbID 0..6)
        private const int ThemeBankId = 0x4D5549;

        private static readonly MethodInfo GetCueSheetMethod =
            typeof(SoundCtrl).GetMethod("GetCueSheet", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly Dictionary<int, int> _cueIdMap = new Dictionary<int, int>();
        private static readonly HashSet<int> _mappedBgmHostIds = new HashSet<int>();
        private static readonly HashSet<int> _routedPlayers = new HashSet<int>();

        private static SoundCtrl _owner;
        private static CriAtomExAcb _bank;
        private static string _activeThemeName;
        private static bool _isActive;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferSize);

        private static int GetBgmPlayerId(int side)
        {
            return (int)SoundManager.PlayerID.Bgm + side * (int)SoundManager.PlayerID.Sound_Sepalate_Num;
        }

        private static CriAtomExAcb GetBank(SoundCtrl sound)
        {
            if (sound == null || GetCueSheetMethod == null) return null;
            return GetCueSheetMethod.Invoke(sound, new object[] { ThemeBankId }) as CriAtomExAcb;
        }

        public static void Activate(
            string themeName,
            string themeFolder,
            ModConfig config,
            Action<string> logInfo,
            Action<string> logWarn)
        {
            Deactivate(null, logWarn);

            if (config == null || !config.ReplaceAudio)
                return;
            if (!config.ReplaceBgm && !config.ReplaceJingle && !config.ReplaceUiSe && !config.ReplaceGameSe)
                return;
            if (string.IsNullOrEmpty(themeFolder))
                return;

            string acbPath = Path.Combine(themeFolder, "Mai2Cue.acb");
            string awbPath = Path.Combine(themeFolder, "Mai2Cue.awb");
            if (!File.Exists(acbPath) || !File.Exists(awbPath))
            {
                if (logInfo != null)
                    logInfo(string.Format("[Audio] '{0}' has no Mai2Cue.acb/awb pair in '{1}'; keeping 1.70 native audio.", themeName, themeFolder));
                return;
            }

            try
            {
                if (!SoundManager.IsInitialized())
                {
                    if (logWarn != null) logWarn("[Audio] SoundManager not initialized yet; skipping theme audio.");
                    return;
                }

                var sound = Singleton<SoundCtrl>.Instance;
                if (sound == null)
                {
                    if (logWarn != null) logWarn("[Audio] SoundCtrl singleton is null; skipping theme audio.");
                    return;
                }

                // Ensure slot is free before loading
                if (GetBank(sound) != null)
                {
                    try { sound.UnloadCueSheet(ThemeBankId); } catch { }
                }

                // SoundCtrl.LoadCueSheet expects path WITHOUT .acb/.awb extension
                string cueBasePath = Path.Combine(themeFolder, "Mai2Cue");
                bool loaded = sound.LoadCueSheet(ThemeBankId, cueBasePath);

                // Fallback for non-ASCII folder names (CRI Atom native loader can prefer 8.3 short paths on Windows)
                if (!loaded)
                {
                    string shortDir = TryGetShortDirPath(themeFolder);
                    if (!string.IsNullOrEmpty(shortDir) && !string.Equals(shortDir, themeFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        cueBasePath = Path.Combine(shortDir, "Mai2Cue");
                        loaded = sound.LoadCueSheet(ThemeBankId, cueBasePath);
                    }
                }

                if (!loaded)
                {
                    if (logWarn != null)
                        logWarn("[Audio] CRI Atom rejected Mai2Cue at: " + cueBasePath + " (keeping 1.70 native audio).");
                    return;
                }

                var bank = GetBank(sound);
                if (bank == null || !bank.isAvailable)
                {
                    try { sound.UnloadCueSheet(ThemeBankId); } catch { }
                    if (logWarn != null)
                        logWarn("[Audio] Loaded Mai2Cue bank is unavailable; keeping 1.70 native audio.");
                    return;
                }

                // Match 1.70 Cue enum -> theme Cue ID strictly by exact Cue Name!
                // Any 1.70-only cue (e.g. KaleidxScope, Festa) naturally remains unmapped and plays 1.70 native audio.
                _cueIdMap.Clear();
                _mappedBgmHostIds.Clear();

                int bgmCount = 0, jingleCount = 0, uiSeCount = 0, gameSeCount = 0;
                string[] allNames = Enum.GetNames(typeof(Cue));

                for (int i = 0; i < allNames.Length; i++)
                {
                    string name = allNames[i];
                    if (string.IsNullOrEmpty(name)) continue;

                    bool isBgm = name.StartsWith("BGM_", StringComparison.Ordinal);
                    bool isJingle = !isBgm && name.StartsWith("JINGLE_", StringComparison.Ordinal);
                    bool isGameSe = !isBgm && !isJingle && name.StartsWith("SE_GAME_", StringComparison.Ordinal);
                    bool isUiSe = !isBgm && !isJingle && !isGameSe && name.StartsWith("SE_", StringComparison.Ordinal);

                    if (isBgm && !config.ReplaceBgm) continue;
                    if (isJingle && !config.ReplaceJingle) continue;
                    if (isGameSe && !config.ReplaceGameSe) continue;
                    if (isUiSe && !config.ReplaceUiSe) continue;
                    if (!isBgm && !isJingle && !isGameSe && !isUiSe) continue;

                    if (!bank.Exists(name)) continue;

                    CriAtomEx.CueInfo info;
                    if (!bank.GetCueInfo(name, out info) || info.id < 0 || info.name != name)
                        continue;

                    int hostId = (int)(Cue)Enum.Parse(typeof(Cue), name);
                    _cueIdMap[hostId] = info.id;

                    if (isBgm)
                    {
                        _mappedBgmHostIds.Add(hostId);
                        bgmCount++;
                    }
                    else if (isJingle) jingleCount++;
                    else if (isGameSe) gameSeCount++;
                    else uiSeCount++;
                }

                if (_cueIdMap.Count == 0)
                {
                    try { sound.UnloadCueSheet(ThemeBankId); } catch { }
                    if (logWarn != null)
                        logWarn("[Audio] No matching cues found in '" + themeName + "' Mai2Cue.acb; keeping 1.70 native audio.");
                    return;
                }

                _owner = sound;
                _bank = bank;
                _activeThemeName = themeName;
                _isActive = true;

                if (logInfo != null)
                {
                    logInfo(string.Format(
                        "[Audio ON] Loaded '{0}' Mai2Cue: {1} BGMs, {2} Jingles, {3} UI SEs, {4} Game SEs (total={5}; 1.70-only cues fall back natively).",
                        themeName, bgmCount, jingleCount, uiSeCount, gameSeCount, _cueIdMap.Count));
                }

                // Immediately hand over currently playing Entry BGM (e.g. BGM_ENTRY) on both sides
                // because SoundManager.PlayBGM deduplicates by Cue ID, not bank!
                if (config.ReplaceBgm)
                {
                    for (int side = 0; side < 2; side++)
                    {
                        int bgmPlayer = GetBgmPlayerId(side);
                        int playingCue = SoundManager.PlayingCueBgm[side];
                        if (!_mappedBgmHostIds.Contains(playingCue)) continue;
                        if (bgmPlayer < 0 || bgmPlayer >= SoundManager.PlayingCueInfoList.Length) continue;
                        if (!SoundManager.PlayingCueInfoList[bgmPlayer].IsEmpty) continue;
                        if (!SoundManager.IsPlaying(SoundManager.PlayerID.Bgm, side)) continue;

                        SoundManager.PlayingCueInfoList[bgmPlayer] = new SoundManager.PlayCueInfo(
                            (int)SoundManager.AcbID.Default, bgmPlayer, playingCue, false, side, 0, -1f);
                    }
                }
            }
            catch (Exception ex)
            {
                if (logWarn != null)
                    logWarn("[Audio] Failed to activate theme audio for '" + themeName + "': " + ex);
                Deactivate(null, logWarn);
            }
        }

        /// <summary>
        /// Harmony Prefix on SoundCtrl.Play(SoundCtrl.PlaySetting).
        /// Reroutes mapped Default-bank cues to ThemeBankId using a fresh PlaySetting copy
        /// (never mutating SoundManager's shared reusable PlaySetting instance!).
        /// </summary>
        public static void RoutePlay(SoundCtrl instance, ref SoundCtrl.PlaySetting setting, bool verboseLog, Action<string> logInfo)
        {
            if (!_isActive || _owner == null || instance != _owner || setting == null)
                return;

            // If this player is about to play a different (non-themed) cue, clear its routed flag first
            _routedPlayers.Remove(setting.PlayerID);

            if (setting.AcbID != (int)SoundManager.AcbID.Default)
                return;
            if (_bank == null || !_bank.isAvailable)
                return;

            // Never touch test/error/music/attract-voice players
            if (setting.PlayerID == (int)SoundManager.PlayerID.Test ||
                setting.PlayerID == (int)SoundManager.PlayerID.Error ||
                setting.PlayerID == (int)SoundManager.PlayerID.Music ||
                setting.PlayerID == (int)SoundManager.PlayerID.SystemAdvVoice0 ||
                setting.PlayerID == (int)SoundManager.PlayerID.SystemAdvVoice1)
                return;

            int themeCueId;
            if (!_cueIdMap.TryGetValue(setting.CueIndex, out themeCueId))
                return;

            var orig = setting;
            setting = new SoundCtrl.PlaySetting
            {
                AcbID = ThemeBankId,
                CueIndex = themeCueId,
                PlayerID = orig.PlayerID,
                SpekerTarget = orig.SpekerTarget,
                Prepare = orig.Prepare,
                StartTime = orig.StartTime,
                Volume = orig.Volume,
                IsFader = orig.IsFader,
                FadeInTime = orig.FadeInTime,
                FadeOutTime = orig.FadeOutTime
            };

            _routedPlayers.Add(orig.PlayerID);

            if (verboseLog && logInfo != null && _mappedBgmHostIds.Contains(orig.CueIndex))
            {
                logInfo(string.Format("[Audio BGM] {0} -> '{1}' cue #{2} (player={3})",
                    (Cue)orig.CueIndex, _activeThemeName, themeCueId, orig.PlayerID));
            }
        }

        /// <summary>
        /// Cleanly stops every player currently using ThemeBankId and unloads the custom CRI Atom bank.
        /// Called on return to AdvertiseProcess and before SoundCtrl.Terminate.
        /// </summary>
        public static void Deactivate(Action<string> logInfo, Action<string> logWarn)
        {
            _isActive = false;

            var sound = _owner;
            var bank = _bank;
            string prevName = _activeThemeName;

            _owner = null;
            _bank = null;
            _activeThemeName = null;
            _cueIdMap.Clear();
            _mappedBgmHostIds.Clear();

            if (sound == null)
            {
                _routedPlayers.Clear();
                return;
            }

            try
            {
                // Force-stop every player currently playing from our bank BEFORE unloading the .awb!
                foreach (int pid in _routedPlayers)
                {
                    try { sound.Stop(pid, true); } catch { }
                }

                for (int side = 0; side < 2; side++)
                {
                    if (_routedPlayers.Contains(GetBgmPlayerId(side)))
                    {
                        try { SoundManager.StopBGM(side); } catch { }
                    }
                }

                _routedPlayers.Clear();

                if (GetBank(sound) == bank && bank != null)
                {
                    sound.UnloadCueSheet(ThemeBankId);
                }

                if (logInfo != null && !string.IsNullOrEmpty(prevName))
                    logInfo(string.Format("[Audio OFF] Unloaded '{0}' Mai2Cue -> restored 1.70 native audio.", prevName));
            }
            catch (Exception ex)
            {
                _routedPlayers.Clear();
                if (logWarn != null)
                    logWarn("[Audio] Cleanup warning: " + ex.Message);
            }
        }

        private static string TryGetShortDirPath(string dirPath)
        {
            try
            {
                var sb = new StringBuilder(512);
                int len = GetShortPathName(dirPath, sb, sb.Capacity);
                if (len > 0 && len < sb.Capacity)
                    return sb.ToString();
            }
            catch { }
            return null;
        }
    }
}
