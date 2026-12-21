using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Lang = SuperAssist.Language;

namespace SuperAssist;

public sealed class TranslationPanel : UserControl, IDisposable
{
    private readonly string Vault;
    private readonly DraftTranslator translator;
    internal AssistantProfile? SavedProfile { get; private set; }
    internal event Action<AssistantProfile?>? ProfileChanged;

    private readonly TextBox source = Editor(false);
    private readonly TextBox answer = Editor(true);
    private readonly ComboBox mode = Choices("离线","AI");
    private readonly ComboBox from = LanguagePicker("原文语言");
    private readonly ComboBox to = LanguagePicker("译文语言");
    private readonly TextBlock corrected = Label("");
    private readonly Button translate = ActionButton("离线翻译");
    private readonly Expander configuration = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly Run service = new() { FontWeight = FontWeights.Normal };
    private readonly TextBlock resultTitle = Heading("译文");
    private bool selecting;
    private readonly ComboBox skill = Choices("整句校译","原文纠错","商务润色","自由问答");
    private readonly TextBox endpoint = new() { MinHeight = 32 };
    private readonly TextBox model = new() { MinHeight = 32 };
    private readonly PasswordBox key = new() { MinHeight = 32, Padding = new Thickness(8, 4, 8, 4), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = Label("输入后自动预览中英翻译");
    private readonly TextBlock settingsStatus = Label("保存后可在听写窗口开启 AI 纠错。");
    private readonly Button copy = ActionButton("复制结果");
    private readonly Button read = ActionButton("听读");
    private readonly Button stop = ActionButton("停止");
    private readonly Button stopVoice = ActionButton("停止朗读");
    private readonly CheckBox slow = new() { Content = "慢速", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8,0,2,0) };
    private CancellationTokenSource? pending;
    private bool disposed;
    private object? voice;
    private int revision;

    private static ComboBox LanguagePicker(string tooltip) => new()
    {
        MaxDropDownHeight = 325, IsTextSearchEnabled = true, MinHeight = 32,
        Padding = new Thickness(7,5,7,5), ToolTip = tooltip
    };

    private static TextBox Editor(bool readOnly) => new()
    {
        AcceptsReturn = true, IsReadOnly = readOnly, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
        FontSize = 15, Padding = new Thickness(9, 6, 9, 6),
        IsUndoEnabled = !readOnly
    };
    private static TextBlock Label(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center
    };
    private static ComboBox Choices(params string[] choices) => new()
    {
        ItemsSource = choices, SelectedIndex = 0, Padding = new Thickness(7,5,7,5),
        VerticalAlignment = VerticalAlignment.Center, MinHeight = 32
    };
    private static Button ActionButton(string label, RoutedEventHandler? handler = null)
    {
        var b = new Button { Content = label, Padding = new Thickness(7,3,7,3), MinHeight = 28, Margin = new Thickness(6,0,0,0) };
        if (handler != null) b.Click += handler;
        return b;
    }

    private static DockPanel EditorBar(FrameworkElement heading, params UIElement[] actions)
    {
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var action in actions) buttons.Children.Add(action);
        return new DockPanel { Children = { heading, buttons } };
    }

    private static DockPanel Toolbar(TextBlock label, params Button[] actions)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var action in actions) buttons.Children.Add(action);
        DockPanel.SetDock(buttons, Dock.Right);
        return new DockPanel { Children = { buttons, label } };
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontWeight = FontWeights.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center
    };

    private DockPanel LanguageBar()
    {
        var swap = ActionButton("互换", (_,_) => Swap());
        swap.Margin = new Thickness(5, 0, 5, 0);
        swap.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(IsEnabled)) { Source = from });
        var pair = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) } },
            Children = { from, swap, to }
        };
        Grid.SetColumn(swap, 1);
        Grid.SetColumn(to, 2);
        mode.ToolTip = "离线中英互译 / AI 多语言";
        mode.Width = 70;
        mode.Margin = new Thickness(0, 0, 6, 0);
        from.FontSize = to.FontSize = 13;
        return new DockPanel { Children = { mode, pair } };
    }

    private void BuildConfiguration()
    {
        var header = Label("");
        header.FontSize = 12;
        header.Inlines.Add(new Run("配置 AI 服务") { FontWeight = FontWeights.SemiBold });
        header.Inlines.Add(service);
        configuration.Header = header;
        AutomationProperties.SetName(configuration, "配置 AI 服务");
        var preset = ActionButton("DeepSeek 预设", (_,_) => SetDeepSeek());
        preset.ToolTip = "使用 DeepSeek 官方接口";
        DockPanel.SetDock(preset, Dock.Right);
        var address = new DockPanel { Children = { preset, endpoint } };
        var credentials = new Grid
        {
            Margin = new Thickness(0, 6, 0, 8),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(),
                new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition()
            }
        };
        FrameworkElement password = key;
        if (!SystemParameters.HighContrast)
        {
            key.MinHeight = 30;
            key.BorderThickness = new Thickness(0);
            key.Background = Brushes.Transparent;
            var rule = new SolidColorBrush(Color.FromRgb(213, 216, 222));
            var outline = new Border
            {
                Child = key, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = rule
            };
            key.IsKeyboardFocusedChanged += (_,_) => outline.BorderBrush = key.IsKeyboardFocused ? SystemColors.HighlightBrush : rule;
            password = outline;
        }
        var fields = new UIElement[] { Label("模型"), model, Label("密钥"), password };
        for (int i = 0; i < fields.Length; ++i)
        {
            Grid.SetColumn(fields[i], i);
            credentials.Children.Add(fields[i]);
        }
        model.Margin = new Thickness(8, 0, 12, 0);
        password.Margin = new Thickness(8, 0, 0, 0);
        address.Margin = new Thickness(0, 4, 0, 0);
        var options = new StackPanel
        {
            Margin = new Thickness(0, 2, 0, 0),
            Children =
            {
                Label("填写兼容 Chat Completions 的完整 HTTPS 地址，含 /chat/completions。"),
                address, credentials,
                settingsStatus,
                Toolbar(Label(""), ActionButton("移除设置", (_,_) => ForgetProfile()),
                    ActionButton("加密保存", (_,_) => SaveProfile()),
                    ActionButton("返回翻译", (_,_) => configuration.IsExpanded = false))
            }
        };
        configuration.Content = options;
        configuration.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        configuration.Expanded += (_,_) =>
        {
            if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
                options.BeginAnimation(OpacityProperty, new DoubleAnimation(0.8, 1, TimeSpan.FromMilliseconds(130)) { FillBehavior = FillBehavior.Stop });
        };
    }

    private DockPanel BuildLayout()
    {
        AutomationProperties.SetName(mode, "翻译模式");
        AutomationProperties.SetName(from, "原文语言");
        AutomationProperties.SetName(to, "译文语言");
        AutomationProperties.SetName(skill, "AI 任务");
        AutomationProperties.SetName(endpoint, "AI 服务地址");
        AutomationProperties.SetName(model, "模型");
        AutomationProperties.SetName(key, "密钥");
        AutomationProperties.SetName(source, "原文");
        AutomationProperties.SetName(answer, "译文或处理结果");
        AutomationProperties.SetName(read, "听读结果");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(settingsStatus, AutomationLiveSetting.Polite);
        translate.Tag = "primary";
        translate.MinWidth = 82;
        BuildConfiguration();
        var languages = LanguageBar();
        DockPanel.SetDock(languages, Dock.Top);
        var settings = new ScrollViewer { Content = configuration, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        DockPanel.SetDock(settings, Dock.Top);
        var layout = new Grid();
        // Let the configuration occupy the card while editing the service. Keep the draft and results intact.
        configuration.Expanded += (_,_) => layout.Visibility = Visibility.Collapsed;
        configuration.Collapsed += (_,_) => { layout.Visibility = Visibility.Visible; source.Focus(); };
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape || !configuration.IsExpanded || mode.IsDropDownOpen ||
                from.IsDropDownOpen || to.IsDropDownOpen) return;
            configuration.IsExpanded = false;
            e.Handled = true;
        };
        void Add(FrameworkElement element, bool stretch = false)
        {
            Grid.SetRow(element, layout.RowDefinitions.Count);
            layout.RowDefinitions.Add(new RowDefinition { Height = stretch ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            layout.Children.Add(element);
        }
        skill.MinWidth = 100;
        skill.Margin = new Thickness(10, 0, 0, 0);
        var inputTitle = new StackPanel { Orientation = Orientation.Horizontal, Children = { Heading("原文"), skill } };
        var input = EditorBar(inputTitle, ActionButton("听读原文", (_,_) => Speak(source.Text)),
            ActionButton("清空", (_,_) => source.Clear()));
        input.Margin = new Thickness(0, 6, 0, 4);
        Add(input);
        Add(source, true);
        status.FontSize = 12;
        stop.Visibility = stopVoice.Visibility = Visibility.Collapsed;
        stop.Click += (_,_) => Cancel();
        stopVoice.Click += (_,_) => Silence();
        var actions = Toolbar(status, stop, translate);
        actions.Margin = new Thickness(0, 5, 0, 3);
        Add(actions);
        corrected.Visibility = Visibility.Collapsed;
        Add(new ScrollViewer
        {
            Content = corrected, MaxHeight = 36, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        var result = EditorBar(resultTitle, read, slow, stopVoice, copy);
        result.Margin = new Thickness(0, 2, 0, 4);
        Add(result);
        Add(answer, true);
        var caution = Label("翻译可能有误，请核对否定词、金额、币种、交期和运费。");
        caution.FontSize = 12;
        caution.Margin = new Thickness(0, 5, 0, 0);
        if (!SystemParameters.HighContrast) caution.Foreground = new SolidColorBrush(Color.FromRgb(92, 96, 104));
        Add(caution);
        return new DockPanel { Children = { languages, settings, layout } };
    }

    public TranslationPanel() : this(Path.Combine(AppContext.BaseDirectory, "models"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SuperAssist", "translator.dat")) { }

    internal TranslationPanel(string models, string profilePath)
    {
        translator = new DraftTranslator(models);
        Vault = profilePath;
        Content = BuildLayout();
        SetDeepSeek();
        LoadProfile();
        if(SavedProfile?.Valid==true)mode.SelectedIndex=1;
        ResetLanguages();
        UpdateService();
        copy.IsEnabled = read.IsEnabled = false;
        copy.Click += (_,_) =>
        {
            try { System.Windows.Clipboard.SetText(answer.Text); }
            catch { Show("剪贴板暂时被占用，请稍后重试。",true); }
        };
        read.Click += (_,_) => Speak(answer.Text);
        translate.Click += (_,_) => Start(Online, false);
        source.TextChanged += (_,_) => Refresh();
        mode.SelectionChanged += (_,_) => { ResetLanguages(); Refresh(); };
        skill.SelectionChanged += (_,_) =>
        {
            UpdateTask();
            Refresh();
        };
        from.SelectionChanged += (_,_) => Refresh();
        to.SelectionChanged += (_,_) => Refresh();
        endpoint.TextChanged += (_,_) => { key.Clear(); UpdateService(); ProfileEdited(); };
        model.TextChanged += (_,_) => ProfileEdited();
        key.PasswordChanged += (_,_) => ProfileEdited();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            if (pending != null) Cancel();
            else Silence();
        };
    }

    private bool Online => mode.SelectedIndex == 1;

    internal void ConfigureAi()
    {
        if (disposed) return;
        mode.SelectedIndex = 1;
        configuration.IsExpanded = true;
        // The tool window queues FocusDraft when it opens. Apply this more specific focus last.
        Dispatcher.InvokeAsync(() =>
        {
            if (disposed || !Online || !configuration.IsExpanded) return;
            endpoint.Focus();
            configuration.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void SetDeepSeek()
    {
        endpoint.Text = AssistantProfile.DeepSeek;
        model.Text = AssistantProfile.DefaultModel;
    }

    private void UpdateService()
    {
        var host = new AssistantProfile(endpoint.Text.Trim(), "", "").Address?.IdnHost;
        service.Text = host == null ? "   请检查 HTTPS 地址" :
            $"   {host}\n手动发送原文，最多 3 次请求，可能收费";
        AutomationProperties.SetHelpText(configuration, service.Text.Trim());
    }

    private void ProfileEdited()
    {
        if (!Online || disposed) return;
        Cancel();
        settingsStatus.Text = SavedProfile == null ? "保存后可在听写窗口开启 AI 纠错。" :
            "更改未保存，语音纠错仍使用原配置。";
    }

    private void UpdateTask()
    {
        bool translating = !Online || skill.SelectedIndex == 0;
        from.IsEnabled = to.IsEnabled = translating;
        resultTitle.Text = translating ? "译文" : "结果";
    }

    private void ResetLanguages()
    {
        selecting = true;
        try
        {
            var a = from.SelectedItem as Lang;
            var b = to.SelectedItem as Lang;
            // Preserve an explicit pair across mode switches. Unsupported directions
            // stay selected so the offline validator can explain the limitation.
            var languages = Online ? Lang.All : Lang.Local;
            Lang[] ChoicesFor(Lang auto, Lang? previous) =>
                previous != null && !previous.IsAutomatic && !languages.Contains(previous)
                    ? languages.Append(previous).Prepend(auto).ToArray() : languages.Prepend(auto).ToArray();
            from.ItemsSource = ChoicesFor(Lang.Detect, a);
            to.ItemsSource = ChoicesFor(Lang.AutoTarget, b);
            from.SelectedItem = a ?? Lang.Detect;
            to.SelectedItem = b ?? Lang.AutoTarget;
            configuration.Visibility = skill.Visibility = Online ? Visibility.Visible : Visibility.Collapsed;
            if (!Online) configuration.IsExpanded = false;
            translate.Content = Online ? "发送给 AI" : "离线翻译";
            translate.ToolTip = Online ? "仅点「发送给 AI」才将原文发送给指定服务。" : "立即在本机翻译";
            UpdateTask();
        }
        finally { selecting = false; }
    }

    private void Swap()
    {
        if (!from.IsEnabled || from.SelectedItem is not Lang a || to.SelectedItem is not Lang b) return;
        if (a.IsAutomatic && Online)
        {
            Show("请先指定原文语言，再互换方向。");
            return;
        }
        selecting = true;
        var target = Lang.ResolveTarget(a, b, source.Text);
        from.SelectedItem = target;
        to.SelectedItem = a.IsAutomatic ? target == Lang.English ? Lang.Chinese : Lang.English : a;
        selecting = false;
        Refresh();
    }

    private void Refresh()
    {
        if (selecting || disposed) return;
        if (!Online) { Start(false, true); return; }
        Cancel();
        Show(skill.SelectedIndex == 0 ? "中文先校对，再翻译和复核。其他语言效果取决于模型。" : "点击发送后处理。");
    }

    public void FocusDraft() => Dispatcher.InvokeAsync(() => { if (!disposed) source.Focus(); },
        System.Windows.Threading.DispatcherPriority.Input);

    public void PreviewDraft(string text)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(() => PreviewDraft(text)); return; }
        if (disposed) return;
        mode.SelectedIndex = 0;
        if (source.Text == text) Refresh();
        else source.Text = text ?? "";
    }

    private void Show(string message, bool warning = false)
    {
        status.Text = warning ? "注意  " + message : message;
        if (warning && !SystemParameters.HighContrast) status.Foreground = Brushes.Firebrick;
        else status.ClearValue(ForegroundProperty);
    }

    private void Cancel()
    {
        ++revision;
        pending?.Cancel();
        pending = null;
        stop.Visibility = Visibility.Collapsed;
        Silence();
        answer.Clear();
        corrected.Text = "";
        corrected.Visibility = Visibility.Collapsed;
        copy.IsEnabled = read.IsEnabled = false;
        Show("草稿仅在本机编辑。");
    }

    private AssistantProfile Profile() => new(endpoint.Text.Trim(), model.Text.Trim(), key.Password.Trim());

    private async void Start(bool online, bool delay)
    {
        if (disposed) return;
        Cancel();
        var text = source.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        if (text.Length > (online ? 12000 : 50000))
        {
            Show(online ? "AI 每次支持 12000 字符，请分段处理。" : "离线每次支持 5 万字符，请分段处理。", true);
            return;
        }
        var id = revision;
        if (from.SelectedItem is not Lang a || to.SelectedItem is not Lang b) return;
        int action = skill.SelectedIndex;
        using var operation = new CancellationTokenSource();
        pending = operation;
        stop.Visibility = Visibility.Visible;
        try
        {
            Show(online ? "正在处理，请等待 AI 完整返回…" : "正在准备离线预览…");
            if (delay) await Task.Delay(220, operation.Token);
            var progress = new Progress<string>(part =>
            {
                if (revision == id && pending == operation)
                {
                    answer.Text = part;
                    Show("正在离线翻译后续段落…");
                }
            });
            string result, warning;
            if (online)
            {
                var profile = Profile();
                var response = await Task.Run(() => DraftTranslator.Assist(profile, text, action, a, b, operation.Token), operation.Token);
                if (id != revision) return;
                result = response.Text;
                warning = response.Warning;
                if (response.Corrected.Length > 0)
                {
                    corrected.Text = "AI 校对后  " + response.Corrected;
                    corrected.Visibility = Visibility.Visible;
                }
            }
            else
            {
                var direction = Lang.OfflineDirection(a, b, text);
                result = await translator.Offline(text, direction, operation.Token, progress);
                if (id != revision) return;
                warning = await Task.Run(() => DraftReview.Check(text, result),operation.Token);
            }
            if (id != revision) return;
            answer.Text = result;
            copy.IsEnabled = read.IsEnabled = warning.Length == 0;
            Show(warning.Length != 0 ? warning + "，已暂停一键复制，请人工核对。" :
                online ? "AI 结果，请确认后使用。" : "离线预览完成。", warning.Length != 0);
        }
        catch (OperationCanceledException)
        {
            if (id == revision) Show("请求超时，已保留原文。",true);
        }
        catch (Exception ex)
        {
            if (id != revision) return;
            answer.Clear();
            Show(ex is InvalidDataException ? ex.Message :
                online ? "AI 连接或响应异常，检查服务和密钥后重试。" : "离线翻译不可用，请检查模型与运行库。", true);
        }
        finally
        {
            if (id == revision)
            {
                pending = null;
                stop.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void SaveProfile()
    {
        AssistantProfile profile;
        try
        {
            profile = Profile();
            if (!profile.Valid)
            {
                settingsStatus.Text = "请填写完整 HTTPS 地址、模型名和密钥。";
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Vault)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(profile);
            try { File.WriteAllBytes(Vault + ".new", ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            File.Move(Vault + ".new", Vault, true);
            settingsStatus.Text = "已用当前 Windows 账户加密保存。";
        }
        catch { settingsStatus.Text = "保存失败。"; return; }
        SavedProfile = profile;
        ProfileChanged?.Invoke(profile);
    }

    private void LoadProfile()
    {
        if (!File.Exists(Vault)) return;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(Vault), null, DataProtectionScope.CurrentUser);
            try
            {
                var p = JsonSerializer.Deserialize<AssistantProfile>(bytes);
                if (p is not { Valid: true }) throw new InvalidDataException();
                endpoint.Text = p.Endpoint;
                model.Text = p.Model;
                key.Password = p.Token;
                SavedProfile = p;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch { settingsStatus.Text = "配置读取失败，请移除后重新设置。"; }
    }

    private void ForgetProfile()
    {
        Cancel();
        key.Clear(); SetDeepSeek();
        try
        {
            File.Delete(Vault);
            File.Delete(Vault + ".new");
            settingsStatus.Text = "已移除本机 AI 配置。";
        }
        catch { settingsStatus.Text = "本次已停用，未能完全删除本机配置。"; }
        SavedProfile = null;
        ProfileChanged?.Invoke(null);
    }

    private void Speak(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || disposed) return;
        try
        {
            voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true)!);
            dynamic speaker = voice!;
            string language = DraftTranslator.ToEnglish(text, TranslationMode.Auto) ? "804" : "409";
            dynamic available = speaker.GetVoices("Language=" + language, "");
            if (available.Count == 0) { Show("请先在 Windows 安装对应的英语或中文语音包。", true); return; }
            speaker.Voice = available.Item(0);
            speaker.Rate = slow.IsChecked == true ? -3 : 0;
            speaker.Speak(text, 1 | 2 | 16); // async, purge previous speech, plain text only
            stopVoice.Visibility = Visibility.Visible;
        }
        catch { Show("无法调用 Windows 语音服务，请检查语音包。", true); }
    }

    private void Silence()
    {
        stopVoice.Visibility = Visibility.Collapsed;
        if (voice != null) try { ((dynamic)voice).Speak("", 1 | 2 | 16); } catch (COMException) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Cancel();
        translator.Dispose();
        if (voice != null && Marshal.IsComObject(voice)) Marshal.ReleaseComObject(voice);
        voice = null;
        key.Clear();
        SavedProfile = null;
    }
}
