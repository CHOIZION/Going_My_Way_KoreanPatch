using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

public class PakInspector {
    static string ReadFString(BinaryReader br) {
        int len = br.ReadInt32();
        if (len == 0) return "";
        if (len > 0) {
            byte[] b = br.ReadBytes(len);
            return Encoding.UTF8.GetString(b, 0, len - 1);
        } else {
            int ulen = -len;
            byte[] b = br.ReadBytes(ulen * 2);
            return Encoding.Unicode.GetString(b, 0, (ulen - 1) * 2);
        }
    }

    public static void InspectAndExtract(string pakPath, string outDir) {
        using (var fs = File.OpenRead(pakPath))
        using (var br = new BinaryReader(fs)) {
            long len = fs.Length;
            fs.Position = len - 221;
            byte[] guid = br.ReadBytes(16);
            byte encIdx = br.ReadByte();
            uint magic = br.ReadUInt32();
            int version = br.ReadInt32();
            long idxOffset = br.ReadInt64();
            long idxSize = br.ReadInt64();
            byte[] idxHash = br.ReadBytes(20);
            Console.WriteLine(string.Format("Magic=0x{0:X8} Ver={1} IdxOff={2} IdxSize={3} EncIdx={4}", magic, version, idxOffset, idxSize, encIdx));

            fs.Position = idxOffset;
            string mountPoint = ReadFString(br);
            int numEntries = br.ReadInt32();
            ulong pathHashSeed = br.ReadUInt64();
            Console.WriteLine(string.Format("MountPoint='{0}' NumEntries={1}", mountPoint, numEntries));

            int hasPathHashIdx = br.ReadInt32();
            long pathHashIdxOffset = 0, pathHashIdxSize = 0;
            if (hasPathHashIdx != 0) {
                pathHashIdxOffset = br.ReadInt64();
                pathHashIdxSize = br.ReadInt64();
                br.ReadBytes(20);
            }
            int hasFullDirIdx = br.ReadInt32();
            long fullDirIdxOffset = 0, fullDirIdxSize = 0;
            if (hasFullDirIdx != 0) {
                fullDirIdxOffset = br.ReadInt64();
                fullDirIdxSize = br.ReadInt64();
                br.ReadBytes(20);
            }

            int encodedEntriesSize = br.ReadInt32();
            byte[] encodedEntries = br.ReadBytes(encodedEntriesSize);
            int numUnencoded = br.ReadInt32();
            Console.WriteLine(string.Format("FullDirIdxOff={0} FullDirIdxSize={1} EncodedSize={2} Unencoded={3}", fullDirIdxOffset, fullDirIdxSize, encodedEntriesSize, numUnencoded));

            fs.Position = fullDirIdxOffset;
            int numDirs = br.ReadInt32();
            Directory.CreateDirectory(outDir);
            for (int d = 0; d < numDirs; d++) {
                string dirName = ReadFString(br);
                int numFiles = br.ReadInt32();
                for (int f = 0; f < numFiles; f++) {
                    string fileName = ReadFString(br);
                    int entryOffset = br.ReadInt32();
                    string fullRel = dirName + fileName;
                    if (fullRel.IndexOf("Localization/Game", StringComparison.OrdinalIgnoreCase) >= 0) {
                        using (var ms = new MemoryStream(encodedEntries))
                        using (var ebr = new BinaryReader(ms)) {
                            ms.Position = entryOffset;
                            uint flags = ebr.ReadUInt32();
                            uint compBlockCount = (flags >> 6) & 0xFFFF;
                            uint compMethod = (flags >> 23) & 0x3F;
                            bool isEncrypted = ((flags >> 22) & 1) != 0;
                            bool isOffset32 = ((flags >> 31) & 1) != 0;
                            bool isUncompSize32 = ((flags >> 30) & 1) != 0;
                            bool isSize32 = ((flags >> 29) & 1) != 0;
                            uint compBlockSize = (flags & 0x3F) << 11;

                            long offset = isOffset32 ? (long)ebr.ReadUInt32() : ebr.ReadInt64();
                            long uncompSize = isUncompSize32 ? (long)ebr.ReadUInt32() : ebr.ReadInt64();
                            long compSize = (compMethod != 0) ? (isSize32 ? (long)ebr.ReadUInt32() : ebr.ReadInt64()) : uncompSize;

                            Console.WriteLine(string.Format("FOUND: {0} | off={1} uncomp={2} comp={3} method={4} enc={5} blocks={6}",
                                fullRel, offset, uncompSize, compSize, compMethod, isEncrypted, compBlockCount));

                            if (compMethod == 0 && !isEncrypted) {
                                // Entry header in Pak v11/12: 8(offset=0) + 8(size) + 8(uncompSize) + 4(compMethod) + 20(sha1) + 1(flags) + 4(compBlockSize) = 53 bytes
                                long dataStart = offset + 53;
                                long savedPos = fs.Position;
                                fs.Position = dataStart;
                                byte[] data = br.ReadBytes((int)uncompSize);
                                fs.Position = savedPos;
                                string outPath = Path.Combine(outDir, fullRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                                File.WriteAllBytes(outPath, data);
                            }
                        }
                    }
                }
            }
        }
    }
}
