using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SuperAssist;

// Layout and dispatch on an isolated STA. No windows, user settings, clipboard or recording.
internal static class PanelCheck
{
    private static IEnumerable<T> Children<T>(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T control) yield return control;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }

    private static bool Visible(FrameworkElement item)
    {
        for(DependencyObject? element=item;element!=null;element=VisualTreeHelper.GetParent(element))
            if(element is UIElement ui && ui.Visibility!=Visibility.Visible)return false;
        return true;
    }

    private static bool EditingProfile(TranslationPanel panel)=>Children<PasswordBox>(panel).Any(Visible);

    private static void CheckTranslationLayout(TranslationPanel panel)
    {
        foreach(var size in new[]{new Size(370,330),new Size(550,520),new Size(780,420),new Size(370,330)})
        {
            panel.Measure(size);
            panel.Arrange(new Rect(size));
            panel.UpdateLayout();
            if (panel.Content is ScrollViewer) throw new InvalidDataException("No page scroll around editors.");
            if (EditingProfile(panel))
            {
                var back = Children<Button>(panel).Single(b => Equals(b.Content,"返回翻译"));
                if (back.ActualWidth < 40 || back.TranslatePoint(new Point(0,back.ActualHeight),panel).Y > size.Height+1)
                    throw new InvalidDataException("AI settings must fit the compact card.");
                continue;
            }
            var input = Children<TextBox>(panel).Single(t => t.AcceptsReturn && !t.IsReadOnly);
            var output = Children<TextBox>(panel).Single(t => t.IsReadOnly);
            bool wide=size.Width>=680;
            var start=output.TranslatePoint(new Point(),panel);
            var end=input.TranslatePoint(new Point(input.ActualWidth,input.ActualHeight),panel);
            if ((wide ? end.X>=start.X : end.Y>=start.Y) ||
                output.TranslatePoint(new Point(0,output.ActualHeight),panel).Y > size.Height+1 ||
                Math.Min(input.ActualHeight, output.ActualHeight) < 50 ||
                Math.Min(input.ActualWidth, output.ActualWidth) < (wide?size.Width/2-8:size.Width-4))
                throw new InvalidDataException("Translation editors must fit in the available area.");
        }
    }

    private static void CheckProfiles(string models)
    {
        var directory = Directory.CreateTempSubdirectory("SuperAssist-PanelCheck-");
        string vault = Path.Combine(directory.FullName, "test.dat");
        try
        {
            using var panel = new TranslationPanel(models, vault) { FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 14 };
            var changes = new List<AssistantProfile?>();
            panel.ProfileChanged += changes.Add;
            panel.ConfigureAi();
            CheckTranslationLayout(panel);
            if (!EditingProfile(panel) ||
                panel.SavedProfile != null || changes.Count != 0)
                throw new InvalidDataException("Opening AI settings must not change the saved profile.");

            void Click(string caption) => Children<Button>(panel).Single(b => Equals(b.Content, caption))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("返回翻译");
            CheckTranslationLayout(panel);
            if(EditingProfile(panel) || Children<ComboBox>(panel).First().SelectedIndex!=1)
                throw new InvalidDataException("Returning from settings must preserve AI mode.");
            panel.ConfigureAi();
            CheckTranslationLayout(panel);
            var profile = new AssistantProfile("https://example.invalid/chat/completions", "demo", "synthetic");
            var fields = Children<TextBox>(panel).ToArray();
            fields.Single(t => AutomationProperties.GetName(t) == "AI 服务地址").Text = profile.Endpoint;
            var model = fields.Single(t => AutomationProperties.GetName(t) == "模型");
            model.Text = profile.Model;
            Click("加密保存");
            if (changes.Count != 0 || panel.SavedProfile != null || File.Exists(vault))
                throw new InvalidDataException("An incomplete AI profile was saved.");
            Children<PasswordBox>(panel).Single().Password = profile.Token;
            Click("加密保存");
            if (changes.Count != 1 || changes[0] != profile || panel.SavedProfile != profile)
                throw new InvalidDataException("Saved AI profile was not published exactly once.");
            model.Text = "unsaved";
            using (File.Open(vault + ".new", FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Click("加密保存");
            if (changes.Count != 1 || panel.SavedProfile != profile)
                throw new InvalidDataException("An unsaved edit replaced the saved AI profile.");
            using (var reopened = new TranslationPanel(models, vault))
                if (reopened.SavedProfile != profile) throw new InvalidDataException("Saved AI profile did not reload.");
            Click("移除设置");
            Click("取消");
            if(changes.Count!=1 || !File.Exists(vault) || panel.SavedProfile!=profile)
                throw new InvalidDataException("Cancelling removal must retain the saved profile.");
            Click("移除设置");
            Click("确认移除");
            if (changes.Count != 2 || changes[1] != null || panel.SavedProfile != null || File.Exists(vault) || File.Exists(vault + ".new"))
                throw new InvalidDataException("Forgotten AI profile still available.");
            var invalid = JsonSerializer.SerializeToUtf8Bytes(profile with { Token = "" });
            File.WriteAllBytes(vault, ProtectedData.Protect(invalid, null, DataProtectionScope.CurrentUser));
            using var rejected = new TranslationPanel(models, vault);
            if (rejected.SavedProfile != null) throw new InvalidDataException("Invalid AI profile became available.");
        }
        finally
        {
            File.Delete(vault);
            File.Delete(vault + ".new");
            directory.Delete();
        }
    }

    internal static void CheckSynthetic(string models)
    {
        using var sample=new TranslationPanel(models,Path.Combine(Path.GetTempPath(),Path.GetRandomFileName())) {FontSize=14};
        foreach(var state in new[]{"empty","data","loading","error","settings","ai","empty"})
        {
            sample.PreviewState(state);
            CheckTranslationLayout(sample);
            if(EditingProfile(sample)!=(state=="settings") || sample.SavedProfile!=null)
                throw new InvalidDataException("Unexpected settings state.");
            if(state=="settings")continue;
            var buttons=Children<Button>(sample).Where(Visible).ToArray();
            if(buttons.Any(b=>Equals(b.Tag,"icon") && (b.ToolTip==null || string.IsNullOrWhiteSpace(AutomationProperties.GetName(b)))))
                throw new InvalidDataException("Each icon needs a name and tooltip.");
            var output=Children<TextBox>(sample).Single(t=>t.IsReadOnly);
            if(buttons.Any(b=>Equals(b.Content,"停止翻译"))!=(state=="loading") ||
                buttons.Single(b=>Equals(b.Content,"复制结果")).IsEnabled!=(state is "ai" or "data") ||
                (output.Text.Length>0)!=(state is "ai" or "data"))
                throw new InvalidDataException("Invalid preview actions for "+state);
        }
        CheckProfiles(models);
    }

    public static void Run(string models)
    {
        Exception? issue = null;
        var thread = new Thread(() =>
        {
            var ui = Dispatcher.CurrentDispatcher;
            ui.InvokeAsync(async () =>
            {
                try
                {
                    using var translator = new TranslationPanel(models, Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
                    using var voice = new VoicePanel();
                    foreach (var panel in new UserControl[]{ translator, voice })
                    {
                        panel.FontFamily = new FontFamily("Microsoft YaHei UI");
                        panel.FontSize = 14;
                        foreach (var size in new[] {new Size(576, 384), new Size(858, 640)})
                        {
                            panel.Measure(size);
                            panel.Arrange(new Rect(size));
                            panel.UpdateLayout();
                            var buttons = Children<Button>(panel).Where(Visible).ToList();
                            if (buttons.Count < 5 || buttons.Any(b=> b.RenderSize.Width > size.Width))
                                throw new InvalidDataException("Invalid controls in " + panel.GetType().Name);
                        }
                    }
                    CheckTranslationLayout(translator);
                    var editors = Children<TextBox>(translator).ToList();
                    var output = editors.First(t=>t.IsReadOnly);
                    var copy = Children<Button>(translator).Single(b=>Equals(b.Content, "复制结果"));
                    for (int i=0; i<100; ++i) translator.PreviewDraft("请确认订单编号"+i);
                    translator.PreviewDraft("Please confirm the order quantity.");
                    for (int i=0; i<200 && !copy.IsEnabled; ++i) await Task.Delay(50);
                    if (!copy.IsEnabled || !output.Text.Contains("订单"))
                        throw new InvalidDataException("Stale preview or no final translation.");
                    var selectors = Children<ComboBox>(translator).ToArray();
                    selectors[0].SelectedIndex = 1;
                    if (selectors[1].Items.Count < 40 || output.Text.Length != 0 || copy.IsEnabled)
                        throw new InvalidDataException("Switching mode should clear stale results.");
                    CheckTranslationLayout(translator);
                    if (EditingProfile(translator))
                        throw new InvalidDataException("AI settings should be collapsed by default.");
                    selectors[2].SelectedItem = Language.All.Single(l=>l.Code=="fr");
                    translator.PreviewDraft("请使用法语");
                    await Task.Delay(400);
                    if ((selectors[2].SelectedItem as Language)?.Code!="fr" || output.Text.Length!=0 || copy.IsEnabled)
                        throw new InvalidDataException("Unsupported language fell back silently.");
                    translator.PreviewDraft("");
                    if (output.Text.Length!=0 || copy.IsEnabled) throw new InvalidDataException("Stale cleared output.");
                    CheckSynthetic(models);
                    Console.WriteLine("Headless WPF layout, 101 previews, clear and isolated AI profile checks passed.");
                }
                catch(Exception ex) { issue = ex; }
                finally { ui.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (issue != null) throw issue;
    }
}
