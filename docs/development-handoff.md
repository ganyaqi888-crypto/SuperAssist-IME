# 开发接手说明（1.0.0 冻结前草稿）

维护者署名：斗笠夜雨。独立仓库：https://github.com/ganyaqi888-crypto/SuperAssist-IME 。基于 Cyletix/CyIME，保留原作者版权与第三方声明。

## 接手时先确认什么

本仓库现已导入新冻结的完整开发源码及七个固定子模块引用。开发快照为 `df06a8f44c1c803e190e1baced4a253bb66bcc82`；原始文件清单聚合 SHA-256 为 `453b7aaae130d19f116bcdfa84d71bf20af7b6a9255eb563c0905bee87b30ad8`。独立文档覆盖另有记录，不把它与原始清单哈希混为一谈。APK 尚未发布。

本次版本目标为 `1.0.0 / 20261611`，APK 文件名固定为 `SuperAssist-IME-1.0.0-arm64-v8a.apk`，安装身份为 `com.cyletix.cyime.learning`。源码 namespace 暂保留 `com.kingzcheung.xime`，避免不必要地迁移全部内部代码；namespace 与 Android 安装包名不是同一概念。

本次依据新的 `superassist-ready.json` 中 `source_ready=true` 和 `release_ready=false` 导入源码。它明确允许源码先公开，但正式 APK 还需用公开提交重建并完成设备验收；不以旧 `upstream-ready.json` 放行。实际构建步骤优先阅读 [SUPERASSIST-BUILD.md](SUPERASSIST-BUILD.md)。

本次源码导入必须排除 `ChaiPUA-0.2.7-snow.ttf`：其授权无法确认，主开发已报告排除打包并增加系统字体回退。不要因为完整备份或上游历史中仍有该文件，就把它带入独立公开仓库。

独立仓库若采用干净导入，应记录应用源码基线 `b5b22ef887fa4fd6e4ff98e96b44d52c14c36e20`，以及主开发报告的原生运行库来源 `1da5128d7bd0cacd2427d52181df7013f62010cd`；两者承担不同来源角色，不能只写一个“基于上游”而省略差异。最终组件仍以冻结 provenance 核验。

## 子模块不能当空目录处理

主开发目录的七个子模块尚未初始化，但 Git 索引已记录 `160000` gitlink。普通文件复制不会保留这些引用。新仓库导入须同时保留 `.gitmodules` 和每个 gitlink 的精确提交；不以子模块远端分支最新提交替换。

| 子模块路径 | 冻结前只读核对的提交 |
| --- | --- |
| `app/src/main/assets/rime` | `a9d394b6abf1c9223c22830f3e5c6b61b57740c1` |
| `app/src/main/jni/librime` | `1141816890b0d675dc1223f79cb0bd328d7b3fdd` |
| `app/src/main/jni/librime-lua` | `ec52e48ea18f11af37717a01c337f853215cf70b` |
| `app/src/main/jni/librime-lua-deps` | `fa40fadd8af1e5b1fbd55703ccbd54476956d74c` |
| `app/src/main/jni/librime-octagram` | `dfcc15115788c828d9dd7b4bff68067d3ce2ffb8` |
| `app/src/main/jni/librime-predict` | `920bd41ebf6f9bf6855d14fbe80212e54e749791` |
| `app/src/main/jni/snappy` | `6281a07b7e08629884ec93a89fea6e05c62e599c` |

以上是准备阶段索引记录，新冻结清单到达后再次核对。导入后用 `git ls-files --stage` 检查七项模式仍为 `160000`，再验证子模块固定源码可取得。另行提供的原生源码 companion bundle 也须保留，其作用不由空子模块目录替代。

## 源码导入后的导航

以下路径已在主开发源码只读检查，须以最终导入版本核对：

| 路径 | 作用 |
| --- | --- |
| `app/build.gradle.kts` | 版本/安装身份、源码生成任务、标准与预制依赖构建路线 |
| `gradle/libs.versions.toml` | Android SDK 和依赖版本 |
| `plugins/ai-assistant/` | 内置 Lua 助手、许可与独立测试 |
| `app/src/main/java/com/kingzcheung/xime/settings/BuiltinAiAssistant.kt` | 内置助手安装和版本升级 |
| `app/src/main/java/com/kingzcheung/xime/learning/` | 英语学习栏与行为控制 |
| `app/src/main/java/com/kingzcheung/xime/model/EnglishSpeechModelCatalog.kt` | Kokoro 模型入口、来源和校验 |
| `app/src/main/java/com/kingzcheung/xime/library/` | 资料库、WebDAV、分享与预览 |
| `app/src/main/java/com/kingzcheung/xime/settings/PersonalSettingsBackup.kt` | 个性设置备份和恢复 |
| `app/src/main/java/com/kingzcheung/xime/settings/AutomaticSettingsBackup.kt` | 自动备份协调 |
| `app/src/main/java/com/kingzcheung/xime/service/ToolbarHeightAdjustment.kt` | 工具栏高度状态 |
| `app/src/main/java/com/kingzcheung/xime/ui/keyboard/ToolbarHeightDrag.kt` | 高度拖动手势 |
| `app/src/test/` / `app/src/androidTest/` | JVM 与 Android 测试；存在不代表已执行通过 |

## 构建环境与两条路线

冻结前源码配置为 compile SDK 36、target SDK 35、min SDK 28、Java/Kotlin 字节码目标 17、Gradle Wrapper 9.5.0；标准原生路线指定 NDK `29.0.14206865`。实际运行 JDK、Build Tools、CMake 及其他工具版本须由最终构建记录补齐。不要依据字节码目标单独推定所有工具均支持同一 JDK。

源码导入后，可按对应发行提交开始核查（将占位符替换为真实值）：

```text
git clone --recurse-submodules https://github.com/ganyaqi888-crypto/SuperAssist-IME.git
cd SuperAssist-IME
git switch --detach <发行提交>
git submodule update --init --recursive
```

标准构建入口为仓库 Gradle Wrapper。以下是待验证的开发命令，不表示此公开仓库已执行成功；本地调试签名与既有安装不兼容时，使用隔离测试环境：

```powershell
.\gradlew.bat :app:assembleDebug
.\gradlew.bat :app:testDebugUnitTest
```

1. **标准源码路线**：不启用 `learningPreview`，执行原生库、语音、翻译、内置资源等准备任务；需要子模块、工具链、网络依赖和足够空间。本聊天尚未验证该路线完整构建。
2. **当前预制依赖路线**：`learningPreview=true` 使用指定 assets、JNI 和语音 JAR。源码支持 `superAssistPrebuiltDir`、`superAssistSpeechJar` 指定路径。不能将某台机器已有这些文件等同于公共读者可构建；公开前必须提供确切版本、哈希、来源/源码、构建或合规获取方法，禁止依赖未披露的私人目录。

主线现已采用 Gradle `Zip`/`Sync` 任务按八文件白名单生成内置 AI 助手及资源，具有固定文件顺序/时间设置。不要把上一轮贡献分支的 Python 打包接线原样覆盖回新主线。生成包不包含用户配置，不能将个人导出插件或设置混入资源。

## 验证与改动纪律

- 先保存具体提交、干净/脏工作树状态和构建输入，再解释测试结果。
- 旧个人版本曾报告 82 项 JVM 测试、646 条 LuaJ 断言通过；它们只证明对应旧快照的记录，不能替代本版重新验证。
- 最新主开发报告本轮 87 项相关 JVM 测试通过，新签名 v3 与升级链已通过本地验证；微信兼容本轮实测已报告通过，最终正式签名包覆盖升级尚待完成。结果分层记录见[发布证据草稿](release-evidence-draft.md)。
- 本版需要记录两项小米修复和真实微信兼容测试的结果；公开材料只保留脱敏步骤和结论，不上传私人聊天、调试截图或设备标识。
- 对新包回读版本、包名、ABI、debuggable、APK 哈希和签名；逐机验证旧安装覆盖升级、数据保留及关键功能。
- 英语栏双击替换不应被误记为发送；长按发送、文件交付、视频原位播放等应分别记录实际行为。
- 设置自动备份与手动恢复分别验证；云端内容一致不等于某设备已经自动恢复。
- 不把“构建成功”“设备可运行”“可从公开材料重建”“逐字节可复现”混为同一结论。

## 签名与发布接手

新证书预告 SHA-256 为 `96faa51ab7d40898cfe73bbf0640b3525f67b1e136ac12890d79a8d14d6583f0`。主开发已报告生成从旧个人签名到新签名的轮换谱系，最终 APK 及覆盖安装仍须验证。

私钥、密码、签名配置不得提交。若后续维护者没有发布私钥，可以构建自己的测试包，但不能据此声称能覆盖维护者发行。签名交接应走维护者批准的独立安全渠道，不通过仓库、Issue 或聊天粘贴秘密。

Android `apksigner` 的轮换最低 SDK 和 v3/v3.1 方案会影响设备使用哪个签名，必须记录实际签名命令中的非秘密参数并按目标平台验证。不要把工具默认参数当成所有支持系统的升级保证。参考 [Android 官方工具说明](https://developer.android.com/tools/apksigner)。

确认所有材料后执行[发布流程](release-process.md)，冻结标签与 APK 对应源码。GitHub 自动源码压缩包不包含子模块内容，需提供完整取得方式。

已导入 `release/provenance`、[第三方说明](SUPERASSIST-THIRD-PARTY.md)、`scripts/superassist-runtime-sources.py` 及固定源码获取清单；companion bundle 大小和哈希已核对，计划随未来 APK Release 附上，当前没有发行附件。应验证每个组件版本、源码哈希、补丁和实际打包对应关系；不要仅保留脚本名称而遗漏源码包或其可取得方式。应用内更新和反馈入口已由主开发报告切换本项目仓库，最终还需在冻结源码中核对 URL。

README 已链接[实际开发记录](SUPERASSIST-CHANGELOG.md)和[1.0.0 版本说明](superassist-releases/1.0.0.md)。本版说明已加上源码已公开、APK 未发布及设备验收未完成的状态标识，不把功能实现说明当成真机通过记录。

固定源码 companion 已交接并核对大小与哈希。Office `odr-core.wasm` 是本版清单将明确允许的运行文件例外，不能误用上一轮导入脚本的统一二进制拒绝规则。旧生成助手包仍排除，由本版 Gradle 任务生成；所有例外均须绑定新清单，不可扩展成任意二进制复制授权。

## 本地完整备份与公开仓库

本独立仓库 Actions 已通过 GitHub API 禁用并回读确认。正式导入保留 `.github/workflows` 源码供后续适配，不能因为文件已入库就重新启用未经改造的上游自动发布。正式 APK 由本地流程构建、签名并在完成验收后发布；本次没有修改其他仓库的 Actions。

完整开发仓库、Git 和本地修改记录备份由主开发聊天负责。它可能含构建缓存、设备验证材料或本地配置，不能整体当成公开发布目录。公开源码须按本版清单审核，备份成功不等于隐私审查完成。

既有 CyIME fork 和 Issue #946 保留，独立发行不要求上游先接受。向上游贡献时仍按其流程拆分最小 PR。


## 第二次源码增量状态

最新增量验收：主开发报告小米微信测试视频与四向箭头长按拖高已真机通过，用户另行确认实际视频和 PDF 可发送；宿主版本兼容修复和安全清理测试已通过。新公开提交仍须用于最终构建、正式签名及两机覆盖升级、数据和插件验收，当前不创建标签或发布 APK。
