# SuperAssist IME for Windows

[1.6.4 个人学习热更新](../docs/superassist-releases/windows-1.6.4.md) · [下载 Windows 1.6.3 安装程序](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/windows-1.6.3/SuperAssist-IME-1.6.3-windows-x64.exe) · [安装与升级](../docs/installation.md) · [测试与限制](../docs/superassist-releases/windows-1.6.3.md)

工具栏与独立卡片的布局详见[桌面设计说明](FLUENT.md)。

Windows 10/11 x64 安装包包含 32 位与 64 位 TSF 前端、独立的 x64 拼音后台和桌面助手。使用 Win + 空格切换输入法。桌面助手可以从开始菜单启动。关掉窗口会收到通知区，右键图标可以打开各个工具或完全退出。

| 操作 | 从哪里开始 |
| --- | --- |
| 选择悬浮工具 | 更多 → 自定义工具栏，勾选工具、上下移动后保存。拖动点阵可移动整栏 |
| 翻译与校对 | 点「译」打开上下对照。离线支持中英双向。DeepSeek 整句校译最多调用三次，可能收费 |
| 设置全拼、双拼、候选显示、模糊音和本机学习 | 输入与学习。保存后稍等片刻，再开始一轮输入 |
| 复制文字到手机或从手机接收 | [剪贴板配对指南](companion/Clipboard/README.md)。文字同步默认关闭 |
| 保存常用回复、导入产品资料、复制 PDF 单页 | [资料库与附件](companion/Library/README.md)。两个库存储和启用分开，连接网盘前检查资料范围 |
| 双向翻译、核对报价、朗读英文 | 在翻译与 AI 中写草稿，或在通知区选择翻译剪贴板文字。停顿后本地预览，联网 AI 需要点发送 |
| 说话转文字 | 打开语音听写，在下方查看实时译文 |

新版在本机学习。可单独开启预设单字和词组偏好同步，详见[同步范围](companion/Library/README.md)。不会自动同步输入历史。可以从用户选定的文件夹导入兼容的 `confirmed-phrases.tsv`、`correction-history.tsv` 和 `personal-history.tsv`。只补入目标目录缺少的文件，跳过无效行、敏感标记和已有文件。导入前请切到其他键盘。请勿在 Issue 上传个人记录、配对码、客户资料或服务令牌。

## 桌面助手 1.6.3

- 悬浮工具栏忽略意外的关闭请求。需要隐藏时使用「更多 → 隐藏工具栏」，需要退出时使用通知区的「退出桌面助手」。
- 启动异常与运行中断分别处理。运行异常最多自动重启一次。诊断日志只存放在本机，详见[验证记录](../docs/superassist-releases/windows-1.6.3.md)。
- 1.6.2 起，同一筛选条件下刷新剪贴板会保留选中记录。自动写入新手机截图需要在剪贴板设置中单独授权，允许覆盖后会改变下一次 Ctrl+V 粘贴的内容。设置按本机和账号保存。

## 桌面助手 1.6.1

- 悬浮工具栏「Ω」打开符号大全。选择分类后滚轮翻页。连接原输入框时单击输入，右键复制。无法连接时可复制。最近使用的符号仅本次运行保留，可从自定义工具栏移除按钮。
- 剪贴板通过「视图」或 Ctrl + 滚轮切换紧凑列表、标准列表、详细卡片、缩略图网格和大图预览。本机记住布局，附件和文字仍按时间混排。空格打开所选内容。

## 桌面助手 1.6.0

- 中文选字时，按数字行的 `-` 和 `=`、Page Up 和 Page Down，或点击候选窗翻页。每页最多 9 个原生候选，另有个人词、纠错和英文补全。临时词表也可翻页。选中文本后直接打拼音，确认才替换，取消保留原文。
- 中文模式忽略 Caps Lock，Esc 下方的键输入「·」。切换其他输入法后，独立工具仍可用。每次打开手写板都在当前鼠标所在屏幕置顶，可点图钉临时取消。
- 截图默认为 Ctrl+Shift+F3，可在自定义工具栏修改。先打开右键菜单，再按热键。支持调整选区、画笔、箭头、打码、文字、识字、翻译和贴图。识别依赖 Windows OCR 语言包，受保护的区域可能无法截取。
- 独立听写支持本机中英实时互译。说话人分组是估计结果。录音保存默认关闭，开启后会在 `%LOCALAPPDATA%\SuperAssist\Dictation` 分卷写入音频、原文和译文。文件未另行加密，不自动清理，录音约每小时 115 MB。请先征得参与者同意。浮栏短听写和记事本不自动录音存档。
- 剪贴板按时间混排文字和附件。手机截图自动进入系统剪贴板需单独开启，允许覆盖当前剪贴板另有开关。Win+V 是否保留由 Windows 历史设置和大小限制决定。网盘仅有索引的附件先手动下载。
- 百度跨网文字同步需要两端在资料库授权同一百度账号。在电脑剪贴板设置中开启百度网盘文字同步、应用并显示同步码。手机在剪贴板同步中扫码加入跨网络同步组。仅同步重新复制的普通文字，每台设备只保留最近一条加密内容。附件同步另行设置。

## 桌面助手 1.5.4

设置、记事本、翻译、剪贴板、资料库、语音听写和鼠标手写分别使用独立窗口。关闭工具会隐藏窗口，退出桌面助手会清除未保存的草稿。可从工具栏「⋯」或托盘右键菜单打开。动效遵循 Windows 的动画开关。

- 点「鼠标手写」笔形图标用鼠标写一个字，松笔识别，点击候选组合。上屏前会核对原来的输入框，无法确认时请复制。识别使用 Windows 本机的简体中文手写组件。原默认布局会显示「写」，自定义过的布局可从更多工具添加。
- 点麦克风后，支持连续组合的编辑器会显示实时听写预览，其他编辑器回退到浮栏预览。再点结束，右键取消。每次最长五分钟。上屏前再次检查焦点与拼音组合状态。长于 4096 个 UTF-16 单元的结果转入听写草稿。
- 默认本机识别、断句和末字复核。在「语音听写」配置并保存 AI 服务，勾选「结束后 AI 校对整段」可在本次运行中为两个听写入口启用整段纠错。仅结束时提交本次识别文字，可能收费。关闭开关或修改已保存的服务会撤销授权。超长、超时、离线或校验未通过时使用本地听写。更动报价、交期等信息前仍需人工核对。
- 打开「剪贴板 → 记录与同步」或「资料库 → 同步设置」可查看连接状态。安装或打开工具不会自动导入旧版账号、剪贴板存档和资料。更新不会主动开启同步。

## Building from source

Use a fresh checkout with PowerShell 7.3+, Python 3.10+, MinGW-w64 g++ and windres on PATH, Visual Studio 2022 Build Tools with x86 and x64 C++ tools and Windows SDK, and Inno Setup 6. The reference build uses the default Visual Studio Build Tools location. Use `-Compiler` to specify another ISCC.exe path.

1. Extract the official [librime 1.18.0 MSVC x64](https://github.com/rime/librime/releases/tag/1.18.0) runtime and deployer to the same folder. [build_index.py](build_index.py) checks both SHA-256 hashes. The ranking index uses the base Pinyin dictionary, [project vocabulary and glossary](vocabulary/NOTICE.md) and the repository's MIT-licensed [LCCC-base word frequencies](../app/src/main/assets/association/LCCC-LICENSE-and-source.md).
2. Extract the [Microsoft .NET SDK 9.0.321 win-x64 ZIP](https://builds.dotnet.microsoft.com/dotnet/Sdk/9.0.321/dotnet-sdk-9.0.321-win-x64.zip) into a dedicated SDK folder. Place the original archive at `sdk.zip` inside that folder. [Build-Desktop.ps1](Build-Desktop.ps1) checks the archive and launcher, extracts the three shared frameworks, and publishes the companion with a private runtime. No system-wide .NET installation is required by the installer.
3. Prepare an input directory matching [inputs.json](companion/inputs.json). See [translation and inference libraries](companion/Translation/NOTICE.md) and [voice](companion/Translation/Voice/NOTICE.md) for upstream sources. Include the original licenses. Alternatively, point `-Inputs` at the released installation's `settings` directory. Only the pinned external inputs are consumed. The desktop app and PDF helper are compiled locally.
4. From the repository root, use an empty staging folder and run the following commands.

```powershell
pwsh -NoProfile -File .\windows\Build-Desktop.ps1 -SdkRoot C:\tools\dotnet9 -Inputs C:\tools\inputs -Output C:\build\superassist-desktop
pwsh -NoProfile -File .\windows\Build.ps1 -Runtime C:\tools\rime\dist\bin -Python python -DesktopRoot C:\build\superassist-desktop
python .\windows\smoke.py
python .\windows\pressure.py --cycles 1200
```

The resulting file is `windows/distribution/SuperAssist-IME-1.6.1-windows-x64.exe`. The build checks offline translation, history import, the registration state model and file inventory without registering anything on the development machine. To test only the native input components, use `Build.ps1 -NativeOnly -Runtime C:\tools\rime\dist\bin`. The backend tests redirect both application data directories to temporary profiles.

[Translation checks](companion/Translation/tests/README.md) · [Clipboard checks](companion/Clipboard/README.md) · [Library checks](companion/Library/README.md) · [Third-party notices](NOTICE.md) · [librime and dependency sources](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SuperAssist-Windows-sources.zip)

## 记事本与资料库

- 悬浮栏的「记事本」支持 5 万字。若已自定义工具栏，可在「自定义工具栏」中勾选。系统自带的记事本另列为「系统记事本」。
- 草稿在本机使用当前 Windows 账户加密保存。停止输入约 6 秒后，非空正文作为 UTF-8 TXT 文件存入常用资料库，沿用已有同步授权。附件与普通资料文件具有相同的可见范围，文件标题取自正文开头。清空输入区不会删除已经归档的文件。用「打开」查看资料库中的笔记。
- 「日程」支持一次、每天、工作日（周一到周五）和每周。提醒只在本电脑执行，正文不会自动加到通知中。请保持托盘助手运行，退出或休眠后会在下次启动或恢复时补报。Windows 通知设置可能影响横幅。
- 点「AI 摘要」或「润色」会把正文发送到翻译窗口配置的 AI 接口，长文可能分多次请求并计费。核对预览后可复制或替换。
- 资料库可切换视图、排序。预览 PDF 时可滚动阅读、输入页码回车跳转，右键页面可复制为图片或单页 PDF 文件。导出的单页为图像版，不含原文的链接、可检索文字或数字签名。

## 1.5.4 的笔记、剪贴板和提醒

- 剪贴板的「图文与文件」支持手动开启本次会话记录。文件组保留原路径，移动或删除原件可能导致无法粘贴。会话列表上限 32 项，图像和文字估算合计上限 96 MB。网页富文本以 HTML 剪贴板格式保留，预览只展示纯文字。网盘附件沿用独立授权与限制。
- 记事本从「听写」使用本机默认麦克风，结束后写入光标位置。可以直接粘贴截图、复制的图片或 MP4 文件，也可以点「插图/视频」。在正文中查看图片、播放视频，支持撤销。旧笔记沿用原附件。图片和视频单独存入常用资料库，不要删除仍需使用的附件。导出自包含 HTML 支持 PNG、JPEG、WebP、GIF 和 MP4，附件合计不超过 48 MiB。请先预览核对内容。
- 安卓从常用资料库进入记事本。长按输入法空格听写。排版分享生成本地文件，附件合计不超过 16 MiB，不会自动发布到公网。客户需使用支持本地 HTML 和相应视频编码的阅读器。正文与附件跟随相同的资料库同步设置。跨端查看请在同步完成后点「打开」。
- AI 提取日程会发送当前笔记到已配置的服务，时间按本地时区解析，缺失时间暂定 09:00。只会添加用户勾选并确认的项目。提醒仅在创建它的设备上触发。Windows 使用系统提示音，安卓使用闹钟通知渠道，需要允许通知，省电策略可能推迟到达。
