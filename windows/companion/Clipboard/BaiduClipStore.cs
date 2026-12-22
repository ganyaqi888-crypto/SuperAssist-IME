using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

internal sealed record BaiduClipEntry(Guid Device,string Version,long Id,long Size);

internal interface IBaiduClipStore
{
    Task Put(Guid device,byte[] frame,CancellationToken ct);
    Task<IReadOnlyList<BaiduClipEntry>> List(CancellationToken ct);
    Task<byte[]> Get(BaiduClipEntry entry,CancellationToken ct);
}

// Only per-device CYR1 envelopes. The caller authenticates the device and group
// with AES-GCM. XPan's ciphertext MD5 is a change hint, never an authenticator.
internal sealed class BaiduClipStore(BaiduAccess account,Guid group,HttpClient? mock=null) : IBaiduClipStore
{
    private const int Limit=512*1024;
    private readonly string folder=group!=Guid.Empty?$"ClipboardRelay-v1/{group:D}":throw new InvalidDataException();
    private readonly CancellationToken session=account.ActiveLifetime;
    private readonly BaiduXPan pan=new(account,mock);
    private readonly SemaphoreSlim writer=new(1,1);

    public async Task Put(Guid device,byte[] frame,CancellationToken ct)
    {
        if(device==Guid.Empty || frame.Length is <32 or >Limit || !frame.AsSpan().StartsWith("CYR1"u8))
            throw new InvalidDataException("剪贴板密文格式无效。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct,session);
        await writer.WaitAsync(limit.Token);
        try
        {
            using var input=new MemoryStream(frame,writable:false);
            await pan.Put(folder,$"{device:D}.cyr",input,limit.Token,replace:true);
            limit.Token.ThrowIfCancellationRequested();
        }
        catch
        {
            // The user may have removed the relay directory between uploads.
            pan.ForgetFolders();
            throw;
        }
        finally {writer.Release();}
    }

    public async Task<IReadOnlyList<BaiduClipEntry>> List(CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct,session);
        var entries=await pan.List(folder,limit.Token,unique:true,relay:true);
        var devices=new List<BaiduClipEntry>();
        foreach(var (name,item) in entries)
        {
            if(name.Length!=40 || !Guid.TryParseExact(name[..36],"D",out var device) || device==Guid.Empty ||
                name!=$"{device:D}.cyr" || item.Id<=0 || item.Size is <32 or >Limit)continue;
            if(devices.Count>=64)throw new InvalidDataException("剪贴板同步设备过多。");
            var version=item.Md5.Length==32 && item.Md5.All(char.IsAsciiHexDigit)?item.Md5.ToLowerInvariant():"";
            devices.Add(new(device,version,item.Id,item.Size));
        }
        limit.Token.ThrowIfCancellationRequested();
        return devices;
    }

    public async Task<byte[]> Get(BaiduClipEntry entry,CancellationToken ct)
    {
        if(entry.Device==Guid.Empty || entry.Id<=0 || entry.Size is <32 or >Limit)throw new InvalidDataException();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct,session);
        var path=$"{BaiduAccess.Root}{folder}/{entry.Device:D}.cyr";
        using var response=await pan.Download(new(entry.Id,entry.Size,path),limit.Token);
        var bytes=await LibraryDav.ReadBounded(response,(int)entry.Size,limit.Token);
        limit.Token.ThrowIfCancellationRequested();
        if(bytes.Length!=entry.Size)throw new InvalidDataException("剪贴板密文下载不完整。");
        if(entry.Version!="" && Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(bytes))!=entry.Version)
            throw new InvalidDataException("剪贴板密文版本已变化。");
        return bytes;
    }
}
