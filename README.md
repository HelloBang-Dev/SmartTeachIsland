<div align="center">

# SmartTeachIsland（STI）

**SmartTeachPen 原生课堂看板插件**

让教学大屏的课表、天气、时钟与课堂提醒集中显示，为课堂提供统一、轻量的信息展示体验。

[![GitHub](https://img.shields.io/badge/GitHub-HelloBang--Dev-181717?logo=github)](https://github.com/HelloBang-Dev/SmartTeachIsland)
[![License](https://img.shields.io/badge/License-GPL--3.0-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4?logo=windows)](https://github.com/HelloBang-Dev/SmartTeachIsland)

</div>

---

## 项目简介

SmartTeachIsland，简称 **STI**，是面向班级教学场景的课堂看板插件。它可以作为 SmartTeachPen 的内置组件运行，在屏幕顶部展示日期、时钟、天气、当前课程和下一节课等信息，并提供上课、下课提醒与全屏特效。

STI 参考 ClassIsland 的看板交互与信息展示方式，同时与 SmartTeachPen 的批注、点名、语音播报和插件生态协同工作。

- 主项目：[SmartTeachPen](https://github.com/HelloBang-Dev/SmartTeachPen)
- 问题反馈：[Issues](https://github.com/HelloBang-Dev/SmartTeachIsland/issues)
- 许可协议：[GPL-3.0](LICENSE)

## 主要功能

### 课堂信息看板

- 显示当前日期、星期和实时时钟。
- 支持网络校时，默认使用 `ntp.aliyun.com`。
- 显示当前课程、下一节课及课程剩余时间。
- 支持天气信息展示，可与 SmartTeachPen 的天气组件协同。
- 提供 ClassIsland 风格的顶部横幅与信息布局。

### 课程表导入

- 支持读取 CSES 统一课程表交换格式文件。
- 可在设置中选择课程表文件。
- 自动识别当前课程、下一节课和课程时间段。
- 课程信息可与课堂提醒、语音播报及其他插件联动。

### 上课与下课提醒

- 支持上课、下课提醒横幅。
- 提供全屏波纹等提醒特效。
- 提醒内容可与 SmartTeachPen 的 TTS 语音播报结合。
- 当 STI 工作时，SmartTeachPen 主栏的天气简报可自动让位，避免信息重复显示。

### 插件协同

- 作为 SmartTeachPen 原生插件运行。
- 可接收 CI 通及 ClassIsland 兼容插件产生的课程状态和提醒信息。
- 插件设置页可嵌入 SmartTeachPen 设置窗口。
- 支持与 SmartTeachPen 的主题、明暗模式和主题色联动。

## 工作方式

```text
CSES 课程表 / 天气数据 / 系统时间
              ↓
        SmartTeachIsland
              ↓
  顶部看板、课程状态、提醒横幅
              ↓
 SmartTeachPen 批注 / TTS / 插件生态
