# 超级助手输入法 · SuperAssist IME

**斗笠夜雨**维护的 Android 输入法定制项目，基于 [Cyletix/CyIME](https://github.com/Cyletix/CyIME)。CyIME 源自 [Xime](https://github.com/ximeiorg/Xime)，核心输入引擎包括 [Rime](https://rime.im/)。感谢原作者及所有贡献者。

本项目独立维护和发布，**不是 CyIME 或 Xime 官方版本，也不表示获得原作者背书**。原项目版权和第三方许可继续保留。

## 下载 1.0.0

**1.0.0 已发布**：[发行页与安装包](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/tag/v1.0.0)。Android 9（API 28）及以上、arm64-v8a，单 APK 内置助手，翻译和语音模型按需在应用内下载。

已有定制版请直接覆盖安装，**不要先卸载或清除数据**。一加 12 与小米 15 已验证正式签名包覆盖升级及原有数据、默认输入法保留；其他安装来源与签名的兼容性需另行确认。

- 版本：`1.0.0 / 20261611`；包名：`com.cyletix.cyime.learning`。
- 安装包：`SuperAssist-IME-1.0.0-arm64-v8a.apk`，87,171,222 字节。
- APK SHA256：`ae8e3b7ace3ea2fbfa29a84c22f2f65a9a35ef0c94a04d59a1a7c4e07650337b`。
- 本发行源码固定为 [`e275d3a`](https://github.com/ganyaqi888-crypto/SuperAssist-IME/tree/e275d3a25cd288ed6d20bb8c4951c7f17f4f21f6)；`main` 上后续文档更新不改变发行标签。源码补充包与 SHA256SUMS 随发行提供。
- 本轮 35 项专项回归通过；此前另有 87 项相关 JVM 测试、12 项运行文件准备与 18 项备份工具测试。两机实测与模型、微信测试边界见发行说明，不代表所有设备和模型均通过测试。

源码来自开发快照 `df06a8f44c1c803e190e1baced4a253bb66bcc82`，3553 项文件核对哈希，7 个固定子模块及 `.gitmodules` 保留。来源见 [source-import.json](release/provenance/source-import.json)。正式 APK 由本地已验证流程发布；继承的 GitHub Actions 暂时禁用。

- [定制开发记录](docs/SUPERASSIST-CHANGELOG.md)
- [1.0.0 发行说明与验收范围](docs/superassist-releases/1.0.0.md)
- [安装、升级与首次使用](docs/installation.md)
- [附件兼容与安全清理说明](docs/SUPERASSIST-ATTACHMENTS.md)
- [构建与恢复开发环境](docs/SUPERASSIST-BUILD.md)
- [第三方许可与对应源码](docs/SUPERASSIST-THIRD-PARTY.md)

## 功能与使用方式

- 独立 AI 助手：自定义技能、问答/改写/翻译、本地计算，以及明确的复制、插入和替换操作。
- 英语学习：本地整句翻译、辅助拼读、紧凑学习栏、自然语音和模型管理。
- 常用资料库：文字、图片、视频和文件收藏，跨应用分享收藏，以及 Nutstore/WebDAV 同步。
- 原位预览：图片、视频、PDF 和可选 Office 文档排版、页面转图片。
- 个性设置：主动开启的自动备份、手动恢复、工具栏高度调整。

启动超级助手输入法后，在 Android 输入法设置中启用并选择它。无需安装第二个“AI 助手 App”，也无需另行导入内置助手插件。内置插件仍可按应用提供的设置进行启停和配置。

自然语音、离线翻译等功能依赖相应模型。可在应用的模型管理入口下载；模型下载完成后，相应本地功能可离线使用。AI 在线接口及 WebDAV 同步仍需网络，不能把“支持离线功能”理解为所有功能都离线。

资料库提供文字和附件收藏；备份与资料同步是不同操作。自动个性设置备份需主动开启，恢复由用户手动发起，不会因另一台设备改变设置就自动覆盖本机。页面转图片、Office 排版及跨应用文件交付的实际兼容范围，以最终发行验证为准。

详见 [安装、升级与首次使用](docs/installation.md)。两机覆盖升级、数据与助手验收已通过；具体微信测试和模型验证范围见发行说明。

## 数据与联网

- AI 接口由使用者自行配置；选择发送给接口的内容会离开本机，由所选服务处理。
- 模型首次下载需要网络和存储空间；下载地址、大小及许可以应用内模型信息为准。
- WebDAV 同步会向使用者配置的服务器上传选择同步的资料或备份。服务地址和账号需正确配置。
- 设置备份可能包含个人偏好、用户词库或学习记录；即使排除了凭据，也不是可随意公开的示例文件。
- 提交问题时只提供必要的版本、复现步骤和脱敏错误；不要上传密码、API Key、完整备份、私人聊天或资料库附件。

## 下载与反馈

- 本项目下载入口：[Releases](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases)，已提供 1.0.0 安装包及源码补充包。
- 本项目反馈：[Issues](https://github.com/ganyaqi888-crypto/SuperAssist-IME/issues)。本定制版本的问题请先在这里反馈。
- 原项目：[Cyletix/CyIME](https://github.com/Cyletix/CyIME)；原项目发行：[CyIME Releases](https://github.com/Cyletix/CyIME/releases)。
- 已有上游贡献讨论：[CyIME Issue #946](https://github.com/Cyletix/CyIME/issues/946)。独立发行不依赖该讨论是否被上游接受。

## 许可与来源

本项目代码按 **GNU GPL version 3** 提供，见 [LICENSE](LICENSE)。原作者版权、来源和第三方声明应随源码及适用发行包保留；第三方资源按各自许可处理。项目名称不构成对任何他人商标或品牌资产的授权。

本次保留 `com.cyletix.cyime.learning`，目的是兼容既有个人安装；它不同于上游官方包名 `com.cyletix.cyime`。包名、源码中的历史 namespace 和来源说明不表示上游背书。公开 APK 使用本项目名称、自己的品牌标识和发布签名，不会使用或索取原项目官方签名。

运行库、模型权重、语音数据、词典及字体分别适用其许可；主项目 GPLv3 不自动覆盖所有第三方材料。详见 [运行库与模型许可说明](docs/dependencies-and-models.md)。

开发者请先阅读 [开发接手说明](docs/development-handoff.md)。其他材料包括 [来源与改动说明](docs/provenance.md)、[公开发布流程](docs/release-process.md)及 [CHANGELOG](CHANGELOG.md)。

本仓库 GitHub Actions 暂时禁用，后续导入的上游 workflow 源码保留供改造。正式 APK 使用本项目本地构建、签名与验收流程发布；当前版本尚待完成上述验收，不通过未改造的上游自动发布流程发包。

---

SuperAssist IME is an independently maintained Android input method by **斗笠夜雨**, based on **Cyletix/CyIME**, which derives from **Xime**. It is not an official CyIME/Xime release. A complete frozen development source snapshot is now included, with fixed submodules and provenance. No APK release or v1.0.0 tag is available yet; final signed device upgrade acceptance remains pending; current WeChat compatibility checks were reported passed. Applicable GPLv3 and third-party notices will be retained with each release.
