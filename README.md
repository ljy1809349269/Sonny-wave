<p align="center">
  <img src="assets/SonnyWave.png" width="80" alt="Sonny wave 磁带 S">
</p>

<h1 align="center">Sonny wave</h1>

<p align="center">在 Windows 桌面上，留一张会转的唱片。</p>

<p align="center">
  <strong><a href="https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.0/Sonny-wave-win-x64.zip">下载免安装版 ZIP</a></strong> ·
  <a href="https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.0/Sonny-wave-win-x64.msi">下载安装版 MSI</a> ·
  <a href="https://github.com/ljy1809349269/Sonny-wave/releases/tag/v1.0.0">1.0.0 版本说明与校验值</a>
</p>

![Sonny wave 浅色与深色毛玻璃模式。上排为黑胶唱机，下排为 CD 机](design/preview.png)

Sonny wave 把本地音乐、在线歌单和播放器控制放在同一个桌面组件里。专辑封面随唱片转动，播放时唱针落下，暂停后唱片慢慢停稳。双击完整模式的唱片就能选歌，拖入音乐文件或文件夹也可以。

## 第一次使用

**适用系统**　Windows 10 版本 2004 及以上或 Windows 11，x64。两个版本都自带 .NET 桌面运行环境，任选一个即可。

| 想怎样使用 | 操作 |
| --- | --- |
| 先试试看 | 下载 [ZIP 免安装版](https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.0/Sonny-wave-win-x64.zip)，完整解压到可写文件夹，双击 `Sonny wave.exe` |
| 从开始菜单打开 | 下载 [MSI 安装版](https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.0/Sonny-wave-win-x64.msi)，安装后在开始菜单搜索 Sonny wave |
| 还没准备好音乐 | 先听内置的 48 秒原创片段《Sea Glass》，无需登录 |

请用上方的 Windows 下载链接。GitHub 的 **Code → Download ZIP** 提供源码。当前版本没有数字签名，Windows 可能提示未知发布者。可在[校验文件](https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.0/SHA256SUMS.txt)中核对下载内容。

## 鼠标靠近时，再展开播放器

<p align="center">
  <img src="design/hover-vinyl.gif" width="640" alt="黑胶悬停演示，歌曲信息和控制键展开后收回">
</p>

右键唱片，选择 **组件形态 → 悬停黑胶**。移上去就能看歌名、切歌或打开队列。靠近屏幕边缘时，面板会朝有空间的一侧展开。想让唱片常驻桌面，在 **桌面与位置** 里启用嵌入桌面，按下 <kbd>Win</kbd> + <kbd>D</kbd> 也能看见它。

- **外观**　黑胶与 CD 可切换，支持浅色、深色、跟随系统和专辑取色。完整、迷你、纯唱片和悬停黑胶四种形态可以随时换。
- **操作**　拖动唱片调整位置，按住 <kbd>Ctrl</kbd> 滚动鼠标改变大小。右键打开设置。如果暂时找不到组件，在托盘右键选择「显示在主屏」。
- **动效**　在「设置 → 外观与动效」选择精致、节能或关闭动效。

<details>
<summary>展开查看音量控制、不同形态和深浅主题</summary>

![黑胶与 CD 的音量、迷你形态、纯唱片和悬停控制](design/ui-actions.png)

</details>

## 从哪里听歌

<img src="design/recommend-daily.png" align="right" width="248" alt="示例数据演示每日推荐、播放权限与五行歌曲列表">

**独立播放**  
本地歌曲可以离线听。也可以复制网易云音乐或 QQ 音乐的公开歌单链接，回到组件按 <kbd>Ctrl</kbd> + <kbd>V</kbd>，预览后导入。在音乐库里按歌名或拼音首字母搜索，再点 ▶ 切换歌单。

**网易云推荐与红心**  
登录后可查看每日推荐和推荐歌单。点击网易云歌曲的红心会尝试修改当前账号的喜欢状态。「音乐库 → 我喜欢的 → 刷新红心」可以核对手机上的修改。平台要求确认时，请按提示在官网页面核对。

**客户端联动**  
在「设置 → 播放器联动」选择客户端联动。启动网易云音乐或 QQ 音乐并播放，组件可自动连接或锁定其中一个。对应客户端需要向 Windows 提供系统媒体控制会话。

<br clear="both">

登录和 QQ 音乐网页播放依赖 [Microsoft Edge WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)。在线歌曲能否播放、试听时长和会员权益由音乐平台及当前账号决定。Sonny wave 是独立开发的桌面组件，与上述平台无官方隶属关系。

## 常用快捷键

播放器获得焦点后使用。

| 快捷键 | 操作 | 快捷键 | 操作 |
| --- | --- | --- | --- |
| 空格 | 播放或暂停 | ← / → | 上一首或下一首 |
| M | 切换黑胶与 CD | T | 切换主题 |
| B | 切换组件形态 | L | 展开或收起音乐库 |
| Q | 播放队列 | Ctrl + , | 设置 |

## 数据与备份

歌单、设置和缓存保存在当前 Windows 用户的 `%LOCALAPPDATA%\Sonny wave`。两个版本共用这份数据，请一次使用一个入口。卸载后仍保留数据。

在「设置 → 存储与缓存」清理缓存或导出备份。备份包含歌单和本机音乐路径，请妥善保管。备份不含音频文件和网页登录凭据。反馈问题时，请隐藏二维码、账号、歌单链接和本机路径。

## 从源码构建

在 Windows x64 上用 PowerShell 7 打开项目目录。使用 .NET 10 SDK，或运行以下第一条命令把固定版本的 SDK 下载到项目的 `.tools` 目录。

```powershell
.\packaging\Prepare.ps1
.\build.ps1 -VerifyOnly
```

自检通过后，程序位于 `src\bin\standalone\Sonny wave.exe`。如需验证源码，运行 `.\verify.ps1 -Silent`。此测试使用独立数据、内存渲染和静音音频输出，需要可用的音频设备与 WebView2。桌面交互测试请在独立环境中运行。

可选的联网导入测试使用环境变量 `SONNYWAVE_TEST_NETEASE_ID` 和 `SONNYWAVE_TEST_QQ_ID` 指定可公开访问的歌单数字 ID。默认静默测试无需填写。

第三方组件声明见 [assets](assets/) 和程序内「设置 → 关于 → 版本与更新 → 第三方许可」。
