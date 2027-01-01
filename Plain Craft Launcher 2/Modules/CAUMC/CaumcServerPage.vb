Imports PCLCS.CAUMC
Imports System.Windows.Threading
Imports Work = System.Threading.Tasks.Task

Friend Module CaumcServerPage


    Private Function Label(Caption As String, Optional Size As Double = 12, Optional Bold As Boolean = False) As TextBlock
        Dim Item As New TextBlock With {.Text = Caption, .TextWrapping = TextWrapping.Wrap, .FontSize = Size,
            .FontWeight = If(Bold, FontWeights.SemiBold, FontWeights.Normal), .VerticalAlignment = VerticalAlignment.Center}
        Item.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1")
        Return Item
    End Function

    Private Function Button(Caption As String, Clicked As Action, Optional Primary As Boolean = False) As MyButton
        Dim Item As New MyButton With {.Text = Caption, .IsPrimary = Primary, .IsQuiet = Not Primary,
            .Height = If(Primary, 34, 28), .TextPadding = New Thickness(If(Primary, 12, 8), 0, If(Primary, 12, 8), 0),
            .VerticalAlignment = VerticalAlignment.Center}
        Item.LabText.FontSize = If(Primary, 13, 12)
        AddHandler Item.Click, Sub() Clicked()
        Return Item
    End Function

    Private Function DockRight(Item As UIElement, Panel As DockPanel) As UIElement
        DockPanel.SetDock(Item, Dock.Right)
        Panel.Children.Add(Item)
        Return Item
    End Function

    Friend Async Function ShowAsync(Target As StackPanel, Token As CancellationToken, Optional TestHttp As HttpClient = Nothing) As Work
        Dim Navigate As Action(Of Uri) = Sub(Address)
            If Not CaumcHomepage.TryNavigateGuide(Target, Address, TestHttp) Then OpenWebsite(Address.AbsoluteUri)
        End Sub
        Dim Refresh As MyIconButton = Nothing
        Dim Status = Label("正在读取服务器列表…", 13)
        Status.Margin = New Thickness(15, 11, 15, 11)
        Dim Notice As New MyCard With {.UseAnimation = False, .GlassMaterial = "Navigation", .Margin = New Thickness(0, 0, 0, 10)}
        Notice.Children.Add(Status)
        Dim List As New StackPanel With {.Name = "CaumcServerList"}
        Dim Rows As New List(Of ServerRow)
        Dim Lifetime As CancellationTokenSource = Nothing
        Dim Timer As New DispatcherTimer With {.Interval = TimeSpan.FromSeconds(2)}
        Dim Update As Action = Sub()
            If Token.IsCancellationRequested Then
                Timer.Stop()
                Return
            End If
            If Not List.IsVisible OrElse FrmMain.WindowState = WindowState.Minimized OrElse Rows.Count = 0 Then Return
            Dim Tasks = CaumcTaskCenter.Snapshot(True)
            For Each Row In Rows
                Row.Tick(Tasks)
            Next
        End Sub
        AddHandler Timer.Tick, Sub() Update()
        AddHandler List.Loaded, Sub()
            Timer.Start()
            Update()
        End Sub
        AddHandler List.Unloaded, Sub() Timer.Stop()
        Dim Display As Action(Of ArticleSnapshot, Boolean) = Sub(Snapshot, Fresh)
            Dim Servers = ServerCatalog.Read(Snapshot)
            Dim Expanded = Rows.Where(Function(Row) Row.IsExpanded).Select(Function(Row) CStr(Row.Card.Tag)).ToList()
            Lifetime?.Cancel()
            Lifetime?.Dispose()
            Lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token)
            List.Children.Clear()
            Rows.Clear()
            Dim Tasks = CaumcTaskCenter.Snapshot(True)
            For Each Server In Servers
                Dim Row As New ServerRow(Server, Fresh, Lifetime.Token, Navigate, Fresh AndAlso TestHttp Is Nothing, Tasks)
                Rows.Add(Row)
                List.Children.Add(Row.Card)
                If Expanded.Contains(Server.Key) Then Row.Toggle()
            Next
            Dim Time = Snapshot.CheckedAt.ToLocalTime().ToString("MM-dd HH:mm")
            Refresh.ToolTip = "刷新服务器列表 · 上次更新 " & Time
            Status.Text = "列表更新失败，显示 " & Time & " 的缓存。仅可进入已匹配的服务器。"
            Notice.Visibility = If(Fresh, Visibility.Collapsed, Visibility.Visible)
            Update()
        End Sub
        Dim Reload As Func(Of Boolean, Work) = Async Function(Force)
            If Not Refresh.IsEnabled OrElse Token.IsCancellationRequested Then Return
            Refresh.IsEnabled = False
            Dim Page As ArticleSnapshot = Nothing
            Try
                Page = If(TestHttp Is Nothing, CaumcServers.CachedCatalog(), Nothing)
                If Not Force AndAlso Page IsNot Nothing Then
                    If CaumcServers.IsRecent(Page) Then
                        Display(Page, True)
                        Return
                    End If
                    Try
                        Display(Page, False)
                    Catch Invalid As Exception
                        Logger.Warn(Invalid, "跳过无效的服务器列表缓存")
                        Page = Nothing
                    End Try
                End If
                Status.Text = If(Page Is Nothing, "正在读取服务器列表…",
                    "正在刷新服务器列表，当前显示 " & Page.CheckedAt.ToLocalTime().ToString("MM-dd HH:mm") & " 的缓存。")
                Refresh.ToolTip = "正在刷新服务器列表…"
                Dim Data = If(TestHttp Is Nothing, Await CaumcServers.FetchAsync(Force),
                    Await New ArticleClient(TestHttp, Paths.Base & "PCL\Cache\server-preview.json", ServerCatalog.Source).RefreshAsync(Token))
                If Token.IsCancellationRequested Then Return
                Display(Data, True)
            Catch ex As Exception
                If Token.IsCancellationRequested Then Return
                Logger.Warn(ex, "获取服务器列表失败")
                If Page IsNot Nothing Then
                    Try
                        Display(Page, False)
                        Return
                    Catch Invalid As Exception
                        Logger.Warn(Invalid, "无法读取服务器列表缓存")
                    End Try
                End If
                List.Children.Clear()
                Rows.Clear()
                Refresh.ToolTip = "刷新服务器列表"
                Status.Text = "无法读取服务器列表。请检查网络，再点右上角的刷新按钮。"
                Notice.Visibility = Visibility.Visible
            Finally
                Refresh.IsEnabled = True
            End Try
        End Function
        Refresh = CaumcHomepage.BuildTabs(Target, 8, Navigate, Async Sub() Await Reload(True))
        Target.Children.Add(Notice)
        Target.Children.Add(List)
        Await Reload(False)
    End Function

    Private NotInheritable Class ServerRow
        Friend ReadOnly Card As New MyCard With {.GlassMaterial = "Navigation", .UseAnimation = False, .Margin = New Thickness(0, 0, 0, 10)}
        Private ReadOnly Server As CommunityServer
        Private ReadOnly Fresh As Boolean
        Private ReadOnly Lifetime As CancellationToken
        Private ReadOnly Navigate As Action(Of Uri)
        Private ReadOnly Actions As New StackPanel With {.Visibility = Visibility.Collapsed}
        Private ReadOnly Badge As New Border With {.CornerRadius = New CornerRadius(12), .Height = 44, .Width = 44,
            .VerticalAlignment = VerticalAlignment.Center, .Margin = New Thickness(0, 0, 14, 0)}
        Private ReadOnly Body As New StackPanel()
        Private ReadOnly Header As New DockPanel()
        Private ReadOnly Right As New StackPanel With {.Width = 108, .VerticalAlignment = VerticalAlignment.Center, .Margin = New Thickness(8, 0, 0, 0)}
        Private ReadOnly Title As TextBlock
        Private ReadOnly Details As TextBlock
        Private ReadOnly Signal As New Shapes.Ellipse With {.Width = 7, .Height = 7, .VerticalAlignment = VerticalAlignment.Center,
            .Margin = New Thickness(0, 0, 6, 0), .Fill = New SolidColorBrush(Color.FromRgb(94, 111, 132))}
        Private ReadOnly StatusRow As New DockPanel()
        Private ReadOnly Live As TextBlock = Label("正在查询…")
        Private ReadOnly TaskStatus As TextBlock = Label("")
        Private ReadOnly State As TextBlock = Label("")
        Private ReadOnly JoinButton As MyButton
        Private ReadOnly More As MyButton
        Private ReadOnly Arrow As New Shapes.Path With {.Data = Geometry.Parse("M1,1 L5,5 L9,1"), .StrokeThickness = 1.5,
            .StrokeLineJoin = PenLineJoin.Round, .StrokeStartLineCap = PenLineCap.Round, .StrokeEndLineCap = PenLineCap.Round,
            .RenderTransformOrigin = New Point(0.5, 0.5), .HorizontalAlignment = HorizontalAlignment.Right,
            .VerticalAlignment = VerticalAlignment.Center, .Margin = New Thickness(0, 0, 13, 0), .IsHitTestVisible = False}
        Private NextCheck As DateTime = DateTime.MinValue
        Private Querying As Boolean
        Private Busy As Boolean
        Private StateKey As String
        Private ReadOnly AllowQueries As Boolean
        Private Compact As Boolean?
        Private PreviousIcon As Byte()

        Friend Sub New(Definition As CommunityServer, IsFresh As Boolean, Token As CancellationToken, OpenGuide As Action(Of Uri),
                       Ping As Boolean, Tasks As List(Of TaskRecord))
            Server = Definition
            Fresh = IsFresh
            Lifetime = Token
            AllowQueries = Ping
            Navigate = OpenGuide
            Card.Tag = Server.Key
            SetBadge()
            Header.Children.Add(Badge)
            JoinButton = Button("进入服务器", Async Sub() Await RunAsync(ServerAction.Connect), True)
            Right.Children.Add(JoinButton)
            More = Button("查看详情", Sub() Toggle())
            More.TextPadding = New Thickness(0, 0, 12, 0)
            Automation.AutomationProperties.SetName(JoinButton, "进入" & Server.Name)
            Automation.AutomationProperties.SetName(More, "查看" & Server.Name & "详情")
            More.Height = 26
            More.Margin = New Thickness(0, 2, 0, 0)
            Arrow.SetResourceReference(Shapes.Path.StrokeProperty, "GlassAccentInk")
            DirectCast(More.PanFore.Child, Grid).Children.Add(Arrow)
            Right.Children.Add(More)
            DockRight(Right, Header)
            Dim Texts As New StackPanel With {.VerticalAlignment = VerticalAlignment.Center}
            Title = Label(Server.Name, 16, True)
            Title.Foreground = New SolidColorBrush(Color.FromRgb(24, 47, 75))
            Texts.Children.Add(Title)
            Dim Version = Server.EnvironmentName
            If Server.FullPack AndAlso Server.Game = "" AndAlso Server.Season = "" Then
                Version = If(Server.Revision.Length > 0 AndAlso Server.Revision.Length <= 12, "整合包 " & Server.Revision, "当期整合包")
            End If
            If Server.Game <> "" AndAlso Server.Compatible.Split(","c).Contains("任意") Then Version = Server.Game & " · 加载器不限"
            Details = Label(String.Join("  ·  ", {Server.Season, Version, If(Server.RequiresCau, "仅限 CAU 登录", "登录方式不限")}.
                Where(Function(S) S <> "")))
            Details.Foreground = New SolidColorBrush(Color.FromRgb(39, 59, 80))
            Texts.Children.Add(Details)
            Live.Name = "CaumcServerStatus"
            If Not AllowQueries Then Live.Text = "状态未知"
            StatusRow.Children.Add(Signal)
            StatusRow.Children.Add(Live)
            Texts.Children.Add(StatusRow)
            Texts.Children.Add(TaskStatus)
            Header.Children.Add(Texts)
            Body.Children.Add(Header)
            State.Margin = New Thickness(0, 6, 0, 0)
            State.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccentInk")
            Body.Children.Add(State)
            Body.Children.Add(Actions)
            Card.Children.Add(Body)
            ArrangeRow(0)
            AddHandler Card.SizeChanged, Sub() ArrangeRow(Card.ActualWidth)
            UpdateState(Tasks)
            If AllowQueries Then Query()
        End Sub

        Private Sub ArrangeRow(Width As Double)
            ' Do not let an expanded card change the header layout or move the toggle.
            Dim Narrow = Width < 560
            If Compact.HasValue AndAlso Compact.Value = Narrow Then Return
            Compact = Narrow
            If Narrow Then
                Body.Margin = New Thickness(15, 11, 13, 11)
                Badge.Width = 44 : Badge.Height = 44
                Badge.Margin = New Thickness(0, 0, 13, 0)
                Right.Width = 102
                Details.Margin = New Thickness(0, 4, 0, 3)
                Title.FontSize = 16 : Details.FontSize = 12 : Live.FontSize = 12
                JoinButton.Height = 34
            Else
                Body.Margin = New Thickness(21, 17, 19, 17)
                Badge.Width = 52 : Badge.Height = 52
                Badge.Margin = New Thickness(0, 0, 17, 0)
                Right.Width = 112
                Details.Margin = New Thickness(0, 6, 0, 5)
                Title.FontSize = 18 : Details.FontSize = 13 : Live.FontSize = 12.5
                JoinButton.Height = 37
            End If
        End Sub

        Private Sub SetBadge()
            Dim Icon = "M12 2L22 7V17L12 22L2 17V7Z M2 7L12 12L22 7 M12 12V22"
            Dim Ink As Color = Color.FromRgb(28, 89, 162)
            If Server.FullPack Then
                Icon = "M4 9A9 9 0 0 1 20 7L21 9 M21 4V9H16 M20 15A9 9 0 0 1 4 17L3 15 M3 20V15H8"
                Ink = Color.FromRgb(103, 70, 166)
            ElseIf Server.Name.Contains("建筑") Then
                Icon = "M2 21H22 M4 21V4H14V21 M14 10H20V21 M8 8H10 M8 12H10 M8 16H10"
                Ink = Color.FromRgb(6, 109, 91)
            End If
            Dim Tint = Color.FromArgb(220, CByte(222 + Ink.R \ 8), CByte(222 + Ink.G \ 8), CByte(222 + Ink.B \ 8))
            Badge.Background = New LinearGradientBrush(Color.FromArgb(240, 255, 255, 255), Tint, 65)
            Badge.BorderBrush = New SolidColorBrush(Color.FromArgb(130, 255, 255, 255))
            Badge.BorderThickness = New Thickness(1)
            Badge.Child = New Shapes.Path With {.Stretch = Stretch.Uniform, .Width = 23, .Height = 23, .Data = Geometry.Parse(Icon),
                .Stroke = New SolidColorBrush(Ink), .StrokeThickness = 1.8, .StrokeLineJoin = PenLineJoin.Round,
                .StrokeStartLineCap = PenLineCap.Round, .StrokeEndLineCap = PenLineCap.Round}
        End Sub

        Friend Sub Tick(Tasks As List(Of TaskRecord))
            If Lifetime.IsCancellationRequested OrElse Not Card.IsLoaded Then Return
            UpdateState(Tasks)
            If AllowQueries AndAlso Not Querying AndAlso DateTime.UtcNow >= NextCheck Then Query()
        End Sub

        Private Async Sub Query()
            Querying = True
            Try
                Dim Current = Await ServerStatus.QueryAsync(Server.Address, Lifetime)
                If Lifetime.IsCancellationRequested Then Return
                If Current Is Nothing Then
                    ShowUnknown()
                    Return
                End If
                Live.Text = If(Current.Online < 0, "在线", Current.Online & If(Current.Capacity > 0, " / " & Current.Capacity, "") & " 人在线") &
                    "  ·  " & Current.Latency & " ms"
                Live.Foreground = New SolidColorBrush(Color.FromRgb(3, 83, 68))
                Signal.Fill = New SolidColorBrush(Color.FromRgb(8, 132, 99))
                If Current.Icon IsNot Nothing AndAlso (PreviousIcon Is Nothing OrElse Not PreviousIcon.SequenceEqual(Current.Icon)) Then
                    ' An invalid favicon should never turn a successful ping into an unknown status.
                    Try
                        Using Stream As New MemoryStream(Current.Icon)
                            Dim Picture As New Media.Imaging.BitmapImage()
                            Picture.BeginInit()
                            Picture.CacheOption = Media.Imaging.BitmapCacheOption.OnLoad
                            Picture.StreamSource = Stream
                            Picture.DecodePixelWidth = 64
                            Picture.EndInit()
                            Picture.Freeze()
                            Badge.Child = Nothing
                            Badge.Background = New ImageBrush(Picture)
                        End Using
                        PreviousIcon = Current.Icon
                    Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is FormatException OrElse TypeOf ex Is NotSupportedException OrElse TypeOf ex Is ArgumentException
                        Logger.Warn(ex, "服务器图标无法显示，沿用默认图标")
                    End Try
                ElseIf Current.Icon Is Nothing AndAlso PreviousIcon IsNot Nothing Then
                    PreviousIcon = Nothing
                    SetBadge()
                End If
            Catch ex As OperationCanceledException
            Catch ex As Exception
                If Not Lifetime.IsCancellationRequested Then
                    ShowUnknown()
                End If
                Logger.Warn(ex, "读取服务器状态失败")
            Finally
                NextCheck = DateTime.UtcNow.AddSeconds(30)
                Querying = False
            End Try
        End Sub

        Private Sub ShowUnknown()
            Live.Text = "状态未知"
            Live.Foreground = New SolidColorBrush(Color.FromRgb(54, 73, 95))
            Signal.Fill = New SolidColorBrush(Color.FromRgb(94, 111, 132))
        End Sub

        Private Sub UpdateState(Optional Tasks As List(Of TaskRecord) = Nothing)
            If Busy Then Return
            Dim Entry = Store.Get(Server)
            Dim Linked = Entry.Current(Server) AndAlso VersionExists(Entry.Folder)
            Dim Job = CaumcServers.PendingTaskFor(Server, Tasks)
            Dim PendingTask = Job IsNot Nothing
            If PendingTask Then
                Dim Progress = If(Job.Progress > 0, "  ·  " & CInt(Math.Floor(Job.Progress * 100)) & "%", "")
                TaskStatus.Text = If(Job.State = "running", "正在准备" & Progress,
                    If(Job.State = "failed", "准备失败，可在任务中重试", TaskJournal.StateText(Job.State) & Progress))
                TaskStatus.SetResourceReference(TextBlock.ForegroundProperty, If(Job.State = "failed", "ColorBrushRedDark", "GlassAccentInk"))
            End If
            Dim Key = String.Join("|", {Entry.Folder, Entry.Ignored, Entry.Revision, Linked.ToString(), PendingTask.ToString(), Entry.Bound.ToString()})
            If StateKey = Key Then Return
            StateKey = Key
            TaskStatus.Visibility = If(PendingTask, Visibility.Visible, Visibility.Collapsed)
            StatusRow.Visibility = If(PendingTask, Visibility.Collapsed, Visibility.Visible)
            JoinButton.Text = If(PendingTask, "查看任务", If(Server.Maintenance, "维护中", "进入服务器"))
            Automation.AutomationProperties.SetName(JoinButton, Server.Name & "，" & JoinButton.Text)
            JoinButton.IsEnabled = PendingTask OrElse (Not Server.Maintenance AndAlso Server.CanInstall AndAlso (Fresh OrElse Linked))
            State.Text = If(Server.Issue <> "", Server.Issue,
                If(PendingTask OrElse Linked OrElse Server.Maintenance, "",
                If(Not Fresh, "尚未匹配游戏版本，请联网后刷新。",
                   If(Entry.Folder <> "" AndAlso Server.HasResource AndAlso Not Entry.Current(Server),
                      "有新版" & If(Server.FullPack, "整合包", "模组包") & "　" & ResourceLabel(Server), ""))))
            State.Visibility = If(State.Text.Length > 0, Visibility.Visible, Visibility.Collapsed)
            If IsExpanded Then BuildActions()
        End Sub

        Friend ReadOnly Property IsExpanded As Boolean
            Get
                Return Actions.Visibility = Visibility.Visible
            End Get
        End Property

        Friend Sub Toggle()
            Dim Opening = Not IsExpanded
            If Opening Then BuildActions()
            Actions.Visibility = If(Opening, Visibility.Visible, Visibility.Collapsed)
            More.Text = If(Opening, "收起", "查看详情")
            Automation.AutomationProperties.SetName(More, More.Text & "，" & Server.Name)
            Arrow.RenderTransform = New RotateTransform(If(Opening, 180, 0))
            If Opening AndAlso More.IsLoaded Then
                Actions.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Sub()
                    If IsExpanded AndAlso Actions.IsVisible Then Card.BringIntoView()
                End Sub)
            End If
        End Sub

        Private Sub Add(Group As WrapPanel, Caption As String, Clicked As Action, Optional Danger As Boolean = False)
            Dim Control = Button(Caption, Clicked)
            If Danger Then Control.ColorType = MyButton.ColorState.Red
            Control.Margin = New Thickness(0, 2, 4, 0)
            Group.Children.Add(Control)
        End Sub

        Private Function Detail(Caption As String, Value As String) As DockPanel
            Dim Panel As New DockPanel With {.MinHeight = 25, .Margin = New Thickness(0, 0, 4, 0)}
            Dim Key = Label(Caption, 12)
            Key.Width = 82
            Key.Foreground = New SolidColorBrush(Color.FromRgb(54, 73, 95))
            Panel.Children.Add(Key)
            Panel.Children.Add(Label(Value, 13))
            Return Panel
        End Function

        Private Sub BuildActions()
            Actions.Children.Clear()
            Dim Entry = Store.Get(Server)
            Dim PendingTask = CaumcServers.Pending(Server)
            Dim Line As New Border With {.Height = 1, .Margin = New Thickness(0, 10, 0, 8)}
            Line.SetResourceReference(Border.BackgroundProperty, "GlassControlStroke")
            Actions.Children.Add(Line)
            If Server.Description <> "" Then
                Dim About = Label(Server.Description, 13)
                About.Margin = New Thickness(0, 0, 0, 8)
                Actions.Children.Add(About)
            End If
            Dim Links As New DockPanel()
            Dim CopyAddress = Button("复制地址", Sub() ClipboardSet(Server.Address))
            DockRight(CopyAddress, Links)
            Links.Children.Add(Detail("服务器地址", Server.Address))
            Actions.Children.Add(Links)
            If Server.Compatible <> "" AndAlso Server.Game <> "" Then Actions.Children.Add(Detail("默认安装", Server.EnvironmentName))
            If Server.HasResource Then Actions.Children.Add(Detail(If(Server.FullPack, "整合包", "模组包"), ResourceLabel(Server)))
            If Entry.Folder <> "" Then Actions.Children.Add(Detail(If(Entry.Current(Server), "游戏版本", "上次使用"), Path.GetFileName(Entry.Folder)))
            Dim Group As New WrapPanel With {.Margin = New Thickness(-8, 3, -6, -1)}
            If Not PendingTask AndAlso Fresh AndAlso Server.CanInstall Then
                Add(Group, If(Entry.Folder = "", "手动选择版本", "更换游戏版本"), Async Sub() Await RunAsync(ServerAction.SelectVersion))
                Add(Group, If(Entry.Folder = "", "安装但不启动", "另装独立版本"), Async Sub() Await RunAsync(ServerAction.NewCopy))
                If Server.HasResource Then Add(Group, If(Server.FullPack, "从本地整合包安装", "从本地模组包安装"), Async Sub() Await RunAsync(ServerAction.LocalArchive))
            End If
            If Entry.Current(Server) AndAlso VersionExists(Entry.Folder) Then
                If Not PendingTask AndAlso Server.HasResource Then Add(Group, "完整校验", Async Sub() Await RunAsync(ServerAction.Verify))
                Add(Group, "打开版本目录", Sub() OpenExplorer(Entry.Folder & "\"))
            End If
            If Server.Guide <> "" AndAlso Not GuideCatalog.ResolvePostId(Server.Guide, ServerCatalog.Source).HasValue Then
                Add(Group, "查看服务器说明", Sub() Navigate(New Uri(Server.Guide)))
            End If
            If Entry.Ignored = Server.RevisionKey Then
                Add(Group, "恢复更新提醒", Sub()
                    Dim Item = Store.Get(Server)
                    Item.Ignored = ""
                    Store.Save(Server, Item)
                    UpdateState()
                End Sub)
            End If
            If Not PendingTask AndAlso Entry.Folder <> "" Then
                Dim Unlink = If(Entry.Bound, "解除关联", "清除版本选择")
                Add(Group, Unlink, Sub()
                    If MyMsgBox("下次进入时重新选择版本。" & If(Entry.Bound, "将停止此服的更新提醒。", "") & "已安装的游戏和存档会保留。",
                                Server.Name, Unlink, "取消") = 1 Then
                        Store.Save(Server, New ServerEntry())
                        UpdateState()
                    End If
                End Sub, True)
            End If
            If Group.Children.Count > 0 Then Actions.Children.Add(Group)
        End Sub

        Private Async Function RunAsync(Mode As ServerAction) As Work
            If Busy Then Return
            Busy = True
            JoinButton.IsEnabled = False
            JoinButton.Text = "正在检查…"
            Actions.IsEnabled = False
            Try
                Await CaumcServers.ActAsync(Server, Fresh, Mode, Lifetime)
            Finally
                Busy = False
                Actions.IsEnabled = True
                StateKey = Nothing
                UpdateState()
            End Try
        End Function
    End Class
End Module
