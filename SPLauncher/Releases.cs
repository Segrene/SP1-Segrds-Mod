using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SPLauncher
{
    internal sealed class Mod
    {
        public string Id, Source, FileName, Registered, Author, Reason;
        public bool Enabled;
        public Version Number;
        public string VersionLabel { get { return Number != null ? Number.ToString() : Registered ?? "—"; } }
        // Only inspect the manifest. Never load or execute a mod to obtain its metadata.
        void Inspect()
        {
            Id = Path.GetFileNameWithoutExtension(FileName);
            string info = FileName + "-info";
            if (File.Exists(info)) Id = Encoding.UTF8.GetString(Disk.Read(info,4096)).Trim().TrimStart('\uFEFF');
            using (var f = File.OpenRead(FileName))
            {
                byte[] header = new byte[36];
                f.ReadExactly(header);
                // SimplePlanes replaces the distribution wrapper with the unpacked mod on first load.
                string signature=Encoding.ASCII.GetString(header,0,33);
                bool wrapper=signature=="SimplePlanesCompressedModFileV001";
                if (!wrapper && !signature.StartsWith("SimplePlanesModHeader",StringComparison.Ordinal)) return;
                bool compressed=header[33]==31 && header[34]==139;
                if (wrapper && !compressed) return;
                f.Position = 33;
                using (Stream stream = compressed ? (Stream)new GZipStream(f, CompressionMode.Decompress) : f)
                {
                    // Windows bundles normally carry a plain XML header. Leave opaque bundles unverified.
                    byte[] block = new byte[65536];
                    string tail = "";
                    for (int i=0;i<96;i++)
                    {
                        // GZipStream may return a short read before EOF. Bound the scan by 96 full
                        // blocks of decompressed bytes (6 MiB), independent of compression ratio.
                        int count = stream.ReadAtLeast(block,block.Length,throwOnEndOfStream:false);
                        if (count == 0) break;
                        string text = tail + Encoding.UTF8.GetString(block,0,count);
                        int start = text.IndexOf("<ModManifest ",StringComparison.Ordinal);
                        if (start >= 0)
                        {
                            int mod = text.IndexOf("<Mod ",start,StringComparison.Ordinal);
                            if (mod >= 0)
                            {
                                int end = text.IndexOf('>',mod);
                                if (end >= 0)
                                {
                                    string tag = text.Substring(mod,end-mod).TrimEnd().TrimEnd('/')+"/>";
                                    var root = Disk.Xml(Encoding.UTF8.GetBytes(tag)).Root;
                                    string name = (string)root.Attribute("name");
                                    if (string.IsNullOrEmpty(name)) return;
                                    if (File.Exists(info) && !Id.Equals(name,StringComparison.OrdinalIgnoreCase))
                                        Reason = "Package ID mismatch";
                                    Id = name;
                                    Author = (string)root.Attribute("author");
                                    Number = new Version((int)root.Attribute("versionMajor"), (int)root.Attribute("versionMinor"));
                                    return;
                                }
                            }
                        }
                        tail = text.Substring(Math.Max(0,text.Length-8192));
                    }
                }
            }
        }
        public static List<Mod> Scan(string gameData, IEnumerable<string> libraries)
        {
            var result = new List<Mod>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void ReadFolder(string dir, string source)
            {
                if (!Directory.Exists(dir)) return;
                foreach (string file in Directory.EnumerateFiles(dir,"*.spmod"))
                {
                    if (!paths.Add(Path.GetFullPath(file))) continue;
                    var m = new Mod { Source=source, FileName=file };
                    try { m.Inspect(); } catch (Exception) { m.Reason = "Unreadable package"; }
                    result.Add(m);
                }
            }
            ReadFolder(Path.Combine(gameData,"Mods"),"Local");
            foreach (string lib in libraries)
            {
                var dir = Path.Combine(lib,"workshop","content","397340");
                if (Directory.Exists(dir))
                    foreach (var workshop in Directory.EnumerateDirectories(dir))
                        ReadFolder(workshop,"Workshop");
            }
            string settings = Path.Combine(gameData,"Settings.xml");
            if (File.Exists(settings))
                foreach (var node in Disk.Xml(Disk.Read(settings)).Descendants("EnabledMod"))
                {
                    string file = (string)node.Attribute("path") ?? "";
                    string id = (string)node.Attribute("name") ?? "";
                    if (id.Length == 0) continue;
                    bool rooted = Path.IsPathFullyQualified(file);
                    var mod = result.FirstOrDefault(x=>x.FileName != null && file.Equals(x.FileName,StringComparison.OrdinalIgnoreCase));
                    if (mod == null)
                    {
                        mod = new Mod { Id=id, Source=rooted ? "Missing" : "Game", Reason=rooted ? "File not found" : "Game registration" };
                        result.Add(mod);
                    }
                    mod.Enabled = true;
                    mod.Registered = (string)node.Attribute("version");
                    if (mod.Id != id || (mod.Number != null && mod.Number.ToString() != mod.Registered)) mod.Reason = "Registration mismatch";
                }
            foreach (var group in result.GroupBy(m=>m.Id,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1))
                foreach (var m in group) m.Reason = "Multiple copies";
            return result.OrderByDescending(m=>m.Enabled).ThenBy(m=>m.Id).ToList();
        }
    }

    internal sealed class Entry
    {
        public string id { get; set; }
        public string version { get; set; }
        public string asset { get; set; }
        public string workshopId { get; set; }
    }
    internal sealed class Catalog
    {
        public int schema { get; set; }
        public string tag { get; set; }
        public string game { get; set; }
        public List<Entry> mods { get; set; } = new List<Entry>();
    }
    internal sealed class Releases
    {
        public const string Repo = "https://github.com/Segrene/SP1-Segrds-Mod";
        public DateTime Checked, Retry;
        public string Tag = "", Etag = "", Notes = "";
        public Catalog Versions = new Catalog();
        public string Link { get { return ValidTag(Tag) ? Repo+"/releases/tag/"+Tag : Repo+"/releases/latest"; } }
        static bool ValidTag(string tag) { return Regex.IsMatch(tag ?? "", @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,79}\z"); }
        public Entry Match(Mod mod)
        {
            if (mod.Number == null || mod.Author != "Segrene" || mod.Reason != null) return null;
            return Versions.mods.FirstOrDefault(x=>x.id==mod.Id && Version.TryParse(x.version,out _));
        }
        internal static Releases Read(string file)
        {
            var release=Disk.Load<Releases>(file);
            if(release.Tag==null || release.Versions?.mods==null || release.Versions.mods.Any(m=>m==null) ||
                (release.Tag!="" && !ValidTag(release.Tag)))throw new InvalidDataException("Invalid release cache.");
            return release;
        }
        public bool Newer(Mod mod)
        {
            Entry release = Match(mod);
            return release != null && new Version(release.version) > mod.Number;
        }
        public static Catalog Validate(string json, string tag, HashSet<string> assets)
        {
            var table = JsonSerializer.Deserialize<Catalog>(json);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (table == null || table.schema!=1 || table.game!="SimplePlanes" || table.tag!=tag ||
                table.mods == null || table.mods.Count != assets.Count(x=>x.EndsWith(".spmod",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Incomplete release catalog.");
            foreach (var m in table.mods)
                if (m == null || !Regex.IsMatch(m.id ?? "",@"\A[A-Za-z0-9_-]+\z") ||
                    !ids.Add(m.id) || m.asset != m.id+".spmod" || !assets.Contains(m.asset) ||
                    !Version.TryParse(m.version,out _) || !Regex.IsMatch(m.workshopId ?? "",@"\A[0-9]{0,20}\z"))
                    throw new InvalidDataException("Invalid release entry.");
            return table;
        }
        // Verified against the table at this exact tag. Never reuse it for later releases.
        static string Legacy()
        {
            using (var stream = typeof(Releases).Assembly.GetManifestResourceStream("SPLauncher.v2026.12.20.json"))
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
        public async Task<Releases> Check(string file)
        {
            if (Retry > DateTime.UtcNow) throw new IOException("GitHub request paused until "+Retry.ToLocalTime().ToString("g"));
            using (var web = new HttpClient { Timeout=TimeSpan.FromSeconds(12), MaxResponseContentBufferSize=1024*1024 })
            {
                web.DefaultRequestHeaders.UserAgent.ParseAdd("SPLauncher/"+Desk.VersionLabel);
                var request = new HttpRequestMessage(HttpMethod.Get,"https://api.github.com/repos/Segrene/SP1-Segrds-Mod/releases/latest");
                if (!string.IsNullOrEmpty(Etag) && Tag.Length>0) request.Headers.IfNoneMatch.ParseAdd(Etag);
                using (var response = await web.SendAsync(request))
                {
                    if (response.StatusCode == HttpStatusCode.NotModified)
                    {
                        Checked = DateTime.UtcNow;
                        Disk.Save(file,this);
                        return this;
                    }
                    if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
                    {
                        Retry = response.Headers.RetryAfter?.Date?.UtcDateTime ??
                            DateTime.UtcNow.Add(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromHours(1));
                        if (response.Headers.TryGetValues("X-RateLimit-Reset",out var resets) &&
                            long.TryParse(resets.FirstOrDefault(),out long stamp) && stamp > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                            Retry = DateTimeOffset.FromUnixTimeSeconds(stamp).UtcDateTime;
                        Disk.Save(file,this);
                    }
                    response.EnsureSuccessStatusCode();
                    using (var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
                    {
                        var root = doc.RootElement;
                        string tag = root.GetProperty("tag_name").GetString();
                        if (!ValidTag(tag) || root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
                            throw new InvalidDataException("Invalid stable release.");
                        var names = new HashSet<string>(root.GetProperty("assets").EnumerateArray().Select(a=>a.GetProperty("name").GetString()));
                        string json = names.Contains("mods.json")
                            ? await web.GetStringAsync(Repo+"/releases/download/"+tag+"/mods.json")
                            : (tag=="v2026.12.20" ? Legacy() : null);
                        var next = new Releases { Checked=DateTime.UtcNow, Tag=tag, Etag=response.Headers.ETag?.ToString(),
                            Notes = root.GetProperty("body").GetString() ?? "",
                            Versions = json==null ? new Catalog() : Validate(json,tag,names) };
                        Disk.Save(file,next);
                        return next;
                    }
                }
            }
        }
    }
}
