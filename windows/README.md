# SuperAssist IME for Windows 1.4.0

[下载 Windows 安装程序](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/windows-v1.4.0/SuperAssist-IME-1.4.0-windows-x64.exe) · [安装与升级](../docs/installation.md) · [测试与限制](../docs/superassist-releases/windows-1.4.0.md)

Windows 10/11 x64 安装包包含 32 位与 64 位 TSF 前端、独立的 x64 拼音后台和桌面助手。使用 Win + 空格切换输入法。桌面助手可以从开始菜单启动。关掉窗口会收到通知区，右键图标可以打开各个工具或完全退出。

| 操作 | 从哪里开始 |
| --- | --- |
| 选择悬浮工具 | 更多 → 自定义工具栏，勾选工具、上下移动后保存。拖动点阵可移动整栏 |
| 翻译与校对 | 点「译」打开上下对照。离线支持中英双向。DeepSeek 整句校译最多调用三次，可能收费 |
| 设置全拼、双拼、候选显示、模糊音和本机学习 | 输入与学习。保存后稍等片刻，再开始一轮输入 |
| 复制文字到手机或从手机接收 | [剪贴板配对指南](companion/Clipboard/README.md)。文字同步默认关闭 |
| 保存常用回复、导入产品资料、复制 PDF 单页 | [资料库与附件](companion/Library/README.md)。两个库存储和启用分开，连接网盘前检查资料范围 |
| 双向翻译、核对报价、朗读英文 | 在翻译与 AI 中写草稿，或在通知区选择翻译剪贴板文字。停顿后本地预览，联网 AI 需要点发送 |
| 说话转文字、从产品图中摘录参数 | 语音听写或图片识字。可将结果转到翻译页，复制后手动粘贴 |

新版在本机学习。可单独开启预设单字和词组偏好同步，详见[同步范围](companion/Library/README.md)。不会自动同步输入历史。可以从用户选定的文件夹导入兼容的 `confirmed-phrases.tsv`、`correction-history.tsv` 和 `personal-history.tsv`。只补入目标目录缺少的文件，跳过无效行、敏感标记和已有文件。导入前请切到其他键盘。请勿在 Issue 上传个人记录、配对码、客户资料或服务令牌。

## Building from source

Use a fresh checkout with PowerShell 7.3+, Python 3.10+, MinGW-w64 g++ and windres on PATH, Visual Studio 2022 Build Tools with x86 and x64 C++ tools and Windows SDK, and Inno Setup 6. The reference build uses the default Visual Studio Build Tools location. Use `-Compiler` to specify another ISCC.exe path.

1. Extract the official [librime 1.18.0 MSVC x64](https://github.com/rime/librime/releases/tag/1.18.0) runtime and deployer to the same folder. [build_index.py](build_index.py) checks both SHA-256 hashes. The ranking index uses the base Pinyin dictionary, [project vocabulary and glossary](vocabulary/NOTICE.md) and the repository's MIT-licensed [LCCC-base word frequencies](../app/src/main/assets/association/LCCC-LICENSE-and-source.md).
2. Extract the [Microsoft .NET SDK 9.0.321 win-x64 ZIP](https://builds.dotnet.microsoft.com/dotnet/Sdk/9.0.321/dotnet-sdk-9.0.321-win-x64.zip) into a dedicated SDK folder. Place the original archive at `sdk.zip` inside that folder. [Build-Desktop.ps1](Build-Desktop.ps1) checks the archive and launcher, extracts the three shared frameworks, and publishes the companion with a private runtime. No system-wide .NET installation is required by the installer.
3. Prepare an input directory matching [inputs.json](companion/inputs.json). See [translation and inference libraries](companion/Translation/NOTICE.md), [voice](companion/Translation/Voice/NOTICE.md), and [OCR](companion/Translation/Ocr/NOTICE.md) for upstream sources. Include the original licenses. Alternatively, point `-Inputs` at the released installation's `settings` directory. Only the 38 pinned external inputs are consumed. The desktop app and PDF helper are compiled locally.
4. From the repository root, use an empty staging folder and run the following commands.

```powershell
pwsh -NoProfile -File .\windows\Build-Desktop.ps1 -SdkRoot C:\tools\dotnet9 -Inputs C:\tools\inputs -Output C:\build\superassist-desktop
pwsh -NoProfile -File .\windows\Build.ps1 -Runtime C:\tools\rime\dist\bin -Python python -DesktopRoot C:\build\superassist-desktop
python .\windows\smoke.py
python .\windows\pressure.py --cycles 1200
```

The resulting file is `windows/distribution/SuperAssist-IME-1.4.0-windows-x64.exe`. The build checks offline translation, history import, the registration state model and file inventory without registering anything on the development machine. To test only the native input components, use `Build.ps1 -NativeOnly -Runtime C:\tools\rime\dist\bin`. The backend tests redirect both application data directories to temporary profiles.

[Translation checks](companion/Translation/tests/README.md) · [Clipboard checks](companion/Clipboard/README.md) · [Library checks](companion/Library/README.md) · [Third-party notices](NOTICE.md) · [librime and dependency sources](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SuperAssist-Windows-sources.zip)
