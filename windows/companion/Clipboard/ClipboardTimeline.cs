#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace SuperAssist;

public sealed partial class ClipboardPanel
{
    internal enum Feed { All,Text,Image,Video,File,Archive,Screenshots }
    internal sealed record Entry(string[] Paths,BitmapSource? Image,string? Html,string? Text,long Stamp)
    {
        internal long Cost=>(long)(Image?.PixelWidth??0)*(Image?.PixelHeight??0)*4+2L*((Html?.Length??0)+(Text?.Length??0));
        internal string? ContentHash {get;init;}
        internal bool HashAttempted {get;init;}
        internal string Key => ContentHash!=null ? "b:"+ContentHash :
            Paths.Length>0 ? "p:"+string.Join('\0',Paths).ToUpperInvariant() :
            Image!=null ? "i:"+Stamp+":"+Image.GetHashCode() : "t:"+ClipWire.Digest(Text??"");
        internal string Name => Paths.Length>0 ? Path.GetFileName(Paths[0])+(Paths.Length>1?$" 等 {Paths.Length} 项":"") :
            Image!=null ? "本机截图" : Text??"图文";
        internal Feed Kind => Image!=null ? Feed.Image : Paths.Length==0 ? Feed.Text : Paths.Length>1 ? Feed.File :
            Path.GetExtension(Paths[0]).ToLowerInvariant() switch {
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp"=>Feed.Image,
                ".mp4" or ".mov" or ".mkv" or ".avi"=>Feed.Video,_=>Feed.File};
    }

    internal sealed record TimelineRow(string Key,long Stamp,Feed Kind,string Title,
        ClipRecord? Record=null,Entry? Media=null,LibraryItem? Attachment=null)
    {
        internal bool Screenshot {get;init;}
        internal string TypeName=>Kind switch {Feed.Text=>Media!=null?"图文":"文字",Feed.Image=>Screenshot?"截图":"图片",Feed.Video=>"视频",_=>"文件"};
        internal string Origin=>Attachment!=null?"同步附件":Record?.Imported==true?"已导入":"本次";
        internal bool Matches(string query) => query.Length==0 ||
            (Screenshot && query is "图片" or "手机截图" or "截屏") ||
            Title.Contains(query,StringComparison.OrdinalIgnoreCase) ||
            (Attachment!=null && (Attachment.Title.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                Attachment.Filename.Contains(query,StringComparison.OrdinalIgnoreCase))) ||
            (Media!=null && Media.Paths.Any(p=>Path.GetFileName(p).Contains(query,StringComparison.OrdinalIgnoreCase))) ||
            TypeName.Contains(query,StringComparison.OrdinalIgnoreCase) || Origin.Contains(query,StringComparison.OrdinalIgnoreCase);
        public override string ToString()=>TypeName+" · "+Origin;
    }

    internal static TimelineRow[] ArchiveRows(LibraryIndex state)
    {
        var rows=new List<TimelineRow>();
        foreach(var item in state.Heads())
        {
            if(item.Kind=="category")continue;
            if(item.Kind=="text"){
                if(ClipText.Create(item.Text,0) is {Sensitive:false} clip)
                    rows.Add(new("t:"+clip.Hash,item.Time,Feed.Text,clip.Text,Attachment:item));
                continue;
            }
            var type=item.Kind switch {"image"=>Feed.Image,"video"=>Feed.Video,_=>Feed.File};
            var title=string.IsNullOrWhiteSpace(item.Filename)?item.Title:item.Filename;
            rows.Add(new("b:"+item.Hash,item.Time,type,title,Attachment:item){
                Screenshot=type==Feed.Image && PhoneScreenshotGate.CaptureTime(item.Filename)>0});
        }
        return rows.ToArray();
    }

    internal static TimelineRow[] Timeline(ClipRecord[] recent,ClipRecord[] older,Entry[] media,
        TimelineRow[] attachments,Feed feed,string query)
    {
        IEnumerable<TimelineRow> Candidates()
        {
            if(feed!=Feed.Archive){
                foreach(var e in media)yield return new(e.Key,e.Stamp,e.Kind,e.Name,Media:e);
                if(feed is Feed.All or Feed.Text){
                    foreach(var r in recent.Concat(older))yield return new("t:"+r.Clip.Hash,r.Clip.Stamp,Feed.Text,r.Clip.Text,Record:r);
                }
            }
            foreach(var row in attachments)yield return row;
        }
        // A pin keeps its special position in the text view only. All starts with
        // the newest item, even if there are thousands of old imported pins.
        var rows=Candidates().Where(x=>(feed is Feed.All or Feed.Archive || x.Kind==feed ||
            feed==Feed.Screenshots && x.Screenshot) && x.Matches(query));
        return rows.OrderByDescending(x=>feed==Feed.Text && x.Record?.Pinned==true)
            .ThenByDescending(x=>x.Stamp).DistinctBy(x=>x.Key).ToArray();
    }

    private bool hashing;
    // One encoder, with the bounded media list itself as its queue. Never
    // retain a separate backlog of discarded bitmaps or open copied paths.
    private async Task IdentifyMedia()
    {
        if(demo || hashing || disposed)return;
        hashing=true;
        var ct=boardLifetime.Token;
        try{
            while(!ct.IsCancellationRequested && mediaItems.FirstOrDefault(e=>e.Image!=null && !e.HashAttempted) is {} entry){
                string? hash=null;
                try{
                    hash=await Task.Run(()=>{
                        using var data=new MemoryStream();
                        var png=new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(entry.Image!));png.Save(data);
                        return Convert.ToHexStringLower(SHA256.HashData(data.GetBuffer().AsSpan(0,(int)data.Length)));
                    },ct);
                }catch(Exception){ /* Keep a usable bitmap even if encoding fails. */ }
                int index=mediaItems.IndexOf(entry);
                if(index<0 || ct.IsCancellationRequested)continue;
                mediaItems[index]=entry with{ContentHash=hash,HashAttempted=true};
                if(hash==null)continue;
                if(mediaItems.Take(index).Any(x=>x.ContentHash==hash))mediaItems.RemoveAt(index);
                else for(int i=mediaItems.Count-1;i>index;i--)if(mediaItems[i].ContentHash==hash)mediaItems.RemoveAt(i);
                DisplayHistory();
            }
        }finally{hashing=false;}
    }
}
