using System;
using System.Collections.Generic;
using System.Reflection;
using MaiMaiUIThemeSwitcher.Assets;
using UI;
using UnityEngine;
using UnityEngine.UI;

namespace MaiMaiUIThemeSwitcher.Runtime
{
    /// <summary>
    /// Stores original references for persistent UI components and static caches
    /// so everything can be 100% losslessly restored when returning to AdvertiseProcess.
    /// </summary>
    public sealed class RestoreSnapshot
    {
        private readonly List<Action> _restoreActions = new List<Action>();

        public int Count { get { return _restoreActions.Count; } }

        public void Add(Action restoreAction)
        {
            if (restoreAction != null)
                _restoreActions.Add(restoreAction);
        }

        public void RestoreAll()
        {
            for (int i = _restoreActions.Count - 1; i >= 0; i--)
            {
                try { _restoreActions[i](); }
                catch { /* Component might already be destroyed by Unity */ }
            }
            _restoreActions.Clear();
        }
    }

    public static class UiSwapper
    {
        private static readonly FieldInfo MultiImageImage2Field =
            typeof(MultiImage).GetField("_image2", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo MultiImageSetMatParamsMethod =
            typeof(MultiImage).GetMethod("SetMaterialParamaters", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly FieldInfo ExpansionSpriteField =
            typeof(ExpansionImage.ExpansionImage).GetField("_expantionSprite", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo ExpansionSetMatParamsMethod =
            typeof(ExpansionImage.ExpansionImage).GetMethod("SetMaterialParamaters", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly FieldInfo SpriteCounterSheetField =
            typeof(SpriteCounter).GetField("spriteSheet", BindingFlags.Instance | BindingFlags.NonPublic);

        // ButtonControllerBase static cache fields
        private static readonly FieldInfo FlatButtonParamField =
            typeof(ButtonControllerBase).GetField("FlatButtonParam", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo ArrowSpriteField =
            typeof(ButtonControllerBase).GetField("ArrowSprite", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo ArrowSelectorSpriteField =
            typeof(ButtonControllerBase).GetField("ArrowSelectorSprite", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        // CommonPrefab static cache fields
        private static readonly FieldInfo CommonTimerPrefabField =
            typeof(CommonPrefab).GetField("_timerPrefab", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo CircleButtonPrefabField =
            typeof(CommonPrefab).GetField("_circleButtonPrefab", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo FlatButtonPrefabField =
            typeof(CommonPrefab).GetField("_flatButtonPrefab", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo MusicLevelSheetField =
            typeof(CommonPrefab).GetField("_musicLevelSheetTable", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo UtageMusicLevelSheetField =
            typeof(CommonPrefab).GetField("_utageMusicLevelSheetTable", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo AchieveSheetField =
            typeof(CommonPrefab).GetField("_achieveSheetTable", BindingFlags.Static | BindingFlags.NonPublic);

        // Guard against double-shifting persistent layout elements (IMG_DXRating / UI_TrackNumber)
        private static readonly HashSet<int> AdjustedLayoutIds = new HashSet<int>();

        public static void ClearLayoutTracking()
        {
            AdjustedLayoutIds.Clear();
        }

        /// <summary>
        /// Walks a GameObject hierarchy and swaps all matched Sprites/Textures to the active theme.
        /// If snapshot != null, records every change for lossless restoration later.
        /// </summary>
        public static int ApplyToHierarchy(GameObject root, ThemeAssetPack pack, string contextPrefix, RestoreSnapshot snapshot = null)
        {
            if (root == null || pack == null)
                return 0;

            int swappedCount = 0;

            // 1. Image (includes MultipleImage, MultiImage, ExpansionImage subclasses, CustomImage)
            var images = root.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < images.Length; i++)
            {
                Image img = images[i];
                if (img == null) continue;

                // Primary sprite
                Sprite origSprite = img.sprite;
                if (origSprite != null)
                {
                    Sprite replacement = pack.TryGetSpriteForExisting(origSprite, contextPrefix);
                    if (replacement != null && replacement != origSprite)
                    {
                        if (snapshot != null)
                        {
                            Image captured = img;
                            Sprite saved = origSprite;
                            snapshot.Add(() => { if (captured != null) captured.sprite = saved; });
                        }
                        img.sprite = replacement;
                        swappedCount++;
                    }
                }

                // UI.MultipleImage -> MultiSprites list
                var multipleImg = img as MultipleImage;
                if (multipleImg != null && multipleImg.MultiSprites != null && multipleImg.MultiSprites.Count > 0)
                {
                    var list = multipleImg.MultiSprites;
                    for (int k = 0; k < list.Count; k++)
                    {
                        Sprite ms = list[k];
                        if (ms == null) continue;
                        Sprite rep = pack.TryGetSpriteForExisting(ms, contextPrefix);
                        if (rep != null && rep != ms)
                        {
                            if (snapshot != null)
                            {
                                var capturedList = list;
                                int idx = k;
                                Sprite saved = ms;
                                snapshot.Add(() => { if (capturedList != null && idx < capturedList.Count) capturedList[idx] = saved; });
                            }
                            list[k] = rep;
                            swappedCount++;
                        }
                    }
                }

                // UI.MultiImage -> _image2
                var multiImg = img as MultiImage;
                if (multiImg != null && MultiImageImage2Field != null)
                {
                    var orig2 = MultiImageImage2Field.GetValue(multiImg) as Sprite;
                    if (orig2 != null)
                    {
                        Sprite rep2 = pack.TryGetSpriteForExisting(orig2, contextPrefix);
                        if (rep2 != null && rep2 != orig2)
                        {
                            if (snapshot != null)
                            {
                                MultiImage captured = multiImg;
                                Sprite saved = orig2;
                                snapshot.Add(() =>
                                {
                                    if (captured != null)
                                    {
                                        MultiImageImage2Field.SetValue(captured, saved);
                                        if (MultiImageSetMatParamsMethod != null) MultiImageSetMatParamsMethod.Invoke(captured, null);
                                        captured.SetAllDirty();
                                    }
                                });
                            }
                            MultiImageImage2Field.SetValue(multiImg, rep2);
                            if (MultiImageSetMatParamsMethod != null) MultiImageSetMatParamsMethod.Invoke(multiImg, null);
                            multiImg.SetAllDirty();
                            swappedCount++;
                        }
                    }
                }

                // ExpansionImage.ExpansionImage -> _expantionSprite
                var expImg = img as ExpansionImage.ExpansionImage;
                if (expImg != null && ExpansionSpriteField != null)
                {
                    var origExp = ExpansionSpriteField.GetValue(expImg) as Sprite;
                    if (origExp != null)
                    {
                        Sprite repExp = pack.TryGetSpriteForExisting(origExp, contextPrefix);
                        if (repExp != null && repExp != origExp)
                        {
                            if (snapshot != null)
                            {
                                var captured = expImg;
                                Sprite saved = origExp;
                                snapshot.Add(() =>
                                {
                                    if (captured != null)
                                    {
                                        ExpansionSpriteField.SetValue(captured, saved);
                                        if (ExpansionSetMatParamsMethod != null) ExpansionSetMatParamsMethod.Invoke(captured, null);
                                        captured.SetAllDirty();
                                    }
                                });
                            }
                            ExpansionSpriteField.SetValue(expImg, repExp);
                            if (ExpansionSetMatParamsMethod != null) ExpansionSetMatParamsMethod.Invoke(expImg, null);
                            expImg.SetAllDirty();
                            swappedCount++;
                        }
                    }
                }
            }

            // 2. RawImage -> texture
            var rawImages = root.GetComponentsInChildren<RawImage>(true);
            for (int i = 0; i < rawImages.Length; i++)
            {
                RawImage ri = rawImages[i];
                if (ri == null || ri.texture == null) continue;
                Texture origTex = ri.texture;
                Texture2D repTex = pack.TryGetTextureForExisting(origTex, contextPrefix);
                if (repTex != null && repTex != origTex)
                {
                    if (snapshot != null)
                    {
                        RawImage captured = ri;
                        Texture saved = origTex;
                        snapshot.Add(() => { if (captured != null) captured.texture = saved; });
                    }
                    ri.texture = repTex;
                    swappedCount++;
                }
            }

            // 3. SpriteRenderer -> sprite
            var renderers = root.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                SpriteRenderer sr = renderers[i];
                if (sr == null || sr.sprite == null) continue;
                Sprite origSp = sr.sprite;
                Sprite repSp = pack.TryGetSpriteForExisting(origSp, contextPrefix);
                if (repSp != null && repSp != origSp)
                {
                    if (snapshot != null)
                    {
                        SpriteRenderer captured = sr;
                        Sprite saved = origSp;
                        snapshot.Add(() => { if (captured != null) captured.sprite = saved; });
                    }
                    sr.sprite = repSp;
                    swappedCount++;
                }
            }

            // 4. SpriteCounter -> spriteSheet[]
            if (SpriteCounterSheetField != null)
            {
                var counters = root.GetComponentsInChildren<SpriteCounter>(true);
                for (int i = 0; i < counters.Length; i++)
                {
                    SpriteCounter sc = counters[i];
                    if (sc == null) continue;
                    var sheet = SpriteCounterSheetField.GetValue(sc) as Sprite[];
                    if (sheet == null || sheet.Length == 0) continue;

                    bool anyChanged = false;
                    Sprite[] cloneOrig = null;
                    for (int k = 0; k < sheet.Length; k++)
                    {
                        Sprite s = sheet[k];
                        if (s == null) continue;
                        Sprite rep = pack.TryGetSpriteForExisting(s, contextPrefix);
                        if (rep != null && rep != s)
                        {
                            if (!anyChanged)
                            {
                                anyChanged = true;
                                if (snapshot != null) cloneOrig = (Sprite[])sheet.Clone();
                            }
                            sheet[k] = rep;
                            swappedCount++;
                        }
                    }

                    if (anyChanged)
                    {
                        if (snapshot != null && cloneOrig != null)
                        {
                            SpriteCounter captured = sc;
                            Sprite[] saved = cloneOrig;
                            snapshot.Add(() =>
                            {
                                if (captured != null)
                                {
                                    SpriteCounterSheetField.SetValue(captured, saved);
                                    captured.SetAllDirty();
                                }
                            });
                        }
                        sc.SetAllDirty();
                    }
                }
            }

            // 5. Cross-version layout alignment (DXRating NUM_Rateing offset & CommonMonitor UI_TrackNumber size/positions)
            if (pack.Layout != null)
            {
                swappedCount += ApplyCrossVersionLayoutAdjustments(root, pack.Layout, snapshot);
            }

            return swappedCount;
        }

        private static int ApplyCrossVersionLayoutAdjustments(GameObject root, ThemeLayoutMetadata layout, RestoreSnapshot snapshot)
        {
            int adjusted = 0;
            var transforms = root.GetComponentsInChildren<RectTransform>(true);
            if (transforms == null) return 0;

            for (int i = 0; i < transforms.Length; i++)
            {
                RectTransform rt = transforms[i];
                if (rt == null) continue;
                string nm = rt.name;

                // A. IMG_DXRating: 1.65+ added IMG_RatingStar and shifted NUM_Rateing left by ~8.8px (S) / ~34.5px (L).
                // For themes without IMG_RatingStar (1.15 ~ 1.60), shift NUM_Rateing back right into the digit slots!
                if (!layout.HasRatingStar && string.Equals(nm, "IMG_DXRating", StringComparison.Ordinal))
                {
                    int id = rt.GetInstanceID();
                    if (!AdjustedLayoutIds.Contains(id))
                    {
                        Transform starTr = rt.Find("IMG_RatingStar");
                        Transform numTr = rt.Find("NUM_Rateing") ?? rt.Find("NUM_Rating");
                        RectTransform numRt = numTr as RectTransform;
                        if (starTr != null && numRt != null)
                        {
                            AdjustedLayoutIds.Add(id);
                            float dx = rt.sizeDelta.x > 260f ? 34.5f : 8.8f;
                            Vector2 origPos = numRt.anchoredPosition;
                            bool origStarActive = starTr.gameObject.activeSelf;

                            numRt.anchoredPosition = new Vector2(origPos.x + dx, origPos.y);
                            starTr.gameObject.SetActive(false);

                            if (snapshot != null)
                            {
                                int capId = id;
                                RectTransform capNum = numRt;
                                Vector2 capPos = origPos;
                                GameObject capStar = starTr.gameObject;
                                bool capStarAct = origStarActive;
                                snapshot.Add(() =>
                                {
                                    AdjustedLayoutIds.Remove(capId);
                                    if (capNum != null) capNum.anchoredPosition = capPos;
                                    if (capStar != null) capStar.SetActive(capStarAct);
                                });
                            }
                            adjusted++;
                        }
                    }
                }
                // B. CommonMonitor UI_TrackNumber: 1.15~1.30 use 272x76 ribbon with different digit positions/scales vs 1.55+ (260x52)
                else if (layout.HasSubTrackLayout && string.Equals(nm, "UI_TrackNumber", StringComparison.Ordinal))
                {
                    int id = rt.GetInstanceID();
                    if (!AdjustedLayoutIds.Contains(id))
                    {
                        var molRt = rt.Find("IMG_Molecule") as RectTransform;
                        var denRt = rt.Find("IMG_Denominator") as RectTransform;
                        if (molRt != null && denRt != null)
                        {
                            AdjustedLayoutIds.Add(id);

                            ApplyRectSize(rt, layout.TrackBarSize, snapshot, id);
                            ApplyRectPos(molRt, layout.MoleculePos, snapshot);
                            ApplyCounterScale0(molRt.GetComponent<SpriteCounter>(), layout.MoleculeScale, snapshot);
                            ApplyRectPos(denRt, layout.DenominatorPos, snapshot);
                            ApplyCounterScale0(denRt.GetComponent<SpriteCounter>(), layout.DenominatorScale, snapshot);

                            var freeRt = rt.Find("Freedom") as RectTransform;
                            if (freeRt != null)
                            {
                                if (layout.HasFreedom) ApplyRectPos(freeRt, layout.FreedomPos, snapshot);
                                var baseRt = freeRt.Find("Base") as RectTransform;
                                if (baseRt != null && layout.HasFreedomBase)
                                {
                                    ApplyRectPos(baseRt, layout.FreedomBasePos, snapshot);
                                    ApplyRectSize(baseRt, layout.FreedomBaseSize, snapshot, 0);
                                }
                                var numRt = freeRt.Find("NUM_Track") as RectTransform;
                                if (numRt != null && layout.HasFreedomNum)
                                    ApplyRectPos(numRt, layout.FreedomNumPos, snapshot);
                            }

                            adjusted++;
                        }
                    }
                }
            }

            return adjusted;
        }

        private static void ApplyRectPos(RectTransform rt, Vector2 newPos, RestoreSnapshot snapshot)
        {
            if (rt == null) return;
            Vector2 orig = rt.anchoredPosition;
            if ((orig - newPos).sqrMagnitude < 0.001f) return;
            rt.anchoredPosition = newPos;
            if (snapshot != null)
            {
                RectTransform cap = rt;
                Vector2 saved = orig;
                snapshot.Add(() => { if (cap != null) cap.anchoredPosition = saved; });
            }
        }

        private static void ApplyRectSize(RectTransform rt, Vector2 newSize, RestoreSnapshot snapshot, int trackingId)
        {
            if (rt == null) return;
            Vector2 orig = rt.sizeDelta;
            if ((orig - newSize).sqrMagnitude < 0.001f)
            {
                if (trackingId != 0 && snapshot != null)
                {
                    int capId = trackingId;
                    snapshot.Add(() => AdjustedLayoutIds.Remove(capId));
                }
                return;
            }
            rt.sizeDelta = newSize;
            if (snapshot != null)
            {
                RectTransform cap = rt;
                Vector2 saved = orig;
                int capId = trackingId;
                snapshot.Add(() =>
                {
                    if (capId != 0) AdjustedLayoutIds.Remove(capId);
                    if (cap != null) cap.sizeDelta = saved;
                });
            }
        }

        private static void ApplyCounterScale0(SpriteCounter sc, float newScale, RestoreSnapshot snapshot)
        {
            if (sc == null || sc.FrameList == null || sc.FrameList.Count == 0 || newScale <= 0.05f) return;
            float orig = sc.FrameList[0].Scale;
            if (Mathf.Abs(orig - newScale) < 0.005f) return;
            sc.FrameList[0].Scale = newScale;
            sc.SetAllDirty();
            if (snapshot != null)
            {
                SpriteCounter cap = sc;
                float saved = orig;
                snapshot.Add(() =>
                {
                    if (cap != null && cap.FrameList != null && cap.FrameList.Count > 0)
                    {
                        cap.FrameList[0].Scale = saved;
                        cap.SetAllDirty();
                    }
                });
            }
        }

        /// <summary>
        /// Swap ButtonControllerBase's static FlatButtonParam / ArrowSprite caches,
        /// recording everything in the snapshot so Advertise/Entry buttons restore cleanly.
        /// </summary>
        public static int SwapStaticButtonCaches(ThemeAssetPack pack, RestoreSnapshot snapshot)
        {
            if (pack == null || snapshot == null)
                return 0;

            int swapped = 0;

            // Ensure default button resources are loaded before snapshotting
            try { ButtonControllerBase.LoadDefaultResources(); } catch { }

            if (FlatButtonParamField != null)
            {
                var arr = FlatButtonParamField.GetValue(null) as ButtonControllerBase.ButtonInformation[];
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var info = arr[i];
                        if (info.Image == null) continue;

                        Sprite rep = null;
                        if (!string.IsNullOrEmpty(info.FileName))
                            rep = pack.TryGetSpriteByPath("common/sprites/button/" + info.FileName, info.Image.name);
                        if (rep == null)
                            rep = pack.TryGetSpriteForExisting(info.Image, "common/sprites/button/");

                        if (rep != null && rep != info.Image)
                        {
                            int idx = i;
                            Sprite saved = info.Image;
                            snapshot.Add(() =>
                            {
                                var curArr = FlatButtonParamField.GetValue(null) as ButtonControllerBase.ButtonInformation[];
                                if (curArr != null && idx < curArr.Length)
                                {
                                    var item = curArr[idx];
                                    item.Image = saved;
                                    curArr[idx] = item;
                                }
                            });
                            info.Image = rep;
                            arr[i] = info;
                            swapped++;
                        }
                    }
                }
            }

            swapped += SwapStaticSpriteField(ArrowSpriteField, "common/sprites/button/ui_cmn_arrow", pack, snapshot);
            swapped += SwapStaticSpriteField(ArrowSelectorSpriteField, "common/sprites/button/ui_mds_btn_arrow", pack, snapshot);

            return swapped;
        }

        /// <summary>
        /// Swap CommonPrefab's static cached prefabs & sprite sheets (with full restore snapshot).
        /// </summary>
        public static int SwapCommonPrefabCaches(ThemeAssetPack pack, RestoreSnapshot snapshot)
        {
            if (pack == null || snapshot == null)
                return 0;

            int swapped = 0;

            swapped += SwapPrefabComponentField(CommonTimerPrefabField, pack, "common/", snapshot);
            swapped += SwapPrefabComponentField(CircleButtonPrefabField, pack, "common/", snapshot);
            swapped += SwapPrefabComponentField(FlatButtonPrefabField, pack, "common/", snapshot);

            swapped += SwapDifficultySheet(MusicLevelSheetField != null ? MusicLevelSheetField.GetValue(null) as MusicDifficultySheet : null, pack, snapshot);
            swapped += SwapDifficultySheet(UtageMusicLevelSheetField != null ? UtageMusicLevelSheetField.GetValue(null) as MusicDifficultySheet : null, pack, snapshot);
            swapped += SwapAchieveSheet(AchieveSheetField != null ? AchieveSheetField.GetValue(null) as AchieveNumSheet : null, pack, snapshot);

            return swapped;
        }

        /// <summary>
        /// Optionally swap GameNoteImageContainer static Sprite / Sprite[] / Sprite[,] caches.
        /// </summary>
        public static int SwapGameNoteCaches(ThemeAssetPack pack, RestoreSnapshot snapshot)
        {
            if (pack == null || snapshot == null)
                return 0;

            int swapped = 0;
            var fields = typeof(Process.GameNoteImageContainer).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            for (int f = 0; f < fields.Length; f++)
            {
                var field = fields[f];
                var ft = field.FieldType;
                if (ft == typeof(Sprite))
                {
                    swapped += SwapStaticSpriteField(field, null, pack, snapshot, "process/game/sprites/");
                }
                else if (ft == typeof(Sprite[]))
                {
                    var arr = field.GetValue(null) as Sprite[];
                    if (arr == null) continue;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        Sprite s = arr[i];
                        if (s == null) continue;
                        Sprite rep = pack.TryGetSpriteForExisting(s, "process/game/sprites/");
                        if (rep != null && rep != s)
                        {
                            var capArr = arr; int idx = i; Sprite saved = s;
                            snapshot.Add(() => { capArr[idx] = saved; });
                            arr[i] = rep;
                            swapped++;
                        }
                    }
                }
                else if (ft == typeof(Sprite[,]))
                {
                    var mat = field.GetValue(null) as Sprite[,];
                    if (mat == null) continue;
                    int d0 = mat.GetLength(0), d1 = mat.GetLength(1);
                    for (int i = 0; i < d0; i++)
                    {
                        for (int j = 0; j < d1; j++)
                        {
                            Sprite s = mat[i, j];
                            if (s == null) continue;
                            Sprite rep = pack.TryGetSpriteForExisting(s, "process/game/sprites/");
                            if (rep != null && rep != s)
                            {
                                var capMat = mat; int ci = i, cj = j; Sprite saved = s;
                                snapshot.Add(() => { capMat[ci, cj] = saved; });
                                mat[i, j] = rep;
                                swapped++;
                            }
                        }
                    }
                }
            }
            return swapped;
        }

        private static int SwapStaticSpriteField(FieldInfo field, string exactPath, ThemeAssetPack pack, RestoreSnapshot snapshot, string ctxPrefix = "common/")
        {
            if (field == null) return 0;
            var orig = field.GetValue(null) as Sprite;
            if (orig == null) return 0;

            Sprite rep = !string.IsNullOrEmpty(exactPath)
                ? pack.TryGetSpriteByPath(exactPath, orig.name)
                : null;
            if (rep == null)
                rep = pack.TryGetSpriteForExisting(orig, ctxPrefix);

            if (rep != null && rep != orig)
            {
                Sprite saved = orig;
                snapshot.Add(() => field.SetValue(null, saved));
                field.SetValue(null, rep);
                return 1;
            }
            return 0;
        }

        private static int SwapPrefabComponentField(FieldInfo field, ThemeAssetPack pack, string ctxPrefix, RestoreSnapshot snapshot)
        {
            if (field == null) return 0;
            var comp = field.GetValue(null) as Component;
            if (comp == null || comp.gameObject == null) return 0;
            return ApplyToHierarchy(comp.gameObject, pack, ctxPrefix, snapshot);
        }

        private static int SwapDifficultySheet(MusicDifficultySheet sheet, ThemeAssetPack pack, RestoreSnapshot snapshot)
        {
            if (sheet == null || sheet.MusicLevelSprites == null) return 0;
            int count = 0;
            for (int i = 0; i < sheet.MusicLevelSprites.Count; i++)
                count += SwapSpriteSheetObject(sheet.MusicLevelSprites[i], pack, snapshot);
            return count;
        }

        private static int SwapAchieveSheet(AchieveNumSheet sheet, ThemeAssetPack pack, RestoreSnapshot snapshot)
        {
            if (sheet == null) return 0;
            int count = 0;
            if (sheet.AchieveIntSprites != null)
                for (int i = 0; i < sheet.AchieveIntSprites.Count; i++)
                    count += SwapSpriteSheetObject(sheet.AchieveIntSprites[i], pack, snapshot);
            if (sheet.AchieveDecimalSprites != null)
                for (int i = 0; i < sheet.AchieveDecimalSprites.Count; i++)
                    count += SwapSpriteSheetObject(sheet.AchieveDecimalSprites[i], pack, snapshot);
            return count;
        }

        private static int SwapSpriteSheetObject(SpriteSheet sheetObj, ThemeAssetPack pack, RestoreSnapshot snapshot)
        {
            if (sheetObj == null || sheetObj.Sheet == null) return 0;
            int count = 0;
            Sprite[] arr = sheetObj.Sheet;
            for (int i = 0; i < arr.Length; i++)
            {
                Sprite s = arr[i];
                if (s == null) continue;
                Sprite rep = pack.TryGetSpriteForExisting(s, "common/sprites/number/");
                if (rep != null && rep != s)
                {
                    var capArr = arr; int idx = i; Sprite saved = s;
                    snapshot.Add(() => { capArr[idx] = saved; });
                    arr[i] = rep;
                    count++;
                }
            }
            return count;
        }
    }
}
