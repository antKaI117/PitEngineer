<div align="center">

# PitEngineer

**面向 iRacing 的开源 AI 语音赛道工程师**

内置 **260 个赛道／布局、2,283 条弯道与地标数据**，结合本地确定性策略、**Race Intelligence**、双 SQLite 整场历史查询与可替换 **LLM**，支持中英文无线电问答、进站策略和事件触发自动赛况播报。

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6.svg)](#运行环境与数据说明)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg)](#方式二从源码构建与测试)
[![Dual SQLite v2](https://img.shields.io/badge/SQLite-In--Memory%20%2B%20WAL-003B57.svg)](#系统架构与-race-intelligence)

**简体中文** · [English](README.en.md) · [交互式架构图](https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-zh.html) · [Releases](https://github.com/antKaI117/PitEngineer/releases)

</div>

---

## 系统架构与 Race Intelligence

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

- **60 Hz 本地遥测与新鲜度边界**：从 iRacing 本地共享内存动态解析变量表头（无硬编码偏移），输出不可变 `RaceSnapshot`。`DataAge` 以最后一次变更的 SDK tick 计算，超过 `500 ms` 不提供精确实时建议；一旦观察到真实会话快照，断线绝不回退模拟数据。
- **Race Intelligence（`RaceIntelligenceStore` 内存热缓存）**：纯 C# 有界滑窗维护每台车近 50 圈有效／无效圈摘要、2 分钟高频车况、60 Hz 最高尾速峰值、弯道／赛段分段对比、天气与进站事件，并将车辆身份（`SubSessionID + CarIdx`）与耐力赛换棒车手（`UserID`）分离，供策略计算与 4 Hz 自动播报微秒级读取。
- **双 SQLite 整场历史查询（内存 `:memory:` + 硬盘 WAL `race.db`）**：后台队列异步落盘整场耐力赛历史；在线问答时以唯读 `ATTACH mode=ro` 挂入内存 `:memory:` 合并最新快照，开放 16 个公开唯读视图（`v_race_state`、`v_player_laps`、`v_matched_corners`、`v_pit_stops`、`v_stints` 等），受 SQLite Authorizer 沙盒（200 ms 超时、≤100 行、禁写、防常数伪造）约束。
- **1–2 轮双语问答与 4 道安全校验**：所有关键赛车数字均在本地确定性计算，绝不让 **LLM** 凭空估算。常见实时问题 1 轮直答；历史与跨圈比较由 LLM 生成唯读 SQL 进入第 2 轮（等待超过 `300 ms` 自动播放预录确认提示）。所有模型答覆均经数字白名单、进站指令授权、泛指邻车匿名规则与新鲜度校验，未通过即安全回退本地事实模板。
- **故障隔离与隐私优先**：STT、LLM、TTS 或音频异常均不中断 60 Hz 遥测采集；原始 60 Hz 遥测、SessionInfo YAML、麦克风音频与 API Key 均留在本机。

| 层级 | 模块 | 职责与边界 |
|---|---|---|
| **呈现层** | `RaceEngineer.App` (WPF) | 主驾驶页、分页设置、全局快捷键、透明字幕覆盖层、麦克风与音频播放；**零策略计算** |
| **应用协调层** | `RaceEngineer.Application` | `RaceInteractionCoordinator` 统一入口，隔离 PTT 问答、报告按键与 4 Hz 自动播报；`RaceRadioQuery` + `SqlRadioEvidence` 编排双轮 SQL 问答与 4 道安全校验 |
| **核心领域层** | `RaceEngineer.Core` | 动态 SDK 解析、`RaceSnapshot`、`StrategyEngine`、`RaceIntelligenceStore` 热缓存、`SituationReportEngine` 与安全策略 |
| **持久化层** | `RaceEngineer.Persistence` | 原生 `winsqlite3` 硬盘 WAL + 内存 `:memory:` 双 SQLite、16 个唯读视图、Authorizer 沙盒与场次关闭后导出 |
| **本地语音运行期** | `voice-server` | 独立 Python 语音与向量 worker（faster-whisper / Sherpa STT、MeloTTS / Piper / MOSS TTS、E5 向量），支持 Intel E-Core 调度 |

---

## 快速开始

### 方式一：安装包快速上手

1. 前往 [Releases](https://github.com/antKaI117/PitEngineer/releases) 安装并启动 PitEngineer，在设置中选择麦克风、语音语言和通话快捷键。
2. 如果要使用在线 **LLM**，请先[配置 API Key](#配置-api-key选用)。
3. 启动 iRacing，等待数据连接和本地语音模型就绪。
4. 按住通话键（默认 **F9**）提问，松开后听回复；也可以直接输入文字或按独立报告快捷键（默认 **F10**）。

#### 配置 API Key（选用）

本地语音和部分本地回答不需要 API Key。在线 **LLM** 需要你自己的服务账号和密钥，安装包不附带密钥。

1. 在 [DeepSeek 开放平台](https://platform.deepseek.com/api_keys) 或任意 OpenAI 兼容服务商创建自己的 API Key（也支持本机 Ollama 等兼容接口）。
2. 在 PitEngineer 的 **设置 → 模型供应商** 中选择对应预设（如 **DeepSeek**，基础 URL 为 `https://api.deepseek.com`）或 **OpenAI 兼容**。
3. 填入账号可用的**模型 ID**和自己的 **API Key**，勾选「使用模型处理复杂问题及赛况报告措辞」，点击「套用设定」。回到主界面，用一个比赛问题试问。

> API Key 仅在本次运行有效（不写入配置文件或日志），重启 App 后需要重新输入。请勿将密钥贴到 GitHub、截图或反馈日志里。

### 方式二：从源码构建与测试

环境要求：Windows 10/11 (x64)、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（如需运行本地语音服务，另需 Python 3.10+ 与 FFmpeg）。

```powershell
# 编译整个解决方案（警告视为错误）
dotnet build iRacingRaceEngineer.sln -warnaserror

# 运行 100 项确定性 Smoke Tests（含 SDK、策略、Race Intelligence、双 SQLite 与安全校验）
dotnet run --project tests/RaceEngineer.SmokeTests/RaceEngineer.SmokeTests.csproj

# 启动 WPF 桌面应用
dotnet run --project src/RaceEngineer.App/RaceEngineer.App.csproj
```

可选：运行 Python 语音安全与合约测试（语音模型权重不随仓库分发，详见 `voice-server/README.md`）：

```powershell
cd voice-server
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -m unittest discover -s tests
```

---

## 目前能问什么？

> 以下是功能和问法示例，不需要逐字照读，也支持中英文自然提问。具体回答能否给出精确数字，取决于游戏数据、连接状态、有效样本积累以及是否配置在线模型；未配置在线模型时，复杂历史查询和追问会退回本地路由或提示不可用。

### 比赛里可以怎么问？

下面选自实际反馈中的提问和历史回归用例，比单独报一个功能名称更接近比赛中的交流。每个箭头表示收到回复后再问下一句，不是要求一次说完；它们用于说明查询用途，不代表任意复杂组合在所有场景都能完美处理。

**追前车，先看差距，再看有没有机会**

> “前车和我的差距。” → “我能追上他吗？” → “我在哪个弯比前车慢？”
>
> “What's the gap to the car ahead?” → “Can I catch him?” → “At which corner am I slower than the car ahead?”

差距、相对配速和弯道损失是不同信息。应用需要分别检查当前差距和有效记录；仅有差距时，不能据此承诺追得上。

**关注后车，不只问他离多远**

> “后车距离。” → “他是不是正在追近？” → “后车在哪个弯对我们的优势最大？”
>
> “What's the gap behind?” → “Is he closing on us?” → “At which corner does he have the biggest advantage?”

连续追问依赖最近话题；切换对象时明确说“后车”，比只说“他”更清楚。

**决定什么时候进站，而不是只查剩余油量**

> “目前的油量够跑到终点吗？” → “我能再撑一圈才进站吗？” → “下一站要补几升？”
>
> “Can we make the finish on this fuel?” → “Can I do one more lap before pitting?” → “How many litres do we need at the next stop?”

这些是不同的策略查询，回答需要当前燃油、有效油耗和比赛进程；询问补油量不会执行加油。

**看实际换胎效果，不只问现在下不下雨**

> “这个路面还适合继续用干胎吗？” → “干湿胎的 crossover 到了吗？” → “有人先换胎了吗？换完后圈速如何？”
>
> “Are dry tyres still suitable?” → “Have we reached the dry-to-wet crossover?” → “Has anyone switched tyre type, and how is their pace after the stop?”

换胎收益需要已经观察到的有效圈速，不能只凭下雨或某辆车进站就下结论。

**查指定对手，明确比较对象**

> “第一和第二相差多少？”
>
> “比较 P1 和 P12 的上一圈圈速。” → “那 P12 呢，跟他上一圈比差多少？”
>
> “What is the gap between P1 and P2?” / “Compare the last lap times of P1 and P12.”

多组别比赛请明确组别（例如“组别第一名”）。句内口语改口（如“第一，不，第二名比我快多少？”）仍在持续改进，目前不作为可靠用法承诺。

**车辆反馈和设置追问，不等于控制车辆**

> “后轮很挣扎。”
>
> “brake bias 目前是多少？” → “帮我调一下。”

主观反馈以简短确认接收，不凭空诊断胎温或磨损，也不例行连串反问。刹车比可以唯读查询，但要求调整时会说明需车手手动操作，绝不声称已经调整。

---

下面按功能域列出完整查询范围，方便查找：

### 燃油与进站

| 可以查询 | 问法示例 |
|---|---|
| 当前燃油和可支持的圈数 | “还剩多少油？”“现在的油还能跑几圈？” |
| 是否足够跑到比赛结束 | “这些油能跑完吗？”“Can we finish on this fuel?” |
| 能否再留在赛道上一圈 | “还能再跑一圈吗？”“Can we stay out one more lap?” |
| 当前是否需要进站、是否有立即进站的依据 | “现在该进站吗？”“这圈需要进站吗？” |
| 进站窗口 | “进站窗口是什么时候？”“What is our pit window?” |
| 下一次进站建议补油量 | “下次进站要加多少油？”“How much fuel should we add?” |

燃油续航、补油量和进站窗口基于有效圈 EWMA 油耗与比赛进程计算（观战／队友驾驶产生的全零油量自动视为未知，不误报 `0.0 L`）。刚连接、有效圈不足或缺少可靠进站损失时，会保守回报未知。进站建议不是已执行进站服务。

### 圈速、目标配速与历史表现

| 可以查询 | 问法示例 |
|---|---|
| 当前建议的比赛配速（Push / Race / Save） | “我应该跑什么配速？”“What is my target pace?” |
| 最近圈速与目标的差距 | “我比目标慢多少？”“How far off target am I?” |
| 个人赛段表现趋势 | “我最近哪个赛段变慢了？”“Are my sectors getting worse?” |
| 历史圈速与跨圈查询（双 SQLite） | “列出我最近 3 个已完成圈（含无效圈）”“最近三圈哪圈最快？” |

目标配速与趋势需要有效历史样本（样本不足时会明确标示暂定参考），它们不是保证能达到的圈速，也不代表已经诊断出变慢的原因。

### 前后车、排名与追赶

| 可以查询 | 问法示例 |
|---|---|
| 自己的组别排名 | “我现在组别第几？”“What is my class position?” |
| 前车、后车的差距 | “前车离我多少秒？”“后车差距多少？” |
| 前后车相对配速 | “前车每圈比我快多少？”“后车是不是在追近？” |
| 基于当前差距与有效配速的追赶判断 | “我能追上前车吗？”“Will the car behind catch me?” |
| 前后车的弯道表现对比 | “我在哪些弯比前车慢？”“后车在哪个弯追近我？” |
| 指定弯道对比 | “我在三号弯比前车慢多少？” |

差距不等于配速差，仅知道秒数不足以承诺能否追上；泛指前后车默认只用方向称呼，不主动念姓名或车号。弯道对比还需要相应赛道的弯道记录及双方有效样本，缺少记录时绝不编造损失位置。

### 弯道汇报与赛道覆盖

当前内置 **260 个 iRacing 赛道／布局条目、2,283 条弯道及地标记录**。同一赛车场的不同布局分别计数，因此不代表 260 座独立赛车场，也不代表全部布局都已完成实赛验证。

在能够匹配当前布局、且本车与对手已积累有效记录时，可以：

- 按需汇报相对前车或后车的主要弯道时间损失（支持 60 Hz 地标记录与 SQLite `v_matched_corners` 查询）。
- 使用弯号或已知地标说明差异发生的位置，而不只报告整圈配速差。
- 查询某个指定弯道，例如“我在三号弯比前车慢多少？”、“后车主要在哪些弯追近我？”或“Where am I losing time to the car ahead?”。
- 在启用自动报告、数据可靠并满足播报条件时，主动提示显著的弯道损失（并非每个弯或每圈都固定播报）。

弯道比较依据已观察到的分段记录，不是对下一圈的预测，也不代表已确认损失来自刹车点、走线或轮胎。没有匹配布局、样本不足或数据无效时，弯道功能会受限。

### 指定车辆与同组对手

可以按组别名次、车号或明确身份查询车辆，例如：

- “组别第一名上一圈多少？” / “What was P2's last lap?”
- “第二名和我差多少？” / “第一名和第二名相差多少？”
- “12 号车的车手是谁？”
- “前车用干胎还是雨胎？” / “组别第三名在维修区吗？”

当前支持范围包括：车手姓名、车号、组别／总排名、上一圈圈速、所在圈数、与本车的差距和圈差、是否在维修区、已知干／湿胎类型，以及两辆选定车辆的差距。多组别比赛建议明确说“组别第一名”。不支持读取对手完整车辆遥测。

### 天气、路面与风

| 可以查询 | 问法示例 |
|---|---|
| 当前天气和雨势 | “现在下雨了吗？”“雨势怎么样？” |
| 路面干湿状态 | “赛道现在有多湿？”“What are the track conditions?” |
| 气温和赛道温度 | “赛道温度多少？”“现在气温多少？” |
| 风速、风向及车身相对风况（逆风／顺风／侧风） | “现在风多大？”“风从哪个方向来？” |

回答以当前可用天气资料为依据，不保证预测未来几分钟是否下雨、雨何时停或某个弯道的即时抓地力。

### 干胎、雨胎与换胎后的表现

| 可以查询 | 问法示例 |
|---|---|
| 当前干／湿胎适用建议 | “现在适合干胎还是雨胎？”“Should we stay on slicks?” |
| 已观察到的干／湿胎配速差 | “现在雨胎比干胎快多少？” |
| 最先观察到的同组换胎车辆 | “谁先换了雨胎？” |
| 已观察到的换胎后圈速表现 | “换雨胎的车现在跑得怎么样？” |

配速对比只使用已获得的有效记录（略过出站圈），不是对所有车辆或未来圈速的保证。无线电胎种统一归一化为干胎／雨胎，不发布无依据的雨胎许可宣告，也不会把“后轮打滑”直接解释成轮胎过热或磨损。

### 车辆设置、最高尾速与维修

| 可以查询 | 问法示例 |
|---|---|
| 刹车平衡／Brake Bias | “现在 brake bias 是多少？”“刹车比多少？” |
| 已知尾翼设置或角度 | “尾翼现在设多少？”“What is my rear wing setting?” |
| 本圈、上一圈或本次记录中的最高尾速 | “上一圈最高尾速多少？”“这圈目前最高速度多少？” |
| 本圈与上一圈最高尾速对比 | “这圈最高尾速比上一圈高多少？” |
| 可用损伤及维修状态 | “现在有没有需要维修的损伤？” |
| 必要／可选维修的可用剩余时间 | “必要维修还剩多久？”“可选维修还要多久？” |

不同赛车暴露的设置不同；尾翼若仅提供档位，不会换算成角度；设置文件中的值也不会被当作已确认的实时调整值。最高尾速由 60 Hz 捕获，仅覆盖已记录且合法的赛道运行范围。维修计时需位于维修区、对应维修旗标为真且计时有效。不支持用模型猜测缺失的油温、胎温、胎压或部件损伤数据。

### 比赛进程、Stint、赛后总结与事故积分

| 可以查询 | 问法示例 |
|---|---|
| 当前会话类型、当前圈数 | “现在是什么会话？”“我现在第几圈？” |
| 比赛剩余时间或估算圈数 | “比赛还剩多久？”“还剩几圈？” |
| 当前 stint 已观察到的圈数 | “这个 stint 跑了几圈？” |
| 个人或本车累计事故积分 | “我现在几个叉？”“本车累计多少事故积分？” |
| 已知事故积分上限前的剩余额度 | “还剩几个叉？”“How many incident points remain before the limit?” |
| 本场观察摘要（赛后总结） | “赛后总结”“race debrief” |

计时赛同时提供格式化剩余时间与估算剩余圈数。个人积分与本车累计积分分开记录；未知的首次处罚门槛不会用取消资格上限代替，距上限数值也不是可以放心再发生事故的额度。

---

## 追问、反馈与连续对话

可以在同一话题内短暂追问（约 45 秒／2 圈内），例如：

> “前车差距多少？” → “他比我快吗？” → “后车呢？”

- 追问只保留短期话题与车辆指代，所有具体数字均从最新快照或 SQLite 重新计算。
- 刚播报完后车压力报告后，30 秒内可直接追问“他在哪里比我快？”或“他离我多远？”。
- 识别错对象时，可尝试“我说的是 P1”／“I meant the car behind”纠正主体。
- 可向工程师反馈主观驾驶感受（如“后轮在打滑”“车很推头”），这类反馈会被简短确认，而不被当作已证实的遥测诊断。
- 也可问“你是谁？”了解工程师身份；应用不是开放式百科聊天工具，无法从当前比赛资料回答的问题不保证可靠答覆。

---

## 查询与执行操作的区别

绝大多数功能均为唯读查询或建议：询问补油量不会自动加油，询问 brake bias 不会自动调整车辆。

当前唯一允许的进站指令是需主动启用的实验性功能：**为下一次进站准备干胎或雨胎**。

### 为下次进站准备干胎／雨胎

在设置中显式启用后，可以说：

- “帮我准备干胎。” / “Prepare dry tyres for the next stop.”
- “帮我准备雨胎。” / “Prepare wet tyres for the next stop.”

工程师会先请求确认；只有你再次明确确认、当前实时数据新鲜且车辆／会话满足条件时，才会通过 iRacing 广播接口设置下一次进站的四轮轮胎服务并写入本地审计日志。未确认、数据过期或条件不符时不会执行。

自动补油、快修、其他进站服务，以及转向、油门、刹车和车辆调校控制均不在此授权范围内。

---

## 周期监测与自动汇报

在设置中开启“自动汇报”后，应用会以 4 Hz 持续检查可用比赛资料并结合 60 Hz 危险侦测，选取值得提醒的变化主动播报，**不会按通话键或开启麦克风**。

**当前是事件触发的自动汇报，而不是每隔固定分钟／圈数念一遍完整赛况。** 没有达到条件的变化时保持安静；想立即听摘要，可随时按报告快捷键（默认 **F10**）或问“目前赛况怎么样？”。

### 可以主动汇报的内容

| 类型 | 可能播报的变化 |
|---|---|
| 燃油风险 | 燃油进入临界状态，或根据有效数据发现预计完赛燃油不足 |
| 前车追赶 | 有效差距和配速记录表明正在明显追近前车 |
| 后车压力 | 后车明显追近，或形成需要关注的配速压力 |
| 前后车变化 | 当前相邻同组前车或后车发生经过确认的有意义变化 |
| 弯道损失 | 已匹配的弯道中，相对前车或后车存在显著时间损失 |
| 赛段压力 | 后车在官方计时赛段中表现出持续或重复的追近趋势 |
| 名次变化 | 本车组别排名发生经过确认的变化，提示获得／失去名次及新位置 |
| 附近进站动态 | 附近同组对手实际进入维修区，或观察到有依据的进站窗口模式 |
| 进站周期局势 | 有足够观察记录时，提示估算的净组别排名变化 |
| 对手异常 | 同组对手明显掉位等疑似异常；不会直接宣称对方撞车或机械故障 |
| 多组别交通 | 更快组别车辆接近时，提供可判断的交通信息 |
| 天气变化 | 开始下雨、路面干湿状态变化或雨停等有意义的转变 |
| 干／湿胎配速变化 | 有效记录显示干胎与雨胎的配速优势发生变化 |
| 换胎动态 | 首次观察到的同组干／湿胎切换，以及随后获得的有效圈速比较 |
| 重复弯道问题 | 同一弯道重复出现的驶离赛道（连续 3 圈）、湿地多车驶离赛道风险，或有数据支持的连续 2 圈高比例 ABS 介入 |
| 事故积分提醒 | 接近已知事故积分上限（剩余 10 / 4 / 1 分）时给出阶梯提示 |
| 前方风险 | 60 Hz 侦测到前方 2–18 秒内有持续静止／慢车障碍时及时预警 |

以上为可被选中的事件范围，并非每次都会全部播报；实际输出取决于会话类型、数据质量、事件重要程度与已播报状态。

### 什么时候播，什么时候保持安静？

- **正赛**支持较完整的事件自动汇报；**排位**仅开放部分天气、赛道边界与安全提醒；**练习**会话当前不启用这套事件自动汇报。
- 所有自动事件共享 **60 秒全局播报冷却** 与重复抑制，避免把未变化的情况反复播报。
- 每次只选择有限高优先级内容，不会把全部遥测逐项念出。
- 通话或其他交互忙碌时暂不发起新的自动汇报；自动汇报本身绝不开启录音或语音识别。
- 黄旗、维修区、陈旧数据（`> 500 ms`）或样本不足会限制相关项目；弯道 ABS 与赛道边界提醒仅在出弯／回到赛道后播报，避免弯中干扰驾驶。
- 进站模式、追赶窗口与净排名均属于基于已观察资料的估计，不是对手车队计划或最终赛果。

自动汇报只提供信息与建议，不会自动调整车辆或执行未授权的进站操作，也不能替代游戏内警告和车手观察。

---

## 报告与其他界面功能

- **独立报告按键（F10）**：无需开启麦克风即可获取当前比赛摘要。
- **自动报告**：持续监测比赛变化，按上述事件范围与冷却条件主动播报。
- **弯道汇报**：在已匹配布局并有可靠样本时，按需查询或主动提示相对前后车的主要弯道损失。
- **无线电记录与字幕覆盖层**：主界面查看完整问答记录；可选透明、置顶、防鼠标穿透的赛道无线电子幕覆盖层。
- **练习赛进站基准**：可在练习赛干净基准圈后手动记录实际进站总时间损失与补油量，留存本机。
- **自定义快捷键**：分别配置通话（PTT）与报告按键。
- **独立双语设置**：界面语言、本地语音识别（STT）与回答／播报（TTS）语言各自独立。
- **本地记录、回放与历史数据库**：支持本地遥测录制与带时间轴拖拽的回放复查，并在会话关闭后管理或导出匿名 SQLite 历史库。

---

## 模型服务与本地语音

- **可替换 LLM**：除 DeepSeek 外，可对接任意 OpenAI 兼容的云端或本机模型（如 OpenAI、Qwen、Gemini、Ollama 等），是否可用取决于接口地址、账号权限与 JSON 输出兼容性。
- **本地语音运行期**：默认安装包采用 **faster-whisper**（及可选流式 **Sherpa ONNX**）进行本地语音识别，中文使用 **MeloTTS**（可选 CPU ONNX **MOSS-TTS-Nano**），英文使用 **Piper**（或 Kokoro），并经 **FFmpeg Radio FX** 叠加无线电音效。
- **在线与离线边界**：本地语音不等于整套功能完全离线；启用在线模型时需网络连接与你自己的服务凭据，安装包不含 API Key。无网络或模型超时时，自动退回本地确定性路由与离线模板。

---

## 运行环境与数据说明

- Windows 10 / 11 (x64) 与本地安装的 iRacing。
- 语音交互需要麦克风以及耳机或扬声器。
- 首次加载本地语音模型需要一定时间与内存，请等待预热完成。
- 燃油、配速、弯道与趋势分析需要积累足够的有效比赛记录。
- 语音识别与语音合成在本机执行；启用在线 LLM 时，仅将提问与回答所需的整理后紧凑比赛信息（或唯读 SQL 结果）发送至所选服务，绝不上传 60 Hz 原始遥测、SessionInfo YAML 或麦克风音频。

---

## 已知限制

- 功能范围不代表所有自然语言问法都能正确识别。
- 指定车辆、句内口语改口、部分复杂追问和“重复上一句”等指令仍在持续改进。
- 数据缺失、过期（`> 500 ms`）或样本不足时，会明确回报未知或附带不确定性说明。
- 不提供没有数据支持的实时胎温、轮胎磨损和详细车辆损伤诊断。
- 不会仅凭主观抱怨断言轮胎状态或机械故障原因。
- 不承诺所有方向盘按键、音频设备或全部实赛场景均已完成验证。
- 本应用仅提供辅助信息，不能替代车手判断。

---

## 仓库结构

```text
PitEngineer/
├── src/
│   ├── RaceEngineer.App/          # WPF 桌面界面、热键、字幕覆盖层与本地语音运行期
│   ├── RaceEngineer.Application/  # 交互协调、Dual SQLite v2 问答、白名单校验与 300ms 提示
│   ├── RaceEngineer.Core/         # SDK 解析、RaceSnapshot、策略引擎、RaceIntelligenceStore 与安全策略
│   └── RaceEngineer.Persistence/  # winsqlite3 硬/内存双 SQLite、16 视图与 Authorizer 沙盒
├── tests/
│   └── RaceEngineer.SmokeTests/   # 100 项核心策略、SDK、SQLite 与安全验证测试
├── voice-server/                  # 本地 STT / TTS / E5 向量 worker 与 Python 安全测试
├── docs/
│   ├── diagrams/                  # 中英文浅／深色系统架构 SVG 与交互式 HTML
│   └── radio-reply-language-standard.md
├── scripts/                       # 赛道地标导入脚本
├── THIRD_PARTY_NOTICES.md         # 第三方依赖与模型声明
└── LICENSE                        # GNU General Public License v3.0
```

---

## 下载、反馈与开源许可

- **下载**：前往 [Releases](https://github.com/antKaI117/PitEngineer/releases) 获取打包版本，或参考上方说明从源码构建。
- **问题反馈**：提交 Issue 时请注明应用版本、使用语言、输入方式、问题原文、预期回答与实际回答；如方便，请补充车型、赛道和发生场景，并先对截图或日志脱敏（勿附带 API Key 或私人录音）。
- **维护与许可**：PitEngineer 由 **antKal117** 开发和维护，现以 **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)** 开源，详见 [LICENSE](LICENSE)。第三方组件、语音引擎与预训练模型权重各自遵循其原有许可协议，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
