using System.IO.Compression;
using System.Security.Cryptography;

namespace PCLCS.CAUMC;

public sealed class ServerEntry {
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Revision { get; set; } = "";
    public bool Bound { get; set; }
    public string Ignored { get; set; } = "";
    public string Acknowledged { get; set; } = "";
    public string Archive { get; set; } = "";
    internal ServerEntry Copy() => (ServerEntry)MemberwiseClone();
    public bool Current(CommunityServer server) => Folder != "" && Revision == server.RevisionKey;
    public bool Notify(CommunityServer server) => Bound && server.HasResource && server.CanInstall &&
        !Current(server) && server.RevisionKey != Ignored && !server.Maintenance;
}

/// <summary>Private launcher state. Association is independent of the normal PCL game selection.</summary>
public sealed class ServerLibrary {
    private readonly object gate = new();
    private readonly string root, folder, index;
    private readonly Dictionary<string,ServerEntry> entries;
    public ServerLibrary(string basePath) {
        root = Path.GetFullPath(basePath).TrimEnd('\\') + "\\";
        folder = Path.Combine(root, "PCL","Servers");
        index = Path.Combine(folder,"servers.json");
        entries = Load(index) ?? Load(index + ".bak") ?? new();
    }
    private static Dictionary<string,ServerEntry>? Load(string path) {
        try {
            if (File.Exists(path)) return JsonConvert.DeserializeObject<Dictionary<string,ServerEntry>>(File.ReadAllText(path));
        } catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
    }
    private string Expand(string path) => path.StartsWith("$\\") ? Path.Combine(root,path.Substring(2)) : path;
    private string Relative(string path) => path.StartsWith(root,StringComparison.OrdinalIgnoreCase) ? "$\\" + path.Substring(root.Length) : path;
    public ServerEntry Get(CommunityServer server) {
        lock(gate) {
            if (!entries.TryGetValue(server.Key,out var found) || found is null) return new();
            var item = found.Copy();
            item.Folder = Expand(item.Folder ?? ""); item.Archive = Expand(item.Archive ?? "");
            return item;
        }
    }
    public string[] LabelsForVersion(string versionPath) {
        string path = Relative(versionPath.TrimEnd('\\', '/'));
        lock (gate) {
            return entries.Where(pair => pair.Value != null && string.Equals(pair.Value.Folder?.TrimEnd('\\','/'), path, StringComparison.OrdinalIgnoreCase))
                .Select(pair => (string.IsNullOrWhiteSpace(pair.Value.Name) ? pair.Key : pair.Value.Name) +
                    (pair.Value.Bound ? " · 已关联" : " · 已选用")).ToArray();
        }
    }
    public void Save(CommunityServer server, ServerEntry item) {
        lock(gate) {
            var value = item.Copy();
            value.Name = server.Name;
            value.Folder = Relative(value.Folder);
            value.Archive = Relative(value.Archive);
            var next = new Dictionary<string, ServerEntry>(entries) { [server.Key] = value };
            AtomicWrite(index,JsonConvert.SerializeObject(next));
            entries[server.Key] = value;
        }
    }
    internal static void AtomicWrite(string path, string data) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temp,data,new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp,path,path + ".bak"); else File.Move(temp,path);
        } finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    public string SaveManifest(ServerManifest manifest) {
        var id = Digest(manifest.Revision);
        var path = Path.Combine(folder,id+".json");
        var json = JsonConvert.SerializeObject(manifest);
        lock (gate) AtomicWrite(path,json);
        return id;
    }
    public ServerManifest? ReadManifest(string revision) {
        string path = Path.Combine(folder,Digest(revision)+".json");
        foreach (var candidate in new[] {path, path + ".bak"}) {
            try {
                if (!File.Exists(candidate) || new FileInfo(candidate).Length > 32 * 1024 * 1024) continue;
                var manifest = JsonConvert.DeserializeObject<ServerManifest>(File.ReadAllText(candidate));
                if (manifest != null && manifest.Revision == revision && manifest.Files != null &&
                    manifest.Files.Count > 0 && manifest.Files.All(f => f?.Path != null && f.Hash != null && f.ModId != null))
                    return manifest;
            } catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return null;
    }
    public static string Digest(string value) {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
    }
}

public sealed class RequiredFile {
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public string ModId { get; set; } = "";
    public long Size { get; set; }
    public long LastWrite { get; set; }
    public List<string> Download { get; set; } = [];
}

public sealed class FileReport {
    public List<RequiredFile> Missing { get; } = [];
    public bool MetadataChanged { get; internal set; }
    public int HashedFiles { get; internal set; }
    public List<string> Modified { get; } = [];
    public List<string> Extra { get; } = [];
    [JsonIgnore] public bool HasChanges => Modified.Count + Extra.Count > 0;
    [JsonIgnore] public string Fingerprint => ServerLibrary.Digest(string.Join("\n",Changes.OrderBy(x=>x,StringComparer.Ordinal)));
    internal List<string> Changes { get; } = [];
    public string Summary() {
        var details = new StringBuilder();
        void Append(string title,IEnumerable<string> values) {
            var names = values.ToList();
            if (names.Count == 0) return;
            details.AppendLine($"{title}  ·  {names.Count} 项");
            foreach (var name in names.Take(4)) details.AppendLine("  " + name);
            if (names.Count>4) details.AppendLine($"  另有 {names.Count-4} 项");
        }
        Append("缺少", Missing.Select(f=>f.Path)); Append("有变动",Modified); Append("额外 Mod",Extra);
        return details.ToString().Trim();
    }
}

public sealed class ServerManifest {
    public string Revision { get; set; } = "";
    public string Game { get; set; } = "";
    public string Loader { get; set; } = "";
    public string LoaderVersion { get; set; } = "";
    public string Name { get; set; } = "";
    public string PackageHash { get; set; } = "";
    public List<RequiredFile> Files { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    [JsonIgnore] public string InstallationArchive { get; set; } = "";
    [JsonIgnore] public bool IsModrinth { get; set; }
    [JsonIgnore] internal string? NativeRoot { get; set; }
    private static readonly char[] IllegalNameChars = Path.GetInvalidFileNameChars();
    private static readonly Regex Reserved = new(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ValidHash = new(@"^(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64}|[0-9a-fA-F]{128})\z");

    public static string SafeFile(string folder, string path) => Resolve(folder, path, null);

    // Only a read-only sweep can reuse checked parent directories. Every write
    // still validates the entire path at the point of use.
    private static string Resolve(string folder, string path, HashSet<string>? parents) {
        var parts = path.Replace('\\','/').Split('/');
        if (parts.Length == 0 || parts.Any(t=> t.Length==0 || t=="." || t==".." || t.EndsWith(".") || t.EndsWith(" ") ||
            t.IndexOfAny(IllegalNameChars)>=0 || Reserved.IsMatch(t)))
            throw new InvalidDataException("资源内有无效路径，已停止写入。");
        var full = Path.GetFullPath(folder);
        foreach (var part in parts) {
            if (parents == null || parents.Add(full)) CheckLink(full);
            full = Path.Combine(full, part);
        }
        if (parents == null) CheckLink(full);
        return full;
    }
    internal static void CheckLink(string path) {
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint)!=0)
            throw new IOException("目标路径包含链接，请手动检查：" + path);
    }
    internal static bool Managed(string name) => (name.StartsWith("mods/",StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)) || name.StartsWith("tacz/",StringComparison.OrdinalIgnoreCase);
    internal static string FileHash(string path,int length=64) {
        using HashAlgorithm sha = length switch { 128 => SHA512.Create(),40 => SHA1.Create(),_=> SHA256.Create() };
        using var stream = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
    }
    internal static (string Id,Version? Version) ModIdentity(string path) {
        try {
            // A malformed ZIP can fail in the constructor, before the archive owns the stream.
            using var input = File.OpenRead(path);
            using var zip = new ZipArchive(input,ZipArchiveMode.Read,true);
            var file = zip.GetEntry("fabric.mod.json") ?? zip.GetEntry("META-INF/neoforge.mods.toml") ?? zip.GetEntry("META-INF/mods.toml");
            if(file==null || file.Length > 1024*512) return ("",null);
            using var reader=new StreamReader(file.Open());
            if (file.Name.EndsWith(".toml",StringComparison.OrdinalIgnoreCase)) {
                var lines = reader.ReadToEnd();
                var section = Regex.Match(lines, @"(?ms)^[ \t]*\[\[mods\]\](.*?)(?=^[ \t]*\[|\z)").Groups[1].Value;
                var mod = Regex.Match(section, @"(?m)^[ \t]*modId\s*=\s*[""']([a-z][a-z0-9_]{1,63})[""']").Groups[1].Value;
                var number = Regex.Match(section, @"(?m)^[ \t]*version\s*=\s*[""']([0-9.]+)[""']").Groups[1].Value;
                Version.TryParse(number,out var release);
                return (mod,release);
            }
            var json=JObject.Parse(reader.ReadToEnd());
            var id=(string?)json["id"] ?? "";
            Version.TryParse((string?)json["version"],out var version);
            return (id,version);
        } catch (Exception ex) when(ex is IOException or InvalidDataException or JsonException or ArgumentException) { return ("",null); }
    }
    public FileReport Inspect(string target, bool full, CancellationToken token = default, bool remember = false) {
        var result=new FileReport();
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mods=SafeFile(target,"mods");
        var extra=Directory.Exists(mods) ? Directory.EnumerateFiles(mods,"*.jar").OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(f=>"mods/"+Path.GetFileName(f),f=>f,StringComparer.OrdinalIgnoreCase) : new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in Files) extra.Remove(f.Path);
        Dictionary<string,string>? byId = null;
        foreach (var f in Files) {
            token.ThrowIfCancellationRequested();
            if(!Managed(f.Path) || !ValidHash.IsMatch(f.Hash))
                throw new InvalidDataException("校验清单无效，请重新准备资源。");
            var path=Resolve(target,f.Path,parents);
            var info=new FileInfo(path);
            if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint)!=0)
                throw new IOException("目标文件是链接，请手动检查：" + path);
            if(!info.Exists) {
                if (f.ModId!="" && extra.Count>0) {
                    if(byId==null) {
                        byId=new(StringComparer.OrdinalIgnoreCase);
                        foreach(var e in extra) {
                            CheckLink(e.Value);
                            var id=ModIdentity(e.Value).Id;
                            if(id!="") byId[id]=e.Key;
                        }
                    }
                    if (byId.TryGetValue(f.ModId,out var match) && extra.TryGetValue(match,out var replacement)) {
                        result.HashedFiles++;
                        result.Modified.Add(match); result.Changes.Add(match+"|"+FileHash(replacement)); extra.Remove(match);
                        continue;
                    }
                }
                result.Missing.Add(f); continue;
            }
            if(!full && info.Length==f.Size && f.LastWrite!=0 && f.LastWrite==info.LastWriteTimeUtc.Ticks) continue;
            result.HashedFiles++;
            string actual=FileHash(path,f.Hash.Length);
            if(!string.Equals(actual,f.Hash,StringComparison.OrdinalIgnoreCase)) {
                result.Modified.Add(f.Path); result.Changes.Add(f.Path+"|"+actual);
            } else if(remember) {
                if (f.LastWrite != info.LastWriteTimeUtc.Ticks || f.Size != info.Length) result.MetadataChanged = true;
                f.LastWrite=info.LastWriteTimeUtc.Ticks; f.Size=info.Length;
                if(f.ModId=="" && f.Path.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)) {
                    f.ModId=ModIdentity(path).Id;
                    if (f.ModId!="") result.MetadataChanged = true;
                }
            }
        }
        foreach(var item in extra) {
            token.ThrowIfCancellationRequested(); CheckLink(item.Value);
            result.Extra.Add(item.Key); result.Changes.Add(item.Key+"|"+new FileInfo(item.Value).LastWriteTimeUtc.Ticks);
        }
        return result;
    }

    // Verify the staged copy before moving it. File.Move never overwrites a player's new file.
    public static void Supply(string staging, string target, IEnumerable<RequiredFile> missing, CancellationToken token = default, string? downloads = null) {
        var plan=missing.ToList();
        string Source(RequiredFile f) => f.Download.Count>0 && downloads!=null
            ? SafeFile(downloads,f.Path) : SafeFile(staging,f.Path);
        foreach(var f in plan) {
            token.ThrowIfCancellationRequested();
            if(!Managed(f.Path)) throw new InvalidDataException("不支持补齐此文件。");
            var src=Source(f);
            if(!File.Exists(src) || !string.Equals(FileHash(src,f.Hash.Length),f.Hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("资源校验不一致，请刷新服务器清单后重试：" + f.Path);
        }
        foreach(var f in plan) {
            token.ThrowIfCancellationRequested();
            var dst=SafeFile(target,f.Path);
            if(File.Exists(dst)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            var tmp=dst+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.Copy(Source(f),tmp);
                if(!File.Exists(dst)) File.Move(tmp,dst);
            } finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
