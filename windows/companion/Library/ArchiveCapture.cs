using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SuperAssist;

public sealed partial class LibraryPanel
{
    private int captures;
    private static void CopyFromLibrary(DataObject data)
    {
        data.SetData("SuperAssist.Library",1);
        Clipboard.SetDataObject(data,true);
    }
    private async Task SyncAndDownload(LibraryStore target,CancellationToken ct)
    {
        var cloud=Cloud(target);
        await cloud.SyncAsync(ct);
        if(!useBaidu||imported?.AutoDownload!=true||baidu?.Persistent!=true)return;
        foreach(var item in target.Read().Heads().Where(x=>x.Hash!="")){
            ct.ThrowIfCancellationRequested();
            // Check the digest on download/open, not every minute for the full archive.
            var file=new FileInfo(target.Blob(item));
            if(!file.Exists || file.Length!=item.Bytes)await cloud.DownloadAsync(item,ct);
        }
    }
    internal async void CaptureAttachment(string[] paths,BitmapSource? image)
    {
        if(demo||disposed||imported?.Capture!=true||baidu is not {Persistent:true} account||
           scheduled[1]!=account.Binding||!useBaidu)return;
        if(captures>=4){status.Text="附件队列已满，请手动添加。";return;}
        captures++;
        var ct=shutdown.Token;
        var inbox=stores[1];
        try{
            await writes.WaitAsync(ct);
            LibraryItem[] files;
            try{
                if(baidu!=account||scheduled[1]!=account.Binding||!useBaidu)return;
                files=await Task.Run(async()=>{
                    if(inbox.Read().Binding!=account.Binding)throw new InvalidDataException();
                    if(image!=null){
                        using var stream=new MemoryStream();
                        var png=new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(image));png.Save(stream);stream.Position=0;
                        return new[]{await inbox.ImportAsync(stream,$"截图-{DateTime.Now:yyyyMMdd-HHmmss}.png","",ct)};
                    }
                    var result=new System.Collections.Generic.List<LibraryItem>();
                    foreach(var file in paths.Take(4)){
                        if(!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\",StringComparison.Ordinal)||
                            !File.Exists(file)||File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))continue;
                        await using var stream=File.OpenRead(file);
                        result.Add(await inbox.ImportAsync(stream,Path.GetFileName(file),"",ct));
                    }
                    return result.ToArray();
                },ct);
            }finally{writes.Release();}
            if(disposed||baidu!=account||scheduled[1]!=account.Binding)return;
            if(mode==1&&!busy)Reload();else Interlocked.Exchange(ref refreshInbox,1);
            if(LanAttachments.SendFileAsync is {} send)
                foreach(var item in files.Where(x=>x.Bytes<=100*1024*1024)){
                    if(baidu!=account||scheduled[1]!=account.Binding||LanAttachments.SendFileAsync!=send)return;
                    try{await Task.Run(()=>send(item,inbox.Blob(item),ct),ct);}
                    catch(Exception){if(!disposed)status.Text="附件已保存，局域网未全部确认，等待网盘同步。";}
                }
        }catch(OperationCanceledException){}
        catch(Exception){if(!disposed)status.Text="部分附件未能保存，请检查文件或手动添加。";}
        finally{captures--;}
    }
}
