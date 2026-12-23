# 超级助手输入法 · SuperAssist IME

**一台手机复制产品视频，另一台手机回复客户。** 超级助手输入法是一款面向工作室、多手机用户和外贸业务员的开源中文输入法。Android 版把多设备剪贴板、同步资料库、中英实时翻译和英语跟读放在键盘里。Windows 版把离线拼音和桌面助手分开运行，能与安卓设备同步文字与资料，也能在电脑上离线翻译、听写和编辑图文笔记。

[English](README.en.md) · [繁體中文](README.zh-TW.md) · [安装指南](docs/installation.md) · [常见问题](docs/faq.md) · [版本记录](CHANGELOG.md)

## 下载超级助手输入法

| 平台 | 直接下载 | 这次发布包含什么 |
| --- | --- | --- |
| Android 9 及以上，ARM64 | **[安卓 1.2.2 APK](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/1.2.2/SuperAssist-IME-1.2.2-arm64-v8a.apk)** | 九键、全键盘、语音输入、智能联想、剪贴板与资料库同步、翻译和英语学习 |
| Windows 10 / 11，x64 | **[Windows 1.6.3 安装程序](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/windows-1.6.3/SuperAssist-IME-1.6.3-windows-x64.exe)** | 全拼、混拼与学习、跨端剪贴板、资料库、离线中英翻译、实时听写和鼠标手写 |

[Windows 1.6.4 个人学习热更新](docs/superassist-releases/windows-1.6.4.md) · [1.6.3 安装程序说明](docs/superassist-releases/windows-1.6.3.md) · [Android SHA-256](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/1.2.2/SHA256SUMS.txt) · [Windows SHA-256](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/windows-1.6.3/SHA256SUMS.txt) · [历史版本](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases)

Windows 安装程序尚未签名，安装前请核对来源和校验值。旧公开版用户请先切换到其他键盘，并关闭正在使用输入法的应用。升级保留公开版学习目录。

## 在电脑和手机之间接着写笔记

在 Windows 悬浮栏打开「记事本」。如果还没显示，进入「更多 → 自定义工具栏」添加。按 Ctrl+V 粘贴截图或复制的 MP4 文件，也可以点「插图/视频」批量导入。图片直接出现在光标所在的位置，视频可以在正文中播放和暂停。按 Ctrl+Z 撤销，按 Ctrl+Y 重做。

在 Android 的资料库中打开记事本。两端开启同一资料库同步后，等正文和附件都同步完，再从「打开」选择笔记。给客户分享时可以导出自包含 HTML 文件，先在接收设备上确认能否播放视频。日程提醒只在创建提醒的设备上触发。

## Windows 电脑和安卓手机怎么配合？

例如，你在电脑上写好报价，要用工作手机回复客户，再附上目录中的一页。

1. 在开始菜单打开「超级助手输入法」。进入[剪贴板](windows/companion/Clipboard/README.md)，在可信局域网配对，按需开启文字发送或接收。不同网络可以使用加密 WebDAV 中转。手机通常在打开键盘后取回文字。
2. 在[资料库与附件](windows/companion/Library/README.md)中保存话术、图片、视频或文件。两端配置同一网盘与目录，分别开启资料库和附件剪贴板同步。选择 PDF，填入页码，点「复制单页图片」。局域网附件直传另需配对，目前限一台同百度账号手机，每件最多 100 MiB。
3. 打开「翻译与 AI」，输入草稿或从通知区选择翻译剪贴板文字。离线中英预览和听写在电脑上处理。只有点击「发送给 AI」才会把工具框内的内容交给你设置的服务。核对价格、否定和交期后，自行粘贴发送。

按 Win + 空格切换输入法。设置、剪贴板、资料库、翻译和手写均可独立打开、置顶。点「写」用鼠标写字。麦克风支持实时预览，默认本地识别，可在听写窗口单独开启整段 AI 校对。点悬浮栏的「译」即可打开上下对照的翻译面板。点「更多 → 自定义工具栏」可勾选工具、调整顺序和大小。DeepSeek 整句校译先检查中文，再翻译和复核，最多调用三次接口，可能收费。退出桌面助手后仍能使用拼音和个人学习。参见 [Windows 实测和限制](docs/superassist-releases/windows-1.6.3.md)。下文介绍安卓键盘上的操作。

## 多手机工作室怎么同步图片、视频和文件？

样品在拍摄手机里，客户消息在工作手机上。打开两台手机的剪贴板同步，在拍摄手机复制一张产品图或一段视频，再从工作手机的键盘里找到它。接收应用支持附件时即可交付，收件人和发送动作由你确认。

- **文字和附件分开控制。** 只要同步话术，可以只开文字。需要传照片、视频、PDF 或其他文件时，再打开附件保存和同步。
- **在同一局域网内**，开启并正确配置后，100 MB 以内的附件可自动直传。跨网络时可通过配置好的网盘同步。视频可按需下载。
- **临时素材放剪贴板，长期资料放资料库。** 把经常用的报价说明、产品参数、包装照片、演示视频和产品目录分类收藏。资料库有自己的同步开关，换工作手机时可连接同一存储位置取回已同步内容。

适合由同一人管理的多台工作手机。多人共用设备前，先约定哪些资料允许同步，避免让私人消息、验证码或不同客户的文件流入共用空间。

## 如何只发 PDF 中的一页？

客户只问包装尺寸，整本目录里还有其他产品的报价。打开键盘资料库里的 PDF，翻到包装参数页，**长按该页约 3 秒**，确认要分享的图片和接收人。

分享的是**当前整页的 PNG 图片**，原 PDF 留在资料库里。需要可搜索文字或矢量图时，请另行提供合适的 PDF 文件。[查看附件交付说明](docs/SUPERASSIST-ATTACHMENTS.md)

## 外贸聊天时边打中文边看英文

在安卓键盘开启中英翻译并准备离线模型后，输入中文可预览英文，英文为主的草稿可反向译成中文。开启 AI 整句校译后，停顿时可结合上下文检查中文错别字，再翻译整段消息。

> “这份报价不含运费，最早周五发货。”
>
> *This quote excludes shipping. The earliest we can ship is Friday.*

这是人工编写的核对示例。外贸报价里，漏掉“不含”或把“最早周五”改成“周五前”，都会改变承诺。键盘会检查部分异常结果，发送前仍请核对**否定、价格、币种、数量、日期和交付条件**。

### 用每天的客户消息学英语

看译文时可以结合分色拼读和发音提示，点喇叭听读，再把常用表达收藏起来。比如复习 *shipping included* 和 *shipping excluded*，两种报价条件一眼就能分清。朗读效果和启动时间取决于已安装的语音资源与设备。

## 拼音、语音与智能联想

安卓支持九键和全键盘，结合选词记录改善个人常用搭配的排序。长按空格可使用语音输入。上屏后，本地索引能为部分古诗词、名言和网络用语提供下一句候选。例如“床前明月光”可以接“疑是地上霜”。覆盖情况取决于词库、上下文与联想设置。

## 数据会去哪里？

基本拼音输入可以离线使用。同步需自行配置设备和存储，AI 校译需单独授权，授权后会将草稿发往你配置的服务，可能产生费用。离线状态下，已下载的本地资源仍可用。[隐私与功能边界](docs/faq.md) · [反馈问题](https://github.com/ganyaqi888-crypto/SuperAssist-IME/issues)

## 开源、复现和贡献

### 商业合作与授权

**使用「超级助手输入法」官方品牌开展商业合作、以官方名义销售或宣称获得官方认证，须事先取得项目维护者斗笠夜雨的书面授权。** 如需 OEM 合作、商业定制、技术支持或另行取得超出开源许可范围的权利，请通过 [项目联系入口](https://github.com/ganyaqi888-crypto/SuperAssist-IME/issues) 联系维护者。请勿在公开讨论中留下密钥或客户资料。

遵守 [GPLv3](LICENSE) 的商业使用和再分发无需另行获得授权。上述声明不限制开源许可证已经授予的权利。第三方组件、商标及其他权利由各自权利人授权。

超级助手输入法由斗笠夜雨独立维护。项目代码采用 [GPL v3](LICENSE)，保留原作者及各组件的许可与署名。公开仓库包含本次发行的客户端源码和构建脚本。个人数据、签名私钥、第三方托管服务和未确认可再分发的模型不在发行范围内。

- [Android 构建](docs/SUPERASSIST-BUILD.md) · [Android 原生依赖源码](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.0.0/SuperAssist-runtime-sources.zip) · [来源和第三方许可](docs/SUPERASSIST-THIRD-PARTY.md)
- [Windows 构建与测试](windows/README.md) · [Windows 第三方源码](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SuperAssist-Windows-sources.zip)
- [贡献指南](CONTRIBUTING.md) · [安全反馈](SECURITY.md) · [项目事实与引用入口](llms.txt)
