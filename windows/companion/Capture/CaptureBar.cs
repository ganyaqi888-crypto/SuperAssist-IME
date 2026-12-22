using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SuperAssist;

// The same panel moves between monitors. Its layout is measured at the destination DPI.
internal sealed class CaptureBar : Border
{
    readonly CaptureSession session;
    readonly Dictionary<CaptureMode, Button> tools = new();
    readonly Button undo;
    readonly Button size;
    readonly Border swatch = new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
        BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
    internal Brush Ink { get; private set; } = Brushes.Crimson;
    internal double Weight { get; private set; } = 4;

    internal CaptureBar(CaptureSession session)
    {
        this.session = session;
        Surface(this);
        var row = new WrapPanel();
        Child = row;
        void Tool(CaptureMode mode, string label, string tip)
        {
            var item = Command(label, tip, () => session.Mode = mode);
            tools.Add(mode, item);
            row.Children.Add(item);
        }
        Tool(CaptureMode.Select, "选区", "拖动选区或边框调整范围，Ctrl+A 选择全屏");
        Tool(CaptureMode.Pen, "画笔", "按住左键绘制");
        Tool(CaptureMode.Arrow, "箭头", "从起点拖向箭头末端");
        Tool(CaptureMode.Text, "文字", "点击选区添加文字");
        Tool(CaptureMode.Mosaic, "马赛克", "拖出矩形打码，像素化不能保证彻底隐去敏感信息");

        swatch.Background = Ink;
        var colors = new ContextMenu();
        var palette = Command("颜色", "标注颜色", () => { colors.PlacementTarget = swatch; colors.IsOpen = true; });
        palette.Content = swatch;
        palette.ContextMenu = colors;
        foreach (var (label, color) in new[] { ("红色", Brushes.Crimson), ("橙色", Brushes.DarkOrange),
            ("黄色", Brushes.Gold), ("绿色", Brushes.LimeGreen), ("蓝色", Brushes.DodgerBlue),
            ("白色", Brushes.White), ("黑色", Brushes.Black) })
        {
            var item = new MenuItem { Header = label, Icon = new Border { Background = color, Width = 14,
                Height = 14, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) } };
            item.Click += (_, _) => swatch.Background = Ink = color;
            colors.Items.Add(item);
        }
        row.Children.Add(palette);
        size = Command("中", "切换线宽、字号与马赛克块大小", Cycle);
        row.Children.Add(size);
        undo = Command("撤销", "撤销上一次标注  Ctrl+Z", session.Undo);
        row.Children.Add(undo);
        row.Children.Add(Command("贴图", "贴到桌面，右键可保存或关闭  Ctrl+P", session.Pin));
        row.Children.Add(Command("识字", "本机 OCR，查看和复制文字", () => session.Read(false)));
        row.Children.Add(Command("翻译", "识别选区并送入翻译窗口", () => session.Read(true)));
        row.Children.Add(Command("保存", "保存为 PNG  Ctrl+S", session.Save));
        row.Children.Add(Command("取消", "取消截图  Esc", session.Close));
        row.Children.Add(Command("复制", "复制截图  Enter 或 Ctrl+C", session.Copy, true));
        Refresh();
    }

    void Cycle()
    {
        Weight = Weight switch { 4 => 7, 7 => 2, _ => 4 };
        size.Content = Weight switch { 4 => "中", 7 => "粗", _ => "细" };
    }

    internal void Refresh()
    {
        foreach (var item in tools)
        {
            bool active = item.Key == session.Mode;
            item.Value.Tag = active ? "primary" : "";
            item.Value.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(item.Value, active ? "已选中" : "");
        }
        undo.IsEnabled = session.Document.CanUndo;
    }

    internal static Button Command(string label, string tip, Action action, bool primary = false)
    {
        var b = new Button
        {
            Content = label, Tag = primary ? "primary" : "", MinHeight = 32, MinWidth = 32,
            Margin = new Thickness(2), Padding = new Thickness(8, 4, 8, 4), FontSize = 13, ToolTip = tip
        };
        AutomationProperties.SetName(b, label + "  " + tip);
        b.Click += (_, _) => action();
        return b;
    }

    internal static Border Surface(Border? panel = null)
    {
        panel ??= new Border();
        panel.SetResourceReference(BackgroundProperty, "Surface");
        panel.SetResourceReference(BorderBrushProperty, "Edge");
        panel.SetResourceReference(TextElement.FontFamilyProperty, "StudioFont");
        panel.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        panel.CornerRadius = new CornerRadius(8);
        panel.BorderThickness = new Thickness(1);
        panel.Padding = new Thickness(4);
        return panel;
    }

    internal static Border Editor(string heading, TextBox field, params Button[] commands)
    {
        var panel = Surface();
        panel.Padding = new Thickness(10);
        var label = new TextBlock { Text = heading, TextWrapping = TextWrapping.Wrap, FontSize = 13,
            Margin = new Thickness(2, 0, 2, 8) };
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var command in commands) row.Children.Add(command);
        AutomationProperties.SetName(field, heading);
        panel.Child = new StackPanel { Children = { label, field, row } };
        return panel;
    }
}
