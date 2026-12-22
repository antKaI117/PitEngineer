<div align="center">

# PitEngineer

### 面向 iRacing 的开源本地 AI 赛道工程师

**听得懂比赛，算得清策略，绝不编造数字。**

内置 **260 个赛道／布局、2,283 条弯道地标数据**，融合 60 Hz 实时遥测、**Race Intelligence** 内存引擎、双 SQLite 整场历史查询、可替换 **LLM** 与全本地双语无线电语音。

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-2563EB.svg?style=flat-square)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D6.svg?style=flat-square)](#运行环境与隐私承诺)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg?style=flat-square)](#开发者从源码构建与测试)
[![Telemetry: 60Hz SDK](https://img.shields.io/badge/iRacing_SDK-60_Hz_Local-059669.svg?style=flat-square)](#系统架构与-race-intelligence)
[![Dual SQLite](https://img.shields.io/badge/SQLite-In--Memory_%2B_WAL-0F766E.svg?style=flat-square)](#系统架构与-race-intelligence)

**简体中文** · [English](README.en.md) · [系统架构](#系统架构与-race-intelligence) · [实战对话](#实战无线电对话) · [完整能力清单](#完整能力清单) · [快速开始](#快速开始) · [Releases](https://github.com/antKaI117/PitEngineer/releases)

</div>

---

## 为什么选择 PitEngineer？

在耐力赛和贴身攻防里，车手没有余力切屏看遥测表，更不能承受 AI 幻觉报出一个错误的加油量。**PitEngineer** 把“确定性赛车计算”留在本地，把“自然语言理解与无线电表达”交给可替换的 **LLM**：

| 核心能力 | 设计实现 |
|---|---|
| **零幻觉本地算力** | 60 Hz 直连 iRacing 本地共享内存，油耗、配速、差距、进站窗口、弯道损失全部由本地确定性引擎计算，**绝不让 LLM 估算任何赛车数字**。 |
| **Race Intelligence 热引擎** | `RaceIntelligenceStore` 以微秒级内存滑窗追踪近 50 圈摘要、2 分钟高频车况、60 Hz 尾速峰值与耐力赛换棒车手身份，为实时策略和主动预警供数。 |
| **双 SQLite 整场历史查询** | 硬盘 WAL `race.db` 异步记录整场耐力赛历史，查询时以唯读 `ATTACH mode=ro` 挂入内存 `:memory:`，向 LLM 开放 **16 个唯读视图** 与 Authorizer 安全沙盒。 |
| **260 赛道 · 2,283 条弯道** | 不止报整圈配速差——在匹配布局后直接定位**哪一个弯比前车慢、后车在哪个弯追近**，并持续追踪连续弯道 ABS 与赛道边界。 |
| **1–2 轮问答 + 4 道安全护栏** | 常见实时问题 1 轮直答；历史跨圈问题 2 轮 SQL（等待 > `300 ms` 自动播放预录确认提示）。所有输出必经数字白名单、进站授权、邻车匿名与 `≤ 500 ms` 新鲜度校验。 |
| **事件驱动主动播报** | 4 Hz 持续监测 17 类比赛变化并结合 60 Hz 障碍侦测，**绝不开启麦克风**；有重要变化才开口，无事保持安静，共享 60 秒全局冷却防打扰。 |
| **模型自由替换 · 本地隐私优先** | 支持任意 OpenAI 兼容 **LLM**（DeepSeek、OpenAI、Qwen、Gemini、本机 Ollama 等）；STT／TTS 全本地运行，原始遥测、音频与 API Key 永不离机。 |

> [!IMPORTANT]
> **安全边界与事实原则**：PitEngineer 只担任赛道顾问，**绝不控制转向、油门、刹车或更改车辆调校**（唯一可选指令是需显式启用并二次语音确认的「下一站干／湿胎预备」）。数据缺失、过期（`> 500 ms`）或有效样本不足时一律明确报未知，绝不凭空编造。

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
  <a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-zh.html">点击打开交互式架构图（支持缩放、节点详情、深浅色切换与源码直达） ↗</a>
</p>

### 数据如何流转？

```text
60 Hz iRacing SDK ──► RaceSnapshot (不可变 / DataAge ≤ 500 ms)
                           │
           ┌───────────────┴───────────────┐
           ▼                               ▼
  RaceIntelligenceStore             Disk SQLite (WAL race.db)
  (近 50 圈 / 2 分钟热窗口)            (整场历史异步落盘)
           │                               │ ATTACH mode=ro
           ▼                               ▼
  StrategyEngine & 4 Hz 自动播报     In-Memory SQLite (:memory:)
  (本地确定性策略 / F10 / 离线兜底)     (16 唯读视图 / Authorizer 沙盒)
                                           │
                                           ▼
  PTT / 文字 ──► 1–2 轮可替换 LLM ──► 4 道本地安全校验 ──► 本地 TTS + Radio FX
```

- **动态 SDK 与新鲜度锁**：运行时解析共享内存表头（无硬编码偏移），以最后一次变更的 SDK tick 计算 `DataAge`；一旦观察到真实会话快照，断线后绝不回退模拟数据。
- **Race Intelligence（`RaceIntelligenceStore`）**：将车辆持续身份（`SubSessionID + CarIdx`）与耐力赛换棒车手（`UserID`）分离，保留车队整场历史同时隔离新棒车手配速；自动遮罩观战／队友驾驶产生的全零油量帧，杜绝误报 `0.0 L`。
- **双 SQLite 沙盒（`RaceEngineer.Persistence`）**：基于 Windows 原生 `winsqlite3`，单次查询受 `200 ms` 超时、`≤ 100` 行上限、禁止写入与防常数伪造约束；会话关闭后支持导出匿名历史库。
- **4 道本地硬校验**：数字白名单（`AiNumberValidator`）→ 进站指令授权（禁止未授权 `Box now` 或换胎指令）→ 泛指邻车匿名与雨胎许可过滤 → `≤ 500 ms` 新鲜度校验；任一失败自动回退本地事实模板。

<details>
<summary><strong>查看各模块分层职责与仓库目录结构</strong></summary>

| 层级 | 模块 | 职责与边界 |
|---|---|---|
| **呈现层** | `RaceEngineer.App` (WPF) | 驾驶主界面、分页设置、全局快捷键、透明字幕覆盖层、麦克风与音频管理；**零策略计算** |
| **应用协调层** | `RaceEngineer.Application` | `RaceInteractionCoordinator` 统一入口；隔离 PTT 问答、F10 与 4 Hz 播报；`RaceRadioQuery` + `SqlRadioEvidence` 编排双轮 SQL 与 4 道校验 |
| **核心领域层** | `RaceEngineer.Core` | 动态 SDK 读取、`RaceSnapshot`、`StrategyEngine`、`RaceIntelligenceStore`、`SituationReportEngine` 与安全策略 |
| **持久化层** | `RaceEngineer.Persistence` | `winsqlite3` 硬盘 WAL + 内存 `:memory:` 双 SQLite、16 个唯读视图、Authorizer 沙盒与封存导出 |
| **本地语音运行期** | `voice-server` | 独立 Python 语音与向量 worker（faster-whisper / Sherpa STT、MeloTTS / Piper / MOSS TTS、E5 向量），支持 Intel 混合核心 E-Core 调度 |

```text
PitEngineer/
├── src/
│   ├── RaceEngineer.App/          # WPF 桌面界面、热键、字幕覆盖层与本地语音运行期
│   ├── RaceEngineer.Application/  # 交互协调、Dual SQLite v2 问答、安全校验与 300ms 提示
│   ├── RaceEngineer.Core/         # SDK 解析、RaceSnapshot、策略引擎、RaceIntelligenceStore
│   └── RaceEngineer.Persistence/  # winsqlite3 双 SQLite、16 视图与 Authorizer 沙盒
├── tests/
│   └── RaceEngineer.SmokeTests/   # 100 项确定性测试（SDK / 策略 / 双 SQLite / 安全护栏）
├── voice-server/                  # 本地 STT / TTS / E5 向量 worker 与 Python 安全测试
├── docs/
│   ├── diagrams/                  # 中英文浅／深色架构 SVG 与交互式 HTML
│   └── radio-reply-language-standard.md
├── scripts/                       # 赛道地标导入脚本
├── THIRD_PARTY_NOTICES.md         # 第三方依赖与模型许可声明
└── LICENSE                        # GNU General Public License v3.0
```

</details>

---

## 实战无线电对话

无需背诵僵硬口令——像在真实维修墙通话一样用中文或英文自然提问，并可在同一话题内短时追问（约 45 秒／2 圈内，所有数字均按最新快照实时重算）：

> **追击前车 · 从差距到弯道突破口**
> “前车和我的差距。” → “我能追上他吗？” → “我在哪个弯比前车慢？”
> *系统分别核查实时差距、有效相对配速与已匹配弯道分段，绝不凭单一差距空口承诺追得上。*

> **防守后车 · 预判压力来源**
> “后车距离。” → “他是不是正在追近？” → “后车在哪个弯对我们的优势最大？”
> *刚收到自动后车压力播报后，30 秒内可直接追问“他在哪里比我快？”或“他离我多远？”。*

> **进站决策 · 算清续航与补油**
> “目前的油量够跑到终点吗？” → “我能再撑一圈才进站吗？” → “下一站要补几升？”
> *基于有效圈 EWMA 油耗与比赛进程计算，绝不因询问补油量而擅自操作进站。*

> **雨战换胎 · 看实测圈速而不是猜天气**
> “这个路面还适合继续用干胎吗？” → “干湿胎的 crossover 到了吗？” → “有人先换胎了吗？换完后圈速如何？”
> *自动追踪同组首台切换干／湿胎的车辆，略过出站圈后拿首个有效圈做真实速度对比。*

> **指定对手 · 跨排名与历史圈速对比**
> “第一和第二相差多少？” / “列出我最近 3 个已完成圈（含无效圈），哪圈最快？”
> *支持按组别名次、车号指定查询，也可经由唯读 SQLite 自由查询整场历史圈速与 Stint。*

> **车手反馈 · 懂边界不越权**
> “后轮很挣扎。” / “brake bias 目前是多少？” → “帮我调一下。”
> *简短确认主观感受，不凭空编造胎温或磨损；刹车比支持唯读查询，要求调整时明确提示需车手手动操作。*

---

## 完整能力清单

### 一览：9 大语音问答域

| 领域 | 核心能力 | 典型问法 |
|---|---|---|
| **燃油与进站** | 剩余油量、EWMA 续航圈数、完赛判定、多撑一圈、进站窗口、下次补油量 | “目前的油够完赛吗？” “下次进站要加多少升？” |
| **圈速与历史 SQL** | Push / Race / Save 目标配速、个人赛段退化趋势、整场历史圈速（含无效圈）自由查询 | “我应该跑什么配速？” “最近三圈哪圈最快？” |
| **前后车与追赶** | 同组排名、跨起终点与套圈车距、多圈相对配速、追赶判断（泛指邻车默认匿名） | “前车领先我多少秒？” “后车是不是在追近？” |
| **弯道与赛道覆盖** | 内置 **260 个赛道／布局、2,283 条弯道地标**，按弯号／地标定位与前后车的时间差 | “我在三号弯比前车慢多少？” “我在哪些弯比前车慢？” |
| **指定对手查询** | 按组别名次或车号查姓名、圈速、车距、是否在维修区、干／湿胎类型及任意两车差距 | “第一和第二相差多少？” “12 号车是谁？” |
| **天气、路面与风** | 降雨、路面干湿、气温／赛道温度、风速风向及车身相对风向（逆风／顺风／侧风） | “赛道现在有多湿？” “现在风向如何？” |
| **干湿胎与换胎** | 干／湿胎适用建议、实测干湿胎速差、同组首台换胎观察及出站后有效圈速对比 | “现在雨胎比干胎快多少？” “谁先换了雨胎？” |
| **车辆、尾速与维修** | 唯读刹车偏比与尾翼设定、60 Hz 本圈／上圈／场次最高尾速、必要与可选维修剩余计时 | “上一圈最高尾速多少？” “必要维修还剩多久？” |
| **赛程、Stint 与事故** | 会话类型、格式化剩余时间与估算圈数、当前 Stint 圈数、赛后总结、个人／车队事故分额度 | “比赛还剩多少时间？” “还剩几个叉？” “赛后总结” |

<details>
<summary><strong>展开查看全部 9 大查询域的详细示例与边界说明</strong></summary>

#### 1. 燃油与进站
| 可以查询 | 问法示例 |
|---|---|
| 当前燃油和可支持的圈数 | “还剩多少油？” “现在的油还能跑几圈？” |
| 是否足够跑到比赛结束 | “这些油能跑完吗？” “Can we finish on this fuel?” |
| 能否再留在赛道上一圈 | “还能再跑一圈吗？” “Can we stay out one more lap?” |
| 当前是否需要进站 | “现在该进站吗？” “这圈需要进站吗？” |
| 进站窗口与下次建议补油量 | “进站窗口是什么时候？” “下次进站要加多少油？” |

> 观战／队友驾驶产生的全零油量自动视为未知；缺少可靠进站损失时，进站决策会保守回报未知。

#### 2. 圈速、目标配速与个人表现
| 可以查询 | 问法示例 |
|---|---|
| 建议配速（Push / Race / Save） | “我应该跑什么配速？” “What is my target pace?” |
| 最近圈速与目标差距 | “我比目标慢多少？” “How far off target am I?” |
| 个人赛段变慢趋势（连续 3 个干净圈） | “我最近哪个赛段变慢了？” “Are my sectors getting worse?” |
| 历史圈速与跨圈 SQL 查询 | “列出我最近 3 个已完成圈（含无效圈）” “最近三圈哪圈最快？” |

> 样本不足时明确标注暂定参考；赛段趋势反映实测耗时变化，不臆测原因。

#### 3. 前后车、排名与追赶
| 可以查询 | 问法示例 |
|---|---|
| 同组排名与前后车差距 | “我现在组别第几？” “前车离我多少秒？” “后车差距多少？” |
| 前后车相对配速与追赶判断 | “前车每圈比我快多少？” “我能追上前车吗？” “Will the car behind catch me?” |
| 前后车弯道对比与指定弯道 | “我在哪些弯比前车慢？” “我在三号弯比前车慢多少？” |

#### 4. 弯道汇报与 260 赛道覆盖
- 内置 **260 个 iRacing 赛道／布局条目、2,283 条弯道及地标记录**（同一赛车场的不同布局分别计数）。
- 在布局匹配且双方有有效记录时，支持 60 Hz 地标对比与 SQLite `v_matched_corners` 查询，按弯号或地标指出相对前后车的主要损失位置，并在启用自动汇报时主动提示显著损失。
- **SQL 历史问答**：不指定范围时，提示模型用最近 5 个有效圈评估近期圈速，或每个弯最近最多 5 个可比样本对比前后车（至少 3 个）。可以明确指定圈数、整段 stint 或整场，例如“前车最近 10 圈在哪个弯比我快？”“最近 20 个有效圈去掉最快和最慢各 3 圈，平均圈速是多少？”筛选后的样本数与原始范围分开计算。此默认值不改变本地最佳过弯时间、目标配速或自动播报算法。

#### 5. 指定车辆与同组对手
- 支持按组别名次、车号或明确身份查询：*“组别第一名上一圈多少？”*、*“第二名和我差多少？”*、*“第一名和第二名相差多少？”*、*“12 号车的车手是谁？”*、*“前车用干胎还是雨胎？”*、*“组别第三名在维修区吗？”*。
- 涵盖字段：姓名、车号、组别／总排名、上一圈圈速、所在圈数、与本车的秒差／圈差、维修区状态、干／湿胎类型及两车差距。多组别比赛建议明确说“组别第一名”。

#### 6. 天气、路面与风
| 可以查询 | 问法示例 |
|---|---|
| 降雨与路面干湿 | “现在下雨了吗？” “赛道现在有多湿？” |
| 气温与赛道温度 | “赛道温度多少？” “现在气温多少？” |
| 风速、风向与车身相对风况 | “现在风多大？” “风从哪个方向来？” |

#### 7. 干胎、雨胎与换胎表现
| 可以查询 | 问法示例 |
|---|---|
| 干／湿胎适用建议与实测速差 | “现在适合干胎还是雨胎？” “现在雨胎比干胎快多少？” |
| 同组首台换胎与换胎后圈速 | “谁先换了雨胎？” “换雨胎的车现在跑得怎么样？” |

> 无线电胎种统一归一化为干胎／雨胎，不发布无依据的雨胎许可宣告。

#### 8. 车辆设置、最高尾速与维修
| 可以查询 | 问法示例 |
|---|---|
| 刹车平衡与尾翼设置（唯读） | “现在 brake bias 是多少？” “尾翼现在设多少？” |
| 本圈／上圈／场次最高尾速与对比 | “上一圈最高尾速多少？” “这圈最高尾速比上一圈高多少？” |
| 车损与必要／可选维修计时 | “现在有没有需要维修的损伤？” “必要维修还剩多久？” |

> 尾翼若仅提供档位不会换算为角度；维修计时需位于维修区且对应维修旗标为真；不猜测缺失的胎温、胎压或油温。

#### 9. 赛程、Stint、赛后总结与事故积分
| 可以查询 | 问法示例 |
|---|---|
| 会话、当前圈数与剩余时间／圈数 | “现在是什么会话？” “比赛还剩多久？” “还剩几圈？” |
| 当前 Stint 与赛后观察摘要 | “这个 stint 跑了几圈？” “赛后总结” / “race debrief” |
| 个人／本车事故积分与上限余量 | “我现在几个叉？” “本车累计多少事故积分？” “还剩几个叉？” |

#### 追问、纠错与唯一可选进站预备指令
- **追问与纠错**：同话题约 45 秒／2 圈内支持代词追问；识别错目标车时可说 *“我说的是 P1”* / *“I meant the car behind”* 纠正主体。
- **为下次进站准备干／湿胎（需显式开启）**：在设置中手动启用后，说 *“帮我准备干胎 / 雨胎”*，经工程师复述并由你**二次明确确认**且实时数据新鲜时，才发送 iRacing 四轮换胎预备指令并写入审计日志。

</details>

---

### 事件驱动主动播报（17 类场景 · 绝不抢麦）

开启“自动汇报”后，PitEngineer 以 **4 Hz 策略监测 + 60 Hz 危险侦测** 持续扫描比赛变化——**不是每隔几分钟念一遍流水账，而是只在关键变化发生时简短开口**。按独立报告键（默认 **F10**）或问“目前赛况怎么样？”可随时收听即时摘要。

- **会话区分**：**正赛**启用完整事件集；**排位**开放天气、赛道边界与安全预警；**练习**保持安静。
- **防打扰机制**：所有主动播报共享 **60 秒全局冷却** 与重复抑制；通话忙碌、黄旗或数据过期时自动退让；弯道 ABS 与赛道边界提醒仅在出弯松刹／回到赛道后播报。

<details>
<summary><strong>展开查看全部 17 类可主动汇报事件明细</strong></summary>

| 类型 | 触发条件与播报内容 |
|---|---|
| **燃油风险** | 燃油进入临界状态，或有效数据显示预计完赛燃油不足 |
| **前车追赶** | 有效差距和配速记录表明正在明显追近前车 |
| **后车压力** | 后车明显追近，或形成持续的配速压力 |
| **前后车变化** | 当前相邻同组前车或后车发生经过确认的变更 |
| **弯道损失** | 已匹配弯道中，相对前车或后车存在显著时间损失 |
| **赛段压力** | 后车在官方计时赛段中表现出持续或重复的追近趋势 |
| **名次变化** | 本车组别排名发生确认变化，播报得失与新位置 |
| **附近进站动态** | 附近同组对手进入维修区，或出现有依据的进站窗口模式 |
| **进站周期局势** | 拥有足够观察记录时，提示估算的净组别排名变化 |
| **对手异常** | 同组对手明显掉位等疑似异常（不武断宣称撞车或机械故障） |
| **多组别交通** | 更快组别车辆接近时提示交通信息 |
| **天气变化** | 开始下雨、路面干湿转变或雨停等有意义变化 |
| **干／湿胎配速变化** | 有效记录显示干胎与雨胎的配速优势反转 |
| **换胎动态** | 同组首台切换干／湿胎及其出站后首个有效圈速对比 |
| **重复弯道问题** | 同弯连续 3 圈驶离赛道、雨天多车驶离弯道风险，或连续 2 圈高比例 ABS 介入 |
| **事故积分提醒** | 接近已知事故分上限（剩余 10 / 4 / 1 分）时阶梯预警 |
| **前方障碍风险** | 60 Hz 侦测到前方 2–18 秒内持续低速／静止车辆障碍 |

</details>

---

## 快速开始

### 车手：下载安装包（推荐）

1. 前往 [Releases](https://github.com/antKaI117/PitEngineer/releases) 下载对应版本：
   - **完整版（Full）**：内置中英文语音识别与中英文播报（MeloTTS + Piper）。
   - **英文语音轻量版（English TTS）**：仅内置英文 Piper 播报，仍支持中文界面与中英文提问。
2. 打开 **设置 → 语音** 选择麦克风、识别与播报语言（界面／STT／TTS 三者相互独立），等待本地语音模型预热完成。
3. *（可选）* 打开 **设置 → 模型供应商**，配置任意 OpenAI 兼容 **LLM**（例如 [DeepSeek](https://platform.deepseek.com/api_keys)、OpenAI 或本机 Ollama）：填入 Base URL、模型 ID 与 API Key，勾选启用模型后点击**套用设定**。
4. 启动 iRacing，确认已连接后按住 **F9** 提问、松开收听回复；按 **F10** 触发手动赛况报告。

> [!NOTE]
> 本地语音与核心本地问答无需 API Key。在线 **LLM** 使用你自己的账号和密钥，API Key 仅在本次运行有效（不写入配置文件或日志）。无网络或模型超时时会自动回退本地路由与离线模板。

### 开发者：从源码构建与测试

环境要求：Windows 10/11 (x64) + [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（运行本地语音服务另需 Python 3.10+ 与 FFmpeg）。

```powershell
# 1. 编译整个解决方案（警告视为错误）
dotnet build iRacingRaceEngineer.sln -warnaserror

# 2. 运行全部 100 项确定性 Smoke Tests（无需 iRacing、无需连网）
dotnet run --project tests/RaceEngineer.SmokeTests/RaceEngineer.SmokeTests.csproj

# 3. 启动 WPF 桌面应用
dotnet run --project src/RaceEngineer.App/RaceEngineer.App.csproj
```

<details>
<summary><strong>可选：搭建本地 Python 语音运行期与安全测试</strong></summary>

> 语音模型权重（Whisper / Sherpa / Piper / MeloTTS / MOSS）不随 Git 仓库分发，下载与配置指引详见 `voice-server/README.md`。

```powershell
cd voice-server
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -m unittest discover -s tests
```

</details>

---

## 语音运行期、回放与驾驶界面

- **全本地双语语音管线**：默认采用 **faster-whisper**（及可选流式 **Sherpa ONNX**）做本地 STT，中文 **MeloTTS**（可选 CPU ONNX **MOSS-TTS-Nano**）、英文 **Piper**（或 Kokoro）做本地 TTS，并经 **FFmpeg Radio FX** 叠加真实车队无线电音效；支持 Intel 混合架构自动调度至 E-Core，减少对游戏帧率的影响。
- **防穿透无线电子幕覆盖层**：可选透明、置顶、鼠标穿透的字幕条叠加在 iRacing 画面上，安静且不遮挡视线。
- **独立报告键与自定义热键**：分别配置 PTT 通话键与 F10 报告键，主界面完整保留问答记录与状态指示。
- **练习赛进站基准记录**：在练习赛跑完干净参考圈后，可记录真实进站总时间损失与补油量，留存本机供策略参考。
- **本地录制、时间轴回放与 SQLite 历史**：支持录制实赛遥测并通过可拖拽时间轴复查；会话关闭后可在历史页导出或清理匿名 SQLite 数据库。

---

## 运行环境与隐私承诺

- **系统要求**：Windows 10 / 11 (x64)、本地安装的 iRacing、麦克风与耳机／扬声器（首次加载本地语音模型需要一定内存与预热时间）。
- **隐私边界**：STT、TTS 与 60 Hz 遥测全部在本地执行。启用在线 **LLM** 时，仅将提问与回答所需的紧凑比赛摘要（或唯读 SQL 结果）发给所选服务商；**绝不上传原始 60 Hz 遥测、SessionInfo YAML、麦克风音频或 API Key**。

<details>
<summary><strong>查看已知限制（诚实边界说明）</strong></summary>

- 功能覆盖不代表任意自然语言表述或复杂口语改口都能 100% 准确识别；指定车辆、部分复杂追问与“重复上一句”仍在持续打磨。
- 刚连接、有效样本不足或遥测过期（`> 500 ms`）时，系统会明确报未知或附带不确定性说明。
- 不提供缺乏遥测支撑的实时胎温、轮胎磨损或详细部件损伤诊断，也不把主观驾驶抱怨当成机械故障结论。
- 尚未对所有方向盘按键、音频设备与全部实赛组合完成逐一验证；PitEngineer 仅作辅助参考，不能替代车手判断。

</details>

---

## 参与贡献与开源许可

- **问题反馈**：欢迎提交 Issue！请附上应用版本、语言、输入方式、原问题、预期与实际回复（以及车型／赛道场景），并**务必先对日志和截图脱敏**，切勿附带 API Key 或私人录音。
- **维护者**：由 **antKal117** 开发和维护。
- **开源许可**：本项目遵循 **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)**，详见 [LICENSE](LICENSE)。第三方库、语音引擎及预训练模型权重各自遵循其原有许可协议，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
