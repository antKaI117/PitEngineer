<div align="center">

# PitEngineer

**面向 iRacing 的开源 Windows AI 赛道工程师**

按住通话键提问，松开即可听到基于实时遥测与双 SQLite 历史数据的无线电回复。

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6.svg)](#快速开始)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg)](#从源码构建与测试)
[![Dual SQLite v2](https://img.shields.io/badge/SQLite-In--Memory%20%2B%20WAL-003B57.svg)](#系统架构)

**简体中文** · [English](README.en.md) · [交互式架构图](https://antkai117.github.io/PitEngineer/) · [下载 Releases](https://github.com/antKaI117/PitEngineer/releases)

</div>

---

## 为什么做 PitEngineer？

在耐力赛和激烈攻防中，车手没有时间切屏看遥测表或心算油耗。**PitEngineer** 将本地确定性赛车计算、双 SQLite 整场历史查询、可替换的 **LLM** 与本地中英文语音管线结合在一起：

- **所有关键数据本地计算**：从 iRacing 本地共享内存 SDK（60 Hz）实时读取，油耗、配速、差距、进站窗口、弯道对比、天气风向全部由本地确定性算法与 SQLite 计算，**绝不让 LLM 凭空估算数字**。
- **1–2 轮双 SQLite 智能问答**：常见即时问题 1 轮直答；复杂历史与跨圈比较由 LLM 生成单条唯读 SQL 查询 **内存 `:memory:` + 硬盘 WAL** 双 SQLite，第 2 轮等待超过 `300 ms` 自动播放预录确认提示（“我查一下 / 收到，稍等”）。
- **4 道本地硬安全校验**：数字白名单、进站指令授权、泛指邻车匿名规则与 `<= 500 ms` 新鲜度检查；任意一道未通过即自动安全回退本地事实模板。
- **完全可替换的 LLM 与本地语音**：支持任意 OpenAI 兼容接口（云端 API 或本机 Ollama 等模型），内置本地 STT / TTS、FFmpeg 无线电滤镜与防穿透透明字幕。
- **离线可用 & 故障隔离**：STT、LLM、TTS 或音频异常均不中断 60 Hz 遥测采集；无网络时无缝退回本地路由与离线模板。

---

## 系统架构

<a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-zh.html">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/architecture-zh-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/diagrams/architecture-zh-light.svg">
    <img alt="PitEngineer 系统架构图" src="docs/diagrams/architecture-zh-light.svg" width="100%">
  </picture>
</a>

<p align="center">
  <a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-zh.html">打开交互式架构图（支持缩放、节点详情、深浅色切换与源码跳转） ↗</a>
</p>

### 核心设计要点

| 层级 | 模块 | 职责与边界 |
|---|---|---|
| **呈现层** | `RaceEngineer.App` (WPF) | 极简驾驶页、分页设置页、全局 F9/F10 热键、透明字幕覆盖层与音频设备管理；**零策略计算** |
| **应用协调层** | `RaceEngineer.Application` | `RaceInteractionCoordinator` 统一入口；隔离 PTT 问答、F10/4Hz 自动播报与 60Hz 采集；`RaceRadioQuery` + `SqlRadioEvidence` 执行双轮查询与 4 道校验 |
| **核心领域层** | `RaceEngineer.Core` | 动态 SDK Schema 解析（无硬编码偏移）、不可变 `RaceSnapshot`、`StrategyEngine` 策略分析、`RaceIntelligenceStore` 热缓存（近 50 圈 / 2 分钟高频）与安全策略 |
| **持久化层** | `RaceEngineer.Persistence` | 基于 Windows 原生 `winsqlite3` 的双 SQLite：后台队列异步落盘 WAL `race.db`，查询时以唯读 `ATTACH mode=ro` 挂入 `:memory:` 合并即时表，提供 16 个公开唯读视图与 Authorizer 沙盒（200ms / ≤100 行 / 防常数伪造） |
| **本地语音运行期** | `voice-server` | 独立 Python 语音与向量 worker（faster-whisper / Sherpa STT、Piper / MeloTTS / MOSS-TTS-Nano TTS、E5 向量），支持 Intel 混合核心 E-Core 调度 |

---

## 赛道工程师功能层

<a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/features-zh.html">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/features-zh-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/diagrams/features-zh-light.svg">
    <img alt="PitEngineer 赛道工程师功能层能力树" src="docs/diagrams/features-zh-light.svg" width="100%">
  </picture>
</a>

<p align="center">
  <a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/features-zh.html">打开交互式功能层能力树（支持分支折叠、搜索与点击查看源码） ↗</a>
</p>

---

## 比赛中可以怎么问？

无需背诵固定口令，支持中英文自然提问、短期上下文追问与口语改口（也支持直接输入文字）：

| 主题 | 问法示例 | 说明 |
|---|---|---|
| **燃油与进站** | “还能跑几圈？” “目前的油够完赛吗？” “下次进站要加多少升？” | EWMA 有效圈油耗、进站窗口与补油量；观战／队友驾驶全零油量自动视为未知 |
| **前后车与名次** | “前车领先我多少秒？” “后车是不是在追近？” “P1 和 P2 差多少？” | 同组别过滤、跨起终点与套圈处理；泛指前后车默认不主动念姓名或车号 |
| **圈速与历史 SQL** | “列出我最近 3 个已完成圈（含无效圈）” “最近三圈哪圈最快？” | 通过唯读 SQLite 自由查询整场圈速、Stint、进站记录与历史天气／差距 |
| **弯道与个人趋势** | “哪个弯我比前车慢最多？” “我在三号弯慢多少？” “我最近哪个赛段变慢？” | 内置 **260 个赛道／布局条目、2,283 条弯道与地标记录**，基于 60Hz 实测分段对比 |
| **天气与轮胎** | “现在赛道干还是湿？” “有人先换雨胎了吗，圈速怎样？” “现在风向如何？” | 干／湿胎圈速对比、同组首台换胎观察与车体相对风向评估 |
| **赛程与车辆状态** | “比赛还剩多少时间？” “这圈最高尾速多少？” “刹车偏比多少？” “还剩几个叉？” | 同时输出剩余时间与估算圈数；唯读读取刹车偏比、尾翼、车损维修与事故积分 |
| **主动安全播报** | 按 **F10** 或开启 **4Hz 自动播报**（不启用麦克风） | 油量临界、后车压力、前方慢车障碍、湿滑弯道风险、连续弯道 ABS 与赛道边界提醒 |

---

## 安全边界与隐私承诺

- **只提供建议，不接管驾驶**：绝不控制转向、油门、刹车或更改车辆调校；唯一可选的进站指令是**下一站干／湿胎预备**，必须单独开启、二次语音确认、实时数据有效并写入本地审计日志。
- **拒绝过时与幻觉数据**：超过 `500 ms` 的过期遥测不提供精确实时建议；未知数据明确报未知；LLM 回答中每个数字必须来自本地快照或 SQL 查询结果白名单。
- **本地隐私优先**：API Key 仅存操作系统凭据存储（不写入配置文件或日志）；原始 60 Hz 遥测、SessionInfo YAML 与麦克风音频绝不上传至外部模型。

---

## 快速开始

### 方式一：下载安装包（推荐）

前往 [Releases](https://github.com/antKaI117/PitEngineer/releases) 下载 Windows 安装包：
- **完整版（Full）**：内置中英文语音识别与中英文播报（MeloTTS + Piper）。
- **英文语音轻量版（English TTS）**：仅内置英文 Piper 播报，仍支持中文界面与中英文提问。

安装后步骤：
1. 打开 **Settings → Voice** 选择麦克风与识别／播报语言，等待本地语音模型预热完成。
2. 打开 **Settings → AI Provider** 配置任意 OpenAI 兼容 **LLM**（例如 DeepSeek、OpenAI、本机 Ollama 等），填入 Base URL、模型 ID 与 API Key。
3. 启动 iRacing，确认已连接后按住 **F9** 提问、松开收听回复（**F10** 触发手动赛况报告）。

### 方式二：从源码构建与测试

#### 环境要求
- Windows 10 / 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Python 3.10+ 与 FFmpeg（仅在运行本地语音服务时需要）

#### 构建与运行 Smoke Tests

```powershell
# 编译整个解决方案（警告视为错误）
dotnet build iRacingRaceEngineer.sln -warnaserror

# 运行全部 100 项确定性 Smoke Tests（含双 SQLite、安全校验与策略测试）
dotnet run --project tests/RaceEngineer.SmokeTests/RaceEngineer.SmokeTests.csproj

# 启动 WPF 桌面应用
dotnet run --project src/RaceEngineer.App/RaceEngineer.App.csproj
```

#### 运行 Python 语音安全测试（可选）

```powershell
cd voice-server
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -m unittest discover -s tests
```

> 语音模型权重（Whisper / Piper / MeloTTS / MOSS）不随 Git 仓库分发，请按 `voice-server/README.md` 指引下载或使用 Release 安装包。

---

## 仓库结构

```text
PitEngineer/
├── src/
│   ├── RaceEngineer.App/          # WPF 桌面界面、热键、字幕覆盖层与本地语音运行期
│   ├── RaceEngineer.Application/  # 交互协调、Dual SQLite v2 问答、白名单校验与 300ms 提示
│   ├── RaceEngineer.Core/         # SDK 解析、不可变快照、策略引擎、热缓存与安全策略
│   └── RaceEngineer.Persistence/  # winsqlite3 硬/内存双 SQLite、16 视图与 Authorizer 沙盒
├── tests/
│   ├── RaceEngineer.SmokeTests/   # 100 项核心策略、SDK、SQLite 与安全验证测试
│   └── RenderShellPreview.ps1     # 无网络 WPF 界面渲染检查脚本
├── voice-server/                  # 本地 STT / TTS / E5 向量 worker 与 Python 安全测试
├── docs/
│   ├── diagrams/                  # 中英文浅／深色 SVG 与交互式 HTML 架构／功能图
│   ├── radio-reply-language-standard.md
│   └── speech-runtime-separation.md
├── scripts/                       # 校验与赛道地标导入脚本
├── THIRD_PARTY_NOTICES.md         # 第三方依赖与模型声明
└── LICENSE                        # GNU General Public License v3.0
```

---

## 开源许可

本项目以 **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)** 开源，详见 [LICENSE](LICENSE)。第三方组件、音频引擎与预训练模型权重各自遵循其原有许可协议，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
