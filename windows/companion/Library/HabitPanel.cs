using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace SuperAssist;

public sealed partial class LibraryPanel
{
    private readonly CheckBox shareLetters=new(){Content="同步常用单字偏好（本次会话）"};
    private readonly CheckBox sharePhrases=new(){Content="额外同步常用词组",IsEnabled=false};
    private HabitSession? habits;
    private CancellationTokenSource? habitTask;
    private readonly SemaphoreSlim preferenceQueue=new(1,1);
    private readonly TextBlock habitState=Label("默认关闭。仅在选择百度网盘并授权后使用。");

    private FrameworkElement HabitOptions()
    {
        var panel=new StackPanel{Margin=new Thickness(8,0,8,0)};
        shareLetters.Content="同步常用单字偏好";
        shareLetters.Tag=sharePhrases.Tag="switch";
        shareLetters.Margin=sharePhrases.Margin=new Thickness(0,4,0,8);
        panel.Children.Add(shareLetters);
        panel.Children.Add(sharePhrases);
        panel.Children.Add(Note("仅本次会话，每分钟同步一次。仅共享预设单字的键码、字码、次数及可选词组编号，不上传原句。关闭后保留本机学习和网盘记录。"));
        panel.Children.Add(Row(Button("同步学习偏好",()=>SyncHabits())));
        habitState.FontSize=12;Tone(habitState,"Info");
        panel.Children.Add(habitState);
        if(demo)return new Expander{Header="跨设备学习偏好 · 百度网盘",Content=panel};
        shareLetters.Click+=(_,_)=>{
            if(shareLetters.IsChecked!=true){StopHabits();return;}
            if(!useBaidu||baidu==null)
            {
                StopHabits();
                habitState.Text="请先完成百度授权，并选择百度网盘。";
                return;
            }
            if(!AcceptScope("本机会上传已有预设单字的字码、键码和选字次数，并使用其他设备的偏好。")){StopHabits();return;}
            habits=new HabitSession(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),baidu);
            sharePhrases.IsEnabled=true;
            SyncHabits();
        };
        sharePhrases.Click+=(_,_)=>{
            if(sharePhrases.IsChecked==true&&!AcceptScope("将额外同步预设表内多次选中的词组编号。编号可用公开词表还原。"))
                sharePhrases.IsChecked=false;
            if(sharePhrases.IsChecked==true)SyncHabits();
            else{habitTask?.Cancel();habits?.StopPhrases();habitState.Text="词组同步已关闭，仅同步单字。";}
        };
        return new Expander{Header="跨设备学习偏好 · 百度网盘",Content=panel};
    }
    private bool AcceptScope(string scope)=>MessageBox.Show($"{Destination()}\n{scope}\n每分钟更新，退出程序、切换服务或断开授权时停止。是否开启？",
        "确认学习同步范围",MessageBoxButton.YesNo,MessageBoxImage.Information,MessageBoxResult.No)==MessageBoxResult.Yes;
    private void StopHabits()
    {
        habitTask?.Cancel();habits?.Dispose();habits=null;
        shareLetters.IsChecked=sharePhrases.IsChecked=false;sharePhrases.IsEnabled=false;
        habitState.Text="学习同步已关闭，保留本机学习。";
    }
    // Independent of library transfers. A slow endpoint should never disable
    // local search, copy, preview or the opt-out control.
    private void SyncHabits()
    {
        if(habits is not {} session||baidu is not {} account||!useBaidu)
        {habitState.Text="请先授权百度网盘，并开启单字同步。";return;}
        habitTask?.Cancel();
        habitTask=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        habitState.Text="正在同步学习偏好…";
        _=UpdateHabits(session,account,sharePhrases.IsChecked==true,habitTask);
    }

    private async Task UpdateHabits(HabitSession session,BaiduAccess account,bool phrases,CancellationTokenSource job)
    {
        try
        {
            Tone(habitState,"Info");habitState.Text="正在同步学习偏好…";
            job.CancelAfter(TimeSpan.FromMinutes(2));
            await preferenceQueue.WaitAsync(job.Token);
            string report;
            try
            {
                report=await Task.Run(()=>session.SyncAsync(new BaiduLibrary(stores[0],account),account,phrases,job.Token),job.Token);
            }
            finally{preferenceQueue.Release();}
            if(!disposed&&job==habitTask&&!job.IsCancellationRequested){Tone(habitState,"Success");habitState.Text=report;}
        }
        catch(Exception ex)
        {
            if(!disposed&&job==habitTask&&habits==session&&sharePhrases.IsChecked==phrases)
                {Tone(habitState,"Danger");habitState.Text=ex is InvalidDataException?ex.Message:"学习同步未完成，本机记录已保留，稍后重试。";}
        }
        finally
        {
            if(job==habitTask)habitTask=null;
            job.Dispose();
        }
    }
}
