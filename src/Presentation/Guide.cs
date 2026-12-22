using System.Windows.Controls;
using System.Windows.Input;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

internal sealed partial class Widget
{
    PanelWindow? guide;
    internal void ShowGuide()
    {
        if (guide != null) { guide.Activate(); return; }
        var panel = guide = BuildGuide();
        panel.Closed += (_, _) => { guide = null; if (!closed) { S.Guided = true; Save(); } };
        panel.Show();
    }
    internal PanelWindow BuildGuide()
    {
        var panel = new PanelWindow(this, F.Dark, "欢迎使用", "\uE8D6", 468, test);
        int disc = F.VinylMode ? 2 : F.Cd ? 1 : 0, source = P.Linked ? 2 : 0, place = S.Desktop ? 0 : 1;
        void Show()
        {
            StackPanel GroupChoice(string[] values, int selected, Action<int> action) =>
                Group(values.Select((v, i) => panel.Button(v, () => { if (i == selected) return; action(i); Show(); }, i == selected)).ToArray());
            var album = new Border { Background = Disc.Sleeve(Disc.Default), Width = 62, Height = 62, CornerRadius = new CornerRadius(31) };
            var intro = panel.Pair("把喜欢的唱片放到桌面", disc == 2 ? "移到唱片上查看歌曲，移开自动收起。右键可以更换显示方式。" : "右键打开设置，按 B 切换完整、迷你、纯唱片或悬停黑胶。");
            intro.VerticalAlignment = VerticalAlignment.Center;
            var style = GroupChoice(["黑胶", "CD", "悬停黑胶"], disc, i => disc = i);
            var audio = GroupChoice(["本地歌曲", "导入歌单", "客户端联动"], source, i => source = i);
            var host = GroupChoice(["嵌入桌面", "悬浮"], place, i => place = i);
            panel.Page(panel.Card(Line(intro, album)),
                panel.Card(Line(panel.Label("唱片样式", 14, true), style)),
                panel.Card(Line(panel.Label("音乐来源", 14, true), audio)),
                panel.Card(Line(panel.Label("桌面模式", 14, true), host)),
                Line(panel.Label("以后也可以在设置中调整", 12, false, true), Group(panel.Button("稍后设置", panel.Close), panel.Button("开始使用", () =>
                {
                    if (disc == 2) SetLayout(PlayerLayout.HoverVinyl);
                    else
                    {
                        if (F.VinylMode) SetLayout(PlayerLayout.Full);
                        if (F.Cd != (disc == 1)) Switch();
                    }
                    SetDesktop(place == 0);
                    if (P.Linked != (source == 2)) SelectMode(source == 2);
                    panel.Close();
                    if (source == 1) ShowImport();
                    else if (source == 2) ShowPreferences(selected: SettingsPage.Link);
                    else Hint("拖入本地音乐 · 双击唱片选择文件", 5);
                }, true))));
        }
        panel.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) panel.Close(); };
        Show();
        return panel;
    }
}
