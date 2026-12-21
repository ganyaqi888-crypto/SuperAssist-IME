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
using Lang = SuperAssist.Language;

namespace SuperAssist;

public sealed class TranslationPanel : UserControl, IDisposable
{
    private readonly string Vault;
    private readonly DraftTranslator translator;
    internal AssistantProfile? SavedProfile { get; private set; }
    internal event Action<AssistantProfile?>? ProfileChanged;

    private readonly TextBox source = Editor(false), answer = Editor(true);
    private readonly ComboBox mode = Choices("离线","AI"), from = Choices(), to = Choices();
    private readonly ComboBox skill = Choices("整句校译","原文纠错","商务润色","自由问答");
    private readonly TextBlock corrected = Label("");
    private readonly TextBlock status = Label("在本机自动翻译中文和英语");
    private readonly TextBlock service = Label("");
    private readonly TextBlock settingsStatus = Label("密钥仅在此电脑上加密保存。");
    private readonly TextBlock inputTitle = Heading("原文"), resultTitle = Heading("译文");
    private readonly TextBlock sourceHint = Label("输入或粘贴中文、英文"), answerHint = Label("译文将显示在这里");
    private readonly Button translate = ActionButton("离线翻译","primary");
    private readonly Button copy = ActionButton("复制结果");
    private readonly Button read = Icon("\uE767","朗读结果"), readSource = Icon("\uE767","朗读原文");
    private readonly Button stop = ActionButton("停止翻译"), stopVoice = Icon("\uE71A","停止朗读");
    private readonly Button clear = Icon("\uE894","清空原文");
    private readonly CheckBox slow = new() { Content="慢速", ToolTip="慢速朗读原文和结果", Margin=new Thickness(4,0,8,0),
        VerticalAlignment=VerticalAlignment.Center };
    private readonly TextBox endpoint = new() { MinHeight=32 }, model = new() { MinHeight=32 };
    private readonly PasswordBox key = new() { MinHeight=32, VerticalContentAlignment=VerticalAlignment.Center };
    private readonly TextBlock modelName = Label("");
    private readonly Button settings = ActionButton("配置 AI 服务","text");
    private readonly Button forget = ActionButton("移除设置","danger");
    private readonly Button save = ActionButton("加密保存","primary");
    private readonly DockPanel workspace = new(), configuration = new() { Visibility=Visibility.Collapsed };
    private readonly Grid languages = new(), tools = new();
    private readonly ProgressBar progress = new() { Height=3, Visibility=Visibility.Collapsed };
    private readonly System.Windows.Threading.DispatcherTimer speechTimer = new() { Interval=TimeSpan.FromMilliseconds(300) };
    private CancellationTokenSource? pending;
    private bool disposed, selecting, preview, confirming;
    private object? voice;
    private int revision;

    private static TextBox Editor(bool readOnly) => new()
    {
        AcceptsReturn=true, IsReadOnly=readOnly, TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto, VerticalContentAlignment=VerticalAlignment.Top,
        FontSize=15, Padding=new Thickness(12,8,12,8), IsUndoEnabled=!readOnly
    };

    private static TextBlock Label(string text)
    {
        var label=new TextBlock { Text=text, TextWrapping=TextWrapping.Wrap, FontSize=12, VerticalAlignment=VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
        return label;
    }

    private static TextBlock Heading(string text)=>new() { Text=text, FontWeight=FontWeights.SemiBold,
        FontSize=14, VerticalAlignment=VerticalAlignment.Center };

    private static ComboBox Choices(params string[] choices)
    {
        var picker=new ComboBox { MaxDropDownHeight=320, IsTextSearchEnabled=true, MinHeight=32,
            FontSize=13, Padding=new Thickness(8,4,8,4), VerticalContentAlignment=VerticalAlignment.Center };
        if(choices.Length!=0){picker.ItemsSource=choices;picker.SelectedIndex=0;}
        return picker;
    }

    private static Button ActionButton(string text,string? tag=null)=>new() { Content=text, Tag=tag, MinHeight=28,
        Padding=new Thickness(8,4,8,4), FontSize=13, VerticalAlignment=VerticalAlignment.Center };

    private static TextBlock Symbol(string glyph)
    {
        var label=new TextBlock { Text=glyph, FontSize=16, VerticalAlignment=VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.FontFamilyProperty,"SymbolFont");
        return label;
    }

    private static Button Icon(string glyph,string name)
    {
        var button=ActionButton(name,"icon");
        button.Content=Symbol(glyph);
        button.MinWidth=32;
        button.Padding=new Thickness(4);
        button.ToolTip=name;
        AutomationProperties.SetName(button,name);
        return button;
    }

    private static DockPanel Toolbar(FrameworkElement label,params UIElement[] actions)
    {
        var row=new StackPanel { Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Center };
        foreach(var action in actions)row.Children.Add(action);
        DockPanel.SetDock(row,Dock.Right);
        return new DockPanel { Children={row,label} };
    }

    private static void Place(DockPanel parent,FrameworkElement child,Dock edge)
    {
        DockPanel.SetDock(child,edge);
        parent.Children.Add(child);
    }

    private static ScrollViewer Lines(TextBlock label,double max)=>new() { Content=label, MaxHeight=max, Focusable=false,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };

    private void BuildTools()
    {
        var swap=Icon("\uE8AB","互换原文和译文语言");
        swap.Click+=(_,_)=>Swap();
        swap.Margin=new Thickness(4,0,4,0);
        languages.ColumnDefinitions.Add(new ColumnDefinition());
        languages.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
        languages.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1.18,GridUnitType.Star) });
        languages.Children.Add(from);
        languages.Children.Add(swap);
        languages.Children.Add(to);
        Grid.SetColumn(swap,1);Grid.SetColumn(to,2);
        mode.ToolTip="离线中英互译或 AI 辅助";
        mode.MinWidth=72;
        mode.Margin=new Thickness(0,0,8,0);
        skill.Margin=new Thickness(0,0,4,0);
        modelName.TextTrimming=TextTrimming.CharacterEllipsis;
        modelName.TextWrapping=TextWrapping.NoWrap;
        modelName.Margin=new Thickness(8,0,0,0);
        settings.Content=new DockPanel{Children={Symbol("\uE713"),modelName}};
        settings.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        settings.Click+=(_,_)=>ConfigureAi();
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
        tools.ColumnDefinitions.Add(new ColumnDefinition());
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1.25,GridUnitType.Star) });
        tools.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        tools.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        tools.Children.Add(mode);tools.Children.Add(languages);tools.Children.Add(skill);tools.Children.Add(settings);
        Grid.SetColumn(skill,1);
        Grid.SetColumn(settings,2);
        Place(workspace,tools,Dock.Top);
        service.Margin=new Thickness(0,4,0,0);
        var notice=Lines(service,36);
        Place(workspace,notice,Dock.Top);
    }

    private void BuildConfiguration()
    {
        configuration.MaxWidth=640;
        var back=ActionButton("返回翻译","text");
        back.Click+=(_,_)=>CloseSettings();
        var heading=Heading("配置 AI 服务");
        heading.FontSize=16;
        Place(configuration,Toolbar(heading,back),Dock.Top);
        save.Click+=(_,_)=>{if(!preview)SaveProfile();};
        forget.Click+=(_,_)=>
        {
            if(preview)return;
            if(confirming){ResetConfirmation(); ForgetProfile(); return;}
            confirming=true;
            forget.Content="确认移除";
            save.Content="取消";
            SettingsMessage("将删除本机保存的服务、模型和密钥。","Warning");
        };
        save.Margin=new Thickness(8,0,0,0);
        var actions=Toolbar(new Border(),forget,save);
        actions.Margin=new Thickness(0,8,0,0);
        Place(configuration,actions,Dock.Bottom);
        Place(configuration,Lines(settingsStatus,52),Dock.Bottom);
        var preset=ActionButton("DeepSeek 预设","text");
        preset.ToolTip="填入官方地址和默认模型。更改地址会清空密钥。";
        preset.Click+=(_,_)=>SetDeepSeek();
        var fields=new StackPanel{HorizontalAlignment=HorizontalAlignment.Stretch};
        var tip=Label("使用兼容 Chat Completions 的完整 HTTPS 地址。");
        tip.Margin=new Thickness(0,4,0,8);
        fields.Children.Add(Toolbar(Heading("服务地址"),preset));
        fields.Children.Add(endpoint);
        fields.Children.Add(tip);
        foreach(var (caption,field) in new (string,Control)[]{("模型",model),("API 密钥",key)})
        {
            var label=Heading(caption);
            label.Width=76;
            fields.Children.Add(new DockPanel{Margin=new Thickness(0,0,0,8),Children={label,field}});
        }
        fields.Children.Add(Label("手动发送后，所选服务会处理原文，最多请求 3 次，可能收费。听写校对需另行开启。"));
        configuration.Children.Add(new ScrollViewer { Content=fields, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Focusable=false, Margin=new Thickness(0,8,0,8) });
    }

    private static DockPanel Pane(DockPanel bar,TextBox box,TextBlock hint)
    {
        var panel=new DockPanel();
        bar.Margin=new Thickness(0,0,0,4);
        Place(panel,bar,Dock.Top);
        hint.IsHitTestVisible=false;
        hint.FontSize=14;
        hint.Margin=new Thickness(12,8,12,0);
        hint.VerticalAlignment=VerticalAlignment.Top;
        panel.Children.Add(new Grid { Children={box,hint}, ClipToBounds=true });
        return panel;
    }

    private Grid BuildLayout()
    {
        foreach(var (control,name) in new (Control,string)[] { (mode,"翻译模式"),(from,"原文语言"),(to,"译文语言"),
            (skill,"AI 任务"),(endpoint,"AI 服务地址"),(model,"模型"),(key,"密钥"),(source,"原文"),(answer,"译文或处理结果"),
            (settings,"配置 AI 服务") })AutomationProperties.SetName(control,name);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(settingsStatus,AutomationLiveSetting.Polite);
        AutomationProperties.SetName(progress,"翻译或 AI 任务进行中");
        BuildConfiguration();
        BuildTools();
        translate.MinWidth=84;
        translate.MinHeight=32;
        stop.Visibility=stopVoice.Visibility=corrected.Visibility=Visibility.Collapsed;
        stop.Click+=(_,_)=>Cancel();
        stopVoice.Click+=(_,_)=>Silence();
        var paste=Icon("\uE77F","粘贴到原文");
        paste.Click+=(_,_)=>{
            if(preview)return;
            try {source.Focus();source.Paste();}
            catch {Show("无法粘贴，请重新复制文字后重试。",true);}
        };
        readSource.Click+=(_,_)=>Speak(source.Text);
        clear.Click+=(_,_)=>{source.Clear();source.Focus();};
        var input=Pane(Toolbar(inputTitle,paste,readSource,clear),source,sourceHint);
        var output=Pane(Toolbar(resultTitle,read,stopVoice,slow,copy),answer,answerHint);
        var panes=new Grid { Margin=new Thickness(0,4,0,0) };
        panes.RowDefinitions.Add(new RowDefinition());
        panes.RowDefinitions.Add(new RowDefinition());
        panes.ColumnDefinitions.Add(new ColumnDefinition());
        panes.ColumnDefinitions.Add(new ColumnDefinition());
        panes.Children.Add(input);panes.Children.Add(output);
        void ArrangeEditors(bool wide)
        {
            panes.ColumnDefinitions[1].Width=wide ? new GridLength(1,GridUnitType.Star) : new GridLength(0);
            panes.RowDefinitions[1].Height=wide ? new GridLength(0) : new GridLength(1,GridUnitType.Star);
            Grid.SetColumn(output,wide?1:0);Grid.SetRow(output,wide?0:1);
            input.Margin=wide ? new Thickness(0,0,6,0) : new Thickness(0);
            output.Margin=wide ? new Thickness(6,0,0,0) : new Thickness(0,4,0,0);
        }
        ArrangeEditors(false);
        // Keep both text areas editable even at the native window's minimum height.
        var body=new ScrollViewer{Content=panes,Focusable=false,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        body.SizeChanged+=(_,e)=>
        {
            bool wide=e.NewSize.Width>=680;
            ArrangeEditors(wide);
            panes.Height=Math.Max(wide?88:176,e.NewSize.Height-4);
        };
        var footer=Toolbar(Lines(status,48),stop,translate);
        footer.Margin=new Thickness(0,8,0,0);
        status.Margin=new Thickness(0,0,8,0);
        Place(workspace,footer,Dock.Bottom);
        Place(workspace,progress,Dock.Bottom);
        Place(workspace,Lines(corrected,36),Dock.Bottom);
        workspace.Children.Add(body);
        PreviewKeyDown+=(_,e)=>
        {
            if(e.Key!=System.Windows.Input.Key.Escape || from.IsDropDownOpen || to.IsDropDownOpen ||
                mode.IsDropDownOpen || skill.IsDropDownOpen)return;
            if(confirming)ResetConfirmation();
            else if(configuration.Visibility==Visibility.Visible)CloseSettings();
            else if(pending!=null)Cancel();
            else if(stopVoice.Visibility==Visibility.Visible)Silence();
            else return;
            e.Handled=true;
        };
        speechTimer.Tick+=(_,_)=>{
            try { if(voice!=null && ((dynamic)voice).Status.RunningState==2)return; }
            catch(COMException){}
            EndPlayback();
        };
        return new Grid { Children={workspace,configuration} };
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
        if(Online)Show("手动发送后校译并复核。");
        copy.IsEnabled = read.IsEnabled = false;
        UpdateEditors();
        answer.TextChanged+=(_,_)=>UpdateEditors();
        copy.Click += (_,_) =>
        {
            if(preview)return;
            try { System.Windows.Clipboard.SetText(answer.Text); Show("已复制结果。"); }
            catch { Show("剪贴板暂时被占用，请稍后重试。",true); }
        };
        read.Click += (_,_) => Speak(answer.Text);
        translate.Click += (_,_) => Start(Online, false);
        source.TextChanged += (_,_) => {UpdateEditors(); Refresh();};
        mode.SelectionChanged += (_,_) => { ResetLanguages(); Refresh(); };
        skill.SelectionChanged += (_,_) =>
        {
            UpdateTask();
            Refresh();
        };
        from.SelectionChanged += (_,_) => {UpdateLanguageHints(); Refresh();};
        to.SelectionChanged += (_,_) => {UpdateLanguageHints(); Refresh();};
        endpoint.TextChanged += (_,_) => { key.Clear(); UpdateService(); ProfileEdited(); };
        model.TextChanged += (_,_) => {UpdateService(); ProfileEdited();};
        key.PasswordChanged += (_,_) => {UpdateService();ProfileEdited();};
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
        workspace.Visibility=Visibility.Collapsed;
        configuration.Visibility=Visibility.Visible;
        Silence();
        Dispatcher.InvokeAsync(() =>
        {
            if (disposed || preview || configuration.Visibility!=Visibility.Visible) return;
            endpoint.Focus();
            endpoint.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CloseSettings()
    {
        ResetConfirmation();
        configuration.Visibility=Visibility.Collapsed;
        workspace.Visibility=Visibility.Visible;
        if(!preview)source.Focus();
    }

    private void SettingsMessage(string text,string brush="Secondary")
    {
        settingsStatus.Text=text;
        settingsStatus.SetResourceReference(TextBlock.ForegroundProperty,brush);
    }

    private void ResetConfirmation()
    {
        if(!confirming)return;
        confirming=false;
        forget.Content="移除设置";
        save.Content="加密保存";
        SettingsMessage("保留当前设置。");
    }

    private void SetDeepSeek()
    {
        endpoint.Text = AssistantProfile.DeepSeek;
        model.Text = AssistantProfile.DefaultModel;
    }

    private void UpdateService()
    {
        var host=new AssistantProfile(endpoint.Text.Trim(),"","").Address?.IdnHost;
        service.Text=host==null ? "请先配置有效的 HTTPS 服务地址。" :
            host+(skill.SelectedIndex==0?" · 每次发送最多请求 3 次，可能收费":" · 手动发送，可能收费");
        using var secret=key.SecurePassword;
        modelName.Text=model.Text.Trim().Length==0 || (!preview && secret.Length==0) ? "配置 AI 服务" : model.Text.Trim();
        settings.ToolTip="配置 AI 服务 · "+model.Text.Trim();
        AutomationProperties.SetHelpText(settings,service.Text);
    }

    private void ProfileEdited()
    {
        if(!Online || disposed || preview)return;
        ResetConfirmation();
        Cancel();
        SettingsMessage(SavedProfile==null ? "保存后可在听写窗口开启 AI 校对。" : "更改未保存，听写校对仍使用原配置。");
    }

    private void UpdateEditors()
    {
        bool empty=string.IsNullOrWhiteSpace(source.Text);
        clear.IsEnabled=source.Text.Length!=0;
        translate.IsEnabled=readSource.IsEnabled=!empty;
        sourceHint.Visibility=source.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        answerHint.Visibility=answer.Text.Length==0 && stop.Visibility!=Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTask()
    {
        bool translating=!Online || skill.SelectedIndex==0;
        from.IsEnabled=to.IsEnabled=translating;
        languages.Visibility=translating?Visibility.Visible:Visibility.Collapsed;
        Grid.SetColumn(languages,Online?0:1);
        Grid.SetRow(languages,Online?1:0);
        Grid.SetColumnSpan(languages,Online?3:2);
        languages.Margin=Online?new Thickness(0,4,0,0):new Thickness(0);
        inputTitle.Text=Online && skill.SelectedIndex==3 ? "问题" : "原文";
        resultTitle.Text=translating?"译文":skill.SelectedIndex switch {1=>"校对结果",2=>"润色结果",_=>"AI 回答"};
        sourceHint.Text=!Online ? "输入或粘贴中文、英文" : skill.SelectedIndex switch {
            1=>"输入需要校对的文字",2=>"输入需要润色的商务消息",3=>"输入问题，手动发送给 AI",_=>"输入需要校对并翻译的原文"};
        answerHint.Text=resultTitle.Text+"将显示在这里";
        AutomationProperties.SetName(source,inputTitle.Text);
        AutomationProperties.SetName(answer,resultTitle.Text);
        stop.Content=Online?"停止生成":"停止翻译";
        UpdateService();
        UpdateEditors();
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
            UpdateLanguageHints();
            settings.Visibility=skill.Visibility=service.Visibility=Online?Visibility.Visible:Visibility.Collapsed;
            if(!Online && configuration.Visibility==Visibility.Visible)CloseSettings();
            translate.Content = Online ? "发送给 AI" : "离线翻译";
            translate.ToolTip = Online ? "仅点「发送给 AI」才将原文发送给指定服务。" : "立即在本机翻译";
            UpdateTask();
        }
        finally { selecting = false; }
    }

    private void UpdateLanguageHints()
    {
        from.ToolTip="原文语言 · "+(from.SelectedItem as Lang)?.Description;
        to.ToolTip="译文语言 · "+(to.SelectedItem as Lang)?.Description;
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
        if (selecting || disposed || preview) return;
        if (!Online) { Start(false, true); return; }
        Cancel();
        Show(skill.SelectedIndex==0 ? "手动发送后校译并复核。" : "确认内容后再发送。");
    }

    public void FocusDraft() => Dispatcher.InvokeAsync(() => { if (!disposed) source.Focus(); },
        System.Windows.Threading.DispatcherPriority.Input);

    public void PreviewDraft(string text)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(() => PreviewDraft(text)); return; }
        if (disposed || preview) return;
        mode.SelectedIndex = 0;
        if (source.Text == text) Refresh();
        else source.Text = text ?? "";
    }

    private void Show(string message, bool warning = false)
    {
        status.Text=warning ? "注意  "+message : message;
        status.SetResourceReference(TextBlock.ForegroundProperty,warning?"Danger":"Secondary");
    }

    private void Busy(bool busy)
    {
        settings.IsEnabled=!busy;
        stop.Visibility=progress.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        translate.Visibility=busy?Visibility.Collapsed:Visibility.Visible;
        progress.IsIndeterminate=busy && !preview && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        progress.Value=busy && !progress.IsIndeterminate?100:0;
        UpdateEditors();
    }

    // Screenshot fixtures are terminal for this isolated instance. Never start a translator or service.
    internal void PreviewState(string state)
    {
        preview=true;
        Cancel();
        CloseSettings();
        key.Clear();
        SetDeepSeek();
        mode.SelectedIndex=state is "ai" or "settings" or "error"?1:0;
        skill.SelectedIndex=state=="ai"?2:0;
        from.SelectedItem=Lang.Detect;
        to.SelectedItem=Lang.AutoTarget;
        source.Text=state switch {
            "ai"=>"样品已经寄出，收到后请告诉我。", "data" or "loading" or "error"=>"请确认周五能否发货。",_=>""};
        answer.Text=state switch {
            "ai"=>"样品已寄出，烦请您在收到后告知。谢谢！", "data"=>"Could you confirm whether you can ship on Friday?",_=>""};
        copy.IsEnabled=read.IsEnabled=answer.Text.Length>0;
        Busy(state=="loading");
        Show(state switch {
            "data"=>"离线翻译完成，请核对交期。","loading"=>"正在本机翻译…",
            "error"=>"连接失败，请检查服务地址和网络后重试。","ai"=>"润色完成，请核对后使用。",
            _=>"在本机自动翻译中文和英语"},state=="error");
        if(state=="settings")
        {
            SettingsMessage("密钥仅在此电脑上加密保存。");
            ConfigureAi();
        }
    }

    private void Cancel()
    {
        ++revision;
        pending?.Cancel();
        pending = null;
        Busy(false);
        Silence();
        answer.Clear();
        corrected.Text = "";
        corrected.Visibility = Visibility.Collapsed;
        copy.IsEnabled = read.IsEnabled = false;
        Show(Online ? "草稿仅在本机编辑。" : "在本机自动翻译中文和英语");
    }

    private AssistantProfile Profile() => new(endpoint.Text.Trim(), model.Text.Trim(), key.Password.Trim());

    private async void Start(bool online, bool delay)
    {
        if (disposed || preview) return;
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
        Busy(true);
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
                online ? "AI 处理完成，请核对后使用。" : "请核对否定词、金额、币种、交期和运费。", warning.Length != 0);
        }
        catch (OperationCanceledException)
        {
            if (id == revision) Show("请求超时，已保留原文，请重试。",true);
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
                Busy(false);
            }
        }
    }

    private void SaveProfile()
    {
        if(confirming){ResetConfirmation();return;}
        AssistantProfile profile;
        try
        {
            profile = Profile();
            if (!profile.Valid)
            {
                SettingsMessage("请填写完整 HTTPS 地址、模型名和密钥。","Danger");
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Vault)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(profile);
            try { File.WriteAllBytes(Vault + ".new", ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            File.Move(Vault + ".new", Vault, true);
            SettingsMessage("已用当前 Windows 账户加密保存。","Success");
        }
        catch { SettingsMessage("保存失败，请检查目录权限后重试。","Danger"); return; }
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
        catch { SettingsMessage("配置读取失败，请移除后重新设置。","Danger"); }
    }

    private void ForgetProfile()
    {
        Cancel();
        key.Clear(); SetDeepSeek();
        try
        {
            File.Delete(Vault);
            File.Delete(Vault + ".new");
            SettingsMessage("已移除本机 AI 配置。","Success");
        }
        catch { SettingsMessage("本次已停用，未能完全删除本机配置。","Warning"); }
        SavedProfile = null;
        ProfileChanged?.Invoke(null);
    }

    private void Speak(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || disposed || preview) return;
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
            stopVoice.Visibility=Visibility.Visible;
            read.Visibility=Visibility.Collapsed;
            speechTimer.Start();
        }
        catch { Show("无法调用 Windows 语音服务，请检查语音包。", true); }
    }

    private void EndPlayback()
    {
        speechTimer.Stop();
        read.Visibility=Visibility.Visible;
        stopVoice.Visibility=Visibility.Collapsed;
    }

    private void Silence()
    {
        EndPlayback();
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
