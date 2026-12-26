# SmartTeachPen（STP）

面向课堂大屏的 Windows 悬浮批注工具。竖式胶囊主栏常驻屏幕边缘，随手批注、圈画、清屏、点名；顶栏还带一块 ClassIsland 风格的看板，能显示课表、天气、时钟。

- 仓库：<https://github.com/HelloBang-Dev/SmartTeachPen>
- 问题反馈：<https://github.com/HelloBang-Dev/SmartTeachPen/issues>
- 当前版本：1.0.01 阿尼厄娜（正式版）
- 许可：GPL-3.0

## 特点

- **单文件运行**：只有一个 `SmartTeachPen.exe`，双击即用，不装运行库、不写注册表；首次运行在同级建 `data\` 存配置与插件。
- **低配友好**：以 1 GB 内存的老教学机为基线做的取舍，主栏与批注层都按轻量实现。
- **插件化**：市场、看板、CI 兼容层都是普通插件包（`.stp.plugins`），可装可卸；也可以自己写。
- **能跑 ClassIsland 插件**：CI 1.x / 2.0 / 2.2 三代 `.cipx` 包都能读，机器上不需要装 ClassIsland。

## 主要功能

### 主栏

- 96 px 宽的竖式胶囊，贴边悬浮；单击圆形按钮展开/收起，按住可整体拖动。
- 拖到边界会自动回弹，不会被甩到屏幕外找不回来。
- 展开后是批注工具栏；进入批注模式时主栏自动伸长，露出撤销 ⟲ 与清屏（垃圾桶）两个图标。

### 批注

- 画笔支持压感速度变宽；**圆形面积擦**配大小滑块，不用来回换工具。
- **清屏**留整块画布备份，点一次 **撤销** 即可还原，不怕误清。
- 支持定格画面、穿透点击、选择/移动批注；批注层始终在内容之上。

### 点名

- 半透明独立浮层，表格导入名单，随机抽取。
- 语音播报可选系统 TTS 或 Edge TTS，默认只念姓名，前后文可自定义。

### 工具

- 尺规工具层：直尺、量角器贴屏测量。
- 设置页九项导航：基本、存储、隐私、外观、组件、天气、更新、插件、主题、提醒、关于。

### SmartTeachIsland（STI，内置看板）

SmartTeachIsland 是 SmartTeachPen 原生看板插件，支持课程表、天气、时钟。

- 屏幕顶端 CI 同款横幅：日期、时钟（`ntp.aliyun.com` 校时）、天气、CSES 课表的当前/下一节课。
- CI 同款上课/下课提醒横幅与全屏波纹特效；STI 工作时主栏的天气简报自动让位。
- 读 CSES 统一课程表交换格式文件（设置里选文件即可）。

### CI通（ClassIsland 插件兼容层，内置）

- 直接导入 `.cipx` 插件包并运行，**不依赖已安装的 ClassIsland**，也不弹 CI 主界面。
- 三代插件分线适配：CI 1.x 走内嵌 1.x 运行环境，CI 2.0 线走 `data\cihost\v21`，CI 2.2 线走 `data\cihost\v22`。
- 插件自带的设置页会嵌进 STP 设置窗（设置 → CI通 下面），不另开窗口。
- CI 插件的提醒交给 STI 用 CI 同款横幅渲染，语音走 STP 的 TTS；还能给插件模拟亮/暗模式与主题色。

### 扩展市场（SmartTeachTool，内置）

在线逛插件与主题，一键安装；市场本身也是普通插件。

## 系统要求

| 项目 | 要求 |
|---|---|
| 系统 | Windows 10 / 11（x64） |
| 内存 | 1 GB 起可运行，2 GB 以上更从容 |
| 运行库 | 无需安装，exe 自包含 .NET 8 |
| 触控 | 支持鼠标、触摸屏、手写笔（压感） |

## 使用

1. 把 `SmartTeachPen.exe` 放到一个固定目录（例如 `D:\SmartTeachPen\`），双击运行。
2. 首次启动会走一遍欢迎向导：建名单、选主题、装快捷键方式。
3. 主栏出现在屏幕右侧；单击圆形按钮展开工具栏。
4. 右键托盘图标可打开设置、切换主题、重启或退出。

升级时**只替换 exe** 即可，`data\` 目录里的配置、插件、名单都会保留。

## 目录结构

```
SmartTeachPen.exe
data\
├─ config\        配置（app.json、ui.json、pending-request.txt）
├─ plugins\       已安装插件（每个插件一个目录 + plugins.json）
├─ ciplugins\     导入的 ClassIsland 插件包与 citong.json
├─ cienv\         CI 1.x 插件运行环境（首启自动铺）
├─ cihost\        CI 2.x 内核 v21 / v22（首启自动解压）
├─ themes\        主题包（.stptm）
├─ roster\        点名名单
├─ cache\         缓存
└─ logs\          日志（crash.log、builtin.log、tts.log）
```

## 插件与主题

- **插件包** `.stp.plugins`：本质是 zip，内含 `manifest.json`、入口 dll、可选 `icon.png`。双击即可安装，也可在 设置 → 插件 里安装本地包。
- **主题包** `.stptm`：双击安装到 `data\themes`，在 设置 → 主题 里切换。
- 内置插件（SmartTeachTool / SmartTeachIsland / CI通）随 exe 自带，装好就在，不能卸载。
- 第三方插件开发：引用 `SmartTeachPen.PluginApi`，实现 `IStpPlugin`，需要界面再加 `IStpUiPlugin` / `IStpSettingsPlugin`。当前插件 API 版本 `1.5`，1.x 系列向后兼容。

## 从源码构建

```powershell
# 需要 .NET 8 SDK
cd SmartTeachPen\SmartTeachPen
dotnet publish -c Release -r win-x64
# 产物：bin\Release\net8.0-windows\win-x64\publish\SmartTeachPen.exe
```

单文件发布参数（压缩、ReadyToRun、内嵌 CI 运行环境）都写在 `SmartTeachPen.csproj` 里，直接 publish 即可。

## 已知限制

- 仅支持 Windows 10 / 11，界面按自绘标题栏设计，不适配系统标题栏。
- CI 2.2 线插件按更新的 Avalonia 编译，个别插件在 `v22` 内核里仍可能加载失败（日志在 `data\cihost`）。
- CI 插件页面嵌在设置页里时，个别插件的文件选择框可能弹不出来，可改用「单独开窗」。

## 致谢

- [inkeys](https://www.inkeys.top/)：批注交互的参考对象。
- [ClassIsland](https://github.com/ClassIsland/ClassIsland)：插件体系、看板与提醒渲染的灵感来源。
- [HarmonyOS Sans](https://developer.huawei.com/consumer/cn/)：界面字体。
- 小米天气：天气数据来源。

## 许可

本项目以 GPL-3.0 发布，详见 `LICENSE`。
