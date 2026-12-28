using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SonnyWave;

internal static partial class UiChecks
{
    static string PlayerName(PlayerLayout mode) => mode switch
    {
        PlayerLayout.Full => "完整播放器",
        PlayerLayout.Mini => "迷你播放器",
        PlayerLayout.Disc => "纯唱片",
        PlayerLayout.HoverVinyl => "悬停黑胶",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    static string ActionName(int code) => code switch
    {
        UiKey.Previous => "上一首",
        UiKey.Play => "播放、暂停或取消加载",
        UiKey.Next => "下一首",
        UiKey.Seek => "拖动进度",
        UiKey.Disc => "唱片拖动与双击",
        UiKey.Library => "音乐库",
        UiKey.Speaker => "静音或取消静音",
        UiKey.Gain => "音量滑杆",
        UiKey.Collapse => "收起面板",
        UiKey.Back => "返回",
        UiKey.Import => "导入歌单",
        UiKey.MatchFolder => "匹配文件夹",
        UiKey.Local => "本地音乐",
        UiKey.Liked => "我喜欢的",
        UiKey.Recent => "最近播放",
        UiKey.Remove => "移除与确认移除",
        UiKey.Update => "更新歌单或专辑",
        UiKey.Search => "搜索",
        UiKey.PlayAll => "从第一首可播歌曲开始",
        UiKey.Scroll => "滚动条",
        UiKey.Filter => "可播筛选或清除搜索",
        UiKey.Account => "账号与权限",
        UiKey.Added => "新增可播",
        UiKey.Settings => "设置",
        UiKey.Queue => "播放队列",
        UiKey.Locate => "定位当前",
        UiKey.Sort => "排序",
        UiKey.Clear => "清空及二次确认",
        UiKey.Shuffle => "随机播放或切回独立",
        UiKey.Repeat => "单曲循环",
        UiKey.Platform => "前往原平台",
        UiKey.QQAccount => "QQ 账号",
        UiKey.Daily => "每日推荐",
        UiKey.PlayDaily => "播放每日推荐",
        UiKey.Suggestions => "推荐歌单",
        UiKey.Refresh => "刷新推荐",
        UiKey.SavePick => "加入音乐库或查看已存歌单",
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "unlabelled control")
    };
    static void ShelfInventory(Shelf shelf, ShelfLayout layout)
    {
        string group = "音乐库 · " + (shelf.Home ? "首页" : shelf.Picks ? "推荐歌单" : shelf.Tab == 5 ? "推荐歌单详情" : shelf.Tab == 6 ? "每日推荐" :
            shelf.List?.SourceLabel ?? shelf.Title);
        foreach (var control in layout.Controls)
            Record(group, ActionName(control.Key));
        if (shelf.Limit > 0) Record(group, ActionName(UiKey.Scroll));
        if (shelf.Count > 0)
        {
            Record(group, shelf.Catalog ? "点歌单名称查看" : "歌曲行与播放图标");
            Record(group, shelf.Catalog ? "从歌单播放" : "收藏与取消收藏");
        }
    }
    static void SaveInventory()
    {
        string[] rows = [
            "# Sonny wave 界面检查清单",
            "",
            $"由 `--ui` 检查生成，版本为 **{ReleaseInfo.Version}**。同一入口在不同主题、显示区域和状态下会重复检查，表内按界面合并同名项目。",
            "",
            "| 检查范围 | 验证记录 |",
            "| --- | --- |",
            $"| [播放器](ui-actions.png) | {playerLayouts} 组外观和缩放组合，{playerPoints} 个中心与边缘点 |",
            $"| [五行列表](queue.png) | {shelfStates} 个列表与屏幕状态，{shelfPoints} 个位置，含 {overlayLayouts} 个[小屏布局](ui-compact-queue.png) |",
            $"| [窗口和工具栏](appearance.png) | {dialogStates} 个布局，{checkedControls} 次控件检查，其中 {disabledControls} 次禁用状态，{dialogProbes} 个位置 |",
            $"| [菜单](menu-tray-light.png) | {menuSurfaces} 个菜单界面，{menuActions} 次命令绑定，{menuBranches} 次子菜单检查，{menuProbes} 个位置 |",
            "",
            "检查使用程序自己的 WPF 渲染器、控件树、事件和模拟数据。每个可见操作按钮都检查绑定和命中区域，禁用项检查说明。部分操作另行验证数据变化、返回、取消和重复提交。上下文菜单会检查展开分支和滚动后的项目。",
            "",
            "开机自启动另有独立测试，使用隔离的注册表项核对设置页、唱片和托盘菜单。不会为了测试而修改真实启动项、替换用户备份、控制其他应用、登录或退出真实账号。Windows 文件选择框和音乐平台网页内部控件由各自系统提供。",
            "",
            "## 界面与操作",
            "",
            "| 界面或状态 | 控件与操作 |",
            "| --- | --- |",
        ];
        var data = inventory.Select(pair => $"| {pair.Key.Replace("/", " › ")} | {string.Join("、", pair.Value)} |");
        File.WriteAllLines(Path.Combine(".check", "ui-controls.md"), rows.Concat(data), new UTF8Encoding(false));
    }
}
