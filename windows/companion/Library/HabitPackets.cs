using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SuperAssist;

// The two Android v1 wire protocols contain numeric projections only. Never
// serialize an editor buffer, the native file, local timestamps or peer data.
internal static class HabitPackets
{
    internal const string Keys="Habits-v1", Phrases="Phrases-v1";
    internal const string Header="SUPERASSIST-HABIT-1\n";
    private const string Table="692a6a80f76e1f8bdc6ad5704104704b56094091b446a06d464ba1df9515c4a7";
    internal static bool ValidId(string id)=>id.Length==32&&id.All(char.IsAsciiHexDigitLower);
    internal static void Check(bool condition)
    {
        if(!condition)throw new InvalidDataException("学习偏好格式或账号不符，已停止本次同步。");
    }
    // Intersection of safe_learning.h and Android HabitFormat. Mobile-only
    // vowels, keypad keys and adjacent-word counts are never projected on PC.
    private static bool Safe(char c,char word)=>(c switch
    {
        'b'=>"不便别办包北半变吧帮并把本杯板步比班白百般表被边部",
        'c'=>"从出初吃场城处存层差常才春村次此程穿窗茶菜词车错长",
        'd'=>"东但到动单多大定对带底店当得懂掉段点的第等答读都队",
        'f'=>"凡分副反发复富封峰幅房放方服法福粉翻费返附非风飞饭",
        'g'=>"个光公共关刚古各告国够工感改更果根格歌给该贵跟过高",
        'h'=>"会候华合后和喝回好寒很忽惠或换横欢河活海画红花还黑",
        'j'=>"久交今件价几加及叫家将就局接教经节见觉解记近进间际",
        'k'=>"况刻口可困块客宽库康开快控款看矿科空考肯苦课跨酷靠",
        'l'=>"两乐了亮六冷另啦来林楼流理留离类绿老聊蓝路轮连里领",
        'm'=>"么买们吗呒呣嘸忙慢明木末梦每毛没满猫眉秒米美门面马",
        'n'=>"你内农南呢哪唔嗯奶宁年弄念拿暖泥牛耐能脑诺那闹难鸟",
        'p'=>"偏品坪平怕批拍拼排旁普朋泡派漂皮盆盘票篇胖苹评跑配",
        'q'=>"七且企全其前区去取圈巧曲期桥气求清确秋缺请起轻青齐",
        'r'=>"人仁仍任入如容染柔润热然燃瑞绕若荣融认让软",
        's'=>"三上书事什使十四始实少山市所收数时是水生算设试说送",
        't'=>"他停台同听图堂天太头套她它挺推提条特甜调谈跳通铁题",
        'w'=>"万为五位午味围外完屋往忘我文无晚望未温物玩碗稳维问",
        'x'=>"下习些修像先写向型学小想新星现笑系西许谢选雪需鞋项",
        'y'=>"一与也于云以元原又右因已应意月有样用眼英要越运远鱼",
        'z'=>"中主做再准只周在坐字怎总找早最正真着种自走转这重长",
        _=>""
    }).Contains(word);

    private static class Vocabulary
    {
        internal static readonly string[] Rows;
        internal static readonly Dictionary<string,int> Ids;
        static Vocabulary()
        {
            using var stream=typeof(HabitPackets).Assembly.GetManifestResourceStream("SuperAssist.PhrasesV1")
                ?? throw new InvalidDataException();
            using var buffer=new MemoryStream();
            stream.CopyTo(buffer);
            byte[] bytes=buffer.ToArray();
            Check(Convert.ToHexStringLower(SHA256.HashData(bytes))==Table);
            Rows=Encoding.UTF8.GetString(bytes).TrimEnd('\n').Split('\n');
            Check(Rows.Length==4808);
            Ids=Enumerable.Range(0,Rows.Length).ToDictionary(i=>Rows[i],StringComparer.Ordinal);
        }
    }
    internal static string Row(int id)=>Vocabulary.Rows[id];
    internal static string Code(int id)=>Row(id).Split('\t')[0];
    private static IEnumerable<string[]> NativeRows(byte[]? data,string schema,int limit)
    {
        if(data==null)yield break;
        string text=new UTF8Encoding(false,true).GetString(data);
        Check(text.StartsWith(Header,StringComparison.Ordinal)&&text.EndsWith('\n'));
        string? previous=null;
        foreach(string line in text[Header.Length..].Split('\n').SkipLast(1))
        {
            string[] row=line.Split('\t');
            Check(--limit>=0&&row.Length==6&&row[0]==schema&&row[5]=="0"&&
                row[3].All(char.IsAsciiDigit)&&row[4].All(char.IsAsciiDigit)&&
                ulong.TryParse(row[3],out var count)&&count>0&&long.TryParse(row[4],out _));
            string item=row[1]+"\t"+row[2];
            Check(previous==null||string.CompareOrdinal(previous,item)<0);
            previous=item;
            yield return row;
        }
    }
    internal static Dictionary<(char Code,char Word),int> LocalKeys(byte[]? data)
    {
        Dictionary<(char,char),int> keys=[];
        foreach(var r in NativeRows(data,"superassist_pinyin_5",512))
        {
            Check(r[1].Length==1&&r[2].Length>0);
            char c=r[1][0],w=r[2][0];
            if(r[2].Length==1&&Safe(c,w))keys.Add((c,w),(int)Math.Min(1_000_000ul,ulong.Parse(r[3])));
        }
        return keys;
    }
    internal static void LocalPhrases(Dictionary<string,int> stable,char shard,byte[]? data)
    {
        HashSet<(string,string)> unique=[];
        foreach(var r in NativeRows(data,"phr_v1",1000))
        {
            Check(r[1].Length>1&&r[1][0]==shard&&r[3] is "1" or "2"&&r[4]=="0"&&unique.Add((r[1],r[3])));
            // Other native-only candidates are never exported.
            if(r[3]=="2"&&Vocabulary.Ids.TryGetValue(r[1]+"\t"+r[2],out var id))stable[r[1]]=id;
        }
    }
    private static JsonElement Parse(string owner,byte[] bytes)
    {
        Check(ValidId(owner)&&bytes.Length is >0 and <=262144);
        var doc=JsonSerializer.Deserialize<JsonElement>(bytes,new JsonSerializerOptions{MaxDepth=3});
        Check(doc.EnumerateObject().Count()==4&&doc.GetProperty("v").GetInt32()==1&&doc.GetProperty("id").GetString()==owner);
        return doc;
    }
    internal static Dictionary<(char Code,char Word),int> ReadKeys(string owner,byte[] data,bool self)
    {
        var doc=Parse(owner,data);
        Dictionary<(char,char),int> counts=[];
        var keys=doc.GetProperty("keys");
        var pairs=doc.GetProperty("pairs");
        Check(keys.GetArrayLength()<=2048&&pairs.GetArrayLength()<=2048&&(!self||pairs.GetArrayLength()==0));
        foreach(var r in keys.EnumerateArray())
        {
            Check(r.GetArrayLength()==3);
            int code=r[0].GetInt32(),word=r[1].GetInt32(),n=r[2].GetInt32();
            Check(code is >=0 and <=127&&word is >=0 and <=65535&&n is >=1 and <=1_000_000);
            if(!Safe((char)code,(char)word)){Check(!self);continue;}
            Check(counts.TryAdd(((char)code,(char)word),n));
        }
        foreach(var r in pairs.EnumerateArray())
            Check(r.GetArrayLength()==3&&r[0].GetInt32() is >=0 and <436&&r[1].GetInt32() is >=0 and <436&&r[2].GetInt32() is >=2 and <=1_000_000);
        return counts;
    }
    internal static byte[] EncodeKeys(string owner,Dictionary<(char Code,char Word),int> votes)
    {
        Check(ValidId(owner)&&votes.All(v=>Safe(v.Key.Code,v.Key.Word)&&v.Value is >=1 and <=1_000_000));
        var keys=votes.OrderBy(p=>p.Key).Select(p=>new int[]{p.Key.Code,p.Key.Word,p.Value});
        return JsonSerializer.SerializeToUtf8Bytes(new{v=1,id=owner,keys,pairs=Array.Empty<int[]>()});
    }
    internal static byte[] Project(Dictionary<(char Code,char Word),int> peers)
    {
        var result=new StringBuilder(Header);
        foreach(var (key,n) in peers.OrderBy(p=>p.Key))
            result.Append($"superassist_pinyin_5\t{key.Code}\t{key.Word}\t{n}\t0\t0\n");
        return Encoding.UTF8.GetBytes(result.ToString());
    }
    internal static byte[] EncodePhrases(string owner,IEnumerable<int> choices)
    {
        var ids=choices.Order().ToArray();
        Check(ValidId(owner)&&ids.Length<=4719&&ids.All(i=>i>=0&&i<Vocabulary.Rows.Length)&&ids.Select(Code).Distinct().Count()==ids.Length);
        return JsonSerializer.SerializeToUtf8Bytes(new{v=1,id=owner,table=Table,choices=ids});
    }
    internal static int[] ReadPhrases(string owner,byte[] bytes)
    {
        Check(bytes.Length<=32768);
        var json=Parse(owner,bytes);
        var ids=json.GetProperty("choices").EnumerateArray().Select(v=>v.GetInt32()).ToArray();
        Check(EncodePhrases(owner,ids).SequenceEqual(bytes));
        return ids;
    }
}
