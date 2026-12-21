using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SuperAssist;
using static SuperAssist.HabitPackets;

internal sealed partial class BaiduTests
{
    private async Task CheckHabits(string tmp,BaiduAccess account,BaiduLibrary cloud)
    {
        // Match native TSF read sharing, including FILE_SHARE_DELETE.
        static string Read(string path)
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            using var reader=new StreamReader(stream);
            return reader.ReadToEnd();
        }
        string root=Path.Combine(tmp,"habittest");
        string local=Path.Combine(root,"SuperAssist-Native","confirmed-habits");
        string shared=Path.Combine(root,"SuperAssist-Native","shared-habits-v1");
        string legacy=Path.Combine(root,"CyIME-Native","shared-habits-v1");
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(legacy);
        const string me="11111111111111111111111111111111";
        const string a="22222222222222222222222222222222";
        const string b="33333333333333333333333333333333";
        string singles=BaiduAccess.Root+Keys+"/",phrases=BaiduAccess.Root+Phrases+"/";
        string projected=Path.Combine(local,"cloud.tsv"),marker=Path.Combine(local,"phrase-remote-v1.enabled");
        string proof=Path.Combine(root,"SuperAssist-Windows","SuperAssistLibrary","baidu-session.sha256");
        string localKeys=Path.Combine(local,"habits.tsv");
        string oldDevice=Path.Combine(legacy,"device.json");
        string old=JsonSerializer.Serialize(new{Owner=Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes("CyIME-Habits-v1/"+account.AccountId))),Id=me});
        File.WriteAllText(oldDevice,old);
        void Peer(string path,byte[] data){ids.Add(path);files.Add(path,data);}
        Peer(singles+a+".json",JsonSerializer.SerializeToUtf8Bytes(new{v=1,id=a,keys=new[]{
            new[]{100,30340,7},new[]{51,30340,4},new[]{97,21834,99}},pairs=new[]{new[]{0,7,3}}}));
        Peer(singles+b+".json",EncodeKeys(b,new(){[('d','的')]=4,[('w','我')]=3}));
        Peer(singles+me+".json",EncodeKeys(me,new(){[('d','的')]=5}));
        Peer(phrases+a+".json",EncodePhrases(a,[0,105]));
        Peer(phrases+b+".json",EncodePhrases(b,[0,106]));
        const string first=Header+"superassist_pinyin_5\td\t的\t2\t123456789\t0\nsuperassist_pinyin_5\tz\t罕\t91\t41\t0\n";
        File.WriteAllText(localKeys,first);
        string shard=Path.Combine(local,"phrase-extra-v1-a.tsv");
        File.WriteAllText(shard,Header+"phr_v1\tanjian\t按键\t2\t0\t0\nphr_v1\tanniu\t按钮\t1\t0\t0\n");
        using(var h=new HabitSession(root,account))
        {
            Task<string> Sync(bool extra=false)=>h.SyncAsync(cloud,account,extra,CancellationToken.None);
            int count=uploads;
            await Sync();
            Assert(!File.Exists(marker)&&!files.ContainsKey(phrases+me+".json")&&count==uploads);
            string expected=Header+"superassist_pinyin_5\td\t的\t11\t0\t0\nsuperassist_pinyin_5\tw\t我\t3\t0\t0\n";
            Assert(Read(projected)==expected&&new FileInfo(proof).Length==32);
            File.WriteAllText(localKeys,first.Replace("2\t123456789","6\t123456789"));
            await Sync(true);
            Assert(Encoding.ASCII.GetString(files[singles+me+".json"])==
                "{\"v\":1,\"id\":\""+me+"\",\"keys\":[[100,30340,6]],\"pairs\":[]}");
            Assert(files[phrases+me+".json"].SequenceEqual(EncodePhrases(me,[1])));
            Assert(Read(Path.Combine(local,"phrase-remote-v1-a.tsv"))==Header+"phr_v1\taj\t按键\t2\t0\t0\n");
            Assert(!File.Exists(Path.Combine(local,"phrase-remote-v1-b.tsv"))&&File.Exists(marker));
            count=uploads;
            var last=File.GetLastWriteTimeUtc(marker);
            for(int i=0;i<50;i++)await Sync(true);
            Assert(last==File.GetLastWriteTimeUtc(marker));
            Assert(uploads==count&&Read(projected)==expected);
            h.StopPhrases();
            Assert(!File.Exists(marker)&&File.Exists(projected));
            File.Delete(shard);
            File.Delete(localKeys);
            await Sync(true);
            Assert(uploads==count);
            files[phrases+a+".json"]=EncodePhrases(b,[0]);
            Assert((await Sync(true)).Contains("暂停")&&!File.Exists(marker)&&Read(projected)==expected);
            files[singles+a+".json"]=EncodeKeys(b,new());
            await MustReject(()=>Sync());
            Assert(!File.Exists(projected)&&uploads==count);
            files[singles+a+".json"]=EncodeKeys(a,new());
            await Sync();
            Assert(File.Exists(projected));
            BaiduAccess.Deactivate();
            await MustReject(()=>Sync());
            account.Activate();
            await Sync();
        }
        Assert(!File.Exists(projected)&&!File.Exists(proof)&&!File.Exists(marker));
        File.WriteAllText(Path.Combine(shared,"device.json"),JsonSerializer.Serialize(new{Owner=new string('0',64),Id=me}));
        using(var h=new HabitSession(root,account))
            await MustReject(()=>h.SyncAsync(cloud,account,false,CancellationToken.None));
        Assert(File.ReadAllText(oldDevice)==old);
        for(int i=0;i<10000;i++)
        {
            Assert(ReadPhrases(a,EncodePhrases(a,[0,1,2,4807])).Length==4);
            Assert(ReadKeys(b,EncodeKeys(b,new(){[('d','的')]=i+1}),false)[('d','的')]==i+1);
        }
        Console.WriteLine("PASS Android v1 habits: 50 repeat syncs, 10000 packet rounds, scope, conflict, owner recovery, account guards, revoke, no peer echo.");
    }
}
