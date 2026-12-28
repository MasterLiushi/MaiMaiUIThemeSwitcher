using System;
using System.Collections.Generic;
using System.IO;
using MaiMaiUIThemeSwitcher.Assets;
using MaiMaiUIThemeSwitcher.Config;
using Monitor;
using UnityEngine;

namespace MaiMaiUIThemeSwitcher.Runtime
{
    /// <summary>
    /// Coordinates the TOML config, base 1.70 ResourceIndex, selected external ThemeAssetPack,
    /// active session state (inactive on Advertise/Entry waiting, active after card/guest join),
    /// and lossless restoration when returning to AdvertiseProcess.
    /// </summary>
    public static class ThemeController
    {
        public static bool IsActive { get; private set; }
        public static ModConfig Config { get; private set; }
        public static ThemeAssetPack ActivePack { get; private set; }
        public static VisualThemeBundle ActiveVisualBundle { get; private set; }

        private static string _gameRootDir;
        private static string _baseDataDir;
        private static string _configPath;
        private static ResourceIndex _baseIndex;
        private static string _loadedThemeKey;

        // Snapshot of persistent objects (CommonMonitor, ButtonControllerBase, CommonPrefab, GameNoteImageContainer)
        private static readonly RestoreSnapshot _persistentSnapshot = new RestoreSnapshot();

        // Guard against re-entrant hooks while swapping
        internal static bool SuppressHooks;

        private static Action<string> _logInfo;
        private static Action<string> _logWarn;
        private static Action<string> _logError;

        public static void Initialize(string gameRootDir, string baseDataDir, Action<string> logInfo, Action<string> logWarn, Action<string> logError)
        {
            _gameRootDir = gameRootDir;
            _baseDataDir = baseDataDir;
            _logInfo = logInfo;
            _logWarn = logWarn;
            _logError = logError;

            _configPath = Path.Combine(_gameRootDir, ModConfig.DefaultFileName);
            Config = ModConfig.LoadOrCreate(_configPath, _logWarn);

            // Ensure default themes directory exists for user convenience
            string themesRoot = ResolveThemesRootDir();
            try
            {
                if (!Directory.Exists(themesRoot))
                    Directory.CreateDirectory(themesRoot);
            }
            catch { }

            LogInfo(string.Format("Loaded config from {0} | enabled={1}, selected_theme='{2}', themes_dir='{3}'",
                _configPath, Config.Enabled, Config.SelectedTheme, themesRoot));

            // Load base 1.70 index for fast identical-texture diffing
            if (Config.SkipIdenticalTextures)
                EnsureBaseIndexLoaded();

            // Pre-index configured theme metadata only (defer UnityFS AssetBundle load until game/Entry is ready!)
            if (Config.Enabled && IsValidThemeSelection(Config.SelectedTheme))
                EnsureThemePackLoaded(Config.SelectedTheme, loadVisualBundleNow: false);
        }

        private static string ResolveThemesRootDir()
        {
            string dir = Config != null && !string.IsNullOrEmpty(Config.ThemesDir) ? Config.ThemesDir : "UIThemes";
            return Path.IsPathRooted(dir) ? dir : Path.Combine(_gameRootDir, dir);
        }

        private static bool IsValidThemeSelection(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName)) return false;
            string t = themeName.Trim();
            return !string.Equals(t, "Default", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(t, "None", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(t, "Off", StringComparison.OrdinalIgnoreCase);
        }

        private static void EnsureBaseIndexLoaded()
        {
            if (_baseIndex != null) return;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _baseIndex = UnityAssetsReader.LoadIndex(_baseDataDir);
                sw.Stop();
                LogInfo(string.Format("Indexed base game assets ({0}) in {1}ms: {2} textures, {3} sprites.",
                    _baseDataDir, sw.ElapsedMilliseconds, _baseIndex.TexturesById.Count, _baseIndex.SpritesById.Count));
            }
            catch (Exception ex)
            {
                LogWarn("Could not index base Sinmai_Data (will disable identical-texture skip): " + ex.Message);
                _baseIndex = null;
            }
        }

        private static bool EnsureThemePackLoaded(string themeName, bool loadVisualBundleNow)
        {
            if (!IsValidThemeSelection(themeName))
            {
                UnloadCurrentPack();
                return false;
            }

            string themesRoot = ResolveThemesRootDir();
            string themeFolder = Path.IsPathRooted(themeName) ? themeName : Path.Combine(themesRoot, themeName);
            string cacheKey = themeFolder.ToLowerInvariant() + "|" + (Config.SkipIdenticalTextures ? "diff" : "full");

            bool packAlreadyLoaded = ActivePack != null && string.Equals(_loadedThemeKey, cacheKey, StringComparison.Ordinal);
            if (!packAlreadyLoaded)
            {
                UnloadCurrentPack();

                if (!Directory.Exists(themeFolder))
                {
                    LogWarn(string.Format("Selected UI theme folder does not exist: {0} (falling back to 1.70 Default UI).", themeFolder));
                    return false;
                }

                try
                {
                    if (Config.SkipIdenticalTextures)
                        EnsureBaseIndexLoaded();

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var themeIndex = UnityAssetsReader.LoadIndex(themeFolder);
                    ActivePack = new ThemeAssetPack(themeName, themeFolder, themeIndex, _baseIndex, Config, _logInfo, _logWarn);
                    _loadedThemeKey = cacheKey;
                    sw.Stop();

                    var st = ActivePack.Stats;
                    LogInfo(string.Format(
                        "Indexed theme '{0}' in {1}ms: changed={2} textures / {3} sprites, skippedIdentical={4}, base1.70OnlyFallback={5}.",
                        themeName, sw.ElapsedMilliseconds, st.ChangedTextures, st.ChangedSprites, st.IdenticalSkippedTextures, st.BaseOnlyFallbackTextures));
                }
                catch (Exception ex)
                {
                    LogError(string.Format("Failed to load UI theme '{0}' from '{1}': {2}", themeName, themeFolder, ex));
                    ActivePack = null;
                    _loadedThemeKey = null;
                    return false;
                }
            }

            // Synthesize / load native UnityFS AssetBundle once Unity & AssetManager are running
            if (loadVisualBundleNow && ActiveVisualBundle == null && (Config.ReplaceAnimatedBackgrounds || Config.ReplaceChangeScreen))
            {
                try
                {
                    var extraDirs = CollectRuntimeAssetBundleDirs();
                    ActiveVisualBundle = VisualThemeBundle.Load(themeName, themeFolder, _baseDataDir, ActivePack, extraDirs, _logInfo, _logWarn);
                }
                catch (Exception ex)
                {
                    LogWarn("Visual AssetBundle synthesis/load failed (continuing with Sprite/Texture routing): " + ex.Message);
                    ActiveVisualBundle = null;
                }
            }

            return ActivePack != null;
        }

        private static List<string> CollectRuntimeAssetBundleDirs()
        {
            var dirs = new List<string>();
            try
            {
                var am = AssetManager.Instance();
                if (am != null)
                {
                    var abmField = typeof(AssetManager).GetField("assetBundleManager", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                    var abm = abmField != null ? abmField.GetValue(am) : null;
                    if (abm != null)
                    {
                        var dirField = abm.GetType().GetField("directoryPath", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                        var dirVal = dirField != null ? dirField.GetValue(abm) as string : null;
                        if (!string.IsNullOrEmpty(dirVal) && Directory.Exists(dirVal))
                            dirs.Add(dirVal);
                    }
                }
            }
            catch { }

            try
            {
                var optMgr = MAI2.Util.Singleton<Manager.OptionDataManager>.Instance;
                if (optMgr != null)
                {
                    var m = optMgr.GetType().GetMethod("GetOptionDirs", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    var res = m != null ? m.Invoke(optMgr, null) as System.Collections.IEnumerable : null;
                    if (res != null)
                    {
                        foreach (var item in res)
                        {
                            var s = item as string;
                            if (!string.IsNullOrEmpty(s) && Directory.Exists(s))
                                dirs.Add(s);
                        }
                    }
                }
            }
            catch { }

            return dirs;
        }

        private static void UnloadCurrentPack()
        {
            if (ActiveVisualBundle != null)
            {
                ActiveVisualBundle.Dispose();
                ActiveVisualBundle = null;
            }
            if (ActivePack != null)
            {
                ActivePack.Dispose();
                ActivePack = null;
                _loadedThemeKey = null;
            }
        }

        /// <summary>
        /// Called when a player confirms card scan or guest login in EntryProcess.
        /// Hot-reloads TOML (if enabled), activates the chosen theme, and swaps persistent UI.
        /// </summary>
        public static void OnPlayerEntered(string triggerSource)
        {
            if (IsActive)
                return; // Already active for this session (e.g. 2P joining after 1P)

            if (Config == null)
                return;

            if (Config.HotReloadOnEntry)
            {
                try
                {
                    Config = ModConfig.LoadOrCreate(_configPath, _logWarn);
                }
                catch (Exception ex)
                {
                    LogWarn("TOML hot-reload failed, keeping previous config: " + ex.Message);
                }
            }

            if (!Config.Enabled || !IsValidThemeSelection(Config.SelectedTheme))
            {
                if (Config.VerboseLog)
                    LogInfo(string.Format("Entry trigger ({0}): theme switching disabled or Default selected.", triggerSource));
                return;
            }

            if (!EnsureThemePackLoaded(Config.SelectedTheme, loadVisualBundleNow: true) || ActivePack == null)
                return;

            IsActive = true;
            LogInfo(string.Format("[UI Theme ON] Triggered by {0} -> switching to '{1}'.", triggerSource, ActivePack.ThemeName));

            SuppressHooks = true;
            try
            {
                int totalPersistentSwapped = 0;

                if (Config.ReplaceAnimatedBackgrounds)
                {
                    if (ActiveVisualBundle != null)
                        totalPersistentSwapped += ActiveVisualBundle.ApplyAnimatedBackgrounds(_persistentSnapshot, _logInfo, _logWarn);
                    else
                        LogWarn("ActiveVisualBundle is null; animated MainBG/SubBG will remain 1.70 default (check earlier logs).");
                }

                if (Config.ReplaceCommonMonitor)
                {
                    var commonMonitors = UnityEngine.Object.FindObjectsOfType<CommonMonitor>();
                    if (commonMonitors != null)
                    {
                        for (int i = 0; i < commonMonitors.Length; i++)
                        {
                            if (commonMonitors[i] != null)
                                totalPersistentSwapped += UiSwapper.ApplyToHierarchy(commonMonitors[i].gameObject, ActivePack, "process/common/", _persistentSnapshot);
                        }
                    }
                }

                if (Config.ReplaceFlatButtons)
                {
                    totalPersistentSwapped += UiSwapper.SwapStaticButtonCaches(ActivePack, _persistentSnapshot);
                }

                totalPersistentSwapped += UiSwapper.SwapCommonPrefabCaches(ActivePack, _persistentSnapshot);

                if (Config.ReplaceGameNotes)
                {
                    totalPersistentSwapped += UiSwapper.SwapGameNoteCaches(ActivePack, _persistentSnapshot);
                }

                // Synchronize theme audio (Mai2Cue.acb + Mai2Cue.awb) with UI switch!
                if (Config.ReplaceAudio)
                {
                    AudioSwapper.Activate(ActivePack.ThemeName, ActivePack.ThemeFolder, Config, _logInfo, _logWarn);
                }

                if (Config.VerboseLog)
                    LogInfo(string.Format("Swapped {0} persistent UI elements (snapshot entries: {1}).", totalPersistentSwapped, _persistentSnapshot.Count));
            }
            catch (Exception ex)
            {
                LogError("Error while swapping persistent UI on Entry: " + ex);
            }
            finally
            {
                SuppressHooks = false;
            }
        }

        /// <summary>
        /// Called when AdvertiseProcess starts (returning to main/attract screen).
        /// Restores all persistent objects cleanly to 1.70 default UI and deactivates theme hooks.
        /// </summary>
        public static void OnReturnToAdvertise()
        {
            if (!IsActive && _persistentSnapshot.Count == 0)
                return;

            SuppressHooks = true;
            try
            {
                AudioSwapper.Deactivate(_logInfo, _logWarn);
                int restored = _persistentSnapshot.Count;
                _persistentSnapshot.RestoreAll();
                UiSwapper.ClearLayoutTracking();
                IsActive = false;
                LogInfo(string.Format("[UI Theme OFF] Returned to AdvertiseProcess -> restored {0} persistent UI references to 1.70 default.", restored));
            }
            catch (Exception ex)
            {
                LogError("Error while restoring persistent UI on Advertise: " + ex);
                IsActive = false;
            }
            finally
            {
                SuppressHooks = false;
            }
        }

        public static string InferContextPrefixFromProcess(object processInstance)
        {
            if (processInstance == null) return null;
            string name = processInstance.GetType().Name;
            if (name.EndsWith("Process", StringComparison.Ordinal))
                name = name.Substring(0, name.Length - "Process".Length);

            // Map known Sinmai Process class names whose folder name slightly differs
            string lower = name.ToLowerInvariant();
            if (lower == "regional select" || lower == "regionalselect") return "process/regionselect/";
            if (lower == "courseselect" || lower == "courseresult") return "process/course/";
            if (lower == "fade" || lower == "blackoutfade") return "process/changescreen/";
            if (lower == "festaplayresult" || lower == "festafinalresult") return "process/festaresult/";

            return "process/" + lower + "/";
        }

        public static bool IsExcludedProcess(object processInstance)
        {
            if (processInstance == null) return false;
            string name = processInstance.GetType().Name;
            return name == "AdvertiseProcess" ||
                   name == "AdvertiseCommercialProcess" ||
                   name == "AdvDemoProcess" ||
                   name == "PowerOnProcess" ||
                   name == "StartupProcess" ||
                   name == "WarningProcess";
        }

        /// <summary>
        /// Prefix-blocking router: intercepts Resources.Load BEFORE 1.70 loads anything.
        /// Returns non-null to BLOCK 1.70's load and serve the target version's native asset directly;
        /// returns null to let 1.70 load its own new-version-only / unchanged asset.
        /// </summary>
        public static UnityEngine.Object TryBlockAndResolveResource(string path, Type requestedType)
        {
            if (!IsActive || SuppressHooks || ActivePack == null || string.IsNullOrEmpty(path))
                return null;

            SuppressHooks = true;
            try
            {
                string normPath = ThemeAssetPack.NormalizeResourcePath(path);
                if (ActivePack.IsPathExcluded(normPath))
                    return null;

                // 1. Block & directly serve native animated ChangeScreen prefabs from synthesized UnityFS bundle
                if (Config != null && Config.ReplaceChangeScreen && ActiveVisualBundle != null &&
                    (requestedType == null || requestedType == typeof(GameObject) || requestedType == typeof(UnityEngine.Object)))
                {
                    GameObject themedPrefab = ActiveVisualBundle.TryGetChangeScreenPrefab(normPath);
                    if (themedPrefab != null)
                    {
                        bool skipForFesta = false;
                        if (normPath == VisualBundleBuilder.PathChangeScreenSub)
                        {
                            try
                            {
                                var fm = MAI2.Util.Singleton<Manager.FestaManager>.Instance;
                                if (fm != null && fm.IsFestaAppearance())
                                    skipForFesta = true;
                            }
                            catch { }
                        }

                        if (!skipForFesta)
                        {
                            if (Config.VerboseLog)
                                LogInfo(string.Format("[PrefixBlock<GameObject>] {0} -> native themed prefab '{1}'", path, themedPrefab.name));
                            return themedPrefab;
                        }
                    }
                }

                // 2. Block & directly serve native Sprite from target version
                if (requestedType == typeof(Sprite))
                {
                    Sprite rep = ActivePack.TryGetSpriteByPath(normPath, null);
                    if (rep != null)
                    {
                        if (Config.VerboseLog)
                            LogInfo(string.Format("[PrefixBlock<Sprite>] {0} -> native themed '{1}'", path, rep.name));
                        return rep;
                    }
                    return null;
                }

                // 3. Block & directly serve native Texture2D from target version
                if (requestedType == typeof(Texture2D))
                {
                    Texture2D rep = ActivePack.TryGetTextureByPath(normPath);
                    if (rep != null)
                    {
                        if (Config.VerboseLog)
                            LogInfo(string.Format("[PrefixBlock<Texture2D>] {0} -> native themed '{1}'", path, rep.name));
                        return rep;
                    }
                    return null;
                }
            }
            finally
            {
                SuppressHooks = false;
            }

            return null;
        }

        public static bool IsAlreadyThemedObject(UnityEngine.Object obj)
        {
            if (obj == null) return false;
            if (ActivePack != null && ActivePack.IsOwnedObject(obj)) return true;
            if (ActiveVisualBundle != null)
            {
                if (obj == ActiveVisualBundle.MainBgPrefab ||
                    obj == ActiveVisualBundle.SubBgPrefab ||
                    obj == ActiveVisualBundle.ChangeScreenMainPrefab ||
                    obj == ActiveVisualBundle.ChangeScreenAltPrefab ||
                    obj == ActiveVisualBundle.ChangeScreenSplashPrefab ||
                    obj == ActiveVisualBundle.ChangeScreenSubPrefab ||
                    obj == ActiveVisualBundle.ResultBgPrefab)
                    return true;
            }
            return false;
        }

        public static UnityEngine.Object TryResolveResource(string path, Type requestedType, UnityEngine.Object originalResult)
        {
            if (!IsActive || SuppressHooks || ActivePack == null || originalResult == null || string.IsNullOrEmpty(path))
                return null;
            if (IsAlreadyThemedObject(originalResult))
                return null;

            SuppressHooks = true;
            try
            {
                // Intercept animated ChangeScreen transition prefabs from synthesized UnityFS bundle
                if (Config != null && Config.ReplaceChangeScreen && ActiveVisualBundle != null && originalResult is GameObject)
                {
                    string normPath = ThemeAssetPack.NormalizeResourcePath(path);
                    GameObject themedPrefab = ActiveVisualBundle.TryGetChangeScreenPrefab(normPath);
                    if (themedPrefab != null)
                    {
                        // Guard against 1.70 Festa FadeProcess calling MultipleImage.ChangeSprite(2) on 1.30 Sub_ChangeScreen
                        bool skipForFesta = false;
                        if (normPath == VisualBundleBuilder.PathChangeScreenSub)
                        {
                            try
                            {
                                var fm = MAI2.Util.Singleton<Manager.FestaManager>.Instance;
                                if (fm != null && fm.IsFestaAppearance())
                                    skipForFesta = true;
                            }
                            catch { }
                        }

                        if (!skipForFesta)
                        {
                            if (Config.VerboseLog)
                                LogInfo(string.Format("[Resources.Load<GameObject>] {0} -> themed animated prefab '{1}'", path, themedPrefab.name));
                            return themedPrefab;
                        }
                    }
                }

                Sprite origSp = originalResult as Sprite;
                if (origSp != null)
                {
                    Sprite rep = ActivePack.TryGetSpriteByPath(path, origSp.name);
                    if (rep == null)
                        rep = ActivePack.TryGetSpriteForExisting(origSp, ExtractDirectoryPrefix(path));
                    if (rep != null && Config.VerboseLog)
                        LogInfo(string.Format("[Resources.Load<Sprite>] {0} -> themed '{1}'", path, rep.name));
                    return rep;
                }

                Texture2D origTex = originalResult as Texture2D;
                if (origTex != null)
                {
                    Texture2D rep = ActivePack.TryGetTextureByPath(path);
                    if (rep == null)
                        rep = ActivePack.TryGetTextureForExisting(origTex, ExtractDirectoryPrefix(path));
                    if (rep != null && Config.VerboseLog)
                        LogInfo(string.Format("[Resources.Load<Texture2D>] {0} -> themed '{1}'", path, rep.name));
                    return rep;
                }
            }
            finally
            {
                SuppressHooks = false;
            }

            return null;
        }

        public static void TryPatchResourceArray(string path, UnityEngine.Object[] results)
        {
            if (!IsActive || SuppressHooks || ActivePack == null || results == null || results.Length == 0)
                return;

            string dirPrefix = ExtractDirectoryPrefix(path);
            string normPath = ThemeAssetPack.NormalizeResourcePath(path);
            if (ActivePack.IsPathExcluded(normPath))
                return;

            SuppressHooks = true;
            try
            {
                for (int i = 0; i < results.Length; i++)
                {
                    var obj = results[i];
                    Sprite sp = obj as Sprite;
                    if (sp != null)
                    {
                        Sprite rep = ActivePack.TryGetSpriteByPath(normPath, sp.name);
                        if (rep == null)
                            rep = ActivePack.TryGetSpriteForExisting(sp, dirPrefix);
                        if (rep != null)
                            results[i] = rep;
                    }
                    else
                    {
                        Texture2D tex = obj as Texture2D;
                        if (tex != null)
                        {
                            Texture2D rep = ActivePack.TryGetTextureForExisting(tex, dirPrefix);
                            if (rep != null)
                                results[i] = rep;
                        }
                    }
                }
            }
            finally
            {
                SuppressHooks = false;
            }
        }

        public static void TrySwapInstantiatedGameObject(GameObject instance, string contextPrefix)
        {
            if (!IsActive || SuppressHooks || ActivePack == null || instance == null)
                return;

            SuppressHooks = true;
            try
            {
                // If this is a live instance of our themed ChangeScreen_01 / ChangeScreen_02 / Sub_ChangeScreen,
                // hydrate its managed MonoBehaviour fields directly (if needed) and skip 1.70 sprite swapping!
                if (ActiveVisualBundle != null && ActiveVisualBundle.HydrateIfVisualInstance(instance, _logInfo, _logWarn))
                    return;

                int count = UiSwapper.ApplyToHierarchy(instance, ActivePack, contextPrefix, null);
                if (count > 0 && Config.VerboseLog)
                    LogInfo(string.Format("[HierarchySwap] '{0}' (ctx={1}) swapped {2} components.", instance.name, contextPrefix ?? "auto", count));
            }
            finally
            {
                SuppressHooks = false;
            }
        }

        public static void OnSubBgViewAnim(SubBGController controller, bool playing)
        {
            if (!IsActive || ActiveVisualBundle == null) return;
            ActiveVisualBundle.SetSubBgAnimSpeed(controller, playing);
        }

        public static void OnResultSetStartData(Monitor.ResultMonitor monitor, ref Animator clearRankOriginal)
        {
            if (!IsActive || ActiveVisualBundle == null) return;
            ActiveVisualBundle.OnResultSetStartData(monitor, ref clearRankOriginal, _logInfo, _logWarn);
        }

        public static void OnResultInterpretation(ResultTimelineManager manager)
        {
            if (!IsActive || ActiveVisualBundle == null) return;
            ActiveVisualBundle.OnResultInterpretation(manager, _logInfo, _logWarn);
        }

        public static void OnResultRelease()
        {
            if (ActiveVisualBundle == null) return;
            ActiveVisualBundle.OnResultRelease(_logWarn);
        }

        public static void OnTrackStartInitialize(Monitor.TrackStartMonitor monitor, bool isActive)
        {
            if (!IsActive || ActiveVisualBundle == null) return;
            ActiveVisualBundle.OnTrackStartInitialize(monitor, isActive, _logInfo, _logWarn);
        }

        public static void OnTrackStartRelease()
        {
            if (ActiveVisualBundle == null) return;
            ActiveVisualBundle.OnTrackStartRelease();
        }

        public static void OnSoundPlay(Manager.SoundCtrl instance, ref Manager.SoundCtrl.PlaySetting setting)
        {
            if (!IsActive) return;
            AudioSwapper.RoutePlay(instance, ref setting, Config != null && Config.VerboseLog, _logInfo);
        }

        public static void OnSoundTerminate()
        {
            AudioSwapper.Deactivate(_logInfo, _logWarn);
        }

        private static void LogInfo(string msg) { if (_logInfo != null) _logInfo(msg); }
        private static void LogWarn(string msg) { if (_logWarn != null) _logWarn(msg); }
        private static void LogError(string msg) { if (_logError != null) _logError(msg); }

        private static string ExtractDirectoryPrefix(string path)
        {
            string norm = ThemeAssetPack.NormalizeResourcePath(path);
            int slash = norm.LastIndexOf('/');
            return slash > 0 ? norm.Substring(0, slash + 1) : norm;
        }

        public static void Shutdown()
        {
            OnReturnToAdvertise();
            UnloadCurrentPack();
        }
    }
}
