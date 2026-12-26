Imports PCLCS.CAUMC
Imports System.Reflection
Imports System.Windows.Media.Imaging
Imports System.Windows.Navigation

' Explicit developer-only entry point; uses its own registry namespace and working folder.
Public Module CaumcSmoke
    Public Function Run() As Integer
        Dim Results As New List(Of String)
        Try
            PathTemp = Paths.Base & "selftest-temp\"
            Directory.CreateDirectory(PathTemp & "Cache")
            CaumcInitialize()
            If Environment.GetCommandLineArgs().Contains("--caumc-task-probe") Then
                RunProcessProbe(Results)
                File.WriteAllLines(Paths.Base & "task-process-result.txt", Results, New UTF8Encoding(False))
                Return 0
            End If
            RunCredentialConfigurationTests(Results)
            If File.Exists(Paths.Base & "java-runtime-test") Then
                McFolderSelected = CaumcGameDirectory
                Dim Instance = New McInstance(CaumcGameDirectory & "versions\26.4\").Load()
                Dim Expected = CaumcGameDirectory & "runtime\java-runtime-epsilon\bin\java.exe"
                Configs.JavaList.Reset()
                Dim Selection = System.Threading.Tasks.Task.Run(Function() SelectOrDownloadJava(Instance, False))
                PumpUntilComplete(Selection)
                Dim Selected = Selection.GetAwaiter().GetResult()
                Check(Selected IsNot Nothing AndAlso Selected.Version.Major = 25 AndAlso PathUtils.IsSame(Selected.JavaExePath, Expected),
                      "26.4 无需手动导入即可选中本地 Java 25", Results)
                PumpUntilComplete(JavaUtils.RefreshListAsync())
                Check(Configs.JavaList.Get().Where(Function(Item) PathUtils.IsSame(Item.JavaExePath, Expected)).Count() = 1,
                      "刷新后本地 Java 仅保留一项", Results)
            End If
            Using Stream = System.Windows.Application.GetResourceStream(New Uri("/Plain Craft Launcher 2;component/Images/Splash.png", UriKind.Relative)).Stream
                Dim Splash = BitmapDecoder.Create(Stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames(0)
                Check(Splash.PixelWidth = 256 AndAlso Splash.PixelHeight = 256, "启动动画独立使用 256 像素图标", Results)
                Dim Pixel(3) As Byte
                Splash.CopyPixels(New Int32Rect(0, 0, 1, 1), Pixel, 4, 0)
                Check(Pixel(3) = 0, "启动动画图标保持透明背景", Results)
            End Using
            Check(Directory.Exists(CaumcGameDirectory) AndAlso CaumcGameDirectory = Paths.Base & ".minecraft\", "兼容 PCL 的标准游戏目录", Results)
            Check(Settings.Get(Of String)("LaunchFolderSelect") = "$.minecraft\", "默认目录选择", Results)
            Check(Settings.DecodeStoredValue("LoginLegacyName", Settings.EncodeLegacyStoredValue("compatibility-player")) = "compatibility-player", "可读取原版兼容 DES 格式", Results)
            Check(Settings.EncodeStoredValue("LoginLegacyName", "compatibility-player").StartsWith("dpapi:v1:"), "账号缓存保持加密并独立保存", Results)
            Settings.Set("WindowWidth", 1078)
            Check(ReadIni(Paths.Base & "PCL\Setup.ini", "WindowWidth", "") = "1078", "普通设置写入原版 PCL/Setup.ini", Results)
            Settings.Set("CaumcPclImportOffered", True)
            Check(ReadIni(Paths.Base & "PCL\CAUMC.ini", "CaumcPclImportOffered", "") = "True", "社区专属状态单独保存", Results)
            Check(Settings.Get(Of Boolean)("UiHiddenSetupUi"), "个性化页面入口永久移除", Results)
            Check(CaumcRegistryLocation("LaunchFolders", False) = "HKEY_CURRENT_USER\Software\PCL", "普通配置沿用原版 PCL 注册表位置", Results)
            Check(CaumcRegistryLocation("LoginMsJson", False) = "HKEY_CURRENT_USER\Software\PCLForCAUMC", "保留原版账号缓存，社区账号加密缓存独立读写", Results)
            Dim Cipher = CaumcProtect("non-secret-smoke-marker")
            Check(Cipher.StartsWith("dpapi:v1:") AndAlso Not Cipher.Contains("smoke-marker"), "DPAPI 加密", Results)
            Check(CaumcUnprotect(Cipher) = "non-secret-smoke-marker", "DPAPI 解密", Results)
            Settings.Set("LoginRemember", True)
            Using CaumcEnterRequestScope(CaumcApiRoot & "/authserver")
                Settings.Set("CacheAuthAccess", "site-a-test-token")
            End Using
            Using CaumcEnterRequestScope("https://example.invalid/api/yggdrasil/authserver")
                Check(Settings.Get(Of String)("CacheAuthAccess") = "", "认证站点缓存隔离", Results)
                Settings.Set("CacheAuthAccess", "site-b-test-token")
            End Using
            Using CaumcEnterRequestScope(CaumcApiRoot & "/authserver")
                Check(Settings.Get(Of String)("CacheAuthAccess") = "site-a-test-token", "切回站点恢复对应缓存", Results)
                Dim Stored As String = RegistryUtils.TryRead(CaumcRegistryPath("CacheAuthAccess"), "CacheAuthAccess", "")
                Check(Stored.StartsWith("dpapi:v1:") AndAlso Not Stored.Contains("site-a"), "注册表没有明文令牌", Results)
                Settings.Set("LoginRemember", False)
                CaumcUpdateRemember()
                Check(Not RegistryUtils.Has(CaumcRegistryPath("CacheAuthAccess"), "CacheAuthAccess"), "取消保持登录清理持久凭据", Results)
                Check(Settings.Get(Of String)("CacheAuthAccess") = "site-a-test-token", "当前会话仍然可用", Results)
                Settings.Set("CacheAuthAccess", "")
                Settings.Set("LoginRemember", True)
            End Using
            AniControlEnabled += 1
            FrmMain = New FormMain()
            FrmLaunchLeft = New PageLaunchLeft()
            Settings.Set("CaumcLoginChoice", 3)
            FrmLaunchLeft.RefreshPage(False, False)
            Check(Settings.Get(Of McLoginType)("LoginType") = McLoginType.Auth, "默认 CAU 登录", Results)
            Check(PageLoginAuth.GetLoginData().BaseUrl = CaumcApiRoot & "/authserver", "默认认证地址", Results)
            Check(McInstanceSelected Is Nothing AndAlso FrmLoginAuth.BtnLogin.IsEnabled AndAlso FrmLoginAuth.BtnLogin.Text = "登录 CAU 皮肤站", "未安装游戏时即可使用独立 CAU 登录入口", Results)
            Settings.Set("CaumcLoginChoice", 5)
            FrmLaunchLeft.RefreshPage(False, False)
            Check(Settings.Get(Of McLoginType)("LoginType") = McLoginType.Ms, "可切换微软登录", Results)
            Settings.Set("CaumcLoginChoice", 0)
            FrmLaunchLeft.RefreshPage(False, False)
            Check(Settings.Get(Of McLoginType)("LoginType") = McLoginType.Legacy, "可切换离线登录", Results)
            Settings.Set("CaumcLoginChoice", 3)
            FrmLaunchLeft.RefreshPage(False, False)
            RunLocalAuthTests(Results)
            RunLoginButtonTests(Results)
            If File.Exists(Paths.Base & "layout-tests") Then CaumcRegression.RunLayouts(Results)
            RenderLoginPreview()
            RunGuideTabTests(Results)
            RunGuideFirstClickTests(Results)
            System.Threading.Tasks.Task.Run(Sub() RunAgentMetadataTest(Results)).GetAwaiter().GetResult()
            Dim Snapshot As New ArticleSnapshot With {.Source = CaumcArticle, .CheckedAt = DateTimeOffset.Now,
                .Nodes = ArticleParser.Parse(File.ReadAllText(Paths.Base & "homepage.html"), New Uri(CaumcArticle))}
            Dim Panel As New StackPanel()
            Dim Status = CaumcHomepage.BuildPage(Panel, Snapshot)
            Status.Text = "原生首页组件预览 · 测试时网页快照"
            Dim Viewer As New ScrollViewer With {.Content = Panel, .VerticalScrollBarVisibility = ScrollBarVisibility.Disabled}
            Dim PreviewWindow As New Window With {.Content = Viewer, .Width = 850, .Height = 1600, .Left = -10000, .Top = -10000,
                .ShowActivated = False, .ShowInTaskbar = False, .WindowStyle = WindowStyle.None}
            PreviewWindow.Show()
            Viewer.Dispatcher.Invoke(Sub()
                                     End Sub, Windows.Threading.DispatcherPriority.ApplicationIdle)
            Viewer.Measure(New Size(850, 1600))
            Viewer.Arrange(New Rect(0, 0, 850, 1600))
            Viewer.UpdateLayout()
            Dim PreviewHeight = Math.Max(1, CInt(Math.Ceiling(Viewer.ActualHeight)))
            Dim Bitmap As New RenderTargetBitmap(Math.Max(1, CInt(Math.Ceiling(Viewer.ActualWidth))), PreviewHeight, 96, 96, PixelFormats.Pbgra32)
            Bitmap.Render(Viewer)
            Dim Encoder As New PngBitmapEncoder()
            Encoder.Frames.Add(BitmapFrame.Create(Bitmap))
            Using Stream = File.Create(Paths.Base & "homepage-preview.png")
                Encoder.Save(Stream)
            End Using
            PreviewWindow.Close()
            Check(True, "原生 WPF 首页渲染", Results)
            RenderAdditionalGuides(Results)
            CaumcRegression.Run(Results)
            If File.Exists(Paths.Base & "layout-tests") Then CaumcRegression.RunGlassPreviews(Results)
            RunPackDownloadTests(Results)
            RunStartupPackTests(Results)
            RunPackBindingTests(Results)
            RunTaskCenterTests(Results)
            If File.Exists(Paths.Base & "launcher-update.exe") Then RunLauncherUpdateTests(Results)
            If File.Exists(Paths.Base & "curseforge-live-tests") Then RunCurseForgeLiveTests(Results)
            Results.Add("PASS 单 EXE 内嵌依赖装载")
            RunModpackIntegration(Results)
            CaumcRegression.RunFabric(Results)
            CaumcRegression.RunOnlineModUpdate(Results)
            PrepareProcessProbe(Results)
            File.WriteAllLines(Paths.Base & "selftest-result.txt", Results, New UTF8Encoding(False))
            Return 0
        Catch ex As Exception
            Results.Add("FAIL " & ex.ToString())
            File.WriteAllLines(Paths.Base & "selftest-result.txt", Results, New UTF8Encoding(False))
            Return 1
        Finally
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree("Software\PCLForCAUMCTest", False)
        End Try
    End Function

    Private Sub PrepareProcessProbe(Results As List(Of String))
        Dim Address As New Uri(New Uri(File.ReadAllText(Paths.Base & "auth-test-url.txt")), "/task-large.bin")
        Dim Loader As New LoaderCombo(Of String)("跨进程恢复测试", {New LoaderDownload("下载测试文件", {
            New NetFile({Address.AbsoluteUri}, Paths.Base & "task-fixture\process.bin", New FileChecker With {.ActualSize = 4194304})})})
        Loader.Start() : LoaderTaskbarAdd(Loader)
        PumpUntilComplete(System.Threading.Tasks.Task.Run(Sub()
            Dim Deadline = DateTime.UtcNow.AddSeconds(15)
            While Loader.Progress < 0.02
                If DateTime.UtcNow > Deadline Then Throw New TimeoutException("跨进程样例未开始下载")
                Thread.Sleep(10)
            End While
        End Sub))
        CaumcTaskCenter.PreserveBeforeExit()
        Loader.Cancel()
        File.WriteAllText(Paths.Base & "task-process-probe.json", New JObject From {{"id", Loader.RecoveryId}, {"pid", Process.GetCurrentProcess().Id}}.ToString())
        Dim Saved = (New TaskJournal(Paths.Base & "PCL\Tasks\tasks.json")).Find(Loader.RecoveryId)
        Check(Saved.State = "interrupted" AndAlso Saved.Downloads.Count = 1, "退出前保存进行中的任务与可恢复下载进度", Results)
    End Sub

    Private Sub RunProcessProbe(Results As List(Of String))
        FrmMain = New FormMain()
        Dim Probe = JObject.Parse(File.ReadAllText(Paths.Base & "task-process-probe.json"))
        Dim Id = CStr(Probe("id"))
        Check(CInt(Probe("pid")) <> Process.GetCurrentProcess().Id, "在第二个独立 EXE 进程中验证恢复", Results)
        Dim Item = CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = Id)
        Check(Item.State = "interrupted" AndAlso Item.Progress > 0, "第二进程读取未完成任务，未自动开始下载", Results)
        CaumcTaskCenter.ResumeTask(Id)
        PumpUntilComplete(System.Threading.Tasks.Task.Run(Sub()
            Dim Deadline = DateTime.UtcNow.AddSeconds(25)
            Do
                Dim Saved = CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = Id)
                If Saved.State = "succeeded" Then Exit Do
                If Saved.State = "failed" Then Throw New IOException(Saved.Error)
                If DateTime.UtcNow > Deadline Then Throw New TimeoutException("跨进程恢复未完成")
                Thread.Sleep(20)
            Loop
        End Sub))
        Dim Data = File.ReadAllBytes(Paths.Base & "task-fixture\process.bin")
        Check(Data.Length = 4194304 AndAlso Data.All(Function(Value) Value = AscW("Q"c)), "第二进程继续下载并校验完整文件", Results)
        CaumcTaskCenter.PreserveBeforeExit()
    End Sub

    Private Sub RunCurseForgeLiveTests(Results As List(Of String))
        Dim Operation = System.Threading.Tasks.Task.Run(Sub()
            Dim Search = NetRequestByClient("https://api.curseforge.com/v1/mods/search?gameId=432&classId=6&pageSize=1", RequireJson:=True).DeserializeJson(Of JObject)()
            Check(CType(Search("data"), JArray).Count > 0, "真实 CurseForge 官方 API 搜索返回资源", Results)
            Dim Files = NetRequestByClient("https://api.curseforge.com/v1/mods/238222/files?gameVersion=1.20.1&modLoaderType=1&pageSize=1", RequireJson:=True).DeserializeJson(Of JObject)()
            Dim Entry = CType(Files("data"), JArray).First()
            Dim Version = ResourceVersion.FromPlatformJson(CType(Entry, JObject), ResourceTypes.Mod)
            Check(Version.DownloadAvailable AndAlso Version.Size > 0, "真实 CurseForge 文件元数据可用于原生下载", Results)
            Dim Download = CStr(Entry("downloadUrl"))
            If Not PCLCS.CAUMC.CurseForgeAccess.Trusted(New Uri(Download)) Then Throw New IOException("下载端点不在官方认证列表中")
            Dim Target = Paths.Base & "task-fixture\curseforge-live.jar"
            Dim Loader As New LoaderCombo(Of String)("CurseForge 官方下载验证", {New LoaderDownload("下载真实 Mod 文件", {
                New NetFile({Download}, Target, New FileChecker With {.ActualSize = Version.Size, .Hash = Version.Hash})})})
            Loader.Start() : LoaderTaskbarAdd(Loader)
            Dim Deadline = DateTime.UtcNow.AddSeconds(60)
            While Loader.State = LoadState.Loading OrElse Loader.State = LoadState.Waiting
                If DateTime.UtcNow > Deadline Then Loader.Cancel() : Throw New TimeoutException("CurseForge 文件下载验证超时")
                Thread.Sleep(30)
            End While
            If Loader.State <> LoadState.Finished Then Throw New IOException("CurseForge 下载验证失败", Loader.Error)
            Check((New FileChecker With {.ActualSize = Version.Size, .Hash = Version.Hash}).Check(Target) Is Nothing, "真实官方 CDN 认证下载通过大小与哈希校验", Results)
        End Sub)
        PumpUntilComplete(Operation)
        Operation.GetAwaiter().GetResult()
    End Sub

    Private Sub RunTaskCenterTests(Results As List(Of String))
        Dim Request As New McInstallRequest With {.NewInstanceName = "fixture-fabric", .InstanceFolder = Paths.Base & ".minecraft\versions\fixture-fabric\",
            .Components = New McComponents("1.21.1", Nothing, Nothing, Nothing, "0.17.3", Nothing, Nothing, Nothing)}
        Dim Restored = CaumcTaskCenter.ReadInstallRequest(JObject.FromObject(Request))
        Check(Restored.Components.MinecraftVersion = "1.21.1" AndAlso Restored.Components.ModLoaderVersions(ModLoaders.Fabric) = "0.17.3" AndAlso Restored.InstanceFolder = Request.InstanceFolder,
            "安装请求持久化后保留游戏目录与加载器版本", Results)
        Request.ForgeEntry = New DlForgeVersionEntry("47.4.28", Nothing, "1.20.1") With {.Category = "installer", .Hash = "test-hash"}
        Restored = CaumcTaskCenter.ReadInstallRequest(JObject.FromObject(Request))
        Check(Restored.ForgeEntry.VersionName = "47.4.28" AndAlso Restored.ForgeEntry.Category = "installer" AndAlso Restored.ForgeEntry.Hash = "test-hash", "恢复 Forge 下载元数据及校验规则", Results)
        Check(Settings.Entries("LaunchRamType").DefaultValue.ToString() = "1" AndAlso Settings.Entries("LaunchRamCustom").DefaultValue.ToString() = "21", "默认使用自定义 6 GB 内存", Results)
        Dim PackAddress As New Uri(New Uri(File.ReadAllText(Paths.Base & "auth-test-url.txt")), "/pack.zip?resource-recovery=1")
        Dim Archive = Paths.Base & ".minecraft\versions\resource-probe\原始整合包.zip"
        Dim PackTask As New TaskRecord With {.Name = "普通整合包恢复测试", .State = "interrupted", .Progress = 0.2,
            .Recipe = New JObject From {{"type", "resource-pack"}, {"archive", Archive}, {"folder", CaumcGameDirectory}, {"temporary", True}, {"sourceName", "fixture-pack.zip"}},
            .Downloads = New List(Of DownloadSpec) From {New DownloadSpec With {.Path = Archive, .Urls = {PackAddress.AbsoluteUri}, .MinSize = 22}}}
        CaumcTaskCenter.SeedForTests(PackTask)
        CaumcTaskCenter.ResumeTask(PackTask.Id)
        PumpUntilComplete(System.Threading.Tasks.Task.Run(Sub()
            Dim Deadline = DateTime.UtcNow.AddSeconds(20)
            Do
                Dim Saved = CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = PackTask.Id)
                If Saved.State = "succeeded" Then Exit Do
                If Saved.State = "failed" Then Throw New IOException(Saved.Error)
                If DateTime.UtcNow > Deadline Then Throw New TimeoutException("普通整合包恢复超时")
                Thread.Sleep(20)
            Loop
        End Sub))
        Dim InstalledPack = CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = PackTask.Id)
        Dim InstalledVersion = CStr(InstalledPack.Recipe("version"))
        Check(File.Exists(Path.Combine(InstalledVersion, "caumc-download-fixture.json")) AndAlso Not File.Exists(Archive), "普通整合包缺失 ZIP 时重新下载、完成导入并清理临时包", Results)
        Check(File.ReadAllText(Path.Combine(InstalledVersion, "PCL", "CAUMC-source.json")).Contains("fixture-pack.zip"), "安装后的版本保留整合包来源信息", Results)
        Dim Address As New Uri(New Uri(File.ReadAllText(Paths.Base & "auth-test-url.txt")), "/task-large.bin")
        Dim Target = Paths.Base & "task-fixture\download.bin"
        Dim Loader As New LoaderCombo(Of String)("任务恢复测试", {New LoaderDownload("下载测试文件", {
            New NetFile({Address.AbsoluteUri}, Target, New FileChecker With {.ActualSize = 4194304})})})
        Loader.Start() : LoaderTaskbarAdd(Loader)
        PumpUntilComplete(System.Threading.Tasks.Task.Run(Sub()
            Dim Deadline = DateTime.UtcNow.AddSeconds(15)
            While Loader.Progress < 0.03
                If DateTime.UtcNow > Deadline Then Throw New TimeoutException("测试文件未开始下载")
                Thread.Sleep(10)
            End While
        End Sub))
        CaumcTaskCenter.CheckpointNow()
        Dim Item = CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = Loader.RecoveryId)
        Check(CaumcTaskCenter.CanPause(Item), "文件下载阶段提供暂停操作", Results)
        CaumcTaskCenter.StopTask(Item.Id, True)
        PumpUntilComplete(System.Threading.Tasks.Task.Delay(350))
        Check(CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = Item.Id).State = "paused", "暂停不被原生取消回调覆盖", Results)
        CaumcTaskCenter.ResumeTask(Item.Id)
        PumpUntilComplete(System.Threading.Tasks.Task.Delay(180))
        Check(CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = Item.Id).State = "running", "当前会话继续任务时不被旧取消回调覆盖", Results)
        CaumcTaskCenter.StopTask(Item.Id, True)
        PumpUntilComplete(System.Threading.Tasks.Task.Delay(200))
        CaumcTaskCenter.ReloadForTests()
        Item = CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = Item.Id)
        Dim ReloadedJournal As New TaskJournal(Paths.Base & "PCL\Tasks\tasks.json")
        Check(Item.State = "paused" AndAlso ReloadedJournal.Find(Item.Id).Downloads.Count = 1 AndAlso Item.Progress > 0, "重建运行环境保留任务、下载路径和进度", Results)
        CaumcTaskCenter.ResumeTask(Item.Id)
        PumpUntilComplete(System.Threading.Tasks.Task.Run(Sub()
            Dim Deadline = DateTime.UtcNow.AddSeconds(25)
            Do
                Dim Saved = CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = Item.Id)
                If Saved.State = "succeeded" Then Exit Do
                If Saved.State = "failed" Then Throw New IOException(Saved.Error)
                If DateTime.UtcNow > Deadline Then Throw New TimeoutException("恢复任务未完成")
                Thread.Sleep(30)
            Loop
        End Sub))
        Check(File.ReadAllBytes(Target).All(Function(Value) Value = AscW("Q"c)) AndAlso New FileInfo(Target).Length = 4194304, "真实 HTTP 暂停后恢复生成完整一致文件", Results)
        Dim CancelTarget = Paths.Base & "task-fixture\cancel.bin"
        Dim Canceled As New LoaderCombo(Of String)("取消任务测试", {New LoaderDownload("下载测试文件", {New NetFile({Address.AbsoluteUri}, CancelTarget)})})
        Canceled.Start() : LoaderTaskbarAdd(Canceled)
        PumpUntilComplete(System.Threading.Tasks.Task.Delay(80))
        CaumcTaskCenter.StopTask(Canceled.RecoveryId, False)
        PumpUntilComplete(System.Threading.Tasks.Task.Delay(250))
        Dim Stored As New TaskJournal(Paths.Base & "PCL\Tasks\tasks.json")
        Check(Not Stored.Find(Canceled.RecoveryId).NeedsAttention AndAlso Stored.Find(Canceled.RecoveryId).State = "canceled", "主动取消任务重启后不提示恢复", Results)
        Dim Errors = 0
        Dim Presenter = CaumcTaskCenter.FailurePresenter
        Try
            CaumcTaskCenter.FailurePresenter = Sub(Entry) Errors += 1
            Dim Failure As New LoaderCombo(Of String)("失败任务测试", {New LoaderTask(Of String, Integer)("分析文件", Sub() Throw New IOException("fixture failure"))})
            LoaderTaskbarAdd(Failure) : Failure.Start()
            PumpUntilComplete(System.Threading.Tasks.Task.Delay(300))
            CaumcTaskCenter.CheckpointNow()
            PumpUntilComplete(System.Threading.Tasks.Task.Delay(100))
            Check(CaumcTaskCenter.Snapshot().Single(Function(Entry) Entry.Id = Failure.RecoveryId).Error.Contains("fixture failure") AndAlso Errors = 1, "失败原因保留且只弹出一次失败说明", Results)
        Finally
            CaumcTaskCenter.FailurePresenter = Presenter
        End Try
        Dim Page As New PageSpeedRight()
        Page.RefreshTasks()
        Check(Page.PanMain.Children.Count >= 3, "统一任务中心保留完成、取消与失败记录", Results)
        Check(FrmMain.BtnTitleTasks.Text = "任务" AndAlso FrmMain.BtnTitleTasks.Tag.ToString() = "6", "顶部任务入口与原任务管理使用同一页面编号", Results)
        If File.Exists(Paths.Base & "layout-tests") Then CaumcRegression.RunTaskCenterPreview(Results)
    End Sub

    Private Sub RunPackDownloadTests(Results As List(Of String))
        Dim Address As New Uri(New Uri(File.ReadAllText(Paths.Base & "auth-test-url.txt")), "/pack.zip?download=1")
        Dim Before = Settings.Get(Of String)("LaunchFolders")
        Dim PreviousFolder = McFolderSelected
        Dim Loader = DownloadGuidePack(Address)
        Check(Loader IsNot Nothing AndAlso Object.ReferenceEquals(Loader, DownloadGuidePack(Address)), "连续点击 ZIP 链接复用同一下载导入任务", Results)
        Dim Operation = System.Threading.Tasks.Task.Run(Sub()
            Dim Deadline = DateTime.UtcNow.AddSeconds(45)
            While Loader.State = LoadState.Loading OrElse Loader.State = LoadState.Waiting
                If DateTime.UtcNow > Deadline Then
                    Loader.Cancel()
                    Throw New TimeoutException("整合包下载导入测试超时")
                End If
                Thread.Sleep(30)
            End While
            If Loader.State <> LoadState.Finished Then Throw New IOException("内置整合包下载导入失败", Loader.Error)
        End Sub)
        Try
            PumpUntilComplete(Operation)
            Operation.GetAwaiter().GetResult()
            Dim Imported = Directory.EnumerateFiles(Paths.Base & "ImportedPacks", "caumc-download-fixture.json", SearchOption.AllDirectories).Single()
            Dim InstanceFolder = Path.GetDirectoryName(Imported)
            Check(File.ReadAllText(InstanceFolder & "\mods\fixture.jar") = "downloaded-mod-marker", "真实 HTTP 经 PCL 下载器下载后自动导入 Mod", Results)
            Check(File.ReadAllText(InstanceFolder & "\saves\fixture\level.dat") = "downloaded-world-marker", "自动导入完整保留整合包存档", Results)
            Check(Settings.Get(Of String)("LaunchFolders") <> Before AndAlso Settings.Get(Of String)("LaunchFolders").Contains("ImportedPacks"), "自动导入的游戏进入 PCL 文件夹列表", Results)
            Check(GuidePackImported(Address), "手动点击 ZIP 成功导入后也记入启动检查记录", Results)
            Settings.Entries("CaumcImportedGuidePacks").ValueCache.Clear()
            IniClearCache("CAUMC")
            Check(GuidePackImported(New Uri(Address.AbsoluteUri & "#duplicate")), "清空内存缓存后仍从磁盘识别已导入整合包，锚点不重复提醒", Results)
        Finally
            McFolderSelected = PreviousFolder
        End Try
    End Sub

    Private Sub RunStartupPackTests(Results As List(Of String))
        Dim Address As New Uri(New Uri(File.ReadAllText(Paths.Base & "auth-test-url.txt")), "/pack.zip?startup=1")
        Dim PreviousFolder = McFolderSelected
        Dim GuideHandler As New StartupGuideHandler(Address)
        Using Release As New ManualResetEventSlim(False), Http As New HttpClient(GuideHandler)
            Dim OldImport As New LoaderCombo(Of String)("旧导入等待测试", {
                New LoaderTask(Of String, Integer)("等待旧导入完成", Sub(Task) Release.Wait(Task.CreateCancellationToken()))})
            Dim Prompted As Integer = 0
            Try
                OldImport.Start("fixture")
                Dim Operation = System.Threading.Tasks.Task.Run(Async Function()
                    Await CheckGuidePacksAsync(OldImport, Http,
                        Function(Update)
                            Check(Update.FileName = "CAUMC 启动检查.zip", "启动弹窗使用下载响应中的文件名", Results)
                            Interlocked.Increment(Prompted)
                            Return System.Threading.Tasks.Task.FromResult(True)
                        End Function).ConfigureAwait(False)
                End Function)
                PumpUntilComplete(System.Threading.Tasks.Task.Delay(150))
                Check(GuideHandler.Requests = 0 AndAlso Prompted = 0, "首次旧 PCL 导入结束前不检查或弹出新整合包提示", Results)
                Release.Set()
                PumpUntilComplete(Operation)
                Operation.GetAwaiter().GetResult()
                Check(Prompted = 1 AndAlso GuidePackImported(Address), "启动检查确认导入后经过真实下载器安装成功并持久记录", Results)
                Dim Again = System.Threading.Tasks.Task.Run(Async Function()
                    Await CheckGuidePacksAsync(Nothing, Http,
                        Function(Update)
                            Throw New Exception("已导入的整合包不应再次弹窗")
                            Return System.Threading.Tasks.Task.FromResult(False)
                        End Function).ConfigureAwait(False)
                End Function)
                PumpUntilComplete(Again)
                Again.GetAwaiter().GetResult()
                Check(GuideHandler.Requests = 3 AndAlso Prompted = 1, "后续启动重新请求最新指南，成功导入的重复链接不再询问或探测", Results)
                Dim IgnoredAddress As New Uri(Address.AbsoluteUri & "&ignored=1")
                IgnoreGuidePack(IgnoredAddress)
                Settings.Entries("CaumcIgnoredGuidePacks").ValueCache.Clear()
                IniClearCache("CAUMC")
                Check(GuidePackIgnored(New Uri(IgnoredAddress.AbsoluteUri & "#same")) AndAlso Not GuidePackImported(IgnoredAddress), "不再提醒单独持久记录，不伪装为已导入", Results)
                Using IgnoredHttp As New HttpClient(New StartupGuideHandler(IgnoredAddress))
                    Dim IgnoredCheck = CheckGuidePacksAsync(Nothing, IgnoredHttp, Function(Update)
                        Throw New Exception("已忽略的整合包不应再次弹窗")
                        Return System.Threading.Tasks.Task.FromResult(False)
                    End Function)
                    PumpUntilComplete(IgnoredCheck)
                    IgnoredCheck.GetAwaiter().GetResult()
                End Using
                Check(Not GuidePackIgnored(New Uri(Address.AbsoluteUri & "&ignored=2")), "不同 ZIP 链接仍视为新整合包", Results)
                Dim ManualImport = DownloadGuidePack(IgnoredAddress, "手动导入已忽略的包.zip")
                PumpUntilComplete(System.Threading.Tasks.Task.Run(Sub() ManualImport.WaitForExit()))
                Check(ManualImport.State = LoadState.Finished AndAlso GuidePackImported(IgnoredAddress), "不再提醒后仍能手动下载并导入", Results)
            Finally
                Release.Set()
                OldImport.Cancel()
                McFolderSelected = PreviousFolder
            End Try
        End Using
    End Sub

    Private Sub RunLauncherUpdateTests(Results As List(Of String))
        Dim PreviousPrompt = CaumcLauncherUpdate.UpdatePrompt
        Dim PreviousRestart = CaumcLauncherUpdate.RestartPrompt
        Dim PreviousBusy = CaumcLauncherUpdate.Busy
        Dim PreviousHelper = CaumcLauncherUpdate.HelperStarter
        Dim PromptCount = 0, RestartCount = 0
        CaumcLauncherUpdate.ResetForTests()
        Settings.Set("CaumcReadyLauncherUpdate", "{}")
        Try
            CaumcLauncherUpdate.UpdatePrompt = Function(Release)
                PromptCount += 1
                Return 3
            End Function
            Using Http As New HttpClient(New LauncherArticleHandler())
                PumpUntilComplete(CaumcLauncherUpdate.CheckAsync(False, Http))
                Check(PromptCount = 1 AndAlso CaumcLauncherUpdate.Ignored("99.0.0"), "启动器三个按钮中的不再提醒按版本保存", Results)
                Settings.Entries("CaumcIgnoredLauncherVersions").ValueCache.Clear()
                IniClearCache("CAUMC")
                PumpUntilComplete(CaumcLauncherUpdate.CheckAsync(False, Http))
                Check(PromptCount = 1, "后续自动检查跳过已忽略版本", Results)
                CaumcLauncherUpdate.UpdatePrompt = Function(Release)
                    PromptCount += 1
                    Return 2
                End Function
                PumpUntilComplete(CaumcLauncherUpdate.CheckAsync(True, Http))
                Check(PromptCount = 2, "手动检查仍可显示已忽略版本", Results)
            End Using
            Using Http As New HttpClient(New LauncherArticleHandler With {.Fail = True})
                PumpUntilComplete(CaumcLauncherUpdate.CheckAsync(False, Http))
                Check(PromptCount = 2, "自动检查失败不弹窗，启动流程可继续", Results)
            End Using
            CaumcLauncherUpdate.Busy = Function() True
            CaumcLauncherUpdate.RestartPrompt = Function(Version)
                RestartCount += 1
                Return False
            End Function
            Dim Address As New Uri(New Uri(File.ReadAllText(Paths.Base & "auth-test-url.txt")), "/launcher-update.exe")
            Dim Loader = CaumcLauncherUpdate.StartDownload(New LauncherRelease With {.Version = "99.0.0.0", .Url = Address.AbsoluteUri})
            PumpUntilComplete(System.Threading.Tasks.Task.Run(Sub() Loader.WaitForExit()))
            CaumcTaskCenter.CheckpointNow()
            Dim Record = CaumcTaskCenter.Snapshot().Single(Function(Item) Item.Id = Loader.RecoveryId)
            Check(Record.Kind = "启动器更新" AndAlso Record.State = "succeeded", "真实 EXE 通过原生下载器下载并记入任务中心", Results)
            Dim Ready = CaumcLauncherUpdate.ReadReady()
            Check(Ready IsNot Nothing AndAlso File.Exists(CStr(Ready("archive"))), "下载完成保留已校验的 EXE 等待重启确认", Results)
            Dim RecoveryPath = Paths.Base & "PCL\Updates\" & Guid.NewGuid().ToString("N") & ".exe"
            Dim Recipe = CType(Ready.DeepClone(), JObject)
            Recipe("archive") = RecoveryPath
            Dim Interrupted As New TaskRecord With {.Id = Guid.NewGuid().ToString("N"), .Name = "恢复启动器更新测试", .State = "interrupted", .Recipe = Recipe,
                .Downloads = New List(Of DownloadSpec) From {New DownloadSpec With {.Path = RecoveryPath, .Urls = {Address.AbsoluteUri}, .MinSize = 1024}}}
            CaumcTaskCenter.SeedForTests(Interrupted)
            CaumcTaskCenter.ResumeTask(Interrupted.Id)
            PumpUntilComplete(System.Threading.Tasks.Task.Run(Async Function() As System.Threading.Tasks.Task
                For Attempt = 1 To 300
                    Dim Saved = CaumcTaskCenter.Snapshot().Single(Function(Item) Item.Id = Interrupted.Id)
                    If Saved.State = "succeeded" Then Return
                    If Saved.State = "failed" Then Throw New Exception(Saved.Error)
                    Await System.Threading.Tasks.Task.Delay(50)
                Next
                Throw New TimeoutException("恢复启动器更新超时")
            End Function))
            Check(File.Exists(RecoveryPath) AndAlso CStr(CaumcLauncherUpdate.ReadReady()("archive")) = RecoveryPath, "重启后的更新任务可从任务中心恢复并再次进入待安装状态", Results)
            CaumcLauncherUpdate.RememberGame(Process.GetCurrentProcess())
            Check(CaumcLauncherUpdate.HasRememberedGame(), "跨启动的游戏进程记录核对 PID 和创建时间", Results)
            Settings.Set("CaumcRunningMinecraft", "[]")
            CaumcLauncherUpdate.ResetForTests(True)
            CaumcLauncherUpdate.TryPromptReady()
            Check(RestartCount = 0, "游戏或任务忙碌时不弹出重启安装确认", Results)
            CaumcLauncherUpdate.Busy = Function() False
            CaumcLauncherUpdate.TryPromptReady()
            CaumcLauncherUpdate.TryPromptReady()
            Check(RestartCount = 1 AndAlso CaumcLauncherUpdate.ReadReady() IsNot Nothing, "选择稍后安装后本次不催促，并保留下载文件", Results)
            CaumcLauncherUpdate.ResetForTests(True)
            CaumcLauncherUpdate.TryPromptReady()
            Check(RestartCount = 2, "下次会话可直接确认安装，无需重新下载", Results)
            CaumcLauncherUpdate.HelperStarter = Function(Info)
                Throw New System.ComponentModel.Win32Exception(1223)
            End Function
            CaumcLauncherUpdate.RestartPrompt = Function(Version) True
            CaumcLauncherUpdate.ResetForTests(True)
            CaumcLauncherUpdate.TryPromptReady()
            Check(CaumcLauncherUpdate.ReadReady() IsNot Nothing AndAlso Not Directory.EnumerateDirectories(Paths.Base & "selftest-update-stage").Any(), "拒绝管理员授权时保留已下载更新，清理未启用的辅助程序", Results)
            Dim Dialog As New MyMsgText(New MyMsgBoxConverter With {.Title = "启动器更新", .Text = "当前版本 1.3.0，新版本 99.0.0", .Button1 = "现在更新", .Button2 = "稍后更新", .Button3 = "这个版本不再提醒", .LinkText = "查看发布页面", .LinkUrl = LauncherUpdates.Source.AbsoluteUri})
            Check(Dialog.LabCaption.Inlines.OfType(Of Documents.Hyperlink)().Count() = 1 AndAlso Dialog.Btn3.Text = "这个版本不再提醒", "更新弹窗保留三个选择和独立发布页面链接", Results)
        Finally
            CaumcLauncherUpdate.ResetForTests()
            CaumcLauncherUpdate.UpdatePrompt = PreviousPrompt
            CaumcLauncherUpdate.RestartPrompt = PreviousRestart
            CaumcLauncherUpdate.Busy = PreviousBusy
            CaumcLauncherUpdate.HelperStarter = PreviousHelper
            Settings.Set("CaumcReadyLauncherUpdate", "{}")
            Settings.Set("CaumcRunningMinecraft", "[]")
        End Try
    End Sub

    Private Class LauncherArticleHandler
        Inherits HttpMessageHandler
        Friend Fail As Boolean
        Protected Overrides Function SendAsync(Request As HttpRequestMessage, Token As CancellationToken) As System.Threading.Tasks.Task(Of HttpResponseMessage)
            Dim Response As New HttpResponseMessage(If(Fail, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK)) With {
                .Content = New StringContent("<div class='theme-doc-markdown'><a href='https://doc.caumc.cn/file.exe'>PCL-for-CAUMC-99.0.0.exe</a></div>")}
            Return System.Threading.Tasks.Task.FromResult(Response)
        End Function
    End Class

    Private Class StartupGuideHandler
        Inherits HttpMessageHandler
        Private ReadOnly Address As Uri
        Private ReadOnly Second As Uri
        Friend Requests As Integer
        Friend Sub New(Pack As Uri, Optional NextPack As Uri = Nothing)
            Address = Pack
            Second = NextPack
        End Sub
        Protected Overrides Function SendAsync(Request As HttpRequestMessage, Token As CancellationToken) As System.Threading.Tasks.Task(Of HttpResponseMessage)
            Interlocked.Increment(Requests)
            Dim Response As New HttpResponseMessage(HttpStatusCode.OK)
            If Request.Method = HttpMethod.Head Then
                Response.Content = New ByteArrayContent(New Byte() {})
                Response.Content.Headers.ContentDisposition = New System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") With {.FileNameStar = "CAUMC 启动检查.zip"}
            Else
                Response.Content = New StringContent("<div class='theme-doc-markdown'><p>模组服整合包<a href='" & Address.AbsoluteUri & "'>下载</a><a href='" & Address.AbsoluteUri & "#duplicate'>重复</a></p></div>")
                If Second IsNot Nothing Then Response.Content = New StringContent("<div class='theme-doc-markdown'><p>模组服整合包<a href='" & Address.AbsoluteUri & "'>第一个包</a><a href='" & Second.AbsoluteUri.Replace("&", "&amp;") & "'>第二个包</a></p></div>")
            End If
            Return System.Threading.Tasks.Task.FromResult(Response)
        End Function
    End Class

    Private Sub RunPackBindingTests(Results As List(Of String))
        Dim BaseUrl As New Uri(File.ReadAllText(Paths.Base & "auth-test-url.txt"))
        Dim PreviousFolder = McFolderSelected
        Dim PreviousPicker = ExistingVersionPicker
        Dim Source = Directory.EnumerateFiles(Paths.Base & "ImportedPacks", "caumc-download-fixture.json", SearchOption.AllDirectories).Single()
        Dim First = Paths.Base & "binding-fixtures\A\.minecraft\versions\caumc-download-fixture"
        Dim Second = Paths.Base & "binding-fixtures\B\.minecraft\versions\caumc-download-fixture"
        For Each Candidate In {First, Second}
            Directory.CreateDirectory(Candidate & "\mods")
            Directory.CreateDirectory(Candidate & "\PCL")
            Directory.CreateDirectory(Candidate & "\saves\my-world")
            File.Copy(Source, Candidate & "\caumc-download-fixture.json")
            File.Copy(Path.ChangeExtension(Source, ".jar"), Candidate & "\caumc-download-fixture.jar")
            File.WriteAllText(Candidate & "\mods\fixture.jar", "downloaded-mod-marker")
            File.WriteAllText(Candidate & "\PCL\Setup.ini", "VersionArgumentIndieV2:True" & vbCrLf)
            File.WriteAllText(Candidate & "\options.txt", "player-personal-options")
            File.WriteAllText(Candidate & "\saves\my-world\level.dat", "player-world")
            CaumcRegisterGameFolder(Directory.GetParent(Directory.GetParent(Candidate).FullName).FullName, "关联测试")
        Next
        Dim Before = Directory.GetDirectories(Paths.Base & "ImportedPacks").Length
        Dim Choices As Integer = 0
        Try
            ExistingVersionPicker = Function(Candidates)
                                        Check(Candidates.Contains(First) AndAlso Candidates.Contains(Second), "多个已有目录中找到同名、同 Mod 内容的版本", Results)
                                        Choices += 1
                                        Return Second
                                    End Function
            Dim Linked As New Uri(BaseUrl, "/pack.zip?association=first")
            WaitGuidePack(DownloadGuidePack(Linked), LoadState.Finished)
            Check(Choices = 1 AndAlso Directory.GetDirectories(Paths.Base & "ImportedPacks").Length = Before, "多个匹配项选择后复用已有版本，不再次解压安装", Results)
            Settings.Entries("CaumcGuidePackBindings").ValueCache.Clear()
            Settings.Entries("CaumcGuidePackChoices").ValueCache.Clear()
            IniClearCache("CAUMC")
            Dim Renamed As New Uri(BaseUrl, "/pack.zip?association=renamed")
            WaitGuidePack(DownloadGuidePack(Renamed), LoadState.Finished)
            Check(Choices = 1 AndAlso GuidePackImported(Renamed), "清空内存后记住关联，同一版本和 Mod 内容无需重复选择", Results)

            Dim Leading As New Uri(BaseUrl, "/pack.zip?batch=first")
            Dim Updated As New Uri(BaseUrl, "/pack.zip?mismatch=1&batch=second")
            Using Http As New HttpClient(New StartupGuideHandler(Leading, Updated))
                Dim Operation = System.Threading.Tasks.Task.Run(Async Function()
                    Await CheckGuidePacksAsync(Nothing, Http, Function(Update) System.Threading.Tasks.Task.FromResult(True)).ConfigureAwait(False)
                End Function)
                PumpUntilComplete(Operation)
                Operation.GetAwaiter().GetResult()
            End Using
            Check(PathUtils.IsSame(McFolderSelected, Directory.GetParent(Directory.GetParent(Second).FullName).FullName) AndAlso
                ReadIni(McFolderSelected & "PCL.ini", "Version") = "caumc-download-fixture", "两包成功后回到网页最靠前的包，不停在最后安装的包", Results)
            Check(Directory.GetDirectories(Paths.Base & "ImportedPacks").Length = Before + 1 AndAlso GuidePackImported(Updated), "同名版本 Mod 内容不同则独立安装新包，旧版全部保留", Results)
            Check({First, Second}.All(Function(Candidate) File.ReadAllText(Candidate & "\options.txt") = "player-personal-options" AndAlso
                File.ReadAllText(Candidate & "\saves\my-world\level.dat") = "player-world" AndAlso
                File.ReadAllText(Candidate & "\mods\fixture.jar") = "downloaded-mod-marker"), "关联和独立安装均不修改旧版个人设置、存档或 Mod", Results)
            SelectGuidePack(Updated)
            Dim NewVersion = McFolderSelected & "versions\caumc-download-fixture\"
            Check(File.ReadAllText(NewVersion & "mods\fixture.jar") = "updated-mod-marker" AndAlso Not File.Exists(NewVersion & "options.txt"), "新版使用包内 Mod 和原始配置，不迁移旧版个人内容", Results)
            Dim Json = Second & "\caumc-download-fixture.json"
            File.Move(Json, Json & ".temporarily-missing")
            Try
                Check(Not GuidePackImported(Linked), "关联版本被删除或移走时不继续误判为已安装", Results)
            Finally
                File.Move(Json & ".temporarily-missing", Json)
            End Try
            Dim SavedBindings = Settings.Get(Of String)("CaumcGuidePackBindings")
            Dim SavedChoices = Settings.Get(Of String)("CaumcGuidePackChoices")
            Try
                Settings.Set("CaumcGuidePackBindings", "{}")
                Settings.Set("CaumcGuidePackChoices", "{}")
                ExistingVersionPicker = Function(Candidates) Nothing
                Dim Canceled As New Uri(BaseUrl, "/pack.zip?association=canceled")
                WaitGuidePack(DownloadGuidePack(Canceled), LoadState.Canceled)
                Check(Not GuidePackImported(Canceled) AndAlso Directory.GetDirectories(Paths.Base & "ImportedPacks").Length = Before + 1,
                    "取消多个版本的选择后不安装、不记录成功，下次可重试", Results)
            Finally
                Settings.Set("CaumcGuidePackBindings", SavedBindings)
                Settings.Set("CaumcGuidePackChoices", SavedChoices)
            End Try
        Finally
            ExistingVersionPicker = PreviousPicker
            McFolderSelected = PreviousFolder
        End Try
    End Sub

    Private Sub WaitGuidePack(Loader As LoaderCombo(Of String), Expected As LoadState)
        Dim Operation = System.Threading.Tasks.Task.Run(Sub()
            Dim Deadline = DateTime.UtcNow.AddSeconds(45)
            While Loader.State = LoadState.Loading OrElse Loader.State = LoadState.Waiting
                If DateTime.UtcNow > Deadline Then Loader.Cancel() : Throw New TimeoutException("关联导入测试超时")
                Thread.Sleep(20)
            End While
            If Loader.State <> Expected Then Throw New IOException("关联导入状态错误：" & Loader.State.ToString(), Loader.Error)
        End Sub)
        PumpUntilComplete(Operation)
        Operation.GetAwaiter().GetResult()
    End Sub

    Private Sub Check(Condition As Boolean, Name As String, Results As List(Of String))
        If Not Condition Then Throw New Exception(Name)
        Results.Add("PASS " & Name)
    End Sub

    Private Sub RunCredentialConfigurationTests(Results As List(Of String))
        Dim RegistrationError = "{""path"":""/authentication/login_with_xbox"",""errorMessage"":""Invalid app registration, see https://aka.ms/AppRegInfo for more information""}"
        Check(CaumcMinecraftForbiddenMessage(RegistrationError).Contains("需要完成应用许可审核") AndAlso
              Not CaumcMinecraftForbiddenMessage(RegistrationError).Contains("当前 IP 的登录尝试异常"), "真实 Minecraft 注册拒绝响应不再误报 IP 异常", Results)
        Check(CaumcMinecraftForbiddenMessage(RegistrationError.Replace("Invalid app registration", "INVALID APP REGISTRATION")).Contains("需要完成应用许可审核"), "应用注册拒绝识别不区分大小写", Results)
        For Each Response In {Nothing, "", "<html>gateway marker</html>", "{""errorMessage"":""Unknown marker""}", "{""errorMessage"":42}"}
            Dim Message = CaumcMinecraftForbiddenMessage(Response)
            Check(Message.Contains("暂时无法确定原因") AndAlso Not Message.Contains("marker") AndAlso
                  Not Message.Contains("需要完成应用许可审核"), "未知或无效 403 正文保留不确定性且不回显正文：" & If(Response, "null"), Results)
        Next
        Dim RuntimeId = Environment.GetEnvironmentVariable("PCL_MS_CLIENT_ID")
        Dim PreviousModSource = Settings.Get(Of Integer)("ToolDownloadMod")
        Dim RuntimeCf = Environment.GetEnvironmentVariable("PCL_CF_API_KEY")
        Try
            Check(OAuthClientId = CaumcResolveMicrosoftClientId(), "微软登录实际采用当前构建配置", Results)
            Dim ExpectedFile = Paths.Base & "expected-ms-client-id.txt"
            If File.Exists(ExpectedFile) Then Check(OAuthClientId = File.ReadAllText(ExpectedFile), "单 EXE 的微软 Client ID 与构建预期一致", Results)
            Dim BuiltIn = Assembly.GetExecutingAssembly().GetCustomAttributes(GetType(AssemblyMetadataAttribute), False).
                Cast(Of AssemblyMetadataAttribute)().Single(Function(Item) Item.Key = "CAUMC.MicrosoftClientId").Value
            Environment.SetEnvironmentVariable("PCL_MS_CLIENT_ID", Nothing)
            Check(CaumcResolveMicrosoftClientId() = BuiltIn, "无环境覆盖时读取 EXE 内的公开 Client ID", Results)
            Environment.SetEnvironmentVariable("PCL_MS_CLIENT_ID", " ")
            Check(CaumcResolveMicrosoftClientId() = BuiltIn, "空白环境配置不遮盖内置 Client ID", Results)
            Environment.SetEnvironmentVariable("PCL_MS_CLIENT_ID", "  11111111-2222-4333-8444-555555555555  ")
            Check(CaumcResolveMicrosoftClientId() = "11111111-2222-4333-8444-555555555555", "运行时微软 Client ID 优先且去除首尾空白", Results)

            If File.Exists(Paths.Base & "curseforge-live-tests") Then Check(CaumcHasCurseForgeKey(), "构建包含可用的 CurseForge 项目凭据", Results)
            Environment.SetEnvironmentVariable("PCL_CF_API_KEY", "fixture-api-key-not-a-real-credential")
            For Each Address In {"https://api.curseforge.com/v1/mods", "https://edge.forgecdn.net/files/test.jar", "https://mediafilez.forgecdn.net/files/test.jar"}
                Using Request As New HttpRequestMessage(HttpMethod.Get, Address)
                    SecretHeadersSign(Address, Request)
                    Check(Request.Headers.Contains("x-api-key"), "官方 API 和 CDN 请求携带凭据：" & Address, Results)
                End Using
            Next
            For Each Address In {"http://api.curseforge.com/v1/mods", "https://api.curseforge.com:8443/v1/mods", "https://user@api.curseforge.com/v1/mods",
                                 "https://mod.mcimirror.top/curseforge/v1/mods", "https://api.modrinth.com/v2/search", "https://api.curseforge.com.example.invalid/v1/mods"}
                Using Request As New HttpRequestMessage(HttpMethod.Get, Address)
                    SecretHeadersSign(Address, Request)
                    Check(Not Request.Headers.Contains("x-api-key"), "镜像、其他来源和非标准端点不携带项目凭据：" & Address, Results)
                End Using
            Next
            For Each Preference In {0, 1, 2}
                Settings.Set("ToolDownloadMod", Preference)
                Dim Sources = DlModRequestSources("https://api.curseforge.com/v1/mods/search?searchFilter=a%20b&gameId=432")
                Check(Sources.Any(Function(Source) Source.Url.StartsWith("https://api.curseforge.com/")) AndAlso Sources.Any(Function(Source) Source.Url.StartsWith("https://mod.mcimirror.top/")),
                    "下载源偏好保留官方与镜像回退：" & Preference, Results)
            Next
        Finally
            Environment.SetEnvironmentVariable("PCL_MS_CLIENT_ID", RuntimeId)
            Environment.SetEnvironmentVariable("PCL_CF_API_KEY", RuntimeCf)
            Settings.Set("ToolDownloadMod", PreviousModSource)
        End Try
    End Sub

    Private Sub RunModpackIntegration(Results As List(Of String))
        Dim Pack = Paths.Base & "modpack-under-test.zip"
        If Not File.Exists(Pack) Then Return
        McFolderSelected = CaumcGameDirectory
        Dim Import = System.Threading.Tasks.Task.Run(
            Sub()
                Dim Loader = ModpackInstall(Pack, "CAUMC-integration-test")
                Dim Deadline = DateTime.UtcNow.AddMinutes(20)
                While Loader.State = LoadState.Loading OrElse Loader.State = LoadState.Waiting
                    File.WriteAllText(Paths.Base & "modpack-progress.txt", Loader.Name & " " & Loader.Progress.ToString("P1"))
                    If DateTime.UtcNow > Deadline Then
                        Loader.Cancel()
                        Throw New TimeoutException("整合包集成测试超过 20 分钟")
                    End If
                    Thread.Sleep(500)
                End While
                If Loader.State <> LoadState.Finished Then Throw New Exception("整合包安装未完成：" & Loader.State.ToString(), Loader.Error)
                Dim Instance = New McInstance(CaumcGameDirectory & "versions\CAUMC-integration-test\").Load()
                Check(Instance.Version.VanillaName = "1.20.1", "真实整合包识别 Minecraft 1.20.1", Results)
                Check(Instance.Version.ModLoaderVersions.ContainsKey(ModLoaders.Forge) AndAlso Instance.Version.ModLoaderVersions(ModLoaders.Forge) = "47.4.28", "真实整合包识别 Forge 47.4.28", Results)
                Check(Directory.EnumerateFiles(Instance.PathIndie & "mods", "*.jar").Any(), "真实整合包 Mod 文件导入", Results)
                Check(File.Exists(Instance.PathIndie & "options.txt") AndAlso File.Exists(Instance.PathIndie & "servers.dat"), "保留整合包选项与服务器列表", Results)
                Check(Not File.Exists(Paths.Base & "Plain Craft Launcher.exe"), "没有释放或运行整合包附带启动器", Results)
            End Sub)
        PumpUntilComplete(Import)
        Import.GetAwaiter().GetResult()
        If File.Exists(Paths.Base & "launch-offline-test") Then RunOfflineLaunch(Results)
    End Sub

    Private Sub RunLoginButtonTests(Results As List(Of String))
        Dim UrlFile = Paths.Base & "auth-test-url.txt"
        If Not File.Exists(UrlFile) Then Return
        McFolderSelected = CaumcGameDirectory
        Dim Folder = CaumcGameDirectory & "versions\login-ui-test\"
        Directory.CreateDirectory(Folder)
        File.WriteAllText(Folder & "login-ui-test.json", "{""id"":""login-ui-test"",""type"":""release"",""libraries"":[]}")
        Dim Instance As New McInstance(Folder)
        Settings.Set("VersionServerLogin", 4, Instance)
        Settings.Set("VersionServerAuthServer", File.ReadAllText(UrlFile).Trim(), Instance)
        McInstanceSelected = Instance
        FrmLaunchLeft.RefreshPage(False, False)
        FrmLoginAuth.Reload(False)
        Dim Page = FrmLoginAuth
        Page.ComboName.ApplyTemplate()
        Page.ComboName.Text = "local-test"
        Page.TextPass.Password = "local-test-password"
        Dim Login = Page.LoginAsync()
        PumpUntilComplete(Login)
        Login.GetAwaiter().GetResult()
        Check(Settings.Get(Of String)("CacheAuthAccess") = "refreshed-local-token" AndAlso FrmLoginAuthSkin.TextName.Text = "LocalPlayer", "独立登录成功后显示角色信息", Results)
        CaumcLogout()
        FrmLaunchLeft.RefreshPage(False, False)
        Page.ComboName.Text = "wrong-password"
        Page.TextPass.Password = "local-test-password"
        Login = Page.LoginAsync()
        PumpUntilComplete(Login)
        Login.GetAwaiter().GetResult()
        Check(Page.TextStatus.Text.Contains("登录失败") AndAlso Page.ComboName.IsEnabled AndAlso Settings.Get(Of String)("CacheAuthAccess") = "", "独立登录失败显示错误并恢复输入", Results)
        Page.ComboName.Text = "delayed"
        Page.TextPass.Password = "local-test-password"
        Login = Page.LoginAsync()
        Check(Not McLaunchStart(), "独立验证中不会并发启动游戏", Results)
        Dim CancelTimer As New Windows.Threading.DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(100)}
        AddHandler CancelTimer.Tick, Sub()
                                         CancelTimer.Stop()
                                         Dim Cancel = Page.LoginAsync()
                                     End Sub
        CancelTimer.Start()
        PumpUntilComplete(Login)
        Login.GetAwaiter().GetResult()
        CancelTimer.Stop()
        Check(Not Page.IsLoginPending AndAlso Page.TextStatus.Text.Contains("取消") AndAlso Settings.Get(Of String)("CacheAuthAccess") = "", "独立登录支持取消且不保存晚到凭据", Results)
        McInstanceSelected = Nothing
        FrmLaunchLeft.RefreshPage(False, False)
        FrmLoginAuth.Reload(False)
        Check(McLaunchProcess Is Nothing, "独立登录测试没有启动游戏", Results)
    End Sub

    Private Sub RenderLoginPreview()
        Dim Panel As New StackPanel With {.Background = Brushes.White}
        Panel.Children.Add(New TextBlock With {.Text = "登录入口组件预览 · 启动首页左侧 CAU", .FontWeight = FontWeights.Bold, .Margin = New Thickness(0, 0, 0, 18)})
        Dim Page As New PageLoginAuth()
        Page.Reload(False)
        Panel.Children.Add(Page)
        Dim Frame As New Border With {.Background = Brushes.White, .Padding = New Thickness(20), .Child = Panel}
        Dim Window As New Window With {.Content = Frame, .Width = 340, .Height = 280, .Left = -10000, .Top = -10000,
            .ShowActivated = False, .ShowInTaskbar = False, .WindowStyle = WindowStyle.None, .Background = Brushes.White}
        Window.Show()
        Window.UpdateLayout()
        Dim Bitmap As New RenderTargetBitmap(Math.Max(1, CInt(Math.Ceiling(Frame.ActualWidth))), Math.Max(1, CInt(Math.Ceiling(Frame.ActualHeight))), 96, 96, PixelFormats.Pbgra32)
        Bitmap.Render(Frame)
        Dim Encoder As New PngBitmapEncoder()
        Encoder.Frames.Add(BitmapFrame.Create(Bitmap))
        Using Stream = File.Create(Paths.Base & "login-preview.png")
            Encoder.Save(Stream)
        End Using
        Window.Close()
    End Sub

    Private Sub RunGuideTabTests(Results As List(Of String))
        Dim Panel As New StackPanel()
        Dim Handler As New GuideTestHandler()
        Using Http As New HttpClient(Handler)
            Dim Load = CaumcHomepage.SelectGuide(Panel, 2, Http)
            PumpUntilComplete(Load)
            Load.GetAwaiter().GetResult()
            Dim Tabs = GuideTabs(Panel)
            Check(Tabs.Select(Function(Item) Item.Text).SequenceEqual({"主服务器指南", "模组服指南", "皮肤站指南"}) AndAlso CInt(Tabs.Single(Function(Item) Item.ColorType = MyButton.ColorState.Highlight).Tag) = 2, "三个原生指南选项卡及默认选中状态", Results)
            Dim OriginalSources As New Dictionary(Of Integer, String) From {{2, GuideOriginalSource(Panel)}}
            Tabs(1).RaiseEvent(New MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) With {.RoutedEvent = UIElement.MouseLeftButtonDownEvent})
            Tabs(1).RaiseEvent(New MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) With {.RoutedEvent = UIElement.MouseLeftButtonUpEvent})
            Load = CaumcHomepage.CurrentLoad
            PumpUntilComplete(Load)
            Load.GetAwaiter().GetResult()
            Check(GuideText(Panel).Contains("article-5") AndAlso SelectedGuide(Panel) = 5, "点击原生选项卡切换模组服正文", Results)
            OriginalSources(5) = GuideOriginalSource(Panel)
            Dim Navigation = ClickGuideLink(Panel, 6)
            Load = CaumcHomepage.CurrentLoad
            PumpUntilComplete(Load)
            Load.GetAwaiter().GetResult()
            Check(Navigation.Handled AndAlso GuideText(Panel).Contains("article-6") AndAlso SelectedGuide(Panel) = 6, "正文超链接直接切换皮肤站指南", Results)
            OriginalSources(6) = GuideOriginalSource(Panel)
            Navigation = ClickGuideLink(Panel, 2)
            Load = CaumcHomepage.CurrentLoad
            PumpUntilComplete(Load)
            Load.GetAwaiter().GetResult()
            Check(Navigation.Handled AndAlso GuideText(Panel).Contains("article-2") AndAlso SelectedGuide(Panel) = 2, "正文超链接可切回主服务器指南", Results)
            Check(GuideCatalog.All.All(Function(Guide) OriginalSources(Guide.PostId) = Guide.Source.AbsoluteUri), "每个选项卡保留各自的浏览器原文入口", Results)
            Handler.HoldMods = True
            Dim Slow = CaumcHomepage.SelectGuide(Panel, 5, Http)
            PumpUntilComplete(Handler.HeldStarted.Task)
            Load = CaumcHomepage.SelectGuide(Panel, 6, Http)
            PumpUntilComplete(Load)
            Load.GetAwaiter().GetResult()
            Handler.ReleaseHeld.TrySetResult(True)
            PumpUntilComplete(Slow)
            Slow.GetAwaiter().GetResult()
            Check(SelectedGuide(Panel) = 6 AndAlso GuideText(Panel).Contains("article-6"), "快速切换时旧请求不会覆盖当前指南", Results)
            Handler.FailMods = True
            Load = CaumcHomepage.SelectGuide(Panel, 5, Http)
            PumpUntilComplete(Load)
            Load.GetAwaiter().GetResult()
            Check(SelectedGuide(Panel) = 5 AndAlso GuideText(Panel).Contains("article-5") AndAlso GuideBody(Panel).Children.OfType(Of TextBlock).Any(Function(Item) Item.Text.Contains("刷新失败")), "指南请求失败时显示该页缓存与错误提示", Results)
        End Using
    End Sub

    Private Sub RunGuideFirstClickTests(Results As List(Of String))
        Dim Panel As New StackPanel()
        Dim Viewer As New MyScrollViewer With {.Content = Panel, .VerticalScrollBarVisibility = ScrollBarVisibility.Auto}
        Dim Window As New Window With {.Content = Viewer, .Width = 850, .Height = 600, .Left = -10000, .Top = -10000,
            .ShowActivated = False, .ShowInTaskbar = False, .WindowStyle = WindowStyle.None}
        Dim Handler As New GuideTestHandler With {.LongArticle = True}
        Using Http As New HttpClient(Handler)
            Try
                Dim Load = CaumcHomepage.SelectGuide(Panel, 2, Http)
                PumpUntilComplete(Load)
                Load.GetAwaiter().GetResult()
                Window.Show()
                For Each Destination In {5, 6, 2}
                    Window.UpdateLayout()
                    Viewer.ScrollToEnd()
                    DrainGuideLayout(Viewer)
                    Dim Reader = GuideBody(Panel).Children.OfType(Of RichTextBox).Single()
                    Dim Link = Reader.Document.Blocks.OfType(Of System.Windows.Documents.Paragraph).
                        SelectMany(Function(Item) Item.Inlines.OfType(Of System.Windows.Documents.Hyperlink)).
                        First(Function(Item) Item.NavigateUri = GuideCatalog.ForPost(Destination).Source)
                    Dim Before = Viewer.VerticalOffset
                    Dim Rect = Link.ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward)
                    Dim ScreenBefore = Reader.TranslatePoint(New Point(Rect.X, Rect.Y), Viewer)
                    Check(Before > 500 AndAlso ScreenBefore.Y >= 0 AndAlso ScreenBefore.Y < Viewer.ActualHeight,
                        "首次点击回归场景已滚动到正文底部：" & Destination, Results)
                    ' Run Hyperlink's real mouse-down/focus handler, rather than skipping to RequestNavigate.
                    Link.RaiseEvent(New MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) With {.RoutedEvent = UIElement.MouseLeftButtonDownEvent})
                    DrainGuideLayout(Viewer)
                    Rect = Link.ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward)
                    Dim ScreenAfter = Reader.TranslatePoint(New Point(Rect.X, Rect.Y), Viewer)
                    Check(Link.IsKeyboardFocused AndAlso Math.Abs(Viewer.VerticalOffset - Before) < 1 AndAlso Math.Abs(ScreenAfter.Y - ScreenBefore.Y) < 1,
                        "首次按下正文链接获得焦点且不跳回顶部：" & Destination & "，滚动 " & Before.ToString("F1") & " → " & Viewer.VerticalOffset.ToString("F1"), Results)
                    ' Activate once via WPF's hyperlink invocation; no synthetic RequestNavigate event.
                    Dim Peer As New System.Windows.Automation.Peers.HyperlinkAutomationPeer(Link)
                    Dim Pattern = Peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                    Pattern.GetType().GetInterfaces().Single(Function(Item) Item.FullName = "System.Windows.Automation.Provider.IInvokeProvider").GetMethod("Invoke").Invoke(Pattern, Nothing)
                    DrainGuideLayout(Viewer)
                    Load = CaumcHomepage.CurrentLoad
                    PumpUntilComplete(Load)
                    Load.GetAwaiter().GetResult()
                    DrainGuideLayout(Viewer)
                    Check(SelectedGuide(Panel) = Destination AndAlso GuideText(Panel).Contains("article-" & Destination) AndAlso Viewer.VerticalOffset < 1,
                        "一次激活正文链接切换目标指南并回到目标页顶部：" & Destination, Results)
                Next
                ' Keyboard focus should still reveal a link outside the viewport.
                Viewer.ScrollToTop()
                DrainGuideLayout(Viewer)
                Dim BottomLink = GuideBody(Panel).Children.OfType(Of RichTextBox).Single().Document.Blocks.
                    OfType(Of System.Windows.Documents.Paragraph).SelectMany(Function(Item) Item.Inlines.OfType(Of System.Windows.Documents.Hyperlink)).First()
                BottomLink.Focus()
                DrainGuideLayout(Viewer)
                Check(Viewer.VerticalOffset > 500, "键盘聚焦屏外正文链接仍会滚动到链接位置", Results)
            Finally
                Window.Close()
            End Try
        End Using
    End Sub

    Private Sub DrainGuideLayout(Viewer As FrameworkElement)
        Viewer.Dispatcher.Invoke(Sub()
                                 End Sub, Windows.Threading.DispatcherPriority.ApplicationIdle)
        Viewer.UpdateLayout()
    End Sub

    Private Sub RenderAdditionalGuides(Results As List(Of String))
        Dim WasDismissed = Settings.Get(Of Boolean)("CaumcGuideDismissed")
        Settings.Set("CaumcGuideDismissed", True)
        For Each Guide In GuideCatalog.All.Where(Function(Item) Item.PostId <> 2)
            Dim Fixture = Paths.Base & If(Guide.PostId = 5, "guide-mods.html", "guide-skin.html")
            Dim Snapshot As New ArticleSnapshot With {.Source = Guide.Source.AbsoluteUri, .CheckedAt = DateTimeOffset.Now,
                .Nodes = ArticleParser.Parse(File.ReadAllText(Fixture), Guide.Source)}
            Dim Panel As New StackPanel()
            CaumcHomepage.BuildPage(Panel, Snapshot, Guide.PostId).Text = "原生指南组件预览 · 测试时网页快照"
            Dim Viewer As New ScrollViewer With {.Content = Panel, .Background = Brushes.White, .VerticalScrollBarVisibility = ScrollBarVisibility.Disabled}
            Dim Window As New Window With {.Content = Viewer, .Width = 850, .Height = 1600, .Left = -10000, .Top = -10000,
                .ShowActivated = False, .ShowInTaskbar = False, .WindowStyle = WindowStyle.None}
            Window.Show()
            Viewer.Dispatcher.Invoke(Sub()
                                     End Sub, Windows.Threading.DispatcherPriority.ApplicationIdle)
            Viewer.Measure(New Size(850, 1600))
            Viewer.Arrange(New Rect(0, 0, 850, 1600))
            Viewer.UpdateLayout()
            Dim Bitmap As New RenderTargetBitmap(Math.Max(1, CInt(Math.Ceiling(Viewer.ActualWidth))), Math.Max(1, CInt(Math.Ceiling(Viewer.ActualHeight))), 96, 96, PixelFormats.Pbgra32)
            Bitmap.Render(Viewer)
            Dim Encoder As New PngBitmapEncoder()
            Encoder.Frames.Add(BitmapFrame.Create(Bitmap))
            Using Stream = File.Create(Paths.Base & "guide-" & Guide.PostId & "-preview.png")
                Encoder.Save(Stream)
            End Using
            Window.Close()
            Check(True, "真实指南原生渲染：" & Guide.Title, Results)
        Next
        Settings.Set("CaumcGuideDismissed", WasDismissed)
    End Sub

    Private Function GuideTabs(Panel As StackPanel) As List(Of MyButton)
        Return Panel.Children.OfType(Of Grid).Single(Function(Item) Item.Name = "CaumcGuideTabs").Children.OfType(Of MyButton).ToList()
    End Function

    Private Function SelectedGuide(Panel As StackPanel) As Integer
        Return CInt(GuideTabs(Panel).Single(Function(Item) Item.ColorType = MyButton.ColorState.Highlight).Tag)
    End Function

    Private Function GuideBody(Panel As StackPanel) As StackPanel
        Return Panel.Children.OfType(Of MyCard).Last().Children.OfType(Of StackPanel).Single()
    End Function

    Private Function GuideText(Panel As StackPanel) As String
        Dim Reader = GuideBody(Panel).Children.OfType(Of RichTextBox).Single()
        Return New System.Windows.Documents.TextRange(Reader.Document.ContentStart, Reader.Document.ContentEnd).Text
    End Function

    Private Function GuideOriginalSource(Panel As StackPanel) As String
        Return CStr(Panel.Children.OfType(Of Grid).Single(Function(Item) Item.Name = "CaumcGuideActions").Children.OfType(Of WrapPanel)().SelectMany(Function(Item) Item.Children.OfType(Of MyButton)()).Single(Function(Item) Item.Text = "浏览器查看原文").Tag)
    End Function

    Private Function ClickGuideLink(Panel As StackPanel, PostId As Integer) As RequestNavigateEventArgs
        Dim Reader = GuideBody(Panel).Children.OfType(Of RichTextBox).Single()
        Dim Link = Reader.Document.Blocks.OfType(Of System.Windows.Documents.Paragraph).SelectMany(Function(Item) Item.Inlines.OfType(Of System.Windows.Documents.Hyperlink)).First(Function(Item) Item.NavigateUri = GuideCatalog.ForPost(PostId).Source)
        Dim Args As New RequestNavigateEventArgs(Link.NavigateUri, "") With {.RoutedEvent = System.Windows.Documents.Hyperlink.RequestNavigateEvent}
        Link.RaiseEvent(Args)
        Return Args
    End Function

    Private Class GuideTestHandler
        Inherits HttpMessageHandler
        Friend HoldMods As Boolean
        Friend FailMods As Boolean
        Friend LongArticle As Boolean
        Friend ReadOnly HeldStarted As New System.Threading.Tasks.TaskCompletionSource(Of Boolean)()
        Friend ReadOnly ReleaseHeld As New System.Threading.Tasks.TaskCompletionSource(Of Boolean)()
        Protected Overrides Async Function SendAsync(Request As HttpRequestMessage, CancellationToken As System.Threading.CancellationToken) As System.Threading.Tasks.Task(Of HttpResponseMessage)
            Dim Id = GuideCatalog.ResolvePostId(Request.RequestUri.AbsoluteUri, ArticleClient.Source).Value
            If Id = 5 AndAlso HoldMods Then
                HoldMods = False
                HeldStarted.TrySetResult(True)
                Await ReleaseHeld.Task.ConfigureAwait(False)
            End If
            If Id = 5 AndAlso FailMods Then Return New HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            Dim Padding = If(LongArticle, String.Concat(Enumerable.Range(1, 60).Select(Function(Index) "<p>Guide paragraph " & Index & "</p>")), "")
            Return New HttpResponseMessage(HttpStatusCode.OK) With {.Content = New StringContent("<div class='theme-doc-markdown'><h1>article-" & Id & "</h1>" & Padding & "<p><a href='?post=2'>main</a> <a href='?post=5'>mods</a> <a href='?post=6'>skin</a></p></div>")}
        End Function
    End Class

    Friend Sub PumpUntilComplete(Operation As System.Threading.Tasks.Task)
        Dim Frame As New Windows.Threading.DispatcherFrame()
        Dim Timer As New Windows.Threading.DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(100)}
        AddHandler Timer.Tick, Sub()
                                   If Operation.IsCompleted Then Frame.Continue = False
                               End Sub
        Timer.Start()
        Try
            Windows.Threading.Dispatcher.PushFrame(Frame)
        Finally
            Timer.Stop()
        End Try
    End Sub

    Private Sub RunOfflineLaunch(Results As List(Of String))
        Dim Instance = New McInstance(CaumcGameDirectory & "versions\CAUMC-integration-test\").Load()
        RunOfflineInstance(Instance, "真实 Forge 整合包", "", Results)
    End Sub

    Friend Sub RunOfflineInstance(Instance As McInstance, Label As String, ExpectedLogMarker As String, Results As List(Of String))
        McInstanceSelected = Instance
        FrmLaunchRight = New PageLaunchRight()
        Settings.Set("VersionServerLogin", 0, Instance)
        Settings.Set("VersionServerEnter", "", Instance)
        Settings.Set("VersionAdvanceRun", "", Instance)
        Settings.Set("LaunchAdvanceRun", "")
        Settings.Set("LaunchAdvanceGraphicCard", False)
        Settings.Set("LaunchArgumentVisible", 5)
        Settings.Set("VersionRamOptimize", 2, Instance)
        Settings.Set("VersionRamType", 1, Instance)
        Settings.Set("VersionRamCustom", 21, Instance) '6 GiB for this test only.
        Settings.Set("CaumcLoginChoice", 0)
        Settings.Set("LaunchSkinType", 0)
        FrmLaunchLeft.RefreshPage(False, False)
        FrmLoginLegacy.ComboName.Text = "CAUMCTest"
        If Not McLaunchStart(New McLaunchOptions With {.Instance = Instance}) Then Throw New Exception("未能发起离线启动测试")
        Dim Operation = System.Threading.Tasks.Task.Run(
            Sub()
                Dim Deadline = DateTime.UtcNow.AddMinutes(12)
                While McLaunchLoader.State = LoadState.Loading
                    File.WriteAllText(Paths.Base & "modpack-progress.txt", "离线启动 " & If(McLaunchLoaderReal Is Nothing, "初始化", McLaunchLoaderReal.Progress.ToString("P1")))
                    If DateTime.UtcNow > Deadline Then Throw New TimeoutException("离线启动测试超时")
                    Thread.Sleep(500)
                End While
                If McLaunchLoader.State <> LoadState.Finished Then Throw New Exception("离线启动未完成：" & McLaunchLoader.State.ToString(), McLaunchLoader.Error)
                Thread.Sleep(20000)
                McLaunchProcess.Refresh()
                Check(Not McLaunchProcess.HasExited AndAlso McLaunchProcess.MainWindowHandle <> IntPtr.Zero, Label & "游戏窗口出现并保持运行", Results)
                Dim Arguments = McLaunchProcess.StartInfo.Arguments
                Check(Not Arguments.Contains("--server ") AndAlso Not Arguments.Contains("--quickPlayMultiplayer"), "离线测试没有自动连接服务器", Results)
                Check(File.Exists(Instance.PathIndie & "logs\latest.log"), "生成真实游戏诊断日志", Results)
                If ExpectedLogMarker <> "" Then
                    Using LogStream As New FileStream(Instance.PathIndie & "logs\latest.log", FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete),
                          Reader As New StreamReader(LogStream, Encoding.UTF8)
                        Check(Reader.ReadToEnd().Contains(ExpectedLogMarker), "真实日志确认 " & ExpectedLogMarker, Results)
                    End Using
                    File.WriteAllText(Paths.Base & "fabric-java-path.txt", McLaunchProcess.StartInfo.FileName, New UTF8Encoding(False))
                End If
            End Sub)
        Try
            PumpUntilComplete(Operation)
            Operation.GetAwaiter().GetResult()
        Finally
            If McLaunchLoader.State = LoadState.Loading Then McLaunchLoader.Cancel()
            If McLaunchWatcher IsNot Nothing Then
                McLaunchWatcher.Kill()
            ElseIf McLaunchProcess IsNot Nothing AndAlso Not McLaunchProcess.HasExited Then
                McLaunchProcess.Kill()
            End If
        End Try
    End Sub

    Private Sub RunLocalAuthTests(Results As List(Of String))
        Dim UrlFile = Paths.Base & "auth-test-url.txt"
        If Not File.Exists(UrlFile) Then Return
        Dim BaseUrl = File.ReadAllText(UrlFile).Trim()
        Dim Uri As New Uri(BaseUrl)
        If Uri.Host <> "127.0.0.1" OrElse Uri.Scheme <> "http" Then Throw New Exception("自检认证服务必须在本地回环地址")
        Dim Input As New McLoginServer(McLoginType.Auth) With {.Token = "Auth", .BaseUrl = BaseUrl & "/authserver", .UserName = "local-test", .Password = "local-test-password", .Description = "本地模拟认证"}
        McLoginAuthLoader.WaitForExit(Input, IsForceRestart:=True)
        Check(McLoginAuthLoader.Output.Name = "LocalPlayer", "原有认证后端密码登录与单角色自动选择", Results)
        Check(McLoginAuthLoader.Output.AccessToken = "refreshed-local-token", "缺省 selectedProfile 时完成角色绑定刷新", Results)
        McLoginAuthLoader.WaitForExit(Input, IsForceRestart:=True)
        Check(McLoginAuthLoader.Output.Uuid = "0123456789abcdef0123456789abcdef", "令牌验证后保持同一 UUID", Results)
        Using CaumcEnterRequestScope(Input.BaseUrl)
            Settings.Set("CacheAuthAccess", "expired-local-token")
        End Using
        McLoginAuthLoader.WaitForExit(Input, IsForceRestart:=True)
        Check(McLoginAuthLoader.Output.AccessToken = "refreshed-local-token", "过期令牌验证失败后刷新恢复", Results)
        Dim NoRole As New McLoginServer(McLoginType.Auth) With {.Token = "Auth", .BaseUrl = Input.BaseUrl, .UserName = "no-role", .Password = Input.Password, .Description = Input.Description}
        Try
            McLoginAuthLoader.WaitForExit(NoRole, IsForceRestart:=True)
            Throw New Exception("无角色账号应登录失败")
        Catch ex As Exception When ex.GetDisplay(True).Contains("创建角色")
            Check(True, "无角色提示创建角色", Results)
        End Try
        Dim Wrong As New McLoginServer(McLoginType.Auth) With {.Token = "Auth", .BaseUrl = Input.BaseUrl, .UserName = "wrong-password", .Password = Input.Password, .Description = Input.Description}
        Settings.Set("CacheAuthAccess", "unrelated-cau-session-marker")
        Try
            McLoginAuthLoader.WaitForExit(Wrong, IsForceRestart:=True)
            Throw New Exception("错误密码应登录失败")
        Catch ex As Exception When ex.GetDisplay(True).Contains("Incorrect username or password")
            Check(True, "密码错误可明确报告", Results)
        End Try
        Using CaumcEnterRequestScope(Input.BaseUrl)
            Check(Settings.Get(Of String)("CacheAuthAccess") = "", "错误密码清除对应站点会话", Results)
        End Using
        Check(Settings.Get(Of String)("CacheAuthAccess") = "unrelated-cau-session-marker", "另一站点登录失败不清除 CAU 会话", Results)
        Settings.Set("CacheAuthAccess", "")
        Dim Delayed As New McLoginServer(McLoginType.Auth) With {.Token = "Auth", .BaseUrl = Input.BaseUrl, .UserName = "delayed", .Password = Input.Password, .Description = Input.Description}
        McLoginAuthLoader.Start(Delayed, IsForceRestart:=True)
        Thread.Sleep(100)
        McLoginAuthLoader.Cancel()
        Thread.Sleep(700)
        Using CaumcEnterRequestScope(Input.BaseUrl)
            Check(Settings.Get(Of String)("CacheAuthAccess") = "", "取消在途登录后不会重新写回凭据", Results)
        End Using
        McLoginAuthLoader.Input = Nothing
    End Sub

    Private Sub RunAgentMetadataTest(Results As List(Of String))
        Dim Fixture = Paths.Base & "minecraft-1.20.1.json"
        If Not File.Exists(Fixture) Then Return
        Dim Folder = CaumcGameDirectory & "versions\caumc-agent-test\"
        Directory.CreateDirectory(Folder)
        File.Copy(Fixture, Folder & "caumc-agent-test.json", True)
        Dim Instance As New McInstance(Folder)
        Settings.Set("CaumcLoginChoice", 3)
        Dim Files = McLibNetFilesFromInstance(Instance)
        Check(Files.Any(Function(Item) Item.LocalPath.EndsWith("authlib-injector.jar", StringComparison.OrdinalIgnoreCase)), "无整合包认证配置时自动补全 Authlib Agent", Results)
        Check(Files.Any(Function(Item) Item.LocalPath.EndsWith("caumc-agent-test.jar", StringComparison.OrdinalIgnoreCase)), "保留游戏主 JAR 下载补全", Results)
        Settings.Set("CaumcLoginChoice", 5)
        Files = McLibNetFilesFromInstance(Instance)
        Check(Not Files.Any(Function(Item) Item.LocalPath.EndsWith("authlib-injector.jar", StringComparison.OrdinalIgnoreCase)), "微软登录不额外注入 CAU Agent", Results)
        Settings.Set("CaumcLoginChoice", 3)
    End Sub
End Module
