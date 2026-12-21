using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using NAudio.Wave;

namespace SuperAssist;

public sealed class VoicePanel : UserControl, IDisposable
{
    public event Action<string>? Recognized;
    private readonly Button start = MakeButton("开始听写");
    private readonly Button stop = MakeButton("结束");
    private readonly Button cancel = MakeButton("取消");
    private readonly Button copy = MakeButton("复制文字");
    private readonly Button translate = MakeButton("转到翻译");
    private readonly ComboBox devices = new() { VerticalAlignment=VerticalAlignment.Center,MinHeight=32 };
    private readonly Button clear=MakeButton("清空");
    private readonly TextBlock hint=new() {Text="听写内容将在这里显示",Margin=new Thickness(12,8,12,0),
        VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,TextWrapping=TextWrapping.Wrap};
    private readonly ProgressBar progress=new() {Height=3,Margin=new Thickness(0,0,0,4)};
    private readonly TextBlock status = new() { FontSize=12, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,8,0,8) };
    private readonly TextBox draft = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding=new Thickness(12,8,12,8), VerticalContentAlignment=VerticalAlignment.Top,
        FontSize = 16, IsUndoEnabled = false
    };
    internal event Action? Configure;
    internal DictationReview Review {get;}=new();
    private AssistantProfile? profile;
    readonly CheckBox useAi=new(){Content="结束后用 AI 校对整段",Tag="switch",Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock notice=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
    readonly Button undo=MakeButton("恢复听写");
    string? before,after;
    internal void SetProfile(AssistantProfile? saved)
    {
        Review.Release();
        useAi.IsChecked=false;
        profile=saved;
        useAi.IsEnabled=saved?.Valid==true;
        notice.Text=useAi.IsEnabled?$"开启后，本次运行期间浮栏与窗口的听写文字将发往 {saved!.Address!.IdnHost}，可能收费。":"配置服务后，可选择发送听写文字进行校对。";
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
    private LocalDictation? recognizer;

    private static Button MakeButton(string text) => new() { Content=text, Margin=new Thickness(8,0,0,0),
        MinHeight=32,Padding=new Thickness(8,4,8,4),FontSize=13 };

    private void Show(string text,string color="Secondary")
    {
        status.Text=text;
        status.SetResourceReference(TextBlock.ForegroundProperty,color);
    }

    public VoicePanel()
    {
        var view=new DockPanel();
        Content=view;
        start.Tag=stop.Tag="primary";
        clear.Tag="text";
        Show("请先暂停外放。关窗会取消听写。");
        hint.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
        notice.SetResourceReference(TextBlock.ForegroundProperty,"Secondary");
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        AutomationProperties.SetName(devices,"麦克风");
        AutomationProperties.SetName(draft,"听写草稿");
        AutomationProperties.SetName(progress,"正在听写或处理录音");
        var configure=MakeButton("配置 AI");
        configure.Tag="text";
        configure.Click+=(_,_)=>{if(!preview)Configure?.Invoke();};
        useAi.Checked+=(_,_)=>Review.Allow(profile);
        useAi.Unchecked+=(_,_)=>Review.Release();
        SetProfile(null);
        undo.Click+=(_,_)=>{ if(abort==null && before!=null && draft.Text==after)draft.Text=before; };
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
        Add(status,Dock.Top);
        Add(progress,Dock.Top);
        var configureRow=new DockPanel{Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(configure,Dock.Right);
        configureRow.Children.Add(configure);configureRow.Children.Add(useAi);
        Add(new ScrollViewer{Content=notice,MaxHeight=52,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false},Dock.Bottom);
        Add(configureRow,Dock.Bottom);
        var rule=new Border{Height=1,Margin=new Thickness(0,8,0,0)};
        rule.SetResourceReference(Border.BackgroundProperty,"Rule");
        Add(rule,Dock.Bottom);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0),
            Children={undo,clear,translate,copy}};
        Add(actions,Dock.Bottom);
        view.Children.Add(new Grid { Children={draft,hint}, ClipToBounds=true });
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
        draft.TextChanged += (_,_) => { if (draft.Text!=after)before=after=null; UpdateControls(); };
        clear.Click += (_,_) => { if (abort == null) draft.Clear(); };
        copy.Click += (_,_) =>
        {
            if(preview)return;
            try { System.Windows.Clipboard.SetText(draft.Text);Show("已复制听写文字。","Success"); }
            catch {Show("剪贴板正忙，请稍后重试。","Danger");}
        };
        translate.Click += (_,_) => {if(!preview)Recognized?.Invoke(draft.Text);};
        IsVisibleChanged += (_,_) => { if (!IsVisible) abort?.Cancel(); };
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool active = abort != null || previewBusy;
        draft.IsReadOnly = active;
        hint.Visibility=draft.Text.Length==0 && !active?Visibility.Visible:Visibility.Collapsed;
        clear.IsEnabled=!active && draft.Text.Length!=0;
        start.Visibility=active?Visibility.Collapsed:Visibility.Visible;
        stop.Visibility=cancel.Visibility=progress.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        progress.IsIndeterminate=active && !preview && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        undo.Visibility=before!=null?Visibility.Visible:Visibility.Collapsed;
        devices.IsEnabled = start.IsEnabled = !active;
        cancel.IsEnabled = active;
        undo.IsEnabled=!active && before!=null;
        stop.IsEnabled = previewBusy || active && finish?.IsCancellationRequested == false;
        copy.IsEnabled = translate.IsEnabled = !active && !string.IsNullOrWhiteSpace(draft.Text);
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
        var old = draft.Text;
        var consent=Review.Current;
        string WithPrevious(string text) => old.Length == 0 ? text : old + Environment.NewLine + text;
        using var close = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var discard = new CancellationTokenSource();
        finish = close;
        abort = discard;
        UpdateControls();
        var device = devices.SelectedIndex - 1;
        Show("正在加载本地语音模型…","Info");
        var progress = new Progress<string>(s =>
        {
            if (disposed || abort != discard || close.IsCancellationRequested || discard.IsCancellationRequested) return;
            draft.Text = WithPrevious(s);
            draft.ScrollToEnd();
        });
        try
        {
            var result = await Task.Run(async () =>
            {
                recognizer ??= new LocalDictation(Path.Combine(AppContext.BaseDirectory, "models", "paraformer"));
                return await recognizer.Record(device, progress, () => Dispatcher.InvokeAsync(() =>
                {
                    if (!disposed && abort == discard && !discard.IsCancellationRequested)
                        Show("正在听写，说完后点「结束」。","Info");
                }), close.Token, discard.Token);
            }, discard.Token);
            discard.Token.ThrowIfCancellationRequested();
            if(result.Length==0){draft.Text=old;Show("没有听清，请靠近麦克风重试。已保留原文。","Warning");return;}
            draft.Text=WithPrevious(result);
            stop.IsEnabled=false;
            Show(consent.Service==null?"正在整理听写…":"正在校对整段…","Info");
            var reviewed=await Task.Run(()=>DictationReview.Finish(result,consent,discard.Token),discard.Token);
            discard.Token.ThrowIfCancellationRequested();
            var final=consent.Revoked.IsCancellationRequested?result:reviewed.Text;
            after=WithPrevious(final);
            before=final==result?null:WithPrevious(result);
            draft.Text=after;
            draft.ScrollToEnd();
            Show(reviewed.Warning.Length>0?reviewed.Warning:
                reviewed.Corrected.Length>0&&!consent.Revoked.IsCancellationRequested?"AI 校对完成，请核对后使用。":"本地听写完成，可编辑后复制。",reviewed.Warning.Length>0?"Warning":"Success");
        }
        catch (OperationCanceledException) { draft.Text = old; Show("已取消本轮录音，保留原文。"); }
        catch (Exception e)
        {
            draft.Text = old;
            Show(e is InvalidDataException ? e.Message : "听写未完成，请检查模型、麦克风和系统隐私权限后重试。","Danger");
        }
        finally
        {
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
        draft.Text=state is "data" or "loading" ? "请确认周五能否发货。\n如果时间有变，请提前告诉我。" : "";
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
        if (abort != null) abort.Cancel();
        else recognizer?.Dispose();
    }
}
