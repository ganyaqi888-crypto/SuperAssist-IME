# 运行库、模型和资源许可（发布准备）

本说明区分执行代码与运行数据，最终以冻结 APK 的组件清单为准。本次源码清单及来源材料已由主开发审阅冻结；最终 APK 尚待按公开提交重建并完成设备验收。详见 [本版第三方材料](SUPERASSIST-THIRD-PARTY.md)。

主开发已报告排除授权无法确认的 `ChaiPUA-0.2.7-snow.ttf`，缺失时回退系统字体。本独立公开仓库也不导入该字体；本地完整历史备份与公开仓库是不同范围。发布前仍须检查最终 APK 文件清单确认排除生效。

| 组件层次 | 示例 | 发布时需要记录的内容 |
| --- | --- | --- |
| 应用与原生运行库 | 应用 Kotlin/Java/Lua、librime、sherpa-onnx、ONNX Runtime、slimt | 精确源码版本、构建脚本/选项、适用许可证、版权声明、原生库来源和哈希 |
| 文档引擎 | OpenDocument.core 及其运行依赖 | 引擎源码版本、MPL-2.0 与传递依赖声明、对应源码取得方式、实际打包文件 |
| 模型权重 | Kokoro、翻译/识别模型 | 模型版本、来源、许可、哈希、下载或随包方式；不能套用运行库许可 |
| 模型配套数据 | eSpeak NG 数据、词表与音色数据 | 各自的许可和来源，不能一律归为 Kokoro 或 sherpa-onnx 的 Apache-2.0 |
| 词典、字体与其他资源 | CMUdict、输入方案、字体、图标 | 原声明、允许分发的条件、具体来源；许可不明资源不能按主项目 GPL 自动放行 |

已知参考：CMUdict 使用其随附许可；OpenDocument.core 7.12.6 为 MPL-2.0；Kokoro 权重和 sherpa-onnx 分别标 Apache-2.0，eSpeak NG 数据另有 GPL 条款。slimt 固定版本 COPYRIGHT 允许 GPL 第二版或以后版本，不能仅据简写认作 GPLv2-only。所有判断仍须对应实际打包版本。

单 APK 是安装体验，不表示只有一个许可证，也不表示必须把模型权重都放进 APK。模型可在应用内下载，但下载入口、固定校验、失败提示和适用许可仍应清楚可见。

对于预制 `.so`、JAR、WASM 等组件，记录下载来源并不自动替代需要提供的对应源码。冻结交接须把实际使用的组件映射到来源、提交/版本、补丁和构建选项；无法取得或不能合规分发的内容应在发行前处理。

最终发行应附上实际资产/依赖清单以及应用内“关于 → 开源许可证”的对应材料。本说明不是完整 SBOM，也不是全量许可审查已经通过的声明。

已导入 `release/provenance`、`docs/SUPERASSIST-THIRD-PARTY.md`、`scripts/superassist-runtime-sources.py` 及固定版本来源清单。源码 companion bundle 的大小和 SHA-256 已核对；归档计划随未来 APK Release 提供，当前没有 Release 附件，也未把 198 MB 归档加入 Git。

最新交接的 `SuperAssist-runtime-sources.zip` 已独立核对为 `198405006` 字节，SHA-256 见[发布证据草稿](release-evidence-draft.md)。归档尚未据此自动导入或公开。主开发已确认 Office `odr-core.wasm` 的 MPL 许可/对应源码，本次新清单明确允许并已导入该文件；应按精确路径、版本和哈希审核，不沿用旧源码贡献中“所有 WASM 均排除”的规则。
