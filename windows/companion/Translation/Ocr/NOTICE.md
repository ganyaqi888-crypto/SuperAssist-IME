# 图片识字

使用 [PaddlePaddle/PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) 的 PP-OCRv5 中文移动模型，由 [RapidAI/RapidOCR v3.9.2](https://github.com/RapidAI/RapidOCR/tree/v3.9.2) 分发 ONNX 版本，遵循 [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0)。保留 PaddleOCR-LICENSE 和 RapidOCR-LICENSE。模型权重未经本项目改动。

将下列文件按表中名称存入 `models/ocr/`。

| 原始来源 | 文件 | SHA-256 |
| --- | --- | --- |
| [检测模型](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/onnx/PP-OCRv5/det/ch_PP-OCRv5_det_mobile.onnx) | det.onnx | 4D97C44A20D30A81AAD087D6A396B08F786C4635742AFC391F6621F5C6AE78AE |
| [识别模型](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile.onnx) | rec.onnx | 5825FC7EBF84AE7A412BE049820B4D86D77620F204A041697B0494669B1742C5 |
| 取自 rec.onnx 元数据中的 character 字段，末尾补一个换行符 | characters.txt | D1979E9F794C464C0D2E0B70A7FE14DD978E9DC644C0E71F14158CDF8342AF1B |

安装 Python 的 onnx 模块后，可在模型目录运行下列代码生成 UTF-8 字符表。

```python
import pathlib
import onnx
metadata = {m.key: m.value for m in onnx.load("rec.onnx").metadata_props}
pathlib.Path("characters.txt").write_bytes((metadata["character"] + "\n").encode("utf-8"))
```

运行库提取步骤见 [运行库说明](../NOTICE.md)。本地识字针对水平排版的中英文内容，倾斜、低分辨率、多栏以及复杂表格可能导致识别或顺序错误。请核对原图。
