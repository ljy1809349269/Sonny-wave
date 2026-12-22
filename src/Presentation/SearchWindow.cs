using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static SonnyWave.PanelWindow;

namespace SonnyWave;

internal sealed partial class Widget
{
    void SearchTracks() => BuildSearch().ShowDialog();

    internal PanelWindow BuildSearch()
    {
        var s = Drawer;
        var box = new PanelWindow(this, F.Dark, s.Net ? "搜索网易云歌单" : "搜索音乐", "\uE721", 254, test);
        var input = new TextBox
        {
            Text = s.Filter,
            MaxLength = 120,
            FontSize = 16,
            Padding = new Thickness(4, 7, 4, 7),
            Foreground = box.Ink,
            Background = Brushes.Transparent,
            CaretBrush = box.Ink,
            BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(input, "歌曲、歌手、专辑或拼音首字母");
        var count = box.Label("", 13, true, true);
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        var clear = box.Button("清空", () => { input.Clear(); input.Focus(); });
        var confirm = box.Button("完成", null, true);
        var cancel = box.Button("取消", box.Close);
        var label = box.Label("输入歌名、歌手、专辑或拼音首字母，边输入边筛选。", 13, false, true);
        label.Margin = new Thickness(1, 0, 0, 12);
        var line = Line(input, clear);
        var card = box.Card(line, 11);
        card.BorderThickness = new Thickness(1);
        input.GotKeyboardFocus += (_, _) => card.BorderBrush = box.Accent;
        input.LostKeyboardFocus += (_, _) => card.BorderBrush = null;
        box.Page(label, card, Line(count, Group(cancel, confirm)));
        if (!test)
        {
            double z = S.Zoom;
            var center = s.Dock is { } panel ?
                new Vector(panel.Box.X + panel.Box.Width / 2, panel.Box.Y + panel.Box.Height / 2) :
                new Vector(F.DesignWidth / 2, F.DesignHeight / 2);
            box.PlaceAt(PlayerOrigin + center * z);
        }
        s.Remember();
        var before = (s.Filter, s.Target, s.Scroll, s.KeyboardRow);
        int version = s.SelectionVersion;
        bool closing = false, accepted = false;
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        void Explain()
        {
            count.Text = s.Filter.Length == 0 ? $"共 {s.Count:N0} 首" :
                s.Count == 0 ? "暂无结果，试试其他关键词" : $"找到 {s.Count:N0} 首";
            Available(clear, input.Text.Length > 0, "搜索框已清空");
        }
        void Apply()
        {
            debounce.Stop();
            if (s.SelectionVersion != version) return;
            string next = input.Text.Trim();
            if (s.Filter != next)
            {
                s.Filter = next; s.Target = s.Scroll = 0;
                s.Refilter(); Wake();
            }
            Explain();
        }
        void Accept() { accepted = true; box.Close(); }
        Explain();
        confirm.Bind(Accept);
        debounce.Tick += (_, _) => Apply();
        input.TextChanged += (_, _) =>
        {
            if (closing) return;
            Available(clear, input.Text.Length > 0, "搜索框已清空");
            debounce.Stop(); debounce.Start();
        };
        box.Closing += (_, _) =>
        {
            closing = true; debounce.Stop();
            if (version != s.SelectionVersion) return;
            if (accepted || box.DialogResult == true) { Apply(); return; }
            (s.Filter, s.Target, s.Scroll, _) = before;
            s.Refilter(); s.KeyboardRow = before.KeyboardRow < s.Count ? before.KeyboardRow : -1;
            Wake();
        };
        box.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Return) { e.Handled = true; Accept(); }
            else if (e.Key == Key.Escape) { e.Handled = true; box.Close(); }
        };
        return box;
    }
}
