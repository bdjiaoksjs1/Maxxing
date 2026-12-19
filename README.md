# Maxxing

Windows 上的软件更新核验、外设电量、解除占用与 AI 额度工具。它不自带版本库，而是把 winget 清单、软件自己留下的版本信息、主程序文件版本和注册表安装记录放在一起比对；对不上就标「待确认」，不硬塞进「可更新」。

## 两个版本

| 版本 | 发布位置 | 初始状态 | 数据目录 |
| --- | --- | --- | --- |
| **开发版** | Releases 里的 `Maxxing-Dev.exe`，给所有用户下载 | 全新空白状态：不读取、不迁移任何旧数据；AI 额度平台全部未配置，需要自己登录或填写凭据 | `%LOCALAPPDATA%\MaxxingDev` |
| **正常版** | 作者本机自用，不对外发布 | 保留本机已有数据，自动读取本机的 WorkBuddy / DeepSeek Harness 数据并迁移旧版历史 | `%LOCALAPPDATA%\Maxxing` |

仓库里只有源码和程序，不含任何作者本机的设置、历史、会话、设备信息、截图或凭据；凭据只保存在用户自己电脑的应用数据目录里，不会上传，也不会随安装包分发。

## 能做什么

- **更新核验**：每一条都写明版本依据，可展开看完整证据链。结果分「可更新 / 待确认 / 已拦截误报」。被拦截的误报如果是因为注册表登记版本落后，卡片右侧有「修复」：把实际版本写回卸载登记，winget 下次就不会再报。
- **绿色版识别**：程序在独立目录、卸载注册表没有指向它（比较前先把目录链接展开成真实路径），MSI 安装记录里同名同版本的也算已安装，目录内没有卸载程序、不是更新暂存目录（App.new-{GUID} 等），才收进「绿色版」并在更新时跳过；同名的安装版本还在时，只有一个孤立 exe 的目录按安装包处理；顶层只有便携启动器时，会在子目录里找真正的主程序。
- **解除占用**：更新或卸载卡在“程序正在运行”时，先查清是哪个进程或服务占着目标，再由你勾选处理。流程是温和关闭 → 停止服务 → 强制结束，处理完自动复查文件锁。
- **占用哨兵**：把常被占用的安装目录加进守护清单，Maxxing 在后台盯着。发现有程序占住，右下角弹一张卡片，点一下就结束，不用记进程名。
- **外设电量**：Maxxing 通过 Windows HID 接口直接向设备查询，内置 56 个厂商协议驱动以及 Windows 标准电池页、蓝牙电量、通用 HID 回退；支持电量时间线、充电记录、掉电估算、电池健康、低电分层提醒和任务栏电量胶囊。
- **使用时长**：按前台窗口计时，键鼠空闲超过两分钟自动暂停。看今天、本周、全部的排行，24 小时分布和分类占比，可导出 CSV。
- **桌面布局**：读取每个桌面图标的真实坐标，换分辨率后按名称写回并重新读取验证；可开启分辨率变化后自动还原。
- **AI 额度**：覆盖 20 个常见 AI Agent 平台。点击任意平台可配置：填写 API Key / 登录令牌、选择本机数据目录，或把没有公开额度接口的平台标记为已配置。
  - 实时读取：WorkBuddy、DeepSeek Harness、豆包（火山方舟 Coding Plan / arkcli）、Codex、Gemini、Claude Code、GitHub Copilot、Cursor、Kimi、OpenRouter。
  - 平台名录：通义千问、智谱 GLM、MiniMax、Grok、Windsurf、TRAE CN、Qoder、腾讯 CodeBuddy、Antigravity、Cline，检测到本机客户端或凭据后归入，也可以手动配置。
  - 每个平台都有品牌彩色 Logo；任务栏右下角胶囊显示已获取的平台额度，悬停看明细，左键打开页面，右键可刷新、隐藏或退出。
- **软件推荐**：常用工具清单，写清用途与官网，并检查本机装没装、版本多少。

## 怎么用

1. 从 Releases 下载 `Maxxing-Dev.exe`（v3.0.0），双击运行。单文件、自包含，不需要装 .NET。
2. 首次打开会自动扫描本机软件，通常 10–30 秒。
3. 打开「AI 额度」，点击想用的平台（例如 Kimi、OpenRouter、Codex 或 WorkBuddy），按弹窗提示登录或粘贴凭据，点「保存并刷新」即可点亮。
4. 结束受保护以外的进程、写桌面图标坐标这类动作，都需要管理员权限才生效。

## 判定规则

- 实际安装版本按可信度取证：应用热更新状态 → 应用版本清单（manifest.json / app.asar）→ 版本目录（versions/5.13.2）→ 主程序 exe 文件版本 → 注册表 DisplayVersion。
- 有应用自身证据时以它为准，注册表只作参考——自更新软件常常不更新注册表。
- 实际版本等于或高于清单版本：拦截为误报。
- 版本号读不出，或疑似占位版本（如 1.0.0.0 对 26334.x）：放进待确认。
- 只拿到文件版本且文件日期晚于清单发布、版本号却更小：放进待确认，不下结论。

## 做不到的事

- winget 清单本身可能滞后，仓库没更新时 Maxxing 也查不到新版本。
- 装在非常规目录、又没有注册表记录的软件，只能标「未检测到」，不能说没装。
- 网站使用时长不拆分：只按程序记，不区分浏览器里开了哪个站。
- 结束系统服务、驱动类进程有风险，Maxxing 会拦下受保护项，其余要你自己判断。
- 部分平台（通义千问、智谱 GLM、MiniMax、Grok、Windsurf、TRAE CN、Qoder、腾讯 CodeBuddy、Antigravity、Cline）没有公开的个人额度接口，只显示本机安装、凭据配置状态或手动标记，不会编造额度数字。

## 隐私

- 所有数据留在本机应用数据目录，开发版为 `%LOCALAPPDATA%\MaxxingDev`，正常版为 `%LOCALAPPDATA%\Maxxing`。
- AI 平台凭据只保存在本机的 `ai-provider-config.json`，只用于向你配置的平台官方接口发起额度查询，不上传到任何第三方服务器。
- 扫描过程只读本机信息与公开的 winget 仓库，不上传任何内容；仓库与 Release 不包含作者的本地数据。

## 源码与构建

```
src/ClearLens/            # WPF 项目，目标 net10.0-windows
  Services/               # 扫描、核验、占用、电量、使用时长、桌面布局、额度
  Dialogs/                # 应用内对话框与平台配置窗口
  Models/
  MainWindow.xaml(.cs)
```

```powershell
# 开发版（公开 Release 用）
dotnet publish src/ClearLens/ClearLens.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:Edition=Dev -o dist-dev

# 正常版（自用）
dotnet publish src/ClearLens/ClearLens.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -o dist
```

自测命令（结果写到 `%TEMP%\ClearLens_unittest.json`）：

```powershell
Maxxing-Dev.exe --unittest        # 144 条规则单测
Maxxing-Dev.exe --quota-test      # 探测 20 个平台额度并输出 JSON
Maxxing-Dev.exe --battery-test    # 实测本机 HID 电量并输出 JSON
Maxxing-Dev.exe --usage-test      # 只读额度汇总
Maxxing-Dev.exe --layout-test     # 只读桌面图标坐标
Maxxing-Dev.exe --occupancy-test  # 只读占用诊断
```

## 更新日志

**v3.0.0**
- 新增 **开发版 / 正常版** 两套构建：开发版使用独立数据目录、全新空白起步、不迁移旧数据，AI 平台需要逐个配置；正常版保留本机原有数据与自动读取。
- AI 额度 20 个平台全部支持点击配置：弹窗填写 API Key / 访问令牌、选择 WorkBuddy / DeepSeek 数据目录、或标记为已配置，保存后立即强制刷新并显示结果；所有平台卡片与「更多平台」条目都可点击。
- 凭据只保存在本机 `ai-provider-config.json`，不会上传；清除仓库中的个人截图、个人路径与测试用例中的本机目录，重写 Git 历史。
- 平台配置说明、颜色 Logo、任务栏胶囊与原有功能保持一致；单测 144 条。

**v2.9.0**
- AI 额度平台从 5 个扩到 20 个，新增 Claude Code、GitHub Copilot、Cursor、Kimi、OpenRouter 实时探测与 10 个常见平台名录。
- 额度总览分成「实时额度」大卡片与「更多平台」紧凑列表；所有平台使用品牌彩色 Logo。
- 绿色版判定修正：MSI 安装记录按同名同版本识别为已安装；顶层只有便携启动器时向子目录查找真正主程序。

**v2.8.1** 任务栏电量 / AI 额度胶囊去掉分隔点，改用品牌 Logo + 数值。

**v2.8.0** 更新、释放占用与扫描遮罩重做为图形化进度与完成界面；新增 Codex / Gemini / 豆包方舟实时额度与任务栏 AI 额度胶囊；任务栏胶囊支持悬停明细与右键菜单；界面长说明收进悬停提示；适配 Windows 10。

**v2.7.0** 外设电量重做为原生 HID 直读引擎；新增电量时间线、充电记录、掉电估算、电池健康与低电提醒。

**v2.6.x** 绿色版判定重做（目录链接展开、更新暂存目录、孤立 exe）；新增占用哨兵与使用时长页；系统提示框改用应用内样式。

**v2.5.x** 品牌从 ClearLens 统一为 Maxxing。

**v2.4.0** 新增软件推荐、桌面布局、AI 额度。 **v2.3.0** 新增外设电量。 **v2.2.0** 新增解除占用。

## License

GPL-3.0。外设电量驱动由 krisgfx9/Wireless-Device-Battery-Monitor（BatteryHub，GPL-3.0）移植并改写为 C#，按 GPL-3.0 分发。