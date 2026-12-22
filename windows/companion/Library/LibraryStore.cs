using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DP=System.Security.Cryptography.ProtectedData;
using Scope=System.Security.Cryptography.DataProtectionScope;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

// Immutable revisions match Android's library/LibraryRecord.kt wire format.
internal sealed record LibraryItem
{
    public required int V {get; init;}
    public required string Revision {get; init;}
    public required string Id {get; init;}
    public required string[] Parents {get; init;}
    public required string Kind {get; init;}
    public required string Title {get; init;}
    public required long Time {get; init;}
    public string Category {get; init;} = "";
    public string Text {get; init;} = "";
    public string Filename {get; init;} = "";
    public string Mime {get; init;} = "";
    public string Hash {get; init;} = "";
    public long Bytes {get; init;}
    public bool Deleted {get; init;}
    public const long Limit = 512L << 20;
    internal static string Uuid() => Guid.NewGuid().ToString("D");
    internal static bool Uuid(string? s) => Guid.TryParseExact(s, "D", out Guid id) && id.ToString("D")==s;
    internal static LibraryItem New(string kind,string title,string group="",string text="") =>
        new() {V=1, Revision=Uuid(), Id=Uuid(), Parents=[], Kind=kind, Title=title.Trim(), Category=group, Text=text, Time=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()};
    internal LibraryItem Edit(string title,string text,string category,bool deleted=false) =>
        this with {Revision=Uuid(), Parents=[Revision], Time=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Title=title.Trim(), Text=deleted ? "" : text, Deleted=deleted, Category=category};
    internal void Check()
    {
        if (V!=1 || !Uuid(Revision) || !Uuid(Id) || Parents is not {Length:<=64} ||
            Parents.Any(p=>!Uuid(p)||p==Revision) || Category!=""&&!Uuid(Category) ||
            Kind is not ("text" or "image" or "video" or "file" or "category") ||
            string.IsNullOrWhiteSpace(Title) || Title.Length>200 || Text is not {Length:<=32000} ||
            Filename is not {Length:<=255} || Mime is not {Length:<=150} || Time<=0 ||
            (Kind is "text" or "category" ? Hash!=""||Bytes!=0 :
             Hash is not {Length:64} || Hash.Any(c=>!char.IsAsciiHexDigitLower(c)) || Bytes is <=0 or >Limit))
            throw new InvalidDataException("资料版本不兼容或内容超限。");
    }
    internal string ObjectName(bool archive) => archive ? Id+"-"+Hash : Hash;
    internal string Scope => Text switch {"gallery:image"=>"image", "gallery:video"=>"video", "gallery:file"=>"file",_=>"text"};
    internal string KindName => Kind switch {"text"=>"话术","image"=>"图片","video"=>"视频","category"=>"分类",_=>"文件"};
    internal string Label => $"{KindName}  ·  {Title.Replace('\r',' ').Replace('\n',' ')}";
    internal string SafeName()
    {
        var ext=Path.GetExtension(Filename).ToLowerInvariant();
        if(ext is not (".jpg" or ".jpeg" or ".webp" or ".png" or ".gif" or ".bmp" or ".mp4" or ".mov" or ".mkv" or ".avi" or
            ".pdf" or ".txt" or ".docx" or ".doc" or ".xlsx" or ".xls" or ".pptx" or ".ppt" or ".zip" or ".csv")) ext=".bin";
        var shortTitle=new string(Path.GetFileNameWithoutExtension(Filename).Where(c=>char.IsLetterOrDigit(c)||c is '_' or '-' or ' ').Take(80).ToArray());
        return "SA-"+shortTitle.Trim()+ext;
    }
    public override string ToString() => Label;
}

internal sealed record LibraryIndex(string Binding, LibraryItem[] History, string[] Acknowledged, string[] Expired)
{
    public static LibraryIndex Empty => new("",[],[],[]);
    public LibraryItem[] Heads()
    {
        var byRev = History.ToDictionary(x=>x.Revision);
        var hidden = new HashSet<string>();
        var gone = Expired.ToHashSet();
        foreach(var x in History)
            foreach(var p in x.Parents)
                if(byRev.TryGetValue(p,out var old) && old.Id==x.Id) hidden.Add(p);
        return History.Where(x=>!x.Deleted && !gone.Contains(x.Id) && !hidden.Contains(x.Revision))
            .OrderByDescending(x=>x.Time).ThenBy(x=>x.Revision,StringComparer.Ordinal).ToArray();
    }
}

internal sealed class LibraryStore(string root,bool archive)
{
    // Read-only observers reload committed heads. Imported paths let the
    // session match an existing capture without re-reading the original file.
    internal static event Action<string,LibraryItem?,string?>? ArchiveChanged;
    private void NotifyArchive(LibraryItem? item=null,string? importedPath=null)
    {
        if(!archive)return;
        try{ArchiveChanged?.Invoke(root,item,importedPath);}
        catch(Exception){ /* An observer cannot fail an already committed transfer. */ }
    }
    internal static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){MaxDepth=16};
    internal bool Archive => archive;
    internal string Cloud {
        get {
            if(archive)return "ClipboardArchive-v1/main/";
            var space=Path.Combine(root,"space.txt");
            if(!File.Exists(space))return "ReplyLibrary-v1/main/";
            if(!Guid.TryParseExact(File.ReadAllText(space).Trim(),"D",out var id))throw new InvalidDataException("资料空间无效。");
            return $"ReplyLibrary-v1/{id:D}/";
        }
    }
    private string IndexPath => Path.Combine(root,File.Exists(Path.Combine(root,"index.dat"))?"index.dat":"index.json");
    // Timeline and library use separate store instances. Windows can still
    // reject MoveFileEx over an open destination even with FileShare.Delete.
    // Serialize only the snapshot handle and the final rename, not JSON,
    // encryption, data transfer, observers or user actions.
    private static readonly object indexAccess=new();
    internal LibraryIndex Read()
    {
        string path;
        byte[] data;
        lock(indexAccess){
            path=IndexPath;
            if(!File.Exists(path))return LibraryIndex.Empty;
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(input.Length>64<<20)throw new InvalidDataException("索引过大。");
            data=new byte[(int)input.Length];
            input.ReadExactly(data);
        }
        if(path.EndsWith(".dat",StringComparison.Ordinal))data=DP.Unprotect(data,null,Scope.CurrentUser);
        var state=JsonSerializer.Deserialize<LibraryIndex>(data,Json) ?? throw new InvalidDataException();
        foreach(var item in state.History) item.Check();
        return state;
    }
    internal void Save(LibraryIndex state)
    {
        if(state.History.Length>100000) throw new InvalidDataException("资料版本过多。");
        var bytes=JsonSerializer.SerializeToUtf8Bytes(state,Json);
        if(bytes.Length>64<<20) throw new InvalidDataException("索引超过 64 MB，本次变更未保存。");
        Directory.CreateDirectory(root);
        string temp=IndexPath+"."+LibraryItem.Uuid();
        try
        {
            File.WriteAllBytes(temp,IndexPath.EndsWith(".dat",StringComparison.Ordinal)?DP.Protect(bytes,null,Scope.CurrentUser):bytes);
            lock(indexAccess)File.Move(temp,IndexPath,true);
            NotifyArchive();
        }
        finally {File.Delete(temp);}
    }
    internal void Append(LibraryItem r)
    {
        r.Check();
        var state=Read();
        Save(state with {History=[..state.History,r]});
    }
    internal string Blob(LibraryItem r)
    {
        r.Check();
        if(r.Hash=="") throw new InvalidDataException();
        return Path.Combine(root,"objects",r.Hash);
    }
    internal async Task<string> AcceptAsync(Stream input, LibraryItem? expected, CancellationToken ct)
    {
        string folder=Directory.CreateDirectory(Path.Combine(root,"objects")).FullName;
        string temp=Path.Combine(folder,LibraryItem.Uuid()+".tmp");
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size=0;
        try
        {
            await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                byte[] buf=new byte[65536];
                int got;
                while((got=await input.ReadAsync(buf,ct))>0)
                {
                    size+=got;
                    if(size>(expected?.Bytes??LibraryItem.Limit)) throw new InvalidDataException("附件过大或超出声明大小。");
                    digest.AppendData(buf,0,got);
                    await file.WriteAsync(buf.AsMemory(0,got),ct);
                }
            }
            string hash=Convert.ToHexStringLower(digest.GetHashAndReset());
            if(size==0||expected!=null&&(expected.Hash!=hash||expected.Bytes!=size)) throw new InvalidDataException("附件校验失败，请重新同步。");
            ct.ThrowIfCancellationRequested();
            string destination=Path.Combine(folder,hash);
            bool arrived=archive && expected!=null && !File.Exists(destination);
            File.Move(temp,destination,true);
            if(arrived)NotifyArchive(expected);
            return destination;
        }
        finally {File.Delete(temp);}
    }

    internal async Task<LibraryItem> ImportAsync(Stream input,string name,string category,CancellationToken ct)
    {
        string path=await AcceptAsync(input,null,ct);
        var (kind,mime)=Path.GetExtension(name).ToLowerInvariant() switch {
            ".png"=>("image","image/png"), ".jpg" or ".jpeg"=>("image","image/jpeg"), ".gif"=>("image","image/gif"),
            ".webp"=>("image","image/webp"), ".bmp"=>("image","image/bmp"), ".mov"=>("video","video/quicktime"),
            ".mp4"=>("video","video/mp4"), ".mkv"=>("video","video/x-matroska"), ".avi"=>("video","video/x-msvideo"),
            ".pdf"=>("file","application/pdf"), ".txt"=>("file","text/plain"), ".docx"=>("file","application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
            ".xlsx"=>("file","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"), _=>("file","application/octet-stream")};
        if(category!=""&&!Read().Heads().Any(x=>x.Kind=="category"&&x.Id==category&&x.Scope==kind))category="";
        var r=LibraryItem.New(kind,name[..Math.Min(200,name.Length)],category) with
            {Mime=mime,Filename=name,Bytes=new FileInfo(path).Length,Hash=Path.GetFileName(path)};
        Append(r);
        if(archive && input is FileStream original)NotifyArchive(r,original.Name);
        return r;
    }
    internal async Task<bool> ValidAsync(LibraryItem item,CancellationToken ct)
    {
        string path=Blob(item);
        if(!File.Exists(path)||new FileInfo(path).Length!=item.Bytes)return false;
        await using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(f,ct))==item.Hash;
    }
}
