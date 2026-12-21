# Windows 本地翻译与第三方软件

## 翻译模型

两组 OPUS-MT 模型来自 University of Helsinki 的 Helsinki-NLP 项目。本应用使用 Xenova 发布的 ONNX 转换与量化结果，未再训练或改动这些文件。应用中的分词、贪心解码和风险提示由本项目实现。署名不表示原作者为本产品背书。

| 方向 | 原作者与许可 | 打包使用的固定版本 |
| --- | --- | --- |
| 中译英 | [Helsinki-NLP / opus-mt-zh-en](https://huggingface.co/Helsinki-NLP/opus-mt-zh-en/tree/cf109095479db38d6df799875e34039d4938aaa6) · [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) | [Xenova / opus-mt-zh-en](https://huggingface.co/Xenova/opus-mt-zh-en/tree/39d480d52a9ea3065a1f117adfe4dbc55de10e6f) |
| 英译中 | [Helsinki-NLP / opus-mt-en-zh](https://huggingface.co/Helsinki-NLP/opus-mt-en-zh/tree/408d9bc410a388e1d9aef112a2daba955b945255) · [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) | [Xenova / opus-mt-en-zh](https://huggingface.co/Xenova/opus-mt-en-zh/tree/046f55aec303cdee3e0318604406d4df20f1e8ea) |

从对应的 Xenova 固定版本取 `config.json`、`tokenizer.json`、`onnx/encoder_model_quantized.onnx`、`onnx/decoder_model_quantized.onnx`。四个文件按原文件名平铺至程序目录下的 `models/zh-en/` 或 `models/en-zh/`，注意下载模型本体，不能使用 Git LFS 指针。

## 从官方包提取运行库

发布目标为 Windows x64、.NET 9 WPF。可从下表 NuGet 官网下载相应版本的 .nupkg，按 ZIP 解压，只取指定文件放到程序目录。使用时保留各项目原始许可证与第三方声明。下列托管 DLL 均按原字节使用。

| 包与许可 | 包内路径 |
| --- | --- |
| [Microsoft.ML.OnnxRuntime.Managed 1.28.0](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime.Managed/1.28.0) · MIT | `lib/net8.0/Microsoft.ML.OnnxRuntime.dll` |
| [System.Numerics.Tensors 9.0.0](https://www.nuget.org/packages/System.Numerics.Tensors/9.0.0) · MIT | `lib/net9.0/System.Numerics.Tensors.dll` |
| [NAudio.Core 2.2.1](https://www.nuget.org/packages/NAudio.Core/2.2.1) · MIT | `lib/netstandard2.0/NAudio.Core.dll` |
| [NAudio.WinMM 2.2.1](https://www.nuget.org/packages/NAudio.WinMM/2.2.1) · MIT | `lib/netstandard2.0/NAudio.WinMM.dll` |
| [org.k2fsa.sherpa.onnx 1.13.8](https://www.nuget.org/packages/org.k2fsa.sherpa.onnx/1.13.8) · Apache 2.0 | `lib/net8.0/sherpa-onnx.dll` |

本地运行库来自 [k2-fsa/sherpa-onnx 1.13.8 Windows x64 no-tts](https://github.com/k2-fsa/sherpa-onnx/releases/download/v1.13.8/sherpa-onnx-v1.13.8-win-x64-shared-MT-Release-no-tts.tar.bz2)。原始 tar.bz2 的 SHA-256 为 `4B0A94F7B5C606B1B64A19A831C2127559E4B3D34E195465EBC7BE73D9ED4783`。执行 `tar -xf sherpa-onnx-v1.13.8-win-x64-shared-MT-Release-no-tts.tar.bz2` 后仅取下列三个文件，平铺到程序目录。该构建不含 TTS，英语朗读使用 Windows 系统 SAPI。

| 原始文件 | SHA-256 |
| --- | --- |
| sherpa-onnx-c-api.dll · Apache 2.0 | 86C7807D12982AA31C5CAE57C686F30DF9E5D5DB4309B314D1EFD5C873A8333C |
| onnxruntime.dll · MIT | 7F66F939A881BAF4F46A2216496798EDF4A1429878B646D12674AA62F27D8A25 |
| onnxruntime_providers_shared.dll · MIT | 551D0E1FE4C227D8542314BA718D52F4379E0C7BFE729A37C59833A884E27B4D |

[ONNX Runtime](https://github.com/microsoft/onnxruntime) 原生版为 1.28.2。请一并保留微软的许可、第三方声明和语音运行库依赖声明。语音模型与依赖说明见 [Voice/NOTICE.md](Voice/NOTICE.md)，图片识字说明见 [Ocr/NOTICE.md](Ocr/NOTICE.md)。

## 使用边界

离线模型只生成参考译文。商业沟通前请逐项检查否定、金额、币种、日期、收付款主体和交期，尤其注意原文中的例外条件。风险提示无法穷尽语义错误。联网功能需自行配置可信的 HTTPS 接口，点击发送时会发出当前草稿，可能产生费用。
