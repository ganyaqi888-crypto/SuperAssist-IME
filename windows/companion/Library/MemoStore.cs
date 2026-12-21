using System;
using System.IO;
using System.Windows.Media.Imaging;
using System.Text.RegularExpressions;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace SuperAssist;

internal record Memo(string Id,string Body,string Parent="")
{
    internal static readonly Regex MediaTag=new(@"【(图片|视频)·([a-fA-F0-9-]{36})】",RegexOptions.CultureInvariant);
    internal static string Plain(string s)=>MediaTag.Replace(s,"［$1］");
    public static Memo Empty()=>new(LibraryItem.Uuid(),"");
    public static async Task<LibraryItem> Publish(LibraryStore store,Memo m)
    {
        var bytes=new UTF8Encoding(false,true).GetBytes(m.Body);
        using var stream=new MemoryStream(bytes);
        string hash=Path.GetFileName(await store.AcceptAsync(stream,null,CancellationToken.None));
        var same=store.Read().Heads().FirstOrDefault(x=>x.Id==m.Id&&x.Hash==hash);
        if(same!=null)return same;
        string label=new(Plain(m.Body).Trim().Take(26).Where(c=>!char.IsControl(c)&&!char.IsSurrogate(c)).ToArray());
        var item=LibraryItem.New("file","记事本 · "+(label==""?DateTime.Now.ToString("g"):label)) with {
            Id=m.Id,Parents=m.Parent==""?[]:[m.Parent],Filename="记事本-"+m.Id+".txt",
            Mime="text/plain",Bytes=bytes.Length,Hash=hash};
        store.Append(item);
        return item;
    }
}
public sealed partial class LibraryPanel
{
    internal static MemoryStream Encode(BitmapSource bitmap){
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        var stream=new MemoryStream();
        png.Save(stream);stream.Position=0;return stream;
    }
    internal async Task<LibraryItem> AttachNote(BitmapSource bitmap){
        await writes.WaitAsync();
        try{return await Task.Run(async ()=>{
            using var stream=Encode(bitmap);
            return await stores[0].ImportAsync(stream,$"笔记图片-{DateTime.Now:yyyyMMdd-HHmmss}.png","",CancellationToken.None);
        });}finally{writes.Release();}
    }
    internal async Task<LibraryItem> AttachNote(string path){
        await writes.WaitAsync();
        try{return await Task.Run(async ()=>{
            using var f=File.OpenRead(path);
            return await stores[0].ImportAsync(f,Path.GetFileName(path),"",CancellationToken.None);
        });}finally{writes.Release();}
    }
    internal async Task<(LibraryItem item,string path)> NoteMedia(string id){
        await writes.WaitAsync();
        try{return await Task.Run(async ()=>{
            var item=stores[0].Read().Heads().Single(x=>x.Id==id&&x.Kind is "image" or "video");
            return (item,await Local(stores[0],item,CancellationToken.None));
        });}finally{writes.Release();}
    }
    internal Task<LibraryItem[]> Notes()=>Task.Run(()=>stores[0].Read().Heads()
        .Where(x=>x.Kind=="file"&&x.Filename=="记事本-"+x.Id+".txt").OrderByDescending(x=>x.Time).ToArray());
    internal async Task<Memo> ReadNote(LibraryItem x)
    {
        await writes.WaitAsync();
        try{
            return await Task.Run(async ()=>{
                var path=await Local(stores[0],x,CancellationToken.None);
                if(new FileInfo(path).Length>2000000)throw new InvalidDataException();
                return new Memo(x.Id,await File.ReadAllTextAsync(path,new UTF8Encoding(false,true)),x.Revision);
            });
        }finally{writes.Release();}
    }
    internal async Task<string> FileNote(Memo m)
    {
        await writes.WaitAsync();
        try{
            var item=await Task.Run(()=>Memo.Publish(stores[0],m));
            if(!demo&&!disposed&&!busy&&mode==0&&home.Visibility==System.Windows.Visibility.Visible&&editor.Visibility!=System.Windows.Visibility.Visible){
                heads=stores[0].Read().Heads();Groups();
            }
            return item.Revision;
        }finally{writes.Release();}
    }
}