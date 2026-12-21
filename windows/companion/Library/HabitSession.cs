using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using static SuperAssist.HabitPackets;

namespace SuperAssist;

// Runs only on the companion transfer worker. The keyboard does no IPC,
// authentication or file conversion. Only read completed native snapshots.
internal sealed class HabitSession : IDisposable
{
    private sealed record Device(string Owner,string Id);
    private readonly object gate=new();
    private readonly string root,local,shared,library;
    private readonly List<FileStream> phraseLeases=[];
    private FileStream? singleLease,accountLease;
    private bool closed;
    private int[]? publishedChoices;
    private long publication;
    private int syncing;
    private readonly string identity;
    private string DeviceFile=>Path.Combine(shared,"device.json");

    internal HabitSession(string userRoot,BaiduAccess account)
    {
        identity=account.Binding["baidu-".Length..];
        root=userRoot;
        local=Path.Combine(root,"SuperAssist-Native","confirmed-habits");
        shared=Path.Combine(root,"SuperAssist-Native","shared-habits-v1");
        library=Path.Combine(root,"SuperAssist-Windows","SuperAssistLibrary");
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        internal FileAttributes Flags;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Modified;
        internal uint Serial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    private static void DirectoryCheck(string folder,bool create=false)
    {
        var dir=new DirectoryInfo(folder);
        if(dir.Parent!=null)DirectoryCheck(dir.Parent.FullName,create);
        if(create&&!dir.Exists)dir.Create();
        Check(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)==0);
    }
    private static byte[]? Snapshot(string path,int limit=65536)
    {
        try
        {
            Check((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))==0);
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            Check(GetFileInformationByHandle(file.SafeFileHandle,out var info)&&info.Links==1&&
                (info.Flags&FileAttributes.ReparsePoint)==0&&file.Length>0&&file.Length<=limit);
            var bytes=new byte[file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch(FileNotFoundException){return null;}
    }
    private static void Write(string path,byte[] bytes,bool overwrite)
    {
        string next=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var writer=new FileStream(next,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                writer.Write(bytes);
            File.Move(next,path,overwrite);
        }
        finally{File.Delete(next);}
    }
    // The native readers grant FILE_SHARE_DELETE. Session files disappear
    // when the handle closes, including forced companion termination.
    private static FileStream Lease(string path,byte[] bytes)
    {
        Write(path,bytes,true);
        try{return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,4096,FileOptions.DeleteOnClose);}
        catch{File.Delete(path);throw;}
    }

    private Device Bind(BaiduAccess account)
    {
        DirectoryCheck(root);
        DirectoryCheck(local,true);
        DirectoryCheck(shared,true);
        DirectoryCheck(library,true);
        Check(identity==account.Binding["baidu-".Length..]&&BaiduAccess.ActiveIdentity==identity);
        // Legacy owner digest and directory are compatibility inputs only.
        // Never read past login credentials, consent or downloaded votes.
        string oldDigest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("CyIME-Habits-v1/"+account.AccountId)));
        string legacy=Path.Combine(root,"CyIME-Native","shared-habits-v1");
        Device? ReadDevice(byte[]? raw)
        {
            if(raw==null)return null;
            var d=JsonSerializer.Deserialize<Device>(raw);
            if(d==null||!ValidId(d.Id)||!(identity.Equals(d.Owner,StringComparison.OrdinalIgnoreCase)||oldDigest==d.Owner))
                throw new InvalidDataException("本机已有其他账号或无法确认的学习身份，请使用原来的百度账号。");
            return d;
        }
        var device=ReadDevice(Snapshot(DeviceFile,2048));
        if(device!=null)return device;
        Device? old=null;
        if(Directory.Exists(legacy))
        {
            DirectoryCheck(legacy);
            old=ReadDevice(Snapshot(Path.Combine(legacy,"device.json"),2048));
        }
        var bound=new Device(identity,old?.Id??Guid.NewGuid().ToString("N"));
        Write(DeviceFile,JsonSerializer.SerializeToUtf8Bytes(bound),false);
        return bound;
    }
    private void ClearPhrases()
    {
        for(int i=phraseLeases.Count-1;i>=0;i--)phraseLeases[i].Dispose();
        phraseLeases.Clear();
        publishedChoices=null;
    }
    internal void StopPhrases(){lock(gate)ClearPhrases();}
    public void Dispose()
    {
        lock(gate)
        {
            closed=true;
            accountLease?.Dispose();
            singleLease?.Dispose();
            ClearPhrases();
        }
    }

    internal async Task<string> SyncAsync(BaiduLibrary remote,BaiduAccess account,bool phrases,CancellationToken ct)
    {
        Check(Interlocked.Exchange(ref syncing,1)==0);
        try
        {
            ct.ThrowIfCancellationRequested();
            var device=Bind(account);
            void Guard()
            {
                ct.ThrowIfCancellationRequested();
                lock(gate)Check(!closed);
                Check(identity==BaiduAccess.ActiveIdentity&&identity==account.Binding["baidu-".Length..]);
                DirectoryCheck(shared);
                Check(!File.Exists(Path.Combine(shared,"pause"))&&!File.Exists(Path.Combine(shared,"stop"))&&
                    JsonSerializer.Deserialize<Device>(Snapshot(DeviceFile,2048)??[])==device);
            }
            Guard();
            var mine=LocalKeys(Snapshot(Path.Combine(local,"habits.tsv")));
            Dictionary<(char,char),int> others=[];
            int devices=await remote.ExchangeHabits(device.Id,false,(id,data)=>{
                bool self=id==device.Id;
                foreach(var (key,n) in ReadKeys(id,data,self))
                {
                    if(self)mine[key]=Math.Max(mine.GetValueOrDefault(key),n);
                    else others[key]=Math.Min(1_000_000,others.GetValueOrDefault(key)+n);
                }
                return true;
            },()=>EncodeKeys(device.Id,mine),Guard,ct);
            lock(gate)
            {
                Guard();
                DirectoryCheck(library);
                DirectoryCheck(local);
                accountLease??=Lease(Path.Combine(library,"baidu-session.sha256"),Convert.FromHexString(identity));
                byte[] next=Project(others);
                var path=Path.Combine(local,"cloud.tsv");
                if(singleLease==null||!next.SequenceEqual(Snapshot(path)??[]))
                {
                    singleLease?.Dispose();
                    singleLease=Lease(path,next);
                }
                if(!phrases)ClearPhrases();
            }
            var status=$"已同步其他 {devices} 台设备的单字偏好";
            if(!phrases)return status;
            try
            {
                int n=await ExchangePhrases(remote,device.Id,Guard,ct);
                return status+$"，常用词组 {n} 台。";
            }
            catch(Exception) when(!ct.IsCancellationRequested)
            {
                Guard();
                StopPhrases();
                return status+"，词组校验或传输未完成，已暂停使用云端词组。";
            }
        }
        catch
        {
            lock(gate)
            {
                singleLease?.Dispose();singleLease=null;
                ClearPhrases();
            }
            throw;
        }
        finally{Volatile.Write(ref syncing,0);}
    }
    private async Task<int> ExchangePhrases(BaiduLibrary remote,string owner,Action guard,CancellationToken ct)
    {
        Dictionary<string,int> localIds=[],winners=[];
        for(char c='a';c<='z';c++)
            LocalPhrases(localIds,c,Snapshot(Path.Combine(local,$"phrase-extra-v1-{c}.tsv")));
        int devices=await remote.ExchangeHabits(owner,true,(id,data)=>{
            foreach(int i in ReadPhrases(id,data))
            {
                string key=Code(i);
                if(id==owner)localIds.TryAdd(key,i);
                else if(!winners.TryAdd(key,i)&&winners[key]!=i)winners[key]=-1;
            }
            return true;
        },()=>EncodePhrases(owner,localIds.Values),guard,ct);
        var choices=winners.Values.Where(i=>i>=0).Order().ToArray();
        var grouped=choices.GroupBy(i=>Code(i)[0]).ToDictionary(g=>g.Key);
        lock(gate)
        {
            guard();
            DirectoryCheck(local);
            // Leave native notification handles undisturbed on an unchanged
            // fetch. Renew well before the reader's seven-day safety cutoff.
            if(publishedChoices!=null&&Environment.TickCount64-publication<86_400_000&&
               publishedChoices.SequenceEqual(choices))return devices;
            ClearPhrases();
            phraseLeases.Add(Lease(Path.Combine(shared,"phrase-share-v1"),SHA256.HashData(Snapshot(DeviceFile,2048)!)));
            File.Delete(Path.Combine(local,"phrase-remote-v1.enabled"));
            for(char c='a';c<='z';c++)
            {
                var path=Path.Combine(local,$"phrase-remote-v1-{c}.tsv");
                if(!grouped.TryGetValue(c,out var rows)){File.Delete(path);continue;}
                var text=new StringBuilder(Header);
                foreach(int i in rows)text.Append($"phr_v1\t{Row(i)}\t2\t0\t0\n");
                phraseLeases.Add(Lease(path,Encoding.UTF8.GetBytes(text.ToString())));
            }
            guard();
            phraseLeases.Add(Lease(Path.Combine(local,"phrase-remote-v1.enabled"),"SUPERASSIST-PHRASE-1\n"u8.ToArray()));
            publication=Environment.TickCount64;
            publishedChoices=choices;
        }
        return devices;
    }
}
