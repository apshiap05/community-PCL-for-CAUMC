Imports PCLCS.CAUMC

Public Class PageSpeedRight
    Private Filter As String = "all"
    Private ReadOnly Rows As New Dictionary(Of String, TaskRow)()
    Private Class TaskRow
        Public ReadOnly Card As New MyCard With {.Margin = New Thickness(0, 0, 0, 10), .UseAnimation = False}
        Public ReadOnly Dot As New Shapes.Ellipse With {.Width = 7, .Height = 7, .VerticalAlignment = VerticalAlignment.Center}
        Public ReadOnly Title As New TextBlock With {.FontSize = 15, .FontWeight = FontWeights.SemiBold, .TextWrapping = TextWrapping.Wrap}
        Public ReadOnly Status As New TextBlock With {.FontSize = 13, .FontWeight = FontWeights.SemiBold, .Margin = New Thickness(6, 0, 0, 0)}
        Public ReadOnly Stage As New TextBlock With {.TextWrapping = TextWrapping.Wrap, .FontSize = 12, .VerticalAlignment = VerticalAlignment.Center}
        Public ReadOnly Progress As New ProgressBar With {.Height = 4, .Maximum = 1, .Margin = New Thickness(0, 9, 0, 0)}
        Public ReadOnly Message As New TextBlock With {.TextTrimming = TextTrimming.CharacterEllipsis, .Margin = New Thickness(0, 5, 0, 0)}
        Public ReadOnly Actions As New WrapPanel With {.HorizontalAlignment = HorizontalAlignment.Right}
        Public Signature As String
        Public Displayed As DateTimeOffset
        Public LastReady As Boolean
        Public Sub New()
            Dim Body As New StackPanel With {.Margin = New Thickness(16, 13, 16, 11)}
            Dim Heading As New DockPanel()
            Dim Mark As New StackPanel With {.Orientation = Orientation.Horizontal, .VerticalAlignment = VerticalAlignment.Center,
                .Margin = New Thickness(12, 0, 0, 0)}
            Mark.Children.Add(Dot)
            Mark.Children.Add(Status)
            DockPanel.SetDock(Mark, Dock.Right)
            Heading.Children.Add(Mark)
            Title.Foreground = New SolidColorBrush(Color.FromRgb(24, 47, 75))
            Stage.Foreground = New SolidColorBrush(Color.FromRgb(54, 73, 95))
            Heading.Children.Add(Title)
            Body.Children.Add(Heading)
            Dim Tools As New DockPanel With {.Margin = New Thickness(0, 4, 0, 0)}
            DockPanel.SetDock(Actions, Dock.Right)
            Tools.Children.Add(Actions)
            Tools.Children.Add(Stage)
            Body.Children.Add(Tools)
            Body.Children.Add(Progress)
            Body.Children.Add(Message)
            Card.Children.Add(Body)
        End Sub
    End Class

    Private TargetId As String
    Private Sub Init() Handles Me.Loaded
        RefreshTasks()
        RevealTarget()
    End Sub

    Friend Sub ShowTask(Id As String)
        TargetId = Id
        ChangeFilter(FilterAll, EventArgs.Empty)
        If IsLoaded Then RevealTarget()
    End Sub

    Private Sub RevealTarget()
        If String.IsNullOrEmpty(TargetId) Then Return
        Dispatcher.BeginInvoke(Windows.Threading.DispatcherPriority.ContextIdle, Sub()
            If Not IsLoaded OrElse String.IsNullOrEmpty(TargetId) Then Return
            Dim Row As TaskRow = Nothing
            If Rows.TryGetValue(TargetId, Row) AndAlso Row.Card.IsVisible Then Row.Card.BringIntoView()
            TargetId = Nothing
        End Sub)
    End Sub

    Private Sub ChangeFilter(Sender As Object, Args As EventArgs) Handles FilterAll.Click, FilterActive.Click, FilterPending.Click, FilterHistory.Click
        Filter = If(Sender Is FilterActive, "active", If(Sender Is FilterPending, "pending", If(Sender Is FilterHistory, "history", "all")))
        For Each Button In {FilterAll, FilterActive, FilterPending, FilterHistory}
            Button.ColorType = If(Button Is Sender, MyButton.ColorState.Highlight, MyButton.ColorState.Normal)
        Next
        RefreshTasks()
    End Sub

    Public Sub RefreshTasks(Optional Snapshot As List(Of TaskRecord) = Nothing)
        Dim Items = If(Snapshot, CaumcTaskCenter.Snapshot())
        Dim VisibleCount = 0
        Dim Position = 0
        If Rows.Count > Items.Count Then
            Dim Remaining = Items.Select(Function(Item) Item.Id).ToHashSet()
            For Each Id In Rows.Keys.Where(Function(Key) Not Remaining.Contains(Key)).ToList()
                PanMain.Children.Remove(Rows(Id).Card)
                Rows.Remove(Id)
            Next
        End If
        For Each Item In Items
            Dim Row As TaskRow = Nothing
            If Not Rows.TryGetValue(Item.Id, Row) Then
                Row = New TaskRow()
                Row.Card.Tag = Item.Id
                Rows.Add(Item.Id, Row)
                PanMain.Children.Insert(Position, Row.Card)
            End If
            Position += 1
            Dim Running = Item.State = "running"
            Dim Ready = Item.State = "succeeded" AndAlso CStr(Item.Recipe("type")) = "launcher-update" AndAlso
                LauncherUpdates.VersionOf(CStr(Item.Recipe("version"))) > CaumcLauncherUpdate.CurrentVersion AndAlso File.Exists(CStr(Item.Recipe("archive")))
            Dim Visible = Filter = "all" OrElse (Filter = "active" AndAlso Running) OrElse
                (Filter = "pending" AndAlso (Item.NeedsAttention OrElse Ready)) OrElse
                (Filter = "history" AndAlso Not Ready AndAlso (Item.State = "succeeded" OrElse Item.State = "canceled"))
            Row.Card.Visibility = If(Visible, Visibility.Visible, Visibility.Collapsed)
            If Not Visible Then Continue For
            VisibleCount += 1
            If Not Running AndAlso Not Item.NeedsAttention AndAlso Row.Displayed = Item.Updated AndAlso Row.LastReady = Ready Then Continue For
            Row.Displayed = Item.Updated
            Row.LastReady = Ready
            Dim Native = CStr(Item.Recipe("type")) = "native"
            Dim State = If(Ready, "待安装", TaskJournal.StateText(Item.State))
            Dim ShowProgress = Running OrElse (Item.NeedsAttention AndAlso Item.Progress > 0 AndAlso Not Native)
            Row.Title.Text = Item.Name
            Row.Status.Text = State & If(ShowProgress, "   " & Math.Floor(Item.Progress * 100).ToString() & "%", "")
            Dim Detail = If(Running, Item.Stage, Item.Created.ToLocalTime().ToString("MM-dd HH:mm"))
            Row.Stage.Text = String.Join("  ·  ", {Item.Kind, Detail}.Where(Function(Part) Not String.IsNullOrWhiteSpace(Part) AndAlso Part <> State AndAlso Part <> Item.Name).Distinct())
            Row.Progress.Visibility = If(ShowProgress, Visibility.Visible, Visibility.Collapsed)
            Row.Progress.Value = Item.Progress
            Dim Message As String = ""
            If Item.State = "failed" Then
                Message = If(Item.Error, "").Split({ControlChars.Cr, ControlChars.Lf}, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
            ElseIf Item.NeedsAttention AndAlso Native Then
                Message = "请返回原页面重新执行这项操作。"
            End If
            Row.Message.Text = Message
            Row.Message.Visibility = If(String.IsNullOrWhiteSpace(Message), Visibility.Collapsed, Visibility.Visible)
            Dim CanPause = Running AndAlso CaumcTaskCenter.CanPause(Item)
            Dim CanResume = Item.NeedsAttention AndAlso CaumcTaskCenter.CanResume(Item)
            Dim Signature = Item.State & "|" & CanPause.ToString() & "|" & CanResume.ToString() & "|" & Ready.ToString() & "|" & Item.Error
            If Row.Signature = Signature Then Continue For
            Row.Signature = Signature
            Row.Status.SetResourceReference(TextBlock.ForegroundProperty, If(Item.State = "failed", "ColorBrushRedDark", If(Running OrElse Item.NeedsAttention OrElse Ready, "GlassAccentInk", "ColorBrush1")))
            Select Case Item.State
                Case "succeeded"
                    Row.Dot.Fill = New SolidColorBrush(If(Ready, Color.FromRgb(29, 105, 193), Color.FromRgb(8, 132, 99)))
                Case "canceled"
                    Row.Dot.Fill = New SolidColorBrush(Color.FromRgb(94, 111, 132))
                Case "failed"
                    Row.Dot.Fill = New SolidColorBrush(Color.FromRgb(201, 60, 53))
                Case Else
                    Row.Dot.Fill = New SolidColorBrush(If(Running, Color.FromRgb(29, 105, 193), Color.FromRgb(177, 111, 14)))
            End Select
            Row.Actions.Children.Clear()
            If Item.State = "failed" OrElse (Native AndAlso Item.NeedsAttention) Then
                AddAction(Row, "诊断与日志", Sub() CaumcTaskCenter.ShowDiagnostics(Item))
            ElseIf Item.State = "succeeded" AndAlso Not Ready Then
                AddAction(Row, "导出日志", Sub() CaumcTaskCenter.ExportLog(Item))
            End If
            If Running Then
                AddAction(Row, "取消任务", Sub() CaumcTaskCenter.StopTask(Item.Id, False))
            ElseIf Item.NeedsAttention Then
                AddAction(Row, If(Native, "标记为已处理", "放弃恢复"), Sub()
                    If Not Native AndAlso MyMsgBox("将清除这项任务的下载进度，保留已安装的游戏。", "放弃恢复？", "放弃恢复", "取消") <> 1 Then Return
                    CaumcTaskCenter.StopTask(Item.Id, False)
                End Sub)
            End If
            If CanPause Then AddAction(Row, "暂停", Sub() CaumcTaskCenter.StopTask(Item.Id, True), True)
            If CanResume Then AddAction(Row, If(Item.State = "failed", "重试", "继续"), Sub() CaumcTaskCenter.ResumeTask(Item.Id), True)
            If Ready Then AddAction(Row, "安装更新", AddressOf CaumcLauncherUpdate.InstallReady, True)
        Next
        EmptyCard.Visibility = If(VisibleCount = 0, Visibility.Visible, Visibility.Collapsed)
        EmptyText.Text = If(Items.Count = 0, "还没有任务", If(Filter = "pending", "没有待处理的任务", If(Filter = "active", "没有正在进行的任务", "没有已结束的任务")))
    End Sub

    Private Shared Sub AddAction(Row As TaskRow, Caption As String, Action As Action, Optional Main As Boolean = False)
        Dim Button As New MyButton With {.Text = Caption, .Height = 30, .IsQuiet = Not Main, .IsPrimary = Main,
            .TextPadding = New Thickness(10, 0, 10, 0), .MinWidth = If(Main, 66, 0), .Margin = New Thickness(6, 0, 0, 0)}
        Button.LabText.FontSize = 12
        Automation.AutomationProperties.SetName(Button, Caption & "，" & Row.Title.Text)
        AddHandler Button.Click, Sub() Action()
        Row.Actions.Children.Add(Button)
    End Sub
End Class
