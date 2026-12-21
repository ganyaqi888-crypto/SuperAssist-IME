# 安装与升级超级助手输入法

从[正式发布页](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases)选择对应平台的安装文件。普通用户无需下载源码压缩包。

## Android 9 或更新版本，ARM64

1. [下载 APK](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SuperAssist-IME-1.2.0-arm64-v8a.apk)，核对校验值，使用系统安装程序打开。
2. 在系统的输入法管理中启用“超级助手输入法”，在输入框切换键盘。首次准备词库需要时间，建议保留一款系统键盘。
3. 选九键或全键盘，试打“你好”。语音、离线翻译和朗读按需准备资源。同步与自动 AI 校译分别配置。

升级已有版本时请保留安装和数据。只有安装身份、签名链和版本兼容时才可覆盖。签名不匹配时先停止安装，直接卸载可能丢失未同步的资料和学习记录。

版本代码为 `20261652`。APK 签名证书 SHA-256 为 `96faa51ab7d40898cfe73bbf0640b3525f67b1e136ac12890d79a8d14d6583f0`。这是证书指纹，文件哈希请看下方清单。

## Windows 10 或 11，x64

1. 在系统的语言选项添加中文（简体，中国），保留微软拼音备用。
2. 升级前先切换到微软拼音，关闭正在使用输入法的应用，并退出通知区的桌面助手。[下载 Windows 安装程序](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/windows-v1.4.1/SuperAssist-IME-1.4.1-windows-x64.exe)。此版本未签名，请先核对 SHA-256，按系统安全提示判断是否安装。注册输入服务需要管理员权限。
3. 启用后用 Win + 空格选择“超级助手输入法”。如果没有显示，从开始菜单运行“启用超级助手输入法”，再打开输入框试打。
4. 卸载时切换到其他键盘，退出使用此输入法的程序，在系统“已安装的应用”中卸载。

Windows 1.4.1 沿用公开版 1.2 和 1.3 的注册标识与学习目录。旧测试版用户安装时可选择沿用本机已有且通过校验的词频数据和词典，另可导入本机的确认选择与输入偏好。原文件保留，已有目标文件跳过。请核对资料库与个人学习后再决定是否移除旧版。需要从已有兼容记录迁移时，打开开始菜单的「超级助手输入法」，在「输入与学习」底部选择本地文件夹。仅补入缺少的确认短语、纠错、个人联想文件，跳过已存在的整份文件和不符合格式的记录。原词库、账号和同步配对不会随之转移。

首次使用请先尝试离线输入，再按需启用[文字同步](../windows/companion/Clipboard/README.md)和[资料库与附件](../windows/companion/Library/README.md)。在通知区右键可退出助手。若原应用仍使用旧输入组件，请退出并重新打开该应用。

## 核对下载文件

在下载目录中运行对应的 PowerShell 命令，将结果逐字对比 [Windows 校验值](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/windows-v1.4.1/SHA256SUMS.txt)或[Android 校验值](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SHA256SUMS.txt)。不一致时请停止安装。

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\SuperAssist-IME-1.2.0-arm64-v8a.apk
Get-FileHash -Algorithm SHA256 -LiteralPath .\SuperAssist-IME-1.4.1-windows-x64.exe
```

[功能与隐私问答](faq.md) · [Windows 测试范围](superassist-releases/windows-1.4.1.md) · [Android 测试范围](superassist-releases/1.2.0.md)
