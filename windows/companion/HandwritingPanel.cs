using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SuperAssist;

internal sealed class HandwritingPanel : UserControl, IDisposable
{
    private const int PageSize = 6;
    private const string Missing = "未检测到简体中文手写识别器。请在 Windows 设置的「语言和区域」中打开中文（简体）的语言选项，添加「手写」后重试。";
    // Let the grid size the writing area instead of InkCanvas's 350 × 250 minimum.
    private readonly InkCanvas pad = new()
    {
        MinWidth = 0, MinHeight = 0, Background = Brushes.Transparent, ClipToBounds = true
    };
    private readonly TextBox draft = new() { FontSize = 18, MinHeight = 36, MaxLength = 4096 };
    private readonly TextBlock counter = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock prompt = Hint("在这里写一个字");
    private readonly TextBlock placeholder = Hint("选字后在这里组合，也可直接编辑");
    private readonly TextBlock message = Hint("");
    private readonly TextBlock feedback = Hint("");
    private readonly UniformGrid choices = new() { Rows = 1, Columns = PageSize };
    private readonly Button undo = Tool("撤笔", "手写区内按 Ctrl+Z 撤销上一笔");
    private readonly Button clear = Tool("清笔迹", "清空手写区，保留组合文字");
    private readonly Button recognize = Tool("识别", "立即识别笔迹");
    private readonly Button more = Tool("换一组", "手写区内按 Page Down 切换候选");
    private readonly Button erase = Tool("退格", "删除选中内容或前一个字");
    private readonly Button reset = Tool("清文字", "清空组合文字");
    private readonly Button copy = Tool("复制", "复制全部组合文字");
    private readonly Button commit = Tool("上屏", "将组合文字发送到原输入框");
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(330) };
    private string[] candidates = [];
    private int page, revision;
    private bool running, ready, missing, disposed, preserveFocus, canCommit;
    internal event Action<string>? CommitRequested;

    private static Button Tool(string text, string help) => new()
    {
        Content = text, ToolTip = help, MinHeight = 32, Padding = new Thickness(6, 3, 6, 3),
        Margin = new Thickness(6, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center
    };

    private static TextBlock Hint(string text) => new TextBlock
    {
        Text=text,FontSize=12,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false,
        TextWrapping=TextWrapping.Wrap
    }.Tone(TextBlock.ForegroundProperty,"Secondary");

    private void UpdateInk()
    {
        var c=Appearance.Brush("Ink").Color;
        pad.DefaultDrawingAttributes.Color=c;
        foreach(var stroke in pad.Strokes)stroke.DrawingAttributes.Color=c;
    }
    public HandwritingPanel()
    {
        bool contrast = SystemParameters.HighContrast;
        pad.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = Appearance.Brush("Ink").Color,
            Width = 4, Height = 4, FitToCurve = true, IgnorePressure = true
        };
        Appearance.Changed+=UpdateInk;
        AutomationProperties.SetName(pad, "手写区，按住鼠标左键书写");
        AutomationProperties.SetName(draft, "组合文字");
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        prompt.FontSize = 16;
        prompt.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.Margin = new Thickness(12, 0, 0, 0);
        placeholder.FontSize = 14;
        message.TextAlignment = TextAlignment.Center;
        message.HorizontalAlignment = HorizontalAlignment.Center;
        var paper = new Grid { ClipToBounds = true };
        if (!contrast)
        {
            paper.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M0,0.5 L1,0.5 M0.5,0 L0.5,1"), Stretch = Stretch.Fill,
                StrokeDashArray = new DoubleCollection { 4, 5 }, Margin = new Thickness(10), IsHitTestVisible = false
            }.Tone(System.Windows.Shapes.Shape.StrokeProperty,"Rule"));
            prompt.SetResourceReference(TextBlock.BackgroundProperty,"Surface");
            prompt.Padding = new Thickness(12, 4, 12, 4);
        }
        paper.Children.Add(prompt);
        paper.Children.Add(pad);
        var sheet = new Border
        {

            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(3),
            MinHeight = 82, Child = paper
        }.Tone(Border.BackgroundProperty,"Surface").Tone(Border.BorderBrushProperty,"Edge");
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children = { undo, clear, recognize } };
        DockPanel.SetDock(tools, Dock.Right);
        header.Children.Add(tools);
        header.Children.Add(counter);
        var strip = new DockPanel();
        DockPanel.SetDock(more, Dock.Right);
        strip.Children.Add(more);
        strip.Children.Add(choices);
        var footer = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { erase, reset, copy, commit } };
        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);
        footer.Children.Add(feedback);
        var grid = new Grid { Margin = new Thickness(6, 3, 6, 3) };
        void Row(FrameworkElement element, bool stretch = false)
        {
            Grid.SetRow(element, grid.RowDefinitions.Count);
            grid.RowDefinitions.Add(new RowDefinition { Height = stretch ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            grid.Children.Add(element);
        }
        Row(header);
        Row(sheet, true);
        Row(new Grid { MinHeight = 40, Margin = new Thickness(0, 4, 0, 4), Children = { strip, message } });
        Row(new Grid { Children = { draft, placeholder } });
        Row(footer);
        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = grid, Focusable = false
        };
        undo.Click += (_, _) => UndoStroke();
        clear.Click += (_, _) => pad.Strokes.Clear();
        recognize.Click += (_, _) => Schedule(true);
        more.Click += (_, _) => NextPage();
        erase.Click += (_, _) => Backspace();
        reset.Click += (_, _) => draft.Clear();
        copy.Click += (_, _) => Copy();
        commit.Click += (_, _) => Commit();
        commit.Tag = "primary";
        draft.TextChanged += (_, _) => UpdateDraft();
        pad.Strokes.StrokesChanged += (_, _) => Schedule(false);
        pad.IsMouseCapturedChanged += (_, _) => Schedule(false);
        pad.IsStylusCapturedChanged += (_, _) => Schedule(false);
        timer.Tick += Tick;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Schedule(true);
            else { revision++; timer.Stop(); }
        };
        SetTarget(false, false);
        UpdateDraft();
        Schedule(false);
    }

    internal void SetTarget(bool linked, bool readyToSend)
    {
        preserveFocus = linked;
        canCommit = linked && readyToSend && CommitRequested != null;
        commit.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        commit.IsEnabled = canCommit && !string.IsNullOrWhiteSpace(draft.Text);
        copy.Tag = linked ? null : "primary";
    }

    internal void FocusPad() => pad.Focus();

    private void UpdateDraft()
    {
        placeholder.Visibility = draft.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        erase.IsEnabled = reset.IsEnabled = draft.Text.Length != 0;
        copy.IsEnabled = !string.IsNullOrWhiteSpace(draft.Text);
        commit.IsEnabled = canCommit && copy.IsEnabled;
        feedback.Text = "";
    }

    private void UndoStroke()
    {
        if (pad.Strokes.Count > 0) pad.Strokes.RemoveAt(pad.Strokes.Count - 1);
    }

    private void Backspace()
    {
        if (draft.SelectionLength == 0)
        {
            int end = draft.CaretIndex;
            if (end == 0) return;
            int start = StringInfo.ParseCombiningCharacters(draft.Text[..end])[^1];
            draft.Select(start, end - start);
        }
        draft.SelectedText = "";
    }

    private void Copy()
    {
        if (disposed || !copy.IsEnabled) return;
        try { System.Windows.Clipboard.SetText(draft.Text); feedback.Text = "已复制"; }
        catch (ExternalException) { feedback.Text = "剪贴板被占用，请重试"; }
    }

    internal void Confirm(string sent)
    {
        if(!disposed && sent==draft.Text)draft.Clear();
    }

    private void Commit()
    {
        if (!disposed && commit.IsEnabled) CommitRequested?.Invoke(draft.Text);
    }

    private void Schedule(bool immediate)
    {
        if (disposed) return;
        revision++;
        timer.Stop();
        candidates = [];
        choices.Children.Clear();
        more.Visibility = Visibility.Collapsed;
        int count = pad.Strokes.Count;
        counter.Text = count == 0 ? "手写区" : $"手写区  ·  {count} 笔";
        bool drawing = pad.IsMouseCaptured || pad.IsStylusCaptured;
        prompt.Visibility = count == 0 && !drawing ? Visibility.Visible : Visibility.Collapsed;
        undo.IsEnabled = clear.IsEnabled = count > 0;
        recognize.IsEnabled = count > 0 || missing;
        if (missing && !immediate) { message.Text = Missing; return; }
        if (drawing) { message.Text = "松笔后自动识别"; return; }
        message.Text = count == 0 ? "松笔后自动识别，点选候选字即可组词" : "正在识别…";
        if (!IsVisible || (count == 0 && ready)) return;
        if (immediate && !running) StartRecognition();
        else timer.Start();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (running || pad.IsMouseCaptured || pad.IsStylusCaptured) return;
        timer.Stop();
        StartRecognition();
    }

    private async void StartRecognition()
    {
        int request = revision;
        running = true;
        try
        {
            // Snapshot on the UI thread. Only ISF bytes cross the apartment boundary.
            byte[]? data = null;
            if (pad.Strokes.Count > 0)
            {
                using var stream = new MemoryStream();
                pad.Strokes.Save(stream, false);
                data = stream.ToArray();
            }
            var result = await Task.Run(() => ReadInk(data));
            if (request != revision) return;
            ready = true;
            missing = false;
            recognize.Content = "识别";
            recognize.IsEnabled = data != null;
            if (data == null) return;
            if (result.Length == 0) { message.Text = "没认出这个字，请补一笔或清空重写"; return; }
            candidates = result;
            page = 0;
            ShowPage();
        }
        catch (Exception ex)
        {
            if (request != revision) return;
            ready = false;
            missing = ex is NotSupportedException;
            recognize.Content = "重试";
            recognize.IsEnabled = true;
            message.Text = missing ? Missing : "本机识别暂时不可用，请重试。笔迹已保留。";
        }
        finally { running = false; }
    }

    internal void CheckFit()
    {
        if(commit.TranslatePoint(new Point(0,commit.ActualHeight),this).Y>ActualHeight+1)
            throw new InvalidOperationException("Handwriting actions clipped");
    }
    internal void PreviewCandidates()
    {
        if(!Appearance.Testing)throw new InvalidOperationException();
        draft.Text="早上";draft.CaretIndex=draft.Text.Length;
        candidates=["好","如","何","妙","妈","她","安"];
        page=0;ShowPage();
    }

    internal void CheckKeyboard(nint handle)
    {
        if(!Appearance.Testing)throw new InvalidOperationException();
        void Press(Key key){
            var e=new KeyEventArgs(Keyboard.PrimaryDevice,System.Windows.Interop.HwndSource.FromHwnd(handle)!,0,key)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            RaiseEvent(e);
            if(!e.Handled)throw new InvalidOperationException("Handwriting key "+key);
        }
        if(Keyboard.Modifiers!=ModifierKeys.None)return;
        Press(Key.PageDown);Press(Key.PageUp);Press(Key.D1);
        if(draft.Text!="早上好")throw new InvalidOperationException("Handwriting keyboard selection");
    }

    private void NextPage()
    {
        if (candidates.Length <= PageSize) return;
        page = page == 0 ? PageSize : 0;
        ShowPage();
    }

    private void ShowPage()
    {
        message.Text = "";
        more.Visibility = candidates.Length > PageSize ? Visibility.Visible : Visibility.Collapsed;
        choices.Children.Clear();
        for (int index = page; index < Math.Min(page + PageSize, candidates.Length); index++)
        {
            int slot = index - page;
            string text = candidates[index];
            var option = Tool("", $"「{text}」 · 手写区内按 {slot + 1} 选字");
            AutomationProperties.SetName(option, $"候选 {slot + 1}，{text}");
            option.Margin = new Thickness(2, 0, 2, 0);
            option.Padding = new Thickness(1);
            option.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            option.VerticalContentAlignment = VerticalAlignment.Stretch;
            var number = Hint((slot + 1).ToString(CultureInfo.InvariantCulture));
            number.FontSize = 12;
            number.Margin = new Thickness(1, -1, 0, 0);
            number.VerticalAlignment = VerticalAlignment.Top;
            var label = new TextBlock
            {
                Text = text, FontSize = text.Length > 1 && !char.IsSurrogatePair(text, 0) ? 16 : 21,
                TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 8, 1, 0)
            };
            option.Content = new Grid { Children = { number, label } };
            if (slot == 0 && !SystemParameters.HighContrast)
                option.SetResourceReference(Control.ForegroundProperty,"Accent");
            option.Click += (_, _) => SelectCandidate(slot);
            choices.Children.Add(option);
        }
        if (!Appearance.Testing && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            choices.BeginAnimation(OpacityProperty, new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(120)));
    }

    private void SelectCandidate(int slot)
    {
        if (disposed || page + slot >= candidates.Length) return;
        string value = candidates[page + slot];
        if (draft.Text.Length - draft.SelectionLength + value.Length > draft.MaxLength)
        {
            feedback.Text = "文字已满";
            return;
        }
        int position = draft.SelectionStart;
        draft.SelectedText = value;
        draft.CaretIndex = position + value.Length;
        if (draft.CaretIndex == draft.Text.Length) draft.ScrollToEnd();
        pad.Strokes.Clear();
    }

    protected override void OnPreviewGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        // The host can show this tool without activating it. InkCanvas and Button
        // normally request keyboard focus on mouse-down, stealing the IME target.
        if (preserveFocus && e.NewFocus != draft && Window.GetWindow(this) is { IsActive: false })
            e.Handled = true;
        base.OnPreviewGotKeyboardFocus(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (disposed || e.Handled) return;
        if (e.KeyboardDevice.Modifiers == ModifierKeys.Control && e.Key == Key.Enter && canCommit)
        {
            e.Handled = true;
            Commit();
            return;
        }
        if (draft.IsKeyboardFocusWithin) return;
        if (e.KeyboardDevice.Modifiers == ModifierKeys.Control && e.Key == Key.Z && undo.IsEnabled)
        {
            UndoStroke();
            e.Handled = true;
        }
        if (e.KeyboardDevice.Modifiers != ModifierKeys.None || candidates.Length == 0) return;
        if (e.Key is Key.PageDown or Key.PageUp && candidates.Length > PageSize)
        {
            NextPage();
            e.Handled = true;
            return;
        }
        int slot = e.Key switch
        {
            >= Key.NumPad1 and <= Key.NumPad6 => e.Key - Key.NumPad1,
            >= Key.D1 and <= Key.D6 => e.Key - Key.D1,
            Key.Enter when pad.IsKeyboardFocusWithin => 0,
            _ => -1
        };
        if (slot >= 0 && slot < choices.Children.Count)
        {
            SelectCandidate(slot);
            e.Handled = true;
        }
    }

    // Windows Ink Automation is installed with the OS. Never silently substitute
    // a gesture or non-Chinese recognizer when the optional language pack is absent.
    internal static string[] ReadInk(byte[]? data)
    {
        var owned = new Stack<object>();
        dynamic Keep(object item) { owned.Push(item); return item; }
        dynamic Create(string id) => Keep(Activator.CreateInstance(Type.GetTypeFromProgID(id)
            ?? throw new NotSupportedException())!);
        try
        {
            dynamic context, ink;
            try
            {
                const short chinese = 0x0804;
                dynamic engines = Create("msinkaut.InkRecognizers");
                dynamic engine = Keep(engines.GetDefaultRecognizer(chinese));
                if (engine is null || engine.Languages is not short[] languages || Array.IndexOf(languages, chinese) < 0)
                    throw new NotSupportedException();
                context = Keep(engine.CreateRecognizerContext());
                ink = Create("msinkaut.InkObject");
            }
            catch (COMException ex) { throw new NotSupportedException(Missing, ex); }
            if (data == null) return [];
            ink.Load(data);
            context.RecognitionFlags = 0x20; // IRM_DisablePersonalization
            context.Strokes = Keep(ink.Strokes);
            int status = 0;
            dynamic result = Keep(context.Recognize(ref status));
            if (status != 0 || result is null) return [];
            var values = new List<string>();
            void Add(string? value)
            {
                if (!string.IsNullOrWhiteSpace(value) && !values.Contains(value.Trim())) values.Add(value.Trim());
            }
            Add(result.TopString);
            dynamic alternatives = Keep(result.AlternatesFromSelection(0, -1, PageSize * 2));
            int count = alternatives.Count;
            for (int i = 0; i < count && values.Count < PageSize * 2; i++)
                Add(Keep(alternatives.Item(i)).String);
            return values.ToArray();
        }
        finally
        {
            while (owned.TryPop(out var item))
                if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        Appearance.Changed-=UpdateInk;
        disposed = true;
        revision++;
        timer.Stop();
        timer.Tick -= Tick;
        CommitRequested = null;
        candidates = [];
        choices.Children.Clear();
        pad.Strokes.Clear();
        draft.Clear();
    }
}
