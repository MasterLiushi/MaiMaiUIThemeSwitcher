using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace MaiMaiUIThemeSwitcher.Assets
{
    /// <summary>
    /// Extracts version-specific UI layout metrics directly from a theme's raw resources.assets
    /// so cross-version differences (1.15 ~ 1.65 on 1.70 host) align pixel-perfectly with zero hardcoding:
    ///   1. DXRating star presence (1.15~1.60 have no IMG_RatingStar -> NUM_Rateing sits +8.8px/+34.5px right)
    ///   2. CommonMonitor UI_TrackNumber size & digit coordinates (272x76 in 1.15~1.30 vs 260x52 in 1.55+)
    ///   3. ResultMonitor UI_Track / NUM_TrackNumber position, digit scale, kerning, and outline color
    /// </summary>
    public sealed class ThemeLayoutMetadata
    {
        private const string ScriptIdSpriteCounter = "6450f752729c450a17e7949934d9859d";

        // 1. DXRating
        public bool HasRatingStar;

        // 2. CommonMonitor upper-right UI_TrackNumber
        public bool HasSubTrackLayout;
        public Vector2 TrackBarSize;
        public Vector2 MoleculePos;
        public float MoleculeScale;
        public Vector2 DenominatorPos;
        public float DenominatorScale;
        public bool HasFreedom;
        public Vector2 FreedomPos;
        public bool HasFreedomBase;
        public Vector2 FreedomBasePos;
        public Vector2 FreedomBaseSize;
        public bool HasFreedomNum;
        public Vector2 FreedomNumPos;

        // 3. ResultMonitor UI_FarBackground/TrackNumber/UI_Track
        public bool HasResultTrackLayout;
        public Vector2 ResultTrackNumPos;
        public float ResultTrackFillScale;
        public float ResultTrackOutlineScale;
        public float ResultTrackDigitRelX;
        public Color ResultTrackOutlineColor;

        private sealed class ObjRef
        {
            public int Start;
            public int Size;
            public int ClassID;
            public string ScriptIdHex;
        }

        private sealed class CounterMetrics
        {
            public Color Color;
            public float Scale0;
            public bool HasRel1;
            public float Rel1X;
        }

        public static ThemeLayoutMetadata Load(string themeFolder, ResourceIndex themeIndex, Action<string> logInfo, Action<string> logWarn)
        {
            var meta = new ThemeLayoutMetadata();
            if (themeIndex != null && themeIndex.SpritesByName != null)
            {
                meta.HasRatingStar = themeIndex.SpritesByName.ContainsKey("UI_CMN_DXRating_Star_S_01");
            }

            if (string.IsNullOrEmpty(themeFolder))
                return meta;

            string resPath = Path.Combine(themeFolder, "resources.assets");
            if (!File.Exists(resPath))
                return meta;

            try
            {
                byte[] buf = File.ReadAllBytes(resPath);
                var objs = ParseObjectMap(buf);
                if (objs == null || objs.Count == 0)
                    return meta;

                // 1. Parse UI_TrackNumber inside UI_UserInformation
                foreach (var kv in objs)
                {
                    var obj = kv.Value;
                    if (obj.ClassID != 1) continue;
                    if (!string.Equals(ReadGoName(buf, obj), "UI_TrackNumber", StringComparison.Ordinal))
                        continue;

                    long molPid = FindChildByName(buf, objs, obj, "IMG_Molecule");
                    long denPid = FindChildByName(buf, objs, obj, "IMG_Denominator");
                    if (molPid == 0 || denPid == 0) continue;

                    Vector2 barPos, barSize;
                    if (!ReadRectTransform(buf, objs, obj, out barPos, out barSize))
                        continue;

                    Vector2 molPos, molSize, denPos, denSize;
                    if (!ReadRectTransform(buf, objs, objs[molPid], out molPos, out molSize)) continue;
                    if (!ReadRectTransform(buf, objs, objs[denPid], out denPos, out denSize)) continue;

                    var molSc = ParseSpriteCounter(buf, objs, objs[molPid]);
                    var denSc = ParseSpriteCounter(buf, objs, objs[denPid]);

                    meta.HasSubTrackLayout = true;
                    meta.TrackBarSize = barSize;
                    meta.MoleculePos = molPos;
                    meta.MoleculeScale = molSc != null && molSc.Scale0 > 0.05f ? molSc.Scale0 : 0.4f;
                    meta.DenominatorPos = denPos;
                    meta.DenominatorScale = denSc != null && denSc.Scale0 > 0.05f ? denSc.Scale0 : 0.3f;

                    long freePid = FindChildByName(buf, objs, obj, "Freedom");
                    if (freePid != 0)
                    {
                        Vector2 fp, fs;
                        if (ReadRectTransform(buf, objs, objs[freePid], out fp, out fs))
                        {
                            meta.HasFreedom = true;
                            meta.FreedomPos = fp;
                        }
                        long basePid = FindChildByName(buf, objs, objs[freePid], "Base");
                        if (basePid != 0)
                        {
                            Vector2 bp, bs;
                            if (ReadRectTransform(buf, objs, objs[basePid], out bp, out bs))
                            {
                                meta.HasFreedomBase = true;
                                meta.FreedomBasePos = bp;
                                meta.FreedomBaseSize = bs;
                            }
                        }
                        long numPid = FindChildByName(buf, objs, objs[freePid], "NUM_Track");
                        if (numPid != 0)
                        {
                            Vector2 np, ns;
                            if (ReadRectTransform(buf, objs, objs[numPid], out np, out ns))
                            {
                                meta.HasFreedomNum = true;
                                meta.FreedomNumPos = np;
                            }
                        }
                    }
                    break;
                }

                // 2. Parse Result UI_Background/UI_FarBackground/TrackNumber/UI_Track
                foreach (var kv in objs)
                {
                    var obj = kv.Value;
                    if (obj.ClassID != 1) continue;
                    if (!string.Equals(ReadGoName(buf, obj), "UI_Background", StringComparison.Ordinal))
                        continue;
                    if (!HasComponentClass(buf, objs, obj, 95)) // Animator
                        continue;

                    long farPid = FindChildByName(buf, objs, obj, "UI_FarBackground");
                    if (farPid == 0) continue;
                    long tnPid = FindChildByName(buf, objs, objs[farPid], "TrackNumber");
                    if (tnPid == 0) continue;
                    long utPid = FindChildByName(buf, objs, objs[tnPid], "UI_Track");
                    if (utPid == 0) continue;

                    long numPid = FindChildByName(buf, objs, objs[utPid], "NUM_TrackNumber");
                    long outPid = FindChildByName(buf, objs, objs[utPid], "NUM_TrackNumber_Outline");
                    if (numPid == 0) continue;

                    Vector2 numPos, numSize;
                    if (!ReadRectTransform(buf, objs, objs[numPid], out numPos, out numSize))
                        continue;

                    var fillSc = ParseSpriteCounter(buf, objs, objs[numPid]);
                    var outSc = outPid != 0 ? ParseSpriteCounter(buf, objs, objs[outPid]) : null;

                    meta.HasResultTrackLayout = true;
                    meta.ResultTrackNumPos = numPos;
                    meta.ResultTrackFillScale = fillSc != null && fillSc.Scale0 > 0.05f ? fillSc.Scale0 : 1.0f;
                    meta.ResultTrackOutlineScale = outSc != null && outSc.Scale0 > 0.05f ? outSc.Scale0 : meta.ResultTrackFillScale;
                    meta.ResultTrackDigitRelX = fillSc != null && fillSc.HasRel1 ? fillSc.Rel1X : -6.0f;
                    meta.ResultTrackOutlineColor = outSc != null ? outSc.Color : new Color(0.05f, 0.24f, 0.49f, 1f);
                    break;
                }

                if (logInfo != null)
                {
                    logInfo(string.Format(
                        "[LayoutMeta] ratingStar={0} | subTrack={1}({2:0}x{3:0}, mol=({4:0.#},{5:0.#})@{6:0.##}, den=({7:0.#},{8:0.#})@{9:0.##}) | resTrack={10}(pos=({11:0.#},{12:0.#}), sc={13:0.##}/{14:0.##}, relX={15:0.#})",
                        meta.HasRatingStar,
                        meta.HasSubTrackLayout, meta.TrackBarSize.x, meta.TrackBarSize.y,
                        meta.MoleculePos.x, meta.MoleculePos.y, meta.MoleculeScale,
                        meta.DenominatorPos.x, meta.DenominatorPos.y, meta.DenominatorScale,
                        meta.HasResultTrackLayout, meta.ResultTrackNumPos.x, meta.ResultTrackNumPos.y,
                        meta.ResultTrackFillScale, meta.ResultTrackOutlineScale, meta.ResultTrackDigitRelX));
                }
            }
            catch (Exception ex)
            {
                if (logWarn != null) logWarn("ThemeLayoutMetadata.Load failed: " + ex.Message);
            }

            return meta;
        }

        private static Dictionary<long, ObjRef> ParseObjectMap(byte[] buf)
        {
            if (buf == null || buf.Length < 64) return null;
            uint fmt = ReadUInt32BE(buf, 8);
            uint dataOffset = ReadUInt32BE(buf, 12);
            if (fmt != 17 || buf[16] != 0) return null;

            int o = 20;
            while (o < buf.Length && buf[o] != 0) o++;
            o += 6; // null + targetPlatform(4) + enableTypeTree(1)
            if (o + 4 > buf.Length) return null;

            int typeCount = BitConverter.ToInt32(buf, o); o += 4;
            var typeCids = new int[typeCount];
            var typeSids = new string[typeCount];
            for (int i = 0; i < typeCount; i++)
            {
                int cid = BitConverter.ToInt32(buf, o);
                o += 7;
                string sid = null;
                if (cid == 114)
                {
                    sid = BytesToHex(buf, o, 16);
                    o += 16;
                }
                o += 16;
                typeCids[i] = cid;
                typeSids[i] = sid;
            }

            int objCount = BitConverter.ToInt32(buf, o); o += 4;
            var objs = new Dictionary<long, ObjRef>(objCount);
            for (int i = 0; i < objCount; i++)
            {
                o = (o + 3) & ~3;
                long pid = BitConverter.ToInt64(buf, o); o += 8;
                uint bs = BitConverter.ToUInt32(buf, o); o += 4;
                uint sz = BitConverter.ToUInt32(buf, o); o += 4;
                int tid = BitConverter.ToInt32(buf, o); o += 4;
                if (tid >= 0 && tid < typeCount)
                {
                    objs[pid] = new ObjRef
                    {
                        Start = (int)(dataOffset + bs),
                        Size = (int)sz,
                        ClassID = typeCids[tid],
                        ScriptIdHex = typeSids[tid]
                    };
                }
            }
            return objs;
        }

        private static string ReadGoName(byte[] buf, ObjRef go)
        {
            int cc = BitConverter.ToInt32(buf, go.Start);
            if (cc < 0 || cc > 64) return string.Empty;
            int p = go.Start + 4 + cc * 12 + 4;
            if (p + 4 > go.Start + go.Size) return string.Empty;
            int len = BitConverter.ToInt32(buf, p); p += 4;
            if (len <= 0 || len > 128 || p + len > go.Start + go.Size) return string.Empty;
            return Encoding.UTF8.GetString(buf, p, len);
        }

        private static bool HasComponentClass(byte[] buf, Dictionary<long, ObjRef> objs, ObjRef go, int classId)
        {
            int cc = BitConverter.ToInt32(buf, go.Start);
            for (int i = 0; i < cc; i++)
            {
                if (BitConverter.ToInt32(buf, go.Start + 4 + i * 12) != 0) continue;
                long cp = BitConverter.ToInt64(buf, go.Start + 4 + i * 12 + 4);
                ObjRef co;
                if (objs.TryGetValue(cp, out co) && co.ClassID == classId)
                    return true;
            }
            return false;
        }

        private static ObjRef FindComponent(byte[] buf, Dictionary<long, ObjRef> objs, ObjRef go, int classId, string scriptIdHex)
        {
            int cc = BitConverter.ToInt32(buf, go.Start);
            for (int i = 0; i < cc; i++)
            {
                if (BitConverter.ToInt32(buf, go.Start + 4 + i * 12) != 0) continue;
                long cp = BitConverter.ToInt64(buf, go.Start + 4 + i * 12 + 4);
                ObjRef co;
                if (!objs.TryGetValue(cp, out co) || co.ClassID != classId) continue;
                if (scriptIdHex == null || string.Equals(co.ScriptIdHex, scriptIdHex, StringComparison.OrdinalIgnoreCase))
                    return co;
            }
            return null;
        }

        private static long FindChildByName(byte[] buf, Dictionary<long, ObjRef> objs, ObjRef go, string childName)
        {
            var tr = FindComponent(buf, objs, go, 224, null) ?? FindComponent(buf, objs, go, 4, null);
            if (tr == null || tr.Size < 56) return 0;
            int chCount = BitConverter.ToInt32(buf, tr.Start + 52);
            if (chCount <= 0 || chCount > 128) return 0;
            for (int k = 0; k < chCount; k++)
            {
                int off = tr.Start + 56 + k * 12;
                if (off + 12 > tr.Start + tr.Size) break;
                if (BitConverter.ToInt32(buf, off) != 0) continue;
                long ctp = BitConverter.ToInt64(buf, off + 4);
                ObjRef ctr;
                if (!objs.TryGetValue(ctp, out ctr) || ctr.Size < 12) continue;
                long cgPid = BitConverter.ToInt64(buf, ctr.Start + 4);
                ObjRef cg;
                if (objs.TryGetValue(cgPid, out cg) && cg.ClassID == 1 &&
                    string.Equals(ReadGoName(buf, cg), childName, StringComparison.Ordinal))
                    return cgPid;
            }
            return 0;
        }

        private static bool ReadRectTransform(byte[] buf, Dictionary<long, ObjRef> objs, ObjRef go, out Vector2 anchoredPos, out Vector2 sizeDelta)
        {
            anchoredPos = Vector2.zero;
            sizeDelta = Vector2.zero;
            var rt = FindComponent(buf, objs, go, 224, null);
            if (rt == null || rt.Size < 96) return false;
            int chCount = BitConverter.ToInt32(buf, rt.Start + 52);
            int tail = rt.Start + 56 + chCount * 12 + 12; // after m_Children & m_Father
            if (tail + 32 > rt.Start + rt.Size) return false;
            anchoredPos = new Vector2(BitConverter.ToSingle(buf, tail + 16), BitConverter.ToSingle(buf, tail + 20));
            sizeDelta = new Vector2(BitConverter.ToSingle(buf, tail + 24), BitConverter.ToSingle(buf, tail + 28));
            return true;
        }

        private static CounterMetrics ParseSpriteCounter(byte[] buf, Dictionary<long, ObjRef> objs, ObjRef go)
        {
            var sc = FindComponent(buf, objs, go, 114, ScriptIdSpriteCounter);
            if (sc == null || sc.Size < 120) return null;

            int end = sc.Start + sc.Size;
            int p = SkipAlignedString(buf, sc.Start + 28); // m_Name
            if (p + 36 > end) return null;
            p += 12; // m_Material
            var col = new Color(
                BitConverter.ToSingle(buf, p),
                BitConverter.ToSingle(buf, p + 4),
                BitConverter.ToSingle(buf, p + 8),
                BitConverter.ToSingle(buf, p + 12));
            p += 16; // m_Color
            p += 8;  // m_RaycastTarget + m_Calls count
            p = SkipAlignedString(buf, p); // m_TypeName
            if (p + 4 > end) return null;

            int spCnt = BitConverter.ToInt32(buf, p); p += 4;
            if (spCnt < 0 || spCnt > 64 || p + spCnt * 12 > end) return null;
            p += spCnt * 12;

            p = SkipAlignedString(buf, p); // mainText
            p = SkipAlignedString(buf, p); // formatText
            if (p + 4 > end) return null;

            int fCnt = BitConverter.ToInt32(buf, p); p += 4;
            if (fCnt <= 0 || fCnt > 16) return null;

            var res = new CounterMetrics { Color = col, Scale0 = 1f };
            int[] uvStrides = new[] { 24, 28, 32, 36, 40, 44, 48, 52, 56, 60, 64, 72, 76 };

            for (int i = 0; i < fCnt && p < end; i++)
            {
                p = SkipAlignedString(buf, p); // Text
                if (p + 16 > end) break;
                float scale = BitConverter.ToSingle(buf, p);
                p += 12; // Scale + AnimationScale + AnimationYPos
                int uvCnt = BitConverter.ToInt32(buf, p); p += 4;
                if (uvCnt < 0 || uvCnt > 32) break;

                if (i == 0) res.Scale0 = scale;

                bool advanced = false;
                for (int s = 0; s < uvStrides.Length; s++)
                {
                    int q = p + uvCnt * uvStrides[s];
                    if (q + 48 > end) continue;
                    int isAnim = BitConverter.ToInt32(buf, q);
                    int k1 = BitConverter.ToInt32(buf, q + 4);
                    if ((isAnim != 0 && isAnim != 1) || k1 < 0 || k1 > 10) continue;
                    int p2 = q + 8 + k1 * 28 + 12;
                    if (p2 + 32 > end) continue;
                    int k2 = BitConverter.ToInt32(buf, p2);
                    if (k2 < 0 || k2 > 10) continue;
                    int p3 = p2 + 4 + k2 * 28 + 12;
                    if (p3 + 16 > end) continue;

                    float rx = BitConverter.ToSingle(buf, p3);
                    float ry = BitConverter.ToSingle(buf, p3 + 4);
                    float dx = BitConverter.ToSingle(buf, p3 + 8);
                    float dy = BitConverter.ToSingle(buf, p3 + 12);
                    if (!float.IsNaN(rx) && !float.IsNaN(ry) && Math.Abs(rx) < 500f && Math.Abs(ry) < 500f &&
                        dx > 0f && dx < 500f && dy > 0f && dy < 500f)
                    {
                        if (i == 1)
                        {
                            res.HasRel1 = true;
                            res.Rel1X = rx;
                        }
                        p = p3 + 16;
                        advanced = true;
                        break;
                    }
                }
                if (!advanced) break;
            }

            return res;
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

        private static uint ReadUInt32BE(byte[] b, int off)
        {
            return ((uint)b[off] << 24) | ((uint)b[off + 1] << 16) | ((uint)b[off + 2] << 8) | b[off + 3];
        }

        private static string BytesToHex(byte[] b, int off, int len)
        {
            var sb = new StringBuilder(len * 2);
            for (int i = 0; i < len; i++) sb.Append(b[off + i].ToString("x2"));
            return sb.ToString();
        }
    }
}
