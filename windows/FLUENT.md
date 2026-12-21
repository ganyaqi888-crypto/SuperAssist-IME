# 桌面界面清单与设计系统

基线为 dac943f。Windows 桌面沿用 WPF、Win32 TSF 与系统文件对话框。原有设置使用横向选项卡，小窗口重复显示标题，独立模块内散落浅色画刷、手写尺寸与自绘控件，深色和高对比度无法统一。剪贴板监听由网络同步启停控制，迁移应让历史浏览独立，并让仅本机采集单独、主动开启，保持原默认隐私范围。

| 入口 | 实际界面与子状态 |
|---|---|
| DesktopApp、InputOptions、BarLayout | 托盘、设置、输入和学习、迁移、候选显示、浮栏编排、帮助与隐私 |
| FloatingBar、candidate_window | 拖动、切换、工具菜单、录音反馈、拼音与候选、页码和选中态 |
| LibraryPanel、LibraryProviders、HabitPanel | 常用资料、附件、检索、分类、编辑、预览、单页、导入导出、WebDAV、百度授权、习惯共享 |
| ClipboardPanel | 文字历史、查找和复制、同步、配对、接收确认、附件入口 |
| TranslationPanel | 翻译、AI 技能、服务、密钥、模型、复核、播放、错误和取消 |
| VoicePanel、HandwritingPanel | 实时听写、鼠标笔迹、手写候选、上屏与复制 |
| setup.cpp、安装程序与标准对话框 | 系统权限、选择器、确认与错误窗口，沿用系统可访问性和本地化 |

当前桌面没有独立多轮对话历史、完整技能编辑器等业务，不创建空入口。窗口保持原生标题栏。控件优先引用 Fluent.xaml 语义画刷，Studio.xaml 统一内容模板。按钮 Tag 使用 primary、danger、text、icon，开关使用 switch。动态文字用 Ink、Secondary、Success、Warning、Danger、Info。强调色上用 OnAccent。图标字体 SymbolFont。正文 14，控件 13–14，辅助 12，分区 16，标题 20。间距使用 4、8、12、16、24、32。默认控件高 32，紧凑 28，边角 5，卡片 8。悬停 100 毫秒、面板 150 毫秒，跟随系统动画设置。候选和录音不等待转场。独立工具窗口从紧凑尺寸开始，放大时优先给内容增加空间。

## 实现约定

| 文件 | 职责 |
|---|---|
| companion/Fluent.xaml、Appearance.cs | 颜色、系统字体、图标、尺寸、主题切换、系统强调色的对比度及托盘菜单。高对比度下使用系统控件和系统颜色。 |
| companion/Studio.xaml | 输入框、密码框、按钮、标签、滑块、复选、开关、展开区、菜单、滚动条、焦点、列表、网格和进度状态。主按钮前景随强调色调整。 |
| companion/SettingsView.cs | Fluent.Label、Symbol、Button、Card、Name 和 Pin，侧栏、设置检索及工具入口。图钉切换时同步更新提示和辅助名称。 |
| companion/DesktopApp.cs、WindowPlacement.cs | 保留系统标题栏、缩放和关闭按钮。工具各有独立窗口。保存显示器、相对位置和逻辑尺寸，恢复时限制在工作区内。 |
| src/candidate_theme.h、candidate_window.cpp | 原生窗口按缩放测量字形和间距，区分选中、悬停、按下，保留分页和原有选择逻辑。系统配置按低频定时器刷新。 |
| companion/BarLayout.cs、FloatingBar.cs | 不激活目标之外的窗口，按已保存的顺序生成按钮，未识别的旧工具标识会被过滤。支持三种大小、折叠和更多菜单。 |
| companion/Clipboard | [本机历史、配对、加密和传输边界](companion/Clipboard/README.md)。不因为浏览历史就打开采集。 |
| companion/Library | [分类、视图、缩放、预览和离线行为](companion/Library/README.md)。虚拟化列表、并行上限和窗口内预览缓存限制资源占用。 |
| companion/Translation | 窄窗口上下排列，宽窗口左右对照。AI 技能和 API 设置在独立翻译窗口内，密钥使用密码控件。停止仅在处理期间显示。 |
| companion/Translation/Voice、HandwritingPanel.cs | 听写默认 410 × 380，手写 370 × 422。听写长文可滚动编辑，语音整段复核需要本次授权。手写在原编辑器无法确认时保留组合文字。 |

### 维护规则

- 新工具通过 DeskWindow.Register 接入。窗口标识与既有设置相容，独立于语言模型和云端学习。外观保存在本机 SuperAssist 目录的 appearance.ini，位置在 windows 子目录，资料视图在 library-view.json。这些设置不参与设备同步。
- 普通界面通过动态资源或 Tone 引用语义画刷，避免把颜色写进业务流程。图标优先使用 Windows 自带的 Segoe Fluent Icons，回退到 Segoe MDL2 Assets。图标按钮同时提供工具提示和自动化名称。系统文件框、确认框、安装向导及窗口控制按钮沿用系统或安装器原生界面。
- 输入与学习页窄屏改单列。Ctrl+F 检索设置，回车进入匹配分类，Esc 清除搜索。剪贴板支持方向键、回车、Delete 和 Shift+F10。资料库用 Ctrl+滚轮缩放。手写区用数字 1–6 选字，PageUp 和 PageDown 切换候选。
- 取消了 Windows 的图片识字和屏幕选区入口，移除旧识字模型。图片附件、图片预览、PDF 单页、语音和手写识别继续工作。手机端不受本次修改影响。

### 回归入口

用 Build-Desktop.ps1 构建到独立目录。构建会执行 --self-test、--bar-test 和 --studio-test。设置进程环境 SUPERASSIST_PREVIEW=1 可用 --studio-test 将测试图输出到随机临时目录。用 SUPERASSIST_DARK=0 或 1 分别渲染两种配色。测试以合成数据创建真实 WPF 窗口句柄并离屏绘图，不使用私人草稿或真实麦克风。倍率为 100%、125%、150%、175%、200%，分别测最小、默认和加宽布局。手写还通过 WPF 路由按键检查翻页和选字。系统标题栏和桌面遮挡不在离屏结果内。

运行 [翻译与听写测试](companion/Translation/tests/README.md)、剪贴板和资料库各自的 tests 项目，并使用 pressure.py 检查独立引擎。发布前还需人工覆盖不同应用中的 TSF 上屏、物理混合 DPI、读屏器、高对比度和真实麦克风。非专用测试账户不得录制私人输入。
