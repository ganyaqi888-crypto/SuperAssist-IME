# Windows 模型回归测试

需要 Windows x64 和 .NET 9 SDK。按 [运行库说明](../NOTICE.md) 准备 DLL 和模型目录，也可直接指向发布包中包含八个 DLL 的目录。下例在当前 tests 目录运行，修改第一行指向本机目录。

```powershell
$inputs = 'D:\SuperAssist\companion'
dotnet build TranslationChecks.csproj -c Release "-p:Inputs=$inputs"
$test = '.\bin\Release\net9.0-windows\TranslationChecks.dll'
dotnet $test
dotnet $test "$inputs\models"
dotnet $test "$inputs\models" --panels
dotnet $test "$inputs\models" --ocr
dotnet $test "$inputs\models" --audio
```

- 无参数执行商务风险检查、方向判断、文本分段与模拟接口测试，不发送网络请求。
- 指定模型目录后执行真实中英 ONNX 推理、过期取消和五路并发排队测试。
- `--panels` 只在内存中检查三个面板在两种尺寸下的布局和连续 101 次预览后的最终结果，使用独立配置路径，未操作桌面窗口。
- `--ocr` 使用 WPF 在内存绘制虚拟订单，不读桌面和剪贴板。测试分别识别整图和指定矩形，另测空白图与中断。
- `--audio` 需要中文 SAPI 语音包。测试向内存流合成同一句话，使用五种分块长度验证流式听写，不请求麦克风或播放音频。不同地区语音包可能产生不同转写结果。

合成样本的通过率不代表真实使用准确率。请勿用这些数字推算真实报价或通话的错误率。
