#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipOS = System.Windows.Clipboard;

namespace SuperAssist;

public sealed class ClipboardPanel : UserControl, IDisposable
{
    internal event Action? AttachmentsRequested;
    internal Action<string[],BitmapSource?>? CaptureAttachment {get;set;}
    private readonly bool demo;
    private ClipText[] imported=[];
    private readonly ClipStore store=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SuperAssist","Clipboard"));
    private ClipSettings cfg=ClipSettings.Off;
    private ClipOrder order=new();
    private ClipText? outbound;
    private readonly List<ClipText> entries=[];
    private readonly CheckBox lan=new(){Content="局域网文字同步"};
    private readonly CheckBox dav=new(){Content="跨网文字 · WebDAV"};
    private readonly PasswordBox code=new(){MinHeight=32,Padding=new Thickness(7,4,7,4),VerticalContentAlignment=VerticalAlignment.Center,Width=182,MaxLength=4096};
    private DateTime? showingGroup;
    private readonly CheckBox send=new(){Content="发送电脑文字"};
    private readonly CheckBox receive=new(){Content="接收并写入电脑剪贴板"};
    private readonly ComboBox network=new(){MinWidth=145};
    private readonly ComboBox paired=new(){Width=190};
    private readonly ListBox history=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly TextBox filter=new(){ToolTip="搜索全部文字记录  (Ctrl+F)"};
    private readonly Image qr=new(){Width=171,Height=171,Visibility=Visibility.Collapsed};
    private readonly TextBlock status=Label("");
    private readonly TextBlock connection=Label("");
    private readonly TextBlock fileStatus=Label("附件直传已关闭");
    private readonly TextBlock summary=Label("");
    private readonly TextBlock count=Label("");
    private readonly TextBlock emptyTitle=Label("");
    private readonly TextBlock emptyHint=Label("");
    private readonly StackPanel empty=new(){VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,8,4)};
    private readonly DockPanel main=new();
    private readonly DockPanel settings=new(){Visibility=Visibility.Collapsed};
    private readonly ScrollViewer pairing=new(){Visibility=Visibility.Collapsed,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button copy,clear,reset,pause,configure,revoke;
    private CancellationTokenSource? archiveSession;
    private readonly Button approve=new(){Visibility=Visibility.Collapsed,Tag="primary"};
    private readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(1)};
    private ClipPending? shown;
    private ClipLan? service;
    private ClipDav? cloud;
    private HwndSource? listener;
    private uint sequence;
    private bool disposed;
    private CancellationTokenSource lifetime=new();

    private static Brush Muted=>SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(89,96,107));
    private static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    private static TextBlock Hint(string text)=>new(){Text=text,FontSize=12,Foreground=Muted,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,4,7)};
    private Button ButtonFor(string title,Action action,bool primary=false)
    {
        var button=new Button{Content=title,Padding=new Thickness(9,4,9,4),MinHeight=30,Tag=primary?"primary":null};
        if(!demo)button.Click+=(_,_)=>action();
        return button;
    }
    private static WrapPanel Row(params FrameworkElement[] items)
    {
        var row=new WrapPanel();
        foreach(var item in items)
        {
            item.Margin=new Thickness(0,4,8,4);
            item.VerticalAlignment=VerticalAlignment.Center;
            row.Children.Add(item);
        }
        return row;
    }
    private static DockPanel Bar(FrameworkElement left,params Button[] actions)
    {
        var row=new DockPanel();
        foreach(var action in actions.Reverse())
        {
            action.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(action,Dock.Right);
            row.Children.Add(action);
        }
        row.Children.Add(left);
        return row;
    }

    public ClipboardPanel() : this(false) { }

    internal ClipboardPanel(bool demo)
    {
        this.demo=demo;
        copy=ButtonFor("复制所选",CopySelection,true);
        copy.ToolTip="双击记录或按 Enter 复制";
        clear=ButtonFor("清空记录",ClearHistory);
        reset=ButtonFor("清除搜索",()=>{filter.Clear();filter.Focus();});
        revoke=ButtonFor("撤销设备",Revoke);
        pause=ButtonFor("暂停全部",Pause);
        configure=ButtonFor("配对与同步",()=>ShowSettings(true));
        BuildHistory();
        BuildSettings();

        status.FontSize=12;
        status.Foreground=Muted;
        status.Margin=new Thickness(0,6,0,0);
        status.Style=new Style(typeof(TextBlock)){Triggers={
            new Trigger{Property=TextBlock.TextProperty,Value="",Setters={new Setter(VisibilityProperty,Visibility.Collapsed)}}}};
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        var root=new DockPanel();
        DockPanel.SetDock(status,Dock.Bottom);
        root.Children.Add(status);
        root.Children.Add(new Grid{Children={main,settings,pairing}});
        Content=root;
        DisplayHistory();
        if(demo){Populate();IsHitTestVisible=false;return;}

        filter.TextChanged+=(_,_)=>DisplayHistory();
        history.SelectionChanged+=(_,_)=>copy.IsEnabled=history.SelectedItem!=null;
        history.MouseDoubleClick+=(_,e)=>{
            if(e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(history,source) is ListBoxItem)
                CopySelection();
        };
        KeyDown+=OnKey;
        IsVisibleChanged+=(_,_)=>{if(!IsVisible){CancelOffer();code.Clear();}};
        approve.Click+=(_,_)=>{if(shown!=null){service?.Approve(shown);approve.Visibility=Visibility.Collapsed;}};
        clock.Tick+=(_,_)=>RefreshPairing();
        DavAccount.Changed+=AccountChanged;
        try {cfg=store.Load();}
        catch {status.Text="无法读取同步设置，已暂停。";}
        RefreshNetworks();
        Populate();
        Start();
        if(cfg.AutoArchive && BaiduAccess.ActiveIdentity.Length==64)StartArchive();
        _=LoadHistory();
    }
    private async Task LoadHistory()
    {
        try{
            imported=await Task.Run(store.HistoryItems);
            if(!disposed)DisplayHistory();
        }catch{status.Text="旧文字记录暂时无法读取，原文件已保留。";}
    }
    private void BuildHistory()
    {
        AutomationProperties.SetName(filter,"搜索剪贴板记录");
        AutomationProperties.SetName(history,"文字记录");
        ScrollViewer.SetHorizontalScrollBarVisibility(history,ScrollBarVisibility.Disabled);
        filter.Padding=new Thickness(32,6,9,6);
        var icon=new TextBlock{Text="\uE721",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=14,Foreground=Muted,
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(11,0,0,0),IsHitTestVisible=false};
        var hint=Label("搜索文字记录");
        hint.Foreground=Muted;hint.Margin=new Thickness(34,0,0,0);hint.IsHitTestVisible=false;
        filter.TextChanged+=(_,_)=>hint.Visibility=filter.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        var search=Bar(new Grid{Children={filter,icon,hint}},copy);
        search.Margin=new Thickness(0,0,0,8);
        DockPanel.SetDock(search,Dock.Top);
        main.Children.Add(search);

        summary.FontSize=12;
        summary.Foreground=Muted;
        AutomationProperties.SetLiveSetting(summary,AutomationLiveSetting.Polite);
        var attachments=ButtonFor("附件",()=>AttachmentsRequested?.Invoke());
        attachments.ToolTip="打开资料库的附件剪贴板";
        var footer=Bar(summary,pause,attachments,configure);
        footer.Margin=new Thickness(0,8,0,0);
        DockPanel.SetDock(footer,Dock.Bottom);
        main.Children.Add(footer);

        count.ToolTip="最多保留最近 50 条文字，退出程序后清除";
        count.FontSize=13;
        count.FontWeight=FontWeights.SemiBold;
        clear.FontSize=reset.FontSize=12;
        clear.MinHeight=reset.MinHeight=26;
        clear.Padding=reset.Padding=new Thickness(7,2,7,2);
        var header=Bar(count,clear,reset);
        header.Margin=new Thickness(10,4,5,0);
        header.MinHeight=26;
        DockPanel.SetDock(header,Dock.Top);
        var accent=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(0,113,227));
        var tint=SystemParameters.HighContrast?SystemColors.WindowBrush:new SolidColorBrush(Color.FromRgb(224,237,253));
        var paper=SystemColors.WindowBrush;
        var art=new Grid{Width=76,Height=62,IsHitTestVisible=false};
        void Stroke(string path,Brush ink,Brush? fill=null)=>art.Children.Add(new System.Windows.Shapes.Path{
            Data=Geometry.Parse(path),Stroke=ink,Fill=fill,StrokeThickness=1.75,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
        Stroke("M16,17 L43,10 Q48,9 49,14 L56,46 Q57,51 52,52 L25,59 Q20,60 19,55 L12,23 Q11,18 16,17 Z",tint,tint);
        Stroke("M31,9 H57 Q62,9 62,14 V49 Q62,54 57,54 H31 Q26,54 26,49 V14 Q26,9 31,9 Z",accent,paper);
        Stroke("M38,6 H50 Q52,6 52,8 V12 Q52,14 50,14 H38 Q36,14 36,12 V8 Q36,6 38,6 Z",accent,tint);
        Stroke("M34,25 H54 M34,33 H54 M34,41 H46",accent);
        var emblem=new Viewbox{Height=36,Child=art};
        empty.Children.Add(emblem);
        emptyTitle.FontSize=15;emptyTitle.FontWeight=FontWeights.SemiBold;
        emptyTitle.Margin=new Thickness(0,4,0,3);
        emptyTitle.TextAlignment=emptyHint.TextAlignment=TextAlignment.Center;
        emptyHint.FontSize=12;emptyHint.Foreground=Muted;
        empty.Children.Add(emptyTitle);empty.Children.Add(emptyHint);
        var body=new Grid{Children={history,empty}};
        body.SizeChanged+=(_,e)=>emblem.Visibility=e.NewSize.Height<100?Visibility.Collapsed:Visibility.Visible;
        var list=new DockPanel{Children={header,body}};
        main.Children.Add(new Border{CornerRadius=new CornerRadius(12),Child=list,Padding=new Thickness(2),
            Background=SystemParameters.HighContrast?SystemColors.WindowBrush:new SolidColorBrush(Color.FromRgb(246,247,249)),
            BorderThickness=new Thickness(1),BorderBrush=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(232,234,238))});
    }
    private void BuildSettings()
    {
        AutomationProperties.SetName(network,"局域网地址");
        AutomationProperties.SetName(paired,"已配对的文字设备");
        AutomationProperties.SetName(code,"网盘同步码");
        var heading=Label("配对与同步");
        heading.TextWrapping=TextWrapping.NoWrap;heading.TextTrimming=TextTrimming.CharacterEllipsis;
        heading.FontWeight=FontWeights.SemiBold;
        var bar=Bar(heading,ButtonFor("返回",()=>ShowSettings(false)),ButtonFor("暂停全部",Pause),ButtonFor("应用",Apply,true));
        bar.Margin=new Thickness(0,0,0,8);
        DockPanel.SetDock(bar,Dock.Top);
        settings.Children.Add(bar);
        var panel=new StackPanel();
        panel.Children.Add(Row(send,receive));
        panel.Children.Add(Hint("仅处理开启后新复制的文字，每条最多 64 KiB。复制敏感内容前请暂停。"));
        lan.Tag=dav.Tag="switch";
        panel.Children.Add(Row(lan,network,ButtonFor("刷新网络",RefreshNetworks)));
        panel.Children.Add(Row(ButtonFor("显示配对码",ShowOffer),paired,revoke));
        panel.Children.Add(Hint("应用设置后，用手机的「剪贴板同步」扫码，或在附近的电脑中选择本机。"));
        panel.Children.Add(Row(dav,Label("网盘同步码"),code));
        panel.Children.Add(Row(ButtonFor("显示网盘同步码",ShowGroup),ButtonFor("退出网盘组",LeaveGroup)));
        panel.Children.Add(Hint("WebDAV 加密中转文字。百度网盘同步图片、视频与文件，在「资料库 → 同步设置」管理。"));
        var files=new StackPanel();
        files.Children.Add(Hint("与文字分开配对。请在上方选择可信局域网，仅连接同一百度账号的一台手机。启用后接收手机剪贴板存档和过期标记。"));
        files.Children.Add(Row(ButtonFor("生成手机配对文件",CreateArchivePair),ButtonFor("本次启用直传",StartArchive),
            ButtonFor("停止直传",()=>{StopArchive();if(cfg.AutoArchive)Save(cfg with{AutoArchive=false});}),ButtonFor("忘记附件配对",ForgetArchive)));
        files.Children.Add(fileStatus);
        files.Children.Add(Row(ButtonFor("打开资料库附件",()=>AttachmentsRequested?.Invoke())));
        panel.Children.Add(new Expander{Header="附件直传",Content=files});
        settings.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});

        connection.TextAlignment=TextAlignment.Center;
        pairing.Content=new StackPanel{Children={qr,connection,new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,
            Margin=new Thickness(0,8,0,0),Children={approve,ButtonFor("关闭配对码",CancelOffer)}}}};
    }
    private void ShowSettings(bool open)
    {
        CancelOffer();
        if(!open)code.Clear();
        settings.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        main.Visibility=open?Visibility.Collapsed:Visibility.Visible;
        if(!demo && !SystemParameters.HighContrast && SystemParameters.ClientAreaAnimation)
            (open?settings:main).BeginAnimation(OpacityProperty,new DoubleAnimation(0.8,1,TimeSpan.FromMilliseconds(120)){FillBehavior=FillBehavior.Stop});
        if(open)lan.Focus();else configure.Focus();
    }
    private void OnKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape)
        {
            if(qr.IsVisible)CancelOffer();
            else if(settings.IsVisible)ShowSettings(false);
            else if(filter.Text.Length>0)filter.Clear();
            else return;
        }
        else if(!main.IsVisible)return;
        else if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){filter.Focus();filter.SelectAll();}
        else if(filter.IsKeyboardFocused && e.Key==Key.Down && history.Items.Count>0)
        {
            if(history.SelectedIndex<0)history.SelectedIndex=0;
            ((ListBoxItem)history.SelectedItem).Focus();
        }
        else if(history.IsKeyboardFocusWithin && (e.Key==Key.Enter || e.Key==Key.C && Keyboard.Modifiers==ModifierKeys.Control))CopySelection();
        else return;
        e.Handled=true;
    }
    private void UpdateConnection()
    {
        string text=listener==null?"文字同步已关闭":
            string.Join(" · ",new[]{cfg.Enabled?(service==null?"局域网连接中":cfg.Devices.Length==0?"局域网待配对":"局域网就绪"):null,
                cloud!=null?"WebDAV 已启用":null}.Where(x=>x!=null));
        summary.Text=text+(archiveSession!=null?" · 附件直传已启用":"");
        pause.Visibility=listener!=null||archiveSession!=null?Visibility.Visible:Visibility.Collapsed;
        copy.Tag=entries.Count>0?"primary":null;
        configure.Tag=listener==null && entries.Count==0?"primary":null;
        UpdateEmpty();
    }
    private void UpdateEmpty()
    {
        bool searching=filter.Text.Length!=0;
        empty.Visibility=history.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        history.Visibility=history.Items.Count==0?Visibility.Collapsed:Visibility.Visible;
        count.Text=searching?(history.Items.Count==100?"前 100 条匹配":$"找到 {history.Items.Count} 条记录"):imported.Length==0?$"本次记录  ·  {entries.Count} / 50":$"本次 {entries.Count} · 历史 {imported.Length}";
        clear.Visibility=entries.Count>0 && !searching?Visibility.Visible:Visibility.Collapsed;
        reset.Visibility=searching?Visibility.Visible:Visibility.Collapsed;
        emptyTitle.Text=searching?"没有匹配的文字":"还没有文字记录";
        emptyHint.Text=searching?"换个关键词，或按 Esc 清除搜索。":listener==null?"开启「配对与同步」后，记录新复制的文字。":
            cfg.Send?"复制一段文字试试，退出后记录将清除。":"收到手机发来的文字后，记录会显示在这里。";
    }
    private void Populate()
    {
        lan.IsChecked=cfg.Enabled;
        dav.IsChecked=cfg.DavBinding!=null;
        send.IsChecked=cfg.Send;
        receive.IsChecked=cfg.Receive;
        PopulateDevices();
    }
    private void PopulateDevices()
    {
        paired.IsEnabled=revoke.IsEnabled=cfg.Devices.Length!=0;
        paired.ItemsSource=cfg.Devices.Length==0?new[]{"暂无配对设备"}:
            cfg.Devices.Select(d=>d.Name+" · "+d.Device.ToString("N")[..6]).ToArray();
        paired.SelectedIndex=0;
    }
    private void RefreshNetworks()
    {
        try
        {
            var ips=NetworkInterface.GetAllNetworkInterfaces()
                .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
                .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address)
                .Where(ClipWire.IsLan).Select(x=>x.ToString()).Distinct().ToList();
            network.ItemsSource=ips;
            network.SelectedItem=ips.Contains(cfg.Address)?cfg.Address:ips.FirstOrDefault();
        }
        catch {status.Text="未找到局域网地址。";}
    }
    private void AccountChanged()
    {
        if(cfg.Group==null || disposed)return;
        Save(cfg with{DavBinding=null,Group=null});
        status.Text="WebDAV 账号变更，已暂停文字网盘同步，请重新启用。";
    }
    private void Apply()
    {
        var account=dav.IsChecked==true?DavAccount.Load():null;
        if(dav.IsChecked==true && account==null){status.Text="请先在资料库设置 WebDAV 账号。";return;}
        if(lan.IsChecked==true && network.SelectedItem==null){status.Text="请先连接局域网并刷新网络。";return;}
        if((lan.IsChecked==true || dav.IsChecked==true) && send.IsChecked!=true && receive.IsChecked!=true)
        {status.Text="请至少选择一个同步方向。";return;}
        var group=cfg.Group;
        if(account!=null)
        {
            try
            {
                if(code.Password.Length>0)group=ClipGroup.Parse(code.Password,account);
                else if(group?.Binding!=account.Binding)group=new ClipGroup(Guid.NewGuid(),ClipWire.NewSecret(),account.Binding);
                code.Clear();
            }
            catch {status.Text="请核对同步码与网盘地址。";return;}
        }
        Save(cfg with {Enabled=lan.IsChecked==true,Address=(string?)network.SelectedItem??"",DavBinding=account?.Binding,Group=group,
            Send=send.IsChecked==true,Receive=receive.IsChecked==true});
    }
    private void Pause(){StopArchive();Save(cfg with{Enabled=false,DavBinding=null,AutoArchive=false});}

    private void CreateArchivePair()
    {
        string account=BaiduAccess.ActiveIdentity;
        if(account.Length!=64){fileStatus.Text="请先在资料库登录百度并同步附件剪贴板。";return;}
        var warning="仅供一台未配置直传的自有手机。配对后可同步手机的剪贴板存档（包括文字、附件及过期状态）。\n\n生成的文件含配对密钥，请通过安全的本地方式导入，随后删除文件。不要发给他人或存到同步目录。继续将替换本机原附件配对。";
        if(MessageBox.Show(warning,"创建附件配对",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        var save=new Microsoft.Win32.SaveFileDialog {Title="另存手机专用配对文件",FileName="lan-pair.json",Filter="配对文件|*.json"};
        if(save.ShowDialog()!=true)return;
        try
        {
            if(account!=BaiduAccess.ActiveIdentity || save.FileName.StartsWith(@"\\",StringComparison.Ordinal))throw new InvalidDataException();
            var pc=new ArchivePair(1,account[..12],LibraryItem.Uuid(),[LibraryItem.Uuid()],
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),ClipText.Now);
            var phone=pc with{Device=pc.Peers[0],Peers=[pc.Device]};
            StopArchive();
            using(var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(output,phone,ArchiveWire.Json);
            store.SavePair(pc);
            fileStatus.Text="已生成。请用 USB 将 lan-pair.json 放入手机应用的外部 files 目录，手机导入成功后删除电脑导出文件，再点击本次启用直传。";
        }
        catch {fileStatus.Text="未完成配对。请选择新的本地文件名，若已有导出文件请安全移除。";}
    }
    private void StopArchive()
    {
        archiveSession?.Cancel();
        archiveSession?.Dispose();
        archiveSession=null;
        LanAttachments.SendFileAsync=null;
        fileStatus.Text="附件直传已关闭。";
        UpdateConnection();
    }
    private void ForgetArchive()
    {
        StopArchive();
        try {store.ForgetPair();fileStatus.Text="本机已忘记附件配对。请同时清除导出的文件。";}
        catch {fileStatus.Text="无法删除本机配对，请检查磁盘。";}
    }
    private async void StartArchive()
    {
        if(archiveSession!=null){fileStatus.Text="当前已启用。更换网络请先停止。";return;}
        if(!IPAddress.TryParse(network.SelectedItem as string,out var address) || !ClipWire.IsLan(address))
        {fileStatus.Text="请在上方选择可信局域网地址。";return;}
        var session=archiveSession=new CancellationTokenSource();
        UpdateConnection();
        var ct=session.Token;
        try
        {
            var pair=store.ReadPair();
            pair.Check(BaiduAccess.ActiveIdentity);
            var server=new ArchiveLan(pair,address,()=>BaiduAccess.ActiveIdentity,
                msg=>Dispatcher.BeginInvoke(()=>{if(!ct.IsCancellationRequested)fileStatus.Text=msg;}));
            await Task.Run(()=>server.Run(ct),ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch
        {
            if(session==archiveSession)
            {
                StopArchive();
                fileStatus.Text="附件直传不可用，请检查当前百度账号、配对文件和局域网端口。";
            }
        }
    }
    private void Save(ClipSettings next)
    {
        Stop();
        try {store.Save(next);cfg=next;Populate();status.Text=next.Active?"":"已保存，文字同步已关闭。";Start();}
        catch {status.Text="设置未能保存，本次运行已暂停。请检查磁盘后再次保存。";}
    }
    private void Revoke()
    {
        int i=paired.SelectedIndex;
        if(i<0 || i>=cfg.Devices.Length)return;
        var remove=cfg.Devices[i];
        Save(cfg with {Devices=cfg.Devices.Where(x=>x.Device!=remove.Device).ToArray()});
    }
    private void Start()
    {
        if(!cfg.Active)return;
        if(cfg.DavBinding!=null && (DavAccount.Load()?.Binding!=cfg.DavBinding || cfg.Group?.Binding!=cfg.DavBinding))
        {
            cfg=cfg with{DavBinding=null};
            dav.IsChecked=false;
            status.Text="WebDAV 未连接，请在资料库配置后重新启用。";
            if(!cfg.Active)return;
        }
        if(!Listen()){status.Text="无法监听系统剪贴板，文字同步已暂停。";return;}
        var ct=lifetime.Token;
        var snapshot=cfg;
        void Post(Action callback)
        {
            if(!ct.IsCancellationRequested) Dispatcher.BeginInvoke(()=>{if(!ct.IsCancellationRequested)callback();});
        }
        void Report(string text)=>Post(()=>status.Text=text);
        Task<bool> ApplyRemote(ClipText clip, Func<bool> authorized)=>Dispatcher.InvokeAsync(()=>
        {
            if(ct.IsCancellationRequested || !authorized() || !cfg.Receive || disposed)return false;
            if(sequence!=GetClipboardSequenceNumber())return false;
            bool ok=order.Accept(clip,text=>
            {
                if(!TryCopy(text))return false;
                sequence=GetClipboardSequenceNumber();
                Volatile.Write(ref outbound,null);
                cloud?.Changed(null);
                Remember(clip);
                status.Text="已接收文字，可在目标应用粘贴。";
                return true;
            });
            return ok;
        },DispatcherPriority.Background,ct).Task;
        status.Text="已开始监听新复制的文字。";
        if(snapshot.DavBinding!=null && DavAccount.Load() is {} account && account.Binding==snapshot.DavBinding)
        {
            var davClient=cloud=new ClipDav(account,snapshot.Group!,snapshot.ServerId,()=>snapshot.Send && !BaiduAccess.LoginPending,()=>snapshot.Receive,ApplyRemote,Report);
            _=Task.Run(async()=>
            {
                try {await davClient.Run(ct);}
                catch(OperationCanceledException) when(ct.IsCancellationRequested){}
                catch {Report("网盘同步发生异常，请重新应用设置。");}
            });
        }
        UpdateConnection();
        if(snapshot.Enabled && IPAddress.TryParse(snapshot.Address,out var address) && ClipWire.IsLan(address))
        {
            _=Task.Run(async()=>
            {
                for(int failures=0;!ct.IsCancellationRequested;failures++)
                {
                    ClipLan? endpoint=null;
                    endpoint=new ClipLan(store,address,snapshot.Port,()=>BaiduAccess.LoginPending?null:Volatile.Read(ref outbound),ApplyRemote,()=>Post(()=>
                    {
                        service=endpoint;
                        cfg=endpoint!.Settings;
                        UpdateConnection();
                        PopulateDevices();
                        RefreshPairing();
                    }),Report);
                    try {await endpoint.Run(store.Load(),ct);}
                    catch(Exception) when(!ct.IsCancellationRequested)
                    {
                        endpoint.Stop();
                        Post(()=>{service=null; CancelOffer();UpdateConnection();});
                        Report("局域网未连接，正在重试。网络有变化时请刷新并重新应用设置。");
                    }
                    catch(OperationCanceledException){return;}
                    if(ct.IsCancellationRequested)return;
                    try {await Task.Delay(TimeSpan.FromSeconds(Math.Min(60,2<<Math.Min(5,failures))),ct);}
                    catch(OperationCanceledException){return;}
                }
            });
        }
    }

    private void ShowOffer()
    {
        CancelOffer();
        service?.BeginPairing();
        if(service?.Uri is not string uri){status.Text="请先启用局域网文字同步并等待服务连接。";return;}
        ShowQr(uri);
        connection.Text="请在两分钟内用自己的手机扫码。不要截屏或转发二维码。";
    }
    private void LeaveGroup()
    {
        code.Clear();
        Save(cfg with{Group=null,DavBinding=null});
    }
    private void ShowGroup()
    {
        if(cfg.Group==null || cfg.DavBinding==null){status.Text="请先开启 WebDAV 并应用设置。";return;}
        CancelOffer();
        showingGroup=DateTime.UtcNow.AddSeconds(45);
        ShowQr(cfg.Group.Code());
        connection.Text="网盘同步码含长期密钥，45 秒后隐藏。请勿分享或截图。手机请使用相同网盘账号。";
    }
    private void ShowQr(string uri)
    {
        var matrix=PairingGrid.Encode(uri);
        const int width=PairingGrid.N+8;
        var pixels=Enumerable.Repeat((byte)255,width*width).ToArray();
        for(int i=0;i<PairingGrid.N;i++)for(int j=0;j<PairingGrid.N;j++)
            if(matrix[i,j])pixels[(j+4)*width+i+4]=0;
        qr.Source=BitmapSource.Create(width,width,96,96,PixelFormats.Gray8,null,pixels,width);
        RenderOptions.SetBitmapScalingMode(qr,BitmapScalingMode.NearestNeighbor);
        qr.Visibility=Visibility.Visible;
        settings.Visibility=Visibility.Collapsed;
        pairing.Visibility=Visibility.Visible;
        pairing.ScrollToTop();
        approve.Visibility=Visibility.Collapsed; shown=null;
        clock.Start();
    }
    private void RefreshPairing()
    {
        if(showingGroup!=null){if(showingGroup<=DateTime.UtcNow)CancelOffer();return;}
        if(service?.Uri==null){CancelOffer();return;}
        if(service.Pending is {} req && shown!=req)
        {
            shown=req;
            connection.Text=$"{req.Name} 请求配对。请在手机和电脑核对数字，确认一致后再允许。";
            approve.Content="允许配对  "+req.Code;
            approve.Visibility=Visibility.Visible;
        }
    }
    private void CancelOffer()
    {
        if(pairing.Visibility==Visibility.Visible)
        {
            pairing.Visibility=Visibility.Collapsed;
            settings.Visibility=Visibility.Visible;
        }
        showingGroup=null;
        clock.Stop();
        service?.CancelPairing();
        qr.Visibility=Visibility.Collapsed;qr.Source=null;
        approve.Visibility=Visibility.Collapsed; connection.Text="";shown=null;
    }
    private void Stop()
    {
        CancelOffer();
        service?.Stop();service=null;
        lifetime.Cancel();lifetime.Dispose();lifetime=new();
        cloud=null;
        order=new();
        Volatile.Write(ref outbound,null);
        if(listener!=null){RemoveClipboardFormatListener(listener.Handle);listener.Dispose();listener=null;}
        UpdateConnection();
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(demo){lifetime.Dispose();return;}
        DavAccount.Changed-=AccountChanged;
        StopArchive();Stop();lifetime.Dispose();ClearHistory();
    }
    private void Remember(ClipText clip)
    {
        entries.RemoveAll(x=>x.Hash==clip.Hash);
        entries.Insert(0,clip);
        if(entries.Count>50)entries.RemoveAt(50);
        DisplayHistory();
    }
    private void DisplayHistory()
    {
        string? selected=(history.SelectedItem as ListBoxItem)?.Tag is ClipText previous?previous.Hash:null;
        history.Items.Clear();
        var matches=entries.Concat(imported).DistinctBy(x=>x.Hash)
            .Where(x=>x.Text.Contains(filter.Text,StringComparison.OrdinalIgnoreCase));
        foreach(var item in matches.Take(100))
        {
            var sample=item.Text[..Math.Min(item.Text.Length,160)].Replace('\r',' ').Replace('\n',' ');
            var time=new TextBlock{Text=item.Stamp==0?"":DateTimeOffset.FromUnixTimeMilliseconds(item.Stamp).ToLocalTime().ToString("HH:mm"),
                FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
            DockPanel.SetDock(time,Dock.Right);
            var row=new ListBoxItem{Tag=item,Content=new DockPanel{Children={time,
                new TextBlock{Text=sample,TextTrimming=TextTrimming.CharacterEllipsis}}}};
            AutomationProperties.SetName(row,sample);
            history.Items.Add(row);
            if(item.Hash==selected)history.SelectedItem=row;
        }
        copy.IsEnabled=history.SelectedItem!=null;
        UpdateConnection();
    }
    private void ClearHistory()
    {
        entries.Clear();DisplayHistory();
        status.Text="已清空本次会话记录。";
        Volatile.Write(ref outbound,null);cloud?.Changed(null);
        order.Invalidate();
    }
    private static bool TryCopy(string text)
    {
        try {ClipOS.SetText(text);return true;}catch{return false;}
    }
    private void CopySelection()
    {
        if(history.SelectedItem is ListBoxItem {Tag:ClipText clip})
            status.Text=TryCopy(clip.Text)?"已复制。":"剪贴板被占用，请稍后重试。";
    }
    [DllImport("user32.dll")]private static extern bool AddClipboardFormatListener(IntPtr handle);
    [DllImport("user32.dll")]private static extern bool RemoveClipboardFormatListener(IntPtr handle);
    [DllImport("user32.dll")]private static extern uint GetClipboardSequenceNumber();
    private bool Listen()
    {
        try
        {
            listener=new HwndSource(new HwndSourceParameters("SuperAssist clipboard") {ParentWindow=(IntPtr)(-3),WindowStyle=0});
            listener.AddHook(OnWindow);
            sequence=GetClipboardSequenceNumber();
            if(AddClipboardFormatListener(listener.Handle))return true;
        }
        catch {}
        listener?.Dispose();listener=null;return false;
    }
    private IntPtr OnWindow(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled)
    {
        if(msg==0x031D && !disposed) _=Capture(GetClipboardSequenceNumber(),lifetime.Token,BaiduAccess.LoginPending);
        return IntPtr.Zero;
    }
    private async Task Capture(uint expected,CancellationToken ct,bool skip)
    {
        if(expected==sequence)return;
        Volatile.Write(ref outbound,null);
        cloud?.Changed(null);
        for(int i=0;i<4;i++)
        {
            await Task.Delay(15*(i+1));
            if(ct.IsCancellationRequested || expected!=GetClipboardSequenceNumber() || expected==sequence)return;
            try
            {
                string? text=null;
                string[] paths=[];
                BitmapSource? picture=null;
                if(cfg.Send && !skip && !BaiduAccess.LoginPending)
                {
                    var obj=ClipOS.GetDataObject();
                    if(obj!=null && !obj.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")
                        && !obj.GetDataPresent("CanIncludeInClipboardHistory") && !obj.GetDataPresent("CanUploadToCloudClipboard")
                        && !obj.GetDataPresent("SuperAssist.Library",false))
                    {
                        if(obj.GetDataPresent(DataFormats.FileDrop)){
                            if(cfg.AutoArchive && obj.GetData(DataFormats.FileDrop) is string[] files)
                                paths=files.Take(4).ToArray();
                        }else if(cfg.AutoArchive && ClipOS.ContainsImage()){
                            var image=ClipOS.GetImage();
                            if(image!=null && (long)image.PixelWidth*image.PixelHeight<=16000000 && image.CanFreeze){
                                image.Freeze();picture=image;
                            }
                        }else if(obj.GetDataPresent(DataFormats.UnicodeText,false))
                            text=obj.GetData(DataFormats.UnicodeText,false) as string;
                    }
                }
                if(ct.IsCancellationRequested || expected!=GetClipboardSequenceNumber())return;
                sequence=expected;
                if(paths.Length!=0||picture!=null)CaptureAttachment?.Invoke(paths,picture);
                var local=order.Local(text);
                if(local!=null)
                {
                    Remember(local);
                    Volatile.Write(ref outbound,local);
                    if(service is {} lanService)_=Task.Run(()=>lanService.Push(local,ct),ct);
                    cloud?.Changed(local);
                    status.Text="文字已就绪，手机打开键盘时可同步。";
                }
                else if(!order.Remote && order.Current!=null)Volatile.Write(ref outbound,order.Current);
                return;
            }
            catch { /* Retry ownership changes, never log clipboard text. */ }
        }
        if(!ct.IsCancellationRequested && expected==GetClipboardSequenceNumber())
        {sequence=expected;order.Invalidate();status.Text="剪贴板忙，已跳过此次复制。";}
    }
}
