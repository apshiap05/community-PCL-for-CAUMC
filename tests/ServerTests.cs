using System.IO.Compression;
using PCLCS.CAUMC;
using Newtonsoft.Json.Linq;

internal static class ServerTests {
    private static void Check(bool pass, string message) {
        if (!pass) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }
    private static List<CommunityServer> Parse(string html) => ServerCatalog.Read(new() {
        Source=ServerCatalog.Source.AbsoluteUri, Nodes=ArticleParser.Parse(html,ServerCatalog.Source)
    });
    public static void Run(string fixtures) {
        var live=Parse(File.ReadAllText(Path.Combine(fixtures,"servers.html")));
        var before=Parse(File.ReadAllText(Path.Combine(fixtures,"servers-before-links.html")));
        Check(live.Count==3 && live.Select(s=>s.RevisionKey).SequenceEqual(before.Select(s=>s.RevisionKey)), "说明链接不改变服务器身份和资源识别");
        var a=live[0]; var b=live[1]; var c=live[2];
        Check(a.Name=="主服务器" && a.RequiresCau && a.Address=="caumc.cn" && a.Game=="1.21.1" && a.Loader=="Fabric" &&
            a.ResourceName=="mods.rar" && a.Resource.Contains("&resource_filename=") && a.Guide==GuideCatalog.ForPost(2).Source.AbsoluteUri, "主服皮肤站、资源别名和指南链接分别读取");
        Check(b.Guide=="" && b.Accepts("1.21.1","Fabric","0.17.3") && b.Accepts("1.21.1","原版","") &&
            !b.Accepts("1.21.4","Fabric","") && !b.RequiresCau, "建筑服隐藏暂无说明，任意加载器仅限同版");
        Check(c.FullPack && c.Resource.EndsWith(".zip") && c.Guide==GuideCatalog.ForPost(5).Source.AbsoluteUri && c.CanInstall &&
            live.All(x=>x.Revision=="20270101" && x.Issue==""), "自动识别独立的更新版本号和轮换服 ZIP");
        var flexible=Parse("<div class='theme-doc-markdown'><h2> 测试服 </h2><ul><li><b>服务器 地址</b> ： <code>EXAMPLE.org:25566</code></li>"+
            "<li>游戏版本 : 1.21.1</li><li>loader : fabric 0.17.3</li><li>不认识的字段: 仍然保存</li><li>登录方式: CAU 皮肤站</li>"+
            "<li>说明：<a href='?post=6'>皮肤站</a></li></ul><h2>坏地址</h2><p>地址：oops --demo</p><h2>重复</h2><p>地址: example.org:25566</p></div>");
        Check(flexible.Count==1 && flexible[0].RequiresCau && flexible[0].LoaderVersion=="0.17.3" &&
            flexible[0].Extensions["不认识的字段"]=="仍然保存" && flexible[0].Guide.EndsWith("?post=6"), "兼容中英文键名、空格、样式标签和未来字段，局部异常不影响其余服");
        var old=Parse("<div class='theme-doc-markdown'><h2><a href='caumc.cn'>caumc.cn</a>主服务器</h2><p>fabric1.21.1 模组包<a href='?resource_alias=old'>mods.rar</a></p></div>").Single();
        Check(old.Game=="1.21.1" && old.HasResource && old.Name=="主服务器", "兼容旧版一行式服务器标题和模组包");
        var unsafeData=Parse("<div class='theme-doc-markdown'><h2>坏包</h2><li>地址：mc.example.org</li><li>整合包：<a href='file:///d:/a.exe'>x.zip</a></li></div>").Single();
        Check(!unsafeData.CanInstall && unsafeData.Resource=="", "禁用无效下载链接");
        var root=Path.Combine(Path.GetTempPath(),"caumc-server-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var library=new ServerLibrary(root);
            var entry = library.Get(a);
            entry.Folder=Path.Combine(root,"versions","fabric");
            entry.Revision=a.RevisionKey;
            library.Save(a,entry);
            Check(!entry.Notify(a) && !entry.Bound && library.Get(c).Folder=="" && library.LabelsForVersion(entry.Folder).Single()=="主服务器 · 已选用", "准备完成不等于已绑定，按服隔离状态");
            var changed=Parse(File.ReadAllText(Path.Combine(fixtures,"servers.html")).Replace("20270101","20270102"))[0];
            entry.Bound=true; library.Save(a,entry);
            Check(new ServerLibrary(root).LabelsForVersion(entry.Folder + Path.DirectorySeparatorChar).Single()=="主服务器 · 已关联", "版本列表区分已选用与已关联，重启后保持一致");
            Check(new ServerLibrary(root).Get(a).Notify(changed) && !entry.Notify(a), "重启后只向已绑定的服提示资源版本变化");
            entry.Ignored=changed.RevisionKey;
            Check(!entry.Notify(changed) && !entry.Current(changed), "忽略提醒不会使过期版本通过检查");
            var raw=Path.Combine(root,"mods.zip");
            using(var zip=new ZipArchive(File.Create(raw),ZipArchiveMode.Create)) {
                using var file=zip.CreateEntry("mods/trial.jar").Open();
                using var jar=new ZipArchive(file,ZipArchiveMode.Create);
                using var writer=new StreamWriter(jar.CreateEntry("fabric.mod.json").Open());
                writer.Write("{\"id\":\"trial\",\"version\":\"1.0\"}");
            }
            string stage=Path.Combine(root,"unpack"), dest=Path.Combine(root,"installed");
            var pack=ServerPackages.Prepare(a,raw,stage);
            var files=pack.Inspect(dest,false);
            Check(files.Missing.Count==1, "尚未安装的服缺少预期文件");
            var key=Guid.NewGuid().ToString("N");
            var cache=ServerPackages.OpenWorkFolder(root,key,true);
            var attempt=ServerPackages.OpenWorkFolder(root,key,false);
            var dependency=new DownloadSpec {Path=ServerManifest.SafeFile(cache,"mods/trial.jar"), Hash=files.Missing[0].Hash};
            Directory.CreateDirectory(Path.GetDirectoryName(dependency.Path)!);
            File.Copy(ServerManifest.SafeFile(stage,"mods/trial.jar"),dependency.Path);
            ServerPackages.RemoveWorkFolder(root,key,false);
            Check(!Directory.Exists(attempt) && ServerPackages.IsDependency(root,key,dependency) &&
                ServerPackages.OpenWorkFolder(root,key,true)==cache,"拆包中断后仍能复用此任务的 Mod 下载目录");
            var held=new RequiredFile { Path="mods/trial.jar",Hash=dependency.Hash!, Download=["https://example.org/trial.jar"] };
            var backup=Path.Combine(root,"restored");
            ServerManifest.Supply(attempt,backup,[held],downloads:cache);
            Check(pack.Inspect(backup,true).Missing.Count==0 && !ServerPackages.IsDependency(root,key,
                new DownloadSpec{Path=ServerManifest.SafeFile(backup,held.Path),Hash=held.Hash}),"恢复的文件先验哈希，任务不会写入外部版本目录");
            var neighbor=ServerPackages.WorkFolder(root,key,false);
            Directory.CreateDirectory(neighbor);
            File.WriteAllText(Path.Combine(neighbor,"keep"),"personal");
            ServerPackages.RemoveWorkFolder(root,key,false);
            ServerPackages.RemoveWorkFolder(root,key,true);
            Check(!Directory.Exists(cache) && File.Exists(Path.Combine(neighbor,"keep")),"清理只移除自己创建的缓存，保留无标记目录");
            ServerManifest.Supply(stage,dest,files.Missing);
            Check(pack.Inspect(dest,true,remember:true).Missing.Count==0 && pack.Files[0].LastWrite!=0,"安装后建立可复用文件清单");
            library.SaveManifest(pack);
            Check(library.ReadManifest(pack.Revision)?.Files.Count==1,"按资源身份读取清单");
            Check(pack.Inspect(dest,false,remember:true) is {HashedFiles:0,MetadataChanged:false}, "未变动的游戏快速通过，无需读完整文件或重写清单");
            Check(pack.Inspect(dest,true,remember:true) is {HashedFiles:1,MetadataChanged:false}, "完整校验对所有项目计算文件哈希");
            var id=library.SaveManifest(pack);
            File.WriteAllText(Path.Combine(root,"PCL","Servers",id+".json"),"{");
            Check(library.ReadManifest(pack.Revision)?.Files.Count==1, "本地清单损坏时保留上次有效记录");
            var native = Path.Combine(root,"PCL-game.zip");
            static void AddText(ZipArchive zip,string path,string value) {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(value);
            }
            const string sub = "MC/.minecraft/versions/MyPack/";
            using (var zip = ZipFile.Open(native,ZipArchiveMode.Create)) {
                AddText(zip,sub+"MyPack.json","""{"id":"MyPack","inheritsFrom":"1.20.1","libraries":[{"name":"net.minecraftforge:forge:1.20.1-47.4.28"}]}""");
                AddText(zip,sub+"config/example.cfg","default");
                AddText(zip,sub+"PCL/Setup.ini","VersionArgumentIndieV2:True");
                AddText(zip,sub+"saves/Secret/data","secret");
                AddText(zip,sub+"config/test.cmd","blocked");
                using var jar = new ZipArchive(zip.CreateEntry(sub+"mods/test-old.jar").Open(),ZipArchiveMode.Create);
                AddText(jar,"META-INF/mods.toml","modLoader = \"javafml\"\n[[mods]]\nmodId=\"test_mod\"\nversion = \"1.5.2\"");
            }
            var nativeFiles = Path.Combine(root,"native");
            var prepared = ServerPackages.Prepare(c,native,nativeFiles);
            Check(prepared.Loader=="Forge" && prepared.LoaderVersion=="47.4.28" && prepared.Game=="1.20.1" &&
                prepared.Files.Single().ModId=="test_mod","本地 PCL 整合包读取实际 MC、Forge 和 Mod 标识");
            ServerPackages.InstallOverrides(prepared,nativeFiles,default);
            Check(File.Exists(Path.Combine(nativeFiles,"config/example.cfg")) && !File.Exists(Path.Combine(nativeFiles,"config/test.cmd")) &&
                !Directory.Exists(Path.Combine(nativeFiles,"saves")) && !Directory.Exists(Path.Combine(nativeFiles,"PCL")),"仅安装新包默认配置，不导入存档、启动器配置或外部程序");
            File.Move(Path.Combine(nativeFiles,"mods/test-old.jar"),Path.Combine(nativeFiles,"mods/test-new.jar"));
            Check(prepared.Inspect(nativeFiles,true) is {Missing.Count:0,Modified.Count:1,Extra.Count:0},"Forge 同一 Mod 更换文件名只提示改动，补齐时不装两份");
            var status = System.Text.Encoding.UTF8.GetBytes("""{"players":{"online":3,"max":40}}""");
            Check(ServerStatus.Decode(new byte[]{0,(byte)status.Length}.Concat(status).ToArray(),42) is {Online:3,Capacity:40,Latency:42},
                "Minecraft 服务器状态可读出人数与延时");
            bool invalidStatus=false;
            try { ServerStatus.Decode(new byte[] {0,80,12},1); } catch (InvalidDataException) { invalidStatus=true; }
            Check(invalidStatus,"不完整的游戏状态包不显示为在线");
            File.WriteAllText(Path.Combine(dest,"mods","extra.jar"),"extra");
            var trial=Path.Combine(dest,"mods","trial.jar");
            File.WriteAllText(trial,"player");
            ServerManifest.Supply(stage,dest,files.Missing);
            Check(pack.Inspect(dest,false) is {Modified.Count:1, Extra.Count:1, Missing.Count:0} && File.ReadAllText(trial)=="player","保留修改和新增文件，拒绝覆盖同名文件");
            File.Delete(trial);
            ServerManifest.Supply(stage,dest,pack.Inspect(dest,true).Missing);
            Check(pack.Inspect(dest,true) is {Modified.Count:0,Extra.Count:1,Missing.Count:0}, "只补缺失文件，不删除额外 Mod");
            using (var heldJar=File.Open(Path.Combine(dest,"mods","extra.jar"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Check(heldJar.Length==5,"无法读取的额外 Mod 在检查后立即释放，可单独替换");
            var broken=Path.Combine(root,"broken.zip");
            using (var zip=ZipFile.Open(broken,ZipArchiveMode.Create)) AddText(zip,"modpack.mrpack","invalid");
            bool rejected=false;
            var corruptRoot=Path.Combine(root,"corrupt");
            try { ServerPackages.Prepare(c,broken,corruptRoot); } catch(InvalidDataException) { rejected=true; }
            using (var inner=File.Open(Path.Combine(corruptRoot,"modpack.mrpack"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Check(rejected && inner.Length>0,"嵌套整合包损坏时可立即清理临时文件并重试");
            bool refused=false;
            try { ServerManifest.SafeFile(dest,"mods/../../bad.jar"); } catch(InvalidDataException) {refused=true;}
            Check(refused,"拒绝写出目标目录");
            string? bundles=Environment.GetEnvironmentVariable("CAUMC_TEST_PACKAGES");
            if (!string.IsNullOrEmpty(bundles)) {
                var main=ServerPackages.Prepare(a,Path.Combine(bundles,"mods.rar"),Path.Combine(root,"rar"));
                Check(main.Files.Count>0 && main.Files.Any(f=>f.Path.Contains("团队")) && main.Files.Count(f=>f.ModId=="customskinloader")==1 &&
                    main.Files.Any(f=>f.Path.EndsWith("14.27.jar")), $"真实主服包中文文件名和重名 Mod 去重，{main.Files.Count} 个生效文件");
                var full=ServerPackages.Prepare(c,Path.Combine(bundles,"game.zip"),Path.Combine(root,"full"));
                Check(full.Game=="1.20.1" && full.Loader=="Forge" && full.LoaderVersion=="47.4.28" && full.IsModrinth &&
                    full.Files.Count(f=>f.Download.Count>0)==9 && full.Files.Any(f=>f.Path.StartsWith("tacz/")) &&
                    !full.Files.Any(f=>f.Path.EndsWith(".exe") || f.Path=="options.txt"), $"真实轮换包识别内层索引及枪包，{full.Files.Count} 个受管理文件");
            }
        } finally {Directory.Delete(root,true);}
    }
}
