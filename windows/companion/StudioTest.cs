using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

// Isolated STA smoke test. Never show windows, pair devices or load a user's drafts.
internal static class StudioTest
{
    internal static int Check()
    {
        try
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var preview=Environment.GetEnvironmentVariable("SUPERASSIST_PREVIEW")=="1";
            Appearance.Init(true);
            if(preview&&Environment.GetEnvironmentVariable("SUPERASSIST_DARK")=="1")Appearance.Set(2,false);
            string temp=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
            Directory.CreateDirectory(temp);
            var local=Path.Combine(temp,"notebook.dat");
            var fri=new DateTime(2026,12,18,10,30,0);
            var ap=new Appointment("测试",fri,2,"test");
            if(ap.Next(fri)!=fri.AddDays(3)||(ap with{Repeat=3}).Next(fri)!=fri.AddDays(7)||(ap with{Repeat=0}).Next(fri)!=null)throw new Exception("calendar");
            var sample=new Notebook(Memo.Empty() with{Body=new string('中',50000)},true,[ap]);
            for(int j=0;j<30;j++)sample.Save(local);
            var recovered=Notebook.Load(local);
            if(recovered.Draft!=sample.Draft||recovered.Events[0]!=ap)throw new Exception("notebook recovery");
            File.Delete(local);
            using var translator=new TranslationPanel(Path.Combine(AppContext.BaseDirectory,"models"),Path.Combine(temp,"test.dat"));
            using var voice=new VoicePanel();
            using var ink=new HandwritingPanel();
            ink.CommitRequested+=_=>{};
            ink.SetTarget(true,true);
            using var library=new LibraryPanel(true);
            using(var startup=new ClipboardPanel(true))startup.CheckColdStart();
            using var clip=new ClipboardPanel(true);clip.StressBoard();
            using var bar=new FloatingBar(_=>{},true);
            if(preview){
                var toolbar=(FrameworkElement)bar.Content;
                toolbar.Measure(new Size(1600,300));toolbar.Arrange(new Rect(new Point(),toolbar.DesiredSize));toolbar.UpdateLayout();
                var image=new RenderTargetBitmap((int)Math.Ceiling(toolbar.ActualWidth),(int)Math.Ceiling(toolbar.ActualHeight),96,96,PixelFormats.Pbgra32);
                image.Render(toolbar);
                var codec=new PngBitmapEncoder();codec.Frames.Add(BitmapFrame.Create(image));
                using var file=File.Open(Path.Combine(temp,"toolbar.png"),FileMode.CreateNew,FileAccess.Write);codec.Save(file);
            }
            var prefs=new InputOptions(temp);
            var editor=new BarEditor(bar);
            var navigation=new SettingsView(prefs,editor,DeskWindow.Help(),()=>editor.Fill(bar.Layout),_=>{},()=>{});
            navigation.CheckSearch();
            void CheckPanel(string id,string name,string glyph,string caption,UIElement element,int width,int height)
            {
                var window=new Window();
                var root=Studio.Frame(window,name,glyph,caption,element,width,height);
                TextElement.SetFontFamily(root,window.FontFamily);
                TextElement.SetFontSize(root,window.FontSize);
                TextElement.SetForeground(root,window.Foreground);
                void Render(string key,double scale,int w,int h,bool save){
                    VisualTreeHelper.SetRootDpi(root,new DpiScale(scale,scale));
                    var bounds=new Size(w-16,h-40);
                    root.Measure(bounds);root.Arrange(new Rect(bounds));root.UpdateLayout();
                    if(root.ActualWidth>bounds.Width+1||element.RenderSize.Width<=0||element.RenderSize.Height<=0)
                        throw new InvalidOperationException("Panel layout "+id);
                    var fitted=WindowPlacement.Fit(new("test",1.5,-1,w,h),new(-1280,20,1280,740),scale,320,240);
                    if(fitted.Right>0||fitted.Left< -1280||fitted.Top<20||fitted.Bottom>760)throw new InvalidOperationException("Window fit");
                    if(id=="ink"&&h>=384)ink.CheckFit();
                    if(!save)return;
                    var image=new RenderTargetBitmap((int)Math.Ceiling(bounds.Width*scale),(int)Math.Ceiling(bounds.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                    image.Render(root);
                    var codec=new PngBitmapEncoder();
                    codec.Frames.Add(BitmapFrame.Create(image));
                    using var file=File.Open(Path.Combine(temp,key+".png"),FileMode.CreateNew,FileAccess.Write);
                    codec.Save(file);
                }
                foreach(double scale in new[]{1.0,1.25,1.5,1.75,2.0}){
                    Render(id+"-min",scale,(int)window.MinWidth,(int)window.MinHeight,preview&&scale==1);
                    Render(id+"-wide",scale,940,670,preview&&scale==1);
                    Render(id+"-"+(int)(scale*100),scale,width,height,preview&&scale!=1);
                }
                Render(id,1,width,height,preview);
                if(preview&&id=="voice"){
                    voice.PreviewState("data");
                    voice.SetProfile(new AssistantProfile("https://example.invalid/chat/completions","demo","synthetic"));
                    Render("voice-configured",1,(int)window.MinWidth,(int)window.MinHeight,true);
                }
                if(preview&&element is MemoPanel pad){
                    pad.Agenda();Render("memo-agenda",1,width,height,true);
                }
                if(preview&&id=="ink"){
                    ink.PreviewCandidates();
                    Render("ink-data",1,width,height,true);
                }
                if(preview&&element==navigation){
                    for(int j=1;j<5;j++){navigation.Select(j);Render(id+j,1,width,height,true);}
                }
                var scenario=element.GetType().GetMethod("PreviewState",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
                if(preview&&scenario!=null){
                    foreach(var state in id=="translate"?new[]{"data","loading","error","settings","ai"}:new[]{"data","loading","error","settings"}){
                        scenario.Invoke(element,[state]);Render(id+"-"+state,1,width,height,true);
                        if(state=="data")Render(id+"-wide-data",1,920,620,true);
                    }
                }
                // Allocate the actual WPF tool HWND off screen without activation, user data or hooks.
                if(preview){
                    window.ShowActivated=false;window.ShowInTaskbar=false;
                    window.Content=root;
                    var handle=new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                    if(handle==0)throw new InvalidOperationException(id+" HWND");
                    if(id=="ink")ink.CheckKeyboard(handle);
                    window.UpdateLayout();window.Close();
                }
            }
            CheckPanel("translate","翻译","\uE8C1","离线中英互译  /  AI 多语言校译",translator,410,430);
            CheckPanel("clip","剪贴板","\uE77F","文字历史 · 双击或回车复制",clip,364,360);
            CheckPanel("library","资料库","\uE8B7","常用话术、图片、视频与文件",library,405,420);
            if(Environment.GetEnvironmentVariable("SUPERASSIST_MEMO_VIDEO") is string video)
                MemoPanel.TestMedia(temp,video);
            using var memo=new MemoPanel(library,()=>null,true);memo.StressCaret(temp);
            CheckPanel("memo","记事本","\uE70B","自动保存到常用资料库",memo,384,418);
            CheckPanel("voice","语音听写","\uE720","本机实时识别  ·  单次最长 5 分钟",voice,410,380);
            CheckPanel("ink","鼠标手写","\uEDC6","简体中文  ·  本机识别",Studio.InkHost(ink,new TextBlock{Text="点「上屏」写入原输入框。切换后请重开手写。",TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(8,0,8,4)}.Tone(TextBlock.ForegroundProperty,"Secondary")),370,422);
            CheckPanel("settings","输入法设置","\uE713","超级助手输入法  ·  SuperAssist IME",navigation,894,684);
            if(preview)Console.WriteLine(temp);
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 9;}
    }
}
