using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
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
                    using var scanner = new ScanPanel();
                    foreach (var panel in new UserControl[]{ translator, voice, scanner })
                    {
                        panel.FontFamily = new FontFamily("Microsoft YaHei UI");
                        panel.FontSize = 14;
                        foreach (var size in new[] {new Size(576, 384), new Size(858, 640)})
                        {
                            panel.Measure(size);
                            panel.Arrange(new Rect(size));
                            panel.UpdateLayout();
                            var buttons = Children<Button>(panel).Where(b=>b.Content is string).ToList();
                            if (buttons.Count < 5 || buttons.Any(b=> b.RenderSize.Width > size.Width))
                                throw new InvalidDataException("Invalid controls in " + panel.GetType().Name);
                        }
                    }
                    var desktop = new System.Drawing.Rectangle(-1920, -1200, 4480, 2640);
                    if (ScreenSelection.Clip(desktop, new(100,80), new(-3000,-2000)) != new System.Drawing.Rectangle(-1920,-1200,2020,1280) ||
                        ScreenSelection.Clip(desktop, new(2561,1500), new(3550,1800)) != System.Drawing.Rectangle.Empty)
                        throw new InvalidDataException("Virtual desktop selection exceeded bounds.");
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
                    selectors[2].SelectedItem = Language.All.Single(l=>l.Code=="fr");
                    translator.PreviewDraft("请使用法语");
                    await Task.Delay(400);
                    if ((selectors[2].SelectedItem as Language)?.Code!="fr" || output.Text.Length!=0 || copy.IsEnabled)
                        throw new InvalidDataException("Unsupported language fell back silently.");
                    translator.PreviewDraft("");
                    if (output.Text.Length!=0 || copy.IsEnabled) throw new InvalidDataException("Stale cleared output.");
                    Console.WriteLine("Headless WPF layout, 101 previews and clear passed.");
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
