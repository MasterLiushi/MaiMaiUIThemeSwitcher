using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using MaiMaiUIThemeSwitcher.Assets;
using UI;
using UnityEngine;
using UnityEngine.UI;

namespace MaiMaiUIThemeSwitcher.Runtime
{
    public sealed class HydrateResult
    {
        public int RootChildCount;
        public int LiveImageCount;
        public int HydratedImages;
        public int SpritesBound;
        public int HydratedExtras;
        public string Strategy = "none";
    }

    public sealed class VisualHydratePlanSet
    {
        public string ThemeName;
        public Dictionary<string, PrefabPlan> Plans = new Dictionary<string, PrefabPlan>(StringComparer.OrdinalIgnoreCase);

        public sealed class PrefabPlan
        {
            public string ResourcePath;
            public NodePlan Root;
            public int TotalNodes;
            public int TotalImages;
            public int TotalSprites;
            public int TotalExtras;
            public Dictionary<string, List<NodePlan>> NodesByRelPath = new Dictionary<string, List<NodePlan>>(StringComparer.Ordinal);
            public Dictionary<string, List<NodePlan>> NodesByName = new Dictionary<string, List<NodePlan>>(StringComparer.Ordinal);
        }

        public sealed class NodePlan
        {
            public long PathID;
            public string Name;
            public string RelativePath;
            public List<ImageData> Images = new List<ImageData>();
            public List<GradientData> Gradients = new List<GradientData>();
            public List<BlendData> Blends = new List<BlendData>();
            public List<SubBgData> SubBgs = new List<SubBgData>();
            public List<NodePlan> Children = new List<NodePlan>();
        }

        public sealed class ImageData
        {
            public bool Enabled;
            public Color Color;
            public bool RaycastTarget;
            public long SpritePathId;
            public int ImageType;
            public bool PreserveAspect;
            public bool FillCenter;
            public int FillMethod;
            public float FillAmount;
            public bool FillClockwise;
            public int FillOrigin;

            public bool IsMultiImage;
            public int MultiBlendType;
            public long MultiImage2SpritePathId;
            public Color MultiColor2;
            public int MultiMode;
            public int MultiUv2Type;
            public Rect MultiUvScale;
            public Rect MultiUv1Scale;

            public bool IsMultipleImage;
            public int MultipleSelectIndex;
            public Rect MultipleUvRect;
            public int MultipleBlendType;
            public int MultipleBlendMode;
            public List<long> MultipleSpritePathIds;
        }

        public sealed class GradientData
        {
            public bool Enabled;
            public Color Y1;
            public Color Y2;
            public Color X1;
            public Color X2;
            public float OffV;
            public float OffH;
            public bool Split;
        }

        public sealed class BlendData
        {
            public bool Enabled;
            public int BlendType;
            public Color AddColor;
        }

        public sealed class SubBgData
        {
            public long AnimGoPid;
            public long SpriteGoPid;
        }
    }

    /// <summary>
    /// Pre-parses managed MonoBehaviour field values (Image, MultiImage, MultipleImage,
    /// GradientColor, BlendImage, SubBGController) from the theme's raw resources.assets into a
    /// lightweight in-memory plan set (~200 KB), then hydrates both prefab templates AND live
    /// instantiated GameObjects (UI_CMN_BG, UI_CMN_SubBG, ChangeScreen_01, Sub_ChangeScreen)
    /// using dual-strategy matching (Tree Walk + Flat Relative-Path Failsafe).
    /// </summary>
    public static class VisualPrefabHydrator
    {
        private const string ScriptIdImage = "e013a469bfb7003538095dcba487513d";
        private const string ScriptIdCustomImage = "a6cc7b4e5b08b9a987f88c1ed82d4539";
        private const string ScriptIdMultiImage = "b1fe4f08aeae047219ca4feaeca043d1";
        private const string ScriptIdMultipleImage = "7027c5ce35d4376b179bde43760a3d5e";
        private const string ScriptIdGradientColor = "59005c58ed1d343b5da3f6609d52557f";
        private const string ScriptIdBlendImage = "c06f3da03389fb4227a498adb3cfbd52";
        private const string ScriptIdSubBgController = "e2b66de9444f6114ad21fb83c8d7080f";

        private static readonly FieldInfo MultiImageBlendTypeField = GetField(typeof(MultiImage), "_blendType");
        private static readonly FieldInfo MultiImageImage2Field = GetField(typeof(MultiImage), "_image2");
        private static readonly FieldInfo MultiImageColor2Field = GetField(typeof(MultiImage), "_color2");
        private static readonly FieldInfo MultiImageMultiModeField = GetField(typeof(MultiImage), "_multiMode");
        private static readonly FieldInfo MultiImageUv2TypeField = GetField(typeof(MultiImage), "_image2UVType");
        private static readonly FieldInfo MultiImageUvScaleField = GetField(typeof(MultiImage), "_uvScale");
        private static readonly FieldInfo MultiImageUv1ScaleField = GetField(typeof(MultiImage), "_uv1Scale");
        private static readonly MethodInfo MultiImageSetMatParams = typeof(MultiImage).GetMethod("SetMaterialParamaters", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly FieldInfo MultipleSelectIndexField = GetField(typeof(MultipleImage), "_selectSpriteIndex");
        private static readonly FieldInfo MultipleUvRectField = GetField(typeof(MultipleImage), "_uvRect");
        private static readonly FieldInfo MultipleBlendTypeField = GetField(typeof(MultipleImage), "_blendType");
        private static readonly FieldInfo MultipleBlendModeField = GetField(typeof(MultipleImage), "_blendMode");

        private static readonly FieldInfo GradY1Field = GetField(typeof(ExpansionImage.GradientColor), "_y1");
        private static readonly FieldInfo GradY2Field = GetField(typeof(ExpansionImage.GradientColor), "_y2");
        private static readonly FieldInfo GradX1Field = GetField(typeof(ExpansionImage.GradientColor), "_x1");
        private static readonly FieldInfo GradX2Field = GetField(typeof(ExpansionImage.GradientColor), "_x2");
        private static readonly FieldInfo GradOffVField = GetField(typeof(ExpansionImage.GradientColor), "_gradientOffsetVertical");
        private static readonly FieldInfo GradOffHField = GetField(typeof(ExpansionImage.GradientColor), "_gradientOffsetHorizontal");
        private static readonly FieldInfo GradSplitField = GetField(typeof(ExpansionImage.GradientColor), "_splitTextGradient");

        private static readonly FieldInfo BlendImgTypeField = GetField(typeof(ExpansionImage.BlendImage), "_blendType");
        private static readonly FieldInfo BlendImgAddColorField = GetField(typeof(ExpansionImage.BlendImage), "_addColor");

        private static readonly FieldInfo SubBgAnimField = GetField(typeof(SubBGController), "_bgAnim");
        private static readonly FieldInfo SubBgSpriteField = GetField(typeof(SubBGController), "_bgSprite");

        private static FieldInfo GetField(Type t, string name)
        {
            return t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        }

        private sealed class SerializedObj
        {
            public long PathID;
            public int Start;
            public int Size;
            public int ClassID;
            public string ScriptIdHex;
        }

        private sealed class RawAssetsData
        {
            public byte[] Buf;
            public Dictionary<long, SerializedObj> Objects;
        }

        /// <summary>
        /// Parses globalgamemanagers + resources.assets once and builds lightweight in-memory
        /// hydration plans for all 4 visual prefabs. Releases the large resources.assets buffer on return.
        /// </summary>
        public static VisualHydratePlanSet BuildPlanSet(
            string themeName,
            string themeFolder,
            Action<string> logInfo,
            Action<string> logWarn)
        {
            if (string.IsNullOrEmpty(themeFolder))
                return null;

            string ggmPath = Path.Combine(themeFolder, "globalgamemanagers");
            string resPath = Path.Combine(themeFolder, "resources.assets");
            if (!File.Exists(ggmPath) || !File.Exists(resPath))
                return null;

            try
            {
                var raw = LoadRawAssetsData(resPath);
                var rootMap = FindPrefabRoots(ggmPath, raw);

                var planSet = new VisualHydratePlanSet { ThemeName = themeName };
                var sbSummary = new StringBuilder();

                foreach (var kv in rootMap)
                {
                    var plan = new VisualHydratePlanSet.PrefabPlan { ResourcePath = kv.Key };
                    plan.Root = BuildNodePlan(kv.Value, "", raw, plan);
                    if (plan.Root != null)
                    {
                        planSet.Plans[kv.Key] = plan;
                        if (sbSummary.Length > 0) sbSummary.Append(", ");
                        sbSummary.AppendFormat("{0}({1}go/{2}img/{3}sp/{4}ext)",
                            ShortLabel(kv.Key), plan.TotalNodes, plan.TotalImages, plan.TotalSprites, plan.TotalExtras);
                    }
                }

                if (logInfo != null)
                {
                    logInfo(string.Format(
                        "Built visual hydrate plans for '{0}': roots={1} [{2}]",
                        themeName, planSet.Plans.Count, sbSummary.ToString()));
                }

                return planSet;
            }
            catch (Exception ex)
            {
                if (logWarn != null)
                    logWarn("VisualPrefabHydrator.BuildPlanSet failed: " + ex);
                return null;
            }
        }

        private static string ShortLabel(string path)
        {
            if (path == VisualBundleBuilder.PathMainBg) return "MainBG";
            if (path == VisualBundleBuilder.PathSubBg) return "SubBG";
            if (path == VisualBundleBuilder.PathChangeScreenMain) return "CS01";
            if (path == VisualBundleBuilder.PathChangeScreenSub) return "SubCS";
            return path;
        }

        /// <summary>
        /// Hydrates a prefab template OR a live instantiated GameObject using the pre-built plan.
        /// Runs Strategy 1 (Tree Walk) and automatically falls back to Strategy 2 (Flat Relative-Path Scan)
        /// if Strategy 1 misses any live Image components.
        /// </summary>
        public static HydrateResult HydrateRoot(
            GameObject liveRoot,
            string resourcePath,
            VisualHydratePlanSet planSet,
            ThemeAssetPack pack,
            Action<string> logWarn)
        {
            var res = new HydrateResult();
            if (liveRoot == null || planSet == null || pack == null || string.IsNullOrEmpty(resourcePath))
                return res;

            VisualHydratePlanSet.PrefabPlan plan;
            if (!planSet.Plans.TryGetValue(resourcePath, out plan) || plan == null || plan.Root == null)
                return res;

            try
            {
                res.RootChildCount = liveRoot.transform.childCount;
                var allLiveImages = liveRoot.GetComponentsInChildren<Image>(true);
                res.LiveImageCount = allLiveImages != null ? allLiveImages.Length : 0;

                // If Unity already deserialized the AssetBundle MonoBehaviours natively (sprites present!),
                // do NOT overwrite native colors/materials/alpha curves — only hydrate when sprites are missing!
                int alreadyBound = 0;
                if (allLiveImages != null)
                {
                    for (int i = 0; i < allLiveImages.Length; i++)
                    {
                        if (allLiveImages[i] != null && allLiveImages[i].sprite != null)
                            alreadyBound++;
                    }
                }
                if (alreadyBound > 0)
                {
                    res.HydratedImages = alreadyBound;
                    res.SpritesBound = alreadyBound;
                    res.Strategy = "native";
                    return res;
                }

                var hydratedImageIds = new HashSet<int>();
                var hydratedExtraIds = new HashSet<int>();
                var goMap = new Dictionary<long, GameObject>();
                var pendingSubBg = new List<KeyValuePair<SubBGController, VisualHydratePlanSet.SubBgData>>();

                // Strategy 1: Tree walk matching children by index+name (with name fallback)
                WalkAndHydrateNode(plan.Root, liveRoot, pack, res, hydratedImageIds, hydratedExtraIds, goMap, pendingSubBg);
                res.Strategy = "tree";

                // Strategy 2 (Failsafe): If Strategy 1 missed any live Images (e.g. prefab child mismatch),
                // scan GetComponentsInChildren<Transform>(true) directly by relative hierarchy path!
                if (res.LiveImageCount > 0 && res.HydratedImages < Math.Min(res.LiveImageCount, plan.TotalImages))
                {
                    HydrateByFlatPathScan(liveRoot, plan, pack, res, hydratedImageIds, hydratedExtraIds, goMap, pendingSubBg);
                    res.Strategy = res.HydratedImages > 0 ? "tree+flat" : "flat-miss";
                }

                // Pass 3: Resolve SubBGController GameObject references (_bgAnim, _bgSprite)
                for (int i = 0; i < pendingSubBg.Count; i++)
                {
                    var ctrl = pendingSubBg[i].Key;
                    var data = pendingSubBg[i].Value;
                    if (ctrl == null || data == null) continue;
                    GameObject animGo, spGo;
                    if (SubBgAnimField != null && goMap.TryGetValue(data.AnimGoPid, out animGo))
                        SubBgAnimField.SetValue(ctrl, animGo);
                    if (SubBgSpriteField != null && goMap.TryGetValue(data.SpriteGoPid, out spGo))
                        SubBgSpriteField.SetValue(ctrl, spGo);
                    res.HydratedExtras++;
                }
            }
            catch (Exception ex)
            {
                if (logWarn != null)
                    logWarn("VisualPrefabHydrator.HydrateRoot failed for " + resourcePath + ": " + ex);
            }

            return res;
        }

        private static void WalkAndHydrateNode(
            VisualHydratePlanSet.NodePlan node,
            GameObject liveGo,
            ThemeAssetPack pack,
            HydrateResult res,
            HashSet<int> hydratedImageIds,
            HashSet<int> hydratedExtraIds,
            Dictionary<long, GameObject> goMap,
            List<KeyValuePair<SubBGController, VisualHydratePlanSet.SubBgData>> pendingSubBg)
        {
            if (node == null || liveGo == null) return;

            goMap[node.PathID] = liveGo;
            HydrateComponentsOnGo(node, liveGo, pack, res, hydratedImageIds, hydratedExtraIds, pendingSubBg);

            int serCount = node.Children.Count;
            if (serCount == 0) return;

            Transform liveTr = liveGo.transform;
            int liveCount = liveTr.childCount;
            if (liveCount == 0) return;

            if (serCount == liveCount)
            {
                for (int k = 0; k < serCount; k++)
                {
                    WalkAndHydrateNode(node.Children[k], liveTr.GetChild(k).gameObject, pack, res, hydratedImageIds, hydratedExtraIds, goMap, pendingSubBg);
                }
                return;
            }

            // Fallback when child counts differ: match by exact name in occurrence order
            var usedLive = new bool[liveCount];
            for (int k = 0; k < serCount; k++)
            {
                var chNode = node.Children[k];
                int matchIdx = -1;
                if (k < liveCount && !usedLive[k] && string.Equals(liveTr.GetChild(k).name, chNode.Name, StringComparison.Ordinal))
                {
                    matchIdx = k;
                }
                else
                {
                    for (int j = 0; j < liveCount; j++)
                    {
                        if (!usedLive[j] && string.Equals(liveTr.GetChild(j).name, chNode.Name, StringComparison.Ordinal))
                        {
                            matchIdx = j;
                            break;
                        }
                    }
                }
                if (matchIdx >= 0)
                {
                    usedLive[matchIdx] = true;
                    WalkAndHydrateNode(chNode, liveTr.GetChild(matchIdx).gameObject, pack, res, hydratedImageIds, hydratedExtraIds, goMap, pendingSubBg);
                }
            }
        }

        private static void HydrateByFlatPathScan(
            GameObject liveRoot,
            VisualHydratePlanSet.PrefabPlan plan,
            ThemeAssetPack pack,
            HydrateResult res,
            HashSet<int> hydratedImageIds,
            HashSet<int> hydratedExtraIds,
            Dictionary<long, GameObject> goMap,
            List<KeyValuePair<SubBGController, VisualHydratePlanSet.SubBgData>> pendingSubBg)
        {
            var allTransforms = liveRoot.GetComponentsInChildren<Transform>(true);
            if (allTransforms == null || allTransforms.Length == 0) return;

            Transform rootTr = liveRoot.transform;
            var pathCursor = new Dictionary<string, int>(StringComparer.Ordinal);
            var nameCursor = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < allTransforms.Length; i++)
            {
                Transform tr = allTransforms[i];
                if (tr == null) continue;

                string relPath = ComputeRelativePath(rootTr, tr);
                VisualHydratePlanSet.NodePlan matched = null;

                List<VisualHydratePlanSet.NodePlan> list;
                if (plan.NodesByRelPath.TryGetValue(relPath, out list) && list.Count > 0)
                {
                    int idx;
                    pathCursor.TryGetValue(relPath, out idx);
                    matched = list[idx < list.Count ? idx : (list.Count - 1)];
                    pathCursor[relPath] = idx + 1;
                }
                else if (plan.NodesByName.TryGetValue(tr.name, out list) && list.Count > 0)
                {
                    int idx;
                    nameCursor.TryGetValue(tr.name, out idx);
                    matched = list[idx < list.Count ? idx : (list.Count - 1)];
                    nameCursor[tr.name] = idx + 1;
                }

                if (matched != null)
                {
                    goMap[matched.PathID] = tr.gameObject;
                    HydrateComponentsOnGo(matched, tr.gameObject, pack, res, hydratedImageIds, hydratedExtraIds, pendingSubBg);
                }
            }
        }

        private static string ComputeRelativePath(Transform rootTr, Transform target)
        {
            if (target == rootTr) return "";
            var parts = new List<string>(8);
            Transform cur = target;
            while (cur != null && cur != rootTr)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        private static void HydrateComponentsOnGo(
            VisualHydratePlanSet.NodePlan node,
            GameObject liveGo,
            ThemeAssetPack pack,
            HydrateResult res,
            HashSet<int> hydratedImageIds,
            HashSet<int> hydratedExtraIds,
            List<KeyValuePair<SubBGController, VisualHydratePlanSet.SubBgData>> pendingSubBg)
        {
            if (node.Images.Count > 0)
            {
                var liveImages = liveGo.GetComponents<Image>();
                int n = Math.Min(node.Images.Count, liveImages.Length);
                for (int i = 0; i < n; i++)
                {
                    Image img = liveImages[i];
                    if (img == null) continue;
                    int iid = img.GetInstanceID();
                    if (!hydratedImageIds.Add(iid)) continue;
                    ApplyImageData(img, node.Images[i], pack, res);
                }
            }

            if (node.Gradients.Count > 0)
            {
                var liveGrads = liveGo.GetComponents<ExpansionImage.GradientColor>();
                int n = Math.Min(node.Gradients.Count, liveGrads.Length);
                for (int i = 0; i < n; i++)
                {
                    var g = liveGrads[i];
                    if (g == null) continue;
                    if (!hydratedExtraIds.Add(g.GetInstanceID())) continue;
                    ApplyGradientData(g, node.Gradients[i], res);
                }
            }

            if (node.Blends.Count > 0)
            {
                var liveBlends = liveGo.GetComponents<ExpansionImage.BlendImage>();
                int n = Math.Min(node.Blends.Count, liveBlends.Length);
                for (int i = 0; i < n; i++)
                {
                    var b = liveBlends[i];
                    if (b == null) continue;
                    if (!hydratedExtraIds.Add(b.GetInstanceID())) continue;
                    ApplyBlendData(b, node.Blends[i], res);
                }
            }

            if (node.SubBgs.Count > 0)
            {
                var liveSubBgs = liveGo.GetComponents<SubBGController>();
                int n = Math.Min(node.SubBgs.Count, liveSubBgs.Length);
                for (int i = 0; i < n; i++)
                {
                    var s = liveSubBgs[i];
                    if (s == null) continue;
                    if (!hydratedExtraIds.Add(s.GetInstanceID())) continue;
                    pendingSubBg.Add(new KeyValuePair<SubBGController, VisualHydratePlanSet.SubBgData>(s, node.SubBgs[i]));
                }
            }
        }

        private static void ApplyImageData(Image img, VisualHydratePlanSet.ImageData data, ThemeAssetPack pack, HydrateResult res)
        {
            img.enabled = data.Enabled;
            img.color = data.Color;
            img.raycastTarget = data.RaycastTarget;

            if (data.SpritePathId != 0)
            {
                Sprite sp = pack.GetOrCreateSpriteByPathId(data.SpritePathId);
                if (sp != null)
                {
                    img.sprite = sp;
                    res.SpritesBound++;
                }
            }

            img.type = (Image.Type)data.ImageType;
            img.preserveAspect = data.PreserveAspect;
            img.fillCenter = data.FillCenter;
            img.fillMethod = (Image.FillMethod)data.FillMethod;
            img.fillAmount = data.FillAmount;
            img.fillClockwise = data.FillClockwise;
            img.fillOrigin = data.FillOrigin;

            res.HydratedImages++;

            if (data.IsMultiImage)
            {
                var multiImg = img as MultiImage;
                if (multiImg != null)
                {
                    if (MultiImageBlendTypeField != null)
                        MultiImageBlendTypeField.SetValue(multiImg, Enum.ToObject(MultiImageBlendTypeField.FieldType, data.MultiBlendType));
                    if (data.MultiImage2SpritePathId != 0 && MultiImageImage2Field != null)
                    {
                        Sprite sp2 = pack.GetOrCreateSpriteByPathId(data.MultiImage2SpritePathId);
                        if (sp2 != null)
                        {
                            MultiImageImage2Field.SetValue(multiImg, sp2);
                            res.SpritesBound++;
                        }
                    }
                    if (MultiImageColor2Field != null) MultiImageColor2Field.SetValue(multiImg, data.MultiColor2);
                    if (MultiImageMultiModeField != null)
                        MultiImageMultiModeField.SetValue(multiImg, Enum.ToObject(MultiImageMultiModeField.FieldType, data.MultiMode));
                    if (MultiImageUv2TypeField != null)
                        MultiImageUv2TypeField.SetValue(multiImg, Enum.ToObject(MultiImageUv2TypeField.FieldType, data.MultiUv2Type));
                    if (MultiImageUvScaleField != null) MultiImageUvScaleField.SetValue(multiImg, data.MultiUvScale);
                    if (MultiImageUv1ScaleField != null) MultiImageUv1ScaleField.SetValue(multiImg, data.MultiUv1Scale);
                    try { if (MultiImageSetMatParams != null) MultiImageSetMatParams.Invoke(multiImg, null); } catch { }
                    res.HydratedExtras++;
                }
            }
            else if (data.IsMultipleImage)
            {
                var multipleImg = img as MultipleImage;
                if (multipleImg != null)
                {
                    if (MultipleSelectIndexField != null) MultipleSelectIndexField.SetValue(multipleImg, data.MultipleSelectIndex);
                    if (MultipleUvRectField != null) MultipleUvRectField.SetValue(multipleImg, data.MultipleUvRect);
                    if (MultipleBlendTypeField != null)
                        MultipleBlendTypeField.SetValue(multipleImg, Enum.ToObject(MultipleBlendTypeField.FieldType, data.MultipleBlendType));
                    if (MultipleBlendModeField != null)
                        MultipleBlendModeField.SetValue(multipleImg, Enum.ToObject(MultipleBlendModeField.FieldType, data.MultipleBlendMode));

                    if (multipleImg.MultiSprites == null)
                        multipleImg.MultiSprites = new List<Sprite>();
                    else
                        multipleImg.MultiSprites.Clear();

                    if (data.MultipleSpritePathIds != null)
                    {
                        for (int k = 0; k < data.MultipleSpritePathIds.Count; k++)
                        {
                            long mp = data.MultipleSpritePathIds[k];
                            Sprite ms = mp != 0 ? pack.GetOrCreateSpriteByPathId(mp) : null;
                            multipleImg.MultiSprites.Add(ms);
                            if (ms != null) res.SpritesBound++;
                        }
                    }

                    if (data.MultipleSelectIndex >= 0 &&
                        data.MultipleSelectIndex < multipleImg.MultiSprites.Count &&
                        multipleImg.MultiSprites[data.MultipleSelectIndex] != null)
                    {
                        multipleImg.sprite = multipleImg.MultiSprites[data.MultipleSelectIndex];
                    }

                    res.HydratedExtras++;
                }
            }

            img.SetAllDirty();
        }

        private static void ApplyGradientData(ExpansionImage.GradientColor grad, VisualHydratePlanSet.GradientData data, HydrateResult res)
        {
            grad.enabled = data.Enabled;
            if (GradY1Field != null) GradY1Field.SetValue(grad, data.Y1);
            if (GradY2Field != null) GradY2Field.SetValue(grad, data.Y2);
            if (GradX1Field != null) GradX1Field.SetValue(grad, data.X1);
            if (GradX2Field != null) GradX2Field.SetValue(grad, data.X2);
            if (GradOffVField != null) GradOffVField.SetValue(grad, data.OffV);
            if (GradOffHField != null) GradOffHField.SetValue(grad, data.OffH);
            if (GradSplitField != null) GradSplitField.SetValue(grad, data.Split);
            res.HydratedExtras++;
        }

        private static void ApplyBlendData(ExpansionImage.BlendImage blend, VisualHydratePlanSet.BlendData data, HydrateResult res)
        {
            blend.enabled = data.Enabled;
            if (BlendImgTypeField != null)
                BlendImgTypeField.SetValue(blend, Enum.ToObject(BlendImgTypeField.FieldType, data.BlendType));
            if (BlendImgAddColorField != null)
                BlendImgAddColorField.SetValue(blend, data.AddColor);
            res.HydratedExtras++;
        }

        // ==================== Offline Plan Extraction ====================

        private static VisualHydratePlanSet.NodePlan BuildNodePlan(
            long goPid,
            string relPath,
            RawAssetsData raw,
            VisualHydratePlanSet.PrefabPlan plan)
        {
            SerializedObj goObj;
            if (!raw.Objects.TryGetValue(goPid, out goObj) || goObj.ClassID != 1)
                return null;

            byte[] buf = raw.Buf;
            int compCount = BitConverter.ToInt32(buf, goObj.Start);
            int p = goObj.Start + 4;
            long transformPid = 0;
            var mbs = new List<SerializedObj>();

            for (int i = 0; i < compCount && p + 12 <= goObj.Start + goObj.Size; i++)
            {
                int cf = BitConverter.ToInt32(buf, p);
                long cp = BitConverter.ToInt64(buf, p + 4);
                p += 12;
                if (cf != 0) continue;

                SerializedObj cobj;
                if (!raw.Objects.TryGetValue(cp, out cobj)) continue;
                if (cobj.ClassID == 4 || cobj.ClassID == 224)
                    transformPid = cp;
                else if (cobj.ClassID == 114)
                    mbs.Add(cobj);
            }

            // Read GameObject.m_Name: after m_Component vector + m_Layer(4)
            string goName = ReadGameObjectName(buf, goObj.Start, goObj.Size, compCount);

            var node = new VisualHydratePlanSet.NodePlan
            {
                PathID = goPid,
                Name = goName,
                RelativePath = relPath
            };
            plan.TotalNodes++;

            List<VisualHydratePlanSet.NodePlan> byPath;
            if (!plan.NodesByRelPath.TryGetValue(relPath, out byPath))
            {
                byPath = new List<VisualHydratePlanSet.NodePlan>();
                plan.NodesByRelPath[relPath] = byPath;
            }
            byPath.Add(node);

            if (!string.IsNullOrEmpty(goName))
            {
                List<VisualHydratePlanSet.NodePlan> byName;
                if (!plan.NodesByName.TryGetValue(goName, out byName))
                {
                    byName = new List<VisualHydratePlanSet.NodePlan>();
                    plan.NodesByName[goName] = byName;
                }
                byName.Add(node);
            }

            // Parse MonoBehaviours on this GameObject
            for (int i = 0; i < mbs.Count; i++)
            {
                var mb = mbs[i];
                string sid = mb.ScriptIdHex;
                if (sid == ScriptIdImage || sid == ScriptIdCustomImage || sid == ScriptIdMultiImage || sid == ScriptIdMultipleImage)
                {
                    var imgData = ParseImageData(buf, mb);
                    if (imgData != null)
                    {
                        node.Images.Add(imgData);
                        plan.TotalImages++;
                        if (imgData.SpritePathId != 0) plan.TotalSprites++;
                        if (imgData.IsMultiImage)
                        {
                            plan.TotalExtras++;
                            if (imgData.MultiImage2SpritePathId != 0) plan.TotalSprites++;
                        }
                        if (imgData.IsMultipleImage)
                        {
                            plan.TotalExtras++;
                            if (imgData.MultipleSpritePathIds != null)
                            {
                                for (int k = 0; k < imgData.MultipleSpritePathIds.Count; k++)
                                    if (imgData.MultipleSpritePathIds[k] != 0) plan.TotalSprites++;
                            }
                        }
                    }
                }
                else if (sid == ScriptIdGradientColor)
                {
                    var g = ParseGradientData(buf, mb);
                    if (g != null) { node.Gradients.Add(g); plan.TotalExtras++; }
                }
                else if (sid == ScriptIdBlendImage)
                {
                    var b = ParseBlendData(buf, mb);
                    if (b != null) { node.Blends.Add(b); plan.TotalExtras++; }
                }
                else if (sid == ScriptIdSubBgController)
                {
                    var s = ParseSubBgData(buf, mb);
                    if (s != null) { node.SubBgs.Add(s); plan.TotalExtras++; }
                }
            }

            // Recurse into children
            if (transformPid != 0)
            {
                SerializedObj trObj;
                if (raw.Objects.TryGetValue(transformPid, out trObj))
                {
                    int tp = trObj.Start + 52;
                    if (tp + 4 <= trObj.Start + trObj.Size)
                    {
                        int chCount = BitConverter.ToInt32(buf, tp);
                        tp += 4;
                        for (int k = 0; k < chCount && tp + 12 <= trObj.Start + trObj.Size; k++)
                        {
                            int chF = BitConverter.ToInt32(buf, tp);
                            long chTrPid = BitConverter.ToInt64(buf, tp + 4);
                            tp += 12;
                            if (chF != 0) continue;

                            SerializedObj chTrObj;
                            if (raw.Objects.TryGetValue(chTrPid, out chTrObj))
                            {
                                long chGoPid = BitConverter.ToInt64(buf, chTrObj.Start + 4);
                                SerializedObj chGoObj;
                                string chName = "";
                                if (raw.Objects.TryGetValue(chGoPid, out chGoObj) && chGoObj.ClassID == 1)
                                {
                                    int chCc = BitConverter.ToInt32(buf, chGoObj.Start);
                                    chName = ReadGameObjectName(buf, chGoObj.Start, chGoObj.Size, chCc);
                                }
                                string childRel = string.IsNullOrEmpty(relPath) ? chName : (relPath + "/" + chName);
                                var chNode = BuildNodePlan(chGoPid, childRel, raw, plan);
                                if (chNode != null) node.Children.Add(chNode);
                            }
                        }
                    }
                }
            }

            return node;
        }

        private static string ReadGameObjectName(byte[] buf, int start, int size, int compCount)
        {
            int p = start + 4 + compCount * 12 + 4; // m_Layer(4) -> m_Name
            if (p + 4 > start + size) return string.Empty;
            int len = BitConverter.ToInt32(buf, p);
            p += 4;
            if (len <= 0 || p + len > start + size) return string.Empty;
            return Encoding.UTF8.GetString(buf, p, len);
        }

        private static VisualHydratePlanSet.ImageData ParseImageData(byte[] buf, SerializedObj mb)
        {
            int start = mb.Start;
            int end = start + mb.Size;
            if (mb.Size < 64) return null;

            bool enabled = buf[start + 12] != 0;
            int p = SkipAlignedString(buf, start + 28);
            if (p + 36 > end) return null;

            p += 12; // m_Material
            Color col = ReadColor(buf, p); p += 16;
            bool raycast = buf[p] != 0; p += 4;

            if (p + 4 > end) return null;
            int callCount = BitConverter.ToInt32(buf, p); p += 4;
            if (callCount != 0) return null;
            p = SkipAlignedString(buf, p);

            if (p + 12 > end) return null;
            int spFile = BitConverter.ToInt32(buf, p);
            long spPid = BitConverter.ToInt64(buf, p + 4);
            p += 12;

            var d = new VisualHydratePlanSet.ImageData
            {
                Enabled = enabled,
                Color = col,
                RaycastTarget = raycast,
                SpritePathId = (spFile == 0) ? spPid : 0L,
                FillCenter = true,
                FillAmount = 1f,
                FillClockwise = true
            };

            if (p + 32 <= end)
            {
                d.ImageType = BitConverter.ToInt32(buf, p);
                d.PreserveAspect = buf[p + 4] != 0;
                d.FillCenter = buf[p + 8] != 0;
                d.FillMethod = BitConverter.ToInt32(buf, p + 12);
                d.FillAmount = BitConverter.ToSingle(buf, p + 16);
                d.FillClockwise = buf[p + 20] != 0;
                d.FillOrigin = BitConverter.ToInt32(buf, p + 24);
                p += 32;
            }

            if (mb.ScriptIdHex == ScriptIdMultiImage && p + 72 <= end)
            {
                d.IsMultiImage = true;
                d.MultiBlendType = BitConverter.ToInt32(buf, p); p += 4;
                int sp2F = BitConverter.ToInt32(buf, p);
                long sp2P = BitConverter.ToInt64(buf, p + 4); p += 12;
                d.MultiImage2SpritePathId = (sp2F == 0) ? sp2P : 0L;
                d.MultiColor2 = ReadColor(buf, p); p += 16;
                d.MultiMode = BitConverter.ToInt32(buf, p); p += 4;
                d.MultiUv2Type = BitConverter.ToInt32(buf, p); p += 4;
                d.MultiUvScale = ReadRect(buf, p); p += 16;
                d.MultiUv1Scale = ReadRect(buf, p); p += 16;
            }
            else if (mb.ScriptIdHex == ScriptIdMultipleImage && p + 32 <= end)
            {
                d.IsMultipleImage = true;
                d.MultipleSelectIndex = BitConverter.ToInt32(buf, p); p += 4;
                d.MultipleUvRect = ReadRect(buf, p); p += 16;
                d.MultipleBlendType = BitConverter.ToInt32(buf, p); p += 4;
                d.MultipleBlendMode = BitConverter.ToInt32(buf, p); p += 4;
                int count = BitConverter.ToInt32(buf, p); p += 4;
                d.MultipleSpritePathIds = new List<long>(count);
                for (int k = 0; k < count && p + 12 <= end; k++)
                {
                    int mf = BitConverter.ToInt32(buf, p);
                    long mp = BitConverter.ToInt64(buf, p + 4);
                    p += 12;
                    d.MultipleSpritePathIds.Add(mf == 0 ? mp : 0L);
                }
            }

            return d;
        }

        private static VisualHydratePlanSet.GradientData ParseGradientData(byte[] buf, SerializedObj mb)
        {
            if (mb.Size < 105) return null;
            int p = SkipAlignedString(buf, mb.Start + 28);
            if (p + 73 > mb.Start + mb.Size) return null;
            return new VisualHydratePlanSet.GradientData
            {
                Enabled = buf[mb.Start + 12] != 0,
                Y1 = ReadColor(buf, p),
                Y2 = ReadColor(buf, p + 16),
                X1 = ReadColor(buf, p + 32),
                X2 = ReadColor(buf, p + 48),
                OffV = BitConverter.ToSingle(buf, p + 64),
                OffH = BitConverter.ToSingle(buf, p + 68),
                Split = buf[p + 72] != 0
            };
        }

        private static VisualHydratePlanSet.BlendData ParseBlendData(byte[] buf, SerializedObj mb)
        {
            if (mb.Size < 52) return null;
            int p = SkipAlignedString(buf, mb.Start + 28);
            if (p + 20 > mb.Start + mb.Size) return null;
            return new VisualHydratePlanSet.BlendData
            {
                Enabled = buf[mb.Start + 12] != 0,
                BlendType = BitConverter.ToInt32(buf, p),
                AddColor = ReadColor(buf, p + 4)
            };
        }

        private static VisualHydratePlanSet.SubBgData ParseSubBgData(byte[] buf, SerializedObj mb)
        {
            int p = SkipAlignedString(buf, mb.Start + 28);
            if (p + 24 > mb.Start + mb.Size) return null;
            return new VisualHydratePlanSet.SubBgData
            {
                AnimGoPid = BitConverter.ToInt64(buf, p + 4),
                SpriteGoPid = BitConverter.ToInt64(buf, p + 16)
            };
        }

        private static RawAssetsData LoadRawAssetsData(string resPath)
        {
            byte[] buf = File.ReadAllBytes(resPath);
            var objs = new Dictionary<long, SerializedObj>();

            using (var ms = new MemoryStream(buf))
            using (var br = new BinaryReader(ms))
            {
                ReadUInt32BE(br);
                ReadUInt32BE(br);
                ReadUInt32BE(br);
                uint dataOffset = ReadUInt32BE(br);
                br.ReadBytes(4);
                ReadNullTerminatedString(br);
                br.ReadInt32();
                br.ReadByte();

                int tc = br.ReadInt32();
                int[] classIds = new int[tc];
                string[] scriptIds = new string[tc];
                for (int i = 0; i < tc; i++)
                {
                    int cid = br.ReadInt32();
                    br.ReadByte();
                    br.ReadInt16();
                    string sid = null;
                    if (cid == 114)
                        sid = BytesToHex(br.ReadBytes(16));
                    br.ReadBytes(16);
                    classIds[i] = cid;
                    scriptIds[i] = sid;
                }

                int oc = br.ReadInt32();
                for (int i = 0; i < oc; i++)
                {
                    Align4(ms);
                    long pid = br.ReadInt64();
                    uint bs = br.ReadUInt32();
                    uint sz = br.ReadUInt32();
                    int tid = br.ReadInt32();
                    int cid = classIds[tid];
                    if (cid == 1 || cid == 4 || cid == 224 || cid == 114)
                    {
                        objs[pid] = new SerializedObj
                        {
                            PathID = pid,
                            Start = (int)(dataOffset + bs),
                            Size = (int)sz,
                            ClassID = cid,
                            ScriptIdHex = scriptIds[tid]
                        };
                    }
                }
            }

            return new RawAssetsData { Buf = buf, Objects = objs };
        }

        private static Dictionary<string, long> FindPrefabRoots(string ggmPath, RawAssetsData raw)
        {
            var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                VisualBundleBuilder.PathMainBg,
                VisualBundleBuilder.PathSubBg,
                VisualBundleBuilder.PathChangeScreenMain,
                VisualBundleBuilder.PathChangeScreenAlt,
                VisualBundleBuilder.PathChangeScreenSub
            };

            byte[] buf = File.ReadAllBytes(ggmPath);
            using (var ms = new MemoryStream(buf))
            using (var br = new BinaryReader(ms))
            {
                ReadUInt32BE(br); ReadUInt32BE(br); ReadUInt32BE(br);
                uint dataOffset = ReadUInt32BE(br);
                br.ReadBytes(4);
                ReadNullTerminatedString(br);
                br.ReadInt32();
                br.ReadByte();

                int tc = br.ReadInt32();
                int[] cids = new int[tc];
                for (int i = 0; i < tc; i++)
                {
                    int c = br.ReadInt32(); br.ReadByte(); br.ReadInt16();
                    if (c == 114) ms.Seek(16, SeekOrigin.Current);
                    ms.Seek(16, SeekOrigin.Current);
                    cids[i] = c;
                }

                int oc = br.ReadInt32();
                long rmStart = -1;
                for (int i = 0; i < oc; i++)
                {
                    Align4(ms);
                    br.ReadInt64();
                    uint bs = br.ReadUInt32();
                    br.ReadUInt32();
                    int tid = br.ReadInt32();
                    if (cids[tid] == 147) rmStart = dataOffset + bs;
                }

                int sc = br.ReadInt32();
                for (int i = 0; i < sc; i++) { br.ReadInt32(); Align4(ms); br.ReadInt64(); }

                int ec = br.ReadInt32();
                int resFileId = -1;
                for (int i = 0; i < ec; i++)
                {
                    ReadNullTerminatedString(br);
                    ms.Seek(20, SeekOrigin.Current);
                    string ext = ReadNullTerminatedString(br);
                    if (string.Equals(ext, "resources.assets", StringComparison.OrdinalIgnoreCase))
                        resFileId = i + 1;
                }

                if (rmStart >= 0 && resFileId > 0)
                {
                    ms.Seek(rmStart, SeekOrigin.Begin);
                    int cnt = br.ReadInt32();
                    for (int i = 0; i < cnt; i++)
                    {
                        string key = ReadAlignedString(br);
                        int fid = br.ReadInt32();
                        long pid = br.ReadInt64();
                        if (fid != resFileId || string.IsNullOrEmpty(key)) continue;
                        string norm = key.Replace('\\', '/').ToLowerInvariant();
                        SerializedObj o;
                        if (targets.Contains(norm) && raw.Objects.TryGetValue(pid, out o) && o.ClassID == 1)
                            result[norm] = pid;
                    }
                }
            }

            return result;
        }

        private static Color ReadColor(byte[] buf, int p)
        {
            return new Color(
                BitConverter.ToSingle(buf, p),
                BitConverter.ToSingle(buf, p + 4),
                BitConverter.ToSingle(buf, p + 8),
                BitConverter.ToSingle(buf, p + 12));
        }

        private static Rect ReadRect(byte[] buf, int p)
        {
            return new Rect(
                BitConverter.ToSingle(buf, p),
                BitConverter.ToSingle(buf, p + 4),
                BitConverter.ToSingle(buf, p + 8),
                BitConverter.ToSingle(buf, p + 12));
        }

        private static int SkipAlignedString(byte[] buf, int off)
        {
            if (off + 4 > buf.Length) return buf.Length;
            int len = BitConverter.ToInt32(buf, off);
            off += 4;
            if (len <= 0) return off;
            off += len;
            return (off + 3) & ~3;
        }

        private static uint ReadUInt32BE(BinaryReader br)
        {
            byte[] b = br.ReadBytes(4);
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        private static void Align4(Stream s)
        {
            long r = s.Position & 3L;
            if (r != 0) s.Seek(4L - r, SeekOrigin.Current);
        }

        private static string ReadNullTerminatedString(BinaryReader br)
        {
            var list = new List<byte>(32);
            while (true)
            {
                int b = br.BaseStream.ReadByte();
                if (b <= 0) break;
                list.Add((byte)b);
            }
            return Encoding.UTF8.GetString(list.ToArray());
        }

        private static string ReadAlignedString(BinaryReader br)
        {
            int len = br.ReadInt32();
            if (len <= 0) return string.Empty;
            byte[] b = br.ReadBytes(len);
            Align4(br.BaseStream);
            return Encoding.UTF8.GetString(b);
        }

        private static string BytesToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
