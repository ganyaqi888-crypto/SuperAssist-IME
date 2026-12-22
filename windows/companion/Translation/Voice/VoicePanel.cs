using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;
using NAudio.Wave;

namespace SuperAssist;

public sealed class VoicePanel : UserControl, IDisposable
{
    public event Action<string>? Recognized;
    private readonly Button start = MakeButton("开始听写");
    private readonly Button stop = MakeButton("结束");
    private readonly Button cancel = MakeButton("取消");
    private readonly Button copy = MakeButton("复制文字");
    private readonly Button copyTranslation = MakeButton("复制译文");
    private readonly Button recordings = MakeButton("本地记录");
    private readonly CheckBox save = new() { Content="自动保存录音和文字",FontSize=13,VerticalAlignment=VerticalAlignment.Center,
        ToolTip="仅存本机，约 115 MB/小时。取消、关窗或清空草稿不会删除已保存文件。" };
    private readonly CheckBox distinguish = new() { Content="区分说话人",FontSize=13,VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(12,0,0,0),ToolTip="根据每段声音估计编号。相似声音或同时发言可能分错，编号仅限本轮。" };
    private readonly ComboBox devices = new() { VerticalAlignment=VerticalAlignment.Center,MinHeight=32 };
    private readonly Button clear=MakeButton("清空");
    private readonly TextBlock hint=new() {Text="听写内容将在这里显示",Margin=new Thickness(12,8,12,0),
        VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock status = new() { FontSize=12, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,4,0,4) };
    private readonly TextBlock clock = new() { FontSize=12, VerticalAlignment=VerticalAlignment.Center };
    private const string TranslationTitle = "实时译文  ·  本机中英互译";
    private readonly TextBlock subtitle = new() { Text=TranslationTitle, FontSize=12, Margin=new Thickness(0,3,0,3) };
    private readonly TextBox draft = Editor(false), translated = Editor(true);
    private static TextBox Editor(bool readOnly) => new()
    {
        IsReadOnly=readOnly,
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding=new Thickness(10,5,10,5), VerticalContentAlignment=VerticalAlignment.Top,
        FontSize = readOnly ? 14 : 16, IsUndoEnabled = false
    };
    internal event Action? Configure;
    internal DictationReview Review {get;}=new();
    private AssistantProfile? profile;
    readonly CheckBox useAi=new(){Content="结束后用 AI 校对整段",Tag="switch",Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center,FontSize=13};
    readonly TextBlock notice=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
    readonly Button undo=MakeButton("恢复听写");
    string? before,after;
    internal void SetProfile(AssistantProfile? saved)
    {
        Review.Release();
        useAi.IsChecked=false;
        profile=saved;
        useAi.IsEnabled=saved?.Valid==true;
        notice.Visibility=useAi.IsEnabled?Visibility.Visible:Visibility.Collapsed;
        notice.Text=useAi.IsEnabled?$"开启后，本次运行中浮栏与窗口的整段听写文字将发往 {saved!.Address!.IdnHost}，可能收费。":"";
    }

    internal void Append(string s)
    {
        if(disposed||abort!=null)return;
        draft.AppendText((draft.Text.Length==0?"":Environment.NewLine)+s);
        draft.ScrollToEnd();
        Show("内容较长，已转为草稿，请核对后复制。");
    }
    private bool disposed, preview, previewBusy;
    private CancellationTokenSource? finish;
    private CancellationTokenSource? abort;
    private CancellationTokenSource? editing;
    private LocalDictation? recognizer;
    private readonly string models;
    private readonly DraftTranslator translator;

    private static Button MakeButton(string text) => new() { Content=text, Margin=new Thickness(8,0,0,0),
        MinHeight=28,Padding=new Thickness(7,3,7,3),FontSize=13 };

    private void Show(string text,string color="Secondary")
    {
        status.Text=text;
        status.SetResourceReference(TextBlock.ForegroundProperty,color);
    }

    public VoicePanel() : this(Path.Combine(AppContext.BaseDirectory, "models")) { }

    internal VoicePanel(string models)
    {
        this.models=models;
        translator=new DraftTranslator(models);
        var view=new DockPanel();
        Content=view;
        start.Tag=stop.Tag="primary";
        clear.Tag=recordings.Tag="text";
        Show("请先暂停外放。关窗会取消听写，默认不保存。");
        hint.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
        notice.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
        subtitle.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
        clock.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        AutomationProperties.SetName(devices,"麦克风");
        AutomationProperties.SetName(draft,"听写草稿");
        AutomationProperties.SetName(translated,"本机实时译文");
        var configure=MakeButton("配置 AI");
        configure.Tag="text";
        configure.Click+=(_,_)=>{if(!preview)Configure?.Invoke();};
        useAi.Checked+=(_,_)=>Review.Allow(profile);
        useAi.Unchecked+=(_,_)=>Review.Release();
        SetProfile(null);
        undo.Click+=(_,_)=>{ if(abort==null && before!=null && draft.Text==after)SetTexts(before,translated.Text); };
        devices.Items.Add("Windows 默认麦克风");
        devices.SelectedIndex = 0;
        void Add(FrameworkElement child,Dock dock)
        {
            DockPanel.SetDock(child,dock);
            view.Children.Add(child);
        }
        var controls=new StackPanel{Orientation=Orientation.Horizontal,Children={start,stop,cancel}};
        DockPanel.SetDock(controls,Dock.Right);
        var mic=new TextBlock{Text="\uE720",FontSize=16,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        mic.SetResourceReference(TextBlock.FontFamilyProperty,"SymbolFont");
        Add(new DockPanel{Children={controls,mic,devices}},Dock.Top);
        DockPanel.SetDock(clock,Dock.Right);
        Add(new DockPanel{Children={clock,status}},Dock.Top);
        var configureRow=new DockPanel();
        DockPanel.SetDock(configure,Dock.Right);
        configureRow.Children.Add(configure);configureRow.Children.Add(useAi);
        Add(new ScrollViewer{Content=notice,MaxHeight=40,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false},Dock.Bottom);
        Add(configureRow,Dock.Bottom);
        DockPanel.SetDock(recordings,Dock.Right);
        Add(new DockPanel { Children={recordings,new StackPanel { Orientation=Orientation.Horizontal,
            Children={save,distinguish} }} },Dock.Bottom);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,4,0,0),
            Children={undo,clear,copy,copyTranslation}};
        Add(actions,Dock.Bottom);
        var editors=new Grid { ClipToBounds=true };
        editors.RowDefinitions.Add(new RowDefinition());
        editors.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        editors.RowDefinitions.Add(new RowDefinition());
        editors.Children.Add(draft);
        editors.Children.Add(hint);
        Grid.SetRow(subtitle,1);
        Grid.SetRow(translated,2);
        editors.Children.Add(subtitle);
        editors.Children.Add(translated);
        view.Children.Add(editors);
        devices.DropDownOpened += (_,_) =>
        {
            if(preview)return;
            try
            {
                int selected = devices.SelectedIndex;
                while (devices.Items.Count > 1) devices.Items.RemoveAt(1);
                for (int i = 0; i < WaveInEvent.DeviceCount; ++i) devices.Items.Add(WaveInEvent.GetCapabilities(i).ProductName);
                devices.SelectedIndex = Math.Clamp(selected,0,devices.Items.Count-1);
            }
            catch { devices.SelectedIndex = 0; }
        };
        start.Click += (_,_) => Begin();
        stop.Click += (_,_) => Stop();
        cancel.Click += (_,_) => abort?.Cancel();
        draft.TextChanged += (_,_) =>
        {
            if (draft.Text!=after) before=after=null;
            if (!replacing && abort == null && !preview && !disposed) TranslateEdit();
            UpdateControls();
        };
        save.Checked += (_,_) => Show("约 115 MB/小时，仅存本机。取消或清空不会删除文件。");
        save.Unchecked += (_,_) => Show("本轮不保存录音和文字。关窗会取消听写。");
        recordings.Click += (_,_) =>
        {
            if (preview) return;
            try
            {
                if (!Directory.Exists(VoiceArchive.Home)) { Show("还没有本地记录。开始前勾选自动保存即可。"); return; }
                Process.Start(new ProcessStartInfo(VoiceArchive.Home) { UseShellExecute=true })?.Dispose();
            }
            catch { Show("无法打开本地记录目录。","Warning"); }
        };
        clear.Click += (_,_) => { if (abort == null) draft.Clear(); };
        void Copy(string value)
        {
            if(preview)return;
            try { System.Windows.Clipboard.SetText(value);Show("已复制。","Success"); }
            catch {Show("剪贴板正忙，请稍后重试。","Danger");}
        }
        copy.Click += (_,_) => Copy(draft.Text);
        copyTranslation.Click += (_,_) => Copy(translated.Text);
        var more=new MenuItem { Header="用翻译工具打开原文" };
        more.Click += (_,_) => { if(!preview && abort==null) Recognized?.Invoke(draft.Text); };
        copy.ContextMenu=new ContextMenu { Items={more} };
        IsVisibleChanged += (_,_) =>
        {
            if (!IsVisible) { abort?.Cancel(); editing?.Cancel(); }
        };
        UpdateControls();
    }

    // Editing a short draft (including a long inline insertion) refreshes
    // only the local translation. It never triggers review or rewrites files.
    private async void TranslateEdit()
    {
        editing?.Cancel();
        subtitle.Text=TranslationTitle;
        if (draft.Text.Length > 50000)
        {
            subtitle.Text="草稿超过 5 万字符，编辑内容未同步到译文";
            return;
        }
        translated.Clear();
        if (string.IsNullOrWhiteSpace(draft.Text)) return;
        using var pending = new CancellationTokenSource();
        editing=pending;
        try
        {
            await Task.Delay(400,pending.Token);
            string source=draft.Text;
            var result=await translator.Offline(source,TranslationMode.Auto,pending.Token);
            if (pending.IsCancellationRequested || editing != pending) return;
            translated.Text=result;
            translated.ScrollToEnd();
            UpdateControls();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!pending.IsCancellationRequested) subtitle.Text="暂时无法翻译，请检查本机翻译模型";
        }
        finally { if (editing == pending) editing=null; }
    }

    private void UpdateControls()
    {
        bool active = abort != null || previewBusy;
        draft.IsReadOnly = active;
        hint.Visibility=draft.Text.Length==0 && !active?Visibility.Visible:Visibility.Collapsed;
        clear.IsEnabled=!active && draft.Text.Length!=0;
        start.Visibility=active?Visibility.Collapsed:Visibility.Visible;
        stop.Visibility=cancel.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        undo.Visibility=before!=null?Visibility.Visible:Visibility.Collapsed;
        save.IsEnabled = distinguish.IsEnabled = devices.IsEnabled = start.IsEnabled = !active;
        cancel.IsEnabled = active;
        undo.IsEnabled=!active && before!=null;
        stop.IsEnabled = previewBusy || active && finish?.IsCancellationRequested == false;
        copy.IsEnabled = !active && !string.IsNullOrWhiteSpace(draft.Text);
        copyTranslation.IsEnabled = !active && !string.IsNullOrWhiteSpace(translated.Text);
    }

    bool replacing;
    private void SetTexts(string source, string result)
    {
        replacing=true;
        try
        {
            if(draft.Text!=source) { draft.Text=source; draft.ScrollToEnd(); }
            if(translated.Text!=result) { translated.Text=result; translated.ScrollToEnd(); }
        }
        finally { replacing=false; }
    }

    private void Stop()
    {
        finish?.CancelAfter(0);
        Show("正在处理最后一段…","Info");
        stop.IsEnabled = false;
    }

    private async void Begin()
    {
        if (disposed || preview || abort != null) return;
        editing?.Cancel();
        subtitle.Text=TranslationTitle;
        var old = draft.Text;
        var oldTranslation = translated.Text;
        var consent = Review.Current;
        bool group = distinguish.IsChecked == true;
        var archive = save.IsChecked == true ? new VoiceArchive(VoiceArchive.Home) : null;
        using var close = new CancellationTokenSource();
        using var discard = new CancellationTokenSource();
        finish = close;
        abort = discard;
        UpdateControls();
        var device = devices.SelectedIndex - 1;
        Show("正在加载本地语音模型…","Info");
        var session = new VoiceSession((s,c) => translator.Offline(s,TranslationMode.Auto,c), group, archive, discard.Token);
        var timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(200) };
        var elapsed = new Stopwatch();
        int second = -1;
        bool missing = false;
        timer.Tick += (_,_) =>
        {
            if (disposed || abort != discard || discard.IsCancellationRequested) return;
            if (session.Changed() is { } view)
            {
                SetTexts(view.Text.TrimEnd(),view.Translation.TrimEnd());
                missing = view.Missing;
            }
            var time = elapsed.Elapsed;
            if (!elapsed.IsRunning || close.IsCancellationRequested || second == (int)time.TotalSeconds) return;
            second = (int)time.TotalSeconds;
            clock.Text = $"{second/3600:00}:{time.Minutes:00}:{time.Seconds:00}";
            string state = archive == null ? "不保存" : archive.Failed ? "保存失败" : "自动保存中";
            string message = "正在听写  ·  " + state + (missing ? "  ·  部分译文缺失" : group ? "  ·  说话人为估计" : "");
            if (message != status.Text) Show(message,archive?.Failed == true || missing ? "Warning" : "Info");
        };
        static string Join(string previous, string current) =>
            current.Length == 0 ? previous : previous.Length == 0 ? current : previous + Environment.NewLine + current;
        void Restore() => SetTexts(old, oldTranslation);
        try
        {
            timer.Start();
            await Task.Run(async () =>
            {
                await using (session)
                {
                    discard.Token.ThrowIfCancellationRequested();
                    recognizer ??= new LocalDictation(Path.Combine(models, "paraformer"));
                    await recognizer.RecordSession(device,session, () => Dispatcher.InvokeAsync(() =>
                    {
                        if (!disposed && abort == discard && !discard.IsCancellationRequested) elapsed.Start();
                    }),close.Token,discard.Token);
                    await session.Finish();
                    discard.Token.ThrowIfCancellationRequested();
                    if (!close.IsCancellationRequested)
                        throw new InvalidDataException("麦克风意外停止，请检查设备后重试。");
                }
            });
            timer.Stop();
            discard.Token.ThrowIfCancellationRequested();
            var result = session.Result();
            if(result.Text.Length == 0)
            {
                Restore();
                Show(archive?.Failed == true ? "未听清，保存失败，请检查磁盘空间。"
                    : archive?.Started == true ? "未识别到文字，录音已存入本地记录。" : "没有听清，请靠近麦克风重试。","Warning");
                return;
            }
            string original = Join(old,result.Text);
            SetTexts(original,Join(oldTranslation,result.Translation));
            stop.IsEnabled=false;
            string warning = archive?.Failed == true ? "本地保存不完整，请复制文字。" :
                result.Missing ? "部分译文缺失，请核对原文。" : "";
            if (consent.Service != null && !consent.Revoked.IsCancellationRequested)
            {
                Show("正在校对整段…","Info");
                var reviewed=await Task.Run(()=>DictationReview.Finish(result.Text,consent,discard.Token,
                    preserveLines:true),discard.Token);
                discard.Token.ThrowIfCancellationRequested();
                if (!consent.Revoked.IsCancellationRequested && reviewed.Corrected.Length > 0)
                {
                    before=original;
                    after=Join(old,reviewed.Text);
                    SetTexts(after,translated.Text);
                }
                if (warning.Length == 0) warning = reviewed.Warning;
            }
            Show(warning.Length > 0 ? warning :
                before != null ? "校对完成。译文和本地记录以校对前原文为准。" :
                archive?.Started == true ? "录音和文字已存入本地记录。" : "本机听写完成，可编辑后复制。",
                warning.Length > 0 ? "Warning" : "Success");
        }
        catch (OperationCanceledException)
        {
            Restore();
            Show(archive?.Failed == true ? "已取消，保存不完整。" :
                archive?.Started == true ? "已取消，已存入本地记录的文件仍保留。" : "已取消本轮录音，保留原文。");
        }
        catch (Exception e)
        {
            // Device loss or a capture overrun must not erase hours of dictation.
            var result = session.Result();
            SetTexts(Join(old,result.Text),Join(oldTranslation,result.Translation));
            Show(result.Text.Length > 0 ? "听写中断，已保留定稿。请检查麦克风和磁盘空间。" :
                e is InvalidDataException ? e.Message : "听写未完成，请检查模型、麦克风和系统隐私权限后重试。","Danger");
        }
        finally
        {
            timer.Stop();
            clock.Text="";
            abort = finish = null;
            if (disposed) recognizer?.Dispose();
            else UpdateControls();
        }
    }

    // Only used on isolated screenshot panels. No device enumeration or recording.
    internal void PreviewState(string state)
    {
        preview=true;
        previewBusy=state=="loading";
        bool sample=state is "data" or "loading";
        SetTexts(sample ? "请确认周五能否发货。\n如果时间有变，请提前告诉我。" : "",
            sample ? "Please confirm if you can ship on Friday.\nLet me know in advance if the date changes." : "");
        Show(state switch {
            "loading"=>"正在整理听写…","error"=>"未检测到麦克风，请检查设备和权限后重试。",
            "data"=>"本地听写完成，可编辑后复制。",_=>"请先暂停外放。关窗会取消听写。"
        },state switch {"error"=>"Danger","loading"=>"Info","data"=>"Success",_=>"Secondary"});
        UpdateControls();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Review.Dispose();
        editing?.Cancel();
        if (abort != null) abort.Cancel();
        else recognizer?.Dispose();
        translator.Dispose();
    }
}
