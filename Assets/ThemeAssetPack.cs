using System;
using System.Collections.Generic;
using System.IO;
using MaiMaiUIThemeSwitcher.Config;
using UnityEngine;

namespace MaiMaiUIThemeSwitcher.Assets
{
    public sealed class ThemeDiffStats
    {
        public int ThemeTotalTextures;
        public int ThemeTotalSprites;
        public int MatchedPaths;
        public int ChangedTextures;
        public int IdenticalSkippedTextures;
        public int ChangedSprites;
        public int BaseOnlyFallbackTextures;
    }

    /// <summary>
    /// Manages an external version theme's ResourceIndex, diffs it against the base 1.70 index
    /// to skip unchanged textures, and lazily creates/caches Unity Texture2D and Sprite objects.
    /// </summary>
    public sealed class ThemeAssetPack : IDisposable
    {
        public string ThemeName { get; private set; }
        public string ThemeFolder { get; private set; }
        public ResourceIndex ThemeIndex { get; private set; }
        public ThemeDiffStats Stats { get; private set; }
        public ThemeLayoutMetadata Layout { get; private set; }

        private readonly ModConfig _config;
        private readonly ResourceIndex _baseIndex;
        private readonly HashSet<long> _changedTextureIds = new HashSet<long>();
        private readonly HashSet<long> _changedSpriteIds = new HashSet<long>();
        private readonly bool _hasBaseDiff;

        // Runtime Unity object caches (must be accessed on Unity main thread)
        private readonly Dictionary<long, Texture2D> _loadedTextures = new Dictionary<long, Texture2D>();
        private readonly Dictionary<long, Sprite> _loadedSprites = new Dictionary<long, Sprite>();
        private readonly HashSet<long> _failedTextures = new HashSet<long>();
        private readonly HashSet<long> _failedSprites = new HashSet<long>();

        // Keep track of Unity objects we created so we never double-swap our own sprites
        private readonly HashSet<int> _ownedUnityObjectIds = new HashSet<int>();

        private readonly Action<string> _logInfo;
        private readonly Action<string> _logWarn;

        public ThemeAssetPack(
            string themeName,
            string themeFolder,
            ResourceIndex themeIndex,
            ResourceIndex baseIndex,
            ModConfig config,
            Action<string> logInfo = null,
            Action<string> logWarn = null)
        {
            ThemeName = themeName;
            ThemeFolder = themeFolder;
            ThemeIndex = themeIndex;
            _baseIndex = baseIndex;
            Stats = new ThemeDiffStats();
            _config = config;
            _logInfo = logInfo;
            _logWarn = logWarn;

            Stats.ThemeTotalTextures = themeIndex.TexturesById.Count;
            Stats.ThemeTotalSprites = themeIndex.SpritesById.Count;
            Layout = ThemeLayoutMetadata.Load(themeFolder, themeIndex, logInfo, logWarn);

            if (baseIndex != null && config.SkipIdenticalTextures)
            {
                _hasBaseDiff = true;
                BuildDiffAgainstBase(baseIndex);
            }
            else
            {
                _hasBaseDiff = false;
                foreach (var tid in themeIndex.TexturesById.Keys)
                    _changedTextureIds.Add(tid);
                foreach (var sid in themeIndex.SpritesById.Keys)
                    _changedSpriteIds.Add(sid);
                Stats.ChangedTextures = _changedTextureIds.Count;
                Stats.ChangedSprites = _changedSpriteIds.Count;
            }
        }

        private void BuildDiffAgainstBase(ResourceIndex baseIndex)
        {
            FileStream themeResFs = null, themeResSFs = null;
            FileStream baseResFs = null, baseResSFs = null;

            try
            {
                if (File.Exists(ThemeIndex.ResourcesAssetsPath))
                    themeResFs = new FileStream(ThemeIndex.ResourcesAssetsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (File.Exists(ThemeIndex.ResourcesResSPath))
                    themeResSFs = new FileStream(ThemeIndex.ResourcesResSPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (File.Exists(baseIndex.ResourcesAssetsPath))
                    baseResFs = new FileStream(baseIndex.ResourcesAssetsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (File.Exists(baseIndex.ResourcesResSPath))
                    baseResSFs = new FileStream(baseIndex.ResourcesResSPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

                int baseOnly = 0;
                foreach (var kv in baseIndex.TexturesByPath)
                {
                    if (!ThemeIndex.TexturesByPath.ContainsKey(kv.Key))
                        baseOnly++;
                }
                Stats.BaseOnlyFallbackTextures = baseOnly;

                foreach (var kv in ThemeIndex.TexturesByPath)
                {
                    string resPath = kv.Key;
                    TextureRecord themeTex = kv.Value;

                    TextureRecord baseTex;
                    if (!baseIndex.TexturesByPath.TryGetValue(resPath, out baseTex))
                    {
                        // Theme-only path: mark changed in case matched by sprite name
                        _changedTextureIds.Add(themeTex.PathID);
                        continue;
                    }

                    Stats.MatchedPaths++;
                    bool sameMeta =
                        themeTex.Width == baseTex.Width &&
                        themeTex.Height == baseTex.Height &&
                        themeTex.TextureFormat == baseTex.TextureFormat &&
                        themeTex.DataSize == baseTex.DataSize;

                    if (sameMeta)
                    {
                        ulong hTheme = ThemeIndex.ComputeTextureHash(themeTex, themeResFs, themeResSFs);
                        ulong hBase = baseIndex.ComputeTextureHash(baseTex, baseResFs, baseResSFs);
                        if (hTheme == hBase)
                        {
                            Stats.IdenticalSkippedTextures++;
                            continue;
                        }
                    }

                    _changedTextureIds.Add(themeTex.PathID);
                }

                // Mark any sprite whose backing texture changed OR whose rect/border/pivot differs from base
                foreach (var kv in ThemeIndex.SpritesByPath)
                {
                    string resPath = kv.Key;
                    List<SpriteRecord> themeSprites = kv.Value;
                    List<SpriteRecord> baseSprites;
                    baseIndex.SpritesByPath.TryGetValue(resPath, out baseSprites);

                    for (int i = 0; i < themeSprites.Count; i++)
                    {
                        SpriteRecord ts = themeSprites[i];
                        if (_changedTextureIds.Contains(ts.TexturePathID))
                        {
                            _changedSpriteIds.Add(ts.PathID);
                            continue;
                        }

                        if (baseSprites != null)
                        {
                            SpriteRecord bs = FindSpriteByName(baseSprites, ts.Name);
                            if (bs != null && !SpriteMetaEquals(ts, bs))
                            {
                                _changedSpriteIds.Add(ts.PathID);
                                _changedTextureIds.Add(ts.TexturePathID);
                            }
                        }
                    }
                }

                Stats.ChangedTextures = _changedTextureIds.Count;
                Stats.ChangedSprites = _changedSpriteIds.Count;
            }
            finally
            {
                if (themeResFs != null) themeResFs.Dispose();
                if (themeResSFs != null) themeResSFs.Dispose();
                if (baseResFs != null) baseResFs.Dispose();
                if (baseResSFs != null) baseResSFs.Dispose();
            }
        }

        private static SpriteRecord FindSpriteByName(List<SpriteRecord> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return list[i];
            }
            return null;
        }

        private static bool SpriteMetaEquals(SpriteRecord a, SpriteRecord b)
        {
            return Math.Abs(a.RectX - b.RectX) < 0.01f &&
                   Math.Abs(a.RectY - b.RectY) < 0.01f &&
                   Math.Abs(a.RectW - b.RectW) < 0.01f &&
                   Math.Abs(a.RectH - b.RectH) < 0.01f &&
                   Math.Abs(a.BorderX - b.BorderX) < 0.01f &&
                   Math.Abs(a.BorderY - b.BorderY) < 0.01f &&
                   Math.Abs(a.BorderZ - b.BorderZ) < 0.01f &&
                   Math.Abs(a.BorderW - b.BorderW) < 0.01f &&
                   Math.Abs(a.PivotX - b.PivotX) < 0.001f &&
                   Math.Abs(a.PivotY - b.PivotY) < 0.001f &&
                   Math.Abs(a.PixelsToUnits - b.PixelsToUnits) < 0.01f;
        }

        public bool IsOwnedObject(UnityEngine.Object obj)
        {
            return obj != null && _ownedUnityObjectIds.Contains(obj.GetInstanceID());
        }

        public bool IsPathExcluded(string normalizedPath)
        {
            if (string.IsNullOrEmpty(normalizedPath))
                return false;

            if (!_config.ReplaceGameNotes && normalizedPath.StartsWith("process/game/sprites/", StringComparison.OrdinalIgnoreCase))
                return true;

            var prefixes = _config.ExcludePrefixes;
            if (prefixes != null)
            {
                for (int i = 0; i < prefixes.Count; i++)
                {
                    if (!string.IsNullOrEmpty(prefixes[i]) &&
                        normalizedPath.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        public static string NormalizeResourcePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            string p = path.Replace('\\', '/').Trim().ToLowerInvariant();
            if (p.EndsWith(".png", StringComparison.Ordinal))
                p = p.Substring(0, p.Length - 4);
            while (p.StartsWith("/", StringComparison.Ordinal))
                p = p.Substring(1);
            return p;
        }

        /// <summary>
        /// Resolve a Texture2D by exact Resources.Load path.
        /// Returns null to keep base 1.70 asset when missing, excluded, or identical.
        /// </summary>
        public Texture2D TryGetTextureByPath(string resourcePath)
        {
            string norm = NormalizeResourcePath(resourcePath);
            if (string.IsNullOrEmpty(norm) || IsPathExcluded(norm))
                return null;

            TextureRecord rec;
            if (!ThemeIndex.TexturesByPath.TryGetValue(norm, out rec))
                return null;

            if (_hasBaseDiff && !_changedTextureIds.Contains(rec.PathID))
                return null;

            return GetOrCreateTexture(rec);
        }

        /// <summary>
        /// Resolve a single Sprite by exact Resources.Load path.
        /// Returns null to keep base 1.70 asset when missing, excluded, or identical.
        /// </summary>
        public Sprite TryGetSpriteByPath(string resourcePath, string preferredSpriteName = null)
        {
            string norm = NormalizeResourcePath(resourcePath);
            if (string.IsNullOrEmpty(norm) || IsPathExcluded(norm))
                return null;

            List<SpriteRecord> list;
            if (!ThemeIndex.SpritesByPath.TryGetValue(norm, out list) || list.Count == 0)
                return null;

            SpriteRecord target = list[0];
            if (!string.IsNullOrEmpty(preferredSpriteName) && list.Count > 1)
            {
                var matched = FindSpriteByName(list, preferredSpriteName);
                if (matched != null) target = matched;
            }

            if (_hasBaseDiff && !_changedSpriteIds.Contains(target.PathID))
                return null;

            // Protect Prefix-blocked Resources.Load<Sprite> from aspect-ratio mismatches (e.g. TrackStart plates 420x568 vs 420x636)
            if (_config != null && _config.SkipMismatchedAspectSprites && _baseIndex != null && !IsAspectCheckBypassed(target))
            {
                List<SpriteRecord> baseList;
                if (_baseIndex.SpritesByPath.TryGetValue(norm, out baseList) && baseList != null && baseList.Count > 0)
                {
                    SpriteRecord baseRec = FindSpriteByName(baseList, target.Name) ?? baseList[0];
                    if (baseRec != null && IsAspectSignificantlyDifferent(
                            new Rect(baseRec.RectX, baseRec.RectY, baseRec.RectW, baseRec.RectH), target))
                        return null;
                }
            }

            return GetOrCreateSprite(target);
        }

        /// <summary>
        /// Resolve a Sprite matching an existing 1.70 Sprite object inside a Prefab or UI component.
        /// Disambiguates duplicate sprite names using the active Process context prefix.
        /// </summary>
        public Sprite TryGetSpriteForExisting(Sprite baseSprite, string contextPrefix)
        {
            if (baseSprite == null || IsOwnedObject(baseSprite))
                return null;

            string spriteName = baseSprite.name;
            if (string.IsNullOrEmpty(spriteName))
                return null;

            List<SpritePathEntry> candidates;
            if (!ThemeIndex.SpritesByName.TryGetValue(spriteName, out candidates) || candidates.Count == 0)
                return null;

            SpritePathEntry chosen = PickBestSpriteCandidate(candidates, baseSprite, contextPrefix);
            if (chosen == null || IsPathExcluded(chosen.ResourcePath))
                return null;

            if (_hasBaseDiff && !_changedSpriteIds.Contains(chosen.Sprite.PathID))
                return null;

            // Protect against layout/text overlap (e.g. TrackStart 420x568 vs 420x636),
            // while allowing sprites whose RectTransforms are layout-adjusted or Tiled.
            if (_config != null && _config.SkipMismatchedAspectSprites &&
                !IsAspectCheckBypassed(chosen.Sprite) &&
                IsAspectSignificantlyDifferent(baseSprite.rect, chosen.Sprite))
                return null;

            return GetOrCreateSprite(chosen.Sprite);
        }

        private bool IsAspectCheckBypassed(SpriteRecord themeSprite)
        {
            if (themeSprite == null || string.IsNullOrEmpty(themeSprite.Name))
                return false;

            string n = themeSprite.Name;

            // 1. CommonMonitor UI_TrackNumber (272x76 in 1.15~1.30 vs 260x52 in 1.55+; resized & digit-aligned by ThemeLayoutMetadata)
            if (Layout != null && Layout.HasSubTrackLayout &&
                (string.Equals(n, "UI_UPE_Track_01", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n, "UI_UPE_Track_02", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n, "UI_UPE_Track_03", StringComparison.OrdinalIgnoreCase)))
                return true;

            // 2. ResultMonitor Tiled stripes & layout-adjusted plates (resized & positioned by ThemeLayoutMetadata)
            if (Layout != null && Layout.HasResultLayout &&
                (string.Equals(n, "UI_RSL_Base_Achievement", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n, "UI_RSL_Base_DXRATING", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n, "UI_RSL_MedalBase", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n, "UI_RSL_MBase_Parts_01", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n, "UI_RSL_MBase_Parts_02", StringComparison.OrdinalIgnoreCase)))
                return true;

            // 3. UpperMonitor gameplay song plate (764x296 in 1.15~1.65 vs 792x288 in 1.70 -> ~6.6% diff, safe)
            if (n.StartsWith("UI_UPE_MBase_", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        private static bool IsAspectSignificantlyDifferent(Rect baseRect, SpriteRecord themeSprite)
        {
            if (baseRect.width <= 1f || baseRect.height <= 1f || themeSprite.RectW <= 1f || themeSprite.RectH <= 1f)
                return false;

            float baseAspect = baseRect.width / baseRect.height;
            float themeAspect = themeSprite.RectW / themeSprite.RectH;
            float ratio = baseAspect > themeAspect ? (baseAspect / themeAspect) : (themeAspect / baseAspect);
            // 6% threshold allows 4px RGBA32->BC7 padding (~3%) while catching redesigned plates like TrackStart 420x568 vs 420x636 (12%) & TRACK 272x76 vs 260x52 (40%)
            return ratio > 1.06f;
        }

        /// <summary>
        /// Directly creates/gets a Sprite by its PathID in the theme's resources.assets
        /// (used by VisualPrefabHydrator to bind BG & ChangeScreen sprites cleanly).
        /// </summary>
        public Sprite GetOrCreateSpriteByPathId(long spritePathId)
        {
            SpriteRecord rec;
            if (!ThemeIndex.SpritesById.TryGetValue(spritePathId, out rec))
                return null;
            return GetOrCreateSprite(rec);
        }

        /// <summary>
        /// Resolve a Texture2D matching an existing 1.70 Texture (e.g. on RawImage).
        /// </summary>
        public Texture2D TryGetTextureForExisting(Texture baseTex, string contextPrefix)
        {
            if (baseTex == null || IsOwnedObject(baseTex))
                return null;

            string texName = baseTex.name;
            if (string.IsNullOrEmpty(texName))
                return null;

            List<TexturePathEntry> candidates;
            if (!ThemeIndex.TexturesByName.TryGetValue(texName, out candidates) || candidates.Count == 0)
                return null;

            TexturePathEntry chosen = PickBestTextureCandidate(candidates, baseTex, contextPrefix);
            if (chosen == null || IsPathExcluded(chosen.ResourcePath))
                return null;

            if (_hasBaseDiff && !_changedTextureIds.Contains(chosen.Texture.PathID))
                return null;

            return GetOrCreateTexture(chosen.Texture);
        }

        private static SpritePathEntry PickBestSpriteCandidate(List<SpritePathEntry> candidates, Sprite baseSprite, string contextPrefix)
        {
            if (candidates.Count == 1)
                return candidates[0];

            string normCtx = string.IsNullOrEmpty(contextPrefix) ? null : contextPrefix.ToLowerInvariant();
            string baseTexName = baseSprite.texture != null ? baseSprite.texture.name : null;
            int baseW = baseSprite.texture != null ? baseSprite.texture.width : 0;
            int baseH = baseSprite.texture != null ? baseSprite.texture.height : 0;

            SpritePathEntry best = null;
            int bestScore = int.MinValue;

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                int score = 0;

                if (normCtx != null && c.ResourcePath.StartsWith(normCtx, StringComparison.OrdinalIgnoreCase))
                    score += 100;
                else if (c.ResourcePath.StartsWith("common/", StringComparison.OrdinalIgnoreCase))
                    score += 20;

                if (c.Texture != null)
                {
                    if (!string.IsNullOrEmpty(baseTexName) &&
                        string.Equals(c.Texture.Name, baseTexName, StringComparison.OrdinalIgnoreCase))
                        score += 30;

                    if (baseW > 0 && baseH > 0)
                    {
                        int dw = Math.Abs(c.Texture.Width - baseW);
                        int dh = Math.Abs(c.Texture.Height - baseH);
                        if (dw == 0 && dh == 0) score += 25;
                        else if (dw <= 8 && dh <= 8) score += 15; // RGBA32 -> BC7 4px alignment padding
                    }
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }

            return best;
        }

        private static TexturePathEntry PickBestTextureCandidate(List<TexturePathEntry> candidates, Texture baseTex, string contextPrefix)
        {
            if (candidates.Count == 1)
                return candidates[0];

            string normCtx = string.IsNullOrEmpty(contextPrefix) ? null : contextPrefix.ToLowerInvariant();
            TexturePathEntry best = null;
            int bestScore = int.MinValue;

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                int score = 0;
                if (normCtx != null && c.ResourcePath.StartsWith(normCtx, StringComparison.OrdinalIgnoreCase))
                    score += 100;
                else if (c.ResourcePath.StartsWith("common/", StringComparison.OrdinalIgnoreCase))
                    score += 20;

                int dw = Math.Abs(c.Texture.Width - baseTex.width);
                int dh = Math.Abs(c.Texture.Height - baseTex.height);
                if (dw == 0 && dh == 0) score += 25;
                else if (dw <= 8 && dh <= 8) score += 15;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }
            return best;
        }

        private Texture2D GetOrCreateTexture(TextureRecord rec)
        {
            if (rec == null) return null;

            Texture2D cached;
            if (_loadedTextures.TryGetValue(rec.PathID, out cached))
            {
                if (cached != null) return cached;
                _loadedTextures.Remove(rec.PathID);
            }

            if (_failedTextures.Contains(rec.PathID))
                return null;

            try
            {
                byte[] raw = ThemeIndex.ReadRawTextureBytes(rec);
                if (raw == null || raw.Length == 0)
                {
                    _failedTextures.Add(rec.PathID);
                    return null;
                }

                TextureFormat fmt = (TextureFormat)rec.TextureFormat;
                bool hasMips = rec.MipCount > 1;
                bool isLinear = rec.ColorSpace == 1;

                var tex = new Texture2D(rec.Width, rec.Height, fmt, hasMips, isLinear);
                tex.name = rec.Name;
                tex.filterMode = (FilterMode)Mathf.Clamp(rec.FilterMode, 0, 2);
                tex.wrapModeU = (TextureWrapMode)Mathf.Clamp(rec.WrapU, 0, 3);
                tex.wrapModeV = (TextureWrapMode)Mathf.Clamp(rec.WrapV, 0, 3);
                tex.anisoLevel = rec.Aniso;
                tex.mipMapBias = rec.MipBias;
                tex.hideFlags = HideFlags.DontUnloadUnusedAsset;

                tex.LoadRawTextureData(raw);
                // updateMipmaps = false (preserve serialized mips / compressed blocks), makeNoLongerReadable = true (free CPU RAM)
                tex.Apply(false, true);

                _loadedTextures[rec.PathID] = tex;
                _ownedUnityObjectIds.Add(tex.GetInstanceID());
                return tex;
            }
            catch (Exception ex)
            {
                _failedTextures.Add(rec.PathID);
                if (_logWarn != null)
                    _logWarn(string.Format("Failed to create Texture2D '{0}' ({1}x{2} fmt={3}): {4}", rec.Name, rec.Width, rec.Height, rec.TextureFormat, ex.Message));
                return null;
            }
        }

        private Sprite GetOrCreateSprite(SpriteRecord rec)
        {
            if (rec == null) return null;

            Sprite cached;
            if (_loadedSprites.TryGetValue(rec.PathID, out cached))
            {
                if (cached != null) return cached;
                _loadedSprites.Remove(rec.PathID);
            }

            if (_failedSprites.Contains(rec.PathID))
                return null;

            TextureRecord texRec;
            if (!ThemeIndex.TexturesById.TryGetValue(rec.TexturePathID, out texRec))
            {
                _failedSprites.Add(rec.PathID);
                return null;
            }

            Texture2D tex = GetOrCreateTexture(texRec);
            if (tex == null)
            {
                _failedSprites.Add(rec.PathID);
                return null;
            }

            try
            {
                float rx = Mathf.Clamp(rec.RectX, 0f, tex.width);
                float ry = Mathf.Clamp(rec.RectY, 0f, tex.height);
                float rw = Mathf.Clamp(rec.RectW, 0f, tex.width - rx);
                float rh = Mathf.Clamp(rec.RectH, 0f, tex.height - ry);
                if (rw <= 0.5f || rh <= 0.5f)
                {
                    rx = 0f; ry = 0f; rw = tex.width; rh = tex.height;
                }

                float ppu = rec.PixelsToUnits > 0.001f ? rec.PixelsToUnits : 100f;
                var rect = new Rect(rx, ry, rw, rh);
                var pivot = new Vector2(rec.PivotX, rec.PivotY);
                var border = new Vector4(rec.BorderX, rec.BorderY, rec.BorderZ, rec.BorderW);

                Sprite sp = Sprite.Create(tex, rect, pivot, ppu, rec.Extrude, SpriteMeshType.FullRect, border);
                sp.name = rec.Name;
                sp.hideFlags = HideFlags.DontUnloadUnusedAsset;

                _loadedSprites[rec.PathID] = sp;
                _ownedUnityObjectIds.Add(sp.GetInstanceID());
                return sp;
            }
            catch (Exception ex)
            {
                _failedSprites.Add(rec.PathID);
                if (_logWarn != null)
                    _logWarn(string.Format("Failed to create Sprite '{0}': {1}", rec.Name, ex.Message));
                return null;
            }
        }

        public void Dispose()
        {
            if (_loadedSprites.Count > 0 || _loadedTextures.Count > 0)
            {
                DestroyLoadedUnityObjects();
            }
            _loadedSprites.Clear();
            _loadedTextures.Clear();
            _failedSprites.Clear();
            _failedTextures.Clear();
            _ownedUnityObjectIds.Clear();
        }

        private void DestroyLoadedUnityObjects()
        {
            foreach (var sp in _loadedSprites.Values)
            {
                if (sp != null) UnityEngine.Object.Destroy(sp);
            }
            foreach (var tex in _loadedTextures.Values)
            {
                if (tex != null) UnityEngine.Object.Destroy(tex);
            }
        }
    }
}
