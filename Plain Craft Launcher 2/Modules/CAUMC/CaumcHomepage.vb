Imports PCLCS.CAUMC
Imports System.Threading
Imports System.Windows.Documents

Public NotInheritable Class CaumcHomepage
    Private Shared ReadOnly Client As New HttpClient With {.Timeout = TimeSpan.FromSeconds(15)}
    Private Shared Pending As CancellationTokenSource
    Private Shared Generation As Integer
    Private Shared SelectedPost As Integer = 8
    Friend Shared Property CurrentLoad As System.Threading.Tasks.Task = System.Threading.Tasks.Task.CompletedTask

    Private Shared ReadOnly Headers As New Runtime.CompilerServices.ConditionalWeakTable(Of StackPanel, Action(Of Grid))()

    Friend Shared Sub SetNavigationHost(Target As StackPanel, Host As Border, Content As StackPanel)
        Headers.Add(Target, Sub(Tabs)
            Content.Margin = New Thickness(25, 0, 25, 10)
            Host.Child = Tabs
            Host.Visibility = Visibility.Visible
        End Sub)
    End Sub

    Public Shared Sub Show(Target As StackPanel)
        SelectGuide(Target, SelectedPost)
    End Sub

    Friend Shared Function SelectGuide(Target As StackPanel, PostId As Integer, Optional Http As HttpClient = Nothing) As System.Threading.Tasks.Task
        If Pending IsNot Nothing Then
            Pending.Cancel()
            Pending.Dispose()
        End If
        Pending = New CancellationTokenSource()
        Interlocked.Increment(Generation)
        SelectedPost = PostId
        If PostId = 8 Then
            CurrentLoad = CaumcServerPage.ShowAsync(Target, Pending.Token, Http)
        Else
            CurrentLoad = LoadGuideAsync(Target, GuideCatalog.ForPost(PostId), If(Http, Client))
        End If
        Return CurrentLoad
    End Function

    Friend Shared Function TryNavigateGuide(Target As StackPanel, Address As Uri, Optional Http As HttpClient = Nothing) As Boolean
        Dim Source = If(SelectedPost = 8, ServerCatalog.Source, GuideCatalog.ForPost(SelectedPost).Source)
        Dim PostId = GuideCatalog.ResolvePostId(Address.AbsoluteUri, Source)
        If Not PostId.HasValue Then Return False
        SelectGuide(Target, PostId.Value, Http)
        Dim Parent As DependencyObject = Target
        While Parent IsNot Nothing
            If TypeOf Parent Is ScrollViewer Then
                DirectCast(Parent, ScrollViewer).ScrollToTop()
                Exit While
            End If
            Parent = VisualTreeHelper.GetParent(Parent)
        End While
        Return True
    End Function

    Private Shared Async Function LoadGuideAsync(Target As StackPanel, Guide As GuideDefinition, Http As HttpClient) As System.Threading.Tasks.Task
        Dim ThisGeneration = Generation
        Dim Token = Pending.Token
        Dim Navigate As Action(Of Uri) =
            Sub(Address)
                If Not TryNavigateGuide(Target, Address, If(Http Is Client, Nothing, Http)) Then OpenWebsite(Address.AbsoluteUri)
            End Sub
        Dim Service As New ArticleClient(Http, Paths.Base & "PCL\Cache\" & Guide.CacheFileName, Guide.Source)
        Dim Cached = Service.ReadCache()
        Dim Status = BuildPage(Target, Cached, Guide.PostId, Navigate, Token)
        Status.Text = "正在加载" & Guide.Title & "…"
        Status.Visibility = If(Cached Is Nothing, Visibility.Visible, Visibility.Collapsed)
        Try
            Dim Latest = Await Service.RefreshAsync(Cached, Token)
            If ThisGeneration <> Generation Then Return
            If Not Latest.SameContent(Cached) Then
                Status = BuildPage(Target, Latest, Guide.PostId, Navigate, Token)
            Else
                ' Keep the reader, scroll position, focus, and in-flight images when the article is unchanged.
                DirectCast(Status.Tag, MyIconButton).ToolTip = "刷新" & Guide.Title & " · 上次更新 " & Latest.CheckedAt.ToLocalTime().ToString("MM-dd HH:mm")
            End If
            Status.Visibility = Visibility.Collapsed
        Catch ex As OperationCanceledException
            If ThisGeneration <> Generation Then Return
            Status.Visibility = Visibility.Visible
            Status.Text = "连接超时。" & If(Cached Is Nothing, "请刷新重试，或在浏览器中查看原文。", "正在显示 " & Cached.CheckedAt.ToLocalTime().ToString("MM-dd HH:mm") & " 的缓存。")
        Catch ex As Exception
            If ThisGeneration <> Generation Then Return
            Status.Visibility = Visibility.Visible
            Status.Text = "刷新失败。" & If(Cached Is Nothing, "请刷新重试，或在浏览器中查看原文。", "正在显示 " & Cached.CheckedAt.ToLocalTime().ToString("MM-dd HH:mm") & " 的缓存。")
            Logger.Warn(ex, "获取 CAUMC " & Guide.Title & "失败，已保留有效缓存")
        End Try
    End Function

    Friend Shared Function BuildTabs(Target As StackPanel, Selected As Integer, Navigation As Action(Of Uri),
                                     Optional OnRefresh As Action = Nothing) As MyIconButton
        Target.Children.Clear()
        Dim Tabs As New Grid With {.Name = "CaumcGuideTabs", .Margin = New Thickness(0, 0, 0, 10)}
        Dim Bar As New CaumcGlassSurface With {.Material = "Navigation", .Radius = 14}
        Grid.SetColumnSpan(Bar, GuideCatalog.All.Count + 2)
        Tabs.Children.Add(Bar)
        For Index = 0 To GuideCatalog.All.Count
            Tabs.ColumnDefinitions.Add(New ColumnDefinition())
            Dim Entry = If(Index = 0, Nothing, GuideCatalog.All(Index - 1))
            Dim Id = If(Entry?.PostId, 8)
            Dim Address = If(Entry?.Source, ServerCatalog.Source)
            Dim Tab As New MyButton With {.Text = If(Entry?.Title, "服务器列表"), .Tag = Id, .Height = 34, .IsSegment = True, .IsQuiet = True,
                .TextPadding = New Thickness(1, 0, 1, 0), .Margin = New Thickness(If(Index = 0, 4, 1), 4, 1, 4),
                .ColorType = If(Selected = Id, MyButton.ColorState.Highlight, MyButton.ColorState.Normal)}
            If Selected <> Id Then AddHandler Tab.Click, Sub() Navigation(Address)
            Automation.AutomationProperties.SetName(Tab, Tab.Text & If(Selected = Id, "，已选中", ""))
            Grid.SetColumn(Tab, Index)
            Tabs.Children.Add(Tab)
        Next
        Tabs.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(42)})
        Dim Caption = If(Selected = 8, "刷新服务器列表", "刷新" & GuideCatalog.ForPost(Selected).Title)
        Dim Refresh As New MyIconButton With {.Name = "CaumcRefresh", .ToolTip = Caption, .Width = 30, .Height = 30,
            .HorizontalAlignment = HorizontalAlignment.Center, .VerticalAlignment = VerticalAlignment.Center, .Focusable = True,
            .Theme = MyIconButton.Themes.Black, .LogoScale = 0.74,
            .Logo = "M21 3V10H14L16.9 7.1A7 7 0 1 0 18.8 14H21A9.2 9.2 0 1 1 18.5 5.5Z"}
        If OnRefresh Is Nothing Then OnRefresh = Sub() Navigation(GuideCatalog.ForPost(Selected).Source)
        AddHandler Refresh.Click, Sub() OnRefresh()
        AddHandler Refresh.KeyDown, Sub(Sender, Args)
            If Args.Key <> Key.Enter AndAlso Args.Key <> Key.Space Then Return
            Args.Handled = True
            If Not Args.IsRepeat Then OnRefresh()
        End Sub
        Automation.AutomationProperties.SetName(Refresh, Caption)
        Grid.SetColumn(Refresh, GuideCatalog.All.Count + 1)
        Tabs.Children.Add(Refresh)
        Dim Place As Action(Of Grid) = Nothing
        If Headers.TryGetValue(Target, Place) Then
            Place(Tabs)
        Else
            Target.Children.Add(Tabs)
        End If
        Return Refresh
    End Function

    Friend Shared Function BuildPage(Target As StackPanel, Snapshot As ArticleSnapshot, Optional PostId As Integer = 2, Optional Navigate As Action(Of Uri) = Nothing, Optional Token As CancellationToken = Nothing) As TextBlock
        Dim Guide = GuideCatalog.ForPost(PostId)
        Dim DefaultNavigation As Action(Of Uri) = If(Navigate,
            Sub(Address)
                If Not TryNavigateGuide(Target, Address) Then OpenWebsite(Address.AbsoluteUri)
            End Sub)
        Dim Navigation As Action(Of Uri) =
            Sub(Address)
                If PclDataImport.IsPackLink(Guide.PostId, Address) Then
                    DownloadGuidePack(Address)
                Else
                    DefaultNavigation(Address)
                End If
            End Sub
        Dim Refresh = BuildTabs(Target, PostId, Navigation)
        If Snapshot IsNot Nothing AndAlso Snapshot.CheckedAt <> DateTimeOffset.MinValue Then
            Refresh.ToolTip = "刷新" & Guide.Title & " · 上次更新 " & Snapshot.CheckedAt.ToLocalTime().ToString("MM-dd HH:mm")
        End If
        ' Images change the article height asynchronously. A fixed-height card animation
        ' can clip later images and prevent the outer scroller from reaching them.
        Dim Card As New MyCard With {.Margin = New Thickness(0, 0, 0, 15), .UseAnimation = False, .GlassMaterial = "Navigation"}
        Dim Body As New StackPanel With {.Margin = New Thickness(16, 10, 16, 16)}
        AddGuideTools(Body, Guide)
        Dim Status As New TextBlock With {.TextWrapping = TextWrapping.Wrap, .FontSize = 12, .Margin = New Thickness(4, 0, 0, 8)}
        Status.Tag = Refresh
        Status.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1")
        Body.Children.Add(Status)
        If Snapshot IsNot Nothing Then
            Dim Document As New FlowDocument With {.PagePadding = New Thickness(0), .FontSize = 13.5, .LineHeight = 22}
            Document.SetResourceReference(FlowDocument.ForegroundProperty, "ColorBrush1")
            If PostId = 6 AndAlso Not Snapshot.Nodes.Concat(Snapshot.Nodes.SelectMany(Function(N) Descendants(N))).
                Any(Function(N) N.Kind = "link" AndAlso N.Url.TrimEnd("/"c).Equals(CaumcSkinSite.TrimEnd("/"c), StringComparison.OrdinalIgnoreCase)) Then
                Dim Intro As New Paragraph()
                AppendInline(Intro.Inlines, New ArticleNode With {.Kind = "link", .Url = CaumcSkinSite,
                    .Children = New List(Of ArticleNode) From {New ArticleNode With {.Text = "前往 CAU 皮肤站"}}}, Guide.Source, Navigation)
                Document.Blocks.Add(Intro)
            End If
            AppendBlocks(Document.Blocks, Snapshot.Nodes, Guide.Source, Navigation, Token)
            Dim Reader As New RichTextBox With {.Document = Document, .IsReadOnly = True, .IsDocumentEnabled = True,
                .BorderThickness = New Thickness(0), .Background = Brushes.Transparent, .Padding = New Thickness(0),
                .VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, .HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                .IsUndoEnabled = False}
            AddHandler Reader.RequestBringIntoView,
                Sub(Sender, Args)
                    Dim Link = TryCast(Args.TargetObject, Hyperlink)
                    If Link Is Nothing Then Return
                    ' WPF forwards a content-element focus request without its text bounds. In this
                    ' outer scroller that reveals the whole reader's top, moving the link before
                    ' mouse-up. Reveal only the link, also preserving keyboard navigation.
                    Args.Handled = True
                    Dim Bounds = Link.ContentStart.GetCharacterRect(LogicalDirection.Forward)
                    Bounds.Union(Link.ContentEnd.GetCharacterRect(LogicalDirection.Backward))
                    If Not Bounds.IsEmpty Then Reader.BringIntoView(Bounds)
                End Sub
            Body.Children.Add(Reader)
        End If
        Card.Children.Add(Body)
        Target.Children.Add(Card)
        Return Status
    End Function

    Private Shared Sub AddGuideTools(Body As StackPanel, Guide As GuideDefinition)
        Dim Bar As New Grid With {.Name = "CaumcGuideActions", .Margin = New Thickness(0, 0, 0, 8)}
        Bar.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
        Bar.ColumnDefinitions.Add(New ColumnDefinition())
        Bar.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
        Dim Tips As New TextBlock With {.Name = "CaumcGuideTips", .TextWrapping = TextWrapping.Wrap, .LineHeight = 22,
            .Margin = New Thickness(5, 0, 5, 12), .FontSize = 13,
            .Text = "1. 在左侧登录。主服务器需要 CAU 账号，注册后请先创建角色。" & vbCrLf &
                    "2. 打开「服务器列表」，点「进入服务器」。缺少游戏版本时，选「安装并进入」。" & vbCrLf &
                    "3. 已有整合包？把文件拖进启动器，导入后从左侧启动游戏。"}
        Tips.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1")
        Dim Toggle = ToolButton(Bar, 0, "新手引导")
        Toggle.Width = 72
        Dim Display As Action(Of Boolean) = Sub(Show)
            Tips.Visibility = If(Show, Visibility.Visible, Visibility.Collapsed)
            Toggle.Text = If(Show, "收起引导", "新手引导")
        End Sub
        Display(Not Settings.Get(Of Boolean)("CaumcGuideDismissed"))
        AddHandler Toggle.Click, Sub()
            Dim Show = Tips.Visibility <> Visibility.Visible
            Settings.Set("CaumcGuideDismissed", Not Show)
            Display(Show)
        End Sub
        If Guide.PostId = 5 Then
            Dim Import = ToolButton(Bar, 1, "导入本地整合包")
            Import.Margin = New Thickness(6, 0, 6, 0)
            AddHandler Import.Click, Sub() ModpackInstall()
        End If
        Dim Original = ToolButton(Bar, 2, "浏览器查看原文")
        Original.Tag = Guide.Source.AbsoluteUri
        AddHandler Original.Click, Sub() OpenWebsite(Guide.Source.AbsoluteUri)
        Body.Children.Add(Bar)
        Body.Children.Add(Tips)
    End Sub

    Private Shared Function ToolButton(Bar As Grid, Column As Integer, Caption As String) As MyButton
        Dim Control As New MyButton With {.Text = Caption, .IsQuiet = True, .Height = 30, .TextPadding = New Thickness(8, 0, 8, 0),
            .HorizontalAlignment = HorizontalAlignment.Left}
        Control.LabText.FontSize = 12
        Grid.SetColumn(Control, Column)
        Bar.Children.Add(Control)
        Return Control
    End Function

    Private Shared Sub AppendBlocks(Blocks As BlockCollection, Nodes As IEnumerable(Of ArticleNode), Source As Uri, Navigate As Action(Of Uri), Optional Token As CancellationToken = Nothing)
        Dim PendingParagraph As Paragraph = Nothing
        For Each Node In Nodes
            If Node.Kind = "text" AndAlso String.IsNullOrWhiteSpace(Node.Text) AndAlso PendingParagraph Is Nothing Then Continue For
            If {"text", "link", "bold", "italic", "code", "break", "image"}.Contains(Node.Kind) Then
                If PendingParagraph Is Nothing Then
                    PendingParagraph = New Paragraph With {.Margin = New Thickness(0, 0, 0, 10)}
                    Blocks.Add(PendingParagraph)
                End If
                AppendInline(PendingParagraph.Inlines, Node, Source, Navigate, Token)
                Continue For
            End If
            PendingParagraph = Nothing
            Select Case Node.Kind
                Case "paragraph", "heading", "pre", "quote"
                    If Node.Kind = "quote" Then
                        Dim Section As New Section With {.Padding = New Thickness(12, 4, 0, 4), .BorderThickness = New Thickness(3, 0, 0, 0), .Margin = New Thickness(0, 4, 0, 12)}
                        Section.SetResourceReference(Section.BorderBrushProperty, "ColorBrush5")
                        AppendBlocks(Section.Blocks, Node.Children, Source, Navigate, Token)
                        Blocks.Add(Section)
                    Else
                        Dim Para As New Paragraph With {.Margin = New Thickness(0, 0, 0, 10)}
                        If Node.Kind = "heading" Then
                            Para.FontSize = If(Node.Level = 1, 23, If(Node.Level = 2, 19, 16))
                            Para.FontWeight = FontWeights.SemiBold
                            Para.Margin = New Thickness(0, 12, 0, 10)
                        End If
                        If Node.Kind = "pre" Then
                            Para.FontFamily = New FontFamily("Consolas")
                            Para.Inlines.Add(New Run(Node.Text))
                        Else
                            For Each Child In Node.Children
                                AppendInline(Para.Inlines, Child, Source, Navigate, Token)
                            Next
                        End If
                        Blocks.Add(Para)
                    End If
                Case "list", "orderedlist"
                    Dim List As New System.Windows.Documents.List With {.MarkerStyle = If(Node.Kind = "list", TextMarkerStyle.Disc, TextMarkerStyle.Decimal), .Margin = New Thickness(0, 0, 0, 10), .Padding = New Thickness(22, 0, 0, 0)}
                    For Each Child In Node.Children.Where(Function(Item) Item.Kind = "item")
                        Dim Item As New ListItem()
                        AppendBlocks(Item.Blocks, Child.Children, Source, Navigate, Token)
                        If Item.Blocks.Count = 0 Then Item.Blocks.Add(New Paragraph())
                        List.ListItems.Add(Item)
                    Next
                    Blocks.Add(List)
                Case "table"
                    Dim Table As New Table With {.CellSpacing = 0, .Margin = New Thickness(0, 4, 0, 12)}
                    Dim Group As New TableRowGroup()
                    For Each Row In Descendants(Node).Where(Function(Item) Item.Kind = "row")
                        Dim RenderedRow As New TableRow()
                        For Each Cell In Row.Children.Where(Function(Item) Item.Kind = "cell")
                            Dim RenderedCell As New TableCell With {.Padding = New Thickness(6), .BorderThickness = New Thickness(0.5)}
                            RenderedCell.SetResourceReference(TableCell.BorderBrushProperty, "ColorBrush5")
                            AppendBlocks(RenderedCell.Blocks, Cell.Children, Source, Navigate, Token)
                            If RenderedCell.Blocks.Count = 0 Then RenderedCell.Blocks.Add(New Paragraph())
                            RenderedRow.Cells.Add(RenderedCell)
                        Next
                        Group.Rows.Add(RenderedRow)
                    Next
                    Table.RowGroups.Add(Group)
                    Blocks.Add(Table)
                Case "rule"
                    Dim Para As New Paragraph With {.BorderThickness = New Thickness(0, 0, 0, 1), .Margin = New Thickness(0, 6, 0, 12)}
                    Para.SetResourceReference(Paragraph.BorderBrushProperty, "ColorBrush6")
                    Blocks.Add(Para)
                Case Else
                    AppendBlocks(Blocks, Node.Children, Source, Navigate, Token)
            End Select
        Next
    End Sub

    Private Shared Iterator Function Descendants(Node As ArticleNode) As IEnumerable(Of ArticleNode)
        For Each Child In Node.Children
            Yield Child
            For Each Grandchild In Descendants(Child)
                Yield Grandchild
            Next
        Next
    End Function

    Private Shared Sub AppendInline(Inlines As InlineCollection, Node As ArticleNode, Source As Uri, Navigate As Action(Of Uri), Optional Token As CancellationToken = Nothing)
        Select Case Node.Kind
            Case "text"
                Inlines.Add(New Run(Node.Text))
            Case "break"
                Inlines.Add(New LineBreak())
            Case "code", "pre"
                Inlines.Add(New Run(Node.Text) With {.FontFamily = New FontFamily("Consolas")})
            Case "image"
                Dim Url = ArticleParser.SafeUrl(Node.Url, Source)
                If Url = "" Then Return
                Inlines.Add(New InlineUIContainer(CaumcGuideImage.Create(New Uri(Url), Node.Text, Lifetime:=Token)))
            Case Else
                Dim Span As Span
                Select Case Node.Kind
                    Case "bold" : Span = New Bold()
                    Case "italic" : Span = New Italic()
                    Case "link"
                        Dim Url = ArticleParser.SafeUrl(Node.Url, Source)
                        If Url = "" Then
                            Span = New Span()
                        Else
                            Dim Link As New Hyperlink With {.NavigateUri = New Uri(Url)}
                            AddHandler Link.RequestNavigate, Sub(Sender, Args)
                                                                 Args.Handled = True
                                                                 Navigate(Args.Uri)
                                                             End Sub
                            Span = Link
                        End If
                    Case Else : Span = New Span()
                End Select
                For Each Child In Node.Children
                    AppendInline(Span.Inlines, Child, Source, Navigate, Token)
                Next
                Inlines.Add(Span)
        End Select
    End Sub
End Class
