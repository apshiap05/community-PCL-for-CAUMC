Imports PCLCS.CAUMC
Imports Work = System.Threading.Tasks.Task

Friend Module CaumcServers
    Friend ReadOnly Store As New ServerLibrary(Paths.Base)
    Private ReadOnly Http As New HttpClient With {.Timeout = TimeSpan.FromSeconds(12)}
    Private ReadOnly Catalog As New ArticleClient(Http, Paths.Base & "PCL\Cache\servers.json", ServerCatalog.Source)
    Private ReadOnly FetchLock As New SemaphoreSlim(1, 1)
    Private ReadOnly Checking As New ConcurrentDictionary(Of String, Boolean)()
    Private Latest As ArticleSnapshot

    Friend Function CachedCatalog() As ArticleSnapshot
        Return If(Latest, Catalog.ReadCache())
    End Function

    Friend Function IsRecent(Snapshot As ArticleSnapshot) As Boolean
        If Snapshot Is Nothing OrElse Snapshot IsNot Latest Then Return False
        Dim Age = (DateTimeOffset.Now - Snapshot.CheckedAt).TotalSeconds
        Return Age >= 0 AndAlso Age < 60
    End Function

    Friend Async Function FetchAsync(Optional Force As Boolean = False) As System.Threading.Tasks.Task(Of ArticleSnapshot)
        Dim Before = Latest
        Await FetchLock.WaitAsync().ConfigureAwait(False)
        Try
            If IsRecent(Latest) AndAlso (Not Force OrElse Before IsNot Latest) Then Return Latest
            ' One retry for a stalled connection. The page and update prompt share this fetch.
            For Attempt As Integer = 0 To 1
                Try
                    Using Deadline As New CancellationTokenSource(TimeSpan.FromSeconds(If(Attempt = 0, 6, 10)))
                        Latest = Await Catalog.RefreshAsync(Deadline.Token).ConfigureAwait(False)
                        Return Latest
                    End Using
                Catch ex As Exception When Attempt = 0 AndAlso (TypeOf ex Is OperationCanceledException OrElse
                    TypeOf ex Is HttpRequestException OrElse (TypeOf ex Is IOException AndAlso Not TypeOf ex Is InvalidDataException))
                    Logger.Warn(ex, "服务器列表连接中断，正在重试")
                End Try
                Await Work.Delay(300).ConfigureAwait(False)
            Next
            Throw New IOException("无法读取服务器列表。")
        Finally
            FetchLock.Release()
        End Try
    End Function

    Friend Function Pending(Server As CommunityServer, Optional Tasks As List(Of TaskRecord) = Nothing) As Boolean
        Return PendingTaskFor(Server, Tasks) IsNot Nothing
    End Function

    Friend Function PendingTaskFor(Server As CommunityServer, Optional Tasks As List(Of TaskRecord) = Nothing) As TaskRecord
        Return If(Tasks, CaumcTaskCenter.Snapshot(True)).FirstOrDefault(Function(Item)
            If Item.State <> "running" AndAlso Not Item.NeedsAttention Then Return False
            Dim Kind = CStr(Item.Recipe("type"))
            If Kind = "server-install" AndAlso CStr(Item.Recipe("server")?("Address")) = Server.Address Then Return True
            Return Server.HasResource AndAlso ((Kind = "server-install" AndAlso CStr(Item.Recipe("url")) = Server.Resource) OrElse
                (Kind = "guide-pack" AndAlso CStr(Item.Recipe("url")) = GuidePackUpdates.Key(New Uri(Server.Resource))))
        End Function)
    End Function

    Friend Async Function CheckUpdatesAsync() As Work
        Dim Page = Await FetchAsync().ConfigureAwait(False)
        Dim Seen As New HashSet(Of String)(StringComparer.Ordinal)
        For Each Server In ServerCatalog.Read(Page)
            Dim Entry = Store.Get(Server)
            If Not Entry.Notify(Server) OrElse Pending(Server) OrElse Not Seen.Add(Server.RevisionKey) Then Continue For
            Dim Kind = If(Server.FullPack, "整合包", "模组包")
            Dim Decision = MyMsgBox(Server.Name & " 发布了新" & Kind & " " & ResourceLabel(Server) & "。" & vbCrLf &
                "将独立安装，保留旧版本和左侧的启动选择。", "服务器" & Kind & "更新",
                "是，下载并导入", "否，暂不导入", "否，本" & Kind & "再不提醒", ForceWait:=True)
            If Decision = 3 Then
                Entry = Store.Get(Server)
                Entry.Ignored = Server.RevisionKey
                Store.Save(Server, Entry)
            ElseIf Decision = 1 Then
                Dim Job As LoaderCombo(Of String) = Nothing
                RunInUiWait(Sub()
                    If Not Pending(Server) Then Job = CaumcServerInstall.Start(Server, False, False)
                End Sub)
                While Job IsNot Nothing AndAlso (Job.State = LoadState.Waiting OrElse Job.State = LoadState.Loading)
                    Await Work.Delay(200).ConfigureAwait(False)
                End While
            End If
        Next
    End Function

    Friend Function ResourceLabel(Server As CommunityServer) As String
        Return Server.ResourceName & If(String.IsNullOrWhiteSpace(Server.Revision), "", " · 版本 " & Server.Revision)
    End Function

    Friend Function LoadVersion(Folder As String) As McInstance
        If Not VersionExists(Folder) OrElse File.Exists(Path.Combine(Folder, ".pclignore")) Then Return Nothing
        Dim Instance = New McInstance(PathUtils.AddSlashSuffix(Folder)).Load()
        Return If(Instance.State = McInstance.McInstanceState.Error, Nothing, Instance)
    End Function

    Friend Function GameRoot(Instance As McInstance) As String
        Return New DirectoryInfo(Instance.PathVersion).Parent.Parent.FullName & "\"
    End Function

    Friend Function ResourceFolder(Instance As McInstance) As String
        Return If(PathUtils.IsSame(Instance.PathVersion, Instance.PathIndie), Instance.PathVersion, GameRoot(Instance))
    End Function

    Friend Function Accepts(Server As CommunityServer, Manifest As ServerManifest, Instance As McInstance) As Boolean
        If Instance Is Nothing Then Return False
        Dim Game = Instance.Version.VanillaName
        Dim Components = Instance.Version.ModLoaderVersions
        Dim Loader = "原版", Number = ""
        For Each Kind In {ModLoaders.NeoForge, ModLoaders.Forge, ModLoaders.Fabric, ModLoaders.LiteLoader}
            If Not Components.ContainsKey(Kind) Then Continue For
            Loader = Kind.ToString()
            Number = Components(Kind)
            Exit For
        Next
        If Not Server.Accepts(Game, Loader, Number) Then Return False
        If Not Server.FullPack OrElse Manifest Is Nothing Then Return True
        Return Manifest.Game = Game AndAlso Manifest.Loader = Loader AndAlso
            (Manifest.LoaderVersion = "" OrElse Manifest.LoaderVersion = Number)
    End Function

    Private Function IsOlderPack(Server As CommunityServer, Entry As ServerEntry, Folder As String) As Boolean
        Return Server.FullPack AndAlso Entry.Revision <> "" AndAlso Not Entry.Current(Server) AndAlso
            Not String.IsNullOrEmpty(Entry.Folder) AndAlso Not String.IsNullOrEmpty(Folder) AndAlso PathUtils.IsSame(Entry.Folder, Folder)
    End Function

    ' A game of the right Minecraft version alone does not prove a pack is installed.
    Friend Function Candidates(Server As CommunityServer, Manifest As ServerManifest, Manual As Boolean,
                               Optional Token As CancellationToken = Nothing) As List(Of String)
        Dim Matches As New List(Of String)()
        Dim PathsToCheck As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Dim Entry = Store.Get(Server)
        If Entry.Current(Server) Then PathsToCheck.Add(Entry.Folder)
        If Server.HasResource Then PathsToCheck.Add(GuideCandidate(New Uri(Server.Resource)))
        For Each Root In KnownGameFolders()
            Dim Versions = Path.Combine(Root, "versions")
            If Not Directory.Exists(Versions) Then Continue For
            Try
                PathsToCheck.UnionWith(Directory.GetDirectories(Versions))
            Catch ex As Exception
                Logger.Warn(ex, "跳过无法读取的游戏目录")
            End Try
        Next
        For Each Folder In PathsToCheck
            Token.ThrowIfCancellationRequested()
            Try
                If IsOlderPack(Server, Entry, Folder) Then Continue For
                Dim Instance = LoadVersion(Folder)
                If Not Accepts(Server, Manifest, Instance) OrElse McInstanceLock.IsLocked(Instance) Then Continue For
                If Not Manual AndAlso Server.HasResource Then
                    If Manifest Is Nothing Then Continue For
                    Dim Report = Manifest.Inspect(ResourceFolder(Instance), False, Token)
                    If Report.Missing.Count > 0 OrElse Report.Modified.Count > 0 Then Continue For
                End If
                Matches.Add(Instance.PathVersion.TrimEnd("\"c))
            Catch ex As Exception When Not TypeOf ex Is OperationCanceledException
                Logger.Warn(ex, "跳过无法检查的游戏版本")
            End Try
        Next
        Return Matches.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
    End Function

    Friend Function Pick(Server As CommunityServer, Matches As List(Of String), Manual As Boolean) As String
        If Matches.Count = 0 Then Return Nothing
        If Matches.Count = 1 AndAlso Not Manual Then Return Matches(0)
        Dim Selected = PickExistingVersion(Matches, "为" & Server.Name & "选择游戏版本")
        If Selected Is Nothing Then Throw New OperationCanceledException()
        Return Selected
    End Function

    Private Function AccountReady(Server As CommunityServer) As Boolean
        If Server.RequiresCau AndAlso (Settings.Get(Of McLoginType)("LoginType") <> McLoginType.Auth OrElse Not CaumcIsCau()) Then
            If McInstanceSelected IsNot Nothing AndAlso Settings.Get(Of Integer)("VersionServerLogin", McInstanceSelected) <> 0 Then
                MyMsgBox("左侧的游戏版本限定了登录方式。请在「版本选择」切换到允许 CAU 登录的版本，或在「版本设置」调整登录方式。", "需要 CAU 登录")
                Return False
            End If
            If MyMsgBox(Server.Name & "需要使用 CAU 皮肤站账号。切换后请在左侧登录。", "需要 CAU 登录", "切换到 CAU", "取消") = 1 Then
                Settings.Set("CaumcLoginChoice", 3)
                FrmLaunchLeft.RefreshPage(True, True)
                FrmLoginAuth?.ComboName.Focus()
            End If
            Return False
        End If
        Dim Problem = McLoginAble()
        If String.IsNullOrWhiteSpace(Problem) Then Return True
        If Settings.Get(Of McLoginType)("LoginType") = McLoginType.Auth AndAlso FrmLoginAuth IsNot Nothing AndAlso FrmLoginAuth.IsVisible Then
            FrmLoginAuth.TextStatus.Text = Problem
            If String.IsNullOrWhiteSpace(FrmLoginAuth.ComboName.Text) Then
                FrmLoginAuth.ComboName.Focus()
            Else
                FrmLoginAuth.TextPass.Focus()
            End If
        Else
            Hint(Problem, HintType.Red)
        End If
        Return False
    End Function

    Friend Enum MissingAction
        Cancel
        Supply
        Install
    End Enum

    Friend Function MissingChoice(Server As CommunityServer, Instance As McInstance, Report As FileReport) As MissingAction
        Dim Entry = Store.Get(Server)
        Dim SharedGame = Not PathUtils.IsSame(Instance.PathVersion, ResourceFolder(Instance))
        If SharedGame OrElse IsOlderPack(Server, Entry, Instance.PathVersion) Then
            Dim Reason = If(SharedGame, "这个版本与其他游戏共用文件夹。", "这是上一期的整合包。")
            Return If(MyMsgBox(Reason & "将单独安装，保留原版本和存档。" & vbCrLf & vbCrLf & Report.Summary(),
                               "需要安装新版本", "独立安装", "取消") = 1, MissingAction.Install, MissingAction.Cancel)
        End If
        Select Case MyMsgBox(Report.Summary() & vbCrLf & vbCrLf & "只添加缺失的文件，保留个人改动。",
                             "检查 " & Instance.Name, "只补缺失", "另装完整版本", "取消")
            Case 1
                Return MissingAction.Supply
            Case 2
                Return MissingAction.Install
            Case Else
                Return MissingAction.Cancel
        End Select
    End Function

    Friend Enum ServerAction
        Connect
        SelectVersion
        Verify
        NewCopy
        LocalArchive
    End Enum

    Friend Async Function ActAsync(Server As CommunityServer, Fresh As Boolean, Mode As ServerAction,
                                   Optional Token As CancellationToken = Nothing) As Work
        If Not Checking.TryAdd(Server.Key, True) Then Return
        Try
            Dim ExistingTask = PendingTaskFor(Server)
            If ExistingTask IsNot Nothing Then
                CaumcTaskCenter.OpenTask(ExistingTask.Id)
                Return
            End If
            Dim Connect = Mode = ServerAction.Connect
            If Connect AndAlso Not AccountReady(Server) Then Return
            Dim Entry = Store.Get(Server)
            Dim Current = Entry.Current(Server) AndAlso VersionExists(Entry.Folder)
            If Not Fresh AndAlso (Not Current OrElse (Not Connect AndAlso Mode <> ServerAction.Verify)) Then
                Hint("当前只有离线清单。刷新成功后才能准备新版本。", HintType.Blue)
                Return
            End If
            If Mode = ServerAction.NewCopy OrElse Mode = ServerAction.LocalArchive Then
                Dim Local = ""
                If Mode = ServerAction.LocalArchive Then
                    Local = Dialogs.SelectFile("选择 " & Server.ResourceName, False, filter:={({"rar", "zip", "mrpack"}, "服务器资源包")}).FirstOrDefault()
                    If String.IsNullOrEmpty(Local) Then Return
                End If
                If ConfirmInstall(Server, False, Local) = 1 Then CaumcServerInstall.Start(Server, False, True, Local:=Local)
                Return
            End If
            Dim Manifest = If(Server.HasResource, Await Work.Run(Function() Store.ReadManifest(Server.RevisionKey), Token), Nothing)
            Token.ThrowIfCancellationRequested()
            Dim Manual = Mode = ServerAction.SelectVersion
            Dim Choice = If(Current AndAlso Not Manual, Entry.Folder, Nothing)
            If Server.HasResource AndAlso Manifest Is Nothing Then
                If Not Fresh Then
                    Hint("本地清单缺失，请刷新后再试。", HintType.Red)
                    Return
                End If
                If Not Manual Then
                    Dim Decision = ConfirmInstall(Server, Connect, CheckArchive:=True)
                    If Decision <> 1 AndAlso Decision <> 2 Then Return
                    Manual = Decision = 2
                ElseIf MyMsgBox("先下载 " & Server.ResourceName & " 用于核对，再从已有版本中选择。",
                                "选择游戏版本", "下载并核对", "取消") <> 1 Then
                    Return
                End If
                CaumcServerInstall.Start(Server, Connect, False, PickManually:=Manual)
                Return
            End If
            Dim Instance = Await Work.Run(Function() LoadVersion(Choice), Token)
            Token.ThrowIfCancellationRequested()
            If Not Accepts(Server, Manifest, Instance) Then
                If Not Fresh Then
                    Hint("上次使用的游戏版本不可用，请刷新服务器清单。", HintType.Red)
                    Return
                End If
                Dim Versions = Await Work.Run(Function() Candidates(Server, Manifest, Manual, Token), Token)
                Token.ThrowIfCancellationRequested()
                If Versions.Count = 0 AndAlso Not Manual Then
                    Dim Decision = ConfirmInstall(Server, Connect)
                    If Decision = 1 Then
                        CaumcServerInstall.Start(Server, Connect, True)
                        Return
                    End If
                    If Decision <> 2 Then Return
                    Manual = True
                    Versions = Await Work.Run(Function() Candidates(Server, Manifest, True, Token), Token)
                    Token.ThrowIfCancellationRequested()
                End If
                If Versions.Count = 0 Then
                    If MyMsgBox("没有找到符合要求的版本。可以安装独立版本，或从「版本选择」添加其他游戏目录。", Server.Name,
                                "安装独立版本", "取消") = 1 Then CaumcServerInstall.Start(Server, Connect, True)
                    Return
                End If
                Choice = Pick(Server, Versions, Manual)
                Instance = Await Work.Run(Function() LoadVersion(Choice), Token)
                Token.ThrowIfCancellationRequested()
            End If
            If Not Accepts(Server, Manifest, Instance) Then Throw New IOException("该版本已发生变化，请重新选择。")
            Dim Report As FileReport = Nothing
            If Manifest IsNot Nothing Then
                Dim Full = Mode = ServerAction.Verify OrElse Manual
                Report = Await Work.Run(Function()
                    Dim Check = Manifest.Inspect(ResourceFolder(Instance), Full, Token, True)
                    Token.ThrowIfCancellationRequested()
                    If Check.MetadataChanged Then Store.SaveManifest(Manifest)
                    Return Check
                End Function, Token)
                Token.ThrowIfCancellationRequested()
                If Report.Missing.Count > 0 Then
                    If Not Fresh Then
                        MyMsgBox(Report.Summary() & vbCrLf & "刷新服务器清单后可补齐文件。", "缺少必需资源")
                        Return
                    End If
                    Select Case MissingChoice(Server, Instance, Report)
                        Case MissingAction.Supply
                            CaumcServerInstall.Start(Server, Connect, False, Repair:=Choice,
                                Local:=If(Entry.Current(Server) AndAlso File.Exists(Entry.Archive), Entry.Archive, ""))
                        Case MissingAction.Install
                            CaumcServerInstall.Start(Server, Connect, True)
                    End Select
                    Return
                End If
                If Report.HasChanges AndAlso (Full OrElse Entry.Acknowledged <> Report.Fingerprint OrElse Not Current) Then
                    If MyMsgBox(Report.Summary() & vbCrLf & vbCrLf & "必需资源齐全。个人改动可能影响进服，已保留原文件。",
                                Instance.Name, If(Connect, "继续进入", "保留改动"), "取消") <> 1 Then Return
                End If
            End If
            If Mode = ServerAction.Verify Then
                If Report Is Nothing OrElse Not Report.HasChanges Then Hint(Instance.Name & " 校验通过", HintType.Green)
                Return
            End If
            Token.ThrowIfCancellationRequested()
            If Connect Then
                Join(Server, Instance, If(Report?.Fingerprint, ""))
            Else
                Remember(Server, Instance.PathVersion, False, If(Report?.Fingerprint, ""))
                Hint("已为" & Server.Name & "选择 " & Instance.Name, HintType.Green)
            End If
        Catch ex As OperationCanceledException
        Catch ex As Exception
            Logger.Warn(ex, "处理服务器操作失败")
            MyMsgBox(ex.Message, "暂时无法准备" & Server.Name)
        Finally
            Dim Removed As Boolean
            Checking.TryRemove(Server.Key, Removed)
        End Try
    End Function

    Friend Function InstallPrompt(Server As CommunityServer, Connect As Boolean, Folder As String,
                                  Optional Local As String = "", Optional CheckArchive As Boolean = False) As MyMsgBoxConverter
        Dim Lines As New List(Of String)()
        If Server.Game <> "" Then Lines.Add("游戏版本　" & Server.EnvironmentName)
        If Server.HasResource Then Lines.Add(If(Server.FullPack, "整合包　　", "模组包　　") &
            If(Local <> "", Path.GetFileName(Local), ResourceLabel(Server)))
        Lines.Add("安装目录　" & Folder)
        Lines.Add("")
        If CheckArchive Then Lines.Add("先下载并核对资源，有匹配的版本就直接使用。")
        Lines.Add(If(Connect, If(CheckArchive, "找不到时单独安装，再进入服务器。", "单独安装后自动进入服务器。"),
                     "单独安装，完成后不启动游戏。") & "已有版本和存档会保留。")
        Return New MyMsgBoxConverter With {.Title = If(Connect, "准备进入" & Server.Name, "安装游戏 · " & Server.Name), .Text = String.Join(vbCrLf, Lines),
            .Button1 = If(Connect, "安装并进入", "开始安装"), .Button2 = If(Connect, "手动选择版本", "取消"),
            .Button3 = If(Connect, "取消", ""), .HighLight = True}
    End Function

    Private Function ConfirmInstall(Server As CommunityServer, Connect As Boolean, Optional Local As String = "",
                                    Optional CheckArchive As Boolean = False) As Integer
        Dim Prompt = InstallPrompt(Server, Connect, McFolderSelected, Local, CheckArchive)
        Return MyMsgBox(Prompt.Text, Prompt.Title, Prompt.Button1, Prompt.Button2, Prompt.Button3)
    End Function

    Friend Sub Remember(Server As CommunityServer, Folder As String, Launched As Boolean, Optional Fingerprint As String = "",
                        Optional Archive As String = Nothing)
        Dim Entry = Store.Get(Server)
        If Not Entry.Current(Server) Then Entry.Archive = ""
        If Archive IsNot Nothing Then Entry.Archive = Archive
        Entry.Folder = Folder.TrimEnd("\"c)
        Entry.Revision = Server.RevisionKey
        Entry.Bound = Launched OrElse Entry.Bound
        Entry.Acknowledged = Fingerprint
        Store.Save(Server, Entry)
    End Sub

    Friend Function DirectLaunchOptions(Server As CommunityServer, Instance As McInstance, Fingerprint As String) As McLaunchOptions
        Return New McLaunchOptions With {.Instance = Instance, .ServerIp = Server.Address,
            .OnServerStarted = Sub() Remember(Server, Instance.PathVersion, True, Fingerprint)}
    End Function

    Private Sub Join(Server As CommunityServer, Instance As McInstance, Fingerprint As String)
        If Not AccountReady(Server) Then Return
        If McLaunchLoader.State = LoadState.Loading OrElse HasTemporaryLaunch Then
            Hint("已有游戏正在启动，请稍后再试。", HintType.Blue)
            Return
        End If
        Dim Mode = Settings.Get(Of Integer)("VersionServerLogin", Instance)
        Dim Login = Settings.Get(Of McLoginType)("LoginType")
        If (Mode = 1 AndAlso Login <> McLoginType.Ms) OrElse (Mode = 2 AndAlso Login <> McLoginType.Legacy) OrElse
            (Mode = 4 AndAlso (Login <> McLoginType.Auth OrElse
            Not String.Equals(Settings.Get(Of String)("VersionServerAuthServer", Instance).TrimEnd("/"c), CaumcAuthRoot(), StringComparison.OrdinalIgnoreCase))) OrElse
            (Mode = 3 AndAlso Login <> McLoginType.Nide) OrElse
            (Mode <> 4 AndAlso Login = McLoginType.Auth AndAlso Not CaumcIsCau()) Then
            MyMsgBox("这个版本指定了其他登录方式，请检查版本设置或选择另一个版本。", Instance.Name)
            Return
        End If
        Dim Started = False
        StartTemporaryLaunch(Instance)
        Try
            Started = McLaunchStart(DirectLaunchOptions(Server, Instance, Fingerprint))
        Finally
            If Not Started Then EndTemporaryLaunch()
        End Try
    End Sub
End Module
