using System;
using System.Reflection;
using HarmonyLib;
using MaiMaiUIThemeSwitcher.Runtime;
using Monitor.Entry;
using Process;
using Process.Entry.State;
using UnityEngine;

namespace MaiMaiUIThemeSwitcher.Patches
{
    public static class GameHooks
    {
        private static bool _insideCreateInstance;
        private static readonly FieldInfo DoneEntryMonitorsField =
            typeof(DoneEntry).GetField("Monitors", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        public static void ApplyAll(HarmonyLib.Harmony harmony, Action<string> logInfo, Action<string> logWarn)
        {
            // 1. Lifecycle hooks: Advertise (OFF & restore) + Entry confirmation (ON & swap)
            PatchSafe(harmony,
                typeof(AdvertiseProcess).GetMethod("OnStart", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("AdvertiseProcess_OnStart_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "AdvertiseProcess.OnStart");

            PatchSafe(harmony,
                typeof(EntryMonitor).GetMethod("DecideEntry", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null),
                postfix: typeof(GameHooks).GetMethod("EntryMonitor_DecideEntry_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "EntryMonitor.DecideEntry");

            PatchSafe(harmony,
                typeof(EntryMonitor).GetMethod("DecideEntryFreedom", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(int) }, null),
                postfix: typeof(GameHooks).GetMethod("EntryMonitor_DecideEntryFreedom_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "EntryMonitor.DecideEntryFreedom");

            PatchSafe(harmony,
                typeof(DoneEntry).GetMethod("Init", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                postfix: typeof(GameHooks).GetMethod("DoneEntry_Init_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "DoneEntry.Init");

            // Guard against 1.70 Festa replacing our themed animated background mid-session
            PatchSafe(harmony,
                typeof(Monitor.MonitorBackgroundTownController).GetMethod("SetFestaBGActive", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("TownController_SetFestaBGActive_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "MonitorBackgroundTownController.SetFestaBGActive");

            PatchSafe(harmony,
                typeof(Monitor.CommonMonitor).GetMethod("SetFestaBGActive", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("CommonMonitor_SetFestaBGActive_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "CommonMonitor.SetFestaBGActive");

            // SubBG gameplay animation pause/resume hooks
            PatchSafe(harmony,
                typeof(SubBGController).GetMethod("SetViewAnimBG", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                postfix: typeof(GameHooks).GetMethod("SubBGController_SetViewAnimBG_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "SubBGController.SetViewAnimBG");

            PatchSafe(harmony,
                typeof(SubBGController).GetMethod("SetHideAnimBG", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                postfix: typeof(GameHooks).GetMethod("SubBGController_SetHideAnimBG_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "SubBGController.SetHideAnimBG");

            // Result screen background + 14 ClearRank animation hooks (works for both 1.30 and 1.55!)
            PatchSafe(harmony,
                typeof(Monitor.ResultMonitor).GetMethod("SetStartData", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("ResultMonitor_SetStartData_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "ResultMonitor.SetStartData");

            PatchSafe(harmony,
                typeof(ResultTimelineManager).GetMethod("Interpretation", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                postfix: typeof(GameHooks).GetMethod("ResultTimelineManager_Interpretation_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "ResultTimelineManager.Interpretation");

            PatchSafe(harmony,
                typeof(Process.ResultProcess).GetMethod("OnRelease", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("ResultProcess_OnRelease_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "ResultProcess.OnRelease");

            // TrackStart scrolling town landscape hooks
            PatchSafe(harmony,
                typeof(Monitor.TrackStartMonitor).GetMethod("Initialize", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("TrackStartMonitor_Initialize_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "TrackStartMonitor.Initialize");

            PatchSafe(harmony,
                typeof(Process.TrackStartProcess).GetMethod("OnRelease", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("TrackStartProcess_OnRelease_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "TrackStartProcess.OnRelease");

            // CRI Atom audio hijacking hooks (synchronized with UI session)
            PatchSafe(harmony,
                typeof(Manager.SoundCtrl).GetMethod("Play", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(Manager.SoundCtrl.PlaySetting) }, null),
                prefix: typeof(GameHooks).GetMethod("SoundCtrl_Play_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "SoundCtrl.Play");

            PatchSafe(harmony,
                typeof(Manager.SoundCtrl).GetMethod("Terminate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("SoundCtrl_Terminate_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "SoundCtrl.Terminate");

            // 2. Process prefab instantiation hook (covers almost every Process Monitor & Fade screen)
            PatchSafe(harmony,
                typeof(ProcessBase).GetMethod("CreateInstanceAndSetParent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
                prefix: typeof(GameHooks).GetMethod("CreateInstanceAndSetParent_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                postfix: typeof(GameHooks).GetMethod("CreateInstanceAndSetParent_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "ProcessBase.CreateInstanceAndSetParent");

            // 3. Resources.Load / Resources.LoadAll hooks — Prefix blocking (routes directly to target version before 1.70 loads!)
            bool patchedLoadInternal = PatchSafe(harmony,
                typeof(Resources).GetMethod("Load", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(string), typeof(Type) }, null),
                prefix: typeof(GameHooks).GetMethod("Resources_Load_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                postfix: typeof(GameHooks).GetMethod("Resources_Load_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "Resources.Load(string, Type)");

            if (!patchedLoadInternal)
            {
                if (logWarn != null) logWarn("Falling back to managed Resources.Load overloads...");
                PatchSafe(harmony,
                    typeof(Resources).GetMethod("Load", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(string) }, null),
                    prefix: typeof(GameHooks).GetMethod("Resources_Load1_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                    postfix: typeof(GameHooks).GetMethod("Resources_Load1_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                    logInfo: logInfo, logWarn: logWarn, label: "Resources.Load(string)");

                var genericLoad = FindGenericMethod(typeof(Resources), "Load", 1, new[] { typeof(string) });
                if (genericLoad != null)
                {
                    PatchSafe(harmony, genericLoad.MakeGenericMethod(typeof(Sprite)),
                        prefix: typeof(GameHooks).GetMethod("Resources_LoadSprite_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                        postfix: typeof(GameHooks).GetMethod("Resources_LoadSprite_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                        logInfo: logInfo, logWarn: logWarn, label: "Resources.Load<Sprite>(string)");
                    PatchSafe(harmony, genericLoad.MakeGenericMethod(typeof(Texture2D)),
                        prefix: typeof(GameHooks).GetMethod("Resources_LoadTexture2D_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                        postfix: typeof(GameHooks).GetMethod("Resources_LoadTexture2D_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                        logInfo: logInfo, logWarn: logWarn, label: "Resources.Load<Texture2D>(string)");
                    PatchSafe(harmony, genericLoad.MakeGenericMethod(typeof(GameObject)),
                        prefix: typeof(GameHooks).GetMethod("Resources_LoadGameObject_Prefix", BindingFlags.Static | BindingFlags.NonPublic),
                        postfix: typeof(GameHooks).GetMethod("Resources_LoadGameObject_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                        logInfo: logInfo, logWarn: logWarn, label: "Resources.Load<GameObject>(string)");
                }
            }

            bool patchedLoadAllInternal = PatchSafe(harmony,
                typeof(Resources).GetMethod("LoadAll", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(string), typeof(Type) }, null),
                postfix: typeof(GameHooks).GetMethod("Resources_LoadAll_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "Resources.LoadAll(string, Type)");

            if (!patchedLoadAllInternal)
            {
                var genericLoadAll = FindGenericMethod(typeof(Resources), "LoadAll", 1, new[] { typeof(string) });
                if (genericLoadAll != null)
                {
                    PatchSafe(harmony, genericLoadAll.MakeGenericMethod(typeof(Sprite)),
                        postfix: typeof(GameHooks).GetMethod("Resources_LoadAllSprite_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                        logInfo: logInfo, logWarn: logWarn, label: "Resources.LoadAll<Sprite>(string)");
                }
            }

            // 4. Managed Object.Instantiate hooks for dynamically spawned UI sub-prefabs
            //    (e.g. UI_ListNode, UI_Stampcard, UI_Character, MusicPlate, GetWindow, CircleButton, FlatButton)
            PatchSafe(harmony,
                typeof(UnityEngine.Object).GetMethod("Instantiate", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(UnityEngine.Object), typeof(Transform), typeof(bool) }, null),
                postfix: typeof(GameHooks).GetMethod("Object_Instantiate_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "Object.Instantiate(Object, Transform, bool)");

            PatchSafe(harmony,
                typeof(UnityEngine.Object).GetMethod("Instantiate", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(UnityEngine.Object), typeof(Transform) }, null),
                postfix: typeof(GameHooks).GetMethod("Object_Instantiate_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "Object.Instantiate(Object, Transform)");

            PatchSafe(harmony,
                typeof(UnityEngine.Object).GetMethod("Instantiate", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(UnityEngine.Object) }, null),
                postfix: typeof(GameHooks).GetMethod("Object_Instantiate_Postfix", BindingFlags.Static | BindingFlags.NonPublic),
                logInfo: logInfo, logWarn: logWarn, label: "Object.Instantiate(Object)");
        }

        private static MethodInfo FindGenericMethod(Type type, string name, int genericArgCount, Type[] paramTypes)
        {
            var methods = type.GetMethods(BindingFlags.Static | BindingFlags.Public);
            for (int i = 0; i < methods.Length; i++)
            {
                var m = methods[i];
                if (m.Name != name || !m.IsGenericMethodDefinition) continue;
                if (m.GetGenericArguments().Length != genericArgCount) continue;
                var ps = m.GetParameters();
                if (ps.Length != paramTypes.Length) continue;
                bool ok = true;
                for (int k = 0; k < ps.Length; k++)
                {
                    if (ps[k].ParameterType != paramTypes[k]) { ok = false; break; }
                }
                if (ok) return m;
            }
            return null;
        }

        private static bool PatchSafe(
            HarmonyLib.Harmony harmony,
            MethodBase target,
            MethodInfo prefix = null,
            MethodInfo postfix = null,
            Action<string> logInfo = null,
            Action<string> logWarn = null,
            string label = null)
        {
            if (target == null)
            {
                if (logWarn != null) logWarn("Hook target not found: " + label);
                return false;
            }
            try
            {
                harmony.Patch(
                    target,
                    prefix != null ? new HarmonyMethod(prefix) : null,
                    postfix != null ? new HarmonyMethod(postfix) : null);
                if (logInfo != null) logInfo("Hooked: " + label);
                return true;
            }
            catch (Exception ex)
            {
                if (logWarn != null) logWarn("Failed to hook " + label + ": " + ex.Message);
                return false;
            }
        }

        // ==================== Lifecycle Hooks ====================

        private static void AdvertiseProcess_OnStart_Prefix()
        {
            ThemeController.OnReturnToAdvertise();
        }

        private static void EntryMonitor_DecideEntry_Postfix(EntryMonitor __instance)
        {
            if (__instance != null && __instance.IsDecide)
                ThemeController.OnPlayerEntered("EntryMonitor.DecideEntry");
        }

        private static void EntryMonitor_DecideEntryFreedom_Postfix(EntryMonitor __instance)
        {
            if (__instance != null && __instance.IsDecide)
                ThemeController.OnPlayerEntered("EntryMonitor.DecideEntryFreedom");
        }

        private static void DoneEntry_Init_Postfix(DoneEntry __instance)
        {
            // DoneEntry.Init also runs when the user cancels / times out of EntryProcess with 0 players
            // (fading straight back to AdvertiseProcess). Only activate theme if at least one player actually joined!
            bool anyJoined = false;
            try
            {
                var monitors = (__instance != null && DoneEntryMonitorsField != null)
                    ? DoneEntryMonitorsField.GetValue(__instance) as System.Collections.Generic.List<EntryMonitor>
                    : null;
                if (monitors != null)
                {
                    for (int i = 0; i < monitors.Count; i++)
                    {
                        var m = monitors[i];
                        if (m != null && m.IsDecide)
                        {
                            anyJoined = true;
                            break;
                        }
                    }
                }
                if (!anyJoined)
                {
                    var udm = MAI2.Util.Singleton<Manager.UserDataManager>.Instance;
                    if (udm != null)
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            var ud = udm.GetUserData(i);
                            if (ud != null && ud.IsEntry)
                            {
                                anyJoined = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch { }

            if (anyJoined)
                ThemeController.OnPlayerEntered("DoneEntry.Init");
        }

        private static bool TownController_SetFestaBGActive_Prefix()
        {
            // Keep our themed animated BG active instead of letting 1.70 destroy and rebuild its 3D BG
            if (ThemeController.IsActive &&
                ThemeController.Config != null &&
                ThemeController.Config.ReplaceAnimatedBackgrounds &&
                ThemeController.ActiveVisualBundle != null &&
                ThemeController.ActiveVisualBundle.MainBgPrefab != null)
            {
                return false;
            }
            return true;
        }

        private static bool CommonMonitor_SetFestaBGActive_Prefix()
        {
            // Prevent CommonMonitor.SetFestaBGActive from re-enabling 1.70's SubBGController or rebuilding 3D BG
            if (ThemeController.IsActive &&
                ThemeController.Config != null &&
                ThemeController.Config.ReplaceAnimatedBackgrounds &&
                ThemeController.ActiveVisualBundle != null &&
                (ThemeController.ActiveVisualBundle.MainBgPrefab != null || ThemeController.ActiveVisualBundle.SubBgPrefab != null))
            {
                return false;
            }
            return true;
        }

        private static void SubBGController_SetViewAnimBG_Postfix(SubBGController __instance)
        {
            ThemeController.OnSubBgViewAnim(__instance, true);
        }

        private static void SubBGController_SetHideAnimBG_Postfix(SubBGController __instance)
        {
            ThemeController.OnSubBgViewAnim(__instance, false);
        }

        private static void ResultMonitor_SetStartData_Prefix(Monitor.ResultMonitor __instance, ref Animator clearRankOriginal)
        {
            ThemeController.OnResultSetStartData(__instance, ref clearRankOriginal);
        }

        private static void ResultTimelineManager_Interpretation_Postfix(ResultTimelineManager __instance)
        {
            ThemeController.OnResultInterpretation(__instance);
        }

        private static void ResultProcess_OnRelease_Prefix()
        {
            ThemeController.OnResultRelease();
        }

        private static void TrackStartMonitor_Initialize_Prefix(Monitor.TrackStartMonitor __instance, bool isActive)
        {
            ThemeController.OnTrackStartInitialize(__instance, isActive);
        }

        private static void TrackStartProcess_OnRelease_Prefix()
        {
            ThemeController.OnTrackStartRelease();
        }

        private static void SoundCtrl_Play_Prefix(Manager.SoundCtrl __instance, ref Manager.SoundCtrl.PlaySetting setting)
        {
            ThemeController.OnSoundPlay(__instance, ref setting);
        }

        private static void SoundCtrl_Terminate_Prefix()
        {
            ThemeController.OnSoundTerminate();
        }

        // ==================== Process Prefab Hooks ====================

        private static void CreateInstanceAndSetParent_Prefix()
        {
            _insideCreateInstance = true;
        }

        private static void CreateInstanceAndSetParent_Postfix(ProcessBase __instance, ref GameObject __result)
        {
            _insideCreateInstance = false;
            if (!ThemeController.IsActive || __result == null)
                return;
            if (ThemeController.IsExcludedProcess(__instance))
                return;

            string ctx = ThemeController.InferContextPrefixFromProcess(__instance);
            ThemeController.TrySwapInstantiatedGameObject(__result, ctx);
        }

        // ==================== Resources.Load Hooks (Prefix Block + Postfix Fallback) ====================

        private static bool Resources_Load_Prefix(string path, Type systemTypeInstance, ref UnityEngine.Object __result)
        {
            if (!ThemeController.IsActive)
                return true;

            var blocked = ThemeController.TryBlockAndResolveResource(path, systemTypeInstance);
            if (blocked != null)
            {
                __result = blocked;
                return false; // Block 1.70 Resources.Load completely!
            }
            return true;
        }

        private static bool Resources_Load1_Prefix(string path, ref UnityEngine.Object __result)
        {
            if (!ThemeController.IsActive)
                return true;

            var blocked = ThemeController.TryBlockAndResolveResource(path, typeof(UnityEngine.Object));
            if (blocked != null)
            {
                __result = blocked;
                return false;
            }
            return true;
        }

        private static bool Resources_LoadSprite_Prefix(string path, ref Sprite __result)
        {
            if (!ThemeController.IsActive)
                return true;

            var blocked = ThemeController.TryBlockAndResolveResource(path, typeof(Sprite)) as Sprite;
            if (blocked != null)
            {
                __result = blocked;
                return false;
            }
            return true;
        }

        private static bool Resources_LoadTexture2D_Prefix(string path, ref Texture2D __result)
        {
            if (!ThemeController.IsActive)
                return true;

            var blocked = ThemeController.TryBlockAndResolveResource(path, typeof(Texture2D)) as Texture2D;
            if (blocked != null)
            {
                __result = blocked;
                return false;
            }
            return true;
        }

        private static bool Resources_LoadGameObject_Prefix(string path, ref GameObject __result)
        {
            if (!ThemeController.IsActive)
                return true;

            var blocked = ThemeController.TryBlockAndResolveResource(path, typeof(GameObject)) as GameObject;
            if (blocked != null)
            {
                __result = blocked;
                return false;
            }
            return true;
        }

        private static void Resources_Load_Postfix(string path, Type systemTypeInstance, ref UnityEngine.Object __result)
        {
            if (!ThemeController.IsActive || __result == null)
                return;

            var replacement = ThemeController.TryResolveResource(path, systemTypeInstance, __result);
            if (replacement != null)
                __result = replacement;
        }

        private static void Resources_Load1_Postfix(string path, ref UnityEngine.Object __result)
        {
            if (!ThemeController.IsActive || __result == null)
                return;

            var replacement = ThemeController.TryResolveResource(path, __result.GetType(), __result);
            if (replacement != null)
                __result = replacement;
        }

        private static void Resources_LoadSprite_Postfix(string path, ref Sprite __result)
        {
            if (!ThemeController.IsActive || __result == null)
                return;

            var replacement = ThemeController.TryResolveResource(path, typeof(Sprite), __result) as Sprite;
            if (replacement != null)
                __result = replacement;
        }

        private static void Resources_LoadTexture2D_Postfix(string path, ref Texture2D __result)
        {
            if (!ThemeController.IsActive || __result == null)
                return;

            var replacement = ThemeController.TryResolveResource(path, typeof(Texture2D), __result) as Texture2D;
            if (replacement != null)
                __result = replacement;
        }

        private static void Resources_LoadGameObject_Postfix(string path, ref GameObject __result)
        {
            if (!ThemeController.IsActive || __result == null)
                return;

            var replacement = ThemeController.TryResolveResource(path, typeof(GameObject), __result) as GameObject;
            if (replacement != null)
                __result = replacement;
        }

        private static void Resources_LoadAll_Postfix(string path, Type systemTypeInstance, ref UnityEngine.Object[] __result)
        {
            if (!ThemeController.IsActive || __result == null || __result.Length == 0)
                return;

            ThemeController.TryPatchResourceArray(path, __result);
        }

        private static void Resources_LoadAllSprite_Postfix(string path, ref Sprite[] __result)
        {
            if (!ThemeController.IsActive || __result == null || __result.Length == 0)
                return;

            var boxed = new UnityEngine.Object[__result.Length];
            for (int i = 0; i < __result.Length; i++) boxed[i] = __result[i];
            ThemeController.TryPatchResourceArray(path, boxed);
            for (int i = 0; i < __result.Length; i++)
            {
                Sprite s = boxed[i] as Sprite;
                if (s != null) __result[i] = s;
            }
        }

        // ==================== Dynamic UI Sub-Prefab Hook ====================

        private static void Object_Instantiate_Postfix(ref UnityEngine.Object __result)
        {
            if (_insideCreateInstance || !ThemeController.IsActive || ThemeController.SuppressHooks || __result == null)
                return;

            GameObject go = __result as GameObject;
            if (go == null)
            {
                var comp = __result as Component;
                if (comp != null) go = comp.gameObject;
            }
            if (go == null)
                return;

            // Fast filter: only swap hierarchies that actually contain UI elements (skip notes/3D particles)
            if (go.GetComponent<RectTransform>() == null && go.GetComponentInChildren<CanvasRenderer>(true) == null)
                return;

            ThemeController.TrySwapInstantiatedGameObject(go, null);
        }
    }
}
