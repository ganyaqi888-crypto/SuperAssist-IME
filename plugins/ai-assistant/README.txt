AI 全能助手 0.1.5
社区贡献：斗笠夜雨；GPL-3.0-or-later。不是 CyIME 官方发行版。

一体化安装
本项目的 Android 安装包内置此助手，首次启动离线安装并在键盘菜单显示“AI 助手”，无需另外导入插件。
随 APK 更新仅升级更旧的代码；同 ID 的 API 配置、技能、用户停用选择和按钮位置保留。
该助手与原有 AI 回复 / AI 改写使用不同 ID，互不覆盖。
接口地址、密钥、模型名称由用户在手机设置中填写。发布包不包含账号或密钥。

界面与功能
顶部是输入框原文／本轮问题；单行“技能：名称 ▾”展开选项，选定后收起并生成。
结果分为“AI 分析”和“可复制回复”。分析是面向用户的结论、依据或建议，不是隐藏思维过程。
新版宿主自动提供复制回复、光标处插入、替换原文；仅正文上屏，不混入分析。
所有上屏操作均需点击，不调用应用发送按钮或回车发送。保持原来的语音、手写和剪贴板功能。
自定义技能在“设置”里的提示词卡片管理，可增删、改名、修改模板和顺序。
每个技能可选择独立问答、文字变换或本地计算模式，并单独控制连续对话。
内置问答、计算、分析、翻译、客户回复、商务谈判、英语学习等模板；可以复制后修改。
连续对话只在当前插件进程内保存；下一问保留上下文，清空对话或插件重载后删除历史。

OpenAI 兼容接口
支持自定义 HTTPS baseUrl、API Key、模型、系统提示词和输出预算。
思考参数可选 reasoning_effort / thinking / enable_thinking；只有用户选择时才发送相应字段。
不同服务商参数不统一，不支持的参数将显示实际 HTTP 错误，不暗中重复请求。
接口输出使用 analysis/reply JSON 结构；格式错误时明确提示，不把混合内容当作可复制正文。
原版宿主没有结果操作能力标记时，仍提供原生文本栏长按复制的兼容路径。

本地数学
普通算式不联网，使用受限有理数解析器精确计算十进制四则运算。
中间整数绝对值上限 10^12；超界、非法输入、除零直接报错，不静默降精度。
三角函数、开方等明确标记浮点近似，角度使用弧度；百分号表示除以100。
文字应用题可让 AI 拟定算式，但须用户核对假设与单位后，再交本地引擎求值。
不执行 load/eval/系统命令，也不把模型输出当作可执行代码。

构建与验证
仓库根目录运行：python scripts/bundle-ai-assistant.py
产物：app/src/learning/assets/builtin-plugins/ai-assistant.xipk
验证源代码与包一致：python scripts/bundle-ai-assistant.py --check
打包文件为白名单，不包含 tests、用户配置、缓存或 API Key。
该目录也可用 scripts/build-plugins.ps1 / build-plugins.sh 构建独立导入包。

Lua 回归测试使用 tests/Runner.java 和 tests/suite.lua；需要 JDK 17+、LuaJ 3.0.1、Gson 2.11.0。
javac -encoding UTF-8 -cp "<luaj.jar>;<gson.jar>" -d <classes> plugins/ai-assistant/tests/Runner.java
java -cp "<classes>;<luaj.jar>;<gson.jar>" Runner plugins/ai-assistant plugins/ai-assistant/tests/suite.lua
Linux/macOS 的 classpath 分隔符为冒号。
测试使用虚构 HTTP 响应，覆盖请求角色、技能存储、错误处理、本地数学和宿主结果操作能力。
这是自动化回归测试，不替代手机键盘操作与真实 API 服务验收。
