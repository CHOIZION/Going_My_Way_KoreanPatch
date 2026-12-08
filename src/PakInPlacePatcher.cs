using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;

public class PakInPlacePatcher {
    static string ReadFStr(BinaryReader br) {
        int len = br.ReadInt32();
        if (len == 0) return "";
        byte[] b = br.ReadBytes(len);
        return Encoding.UTF8.GetString(b, 0, len > 0 && b[len - 1] == 0 ? len - 1 : len);
    }

    static string ReadV12FileName(BinaryReader br) {
        int len = br.ReadInt32();
        byte[] b = br.ReadBytes(len);
        return Encoding.UTF8.GetString(b, 0, len);
    }

    static ulong Fnv64Utf16Lower(string s, ulong seed) {
        ulong offset = 0xcbf29ce484222325UL;
        ulong prime = 0x00000100000001b3UL;
        ulong h = offset + seed;
        byte[] b = Encoding.Unicode.GetBytes(s.ToLowerInvariant());
        for (int i = 0; i < b.Length; i++) {
            h ^= b[i];
            h *= prime;
        }
        return h;
    }

    static int ReplaceDirIndexEntry(byte[] buf, int startPos, string targetDir, string targetFile, int oldEo, int newEo) {
        int replaced = 0;
        using (var ms = new MemoryStream(buf))
        using (var br = new BinaryReader(ms)) {
            ms.Position = startPos;
            int dirCnt = br.ReadInt32();
            for (int d = 0; d < dirCnt; d++) {
                string dn = ReadFStr(br);
                int fc = br.ReadInt32();
                for (int f = 0; f < fc; f++) {
                    string fn = ReadV12FileName(br);
                    long eoPos = ms.Position;
                    int eo = br.ReadInt32();
                    if (dn.Equals(targetDir, StringComparison.OrdinalIgnoreCase) &&
                        fn.Equals(targetFile, StringComparison.OrdinalIgnoreCase) &&
                        eo == oldEo) {
                        byte[] newBytes = BitConverter.GetBytes(newEo);
                        Array.Copy(newBytes, 0, buf, eoPos, 4);
                        replaced++;
                    }
                }
            }
        }
        return replaced;
    }

    /// <summary>
    /// Replaces a single file inside an unencrypted UE 5.7 Pak v12 archive in-place
    /// without touching any other compressed payloads.
    /// </summary>
    public static void PatchSingleFile(string origPakPath, string newFilePath, string outPakPath, string pakRelPath = "Train/Content/Localization/Game/ko-KR/Game.locres") {
        byte[] newData = File.ReadAllBytes(newFilePath);
        string normPath = pakRelPath.Replace('\\', '/').TrimStart('/');
        int lastSlash = normPath.LastIndexOf('/');
        string targetDir = normPath.Substring(0, lastSlash + 1);
        string targetFile = normPath.Substring(lastSlash + 1);

        using (var sha = SHA1.Create())
        using (var fs = File.OpenRead(origPakPath))
        using (var br = new BinaryReader(fs)) {
            long fileLen = fs.Length;
            fs.Position = fileLen - 221;
            byte[] footerOrig = br.ReadBytes(221);
            uint magic = BitConverter.ToUInt32(footerOrig, 17);
            int ver = BitConverter.ToInt32(footerOrig, 21);
            long origIdxOff = BitConverter.ToInt64(footerOrig, 25);
            long origIdxSize = BitConverter.ToInt64(footerOrig, 33);
            if (magic != 0x5A6F12E1U || ver != 12) {
                throw new Exception(string.Format("Unsupported pak header: Magic=0x{0:X8}, Version={1} (expected UE 5.7 Pak v12)", magic, ver));
            }

            // Read Primary Index fields
            fs.Position = origIdxOff;
            int mpLen = br.ReadInt32();
            byte[] mpBytes = br.ReadBytes(mpLen);
            int numEntries = br.ReadInt32();
            ulong pathHashSeed = br.ReadUInt64();
            int hasPH = br.ReadInt32();
            long origPhOff = br.ReadInt64();
            long origPhSize = br.ReadInt64();
            byte[] origPhHash = br.ReadBytes(20);
            int hasFD = br.ReadInt32();
            long origFdOff = br.ReadInt64();
            long origFdSize = br.ReadInt64();
            byte[] origFdHash = br.ReadBytes(20);
            int origEncSize = br.ReadInt32();
            byte[] origEncBytes = br.ReadBytes(origEncSize);
            int numUnencoded = br.ReadInt32();
            if (numUnencoded != 0) throw new Exception("Expected 0 unencoded entries in primary index.");

            // Read PathHashIndex and FullDirectoryIndex
            fs.Position = origPhOff;
            byte[] phBytes = br.ReadBytes((int)origPhSize);
            fs.Position = origFdOff;
            byte[] fdBytes = br.ReadBytes((int)origFdSize);

            // Dynamically locate target entry via FNV64(normPath, pathHashSeed)
            ulong targetHash = Fnv64Utf16Lower(normPath, pathHashSeed);
            int oldEo = -1;
            int phMapPos = -1;
            int mapCnt = BitConverter.ToInt32(phBytes, 0);
            for (int i = 0; i < mapCnt; i++) {
                int pos = 4 + i * 12;
                ulong h = BitConverter.ToUInt64(phBytes, pos);
                if (h == targetHash) {
                    oldEo = BitConverter.ToInt32(phBytes, pos + 8);
                    phMapPos = pos + 8;
                    break;
                }
            }
            if (oldEo < 0) {
                throw new Exception("Target path not found in PathHashIndex: " + normPath);
            }

            long newEntryOffset = origIdxOff;
            if (newEntryOffset > uint.MaxValue) throw new Exception("New entry offset exceeds 32-bit range.");

            // Append a new 12-byte uncompressed EncodedEntry at the end of EncodedEntries
            int newEo = origEncSize;
            byte[] newEncBytes = new byte[origEncSize + 12];
            Array.Copy(origEncBytes, 0, newEncBytes, 0, origEncSize);
            Array.Copy(BitConverter.GetBytes(0xE0000000U), 0, newEncBytes, newEo, 4);
            Array.Copy(BitConverter.GetBytes((uint)newEntryOffset), 0, newEncBytes, newEo + 4, 4);
            Array.Copy(BitConverter.GetBytes((uint)newData.Length), 0, newEncBytes, newEo + 8, 4);

            // 1. Update PathHashMap pointer
            Array.Copy(BitConverter.GetBytes(newEo), 0, phBytes, phMapPos, 4);

            // 2. Update PrunedDirectoryIndex pointer inside PathHashIndex
            int prunedReplaced = ReplaceDirIndexEntry(phBytes, 4 + mapCnt * 12, targetDir, targetFile, oldEo, newEo);
            if (prunedReplaced != 1) throw new Exception("PrunedDirectoryIndex replace count=" + prunedReplaced);

            // 3. Update FullDirectoryIndex pointer
            int fullReplaced = ReplaceDirIndexEntry(fdBytes, 0, targetDir, targetFile, oldEo, newEo);
            if (fullReplaced != 1) throw new Exception("FullDirectoryIndex replace count=" + fullReplaced);

            byte[] newPhHash = sha.ComputeHash(phBytes);
            byte[] newFdHash = sha.ComputeHash(fdBytes);
            byte[] newDataHash = sha.ComputeHash(newData);

            long newPrimaryIdxOff = newEntryOffset + 53 + newData.Length;
            long newPrimaryIdxSize = origIdxSize + 12;
            long newPhOff = newPrimaryIdxOff + newPrimaryIdxSize;
            long newFdOff = newPhOff + phBytes.Length;

            byte[] newPrimaryIdxBytes;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(mpLen);
                bw.Write(mpBytes);
                bw.Write(numEntries);
                bw.Write(pathHashSeed);
                bw.Write(hasPH);
                bw.Write(newPhOff);
                bw.Write((long)phBytes.Length);
                bw.Write(newPhHash);
                bw.Write(hasFD);
                bw.Write(newFdOff);
                bw.Write((long)fdBytes.Length);
                bw.Write(newFdHash);
                bw.Write(newEncBytes.Length);
                bw.Write(newEncBytes);
                bw.Write(0);
                newPrimaryIdxBytes = ms.ToArray();
            }
            byte[] newPrimaryIdxHash = sha.ComputeHash(newPrimaryIdxBytes);

            byte[] newFooter = (byte[])footerOrig.Clone();
            Array.Copy(BitConverter.GetBytes(newPrimaryIdxOff), 0, newFooter, 25, 8);
            Array.Copy(BitConverter.GetBytes(newPrimaryIdxSize), 0, newFooter, 33, 8);
            Array.Copy(newPrimaryIdxHash, 0, newFooter, 41, 20);

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPakPath)));
            using (var outFs = File.Create(outPakPath)) {
                fs.Position = 0;
                byte[] copyBuf = new byte[1024 * 1024 * 4];
                long remaining = origIdxOff;
                while (remaining > 0) {
                    int toRead = (int)Math.Min(copyBuf.Length, remaining);
                    int r = fs.Read(copyBuf, 0, toRead);
                    if (r <= 0) throw new Exception("Unexpected EOF while copying pak payload.");
                    outFs.Write(copyBuf, 0, r);
                    remaining -= r;
                }

                using (var bw = new BinaryWriter(outFs, Encoding.UTF8, true)) {
                    // 53-byte uncompressed Entry Header + new payload
                    bw.Write((long)0);
                    bw.Write((long)newData.Length);
                    bw.Write((long)newData.Length);
                    bw.Write((int)0);
                    bw.Write(newDataHash);
                    bw.Write((byte)0);
                    bw.Write((int)0);
                    bw.Write(newData);

                    // Updated PrimaryIndex, PathHashIndex, FullDirectoryIndex, Footer
                    bw.Write(newPrimaryIdxBytes);
                    bw.Write(phBytes);
                    bw.Write(fdBytes);
                    bw.Write(newFooter);
                }
            }
            Console.WriteLine(string.Format("Patched '{0}' inside pak: {1} -> {2} bytes (oldEo={3}, newEo={4})",
                normPath, fileLen, new FileInfo(outPakPath).Length, oldEo, newEo));
        }
    }
}
