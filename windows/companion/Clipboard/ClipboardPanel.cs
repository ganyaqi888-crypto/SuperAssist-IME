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

public sealed partial class ClipboardPanel : UserControl, IDisposable
{
    internal event Action? AttachmentsRequested;
    internal Action<string[],BitmapSource?>? CaptureAttachment {get;set;}
    private readonly bool demo;
    private ClipRecord[] imported=[];
    private readonly ClipStore store=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SuperAssist","Clipboard"));
    private ClipSettings cfg=ClipSettings.Off;
    private ClipOrder order=new();
    private ClipText? outbound;
    private readonly List<ClipRecord> entries=[];
    private DateTime? showingGroup;
    private CancellationTokenSource? archiveSession;
    private ArchiveLan? archive;
    private readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(1)};
    private readonly DispatcherTimer monitor=new(){Interval=TimeSpan.FromSeconds(2)};
    private ClipPending? shown;
    private ClipLan? service;
    private ClipBaidu? cloud;
    private HwndSource? listener;
    private uint sequence;
    private bool disposed, localHistory, syncSession, loading, historyError, removing, lanFailed, archiveFailed, startupFailed;
    private CancellationTokenSource lifetime=new();

    public ClipboardPanel() : this(false) { }
    internal ClipboardPanel(bool demo)
    {
        this.demo=demo;
        BuildViews();
        if(demo){PreviewState("");return;}

        WatchArchive();
        IsVisibleChanged+=(_,_)=>{
            if(IsVisible){UpdateConnection();monitor.Start();ReadArchive();}
            else {monitor.Stop();Dismiss();CancelOffer();CloseMedia();CancelCopy();code.Clear();}
        };
        approve.Click+=(_,_)=>{if(shown!=null){service?.Approve(shown);approve.Visibility=Visibility.Collapsed;}};
        clock.Tick+=(_,_)=>RefreshPairing();
        monitor.Tick+=(_,_)=>UpdateConnection();
        BaiduAccess.ActiveChanged+=AccountChanged;
        try {cfg=store.Load();}
        catch {startupFailed=true;Notice="无法读取同步设置，已暂停。请检查后重试。";}
        RefreshNetworks();
        Populate();
        Start();
        if(cfg.AutoArchive && BaiduAccess.ActiveIdentity.Length==64)StartArchive();
        RestoreShots();
        _=LoadHistory();
    }

    private Task LoadHistory()=>demo?Task.CompletedTask:ReadHistoryAsync(store.ReadHistory);

    private async Task ReadHistoryAsync(Func<ClipRecord[]> read)
    {
        Dispatcher.VerifyAccess();
        if(loading || disposed)return;
        loading=true;historyError=false;DisplayHistory();
        ClipRecord[]? rows=null;
        try{rows=await Task.Run(read).ConfigureAwait(false);}
        catch(Exception){ /* Keep prior rows and offer retry on read failure. */ }
        if(Dispatcher.HasShutdownStarted)return;
        try{
            await Dispatcher.InvokeAsync(()=>{
                if(disposed)return;
                loading=false;
                historyError=rows==null;
                if(rows!=null)imported=rows;
                DisplayHistory();
            },DispatcherPriority.Background).Task.ConfigureAwait(false);
        }catch(OperationCanceledException) when(Dispatcher.HasShutdownStarted){}
    }

    internal void CheckColdStart()
    {
        if(!demo)throw new InvalidOperationException();
        var original=SynchronizationContext.Current;
        try{
            SynchronizationContext.SetSynchronizationContext(null);
            foreach(bool fail in new[]{false,true,false}){
                var task=ReadHistoryAsync(()=>fail?throw new IOException():
                    Enumerable.Range(0,823).Select(i=>new ClipRecord(ClipText.Create($"示例文字 {i}",ClipText.Now)!,true)).ToArray());
                var loop=new DispatcherFrame();
                var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(8)};
                timer.Tick+=(_,_)=>loop.Continue=false;
                timer.Start();
                _=task.ContinueWith(_=>loop.Continue=false,TaskScheduler.Default);
                Dispatcher.PushFrame(loop);
                timer.Stop();
                if(!task.IsCompletedSuccessfully || loading || historyError!=fail || history.Items.Count!=823)
                    throw new InvalidOperationException("Clipboard cold start or retry failed");
            }
        }finally{SynchronizationContext.SetSynchronizationContext(original);}
    }

    // Session-only opt-in. Never start a network service or change stored grants here.
    private void SetLocalHistory(bool enabled)
    {
        if(demo || disposed)return;
        if(enabled && listener==null && !Listen()){
            local.IsChecked=false;
            Notice="无法监听系统剪贴板，请稍后重试。";
            return;
        }
        localHistory=enabled;
        local.IsChecked=enabled;
        if(!enabled && !syncSession)Stop();
        Notice=enabled ? "本次记录已开启，退出后清除。" :
            syncSession ? "已关闭独立记录，原有文字同步仍生效。" : "已停止记录，已有文字仍可查看。";
        UpdateConnection();
    }

    private void Populate()
    {
        lan.IsChecked=cfg.Enabled;
        baidu.IsChecked=cfg.BaiduBinding!=null;
        send.IsChecked=cfg.Send;
        receive.IsChecked=cfg.Receive;
        PopulateDevices();
    }
    private void PopulateDevices()
    {
        paired.IsEnabled=revoke.IsEnabled=cfg.Devices.Length!=0;
        int index=paired.SelectedIndex;
        paired.ItemsSource=cfg.Devices.Length==0?new[]{"暂无配对设备"}:
            cfg.Devices.Select(d=>d.Name+" · "+d.Device.ToString("N")[..6]).ToArray();
        paired.SelectedIndex=Math.Clamp(index,0,paired.Items.Count-1);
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
        catch {network.ItemsSource=null;Notice="未找到局域网地址。";}
    }
    private void AccountChanged()
    {
        if(!disposed && phoneGate!=null)StopPhone("账号已变化，手机截图写入已停止。");
        CancelCopy();
        if(disposed || cfg.BaiduBinding==null)return;
        Save(cfg with{BaiduBinding=null});
        Notice="百度授权变化，文字网盘同步已暂停，请核对账号后重新启用。";
    }
    private void Apply()
    {
        var account=baidu.IsChecked==true?BaiduAccess.ActiveAccount:null;
        if(baidu.IsChecked==true && account==null){Notice="请先在资料库授权百度网盘。";return;}
        if(lan.IsChecked==true && network.SelectedItem==null){Notice="请先连接局域网并刷新网络。";return;}
        if((lan.IsChecked==true || baidu.IsChecked==true) && send.IsChecked!=true && receive.IsChecked!=true)
        {Notice="请至少选择一个同步方向。";return;}
        var group=cfg.Group;
        if(account!=null)
        {
            try
            {
                if(code.Password.Length>0)group=ClipBaidu.Join(code.Password,account.Binding);
                else if(group?.Binding!=account.Binding)group=new ClipGroup(Guid.NewGuid(),ClipWire.NewSecret(),account.Binding);
                code.Clear();
            }
            catch {Notice="请核对百度同步码，两端须授权同一百度账号。";return;}
        }
        Save(cfg with {Enabled=lan.IsChecked==true,Address=(string?)network.SelectedItem??"",BaiduBinding=account?.Binding,Group=group,
            Send=send.IsChecked==true,Receive=receive.IsChecked==true});
    }
    private void Pause()
    {
        ClearMedia();localHistory=false;
        StopPhone("手机截图写入已停止。");
        phoneBitmaps.Clear();
        CancelCopy();
        local.IsChecked=false;
        StopArchive();
        if(cfg.Active || cfg.AutoArchive)Save(cfg with{Enabled=false,BaiduBinding=null,AutoArchive=false});
        else Stop();
        if(!startupFailed)Notice="已暂停本次记录、文字同步、截图写入和附件直传。";
    }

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
        archive=null;archiveFailed=false;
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
        try {
            store.ForgetPair();
            if(cfg.AutoArchive)Save(cfg with{AutoArchive=false});
            fileStatus.Text="本机已忘记附件配对。请同时清除导出的文件。";
        }
        catch {fileStatus.Text="无法删除本机配对，请检查磁盘。";}
    }
    private async void StartArchive()
    {
        if(archiveSession!=null){fileStatus.Text="当前已启用。更换网络请先停止。";return;}
        if(!IPAddress.TryParse(network.SelectedItem as string,out var address) || !ClipWire.IsLan(address))
        {fileStatus.Text="请在上方选择可信局域网地址。";return;}
        archiveFailed=false;
        var session=archiveSession=new CancellationTokenSource();
        UpdateConnection();
        var ct=session.Token;
        try
        {
            var pair=store.ReadPair();
            pair.Check(BaiduAccess.ActiveIdentity);
            var server=archive=new ArchiveLan(pair,address,()=>BaiduAccess.ActiveIdentity,
                msg=>Dispatcher.BeginInvoke(()=>{if(!ct.IsCancellationRequested){fileStatus.Text=msg;UpdateConnection();}}));
            await Task.Run(()=>server.Run(ct),ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch
        {
            if(session==archiveSession)
            {
                StopArchive();
                archiveFailed=true;
                fileStatus.Text="附件直传不可用，请检查当前百度账号、配对文件和局域网端口。";
                UpdateConnection();
            }
        }
    }
    private void Save(ClipSettings next)
    {
        Stop();
        try {store.Save(next);cfg=next;startupFailed=false;Populate();Notice=next.Active?"":"已保存，文字同步已关闭。";Start();}
        catch {startupFailed=true;Notice="设置未能保存，本次运行已暂停。请检查磁盘后再次保存。";UpdateConnection();}
    }
    private void Start()
    {
        if(!cfg.Active&&!localHistory){UpdateConnection();return;}
        if(cfg.BaiduBinding!=null && (BaiduAccess.ActiveAccount?.Binding!=cfg.BaiduBinding || cfg.Group?.Binding!=cfg.BaiduBinding ||
            cfg.Group.Id==Guid.Empty || !ClipWire.IsSecret(cfg.Group.Key) || cfg.ServerId==Guid.Empty))
        {
            cfg=cfg with{BaiduBinding=null};
            baidu.IsChecked=false;
            Notice="百度账号未连接或不匹配，请在资料库授权后重新启用。";
            if(!cfg.Active&&!localHistory){UpdateConnection();return;}
        }
        if(listener==null && !Listen()){startupFailed=true;Notice="无法监听剪贴板，请重新应用设置。";UpdateConnection();return;}
        if(!cfg.Active){UpdateConnection();return;}
        syncSession=true;
        var ct=lifetime.Token;
        var snapshot=cfg;
        void Post(Action callback)
        {
            if(!ct.IsCancellationRequested) Dispatcher.BeginInvoke(()=>{if(!ct.IsCancellationRequested)callback();});
        }
        void Report(string text)=>Post(()=>{Notice=text;UpdateConnection();});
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
                Notice="已接收文字，可在目标应用粘贴。";
                return true;
            });
            return ok;
        },DispatcherPriority.Background,ct).Task;
        Notice="已开始监听新复制的文字。";
        if(snapshot.BaiduBinding!=null && BaiduAccess.ActiveAccount is {} account && account.Binding==snapshot.BaiduBinding)
        {
            bool Active()=>!ct.IsCancellationRequested && !BaiduAccess.LoginPending && BaiduAccess.ActiveAccount==account;
            var client=cloud=new ClipBaidu(new BaiduClipStore(account,snapshot.Group!.Id),snapshot.Group,snapshot.ServerId,
                ()=>snapshot.Send && Active(),()=>snapshot.Receive && Active(),ApplyRemote,Report);
            _=Task.Run(async()=>
            {
                try {await client.Run(ct);}
                catch(OperationCanceledException) when(ct.IsCancellationRequested){}
                catch {Post(()=>{startupFailed=true;Notice="网盘同步发生异常，请重新应用设置。";UpdateConnection();});}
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
                        lanFailed=false;
                        cfg=endpoint!.Settings;
                        UpdateConnection();
                        PopulateDevices();
                        RefreshPairing();
                    }),Report);
                    try {await endpoint.Run(store.Load(),ct);}
                    catch(Exception) when(!ct.IsCancellationRequested)
                    {
                        endpoint.Stop();
                        Post(()=>{service=null;lanFailed=true;CancelOffer();UpdateConnection();});
                        Report("局域网未连接，正在重试。网络有变化时请刷新并重新应用设置。");
                    }
                    catch(OperationCanceledException){return;}
                    if(ct.IsCancellationRequested)return;
                    try {await Task.Delay(TimeSpan.FromSeconds(Math.Min(60,2<<Math.Min(5,failures))),ct);}
                    catch(OperationCanceledException){return;}
                }
            });
        }
        else if(snapshot.Enabled){lanFailed=true;Notice="请重新选择局域网地址并应用。";UpdateConnection();}
    }

    private void ShowOffer()
    {
        CancelOffer();
        service?.BeginPairing();
        if(service?.Uri is not string uri){Notice="请先启用局域网文字同步并等待服务连接。";return;}
        ShowQr(uri);
        connection.Text="请在两分钟内用自己的手机扫码。不要截屏或转发二维码。";
    }
    private void LeaveGroup()
    {
        code.Clear();
        Save(cfg with{Group=null,BaiduBinding=null});
    }
    private void ShowGroup()
    {
        if(cfg.Group==null || cfg.BaiduBinding==null){Notice="请先开启百度网盘文字同步并应用设置。";return;}
        CancelOffer();
        showingGroup=DateTime.UtcNow.AddSeconds(45);
        ShowQr(cfg.Group.BaiduCode());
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
        closePair.Focus();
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
        lanFailed=syncSession=false;
        order=new();
        Volatile.Write(ref outbound,null);
        if(phoneGate==null)StopListening();
        UpdateConnection();
    }
    private void StopListening()
    {
        if(listener!=null){RemoveClipboardFormatListener(listener.Handle);listener.Dispose();listener=null;}
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        monitor.Stop();
        searchDelay.Stop();
        feedbackTimer.Stop();
        inboxDelay.Stop();
        LibraryStore.ArchiveChanged-=OnArchiveChanged;
        Volatile.Write(ref phoneGate,null);
        CancelCopy();CloseMedia();
        boardLifetime.Cancel();boardLifetime.Dispose();
        mediaItems.Clear();archiveRows=[];thumbnails.Clear();phoneBitmaps.Clear();
        if(demo){lifetime.Dispose();return;}
        BaiduAccess.ActiveChanged-=AccountChanged;
        StopArchive();Stop();lifetime.Dispose();
        entries.Clear();imported=[];history.ItemsSource=null;
    }
    private void Remember(ClipText clip)
    {
        entries.RemoveAll(x=>x.Clip.Hash==clip.Hash);
        entries.Insert(0,new ClipRecord(clip));
        if(entries.Count>50)entries.RemoveAt(50);
        DisplayHistory();
    }

    private void InvalidateOutbound()
    {
        Volatile.Write(ref outbound,null);
        cloud?.Changed(null);
        order.Invalidate();
    }

    private void ClearHistory()
    {
        if(demo || entries.Count==0)return;
        var snapshot=entries.ToArray();
        Confirm("清空本次记录？",$"移除当前 {snapshot.Length} 条会话文字，保留导入历史、系统剪贴板、附件和其他设备上的内容。","清空",()=>{
            entries.RemoveAll(x=>snapshot.Any(old=>ReferenceEquals(old,x)));
            if(snapshot.Any(x=>x.Clip.Hash==order.Current?.Hash))InvalidateOutbound();
            DisplayHistory();
            Notice="已清空所选会话记录。";
        });
    }

    private void DeleteSelected()
    {
        if(demo || removing || !history.IsEnabled || history.SelectedItem is not TimelineRow selected)return;
        if(selected.Media is {} media){
            Confirm("移除这条本次记录？","仅从本次会话移除，保留原文件和同步附件。","移除",()=>{
                mediaItems.Remove(media);DisplayHistory();
            });
            return;
        }
        if(selected.Record is not {} row){Notice="请在「管理附件」中整理同步记录。";return;}
        string scope=row.Imported ? "将永久删除本机导入历史中的这一条文字" : "仅删除本次运行中的这一条文字";
        Confirm(row.Pinned?"删除此置顶记录？":"删除这条记录？",scope+"。不影响系统剪贴板、附件和其他设备。","删除",()=>_=RemoveRecord(row));
    }

    private async Task RemoveRecord(ClipRecord row)
    {
        if(demo || disposed || removing)return;
        if(!row.Imported){
            if(!entries.Remove(row))return;
            if(order.Current?.Hash==row.Clip.Hash)InvalidateOutbound();
        }else{
            removing=true;
            Notice="正在删除导入记录…";
            try{
                await Task.Run(()=>store.RemoveImported(row));
                if(disposed)return;
                imported=imported.Where(x=>!ReferenceEquals(x,row)).ToArray();
            }
            catch{
                Notice="未能删除，原记录仍保留。请检查文件权限后重试。";
                return;
            }
            finally{removing=false;}
        }
        DisplayHistory();
        Notice=row.Imported?"已删除这条导入记录。":"已删除这条会话记录。";
    }

    private static bool TryCopy(string text)
    {
        try {ClipOS.SetText(text);return true;}catch{return false;}
    }
    private void CopySelection()
    {
        if(!demo && history.IsEnabled && history.SelectedItem is TimelineRow row)CopyRow(row);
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
        if(msg==0x031D && !disposed){
            uint current=GetClipboardSequenceNumber();
            if(current!=lastPhoneWrite)phoneGate?.Invalidate(ClipText.Now);
            if(syncSession || localHistory)_=Capture(current,lifetime.Token,BaiduAccess.LoginPending,localHistory);
            else sequence=current;
        }
        return IntPtr.Zero;
    }
    internal static (bool ReadText,bool ShareText,bool ReadFiles) CaptureScope(ClipSettings config,bool session,bool local,bool skip)
    {
        bool share=!skip && session && config.Active && config.Send;
        return (share || (!skip && local),share,share && config.Enabled && config.AutoArchive);
    }
    private async Task Capture(uint expected,CancellationToken ct,bool skip,bool wasLocal)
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
                string? rich=null,plain=null;
                string[] paths=[];
                BitmapSource? picture=null;
                var scope=CaptureScope(cfg,syncSession,localHistory && wasLocal,skip || BaiduAccess.LoginPending);
                bool mediaAllowed=scope.ReadText&&(scope.ReadFiles||(localHistory&&wasLocal));
                if(scope.ReadText)
                {
                    var obj=ClipOS.GetDataObject();
                    if(obj!=null && !obj.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")
                        && !obj.GetDataPresent("CanIncludeInClipboardHistory") && !obj.GetDataPresent("CanUploadToCloudClipboard")
                        && !obj.GetDataPresent("SuperAssist.Library",false))
                    {
                        if(obj.GetDataPresent(DataFormats.FileDrop)){
                            if(mediaAllowed && obj.GetData(DataFormats.FileDrop) is string[] files)
                                paths=files.Where(p=>!string.IsNullOrWhiteSpace(p)).Take(256).ToArray();
                        }else if(mediaAllowed && ClipOS.ContainsImage()){
                            var image=ClipOS.GetImage();
                            if(image!=null && (long)image.PixelWidth*image.PixelHeight<=16000000 && image.CanFreeze){
                                image.Freeze();picture=image;
                            }
                        }else if(obj.GetDataPresent(DataFormats.UnicodeText,false))
                            text=obj.GetData(DataFormats.UnicodeText,false) as string;
                        if(mediaAllowed&&obj.GetDataPresent(DataFormats.Html,false)&&obj.GetData(DataFormats.Html,false) is string html&&html.Length<=1000000){
                            plain=obj.GetData(DataFormats.UnicodeText,false) as string;
                            if(ClipText.Create(plain,ClipText.Now) is {Sensitive:false})rich=html;
                        }
                    }
                }
                if(picture!=null && await phoneBitmaps.Contains(picture,ct))picture=null;
                if(ct.IsCancellationRequested || expected!=GetClipboardSequenceNumber())return;
                sequence=expected;
                if(mediaAllowed&&(paths.Length!=0||picture!=null||rich!=null))RememberMedia(paths,picture,rich,plain);
                if(scope.ReadFiles&&(paths.Length!=0||picture!=null))CaptureAttachment?.Invoke(paths,picture);
                if(!scope.ShareText){
                    order.Invalidate();
                    if(rich==null && scope.ReadText && localHistory && ClipText.Create(text,ClipText.Now) is {Sensitive:false} sessionClip)
                        Remember(sessionClip);
                    return;
                }
                var local=order.Local(text);
                if(local!=null)
                {
                    if(rich==null)Remember(local);
                    Volatile.Write(ref outbound,local);
                    if(service is {} lanService)_=Task.Run(()=>lanService.Push(local,ct),ct);
                    cloud?.Changed(local);
                    Notice="文字已就绪。";
                    UpdateConnection();
                }
                else if(!order.Remote && order.Current!=null)
                {
                    Volatile.Write(ref outbound,order.Current);
                    cloud?.Changed(order.Current);
                }
                return;
            }
            catch { /* Retry ownership changes, never log clipboard text. */ }
        }
        if(!ct.IsCancellationRequested && expected==GetClipboardSequenceNumber())
        {sequence=expected;order.Invalidate();Notice="剪贴板忙，已跳过此次复制。";}
    }
}
