using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SuperAssist;

static void Require(bool ok, string test)
{
    if (!ok) throw new InvalidDataException(test);
}
// Report a failed check to the runner, without a Windows unhandled-exception dialog.
try
{
    var watch=Stopwatch.StartNew();
    int cases=0;
    foreach(var count in Enumerable.Range(1,1000))
    {
        var cn=$"这份报价不含运费，单价{count}美元。";
        var en=$"The quote does not include shipping. The unit price is USD {count}.";
        foreach(var (text, flag) in new (string,bool)[] {
            (en, false), (en.Replace("does not include", "includes"),true), (en.Replace("USD","EUR"),true),
            (en.Replace("shipping", "tax"), true), (en.Replace("does not include","excludes"),false),
            (en.Replace(count.ToString(), (count+1).ToString()),true) })
        {
            Require((DraftReview.Check(cn,text).Length!=0)==flag, "Chinese guard");
            Require((DraftReview.Check(text,cn).Length!=0)==flag, "English guard");
            cases+=2;
        }
    }
    Console.WriteLine($"Business guard {cases} synthetic assertions OK in {watch.ElapsedMilliseconds}ms");
    Require(DraftReview.Check("价格含税，不含运费。", "The price includes shipping, not tax.").Length>0,"negation scope");
    Require(DraftReview.Check("最少100件","At most 100 units").Length>0,"quantity");
    Require(DraftReview.Check("至少100件","At most 100 units").Length>0,"bound");
    Require(DraftReview.Check("订金20%，余款80%。", "20% deposit and 90% balance").Length>0,"percent");
    Require(!DraftTranslator.ToEnglish("Could you send me a copy of 报价单?",TranslationMode.Auto),"English");
    var sample=string.Concat(Enumerable.Repeat("新客户，等待回复。👩🏼‍💻\r\n",1000));
    Require(string.Concat(DraftTranslator.Segments(sample).Select(x=>x.Text))==sample,"lossless segmentation");

    var profile=new AssistantProfile("https://example.invalid/chat/completions","demo","synthetic");
    var stub=new MockService();
    using var http=new HttpClient(stub);
    foreach(var endpoint in new[]{"http://example.invalid","https://user:pass@example.invalid", "https://example.invalid/path?key=invalid"})
    {
        try { await DraftTranslator.Assist(profile with { Endpoint=endpoint },"test",0,TranslationMode.Auto,default,http); throw new Exception("bad URI accepted"); }
        catch(InvalidDataException){}
    }
    Require(stub.Count==0,"endpoint validation");
    Require(await DraftTranslator.Assist(profile,"草稿",0,TranslationMode.Auto,default,http)=="draft","AI parse");
    stub.Reason="length";
    try {await DraftTranslator.Assist(profile,"草稿",0,TranslationMode.Auto,default,http);throw new Exception("truncated AI result");}
    catch(InvalidDataException){}
    Console.WriteLine("Direction, segmentation, API validation and synthetic service OK");
    if(args.Length==0) return;
    if (args.Contains("--panels"))
    {
        PanelCheck.Run(args[0]);
        return;
    }
    if (args.Contains("--ocr"))
    {
        PicturePressure.Run(args[0]);
        return;
    }
    if (args.Contains("--audio"))
    {
        await AudioPressure.Run(args[0]);
        return;
    }
    using var worker=new DraftTranslator(args[0]);
    var measures=new List<long>();
    foreach(var (s,term) in new[] {
        ("你好，请问你需要什么产品？","Hello"),
        ("这份报价不含运费，最早周五发货。","not"),
        ("Please confirm the order quantity.", "确认"),
        ("The price does not include shipping.", "不") })
    {
        watch.Restart();
        var preview=await worker.Offline(s,TranslationMode.Auto,default);
        Console.WriteLine($"{preview} ({watch.ElapsedMilliseconds}ms)");
        Require(preview.Contains(term,StringComparison.OrdinalIgnoreCase),"native model output changed");
    }
    var original="请确认一下订单信息。👋\r\n请确认一下订单信息。";
    var converted=await worker.Offline(original,TranslationMode.Auto,default);
    Require(converted.Contains("👋\r\n"),"emoji and newlines");
    var requests=new List<Task<string>>();
    using(var cancel=new CancellationTokenSource())
    {
        for(int i=0;i<500;i++)requests.Add(worker.Offline("请确认订单金额。",TranslationMode.Auto,cancel.Token));
        cancel.Cancel();
        try {await Task.WhenAll(requests);} catch(OperationCanceledException) {}
        Require(requests.All(t=>t.IsCanceled),"expired work");
    }
    Console.WriteLine("500 stale translations cancelled");
    watch.Restart();
    var tasks=Enumerable.Range(0,5).Select(async i=>{
        for (var j=0;j<6;j++)
        {
            var start=Stopwatch.StartNew();
            var en=((i+j)%2==0);
            var result=await worker.Offline(en?"请确认一下订单信息。":"Please confirm the order quantity.",TranslationMode.Auto,default);
            lock(measures) measures.Add(start.ElapsedMilliseconds);
            Require(result.Contains(en?"order":"订单"),"wrong-direction result");
        }
    });
    await Task.WhenAll(tasks);
    measures.Sort();
    Console.WriteLine($"30 real ONNX requests over 5 callers, {watch.ElapsedMilliseconds}ms elapsed. With queue median {measures[15]}ms, max {measures.Last()}ms. Peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB");
}
catch(Exception failure)
{
    Console.Error.WriteLine($"Test failed ({failure.GetType().Name}, 0x{failure.HResult:X8}): {failure.Message}");
    Environment.ExitCode=1;
}

sealed class MockService : HttpMessageHandler
{
    public string Reason="stop";
    public int Count;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        Count++;
        if (request.Headers.Authorization?.Scheme!="Bearer") throw new Exception("missing mock auth");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content=new StringContent("{\"choices\":[{\"message\":{\"content\":\"draft\"},\"finish_reason\":\""+Reason+"\"}]}",Encoding.UTF8,"application/json")
        });
    }
}
