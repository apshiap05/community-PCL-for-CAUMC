Imports PCLCS.CAUMC

' One visible PCL task owns the archive, nested install and cancellation. Never persist
' the player's intention to launch a game across an exit, a pause or a failed attempt.
Friend NotInheritable Class CaumcServerInstall
    Private ReadOnly Server As CommunityServer
    Private ReadOnly Game As String
    Private ReadOnly Archive As String
    Private ReadOnly Local As String
    Private Repair As String
    Private ReadOnly ForceNew As Boolean
    Private ReadOnly PickManually As Boolean
    Private ReadOnly JoinAfter As Boolean
    Private ReadOnly JobRoot As String
    Private ReadOnly Attempt As String
    Private ReadOnly PackageId As String
    Private Downloads As String
    Private ReadOnly Staging As String
    Private Manifest As ServerManifest
    Private Target As String
    Private Missing As List(Of RequiredFile)
    Private Reuse As Boolean
    Private Loader As LoaderCombo(Of String)
    Private Completed As Integer

    Private Sub New(Value As JObject, Connect As Boolean)
        Server = Value("server").ToObject(Of CommunityServer)()
        Game = PathUtils.AddSlashSuffix(CStr(Value("folder")))
        Local = CStr(Value("local"))
        Archive = CStr(Value("archive"))
        Repair = CStr(Value("repair"))
        ForceNew = CBool(Value("newCopy"))
        PickManually = CBool(Value("pick"))
        JoinAfter = Connect
        Attempt = Guid.NewGuid().ToString("N")
        PackageId = If(CStr(Value("packageId")), Guid.NewGuid().ToString("N"))
        Value("packageId") = PackageId
        Value("attempt") = Attempt
        JobRoot = ServerPackages.WorkFolder(Game, Attempt, False)
        Staging = Path.Combine(JobRoot, "files")
        If ServerCatalog.NormalizeAddress(Server.Address) = "" OrElse Not Server.CanInstall OrElse
           (Server.HasResource AndAlso ServerCatalog.Https(Server.Resource) = "") Then Throw New IOException("请先刷新服务器清单。")
        If Not Directory.Exists(Game) OrElse Not PathUtils.IsSame(McFolderSelected, Game) Then
            Throw New IOException("请先在「版本选择」中切回原游戏目录：" & Game)
        End If
        If Local <> "" AndAlso Not File.Exists(Local) Then Throw New FileNotFoundException("找不到本地资源包，请重新选择。", Local)
        If Server.HasResource AndAlso Local = "" AndAlso Not PclDataImport.ContainsPath(Paths.Base & "PCL\Tasks\Packages", Archive) Then
            Throw New InvalidDataException("下载缓存目录无效。")
        End If
        If Repair <> "" AndAlso Not VersionExists(Repair) Then Throw New IOException("需要补齐的版本已移除，请重新选择。")
        Dim Steps As New List(Of LoaderBase)()
        If Server.HasResource AndAlso Local = "" AndAlso Not File.Exists(Archive) Then
            Steps.Add(New LoaderDownload("下载 " & Server.ResourceName, {New NetFile({Server.Resource}, Archive,
                New FileChecker With {.MinSize = 8}, True)}) With {.ProgressWeight = 8})
        End If
        Steps.Add(New LoaderTask(Of String, List(Of NetFile))("核对版本与资源", AddressOf Prepare) With {.ProgressWeight = 2})
        If Server.HasResource Then Steps.Add(New LoaderDownload("下载必需 Mod", New List(Of NetFile)()) With {.ProgressWeight = 4})
        Steps.Add(New LoaderTask(Of Integer, Integer)(If(Repair = "", "准备游戏", "补齐缺失文件"), AddressOf Install) With {.ProgressWeight = 10})
        Loader = New LoaderCombo(Of String)(If(Repair = "", "准备 ", "补齐 ") & Server.Name, Steps)
        CaumcTaskCenter.Recipe(Loader, Value)
        AddHandler Loader.OnStateChangedUi, AddressOf OnStateChanged
    End Sub

    Friend Shared Function Start(Server As CommunityServer, Connect As Boolean, NewCopy As Boolean,
                                 Optional Repair As String = "", Optional Local As String = "",
                                 Optional PickManually As Boolean = False) As LoaderCombo(Of String)
        Dim ExistingTask = CaumcServers.PendingTaskFor(Server)
        If ExistingTask IsNot Nothing Then
            CaumcTaskCenter.OpenTask(ExistingTask.Id)
            Return Nothing
        End If
        If HasTemporaryLaunch Then Throw New IOException("请等当前游戏启动完成后再准备新版本。")
        Dim Archive = If(Server.HasResource AndAlso Local = "", Paths.Base & "PCL\Tasks\Packages\" & Guid.NewGuid().ToString("N") & ".zip", "")
        Dim Value As New JObject From {{"type", "server-install"}, {"server", JObject.FromObject(Server)}, {"url", Server.Resource},
            {"folder", McFolderSelected}, {"archive", Archive}, {"local", Local}, {"repair", Repair}, {"newCopy", NewCopy}, {"pick", PickManually}}
        Dim Job As New CaumcServerInstall(Value, Connect)
        Return Job.Begin()
    End Function

    Friend Shared Function ResumeInstall(Value As JObject) As LoaderCombo(Of String)
        Dim Job As New CaumcServerInstall(Value, False)
        Return Job.Begin()
    End Function

    Private Function Begin() As LoaderCombo(Of String)
        Loader.Start(Game)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        Hint("正在准备" & Server.Name & "，可在「任务」中查看进度", HintType.Blue)
        Return Loader
    End Function

    Private Sub Prepare(Task As LoaderTask(Of String, List(Of NetFile)))
        Dim Token = Task.CreateCancellationToken()
        Token.ThrowIfCancellationRequested()
        Task.Output = New List(Of NetFile)()
        ServerPackages.OpenWorkFolder(Game, Attempt, False)
        If Not Server.HasResource Then
            Manifest = New ServerManifest With {.Game = Server.Game, .Loader = Server.Loader, .LoaderVersion = Server.LoaderVersion, .Revision = Server.RevisionKey}
            Missing = New List(Of RequiredFile)()
            Return
        End If
        Manifest = ServerPackages.Prepare(Server, If(Local = "", Archive, Local), Staging, Token)
        Dim Saved = CaumcServers.Store.ReadManifest(Server.RevisionKey)
        If Saved IsNot Nothing AndAlso Saved.PackageHash <> Manifest.PackageHash Then
            Throw New InvalidDataException("资源与当期清单不符。请核对本地压缩包，或联系服主更新资源版本。")
        End If
        If Saved IsNot Nothing Then
            ' A downloaded Modrinth index has hashes but not the IDs in the downloaded jars.
            ' Use only IDs from an already-verified matching file in this exact release.
            Dim Identifiers = Saved.Files.Where(Function(F) F.ModId <> "").ToLookup(Function(F) F.Hash, StringComparer.OrdinalIgnoreCase)
            For Each Required In Manifest.Files.Where(Function(F) F.ModId = "" AndAlso F.Download.Count > 0)
                Dim Original = Identifiers(Required.Hash).FirstOrDefault(Function(F) F.Path = Required.Path)
                If Original IsNot Nothing Then Required.ModId = Original.ModId
            Next
        End If
        Task.Progress = 0.6
        If Repair <> "" Then
            If Saved Is Nothing Then Throw New InvalidDataException("没有可核对的原始清单。请重新检查资源。")
            Target = Repair
            Missing = Saved.Inspect(RepairFolder(), True, Token).Missing
        Else
            If Not ForceNew Then
                Dim Matches = CaumcServers.Candidates(Server, Manifest, PickManually, Token)
                Token.ThrowIfCancellationRequested()
                Target = CaumcServers.Pick(Server, Matches, PickManually)
                If PickManually AndAlso Target Is Nothing Then
                    If MyMsgBox("没有找到适用的 " & Manifest.Game & " " & Manifest.Loader & " 版本。", Server.Name,
                                "安装独立版本", "取消") <> 1 Then Throw New OperationCanceledException()
                End If
                If Not String.IsNullOrEmpty(Target) Then
                    Dim Selected = CaumcServers.LoadVersion(Target)
                    If Not CaumcServers.Accepts(Server, Manifest, Selected) Then Throw New IOException("已选版本发生变化，请重试。")
                    Dim Report = Manifest.Inspect(CaumcServers.ResourceFolder(Selected), True, Token)
                    If Report.Missing.Count = 0 Then
                        Reuse = True
                        Return
                    End If
                    Token.ThrowIfCancellationRequested()
                    Dim Decision As CaumcServers.MissingAction
                    RunInUiWait(Sub() Decision = CaumcServers.MissingChoice(Server, Selected, Report))
                    Token.ThrowIfCancellationRequested()
                    Select Case Decision
                        Case CaumcServers.MissingAction.Supply
                            Repair = Target
                            Missing = Report.Missing
                            RepairFolder()
                            ' Keep this verified archive for the rest of the task. A retry will
                            ' repeat manual selection until the complete manifest is saved.
                        Case CaumcServers.MissingAction.Install
                            Target = Nothing
                        Case Else
                            Throw New OperationCanceledException()
                    End Select
                End If
            End If
            If Repair = "" Then Missing = Manifest.Files
        End If
        For Each Required In Missing.Where(Function(Part) Part.Download.Count > 0)
            Token.ThrowIfCancellationRequested()
            If Downloads Is Nothing Then Downloads = ServerPackages.OpenWorkFolder(Paths.Base & "PCL\Tasks\Packages", PackageId, True)
            Dim Urls = Required.Download.SelectMany(Function(Url) ResourceVersion.ParseCurseForgeDownloadUrls(Url)).ToList()
            Urls.AddRange(Urls.Select(Function(Url) DlSourceModGet(Url)).ToList())
            Task.Output.Add(New NetFile(Urls.Distinct(), ServerManifest.SafeFile(Downloads, Required.Path),
                                        New FileChecker With {.Hash = Required.Hash, .ActualSize = If(Required.Size > 0, Required.Size, -1L)}, True))
        Next
    End Sub

    Private Function RepairFolder() As String
        Dim Instance = CaumcServers.LoadVersion(Repair)
        If Not CaumcServers.Accepts(Server, Manifest, Instance) OrElse
            Not PathUtils.IsSame(Instance.PathVersion, CaumcServers.ResourceFolder(Instance)) Then
            Throw New IOException("该版本不再匹配，或正在使用共享游戏目录。请另装独立版本。")
        End If
        If McInstanceLock.IsLocked(Instance) OrElse McLaunchLoader.State = LoadState.Loading OrElse
            McWatcherList.Any(Function(W) PathUtils.IsSame(W.Instance.PathVersion, Instance.PathVersion) AndAlso
                (W.State = Watcher.MinecraftState.Running OrElse W.State = Watcher.MinecraftState.Loading)) Then
            Throw New IOException("请先退出这个游戏版本，再从任务中心重试。")
        End If
        Return Instance.PathVersion
    End Function

    Private Function Components(Token As CancellationToken) As McComponents
        Dim Versions As New Dictionary(Of ModLoaders, String)()
        Dim LoaderVersion = Manifest.LoaderVersion
        If Manifest.Loader = "Fabric" AndAlso LoaderVersion = "" Then
            DlFabricListLoader.WaitForExit(c:=Token)
            Dim Latest = DlFabricListLoader.Output.Value("loader").OfType(Of JObject)().FirstOrDefault(Function(V) CBool(V("stable")))
            If Latest Is Nothing OrElse Not DlFabricListLoader.Output.Value("game").OfType(Of JObject)().Any(Function(V) CStr(V("version")) = Manifest.Game) Then
                Throw New IOException("没有找到适用于 " & Manifest.Game & " 的稳定版 Fabric，请手动选择版本。")
            End If
            LoaderVersion = CStr(Latest("version"))
        End If
        If Manifest.Loader <> "原版" Then
            Dim Kind As ModLoaders
            If Not [Enum].TryParse(Manifest.Loader, Kind) OrElse Not {"Fabric", "Forge", "NeoForge"}.Contains(Manifest.Loader) OrElse
               Not LoaderVersion.RegexCheck("^[0-9][A-Za-z0-9._+-]{0,63}$") Then Throw New InvalidDataException("无法识别模组加载器，请手动选择版本。")
            Versions.Add(Kind, LoaderVersion)
        End If
        If Not Manifest.Game.RegexCheck("^[0-9]+(\.[0-9]+){1,3}(-(pre|rc)[0-9]+)?$") Then Throw New InvalidDataException("游戏版本无效。")
        Return New McComponents(Manifest.Game, Versions)
    End Function

    Private Sub Install(Task As LoaderTask(Of Integer, Integer))
        Dim Token = Task.CreateCancellationToken()
        Token.ThrowIfCancellationRequested()
        Dim Folder As String
        Dim NewVersion = Repair = "" AndAlso Not Reuse
        If NewVersion Then
            If Not PathUtils.IsSame(McFolderSelected, Game) Then Throw New IOException("游戏目录已切换，请切回原目录后重试。")
            Dim Name = PclDataImport.UniqueInstanceName(Game & "versions", String.Join(" ",
                {Server.Name, Manifest.Game, If(Server.HasResource, Server.Revision, "")}.Where(Function(S) S <> "")))
            Target = Path.Combine(Game, "versions", Name)
            Folder = Path.Combine(JobRoot, "build", Name) & "\"
            Dim Request As New McInstallRequest With {.NewInstanceName = Name, .InstanceFolder = Folder,
                .Components = Components(Token), .IsIntermediateOutput = True}
            Dim Installation As New LoaderCombo(Of String)("安装 " & Manifest.Game, McInstallLoadersGet(Request))
            Using CaumcTaskCenter.Suppress(Loader)
                CaumcTaskCenter.Track(Installation)
            End Using
            Try
                Installation.WaitForExit(Folder, Task, c:=Token)
            Catch ex As OperationCanceledException
                Installation.Cancel()
                Throw
            End Try
            Token.ThrowIfCancellationRequested()
            ServerPackages.InstallOverrides(Manifest, Folder, Token)
            Settings.Set("VersionArgumentIndieV2", True, New McInstance(Folder))
            Directory.CreateDirectory(Path.Combine(Folder, "PCL"))
            File.WriteAllText(Path.Combine(Folder, "PCL", "CAUMC-source.json"), New JObject From {{"name", Server.Name & " " & ResourceLabel(Server)}}.ToString())
        ElseIf Reuse Then
            Folder = CaumcServers.ResourceFolder(CaumcServers.LoadVersion(Target))
        Else
            Folder = RepairFolder()
            Dim Remaining = Manifest.Inspect(Folder, True, Token).Missing.Select(Function(F) F.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
            Missing = Missing.Where(Function(F) Remaining.Contains(F.Path)).ToList()
        End If
        If Not Reuse AndAlso Missing.Count > 0 Then ServerManifest.Supply(Staging, Folder, Missing, Token, Downloads)
        If Server.HasResource Then
            Dim Report = Manifest.Inspect(Folder, True, Token, True)
            If Report.Missing.Count > 0 Then Throw New InvalidDataException("仍有必需文件缺失，请重新检查。" & vbCrLf & Report.Summary())
            CaumcServers.Store.SaveManifest(Manifest)
        End If
        Token.ThrowIfCancellationRequested()
        If NewVersion Then
            File.Delete(Path.Combine(Folder, ".pclignore"))
            If Not VersionExists(Folder) Then Throw New IOException("安装未生成可启动的版本。")
            Directory.CreateDirectory(Game & "versions")
            Directory.Move(Folder.TrimEnd("\"c), Target)
            WriteIni(Game & "PCL.ini", "InstanceCache", "")
            McInstanceListForceRefresh = True
        End If
        CaumcServers.Remember(Server, Target, False, Archive:=If(Local <> "", Local, Nothing))
        Dim FinalRecipe = DirectCast(Loader.RecoveryRecipe.DeepClone(), JObject)
        FinalRecipe("version") = Target
        CaumcTaskCenter.Recipe(Loader, FinalRecipe)
    End Sub

    Private Sub OnStateChanged(Item As LoaderBase, State As LoadState, Previous As LoadState)
        If State = LoadState.Loading OrElse State = LoadState.Waiting Then Return
        If Interlocked.Exchange(Completed, 1) <> 0 Then Return
        System.Threading.Tasks.Task.Run(Sub()
            Try
                ServerPackages.RemoveWorkFolder(Game, Attempt, False)
            Catch ex As Exception
                Logger.Warn(ex, "清理服务器安装临时目录失败")
            End Try
        End Sub)
        If State <> LoadState.Finished Then
            If State = LoadState.Failed OrElse
                Not CaumcTaskCenter.Snapshot().Any(Function(T) T.Id = Item.RecoveryId AndAlso T.State = "paused") Then CaumcTaskState(Item)
            Return
        End If
        If Not JoinAfter Then Hint(Server.Name & " 已就绪", HintType.Green)
        If Manifest.Notes.Count > 0 Then Logger.Info(String.Join(vbCrLf, Manifest.Notes))
        If JoinAfter Then
            ' Let the journal record success first, so the new connection is not treated as a duplicate task.
            FrmMain.Dispatcher.BeginInvoke(Windows.Threading.DispatcherPriority.Background, New Action(Async Sub()
                Await CaumcServers.ActAsync(Server, True, ServerAction.Connect)
            End Sub))
        End If
    End Sub
End Class
