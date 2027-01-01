Imports PCLCS.CAUMC

Public Module CaumcPackDownload
    Private ReadOnly Active As New ConcurrentDictionary(Of String, LoaderCombo(Of String))()
    Private ReadOnly ImportedLock As New Object()
    Private StartupStarted As Integer
    Friend Property StartupCheck As System.Threading.Tasks.Task = System.Threading.Tasks.Task.CompletedTask
    Friend Property ExistingVersionPicker As Func(Of IReadOnlyList(Of String), String) = Function(Items) PickExistingVersion(Items)

    Friend Function GuidePackImported(Address As Uri) As Boolean
        SyncLock ImportedLock
            Dim Binding = TryCast(ReadBindings()(GuidePackUpdates.Key(Address)), JObject)
            If Binding IsNot Nothing Then Return VersionExists(ExpandVersionPath(CStr(Binding("path"))))
            Return ReadImportedPacks().Contains(GuidePackUpdates.Key(Address))
        End SyncLock
    End Function

    Private Function ReadBindings() As JObject
        Try
            Return JObject.Parse(Settings.Get(Of String)("CaumcGuidePackBindings"))
        Catch ex As Exception
            Logger.Warn(ex, "读取模组服版本关联失败")
            Return New JObject()
        End Try
    End Function

    Private Function ExpandVersionPath(Value As String) As String
        If String.IsNullOrWhiteSpace(Value) Then Return ""
        Return If(Value.StartsWith("$"), Paths.Base & Value.Substring(1), Value)
    End Function

    Friend Function VersionExists(VersionPath As String) As Boolean
        If String.IsNullOrWhiteSpace(VersionPath) Then Return False
        Dim Name = Path.GetFileName(VersionPath.TrimEnd("\"c, "/"c))
        Return File.Exists(Path.Combine(VersionPath, Name & ".json"))
    End Function

    Private Function CompactVersionPath(VersionPath As String) As String
        Dim FullPath = Path.GetFullPath(VersionPath).TrimEnd("\"c)
        Return If(PclDataImport.ContainsPath(Paths.Base, FullPath), "$" & FullPath.Substring(Paths.Base.Length), FullPath)
    End Function

    Private Sub RememberBinding(Address As Uri, VersionPath As String, Signature As GuidePackSignature)
        If Not VersionExists(VersionPath) Then Throw New IOException("安装完成后未找到游戏版本，请查看下载任务。")
        Dim StoredPath = CompactVersionPath(VersionPath)
        Directory.CreateDirectory(Path.Combine(VersionPath, "PCL"))
        File.WriteAllText(Path.Combine(VersionPath, "PCL", "CAUMC-source.json"), New JObject From {{"name", Path.GetFileName(Uri.UnescapeDataString(Address.AbsolutePath))}}.ToString())
        SyncLock ImportedLock
            Dim Bindings = ReadBindings()
            Bindings(GuidePackUpdates.Key(Address)) = New JObject From {
                {"path", StoredPath}, {"fingerprint", If(Signature?.Fingerprint, "")}}
            Settings.Set("CaumcGuidePackBindings", Bindings.ToString(Newtonsoft.Json.Formatting.None))
            MarkGuidePackImported(Address)
        End SyncLock
    End Sub

    Friend Function GuideCandidate(Address As Uri) As String
        SyncLock ImportedLock
            Return ExpandVersionPath(CStr(TryCast(ReadBindings()(GuidePackUpdates.Key(Address)), JObject)?("path")))
        End SyncLock
    End Function

    Friend Sub SelectGuidePack(Address As Uri)
        Dim VersionPath As String
        SyncLock ImportedLock
            VersionPath = ExpandVersionPath(CStr(TryCast(ReadBindings()(GuidePackUpdates.Key(Address)), JObject)?("path")))
        End SyncLock
        If Not VersionExists(VersionPath) Then Return
        Dim GameFolder = Directory.GetParent(Directory.GetParent(VersionPath).FullName).FullName & "\"
        RunInUiWait(Sub()
                        McFolderSelected = GameFolder
                        McInstanceSelected = New McInstance(VersionPath)
                        McFolderListLoader.Start(IsForceRestart:=True)
                        McInstanceListLoader.Start(GameFolder, IsForceRestart:=True)
                        Hint("整合包已就绪 · " & McInstanceSelected.Name & "，点击启动游戏即可", HintType.Green)
                    End Sub)
    End Sub

    Friend Function KnownGameFolders() As IEnumerable(Of String)
        Dim Folders As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase) From {CaumcGameDirectory, McFolderSelected}
        For Each Folder In McFolderList.ToArray()
            Folders.Add(Folder.Location)
        Next
        For Each Entry In Settings.Get(Of String)("LaunchFolders").Split("|"c)
            If Entry.Contains(">") Then Folders.Add(Entry.AfterFirst(">").Replace("$", Paths.Base))
        Next
        Return Folders.Where(Function(Folder) Path.IsPathRooted(Folder) AndAlso Directory.Exists(Folder)).ToList()
    End Function

    Private Function FindExisting(Signature As GuidePackSignature, Token As CancellationToken) As String
        If Signature Is Nothing Then Return Nothing
        Dim Candidates As New List(Of String)()
        Dim DefaultIsolation = Settings.Get(Of Integer)("LaunchArgumentIndieV2")
        For Each Folder In KnownGameFolders()
            Token.ThrowIfCancellationRequested()
            Dim VersionPath = Path.Combine(Folder, "versions", Signature.VersionName)
            Dim DefaultIsolated = DefaultIsolation = 1 OrElse DefaultIsolation = 3 OrElse DefaultIsolation = 4
            If DefaultIsolation = 2 AndAlso VersionExists(VersionPath) Then
                Try
                    Dim Json = JObject.Parse(File.ReadAllText(Path.Combine(VersionPath, Signature.VersionName & ".json")))
                    DefaultIsolated = CStr(Json("type")) <> "release"
                Catch ex As Exception
                    Continue For
                End Try
            End If
            If GuidePackIdentity.Matches(Signature, VersionPath, Folder, DefaultIsolated, Token) AndAlso
                Not Candidates.Any(Function(Item) PathUtils.IsSame(Item, VersionPath)) Then Candidates.Add(VersionPath)
        Next
        If Candidates.Count = 0 Then Return Nothing
        If Candidates.Count = 1 Then Return Candidates(0)
        Dim Choices As JObject
        SyncLock ImportedLock
            Try
                Choices = JObject.Parse(Settings.Get(Of String)("CaumcGuidePackChoices"))
            Catch ex As Newtonsoft.Json.JsonException
                Choices = New JObject()
            End Try
        End SyncLock
        Dim SavedPath = ExpandVersionPath(CStr(Choices(Signature.Fingerprint)))
        Dim Saved = Candidates.FirstOrDefault(Function(Item) PathUtils.IsSame(Item, SavedPath))
        If Saved IsNot Nothing Then Return Saved
        Dim Choice = ExistingVersionPicker(Candidates)
        If Choice Is Nothing OrElse Not Candidates.Contains(Choice) Then Throw New OperationCanceledException()
        Token.ThrowIfCancellationRequested()
        SyncLock ImportedLock
            Choices(Signature.Fingerprint) = CompactVersionPath(Choice)
            Settings.Set("CaumcGuidePackChoices", Choices.ToString(Newtonsoft.Json.Formatting.None))
        End SyncLock
        Return Choice
    End Function

    Friend Function PickExistingVersion(Candidates As IReadOnlyList(Of String), Optional Title As String = "选择已有的模组服版本") As String
        Dim Choice As Integer? = Nothing
        RunInUiWait(Sub()
                        Dim Options As New List(Of IMyRadio)()
                        For Each Item In Candidates
                            Dim Radio As New MyRadioBox With {.Text = Path.GetFileName(Item) & vbCrLf & Directory.GetParent(Directory.GetParent(Item).FullName).FullName,
                                .ToolTip = Item, .Margin = New Thickness(0, 0, 0, 8)}
                            Radio.LabText.TextWrapping = TextWrapping.Wrap
                            Radio.LabText.MaxWidth = 420
                            Options.Add(Radio)
                        Next
                        Choice = MyMsgBoxSelect(Options, Title, "使用此版本", "取消")
                    End Sub)
        Return If(Choice.HasValue, Candidates(Choice.GetValueOrDefault()), Nothing)
    End Function

    Private Function ReadImportedPacks() As HashSet(Of String)
        Try
            Return New HashSet(Of String)(JArray.Parse(Settings.Get(Of String)("CaumcImportedGuidePacks")).Values(Of String)(), StringComparer.Ordinal)
        Catch ex As Exception
            Logger.Warn(ex, "读取已导入的模组服整合包记录失败")
            Return New HashSet(Of String)(StringComparer.Ordinal)
        End Try
    End Function

    Friend Sub MarkGuidePackImported(Address As Uri)
        SyncLock ImportedLock
            Dim Imported = ReadImportedPacks()
            If Imported.Add(GuidePackUpdates.Key(Address)) Then Settings.Set("CaumcImportedGuidePacks", New JArray(Imported.OrderBy(Function(Key) Key)).ToString(Newtonsoft.Json.Formatting.None))
        End SyncLock
    End Sub

    Friend Function GuidePackIgnored(Address As Uri) As Boolean
        SyncLock ImportedLock
            Return JArray.Parse(Settings.Get(Of String)("CaumcIgnoredGuidePacks")).Values(Of String)().Contains(GuidePackUpdates.Key(Address))
        End SyncLock
    End Function

    Friend Sub IgnoreGuidePack(Address As Uri)
        SyncLock ImportedLock
            Dim Keys = New HashSet(Of String)(JArray.Parse(Settings.Get(Of String)("CaumcIgnoredGuidePacks")).Values(Of String)(), StringComparer.Ordinal)
            Keys.Add(GuidePackUpdates.Key(Address))
            Settings.Set("CaumcIgnoredGuidePacks", New JArray(Keys.OrderBy(Function(Key) Key)).ToString(Newtonsoft.Json.Formatting.None))
        End SyncLock
    End Sub

    Public Sub CheckGuidePacksAtStartup(OldImport As LoaderCombo(Of String))
        If Interlocked.Exchange(StartupStarted, 1) <> 0 Then Return
        StartupCheck = System.Threading.Tasks.Task.Run(
            Async Function()
                Try
                    If OldImport IsNot Nothing Then Await WaitForPackTask(OldImport).ConfigureAwait(False)
                    Await CaumcLauncherUpdate.CheckAtStartupAsync().ConfigureAwait(False)
                    Await CaumcServers.CheckUpdatesAsync().ConfigureAwait(False)
                Catch ex As Exception
                    Logger.Warn(ex, "启动时检查模组服整合包失败，下次启动将重试")
                Finally
                    CaumcLauncherUpdate.FinishStartupChecks()
                End Try
            End Function)
    End Sub

    Friend Async Function CheckGuidePacksAsync(OldImport As LoaderCombo(Of String), Http As HttpClient,
        Ask As Func(Of GuidePackUpdate, System.Threading.Tasks.Task(Of Boolean))) As System.Threading.Tasks.Task
        ' The old import can change the selected game folder; let it settle first.
        If OldImport IsNot Nothing Then Await WaitForPackTask(OldImport).ConfigureAwait(False)
        Dim Guide = GuideCatalog.ForPost(5)
        Dim Service As New ArticleClient(Http, Paths.Base & "PCL\Cache\pack-update-article.json", Guide.Source)
        Dim Snapshot = Await Service.RefreshAsync().ConfigureAwait(False)
        Await GuidePackUpdates.CheckAsync(Snapshot, Http, Function(Address) GuidePackImported(Address) OrElse GuidePackIgnored(Address) OrElse CaumcTaskCenter.HasPendingPack(Address), Ask,
            AddressOf DownloadUpdateAsync, AddressOf MarkGuidePackImported, selectPreferred:=AddressOf SelectGuidePack).ConfigureAwait(False)
    End Function

    Private Async Function DownloadUpdateAsync(Update As GuidePackUpdate) As System.Threading.Tasks.Task(Of Boolean)
        Try
            Dim Loader As LoaderCombo(Of String) = Nothing
            RunInUiWait(Sub() Loader = DownloadGuidePack(Update.Address, Update.FileName))
            If Loader Is Nothing Then Return False
            Return Await WaitForPackTask(Loader).ConfigureAwait(False)
        Catch ex As Exception
            Logger.Warn(ex, "自动导入模组服整合包失败，下次启动将重试")
            Return False
        End Try
    End Function

    Private Async Function WaitForPackTask(Loader As LoaderCombo(Of String)) As System.Threading.Tasks.Task(Of Boolean)
        While Loader.State = LoadState.Waiting OrElse Loader.State = LoadState.Loading
            Await System.Threading.Tasks.Task.Delay(100).ConfigureAwait(False)
        End While
        Return Loader.State = LoadState.Finished
    End Function

    Public Function DownloadGuidePack(Address As Uri, Optional DisplayName As String = Nothing, Optional SavedArchive As String = Nothing) As LoaderCombo(Of String)
        If Not PclDataImport.IsPackLink(5, Address) Then Return Nothing
        If SavedArchive Is Nothing Then
            Dim Installing = CaumcTaskCenter.Snapshot().FirstOrDefault(Function(Item) (Item.State = "running" OrElse Item.NeedsAttention) AndAlso
                CStr(Item.Recipe("type")) = "server-install" AndAlso CStr(Item.Recipe("url")) = Address.AbsoluteUri)
            If Installing IsNot Nothing Then
                CaumcTaskCenter.OpenTask(Installing.Id)
                Return Nothing
            End If
        End If
        Dim Folder = McFolderSelected
        Dim Key = Folder & "|" & GuidePackUpdates.Key(Address)
        If Active.ContainsKey(Key) Then
            Dim Existing As LoaderCombo(Of String) = Nothing
            If Active.TryGetValue(Key, Existing) Then CaumcTaskCenter.OpenTask(Existing.RecoveryId)
            Return Existing
        End If
        If SavedArchive Is Nothing Then
            Dim Pending = CaumcTaskCenter.Snapshot().FirstOrDefault(Function(Item) Item.NeedsAttention AndAlso
                CStr(Item.Recipe("type")) = "guide-pack" AndAlso CStr(Item.Recipe("url")) = GuidePackUpdates.Key(Address))
            If Pending IsNot Nothing Then
                CaumcTaskCenter.ResumeTask(Pending.Id)
                CaumcTaskCenter.OpenTask(Pending.Id)
                Return Nothing
            End If
        End If
        Dim FileName = If(DisplayName, Path.GetFileName(Uri.UnescapeDataString(Address.AbsolutePath)))
        Dim DownloadPath = If(SavedArchive, Paths.Base & "PCL\Tasks\Packages\" & Guid.NewGuid().ToString("N") & ".zip")
        Dim Loader As New LoaderCombo(Of String)("下载并导入 " & FileName, {
            New LoaderDownload("下载整合包", New List(Of NetFile) From {
                New NetFile(New String() {Address.AbsoluteUri}, DownloadPath, New FileChecker With {.MinSize = 22})
            }) With {.ProgressWeight = 8},
            New LoaderTask(Of String, Integer)("自动导入整合包",
                Sub(Task As LoaderTask(Of String, Integer))
                    Task.CreateCancellationToken().ThrowIfCancellationRequested()
                    If Not PathUtils.IsSame(McFolderSelected, Folder) Then Throw New IOException("游戏下载目录已改变，请重新点击整合包链接。")
                    Dim Signature As GuidePackSignature
                    Using Archive = FileUtils.OpenZip(DownloadPath)
                        Signature = GuidePackIdentity.Read(Archive, Task.CreateCancellationToken())
                    End Using
                    Dim Existing = FindExisting(Signature, Task.CreateCancellationToken())
                    If Existing IsNot Nothing Then
                        Task.CreateCancellationToken().ThrowIfCancellationRequested()
                        RememberBinding(Address, Existing, Signature)
                        SelectGuidePack(Address)
                        Return
                    End If
                    Dim Installation As LoaderCombo(Of String)
                    Using CaumcTaskCenter.Suppress(Task.RealParent)
                        Installation = ModpackInstall(DownloadPath, Automatic:=True, PreferredVersion:=Signature?.VersionName)
                    End Using
                    Try
                        Do While Installation.State = LoadState.Loading OrElse Installation.State = LoadState.Waiting
                            Task.CreateCancellationToken().ThrowIfCancellationRequested()
                            Task.Progress = Installation.Progress
                            Thread.Sleep(30)
                        Loop
                        Task.CreateCancellationToken().ThrowIfCancellationRequested()
                        If Installation.State = LoadState.Canceled Then Throw New OperationCanceledException()
                        If Installation.State <> LoadState.Finished Then Throw New IOException("整合包导入失败", Installation.Error)
                        Dim InstalledPath = Installation.Input
                        If Signature IsNot Nothing AndAlso Not VersionExists(InstalledPath) Then InstalledPath = Path.Combine(Installation.Input, Signature.ArchiveRoot.Replace("/"c, "\"c), "versions", Signature.VersionName)
                        If Signature Is Nothing AndAlso Not VersionExists(InstalledPath) AndAlso PclDataImport.ContainsPath(Installation.Input, McFolderSelected) Then
                            InstalledPath = Path.Combine(McFolderSelected, "versions", ReadIni(McFolderSelected & "PCL.ini", "Version"))
                        End If
                        RememberBinding(Address, InstalledPath, Signature)
                        SelectGuidePack(Address)
                    Catch ex As OperationCanceledException
                        Installation.Cancel()
                        Throw
                    End Try
                End Sub) With {.ProgressWeight = 12}
        })
        Loader.OnStateChanged = Sub(Item)
                                    If Item.State = LoadState.Loading Then Return
                                    Dim Removed As LoaderCombo(Of String) = Nothing
                                    Active.TryRemove(Key, Removed)
                                    CaumcTaskState(Item)
                                End Sub
        If Not Active.TryAdd(Key, Loader) Then Return Nothing
        CaumcTaskCenter.Recipe(Loader, New JObject From {{"type", "guide-pack"}, {"url", GuidePackUpdates.Key(Address)}, {"folder", Folder}, {"name", FileName}, {"archive", DownloadPath}})
        Loader.Start(Address.AbsoluteUri)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        FrmMain.BtnExtraDownload.Ribble()
        Hint("开始下载整合包，下载完成后自动导入", HintType.Blue)
        Return Loader
    End Function

    Friend Function VersionTaskInfo(VersionPath As String) As String
        Dim Labels As New List(Of String)(CaumcServers.Store.LabelsForVersion(VersionPath))
        If Labels.Count = 0 Then
            SyncLock ImportedLock
                If ReadBindings().Properties().Any(Function(Entry) PathUtils.IsSame(ExpandVersionPath(CStr(TryCast(Entry.Value, JObject)?("path"))), VersionPath)) Then Labels.Add("模组服整合包 · 已导入")
            End SyncLock
        End If
        Dim Task = CaumcTaskCenter.Snapshot().FirstOrDefault(Function(Item) String.Equals(CStr(Item.Recipe("version"))?.TrimEnd("\"c), VersionPath.TrimEnd("\"c), StringComparison.OrdinalIgnoreCase) OrElse
            String.Equals(CStr(Item.Recipe("request")?("InstanceFolder"))?.TrimEnd("\"c), VersionPath.TrimEnd("\"c), StringComparison.OrdinalIgnoreCase))
        If Task IsNot Nothing AndAlso (Task.State <> "succeeded" OrElse Labels.Count = 0) Then Labels.Add(TaskJournal.StateText(Task.State))
        Dim SourceFile = Path.Combine(VersionPath, "PCL", "CAUMC-source.json")
        If File.Exists(SourceFile) Then
            Try
                Dim Source = JObject.Parse(File.ReadAllText(SourceFile))
                Dim SourceName = CStr(Source("name"))
                If Not String.IsNullOrWhiteSpace(SourceName) AndAlso
                    Not Labels.Any(Function(L) L.StartsWith(SourceName.Trim() & " · ", StringComparison.Ordinal)) Then Labels.Add("来源 " & SourceName.Trim())
            Catch ex As Exception
                Logger.Warn(ex, "读取整合包来源失败")
            End Try
        End If
        Return String.Join(" · ", Labels.Distinct())
    End Function
End Module
