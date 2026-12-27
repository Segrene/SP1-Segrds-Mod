using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SPLauncher
{
    internal static class Disk
    {
        public static readonly JsonSerializerOptions Json = new JsonSerializerOptions { IncludeFields = true, WriteIndented = true };
        public static T Load<T>(string path) where T : class, new()
        {
            if (!File.Exists(path)) return new T();
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Json) ?? new T();
        }
        public static void Save<T>(string path, T value)
        {
            Write(path, JsonSerializer.SerializeToUtf8Bytes(value, Json), true);
        }
        public static void Write(string path, byte[] bytes, bool replace = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
            try { File.Move(temp, path, replace); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        public static string Hash(byte[] bytes) { return Convert.ToHexString(SHA256.HashData(bytes)); }
        public static byte[] Read(string path, int limit = 64 * 1024 * 1024)
        {
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > limit) throw new IOException("File exceeds the size limit.");
                var bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
        }
        public static XDocument Xml(byte[] bytes)
        {
            using (var data = new MemoryStream(bytes))
            using (Stream input = bytes.Length > 2 && bytes[0] == 31 && bytes[1] == 139
                ? (Stream)new GZipStream(data, CompressionMode.Decompress) : data)
            using (var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 67108864
            }))
                return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
    }

    internal sealed class Craft
    {
        public string Id, Name, Hash, Backup, Problem;
        public DateTime Modified;
        public int Parts;
        public bool Orphan, StockId;
        public string Title { get { return string.IsNullOrWhiteSpace(Name) ? Id : Name; } }
        public bool Healthy { get { return Problem == null && !Orphan; } }
        public static XElement Parse(byte[] data)
        {
            var root = Disk.Xml(data).Root;
            if (root == null || root.Name != "Aircraft" || root.Element("Assembly") == null)
                throw new InvalidDataException("Missing aircraft assembly.");
            return root;
        }
    }

    internal sealed class Revision
    {
        public string Key, Id, Name, Hash, Backup, Note, Kind;
        public DateTime Utc;
        public bool Orphan;
    }

    // Identifiers come from filenames. Display names can be duplicated or differ from the ID.
    internal sealed class Hangar
    {
        public readonly string Folder, Vault;
        public readonly List<Craft> Items = new List<Craft>();
        public readonly List<Revision> History = new List<Revision>();
        readonly Func<bool> busy;
        readonly string game;
        public int Unreadable;
        public Hangar(string folder, string vault, Func<bool> gameRunning, string game = null)
        {
            Folder = Path.GetFullPath(folder);
            Vault = Path.GetFullPath(vault);
            busy = gameRunning;
            this.game=game;
        }
        static void CheckPath(string path)
        {
            if ((File.Exists(path) || Directory.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Links are excluded from aircraft operations.");
        }
        static void IdCheck(string id, bool create = false)
        {
            if (string.IsNullOrWhiteSpace(id) || id.StartsWith("__", StringComparison.Ordinal) ||
                id != id.Trim() || id.EndsWith(".") || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(id, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)", RegexOptions.IgnoreCase) ||
                (create && (id.Length > 100 || id.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("Choose a valid ID without an extension, reserved name or path.");
        }
        string FileFor(string id)
        {
            IdCheck(id);
            CheckPath(Folder);
            string path = Path.Combine(Folder, id + ".xml");
            CheckPath(path);
            CheckPath(path + ".bak");
            return path;
        }
        public string Preview(string hash)
        {
            ValidateHash(hash);
            return Path.Combine(Vault, "Thumbnails", hash + ".jpg");
        }
        static void ValidateHash(string hash)
        {
            if (hash == null || !Regex.IsMatch(hash, @"\A[A-F0-9]{64}\z")) throw new InvalidDataException("Invalid archive reference.");
        }
        string Blob(string hash)
        {
            ValidateHash(hash);
            return Path.Combine(Vault, "Objects", hash.Substring(0, 2), hash + ".bin");
        }
        byte[] ReadBlob(string hash)
        {
            string path = Blob(hash);
            CheckPath(path);
            var bytes = Disk.Read(path);
            if (Disk.Hash(bytes) != hash) throw new InvalidDataException("Backup verification failed. Original files were left in place.");
            return bytes;
        }
        void Store(byte[] bytes, string key)
        {
            if (bytes == null) return;
            string path = Blob(key);
            if (!File.Exists(path)) Disk.Write(path, bytes);
            ReadBlob(key);
        }
        public void Scan()
        {
            Unreadable = 0;
            Items.Clear();
            History.Clear();
            string dir = Path.Combine(Vault, "History");
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
                {
                    try
                    {
                        var r = Disk.Load<Revision>(file);
                        IdCheck(r.Id);
                        ValidateHash(r.Hash);
                        if (r.Backup != null) ValidateHash(r.Backup);
                        if (r.Key != Path.GetFileNameWithoutExtension(file)) throw new InvalidDataException();
                        History.Add(r);
                    }
                    catch (Exception) { Unreadable++; }
                }
            }
            History.Sort((a,b) => b.Utc.CompareTo(a.Utc));
            if (!Directory.Exists(Folder)) return;
            CheckPath(Folder);
            var files = Directory.GetFiles(Folder);
            var stock=Simulator.StockIds(game);
            foreach (string path in files)
            {
                bool orphan = path.EndsWith(".xml.bak", StringComparison.OrdinalIgnoreCase);
                if (orphan && File.Exists(path.Substring(0, path.Length - 4))) continue;
                if (!orphan && !path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                string id = Path.GetFileNameWithoutExtension(orphan ? Path.ChangeExtension(path, null) : path);
                if (id.StartsWith("__", StringComparison.Ordinal)) continue;
                var craft = new Craft { Id = id, Orphan = orphan, Modified = File.GetLastWriteTimeUtc(path) };
                craft.StockId=stock.Contains(id);
                try
                {
                    FileFor(id);
                    byte[] data = Disk.Read(path);
                    craft.Hash = Disk.Hash(data);
                    if (!orphan && File.Exists(path + ".bak")) craft.Backup = Disk.Hash(Disk.Read(path + ".bak"));
                    var root = Craft.Parse(data);
                    craft.Name = (string)root.Attribute("name");
                    craft.Parts = root.Descendants("Part").Count();
                }
                catch (Exception e) { craft.Problem = e.Message; Unreadable++; }
                Items.Add(craft);
            }
            Items.Sort((a,b) => b.Modified.CompareTo(a.Modified));
        }

        void Guard()
        {
            if (busy()) throw new IOException("Close SimplePlanes before modifying or backing up designs.");
            if (!Directory.Exists(Folder)) throw new DirectoryNotFoundException("AircraftDesigns was not found.");
            CheckPath(Folder);
        }
        public byte[] ReadCurrent(Craft c)
        {
            var bytes = Disk.Read(FileFor(c.Id) + (c.Orphan ? ".bak" : ""));
            if (Disk.Hash(bytes) != c.Hash) throw new IOException("The design changed on disk. Refresh before continuing.");
            return bytes;
        }
        byte[] ReadBackup(Craft c)
        {
            if (c.Orphan) return null;
            var path = FileFor(c.Id) + ".bak";
            byte[] bak = File.Exists(path) ? Disk.Read(path) : null;
            if ((bak == null ? null : Disk.Hash(bak)) != c.Backup)
                throw new IOException("The game backup changed. Refresh before continuing.");
            return bak;
        }
        public Revision Save(Craft c, string kind, string note = "")
        {
            Guard();
            var bytes = ReadCurrent(c);
            var bak = ReadBackup(c);
            var last = History.FirstOrDefault(r => r.Id == c.Id);
            if (kind == "Auto" && last != null && last.Hash == c.Hash && last.Backup == c.Backup &&
                last.Orphan == c.Orphan && last.Kind != "Trash") return last;
            Store(bytes, c.Hash);
            Store(bak, c.Backup);
            var rev = new Revision { Key = Guid.NewGuid().ToString("N"), Id = c.Id, Name = c.Title,
                Hash = c.Hash, Backup = c.Backup, Orphan = c.Orphan, Utc = DateTime.UtcNow, Kind = kind, Note = note };
            string file = Path.Combine(Vault, "History", rev.Key + ".json");
            Disk.Write(file, JsonSerializer.SerializeToUtf8Bytes(rev, Disk.Json));
            if (Disk.Load<Revision>(file).Hash != c.Hash) throw new InvalidDataException("Could not verify archive record.");
            History.Insert(0, rev);
            return rev;
        }

        string NewTarget(string id)
        {
            Guard();
            IdCheck(id, true);
            string canonical = id.Normalize();
            foreach (var name in Directory.EnumerateFiles(Folder).Select(Path.GetFileName))
            {
                if (string.Equals(name.Normalize(), canonical + ".xml", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name.Normalize(), canonical + ".xml.bak", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("A design or game backup already uses this ID.");
            }
            return FileFor(id);
        }
        static byte[] Rename(byte[] source, string display)
        {
            if (string.IsNullOrWhiteSpace(display) || display.Length > 160) throw new InvalidDataException("Enter a display name.");
            var root = Craft.Parse(source);
            if ((string)root.Attribute("name") == display) return source;
            root.SetAttributeValue("name", display);
            using (var output = new MemoryStream())
            {
                root.Document.Save(output, SaveOptions.DisableFormatting);
                return output.ToArray();
            }
        }
        public void Copy(Craft c, string id, string display)
        {
            var bytes = Rename(ReadCurrent(c), display);
            Disk.Write(NewTarget(id), bytes);
        }
        public void RecoverOrphan(Craft c, string id)
        {
            if (!c.Orphan) throw new InvalidDataException();
            var data = ReadCurrent(c);
            Craft.Parse(data);
            Disk.Write(NewTarget(id), data);
        }

        // Move the original pair out of the scan path without overwriting either side.
        // The separately verified revision stays recoverable even across a process crash.
        void Retire(Craft c, Revision rev)
        {
            Guard();
            if (c.Orphan) throw new IOException("An orphan backup can only be recovered to a new ID.");
            var path = FileFor(c.Id);
            var old = Path.Combine(Vault, "Retired", rev.Key, "design.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(old));
            ReadCurrent(c);
            ReadBackup(c);
            bool moved = false, movedBak = false;
            try
            {
                if (c.Backup != null) { File.Move(path + ".bak", old + ".bak"); movedBak = true; }
                File.Move(path, old);
                moved = true;
                if (Disk.Hash(Disk.Read(old)) != c.Hash || (movedBak && Disk.Hash(Disk.Read(old + ".bak")) != c.Backup))
                    throw new IOException("A sync changed the design during the operation.");
            }
            catch
            {
                if (moved && !File.Exists(path)) File.Move(old, path);
                if (movedBak && !File.Exists(path + ".bak")) File.Move(old + ".bak", path + ".bak");
                throw;
            }
        }
        public void Trash(Craft c)
        {
            if (!c.Healthy) throw new IOException("Cannot remove this item.");
            Retire(c, Save(c, "Trash"));
        }
        public void Restore(Revision rev, string id, Craft replace = null, bool gameBackup = false)
        {
            Guard();
            var data = ReadBlob(gameBackup ? rev.Backup : rev.Hash);
            Craft.Parse(data);
            byte[] bak = gameBackup || rev.Backup == null ? null : ReadBlob(rev.Backup);
            Revision prior = null;
            string path;
            if (replace != null)
            {
                if (!replace.Healthy || id != rev.Id || id != replace.Id)
                    throw new IOException("Only the original design can be replaced.");
                path = FileFor(id);
                prior = Save(replace, "Before restore");
                Retire(replace, prior);
            }
            else path = NewTarget(id);
            bool addedBak = false;
            try
            {
                Guard();
                if (bak != null) { Disk.Write(path + ".bak", bak); addedBak = true; }
                Disk.Write(path, data);
            }
            catch
            {
                if (addedBak && File.Exists(path + ".bak") && Disk.Hash(Disk.Read(path + ".bak")) == rev.Backup)
                    File.Move(path + ".bak", Path.Combine(Vault, rev.Key + "-" + Guid.NewGuid().ToString("N") + ".bak"));
                if (prior != null && !File.Exists(path) && !File.Exists(path + ".bak"))
                {
                    if (prior.Backup != null) Disk.Write(path + ".bak", ReadBlob(prior.Backup));
                    Disk.Write(path, ReadBlob(prior.Hash));
                }
                throw;
            }
        }
    }
}
