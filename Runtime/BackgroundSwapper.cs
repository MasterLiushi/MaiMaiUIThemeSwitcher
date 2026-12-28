using System;
using System.Collections.Generic;
using System.Reflection;
using MaiMaiUIThemeSwitcher.Assets;
using Manager;
using Monitor;
using UI;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using UnityEngine.UI;

namespace MaiMaiUIThemeSwitcher.Runtime
{
    /// <summary>
    /// Loads the synthesized UnityFS visual AssetBundle for the selected theme (1.30, 1.55, or future)
    /// and handles lossless live swapping, masking, animation wiring, and restoration of:
    ///   - CommonMonitor._backgroundController (UI_CMN_BG + RectMask2D clipping + BPM animator)
    ///   - CommonMonitor._subBGController (UI_CMN_SubBG mounted inside 1080x452 masked BG canvas + gameplay pause/resume)
    ///   - ChangeScreen_01 / ChangeScreen_02 / Sub_ChangeScreen (animated screen transition curtains)
    ///   - ResultMonitor UI_Background + 14 ClearRank prefabs (D..SSSp) + ResultTimelineManager clips
    ///   - TrackStartMonitor scrolling town landscape (UI_CMN_TrackStart_MugenMap + BG_Loop clip)
    /// </summary>
    public sealed class VisualThemeBundle : IDisposable
    {
        public string ThemeName { get; private set; }
        public AssetBundle Bundle { get; private set; }
        public GameObject MainBgPrefab { get; private set; }
        public GameObject SubBgPrefab { get; private set; }
        public GameObject ChangeScreenMainPrefab { get; private set; }
        public GameObject ChangeScreenAltPrefab { get; private set; }
        public GameObject ChangeScreenSplashPrefab { get; private set; }
        public GameObject ChangeScreenSubPrefab { get; private set; }
        public GameObject ResultBgPrefab { get; private set; }
        public Sprite TrackStartTownSprite { get; private set; }
        public AnimationClip TrackStartScrollClip { get; private set; }
        public int DetectedVersionCode { get; private set; }
        public bool IsPlusVersion { get; private set; }
        public VisualHydratePlanSet HydratePlans { get; private set; }

        private readonly Dictionary<string, AnimationClip> _resultBgClips = new Dictionary<string, AnimationClip>(StringComparer.Ordinal);
        private readonly Dictionary<string, Animator> _clearRankPrefabs = new Dictionary<string, Animator>(StringComparer.OrdinalIgnoreCase);

        // Live runtime state for lossless cleanup
        private readonly Dictionary<SubBGController, Animator[]> _subBgAnimators = new Dictionary<SubBGController, Animator[]>();
        private readonly Dictionary<ResultTimelineManager, Action> _resultBgUndo = new Dictionary<ResultTimelineManager, Action>();
        private readonly Dictionary<ResultTimelineManager, Action<bool>> _resultRankUndo = new Dictionary<ResultTimelineManager, Action<bool>>();
        private readonly Dictionary<AnimationPlayableAsset, AnimationClip> _trackStartScrollUndo = new Dictionary<AnimationPlayableAsset, AnimationClip>();
        private readonly List<AnimatorOverrideController> _trackStartOverrideControllers = new List<AnimatorOverrideController>();

        private ThemeAssetPack _pack;
        private bool _loggedCsMainDiag;
        private bool _loggedCsSubDiag;
        private bool _isSinglePlayerDetected;
        private bool _patchedSplashTransitionPrefab;
        private Material _defaultSpriteMaterial;
        private Sprite _mask1080Sprite;
        private readonly List<Material> _ownedMaterials = new List<Material>();

        private static readonly FieldInfo CommonBgCtrlField =
            typeof(CommonMonitor).GetField("_backgroundController", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CommonSubBgCtrlField =
            typeof(CommonMonitor).GetField("_subBGController", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo TownMainCanvasField =
            typeof(MonitorBackgroundTownController).GetField("_mainCanvas", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo TownBgObjectField =
            typeof(MonitorBackgroundTownController).GetField("_bgObject", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo TownBgAnimField =
            typeof(MonitorBackgroundTownController).GetField("_bgAnim", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo TownBpmAnimField =
            typeof(MonitorBackgroundTownController).GetField("_bpmAnim", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo ResultDirectorField =
            typeof(ResultTimelineManager).GetField("_director", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ResultRankParentField =
            typeof(ResultMonitor).GetField("_rankObjectParent", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ResultTimelineMgrField =
            typeof(ResultMonitor).GetField("_timelineManager", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo TrackStartNormalBgField =
            typeof(TrackStartMonitor).GetField("_normalBackground", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo TrackStartNormalPlayableField =
            typeof(TrackStartMonitor).GetField("_normalPlayable", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo TrackStartVsPlayableField =
            typeof(TrackStartMonitor).GetField("_vslPlayable", BindingFlags.Instance | BindingFlags.NonPublic);

        public static VisualThemeBundle Load(
            string themeName,
            string themeFolder,
            string baseDataDir,
            ThemeAssetPack pack,
            IEnumerable<string> extraBundleSearchDirs,
            Action<string> logInfo,
            Action<string> logWarn)
        {
            var buildRes = VisualBundleBuilder.BuildOrGetCached(themeFolder, baseDataDir, extraBundleSearchDirs, logInfo, logWarn);
            if (buildRes == null || string.IsNullOrEmpty(buildRes.BundlePath))
                return null;

            Application.LogCallback unityLogCapture = (condition, stackTrace, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Warning)
                {
                    if (logWarn != null)
                        logWarn("[Unity " + type + "] " + condition);
                }
            };

            AssetBundle ab = null;
            Application.logMessageReceived += unityLogCapture;
            try
            {
                ab = AssetBundle.LoadFromFile(buildRes.BundlePath);
            }
            finally
            {
                Application.logMessageReceived -= unityLogCapture;
            }

            if (ab == null)
            {
                if (logWarn != null) logWarn("AssetBundle.LoadFromFile returned null for: " + buildRes.BundlePath);
                return null;
            }

            var plans = VisualPrefabHydrator.BuildPlanSet(themeName, themeFolder, logInfo, logWarn);

            int detectedVer = DetectThemeVersionCode(pack);
            bool isPlus = detectedVer >= 235 && (detectedVer % 10) == 5;

            var vtb = new VisualThemeBundle
            {
                ThemeName = themeName,
                Bundle = ab,
                MainBgPrefab = ab.LoadAsset<GameObject>(VisualBundleBuilder.PathMainBg),
                SubBgPrefab = ab.LoadAsset<GameObject>(VisualBundleBuilder.PathSubBg),
                ChangeScreenMainPrefab = ab.LoadAsset<GameObject>(VisualBundleBuilder.PathChangeScreenMain),
                ChangeScreenAltPrefab = ab.LoadAsset<GameObject>(VisualBundleBuilder.PathChangeScreenAlt),
                ChangeScreenSplashPrefab = ab.LoadAsset<GameObject>(VisualBundleBuilder.PathChangeScreenSplash),
                ChangeScreenSubPrefab = ab.LoadAsset<GameObject>(VisualBundleBuilder.PathChangeScreenSub),
                ResultBgPrefab = ab.LoadAsset<GameObject>(VisualBundleBuilder.PathResultBg),
                TrackStartTownSprite = ab.LoadAsset<Sprite>(VisualBundleBuilder.PathTrackStartTown),
                TrackStartScrollClip = ab.LoadAsset<AnimationClip>(VisualBundleBuilder.PathTrackStartScroll),
                DetectedVersionCode = detectedVer,
                IsPlusVersion = isPlus,
                HydratePlans = plans,
                _pack = pack
            };

            // Load Result UI_Background clips (FadeIn_B..SSS, Clear_Loop_B..SSS)
            if (vtb.ResultBgPrefab != null)
            {
                var rAnim = vtb.ResultBgPrefab.GetComponent<Animator>();
                if (rAnim != null && rAnim.runtimeAnimatorController != null)
                {
                    var clips = rAnim.runtimeAnimatorController.animationClips;
                    if (clips != null)
                    {
                        for (int i = 0; i < clips.Length; i++)
                        {
                            if (clips[i] != null && !vtb._resultBgClips.ContainsKey(clips[i].name))
                                vtb._resultBgClips[clips[i].name] = clips[i];
                        }
                    }
                }
            }

            // Load all 14 ClearRank prefabs (D..SSSp)
            for (int i = 0; i < VisualBundleBuilder.ClearRankNames.Length; i++)
            {
                string rName = VisualBundleBuilder.ClearRankNames[i];
                var go = ab.LoadAsset<GameObject>(VisualBundleBuilder.PathClearRankPrefix + rName);
                if (go == null) continue;
                var anim = go.GetComponent<Animator>();
                if (anim == null || anim.runtimeAnimatorController == null) continue;
                var clips = anim.runtimeAnimatorController.animationClips;
                bool hasFadeIn = false, hasLoop = false;
                if (clips != null)
                {
                    for (int c = 0; c < clips.Length; c++)
                    {
                        if (clips[c] == null) continue;
                        if (clips[c].name == "FadeIn") hasFadeIn = true;
                        if (clips[c].name == "Loop") hasLoop = true;
                    }
                }
                if (hasFadeIn && hasLoop)
                    vtb._clearRankPrefabs[go.name] = anim;
            }

            // Smart non-destructive hydration (skips if Unity already deserialized natively!)
            var rMain = VisualPrefabHydrator.HydrateRoot(vtb.MainBgPrefab, VisualBundleBuilder.PathMainBg, plans, pack, logWarn);
            var rSub = VisualPrefabHydrator.HydrateRoot(vtb.SubBgPrefab, VisualBundleBuilder.PathSubBg, plans, pack, logWarn);
            var rCs1 = VisualPrefabHydrator.HydrateRoot(vtb.ChangeScreenMainPrefab, VisualBundleBuilder.PathChangeScreenMain, plans, pack, logWarn);
            var rCsAlt = VisualPrefabHydrator.HydrateRoot(vtb.ChangeScreenAltPrefab, VisualBundleBuilder.PathChangeScreenAlt, plans, pack, logWarn);
            var rCs2 = VisualPrefabHydrator.HydrateRoot(vtb.ChangeScreenSubPrefab, VisualBundleBuilder.PathChangeScreenSub, plans, pack, logWarn);

            // 1.15 (Splash/SplashPlus) pre-instantiation prefab polish:
            // Because Unity AnimatorState.writeDefaultValues=true writes the prefab's serialized defaults
            // during Idle (before FadeProcess.OnLateUpdate calls SetTrigger("In")), patch Sub_ChangeScreen's
            // prefab alpha=0 BEFORE any Instantiate() so frame 0 starts cleanly hidden with ZERO flash!
            // (Note: ChangeScreen_04 already starts hidden via _WaveFillAmount=-1 while Sprites MUST stay active!)
            if (detectedVer > 0 && detectedVer < 220 && vtb.ChangeScreenSubPrefab != null)
            {
                var subImgs = vtb.ChangeScreenSubPrefab.GetComponentsInChildren<Image>(true);
                if (subImgs != null)
                {
                    for (int i = 0; i < subImgs.Length; i++)
                    {
                        if (subImgs[i] == null) continue;
                        var c = subImgs[i].color;
                        subImgs[i].color = new Color(c.r, c.g, c.b, 0f);
                    }
                }
            }

            if (logInfo != null)
            {
                logInfo(string.Format(
                    "Loaded visual bundle v9 for '{0}' (cached={1}, ver={2}, plus={3}): MainBG={4}({5}), SubBG={6}({7}), CS01={8}({9}), CS02={10}({11}), CS04={12}, SubCS={13}({14}), ResultBG={15}(clips={16}), ClearRanks={17}/14, TrackStart={18}",
                    themeName, buildRes.WasCached, detectedVer, isPlus,
                    vtb.MainBgPrefab != null, rMain.Strategy,
                    vtb.SubBgPrefab != null, rSub.Strategy,
                    vtb.ChangeScreenMainPrefab != null, rCs1.Strategy,
                    vtb.ChangeScreenAltPrefab != null, rCsAlt.Strategy,
                    vtb.ChangeScreenSplashPrefab != null,
                    vtb.ChangeScreenSubPrefab != null, rCs2.Strategy,
                    vtb.ResultBgPrefab != null, vtb._resultBgClips.Count,
                    vtb._clearRankPrefabs.Count,
                    vtb.TrackStartTownSprite != null && vtb.TrackStartScrollClip != null));
            }

            return vtb;
        }

        public GameObject TryGetChangeScreenPrefab(string normalizedResourcePath)
        {
            if (normalizedResourcePath == VisualBundleBuilder.PathChangeScreenMain)
            {
                // 1.15 Splash PLUS uses ChangeScreen_04 (green rising soda wave + white bubbles)!
                if (DetectedVersionCode > 0 && DetectedVersionCode < 220 && ChangeScreenSplashPrefab != null)
                    return ChangeScreenSplashPrefab;
                // PLUS versions (1.35, 1.45, 1.55, 1.65) use ChangeScreen_02 (character/PLUS curtain),
                // while Base versions (1.30, 1.40, 1.50, 1.60) use ChangeScreen_01!
                if (IsPlusVersion && ChangeScreenAltPrefab != null)
                    return ChangeScreenAltPrefab;
                return ChangeScreenMainPrefab;
            }
            if (normalizedResourcePath == VisualBundleBuilder.PathChangeScreenAlt)
                return ChangeScreenAltPrefab;
            if (normalizedResourcePath == VisualBundleBuilder.PathChangeScreenSplash)
                return ChangeScreenSplashPrefab;
            if (normalizedResourcePath == VisualBundleBuilder.PathChangeScreenSub)
                return ChangeScreenSubPrefab;
            return null;
        }

        /// <summary>
        /// Ensures a newly instantiated ChangeScreen_01 / ChangeScreen_02 / Sub_ChangeScreen is properly
        /// hydrated (if needed) and selects Sub_02 on 1.55-style MultipleImage Sub_ChangeScreen.
        /// </summary>
        public bool HydrateIfVisualInstance(GameObject instance, Action<string> logInfo, Action<string> logWarn)
        {
            if (instance == null || _pack == null)
                return false;

            string n = instance.name ?? string.Empty;
            string planPath = null;
            bool isMainCs = false;
            bool isSubCs = false;

            if (n.StartsWith("ChangeScreen_01", StringComparison.OrdinalIgnoreCase))
            {
                planPath = VisualBundleBuilder.PathChangeScreenMain;
                isMainCs = true;
            }
            else if (n.StartsWith("ChangeScreen_02", StringComparison.OrdinalIgnoreCase))
            {
                planPath = VisualBundleBuilder.PathChangeScreenAlt;
                isMainCs = true;
            }
            else if (n.StartsWith("ChangeScreen_04", StringComparison.OrdinalIgnoreCase))
            {
                planPath = null; // 1.15 SpriteRenderer + ParticleSystem transition (no UGUI hydration needed)
                isMainCs = true;
            }
            else if (n.StartsWith("Sub_ChangeScreen", StringComparison.OrdinalIgnoreCase))
            {
                planPath = VisualBundleBuilder.PathChangeScreenSub;
                isSubCs = true;
            }
            else
            {
                return false;
            }

            HydrateResult res = null;
            if (HydratePlans != null && !string.IsNullOrEmpty(planPath))
                res = VisualPrefabHydrator.HydrateRoot(instance, planPath, HydratePlans, _pack, logWarn);

            // Select Sub_01 (index 0) for Base versions (1.50, 1.60) and Sub_02 (index 1) for PLUS versions (1.55, 1.65)!
            if (isSubCs)
            {
                var multi = instance.GetComponentInChildren<MultipleImage>(true);
                if (multi != null && multi.MultiSprites != null && multi.MultiSprites.Count >= 2)
                {
                    int targetIdx = IsPlusVersion ? 1 : 0;
                    if (targetIdx < multi.MultiSprites.Count && multi.MultiSprites[targetIdx] != null)
                    {
                        try { multi.ChangeSprite(targetIdx); } catch { }
                    }
                }
            }

            // 1.15 Splash PLUS transition pacing & performance optimization:
            // ChangeScreen_04's native In/Out clip is only 0.25s (15f), whereas Sub_ChangeScreen is 0.667s (40f)!
            // FadeProcess triggers heavy synchronous scene loading (ProcessingProcess) the instant ChangeScreen_04
            // reaches normalizedTime >= 1.0, which previously froze Sub_ChangeScreen at 37% opacity and froze
            // rising bubbles mid-air! Slowing ChangeScreen_04 to 0.45x (~0.56s) and speeding Sub_ChangeScreen
            // to 1.35x (~0.49s) makes the green soda wave rise smoothly AND ensures both curtains finish 100%
            // cleanly before FadeProcess starts loading the next process (and on Out, Sub finishes before destroy!).
            if (DetectedVersionCode > 0 && DetectedVersionCode < 220)
            {
                var anim = instance.GetComponent<Animator>();
                if (isMainCs && n.StartsWith("ChangeScreen_04", StringComparison.OrdinalIgnoreCase))
                {
                    if (anim != null) anim.speed = 0.45f;
                    if (instance.transform.lossyScale.x < 0.01f)
                    {
                        var spTr = instance.transform.Find("Sprites");
                        if (spTr != null) spTr.gameObject.SetActive(false);
                    }
                    else
                    {
                        WarmStartSplashTransitionBubbles(instance);
                    }
                }
                else if (isSubCs)
                {
                    if (anim != null) anim.speed = 1.35f;
                }
            }

            if (isMainCs && !_loggedCsMainDiag)
            {
                _loggedCsMainDiag = true;
                DumpBgDiagnostics("ChangeScreen_01", instance, instance.transform.parent != null ? instance.transform.parent.gameObject : null, res, logInfo);
            }
            else if (isSubCs && !_loggedCsSubDiag)
            {
                _loggedCsSubDiag = true;
                DumpBgDiagnostics("Sub_ChangeScreen", instance, instance.transform.parent != null ? instance.transform.parent.gameObject : null, res, logInfo);
            }

            return true;
        }

        /// <summary>
        /// Replaces 1.70's 3D MainBG and SubBG on all active CommonMonitors:
        ///   - MainBG: instantiates into _mainCanvas AND enables _mainCanvas's RectMask2D so 2D backgrounds
        ///     clip strictly inside the 1080x1080 screen (zero overflow into black letterbox!), plays Loop on ALL animators!
        ///   - SubBG: mounts INSIDE 1.70's 1080x452 masked BG canvas (behind player Frame/NamePlate), works for
        ///     BOTH 1.30 AND 1.55 (disables duplicate SubBGController, activates BG/Null, pauses/resumes with gameplay)!
        /// </summary>
        public int ApplyAnimatedBackgrounds(RestoreSnapshot snapshot, Action<string> logInfo, Action<string> logWarn)
        {
            var commonMonitors = UnityEngine.Object.FindObjectsOfType<CommonMonitor>();
            if (commonMonitors == null || commonMonitors.Length == 0)
                return 0;

            // Detect 1P SinglePlayer mode (e.g. AquaMai SinglePlayer) reliably even on landscape 1920x1080 monitors:
            // in SinglePlayer, 2P's CommonMonitor/MainBG is scaled to (0,0,0), or viewport aspect < 0.95!
            bool anyMonitorScaledZero = false;
            for (int m = 0; m < commonMonitors.Length; m++)
            {
                if (commonMonitors[m] != null && commonMonitors[m].transform.lossyScale.x < 0.01f)
                {
                    anyMonitorScaledZero = true;
                    break;
                }
            }
            bool camPortrait = Camera.main != null && Camera.main.aspect < 0.95f;
            bool screenPortrait = Screen.height > 0 && Screen.width <= Screen.height;
            _isSinglePlayerDetected = anyMonitorScaledZero || camPortrait || screenPortrait;

            // Prepare 1.15 ChangeScreen_04 prefab ONCE (zero per-transition material cloning, disable heavy 5.0s Prewarm!)
            if (DetectedVersionCode > 0 && DetectedVersionCode < 220 &&
                ChangeScreenSplashPrefab != null && !_patchedSplashTransitionPrefab)
            {
                _patchedSplashTransitionPrefab = true;
                PatchScreenPosWaveMaterials(ChangeScreenSplashPrefab, _isSinglePlayerDetected, logInfo);
                DisableParticlePrewarmOnPrefab(ChangeScreenSplashPrefab, logInfo);
            }

            int applied = 0;
            for (int i = 0; i < commonMonitors.Length; i++)
            {
                CommonMonitor cm = commonMonitors[i];
                if (cm == null) continue;

                // 1. Main lower-screen animated background (UI_CMN_BG)
                if (MainBgPrefab != null && CommonBgCtrlField != null && TownMainCanvasField != null && TownBgObjectField != null)
                {
                    var townCtrl = CommonBgCtrlField.GetValue(cm) as MonitorBackgroundTownController;
                    if (townCtrl != null)
                    {
                        var mainCanvas = TownMainCanvasField.GetValue(townCtrl) as GameObject;
                        var origBgObj = TownBgObjectField.GetValue(townCtrl) as GameObject;
                        var origBgAnim = TownBgAnimField != null ? TownBgAnimField.GetValue(townCtrl) as Animator : null;
                        var origBpmAnim = TownBpmAnimField != null ? TownBpmAnimField.GetValue(townCtrl) as Animator : null;

                        if (mainCanvas != null)
                        {
                            bool origWasActive = origBgObj != null && origBgObj.activeSelf;
                            if (origBgObj != null)
                                origBgObj.SetActive(false);

                            GameObject themedBg = UnityEngine.Object.Instantiate(MainBgPrefab, mainCanvas.transform);
                            themedBg.name = "UI_CMN_BG_Themed_" + ThemeName;
                            themedBg.transform.localPosition = Vector3.zero;
                            themedBg.transform.localRotation = Quaternion.identity;
                            themedBg.transform.localScale = Vector3.one;

                            var hydRes = VisualPrefabHydrator.HydrateRoot(themedBg, VisualBundleBuilder.PathMainBg, HydratePlans, _pack, logWarn);

                            // CRITICAL: 1.70 disables _mainCanvas's RectMask2D because 3D castle clips in shaders.
                            // Re-enabling RectMask2D clips 1.30/1.55 2D backgrounds cleanly to the 1080x1080 screen!
                            var mainMask = mainCanvas.GetComponent<RectMask2D>();
                            bool prevMaskEnabled = mainMask != null && mainMask.enabled;
                            if (mainMask != null && !mainMask.enabled)
                                mainMask.enabled = true;

                            // Keep child BG Canvas nested (overrideSorting=false) so _mainCanvas's 1080x1080 RectMask2D clips cleanly
                            ConfigureBgCanvases(themedBg, mainCanvas);

                            // Remap any version-shifted 3D Renderer layers (e.g. 1.60 layers 9/10 -> 1.70 CMN_BG layer 12)
                            // and ensure Lights inside themedBg illuminate the remapped layer!
                            Remap3DLayersForHostCamera(themedBg, "CMN_BG", logInfo);

                            // Legacy 1.15 (SplashPlus) MainBG uses SpriteRenderer + ParticleSystemRenderer with VisibleInsideMask
                            // (zero UGUI Images). Replicate 1.15 CommonProcess/BackGround/Main's SortingGroup(BackGround) + 1080x1080 SpriteMask!
                            ConfigureLegacySpriteMainBgIfNeeded(themedBg, logInfo);

                            // Rewire MonitorBackgroundTownController fields (including BG/Null/Niji BPM animator!)
                            Animator newBgAnim = themedBg.GetComponent<Animator>();
                            Animator newBpmAnim = FindBpmAnimator(themedBg, newBgAnim);

                            TownBgObjectField.SetValue(townCtrl, themedBg);
                            if (TownBgAnimField != null) TownBgAnimField.SetValue(townCtrl, newBgAnim);
                            if (TownBpmAnimField != null) TownBpmAnimField.SetValue(townCtrl, newBpmAnim);

                            themedBg.SetActive(true);
                            var allAnims = themedBg.GetComponentsInChildren<Animator>(true);
                            for (int a = 0; a < allAnims.Length; a++)
                                TryPlayLoop(allAnims[a]);

                            DumpBgDiagnostics("MainBG[" + i + "]", themedBg, mainCanvas, hydRes, logInfo);

                            MonitorBackgroundTownController capCtrl = townCtrl;
                            GameObject capOrigObj = origBgObj;
                            Animator capOrigAnim = origBgAnim;
                            Animator capOrigBpm = origBpmAnim;
                            GameObject capThemed = themedBg;
                            bool capOrigActive = origWasActive;
                            RectMask2D capMask = mainMask;
                            bool capPrevMask = prevMaskEnabled;

                            snapshot.Add(() =>
                            {
                                if (capMask != null) capMask.enabled = capPrevMask;
                                if (capThemed != null) UnityEngine.Object.Destroy(capThemed);
                                if (capCtrl != null)
                                {
                                    TownBgObjectField.SetValue(capCtrl, capOrigObj);
                                    if (TownBgAnimField != null) TownBgAnimField.SetValue(capCtrl, capOrigAnim);
                                    if (TownBpmAnimField != null) TownBpmAnimField.SetValue(capCtrl, capOrigBpm);
                                }
                                if (capOrigObj != null) capOrigObj.SetActive(capOrigActive);
                            });

                            applied++;
                        }
                    }
                }

                // 2. Upper-screen animated background (UI_CMN_SubBG) — mounted inside 1.70's 1080x452 masked BG canvas!
                if (SubBgPrefab != null && CommonSubBgCtrlField != null)
                {
                    var origSubCtrl = CommonSubBgCtrlField.GetValue(cm) as SubBGController;
                    if (origSubCtrl != null && origSubCtrl.gameObject != null)
                    {
                        Transform bgCanvas = origSubCtrl.transform.Find("BG");
                        Transform moving170 = bgCanvas != null ? bgCanvas.Find("Null_all/Adjust") : null;
                        Transform still170 = bgCanvas != null ? bgCanvas.Find("Base_Texture/UI_CMN_SubBG_Game") : null;

                        if (bgCanvas != null)
                        {
                            GameObject themedSub = UnityEngine.Object.Instantiate(SubBgPrefab, bgCanvas, false);
                            themedSub.name = "UI_CMN_SubBG_Themed_" + ThemeName;
                            themedSub.transform.localPosition = Vector3.zero;
                            themedSub.transform.localRotation = Quaternion.identity;
                            themedSub.transform.localScale = Vector3.one;

                            var hydRes = VisualPrefabHydrator.HydrateRoot(themedSub, VisualBundleBuilder.PathSubBg, HydratePlans, _pack, logWarn);

                            // Ensure animated upper screen root is active (1.30/1.55 = BG/Null, 1.60/1.65 = BG/Null_all)
                            // while static gameplay texture (BG/Base_Texture) stays hidden!
                            var dupCtrl = themedSub.GetComponent<SubBGController>();
                            if (dupCtrl != null) dupCtrl.enabled = false;
                            var subNull = themedSub.transform.Find("BG/Null");
                            if (subNull != null) subNull.gameObject.SetActive(true);
                            var subNullAll = themedSub.transform.Find("BG/Null_all");
                            if (subNullAll != null) subNullAll.gameObject.SetActive(true);
                            var subBaseTex = themedSub.transform.Find("BG/Base_Texture");
                            if (subBaseTex != null) subBaseTex.gameObject.SetActive(false);

                            ConfigureBgCanvases(themedSub, bgCanvas.gameObject);

                            // Remap any version-shifted 3D Renderer layers (e.g. 1.60 layer 10 -> 1.70 CMN_SubBG layer 13)
                            // and ensure Lights inside themedSub illuminate the remapped layer!
                            Remap3DLayersForHostCamera(themedSub, "CMN_SubBG", logInfo);

                            // Hide 1.70's treble-clef / static sub-BG children (and disable 1.70's root Animator)
                            var oldAnim = origSubCtrl.GetComponent<Animator>();
                            bool oldAnimEnabled = oldAnim != null && oldAnim.enabled;
                            if (oldAnim != null && oldAnim.enabled) oldAnim.enabled = false;

                            bool movingWasActive = moving170 != null && moving170.gameObject.activeSelf;
                            if (moving170 != null) moving170.gameObject.SetActive(false);

                            bool stillWasActive = still170 != null && still170.gameObject.activeSelf;
                            if (still170 != null) still170.gameObject.SetActive(false);

                            themedSub.SetActive(true);
                            var subAnims = themedSub.GetComponentsInChildren<Animator>(true);
                            for (int a = 0; a < subAnims.Length; a++)
                                TryPlayLoop(subAnims[a]);

                            _subBgAnimators[origSubCtrl] = subAnims;
                            bool shouldPlay = moving170 == null || moving170.parent == null || moving170.parent.gameObject.activeSelf;
                            SetSubBgAnimSpeed(origSubCtrl, shouldPlay);

                            DumpBgDiagnostics("SubBG[" + i + "]", themedSub, bgCanvas.gameObject, hydRes, logInfo);

                            SubBGController capCtrl = origSubCtrl;
                            GameObject capThemedSub = themedSub;
                            Animator capOldAnim = oldAnim;
                            bool capOldAnimEn = oldAnimEnabled;
                            Transform capMoving = moving170;
                            bool capMovingAct = movingWasActive;
                            Transform capStill = still170;
                            bool capStillAct = stillWasActive;

                            snapshot.Add(() =>
                            {
                                _subBgAnimators.Remove(capCtrl);
                                if (capThemedSub != null)
                                {
                                    capThemedSub.SetActive(false);
                                    UnityEngine.Object.Destroy(capThemedSub);
                                }
                                if (capOldAnim != null) capOldAnim.enabled = capOldAnimEn;
                                if (capMoving != null) capMoving.gameObject.SetActive(capMovingAct);
                                if (capStill != null) capStill.gameObject.SetActive(capStillAct);
                            });

                            applied++;
                        }
                    }
                }
            }

            if (logInfo != null)
                logInfo("Swapped " + applied + " animated MainBG/SubBG instances across " + commonMonitors.Length + " monitors.");

            return applied;
        }

        public void SetSubBgAnimSpeed(SubBGController controller, bool playing)
        {
            if (controller == null) return;
            Animator[] anims;
            if (!_subBgAnimators.TryGetValue(controller, out anims) || anims == null) return;
            float spd = playing ? 1f : 0f;
            for (int i = 0; i < anims.Length; i++)
            {
                if (anims[i] != null) anims[i].speed = spd;
            }
        }

        // ==================== Result Screen (UI_Background + 14 ClearRanks) ====================

        public void OnResultSetStartData(ResultMonitor monitor, ref Animator clearRankOriginal, Action<string> logInfo, Action<string> logWarn)
        {
            if (monitor == null || clearRankOriginal == null || _clearRankPrefabs.Count == 0)
                return;

            Animator themedRank;
            if (!_clearRankPrefabs.TryGetValue(clearRankOriginal.name, out themedRank) || themedRank == null)
                return;

            var rankParent = ResultRankParentField != null ? ResultRankParentField.GetValue(monitor) as RectTransform : null;
            var timelineMgr = ResultTimelineMgrField != null ? ResultTimelineMgrField.GetValue(monitor) as ResultTimelineManager : null;
            if (rankParent == null || timelineMgr == null || _resultRankUndo.ContainsKey(timelineMgr))
                return;

            try
            {
                var director = timelineMgr.GetComponent<PlayableDirector>();
                var timeline = director != null ? director.playableAsset as TimelineAsset : null;
                if (timeline == null) return;

                TimelineClip targetCue = null;
                AnimationPlayableAsset targetAsset = null;
                foreach (var track in timeline.GetOutputTracks())
                {
                    if (track == null || track.name != "ClearRankTrack") continue;
                    foreach (var cue in track.GetClips())
                    {
                        if (cue != null && cue.displayName == "FadeIn" && cue.asset is AnimationPlayableAsset)
                        {
                            targetCue = cue;
                            targetAsset = (AnimationPlayableAsset)cue.asset;
                            break;
                        }
                    }
                    if (targetCue != null) break;
                }
                if (targetCue == null || targetAsset == null) return;

                AnimationClip introClip = null;
                var clips = themedRank.runtimeAnimatorController.animationClips;
                for (int i = 0; i < clips.Length; i++)
                {
                    if (clips[i] != null && clips[i].name == "FadeIn") { introClip = clips[i]; break; }
                }
                if (introClip == null) return;

                double oldStart = targetCue.start;
                double oldDur = targetCue.duration;
                AnimationClip oldClip = targetAsset.clip;
                Vector2 oldPos = rankParent.anchoredPosition;

                _resultRankUndo[timelineMgr] = (apply) =>
                {
                    if (targetAsset == null) return;
                    if (apply)
                    {
                        targetAsset.clip = introClip;
                        targetCue.start = 2.0;
                        targetCue.duration = introClip.length;
                        return;
                    }
                    if (targetAsset.clip == introClip) targetAsset.clip = oldClip;
                    targetCue.start = oldStart;
                    targetCue.duration = oldDur;
                    if (rankParent != null) rankParent.anchoredPosition = oldPos;
                };

                Vector2 targetRankPos = (_pack != null && _pack.Layout != null && _pack.Layout.HasResultLayout)
                    ? _pack.Layout.ResultRankParentPos
                    : new Vector2(-190f, -30f);
                rankParent.anchoredPosition = targetRankPos;
                clearRankOriginal = themedRank;
            }
            catch (Exception ex)
            {
                if (logWarn != null) logWarn("Result ClearRank swap failed: " + ex.Message);
            }
        }

        public void OnResultInterpretation(ResultTimelineManager manager, Action<string> logInfo, Action<string> logWarn)
        {
            if (manager == null) return;

            // 1. Apply deferred ClearRank intro clip after Interpretation selected the rank
            Action<bool> applyRank;
            if (_resultRankUndo.TryGetValue(manager, out applyRank) && applyRank != null)
            {
                try { applyRank(true); }
                catch (Exception ex) { if (logWarn != null) logWarn("Result ClearRank intro apply failed: " + ex.Message); }
            }

            // 2. Replace Result UI_Background (UI_FarBackground + BackgroundTrack FadeIn/Loop)
            if (ResultBgPrefab == null || _resultBgClips.Count == 0 || _resultBgUndo.ContainsKey(manager))
                return;

            try
            {
                if (GameManager.IsCourseMode || GameManager.IsKaleidxScopeMode || GameManager.IsTrialPlay ||
                    GameManager.IsPerfectChallenge || GameManager.IsUtage)
                    return;

                var monitor = manager.transform.parent != null ? manager.transform.parent.GetComponent<ResultMonitor>() : null;
                if (monitor == null) return;

                var director = ResultDirectorField != null ? ResultDirectorField.GetValue(manager) as PlayableDirector : manager.GetComponent<PlayableDirector>();
                var timeline = director != null ? director.playableAsset as TimelineAsset : null;
                if (timeline == null) return;

                foreach (var track in timeline.GetOutputTracks())
                {
                    if (track == null || track.name != "BackgroundTrack") continue;
                    var animator = director.GetGenericBinding(track) as Animator;
                    if (animator == null || animator.name != "UI_Background") continue;

                    foreach (var cue in track.GetClips())
                    {
                        var asset = cue != null ? cue.asset as AnimationPlayableAsset : null;
                        if (cue == null || cue.displayName != "FadeInClip" || asset == null || asset.clip == null) continue;

                        AnimationClip introClip;
                        if (!_resultBgClips.TryGetValue(asset.clip.name, out introClip) || introClip == null) continue;

                        ReplaceResultBackground(manager, monitor, animator, cue, asset, introClip, logInfo);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                if (logWarn != null) logWarn("Result UI_Background swap failed: " + ex.Message);
            }
        }

        private void ReplaceResultBackground(
            ResultTimelineManager manager,
            ResultMonitor monitor,
            Animator animator,
            TimelineClip cue,
            AnimationPlayableAsset asset,
            AnimationClip intro,
            Action<string> logInfo)
        {
            var original = animator.transform.Find("UI_FarBackground");
            var templateFar = ResultBgPrefab.transform.Find("UI_FarBackground");
            var templateAnim = ResultBgPrefab.GetComponent<Animator>();
            if (original == null || templateFar == null || templateAnim == null || templateAnim.runtimeAnimatorController == null)
                return;

            var oldTrack = original.Find("TrackNumber/UI_Track");
            var oldController = animator.runtimeAnimatorController;
            var oldClip = asset.clip;
            double oldDuration = cue.duration;
            bool wasVisible = original.gameObject.activeSelf;

            var counters = new List<RectTransform>();
            var positions = new List<Vector2>();
            var counterRestores = new List<Action>();

            var replacement = UnityEngine.Object.Instantiate(templateFar, animator.transform, false);
            replacement.name = "UI_FarBackground";
            var newLabel = replacement.Find("TrackNumber/UI_Track");

            Action revert = () =>
            {
                if (asset != null && asset.clip == intro)
                {
                    asset.clip = oldClip;
                    cue.duration = oldDuration;
                }
                for (int i = counterRestores.Count - 1; i >= 0; i--)
                {
                    try { counterRestores[i](); } catch { }
                }
                counterRestores.Clear();
                for (int i = 0; i < counters.Count; i++)
                {
                    if (counters[i] == null || oldTrack == null) continue;
                    counters[i].SetParent(oldTrack, false);
                    counters[i].anchoredPosition = positions[i];
                }
                if (replacement != null)
                {
                    replacement.name = "ThemedResultReleased";
                    replacement.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(replacement.gameObject);
                }
                if (original != null)
                {
                    original.name = "UI_FarBackground";
                    original.gameObject.SetActive(wasVisible);
                }
                if (animator != null) animator.runtimeAnimatorController = oldController;
            };

            try
            {
                if (oldTrack != null && newLabel != null)
                {
                    var layout = _pack != null ? _pack.Layout : null;
                    bool hasLayout = layout != null && layout.HasResultTrackLayout;
                    Vector2 targetPos = hasLayout ? layout.ResultTrackNumPos : new Vector2(70f, 0.4f);

                    string[] counterNames = new[] { "NUM_TrackNumber_Outline", "NUM_TrackNumber" };
                    for (int i = 0; i < counterNames.Length; i++)
                    {
                        var rt = oldTrack.Find(counterNames[i]) as RectTransform;
                        if (rt != null)
                        {
                            counters.Add(rt);
                            positions.Add(rt.anchoredPosition);
                            rt.SetParent(newLabel, false);
                            rt.anchoredPosition = targetPos;

                            if (hasLayout)
                            {
                                var sc = rt.GetComponent<SpriteCounter>();
                                if (sc != null)
                                {
                                    bool isOutline = (i == 0);
                                    float targetScale = isOutline ? layout.ResultTrackOutlineScale : layout.ResultTrackFillScale;
                                    float targetRel1X = layout.ResultTrackDigitRelX;

                                    if (sc.FrameList != null && sc.FrameList.Count > 0)
                                    {
                                        var savedScales = new float[sc.FrameList.Count];
                                        var savedRels = new Vector2[sc.FrameList.Count];
                                        for (int f = 0; f < sc.FrameList.Count; f++)
                                        {
                                            savedScales[f] = sc.FrameList[f].Scale;
                                            savedRels[f] = sc.FrameList[f].RelativePosition;
                                            sc.FrameList[f].Scale = targetScale;
                                            if (f == 1)
                                                sc.FrameList[f].RelativePosition = new Vector2(targetRel1X, savedRels[f].y);
                                        }
                                        Color savedCol = sc.color;
                                        if (isOutline)
                                            sc.SetColor(layout.ResultTrackOutlineColor);
                                        sc.SetAllDirty();

                                        SpriteCounter capSc = sc;
                                        bool capOutline = isOutline;
                                        counterRestores.Add(() =>
                                        {
                                            if (capSc == null) return;
                                            if (capSc.FrameList != null)
                                            {
                                                for (int f = 0; f < capSc.FrameList.Count && f < savedScales.Length; f++)
                                                {
                                                    capSc.FrameList[f].Scale = savedScales[f];
                                                    capSc.FrameList[f].RelativePosition = savedRels[f];
                                                }
                                            }
                                            if (capOutline) capSc.SetColor(savedCol);
                                            capSc.SetAllDirty();
                                        });
                                    }
                                }
                            }
                        }
                    }
                }

                original.name = "Magical_FarBackground";
                original.gameObject.SetActive(false);
                replacement.gameObject.SetActive(wasVisible);

                animator.runtimeAnimatorController = templateAnim.runtimeAnimatorController;
                animator.Rebind();
                asset.clip = intro;
                cue.duration = intro.length > 0.1f ? intro.length : (100.0 / 60.0);

                _resultBgUndo[manager] = revert;
                if (logInfo != null)
                    logInfo(string.Format("[ResultBG] Swapped Result UI_Background for '{0}' (clip={1})", ThemeName, intro.name));
            }
            catch
            {
                revert();
                throw;
            }
        }

        public void OnResultRelease(Action<string> logWarn)
        {
            foreach (var revert in _resultBgUndo.Values)
            {
                try { if (revert != null) revert(); }
                catch (Exception ex) { if (logWarn != null) logWarn("Result BG cleanup error: " + ex.Message); }
            }
            _resultBgUndo.Clear();

            foreach (var applyRank in _resultRankUndo.Values)
            {
                try { if (applyRank != null) applyRank(false); }
                catch (Exception ex) { if (logWarn != null) logWarn("Result ClearRank cleanup error: " + ex.Message); }
            }
            _resultRankUndo.Clear();
        }

        // ==================== TrackStart Scrolling Town ====================

        public void OnTrackStartInitialize(TrackStartMonitor monitor, bool isActive, Action<string> logInfo, Action<string> logWarn)
        {
            if (!isActive || monitor == null || TrackStartTownSprite == null || TrackStartScrollClip == null)
                return;

            try
            {
                var normalBg = TrackStartNormalBgField != null ? TrackStartNormalBgField.GetValue(monitor) as GameObject : null;
                if (normalBg == null) return;

                var root = normalBg.transform;
                var firstTr = root.Find("Town_01");
                var secondTr = root.Find("Town_01/Town_02");
                var first = firstTr != null ? firstTr.GetComponent<Image>() : null;
                var second = secondTr != null ? secondTr.GetComponent<Image>() : null;
                var animator = root.GetComponent<Animator>();
                if (first == null || second == null || animator == null || animator.runtimeAnimatorController == null)
                    return;

                var overrideCtrl = new AnimatorOverrideController(animator.runtimeAnimatorController);
                _trackStartOverrideControllers.Add(overrideCtrl);
                overrideCtrl["BG_Loop"] = TrackStartScrollClip;
                animator.runtimeAnimatorController = overrideCtrl;

                var playables = new PlayableAsset[]
                {
                    TrackStartNormalPlayableField != null ? TrackStartNormalPlayableField.GetValue(monitor) as PlayableAsset : null,
                    TrackStartVsPlayableField != null ? TrackStartVsPlayableField.GetValue(monitor) as PlayableAsset : null
                };

                for (int p = 0; p < playables.Length; p++)
                {
                    var timeline = playables[p] as TimelineAsset;
                    if (timeline == null) continue;
                    foreach (var track in timeline.GetOutputTracks())
                    {
                        if (track == null) continue;
                        foreach (var cue in track.GetClips())
                        {
                            var asset = cue != null ? cue.asset as AnimationPlayableAsset : null;
                            if (asset == null || asset.clip == null || asset.clip.name != "BG_Loop") continue;
                            if (_trackStartScrollUndo.ContainsKey(asset)) continue;
                            _trackStartScrollUndo[asset] = asset.clip;
                            asset.clip = TrackStartScrollClip;
                        }
                    }
                }

                first.sprite = TrackStartTownSprite;
                second.sprite = TrackStartTownSprite;
                first.rectTransform.sizeDelta = new Vector2(2160f, 563f);
                second.rectTransform.sizeDelta = new Vector2(2160f, 563f);
                second.rectTransform.anchoredPosition = new Vector2(-2160f, 0f);

                // Boss TrackStart background town if present
                var boss = root.parent != null ? root.parent.Find("BackGrounds_Boss") : null;
                if (boss != null)
                {
                    var imgs = boss.GetComponentsInChildren<Image>(true);
                    for (int i = 0; i < imgs.Length; i++)
                    {
                        var img = imgs[i];
                        if (img == null || img.sprite == null || img.sprite.name != TrackStartTownSprite.name) continue;
                        img.sprite = TrackStartTownSprite;
                        var multi = img as MultipleImage;
                        if (multi != null && multi.MultiSprites != null && multi.MultiSprites.Count == 1)
                            multi.MultiSprites[0] = TrackStartTownSprite;
                    }
                }
            }
            catch (Exception ex)
            {
                if (logWarn != null) logWarn("TrackStart landscape swap failed: " + ex.Message);
            }
        }

        public void OnTrackStartRelease()
        {
            foreach (var kv in _trackStartScrollUndo)
            {
                if (kv.Key != null && kv.Key.clip == TrackStartScrollClip)
                    kv.Key.clip = kv.Value;
            }
            _trackStartScrollUndo.Clear();

            for (int i = 0; i < _trackStartOverrideControllers.Count; i++)
            {
                if (_trackStartOverrideControllers[i] != null)
                    UnityEngine.Object.Destroy(_trackStartOverrideControllers[i]);
            }
            _trackStartOverrideControllers.Clear();
        }

        // ==================== Helpers & Diagnostics ====================

        private static int DetectThemeVersionCode(ThemeAssetPack pack)
        {
            if (pack == null || pack.ThemeIndex == null) return 0;
            const string prefix = "UI_CMN_TabTitle_MaimaiTitle_Ver";
            int maxVer = 0;
            foreach (var name in pack.ThemeIndex.SpritesByName.Keys)
            {
                if (name == null || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string numStr = name.Substring(prefix.Length);
                int ver;
                if (int.TryParse(numStr, out ver) && ver > maxVer)
                    maxVer = ver;
            }
            return maxVer;
        }

        /// <summary>
        /// In 1.60 (CiRCLE), 3D BG/SubBG objects were placed on layers 9 and 10, which 1.70's Main Camera
        /// culls out (1.70 uses layer 12 = CMN_BG and layer 13 = CMN_SubBG). Remap any non-Default/non-UI
        /// 3D Renderer layer to the host camera's active CMN_BG / CMN_SubBG layer and update Lights to match!
        /// </summary>
        private static void Remap3DLayersForHostCamera(GameObject root, string targetLayerName, Action<string> logInfo)
        {
            if (root == null) return;
            int targetLayer = LayerMask.NameToLayer(targetLayerName);
            if (targetLayer < 0) targetLayer = 0;

            int remapped = 0;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null) continue;
                    int cur = r.gameObject.layer;
                    if (cur != 0 && cur != 5 && cur != targetLayer)
                    {
                        r.gameObject.layer = targetLayer;
                        remapped++;
                    }
                }
            }

            if (remapped > 0)
            {
                int targetBit = 1 << targetLayer;
                var lights = root.GetComponentsInChildren<Light>(true);
                if (lights != null)
                {
                    for (int i = 0; i < lights.Length; i++)
                    {
                        if (lights[i] != null)
                            lights[i].cullingMask |= targetBit;
                    }
                }
                if (logInfo != null)
                    logInfo(string.Format("[3DLayer] Remapped {0} 3D renderers in '{1}' -> layer {2} ('{3}')", remapped, root.name, targetLayer, targetLayerName));
            }
        }

        /// <summary>
        /// 1.15 (SplashPlus) UI_CMN_BG is built from SpriteRenderers + ParticleSystems (zero UGUI Images),
        /// relying on 1.15 CommonProcess/BackGround/Main having a SortingGroup(sortingLayer="BackGround")
        /// and a 1080x1080 SpriteMask (all renderers use VisibleInsideMask), plus built-in Sprites/Default material.
        /// Safely no-ops for 1.20+ themes which use UGUI Images.
        /// </summary>
        private void ConfigureLegacySpriteMainBgIfNeeded(GameObject themedBg, Action<string> logInfo)
        {
            if (themedBg == null) return;
            var srs = themedBg.GetComponentsInChildren<SpriteRenderer>(true);
            if (srs == null || srs.Length == 0) return;
            var imgs = themedBg.GetComponentsInChildren<Image>(true);
            if (imgs != null && imgs.Length > 0) return;

            // On hidden zero-scale 2P monitor in SinglePlayer, turn off BG_Parts so we don't waste CPU/GPU
            // simulating 15 invisible ParticleSystems + 52 SpriteRenderers every single frame!
            if (themedBg.transform.lossyScale.x < 0.01f)
            {
                var bgParts = themedBg.transform.Find("BG_Parts");
                if (bgParts != null) bgParts.gameObject.SetActive(false);
                if (logInfo != null)
                    logInfo("[LegacySpriteBG] Disabled BG_Parts on hidden zero-scale monitor '" + themedBg.name + "' to save CPU/GPU.");
                return;
            }

            int assignedDefaultMat = 0;
            for (int i = 0; i < srs.Length; i++)
            {
                var sr = srs[i];
                if (sr == null) continue;
                if (sr.sharedMaterial == null)
                {
                    if (_defaultSpriteMaterial == null)
                    {
                        var sh = Shader.Find("Sprites/Default");
                        if (sh != null)
                            _defaultSpriteMaterial = new Material(sh) { name = "MaiTheme_SpritesDefault" };
                    }
                    if (_defaultSpriteMaterial != null)
                    {
                        sr.sharedMaterial = _defaultSpriteMaterial;
                        assignedDefaultMat++;
                    }
                }
            }

            // Replicate 1.15 CommonProcess/BackGround/Main SortingGroup (BackGround layer, order 0)
            var sg = themedBg.GetComponent<UnityEngine.Rendering.SortingGroup>();
            if (sg == null) sg = themedBg.AddComponent<UnityEngine.Rendering.SortingGroup>();
            sg.sortingLayerName = "BackGround";
            sg.sortingOrder = 0;

            // Replicate 1.15 CommonProcess/BackGround/Main SpriteMask (1080x1080 world units) via reflection
            // so no extra compile-time module reference (UnityEngine.SpriteMaskModule) is required!
            bool maskAdded = false;
            try
            {
                System.Type maskType = System.Type.GetType("UnityEngine.SpriteMask, UnityEngine.SpriteMaskModule", false);
                if (maskType != null)
                {
                    Component maskComp = themedBg.GetComponent(maskType) ?? themedBg.AddComponent(maskType);
                    if (maskComp != null)
                    {
                        if (_mask1080Sprite == null)
                        {
                            // Texture2D.whiteTexture is 4x4; ppu = 4 / 1080 => exact 1080x1080 world-unit square mask!
                            _mask1080Sprite = Sprite.Create(
                                Texture2D.whiteTexture,
                                new Rect(0f, 0f, Texture2D.whiteTexture.width, Texture2D.whiteTexture.height),
                                new Vector2(0.5f, 0.5f),
                                Texture2D.whiteTexture.width / 1080f);
                            _mask1080Sprite.name = "MaiTheme_1080SquareMask";
                        }
                        var spProp = maskType.GetProperty("sprite", BindingFlags.Instance | BindingFlags.Public);
                        if (spProp != null)
                        {
                            spProp.SetValue(maskComp, _mask1080Sprite, null);
                            maskAdded = true;
                        }
                    }
                }
            }
            catch { }

            // 1.15's RD3FX/FX/mm/FX_ScreenPosWave & FX_HalftoneTransition hardcode `frac(screenUV.x * 2.0)`
            // for dual-screen cabinets (2160x1920, where x=0.5 is the bezel between 1P and 2P).
            // On SinglePlayer (even on a landscape 1920x1080 monitor!), 1P fills the camera viewport [0,1],
            // so x=0.5 falls dead-center on 1P. Halving _WaveCount and snapping to k * 4*PI makes x=0.5
            // C-infinity seamless (phase jump = 2*k*PI) AND restores original arcade wave density!
            int fixedWaves = PatchScreenPosWaveMaterials(themedBg, _isSinglePlayerDetected, logInfo);

            if (logInfo != null)
            {
                logInfo(string.Format(
                    "[LegacySpriteBG] Configured 1.15-style MainBG '{0}': SortingGroup(BackGround,0), SpriteMask1080={1}, Sprites/Default={2}/{3}, SeamlessWaves={4} (singlePlayer={5}, screen={6}x{7}, camAspect={8:0.00})",
                    themedBg.name, maskAdded, assignedDefaultMat, srs.Length, fixedWaves,
                    _isSinglePlayerDetected, Screen.width, Screen.height,
                    Camera.main != null ? Camera.main.aspect : 0f));
            }
        }

        private int PatchScreenPosWaveMaterials(GameObject root, bool isSinglePlayer, Action<string> logInfo)
        {
            if (root == null) return 0;
            var allRenderers = root.GetComponentsInChildren<Renderer>(true);
            if (allRenderers == null || allRenderers.Length == 0) return 0;

            var clonedWaveMats = new Dictionary<Material, Material>();
            const float fourPi = 4f * Mathf.PI;
            int fixedCount = 0;

            for (int i = 0; i < allRenderers.Length; i++)
            {
                var r = allRenderers[i];
                if (r == null) continue;
                var sm = r.sharedMaterial;
                if (sm == null || !sm.HasProperty("_WaveCount") || !sm.HasProperty("_WaveFillAmount"))
                    continue;

                Material cloned;
                if (!clonedWaveMats.TryGetValue(sm, out cloned))
                {
                    cloned = new Material(sm);
                    cloned.name = sm.name + "_Seamless";
                    float origCount = cloned.GetFloat("_WaveCount");
                    if (Mathf.Abs(origCount) > 0.01f)
                    {
                        float target = isSinglePlayer ? (origCount * 0.5f) : origCount;
                        int k = Mathf.RoundToInt(target / fourPi);
                        if (k == 0) k = origCount > 0f ? 1 : -1;
                        float snapped = k * fourPi;
                        cloned.SetFloat("_WaveCount", snapped);
                    }
                    clonedWaveMats[sm] = cloned;
                    _ownedMaterials.Add(cloned);
                }
                r.sharedMaterial = cloned;
                fixedCount++;
            }

            return fixedCount;
        }

        private static System.Type _psType;
        private static PropertyInfo _psMainProp;
        private static PropertyInfo _psPrewarmProp;
        private static MethodInfo _psSimulateMethod;
        private static MethodInfo _psPlayMethod;
        private static bool _psReflectionInit;

        private static void EnsureParticleReflection()
        {
            if (_psReflectionInit) return;
            _psReflectionInit = true;
            try
            {
                _psType = System.Type.GetType("UnityEngine.ParticleSystem, UnityEngine.ParticleSystemModule", false);
                if (_psType == null) return;
                _psMainProp = _psType.GetProperty("main", BindingFlags.Instance | BindingFlags.Public);
                if (_psMainProp != null)
                    _psPrewarmProp = _psMainProp.PropertyType.GetProperty("prewarm", BindingFlags.Instance | BindingFlags.Public);
                _psSimulateMethod = _psType.GetMethod("Simulate", new[] { typeof(float), typeof(bool), typeof(bool) });
                _psPlayMethod = _psType.GetMethod("Play", new[] { typeof(bool) });
            }
            catch { }
        }

        /// <summary>
        /// Disables synchronous 5.0-second ParticleSystem.prewarm on ChangeScreen_04 prefab so Instantiate()
        /// never stalls Unity's main thread when starting a transition.
        /// </summary>
        private static void DisableParticlePrewarmOnPrefab(GameObject prefab, Action<string> logInfo)
        {
            if (prefab == null) return;
            EnsureParticleReflection();
            if (_psType == null || _psMainProp == null || _psPrewarmProp == null) return;

            int disabled = 0;
            try
            {
                var comps = prefab.GetComponentsInChildren(_psType, true);
                if (comps != null)
                {
                    for (int i = 0; i < comps.Length; i++)
                    {
                        var ps = comps[i];
                        if (ps == null) continue;
                        object mainMod = _psMainProp.GetValue(ps, null);
                        if (mainMod != null && (bool)_psPrewarmProp.GetValue(mainMod, null))
                        {
                            _psPrewarmProp.SetValue(mainMod, false, null);
                            disabled++;
                        }
                    }
                }
            }
            catch { }

            if (disabled > 0 && logInfo != null)
                logInfo("[LegacySpriteBG] Disabled heavy synchronous ParticleSystem.prewarm on " + disabled + " emitters in '" + prefab.name + "'.");
        }

        private static void WarmStartSplashTransitionBubbles(GameObject instance)
        {
            if (instance == null) return;
            EnsureParticleReflection();
            if (_psType == null || _psSimulateMethod == null || _psPlayMethod == null) return;

            try
            {
                var idleTr = instance.transform.Find("Sprites/FX_Bubble_Idle");
                if (idleTr == null) return;
                var ps = idleTr.GetComponent(_psType);
                if (ps == null) return;
                // Lightweight 1.8s warm-start so bubbles already float across the green soda during Loop
                // (still ~6x cheaper than 5.0s x 2 monitors synchronous Prewarm)
                _psSimulateMethod.Invoke(ps, new object[] { 1.8f, true, true });
                _psPlayMethod.Invoke(ps, new object[] { true });
            }
            catch { }
        }

        private static void ConfigureBgCanvases(GameObject themedRoot, GameObject parentObj)
        {
            Canvas parentCanvas = parentObj != null ? parentObj.GetComponentInParent<Canvas>() : null;
            var canvases = themedRoot.GetComponentsInChildren<Canvas>(true);
            for (int i = 0; i < canvases.Length; i++)
            {
                var c = canvases[i];
                if (c == null) continue;
                c.overrideSorting = false;
                if (parentCanvas != null && c.worldCamera == null)
                    c.worldCamera = parentCanvas.worldCamera;
            }
        }

        private static void DumpBgDiagnostics(string tag, GameObject root, GameObject parentObj, HydrateResult hydRes, Action<string> logInfo)
        {
            if (logInfo == null || root == null) return;
            try
            {
                var imgs = root.GetComponentsInChildren<Image>(true);
                int withSprite = 0, withTex = 0, enabledImgs = 0;
                string firstImgInfo = "none";
                string firstNoSpInfo = "none";

                for (int i = 0; i < imgs.Length; i++)
                {
                    var im = imgs[i];
                    if (im == null) continue;
                    if (im.enabled && im.gameObject.activeInHierarchy) enabledImgs++;
                    if (im.sprite != null)
                    {
                        withSprite++;
                        if (im.sprite.texture != null) withTex++;
                        if (firstImgInfo == "none" && im.gameObject.activeInHierarchy)
                        {
                            var t = im.sprite.texture;
                            firstImgInfo = string.Format("go='{0}' sp='{1}' tex={2} col=({3:0.0},{4:0.0},{5:0.0},{6:0.0})",
                                im.gameObject.name, im.sprite.name,
                                t != null ? (t.width + "x" + t.height + ":" + t.format) : "NULL",
                                im.color.r, im.color.g, im.color.b, im.color.a);
                        }
                    }
                    else if (firstNoSpInfo == "none")
                    {
                        firstNoSpInfo = string.Format("go='{0}' en={1} col=({2:0.0},{3:0.0},{4:0.0},{5:0.0})",
                            im.gameObject.name, im.enabled,
                            im.color.r, im.color.g, im.color.b, im.color.a);
                    }
                }

                var mbs = root.GetComponentsInChildren<MonoBehaviour>(true);
                int nullMbs = 0;
                for (int i = 0; i < mbs.Length; i++) if (mbs[i] == null) nullMbs++;

                var mfs = root.GetComponentsInChildren<MeshFilter>(true);
                var mrs = root.GetComponentsInChildren<MeshRenderer>(true);
                int validMeshes = 0, validMats = 0;
                if (mfs != null)
                {
                    for (int i = 0; i < mfs.Length; i++)
                        if (mfs[i] != null && mfs[i].sharedMesh != null) validMeshes++;
                }
                if (mrs != null)
                {
                    for (int i = 0; i < mrs.Length; i++)
                        if (mrs[i] != null && mrs[i].sharedMaterial != null) validMats++;
                }
                string meshInfo = (mfs != null && mfs.Length > 0)
                    ? string.Format(" | 3D=(mesh={0}/{1}, mat={2}/{3})", validMeshes, mfs.Length, validMats, mrs != null ? mrs.Length : 0)
                    : string.Empty;

                var srs = root.GetComponentsInChildren<SpriteRenderer>(true);
                int validSrSp = 0, validSrMat = 0;
                if (srs != null)
                {
                    for (int i = 0; i < srs.Length; i++)
                    {
                        if (srs[i] == null) continue;
                        if (srs[i].sprite != null) validSrSp++;
                        if (srs[i].sharedMaterial != null) validSrMat++;
                    }
                }
                string srInfo = (srs != null && srs.Length > 0)
                    ? string.Format(" | SR=(sp={0}/{1}, mat={2}/{1})", validSrSp, srs.Length, validSrMat)
                    : string.Empty;

                var anim = root.GetComponent<Animator>();
                string hydSummary = hydRes != null
                    ? string.Format("hyd={0}/{1} sp={2} via={3}", hydRes.HydratedImages, hydRes.LiveImageCount, hydRes.SpritesBound, hydRes.Strategy)
                    : "hyd=null";

                logInfo(string.Format(
                    "[BGDiag {0}] active={1} pos={2} scale=({3:0.###},{4:0.###},{5:0.###}) | {6} | Images={7} (active={8}, sp={9}, tex={10}) nullScripts={11}{12}{13} | animCtrl={14} | sample=[{15}]",
                    tag,
                    root.activeInHierarchy,
                    root.transform.position,
                    root.transform.lossyScale.x, root.transform.lossyScale.y, root.transform.lossyScale.z,
                    hydSummary,
                    imgs.Length, enabledImgs, withSprite, withTex, nullMbs,
                    meshInfo,
                    srInfo,
                    anim != null && anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "NULL",
                    firstImgInfo != "none" ? firstImgInfo : ("NO_SP:" + firstNoSpInfo)));
            }
            catch (Exception ex)
            {
                logInfo("[BGDiag " + tag + "] error: " + ex.Message);
            }
        }

        private static Animator FindBpmAnimator(GameObject root, Animator rootAnim)
        {
            if (root == null) return null;
            var niji = root.transform.Find("BG/Null/Niji");
            if (niji != null)
            {
                var nijiAnim = niji.GetComponent<Animator>();
                if (nijiAnim != null) return nijiAnim;
            }
            return rootAnim;
        }

        private static void TryPlayLoop(Animator anim)
        {
            if (anim == null || anim.runtimeAnimatorController == null) return;
            try
            {
                if (anim.HasState(0, Animator.StringToHash("Loop")))
                    anim.Play("Loop", 0, 0f);
                else if (anim.HasState(0, Animator.StringToHash("loop")))
                    anim.Play("loop", 0, 0f);
            }
            catch { }
        }

        public void Dispose()
        {
            OnResultRelease(null);
            OnTrackStartRelease();
            _subBgAnimators.Clear();
            _resultBgClips.Clear();
            _clearRankPrefabs.Clear();
            MainBgPrefab = null;
            SubBgPrefab = null;
            ChangeScreenMainPrefab = null;
            ChangeScreenAltPrefab = null;
            ChangeScreenSplashPrefab = null;
            ChangeScreenSubPrefab = null;
            ResultBgPrefab = null;
            TrackStartTownSprite = null;
            TrackStartScrollClip = null;
            HydratePlans = null;
            _pack = null;
            for (int i = 0; i < _ownedMaterials.Count; i++)
            {
                if (_ownedMaterials[i] != null)
                {
                    try { UnityEngine.Object.Destroy(_ownedMaterials[i]); } catch { }
                }
            }
            _ownedMaterials.Clear();
            if (_defaultSpriteMaterial != null)
            {
                try { UnityEngine.Object.Destroy(_defaultSpriteMaterial); } catch { }
                _defaultSpriteMaterial = null;
            }
            if (_mask1080Sprite != null)
            {
                try { UnityEngine.Object.Destroy(_mask1080Sprite); } catch { }
                _mask1080Sprite = null;
            }
            if (Bundle != null)
            {
                try { Bundle.Unload(true); } catch { }
                Bundle = null;
            }
        }
    }
}
