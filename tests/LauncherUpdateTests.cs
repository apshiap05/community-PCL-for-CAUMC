using System.Diagnostics;
using PCLCS.CAUMC;

internal static class LauncherUpdateTests {
    private static void Check(bool condition, string name) {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    private static ArticleSnapshot Article(string body) => new() { Source = LauncherUpdates.Source.AbsoluteUri,
        Nodes = ArticleParser.Parse("<div class='theme-doc-markdown'>" + body + "</div><nav><a href='x.exe'>PCL-for-CAUMC-99.0.0.exe</a></nav>", LauncherUpdates.Source) };
    public static Task Run(string exe) {
        var article = Article("<a href='old.exe'>PCL-for-CAUMC-1.2.0.exe</a><a href='random.exe'><b>PCL-for-CAUMC-1.10.0.exe</b></a>" +
            "<a href='second.exe'>PCL-for-CAUMC-1.10.0.0.exe</a><a href='beta.exe'>PCL-for-CAUMC-9.0.0-beta.exe</a>" +
            "<a href='http://example.com/unsafe.exe'>PCL-for-CAUMC-99.0.0.exe</a><a href='zip.zip'>PCL-for-CAUMC-90.0.0.exe</a>");
        var latest = LauncherUpdates.Latest(article, new Version(1, 3, 0, 0));
        Check(latest?.Version == "1.10.0.0" && latest.Url.EndsWith("random.exe"), "按数字版本选择最高正式版，同版本取首个，忽略侧栏与测试版");
        Check(LauncherUpdates.Latest(article, new Version(1, 10, 0, 0)) is null, "相同或更低版本不更新");
        Check(LauncherUpdates.VersionOf("1.3.0") == LauncherUpdates.VersionOf("1.3.0.0"), "三段四段版本号归一化");
        Check(LauncherUpdates.Display("1.3.0.1") == "1.3.0.1", "保留非零修订版本");
        string Release(string v, bool draft = false, bool preview = false, string repo = LauncherUpdates.Repository) {
            string asset = "PCL-for-CAUMC-" + v + ".exe";
            return Newtonsoft.Json.JsonConvert.SerializeObject(new {
                tag_name = "v" + v, draft, prerelease = preview, assets = new[] {
                    new { name = asset, browser_download_url = $"https://github.com/{repo}/releases/download/v{v}/{asset}", digest = "sha256:" + new string('b', 64) }
                }
            });
        }
        var releases = "[" + string.Join(",", new[] {Release("8.0.0", true), Release("7.0.0", preview:true), Release("9.0.0",repo:"other/repo"),
            Release("1.10.0"), Release("1.9.9"), Release("2.0.0-rc")}) + "]";
        var github = LauncherUpdates.GitHubRelease(releases, new Version(1,5,0,0));
        Check(github?.Version == "1.10.0.0" && github.Digest == new string('B', 64), "GitHub 跳过草稿、预发布、测试标签和其他仓库");
        Check(LauncherUpdates.Choose(latest,github) == latest && latest!.BackupUrl == github!.Url && latest.Digest == github.Digest,
            "同版官网优先，保留 GitHub 校验值与备用下载地址");
        Check(LauncherUpdates.Choose(new LauncherRelease { Version="1.5.0" },github)==github && LauncherUpdates.Choose(null,github)==github &&
              LauncherUpdates.Choose(latest,null)==latest, "任一更新源可独立工作，优先选择较高正式版");
        if (!File.Exists(exe)) throw new FileNotFoundException("请先编译主程序，再运行更新事务测试", exe);
        var version = FileVersionInfo.GetVersionInfo(exe).FileVersion!;
        LauncherUpdates.ValidateExecutable(exe, version);
        Check(true, "不执行下载文件即可核对真实启动器产品与版本");
        var root = Path.Combine(Path.GetTempPath(), "caumc-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var target = Path.Combine(root, "用户 自定义名字.exe");
            var package = Path.Combine(root, "package.exe");
            var record = Path.Combine(root, "transaction.json");
            File.Copy(exe, target); File.AppendAllText(target, "old-marker");
            var oldHash = LauncherUpdates.Hash(target);
            File.Copy(exe, package);
            var tx = new LauncherUpdateTransaction { Target = target, Package = package, Version = version, Sha256 = LauncherUpdates.Hash(package), UseVersionedFileName = true };
            tx.Save(record);
            tx.Replace(record, () => {
                Check(File.Exists(tx.Backup) && LauncherUpdates.Hash(tx.Backup) == oldHash, "新版初始化完成前保留原 EXE 备份");
                Check(!File.Exists(target) && LauncherUpdates.Hash(tx.InstalledTarget) == tx.Sha256 &&
                    Path.GetFileName(tx.InstalledTarget) == LauncherUpdates.FileName(version), "原目录按新版内部版本号命名 EXE，不留下旧文件名");
                return true;
            });
            Check(LauncherUpdateTransaction.Read(record).Status == "succeeded" && !File.Exists(tx.Backup) && !File.Exists(package), "成功初始化后删除旧 EXE 与临时包");
            File.Move(tx.InstalledTarget, target);
            File.AppendAllText(target, "rollback-old");
            oldHash = LauncherUpdates.Hash(target);
            File.Copy(exe, package);
            tx = new() { Target = target, Package = package, Version = version, Sha256 = LauncherUpdates.Hash(package), UseVersionedFileName = true };
            tx.Save(record);
            try { tx.Replace(record, () => false); throw new Exception("应回退"); } catch (IOException) { }
            Check(LauncherUpdates.Hash(target) == oldHash && !File.Exists(tx.InstalledTarget) && LauncherUpdateTransaction.Read(record).Status == "rolledback", "新版未完成初始化则恢复旧文件名、原 EXE 和错误记录");
            Check(File.Exists(package) && !File.Exists(tx.Backup), "失败回退保留可重试安装包");
            File.WriteAllText(tx.InstalledTarget, "unrelated-existing-file");
            try { tx.Replace(record, () => true); throw new Exception("应拒绝覆盖同名文件"); } catch (IOException) { }
            Check(LauncherUpdates.Hash(target) == oldHash && File.ReadAllText(tx.InstalledTarget) == "unrelated-existing-file", "新版名称已被占用时不覆盖现有文件，旧 EXE 可继续使用");
            File.Delete(tx.InstalledTarget);
            var canonical = new LauncherUpdateTransaction { Target = target, Package = package, Version = version, Sha256 = LauncherUpdates.Hash(package) }.InstalledTarget;
            Check(canonical == target, "兼容旧更新记录保留的安装路径");
            tx = new() { Target = target, Package = package, Version = version, Sha256 = LauncherUpdates.Hash(package) };
            tx.Replace(record, () => true);
            var completed = LauncherUpdateTransaction.CompleteInstalledUpdate(record, target);
            Check(!File.Exists(target) && Path.GetFileName(completed) == LauncherUpdates.FileName(version), "旧更新器安装完成后也整理为新版文件名");
            Check(LauncherUpdateTransaction.CompleteInstalledUpdate(record, completed) == completed, "重启后重复整理已成功的更新保持幂等");
            RunShortcutChecks(root, target, completed);
            File.Move(completed, target);
            oldHash = LauncherUpdates.Hash(target);
            File.Copy(exe, package);
            tx = new() { Target = target, Package = package, Version = version, Sha256 = new string('0', 64) };
            try { tx.Replace(record, () => true); throw new Exception("应拒绝变化文件"); } catch (InvalidDataException) { }
            Check(LauncherUpdates.Hash(target) == oldHash, "安装包变化时不触碰原 EXE");
            try { LauncherUpdates.ValidateExecutable(package, "99.0.0"); throw new Exception("应拒绝版本不符"); } catch (InvalidDataException) { }
            File.WriteAllText(package, "<html>download error</html>");
            try { LauncherUpdates.ValidateExecutable(package, version); throw new Exception("应拒绝网页"); } catch (InvalidDataException) { }
            Check(LauncherUpdates.Hash(target) == oldHash, "版本不符和错误网页均无法进入替换流程");
            var invalid = Article("<a href='file.exe'>PCL-for-CAUMC-999999999999999999999.0.0.exe</a><a href='next.exe'>PCL-for-CAUMC-1.4.0.exe</a>");
            Check(LauncherUpdates.Latest(invalid, new Version(1, 3, 0, 0))?.Version == "1.4.0.0", "损坏版本文字不影响其他有效链接");
        } finally { Directory.Delete(root, true); }
        return Task.CompletedTask;
    }
    private static void RunShortcutChecks(string root, string oldExecutable, string newExecutable) {
        var desktop = Path.Combine(root, "测试桌面");
        Directory.CreateDirectory(desktop);
        var oldLink = Path.Combine(desktop, Path.GetFileNameWithoutExtension(oldExecutable) + ".lnk");
        var newLink = Path.Combine(desktop, Path.GetFileNameWithoutExtension(newExecutable) + ".lnk");
        var unrelatedLink = Path.Combine(desktop, "其他启动器.lnk");
        var unrelatedTarget = Path.Combine(root, "other", Path.GetFileName(oldExecutable));
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        object Create(string file) => shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { file })!;
        void Write(string file, string target) {
            var link = Create(file);
            try {
                link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { target });
                link.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
            } finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link); }
        }
        try {
            Write(oldLink, oldExecutable); Write(unrelatedLink, unrelatedTarget); Write(newLink, unrelatedTarget);
            try { LauncherShortcuts.Update(oldExecutable, newExecutable, desktop); throw new Exception("应保留不相关的同名快捷方式"); } catch (IOException) { }
            Check(File.Exists(oldLink) && File.Exists(newLink), "新版快捷方式名称冲突时不覆盖，也不先删旧入口");
            File.Delete(newLink);
            LauncherShortcuts.Update(oldExecutable, newExecutable, desktop);
            var installed = Create(newLink);
            try {
                var target = (string)installed.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, installed, null)!;
                var working = (string)installed.GetType().InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.GetProperty, null, installed, null)!;
                Check(target == newExecutable && working == Path.GetDirectoryName(newExecutable), "桌面新版快捷方式指向正确 EXE 并保留启动目录");
            } finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(installed); }
            Check(!File.Exists(oldLink) && File.Exists(unrelatedLink), "只删除指向这份旧 EXE 的快捷方式，保留其他启动器入口");
            LauncherShortcuts.Update(oldExecutable, newExecutable, desktop);
            Check(File.Exists(newLink) && Directory.GetFiles(desktop, "*.lnk").Length == 2, "重复完成更新不产生重复桌面快捷方式");
        } finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }
}
