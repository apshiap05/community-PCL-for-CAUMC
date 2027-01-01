Public Class PageSpeedLeft
    Private LastRevision As Long = -1
    Private Idle As Boolean
    Private ReadOnly Watch As New Threading.DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(500)}
    Public Sub New()
        InitializeComponent()
        LabProgress.Text = "空闲" : LabFile.Text = "0" : LabThread.Text = "0"
        If Not ModeDebug Then
            For Index = 12 To 15
                RowDefinitions(Index).Height = New GridLength(0)
            Next
        End If
        AddHandler Watch.Tick, Sub() Watcher()
    End Sub
    Private Sub Page_Loaded() Handles Me.Loaded
        LastRevision = -1
        Watcher() : Watch.Start()
    End Sub
    Private Sub Page_Unloaded() Handles Me.Unloaded
        Watch.Stop()
    End Sub
    Private Sub Watcher()
        If FrmMain Is Nothing OrElse FrmMain.PageCurrent <> FormMain.PageType.TaskManager Then Return
        Dim CurrentRevision = CaumcTaskCenter.Revision
        If Idle AndAlso LastRevision = CurrentRevision AndAlso NetManager.FileRemain = 0 AndAlso NetManager.Speed = 0 AndAlso NetTaskThreadCount = 0 Then Return
        LastRevision = CurrentRevision
        Dim AllTasks = CaumcTaskCenter.Snapshot()
        Dim Tasks = AllTasks.Where(Function(Item) Item.State = "running").ToList()
        Idle = Tasks.Count = 0 AndAlso NetTaskThreadCount = 0 AndAlso NetManager.Speed = 0 AndAlso
            Not AllTasks.Any(Function(Item) Item.NeedsAttention OrElse CStr(Item.Recipe("type")) = "launcher-update")
        LabProgress.Text = If(Tasks.Count = 0, "空闲", Math.Floor(Tasks.Average(Function(Item) Item.Progress) * 100).ToString() & " %")
        LabSpeed.Text = StringUtils.FormatByteSize(NetManager.Speed) & "/s"
        LabFile.Text = Math.Max(0, NetManager.FileRemain).ToString()
        LabThread.Text = NetTaskThreadCount & " / " & NetTaskThreadLimit
        FrmSpeedRight?.RefreshTasks(AllTasks)
    End Sub
    Public Sub TaskRefresh(Loader As LoaderBase)
        RunInUi(Sub() FrmSpeedRight?.RefreshTasks())
    End Sub
    Public Sub TaskRemove(Loader As Object)
        ' The durable record remains available after native loaders leave the taskbar.
    End Sub
End Class
