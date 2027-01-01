using System.Diagnostics;
using System.IO.Compression;

namespace PCLCS.CAUMC;

/// <summary>Only resources in a newly-created, launcher-owned working directory are unpacked.</summary>
public static class ServerPackages {
    // Staging belongs to one attempt. Downloaded dependencies survive across attempts.
    private const string Marker = ".caumc-owned";
    public static string WorkFolder(string root, string id, bool downloads) {
        if (!Guid.TryParseExact(id,"N",out var key)) throw new InvalidDataException("无效的安装任务编号。");
        return ServerManifest.SafeFile(root,(downloads ? "mods-" : ".caumc-stage-") + key.ToString("N"));
    }

    public static string OpenWorkFolder(string root, string id, bool downloads) {
        var path=WorkFolder(root,id,downloads);
        var marker=ServerManifest.SafeFile(path,Marker);
        if (!Directory.Exists(path)) {
            Directory.CreateDirectory(path);
            using var output=new StreamWriter(new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None));
            output.Write(id);
        } else if (!downloads || !Owned(marker,id)) {
            throw new IOException("安装工作目录已被占用，请重试。");
        }
        return path;
    }

    private static bool Owned(string marker, string id) =>
        File.Exists(marker) && new FileInfo(marker).Length <= 64 && File.ReadAllText(marker)==id;

    public static bool IsDependency(string root, string id, DownloadSpec file) {
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(file.Path) || string.IsNullOrEmpty(file.Hash)) return false;
        var path=WorkFolder(root,id,true);
        if (!Owned(ServerManifest.SafeFile(path,Marker),id)) return false;
        var prefix=path+Path.DirectorySeparatorChar;
        if (!file.Path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) return false;
        var name=file.Path.Substring(prefix.Length).Replace('\\','/');
        return ServerManifest.Managed(name) &&
            ServerManifest.SafeFile(path,name).Equals(file.Path,StringComparison.OrdinalIgnoreCase);
    }

    // Never follow directory links, even if a user changed this tree while PCL was closed.
    private static void CheckTree(string path) {
        ServerManifest.CheckLink(path);
        foreach (var child in Directory.EnumerateDirectories(path)) CheckTree(child);
    }

    public static void RemoveWorkFolder(string root, string? id, bool downloads) {
        if (!Guid.TryParseExact(id,"N",out _)) return;
        var path=WorkFolder(root,id!,downloads);
        if (!Directory.Exists(path) || !Owned(ServerManifest.SafeFile(path,Marker),id!)) return;
        CheckTree(path);
        Directory.Delete(path,true);
    }

    public static ServerManifest Prepare(CommunityServer server, string archive, string staging, CancellationToken token = default) {
        if (!server.HasResource || !server.CanInstall) throw new InvalidDataException("请先检查服务器资源地址和游戏版本。");
        if (Directory.Exists(staging)) throw new IOException("临时目录已被占用，请重试。");
        Directory.CreateDirectory(staging);
        var manifest = new ServerManifest { Game=server.Game,Loader=server.Loader,LoaderVersion=server.LoaderVersion,
            Revision=server.RevisionKey,PackageHash=ServerManifest.FileHash(archive) };
        using var input=File.OpenRead(archive);
        byte[] marker = new byte[8];
        if (input.Read(marker,0,8)!=8) throw new InvalidDataException("下载文件不完整。");
        input.Position=0;
        if(marker[0]=='P' && marker[1]=='K' && marker[2]==3 && marker[3]==4) {
            using var zip = new ZipArchive(input,ZipArchiveMode.Read,true);
            ValidateZip(zip);
            if (server.FullPack) {
                manifest.InstallationArchive = archive;
                ReadPack(zip,manifest,staging,token,0);
            } else {
                foreach(var entry in zip.Entries.Where(e=>e.Name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase))) {
                    token.ThrowIfCancellationRequested();
                    Copy(entry,ServerManifest.SafeFile(staging,"mods/"+entry.Name),token);
                }
                ReadMods(staging,manifest,token);
            }
        } else if(Encoding.ASCII.GetString(marker,0,6)=="Rar!\x1A\x07" && !server.FullPack) {
            UnpackRar(archive,staging,token);
            ReadMods(staging,manifest,token);
        } else throw new InvalidDataException("下载内容不是可用的压缩包。请刷新服务器清单，或选择本地资源。");
        if (manifest.Game=="" || manifest.Loader=="" || !server.Accepts(manifest.Game,manifest.Loader,manifest.LoaderVersion))
            throw new InvalidDataException("包内游戏环境与服务器清单不匹配，请检查版本和加载器。");
        return manifest;
    }

    private static void ValidateZip(ZipArchive zip) {
        long budget = 16L * 1024*1024*1024;
        if (zip.Entries.Count>100000) throw new InvalidDataException("整合包条目过多。");
        foreach(var entry in zip.Entries) {
            if ((budget -= entry.Length)<0 || entry.Length > 4L*1024*1024*1024)
                throw new InvalidDataException("整合包解压后过大。");
            if (entry.FullName.StartsWith("/") || entry.FullName.Contains("\\") || entry.FullName.Contains(":") ||
                entry.FullName.Split('/').Any(c=>c.Trim() is "." or "..") ||
                ((entry.ExternalAttributes >> 16) & 0xF000)==0xA000)
                throw new InvalidDataException("压缩包包含不安全的路径。");
        }
    }

    private static void Copy(ZipArchiveEntry entry, string dest, CancellationToken token) {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        using var source = entry.Open();
        using var output = new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var buffer=new byte[81920];
        for(int read; (read=source.Read(buffer,0,buffer.Length))>0;) {
            token.ThrowIfCancellationRequested();
            output.Write(buffer,0,read);
            if(output.Length>entry.Length) throw new InvalidDataException("解压长度异常。");
        }
        if(output.Length!=entry.Length) throw new InvalidDataException("压缩包不完整。");
    }

    private static void ReadNativeVersion(ZipArchive zip, GuidePackSignature signature, ServerManifest manifest) {
        var prefix = signature.ArchiveRoot + "versions/" + signature.VersionName + "/";
        var jsonFile = zip.Entries.First(x => x.FullName.Equals(prefix + signature.VersionName + ".json", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(jsonFile.Open());
        var json = JObject.Parse(reader.ReadToEnd());
        const string version = @"^\d+\.\d+(?:\.\d+)?(?:-(?:pre|rc)\d+)?$";
        var listed = new[] {(string?)json["inheritsFrom"], (string?)json["clientVersion"], (string?)json["jar"],
            (string?)json["downloads"]?["client"]?["id"], signature.VersionName};
        var game = listed.FirstOrDefault(v => v != null && Regex.IsMatch(v, version));
        var loader = "";
        var number = "";
        void Component(string type,string value) {
            if (loader != "" && (type != loader || number != value)) throw new InvalidDataException("整合包中的加载器信息不一致。");
            loader = type; number = value;
        }
        foreach (var lib in (json["libraries"] as JArray ?? new JArray()).OfType<JObject>()) {
            var name = ((string?)lib["name"]??"").Split(':');
            if (name.Length < 3) continue;
            switch (name[0] + ":" + name[1]) {
                case "net.fabricmc:fabric-loader": Component("Fabric",name[2]); break;
                case "net.fabricmc:intermediary": game ??= name[2]; break;
                case "net.neoforged:neoforge": Component("NeoForge",name[2]); break;
                case "net.minecraftforge:forge":
                case "net.minecraftforge:fmlloader":
                    var forge = Regex.Match(name[2],@"^(\d+\.\d+(?:\.\d+)?)-([\d.]+)(?:-.*)?$");
                    if (forge.Success) { game ??= forge.Groups[1].Value; Component("Forge",forge.Groups[2].Value); }
                    break;
                case "org.quiltmc:quilt-loader": throw new InvalidDataException("请从「模组服指南」导入这个 Quilt 整合包。");
            }
        }
        if (json["patches"] is JArray patches) {
            foreach (var patch in patches.OfType<JObject>()) {
                var value = (string?)patch["version"] ?? "";
                switch (((string?)patch["id"])?.ToLowerInvariant()) {
                    case "game": case "minecraft": game ??= value; break;
                    case "fabric": case "fabric-loader": Component("Fabric",value); break;
                    case "forge": Component("Forge",value); break;
                    case "neoforge": Component("NeoForge",value); break;
                }
            }
        }
        if (game == null && manifest.Game == "") game = Regex.Match(signature.VersionName,@"(?<!\d)1\.\d{1,2}(?:\.\d{1,2})?(?![\d.])").Value;
        if (!string.IsNullOrWhiteSpace(game)) manifest.Game = game!;
        if (loader.Length > 0) { manifest.Loader = loader; manifest.LoaderVersion = number; }
        if ((signature.Mods.Count > 0 && manifest.Loader == "原版") || !Regex.IsMatch(manifest.Game,version))
            throw new InvalidDataException("无法确认游戏版本或模组加载器。请从「模组服指南」导入本地整合包，再手动选择版本。");
        manifest.Name = signature.VersionName;
        manifest.NativeRoot = signature.GameRoot;
    }

    private static void ReadPack(ZipArchive zip, ServerManifest manifest, string staging, CancellationToken token,int depth) {
        var index=zip.Entries.FirstOrDefault(e=>Regex.IsMatch(e.FullName,@"^(?:[^/]+/)?modrinth\.index\.json$",RegexOptions.IgnoreCase));
        if (index==null) {
            var inner=zip.Entries.FirstOrDefault(e=>Regex.IsMatch(e.FullName,@"^(?:[^/]+/)?modpack\.(mrpack|zip)$",RegexOptions.IgnoreCase));
            if (inner!=null && depth==0) {
                var file=Path.Combine(staging,"modpack"+Path.GetExtension(inner.Name));
                Copy(inner,file,token);
                using var innerStream=File.OpenRead(file);
                using var embedded=new ZipArchive(innerStream,ZipArchiveMode.Read,true);
                ValidateZip(embedded);
                manifest.InstallationArchive=file;
                ReadPack(embedded,manifest,staging,token,depth+1);
                return;
            }
            var signature=GuidePackIdentity.Read(zip,token) ?? throw new InvalidDataException("请从「模组服指南」导入本地整合包。");
            ReadNativeVersion(zip,signature,manifest);
            var modsBase = signature.GameRoot;
            foreach (var file in zip.Entries) {
                token.ThrowIfCancellationRequested();
                if (!file.FullName.StartsWith(modsBase,StringComparison.OrdinalIgnoreCase) || file.Name=="") continue;
                var rel=file.FullName.Substring(modsBase.Length);
                if( ServerManifest.Managed(rel)) AddOverride(file,rel,staging,manifest,token);
            }
            return;
        }
        manifest.IsModrinth=true;
        if(index.Length>8*1024*1024) throw new InvalidDataException("整合包索引过大。");
        using var reader=new StreamReader(index.Open());
        var metadata=JObject.Parse(reader.ReadToEnd());
        var deps=metadata["dependencies"] as JObject ?? throw new InvalidDataException("整合包中没有版本信息。");
        manifest.Name=(string?)metadata["name"]??"CAUMC";
        manifest.Game=(string?)deps["minecraft"]??"";
        manifest.Loader="原版"; manifest.LoaderVersion="";
        foreach(var (key,label) in new[]{("forge","Forge"),("neoforge","NeoForge"),("fabric-loader","Fabric")}) {
            if(deps[key] is null) continue;
            manifest.Loader=label; manifest.LoaderVersion=(string)deps[key]!;
        }
        foreach(var file in (metadata["files"] as JArray ?? new JArray()).OfType<JObject>()) {
            token.ThrowIfCancellationRequested();
            if ((string?)file["env"]?["client"] is "unsupported" or "optional") continue;
            var path=((string?)file["path"]??"").Replace('\\','/');
            ServerManifest.SafeFile(staging,path);
            if(!ServerManifest.Managed(path)) continue;
            var urls=(file["downloads"] as JArray ?? new JArray()).Values<string>().Select(u=>ServerCatalog.Https(u??"")).Where(u=>u!="").ToList();
            var hash=(string?)file["hashes"]?["sha512"]??(string?)file["hashes"]?["sha1"]??"";
            if(urls.Count==0 || !Regex.IsMatch(hash,@"^([A-Fa-f0-9]{128}|[A-Fa-f0-9]{40})$"))
                throw new InvalidDataException("整合包缺少有效的文件地址或校验值。");
            manifest.Files.Add(new(){Path=path,Hash=hash.ToUpperInvariant(),Size=(long?)file["fileSize"]??0,Download=urls});
        }
        var root=index.FullName.Substring(0,index.FullName.Length-index.Name.Length);
        foreach(var dir in new[]{"client-overrides/","overrides/"}) {
            var prefix=root+dir;
            foreach(var e in zip.Entries) {
                token.ThrowIfCancellationRequested();
                if (e.Name.Length==0 || !e.FullName.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) continue;
                var path=e.FullName.Substring(prefix.Length);
                if(!ServerManifest.Managed(path)) continue;
                if(dir=="overrides/" && zip.GetEntry(root+"client-overrides/"+path)!=null) continue;
                AddOverride(e,path,staging,manifest,token);
            }
        }
        if(manifest.Files.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=manifest.Files.Count)
            throw new InvalidDataException("整合包内有重复的文件路径。");
    }
    private static void AddOverride(ZipArchiveEntry entry,string path,string staging,ServerManifest manifest,CancellationToken token) {
        var target=ServerManifest.SafeFile(staging,path);
        Copy(entry,target,token);
        manifest.Files.Add(new(){Path=path,Hash=ServerManifest.FileHash(target),Size=entry.Length,
            ModId=entry.Name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase) ? ServerManifest.ModIdentity(target).Id : ""});
    }

    // The game is built in a private staging folder. Never copy the exporter's launcher,
    // account data, saves or PCL settings into a player's game directory.
    public static void InstallOverrides(ServerManifest manifest,string target,CancellationToken token) {
        if (!manifest.IsModrinth && manifest.NativeRoot == null) return;
        using var input=File.OpenRead(manifest.InstallationArchive);
        using var zip=new ZipArchive(input,ZipArchiveMode.Read,true);
        var prefixes = new[] {manifest.NativeRoot ?? ""};
        if (manifest.IsModrinth) {
            var index=zip.Entries.First(e=>e.Name.Equals("modrinth.index.json",StringComparison.OrdinalIgnoreCase));
            var root=index.FullName.Substring(0,index.FullName.Length-index.Name.Length);
            prefixes = [root+"client-overrides/",root+"overrides/"];
        }
        foreach(var prefix in prefixes) {
            foreach(var e in zip.Entries) {
                token.ThrowIfCancellationRequested();
                if (e.Name.Length==0 || !e.FullName.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) continue;
                var path=e.FullName.Substring(prefix.Length);
                if (ServerManifest.Managed(path) || !Regex.IsMatch(path,
                    @"^(?:config/|defaultconfigs/|resourcepacks/|shaderpacks/|kubejs/|scripts/|options\.txt$|servers\.dat$|global_packs/|patchouli_books/)",RegexOptions.IgnoreCase)) continue;
                if (Regex.IsMatch(path,@"\.(?:exe|cmd|bat|ps1|dll|lnk|vbs|com|scr)$",RegexOptions.IgnoreCase)) continue;
                var file=ServerManifest.SafeFile(target,path);
                if (!File.Exists(file)) Copy(e,file,token);
            }
        }
    }

    private static void ReadMods(string staging,ServerManifest manifest,CancellationToken token) {
        var mods=ServerManifest.SafeFile(staging,"mods");
        if(!Directory.Exists(mods)) throw new InvalidDataException("没有找到 Mod 文件。");
        var paths=Directory.EnumerateFiles(mods,"*.jar").ToList();
        var chosen=new Dictionary<string,(string Path,Version? Version)>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in paths) {
            token.ThrowIfCancellationRequested();
            ServerManifest.CheckLink(item);
            var (id,version)=ServerManifest.ModIdentity(item);
            if(id=="") {
                using var input=File.OpenRead(item);
                using var jar=new ZipArchive(input,ZipArchiveMode.Read,true);
                if (jar.Entries.Count==0) throw new InvalidDataException("有空的 Mod 文件。");
                continue;
            }
            if(chosen.TryGetValue(id,out var previous)) {
                if (version==null || previous.Version==null || version==previous.Version)
                    throw new InvalidDataException("含有无法自动选择的重复 Mod，请手动选择版本：" + id);
                var skip=previous.Version>version ? item : previous.Path;
                File.Delete(skip); // Only the uncommitted working copy, never a player file.
                manifest.Notes.Add("重复 Mod "+ id +"，仅安装 "+ (previous.Version>version ? previous.Version : version));
                if(skip==item) continue;
            }
            chosen[id]=(item,version);
        }
        foreach(var file in Directory.EnumerateFiles(mods,"*.jar")) {
            token.ThrowIfCancellationRequested();
            manifest.Files.Add(new(){Path="mods/"+Path.GetFileName(file), Hash=ServerManifest.FileHash(file),
                ModId=ServerManifest.ModIdentity(file).Id, Size=new FileInfo(file).Length});
        }
        if(manifest.Files.Count==0) throw new InvalidDataException("模组包内没有可用的 JAR 文件。");
    }

    // Windows provides bsdtar. Use only the system tool, a private destination and jar entries.
    private static void UnpackRar(string archive, string staging, CancellationToken token) {
        var tool=Path.Combine(Environment.SystemDirectory,"tar.exe");
        if(!File.Exists(tool)) throw new IOException("系统缺少 RAR 解压支持。请手动解压后在「查看详情」中选择已有版本。");
        var isolated=Path.Combine(staging,"rar");
        Directory.CreateDirectory(isolated);
        var info=new ProcessStartInfo(tool) {
            WorkingDirectory=isolated,UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
            Arguments="-x -k --no-same-owner --no-same-permissions -f \""+Path.GetFullPath(archive)+"\" -- \"*.jar\""
        };
        using var process=Process.Start(info) ?? throw new IOException("无法打开系统解压工具。");
        var errors=process.StandardError.ReadToEndAsync();
        var output=process.StandardOutput.ReadToEndAsync();
        var deadline=DateTime.UtcNow.AddMinutes(3);
        while(!process.WaitForExit(100)) {
            if (!token.IsCancellationRequested && DateTime.UtcNow<deadline) continue;
            try { process.Kill(); process.WaitForExit(3000); } catch(InvalidOperationException) { }
            token.ThrowIfCancellationRequested();
            throw new IOException("解压模组包超时。");
        }
        if(process.ExitCode!=0) throw new InvalidDataException("RAR 解压失败，请重新下载或手动导入。"+errors.GetAwaiter().GetResult().Substring(0,Math.Min(160,errors.Result.Length)));
        var mods=Path.Combine(staging,"mods");
        Directory.CreateDirectory(mods);
        void Collect(string dir,int level) {
            if(level>12) throw new InvalidDataException("模组包目录层级过深。");
            foreach(var entry in Directory.EnumerateFileSystemEntries(dir)) {
                token.ThrowIfCancellationRequested();
                ServerManifest.CheckLink(entry);
                if(Directory.Exists(entry)) Collect(entry,level+1);
                else if(entry.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)) File.Move(entry,ServerManifest.SafeFile(mods,Path.GetFileName(entry)));
            }
        }
        Collect(isolated,0);
    }
}
