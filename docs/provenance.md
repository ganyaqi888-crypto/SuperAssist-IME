# 来源与改动记录

## 项目关系

| 项目 | 来源与说明 |
| --- | --- |
| 超级助手输入法 / SuperAssist IME | 斗笠夜雨维护的独立定制版本，仓库 https://github.com/ganyaqi888-crypto/SuperAssist-IME |
| CyIME | Cyletix 维护，https://github.com/Cyletix/CyIME |
| Xime | CyIME 的上游来源，https://github.com/ximeiorg/Xime |
| Rime | 相关核心输入引擎，https://rime.im/ |

原项目名称用于说明来源；不表示原作者参与、认可或担保本定制发行。原有版权与适用许可不因改名而移除。

## 已有开发记录

既有开发基线：`b5b22ef887fa4fd6e4ff98e96b44d52c14c36e20`。

上一轮公开贡献参考：[`92b5ab95d96143e7fa755eeea582f59782d9eabc`](https://github.com/ganyaqi888-crypto/CyIME/commit/92b5ab95d96143e7fa755eeea582f59782d9eabc)，含 AI 插件、英语学习/TTS、资料库与预览、设置备份、工具栏高度及宿主集成。该源码仍在原 fork 中保留；上游讨论为 [Issue #946](https://github.com/Cyletix/CyIME/issues/946)。

新品牌源码快照已按本次冻结清单导入，APK 发行仍待验收。本仓库不会将上一轮参考提交、个人 APK 或历史测试结论冒充为新版本的对应源码及验收。

主开发指定新版本应用源码基线为 `b5b22ef887fa4fd6e4ff98e96b44d52c14c36e20`，原生运行库来源为 `1da5128d7bd0cacd2427d52181df7013f62010cd`。干净导入需保留 `.gitmodules` 和七个固定 gitlink，并将原生组件映射到对应来源/补丁及源码 companion bundle；最终以本版冻结材料核验。

每次应用源码导入和发行须补充：实际基线与新提交、修改文件与功能说明、许可证/资源来源、构建方法、依赖版本及验证范围。发行标签固定到包含这些材料的提交。

## 许可材料

- 继承源码遵循 GPLv3，原作者的版权头、NOTICE 和许可证文件须保留。
- CyIME/Xime 名称、Logo、图标及官方签名不因 GPL 自动取得品牌使用许可。新发行使用自己的品牌和身份，并持续说明来源。
- CMUdict、OpenDocument.core、Kokoro、sherpa-onnx、eSpeak NG、翻译模型及其他运行时分别适用自身条款，不能只用一份 GPL 总许可替代。
- 最终 APK 所含组件和资源须按实际打包内容核查；对许可不明或不适合公开分发的资源，先排除或取得许可，不凭旧自用验收推定可公开。
- 仅提供代码仓库链接并不足以证明满足所有二进制分发要求。每个公开 APK 须能对应到完整、可取得的源码及构建所需材料；如使用预制组件，记录其源码、版本、来源和许可。

本文件记录来源与发布准备，并不声明所有未来资源已完成许可审查。
