> Android 1.2.2 和 1.2.0 复用与 1.0.0 相同的固定原生依赖版本。[下载 Android 原生及 Office 对应源码](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.0.0/SuperAssist-runtime-sources.zip)。

# SuperAssist IME：第三方组件与源码材料

本文件针对 Android 公开发行构建。项目本体沿用 CyIME 的 GPL-3.0-or-later 许可；修改贡献署名为“斗笠夜雨”。项目名称变化不改变原作者版权和第三方许可。可收费分发、可商用，不等于可以删去原许可或把这一派生输入法闭源发行。以仓库根目录 `LICENSE`、各源码文件声明及第三方许可原文为准。

## 随发行包一起提供的材料

- 本仓库的对应发行提交：Android/Kotlin/Lua 源码、JNI 包装层、构建脚本、改动说明。
- `release/provenance/runtime-sources.json`：固定的官方源码地址、版本或提交、归档字节数和 SHA-256。
- `release/provenance/native-binaries.json`：所复用官方原生库的来源及逐文件校验值。
- `release/provenance/native-source-comparison.json`：142 个 JNI、原生构建脚本和离线翻译文件与原发行提交的比较结果。
- `release/provenance/license-sources.json` 与 APK `assets/licenses/`：许可和版权声明的来源及校验值。
- GitHub Release 附件 `SuperAssist-runtime-sources.zip`：对应原生运行库、eSpeak/Piper 和 Office 引擎的源码材料及版本固定的构建脚本。它是本仓库对应发行源码的补充，不能替代本仓库。

不要在源码、附件或 APK 中加入 API Key、坚果云应用密码、用户词库、收藏资料、手机备份或签名私钥。恢复个人开发环境需要的签名材料应单独保存在私有备份中，不属于公开源码包。

## 原生运行库来源

复用的 arm64-v8a 原生库来自 [CyIME 1.16.8 官方发行](https://github.com/Cyletix/CyIME/releases/tag/1.16.8) 的 `CyIME-1.16.8-arm64-v8a.apk`，SHA-256：

```
97c2f34f555fa4f13f2d717ad8976c05e2eb6d1dde220f580c92414a501405a3
```

该发行指向提交 [`1da5128d7bd0cacd2427d52181df7013f62010cd`](https://github.com/Cyletix/CyIME/tree/1da5128d7bd0cacd2427d52181df7013f62010cd)。14 个 APK 原生库均按 SHA-256 核对为原发行中的相同文件；应用新增 Kotlin 功能不会改写这些库。当前 JNI 包装层及离线翻译构建源码的 142 个相关文件，在将工作区 CRLF 规范化为 Git 的 LF 后，与该发行提交逐文件相同。此记录证明来源与对应源码关系；不声称已经在另一台电脑完成原生库逐字节重建。

`SuperAssist-runtime-sources.zip` 从该提交中选入 `app/src/main/jni`、原生构建逻辑、补丁和 `tools/offline_translate`。旧 APK 的字体、模型和其它二进制资产不随这一源码子集重新分发。各子模块在独立、固定哈希的源码归档中提供；解压后按原仓库 `.gitmodules` 指定的位置放置，或直接 `git submodule update --init --recursive`。

| 组件 | 来源和版本 | 许可及对应源码位置 |
| --- | --- | --- |
| CyIME JNI、Cylm、手写 JNI、ONNX 包装层 | 上述 CyIME 发行提交 | GPL-3.0-or-later；本仓库及 `cyime-runtime-source` |
| Rime | ximeiorg/librime `1141816890b0d675dc1223f79cb0bd328d7b3fdd` | BSD；归档包含其源码，依赖另有固定归档 |
| librime-lua / Lua | 插件及 thirdparty 分支的两个固定提交 | 插件 GPL-3.0，Lua MIT；原许可保留 |
| Octagram / Predict | manifest 中固定的插件提交 | 各归档内原许可；随 GPL 应用提供对应源码 |
| glog、LevelDB、Snappy、yaml-cpp、marisa、OpenCC、Boost | Rime 子模块及 Boost 1.89.0 | BSD、MIT、Apache-2.0、Boost；各自原许可 |
| slimt 与 cytranslate JNI | DavidVentura/slimt `fdc0f98706b193bf17cb419f2fe08bf1d9913607` | slimt `COPYRIGHT` 明确 GPL-2.0-or-later，包含 Apache-2.0 / MPL-2.0 来源代码；随 GPL-3.0 应用分发 |
| SentencePiece、ruy、cpuinfo | slimt 递归子模块固定提交 | Apache-2.0 / BSD；归档及通知随包提供 |
| Sherpa-ONNX | v1.13.8 / `11afbd009a7f8c08f4bcf2fc1b265d0df4670fbf` | Apache-2.0；包含启用的 TTS/音频依赖 |
| eSpeak-NG | `ed530aa113046142eb5115cf2fc9157854d0ffe1` | GPL-3.0-or-later，另有 Apache/BSD/Unicode 文件；完整源码归档保留相应许可 |
| Piper phonemize | `f3ff95afc03640bc1399e113e83361192a2fafb4` | MIT；uni-algo 为 Unlicense；源码和通知已包括 |
| Sherpa 音频依赖 | kaldi-native-fbank 1.22.3、kaldi-decoder 0.3.0、simple-sentencepiece 0.7、hclust-cpp 2026-02-25、OpenFST、Eigen 5.0.1、JSON 3.12.0 | 原始固定版本源码和许可见归档；实际启用分支由 Sherpa CMake 控制 |
| ONNX Runtime Java/native | `com.microsoft.onnxruntime:onnxruntime-android:1.28.0`；Sherpa 静态库构建另固定 1.28.2 | MIT；[1.28.0 源码](https://github.com/microsoft/onnxruntime/tree/v1.28.0)、[Sherpa ONNX Runtime 构建仓库](https://github.com/csukuangfj/onnxruntime-libs/tree/v1.28.2) 和 Sherpa 的带哈希构建配方 |
| AndroidX native utilities / libc++ | AndroidX Camera 1.6.2、Compose 传递依赖及 Android NDK 运行库 | APK 附带原 NOTICE；AndroidX Apache-2.0/BSD，libc++ Apache-2.0 WITH LLVM-exception；按固定 Gradle/NDK 版本获取对应 SDK 源码 |

Sherpa AAR 原件为 [sherpa-onnx-static-link-onnxruntime-1.13.8.aar](https://github.com/k2-fsa/sherpa-onnx/releases/download/v1.13.8/sherpa-onnx-static-link-onnxruntime-1.13.8.aar)，SHA-256 `b22c3fc1b6a45666d28892bb2f7694beeb77a8362d7ebd77c1a5431ec9435471`。编译时只取其 Java classes；APK 使用与其 arm64 库相同的官方 CyIME 库，避免重复打包。Java/native 版本必须一起保留。

上游 `tasks-offline-translate.gradle.kts` 中的独立预编译翻译库预期哈希，与发布 APK 中的已打包库哈希不同，当前独立下载入口也未核实可用。因此本发行通过已校验的官方 APK 获取这一个库，不把该下载入口标成可重现成功。若改为原生源码构建，应运行 `tools/offline_translate/build-android.sh`、记录新产物 SHA-256 并重新验收翻译；不能静默忽略哈希校验。

## Office 排版预览

`app/src/learning/assets/library-office` 中的引擎来自 npm `@opendocument/odr-core@7.12.6`，源码提交 [`03f676ce16e8f2d1a46290391580d2c361e19e95`](https://github.com/opendocument-app/OpenDocument.core/tree/03f676ce16e8f2d1a46290391580d2c361e19e95)，许可 MPL-2.0。原引擎 `.js/.mjs/.wasm` 文件未经修改；应用自己的页面桥接代码在本仓库。MPL 组件源码与其 `conanfile.py`、`conan.lock`、WASM 工作流一并提供。

官方 npm 包地址为 `https://registry.npmjs.org/@opendocument/odr-core/-/odr-core-7.12.6.tgz`，npm integrity：

```
sha512-rjxnuY3jjBFZFrC/mflfphpQlB874FpNCyE5kpRxAScyF3/UXupc/p7uFZ16A0whNKrBoJJmVw4+13VmmwVRgA==
```

正式包补全了构建配置中八项生产依赖的许可文本：pugixml 1.15（MIT）、Botan 3.14.1（BSD-2-Clause）、fmt 11.2.0（MIT）、md4c 0.5.2（MIT）、miniz 3.1.1（MIT）、nlohmann_json 3.12.0（MIT）、OpenJPEG 2.5.4（BSD）、utfcpp 4.0.9（Boost）。文本位于 `assets/licenses/office`。官方 WASM 配方使用 Emscripten 3.1.73、C++23 和 `-fwasm-exceptions`；未启用 HTTP server、CLI、Python 绑定或测试程序。Conan 锁中的测试/工具包不代表它们一定被链接到 APK。

## 字体、词库和模型

- 公开构建不携带 `ChaiPUA-0.2.7-snow.ttf`。其精确字体文件缺少明确许可元数据，不能仅凭某个来源仓库的总许可推断字体授权。缺失该字体时走系统字体回退；特殊 PUA 五笔拆字形状可能无法显示，普通中文、拼音、英文不受影响。
- APK 自带的 Silero VAD 为 MIT 组件。Kokoro 神经语音、Firefox/slimt 翻译和 MathWriting 模型权重不在当前 APK 内，按功能由模型管理另行下载。
- Kokoro 模型卡与 Apache-2.0 说明、eSpeak 代码许可分别保留，不能把“模型 Apache-2.0”当成整套 TTS 引擎只有 Apache-2.0。
- MathWriting 数据/模型具有非商业限制；如要做商业产品或商业模型分发，必须单独判断该项，不能将输入法本体可商用推导为所有可选模型均可商用。
- 词库和分词数据的上游来源及声明沿用原 `NOTICE` 和 `assets/licenses`；发布时保留这些声明。

## 获取和验证源码附件

在本仓库根目录执行（不要求安装额外 Python 包）：

```sh
python scripts/superassist-runtime-sources.py fetch
python scripts/superassist-runtime-sources.py verify
python scripts/superassist-runtime-sources.py bundle --output build/SuperAssist-runtime-sources.zip
```

已有下载可通过 `--directory /path/to/source-archives` 复用。脚本验证尺寸及 SHA-256，不执行归档中的程序，不修改手机，不下载模型，不接触签名私钥。原 CyIME 源码归档会被筛选为原生/构建源码子集后加入附件；其它依赖归档保持原样，方便独立检查原许可。

这份附件不是全套 Android SDK/NDK 的离线镜像。构建仍需仓库锁定的 Gradle、JDK、Android SDK/NDK 和 Maven/Conan 工件；相关构建文件提供固定版本及下载配方。对外发布 APK 时，应让本仓库对应提交、此附件及其 SHA-256 与 APK 同时可下载，保留它们之间的对应关系。

## 签名与备份

开发阶段安装包使用本机 Android Debug 证书。正式发行应采用独立的长期正式签名；已有手机的原签名必须通过受支持的签名轮换链衔接并实际验证覆盖升级。更改名称本身不要求更改应用 ID。维持 `com.cyletix.cyime.learning` 可以保留这一派生版的本地数据；它不能覆盖原版 `com.cyletix.cyime`。

公开源码和公开 APK 不含签名私钥、旧 Debug keystore、云密码或用户资料。可重建的私有开发备份需要额外保留 `.git`、未提交改动、原官方 APK、预提取资产/原生库、Sherpa AAR/classes、依赖归档、准确构建命令及独立保管的签名材料。

## 离线联想素材

[索引生成脚本](../tools/build_continuations.py) 读取 chinese-poetry 2.0.1 和 opencc-js 1.0.5 的 npm 源包，结合项目自编条目生成索引。许可原文随 [联想资源](../app/src/learning/assets/continuations/) 一并提供。复现时请将两个压缩包命名为 chinese-poetry-2.0.1.tgz 和 opencc-js-1.0.5.tgz，并运行 python tools/build_continuations.py 加上两个文件所在目录。
