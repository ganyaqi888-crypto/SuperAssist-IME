using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace SuperAssist;

public sealed class ScanPanel : UserControl, IDisposable
{
    public event Action<string>? Translate;
    private readonly Button open = MakeButton("打开图片");
    private readonly Button screen = MakeButton("屏幕框选");
    private readonly Button paste = MakeButton("粘贴图片");
    private readonly Button run = MakeButton("识别整图");
    private readonly Button all = MakeButton("取消框选");
    private readonly Button cancel = MakeButton("停止");
    private readonly Button copy = MakeButton("复制文字");
    private readonly Button send = MakeButton("转到翻译");
    private readonly Button clear = MakeButton("清空");
    private readonly TextBlock status = new()
    {
        Margin = new Thickness(4, 7, 4, 7), TextWrapping = TextWrapping.Wrap,
        Text = "打开图片或粘贴截图后，可拖动框选识字范围。"
    };
    private readonly Canvas preview = new()
    {
        Height = 170, Background = Brushes.WhiteSmoke, ClipToBounds = true,
        Cursor = Cursors.Cross, Margin = new Thickness(4)
    };
    private readonly Image photo = new() { Stretch = Stretch.Fill };
    private readonly Rectangle box = new()
    {
        Stroke = Brushes.RoyalBlue, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(32, 35, 92, 221)),
        IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly TextBox result = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MinHeight = 92, MaxHeight = 210, Padding = new Thickness(8), Margin = new Thickness(4,6,4,8),
        FontSize = 16, IsUndoEnabled = false
    };
    private readonly TextBlock hint;
    private Point? anchor;
    private Int32Rect? selection;
    private CancellationTokenSource? active;
    private bool disposed;
    private BitmapSource? SourceImage => photo.Source as BitmapSource;

    private static Button MakeButton(string label) =>
        new() { Content = label, Margin = new Thickness(4), Padding = new Thickness(12, 6, 12, 6) };

    public ScanPanel()
    {
        preview.Children.Add(photo);
        preview.Children.Add(box);
        var view = new StackPanel { Margin = new Thickness(12) };
        Content = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        screen.Tag="primary";
        screen.ToolTip="仅处理所选区域，松手开始识别，Esc 取消。";
        foreach(var button in new[]{screen,open,paste,all,run,cancel})button.Padding=new Thickness(9,5,9,5);
        hint=new TextBlock{Text="从屏幕、文件或剪贴板添加图片",HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center,Foreground=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Brushes.DimGray,
            IsHitTestVisible=false};

        view.Children.Add(new WrapPanel { Children = { screen, open, paste, all, run, cancel } });
        view.Children.Add(new Grid{Children={preview,hint}});
        view.Children.Add(status);
        view.Children.Add(result);
        view.Children.Add(new WrapPanel { Children = { copy, send, clear } });
        preview.SizeChanged += (_, _) => LayoutImage();
        preview.MouseLeftButtonDown += (_, e) =>
        {
            if (SourceImage == null || active != null || !photo.IsMouseOver) return;
            anchor = e.GetPosition(photo);
            preview.CaptureMouse();
        };
        preview.MouseMove += (_, e) =>
        {
            if (anchor != null && preview.IsMouseCaptured) Drag(e.GetPosition(photo));
        };
        preview.MouseLeftButtonUp += (_, e) =>
        {
            if (anchor == null) return;
            Drag(e.GetPosition(photo));
            preview.ReleaseMouseCapture();
        };
        preview.LostMouseCapture += (_, _) => anchor = null;
        open.Click += async (_, _) =>
        {
            var picker = new OpenFileDialog
            {
                Title = "选择一张图片",
                Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff",
                CheckFileExists = true, Multiselect = false
            };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            string filename = picker.FileName;
            await LoadPhoto(() => Task.Run(() => ReadFile(filename)));
        };
        paste.Click += async (_, _) => await LoadPhoto(() =>
        {
            BitmapSource bitmap = Clipboard.GetImage() ?? throw new InvalidDataException("剪贴板里没有图片。");
            LocalOcr.CheckSize(bitmap);
            var frame = BitmapFrame.Create(bitmap);
            frame.Freeze();
            return Task.FromResult<BitmapSource>(frame);
        });
        screen.Click += async (_, _) =>
        {
            if (disposed || active != null || Window.GetWindow(this) is not { } host) return;
            BitmapSource? captured;
            try
            {
                using var overlay = new ScreenSelection();
                host.Hide();
                captured = overlay.Pick();
            }
            catch (InvalidDataException ex) { status.Text = ex.Message; return; }
            catch { status.Text = "无法读取屏幕选区，请重试或打开图片。"; return; }
            finally { if (!disposed && !Dispatcher.HasShutdownStarted) host.Show(); }
            if (disposed || captured == null) return;
            SetImage(captured);
            await Recognize();
        };
        clear.Click += (_, _) => SetImage(null);
        all.Click += (_, _) => SetImage(SourceImage);
        run.Click += async (_, _) => await Recognize();
        cancel.Click += (_, _) => active?.Cancel();
        IsVisibleChanged += (_, _) => { if (!IsVisible) active?.Cancel(); };
        result.TextChanged += (_, _) => Refresh();
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(result.Text); status.Text = "已复制识别结果。"; }
            catch { status.Text = "剪贴板忙，请稍后重试。"; }
        };
        send.Click += (_, _) => Translate?.Invoke(result.Text);
        Refresh();
    }

    private static BitmapSource ReadFile(string filename)
    {
        using var stream = File.OpenRead(filename);
        if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("请先将图片缩小至 32 MB 以内。");
        var first = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnDemand).Frames[0];
        LocalOcr.CheckSize(first);
        var bitmap = new CachedBitmap(first, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        return bitmap;
    }

    private async Task LoadPhoto(Func<Task<BitmapSource>> load)
    {
        if (disposed || active != null) return;
        using var task = active = new CancellationTokenSource();
        Refresh();
        status.Text = "正在打开图片…";
        try
        {
            var image = await load();
            if (!task.IsCancellationRequested) SetImage(image);
            else status.Text = "已停止。";
        }
        catch (InvalidDataException ex) { status.Text = ex.Message; }
        catch { status.Text = "无法读取图片，请检查文件或重新复制截图。"; }
        finally { active = null; Refresh(); }
    }

    private void Refresh()
    {
        hint.Visibility=SourceImage==null?Visibility.Visible:Visibility.Collapsed;
        bool idle = !disposed && active == null;
        screen.IsEnabled = open.IsEnabled = paste.IsEnabled = clear.IsEnabled = idle;
        preview.IsEnabled = result.IsEnabled = idle;
        all.IsEnabled = idle && selection != null;
        run.Content = selection != null ? "识别选区" : "识别整图";
        run.IsEnabled = idle && SourceImage != null;
        cancel.IsEnabled = active != null;
        copy.IsEnabled = send.IsEnabled = idle && !string.IsNullOrWhiteSpace(result.Text);
    }

    private void SetImage(BitmapSource? image)
    {
        photo.Source = image;
        selection = null;
        anchor = null;
        result.Clear();
        status.Text = image == null ? "请打开图片或粘贴截图。" : "可直接识别整图，也可先在图上拖动框选。";
        LayoutImage();
        Refresh();
    }

    private void LayoutImage()
    {
        box.Visibility = Visibility.Collapsed;
        if (SourceImage is not { } img || preview.ActualWidth <= 0) return;
        double scale = Math.Min(preview.ActualWidth / img.PixelWidth, preview.Height / img.PixelHeight);
        photo.Width = img.PixelWidth * scale;
        photo.Height = img.PixelHeight * scale;
        double left = (preview.ActualWidth - photo.Width) / 2, top = (preview.Height - photo.Height) / 2;
        Canvas.SetLeft(photo, left);
        Canvas.SetTop(photo, top);
        if (selection is not { } area) return;
        Canvas.SetLeft(box, left + area.X * scale);
        Canvas.SetTop(box, top + area.Y * scale);
        box.Width = area.Width * scale;
        box.Height = area.Height * scale;
        box.Visibility = Visibility.Visible;
    }

    private void Drag(Point end)
    {
        if (anchor is not { } from || SourceImage is not { } image || photo.Width <= 0 || photo.Height <= 0) return;
        int X(double x) => Math.Clamp((int)Math.Round(x * image.PixelWidth / photo.Width), 0, image.PixelWidth);
        int Y(double y) => Math.Clamp((int)Math.Round(y * image.PixelHeight / photo.Height), 0, image.PixelHeight);
        int left = X(Math.Min(from.X, end.X)), top = Y(Math.Min(from.Y, end.Y));
        int w = X(Math.Max(from.X, end.X)) - left, h = Y(Math.Max(from.Y, end.Y)) - top;
        selection = w >= 5 && h >= 5 ? new Int32Rect(left, top, w, h) : null;
        result.Clear();
        status.Text = selection != null ? $"已选取 {w} × {h} 像素，请点击「识别选区」。" : "点击「识别整图」开始。";
        LayoutImage();
        Refresh();
    }

    private async Task Recognize()
    {
        if (disposed || active != null || SourceImage is not { } image) return;
        var crop = selection;
        using var task = active = new CancellationTokenSource();
        result.Clear();
        Refresh();
        status.Text = "正在本机识别，请稍候…";
        try
        {
            string text = await Task.Run(() =>
            {
                using var ocr = new LocalOcr(Path.Combine(AppContext.BaseDirectory, "models", "ocr"));
                return ocr.Read(crop is { } area ? new CroppedBitmap(image, area) : image, task.Token);
            }, task.Token);
            task.Token.ThrowIfCancellationRequested();
            result.Text = text;
            status.Text = text.Length == 0 ? "未读到清晰文字，请尝试放大或重新框选。"
                : "可直接修改识别结果。请对照原图核对数字、名称和顺序。";
        }
        catch (OperationCanceledException) { status.Text = "识别已停止。"; }
        catch (InvalidDataException ex) { status.Text = ex.Message; }
        catch { status.Text = "未能识别。请确认已安装识字模型，或换一张清晰图片。"; }
        finally { active = null; Refresh(); }
    }

    public void Dispose()
    {
        disposed = true;
        active?.Cancel();
        SetImage(null);
    }
}
