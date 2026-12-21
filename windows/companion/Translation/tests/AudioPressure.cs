using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;
using SuperAssist;

// Synthetic SAPI output goes into a memory stream, never through the speaker or microphone.
internal static class AudioPressure
{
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
            var transcript=await mic.Decode(channel.Reader,new Progress<string>(_=>{}),default);
            if (transcript != "你好请确认订单数量") throw new InvalidDataException("Unexpected transcript: "+transcript);
        }
        Console.WriteLine($"{rounds} synthetic voice streams ({pcm.Length / 32000.0 * rounds:F2}s audio) passed in {clock.ElapsedMilliseconds}ms");
    }
}
