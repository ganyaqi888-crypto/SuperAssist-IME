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
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipOS = System.Windows.Clipboard;

namespace SuperAssist;

public sealed class ClipboardPanel : UserControl, IDisposable
{
    private const int Port=48592;
    private readonly ClipStore store=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SuperAssist","Clipboard"));
    private ClipSettings cfg=ClipSettings.Off;
    private ClipOrder order=new();
    private ClipText? outbound;
    private readonly List<ClipText> entries=[];
    private readonly CheckBox lan=new(){Content="局域网文字同步"};
    private readonly CheckBox dav=new(){Content="跨网络 WebDAV"};
    private readonly PasswordBox code=new(){Width=182,MaxLength=4096};
    private DateTime? showingGroup;
    private readonly CheckBox send=new(){Content="发送电脑文字"};
    private readonly CheckBox receive=new(){Content="接收并写入电脑剪贴板"};
    private readonly ComboBox network=new(){MinWidth=145};
    private readonly ComboBox paired=new(){MinWidth=195};
    private readonly ListBox history=new(){Height=158};
    private readonly TextBox filter=new(){MinWidth=150,ToolTip="搜索本次会话的文字"};
    private readonly Image qr=new(){Width=228,Height=228,Visibility=Visibility.Collapsed,HorizontalAlignment=HorizontalAlignment.Left};
    private readonly TextBlock status=Label("");
    private readonly TextBlock connection=Label("");
    private readonly TextBlock fileStatus=Label("");
    private CancellationTokenSource? archiveSession;
    private readonly Button approve=new(){Visibility=Visibility.Collapsed};
    private readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(1)};
    private ClipPending? shown;
    private ClipLan? service;
    private ClipDav? cloud;
    private HwndSource? listener;
    private uint sequence;
    private bool disposed;
    private CancellationTokenSource lifetime=new();

    private static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,6,0,5)};
    private static Button ButtonFor(string title,Action action)
    {
        var button=new Button{Content=title, Padding=new Thickness(11,5,11,5)};
        button.Click+=(_,_)=>action();
        return button;
    }
    private static WrapPanel Row(params FrameworkElement[] items)
    {
        var row=new WrapPanel();
        foreach(var item in items)
        {
            item.Margin=new Thickness(2,4,13,4);
            item.VerticalAlignment=VerticalAlignment.Center;
            row.Children.Add(item);
        }
        return row;
    }

    public ClipboardPanel()
    {
        var panel=new StackPanel{ Margin=new Thickness(12) };
        panel.Children.Add(Label("开启后仅处理新复制的文字。手机请在「剪贴板同步」中扫码，或选择附近的电脑。附件请到资料库中管理。"));
        panel.Children.Add(Row(lan,network,ButtonFor("刷新网络",RefreshNetworks),dav));
        panel.Children.Add(Label("WebDAV 使用资料库账号加密中转。首次开启可粘贴手机同步码，留空将新建组。复制敏感内容前请暂停。"));
        panel.Children.Add(Row(Label("网盘同步码"),code,ButtonFor("显示网盘同步码",ShowGroup),ButtonFor("退出网盘组",LeaveGroup)));
        panel.Children.Add(Row(send,receive,ButtonFor("应用设置",Apply),ButtonFor("暂停全部",Pause)));
        panel.Children.Add(status);
        panel.Children.Add(Row(ButtonFor("显示配对码",ShowOffer),ButtonFor("关闭配对",CancelOffer),paired,ButtonFor("撤销所选设备",Revoke)));
        panel.Children.Add(qr);
        panel.Children.Add(connection);
        panel.Children.Add(approve);
        approve.Click+=(_,_)=>{ if (shown!=null) { service?.Approve(shown); approve.Visibility=Visibility.Collapsed; } };
        panel.Children.Add(Row(Label("本次会话历史"),filter,ButtonFor("复制所选",CopySelection),ButtonFor("清空历史",ClearHistory)));
        panel.Children.Add(history);
        panel.Children.Add(Label("双击可复制到系统剪贴板。仅保留最近 50 条，退出后清除。每条文字上限为 64 KiB。"));
        panel.Children.Add(Label("附件直传（独立配对）  ·  仅同一百度账号的一台手机。开启期间接收手机剪贴板存档和过期标记，发送请在资料库选择附件。"));
        panel.Children.Add(Row(ButtonFor("生成手机配对文件",CreateArchivePair),ButtonFor("本次启用直传",StartArchive),
            ButtonFor("停止直传",StopArchive),ButtonFor("忘记附件配对",ForgetArchive)));
        panel.Children.Add(fileStatus);
        filter.TextChanged+=(_,_)=>DisplayHistory();
        history.MouseDoubleClick+=(_,_)=>CopySelection();
        Content=new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=panel};
        clock.Tick+=(_,_)=>RefreshPairing();
        DavAccount.Changed+=AccountChanged;
        try { cfg=store.Load(); }
        catch {status.Text="无法读取同步设置，已暂停。";}
        RefreshNetworks();
        Populate();
        Start();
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
        paired.ItemsSource=cfg.Devices.Select(d=>d.Name+" · "+d.Device.ToString("N")[..6]).ToList();
        if(cfg.Devices.Length>0)paired.SelectedIndex=0;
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
    private void Pause(){StopArchive();Save(cfg with{Enabled=false,DavBinding=null});}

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
        try {store.Save(next);cfg=next;Populate();Start();}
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
        if(!cfg.Active){status.Text="文字同步已关闭。";return;}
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
        if(snapshot.Enabled && IPAddress.TryParse(snapshot.Address,out var address) && ClipWire.IsLan(address))
        {
            _=Task.Run(async()=>
            {
                for(int failures=0;!ct.IsCancellationRequested;failures++)
                {
                    ClipLan? endpoint=null;
                    endpoint=new ClipLan(store,address,Port,()=>BaiduAccess.LoginPending?null:Volatile.Read(ref outbound),ApplyRemote,()=>Post(()=>
                    {
                        service=endpoint;
                        cfg=endpoint!.Settings;
                        PopulateDevices();
                        RefreshPairing();
                    }),Report);
                    try {await endpoint.Run(store.Load(),ct);}
                    catch(Exception) when(!ct.IsCancellationRequested)
                    {
                        endpoint.Stop();
                        Post(()=>{service=null; CancelOffer();});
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
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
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
        history.Items.Clear();
        foreach(var item in entries.Where(x=>x.Text.Contains(filter.Text,StringComparison.OrdinalIgnoreCase)))
            history.Items.Add(new ListBoxItem {Tag=item, Content=item.Text[..Math.Min(item.Text.Length,160)].Replace('\r',' ').Replace('\n',' ')});
    }
    private void ClearHistory()
    {
        entries.Clear();history.Items.Clear();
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
                if(cfg.Send && !skip && !BaiduAccess.LoginPending)
                {
                    var obj=ClipOS.GetDataObject();
                    if(obj!=null && !obj.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")
                        && !obj.GetDataPresent("CanIncludeInClipboardHistory") && !obj.GetDataPresent("CanUploadToCloudClipboard")
                        && !obj.GetDataPresent(DataFormats.FileDrop) && obj.GetDataPresent(DataFormats.UnicodeText,false))
                        text=obj.GetData(DataFormats.UnicodeText,false) as string;
                }
                if(ct.IsCancellationRequested || expected!=GetClipboardSequenceNumber())return;
                sequence=expected;
                var local=order.Local(text);
                if(local!=null)
                {
                    Remember(local);
                    Volatile.Write(ref outbound,local);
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
