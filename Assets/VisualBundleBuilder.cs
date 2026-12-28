using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MaiMaiUIThemeSwitcher.Assets
{
    public sealed class VisualBundleResult
    {
        public string BundlePath;
        public string CabName;
        public int ObjectCount;
        public int TextureCount;
        public int LocalizedClips;
        public long BundleBytes;
        public bool WasCached;
        public List<string> IncludedAssets = new List<string>();
    }

    /// <summary>
    /// Synthesizes a native, self-contained Unity 2018.4.7f1 UnityFS AssetBundle
    /// directly from a theme's raw 3 files (globalgamemanagers + resources.assets + resources.assets.resS)
    /// containing ALL version-defining animated visual assets:
    ///   - common/prefabs/ui_cmn_bg
    ///   - common/prefabs/ui_cmn_subbg
    ///   - process/changescreen/prefabs/changescreen_01 (& changescreen_02)
    ///   - process/changescreen/prefabs/sub_changescreen
    ///   - process/result/prefabs/ui_background (detached dynamically from ResultProcess!)
    ///   - process/result/prefabs/clearrank/d .. sssp (all 14 animated clear ranks!)
    ///   - common/sprites/mugenmap/ui_cmn_trackstart_mugenmap (TrackStart scrolling town Sprite)
    ///   - process/trackstart/animations/bg_loop (TrackStart BG_Loop AnimationClip)
    ///
    /// Localizes ALL MonoBehaviour m_Script PPtrs AND ALL AnimationClip genericBindings script PPtrs
    /// using host 1.70 MonoScripts matched by 16-byte scriptID hash, inlines Texture2D pixel bytes,
    /// and emits standard Unity 2018.4 AssetBundle layout (m_ExplicitDataLayout=0, m_PathFlags=7).
    /// </summary>
    public static class VisualBundleBuilder
    {
        public const string PathMainBg = "common/prefabs/ui_cmn_bg";
        public const string PathSubBg = "common/prefabs/ui_cmn_subbg";
        public const string PathChangeScreenMain = "process/changescreen/prefabs/changescreen_01";
        public const string PathChangeScreenAlt = "process/changescreen/prefabs/changescreen_02";
        public const string PathChangeScreenSplash = "process/changescreen/prefabs/changescreen_04";
        public const string PathChangeScreenSub = "process/changescreen/prefabs/sub_changescreen";
        public const string PathResultBg = "process/result/prefabs/ui_background";
        public const string PathTrackStartTown = "common/sprites/mugenmap/ui_cmn_trackstart_mugenmap";
        public const string PathTrackStartScroll = "process/trackstart/animations/bg_loop";
        public const string PathClearRankPrefix = "process/result/prefabs/clearrank/";

        public static readonly string[] ClearRankNames = new[]
        {
            "d", "c", "b", "bb", "bbb", "a", "aa", "aaa", "s", "sp", "ss", "ssp", "sss", "sssp"
        };

        private const string ScriptIdImage = "e013a469bfb7003538095dcba487513d";
        private const string ScriptIdCustomImage = "a6cc7b4e5b08b9a987f88c1ed82d4539";
        private const string ScriptIdMultiImage = "b1fe4f08aeae047219ca4feaeca043d1";
        private const string ScriptIdMultipleImage = "7027c5ce35d4376b179bde43760a3d5e";
        private const string ScriptIdDecalImage = "65f1f26ea5d7c79b1ebc5905330522fe";
        private const string ScriptIdCustomWave = "e0107abaf1357ed92237b4691256e0e5";
        private const string ScriptIdBgController = "d14f460d9307a45b583fb88f576c3e0e";
        private const string ScriptIdSubBgController = "e2b66de9444f6114ad21fb83c8d7080f";

        private sealed class RawTypeEntry
        {
            public int ClassID;
            public byte IsStripped;
            public short ScriptTypeIndex;
            public byte[] ScriptID;    // 16 bytes when ClassID == 114
            public byte[] OldTypeHash; // 16 bytes
            public string ScriptIdHex;
        }

        private sealed class RawObjectEntry
        {
            public long PathID;
            public long ByteStart;
            public uint ByteSize;
            public int TypeID;
            public int ClassID;
        }

        private sealed class RawScriptRef
        {
            public int FileIndex;
            public long IdInFile;
        }

        private sealed class RawSerializedFile
        {
            public byte[] Buf;
            public string UnityVersion;
            public int TargetPlatform;
            public List<RawTypeEntry> Types = new List<RawTypeEntry>();
            public Dictionary<long, RawObjectEntry> Objects = new Dictionary<long, RawObjectEntry>();
            public List<RawScriptRef> ScriptTypes = new List<RawScriptRef>();
            public List<string> Externals = new List<string>();
        }

        private sealed class HostScriptInfo
        {
            public byte[] ScriptID;
            public byte[] OldTypeHash;
            public byte[] MonoScriptBytes;
            public byte[] MonoScriptTypeHash;
        }

        private sealed class EmittedObject
        {
            public long PathID;
            public int NewTypeID;
            public byte[] Data;
        }

        private sealed class ClipTailInfo
        {
            public int BindingsStart;
            public int BindingsCount;
            public int SpritesCountOffset;
            public int SpritesCount;
        }

        private const string CacheFileName = "_maitheme_visual_v9.ab";
        private const string StampFileName = "_maitheme_visual_v9.stamp";

        // Known Unity 2018.4.7f1 Win64 AssetBundle (ClassID 142) OldTypeHash fallback (also dynamically probed from host StreamingAssets)
        private static readonly byte[] DefaultAssetBundleTypeHash201847 = new byte[]
        {
            0x97, 0xda, 0x5f, 0x46, 0x88, 0xe4, 0x5a, 0x57,
            0xc8, 0xb4, 0x2d, 0x4f, 0x42, 0x49, 0x72, 0x97
        };

        public static VisualBundleResult BuildOrGetCached(
            string themeFolder,
            string baseDataDir,
            IEnumerable<string> extraBundleSearchDirs,
            Action<string> logInfo,
            Action<string> logWarn)
        {
            string themeGgm = Path.Combine(themeFolder, "globalgamemanagers");
            string themeRes = Path.Combine(themeFolder, "resources.assets");
            string themeResS = Path.Combine(themeFolder, "resources.assets.resS");

            if (!File.Exists(themeGgm) || !File.Exists(themeRes))
                return null;

            string bundlePath = Path.Combine(themeFolder, CacheFileName);
            string stampPath = Path.Combine(themeFolder, StampFileName);

            var resInfo = new FileInfo(themeRes);
            var ggmInfo = new FileInfo(themeGgm);
            string expectedStamp = string.Format("v9|{0}|{1}|{2}|{3}",
                resInfo.Length, resInfo.LastWriteTimeUtc.Ticks,
                ggmInfo.Length, ggmInfo.LastWriteTimeUtc.Ticks);

            if (File.Exists(bundlePath) && File.Exists(stampPath))
            {
                try
                {
                    if (string.Equals(File.ReadAllText(stampPath).Trim(), expectedStamp, StringComparison.Ordinal))
                    {
                        var bi = new FileInfo(bundlePath);
                        if (bi.Length > 4096)
                        {
                            return new VisualBundleResult
                            {
                                BundlePath = bundlePath,
                                BundleBytes = bi.Length,
                                WasCached = true
                            };
                        }
                    }
                }
                catch { }
            }

            // 1. Load host 1.70 MonoScript metadata, built-in Shaders, class hashes & real ClassID 142 OldTypeHash
            Dictionary<int, byte[]> hostClassHashes;
            Dictionary<long, byte[]> hostBuiltinShaders;
            var hostScripts = LoadHostScriptMap(baseDataDir, out hostClassHashes, out hostBuiltinShaders);
            byte[] assetBundleTypeHash = TryReadHostAssetBundleTypeHash(baseDataDir, extraBundleSearchDirs, logInfo, logWarn);
            if (assetBundleTypeHash == null)
                assetBundleTypeHash = (byte[])DefaultAssetBundleTypeHash201847.Clone();

            // 2. Parse theme globalgamemanagers + resources.assets
            var ggmFile = ParseRawSerializedFile(themeGgm);
            var resFile = ParseRawSerializedFile(themeRes);

            // Build oldScriptPid (in theme's globalgamemanagers.assets) -> ScriptIdHex map directly from resFile!
            var oldScriptPidToHex = new Dictionary<long, string>();
            for (int i = 0; i < resFile.Types.Count; i++)
            {
                var t = resFile.Types[i];
                if (t.ClassID == 114 && !string.IsNullOrEmpty(t.ScriptIdHex) &&
                    t.ScriptTypeIndex >= 0 && t.ScriptTypeIndex < resFile.ScriptTypes.Count)
                {
                    var sr = resFile.ScriptTypes[t.ScriptTypeIndex];
                    if (sr.FileIndex == 1 && !oldScriptPidToHex.ContainsKey(sr.IdInFile))
                        oldScriptPidToHex[sr.IdInFile] = t.ScriptIdHex;
                }
            }

            // 3. Find ALL target visual assets (BG, SubBG, ChangeScreens, Result UI_Background, ClearRanks, TrackStart)
            var containerAssets = FindTargetAssets(ggmFile, resFile);

            // Dynamically locate ResultProcess's UI_Background and detach its father & UI_Track children!
            var patchedTransforms = new Dictionary<long, byte[]>();
            var skipChildrenOfTr = new HashSet<long>();
            long resultBgPid = FindAndPrepareResultBackground(resFile, patchedTransforms, skipChildrenOfTr);
            if (resultBgPid != 0)
                containerAssets[PathResultBg] = resultBgPid;

            if (containerAssets.Count == 0)
            {
                if (logWarn != null) logWarn("No target visual assets found in theme: " + themeFolder);
                return null;
            }

            // 4. Trace exact transitive dependency closure (including 2D UI, 3D Mesh/Material/Shader, AnimationClip curves & scripts!)
            var clipReferencedScriptPids = new HashSet<long>();
            var externalShaderPids = new HashSet<long>();
            var closureIds = TraceExactClosure(resFile, containerAssets.Values, skipChildrenOfTr, clipReferencedScriptPids, externalShaderPids);

            // 5. Collect used types, remap MonoScripts from host 1.70, inline Texture2D data, localize AnimationClips
            var emittedObjects = new List<EmittedObject>();
            var newTypes = new List<RawTypeEntry>();
            var newScriptTypes = new List<RawScriptRef>();

            // Type 0: AssetBundle (ClassID 142)
            newTypes.Add(new RawTypeEntry
            {
                ClassID = 142,
                IsStripped = 0,
                ScriptTypeIndex = -1,
                OldTypeHash = assetBundleTypeHash
            });

            // Type 1: MonoScript (ClassID 115)
            byte[] monoScriptTypeHash = new byte[16];
            foreach (var hs in hostScripts.Values)
            {
                if (hs.MonoScriptTypeHash != null) { monoScriptTypeHash = hs.MonoScriptTypeHash; break; }
            }
            newTypes.Add(new RawTypeEntry
            {
                ClassID = 115,
                IsStripped = 0,
                ScriptTypeIndex = -1,
                OldTypeHash = monoScriptTypeHash
            });

            var oldToNewTypeId = new Dictionary<int, int>();
            var scriptHexToLocalPathId = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var oldScriptPidToLocalPathId = new Dictionary<long, long>();

            long nextLocalId = 9000001L;
            while (closureIds.Contains(nextLocalId)) nextLocalId++;

            Func<string, long> ensureLocalMonoScript = (scriptHex) =>
            {
                long existing;
                if (scriptHexToLocalPathId.TryGetValue(scriptHex, out existing))
                    return existing;

                HostScriptInfo hostInfo;
                if (!hostScripts.TryGetValue(scriptHex, out hostInfo))
                    return 0L;

                long localPid = nextLocalId++;
                while (closureIds.Contains(localPid)) localPid = nextLocalId++;
                scriptHexToLocalPathId[scriptHex] = localPid;

                emittedObjects.Add(new EmittedObject
                {
                    PathID = localPid,
                    NewTypeID = 1, // MonoScript
                    Data = hostInfo.MonoScriptBytes
                });
                return localPid;
            };

            // Collect needed types from closure
            foreach (long pid in closureIds)
            {
                var obj = resFile.Objects[pid];
                if (oldToNewTypeId.ContainsKey(obj.TypeID)) continue;

                var oldType = resFile.Types[obj.TypeID];
                if (oldType.ClassID == 114)
                {
                    HostScriptInfo hostInfo;
                    if (!hostScripts.TryGetValue(oldType.ScriptIdHex, out hostInfo))
                    {
                        if (logWarn != null)
                            logWarn("Unmapped MonoBehaviour scriptID in visual closure: " + oldType.ScriptIdHex);
                        continue;
                    }

                    long localScriptPid = ensureLocalMonoScript(oldType.ScriptIdHex);

                    // Record oldScriptPid -> localScriptPid for AnimationClip binding localization
                    if (oldType.ScriptTypeIndex >= 0 && oldType.ScriptTypeIndex < resFile.ScriptTypes.Count)
                    {
                        var sr = resFile.ScriptTypes[oldType.ScriptTypeIndex];
                        if (sr.FileIndex == 1)
                            oldScriptPidToLocalPathId[sr.IdInFile] = localScriptPid;
                    }

                    short newScriptTypeIndex = (short)newScriptTypes.Count;
                    newScriptTypes.Add(new RawScriptRef
                    {
                        FileIndex = 0,
                        IdInFile = localScriptPid
                    });

                    int newTid = newTypes.Count;
                    newTypes.Add(new RawTypeEntry
                    {
                        ClassID = 114,
                        IsStripped = oldType.IsStripped,
                        ScriptTypeIndex = newScriptTypeIndex,
                        ScriptID = (byte[])hostInfo.ScriptID.Clone(),
                        OldTypeHash = (byte[])hostInfo.OldTypeHash.Clone(),
                        ScriptIdHex = oldType.ScriptIdHex
                    });
                    oldToNewTypeId[obj.TypeID] = newTid;
                }
                else
                {
                    int newTid = newTypes.Count;
                    byte[] clsHash;
                    if (!hostClassHashes.TryGetValue(oldType.ClassID, out clsHash))
                        clsHash = oldType.OldTypeHash;
                    newTypes.Add(new RawTypeEntry
                    {
                        ClassID = oldType.ClassID,
                        IsStripped = oldType.IsStripped,
                        ScriptTypeIndex = -1,
                        OldTypeHash = (byte[])clsHash.Clone()
                    });
                    oldToNewTypeId[obj.TypeID] = newTid;
                }
            }

            // Ensure every MonoScript referenced by AnimationClip genericBindings is also embedded & mapped!
            foreach (long oldSpid in clipReferencedScriptPids)
            {
                if (oldScriptPidToLocalPathId.ContainsKey(oldSpid)) continue;
                string hex;
                if (oldScriptPidToHex.TryGetValue(oldSpid, out hex))
                {
                    long localPid = ensureLocalMonoScript(hex);
                    if (localPid != 0)
                        oldScriptPidToLocalPathId[oldSpid] = localPid;
                }
            }

            // Embed any external built-in Shaders (fileID=1, e.g. Standard shader #3 in globalgamemanagers.assets)
            // referenced by 3D Materials (such as 1.60/1.65 mat_nw_circle_b) locally into this CAB!
            var extShaderToLocalPathId = new Dictionary<long, long>();
            if (externalShaderPids.Count > 0 && hostBuiltinShaders != null)
            {
                int shaderTypeId = -1;
                for (int i = 0; i < newTypes.Count; i++)
                {
                    if (newTypes[i].ClassID == 48) { shaderTypeId = i; break; }
                }
                if (shaderTypeId < 0)
                {
                    byte[] shHash;
                    if (!hostClassHashes.TryGetValue(48, out shHash)) shHash = new byte[16];
                    shaderTypeId = newTypes.Count;
                    newTypes.Add(new RawTypeEntry
                    {
                        ClassID = 48,
                        IsStripped = 0,
                        ScriptTypeIndex = -1,
                        OldTypeHash = (byte[])shHash.Clone()
                    });
                }

                foreach (long extShaderPid in externalShaderPids)
                {
                    byte[] shBytes;
                    if (hostBuiltinShaders.TryGetValue(extShaderPid, out shBytes) && shBytes != null)
                    {
                        long localShPid = nextLocalId++;
                        while (closureIds.Contains(localShPid)) localShPid = nextLocalId++;
                        extShaderToLocalPathId[extShaderPid] = localShPid;
                        emittedObjects.Add(new EmittedObject
                        {
                            PathID = localShPid,
                            NewTypeID = shaderTypeId,
                            Data = shBytes
                        });
                    }
                }
            }

            // Unity hardcodes kAssetBundlePathID = 1 when loading an AssetBundle CAB.
            // If any closure object sits at PathID = 1 (e.g. 1.15 Default-ParticleSystem Material),
            // relocate it to a fresh local PathID and rewrite all local (0, 1) references!
            long relocatedPid1 = 0L;
            if (closureIds.Contains(1L))
            {
                relocatedPid1 = nextLocalId++;
                while (closureIds.Contains(relocatedPid1)) relocatedPid1 = nextLocalId++;

                var containerKeys = new List<string>(containerAssets.Keys);
                for (int i = 0; i < containerKeys.Count; i++)
                {
                    if (containerAssets[containerKeys[i]] == 1L)
                        containerAssets[containerKeys[i]] = relocatedPid1;
                }
            }

            // Emit all closure objects (inline Texture2D pixel bytes, localize MonoBehaviour & AnimationClip scripts)
            int texCount = 0;
            int localizedClips = 0;

            using (var srcResS = File.Exists(themeResS) ? new FileStream(themeResS, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null)
            {
                var sortedPids = new List<long>(closureIds);
                sortedPids.Sort();

                for (int i = 0; i < sortedPids.Count; i++)
                {
                    long pid = sortedPids[i];
                    var obj = resFile.Objects[pid];
                    int newTid;
                    if (!oldToNewTypeId.TryGetValue(obj.TypeID, out newTid))
                        continue;

                    byte[] data;
                    byte[] customTransform;
                    if (patchedTransforms.TryGetValue(pid, out customTransform))
                    {
                        data = customTransform;
                    }
                    else
                    {
                        data = new byte[obj.ByteSize];
                        Buffer.BlockCopy(resFile.Buf, (int)obj.ByteStart, data, 0, (int)obj.ByteSize);
                    }

                    if (obj.ClassID == 114)
                    {
                        var oldType = resFile.Types[obj.TypeID];
                        long localScriptPid;
                        if (scriptHexToLocalPathId.TryGetValue(oldType.ScriptIdHex, out localScriptPid))
                        {
                            // Patch m_Script PPtr at offset 16 (fileID=0, pathID=localScriptPid)
                            WriteInt32LE(data, 16, 0);
                            WriteInt64LE(data, 20, localScriptPid);

                            // Special 1.55/1.60/1.65 -> 1.70 migration for SubBGController & BGController
                            // (1.70 appended empty List<ScreenClipSetter> count=0 => 56 bytes -> 60 bytes)
                            if ((string.Equals(oldType.ScriptIdHex, ScriptIdSubBgController, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(oldType.ScriptIdHex, ScriptIdBgController, StringComparison.OrdinalIgnoreCase)) &&
                                data.Length == 56)
                            {
                                byte[] migrated = new byte[60];
                                Buffer.BlockCopy(data, 0, migrated, 0, 56);
                                data = migrated;
                            }

                            // If PathID=1 was relocated (e.g. a Material), remap Image m_Material PPtr if it pointed to (0, 1)
                            if (relocatedPid1 != 0L && data.Length >= 44)
                            {
                                string sid = oldType.ScriptIdHex;
                                if (string.Equals(sid, ScriptIdImage, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(sid, ScriptIdCustomImage, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(sid, ScriptIdMultiImage, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(sid, ScriptIdMultipleImage, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(sid, ScriptIdDecalImage, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(sid, ScriptIdCustomWave, StringComparison.OrdinalIgnoreCase))
                                {
                                    int matOff = SkipAlignedString(data, 28);
                                    if (matOff + 12 <= data.Length &&
                                        BitConverter.ToInt32(data, matOff) == 0 &&
                                        BitConverter.ToInt64(data, matOff + 4) == 1L)
                                    {
                                        WriteInt64LE(data, matOff + 4, relocatedPid1);
                                    }
                                }
                            }
                        }
                    }
                    else if (obj.ClassID == 21) // Material: localize external built-in m_Shader PPtr (fileID=1 -> local embedded shader)
                    {
                        if (extShaderToLocalPathId.Count > 0)
                        {
                            int spOff = SkipAlignedString(data, 0);
                            if (spOff + 12 <= data.Length && BitConverter.ToInt32(data, spOff) == 1)
                            {
                                long extShPid = BitConverter.ToInt64(data, spOff + 4);
                                long localShPid;
                                if (extShaderToLocalPathId.TryGetValue(extShPid, out localShPid))
                                {
                                    WriteInt32LE(data, spOff, 0);
                                    WriteInt64LE(data, spOff + 4, localShPid);
                                }
                            }
                        }
                    }
                    else if (obj.ClassID == 23 || obj.ClassID == 137 || obj.ClassID == 199 || obj.ClassID == 212) // Renderers: clear external Materials on SpriteRenderer & remap relocated PathID=1
                    {
                        if (data.Length >= 68)
                        {
                            int matCount = BitConverter.ToInt32(data, 64);
                            if (matCount > 0 && matCount <= 64)
                            {
                                int mp = 68;
                                for (int m = 0; m < matCount && mp + 12 <= data.Length; m++)
                                {
                                    int mf = BitConverter.ToInt32(data, mp);
                                    long mpid = BitConverter.ToInt64(data, mp + 4);
                                    if (obj.ClassID == 212 && mf != 0)
                                    {
                                        WriteInt32LE(data, mp, 0);
                                        WriteInt64LE(data, mp + 4, 0L);
                                    }
                                    else if (relocatedPid1 != 0L && mf == 0 && mpid == 1L)
                                    {
                                        WriteInt64LE(data, mp + 4, relocatedPid1);
                                    }
                                    mp += 12;
                                }
                            }
                        }
                    }
                    else if (obj.ClassID == 74) // AnimationClip: localize genericBindings script PPtrs!
                    {
                        if (LocalizeAnimationClip(data, resFile, oldScriptPidToLocalPathId))
                            localizedClips++;
                    }
                    else if (obj.ClassID == 28) // Texture2D: inline raw pixel bytes from resources.assets.resS
                    {
                        texCount++;
                        data = InlineTexture2DStreamData(data, srcResS);
                    }

                    long emittedPid = (pid == 1L && relocatedPid1 != 0L) ? relocatedPid1 : pid;
                    emittedObjects.Add(new EmittedObject
                    {
                        PathID = emittedPid,
                        NewTypeID = newTid,
                        Data = data
                    });
                }
            }

            // Unity requires AssetBundle (ClassID 142) root object strictly at PathID = 1!
            long bundleObjPathId = 1L;

            // Deterministic CAB name & bundle name
            string cabName;
            using (var md5 = MD5.Create())
            {
                byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes("MaiMaiUIThemeSwitcher|" + themeFolder.ToLowerInvariant() + "|" + expectedStamp));
                cabName = "CAB-" + BytesToHex(h);
            }
            string bundleName = "maimaiui/" + cabName.ToLowerInvariant() + ".ab";

            // Sort content objects strictly ascending by PathID before building PreloadTable
            emittedObjects.Sort((a, b) => a.PathID.CompareTo(b.PathID));

            byte[] assetBundleObjBytes = BuildAssetBundleObjectBytes(bundleName, emittedObjects, containerAssets);
            emittedObjects.Add(new EmittedObject
            {
                PathID = bundleObjPathId,
                NewTypeID = 0, // AssetBundle
                Data = assetBundleObjBytes
            });

            // CRITICAL: Unity's SerializedFile uses binary search (std::lower_bound) on m_Objects sorted by PathID!
            emittedObjects.Sort((a, b) => a.PathID.CompareTo(b.PathID));

            // Serialize single self-contained CAB file (Unity 2018.4.7f1 Format 17)
            byte[] cabBytes = WriteSerializedFileFormat17(
                resFile.UnityVersion,
                resFile.TargetPlatform,
                newTypes,
                emittedObjects,
                newScriptTypes);

            // Wrap CAB in standard UnityFS v6 container (1 uncompressed block, flags=0, 1 CAB node flags=4)
            byte[] unityFsBytes = WriteUnityFSBundle(cabName, cabBytes);

            // Write to cache path (atomic temp + move)
            string tmpPath = bundlePath + ".tmp";
            File.WriteAllBytes(tmpPath, unityFsBytes);
            if (File.Exists(bundlePath)) File.Delete(bundlePath);
            File.Move(tmpPath, bundlePath);
            File.WriteAllText(stampPath, expectedStamp, new UTF8Encoding(false));

            if (logInfo != null)
            {
                logInfo(string.Format(
                    "Synthesized visual AssetBundle '{0}' ({1:0.00} MB, {2} objects, {3} textures, {4} localized clips, {5} container assets)",
                    Path.GetFileName(bundlePath), unityFsBytes.Length / (1024.0 * 1024.0),
                    emittedObjects.Count, texCount, localizedClips, containerAssets.Count));
            }

            return new VisualBundleResult
            {
                BundlePath = bundlePath,
                CabName = cabName,
                ObjectCount = emittedObjects.Count,
                TextureCount = texCount,
                LocalizedClips = localizedClips,
                BundleBytes = unityFsBytes.Length,
                WasCached = false,
                IncludedAssets = new List<string>(containerAssets.Keys)
            };
        }

        /// <summary>
        /// Dynamically finds ResultProcess's UI_Background GameObject (has Animator + child UI_FarBackground),
        /// detaches its root RectTransform (m_Father = 0) AND clears TrackNumber/UI_Track's m_Children = []
        /// so old-version SpriteCounter / TextMeshProUGUI are cleanly excluded while keeping all native Result animations.
        /// Works generically across 1.30 (Festival), 1.55 (PrismPlus), and future versions!
        /// </summary>
        private static long FindAndPrepareResultBackground(
            RawSerializedFile res,
            Dictionary<long, byte[]> patchedTransforms,
            HashSet<long> skipChildrenOfTr)
        {
            byte[] buf = res.Buf;

            foreach (var kv in res.Objects)
            {
                var go = kv.Value;
                if (go.ClassID != 1) continue;
                int start = (int)go.ByteStart;
                int size = (int)go.ByteSize;
                int cc = BitConverter.ToInt32(buf, start);
                if (cc <= 0 || cc > 32) continue;

                string name = ReadGameObjectName(buf, start, size, cc);
                if (!string.Equals(name, "UI_Background", StringComparison.Ordinal))
                    continue;

                long rootTrPid = 0;
                bool hasAnim = false;
                for (int i = 0; i < cc; i++)
                {
                    int cf = BitConverter.ToInt32(buf, start + 4 + i * 12);
                    long cp = BitConverter.ToInt64(buf, start + 4 + i * 12 + 4);
                    if (cf != 0) continue;
                    RawObjectEntry co;
                    if (!res.Objects.TryGetValue(cp, out co)) continue;
                    if (co.ClassID == 4 || co.ClassID == 224) rootTrPid = cp;
                    else if (co.ClassID == 95) hasAnim = true;
                }
                if (!hasAnim || rootTrPid == 0) continue;

                long farBgPid = FindChildGoByName(res, rootTrPid, "UI_FarBackground");
                if (farBgPid == 0) continue;

                // Found Result UI_Background!
                // 1. Detach rootTrPid.m_Father -> (0, 0)
                RawObjectEntry rootTrObj = res.Objects[rootTrPid];
                byte[] rootTrBytes = new byte[rootTrObj.ByteSize];
                Buffer.BlockCopy(buf, (int)rootTrObj.ByteStart, rootTrBytes, 0, (int)rootTrObj.ByteSize);
                int chCount = BitConverter.ToInt32(rootTrBytes, 52);
                int fatherOff = 56 + chCount * 12;
                if (fatherOff + 12 <= rootTrBytes.Length)
                {
                    WriteInt32LE(rootTrBytes, fatherOff, 0);
                    WriteInt64LE(rootTrBytes, fatherOff + 4, 0L);
                    patchedTransforms[rootTrPid] = rootTrBytes;
                }

                // 2. Find TrackNumber/UI_Track and clear its m_Children = []
                long farTrPid = GetTransformPid(res, farBgPid);
                long trackNumPid = farTrPid != 0 ? FindChildGoByName(res, farTrPid, "TrackNumber") : 0;
                long trackNumTrPid = trackNumPid != 0 ? GetTransformPid(res, trackNumPid) : 0;
                long uiTrackPid = trackNumTrPid != 0 ? FindChildGoByName(res, trackNumTrPid, "UI_Track") : 0;
                long uiTrackTrPid = uiTrackPid != 0 ? GetTransformPid(res, uiTrackPid) : 0;

                if (uiTrackTrPid != 0)
                {
                    RawObjectEntry trObj = res.Objects[uiTrackTrPid];
                    int origStart = (int)trObj.ByteStart;
                    int origSize = (int)trObj.ByteSize;
                    int oldChCount = BitConverter.ToInt32(buf, origStart + 52);
                    int tailOff = 56 + oldChCount * 12;
                    if (tailOff <= origSize)
                    {
                        int tailLen = origSize - tailOff;
                        byte[] newTr = new byte[56 + tailLen];
                        Buffer.BlockCopy(buf, origStart, newTr, 0, 52);
                        WriteInt32LE(newTr, 52, 0); // m_Children.Count = 0
                        Buffer.BlockCopy(buf, origStart + tailOff, newTr, 56, tailLen);
                        patchedTransforms[uiTrackTrPid] = newTr;
                        skipChildrenOfTr.Add(uiTrackTrPid);
                    }
                }

                return go.PathID;
            }

            return 0L;
        }

        private static long GetTransformPid(RawSerializedFile res, long goPid)
        {
            RawObjectEntry go;
            if (!res.Objects.TryGetValue(goPid, out go) || go.ClassID != 1) return 0;
            byte[] buf = res.Buf;
            int start = (int)go.ByteStart;
            int cc = BitConverter.ToInt32(buf, start);
            for (int i = 0; i < cc; i++)
            {
                int cf = BitConverter.ToInt32(buf, start + 4 + i * 12);
                long cp = BitConverter.ToInt64(buf, start + 4 + i * 12 + 4);
                if (cf != 0) continue;
                RawObjectEntry co;
                if (res.Objects.TryGetValue(cp, out co) && (co.ClassID == 4 || co.ClassID == 224))
                    return cp;
            }
            return 0;
        }

        private static long FindChildGoByName(RawSerializedFile res, long trPid, string targetName)
        {
            RawObjectEntry tr;
            if (!res.Objects.TryGetValue(trPid, out tr)) return 0;
            byte[] buf = res.Buf;
            int start = (int)tr.ByteStart;
            int chCount = BitConverter.ToInt32(buf, start + 52);
            for (int k = 0; k < chCount; k++)
            {
                int cf = BitConverter.ToInt32(buf, start + 56 + k * 12);
                long ctp = BitConverter.ToInt64(buf, start + 56 + k * 12 + 4);
                if (cf != 0) continue;
                RawObjectEntry ctr;
                if (!res.Objects.TryGetValue(ctp, out ctr)) continue;
                long chGoPid = BitConverter.ToInt64(buf, (int)ctr.ByteStart + 4);
                RawObjectEntry chGo;
                if (!res.Objects.TryGetValue(chGoPid, out chGo) || chGo.ClassID != 1) continue;
                int cc = BitConverter.ToInt32(buf, (int)chGo.ByteStart);
                string n = ReadGameObjectName(buf, (int)chGo.ByteStart, (int)chGo.ByteSize, cc);
                if (string.Equals(n, targetName, StringComparison.Ordinal))
                    return chGoPid;
            }
            return 0;
        }

        private static string ReadGameObjectName(byte[] buf, int start, int size, int compCount)
        {
            int p = start + 4 + compCount * 12 + 4;
            if (p + 4 > start + size) return string.Empty;
            int len = BitConverter.ToInt32(buf, p);
            p += 4;
            if (len <= 0 || len > 128 || p + len > start + size) return string.Empty;
            return Encoding.UTF8.GetString(buf, p, len);
        }

        private static Dictionary<string, HostScriptInfo> LoadHostScriptMap(
            string baseDataDir,
            out Dictionary<int, byte[]> hostClassHashes,
            out Dictionary<long, byte[]> hostBuiltinShaders)
        {
            hostClassHashes = new Dictionary<int, byte[]>();
            hostBuiltinShaders = new Dictionary<long, byte[]>();
            string hostGgmAssetsPath = Path.Combine(baseDataDir, "globalgamemanagers.assets");
            string hostResPath = Path.Combine(baseDataDir, "resources.assets");

            var ggmA = ParseRawSerializedFile(hostGgmAssetsPath);
            var hostRes = ParseRawSerializedFile(hostResPath);

            // Cache built-in Shaders (ClassID 48) from host globalgamemanagers.assets (e.g. PathID 3 = Standard)
            foreach (var kv in ggmA.Objects)
            {
                if (kv.Value.ClassID == 48)
                {
                    byte[] shBytes = new byte[kv.Value.ByteSize];
                    Buffer.BlockCopy(ggmA.Buf, (int)kv.Value.ByteStart, shBytes, 0, (int)kv.Value.ByteSize);
                    hostBuiltinShaders[kv.Key] = shBytes;
                }
            }

            for (int i = 0; i < hostRes.Types.Count; i++)
            {
                var t = hostRes.Types[i];
                if (t.ClassID != 114 && !hostClassHashes.ContainsKey(t.ClassID))
                    hostClassHashes[t.ClassID] = t.OldTypeHash;
            }
            for (int i = 0; i < ggmA.Types.Count; i++)
            {
                var t = ggmA.Types[i];
                if (t.ClassID != 114 && !hostClassHashes.ContainsKey(t.ClassID))
                    hostClassHashes[t.ClassID] = t.OldTypeHash;
            }

            int ggmAFileId = -1;
            for (int i = 0; i < hostRes.Externals.Count; i++)
            {
                if (string.Equals(hostRes.Externals[i], "globalgamemanagers.assets", StringComparison.OrdinalIgnoreCase))
                {
                    ggmAFileId = i + 1;
                    break;
                }
            }

            byte[] msTypeHash = new byte[16];
            for (int i = 0; i < ggmA.Types.Count; i++)
            {
                if (ggmA.Types[i].ClassID == 115)
                {
                    msTypeHash = ggmA.Types[i].OldTypeHash;
                    break;
                }
            }

            var map = new Dictionary<string, HostScriptInfo>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < hostRes.Types.Count; i++)
            {
                var t = hostRes.Types[i];
                if (t.ClassID != 114 || t.ScriptTypeIndex < 0 || t.ScriptTypeIndex >= hostRes.ScriptTypes.Count)
                    continue;
                if (map.ContainsKey(t.ScriptIdHex))
                    continue;

                var sr = hostRes.ScriptTypes[t.ScriptTypeIndex];
                if (sr.FileIndex != ggmAFileId)
                    continue;

                RawObjectEntry msObj;
                if (!ggmA.Objects.TryGetValue(sr.IdInFile, out msObj) || msObj.ClassID != 115)
                    continue;

                byte[] msBytes = new byte[msObj.ByteSize];
                Buffer.BlockCopy(ggmA.Buf, (int)msObj.ByteStart, msBytes, 0, (int)msObj.ByteSize);

                map[t.ScriptIdHex] = new HostScriptInfo
                {
                    ScriptID = (byte[])t.ScriptID.Clone(),
                    OldTypeHash = (byte[])t.OldTypeHash.Clone(),
                    MonoScriptBytes = msBytes,
                    MonoScriptTypeHash = msTypeHash
                };
            }

            return map;
        }

        private static byte[] TryReadHostAssetBundleTypeHash(
            string baseDataDir,
            IEnumerable<string> extraBundleSearchDirs,
            Action<string> logInfo,
            Action<string> logWarn)
        {
            var searchRoots = new List<string>();
            if (extraBundleSearchDirs != null)
            {
                foreach (var d in extraBundleSearchDirs)
                {
                    if (!string.IsNullOrEmpty(d) && Directory.Exists(d))
                        searchRoots.Add(d);
                }
            }

            string streamingDir = Path.Combine(baseDataDir, "StreamingAssets");
            if (Directory.Exists(streamingDir)) searchRoots.Add(streamingDir);

            try
            {
                var parent = Directory.GetParent(baseDataDir);
                if (parent != null)
                {
                    string optDir = Path.Combine(parent.FullName, "Option");
                    if (Directory.Exists(optDir)) searchRoots.Add(optDir);
                }
            }
            catch { }

            var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int filesChecked = 0;

            for (int r = 0; r < searchRoots.Count; r++)
            {
                var stack = new Stack<string>();
                stack.Push(searchRoots[r]);
                while (stack.Count > 0 && filesChecked < 600)
                {
                    string dir = stack.Pop();
                    if (!visitedDirs.Add(dir)) continue;

                    string[] files = null;
                    try { files = Directory.GetFiles(dir); } catch { continue; }

                    for (int i = 0; i < files.Length && filesChecked < 600; i++)
                    {
                        string file = files[i];
                        string ext = Path.GetExtension(file);
                        if (ext.Equals(".manifest", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".xml", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".acb", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".awb", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".dat", StringComparison.OrdinalIgnoreCase))
                            continue;

                        filesChecked++;
                        try
                        {
                            byte[] hash = ExtractClass142HashFromUnityFS(file);
                            if (hash != null)
                            {
                                if (logInfo != null)
                                    logInfo(string.Format("Extracted host ClassID 142 OldTypeHash={0} from '{1}'", BytesToHex(hash), file));
                                return hash;
                            }
                        }
                        catch { }
                    }

                    try
                    {
                        string[] subDirs = Directory.GetDirectories(dir);
                        for (int i = 0; i < subDirs.Length; i++)
                            stack.Push(subDirs[i]);
                    }
                    catch { }
                }
            }

            return null;
        }

        private static byte[] ExtractClass142HashFromUnityFS(string filePath)
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Length < 64 || fs.Length > 32 * 1024 * 1024) return null;
                byte[] sigBuf = new byte[8];
                if (fs.Read(sigBuf, 0, 8) < 8) return null;
                if (sigBuf[0] != (byte)'U' || sigBuf[1] != (byte)'n' || sigBuf[2] != (byte)'i' ||
                    sigBuf[3] != (byte)'t' || sigBuf[4] != (byte)'y' || sigBuf[5] != (byte)'F' ||
                    sigBuf[6] != (byte)'S' || sigBuf[7] != 0)
                    return null;
            }

            byte[] raw = File.ReadAllBytes(filePath);
            using (var ms = new MemoryStream(raw))
            using (var br = new BinaryReader(ms))
            {
                string sig = ReadNullTerminatedString(br);
                if (sig != "UnityFS") return null;
                ReadUInt32BE(br);
                ReadNullTerminatedString(br);
                ReadNullTerminatedString(br);
                long fileSize = ReadInt64BE(br);
                uint cbiSize = ReadUInt32BE(br);
                uint ubiSize = ReadUInt32BE(br);
                uint flags = ReadUInt32BE(br);

                long dataStart = ms.Position;
                long biPos = ((flags & 0x80u) != 0) ? (fileSize - cbiSize) : ms.Position;
                if ((flags & 0x80u) == 0)
                    dataStart = biPos + cbiSize;

                ms.Seek(biPos, SeekOrigin.Begin);
                byte[] cbi = br.ReadBytes((int)cbiSize);
                byte[] bi;
                uint biComp = flags & 0x3Fu;
                if (biComp == 0) bi = cbi;
                else if (biComp == 2 || biComp == 3) bi = DecompressLz4Block(cbi, (int)ubiSize);
                else return null;

                int blockCount;
                uint[] blkUncomp, blkComp;
                ushort[] blkFlags;
                long cabOffset = -1, cabSize = 0;

                using (var bms = new MemoryStream(bi))
                using (var bbr = new BinaryReader(bms))
                {
                    bbr.ReadBytes(16);
                    blockCount = (int)ReadUInt32BE(bbr);
                    blkUncomp = new uint[blockCount];
                    blkComp = new uint[blockCount];
                    blkFlags = new ushort[blockCount];
                    for (int i = 0; i < blockCount; i++)
                    {
                        blkUncomp[i] = ReadUInt32BE(bbr);
                        blkComp[i] = ReadUInt32BE(bbr);
                        blkFlags[i] = ReadUInt16BE(bbr);
                    }
                    int nodeCount = (int)ReadUInt32BE(bbr);
                    for (int i = 0; i < nodeCount; i++)
                    {
                        long nOff = ReadInt64BE(bbr);
                        long nSize = ReadInt64BE(bbr);
                        uint nFlags = ReadUInt32BE(bbr);
                        ReadNullTerminatedString(bbr);
                        if ((nFlags & 4u) != 0 && cabOffset < 0)
                        {
                            cabOffset = nOff;
                            cabSize = nSize;
                        }
                    }
                }
                if (cabOffset < 0 || cabSize < 64) return null;

                long neededEnd = cabOffset + Math.Min(cabSize, 65536L);
                byte[] streamBuf;
                using (var decompMs = new MemoryStream())
                {
                    long curPos = dataStart;
                    for (int i = 0; i < blockCount && decompMs.Length < neededEnd; i++)
                    {
                        uint compType = (uint)(blkFlags[i] & 0x3F);
                        byte[] chunk = new byte[blkComp[i]];
                        Buffer.BlockCopy(raw, (int)curPos, chunk, 0, (int)blkComp[i]);
                        curPos += blkComp[i];

                        byte[] plain;
                        if (compType == 0) plain = chunk;
                        else if (compType == 2 || compType == 3) plain = DecompressLz4Block(chunk, (int)blkUncomp[i]);
                        else return null;
                        decompMs.Write(plain, 0, plain.Length);
                    }
                    streamBuf = decompMs.ToArray();
                }

                if (cabOffset + 64 > streamBuf.Length) return null;
                using (var cms = new MemoryStream(streamBuf, (int)cabOffset, streamBuf.Length - (int)cabOffset))
                using (var cbr = new BinaryReader(cms))
                {
                    ReadUInt32BE(cbr);
                    ReadUInt32BE(cbr);
                    uint fmt = ReadUInt32BE(cbr);
                    ReadUInt32BE(cbr);
                    cbr.ReadBytes(4);
                    if (fmt != 17) return null;

                    ReadNullTerminatedString(cbr);
                    cbr.ReadInt32();
                    bool hasTree = cbr.ReadByte() != 0;

                    int tc = cbr.ReadInt32();
                    for (int i = 0; i < tc; i++)
                    {
                        int cid = cbr.ReadInt32();
                        cbr.ReadByte();
                        cbr.ReadInt16();
                        if (cid == 114) cbr.ReadBytes(16);
                        byte[] oldHash = cbr.ReadBytes(16);
                        if (cid == 142) return oldHash;
                        if (hasTree)
                        {
                            int nodeCnt = cbr.ReadInt32();
                            int strLen = cbr.ReadInt32();
                            cms.Seek(nodeCnt * 24L + strLen, SeekOrigin.Current);
                        }
                    }
                }
            }
            return null;
        }

        private static byte[] DecompressLz4Block(byte[] src, int uncompSize)
        {
            byte[] dst = new byte[uncompSize];
            int sp = 0, dp = 0, srcLen = src.Length;
            while (sp < srcLen && dp < uncompSize)
            {
                int token = src[sp++];
                int litLen = token >> 4;
                if (litLen == 15)
                {
                    int b;
                    do { b = src[sp++]; litLen += b; } while (b == 255 && sp < srcLen);
                }
                if (litLen > 0)
                {
                    Buffer.BlockCopy(src, sp, dst, dp, Math.Min(litLen, uncompSize - dp));
                    sp += litLen;
                    dp += litLen;
                }
                if (sp >= srcLen || dp >= uncompSize) break;
                int offset = src[sp] | (src[sp + 1] << 8);
                sp += 2;
                if (offset <= 0 || offset > dp) break;
                int matchLen = (token & 0x0F) + 4;
                if (matchLen == 19)
                {
                    int b;
                    do { b = src[sp++]; matchLen += b; } while (b == 255 && sp < srcLen);
                }
                int matchPos = dp - offset;
                for (int k = 0; k < matchLen && dp < uncompSize; k++)
                    dst[dp++] = dst[matchPos + k];
            }
            return dst;
        }

        private static Dictionary<string, long> FindTargetAssets(RawSerializedFile ggmFile, RawSerializedFile resFile)
        {
            var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            int resFileId = -1;
            for (int i = 0; i < ggmFile.Externals.Count; i++)
            {
                if (string.Equals(ggmFile.Externals[i], "resources.assets", StringComparison.OrdinalIgnoreCase))
                {
                    resFileId = i + 1;
                    break;
                }
            }
            if (resFileId < 0) return result;

            RawObjectEntry rmObj = null;
            foreach (var obj in ggmFile.Objects.Values)
            {
                if (obj.ClassID == 147) { rmObj = obj; break; }
            }
            if (rmObj == null) return result;

            // Map desired normalized resource path -> expected Unity ClassID
            var wantedClassByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { PathMainBg, 1 },
                { PathSubBg, 1 },
                { PathChangeScreenMain, 1 },
                { PathChangeScreenAlt, 1 },
                { PathChangeScreenSplash, 1 },
                { PathChangeScreenSub, 1 },
                { PathTrackStartTown, 213 },
                { PathTrackStartScroll, 74 }
            };
            for (int i = 0; i < ClearRankNames.Length; i++)
                wantedClassByPath[PathClearRankPrefix + ClearRankNames[i]] = 1;

            using (var ms = new MemoryStream(ggmFile.Buf))
            using (var br = new BinaryReader(ms))
            {
                ms.Seek(rmObj.ByteStart, SeekOrigin.Begin);
                int count = br.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    string key = ReadAlignedString(br);
                    int fId = br.ReadInt32();
                    long pId = br.ReadInt64();
                    if (fId != resFileId || string.IsNullOrEmpty(key)) continue;

                    string norm = key.Replace('\\', '/').ToLowerInvariant();
                    int expectedCid;
                    if (wantedClassByPath.TryGetValue(norm, out expectedCid))
                    {
                        RawObjectEntry obj;
                        if (resFile.Objects.TryGetValue(pId, out obj) && obj.ClassID == expectedCid)
                            result[norm] = pId;
                    }
                }
            }

            return result;
        }

        private static HashSet<long> TraceExactClosure(
            RawSerializedFile res,
            IEnumerable<long> rootIds,
            HashSet<long> skipChildrenOfTr,
            HashSet<long> clipReferencedScriptPids,
            HashSet<long> externalShaderPids)
        {
            var visited = new HashSet<long>();
            var queue = new Queue<long>();
            foreach (long id in rootIds) queue.Enqueue(id);

            Action<int, long> enqueueLocal = (fid, pid) =>
            {
                if (fid == 0 && pid != 0 && res.Objects.ContainsKey(pid) && !visited.Contains(pid))
                    queue.Enqueue(pid);
            };

            byte[] buf = res.Buf;

            while (queue.Count > 0)
            {
                long pid = queue.Dequeue();
                if (visited.Contains(pid)) continue;
                visited.Add(pid);

                var obj = res.Objects[pid];
                int start = (int)obj.ByteStart;
                int size = (int)obj.ByteSize;

                if (obj.ClassID == 1) // GameObject
                {
                    int compCount = BitConverter.ToInt32(buf, start);
                    int p = start + 4;
                    for (int i = 0; i < compCount && p + 12 <= start + size; i++)
                    {
                        enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
                        p += 12;
                    }
                }
                else if (obj.ClassID == 4 || obj.ClassID == 224) // Transform / RectTransform
                {
                    enqueueLocal(BitConverter.ToInt32(buf, start), BitConverter.ToInt64(buf, start + 4));
                    int p = start + 52;
                    if (p + 4 <= start + size)
                    {
                        int chCount = BitConverter.ToInt32(buf, p);
                        p += 4;
                        bool skipCh = skipChildrenOfTr != null && skipChildrenOfTr.Contains(pid);
                        for (int i = 0; i < chCount && p + 12 <= start + size; i++)
                        {
                            if (!skipCh)
                                enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
                            p += 12;
                        }
                        // Note: do NOT enqueue m_Father for detached roots, otherwise we'd drag in ResultProcess!
                        // For all internal children, m_Father is already in visited.
                    }
                }
                else if (obj.ClassID == 95) // Animator
                {
                    int p = start + 28; // m_GameObject(12) + m_Enabled(4) + m_Avatar(12) -> m_Controller
                    if (p + 12 <= start + size)
                        enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
                }
                else if (obj.ClassID == 91) // AnimatorController -> AnimationClips (Class 74)
                {
                    for (int p = start; p <= start + size - 12; p += 4)
                    {
                        if (BitConverter.ToInt32(buf, p) == 0)
                        {
                            long cid = BitConverter.ToInt64(buf, p + 4);
                            RawObjectEntry target;
                            if (res.Objects.TryGetValue(cid, out target) && target.ClassID == 74)
                                enqueueLocal(0, cid);
                        }
                    }
                }
                else if (obj.ClassID == 74) // AnimationClip -> pptrCurveMapping Sprites & genericBindings scripts!
                {
                    var tail = ParseAnimationClipTail(buf, start, size, res);
                    if (tail != null)
                    {
                        // Enqueue all local Sprite PPtrs in pptrCurveMapping (crucial for Result / ClearRank clips!)
                        int spBase = start + tail.SpritesCountOffset + 4;
                        for (int s = 0; s < tail.SpritesCount; s++)
                        {
                            int sf = BitConverter.ToInt32(buf, spBase + s * 12);
                            long sp = BitConverter.ToInt64(buf, spBase + s * 12 + 4);
                            enqueueLocal(sf, sp);
                        }
                        // Collect all MonoScript PPtrs referenced in genericBindings
                        int bBase = start + tail.BindingsStart;
                        for (int b = 0; b < tail.BindingsCount; b++)
                        {
                            int sf = BitConverter.ToInt32(buf, bBase + b * 28 + 8);
                            long sp = BitConverter.ToInt64(buf, bBase + b * 28 + 12);
                            if (sf == 1 && sp != 0)
                                clipReferencedScriptPids.Add(sp);
                        }
                    }
                }
                else if (obj.ClassID == 114) // MonoBehaviour
                {
                    string sid = res.Types[obj.TypeID].ScriptIdHex;
                    TraceMonoBehaviourPPtrs(buf, start, size, sid, enqueueLocal);
                }
                else if (obj.ClassID == 33) // MeshFilter -> m_Mesh (ClassID 43) at offset 12
                {
                    if (size >= 24)
                        enqueueLocal(BitConverter.ToInt32(buf, start + 12), BitConverter.ToInt64(buf, start + 16));
                }
                else if (obj.ClassID == 23 || obj.ClassID == 137 || obj.ClassID == 199) // MeshRenderer / SkinnedMeshRenderer / ParticleSystemRenderer
                {
                    // Unity 2018.4 Renderer base: m_Materials vector starts at offset 64
                    if (size >= 68)
                    {
                        int matCount = BitConverter.ToInt32(buf, start + 64);
                        if (matCount > 0 && matCount <= 64)
                        {
                            int mp = start + 68;
                            for (int i = 0; i < matCount && mp + 12 <= start + size; i++)
                            {
                                enqueueLocal(BitConverter.ToInt32(buf, mp), BitConverter.ToInt64(buf, mp + 4));
                                mp += 12;
                            }
                        }
                    }
                    // SkinnedMeshRenderer (137) & ParticleSystemRenderer (199) may also reference a local Mesh (ClassID 43)
                    if (obj.ClassID == 137 || obj.ClassID == 199)
                    {
                        for (int q = start + 68; q <= start + size - 12; q += 4)
                        {
                            if (BitConverter.ToInt32(buf, q) == 0)
                            {
                                long refPid = BitConverter.ToInt64(buf, q + 4);
                                RawObjectEntry target;
                                if (res.Objects.TryGetValue(refPid, out target) && target.ClassID == 43)
                                    enqueueLocal(0, refPid);
                            }
                        }
                    }
                }
                else if (obj.ClassID == 21) // Material -> m_Shader (Class 48, local or external fileID=1) + Texture2D (Class 28)
                {
                    int p = SkipAlignedString(buf, start);
                    if (p + 12 <= start + size)
                    {
                        int sf = BitConverter.ToInt32(buf, p);
                        long sp = BitConverter.ToInt64(buf, p + 4);
                        if (sf == 0)
                            enqueueLocal(0, sp);
                        else if (sf == 1 && sp != 0 && externalShaderPids != null)
                            externalShaderPids.Add(sp);
                    }
                    for (int q = start; q <= start + size - 12; q += 4)
                    {
                        if (BitConverter.ToInt32(buf, q) == 0)
                        {
                            long refPid = BitConverter.ToInt64(buf, q + 4);
                            RawObjectEntry target;
                            if (res.Objects.TryGetValue(refPid, out target) && (target.ClassID == 28 || target.ClassID == 48))
                                enqueueLocal(0, refPid);
                        }
                    }
                }
                else if (obj.ClassID == 212) // SpriteRenderer (1.15 SplashPlus MainBG!) -> m_Materials (21) + m_Sprite (213)
                {
                    if (size >= 68)
                    {
                        int matCount = BitConverter.ToInt32(buf, start + 64);
                        if (matCount >= 0 && matCount <= 64)
                        {
                            int mp = start + 68;
                            for (int i = 0; i < matCount && mp + 12 <= start + size; i++)
                            {
                                enqueueLocal(BitConverter.ToInt32(buf, mp), BitConverter.ToInt64(buf, mp + 4));
                                mp += 12;
                            }
                            // Unity 2018.4 SpriteRenderer: m_Sprite follows Renderer tail (48 bytes after m_Materials)
                            int spOff = start + 68 + matCount * 12 + 48;
                            if (spOff + 12 <= start + size)
                                enqueueLocal(BitConverter.ToInt32(buf, spOff), BitConverter.ToInt64(buf, spOff + 4));
                        }
                    }
                }
                else if (obj.ClassID == 213) // Sprite -> Texture2D
                {
                    int p = SkipAlignedString(buf, start);
                    for (int q = p; q <= start + size - 12; q += 4)
                    {
                        if (BitConverter.ToInt32(buf, q) == 0)
                        {
                            long tid = BitConverter.ToInt64(buf, q + 4);
                            RawObjectEntry target;
                            if (res.Objects.TryGetValue(tid, out target) && target.ClassID == 28)
                                enqueueLocal(0, tid);
                        }
                    }
                }
            }

            return visited;
        }

        private static ClipTailInfo ParseAnimationClipTail(byte[] buf, int start, int size, RawSerializedFile res)
        {
            if (size < 20) return null;
            // m_Events.Count (last 4 bytes) must be 0
            if (BitConverter.ToInt32(buf, start + size - 4) != 0) return null;

            for (int sCount = 0; sCount <= 500; sCount++)
            {
                int sCountOff = size - 12 - sCount * 12;
                if (sCountOff < 8) break;
                if (BitConverter.ToInt32(buf, start + sCountOff) != sCount) continue;

                bool spOk = true;
                for (int s = 0; s < sCount; s++)
                {
                    int spPos = start + sCountOff + 4 + s * 12;
                    if (BitConverter.ToInt32(buf, spPos) != 0) { spOk = false; break; }
                    long sp = BitConverter.ToInt64(buf, spPos + 4);
                    if (sp != 0 && !res.Objects.ContainsKey(sp)) { spOk = false; break; }
                }
                if (!spOk) continue;

                int maxB = Math.Min(2000, (sCountOff - 4) / 28);
                for (int bCount = maxB; bCount >= 0; bCount--)
                {
                    int bStart = sCountOff - bCount * 28;
                    if (BitConverter.ToInt32(buf, start + bStart - 4) != bCount) continue;

                    bool bOk = true;
                    for (int b = 0; b < bCount; b++)
                    {
                        int bp = start + bStart + b * 28;
                        int sf = BitConverter.ToInt32(buf, bp + 8);
                        long sp = BitConverter.ToInt64(buf, bp + 12);
                        int typeId = BitConverter.ToInt32(buf, bp + 20);
                        byte isPPtr = buf[bp + 25];
                        ushort pad = BitConverter.ToUInt16(buf, bp + 26);

                        if (pad != 0 || isPPtr > 1 || typeId <= 0 || typeId > 1000) { bOk = false; break; }
                        if (sf == 0) { if (sp != 0) { bOk = false; break; } }
                        else if (sf == 1) { if (sp <= 0) { bOk = false; break; } }
                        else { bOk = false; break; }
                    }

                    if (bOk)
                    {
                        return new ClipTailInfo
                        {
                            BindingsStart = bStart,
                            BindingsCount = bCount,
                            SpritesCountOffset = sCountOff,
                            SpritesCount = sCount
                        };
                    }
                }
            }

            return null;
        }

        private static bool LocalizeAnimationClip(byte[] clipData, RawSerializedFile res, Dictionary<long, long> oldScriptPidToLocalPathId)
        {
            var tail = ParseAnimationClipTail(clipData, 0, clipData.Length, res);
            if (tail == null) return false;

            bool patchedAny = false;
            for (int b = 0; b < tail.BindingsCount; b++)
            {
                int bp = tail.BindingsStart + b * 28;
                int sf = BitConverter.ToInt32(clipData, bp + 8);
                long sp = BitConverter.ToInt64(clipData, bp + 12);
                if (sf == 1 && sp != 0)
                {
                    long localPid;
                    if (oldScriptPidToLocalPathId.TryGetValue(sp, out localPid))
                    {
                        WriteInt32LE(clipData, bp + 8, 0);
                        WriteInt64LE(clipData, bp + 12, localPid);
                        patchedAny = true;
                    }
                }
            }
            return patchedAny;
        }

        private static void TraceMonoBehaviourPPtrs(byte[] buf, int start, int size, string scriptIdHex, Action<int, long> enqueueLocal)
        {
            int end = start + size;
            if (size < 32) return;

            int p = SkipAlignedString(buf, start + 28);

            if (string.Equals(scriptIdHex, ScriptIdSubBgController, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(scriptIdHex, ScriptIdBgController, StringComparison.OrdinalIgnoreCase))
            {
                if (p + 24 <= end)
                {
                    enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
                    enqueueLocal(BitConverter.ToInt32(buf, p + 12), BitConverter.ToInt64(buf, p + 16));
                }
                return;
            }

            bool isImage = string.Equals(scriptIdHex, ScriptIdImage, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(scriptIdHex, ScriptIdCustomImage, StringComparison.OrdinalIgnoreCase);
            bool isMulti = string.Equals(scriptIdHex, ScriptIdMultiImage, StringComparison.OrdinalIgnoreCase);
            bool isMultiple = string.Equals(scriptIdHex, ScriptIdMultipleImage, StringComparison.OrdinalIgnoreCase);
            bool isDecal = string.Equals(scriptIdHex, ScriptIdDecalImage, StringComparison.OrdinalIgnoreCase);
            bool isCustomWave = string.Equals(scriptIdHex, ScriptIdCustomWave, StringComparison.OrdinalIgnoreCase);
            if (!isImage && !isMulti && !isMultiple && !isDecal && !isCustomWave)
                return;

            // m_Material (12)
            if (p + 12 > end) return;
            enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
            p += 12;

            // m_Color(16) + m_RaycastTarget(4)
            p += 20;
            if (p + 4 > end) return;

            // m_OnCullStateChanged: m_Calls count + m_TypeName string
            int callCount = BitConverter.ToInt32(buf, p); p += 4;
            if (callCount != 0) return;
            p = SkipAlignedString(buf, p);

            // m_Sprite (12)
            if (p + 12 > end) return;
            enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
            p += 12;

            // Remaining Image fields = 32 bytes
            p += 32;

            if (isMulti)
            {
                p += 4;
                if (p + 12 <= end)
                    enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
            }
            else if (isMultiple)
            {
                p += 28;
                if (p + 4 <= end)
                {
                    int count = BitConverter.ToInt32(buf, p); p += 4;
                    for (int i = 0; i < count && p + 12 <= end; i++)
                    {
                        enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
                        p += 12;
                    }
                }
            }
            else if (isDecal)
            {
                // ExpansionImage.ExpansionImage._expantionSprite immediately follows Image fields
                if (p + 12 <= end)
                    enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
            }
            else if (isCustomWave)
            {
                // ExpansionImage.CustomWave: _drawType(4) + _blendType(4) -> _edgeSprite(12)
                p += 8;
                if (p + 12 <= end)
                    enqueueLocal(BitConverter.ToInt32(buf, p), BitConverter.ToInt64(buf, p + 4));
            }
        }

        /// <summary>
        /// Inlines raw pixel data from resources.assets.resS directly inside the Texture2D object
        /// and clears m_StreamData (offset=0, size=0, path="") so the bundle needs no external .resS archive lookup.
        /// </summary>
        private static byte[] InlineTexture2DStreamData(byte[] texData, FileStream srcResS)
        {
            int p = SkipAlignedString(texData, 0);
            // forcedFallbackFormat(4) + downscaleFallback(4) + width(4) + height(4) + completeImageSize(4)
            // + textureFormat(4) + mipCount(4) + isReadable/streamingMipmaps(4) + streamingPriority(4)
            // + imageCount(4) + textureDimension(4) + GLTextureSettings(24) + lightmapFormat(4) + colorSpace(4)
            p += 76;
            if (p + 4 > texData.Length) return texData;

            int inlineSize = BitConverter.ToInt32(texData, p);
            if (inlineSize > 0) return texData; // already inline!
            if (p + 16 > texData.Length || srcResS == null) return texData;

            uint oldOffset = BitConverter.ToUInt32(texData, p + 4);
            uint oldSize = BitConverter.ToUInt32(texData, p + 8);
            if (oldSize == 0) return texData;

            byte[] pixelBuf = new byte[oldSize];
            srcResS.Seek(oldOffset, SeekOrigin.Begin);
            int totalRead = 0;
            while (totalRead < (int)oldSize)
            {
                int n = srcResS.Read(pixelBuf, totalRead, (int)oldSize - totalRead);
                if (n <= 0) break;
                totalRead += n;
            }
            if (totalRead != (int)oldSize) return texData;

            using (var ms = new MemoryStream(p + 32 + totalRead))
            using (var bw = new BinaryWriter(ms))
            {
                // Header up to image data size
                bw.Write(texData, 0, p);
                // Inline image data vector (count + bytes + 4-byte align)
                bw.Write(totalRead);
                bw.Write(pixelBuf, 0, totalRead);
                Align4Write(ms);
                // Empty StreamingInfo (offset=0, size=0, path="")
                bw.Write(0u);
                bw.Write(0u);
                bw.Write(0);
                return ms.ToArray();
            }
        }

        private static byte[] BuildAssetBundleObjectBytes(string bundleName, List<EmittedObject> contentObjects, Dictionary<string, long> containerAssets)
        {
            // Sort container keys strictly ascending (Unity uses sorted container lookup)
            var sortedContainer = new List<KeyValuePair<string, long>>(containerAssets);
            sortedContainer.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                // m_Name
                WriteAlignedString(bw, bundleName);

                // m_PreloadTable: vector<PPtr<Object>>
                bw.Write(contentObjects.Count);
                for (int i = 0; i < contentObjects.Count; i++)
                {
                    bw.Write(0); // fileID = 0
                    bw.Write(contentObjects[i].PathID);
                }

                // m_Container: map<string, AssetInfo>
                bw.Write(sortedContainer.Count);
                for (int i = 0; i < sortedContainer.Count; i++)
                {
                    WriteAlignedString(bw, sortedContainer[i].Key);
                    bw.Write(0);                    // preloadIndex
                    bw.Write(contentObjects.Count); // preloadSize
                    bw.Write(0);                    // asset.fileID
                    bw.Write(sortedContainer[i].Value); // asset.pathID
                }

                // m_MainAsset (AssetInfo)
                bw.Write(0);
                bw.Write(0);
                bw.Write(0);
                bw.Write(0L);

                // m_RuntimeCompatibility (uint32 = 1)
                bw.Write((uint)1);

                // m_AssetBundleName
                WriteAlignedString(bw, bundleName);

                // m_Dependencies (vector<string>)
                bw.Write(0);

                // m_IsStreamedSceneAssetBundle (bool + 3 pad)
                bw.Write(0);

                // m_ExplicitDataLayout = 0, m_PathFlags = 7 (standard Unity 2018.4 AssetBundle layout)
                bw.Write(0);
                bw.Write(7);

                // m_SceneHashes (map<string, string>)
                bw.Write(0);

                return ms.ToArray();
            }
        }

        private static byte[] WriteSerializedFileFormat17(
            string unityVersion,
            int targetPlatform,
            List<RawTypeEntry> types,
            List<EmittedObject> objects,
            List<RawScriptRef> scriptTypes)
        {
            byte[] metadata;
            using (var metaMs = new MemoryStream())
            using (var bw = new BinaryWriter(metaMs))
            {
                WriteNullTerminatedString(bw, unityVersion);
                bw.Write(targetPlatform);
                bw.Write((byte)0); // enableTypeTree = false

                bw.Write(types.Count);
                for (int i = 0; i < types.Count; i++)
                {
                    var t = types[i];
                    bw.Write(t.ClassID);
                    bw.Write(t.IsStripped);
                    bw.Write(t.ScriptTypeIndex);
                    if (t.ClassID == 114)
                        bw.Write(t.ScriptID, 0, 16);
                    bw.Write(t.OldTypeHash, 0, 16);
                }

                bw.Write(objects.Count);
                uint relOff = 0;
                for (int i = 0; i < objects.Count; i++)
                {
                    Align4Write(metaMs);
                    relOff = (relOff + 7u) & ~7u;
                    bw.Write(objects[i].PathID);
                    bw.Write(relOff);
                    bw.Write((uint)objects[i].Data.Length);
                    bw.Write(objects[i].NewTypeID);
                    relOff += (uint)objects[i].Data.Length;
                }

                bw.Write(scriptTypes.Count);
                for (int i = 0; i < scriptTypes.Count; i++)
                {
                    bw.Write(scriptTypes[i].FileIndex);
                    Align4Write(metaMs);
                    bw.Write(scriptTypes[i].IdInFile);
                }

                // Externals: empty
                bw.Write(0);
                // UserInformation: empty string
                bw.Write((byte)0);

                metadata = metaMs.ToArray();
            }

            uint headerAndMeta = (uint)(20 + metadata.Length);
            uint dataOffset = Math.Max(4096u, (headerAndMeta + 15u) & ~15u);

            using (var outMs = new MemoryStream((int)dataOffset + 4 * 1024 * 1024))
            using (var bw = new BinaryWriter(outMs))
            {
                bw.Write(new byte[20]);
                bw.Write(metadata);
                while (outMs.Position < dataOffset) outMs.WriteByte(0);

                uint relOff = 0;
                for (int i = 0; i < objects.Count; i++)
                {
                    uint aligned = (relOff + 7u) & ~7u;
                    while (relOff < aligned) { outMs.WriteByte(0); relOff++; }
                    bw.Write(objects[i].Data);
                    relOff += (uint)objects[i].Data.Length;
                }

                uint totalSize = (uint)outMs.Length;
                outMs.Seek(0, SeekOrigin.Begin);
                WriteUInt32BE(bw, (uint)metadata.Length);
                WriteUInt32BE(bw, totalSize);
                WriteUInt32BE(bw, 17u);
                WriteUInt32BE(bw, dataOffset);
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((byte)0);

                return outMs.ToArray();
            }
        }

        private static byte[] WriteUnityFSBundle(string cabName, byte[] cabBytes)
        {
            uint totalPayload = (uint)cabBytes.Length;

            byte[] blocksInfo;
            using (var biMs = new MemoryStream())
            using (var bw = new BinaryWriter(biMs))
            {
                bw.Write(new byte[16]); // UncompressedDataHash
                WriteInt32BE(bw, 1);    // 1 block
                WriteUInt32BE(bw, totalPayload);
                WriteUInt32BE(bw, totalPayload);
                WriteUInt16BE(bw, 0x0000); // uncompressed block

                WriteInt32BE(bw, 1);    // 1 node: CAB-<hex>
                WriteInt64BE(bw, 0L);
                WriteInt64BE(bw, cabBytes.Length);
                WriteUInt32BE(bw, 4u);  // SerializedFile flag
                WriteNullTerminatedString(bw, cabName);

                blocksInfo = biMs.ToArray();
            }

            using (var ms = new MemoryStream(128 + blocksInfo.Length + cabBytes.Length))
            using (var bw = new BinaryWriter(ms))
            {
                WriteNullTerminatedString(bw, "UnityFS");
                WriteUInt32BE(bw, 6u);
                WriteNullTerminatedString(bw, "5.x.x");
                WriteNullTerminatedString(bw, "2018.4.7f1");

                long fileSizePos = ms.Position;
                WriteInt64BE(bw, 0L);
                WriteUInt32BE(bw, (uint)blocksInfo.Length);
                WriteUInt32BE(bw, (uint)blocksInfo.Length);
                WriteUInt32BE(bw, 0x40u); // BlocksAndDirectoryInfoCombined at start, uncompressed

                bw.Write(blocksInfo);
                bw.Write(cabBytes);

                long totalFileSize = ms.Length;
                ms.Seek(fileSizePos, SeekOrigin.Begin);
                WriteInt64BE(bw, totalFileSize);

                return ms.ToArray();
            }
        }

        private static RawSerializedFile ParseRawSerializedFile(string filePath)
        {
            byte[] buf = File.ReadAllBytes(filePath);
            var file = new RawSerializedFile { Buf = buf };

            using (var ms = new MemoryStream(buf))
            using (var br = new BinaryReader(ms))
            {
                ReadUInt32BE(br);
                ReadUInt32BE(br);
                uint fmt = ReadUInt32BE(br);
                uint dataOffset = ReadUInt32BE(br);
                byte endian = br.ReadByte();
                br.ReadBytes(3);
                if (fmt != 17 || endian != 0)
                    throw new NotSupportedException("Unsupported Unity serialized file format: " + fmt);

                file.UnityVersion = ReadNullTerminatedString(br);
                file.TargetPlatform = br.ReadInt32();
                bool enableTypeTree = br.ReadByte() != 0;
                if (enableTypeTree)
                    throw new NotSupportedException("Unexpected TypeTree in " + filePath);

                int typeCount = br.ReadInt32();
                for (int i = 0; i < typeCount; i++)
                {
                    int cid = br.ReadInt32();
                    byte stripped = br.ReadByte();
                    short sIdx = br.ReadInt16();
                    byte[] sid = null;
                    string sidHex = null;
                    if (cid == 114)
                    {
                        sid = br.ReadBytes(16);
                        sidHex = BytesToHex(sid);
                    }
                    byte[] oldHash = br.ReadBytes(16);
                    file.Types.Add(new RawTypeEntry
                    {
                        ClassID = cid,
                        IsStripped = stripped,
                        ScriptTypeIndex = sIdx,
                        ScriptID = sid,
                        OldTypeHash = oldHash,
                        ScriptIdHex = sidHex
                    });
                }

                int objCount = br.ReadInt32();
                for (int i = 0; i < objCount; i++)
                {
                    Align4Read(ms);
                    long pid = br.ReadInt64();
                    uint bStart = br.ReadUInt32();
                    uint bSize = br.ReadUInt32();
                    int tid = br.ReadInt32();
                    file.Objects[pid] = new RawObjectEntry
                    {
                        PathID = pid,
                        ByteStart = (long)dataOffset + bStart,
                        ByteSize = bSize,
                        TypeID = tid,
                        ClassID = file.Types[tid].ClassID
                    };
                }

                int scriptCount = br.ReadInt32();
                for (int i = 0; i < scriptCount; i++)
                {
                    int fIdx = br.ReadInt32();
                    Align4Read(ms);
                    long idInFile = br.ReadInt64();
                    file.ScriptTypes.Add(new RawScriptRef { FileIndex = fIdx, IdInFile = idInFile });
                }

                int extCount = br.ReadInt32();
                for (int i = 0; i < extCount; i++)
                {
                    ReadNullTerminatedString(br);
                    ms.Seek(20, SeekOrigin.Current);
                    file.Externals.Add(ReadNullTerminatedString(br));
                }
            }

            return file;
        }

        // ==================== Binary Helpers ====================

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

        private static ushort ReadUInt16BE(BinaryReader br)
        {
            byte[] b = br.ReadBytes(2);
            return (ushort)((b[0] << 8) | b[1]);
        }

        private static long ReadInt64BE(BinaryReader br)
        {
            byte[] b = br.ReadBytes(8);
            long v = 0;
            for (int i = 0; i < 8; i++) v = (v << 8) | b[i];
            return v;
        }

        private static void WriteUInt32BE(BinaryWriter bw, uint v)
        {
            bw.Write((byte)((v >> 24) & 0xFF));
            bw.Write((byte)((v >> 16) & 0xFF));
            bw.Write((byte)((v >> 8) & 0xFF));
            bw.Write((byte)(v & 0xFF));
        }

        private static void WriteInt32BE(BinaryWriter bw, int v)
        {
            WriteUInt32BE(bw, (uint)v);
        }

        private static void WriteUInt16BE(BinaryWriter bw, ushort v)
        {
            bw.Write((byte)((v >> 8) & 0xFF));
            bw.Write((byte)(v & 0xFF));
        }

        private static void WriteInt64BE(BinaryWriter bw, long v)
        {
            ulong u = (ulong)v;
            for (int i = 7; i >= 0; i--)
                bw.Write((byte)((u >> (i * 8)) & 0xFF));
        }

        private static void WriteInt32LE(byte[] buf, int off, int v)
        {
            buf[off] = (byte)(v & 0xFF);
            buf[off + 1] = (byte)((v >> 8) & 0xFF);
            buf[off + 2] = (byte)((v >> 16) & 0xFF);
            buf[off + 3] = (byte)((v >> 24) & 0xFF);
        }

        private static void WriteInt64LE(byte[] buf, int off, long v)
        {
            ulong u = (ulong)v;
            for (int i = 0; i < 8; i++)
                buf[off + i] = (byte)((u >> (i * 8)) & 0xFF);
        }

        private static void Align4Read(Stream s)
        {
            long r = s.Position & 3L;
            if (r != 0) s.Seek(4L - r, SeekOrigin.Current);
        }

        private static void Align4Write(Stream s)
        {
            long r = s.Position & 3L;
            if (r != 0)
            {
                for (long i = 0; i < 4L - r; i++) s.WriteByte(0);
            }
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

        private static void WriteNullTerminatedString(BinaryWriter bw, string s)
        {
            if (!string.IsNullOrEmpty(s))
                bw.Write(Encoding.UTF8.GetBytes(s));
            bw.Write((byte)0);
        }

        private static string ReadAlignedString(BinaryReader br)
        {
            int len = br.ReadInt32();
            if (len <= 0) return string.Empty;
            byte[] b = br.ReadBytes(len);
            Align4Read(br.BaseStream);
            return Encoding.UTF8.GetString(b);
        }

        private static void WriteAlignedString(BinaryWriter bw, string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                bw.Write(0);
                return;
            }
            byte[] b = Encoding.UTF8.GetBytes(s);
            bw.Write(b.Length);
            bw.Write(b);
            Align4Write(bw.BaseStream);
        }

        private static string BytesToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
