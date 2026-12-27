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

            return swappedCount;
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
