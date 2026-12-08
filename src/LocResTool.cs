using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

public class LocResEntry {
    public string Namespace;
    public uint NsHash;
    public string Key;
    public uint KeyHash;
    public uint SourceStringHash;
    public string Text;
}

public class LocResFile {
    public byte[] Magic;
    public byte Version;
    public List<LocResEntry> Entries = new List<LocResEntry>();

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

    static void WriteFString(BinaryWriter bw, string s, bool forceUtf16IfNonAscii, bool emptyAsNullTerm = false) {
        if (string.IsNullOrEmpty(s)) {
            if (emptyAsNullTerm) {
                bw.Write(1);
                bw.Write((byte)0);
            } else {
                bw.Write(0);
            }
            return;
        }
        bool isAscii = true;
        for (int i = 0; i < s.Length; i++) {
            if (s[i] > 0x7F) { isAscii = false; break; }
        }
        if (isAscii || !forceUtf16IfNonAscii) {
            byte[] b = Encoding.UTF8.GetBytes(s);
            bw.Write(b.Length + 1);
            bw.Write(b);
            bw.Write((byte)0);
        } else {
            byte[] b = Encoding.Unicode.GetBytes(s);
            bw.Write(-(s.Length + 1));
            bw.Write(b);
            bw.Write((ushort)0);
        }
    }

    public static LocResFile Read(string path) {
        var res = new LocResFile();
        using (var fs = File.OpenRead(path))
        using (var br = new BinaryReader(fs)) {
            res.Magic = br.ReadBytes(16);
            res.Version = br.ReadByte();
            long strArrayOffset = br.ReadInt64();
            long afterHeader = fs.Position;

            // Read localized string array
            fs.Position = strArrayOffset;
            int strCount = br.ReadInt32();
            string[] strings = new string[strCount];
            for (int i = 0; i < strCount; i++) {
                strings[i] = ReadFString(br);
                if (res.Version >= 2) {
                    int refCount = br.ReadInt32();
                }
            }

            // Read namespaces and keys
            fs.Position = afterHeader;
            int entriesCount = br.ReadInt32();
            int nsCount = br.ReadInt32();
            for (int n = 0; n < nsCount; n++) {
                uint nsHash = (res.Version >= 2) ? br.ReadUInt32() : 0;
                string nsName = ReadFString(br);
                int keyCount = br.ReadInt32();
                for (int k = 0; k < keyCount; k++) {
                    uint keyHash = (res.Version >= 2) ? br.ReadUInt32() : 0;
                    string keyName = ReadFString(br);
                    uint sourceHash = br.ReadUInt32();
                    int strIdx = br.ReadInt32();
                    res.Entries.Add(new LocResEntry {
                        Namespace = nsName,
                        NsHash = nsHash,
                        Key = keyName,
                        KeyHash = keyHash,
                        SourceStringHash = sourceHash,
                        Text = (strIdx >= 0 && strIdx < strings.Length) ? strings[strIdx] : ""
                    });
                }
            }
        }
        return res;
    }

    public void Write(string path) {
        // Group by namespace preserving original order
        var nsOrder = new List<string>();
        var nsHashes = new Dictionary<string, uint>();
        var nsEntries = new Dictionary<string, List<LocResEntry>>();
        foreach (var e in Entries) {
            if (!nsEntries.ContainsKey(e.Namespace)) {
                nsOrder.Add(e.Namespace);
                nsHashes[e.Namespace] = e.NsHash;
                nsEntries[e.Namespace] = new List<LocResEntry>();
            }
            nsEntries[e.Namespace].Add(e);
        }

        // Build deduplicated string table with refCounts
        var strList = new List<string>();
        var strRefCount = new List<int>();
        var strToIdx = new Dictionary<string, int>(StringComparer.Ordinal);
        int[] entryStrIdx = new int[Entries.Count];

        // Map index in order of namespace/key iteration
        var flatEntries = new List<LocResEntry>();
        foreach (var ns in nsOrder) {
            foreach (var e in nsEntries[ns]) {
                int idx;
                if (!strToIdx.TryGetValue(e.Text, out idx)) {
                    idx = strList.Count;
                    strToIdx[e.Text] = idx;
                    strList.Add(e.Text);
                    strRefCount.Add(1);
                } else {
                    strRefCount[idx]++;
                }
                flatEntries.Add(e);
            }
        }

        using (var fs = File.Create(path))
        using (var bw = new BinaryWriter(fs)) {
            bw.Write(Magic);
            bw.Write(Version);
            long offsetPos = fs.Position;
            bw.Write((long)0); // placeholder for strArrayOffset

            bw.Write(Entries.Count);
            bw.Write(nsOrder.Count);
            foreach (var ns in nsOrder) {
                if (Version >= 2) bw.Write(nsHashes[ns]);
                WriteFString(bw, ns, true, true);
                var list = nsEntries[ns];
                bw.Write(list.Count);
                foreach (var e in list) {
                    if (Version >= 2) bw.Write(e.KeyHash);
                    WriteFString(bw, e.Key, true);
                    bw.Write(e.SourceStringHash);
                    bw.Write(strToIdx[e.Text]);
                }
            }

            long strArrayOffset = fs.Position;
            bw.Write(strList.Count);
            for (int i = 0; i < strList.Count; i++) {
                WriteFString(bw, strList[i], true);
                if (Version >= 2) bw.Write(strRefCount[i]);
            }

            fs.Position = offsetPos;
            bw.Write(strArrayOffset);
        }
    }

    static string EscapeTsv(string s) {
        if (s == null) return "";
        return s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    }

    static string UnescapeTsv(string s) {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++) {
            if (s[i] == '\\' && i + 1 < s.Length) {
                char n = s[++i];
                if (n == 'n') sb.Append('\n');
                else if (n == 'r') sb.Append('\r');
                else if (n == 't') sb.Append('\t');
                else if (n == '\\') sb.Append('\\');
                else { sb.Append('\\'); sb.Append(n); }
            } else {
                sb.Append(s[i]);
            }
        }
        return sb.ToString();
    }

    public static void ExportTsv(string enPath, string koPath, string outTsv) {
        var en = Read(enPath);
        var ko = Read(koPath);
        var enMap = new Dictionary<string, string>();
        foreach (var e in en.Entries) {
            enMap[e.Namespace + "\0" + e.Key] = e.Text;
        }
        using (var sw = new StreamWriter(outTsv, false, new UTF8Encoding(false))) {
            sw.WriteLine("id\tns\tkey\ten\tko");
            for (int i = 0; i < ko.Entries.Count; i++) {
                var e = ko.Entries[i];
                string enText;
                if (!enMap.TryGetValue(e.Namespace + "\0" + e.Key, out enText)) enText = "";
                sw.WriteLine(string.Format("{0}\t{1}\t{2}\t{3}\t{4}",
                    i, EscapeTsv(e.Namespace), EscapeTsv(e.Key), EscapeTsv(enText), EscapeTsv(e.Text)));
            }
        }
        Console.WriteLine(string.Format("EN entries: {0}, KO entries: {1}", en.Entries.Count, ko.Entries.Count));
    }

    public static void ApplyTsv(string origKoPath, string tsvPath, string outKoPath) {
        var ko = Read(origKoPath);
        var map = new Dictionary<int, string>();
        using (var sr = new StreamReader(tsvPath, Encoding.UTF8)) {
            string header = sr.ReadLine();
            string line;
            while ((line = sr.ReadLine()) != null) {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string[] parts = line.Split('\t');
                if (parts.Length < 5) continue;
                int id = int.Parse(parts[0]);
                string newKo = UnescapeTsv(parts[4]);
                map[id] = newKo;
            }
        }
        int changed = 0;
        for (int i = 0; i < ko.Entries.Count; i++) {
            string v;
            if (map.TryGetValue(i, out v)) {
                if (ko.Entries[i].Text != v) changed++;
                ko.Entries[i].Text = v;
            }
        }
        ko.Write(outKoPath);
        Console.WriteLine(string.Format("Applied {0} entries ({1} changed) -> {2}", map.Count, changed, outKoPath));
    }
}
