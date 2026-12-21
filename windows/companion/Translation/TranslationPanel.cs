using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lang = SuperAssist.Language;

namespace SuperAssist;

public sealed class TranslationPanel : UserControl, IDisposable
{
    private readonly string Vault;
    private readonly DraftTranslator translator;
    private readonly TextBox source = Editor(false);
    private readonly TextBox answer = Editor(true);
    private readonly ComboBox mode = Choices("离线 · 中英","AI · 多语言");
    private readonly ComboBox from = LanguagePicker("原文语言");
    private readonly ComboBox to = LanguagePicker("译文语言");
    private readonly TextBlock corrected = Label("");
    private readonly Button translate = ActionButton("离线翻译");
    private readonly StackPanel ai = new();
    private readonly TextBlock service = Label("");
    private bool selecting;
    private readonly ComboBox skill = Choices("整句校译","原文纠错","商务润色","自由问答");
    private readonly TextBox endpoint = new() { MinWidth = 260, Margin = new Thickness(4) };
    private readonly TextBox model = new() { MinWidth = 120, Margin = new Thickness(4) };
    private readonly PasswordBox key = new() { MinWidth = 130, Margin = new Thickness(4) };
    private readonly TextBlock status = Label("在此输入或粘贴草稿，稍停即可离线预览。");
    private readonly TextBlock settingsStatus = Label("只有点「发送给 AI」才会将本框内容发送到指定服务，可能产生费用。");
    private readonly Button copy = ActionButton("复制结果");
    private readonly Button read = ActionButton("听读");
    private readonly CheckBox slow = new() { Content = "慢速", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5) };
    private CancellationTokenSource? pending;
    private bool disposed;
    private object? voice;
    private int revision;

    private static ComboBox LanguagePicker(string tooltip) => new()
    {
        Width = 150, MaxDropDownHeight = 325, IsTextSearchEnabled = true,
        Padding = new Thickness(7,5,7,5), Margin = new Thickness(3), ToolTip = tooltip
    };

    private static TextBox Editor(bool readOnly) => new()
    {
        AcceptsReturn = true, IsReadOnly = readOnly, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 84, MaxHeight = 180,
        FontSize = 16, Padding = new Thickness(9), Margin = new Thickness(0,4,0,6),
        IsUndoEnabled = !readOnly
    };
    private static TextBlock Label(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4,6,4,5),
        VerticalAlignment = VerticalAlignment.Center
    };
    private static ComboBox Choices(params string[] choices) => new()
    {
        ItemsSource = choices, SelectedIndex = 0, Padding = new Thickness(7,5,7,5),
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3)
    };
    private static Button ActionButton(string label, RoutedEventHandler? handler = null)
    {
        var b = new Button { Content = label, Padding = new Thickness(12,6,12,6), Margin = new Thickness(3) };
        if (handler != null) b.Click += handler;
        return b;
    }

    public TranslationPanel() : this(Path.Combine(AppContext.BaseDirectory, "models"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SuperAssist", "translator.dat")) { }

    internal TranslationPanel(string models, string profilePath)
    {
        translator = new DraftTranslator(models);
        Vault = profilePath;
        var content = new StackPanel { Margin = new Thickness(12,8,12,12) };
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };
        content.Children.Add(new WrapPanel { Children =
        {
            mode, from, ActionButton("互换", (_,_) => Swap()), to
        }});
        content.Children.Add(Label("原文"));
        content.Children.Add(source);
        content.Children.Add(ai);
        content.Children.Add(new WrapPanel { Children =
        {
            translate, ActionButton("停止", (_,_) => Cancel()), ActionButton("清空", (_,_) => source.Clear())
        }});
        content.Children.Add(status);
        corrected.Visibility = Visibility.Collapsed;
        content.Children.Add(corrected);
        content.Children.Add(Label("译文 / 处理结果"));
        content.Children.Add(answer);
        content.Children.Add(new WrapPanel { Children =
        {
            copy, read, slow, ActionButton("停止朗读", (_,_) => Silence()),
            ActionButton("听读原文", (_,_) => Speak(source.Text))
        }});
        content.Children.Add(Label("AI 与离线模型都有可能误译。发送前请核对否定词、金额、币种、交期和运费。"));
        var options = new StackPanel();
        options.Children.Add(Label("填写兼容 Chat Completions 的完整 HTTPS 地址，包含 /chat/completions。"));
        options.Children.Add(ActionButton("使用 DeepSeek 官方接口", (_,_) => SetDeepSeek()));
        options.Children.Add(endpoint);
        options.Children.Add(new WrapPanel { Children =
        {
            Label("模型"), model, Label("密钥"), key,
            ActionButton("加密保存", (_,_) => SaveProfile()), ActionButton("移除设置", (_,_) => ForgetProfile())
        }});
        ai.Children.Add(new WrapPanel { Children = { skill, service } });
        ai.Children.Add(new Expander { Header = "配置 AI 服务", Content = options, Margin = new Thickness(4) });
        ai.Children.Add(settingsStatus);
        SetDeepSeek();
        LoadProfile();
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
            from.IsEnabled = to.IsEnabled = !Online || skill.SelectedIndex == 0;
            Refresh();
        };
        from.SelectionChanged += (_,_) => Refresh();
        to.SelectionChanged += (_,_) => Refresh();
        endpoint.TextChanged += (_,_) => { key.Clear(); UpdateService(); if (Online) Cancel(); };
        model.TextChanged += (_,_) => { UpdateService(); if (Online) Cancel(); };
        key.PasswordChanged += (_,_) => { if (Online) Cancel(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            if (pending != null) Cancel();
            else Silence();
        };
    }

    private bool Online => mode.SelectedIndex == 1;
    private void SetDeepSeek()
    {
        endpoint.Text = AssistantProfile.DeepSeek;
        model.Text = AssistantProfile.DefaultModel;
    }

    private void UpdateService()
    {
        string host = new AssistantProfile(endpoint.Text.Trim(), "", "").Address?.IdnHost ?? "请检查地址";
        service.Text = host + " · 点击后发送，最多 3 次请求，可能收费";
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
            ai.Visibility = Online ? Visibility.Visible : Visibility.Collapsed;
            translate.Content = Online ? "发送给 AI" : "离线翻译";
            from.IsEnabled = to.IsEnabled = !Online || skill.SelectedIndex == 0;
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
        Show(skill.SelectedIndex == 0 ? "中文先校对，再翻译和复核。其他语言的质量取决于模型。" : "点击发送后处理。");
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
        status.Text = message;
        status.Foreground = warning ? Brushes.Firebrick : SystemColors.ControlTextBrush;
    }

    private void Cancel()
    {
        ++revision;
        pending?.Cancel();
        pending = null;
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
        finally { if (id == revision) pending = null; }
    }

    private void SaveProfile()
    {
        try
        {
            var profile = Profile();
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
            settingsStatus.Text = "已用当前 Windows 账户加密保存，点击发送才会外发，可能产生费用。";
        }
        catch { settingsStatus.Text = "保存失败。"; }
    }

    private void LoadProfile()
    {
        if (!File.Exists(Vault)) return;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(Vault), null, DataProtectionScope.CurrentUser);
            try
            {
                var p = JsonSerializer.Deserialize<AssistantProfile>(bytes)!;
                endpoint.Text = p.Endpoint;
                model.Text = p.Model;
                key.Password = p.Token;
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
        catch { settingsStatus.Text = "无法删除本机配置。"; }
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
        }
        catch { Show("无法调用 Windows 语音服务，请检查语音包。", true); }
    }

    private void Silence()
    {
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
    }
}
