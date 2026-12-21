using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SuperAssist;

public sealed partial class LibraryPanel : System.Windows.Controls.UserControl, IDisposable
{
    private readonly LibraryStore[] stores=[
        new(Path.Combine(DavAccount.Home,"main"),false),
        new(Path.Combine(DavAccount.Home,"attachments"),true)];
    private readonly CancellationTokenSource shutdown = new();
    private readonly DispatcherTimer poll = new(){Interval=TimeSpan.FromSeconds(60)};
    private CancellationTokenSource? transfer;
    private readonly Grid work = new();
    private readonly TextBox search=new(){MinWidth=110};
    private readonly ComboBox channel=new(){MinWidth=100,ItemsSource=new[]{"常用资料库","附件剪贴板"},SelectedIndex=0};
    private readonly ComboBox filter=new(){ItemsSource=new[]{"全部","话术","图片","视频","文件"},SelectedIndex=0};
    private readonly ComboBox group=new(){MinWidth=90,MaxWidth=180};
    private readonly ListBox items=new(){MinHeight=82,MaxHeight=340,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly TextBox preview=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=170,Visibility=Visibility.Collapsed,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly TextBox title=new(){MaxLength=200,MinWidth=145};
    private readonly TextBox text=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=56,MaxHeight=140,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxLength=32000};
    private readonly TextBlock info=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,6,4,0)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,3,4,5)};
    private readonly TextBox page=new(){Text="1",MinWidth=32,MaxLength=6};
    private readonly TextBox url=new(){MinWidth=200};
    private readonly TextBox user=new(){MinWidth=95};
    private readonly TextBox folder=new(){MinWidth=92,ToolTip="留空沿用手机默认同步目录"};
    private readonly PasswordBox password=new(){MinWidth=90};
    private readonly CheckBox remember=new(){Content="本机记住（Windows 用户加密）"};
    private readonly CheckBox auto=new(){Content="本次会话每分钟同步"};
    private readonly string?[] scheduled=new string?[2];
    private LibraryItem[] heads=[];
    private bool busy,updating,disposed;
    private int mode=>channel.SelectedIndex==1?1:0;
    private LibraryStore store=>stores[mode];
    private string Category=>group.SelectedItem is LibraryItem g?g.Id:"";
    private LibraryItem Selected=>items.SelectedItem as LibraryItem??throw new InvalidDataException("请先选择一项。");
    private static string TypeFor(int index)=>index switch {2=>"image",3=>"video",4=>"file",_=>"text"};

    public LibraryPanel()
    {
        var outer=new DockPanel{Margin=new Thickness(6)};
        var bottom=Row(Button("停止传输",()=>transfer?.Cancel()),status);
        DockPanel.SetDock(bottom,Dock.Bottom);
        outer.Children.Add(bottom);outer.Children.Add(work);
        var content=new StackPanel();
        work.Children.Add(new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var options=new StackPanel();
        options.Children.Add(Row(Label("HTTPS 地址"),url,Label("目录（留空用手机默认）"),folder));
        options.Children.Add(Row(Label("账号"),user,Label("应用密码"),password,remember));
        options.Children.Add(Row(Button("保存连接",SaveAccount), Button("断开并忘记",()=>DavAccount.Save(null,false)),
            Label("同一连接供文字和资料使用。保存连接不会上传。")));
        content.Children.Add(new Expander{Header="WebDAV 连接设置",Content=options});
        content.Children.Add(BaiduOptions());
        content.Children.Add(HabitOptions());
        content.Children.Add(Row(channel,provider,Button("立即同步",()=>Sync(mode,true)),auto));
        content.Children.Add(Row(Label("搜索"),search,filter,group));
        content.Children.Add(items);
        content.Children.Add(info);
        content.Children.Add(preview);
        content.Children.Add(media);
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)HidePreview();};
        items.MouseDoubleClick+=(_,_)=>Copy();
        content.Children.Add(Row(Button("复制",Copy),Button("预览",Preview),Button("另存文件",Export),Button("收藏到资料库",Favorite),
            Label("PDF 页码"),page,Button("复制单页图片",Pdf)));
        content.Children.Add(Row(Button("导入文件",PickFiles),Button("从剪贴板导入",Paste),
            Button("删除所选",Delete),Button("局域网发送",SendLan),Label("复制后在目标应用按 Ctrl + V。")));
        content.Children.Add(Row(Label("标题"),title,Button("新话术",New),Button("保存话术",AddText),Button("更新所选",Edit),
            Button("标题建分类",AddGroup)));
        content.Children.Add(text);
        content.Children.Add(Label("附件按需下载。分类按资料类型建立，导入前可选择分类。"));
        Content=outer;

        channel.SelectionChanged+=(_,_)=>{New();auto.IsChecked=scheduled[mode]!=null;Reload();};
        filter.SelectionChanged+=(_,_)=>Groups();
        group.SelectionChanged+=(_,_)=>{if(!updating)ShowRows();};
        search.TextChanged+=(_,_)=>ShowRows();
        items.SelectionChanged+=(_,_)=>SelectItem();
        auto.Click+=(_,_)=>{
            if(auto.IsChecked==true){
                if(Binding() is {} identity&&ConfirmTransfer()) { scheduled[mode]=identity; Sync(mode,false); }
                else{auto.IsChecked=false;status.Text="请先配置连接，并确认同步范围。";}
            }
            else scheduled[mode]=null;
        };
        DavAccount.Changed+=AccountChanged;
        poll.Tick+=(_,_)=>{
            if(habits!=null&&habitTask==null)SyncHabits();
            if(busy||scheduled.All(x=>x==null)||text.IsKeyboardFocused||title.IsKeyboardFocused)return;
            var identity=Binding();
            if(identity==null||!scheduled.Contains(identity))return;
            _=Run(async ct=>{
                for(int i=0;i<stores.Length;i++)
                    if(scheduled[i]==identity)
                        await Cloud(stores[i]).SyncAsync(ct);
            },true);
        };
        LanAttachments.ReceiveFileAsync=ReceiveLan;
        LanAttachments.ExpireAsync=ExpireLan;
        ShowAccount();Reload();
        poll.Start();
    }

    private static TextBlock Label(string value)=>new(){Text=value,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
    private static WrapPanel Row(params FrameworkElement[] controls)
    {
        var row=new WrapPanel();
        foreach(var c in controls){c.Margin=new Thickness(3);c.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(c);}
        return row;
    }
    private Button Button(string label,Action action)
    {
        var button=new Button{Content=label,Padding=new Thickness(9,4,9,4)};
        button.Click+=(_,_)=>{try{action();}catch(Exception e){Error(e);}};
        return button;
    }
    private void Error(Exception e)=>status.Text=e switch{
        InvalidDataException => e.Message,
        HttpRequestException h when h.StatusCode!=null => "网盘返回 HTTP "+(int)h.StatusCode+"，请检查账号、路径和访问权限。",
        HttpRequestException => "无法连接网盘，请检查网络和 HTTPS 地址。",
        OperationCanceledException => "传输已停止或超时。可重新同步。",
        _ => "操作未完成，请检查文件、格式、可用空间和权限。"
    };
    private async Task Run(Func<CancellationToken,Task> job,bool refresh=false,Action? complete=null,bool quiet=false)
    {
        if(busy||disposed)return;
        busy=true;
        work.IsEnabled=false;
        if(!quiet)status.Text="处理中…";
        using var token=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        transfer=token;
        try
        {
            await writes.WaitAsync(token.Token);
            try{await Task.Run(()=>job(token.Token),token.Token);}
            finally{writes.Release();}
            token.Token.ThrowIfCancellationRequested();
            if(!quiet)status.Text="已完成";
            complete?.Invoke();
        }
        catch(Exception ex){Error(ex);}
        finally{
            transfer=null;
            work.IsEnabled=true;
            busy=false;
            if(!disposed&&queued>=0){int m=queued;queued=-1;if(mode!=m){channel.SelectedIndex=m;refresh=false;}}
            if(!disposed&&(refresh||mode==1&&Interlocked.Exchange(ref refreshInbox,0)!=0)) Reload();
        }
    }
    private void ShowAccount()
    {
        var saved=DavAccount.Load();
        url.Text=saved?.Url??"";
        user.Text=saved?.User??"";
        password.Clear();
        folder.Text=saved?.Folder is {} f&&f!=DavAccount.DefaultFolder?f:"";
        remember.IsChecked=false;
        status.Text=saved==null?"本地模式。同步前请配置网盘。":"已连接配置。修改连接需重新输入应用密码。";
    }
    private void SaveAccount()=>DavAccount.Save(DavAccount.Create(url.Text,user.Text,password.Password,string.IsNullOrWhiteSpace(folder.Text)?DavAccount.DefaultFolder:folder.Text),remember.IsChecked==true);
    private void AccountChanged()
    {
        Array.Clear(scheduled);transfer?.Cancel();auto.IsChecked=false;
        ShowAccount();
    }
    private bool ConfirmTransfer() => Binding()!=null &&
        MessageBox.Show($"将双向同步“{channel.SelectedItem}”内的所有记录和附件，包括本地待传历史版本。请核对目标账号。\n{Destination()}\n首次连接后此库将绑定到该目标。","确认同步",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    private void Sync(int target,bool ask)
    {
        if(Binding()==null){status.Text="请先配置所选网盘。";return;}
        if(ask&&!ConfirmTransfer())return;
        _=Run(ct=>Cloud(stores[target]).SyncAsync(ct),true,()=>status.Text="已同步，附件按需下载。");
    }
    private void Reload()
    {
        var active=store;
        LibraryItem[] data=[];
        _=Run(_=>{data=active.Read().Heads();return Task.CompletedTask;},false,()=>{heads=data;Groups();},true);
    }
    private void Groups()
    {
        string old=Category;
        updating=true;
        var groups=heads.Where(x=>x.Kind=="category"&&(filter.SelectedIndex==0||x.Scope==TypeFor(filter.SelectedIndex)))
            .DistinctBy(x=>x.Id).ToArray();
        group.ItemsSource=new object[]{"全部分类"}.Concat(groups).ToArray();
        group.SelectedIndex=1+Array.FindIndex(groups,x=>x.Id==old);
        updating=false;ShowRows();
    }
    private void ShowRows()
    {
        var selected=items.SelectedItem as LibraryItem;
        string query=search.Text.Trim(),cat=Category,kind=TypeFor(filter.SelectedIndex);
        var rows=heads.Where(x=>x.Kind!="category"&&(filter.SelectedIndex==0||kind==x.Kind)&&
           (cat==""||cat==x.Category)&&(query==""||x.Title.Contains(query,StringComparison.OrdinalIgnoreCase)||x.Text.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
        updating=true;
        items.ItemsSource=rows;
        items.SelectedItem=rows.FirstOrDefault(x=>x.Revision==selected?.Revision);
        updating=false;
        if(items.SelectedItem==null)HidePreview();
        if(items.SelectedItem==null)info.Text=$"共 {rows.Length} 条。选择资料后可复制或编辑。";
    }
    private void SelectItem()
    {
        if(updating)return;
        HidePreview();
        if(items.SelectedItem is not LibraryItem r)return;
        title.Text=r.Title;text.Text=r.Text;
        string state=r.Hash==""?"文字":$"{r.Filename} · {r.Bytes:N0} 字节";
        if(heads.Count(x=>x.Id==r.Id)>1)state+=" · 存在并行版本";
        info.Text=state;
    }
    private void New(){items.SelectedItem=null;title.Clear();text.Clear();}
    private string AssignedKind(string kind)=>group.SelectedItem is LibraryItem g&&g.Scope==kind?g.Id:"";
    private void Append(LibraryItem item)
    {
        var active=store;_=Run(_=>{active.Append(item);return Task.CompletedTask;},true,New);
    }
    private void AddGroup()
    {
        if(store.Archive||filter.SelectedIndex==0)throw new InvalidDataException("请在常用资料库里先选择话术、图片、视频或文件类型。");
        string kind=TypeFor(filter.SelectedIndex),name=title.Text.Trim();
        if(name.Length is 0 or >60||name.Any(char.IsControl)||name is "未分组" or "全部分组" or "所有分类" or "未分类" ||
           heads.Any(x=>x.Kind=="category"&&x.Scope==kind&&string.Equals(name,x.Title,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请输入不同的分类名，最多 60 字。");
        Append(LibraryItem.New("category",name,"",kind=="text"?"":"gallery:"+kind));
    }
    private void AddText()
    {
        if(store.Archive||string.IsNullOrWhiteSpace(text.Text))throw new InvalidDataException("请在常用资料库输入话术正文。");
        Append(LibraryItem.New("text",title.Text,AssignedKind("text"),text.Text));
    }
    private void Edit()
    {
        var x=Selected;
        Append(x.Edit(title.Text,x.Kind=="text"?text.Text:x.Text,Category==""?x.Category:AssignedKind(x.Kind)));
    }
    private void Delete()
    {
        var x=Selected;
        if(MessageBox.Show("删除所选版本？同步后其他设备也会看到删除。","确认",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
            Append(x.Edit(x.Title,"",x.Category,true));
    }
    private void PickFiles()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Title="选择要导入的附件"};
        if(dialog.ShowDialog()==true)Import(dialog.FileNames);
    }
    private void Import(string[] names)
    {
        var active=store;
        var category=group.SelectedItem as LibraryItem;
        _=Run(async ct=>{
            foreach(var file in names)
            {
                ct.ThrowIfCancellationRequested();
                if(!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\",StringComparison.Ordinal)||
                    !File.Exists(file)||(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("请选择本机普通文件。");
                await using var stream=File.OpenRead(file);
                await active.ImportAsync(stream,Path.GetFileName(file),category?.Id??"",ct);
            }
        },true);
    }
    private void Paste()
    {
        if(System.Windows.Clipboard.ContainsFileDropList())
        {
            var files=System.Windows.Clipboard.GetFileDropList().Cast<string>().ToArray();
            if(files.Length!=0&&MessageBox.Show($"从剪贴板导入 {files.Length} 个文件？\n{string.Join("\n",files.Take(4))}","确认导入",MessageBoxButton.YesNo)==MessageBoxResult.Yes)Import(files);
        }
        else if(System.Windows.Clipboard.GetImage() is {} bitmap)
        {
            bitmap.Freeze();var active=store;string cat=AssignedKind("image");
            _=Run(async ct=>{
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var data=new MemoryStream();encoder.Save(data);data.Position=0;
                await active.ImportAsync(data,$"图片-{DateTime.Now:yyyyMMdd-HHmmss}.png",cat,ct);
            },true);
        }
        else if(!store.Archive&&System.Windows.Clipboard.ContainsText())
        {
            var value=System.Windows.Clipboard.GetText();
            if(value.Length>32000)throw new InvalidDataException("话术超过 32000 字。");
            New();text.Text=value;title.Text=value.Split('\n')[0].Trim()[..Math.Min(40,value.Split('\n')[0].Trim().Length)];
            status.Text="确认标题和正文后点击保存话术。";
        }
        else status.Text="请先复制图片或文件。";
    }
    private async Task<string> Local(LibraryStore active,LibraryItem x,CancellationToken ct)
    {
        if(!await active.ValidAsync(x,ct))
        {
            await Cloud(active).DownloadAsync(x,ct);
        }
        return active.Blob(x);
    }
    private void Favorite()
    {
        var active=store;var item=Selected;
        if(!active.Archive)throw new InvalidDataException("请在附件剪贴板中选择要收藏的文件。");
        _=Run(async ct=>{
            await using var file=File.OpenRead(await Local(active,item,ct));
            await stores[0].ImportAsync(file,item.Filename,"",ct);
        },false,()=>status.Text="已收藏到常用资料库。");
    }
    private void Export()
    {
        var active=store;var item=Selected;
        var save=new Microsoft.Win32.SaveFileDialog{FileName=item.Kind=="text"?"话术.txt":item.SafeName(),OverwritePrompt=true};
        if(save.ShowDialog()!=true)return;
        string path=save.FileName;
        _=Run(async ct=>{
            if(item.Kind=="text")await File.WriteAllTextAsync(path,item.Text,ct);
            else File.Copy(await Local(active,item,ct),path,true);
        });
    }
    private void Copy()
    {
        var active=store;var item=Selected;
        if(item.Kind=="text"){System.Windows.Clipboard.SetText(item.Text);status.Text="已复制。";return;}
        string output="";
        _=Run(async ct=>{
            string source=await Local(active,item,ct);
            string path=Directory.CreateDirectory(Path.Combine(DavAccount.Home,"exports",item.Hash)).FullName;
            output=Path.Combine(path,item.SafeName());
            File.Copy(source,output,true);
        },false,()=>{System.Windows.Clipboard.SetFileDropList(new(){output});status.Text="文件已复制。切到目标应用按 Ctrl + V 粘贴。";});
    }
    private void Preview()
    {
        var active=store;var item=Selected;
        HidePreview();
        if(item.Kind is "image" or "video"){PreviewMedia(active,item);return;}
        string body="";
        _=Run(async ct=>{
            body=item.Kind=="text"?item.Text:OfficePreview.Read(await Local(active,item,ct),item.Filename,ct);
        },false,()=>{
            preview.Text=body;preview.Visibility=Visibility.Visible;
            status.Text="仅显示文档文字摘要，最多 32000 字。表格不计算公式，格式以原件为准。";
        });
    }
    private void Pdf()
    {
        var active=store;var item=Selected;
        if(!item.Filename.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)||!int.TryParse(page.Text,out int number)||number<=0)
            throw new InvalidDataException("请选择 PDF 并输入正整数页码。");
        int count=0; BitmapImage? image=null;
        _=Run(async ct=>{
            string source=await Local(active,item,ct);
            string temp=Path.Combine(DavAccount.Home,LibraryItem.Uuid()+".png");
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"SuperAssistPageRenderer.exe"))
                {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
                start.ArgumentList.Add(source); start.ArgumentList.Add(number.ToString(System.Globalization.CultureInfo.InvariantCulture));start.ArgumentList.Add(temp);
                using var job=Process.Start(start)??throw new InvalidDataException("无法启动 PDF 组件。");
                try{await job.WaitForExitAsync(timeout.Token);}
                catch(OperationCanceledException){if(!job.HasExited)job.Kill();throw;}
                if(job.ExitCode!=0||!int.TryParse(await job.StandardOutput.ReadToEndAsync(ct),out count))
                    throw new InvalidDataException(job.ExitCode==2?"超出 PDF 页数。":"无法导出，请检查 PDF 是否损坏或加密。");
                using var file=File.OpenRead(temp);
                image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=file;image.EndInit();image.Freeze();
            }
            finally{File.Delete(temp);}
        },false,()=>{System.Windows.Clipboard.SetImage(image!);status.Text=$"已复制第 {number} 页图片，共 {count} 页。";});
    }
    private int queued=-1;
    public void ShowAttachments(){if(!busy)channel.SelectedIndex=1;else queued=1;}
    public void ShowLibrary(){if(!busy)channel.SelectedIndex=0;else queued=0;}
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;HidePreview();poll.Stop();DavAccount.Changed-=AccountChanged;
        LanAttachments.ReceiveFileAsync=null;LanAttachments.ExpireAsync=null;
        BaiduAccess.Deactivate();BaiduAccess.EndLogin();
        shutdown.Cancel();StopHabits();shutdown.Dispose();
        if(baidu!=null)_=Revoke(baidu);
    }
}
