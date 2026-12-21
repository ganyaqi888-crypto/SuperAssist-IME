using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SuperAssist;

static void Must(bool value)
{
    if(!value) throw new Exception("Invariant failed.");
}
static async Task Reject(Func<Task> call)
{
    try { await call(); }
    catch(Exception ex) when(ex is InvalidDataException or HttpRequestException or System.Xml.XmlException or OperationCanceledException){return;}
    throw new Exception("Unexpected acceptance.");
}

// Report a failed check to the runner, without a Windows unhandled-exception dialog.
try
{
    var temp=Directory.CreateTempSubdirectory("SuperAssist-Library-");
    var notes=new LibraryStore(Path.Combine(temp.FullName,"notes"),false);
    var memo=Memo.Empty() with{Body=new string('记',50000)};
    var saved=await Memo.Publish(notes,memo);
    Must((await Memo.Publish(notes,memo)).Revision==saved.Revision);
    Must(await File.ReadAllTextAsync(notes.Blob(saved))==memo.Body);
    Must((await ContentPreview.Read(notes.Blob(saved),saved,CancellationToken.None)).Text==memo.Body);
    await Memo.Publish(notes,memo with{Body="修改一",Parent=saved.Revision});
    await Memo.Publish(notes,memo with{Body="修改二",Parent=saved.Revision});
    Must(notes.Read().Heads().Length==2);
    Console.WriteLine("50k note, retry, concurrent edits passed");
    try
    {
        GalleryChecks.Run();
        await GalleryChecks.Content(temp.FullName,args.Length>0?args[0]:null);
        var migrated=Directory.CreateDirectory(Path.Combine(temp.FullName,"migration")).FullName;
        var space=Guid.NewGuid().ToString("D");
        File.WriteAllText(Path.Combine(migrated,"space.txt"),space);
        var encrypted=System.Security.Cryptography.ProtectedData.Protect(
            JsonSerializer.SerializeToUtf8Bytes(LibraryIndex.Empty,LibraryStore.Json),null,System.Security.Cryptography.DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Path.Combine(migrated,"index.dat"),encrypted);
        var original=new LibraryStore(migrated,false);
        Must(original.Cloud=="ReplyLibrary-v1/"+space+"/");
        var imported=LibraryItem.New("text","sample",text:"private sample");
        original.Append(imported);
        Must(new LibraryStore(migrated,false).Read().History.Single().Revision==imported.Revision);
        Must(!File.Exists(Path.Combine(migrated,"index.json")));
        Must(new LibraryStore(migrated,true).Cloud=="ClipboardArchive-v1/main/");
        File.WriteAllText(Path.Combine(migrated,"space.txt"),"../other");
        await Reject(()=>Task.FromResult(original.Cloud));
        Console.WriteLine("Migrated encrypted index, reload and space isolation passed");
        OfficeTests.Test(temp.FullName);
        if(args.Length>0)await PdfTests.Test(temp.FullName,args[0]);
        await BaiduTests.Test(temp.FullName);
        var media=Path.Combine(temp.FullName,"test-media-blob");
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        var source=System.Windows.Media.Imaging.BitmapSource.Create(20,12,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[20*12*4],80);
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using(var frame=File.Create(media))png.Save(frame);
        var bitmap=MediaPreview.Picture(media);
        Must(bitmap.IsFrozen&&bitmap.PixelWidth==20&&bitmap.PixelHeight==12);
        await Reject(()=>Task.Run(()=>MediaPreview.Video(media)));
        File.WriteAllBytes(media,"....ftypisom"u8.ToArray());
        Must(MediaPreview.Video(media).IsFile);
        File.WriteAllText(media,"#EXTM3U\nhttps://example.invalid/stream");
        await Reject(()=>Task.Run(()=>MediaPreview.Video(media)));
        File.Delete(media);
        Console.WriteLine("PASS local media preview PNG decode, video header and playlist rejection.");
        var endpoint=DavAccount.Create("https://example.invalid/dav/","library-test","test-only","共享 文件/测试");
        await Reject(()=>Task.FromResult(DavAccount.Create("http://example.invalid","a","b","c")));
        await Reject(()=>Task.FromResult(DavAccount.Create("https://example.invalid","a","b","../other")));
        var server=new Fake();
        using var client=new HttpClient(server);
        var desktop=new LibraryStore(Path.Combine(temp.FullName,"desktop"),false);
        var archive=new LibraryStore(Path.Combine(temp.FullName,"archive"),true);
        var remote=new LibraryStore(Path.Combine(temp.FullName,"mirror"),false);
        var a=new LibraryDav(desktop,endpoint,client);
        var b=new LibraryDav(remote,endpoint,client);
        var clip=new LibraryDav(archive,endpoint,client);
        var ct=CancellationToken.None;
        var first=LibraryItem.New("text","报价","","A");
        var data=Enumerable.Range(0,2000).Select(i=>LibraryItem.New("text","测试 "+i,"","示例 🧪")).Append(first).ToArray();
        desktop.Save(new("",data,[],[]));
        byte[] file=new byte[8<<20];
        new Random(19).NextBytes(file);
        var pdf=await desktop.ImportAsync(new MemoryStream(file),"样本.pdf","",ct);
        var video=await archive.ImportAsync(new MemoryStream(file),"演示.mp4","",ct);
        await a.SyncAsync(ct);
        await b.SyncAsync(ct);
        Must(remote.Read().Heads().Length==2002);
        Must(!File.Exists(remote.Blob(pdf)));
        await b.DownloadAsync(pdf,ct);
        Must(File.ReadAllBytes(remote.Blob(pdf)).SequenceEqual(file));
        Must(server.files.ContainsKey($"ReplyLibrary-v1/main/objects/{pdf.Hash}"));
        var x=first.Edit("报价","B","");
        var y=first.Edit("报价","C","");
        desktop.Append(x);remote.Append(y);
        await a.SyncAsync(ct);await b.SyncAsync(ct);await a.SyncAsync(ct);
        Must(desktop.Read().Heads().Where(z=>z.Id==first.Id).Select(z=>z.Text).Order().SequenceEqual(["B","C"]));
        remote.Append(y.Edit("报价","","",true));
        await b.SyncAsync(ct);await a.SyncAsync(ct);
        Must(desktop.Read().Heads().Single(z=>z.Id==first.Id).Text=="B");
        await clip.SyncAsync(ct);
        Must(server.files.ContainsKey($"ClipboardArchive-v1/main/objects/{video.Id}-{video.Hash}"));
        server.files[$"ClipboardArchive-v1/main/expired/{video.Id}.deleted"]=[49];
        await clip.SyncAsync(ct);
        Must(!archive.Read().Heads().Any());
        await Reject(()=>new LibraryDav(desktop,endpoint with {User="other"},client).SyncAsync(ct));
        await Reject(()=>remote.AcceptAsync(new MemoryStream([0,1,2]),pdf,ct));
        Must(await remote.ValidAsync(pdf,ct));
        var malicious=pdf with { Filename=@"..\..\💊danger.exe" };
        Must(malicious.SafeName()=="SA-danger.bin");
        await Reject(()=>Task.FromResult(desktop.Blob(malicious with {Hash="../file"})));
        var pending=LibraryItem.New("text","等待重试","","测试");
        desktop.Append(pending);
        server.disconnect=true;
        await Reject(()=>a.SyncAsync(ct));
        server.disconnect=false;
        await a.SyncAsync(ct);await b.SyncAsync(ct);
        Must(remote.Read().Heads().Count(z=>z.Id==pending.Id)==1);
        server.corrupt=true;
        await Reject(()=>a.SyncAsync(ct));
        server.corrupt=false;
        await Reject(()=>a.SyncAsync(new CancellationToken(true)));
        Console.WriteLine($"PASS WebDAV, 2000 records, 8 MiB attachments, {server.requests} requests, parallel edits, delete, expiry, isolation, traversal, digest, retry, cancellation, DTD rejection");
    }
    finally
    {
        if(temp.Parent?.FullName.TrimEnd('\\')==Path.GetTempPath().TrimEnd('\\') && temp.Name.StartsWith("SuperAssist-Library-") && temp.LinkTarget==null)
            temp.Delete(true);
    }
}
catch(Exception failure)
{
    Console.Error.WriteLine($"Test failed ({failure.GetType().Name}, 0x{failure.HResult:X8}): {failure.Message}");
    Environment.ExitCode=1;
}

internal sealed class Fake : HttpMessageHandler
{
    internal readonly Dictionary<string,byte[]> files=new();
    private readonly HashSet<string> folders=new();
    internal bool disconnect,corrupt;
    internal int requests;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
    {
        requests++;
        ct.ThrowIfCancellationRequested();
        if(r.RequestUri?.Host!="example.invalid"||r.Headers.Authorization?.Scheme!="Basic")throw new Exception("Unexpected host.");
        string addr=Uri.UnescapeDataString(r.RequestUri.AbsolutePath);
        var prefix="/dav/共享 文件/测试/";
        string path=addr.StartsWith(prefix)?addr[prefix.Length..]:addr;
        if(r.Method.Method=="MKCOL")return new(folders.Add(path)?HttpStatusCode.Created:HttpStatusCode.MethodNotAllowed);
        if(r.Method.Method=="PROPFIND")
        {
            if(!folders.Contains(path)&&!files.Keys.Any(s=>s.StartsWith(path)))return new(HttpStatusCode.NotFound);
            string xml=corrupt?"<!DOCTYPE x><x/>":"<d:multistatus xmlns:d=\"DAV:\">"+
                string.Concat(files.Keys.Where(s=>s.StartsWith(path)).Select(s=>$"<d:response><d:href>{prefix+s}</d:href></d:response>"))+"</d:multistatus>";
            return new(HttpStatusCode.MultiStatus){Content=new StringContent(xml)};
        }
        if(r.Method==HttpMethod.Put)
        {
            if(r.Headers.IfNoneMatch.ToString()!="*")throw new Exception("Missing write guard.");
            if(files.ContainsKey(path))return new(HttpStatusCode.PreconditionFailed);
            var blob=await r.Content!.ReadAsByteArrayAsync(ct);
            if(path.Contains("/records/"))
            {
                var json=JsonDocument.Parse(blob).RootElement;
                foreach(var k in new[]{"revision","parents","v","hash","filename","time","id","bytes","deleted"})
                    if(!json.TryGetProperty(k,out _))throw new Exception("Incomplete Android v1 record");
            }
            files[path]=blob;
            if(disconnect)throw new HttpRequestException("Network interrupted after commit");
            return new(HttpStatusCode.Created);
        }
        return files.TryGetValue(path,out var raw)?new(HttpStatusCode.OK){Content=new ByteArrayContent(raw)}:new(HttpStatusCode.NotFound);
    }
}
