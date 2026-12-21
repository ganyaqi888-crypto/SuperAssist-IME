using System;
using System.IO;
using System.Linq;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace SuperAssist;

// Application-wide resources, shared by independently owned tools and popups.
internal static class Appearance
{
    internal static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SuperAssist");
    static readonly string FileName=Path.Combine(Home,"appearance.ini");
    internal static int Mode {get;private set;}
    internal static bool AccentFromSystem {get;private set;}=true;
    internal static bool Dark {get;private set;}
    internal static bool Testing {get;private set;}
    internal static event Action? Changed;
    static readonly string[] Keys="Canvas Surface Subtle Ink Secondary Disabled Accent OnAccent Rule Edge Hover Pressed Selection Success Warning Danger Info Veil StrongVeil".Split(' ');
    static readonly string[] Night="#202020 #282828 #2D2D2D #FFFFFF #C5C5C5 #A1A1A1 #60CDFF #001F2C #3D3D3D #505050 #363636 #424242 #143F57 #91E5AD #FFCA7A #FF9D9D #87D3FF #14FFFFFF #22FFFFFF".Split(' ');
    static readonly ResourceDictionary styles=new(){Source=new Uri("/SuperAssist.Settings;component/Studio.xaml",UriKind.Relative)};
    static readonly ResourceDictionary defaults=styles.MergedDictionaries[0];
    internal static void Init(bool testing=false)
    {
        Testing=testing;
        if(!testing){
            try{
                if(File.Exists(FileName)&&new FileInfo(FileName).Length<128){
                    var lines=File.ReadAllLines(FileName);
                    Mode=lines.FirstOrDefault() switch{"mode=light"=>1,"mode=dark"=>2,_=>0};
                    AccentFromSystem=!lines.Contains("accent=0");
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
            SystemEvents.UserPreferenceChanged+=SystemChanged;
            Application.Current.Exit+=(_,_)=>SystemEvents.UserPreferenceChanged-=SystemChanged;
        }else {Mode=1;AccentFromSystem=false;}
        Apply();
    }
    static void SystemChanged(object? sender,UserPreferenceChangedEventArgs e)
    {
        if(Application.Current is {} app&&!app.Dispatcher.HasShutdownStarted)
            app.Dispatcher.InvokeAsync(Apply,System.Windows.Threading.DispatcherPriority.Background);
    }
    internal static bool Set(int mode,bool systemAccent)
    {
        if(mode is <0 or >2)return false;
        if(!Testing){
            string tmp=FileName+"."+Guid.NewGuid().ToString("N");
            try{
                Directory.CreateDirectory(Home);
                File.WriteAllText(tmp,"mode="+new[]{"system","light","dark"}[mode]+"\naccent="+(systemAccent?"1":"0")+"\n");
                File.Move(tmp,FileName,true);
            }catch(Exception){return false;}
            finally{try{File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        Mode=mode;AccentFromSystem=systemAccent;Apply();return true;
    }
    static bool SystemDark()
    {
        try{return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;}
        catch(Exception){return false;}
    }
    static double Luminance(Color c)=>0.2126*c.ScR+0.7152*c.ScG+0.0722*c.ScB;
    static Color ReadAccent(Color basis)
    {
        var c=SystemParameters.WindowGlassColor;c.A=255;
        double bg=Luminance(basis);
        for(int i=0;i<20;i++){
            double value=Luminance(c);
            if((Math.Max(bg,value)+.05)/(Math.Min(bg,value)+.05)>=4.6 && (Dark?value>.22:value<.18))break;
            byte Step(byte v)=>(byte)(Dark?Math.Min(255,(int)v+12):Math.Max(0,(int)v-12));
            c=Color.FromRgb(Step(c.R),Step(c.G),Step(c.B));
        }
        return c;
    }
    static void Apply()
    {
        var r=Application.Current.Resources;
        bool contrast=SystemParameters.HighContrast;
        Dark=contrast?Luminance(SystemColors.WindowColor)<.25:Mode==2||Mode==0&&SystemDark();
        if(!contrast&&!r.MergedDictionaries.Contains(styles))r.MergedDictionaries.Add(styles);
        if(contrast&&r.MergedDictionaries.Contains(styles))r.MergedDictionaries.Remove(styles);
        foreach(var key in new[]{"StudioFont","SymbolFont","CardPadding","FieldRadius","CardRadius","ControlPadding","PanelTime","HoverTime"})r[key]=defaults[key];
        Color surface=Dark?Color.FromRgb(45,45,45):Color.FromRgb(243,243,243);
        for(int i=0;i<Keys.Length;i++){
            var key=Keys[i];
            Color color=Dark?(Color)ColorConverter.ConvertFromString(Night[i]):((SolidColorBrush)defaults[key]).Color;
            if(key=="Accent"&&AccentFromSystem&&!contrast)color=ReadAccent(surface);
            if(contrast)color=key switch{
                "Canvas" or "Surface" or "Subtle"=>SystemColors.WindowColor,
                "Hover" or "Selection" or "Pressed"=>SystemColors.ControlColor,
                "Accent"=>SystemColors.HotTrackColor,"OnAccent"=>SystemColors.WindowColor,
                "Disabled"=>SystemColors.GrayTextColor,_=>SystemColors.WindowTextColor};
            if(r[key] is SolidColorBrush prior&&prior.Color==color)continue;
            var b=new SolidColorBrush(color);b.Freeze();r[key]=b;
        }
        foreach(Window win in Application.Current.Windows)Caption(win);
        Changed?.Invoke();
    }
    internal static SolidColorBrush Brush(string key)=>(SolidColorBrush)Application.Current.FindResource(key);
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
    internal static void Caption(Window window)
    {
        var handle=new WindowInteropHelper(window).Handle;
        if(handle==0||!OperatingSystem.IsWindowsVersionAtLeast(10))return;
        int dark=Dark&&!SystemParameters.HighContrast?1:0;
        _=DwmSetWindowAttribute(handle,20,ref dark,4);
    }
    internal static void Tray(Forms.ContextMenuStrip menu)
    {
        void Update(){
            if(SystemParameters.HighContrast){menu.RenderMode=Forms.ToolStripRenderMode.System;return;}
            static System.Drawing.Color Tone(string k){
                var c=Brush(k).Color;return System.Drawing.Color.FromArgb(c.R,c.G,c.B);
            }
            menu.BackColor=Tone("Surface");menu.ForeColor=Tone("Ink");
            menu.Renderer=new Forms.ToolStripProfessionalRenderer(new TrayPalette()){RoundedEdges=false};
            menu.ShowImageMargin=false;
            foreach(Forms.ToolStripItem entry in menu.Items){
                entry.ForeColor=menu.ForeColor;
                if(entry is Forms.ToolStripMenuItem)entry.Padding=new Forms.Padding(8,5,8,5);
            }
        }
        menu.Opening+=(_,_)=>Update();
    }
    sealed class TrayPalette:Forms.ProfessionalColorTable
    {
        static System.Drawing.Color Get(string key){var c=Brush(key).Color;return System.Drawing.Color.FromArgb(c.R,c.G,c.B);}
        public override System.Drawing.Color ToolStripDropDownBackground=>Get("Surface");
        public override System.Drawing.Color MenuItemSelected=>Get("Hover");
        public override System.Drawing.Color MenuItemBorder=>Get("Hover");
        public override System.Drawing.Color MenuBorder=>Get("Edge");
        public override System.Drawing.Color SeparatorDark=>Get("Rule");
        public override System.Drawing.Color SeparatorLight=>Get("Surface");
    }
}
