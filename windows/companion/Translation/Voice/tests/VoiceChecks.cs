using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.Wave;
using SuperAssist;

// No device enumeration, microphone, remote service, user files or visible windows.
internal static class VoiceChecks
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    static IEnumerable<T> Children<T>(DependencyObject parent)
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if (child is T value) yield return value;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }

    static void Panels()
    {
        var app = new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("Studio.xaml",UriKind.Relative) });
        using var panel = new VoicePanel { FontSize=14, FontFamily=new FontFamily("Microsoft YaHei UI") };
        foreach (bool configured in new[]{false,true})
        {
            panel.SetProfile(configured ? new AssistantProfile("https://example.invalid/v1","test","demo") : null);
            foreach (var state in new[]{"empty","loading","error","data"})
            foreach (var size in new[]{new Size(368,258),new Size(440,380),new Size(858,640)})
            {
                panel.PreviewState(state);
                panel.Measure(size);
                panel.Arrange(new Rect(size));
                panel.UpdateLayout();
                Check(!Children<ProgressBar>(panel).Any(),"unexpected progress bar");
                var fields=Children<TextBox>(panel).Where(x=>x.AcceptsReturn).ToArray();
                Check(fields.Length==2 && fields.All(x=>x.ActualHeight>=32 && x.ActualWidth>=300),"text area too small");
                double y=fields[1].TranslatePoint(new Point(),panel).Y;
                Check(fields[1].IsReadOnly && y>=fields[0].TranslatePoint(new Point(),panel).Y+fields[0].ActualHeight
                    && y+fields[1].ActualHeight<=size.Height,"translation placement");
                Check(fields.All(x=>(x.Text.Length>0)==(state is "data" or "loading")),"stale text");
                foreach (var control in Children<Button>(panel).Cast<FrameworkElement>().Concat(Children<CheckBox>(panel))
                    .Where(x=>x.Visibility==Visibility.Visible && x.ActualWidth>0))
                {
                    var p=control.TranslatePoint(new Point(),panel);
                    Check(p.X>=-1 && p.Y>=-1 && p.X+control.ActualWidth<=size.Width+1 &&
                        p.Y+control.ActualHeight<=size.Height+1,"control clipped");
                }
                Check(Children<CheckBox>(panel).All(c=>c.IsChecked!=true),"privacy defaults");
            }
        }
        Console.WriteLine("24 headless panel layouts passed");
    }

    static void EditedText(string models)
    {
        using var panel=new VoicePanel(models);
        panel.Measure(new Size(368,258));
        panel.Arrange(new Rect(0,0,368,258));
        panel.UpdateLayout();
        var boxes=Children<TextBox>(panel).Where(b=>b.AcceptsReturn).ToArray();
        var source=boxes.Single(b=>!b.IsReadOnly);
        var output=boxes.Single(b=>b.IsReadOnly);
        var frame=new DispatcherFrame();
        Exception? failed=null;
        panel.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                for (int i=0;i<100;i++) source.Text="被替换的草稿"+i;
                source.Text="Please confirm the order quantity.";
                for (int i=0;i<400 && output.Text.Length==0;i++) await Task.Delay(50);
                Check(output.Text.Contains("订单"),"edited translation");
                source.Text="请确认订单";
                source.Clear();
                await Task.Delay(600);
                Check(output.Text=="","stale edit");
                panel.Append("你好，请问你需要什么产品？");
                for (int i=0;i<400 && output.Text.Length==0;i++) await Task.Delay(50);
                Check(output.Text.Contains("Hello",StringComparison.OrdinalIgnoreCase),"appended draft");
                Console.WriteLine("Real OPUS offline edits, stale cancellation, clear and inline draft passed");
            }
            catch (Exception e) { failed=e; }
            finally { frame.Continue=false; }
        });
        Dispatcher.PushFrame(frame);
        if (failed!=null) throw failed;
    }

    static void PunctuationAndAudio()
    {
        Check(VoicePunctuation.Format("可以发货吗",true)=="可以发货吗？","question");
        Check(VoicePunctuation.Format("请确认金额然后发货",false)=="请确认金额，然后发货","preview");
        Check(VoicePunctuation.Format("Can you ship K-1 at $12.30",true)=="Can you ship K-1 at $12.30?","English");
        Check(VoicePunctuation.Format("价格不含运费。",true)=="价格不含运费。","preserve");
        var speakers=new VoiceSpeakers();
        var signal=new float[24000];
        Check(speakers.Identify(signal)==null,"silence");
        for (int round=0;round<100;round++)
        {
            for (int i=0;i<signal.Length;i++)
                signal[i]=(float)Math.Sin(2*Math.PI*i*(round%2==0?120:220)/16000)*0.3f;
            Check(speakers.Identify(signal)==1+round%2,"speaker grouping");
        }
        var root=Directory.CreateTempSubdirectory("VoiceChecks-");
        try
        {
            using var archive=new VoiceArchive(root.FullName,1);
            Check(!Directory.Exists(archive.Folder),"premature file creation");
            var pcm=new byte[16000*5];
            new Random(314).NextBytes(pcm);
            var samples=LocalDictation.ConvertPcm(pcm,pcm.Length);
            archive.Audio(samples);
            archive.Line(false,16000L*25*3600,"原文");
            archive.Line(true,16000L*25*3600,"Translation");
            archive.Dispose();
            Check(!archive.Failed,"archive failure");
            int offset=0;
            var paths=Directory.GetFiles(archive.Folder,"*.wav").Order().ToArray();
            Check(paths.Length==3,"part count");
            foreach (var file in paths)
            {
                using var wav=new WaveFileReader(file);
                Check(wav.Length==Math.Min(32000,pcm.Length-offset),"header");
                var data=new byte[wav.Length];
                wav.ReadExactly(data);
                Check(pcm.AsSpan(offset,data.Length).SequenceEqual(data),"PCM mismatch");
                offset+=data.Length;
            }
            Check(offset==pcm.Length,"missing tail");
            var script=Path.Combine(archive.Folder,"原文.txt");
            Check(File.ReadAllText(script).StartsWith("[25:00:00] 原文"),"clock wrap");
            using var broken=new VoiceArchive(script);
            broken.Audio(samples);
            Check(broken.Failed,"unwritable folder");
        }
        finally { root.Delete(true); }
        Console.WriteLine("Punctuation, speaker groups, PCM rotation, timestamps and storage failure passed");
    }

    static async Task QueuePressure()
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls=0;
        await using var session = new VoiceSession(async (s,token) =>
        {
            if (++calls==1) { entered.SetResult(); await release.Task.WaitAsync(token); }
            if (s=="失败。") throw new IOException();
            return "EN "+s;
        }, false, null, default);
        session.Preview("迟到的草稿");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (int i=0;i<10000;i++) session.Preview($"预览{i}");
        session.Commit("失败",default);
        for (int i=0;i<100;i++) session.Commit($"内容{i}",default);
        release.SetResult();
        await session.Finish().WaitAsync(TimeSpan.FromSeconds(10));
        var result=session.Result();
        Check(calls==33 && result.Missing && !result.Translation.Contains("草稿") &&
            result.Translation.Contains("翻译失败") && result.Translation.Contains("略过 69 段"),"backlog");
        Check(result.Text.Split('\n').Length==101 && result.Text.EndsWith("内容99。"),"lost transcript");

        using var cancel=new CancellationTokenSource();
        var pending=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var stopped=new VoiceSession(async (s,c) =>
        {
            pending.SetResult();
            await Task.Delay(Timeout.Infinite,c);
            return "late";
        },false,null,cancel.Token);
        stopped.Preview("取消");
        await pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        await stopped.Finish().WaitAsync(TimeSpan.FromSeconds(5));
        Check(stopped.Result().Translation=="","late cancellation");
        Console.WriteLine("10,000 previews, final priority, overload, translation failure and cancellation passed");
    }

    static async Task SimulatedDay()
    {
        const int count=57600;
        var watch=Stopwatch.StartNew();
        var block=new float[24000];
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var finished=new SemaphoreSlim(0);
        await using var session=new VoiceSession((s,c) =>
        {
            finished.Release();
            return Task.FromResult(s);
        },false,null,timeout.Token);
        int largest=0;
        for (int i=0;i<count;i++)
        {
            session.Audio(block);
            session.Commit($"请核对订单号{i}",block);
            if ((i+1)%16==0)
            {
                for(int j=0;j<16;j++) await finished.WaitAsync(timeout.Token);
                if (session.Changed() is {} view) largest=Math.Max(largest,view.Text.Length);
            }
        }
        await session.Finish();
        var result=session.Result();
        Check(!result.Missing && result.Text==result.Translation && largest<=2049,"snapshot or translation order");
        var lines=result.Text.Split(Environment.NewLine);
        Check(lines.Length==count && lines.Select((s,i)=>s==$"请核对订单号{i}。").All(x=>x),"missing or reordered segment");
        Console.WriteLine($"Simulated 24h, {count} segments, {result.Text.Length} chars, tail <= {largest}, {watch.ElapsedMilliseconds} ms (mock translation)");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Panels();
            PunctuationAndAudio();
            QueuePressure().GetAwaiter().GetResult();
            SimulatedDay().GetAwaiter().GetResult();
            if (args.Length>0) EditedText(args[0]);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
