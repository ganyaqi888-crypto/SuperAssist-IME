# 本地听写模型及依赖

[csukuangfj / sherpa-onnx-streaming-paraformer-bilingual-zh-en](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-paraformer-bilingual-zh-en/tree/8e40c43232a1c5c66c82111efc5820d3accca11b) 的模型卡标注 [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0)。本项目直接使用该版本的量化模型和词表，未做修改或再训练。将下列文件放到程序目录下的 `models/paraformer/`。

| 文件 | SHA-256 |
| --- | --- |
| encoder.int8.onnx | 81A70226A8934E6ED92AA1D4FC486B428B5398E2F2619ED4897B7294CAB90E9A |
| decoder.int8.onnx | F3CCA9F77BB9D93C8FCBFB63AE617B6B1EE96818DF3AA3B151C40658FE38594F |
| tokens.txt | 59ABA8873A2ED1E122C25FEE421E25F283B63290EFBDE85C1F01A853D83CB6E6 |

听写使用 NAudio 和 [sherpa-onnx 1.13.8](https://github.com/k2-fsa/sherpa-onnx/tree/v1.13.8)。运行库固定版本、提取步骤和校验值见 [运行库说明](../NOTICE.md)。请保留原始许可证和第三方声明。sherpa-onnx 构建中的 kaldi-decoder、kaldi-native-fbank、kaldifst、OpenFst、simple-sentencepiece 采用 Apache 2.0，nlohmann/json 采用 MIT，hclust-cpp 使用 BSD 2-Clause，kissfft 使用 BSD 3-Clause。使用的 [Eigen 3.4.0](https://gitlab.com/libeigen/eigen/-/tree/3.4.0) 头文件按 MPL 2.0 分发，可在链接中获取对应源代码。本项目未修改上述第三方组件。

点击开始后，默认麦克风以 16 kHz、单声道 PCM 录入。本地听写模块仅在内存中处理音频，不保存录音。请在安静环境使用，并核对人名、数字、专有名词。
