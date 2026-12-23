<p align="center">
  <img src="src/Maxxing/Assets/app.png" width="88" alt="Maxxing">
</p>

<h1 align="center">Maxxing</h1>

<p align="center">Windows 软件更新核验与外设电量工具</p>

<p align="center">
  <a href="https://github.com/bdjiaoksjs1/Maxxing/releases/latest"><img src="https://img.shields.io/github/v/release/bdjiaoksjs1/Maxxing?label=release&style=flat-square" alt="Release"></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-4f8cff?style=flat-square" alt="Platform">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/bdjiaoksjs1/Maxxing?style=flat-square" alt="License"></a>
</p>

Maxxing（迈新）是一个 Windows 桌面小工具，主要用来做两件事：更新软件前先核对本机实际版本，以及直接查看键鼠、耳机等外设的电量。单文件运行，不需要安装 .NET，也不依赖厂商驱动。

## 主要功能

### 软件更新核验

Maxxing 不自带版本库，而是把 winget 清单和本机已有的版本信息放在一起对照。版本核对明确、可以直接更新的用绿环标出，还需要再确认一下的用黄环标出，统一放在「可更新」页里。

- 图标外圈绿环可以直接勾选或一键批量更新；黄环项不参与全选，可在卡片上单独处理后尝试更新。
- 每条结果都可以展开「查看技术依据」查看判定依据。
- 支持批量更新、取消和更新记录；更新前会确认，执行中显示进度、速度和剩余时间。
- 更新后若发现旧版本目录还残留在硬盘上，会在顶部提示占用空间，可打开目录或移到回收站。
- 更新或卸载遇到文件占用时，先列出占用进程，再选择关闭、停止服务或结束进程。
- 绿色版软件单独归入「绿色版」，不参与 winget 自动更新，避免被安装版覆盖；悬停标题旁的「判定标准」可查看识别规则。

### 外设电量

不安装厂商驱动，直接通过 Windows HID 接口读取键鼠、耳机、手柄等设备的电量。

- 任务栏电量胶囊显示每台设备的电量，同品牌设备合并显示，可切换透明底或深色底。
- 提供电量历史、低电提醒、单设备阈值和 CSV 导出。
- 没有匹配到协议的设备也会列出来，标为「已连接 · 未读到电量」。

### 其他

内置待办记事（含今日进度）、使用时长统计、桌面布局备份与恢复、软件推荐（一键安装时可先选择安装盘与目录）、解除占用、AI 服务额度查看和「AI额度白嫖榜」等工具。侧边栏第一位可直接打开「AI额度白嫖榜」，查看主流 AI 平台的免费额度与领取方式；更新记录左侧直接显示对应软件的真实图标。

## 下载与使用

从 [Releases](https://github.com/bdjiaoksjs1/Maxxing/releases/latest) 下载 `Maxxing.exe`，双击运行即可。单文件、自包含，支持 Windows 10 / 11 x64，不需要单独安装 .NET。

- 首次启动会扫描本机已安装的软件，一般需要 10–30 秒。
- 点击窗口右上角的关闭按钮会最小化到系统托盘；完全退出请使用托盘菜单。
- 解除占用、调整桌面图标布局等操作需要管理员权限。
- 当前版本尚未进行代码签名，首次运行可能遇到 SmartScreen 提示，选择「更多信息 → 仍要运行」即可。

下载后可以用 Release 页面提供的 `Maxxing.exe.sha256` 校验文件完整性。

## 隐私

所有设置和历史记录都保存在本机用户目录，不会上传。程序只会在两种情况下联网：读取公开的 winget 清单，以及查询你主动配置的 AI 平台官方接口。AI 平台凭据通过 Windows DPAPI 加密后保存在本机，不会随程序或仓库分发。

## 从源码构建

需要 Windows x64 和 .NET 10 SDK。

```powershell
dotnet publish src/Maxxing/Maxxing.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o dist
```

生成的 `dist\Maxxing.exe` 可直接运行。

## Code signing policy

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Committers and reviewers: [bdjiaoksjs1](https://github.com/bdjiaoksjs1)
- Approvers: [bdjiaoksjs1](https://github.com/bdjiaoksjs1)
- Privacy policy: [隐私](#隐私)

## 更新记录

见 [Releases](https://github.com/bdjiaoksjs1/Maxxing/releases)。

## License

[GPL-3.0](LICENSE)