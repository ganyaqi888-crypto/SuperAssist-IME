using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace SuperAssist;

public sealed partial class LibraryPanel
{
    private readonly ComboBox provider=new(){ItemsSource=new[]{"WebDAV","百度网盘"},SelectedIndex=0};
    private readonly TextBlock baiduName=Label("未授权");
    private readonly PasswordBox code=new(){MaxLength=1024,MinWidth=120};
    private readonly SemaphoreSlim writes=new(1,1);
    private BaiduAccess? pending;
    private volatile BaiduAccess? baidu;
    private volatile bool useBaidu;
    private int refreshInbox;

    private readonly CheckBox automaticCapture=new(){Content="自动保存复制的图片和文件并同步",Visibility=Visibility.Collapsed};
    private readonly CheckBox automaticDownload=new(){Content="自动下载资料和附件",Visibility=Visibility.Collapsed};
    private FrameworkElement BaiduOptions()
    {
        var options=new StackPanel{Margin=new Thickness(8,0,8,0)};
        Tone(baiduName,"Info");
        baiduName.Margin=new Thickness(0,4,0,4);
        options.Children.Add(baiduName);
        options.Children.Add(Note("沿用已迁移的本机授权。断开后需重新授权，新授权仅本次运行有效。"));
        automaticCapture.Tag=automaticDownload.Tag="switch";
        automaticCapture.Content="自动保存并同步复制的图片和文件";
        automaticCapture.Margin=automaticDownload.Margin=new Thickness(0,8,0,4);
        options.Children.Add(automaticCapture);options.Children.Add(automaticDownload);
        options.Children.Add(Note(BaiduAccess.Origin));
        options.Children.Add(Row(Button("打开百度授权页",StartLogin),
            Danger("断开授权","断开百度授权将暂停同步并移除已迁移的本机授权。确定继续？",SignOut)));
        options.Children.Add(FieldRow("一次性授权码",code));
        options.Children.Add(Row(Button("完成授权",FinishLogin,true)));
        if(demo)return new Expander{Header="百度网盘授权",Content=options};
        automaticCapture.Click+=(_,_)=>SaveSchedules();
        automaticDownload.Click+=(_,_)=>SaveSchedules();
        provider.SelectionChanged+=(_,_)=>{
            useBaidu=provider.SelectedIndex==1;
            StopHabits();
            Array.Clear(scheduled);auto.IsChecked=false;
            SaveSchedules();status.Text="已切换网盘，自动同步已暂停。";
        };
        return new Expander{Header="百度网盘授权",Content=options};
    }
    private string? Binding()=>useBaidu?baidu?.Binding:DavAccount.Load()?.Binding;
    private string Destination()=>useBaidu&&baidu is {} b ? $"百度网盘 · {b.Name} · {b.AccountId}\n{BaiduAccess.Root}" :
        DavAccount.Load() is {} d?$"{d.Url}/{d.Folder}\n{d.User}":"";
    private LibraryCloud Cloud(LibraryStore active)
    {
        if(useBaidu&&baidu is {} b)return new BaiduLibrary(active,b);
        if(!useBaidu&&DavAccount.Load() is {} d)return new LibraryDav(active,d);
        throw new InvalidDataException("请先连接对应的网盘。");
    }
    private void StartLogin()
    {
        if(baidu!=null)throw new InvalidDataException("请先断开当前授权。");
        if(MessageBox.Show($"将打开百度官方授权页面。授权后，以下服务将代管续期凭据。\n{BaiduAccess.Origin}\n仅在你信任此服务时继续。请只在此处填写网页显示的一次性授权码。","授权百度网盘",MessageBoxButton.YesNo,MessageBoxImage.Information,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        pending=null;code.Clear();
        var access=new BaiduAccess();
        Uri? link=null;
        _=Run(async ct=>link=await access.StartAsync(ct),false,()=>{
            pending=access;
            Process.Start(new ProcessStartInfo(link!.AbsoluteUri){UseShellExecute=true});
            status.Text="请在 5 分钟内输入百度显示的授权码，然后完成授权。";
        });
    }
    private void FinishLogin()
    {
        var access=pending??throw new InvalidDataException("请先发起授权。");
        var value=code.Password.Trim();code.Clear();
        _=Run(async ct=>{
            try{await access.LoginAsync(value,ct);}
            finally{BaiduAccess.EndLogin();}
        },false,()=>{
            pending=null;baidu=access;access.Activate();
            baiduName.Text=access.Name+" · "+access.AccountId;
            provider.SelectedIndex=1;
            status.Text="已授权。同步前请核对所选资料范围。";
        });
    }
    private void SignOut()
    {
        StopHabits();
        var access=baidu;
        if(access?.Persistent==true){
            try{File.Delete(BaiduAccess.SessionFile);}
            catch(Exception){status.Text="本机授权文件无法移除，请检查权限。";return;}
            imported=null;
            automaticCapture.Visibility=automaticDownload.Visibility=Visibility.Collapsed;
        }
        baidu=null;pending=null;code.Clear();BaiduAccess.EndLogin();BaiduAccess.Deactivate();
        Array.Clear(scheduled);auto.IsChecked=false;baiduName.Text="未授权";
        if(access!=null)_=Run(ct=>access.LogoutAsync(ct),false,()=>status.Text="已断开百度授权。");
    }
    private static async Task Revoke(BaiduAccess account)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try{await account.LogoutAsync(limit.Token);}
        catch(Exception){/* Shutdown is best-effort. Revoke in Baidu if the device has lost connectivity. */}
    }
    private void SendLan()
    {
        var active=store;var item=Selected;
        var send=LanAttachments.SendFileAsync??throw new InvalidDataException("请先配置局域网直传。");
        if(item.Hash=="")throw new InvalidDataException("请选择图片、视频或文件。");
        if(MessageBox.Show($"将把所选附件发送到已配对设备。\n{item.Title}","局域网直传",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        _=Run(async ct=>{
            string path=await Local(active,item,ct);
            var outgoing=active.Archive?item:item with {Revision=LibraryItem.Uuid(),Id=LibraryItem.Uuid(),Parents=[],Category="",Time=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()};
            await send(outgoing,path,ct);
        });
    }
    private Task ReceiveLan(LibraryItem item,string source,CancellationToken ct)=>UpdateInbox(item,source,[],ct);
    private Task ExpireLan(string[] expired,CancellationToken ct)=>UpdateInbox(null,"",expired,ct);

    private async Task UpdateInbox(LibraryItem? item,string path,string[] expired,CancellationToken ct)
    {
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token,ct);
        ct=operation.Token;
        var account=baidu??throw new InvalidDataException("请先登录百度网盘。");
        await writes.WaitAsync(ct);
        try
        {
            var inbox=stores[1];
            if(baidu!=account||inbox.Read().Binding!=account.Binding)
                throw new InvalidDataException("请先使用当前百度账号同步附件剪贴板。");
            await MergeInbox(inbox,item,path,expired,ct);
            Interlocked.Exchange(ref refreshInbox,1);
        }
        finally {writes.Release();}
        await Dispatcher.InvokeAsync(()=>{
            if(!busy&&!disposed&&mode==1&&Interlocked.Exchange(ref refreshInbox,0)!=0)Reload();
        });
    }

    internal static async Task MergeInbox(LibraryStore inbox,LibraryItem? item,string path,string[] expired,CancellationToken ct)
    {
        var state=inbox.Read();
        if(item==null)
        {
            if(expired.Length>100000||!expired.All(LibraryItem.Uuid))throw new InvalidDataException("局域网过期标记无效。");
            var ids=state.Expired.Union(expired).ToArray();
            if(ids.Length!=state.Expired.Length)inbox.Save(state with {Expired=ids});
            return;
        }
        item.Check();
        if(item.Kind=="category"||state.Expired.Contains(item.Id))throw new InvalidDataException("局域网记录已失效。");
        var existing=state.History.FirstOrDefault(x=>x.Revision==item.Revision);
        if(existing!=null)LibraryCloud.Match(existing,item);
        if(item.Hash!=""&&!item.Deleted&&!await inbox.ValidAsync(item,ct))
        {
            await using var file=File.OpenRead(path);
            await inbox.AcceptAsync(file,item,ct);
        }
        ct.ThrowIfCancellationRequested();
        if(existing==null)inbox.Save(state with {History=[..state.History,item]});
    }
}
