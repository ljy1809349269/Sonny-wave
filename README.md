<p align="center">
  <img src="assets/SonnyWave.png" width="80" alt="Sonny wave 磁带 S">
</p>

<h1 align="center">Sonny wave</h1>

<p align="center">在 Windows 桌面上，留一张会转的唱片。</p>

<p align="center">
  <strong><a href="https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.5/Sonny-wave-win-x64.zip">下载免安装版 ZIP</a></strong> ·
  <a href="https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.5/Sonny-wave-win-x64.msi">下载安装版 MSI</a> ·
  <a href="https://github.com/ljy1809349269/Sonny-wave/releases/tag/v1.0.5">1.0.5 版本说明与校验值</a>
</p>

![Sonny wave 浅色与深色毛玻璃模式。上排为黑胶唱机，下排为 CD 机](design/preview.png)

Sonny wave 把本地音乐、在线歌单和播放器控制放在同一个桌面组件里。专辑封面随唱片转动，播放时唱针落下，暂停后唱片慢慢停稳。双击完整模式的唱片就能选歌，拖入音乐文件或文件夹也可以。

## 第一次使用

**适用系统**　Windows 10 版本 2004 及以上或 Windows 11，x64。两个版本都自带 .NET 桌面运行环境，任选一个即可。

| 想怎样使用 | 操作 |
| --- | --- |
| 先试试看 | 下载 [ZIP 免安装版](https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.5/Sonny-wave-win-x64.zip)，完整解压到可写文件夹，双击 `Sonny wave.exe` |
| 选择安装位置 | 下载 [MSI 安装版](https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.5/Sonny-wave-win-x64.msi)，选好安装目录、缓存位置和桌面快捷方式，安装后从开始菜单或桌面打开 |
| 还没准备好音乐 | 先听内置的 48 秒原创片段《Sea Glass》，无需登录 |

请用上方的 Windows 下载链接。GitHub 的 **Code → Download ZIP** 提供源码。当前版本没有数字签名，Windows 可能提示未知发布者。可在[校验文件](https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.5/SHA256SUMS.txt)中核对下载内容。

### 安装、升级与卸载

1. 从托盘退出旧版，双击 MSI。默认安装在 `%LOCALAPPDATA%\Sonny wave Player`。点「浏览」选上级文件夹会自动补上程序目录名，也可以直接编辑完整路径。安装目录和缓存目录请分开。
2. 「创建桌面快捷方式」默认勾选。已有其他同名入口时会尝试使用「Sonny wave (安装版)」。取消勾选后仍可从开始菜单打开。
3. **安装版升级**直接运行新版 MSI。再次打开同版 MSI，选「卸载…」，默认保留个人数据。取消勾选后还需再次确认。静默卸载始终保留数据。
4. **免安装版升级**可在「设置 → 关于 → 版本与更新」选新版 ZIP。把同批次的 [SHA256SUMS.txt](https://github.com/ljy1809349269/Sonny-wave/releases/download/v1.0.5/SHA256SUMS.txt) 放在 ZIP 旁。从 1.0.0 的内置更新入口升级时，请先把 ZIP 改名为 `Sonny wave.zip`。从 1.0.1 起可以直接使用下载文件名。

<details>
<summary>查看安装、缓存和卸载界面</summary>

![安装选项，示例路径可编辑](design/setup.png)

![播放器中的缓存目录选择](design/cache-path.png)

![卸载时默认保留个人数据](design/uninstall.png)

![再次确认是否删除本机数据](design/confirm-erase.png)

</details>

## 开机自启动

右键唱片或托盘图标，点 **开机自启动** 即可开启，再点一次即可关闭。也可以按 **Ctrl + 逗号**，在常规设置的第一行操作。首次安装默认关闭，仅对当前 Windows 账户生效。

开启后，下次登录 Windows 会按原来的布局显示组件。独立播放保持暂停，联动模式跟随当前客户端。手动隐藏组件后，系统重复启动不会让它再次弹出。

- 显示「系统已停用」时，点常规设置中的「系统设置」，在 Windows 的「应用 → 启动」中启用 Sonny wave。
- 移动免安装版前请先关闭自启动，从新位置打开后重新开启。安装版通过 MSI 更换目录时会更新对应的启动项，卸载会移除该项。

[查看设置页](design/startup-on.png) · [唱片菜单](design/menu-player-light.png) · [托盘菜单](design/menu-tray-dark.png) · [系统已停用时的界面](design/startup-system-dark.png)

## 鼠标靠近时，再展开播放器

<p align="center">
  <img src="design/hover-vinyl.gif" width="640" alt="黑胶悬停演示，歌曲信息和控制键展开后收回">
</p>

**1.0.4** 缩短了歌名和播放键出现前的等待。鼠标移开后卡片及时收回，途中移回来就从当前位置重新展开。指针跨过唱片与卡片的空隙时，卡片会短暂保留。播放和切歌按键的悬停反馈也更快了，暂停时进度条会停在当前位置。网易云登录到期后保留「记住登录」的勾选，需要本人重新扫码才能继续使用账号。

[观看 15 秒的悬停对比视频](design/hover-response.mp4) · 同一条模拟鼠标轨迹，先原速，再半速。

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

本地歌曲可以离线听。也可以复制网易云音乐、QQ 音乐的公开歌单链接或 QQ 音乐专辑链接，回到组件按 <kbd>Ctrl</kbd> + <kbd>V</kbd>，预览后导入。在音乐库里按歌名或拼音首字母搜索，再点 ▶ 切换歌单。

**网易云推荐与红心**

登录后可查看每日推荐和推荐歌单。点击网易云歌曲的红心会尝试修改当前账号的喜欢状态。「音乐库 → 我喜欢的 → 刷新红心」可以核对手机上的修改。平台要求确认时，请按提示在官网页面核对。

**客户端联动**

在「设置 → 播放器联动」选择客户端联动。启动网易云音乐或 QQ 音乐并播放，组件可自动连接或锁定其中一个。对应客户端需要向 Windows 提供系统媒体控制会话。

<br clear="both">

登录和 QQ 音乐网页播放依赖 [Microsoft Edge WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)。在线歌曲能否播放、试听时长和会员权益由音乐平台及当前账号决定。Sonny wave 是独立开发的桌面组件，与上述平台无官方隶属关系。

### 核对和保存

QQ 音乐专辑预览会列出前三首，点「导入 N 首」保存整张专辑。**本地匹配 0 首也可以导入**，播放权限由 QQ 音乐确认。再次导入同一专辑会显示「确认更新」，不会增加重复的专辑。

若导入页提示音乐库只读，请先保留原数据。解除文件占用后，点「重新检查音乐库」。已勾选的内容会保留，恢复后再确认导入。若出现新旧记录冲突，请保留两份数据，避免覆盖备份。1.0.3 已修复最近播放满 80 首后，部分旧版音乐库被误判为只读的问题。

## 耳机和媒体键

先在 Sonny wave 独立播放一首歌。之后按耳机的播放/暂停键即可暂停，再按从原位置继续。队列中有多首可播歌曲时，可用设备支持的上一首、下一首键切歌。窗口藏到托盘或嵌入桌面也能用，无需设置全局快捷键。

Windows 会在系统媒体面板显示当前歌名、歌手和播放状态。若同时有浏览器视频或其他播放器在播放，按键可能交给其他应用。回到 Sonny wave 暂停再播放，让它重新成为正在播放的应用。切换到「客户端联动」后，耳机按键由 Windows 和对应音乐客户端处理。

## 常用快捷键

以下普通快捷键在播放器获得焦点后使用。

| 快捷键 | 操作 | 快捷键 | 操作 |
| --- | --- | --- | --- |
| 空格 | 播放或暂停 | ← / → | 上一首或下一首 |
| M | 切换黑胶与 CD | T | 切换主题 |
| B | 切换组件形态 | L | 展开或收起音乐库 |
| Q | 播放队列 | Ctrl + , | 设置 |

## 数据与备份

两个版本共用当前 Windows 用户的歌单与设置，保存在 `%LOCALAPPDATA%\Sonny wave`。只需运行一个版本。**选择删除个人数据时，免安装版共用的歌单、收藏、设置、自动备份、登录资料、日志和缓存也会清除。** 本地音乐原文件、自己导出的备份和云端歌单不受影响。

**更改缓存位置**　进入「设置 → 存储与缓存 → 缓存目录」，选择本机固定 NTFS 磁盘上的文件夹，或点「恢复默认」。保存后，从托盘退出并重新打开播放器。封面、网页缓存和网站登录资料会一起迁移到受保护的专用目录。默认封面目录为 `Cache\Covers`，默认网页目录为 `Web`。空间不足或文件被占用时，原文件会保留，可在排除问题后重启。

在「设置 → 存储与缓存」清理缓存或导出备份。备份包含歌单和本机音乐路径，请妥善保管。备份不含音频文件和网页登录凭据。反馈问题时，请隐藏二维码、账号、歌单链接和本机路径。

## 从源码构建

在 Windows x64 上用 PowerShell 7 打开项目目录。使用 .NET 10 SDK，或运行以下第一条命令把固定版本的 SDK 下载到项目的 `.tools` 目录。

```powershell
.\packaging\Prepare.ps1
.\build.ps1 -VerifyOnly
```

自检通过后，程序位于 `src\bin\standalone\Sonny wave.exe`。如需验证源码，运行 `.\verify.ps1 -Silent`。此测试使用独立数据、内存渲染和静音音频输出，需要可用的音频设备与 WebView2。桌面交互测试请在独立环境中运行。

耳机与键盘媒体键的常规回归包含在静默测试中。另可运行 `dotnet .\tests\bin\Release\net10.0-windows10.0.19041.0\WidgetChecks.dll --media-session`。它会在 Windows 系统媒体面板短暂注册本地静音测试曲，验证暂停、继续、切歌、网页音频和会话释放。测试只控制临时会话，无需登录音乐平台。

可选的联网导入测试使用环境变量 `SONNYWAVE_TEST_NETEASE_ID` 和 `SONNYWAVE_TEST_QQ_ID` 指定可公开访问的歌单数字 ID。默认静默测试无需填写。

需要制作 MSI 时，先运行 `.\packaging\Prepare.ps1 -Packaging`，再运行 `.\verify.ps1 -Silent`。使用 `.\package.ps1 -VerifiedHash (Get-FileHash -LiteralPath '.\src\bin\standalone\Sonny wave.exe').Hash` 在 `.check` 中生成并验证安装版和免安装版。安装程序使用 Windows 的 .NET Framework 4.8、WiX 4.0.6 和 [WiX DTF 5.0.2](https://www.nuget.org/packages/WixToolset.Dtf.WindowsInstaller/5.0.2)（[MS-RL](https://licenses.nuget.org/MS-RL)）。

`.\tests\SetupLifecycle.ps1 -ExerciseMsi` 会实际调用 Windows Installer，使用临时产品标识、目录、快捷方式和注册表键。已获取 `v1.0.0` 标签的仓库可追加 `-Legacy` 验证旧安装布局的升级。

第三方组件声明见 [assets](assets/) 和程序内「设置 → 关于 → 版本与更新 → 第三方许可」。
