using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;

public class PakV12Builder {
    static void WriteFStringNullTerm(BinaryWriter bw, string s) {
        byte[] b = Encoding.UTF8.GetBytes(s);
        bw.Write(b.Length + 1);
        bw.Write(b);
        bw.Write((byte)0);
    }

    static void WriteV12FileNameNoNull(BinaryWriter bw, string s) {
        byte[] b = Encoding.UTF8.GetBytes(s);
        bw.Write(b.Length);
        bw.Write(b);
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

    static byte[] BuildDirectoryIndexV12(string[] parentDirs, string leafDir, string fileName, int encodedEntryOffset) {
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms)) {
            bw.Write(parentDirs.Length + 1);
            // Leaf directory with file
            WriteFStringNullTerm(bw, leafDir);
            bw.Write(1); // 1 file
            WriteV12FileNameNoNull(bw, fileName);
            bw.Write(encodedEntryOffset);
            // Empty parent directories (exact UE 5.7 order)
            foreach (var pd in parentDirs) {
                WriteFStringNullTerm(bw, pd);
                bw.Write(0);
            }
            return ms.ToArray();
        }
    }

    public static void BuildSingleFilePakV12(string srcFilePath, string pakRelPath, string outPakPath) {
        byte[] data = File.ReadAllBytes(srcFilePath);
        string normPath = pakRelPath.Replace('\\', '/').TrimStart('/');
        int lastSlash = normPath.LastIndexOf('/');
        string leafDir = normPath.Substring(0, lastSlash + 1);
        string fileName = normPath.Substring(lastSlash + 1);

        // Build all parent directories: "/", "Train/", "Train/Content/", ...
        var parts = leafDir.TrimEnd('/').Split('/');
        string[] parentDirs = new string[parts.Length];
        parentDirs[0] = "/";
        string acc = "";
        for (int i = 0; i < parts.Length - 1; i++) {
            acc += parts[i] + "/";
            parentDirs[i + 1] = acc;
        }

        ulong pathHashSeed = 0xFCE96F97UL;

        using (var sha = SHA1.Create()) {
            byte[] dataHash = sha.ComputeHash(data);

            // Build DirectoryIndex (used for BOTH PrunedDirectoryIndex and FullDirectoryIndex)
            byte[] dirIndexBytes = BuildDirectoryIndexV12(parentDirs, leafDir, fileName, 0);

            // Build PathHashIndex = TMap<uint64, int32> + PrunedDirectoryIndex
            byte[] pathHashIndexBytes;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(1); // 1 entry in PathHashMap
                bw.Write(Fnv64Utf16Lower(normPath, pathHashSeed));
                bw.Write(0); // EncodedEntryOffset = 0
                bw.Write(dirIndexBytes); // Populated PrunedDirectoryIndex!
                pathHashIndexBytes = ms.ToArray();
            }
            byte[] pathHashIndexHash = sha.ComputeHash(pathHashIndexBytes);

            // FullDirectoryIndex
            byte[] fullDirIndexBytes = dirIndexBytes;
            byte[] fullDirIndexHash = sha.ComputeHash(fullDirIndexBytes);

            // Encoded entry (12 bytes): Flags=0xE0000000, Offset=0 (uint32), UncompSize (uint32)
            byte[] encodedEntries;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(0xE0000000U);
                bw.Write((uint)0);
                bw.Write((uint)data.Length);
                encodedEntries = ms.ToArray();
            }

            // Entry header (53 bytes) + payload starts at offset 0
            long entryHeaderSize = 53;
            long primaryIndexOffset = entryHeaderSize + data.Length;

            // Compute PrimaryIndex size:
            // MountPoint ("../../../\0"): 4 + 10 = 14
            // NumEntries: 4
            // PathHashSeed: 8
            // HasPathHashIndex(4) + Off(8) + Size(8) + Hash(20) = 40
            // HasFullDirIndex(4) + Off(8) + Size(8) + Hash(20) = 40
            // EncodedEntriesSize(4) + EncodedEntries(12) + NumUnencoded(4) = 20
            // Total PrimaryIndex = 126 bytes
            long primaryIndexSize = 14 + 4 + 8 + 40 + 40 + 4 + encodedEntries.Length + 4;
            long pathHashIndexOffset = primaryIndexOffset + primaryIndexSize;
            long fullDirIndexOffset = pathHashIndexOffset + pathHashIndexBytes.Length;

            byte[] primaryIndexBytes;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms)) {
                WriteFStringNullTerm(bw, "../../../");
                bw.Write(1); // NumEntries
                bw.Write(pathHashSeed);
                bw.Write(1); // bHasPathHashIndex
                bw.Write(pathHashIndexOffset);
                bw.Write((long)pathHashIndexBytes.Length);
                bw.Write(pathHashIndexHash);
                bw.Write(1); // bHasFullDirectoryIndex
                bw.Write(fullDirIndexOffset);
                bw.Write((long)fullDirIndexBytes.Length);
                bw.Write(fullDirIndexHash);
                bw.Write(encodedEntries.Length);
                bw.Write(encodedEntries);
                bw.Write(0); // NumUnencoded
                primaryIndexBytes = ms.ToArray();
            }
            if (primaryIndexBytes.Length != primaryIndexSize) {
                throw new Exception("PrimaryIndexSize mismatch: " + primaryIndexBytes.Length + " vs " + primaryIndexSize);
            }
            byte[] primaryIndexHash = sha.ComputeHash(primaryIndexBytes);

            Directory.CreateDirectory(Path.GetDirectoryName(outPakPath));
            using (var fs = File.Create(outPakPath))
            using (var bw = new BinaryWriter(fs)) {
                // 1. Entry Header (53 bytes, exact match with UE 5.7 uncompressed entry)
                bw.Write((long)0);            // Offset (always 0 in entry header)
                bw.Write((long)data.Length);  // Size
                bw.Write((long)data.Length);  // UncompressedSize
                bw.Write((int)0);             // CompressionMethodIndex = 0 (None)
                bw.Write(dataHash);           // 20-byte SHA1
                bw.Write((byte)0);            // Flags
                bw.Write((int)0);             // CompressionBlockSize

                // 2. Entry Payload
                bw.Write(data);

                // 3. Primary Index
                bw.Write(primaryIndexBytes);

                // 4. PathHashIndex (PathHashMap + PrunedDirectoryIndex)
                bw.Write(pathHashIndexBytes);

                // 5. FullDirectoryIndex
                bw.Write(fullDirIndexBytes);

                // 6. Footer (221 bytes, exact UE 5.7 Pak Version 12)
                bw.Write(new byte[16]);       // EncryptionKeyGuid = 0
                bw.Write((byte)0);            // bEncryptedIndex = false
                bw.Write(0x5A6F12E1U);        // Magic
                bw.Write((int)12);            // Version = 12 (UE 5.7!)
                bw.Write(primaryIndexOffset); // IndexOffset
                bw.Write(primaryIndexSize);   // IndexSize
                bw.Write(primaryIndexHash);   // IndexHash (20 bytes)
                bw.Write(new byte[160]);      // CompressionMethods (5 * 32 = 160 bytes)
            }
            Console.WriteLine(string.Format("Built UE 5.7 Pak V12: {0} ({1} bytes, PrunedDirs={2})",
                outPakPath, new FileInfo(outPakPath).Length, parentDirs.Length + 1));
        }
    }
}
