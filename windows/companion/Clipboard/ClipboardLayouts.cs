#nullable enable
using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace SuperAssist;

public sealed partial class ClipboardPanel
{
    private enum ViewMode { Compact, Standard, Detail, Grid, Large }
    private static readonly string[] captions=["紧凑列表","标准列表","详细卡片","缩略图网格","大图预览"];
    private readonly Button views=new(){Content="视图 ▾",MinHeight=32,Padding=new Thickness(7,0,7,0)};
    private static readonly DependencyProperty ViewModeProperty=DependencyProperty.RegisterAttached(
        "RecordLayout",typeof(ViewMode),typeof(ClipboardPanel),
        new FrameworkPropertyMetadata(ViewMode.Standard,FrameworkPropertyMetadataOptions.Inherits,
            (obj,_)=>{if(obj is RecordRow row)row.ArrangeRow();}));
    private static readonly DependencyProperty TileHeightProperty=DependencyProperty.RegisterAttached(
        "TileHeight",typeof(double),typeof(ClipboardPanel),
        new FrameworkPropertyMetadata(94d,FrameworkPropertyMetadataOptions.Inherits,
            (obj,_)=>{if(obj is RecordRow row)row.SizeTile();}));
    private ViewMode CurrentView=>(ViewMode)history.GetValue(ViewModeProperty);
    private static string ViewFile=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SuperAssist","Clipboard","display-mode.txt");
    private static ViewMode ReadMode(string path){
        try{
            if(new FileInfo(path) is {Exists:true,Length:<40} &&
                Enum.TryParse<ViewMode>(File.ReadAllText(path),out var value)&&Enum.IsDefined(value))return value;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        return ViewMode.Standard;
    }
    private void SizeView(){
        double width=history.ActualWidth;
        int columns=CurrentView==ViewMode.Grid?Math.Clamp((int)((width-20)/140),2,6):1;
        history.SetValue(GalleryPanel.ColumnsProperty,columns);
        var pitch=Math.Clamp(Math.Floor(history.ActualHeight),110d,CurrentView==ViewMode.Grid?166d:340d);
        history.SetValue(TileHeightProperty,pitch-66);
        history.SetValue(GalleryPanel.PitchProperty,CurrentView switch{
            ViewMode.Compact=>36d,ViewMode.Detail=>110d,ViewMode.Grid or ViewMode.Large=>pitch,_=>60d});
    }
    private void SetMode(ViewMode mode,bool save=true){
        history.SetValue(ViewModeProperty,mode);
        SizeView();
        var title="剪贴板视图 · "+captions[(int)mode];
        views.ToolTip=title+"  (Ctrl + 滚轮)";
        AutomationProperties.SetName(views,title);
        if(history.SelectedItem is {} item)history.ScrollIntoView(item);
        if(!save||demo)return;
        try{
            var path=ViewFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path+".new",mode.ToString());
            File.Move(path+".new",path,true);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){Notice="已切换视图，本次偏好未能保存。";}
    }
    private void ConfigureViews(){
        history.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(GalleryPanel)));
        history.SizeChanged+=(_,_)=>SizeView();
        views.Click+=(_,_)=>{
            var menu=new ContextMenu{PlacementTarget=views,Placement=PlacementMode.Bottom};
            foreach(var option in Enum.GetValues<ViewMode>()){
                var choice=new MenuItem{Header=captions[(int)option],IsChecked=option==CurrentView,IsCheckable=true};
                choice.Click+=(_,_)=>SetMode(option);
                menu.Items.Add(choice);
            }
            menu.IsOpen=true;
        };
        history.PreviewMouseWheel+=(_,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.Control||e.Delta==0)return;
            e.Handled=true;
            var next=(ViewMode)Math.Clamp((int)CurrentView+Math.Sign(e.Delta),0,captions.Length-1);
            if(next!=CurrentView)SetMode(next);
        };
        history.PreviewKeyDown+=(_,e)=>{
            if(CurrentView!=ViewMode.Grid||Keyboard.Modifiers!=ModifierKeys.None||
                history.Items.Count==0||e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down))return;
            int columns=(int)history.GetValue(GalleryPanel.ColumnsProperty);
            int delta=e.Key switch{Key.Left=>-1,Key.Right=>1,Key.Up=>-columns,_=>columns};
            int index=Math.Clamp(history.SelectedIndex+delta,0,history.Items.Count-1);
            history.SelectedIndex=index;
            history.ScrollIntoView(history.SelectedItem);
            history.UpdateLayout();
            (history.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
            e.Handled=true;
        };
        SetMode(demo?ViewMode.Standard:ReadMode(ViewFile),false);
    }
    internal void CheckViews(Action<string> render){
        if(!demo)throw new InvalidOperationException();
        PreviewState("data");
        history.SelectedIndex=0;
        var selected=history.SelectedItem;
        foreach(var mode in Enum.GetValues<ViewMode>()){
            SetMode(mode);
            render(mode.ToString());
            if(CurrentView!=mode || selected==null || history.SelectedItem!=selected ||
               history.Items.Count<4 || history.ActualWidth<=0 || history.ActualHeight<=0)
                throw new InvalidOperationException("Clipboard layout "+mode);
        }
        SetMode(ViewMode.Standard);
    }
}
