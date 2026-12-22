#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SuperAssist;

public sealed partial class ClipboardPanel
{
    internal Func<LibraryItem,CancellationToken,Task>? DownloadAttachmentAsync {get;set;}
    private static readonly string inboxPath=Path.Combine(DavAccount.Home,"attachments");
    private readonly LibraryStore inbox=new(inboxPath,true);
    private readonly CancellationTokenSource boardLifetime=new();
    private readonly DispatcherTimer inboxDelay=new(){Interval=TimeSpan.FromMilliseconds(180)};
    private readonly SemaphoreSlim thumbnailSlots=new(2);
    private readonly Dictionary<string,BitmapSource> thumbnails=new();
    private TimelineRow[] archiveRows=[];
    private bool readingInbox,inboxError,readAgain;
    private int inboxVersion;

    private void WatchArchive()
    {
        inboxDelay.Tick+=(_,_)=>ReadArchive();
        LibraryStore.ArchiveChanged+=OnArchiveChanged;
    }
    private void OnArchiveChanged(string path,LibraryItem? arrived,string? importedPath)
    {
        if(!string.Equals(path,inboxPath,StringComparison.OrdinalIgnoreCase) || Dispatcher.HasShutdownStarted)return;
        Interlocked.Increment(ref inboxVersion);
        var gate=Volatile.Read(ref phoneGate);
        uint expected=gate!=null && importedPath==null && arrived?.Kind=="image"?GetClipboardSequenceNumber():0;
        Dispatcher.BeginInvoke(()=>{
            if(!disposed && importedPath!=null && arrived!=null){
                int i=mediaItems.FindIndex(x=>x.Paths.Length==1 && string.Equals(x.Paths[0],importedPath,StringComparison.OrdinalIgnoreCase));
                if(i>=0)mediaItems[i]=mediaItems[i] with{ContentHash=arrived.Hash};
            }
            if(disposed || (!IsVisible && phoneGate==null))return;
            if(gate!=null && gate==phoneGate && expected!=0 && arrived!=null && !BaiduAccess.LoginPending)
                gate.Offer(arrived,expected,ClipText.Now);
            // Coalesce bursts without waiting for an entire sync to finish.
            if(!inboxDelay.IsEnabled)inboxDelay.Start();
        },DispatcherPriority.Normal);
    }
    private async void ReadArchive()
    {
        inboxDelay.Stop();
        if(demo || disposed)return;
        if(readingInbox){readAgain=true;return;}
        readingInbox=true;
        int version=Volatile.Read(ref inboxVersion);
        var gate=phoneGate;
        try{
            var snapshot=await Task.Run(()=>{
                var index=inbox.Read();
                var rows=ArchiveRows(index);
                var baseline=gate is {Ready:false}?index.History.Select(x=>x.Hash).ToHashSet():null;
                return (index.Binding,rows,baseline);
            },boardLifetime.Token);
            if(disposed)return;
            inboxError=false;
            archiveRows=snapshot.rows;
            if(IsVisible)DisplayHistory();
            if(gate!=null && gate==phoneGate){
                if(!gate.Bound(snapshot.Binding) || !PhoneAccountCurrent(gate)){
                    StopPhone("账号已变化，手机截图写入已停止。");
                }else if(snapshot.baseline!=null){
                    gate.Begin(snapshot.baseline,ClipText.Now);
                    phoneState.Text="等待新截图。已存在的图片仅在时间线中显示。";
                }else if(version==Volatile.Read(ref inboxVersion) && gate.Take(archiveRows,ClipText.Now) is {} pending){
                    _=WritePhoneShot(gate,pending,version);
                }
            }
        }catch(Exception){
            if(disposed)return;
            inboxError=true;
            if(phoneGate!=null)StopPhone("无法核对附件历史，手机截图写入已停止。");
            Notice="附件索引暂不可读，请点击刷新重试。";
            UpdateEmpty();
        }finally{
            readingInbox=false;
            if(!disposed && readAgain){readAgain=false;inboxDelay.Start();}
        }
    }

    internal static bool ContainsAttachment(LibraryIndex state,LibraryItem item) =>
        state.Heads().Any(x=>x.Revision==item.Revision && x.Id==item.Id && x.Hash==item.Hash && x.Kind==item.Kind && x.Bytes==item.Bytes);
    private Task<bool> IsCurrent(LibraryItem item,CancellationToken ct) =>
        Task.Run(()=>ContainsAttachment(inbox.Read(),item),ct);

    // Downloads are restricted to explicit copy/preview. Validate again after a
    // transfer because an expiry or account change can occur while it runs.
    private async Task<string> ResolveAttachment(LibraryItem item,CancellationToken ct)
    {
        phoneGate?.Ignore(item.Hash);
        if(!await IsCurrent(item,ct))throw new InvalidDataException();
        if(!await Task.Run(()=>inbox.ValidAsync(item,ct),ct)){
            if(DownloadAttachmentAsync==null)throw new FileNotFoundException();
            Notice="正在获取所选附件…";
            await DownloadAttachmentAsync(item,ct);
            if(!await IsCurrent(item,ct) || !await Task.Run(()=>inbox.ValidAsync(item,ct),ct))
                throw new InvalidDataException();
        }
        ct.ThrowIfCancellationRequested();
        return inbox.Blob(item);
    }

    private async Task<BitmapSource?> LocalPicture(string path,int edge,CancellationToken ct)
    {
        if(demo||disposed||!Path.IsPathFullyQualified(path)||path.Length<3||path[1]!=':')return null;
        await thumbnailSlots.WaitAsync(ct);
        try{
            return await Task.Run(()=>{
                if(new DriveInfo(path[..3]).DriveType!=DriveType.Fixed)return null;
                for(var dir=Directory.GetParent(path);dir!=null;dir=dir.Parent)
                    if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
                if(!CanReadLocal(path)||File.GetAttributes(path).HasFlag(FileAttributes.Offline))return null;
                ct.ThrowIfCancellationRequested();
                return MediaPreview.Picture(path,edge);
            },ct);
        }finally{thumbnailSlots.Release();}
    }
    private async Task<BitmapSource?> Thumbnail(LibraryItem item,int edge,CancellationToken ct)
    {
        if(demo || disposed || item.Bytes>(32<<20))return null;
        var cacheKey=item.Hash+":"+edge;
        if(thumbnails.TryGetValue(cacheKey,out var cached))return cached;
        await thumbnailSlots.WaitAsync(ct);
        try{
            var image=await Task.Run(async ()=>{
                if(!await inbox.ValidAsync(item,ct))return null;
                ct.ThrowIfCancellationRequested();
                return MediaPreview.Picture(inbox.Blob(item),edge);
            },ct);
            if(image==null || disposed || ct.IsCancellationRequested)return null;
            if(thumbnails.Count>=16)thumbnails.Remove(thumbnails.Keys.First());
            return thumbnails[cacheKey]=image;
        }finally{thumbnailSlots.Release();}
    }
}
