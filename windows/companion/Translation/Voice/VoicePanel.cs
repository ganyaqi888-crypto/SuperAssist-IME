using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
    private readonly ComboBox devices = new() { MinWidth = 180, Margin = new Thickness(4) };
    private readonly TextBlock status = new() { Text = "点击开始后等待录音提示。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4,8,4,8) };
    private readonly TextBox draft = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MinHeight = 135, MaxHeight = 300, Padding = new Thickness(8), Margin = new Thickness(4,6,4,8),
        FontSize = 16, IsUndoEnabled = false
    };
    internal event Action? Configure;
    internal DictationReview Review {get;}=new();
    private AssistantProfile? profile;
    readonly CheckBox useAi=new(){Content="结束后 AI 校对整段",Margin=new Thickness(4),VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock notice=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,0,4,6)};
    readonly Button undo=MakeButton("恢复听写");
    string? before,after;
    internal void SetProfile(AssistantProfile? saved)
    {
        Review.Release();
        useAi.IsChecked=false;
        profile=saved;
        useAi.IsEnabled=saved?.Valid==true;
        notice.Text=useAi.IsEnabled?$"勾选后，本次运行中工具栏和本窗口的听写文字会发往 {saved!.Address!.IdnHost}，可能收费。":"默认只在电脑识别。配置 AI 服务后可选整段纠错。";
    }

    internal void Append(string s)
    {
        if(disposed||abort!=null)return;
        draft.AppendText((draft.Text.Length==0?"":Environment.NewLine)+s);
        draft.ScrollToEnd();
        status.Text="内容较长，已转为草稿，请核对后复制。";
    }
    private bool disposed;
    private CancellationTokenSource? finish;
    private CancellationTokenSource? abort;
    private LocalDictation? recognizer;

    private static Button MakeButton(string text) => new() { Content = text, Margin = new Thickness(4), Padding = new Thickness(12,6,12,6) };

    public VoicePanel()
    {
        var view = new StackPanel { Margin = new Thickness(12) };
        Content = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        start.Tag="primary";
        status.Text="暂停外放音视频后开始。关闭窗口会取消当前听写。";
        var configure=MakeButton("配置 AI");
        configure.Click+=(_,_)=>Configure?.Invoke();
        useAi.Checked+=(_,_)=>Review.Allow(profile);
        useAi.Unchecked+=(_,_)=>Review.Release();
        SetProfile(null);
        undo.Click+=(_,_)=>{ if(abort==null && before!=null && draft.Text==after)draft.Text=before; };
        devices.Items.Add("Windows 默认麦克风");
        devices.SelectedIndex = 0;
        view.Children.Add(new WrapPanel { Children = { devices, start, stop, cancel } });
        view.Children.Add(status);
        view.Children.Add(draft);
        var clear = MakeButton("清空");
        view.Children.Add(new WrapPanel { Children = { copy, translate, undo, clear } });
        view.Children.Add(new WrapPanel { Margin=new Thickness(0,8,0,0),Children={useAi,configure} });
        view.Children.Add(notice);
        devices.DropDownOpened += (_,_) =>
        {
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
            try { System.Windows.Clipboard.SetText(draft.Text); }
            catch { status.Text = "剪贴板暂时被占用。"; }
        };
        translate.Click += (_,_) => Recognized?.Invoke(draft.Text);
        IsVisibleChanged += (_,_) => { if (!IsVisible) abort?.Cancel(); };
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool active = abort != null;
        draft.IsReadOnly = active;
        devices.IsEnabled = start.IsEnabled = !active;
        cancel.IsEnabled = active;
        undo.IsEnabled=!active && before!=null;
        stop.IsEnabled = active && finish?.IsCancellationRequested == false;
        copy.IsEnabled = translate.IsEnabled = !active && !string.IsNullOrWhiteSpace(draft.Text);
    }

    private void Stop()
    {
        finish?.CancelAfter(0);
        status.Text = "正在处理最后一段…";
        stop.IsEnabled = false;
    }

    private async void Begin()
    {
        if (disposed || abort != null) return;
        var old = draft.Text;
        var consent=Review.Current;
        string WithPrevious(string text) => old.Length == 0 ? text : old + Environment.NewLine + text;
        using var close = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var discard = new CancellationTokenSource();
        finish = close;
        abort = discard;
        UpdateControls();
        var device = devices.SelectedIndex - 1;
        status.Text = "正在加载本地语音模型…";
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
                        status.Text = "正在本地听写，单次最长 5 分钟。请在说完后点击结束。";
                }), close.Token, discard.Token);
            }, discard.Token);
            discard.Token.ThrowIfCancellationRequested();
            if(result.Length==0){draft.Text=old;status.Text="没有听清，原文已保留。";return;}
            draft.Text=WithPrevious(result);
            stop.IsEnabled=false;
            status.Text=consent.Service==null?"正在整理听写…":"正在校对整段…";
            var reviewed=await Task.Run(()=>DictationReview.Finish(result,consent,discard.Token),discard.Token);
            discard.Token.ThrowIfCancellationRequested();
            var final=consent.Revoked.IsCancellationRequested?result:reviewed.Text;
            after=WithPrevious(final);
            before=final==result?null:WithPrevious(result);
            draft.Text=after;
            draft.ScrollToEnd();
            status.Text=reviewed.Warning.Length>0?reviewed.Warning:
                reviewed.Corrected.Length>0&&!consent.Revoked.IsCancellationRequested?"AI 校对完成，请核对后使用。":"本地听写完成，可编辑后复制。";
        }
        catch (OperationCanceledException) { draft.Text = old; status.Text = "已取消本轮录音，保留原文。"; }
        catch (Exception e)
        {
            draft.Text = old;
            status.Text = e is InvalidDataException ? e.Message : "听写未完成，请检查模型、麦克风和系统隐私权限。";
        }
        finally
        {
            abort = finish = null;
            if (disposed) recognizer?.Dispose();
            else UpdateControls();
        }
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
