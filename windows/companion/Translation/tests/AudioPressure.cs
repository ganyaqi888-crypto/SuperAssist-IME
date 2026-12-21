using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;
using SuperAssist;

// Synthetic SAPI output goes into a memory stream, never through the speaker or microphone.
internal static class AudioPressure
{
    sealed class Listener : IProgress<string>
    {
        public int Count;
        public string Last="";
        public void Report(string value){ Last=value;Count++; }
    }
    public static async Task Run(string models)
    {
        dynamic speaker = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice",true)!)!;
        dynamic stream = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpMemoryStream",true)!)!;
        stream.Format.Type = 18; // PCM mono, 16 kHz, 16 bits
        speaker.AudioOutputStream = stream;
        dynamic voices = speaker.GetVoices("Language=804", "");
        if (voices.Count == 0) throw new InvalidOperationException("Install the system zh-CN SAPI voice first.");
        speaker.Voice = voices.Item(0);
        speaker.Speak("你好，请确认订单数量。",16);
        var pcm = (byte[])stream.GetData();
        using var mic = new LocalDictation(Path.Combine(models,"paraformer"));
        var clock = Stopwatch.StartNew();
        const int rounds = 20;
        for(int i=0;i<rounds;i++)
        {
            var channel = Channel.CreateUnbounded<float[]>();
            int step = 1600 + (i%5) * 320;
            for (int j=0;j<pcm.Length;j+=step)
            {
                var frame=pcm[j..Math.Min(pcm.Length,j+step)];
                channel.Writer.TryWrite(LocalDictation.ConvertPcm(frame,frame.Length));
            }
            channel.Writer.Complete();
            var progress=new Listener();
            var transcript=await mic.Decode(channel.Reader,progress,default);
            if(progress.Count<1 || progress.Last.Length==0)throw new InvalidDataException("No preview");
            if (transcript != "你好请确认订单数量") throw new InvalidDataException("Unexpected transcript: "+transcript);
        }
        var continuous=Channel.CreateUnbounded<float[]>();
        const int segments=45;
        var audio=LocalDictation.ConvertPcm(pcm,pcm.Length);
        for(int i=0;i<segments;i++){
            for(int j=0;j<audio.Length;j+=1600)
                continuous.Writer.TryWrite(audio[j..Math.Min(audio.Length,j+1600)]);
            for(int j=0;j<20;j++)continuous.Writer.TryWrite(new float[1600]);
        }
        continuous.Writer.Complete();
        var preview=new Listener();
        var story=await mic.Decode(continuous.Reader,preview,default);
        var lines=story.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        int exact=Array.FindAll(lines,line=>line=="你好请确认订单数量").Length;
        Console.WriteLine($"Exact long-stream phrases {exact}/{segments}");
        foreach(var other in System.Linq.Enumerable.Distinct(Array.FindAll(lines,line=>line!="你好请确认订单数量")))Console.WriteLine("SAPI difference: "+other);
        if(lines.Length!=segments || exact<segments || preview.Count<segments)throw new InvalidDataException($"Long audio segments={lines.Length} preview={preview.Count}");
        Console.WriteLine($"Long stream {segments*(pcm.Length/32000.0+2):F2}s, {lines.Length} segments, {preview.Count} previews");
        Console.WriteLine($"{rounds} synthetic voice streams ({pcm.Length / 32000.0 * rounds:F2}s audio) passed in {clock.ElapsedMilliseconds}ms");
    }
}
