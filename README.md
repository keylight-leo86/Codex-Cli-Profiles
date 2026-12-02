# Codex CLI Profiles

在 Windows 上给 Codex CLI 换模型时，可以把常用的模型和 API 地址各存成一套 Profile。想试一个新接口，复制现有的 Profile，改好参数再启动就行。桌面端继续用自己的全局配置。

## 编译并打开

这个工具用 C# 和 Windows Forms 编写，目标框架是 .NET Framework 4.8。启动会话还需要一份能读取 `<名称>.config.toml` 的 Codex CLI。程序会先找桌面端安装目录里的 `codex.exe`，再查 `PATH`。也可以在界面里手动选择可执行文件。

在仓库根目录打开 PowerShell。如果机器上有 .NET Framework 自带的 C# 编译器，运行下面两行即可编译并打开窗口。

```powershell
.\build.ps1
.\CodexCliProfileManager.exe
```

要连同测试一起跑，把第一行换成 `.\build.ps1 -BuildTests`。习惯用 Visual Studio 的话，可以直接打开 `CodexCliProfileManager.sln`。装有 .NET SDK 和 .NET Framework 4.8 Targeting Pack 的机器也可以用下面两条命令构建和测试。

```powershell
dotnet build .\CodexCliProfileManager.sln -c Release
dotnet run --project .\tests\CodexCliProfileManager.Tests.csproj -c Release
```

## 第一次启动会话

1. 打开“主模型”，给 Profile 起个名字，比如 `daily`。名称可以用英文字母、数字、下划线和连字符。
2. 用已有的 Codex 登录时，选“OpenAI 内置提供商”，填写或选择模型。接第三方服务时，选“自定义 OpenAI 兼容接口”，填写服务商给的 API Base URL、提供商 ID 和主模型 ID。接口需要支持 Responses API。
3. 第三方接口可以直接填 API Key，也可以留空，在“密钥环境变量”里填已有变量的名称。记不清模型 ID 时，点“获取模型列表”，程序会带上密钥向当前服务商查询。
4. 到“启动与隔离”选好 CLI 工作目录，再点“保存并启动 CLI”。比如 Profile 叫 `daily`，启动时就会带上 `--profile daily`。

只想看看生成的 TOML，可以点“保存配置”，再点“打开配置位置”。要确认接口能用，点“测试主模型”。它会先保存配置，等你确认后用 CLI 发一条很短的请求，可能产生少量 API 用量。

## 换配置，接着聊

“Profile 管理”列出这个工具生成的配置。双击可以载入，选“复制为新 Profile”可以留一份专门试新模型。载入 Profile 时，表单里的 API Key 和工作目录会保留。换服务商后记得核对这两项。常用的第三方地址、模型和对应的 Key 可以用“保存 API/模型”一起存到候选列表，下次直接选。

在“会话管理”里双击一条记录，可以用当前表单里的模型继续对话。想保留原来的对话，再试另一种做法，点“分支继续”。默认只列出共享目录中的 CLI 会话，也可以按名称、目录或 ID 找回之前的记录。

如果希望测试用的会话单独存放，在“启动与隔离”勾选“彻底会话隔离”，再保存一次 Profile。程序会给它启动的 CLI 设置独立的 `CODEX_HOME`。用内置提供商时，要为这个目录单独登录。想把之前的对话带过来，可以在“会话管理”点“导入共享库 CLI 会话”，原始记录会留在共享目录里。

## 文件和密钥存在哪里

| 内容 | 默认位置 |
| --- | --- |
| CLI 的 Profile | `%USERPROFILE%\.codex\<名称>.config.toml` |
| 界面设置、候选 API、模型列表 | `%LOCALAPPDATA%\CodexCliProfileManager\` |
| 开启隔离后的 Profile、会话和登录数据 | `%LOCALAPPDATA%\CodexCliProfileManager\codex-home\`，可在界面更改 |

保存 Profile 时只写对应名称的 TOML，覆盖已有文件会保留一份 `.bak`。手动输入的 API Key 在程序设置和已保存的候选项中使用 Windows DPAPI 按当前用户加密。TOML 里只记录环境变量名，启动或测试时由程序把密钥传给 CLI 子进程。

需要便携使用时，在程序旁边建一个名为 `portable.mode` 的空文件，重新打开程序。界面设置、候选 API 和默认隔离目录会放到旁边的 `data\`，共享的 `.codex` 仍在用户目录下。两个模式的数据各自保存。换电脑或 Windows 账号后，直接填过的密钥需要重新录入。

## 许可证

代码使用 MIT 许可证，全文见 [LICENSE](LICENSE)。
