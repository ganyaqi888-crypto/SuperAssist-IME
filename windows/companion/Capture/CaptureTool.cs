using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Screen = System.Windows.Forms.Screen;
using static SuperAssist.CaptureBar;

namespace SuperAssist;

public static class CaptureTool
{
    static CaptureSession? current;

    public static void Open(Action<string> translate)
    {
        ArgumentNullException.ThrowIfNull(translate);
        var ui = Application.Current.Dispatcher;
        if (!ui.CheckAccess())
        {
            ui.InvokeAsync(() => Open(translate), DispatcherPriority.Send);
            return;
        }
        if (current != null || ui.HasShutdownStarted) return;
        try
        {
            var frame = DesktopFrame.Freeze();
            current = new CaptureSession(frame, translate, () => current = null);
            current.Show();
        }
        catch (Exception e)
        {
            current?.Close();
            CaptureOutput.Error(null, e is InvalidOperationException ? e.Message : "未能冻结桌面，请检查显示器状态后重试。");
        }
    }
}

internal sealed class CaptureSession
{
    readonly DesktopFrame frame;
    readonly Action<string> translate;
    readonly Action ended;
    readonly List<CaptureOverlay> windows = new();
    readonly List<Point> path = new();
    readonly CaptureBar bar;
    CaptureOverlay host = null!;
    CaptureOverlay? drag;
    CancellationTokenSource? reading;
    TextBox? editor;
    bool addingText, closed, hidden;
    Point start, end;
    Grip grip;
    Rect initial;
    double weight;
    CaptureMode mode;
    DrawingGroup? preview;

    internal CaptureDocument Document { get; }
    internal bool Dragging => drag != null;
    internal CaptureMode Mode
    {
        get => mode;
        set { mode = value; bar.Refresh(); Redraw(); }
    }

    internal CaptureSession(DesktopFrame frame, Action<string> translate, Action ended)
    {
        this.frame = frame;
        this.translate = translate;
        this.ended = ended;
        Document = new CaptureDocument(frame.Pixels);
        bar = new CaptureBar(this);
    }

    internal void Show()
    {
        var main = Screen.FromPoint(System.Windows.Forms.Cursor.Position).Bounds;
        foreach (var monitor in frame.Displays)
        {
            var overlay = new CaptureOverlay(this, frame, monitor);
            windows.Add(overlay);
            overlay.UpdateCursor(Cursors.Cross);
            overlay.Show();
        }
        host = windows.FirstOrDefault(w => w.Area == frame.Area(main)) ?? windows[0];
        host.Activate();
    }

    internal void Close()
    {
        if (closed) return;
        closed = true;
        reading?.Cancel();
        foreach (var w in windows)
            if (w.IsVisible) w.Close();
        windows.Clear();
        ended();
    }

    void Redraw()
    {
        foreach (var w in windows) w.Refresh();
    }

    void ShowBar()
    {
        if (closed) return;
        editor = null;
        addingText = false;
        hidden = false;
        host.ClearPanel();
        bar.Refresh();
        if (Document.Selected) host.ShowPanel(bar, Document.Selection);
        Redraw();
    }

    internal void Begin(CaptureOverlay window, Point p, int clicks)
    {
        if (closed || Dragging || reading != null) return;
        if (editor != null)
        {
            if (addingText) CommitText();
            return;
        }
        initial = Document.Selection;
        grip = Document.Hit(p, 6 * window.Scale);
        if (mode != CaptureMode.Select && Document.Selected && initial.Contains(p))
            grip = Grip.Move; // Draw right up to the selection edge.
        else
        {
            Mode = CaptureMode.Select;
            if (clicks == 2 && grip == Grip.Move) { Copy(); return; }
        }
        host.ClearPanel();
        host = window;
        start = end = Pointer(p);
        weight = bar.Weight * host.Scale;
        if (mode == CaptureMode.Text)
        {
            EditText();
            return;
        }
        if (!window.Grab()) { ShowBar(); return; }
        drag = window;
        path.Clear();
        path.Add(start);
        Move(window, p);
    }

    Point Pointer(Point p)
    {
        var snapped = CaptureDocument.Clamp(frame.Snap(p), Document.Bounds);
        return mode == CaptureMode.Mosaic ? CaptureDocument.SnapEdge(snapped, Document.Selection) : snapped;
    }

    internal void Move(CaptureOverlay window, Point p)
    {
        if (closed) return;
        if (drag == null)
        {
            window.UpdateCursor(CursorAt(p, window.Scale));
            return;
        }
        if (window != drag) return;
        p = Pointer(p);
        if (mode == CaptureMode.Select)
        {
            end = CaptureDocument.Clamp(p, Document.Bounds);
            Document.Adjust(grip, initial, start, end);
        }
        else
        {
            end = CaptureDocument.Clamp(p, Document.Selection);
            if (mode == CaptureMode.Pen && path[^1] != end) path.Add(end);
        }
        preview = null;
        Redraw();
    }

    Cursor CursorAt(Point p, double scale)
    {
        if (mode != CaptureMode.Select && Document.Selection.Contains(p))
            return mode == CaptureMode.Text ? Cursors.IBeam : Cursors.Cross;
        return Document.Hit(p, 6 * scale) switch
        {
            Grip.Move => Cursors.SizeAll,
            Grip.Left or Grip.Right => Cursors.SizeWE,
            Grip.Top or Grip.Bottom => Cursors.SizeNS,
            (Grip.Left | Grip.Top) or (Grip.Right | Grip.Bottom) => Cursors.SizeNWSE,
            (Grip.Right | Grip.Top) or (Grip.Left | Grip.Bottom) => Cursors.SizeNESW,
            _ => Cursors.Cross
        };
    }

    // Compute at most once per rendered frame even when the mouse reports faster.
    internal DrawingGroup? Preview
    {
        get
        {
            if (drag == null || mode == CaptureMode.Select) return null;
            return preview ??= mode switch
            {
                CaptureMode.Pen => CaptureMarks.Ink(path, bar.Ink, weight),
                CaptureMode.Arrow => CaptureMarks.Arrow(start, end, bar.Ink, weight),
                CaptureMode.Mosaic => MosaicOutline(),
                _ => null
            };
        }
    }

    DrawingGroup MosaicOutline()
    {
        var group = new DrawingGroup();
        using var dc = group.Open();
        dc.DrawRectangle(Brushes.DimGray, new Pen(Brushes.White, 1), new Rect(start, end));
        return group;
    }

    internal void Finish(CaptureOverlay window, Point p)
    {
        if (drag != window || closed) return;
        Move(window, p);
        var mark = Preview;
        drag = null;
        window.Release();
        try
        {
            if (mode == CaptureMode.Select)
            {
                if (!Document.Selected) Document.Select(initial);
                host = windows.FirstOrDefault(w => w.Area.Contains(end)) ?? window;
            }
            else if (mode == CaptureMode.Mosaic)
            {
                var mask = new Rect(start, end);
                if (mask.Width > 0 && mask.Height > 0)
                    Document.AddMosaic(mask, Math.Max(6, (int)Math.Round(weight * 3)));
            }
            else if (mark != null) Document.Add(mark);
        }
        catch (Exception) { CaptureOutput.Error(host, "本次标注失败，请重试并检查选区。"); }
        preview = null;
        ShowBar();
    }

    internal void Lost(CaptureOverlay window)
    {
        if (closed || window != drag) return;
        drag = null;
        preview = null;
        Document.Select(initial);
        window.Release();
        ShowBar();
    }

    internal void Undo()
    {
        Document.Undo();
        bar.Refresh();
        Redraw();
    }

    internal void Escape()
    {
        if (drag != null) Lost(drag);
        else if (reading != null) CancelRead();
        else if (editor != null) ShowBar();
        else Close();
    }

    internal void KeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Escape(); return; }
        if (closed || Dragging || reading != null) return;
        var mods = Keyboard.Modifiers;
        if (editor != null)
        {
            if (addingText && e.Key == Key.Enter && mods == ModifierKeys.None)
            {
                e.Handled = true;
                CommitText();
            }
            return;
        }
        if (e.Key == Key.A && mods == ModifierKeys.Control)
        {
            Mode = CaptureMode.Select;
            Document.Select(Document.Bounds);
            ShowBar();
            e.Handled = true;
            return;
        }
        if (!Document.Selected) return;
        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.Z: Undo(); break;
                case Key.S: Save(); break;
                case Key.C: Copy(); break;
                case Key.P: Pin(); break;
                default: return;
            }
        }
        else if (mods == ModifierKeys.None && e.Key == Key.Enter && Keyboard.FocusedElement is not Button) Copy();
        else if (mods == ModifierKeys.None && e.Key == Key.F2)
        {
            if (hidden) ShowBar();
            else { hidden = true; host.ClearPanel(); }
        }
        else return;
        e.Handled = true;
    }

    internal void Pin()
    {
        if (!Document.Selected || closed) return;
        try
        {
            var r = CaptureDocument.Pixels(Document.Selection);
            var bounds = new Drawing.Rectangle(r.X + frame.Bounds.Left, r.Y + frame.Bounds.Top, r.Width, r.Height);
            var pin = new CapturePin(Document.Export(), bounds);
            pin.Show();
            Close();
        }
        catch (Exception) { CaptureOutput.Error(host, "无法贴图，请缩小选区后重试。"); }
    }

    internal void Save()
    {
        if (!Document.Selected || closed) return;
        try { if (CaptureOutput.Save(host, Document.Export())) Close(); }
        catch (Exception) { CaptureOutput.Error(host, "无法保存 PNG，请检查文件名和目录权限。"); }
    }

    internal void Copy()
    {
        if (!Document.Selected || closed) return;
        try { CaptureOutput.Copy(Document.Export()); Close(); }
        catch (Exception) { CaptureOutput.Error(host, "无法复制截图，请稍后重试。"); }
    }

    void EditText()
    {
        addingText = true;
        var field = editor = Field(78);
        field.MaxLength = 1024;
        var card = Editor("添加文字   ·   Enter 确定，Shift+Enter 换行", field,
            Command("取消", "放弃文字", ShowBar), Command("添加", "添加到选区", CommitText, true));
        card.Width = 310;
        host.ShowPanel(card, new Rect(start, new Size(1, 1)));
        host.Activate();
        field.Focus();
    }

    void CommitText()
    {
        string text = editor?.Text.TrimEnd() ?? "";
        if (!string.IsNullOrWhiteSpace(text))
            Document.Add(CaptureMarks.Label(start, text, bar.Ink, (14 + bar.Weight * 2) * host.Scale, Document.Selection));
        ShowBar();
    }

    TextBox Field(double height)
    {
        var field = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = Math.Min(height, Math.Max(36, host.ActualHeight - 160)),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 15
        };
        DataObject.AddCopyingHandler(field, (_, e) => CaptureOutput.Mark(e.DataObject));
        return field;
    }

    void CancelRead()
    {
        reading?.Cancel();
        reading = null;
        ShowBar();
    }

    internal async void Read(bool forTranslation)
    {
        if (!Document.Selected || reading != null || closed) return;
        using var request = new CancellationTokenSource();
        reading = request;
        host.ClearPanel();
        var progress = Surface();
        progress.Child = Command("正在本机识字…  取消", "取消文字识别", CancelRead);
        host.ShowPanel(progress, Document.Selection);
        try
        {
            string text = await CaptureOcr.RecognizeAsync(Document.Export(), request.Token);
            if (closed || request.IsCancellationRequested) return;
            reading = null;
            if (forTranslation) { Translate(text); return; }
            ShowResult(text);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (closed || request.IsCancellationRequested) return;
            reading = null;
            ShowBar();
            CaptureOutput.Error(host, e is InvalidOperationException ? e.Message : "无法识别，请调整选区后重试。");
        }
    }

    void ShowResult(string text)
    {
        host.ClearPanel();
        var field = editor = Field(186);
        field.Text = text;
        void CopyResult()
        {
            if (string.IsNullOrWhiteSpace(field.Text)) return;
            try { CaptureOutput.CopyText(field.Text); Close(); }
            catch (Exception) { CaptureOutput.Error(host, "无法复制文字，请稍后重试。"); }
        }
        var card = Editor("本机识字   ·   可编辑识别结果", field,
            Command("返回", "返回标注", ShowBar), Command("翻译", "将文字送入翻译窗口", () => Translate(field.Text)),
            Command("复制文字", "复制全部识别结果", CopyResult, true));
        card.Width = 412;
        host.ShowPanel(card, Document.Selection);
        host.Activate();
        field.Focus();
        field.SelectAll();
    }

    internal void Translate(string text)
    {
        if (closed || string.IsNullOrWhiteSpace(text)) return;
        Close();
        try { translate(text); }
        catch (Exception) { CaptureOutput.Error(null, "未能打开翻译窗口。"); }
    }
}
