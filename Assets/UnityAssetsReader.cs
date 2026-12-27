using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MaiMaiUIThemeSwitcher.Assets
{
    public sealed class TextureRecord
    {
        public long PathID;
        public string Name;
        public int Width;
        public int Height;
        public int TextureFormat;
        public int MipCount;
        public int FilterMode;
        public int Aniso;
        public float MipBias;
        public int WrapU;
        public int WrapV;
        public int ColorSpace; // 0 = Gamma, 1 = Linear

        // Raw data location: either inline in resources.assets or streamed in resources.assets.resS
        public bool IsStreamed;
        public long DataOffset;
        public int DataSize;

        // Cached 64-bit FNV-1a fingerprint computed lazily when comparing against base game
        public ulong ContentHash;
        public bool HasContentHash;
    }

    public sealed class SpriteRecord
    {
        public long PathID;
        public string Name;
        public float RectX, RectY, RectW, RectH;
        public float OffsetX, OffsetY;
        public float BorderX, BorderY, BorderZ, BorderW;
        public float PixelsToUnits;
        public float PivotX, PivotY;
        public uint Extrude;
        public long TexturePathID;
    }

    public sealed class ResourceIndex
    {
        public string FolderPath;
        public string ResourcesAssetsPath;
        public string ResourcesResSPath;

        // PathID -> record
        public Dictionary<long, TextureRecord> TexturesById = new Dictionary<long, TextureRecord>();
        public Dictionary<long, SpriteRecord> SpritesById = new Dictionary<long, SpriteRecord>();

        // ResourceManager path (lowercase, e.g. "common/sprites/button/ui_cmn_btn_yes") -> records
        public Dictionary<string, TextureRecord> TexturesByPath = new Dictionary<string, TextureRecord>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<SpriteRecord>> SpritesByPath = new Dictionary<string, List<SpriteRecord>>(StringComparer.OrdinalIgnoreCase);

        // Reverse map: PathID -> ResourceManager path (lowercase)
        public Dictionary<long, string> SpriteIdToPath = new Dictionary<long, string>();
        public Dictionary<long, string> TextureIdToPath = new Dictionary<long, string>();

        // Name-based index (case-insensitive) for fast Prefab hierarchy matching
        public Dictionary<string, List<SpritePathEntry>> SpritesByName = new Dictionary<string, List<SpritePathEntry>>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<TexturePathEntry>> TexturesByName = new Dictionary<string, List<TexturePathEntry>>(StringComparer.OrdinalIgnoreCase);

        public byte[] ReadRawTextureBytes(TextureRecord tex)
        {
            if (tex == null || tex.DataSize <= 0)
                return null;

            string file = tex.IsStreamed ? ResourcesResSPath : ResourcesAssetsPath;
            if (!File.Exists(file))
                return null;

            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (tex.DataOffset < 0 || tex.DataOffset + tex.DataSize > fs.Length)
                    return null;

                fs.Seek(tex.DataOffset, SeekOrigin.Begin);
                byte[] data = new byte[tex.DataSize];
                int readTotal = 0;
                while (readTotal < tex.DataSize)
                {
                    int n = fs.Read(data, readTotal, tex.DataSize - readTotal);
                    if (n <= 0) break;
                    readTotal += n;
                }
                return readTotal == tex.DataSize ? data : null;
            }
        }

        public ulong ComputeTextureHash(TextureRecord tex, FileStream openResStream = null, FileStream openResSStream = null)
        {
            if (tex == null) return 0;
            if (tex.HasContentHash) return tex.ContentHash;

            const ulong fnvOffset = 14695981039346656037UL;
            const ulong fnvPrime = 1099511628211UL;
            ulong hash = fnvOffset;

            hash = HashInt(hash, tex.Width, fnvPrime);
            hash = HashInt(hash, tex.Height, fnvPrime);
            hash = HashInt(hash, tex.TextureFormat, fnvPrime);
            hash = HashInt(hash, tex.DataSize, fnvPrime);

            if (tex.DataSize > 0)
            {
                FileStream fs = tex.IsStreamed ? openResSStream : openResStream;
                bool disposeAfter = false;
                if (fs == null)
                {
                    string file = tex.IsStreamed ? ResourcesResSPath : ResourcesAssetsPath;
                    if (!File.Exists(file))
                        return hash;
                    fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    disposeAfter = true;
                }

                try
                {
                    if (tex.DataOffset >= 0 && tex.DataOffset + tex.DataSize <= fs.Length)
                    {
                        fs.Seek(tex.DataOffset, SeekOrigin.Begin);
                        byte[] buf = new byte[Math.Min(tex.DataSize, 65536)];
                        int remaining = tex.DataSize;
                        while (remaining > 0)
                        {
                            int toRead = Math.Min(remaining, buf.Length);
                            int n = fs.Read(buf, 0, toRead);
                            if (n <= 0) break;
                            for (int i = 0; i < n; i++)
                            {
                                hash ^= buf[i];
                                hash *= fnvPrime;
                            }
                            remaining -= n;
                        }
                    }
                }
                finally
                {
                    if (disposeAfter) fs.Dispose();
                }
            }

            tex.ContentHash = hash;
            tex.HasContentHash = true;
            return hash;
        }

        private static ulong HashInt(ulong hash, int val, ulong prime)
        {
            hash ^= (byte)(val & 0xFF); hash *= prime;
            hash ^= (byte)((val >> 8) & 0xFF); hash *= prime;
            hash ^= (byte)((val >> 16) & 0xFF); hash *= prime;
            hash ^= (byte)((val >> 24) & 0xFF); hash *= prime;
            return hash;
        }
    }

    public sealed class SpritePathEntry
    {
        public string ResourcePath;
        public SpriteRecord Sprite;
        public TextureRecord Texture;
    }

    public sealed class TexturePathEntry
    {
        public string ResourcePath;
        public TextureRecord Texture;
    }

    /// <summary>
    /// Zero-dependency Unity 2018.4.7f1 (SerializedFile format 17) reader for
    /// globalgamemanagers (ResourceManager), resources.assets (Texture2D & Sprite),
    /// and streaming metadata into resources.assets.resS.
    /// </summary>
    public static class UnityAssetsReader
    {
        private const int ClassIdTexture2D = 28;
        private const int ClassIdResourceManager = 147;
        private const int ClassIdSprite = 213;

        private struct ObjectEntry
        {
            public long PathID;
            public long ByteStart;
            public uint ByteSize;
            public int ClassID;
        }

        private sealed class SerializedFileMeta
        {
            public string UnityVersion;
            public uint FormatVersion;
            public Dictionary<long, ObjectEntry> Objects = new Dictionary<long, ObjectEntry>();
            public List<string> Externals = new List<string>();
        }

        public static ResourceIndex LoadIndex(string folderPath)
        {
            string ggmPath = Path.Combine(folderPath, "globalgamemanagers");
            string resPath = Path.Combine(folderPath, "resources.assets");
            string resSPath = Path.Combine(folderPath, "resources.assets.resS");

            if (!File.Exists(ggmPath))
                throw new FileNotFoundException("Missing globalgamemanagers in theme folder", ggmPath);
            if (!File.Exists(resPath))
                throw new FileNotFoundException("Missing resources.assets in theme folder", resPath);

            var index = new ResourceIndex
            {
                FolderPath = folderPath,
                ResourcesAssetsPath = resPath,
                ResourcesResSPath = resSPath
            };

            // 1. Parse resources.assets metadata and extract all Texture2D & Sprite records
            using (var resFs = new FileStream(resPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var resBr = new BinaryReader(resFs, Encoding.UTF8, true))
            {
                var resMeta = ParseSerializedHeader(resBr);
                foreach (var kv in resMeta.Objects)
                {
                    var obj = kv.Value;
                    if (obj.ClassID == ClassIdTexture2D)
                    {
                        var tex = ParseTexture2D(resBr, obj);
                        if (tex != null)
                            index.TexturesById[tex.PathID] = tex;
                    }
                    else if (obj.ClassID == ClassIdSprite)
                    {
                        var sp = ParseSprite2018(resBr, obj);
                        if (sp != null)
                            index.SpritesById[sp.PathID] = sp;
                    }
                }
            }

            // 2. Parse globalgamemanagers -> ResourceManager (ClassID 147)
            using (var ggmFs = new FileStream(ggmPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var ggmBr = new BinaryReader(ggmFs, Encoding.UTF8, true))
            {
                var ggmMeta = ParseSerializedHeader(ggmBr);
                int resourcesFileId = -1;
                for (int i = 0; i < ggmMeta.Externals.Count; i++)
                {
                    if (string.Equals(ggmMeta.Externals[i], "resources.assets", StringComparison.OrdinalIgnoreCase))
                    {
                        resourcesFileId = i + 1;
                        break;
                    }
                }

                ObjectEntry rmObj = default(ObjectEntry);
                bool foundRm = false;
                foreach (var kv in ggmMeta.Objects)
                {
                    if (kv.Value.ClassID == ClassIdResourceManager)
                    {
                        rmObj = kv.Value;
                        foundRm = true;
                        break;
                    }
                }

                if (foundRm && resourcesFileId > 0)
                {
                    ggmFs.Seek(rmObj.ByteStart, SeekOrigin.Begin);
                    int count = ggmBr.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        string resKey = ReadAlignedString(ggmBr);
                        int fileId = ggmBr.ReadInt32();
                        long pathId = ggmBr.ReadInt64();

                        if (fileId != resourcesFileId || string.IsNullOrEmpty(resKey))
                            continue;

                        string normKey = resKey.Replace('\\', '/').ToLowerInvariant();

                        TextureRecord texRec;
                        if (index.TexturesById.TryGetValue(pathId, out texRec))
                        {
                            index.TexturesByPath[normKey] = texRec;
                            if (!index.TextureIdToPath.ContainsKey(pathId))
                                index.TextureIdToPath[pathId] = normKey;

                            if (!string.IsNullOrEmpty(texRec.Name))
                            {
                                List<TexturePathEntry> tList;
                                if (!index.TexturesByName.TryGetValue(texRec.Name, out tList))
                                {
                                    tList = new List<TexturePathEntry>();
                                    index.TexturesByName[texRec.Name] = tList;
                                }
                                tList.Add(new TexturePathEntry { ResourcePath = normKey, Texture = texRec });
                            }
                            continue;
                        }

                        SpriteRecord spRec;
                        if (index.SpritesById.TryGetValue(pathId, out spRec))
                        {
                            List<SpriteRecord> list;
                            if (!index.SpritesByPath.TryGetValue(normKey, out list))
                            {
                                list = new List<SpriteRecord>();
                                index.SpritesByPath[normKey] = list;
                            }
                            list.Add(spRec);

                            if (!index.SpriteIdToPath.ContainsKey(pathId))
                                index.SpriteIdToPath[pathId] = normKey;

                            if (!string.IsNullOrEmpty(spRec.Name))
                            {
                                TextureRecord backingTex;
                                index.TexturesById.TryGetValue(spRec.TexturePathID, out backingTex);
                                List<SpritePathEntry> sList;
                                if (!index.SpritesByName.TryGetValue(spRec.Name, out sList))
                                {
                                    sList = new List<SpritePathEntry>();
                                    index.SpritesByName[spRec.Name] = sList;
                                }
                                sList.Add(new SpritePathEntry
                                {
                                    ResourcePath = normKey,
                                    Sprite = spRec,
                                    Texture = backingTex
                                });
                            }
                        }
                    }
                }
            }

            return index;
        }

        private static SerializedFileMeta ParseSerializedHeader(BinaryReader br)
        {
            var meta = new SerializedFileMeta();
            var s = br.BaseStream;
            s.Seek(0, SeekOrigin.Begin);

            /* uint metadataSize = */ ReadUInt32BE(br);
            /* uint fileSize = */ ReadUInt32BE(br);
            meta.FormatVersion = ReadUInt32BE(br);
            uint dataOffset = ReadUInt32BE(br);
            byte endianness = br.ReadByte();
            br.ReadBytes(3); // reserved

            if (meta.FormatVersion != 17 || endianness != 0)
                throw new NotSupportedException(string.Format("Unsupported Unity SerializedFile format={0}, endian={1} (expected Unity 2018.4 format 17 LE)", meta.FormatVersion, endianness));

            meta.UnityVersion = ReadNullTerminatedString(br);
            /* int targetPlatform = */ br.ReadInt32();
            bool enableTypeTree = br.ReadByte() != 0;
            if (enableTypeTree)
                throw new NotSupportedException("TypeTree-enabled serialized files are not expected for Sinmai resources.assets");

            int typeCount = br.ReadInt32();
            int[] typeClassIds = new int[typeCount];
            for (int i = 0; i < typeCount; i++)
            {
                int classId = br.ReadInt32();
                /* byte isStripped = */ br.ReadByte();
                /* short scriptTypeIndex = */ br.ReadInt16();
                if (classId == 114)
                    s.Seek(16, SeekOrigin.Current); // scriptID hash
                s.Seek(16, SeekOrigin.Current); // oldTypeHash
                typeClassIds[i] = classId;
            }

            int objectCount = br.ReadInt32();
            for (int i = 0; i < objectCount; i++)
            {
                Align4(s);
                long pathId = br.ReadInt64();
                uint byteStart = br.ReadUInt32();
                uint byteSize = br.ReadUInt32();
                int typeId = br.ReadInt32();
                int classId = (typeId >= 0 && typeId < typeClassIds.Length) ? typeClassIds[typeId] : -1;
                meta.Objects[pathId] = new ObjectEntry
                {
                    PathID = pathId,
                    ByteStart = (long)dataOffset + byteStart,
                    ByteSize = byteSize,
                    ClassID = classId
                };
            }

            int scriptCount = br.ReadInt32();
            for (int i = 0; i < scriptCount; i++)
            {
                br.ReadInt32();
                Align4(s);
                br.ReadInt64();
            }

            int externalCount = br.ReadInt32();
            for (int i = 0; i < externalCount; i++)
            {
                ReadNullTerminatedString(br); // tempEmpty
                s.Seek(20, SeekOrigin.Current); // guid (16) + type (4)
                string extPath = ReadNullTerminatedString(br);
                meta.Externals.Add(extPath);
            }

            return meta;
        }

        private static TextureRecord ParseTexture2D(BinaryReader br, ObjectEntry obj)
        {
            var s = br.BaseStream;
            s.Seek(obj.ByteStart, SeekOrigin.Begin);

            string name = ReadAlignedString(br);
            /* int forcedFallbackFormat = */ br.ReadInt32();
            /* byte downscaleFallback = */ br.ReadByte();
            Align4(s);

            int width = br.ReadInt32();
            int height = br.ReadInt32();
            /* int completeImageSize = */ br.ReadInt32();
            int textureFormat = br.ReadInt32();
            int mipCount = br.ReadInt32();
            /* byte isReadable = */ br.ReadByte();
            /* byte streamingMipmaps = */ br.ReadByte();
            Align4(s);
            /* int streamingMipmapsPriority = */ br.ReadInt32();
            /* int imageCount = */ br.ReadInt32();
            /* int textureDimension = */ br.ReadInt32();

            // GLTextureSettings
            int filterMode = br.ReadInt32();
            int aniso = br.ReadInt32();
            float mipBias = br.ReadSingle();
            int wrapU = br.ReadInt32();
            int wrapV = br.ReadInt32();
            /* int wrapW = */ br.ReadInt32();

            /* int lightmapFormat = */ br.ReadInt32();
            int colorSpace = br.ReadInt32();
            int imageDataSize = br.ReadInt32();

            bool isStreamed = false;
            long dataOffset = 0;
            int dataSize = imageDataSize;

            if (imageDataSize > 0)
            {
                dataOffset = s.Position;
                isStreamed = false;
            }
            else
            {
                // StreamingInfo: uint offset, uint size, string path
                uint streamOff = br.ReadUInt32();
                uint streamSize = br.ReadUInt32();
                string streamPath = ReadAlignedString(br);
                if (streamSize > 0 && !string.IsNullOrEmpty(streamPath))
                {
                    isStreamed = true;
                    dataOffset = streamOff;
                    dataSize = (int)streamSize;
                }
            }

            return new TextureRecord
            {
                PathID = obj.PathID,
                Name = name,
                Width = width,
                Height = height,
                TextureFormat = textureFormat,
                MipCount = mipCount,
                FilterMode = filterMode,
                Aniso = aniso,
                MipBias = mipBias,
                WrapU = wrapU,
                WrapV = wrapV,
                ColorSpace = colorSpace,
                IsStreamed = isStreamed,
                DataOffset = dataOffset,
                DataSize = dataSize
            };
        }

        private static SpriteRecord ParseSprite2018(BinaryReader br, ObjectEntry obj)
        {
            var s = br.BaseStream;
            s.Seek(obj.ByteStart, SeekOrigin.Begin);

            string name = ReadAlignedString(br);
            float rx = br.ReadSingle();
            float ry = br.ReadSingle();
            float rw = br.ReadSingle();
            float rh = br.ReadSingle();

            float ox = br.ReadSingle();
            float oy = br.ReadSingle();

            float bx = br.ReadSingle();
            float by = br.ReadSingle();
            float bz = br.ReadSingle();
            float bw = br.ReadSingle();

            float ppu = br.ReadSingle();
            float px = br.ReadSingle();
            float py = br.ReadSingle();

            uint extrude = br.ReadUInt32();
            /* byte isPolygon = */ br.ReadByte();
            Align4(s);

            // m_RenderDataKey: GUID (16) + Int64 (8) = 24 bytes
            s.Seek(24, SeekOrigin.Current);

            // m_AtlasTags: vector<string>
            int atlasTagCount = br.ReadInt32();
            if (atlasTagCount < 0 || atlasTagCount > 256)
                return null;
            for (int i = 0; i < atlasTagCount; i++)
                ReadAlignedString(br);

            // m_SpriteAtlas PPtr (fileID + pathID)
            br.ReadInt32();
            br.ReadInt64();

            // m_RD.texture PPtr (fileID + pathID)
            int texFileId = br.ReadInt32();
            long texPathId = br.ReadInt64();

            if (texFileId != 0 || texPathId == 0)
                return null;

            return new SpriteRecord
            {
                PathID = obj.PathID,
                Name = name,
                RectX = rx,
                RectY = ry,
                RectW = rw,
                RectH = rh,
                OffsetX = ox,
                OffsetY = oy,
                BorderX = bx,
                BorderY = by,
                BorderZ = bz,
                BorderW = bw,
                PixelsToUnits = ppu,
                PivotX = px,
                PivotY = py,
                Extrude = extrude,
                TexturePathID = texPathId
            };
        }

        private static uint ReadUInt32BE(BinaryReader br)
        {
            byte[] b = br.ReadBytes(4);
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        private static void Align4(Stream s)
        {
            long rem = s.Position & 3L;
            if (rem != 0)
                s.Seek(4L - rem, SeekOrigin.Current);
        }

        private static string ReadNullTerminatedString(BinaryReader br)
        {
            var bytes = new List<byte>(32);
            while (true)
            {
                int b = br.BaseStream.ReadByte();
                if (b <= 0) break;
                bytes.Add((byte)b);
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        private static string ReadAlignedString(BinaryReader br)
        {
            int len = br.ReadInt32();
            if (len <= 0)
                return string.Empty;
            if (len > 100000)
                throw new InvalidDataException("Invalid aligned string length: " + len);

            byte[] bytes = br.ReadBytes(len);
            Align4(br.BaseStream);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
