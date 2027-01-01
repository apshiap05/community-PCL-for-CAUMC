Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Media.Imaging

Friend NotInheritable Class CaumcGuideImage
    Private Const Limit As Integer = 8 * 1024 * 1024
    Private Shared ReadOnly Slots As New SemaphoreSlim(3, 3)
    Private Shared ReadOnly Validators As New ConcurrentDictionary(Of String, Tuple(Of String, DateTimeOffset?))()
    Private Shared ReadOnly Http As New HttpClient(New HttpClientHandler With {.MaxConnectionsPerServer = 6}) With {.Timeout = TimeSpan.FromSeconds(30)}

    Friend Shared Function Create(Address As Uri, Alternative As String, Optional Client As HttpClient = Nothing, Optional Lifetime As CancellationToken = Nothing) As FrameworkElement
        Dim Host As New StackPanel With {.MaxWidth = 700, .HorizontalAlignment = HorizontalAlignment.Left, .Margin = New Thickness(0, 6, 0, 6)}
        Dim Picture As New Image With {.MaxWidth = 700, .Stretch = Stretch.Uniform, .StretchDirection = StretchDirection.DownOnly,
            .HorizontalAlignment = HorizontalAlignment.Left, .Visibility = Visibility.Collapsed}
        Automation.AutomationProperties.SetName(Picture, Alternative)
        Dim Status As New TextBlock With {.Text = "正在加载图片……", .TextWrapping = TextWrapping.Wrap, .FontSize = 12, .MaxWidth = 600}
        Status.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray3")
        Host.Children.Add(Picture)
        Host.Children.Add(Status)
        Picture.Tag = LoadAsync(Picture, Status, Address, If(Client, Http), Lifetime)
        Return Host
    End Function

    Private Shared Function Decode(Bytes As Byte()) As BitmapImage
        ' Never put a deferred network BitmapImage into an InlineUIContainer: its late
        ' decoder can leave a valid-sized but unpainted image in the FlowDocument.
        Using Stream As New MemoryStream(Bytes, False)
            Dim Bitmap As New BitmapImage()
            Bitmap.BeginInit()
            Bitmap.CacheOption = BitmapCacheOption.OnLoad
            Bitmap.DecodePixelWidth = 1400
            Bitmap.StreamSource = Stream
            Bitmap.EndInit()
            Bitmap.Freeze()
            Return Bitmap
        End Using
    End Function

    Private Shared Async Function LoadAsync(Picture As Image, Status As TextBlock, Address As Uri, Client As HttpClient, Lifetime As CancellationToken) As Task
        Dim Cache As String
        Using Hash = System.Security.Cryptography.SHA256.Create()
            Cache = Paths.Base & "PCL\Cache\Images\" & BitConverter.ToString(Hash.ComputeHash(Encoding.UTF8.GetBytes(Address.AbsoluteUri))).Replace("-", "") & ".img"
        End Using
        Try
            Await Slots.WaitAsync(Lifetime)
            Try
                Dim Cached As BitmapImage = Await Task.Run(Function()
                    Try
                        If File.Exists(Cache) AndAlso New FileInfo(Cache).Length <= Limit Then Return Decode(File.ReadAllBytes(Cache))
                    Catch
                        ' A bad cache must not block a fresh download.
                    End Try
                    Return Nothing
                End Function, Lifetime)
                Lifetime.ThrowIfCancellationRequested()
                If Cached IsNot Nothing Then Show(Picture, Status, Cached)
                Using Cancel = CancellationTokenSource.CreateLinkedTokenSource(Lifetime)
                    Cancel.CancelAfter(TimeSpan.FromSeconds(30))
                    Dim Fresh = Await DownloadAsync(Client, Address, Cache, Cached IsNot Nothing, Cancel.Token)
                    Lifetime.ThrowIfCancellationRequested()
                    If Fresh IsNot Nothing Then Show(Picture, Status, Fresh)
                End Using
            Finally
                Slots.Release()
            End Try
        Catch ex As Exception
            If Lifetime.IsCancellationRequested Then Return
            Status.Text = If(Picture.Source Is Nothing, "图片加载失败，请刷新重试，或点击「浏览器查看原文」。", "图片更新失败，正在显示缓存。")
            Status.Visibility = Visibility.Visible
            Logger.Warn(ex, "加载指南图片失败：" & Address.Host)
        End Try
    End Function

    Private Shared Sub Show(Picture As Image, Status As TextBlock, Frame As BitmapImage)
        Picture.Source = Frame
        Picture.Visibility = Visibility.Visible
        Status.Visibility = Visibility.Collapsed
    End Sub

    Private Shared Async Function DownloadAsync(Client As HttpClient, Address As Uri, Cache As String, HasCache As Boolean, Token As CancellationToken) As Task(Of BitmapImage)
        Using Request As New HttpRequestMessage(HttpMethod.Get, Address)
            Request.Headers.UserAgent.ParseAdd("PCL-for-CAUMC")
            Dim Metadata As Tuple(Of String, DateTimeOffset?) = Nothing
            If HasCache AndAlso Validators.TryGetValue(Cache, Metadata) Then
                If Not String.IsNullOrEmpty(Metadata.Item1) Then Request.Headers.TryAddWithoutValidation("If-None-Match", Metadata.Item1)
                Request.Headers.IfModifiedSince = Metadata.Item2
            End If
            Using Response = Await Client.SendAsync(Request, HttpCompletionOption.ResponseHeadersRead, Token).ConfigureAwait(False)
                If Response.StatusCode = HttpStatusCode.NotModified AndAlso HasCache Then Return Nothing
                Response.EnsureSuccessStatusCode()
                If Response.Content.Headers.ContentLength > Limit Then Throw New InvalidDataException("图片过大")
                Using Stream = Await Response.Content.ReadAsStreamAsync().ConfigureAwait(False), Buffer As New MemoryStream(),
                    Abort = Token.Register(Sub() Stream.Dispose())
                    Dim Block(16383) As Byte
                    While True
                        Dim Count = Await Stream.ReadAsync(Block, 0, Block.Length, Token).ConfigureAwait(False)
                        If Count = 0 Then Exit While
                        If Buffer.Length + Count > Limit Then Throw New InvalidDataException("图片过大")
                        Buffer.Write(Block, 0, Count)
                    End While
                    Token.ThrowIfCancellationRequested()
                    Dim Bytes = Buffer.ToArray()
                    Return Await Task.Run(Function()
                        Dim Bitmap = Decode(Bytes)
                        Token.ThrowIfCancellationRequested()
                        Try
                            Directory.CreateDirectory(IO.Path.GetDirectoryName(Cache))
                            Dim Pending = Cache & "." & Guid.NewGuid().ToString("N") & ".new"
                            Try
                                File.WriteAllBytes(Pending, Bytes)
                                SyncLock Validators
                                    Token.ThrowIfCancellationRequested()
                                    If File.Exists(Cache) Then
                                        File.Replace(Pending, Cache, Nothing)
                                    Else
                                        File.Move(Pending, Cache)
                                    End If
                                    If Validators.Count >= 128 Then Validators.Clear()
                                    Validators(Cache) = Tuple.Create(Response.Headers.ETag?.ToString(), Response.Content.Headers.LastModified)
                                End SyncLock
                            Finally
                                File.Delete(Pending)
                            End Try
                        Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                            Logger.Warn(ex, "保存指南图片缓存失败")
                        End Try
                        Return Bitmap
                    End Function, Token).ConfigureAwait(False)
                End Using
            End Using
        End Using
    End Function
End Class
