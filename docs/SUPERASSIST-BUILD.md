# SuperAssist IME 安卓构建

超级助手输入法（SuperAssist IME）由斗笠夜雨定制，基于 [Cyletix/CyIME](https://github.com/Cyletix/CyIME)，其上游为 Xime；这是独立发行版。源码和发行入口为 [ganyaqi888-crypto/SuperAssist-IME](https://github.com/ganyaqi888-crypto/SuperAssist-IME) 和其 [Releases](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases)。

本文提供的路径是：**编译本仓库的 Android/Kotlin、Lua 与界面源码，复用经过哈希验证的 arm64 原生运行文件**。它不等同于从零编译全部 C/C++ 依赖，也不承诺与发布 APK 字节一致。当前固定资源准备已实际验证；全新电脑、所有网络环境和全部 SDK/Gradle 缓存组合尚未逐一验证。

## 1. 准备环境

- Python 3.10 或更新版本；准备脚本仅用标准库，不需要 pip/npm 安装。
- Git、JDK 21；`JAVA_HOME` 指向 JDK 21。项目 Java/Kotlin 的目标字节码为 17，这与运行 Gradle 所需的 JDK 不同。
- Android SDK Platform 36，以及 AGP 要求的 Build Tools；`ANDROID_HOME` 指向自己的 SDK，或在不提交的 `local.properties` 中设置 `sdk.dir`。应用最低支持 Android 9 / API 28。
- 使用项目 Gradle Wrapper 9.5.0。Wrapper 已配置腾讯镜像及分发包 SHA-256，不需要另装全局 Gradle。
- 本文准备的是 **arm64-v8a** 运行文件，不支持拿这份输入构建 x86 模拟器版或 32 位版。

```powershell
git clone https://github.com/ganyaqi888-crypto/SuperAssist-IME.git
cd SuperAssist-IME
python --version
java -version
```

准备脚本获取 APK/AAR 只使用固定的官方 GitHub Release 地址。Office 引擎平常直接使用仓库内经过校验的文件，显式恢复时才访问固定的 npm 官方包；不访问 Google 下载站。**首次 Gradle 构建仍需 Android SDK 和 Maven 依赖**：项目仓库配置含 Google Maven 等源，准备运行文件不会把这些构建依赖一并缓存。网络慢时，可预先配置可信的依赖镜像或使用已有的 SDK/Gradle 缓存；不能把下面的 `--offline` 理解为全工程从零离线构建。

## 2. 准备固定运行文件

从仓库根目录运行：

```powershell
python scripts/prepare-superassist-runtime.py
```

脚本读取 `release/provenance/native-binaries.json`，完整校验下载文件，再提取：

| 输入 | 固定版本 | SHA-256 |
| --- | --- | --- |
| [官方 CyIME arm64 APK](https://github.com/Cyletix/CyIME/releases/download/1.16.8/CyIME-1.16.8-arm64-v8a.apk) | 1.16.8 | `97c2f34f555fa4f13f2d717ad8976c05e2eb6d1dde220f580c92414a501405a3` |
| [官方 Sherpa 静态 AAR](https://github.com/k2-fsa/sherpa-onnx/releases/download/v1.13.8/sherpa-onnx-static-link-onnxruntime-1.13.8.aar) | 1.13.8 | `b22c3fc1b6a45666d28892bb2f7694beeb77a8362d7ebd77c1a5431ec9435471` |

默认输出均在源码目录的同级目录：

```text
父目录/
├─ SuperAssist-IME/                 本仓库
├─ superassist-runtime-downloads/   已校验下载缓存
├─ learning-prebuilt/
│  ├─ assets/                       官方 APK 资源
│  ├─ jniLibs/arm64-v8a/             14 个逐个校验的原生库
│  └─ .superassist-runtime.json      来源与文件哈希清单
└─ learning-deps/
   └─ sherpa-classes.jar            AAR 中经过独立哈希校验的 Java 接口
```

只复制 APK 的 assets 和 arm64 原生库，不复制上游 classes.dex。Sherpa AAR 只提供 Java 接口，原生库来自同一个官方 APK，避免把两个来源的本地库混装。`sherpa-classes.jar` 的 SHA-256 为 `8af5aa647494ec9cb6596959d6d20864377cf4a9dedf1c1b178d936bfb7cea95`。

准备脚本排除授权未明确的 `ChaiPUA-0.2.7-snow.ttf`。Gradle 还会过滤上游插件、发布说明、旧许可等资源，使用本仓库对应的资源与完整许可说明，并从 `plugins/ai-assistant` 源码打包内置助手。用户只需安装一个 APK，无需手动导入 AI 插件。

重复执行会重新验证并复用完全相同的文件。已有目标文件不匹配、目录含未知文件或输入校验失败时，脚本停止，不清空目录、不覆盖本地修改。遇到这种情况应选择一个新的干净输出目录，或自行检查旧目录来源。

### 使用本地文件，完全离线准备

把上述两个固定版本文件先放到自己选择的路径，再执行：

```powershell
python scripts/prepare-superassist-runtime.py --offline --apk ../downloads/CyIME-1.16.8-arm64-v8a.apk --aar ../downloads/sherpa-onnx-static-link-onnxruntime-1.13.8.aar
```

也可把同名文件放入 `--cache-dir` 指定的缓存目录。`--offline` 下缺少输入会立即报错，不发起联网请求。

### Office 排版预览的校验与恢复

仓库中的 `index.js`、`odr-core.mjs` 和 `odr-core.wasm` 来自 `@opendocument/odr-core@7.12.6`，未经修改。准备脚本默认校验这三份文件；`.gitattributes` 禁止 Git 改写其换行。它们的精确大小、SHA-256、npm integrity 和源码提交在 `release/provenance/office-binaries.json`。

若文件缺失，可以从[该固定 npm 官方包](https://registry.npmjs.org/@opendocument/odr-core/-/odr-core-7.12.6.tgz)恢复：

```powershell
python scripts/prepare-superassist-runtime.py --restore-office
```

或者准备好本地 TGZ，与上述 APK/AAR 一起离线执行：

```powershell
python scripts/prepare-superassist-runtime.py --offline --restore-office --office-tgz ../downloads/odr-core-7.12.6.tgz --apk ../downloads/CyIME-1.16.8-arm64-v8a.apk --aar ../downloads/sherpa-onnx-static-link-onnxruntime-1.13.8.aar
```

TGZ 的 SHA-256 为 `71fa3a178ea6ccba4f3968a93b3dbdc768fb2613dabba5085da80087c8287a97`。恢复同时验证完整包 SHA-256、npm SHA-512 integrity 和三份文件的独立 SHA-256，仅恢复缺失文件。现有文件被改动时会报错，不自动回退或覆盖。仓库自己的 `viewer.js`、`worker.js` 等页面桥接代码不由此流程替换。

## 3. 编译和检查

Windows PowerShell：

```powershell
.\gradlew.bat -PlearningPreview=true -PdevTools=false -PversionCode=20261654 -PversionName=1.2.2 :app:assembleRelease
```

macOS/Linux 使用 `./gradlew` 加同样的参数。`learningPreview` 是当前复用原生运行文件构建路径的历史属性名；不表示必须单独安装另一个学习版应用。它禁用原生重新构建任务，使用刚准备好的资源。Android 1.2.2 与 Windows 1.5.4 共用发行标签 `1.2.2`，应用 ID 保持 `com.cyletix.cyime.learning`。

发行版本号与插件宿主能力号分别管理：`versionName=1.2.2` 用于这一个独立发行版；Manifest 的 `com.kingzcheung.xime.PLUGIN_HOST_VERSION=1.16.8` 用于 Lua 插件的最低宿主版本检查。发布版本重新编号时，不应把已具备的宿主能力一并降低；未来修改插件 API 后，应按实际兼容能力维护该字段。

若希望记录本次发行对应的公开源码提交，可加 `-PsuperAssistSourceRevision=<7到40位Git提交哈希>`，应用显示其前 12 位；省略时使用当前 checkout 的 Git 提交。不要填写其他仓库或不对应本次源码的提交。

可选的独立输出目录示例：

```powershell
python scripts/prepare-superassist-runtime.py --prebuilt-dir ../runtime-v1 --speech-jar ../speech-v1/sherpa-classes.jar
.\gradlew.bat -PlearningPreview=true -PdevTools=false -PsuperAssistPrebuiltDir=../runtime-v1 -PsuperAssistSpeechJar=../speech-v1/sherpa-classes.jar :app:assembleRelease
```

预期 APK 位于 `app/build/outputs/apk/release/SuperAssist-IME-1.2.2-arm64-v8a.apk`。是否签名取决于下一节的本地配置。可先编译 `:app:assembleDebug` 做开发验证；不应把临时调试密钥作为长期正式发行身份。

准备脚本的独立离线测试：

```powershell
python -m unittest discover -s scripts -p test_prepare_superassist_runtime.py -v
```

应用 JVM 测试可使用 `-PlearningPreview=true -PdevTools=false :app:testDebugUnitTest`。脚本校验、JVM 测试、Lua 测试和手机功能验收是不同层面的检查；其中任何一项通过都不代表所有手机、联网 API 或宿主聊天应用都已端到端验证。

## 4. 使用自己的正式签名

公开仓库不提供开发者私钥。新发行者应生成并妥善备份自己的长期密钥；例如在仓库同级的 `signing` 目录生成，密码由命令交互输入：

```powershell
New-Item -ItemType Directory -Force ../signing
keytool -genkeypair -keystore ../signing/superassist-release.jks -alias superassist -keyalg RSA -keysize 3072 -validity 10000
```

创建本地 `app/keystore.properties`，用自己的实际值填写，下面仅为格式：

```properties
storeFile=../../signing/superassist-release.jks
storePassword=YOUR_LOCAL_STORE_PASSWORD
keyAlias=superassist
keyPassword=YOUR_LOCAL_KEY_PASSWORD
```

`storeFile` 相对于 `app` 目录解析。此配置和密钥不应提交、上传或加入源码交付包。构建后通过 Android Build Tools 中的 `apksigner verify --verbose --print-certs <APK路径>` 验证实际签名。更新已安装版本需要相同包名和相容的签名；自行生成的新密钥不能直接覆盖由其他密钥签名的版本。应先核对证书并安排数据迁移，不要为安装测试随意卸载有数据的输入法。

## 5. 原生源码、可选模型与发布边界

对应原生与 Office 源码、版本来源、第三方许可证及已知限制，见 [SUPERASSIST-THIRD-PARTY.md](SUPERASSIST-THIRD-PARTY.md)。公开发行应连同对应源码附件提供，保留许可和版权标识。可以用固定清单生成源码附件：

```powershell
python scripts/superassist-runtime-sources.py fetch
python scripts/superassist-runtime-sources.py verify
python scripts/superassist-runtime-sources.py bundle --output build/SuperAssist-runtime-sources.zip
```

这些命令获取/验证对应源码并打包，**不负责生成原生二进制**。如自行重编本地库，需遵循各组件的原生工具链和构建说明，记录新的产物哈希并重新测试；不能继续把新产物标成官方 APK 中的原始文件。当前没有完成整个原生工具链的位级可复现构建验证。

本地翻译、Kokoro 语音和手写等可选模型由应用模型管理按需下载，并非第二个 APP，也不包含用户 API Key、云盘密码、个人收藏或设置。可选模型可能有各自的分发或商业使用限制，尤其不能把主程序许可推导为所有模型都可自由商用。
