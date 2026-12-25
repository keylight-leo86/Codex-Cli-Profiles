# Codex CLI Profiles

> 给 Windows 上的 Codex CLI 装一个顺手的“配置切换台”——换模型、换接口、分场景跑会话，但不动桌面端的全局 `config.toml`。

[![Windows](https://img.shields.io/badge/platform-Windows-0078D6?style=flat-square)](https://github.com/keylight-leo86/Codex-Cli-Profiles)
[![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square)](https://dotnet.microsoft.com/download/dotnet-framework/net48)
[![Build & Tests](https://github.com/keylight-leo86/Codex-Cli-Profiles/actions/workflows/build.yml/badge.svg)](https://github.com/keylight-leo86/Codex-Cli-Profiles/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-006961?style=flat-square)](LICENSE)

---

## 为什么做这个小工具

在 Windows 上同时用 Codex 桌面端和 Codex CLI 时，常常会遇到几个让人有点烦的小问题：

- 想给 CLI 接一个第三方 OpenAI 兼容接口，或者临时试个新模型，但不想把桌面端配好的全局 `config.toml` 改乱；
- 手头有好几个服务商、好几个模型，每次改配置文件、倒腾环境变量和 API Key 都很割裂；
- 偶尔想开一个“干干净净”的实验会话，或者想用 Git Bash 的 Unix 工具链，又或者中文输入法在全屏终端里抽风。

**Codex CLI Profiles** 就是为了把这些琐事收拾妥当而写的。它是一个用 C# + Windows Forms 编写的零外部依赖单文件小工具：不碰全局 `config.toml`，只管理独立的 `<名称>.config.toml`，需要的时候点一下就带着对应的 `--profile` 拉起终端。

---

## 它能做什么

- **零侵入的 Profile 管理**：所有配置只写入 `<名称>.config.toml`，始终通过 `--profile` 启动。覆盖已有文件时原子替换并自动留一份 `.bak`，桌面端的全局配置原封不动。
- **官方、Responses 与 Chat Completions 接口通吃**：同时支持 **OpenAI 内置提供商**、**自定义 OpenAI Responses 接口** 以及 **OpenAI Chat Completions 兼容接口（内置本地安全桥接）**。针对新版 Codex CLI 移除 `wire_api = "chat"` 的限制，选择 Chat 模式时由本程序伴随每个 CLI 窗口托管带一次性会话令牌鉴权的本地协议桥接进程（实时转译流式文本、推理字段、跨分片工具调用与流内异常，拦截跨站探测，CLI 退出经内核句柄零轮询自动销毁）。常用接口和模型可存进候选库，支持一键向 `/models` 拉取模型列表并用 **「搜索…」**（`Ctrl+F`）按子串实时过滤数百个模型。
- **推理、速度与权限顺手调**：内置模型能力字典，已知型号精准过滤 **推理强度** 与 **响应速度**（自动 / 弹性 / 快速 / 极速），未收录/第三方型号自动解锁通用推理档位，切换型号不兼容时就近自动匹配；支持开关 **Responses WebSocket**；顶部提供 5 档 **启动权限** 并自动检测参数冲突。
- **开发者 JSON 双向编辑与 TOML 实时预览**：在「主模型」页内置可折叠的带行号代码面板（`Cascadia Mono` + `EM_POSFROMCHAR` 精准行号），可直接查看/增量编辑当前配置 JSON、导入导出 `.json` 模板（默认隐藏明文 API Key 防误泄密，未应用改动保存时自动提醒），并支持通过 `options` 自定义模型列表、推理档位、速度档位及扩展模型能力字典，同时可一键切换查看实时生成的 `<名称>.config.toml` 预览。
- **Windows 11 深浅色主题与高 DPI 原生观感**：顶栏内置 **「自动 / 浅色 / 深色」** 三段式胶囊切换，实时跟随系统主题并同步 DWM 沉浸式暗色标题栏；启用 `PerMonitorV2` 多显示器高 DPI 感知与全自适应表格布局，自动记忆窗口尺寸与面板折叠状态。
- **顺手的高频交互、拖拽导入与多终端宿主**：
  - 支持直接将项目文件夹、`.json` 模板、`.config.toml` 或 `codex.exe / bash.exe` **拖入窗口**自动识别应用；
  - `API Base URL` 与 `API Key` 提供一键 **「粘贴」**（自动剥离多余空白、引号与误带的 `Bearer ` 前缀）；
  - 支持选择 **启动终端宿主**（自动优先 `Windows Terminal` + `PowerShell 7` / `wt.exe` / `pwsh.exe` / `powershell.exe`），原生兼容桌面端 `codex.exe` 与 `npm` 全局安装的 `codex.cmd`；
  - 「Profile 管理」提供 6 列详情排序与右键菜单，无需覆盖当前表单即可 **「直接启动 CLI」**，跨服务商载入时自动匹配候选库密钥或清空旧明文 Key 防止串号；支持 `Ctrl+S`（保存）、`Ctrl+Enter`（保存并启动）、`F5`（刷新）快捷键；
  - 默认开启 **中文输入兼容模式**（`--no-alt-screen`），可选 **Unix 执行环境**（进程内毫秒级定位 Git Bash，主动避开 WSL `bash.exe`）；
  - 防超时双通道检查更新：通过网页 `302` 零配额版本预检（已是最新时不占 GitHub API 配额）+ 未开系统全局代理时自动回退本机注册表代理端口，支持弹窗内流式下载、实时网速、取消更新、「跳过此版本」与**强制 SHA-256 完整性校验**。
- **会话管理与彻底隔离**：支持浏览、筛选、继续、继续最近、分支继续（fork）、重命名、归档和二次确认彻底删除 CLI 会话；需要完全分开存放时，勾选 **彻底会话隔离** 即可为子进程注入独立 `CODEX_HOME`，还能一键把共享库中的 CLI 会话无损复制过来。
- **安全与便携**：手填的 API Key 经 Windows DPAPI 按当前用户加密保存，绝不写进 TOML；在程序旁放一个空的 `portable.mode` 就能切换便携模式，拷走即用。

---

## 环境要求

- **操作系统**：Windows 10 / 11（已内置 .NET Framework 4.8 运行时，开箱即用）
- **Codex CLI**：需要支持 `--profile` 与 `<名称>.config.toml` 的 `codex.exe`
  - 程序会优先自动查找 Codex 桌面端安装目录（`%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe`），找不到再查系统 `PATH`，也可以在「启动与隔离」页手动指定。

---

## 获取与运行

### 方式一：直接下载（推荐）

前往 [Releases](https://github.com/keylight-leo86/Codex-Cli-Profiles/releases) 下载最新的 Windows 压缩包，解压后双击 `CodexCliProfileManager.exe` 即可运行，无需安装额外运行库。

### 方式二：从源码编译

无需安装 Visual Studio 或 .NET SDK——只要机器上有 Windows 自带的 .NET Framework 编译器，在仓库根目录打开 PowerShell 运行两行即可：

```powershell
.\build.ps1
.\CodexCliProfileManager.exe
```

想顺手把单元测试也跑一遍：

```powershell
.\build.ps1 -BuildTests
```

如果你习惯使用 Visual Studio 或 .NET SDK（需安装 .NET Framework 4.8 Targeting Pack），也可以直接打开 `CodexCliProfileManager.sln`，或运行：

```powershell
dotnet build .\CodexCliProfileManager.sln -c Release
dotnet run --project .\tests\CodexCliProfileManager.Tests.csproj -c Release
```

---

## 五分钟上手

### 1. 建好你的第一个 Profile

1. 在 **「主模型」** 页给 Profile 起个名字，比如 `daily`（支持英文字母、数字、下划线和连字符）。
2. 选择提供商模式：
   - **使用现有 Codex 登录**：选「OpenAI 内置提供商」，直接选模型即可。
   - **接入第三方 Responses 服务**：选「自定义 OpenAI Responses 接口」，填好服务商的 `API Base URL`、`提供商 ID`、`显示名称` 和 `主模型 ID`。
   - **接入仅支持 `/v1/chat/completions` 的服务**（如 DeepSeek、通义、Kimi、GLM、OpenRouter 等）：选「OpenAI Chat Completions 兼容接口（内置本地桥接）」，填好服务商地址与 Key 即可，启动 CLI 或测试模型时自动桥接。
3. 填写认证信息：可以直接填 **API Key**（自动按当前 Windows 用户加密），也可以留空并在 **密钥环境变量** 里填已有系统变量名。记不清模型 ID 时，点底部的 **「获取模型列表」** 即可拉取当前接口的可用模型。
4. 按需选好 **推理强度**、**响应速度** 和顶部的 **启动权限**。
5. 切到 **「启动与隔离」** 页选好 **CLI 工作目录**，最后点右下角 **「保存并启动 CLI」**。

> [!TIP]
> 动手开聊前想先确认配置有没有写对？可以点 **「保存配置」** 再点 **「打开配置位置」** 直接看生成的 TOML；也可以点 **「测试主模型」**——它会先保存配置，经你确认后发一条极短的 `CONFIG_OK` 探针请求（可能产生极少量 API 用量）。

### 2. 多套配置来回切，对话接着聊

- **常用接口存起来**：在「主模型」页点 **「保存 API/模型」**，把第三方地址、模型和加密后的 Key 收进候选下拉框，下次一键切换。
- **管理已有 Profile**：切到 **「Profile 管理」** 页可以看到当前目录下所有由本工具生成的配置。双击即可载入表单；想拿旧配置当模板试新模型，点 **「复制为新 Profile」** 最省事。载入时表单里的 API Key、工作目录和启动选项会保留，换了不同服务商记得顺手核对一下。
- **续聊与分叉**：在 **「会话管理」** 页可以按名称、目录、提供商或 ID 筛选历史记录。双击或点 **「继续会话」** 会用当前表单的模型回到原工作目录续聊；想保留原轨迹、换个思路试试，点 **「分支继续」**。

### 3. 需要干干净净的沙盒空间？开启彻底会话隔离

如果你在做实验，不希望测试对话混进共享库、也不想让桌面端看到它们：

1. 到 **「启动与隔离」** 页勾选 **「彻底会话隔离」**（隔离目录留空即使用默认路径，也可自行指定）。
2. 重新点一次 **「保存配置」**，把当前 Profile 写入隔离目录。
3. 如果想把共享库里的历史 CLI 对话带过来，在 **「会话管理」** 页点 **「导入共享库 CLI 会话」**——只会复制，不会动 `~/.codex` 里的原文件。

> [!NOTE]
> 开启彻底会话隔离后，子进程会使用独立的 `CODEX_HOME`，不会再继承全局 `config.toml` 的配置。使用「OpenAI 内置提供商」时，需要在隔离环境下单独执行一次 `codex login`；第三方自定义接口由本工具注入密钥，不受影响。

### 4. 在 Windows 上习惯 Unix 命令？试试 Git Bash 模式

在 **「启动与隔离」** 页勾选 **「Unix 执行环境」** 后，程序会自动查找本机的 Git Bash（避开 WSL 入口），仅在启动该 CLI 子进程时把 Git 工具链前置到 `PATH`，并在 Profile 中写入 POSIX 引导指令。不需要时保持默认关闭，实现零指令注入。

---

## 文件与密钥存在哪里

| 内容 | 默认模式位置 | 便携模式位置（存在 `portable.mode`） |
| --- | --- | --- |
| 共享模式下的 CLI Profile | `%USERPROFILE%\.codex\<名称>.config.toml` | 同左（仍在用户目录） |
| 界面设置、候选 API、模型缓存、错误日志 | `%LOCALAPPDATA%\CodexCliProfileManager\` | `<程序目录>\data\` |
| 开启彻底隔离后的 Profile、会话与登录凭据 | `%LOCALAPPDATA%\CodexCliProfileManager\codex-home\` | `<程序目录>\data\codex-home\` |

> [!IMPORTANT]
> **关于密钥安全与迁移**：
> - 手动输入的 API Key 仅通过 Windows DPAPI（`CurrentUser` 作用域）加密后保存在本地配置与候选库中，**不会写入任何 `.config.toml`**；启动或验证时再由程序注入到 CLI 子进程环境变量。
> - 因为 DPAPI 绑定当前机器和当前 Windows 账户，开启便携模式（在 `CodexCliProfileManager.exe` 同目录新建空文件 `portable.mode`）后如果换了电脑或切换了 Windows 账号，直接录入过的 API Key 需要重新填一次。

---

## 常见问题

<details>
<summary><b>第三方接口测试报错怎么办？</b></summary>

1. 若服务商原生支持 OpenAI **Responses API**，选择「自定义 OpenAI Responses 接口」；若服务商仅提供 `/v1/chat/completions` 接口（如 DeepSeek、通义、Kimi、GLM、OpenRouter 等），请切换为 **「OpenAI Chat Completions 兼容接口（内置本地桥接）」**。
2. 检查 `API Base URL` 是否需要带 `/v1`（点击「获取模型列表」时会自动尝试 `{base}/models` 与 `{base}/v1/models`；Chat 兼容模式会自动探测 `/chat/completions` 与 `/v1/chat/completions`）。
3. 如果工具调用历史相关报错提示需要 WebSocket，可以尝试在「主模型」页勾选 **「启用 Responses WebSocket」**，或新开会话测试。

</details>

<details>
<summary><b>归档的会话还能找回来吗？</b></summary>

可以。「归档」调用的是 Codex 原生归档能力，不会永久删除数据；如需恢复，在对应的 `CODEX_HOME` 下执行 `codex unarchive <会话ID>` 即可。只有「彻底删除」（带二次确认）才是不可恢复的。

</details>

<details>
<summary><b>为什么坚持用 .NET Framework 4.8 和 WinForms？</b></summary>

图的就是轻量、零依赖和好维护——不需要用户装几百 MB 的运行环境，也不需要引入第三方 NuGet 包，一台普通的 Windows 电脑拉下仓库、一条 `.\build.ps1` 就能编出一百多 KB 的独立可执行文件。

</details>

---

## 反馈与贡献

这个工具目前依然在日常使用中持续打磨。如果你在用 Codex CLI 的过程中遇到了什么顺手的小需求、发现某个接口或终端行为有坑，欢迎直接提 [Issue](https://github.com/keylight-leo86/Codex-Cli-Profiles/issues) 或提交 PR——改动前跑一遍 `.\build.ps1 -BuildTests` 确认全绿就最好了。

## 许可证

本项目基于 [MIT License](LICENSE) 开源。
