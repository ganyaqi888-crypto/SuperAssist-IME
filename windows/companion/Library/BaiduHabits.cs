using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static SuperAssist.HabitPackets;

namespace SuperAssist;

internal sealed partial class BaiduLibrary
{
    // A separate client instance is used for preference exchanges. Only the
    // bound device may replace an existing snapshot. Library objects remain
    // create-only, including when the contents of the two folders overlap.
    internal async Task<int> ExchangeHabits(string owner,bool phrases,
        Func<string,byte[],bool> absorb,Func<byte[]> outgoing,Action guard,CancellationToken ct)
    {
        Check(ValidId(owner));
        string folder=phrases?Phrases:Keys;
        guard();
        var entries=await List(folder,ct,true);
        int peers=0;
        byte[]? previous=null;
        foreach(var (name,item) in entries)
        {
            if(!name.EndsWith(".json",StringComparison.Ordinal)||!ValidId(name[..^5]))continue;
            var id=name[..^5];
            if(id!=owner)Check(++peers<64);
            Check(item.Size>0&&item.Size<=(phrases?32768:262144));
            guard();
            using var response=await Download(item,ct);
            var bytes=await LibraryDav.ReadBounded(response,(int)item.Size,ct);
            guard();
            Check(bytes.Length==item.Size&&absorb(id,bytes));
            if(id==owner)previous=bytes;
        }
        guard();
        byte[] body=outgoing();
        // Refuse noncanonical payloads even if a future caller builds a
        // malformed snapshot or supplies additional metadata.
        if(phrases)ReadPhrases(owner,body);
        else Check(EncodeKeys(owner,ReadKeys(owner,body,true)).SequenceEqual(body));
        if(previous==null||!body.SequenceEqual(previous))
        {
            using var input=new MemoryStream(body);
            guard();
            await Put(folder,owner+".json",input,ct,true,previous!=null);
            guard();
        }
        return peers;
    }
}
