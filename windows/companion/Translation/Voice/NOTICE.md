# 本地听写模型及依赖

[csukuangfj / sherpa-onnx-streaming-paraformer-bilingual-zh-en](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-paraformer-bilingual-zh-en/tree/8e40c43232a1c5c66c82111efc5820d3accca11b) 的模型卡标注 [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0)。本项目直接使用该版本的量化模型和词表，未做修改或再训练。将下列文件放到程序目录下的 `models/paraformer/`。

| 文件 | SHA-256 |
| --- | --- |
| encoder.int8.onnx | 81A70226A8934E6ED92AA1D4FC486B428B5398E2F2619ED4897B7294CAB90E9A |
| decoder.int8.onnx | F3CCA9F77BB9D93C8FCBFB63AE617B6B1EE96818DF3AA3B151C40658FE38594F |
| tokens.txt | 59ABA8873A2ED1E122C25FEE421E25F283B63290EFBDE85C1F01A853D83CB6E6 |

听写使用 NAudio 和 [sherpa-onnx 1.13.8](https://github.com/k2-fsa/sherpa-onnx/tree/v1.13.8)。运行库固定版本、提取步骤和校验值见 [运行库说明](../NOTICE.md)。请保留原始许可证和第三方声明。sherpa-onnx 构建中的 kaldi-decoder、kaldi-native-fbank、kaldifst、OpenFst、simple-sentencepiece 采用 Apache 2.0，nlohmann/json 采用 MIT，hclust-cpp 使用 BSD 2-Clause，kissfft 使用 BSD 3-Clause。使用的 [Eigen 3.4.0](https://gitlab.com/libeigen/eigen/-/tree/3.4.0) 头文件按 MPL 2.0 分发，可在链接中获取对应源代码。本项目未修改上述第三方组件。

## 长时听写

选择麦克风后点「开始听写」。上方显示本机识别的原文，下方按段自动中英互译，使用已有的 [OPUS-MT 模型](../NOTICE.md)。独立听写窗口没有五分钟定时停止。识别时显示最近的内容，点「结束」后可查看、编辑原文和分别复制全文。手动修改不超过 5 万字符的草稿后会在本机重新翻译。断句和标点按停顿、句型估计，临时译文可能随原文更新。请核对人名、数字、专有名词和标有「请核对」的句子。

- 默认不保存。开始前勾选「自动保存录音和文字」后，文件写入 `%LOCALAPPDATA%\SuperAssist\Dictation` 下独立的会话目录。点「本地记录」查看。录音为 16 kHz 单声道 16 位 PCM WAV，每十分钟一卷，约 115 MB/小时。原文和译文分开保存，时间为本次录音中的分段起点。文件是普通本地文件，未单独加密，不自动清理。请先确认有权录音，并注意剩余磁盘空间。
- 结束会处理最后一段。取消或关闭窗口会停止录音并恢复先前草稿，已写入的文件仍保留，未定稿的文字可能缺失。清空、编辑、AI 校对都不改动已保存文件。若写入失败，自动保存停止，仍可结束后复制文字。
- 「区分说话人」按每段的基频和音色特征估计最多六个匿名编号。资料不足时显示未知。编号仅限本轮，相似声线、语调变化或多人同时讲话会影响分组，不能用来确认身份。
- 录音和实时翻译都在本机处理。AI 校对需要另行配置并开启，结束时才会向所选服务提交本次听写文字，超出 12,000 字符跳过。浮栏原位输入和记事本保持各自的录音流程，不使用本窗口的录音存档或说话人分组。

## 离线测试

在本目录使用 Windows x64 和 .NET 9 SDK，将 `Inputs` 指向[运行库说明](../NOTICE.md)中的 DLL 目录。执行 `dotnet run --project tests/VoiceChecks.csproj -c Release -p:Inputs=D:\SuperAssist\companion`。测试仅使用内存面板、合成信号和临时文件，包含 57,600 段的模拟会话，不启用麦克风。追加 `-- D:\SuperAssist\companion\models` 还会使用本机模型验证快速编辑、清空、浮栏长草稿转译。另见[流式语音与本机模型测试](../tests/README.md)。
