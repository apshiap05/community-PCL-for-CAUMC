Imports System.Windows.Media.Animation
Imports System.Windows.Media.Imaging
Imports System.Windows.Threading

' Photos are WPF resources in the executable, independent of the source folder.
' Keep only the current and next decoded frame; the shared glass scene samples
' this visual, so every page and control follows the same crossfade.
Public Class CaumcGlassBackdrop
    Inherits FrameworkElement

    Private Const ResourceRoot As String = "/Plain Craft Launcher 2;component/Resources/Backgrounds/"
    Private Shared ReadOnly PhotoNames As String() = ReadPhotoNames()
    Private ReadOnly Rotation As New DispatcherTimer(DispatcherPriority.Background) With {.Interval = TimeSpan.FromSeconds(5)}
    Private CurrentPhoto As BitmapSource
    Private NextPhoto As BitmapSource
    Private CurrentIndex As Integer
    Private NextIndex As Integer
    Private Owner As Window
    Private PhotoRequest As Integer
    Private Decoding As Boolean
    Private ReadOnly Shade As New SolidColorBrush(Color.FromArgb(25, 15, 31, 50))
    Private ReadOnly FrameClip As New RectangleGeometry()
    Friend Shared ReadOnly FadeProperty As DependencyProperty = DependencyProperty.Register("Fade", GetType(Double), GetType(CaumcGlassBackdrop),
        New FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender))

    Public Sub New()
        CurrentPhoto = LoadPhoto(0)
        AddHandler Rotation.Tick, AddressOf RotateAsync
        AddHandler Loaded, AddressOf AttachWindow
        AddHandler Unloaded, AddressOf DetachWindow
        AddHandler IsVisibleChanged, Sub() UpdateRotation()
    End Sub

    Private Shared Function ReadPhotoNames() As String()
        Using Reader As New IO.StreamReader(Application.GetResourceStream(New Uri(ResourceRoot & "index.txt", UriKind.Relative)).Stream)
            Dim Names = Reader.ReadToEnd().Split({ChrW(10), ChrW(13)}, StringSplitOptions.RemoveEmptyEntries)
            If Names.Length = 0 OrElse Names.Any(Function(Name) Not System.Text.RegularExpressions.Regex.IsMatch(Name, "^scene-[0-9]+\.jpg$")) Then
                Throw New IO.InvalidDataException("内嵌背景图片目录无效")
            End If
            Return Names
        End Using
    End Function

    Private Shared Function LoadPhoto(Index As Integer) As BitmapSource
        Using Stream = Application.GetResourceStream(New Uri(ResourceRoot & PhotoNames(Index), UriKind.Relative)).Stream
            Return Decode(Stream)
        End Using
    End Function

    Private Shared Function Decode(Stream As IO.Stream) As BitmapSource
        Dim Image As New BitmapImage()
        Image.BeginInit()
        Image.CacheOption = BitmapCacheOption.OnLoad
        Image.StreamSource = Stream
        Image.EndInit()
        Image.Freeze()
        Return Image
    End Function

    Private Async Sub RotateAsync(Sender As Object, Args As EventArgs)
        If Decoding OrElse NextPhoto IsNot Nothing OrElse Not Rotation.IsEnabled Then Return
        Dim Request = PhotoRequest
        Dim Index = (CurrentIndex + 1) Mod PhotoNames.Length
        Decoding = True
        Try
            ' WPF resource lookup stays on the dispatcher. Only decode the compressed frame on a worker.
            Using Encoded As New IO.MemoryStream()
                Using Source = Application.GetResourceStream(New Uri(ResourceRoot & PhotoNames(Index), UriKind.Relative)).Stream
                    Source.CopyTo(Encoded)
                End Using
                Encoded.Position = 0
                Dim Frame = Await System.Threading.Tasks.Task.Run(Function() Decode(Encoded))
                If Request <> PhotoRequest OrElse Not Rotation.IsEnabled OrElse NextPhoto IsNot Nothing Then Return
                NextIndex = Index
                NextPhoto = Frame
                StartTransition(SystemParameters.ClientAreaAnimation)
            End Using
        Catch ex As Exception
            Logger.Warn(ex, "读取下一张背景照片失败，保留当前背景")
        Finally
            Decoding = False
        End Try
    End Sub

    Private Sub AttachWindow(sender As Object, e As RoutedEventArgs)
        Owner = Window.GetWindow(Me)
        If Owner IsNot Nothing Then AddHandler Owner.StateChanged, AddressOf OwnerStateChanged
        UpdateRotation()
    End Sub

    Private Sub DetachWindow(sender As Object, e As RoutedEventArgs)
        Rotation.Stop()
        CompleteTransition()
        If Owner IsNot Nothing Then RemoveHandler Owner.StateChanged, AddressOf OwnerStateChanged
        Owner = Nothing
    End Sub

    Private Sub OwnerStateChanged(sender As Object, e As EventArgs)
        UpdateRotation()
    End Sub

    Friend Sub UpdateRotation()
        If IsLoaded AndAlso IsVisible AndAlso Opacity > 0 AndAlso Owner IsNot Nothing AndAlso Owner.WindowState <> WindowState.Minimized AndAlso PhotoNames.Length > 1 Then
            Rotation.Start()
        Else
            Rotation.Stop()
            PhotoRequest += 1
            CompleteTransition()
        End If
    End Sub

    Friend Sub AdvancePhoto(Optional Animate As Boolean = True)
        If NextPhoto IsNot Nothing OrElse PhotoNames.Length < 2 Then Return
        NextIndex = (CurrentIndex + 1) Mod PhotoNames.Length
        PhotoRequest += 1
        NextPhoto = LoadPhoto(NextIndex)
        StartTransition(Animate)
    End Sub

    Private Sub StartTransition(Animate As Boolean)
        If Animate Then
            Dim Transition As New DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.2)) With {.FillBehavior = FillBehavior.Stop}
            AddHandler Transition.Completed, Sub() CompleteTransition()
            BeginAnimation(FadeProperty, Transition)
        Else
            CompleteTransition()
        End If
    End Sub

    Friend Sub CompleteTransition()
        BeginAnimation(FadeProperty, Nothing)
        If NextPhoto IsNot Nothing Then
            CurrentPhoto = NextPhoto
            CurrentIndex = NextIndex
            NextPhoto = Nothing
        End If
        SetValue(FadeProperty, 0.0)
        InvalidateVisual()
    End Sub

    Protected Overrides Sub OnRender(Context As DrawingContext)
        MyBase.OnRender(Context)
        If ActualWidth <= 0 OrElse ActualHeight <= 0 Then Return
        Dim Bounds As New Rect(0, 0, ActualWidth, ActualHeight)
        If FrameClip.Rect <> Bounds Then FrameClip.Rect = Bounds
        Context.PushClip(FrameClip)
        DrawPhoto(Context, CurrentPhoto)
        If NextPhoto IsNot Nothing Then
            Context.PushOpacity(Math.Max(0, Math.Min(1, CDbl(GetValue(FadeProperty)))))
            DrawPhoto(Context, NextPhoto)
            Context.Pop()
        End If
        Context.DrawRectangle(Shade, Nothing, Bounds)
        Context.Pop()
    End Sub

    Private Sub DrawPhoto(Context As DrawingContext, Photo As BitmapSource)
        Dim Scale = Math.Max(ActualWidth / Photo.PixelWidth, ActualHeight / Photo.PixelHeight)
        Dim Width = Photo.PixelWidth * Scale, Height = Photo.PixelHeight * Scale
        Context.DrawImage(Photo, New Rect((ActualWidth - Width) / 2, (ActualHeight - Height) / 2, Width, Height))
    End Sub

    Friend ReadOnly Property PhotoCount As Integer
        Get
            Return PhotoNames.Length
        End Get
    End Property
    Friend ReadOnly Property CurrentPhotoName As String
        Get
            Return PhotoNames(CurrentIndex)
        End Get
    End Property
    Friend ReadOnly Property CachedPhotoCount As Integer
        Get
            Return If(CurrentPhoto Is Nothing, 0, 1) + If(NextPhoto Is Nothing, 0, 1)
        End Get
    End Property
    Friend ReadOnly Property RotationRunning As Boolean
        Get
            Return Rotation.IsEnabled
        End Get
    End Property
End Class
