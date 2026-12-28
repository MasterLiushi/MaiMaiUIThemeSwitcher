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

        // 2b. CommonMonitor upper-screen gameplay song plate (UI_MusicAchevement/UI_Achivement: 764x296 in 1.15~1.65 vs 792x288 + extra UI_Name/Image in 1.70)
        public bool HasSubMusicPlateLayout;
        public Vector2 SubMusicPlatePos;
        public Vector2 SubMusicPlateSize;
        public bool HasSubMusicNameBox;
        public bool HasSubMusicLv;
        public Vector2 SubMusicLvPos;
        public bool HasSubMusicName;
        public Vector2 SubMusicNamePos;
        public bool HasSubMusic1P;
        public Vector2 SubMusic1PPos;
        public bool HasSubMusic2P;
        public Vector2 SubMusic2PPos;
        public bool HasSubMusicMode;
        public Vector2 SubMusicModePos;
        public bool HasSubMusicUtage;
        public Vector2 SubMusicUtagePos;

        // 3. ResultMonitor UI_FarBackground/TrackNumber/UI_Track
        public bool HasResultTrackLayout;
        public Vector2 ResultTrackNumPos;
        public float ResultTrackFillScale;
        public float ResultTrackOutlineScale;
        public float ResultTrackDigitRelX;
        public Color ResultTrackOutlineColor;

        // 4. ResultMonitor Canvas/Main layout (rank parent, rating arrow/star, achievement bar/logo, gameType, medal base)
        public bool HasResultLayout;
        public Vector2 ResultRankParentPos;
        public bool HasResultRatingArrow;
        public Vector2 ResultRatingArrowPos;
        public bool HasResultRatingBase;
        public Vector2 ResultRatingBaseSize;
        public bool HasResultAchieveLogo;
        public Vector2 ResultAchieveLogoPos;
        public Vector2 ResultAchieveLogoSize;
        public bool HasResultAchieveLogoBack;
        public Vector2 ResultAchieveLogoBackPos;
        public Vector2 ResultAchieveLogoBackSize;
        public bool HasResultAchieveBase;
        public Vector2 ResultAchieveBasePos;
        public Vector2 ResultAchieveBaseSize;
        public bool HasResultNewRecord;
        public Vector2 ResultNewRecordPos;
        public bool HasResultGameType;
        public Vector2 ResultGameTypePos;
        public Vector2 ResultGameTypeSize;
        public bool HasResultMedalBase;
        public Vector2 ResultMedalBasePos;
        public Vector2 ResultMedalBaseSize;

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

                // 1b. Parse CommonProcess/RearCanvas/Sub/UI_MusicAchevement/UI_Achivement
                foreach (var kv in objs)
                {
                    var obj = kv.Value;
                    if (obj.ClassID != 1) continue;
                    if (!string.Equals(ReadGoName(buf, obj), "CommonProcess", StringComparison.Ordinal))
                        continue;

                    long achPid = FindPath(buf, objs, obj, "RearCanvas", "Sub", "UI_MusicAchevement", "UI_Achivement");
                    if (achPid == 0) continue;
                    var achGo = objs[achPid];

                    Vector2 ap, asz;
                    if (!ReadRectTransform(buf, objs, achGo, out ap, out asz))
                        continue;

                    meta.HasSubMusicPlateLayout = true;
                    meta.SubMusicPlatePos = ap;
                    meta.SubMusicPlateSize = asz;

                    long namePid = FindChildByName(buf, objs, achGo, "UI_Name");
                    if (namePid != 0)
                    {
                        Vector2 np, ns;
                        if (ReadRectTransform(buf, objs, objs[namePid], out np, out ns))
                        {
                            meta.HasSubMusicName = true;
                            meta.SubMusicNamePos = np;
                        }
                        meta.HasSubMusicNameBox = FindChildByName(buf, objs, objs[namePid], "Image") != 0;
                    }

                    long lvPid = FindChildByName(buf, objs, achGo, "Lv");
                    Vector2 lvp, lvs;
                    if (lvPid != 0 && ReadRectTransform(buf, objs, objs[lvPid], out lvp, out lvs))
                    {
                        meta.HasSubMusicLv = true;
                        meta.SubMusicLvPos = lvp;
                    }

                    long p1Pid = FindChildByName(buf, objs, achGo, "UI_1P");
                    Vector2 p1p, p1s;
                    if (p1Pid != 0 && ReadRectTransform(buf, objs, objs[p1Pid], out p1p, out p1s))
                    {
                        meta.HasSubMusic1P = true;
                        meta.SubMusic1PPos = p1p;
                    }

                    long p2Pid = FindChildByName(buf, objs, achGo, "UI_2P");
                    Vector2 p2p, p2s;
                    if (p2Pid != 0 && ReadRectTransform(buf, objs, objs[p2Pid], out p2p, out p2s))
                    {
                        meta.HasSubMusic2P = true;
                        meta.SubMusic2PPos = p2p;
                    }

                    long mcPid = FindChildByName(buf, objs, achGo, "Modechange");
                    Vector2 mcp, mcs;
                    if (mcPid != 0 && ReadRectTransform(buf, objs, objs[mcPid], out mcp, out mcs))
                    {
                        meta.HasSubMusicMode = true;
                        meta.SubMusicModePos = mcp;
                    }

                    long utgPid = FindChildByName(buf, objs, achGo, "Modechange_Utage");
                    Vector2 utgp, utgs;
                    if (utgPid != 0 && ReadRectTransform(buf, objs, objs[utgPid], out utgp, out utgs))
                    {
                        meta.HasSubMusicUtage = true;
                        meta.SubMusicUtagePos = utgp;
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

                // 3. Parse ResultProcess/Canvas/Main layout
                foreach (var kv in objs)
                {
                    var obj = kv.Value;
                    if (obj.ClassID != 1) continue;
                    if (!string.Equals(ReadGoName(buf, obj), "ResultProcess", StringComparison.Ordinal))
                        continue;

                    long canvasPid = FindChildByName(buf, objs, obj, "Canvas");
                    if (canvasPid == 0) continue;
                    long mainPid = FindChildByName(buf, objs, objs[canvasPid], "Main");
                    if (mainPid == 0) continue;

                    var mainGo = objs[mainPid];
                    long rankPid = FindChildByName(buf, objs, mainGo, "Null_RankObjectParent");
                    if (rankPid == 0) continue;

                    Vector2 rPos, rSize;
                    if (ReadRectTransform(buf, objs, objs[rankPid], out rPos, out rSize))
                    {
                        meta.HasResultLayout = true;
                        meta.ResultRankParentPos = rPos;
                    }

                    // UI_DXRating -> Base/Base_01 & DXRating/IMG_RatingArrow
                    long dxrPid = FindChildByName(buf, objs, mainGo, "UI_DXRating");
                    if (dxrPid != 0)
                    {
                        long basePid = FindPath(buf, objs, objs[dxrPid], "Base", "Base_01");
                        Vector2 bp, bs;
                        if (basePid != 0 && ReadRectTransform(buf, objs, objs[basePid], out bp, out bs))
                        {
                            meta.HasResultRatingBase = true;
                            meta.ResultRatingBaseSize = bs;
                        }
                        long arrowPid = FindPath(buf, objs, objs[dxrPid], "DXRating", "IMG_RatingArrow");
                        Vector2 ap, asz;
                        if (arrowPid != 0 && ReadRectTransform(buf, objs, objs[arrowPid], out ap, out asz))
                        {
                            meta.HasResultRatingArrow = true;
                            meta.ResultRatingArrowPos = ap;
                        }
                    }

                    // UI_Achievement -> AchievementLogo_Base -> AchievementLogo & optional IMG_TitleBack
                    long achPid = FindChildByName(buf, objs, mainGo, "UI_Achievement");
                    if (achPid != 0)
                    {
                        long logoBasePid = FindChildByName(buf, objs, objs[achPid], "AchievementLogo_Base");
                        if (logoBasePid != 0)
                        {
                            long logoPid = FindChildByName(buf, objs, objs[logoBasePid], "AchievementLogo");
                            Vector2 lp, ls;
                            if (logoPid != 0 && ReadRectTransform(buf, objs, objs[logoPid], out lp, out ls))
                            {
                                meta.HasResultAchieveLogo = true;
                                meta.ResultAchieveLogoPos = lp;
                                meta.ResultAchieveLogoSize = ls;
                            }
                            long backPid = FindChildByName(buf, objs, objs[logoBasePid], "IMG_TitleBack");
                            Vector2 bkp, bks;
                            if (backPid != 0 && ReadRectTransform(buf, objs, objs[backPid], out bkp, out bks))
                            {
                                meta.HasResultAchieveLogoBack = true;
                                meta.ResultAchieveLogoBackPos = bkp;
                                meta.ResultAchieveLogoBackSize = bks;
                            }
                        }
                    }

                    // Achievment_Base/Base_01 (under UI_Achievement_Base in 1.30+, or under UI_Achievement in 1.15)
                    long achBaseRoot = FindChildByName(buf, objs, mainGo, "UI_Achievement_Base");
                    if (achBaseRoot == 0) achBaseRoot = achPid;
                    if (achBaseRoot != 0)
                    {
                        long b01Pid = FindPath(buf, objs, objs[achBaseRoot], "UI_Achievment", "Achievment_Base", "Base_01");
                        Vector2 b01p, b01s;
                        if (b01Pid != 0 && ReadRectTransform(buf, objs, objs[b01Pid], out b01p, out b01s))
                        {
                            meta.HasResultAchieveBase = true;
                            meta.ResultAchieveBasePos = b01p;
                            meta.ResultAchieveBaseSize = b01s;
                        }
                    }

                    // UI_NewRecord
                    long nrPid = FindChildByName(buf, objs, mainGo, "UI_NewRecord");
                    Vector2 nrp, nrs;
                    if (nrPid != 0 && ReadRectTransform(buf, objs, objs[nrPid], out nrp, out nrs))
                    {
                        meta.HasResultNewRecord = true;
                        meta.ResultNewRecordPos = nrp;
                    }

                    // UI_MusicData/MusicName/GameType
                    long gtPid = FindPath(buf, objs, mainGo, "UI_MusicData", "MusicName", "GameType");
                    Vector2 gtp, gts;
                    if (gtPid != 0 && ReadRectTransform(buf, objs, objs[gtPid], out gtp, out gts))
                    {
                        meta.HasResultGameType = true;
                        meta.ResultGameTypePos = gtp;
                        meta.ResultGameTypeSize = gts;
                    }

                    // Null_MedalObject/UI_MedalDisplay/Medal_Base
                    long mbPid = FindPath(buf, objs, mainGo, "Null_MedalObject", "UI_MedalDisplay", "Medal_Base");
                    Vector2 mbp, mbs;
                    if (mbPid != 0 && ReadRectTransform(buf, objs, objs[mbPid], out mbp, out mbs))
                    {
                        meta.HasResultMedalBase = true;
                        meta.ResultMedalBasePos = mbp;
                        meta.ResultMedalBaseSize = mbs;
                    }

                    break;
                }

                if (logInfo != null)
                {
                    logInfo(string.Format(
                        "[LayoutMeta] ratingStar={0} | subTrack={1}({2:0}x{3:0}, mol=({4:0.#},{5:0.#})@{6:0.##}, den=({7:0.#},{8:0.#})@{9:0.##}) | resTrack={10}(pos=({11:0.#},{12:0.#}), sc={13:0.##}/{14:0.##}, relX={15:0.#}) | resMain={16}(rank=({17:0.#},{18:0.#}), arrowX={19:0.#}, achLogo={20:0}x{21:0}/back={22}, achBase={23:0}x{24:0}, medal={25:0}x{26:0})",
                        meta.HasRatingStar,
                        meta.HasSubTrackLayout, meta.TrackBarSize.x, meta.TrackBarSize.y,
                        meta.MoleculePos.x, meta.MoleculePos.y, meta.MoleculeScale,
                        meta.DenominatorPos.x, meta.DenominatorPos.y, meta.DenominatorScale,
                        meta.HasResultTrackLayout, meta.ResultTrackNumPos.x, meta.ResultTrackNumPos.y,
                        meta.ResultTrackFillScale, meta.ResultTrackOutlineScale, meta.ResultTrackDigitRelX,
                        meta.HasResultLayout, meta.ResultRankParentPos.x, meta.ResultRankParentPos.y,
                        meta.ResultRatingArrowPos.x,
                        meta.ResultAchieveLogoSize.x, meta.ResultAchieveLogoSize.y, meta.HasResultAchieveLogoBack,
                        meta.ResultAchieveBaseSize.x, meta.ResultAchieveBaseSize.y,
                        meta.ResultMedalBaseSize.x, meta.ResultMedalBaseSize.y));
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

        private static long FindPath(byte[] buf, Dictionary<long, ObjRef> objs, ObjRef root, params string[] names)
        {
            ObjRef cur = root;
            long pid = 0;
            for (int i = 0; i < names.Length; i++)
            {
                if (cur == null) return 0;
                pid = FindChildByName(buf, objs, cur, names[i]);
                if (pid == 0 || !objs.TryGetValue(pid, out cur)) return 0;
            }
            return pid;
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
