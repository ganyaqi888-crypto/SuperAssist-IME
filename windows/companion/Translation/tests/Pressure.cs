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
    await VoicePreviewTests.Run();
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

    foreach(var n in Enumerable.Range(1,1000))
    {
        var source = $"最早周一发货，{n}美元，{n+1}欧元，型号K-{n}。";
        var valid = $"Ship on Monday at the earliest, USD {n}, EUR {n+1}, model K-{n}.";
        Require(DraftReview.Check(source, valid).Length==0,"date and currency");
        foreach(var risk in new[] {valid.Replace("earliest","latest"), valid.Replace("Monday","Friday"),
            valid.Replace("USD","GBP").Replace("EUR","USD").Replace("GBP","EUR"), valid.Replace("K-","X-")})
            Require(DraftReview.Check(source,risk).Length>0,"date or model changed");
    }
    Console.WriteLine("5000 deadline, weekday, currency order and model checks OK");
    var profile=new AssistantProfile("https://example.invalid/chat/completions","demo","synthetic");
    var stub=new MockService();
    using var http=new HttpClient(stub);
    foreach(var endpoint in new[]{"http://example.invalid","https://user:pass@example.invalid", "https://example.invalid/path?key=invalid"})
    {
        try { await DraftTranslator.Assist(profile with { Endpoint=endpoint },"test",0,Language.Detect,Language.AutoTarget,default,http); throw new Exception("bad URI accepted"); }
        catch(InvalidDataException){}
    }
    Require(stub.Count==0,"endpoint validation");
    Require(Language.All.Count>=40 && Language.All.Select(x=>x.Code).Distinct().Count()==Language.All.Count,"AI language catalog");
    Console.WriteLine($"Language catalog: {Language.All.Count}");
    var french = Language.All.Single(x=>x.Code=="fr");
    try { Language.OfflineDirection(Language.Chinese, french, "测试"); throw new Exception("invalid offline pair"); }
    catch (InvalidDataException) {}
    stub.Replies.Enqueue("请确认报价"); stub.Replies.Enqueue("Veuillez confirmer le devis."); stub.Replies.Enqueue("OK");
    var reply = await DraftTranslator.Assist(profile,"请确任报价",0,Language.Detect,french,default,http);
    Require(reply.Text=="Veuillez confirmer le devis." && reply.Corrected=="请确认报价" && reply.Warning.Length==0,"AI parse");
    Require(stub.Count==3 && stub.Payloads[1]=="请确认报价" && stub.Prompts[1].Contains("(fr)"),"correct then translate then verify");
    stub.Replies.Enqueue("含税100美元");
    try {await DraftTranslator.Assist(profile,"不含税100美元",0,Language.Detect,Language.AutoTarget,default,http);throw new Exception("dangerous correction");}
    catch(InvalidDataException){}
    Require(stub.Count==4,"blocked correction should stop further calls");
    stub.Replies.Enqueue("请确认报价"); stub.Replies.Enqueue("CHECK");
    Require((await DraftTranslator.Assist(profile,"Please confirm.",0,Language.English,Language.Chinese,default,http)).Warning.Length>0,"AI veto");
    stub.Replies.Enqueue("不含运费"); stub.Replies.Enqueue("Includes shipping.");
    Require((await DraftTranslator.Assist(profile,"不含运费",0,Language.Detect,Language.AutoTarget,default,http)).Warning.Length>0,"local veto");
    using (var aborted = new CancellationTokenSource())
    {
        aborted.Cancel();
        try {await DraftTranslator.Assist(profile,"不会发送",0,Language.Detect,french,aborted.Token,http);throw new Exception("cancel not honored");}
        catch(OperationCanceledException){}
        Require(stub.Count==8,"no request after cancel");
    }
    stub.Replies.Enqueue("brouillon"); stub.Replies.Enqueue("OK");
    var preset = new AssistantProfile(AssistantProfile.DeepSeek, AssistantProfile.DefaultModel, "synthetic");
    Require((await DraftTranslator.Assist(preset,"draft",0,Language.English,french,default,http)).Warning.Length==0 &&
        stub.FastModeRequests==2, "preset and response parsing");
    stub.Replies.Enqueue("<think>test</think>draft");
    try {await DraftTranslator.Assist(profile,"草稿",0,Language.Detect,Language.AutoTarget,default,http);throw new Exception("inline thinking");}
    catch(InvalidDataException){}
    using(var review=new DictationReview())
    {
        var voiceStub=new MockService();
        using var voiceHttp=new HttpClient(voiceStub);
        const string spoken="请确任报价\r\n不含运费100美元";
        var formatted=DictationReview.Format(spoken);
        Require(formatted=="请确任报价，不含运费100美元","sentence boundary");
        Require((await DictationReview.Finish(spoken,review.Current,default,client:voiceHttp)).Text==formatted,"offline");
        review.Allow(profile);
        var expired=review.Current;
        review.Release();
        await DictationReview.Finish(spoken,expired,default,client:voiceHttp);
        Require(voiceStub.Count==0,"no request without consent");
        review.Allow(profile);
        foreach(var response in new[]{"请确认报价，不含运费100美元。","请确认报价，含运费100美元","请确认报价，不含运费200美元","请确认报价，不含运费100欧元","请确认报价，不含运费100美元，明天送到"})
        {
            voiceStub.Replies.Enqueue(response);
            var got=await DictationReview.Finish(spoken,review.Current,default,client:voiceHttp);
            Require(got.Text==(response.EndsWith("。")?response:formatted),"speech correction guard");
        }
        Require(voiceStub.Count==5&&voiceStub.Payloads.All(p=>p==formatted),"one request per complete recording");
        var longText=string.Concat(Enumerable.Repeat("请确认报价。",2100));
        Require((await DictationReview.Finish(longText,review.Current,default,client:voiceHttp)).Text==longText&&voiceStub.Count==5,"no truncation");
        Console.WriteLine("Dictation consent, full text, correction and fallback OK");
    }
    stub.Replies.Enqueue("草稿");
    stub.Reason="length";
    try {await DraftTranslator.Assist(profile,"草稿",0,Language.Detect,Language.AutoTarget,default,http);throw new Exception("truncated AI result");}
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
    public int Count, FastModeRequests;
    public Queue<string> Replies = new();
    public List<string> Payloads = new(), Prompts = new();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        Count++;
        if (request.Headers.Authorization?.Scheme!="Bearer") throw new Exception("missing mock auth");
        using var document = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancel));
        if (document.RootElement.TryGetProperty("thinking", out var thinking) && thinking.GetProperty("type").GetString()=="disabled") FastModeRequests++;
        var messages = document.RootElement.GetProperty("messages");
        Prompts.Add(messages[0].GetProperty("content").GetString()!);
        Payloads.Add(messages[1].GetProperty("content").GetString()!);
        var json = new { choices = new[]{ new { message = new { content = Replies.Dequeue(), reasoning_content = "ignored" }, finish_reason = Reason } } };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content=new StringContent(System.Text.Json.JsonSerializer.Serialize(json),Encoding.UTF8,"application/json")
        };
    }
}
