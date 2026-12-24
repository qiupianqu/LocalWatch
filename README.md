# 连接守望 · LocalWatch

Windows 托盘工具，在一个窗口里查看 VS Code Remote-SSH 会话、aTrust 无操作注销记录、UU 远程活动和显示器状态。默认只读，收起到托盘后继续监测。

**当前版本固定识别 SSH 别名 `nwafu`。** 服务器地址和登录账户由使用者自己的 SSH 配置提供。原窗口的自动重连由 VS Code Remote-SSH 负责，连接守望在重试失败时提醒。它不会代登录 aTrust，也不会强制重载 VS Code。

[下载 Windows x64 便携版](https://github.com/qiupianqu/LocalWatch/releases/latest) · [MIT 许可证](LICENSE)

## 快速开始

1. 在 Windows 10 或 11 x64 上准备 .NET Framework 4.8。将便携包完整解压到当前用户可写的目录，或者按下方步骤从源码构建。
2. 双击 **`LocalWatch.exe`**。只需查看连接状态时，保持「只读监测」即可。无需运行公钥向导，也无需安装 Python 或 Codex。
3. 要监测 SSH，请在 Windows 版 VS Code 中安装 Remote - SSH，使用自己有权访问的 `nwafu` 主机打开远程窗口。可在 `%USERPROFILE%\.ssh\config` 中配置该别名。
4. 点击「SSH · nwafu」「UU 远程」或「最近动态」展开详情。最小化可收起到托盘，双击托盘图标可恢复。右键托盘图标选择「退出程序」可完全退出。

## 如何判断连接情况

| 项目 | 检查方式 | 需要留意 |
| --- | --- | --- |
| SSH | 约每 10 秒核对 Remote-SSH 日志、SSH 进程编号和启动时间 | 状态反映 VS Code 会话。单独在终端登录成功后，原窗口仍可能显示连接失败。 |
| aTrust | 每分钟检查本机 aTrustTray 日志中的 `noOperation` 事件 | 首次读取当天记录。日志缺失时无法判断是否发生过注销。 |
| 网络接口 | 读取 Windows 网络接口状态 | 接口可用不代表公网、VPN 或远程服务器可达。 |
| UU 远程 | 结合 `GameViewerServer` 进程和 GPU 引擎活动推断串流 | 驱动不支持时可能显示「无法确认连接」。物理显示器与 Windows 会话的亮屏状态也可能不同。 |

SSH 日志缓冲、扩展版本变化和多个同名会话都可能影响判断。遇到「连接失败」，先确认网络和所需的 VPN 已恢复，再查看 VS Code「输出」中的 **Remote - SSH** 日志。若扩展已停止重试，请在 VS Code 内重新连接。

## 可选的桌面操作

默认每 90 分钟检查一次桌面，点击主窗口的时间间隔可改为 1 到 1440 分钟。这个间隔独立于 SSH 和 aTrust 的检查频率。每次启动都默认关闭点击。

仅在有权限且符合所在组织规定时使用「启用本地点击」。程序会核对桌面、输入状态和唯一的 `[SSH: nwafu]` 窗口，符合条件时尝试在标题栏空白处单击一次。锁屏、目标不明确或检测到操作时会跳过。

> 此功能可能切换前台窗口、移动鼠标或唤亮屏幕。推断 UU 正在串流且键鼠空闲满 15 分钟时，亮屏也可能触发点击。阅读或观看视频也可能被判为空闲。需要避免打扰时，请保持只读。点击成功无法证明 SSH 或 aTrust 会持续在线。

## 可选的 SSH 公钥登录

已有可用密钥时可跳过。向导适用于允许公钥登录的 Linux 账户，需要标准路径安装的 Git for Windows、唯一的 `Host nwafu` 配置段、已核实并保存的主机指纹，以及可用的密码登录方式。

1. 打开 **`NwafuSetup.exe`** 时，向导会在 `%USERPROFILE%\.ssh\nwafu-localwatch` 下准备专用 Ed25519 密钥并限制私钥文件权限。**私钥不设口令**，请保护好 Windows 账户。即使随后取消，本机也可能已生成密钥。
2. 确认后，在 SSH 自己的窗口输入服务器密码，输入时没有字符回显。向导将缺少的公钥追加到远端账户的 `~/.ssh/authorized_keys`。
3. 公钥验证通过后，向导备份本机 SSH 配置，向 `Host nwafu` 段添加 `IdentityFile`，并复测登录。现有连接继续显示原认证方式，新连接才会使用新配置。

**撤销授权** 时，请先保留另一种可用的登录方式。由本人或管理员在远端 `authorized_keys` 中只移除与本机 `nwafu-localwatch\id_ed25519.pub` 匹配的条目，再移除本机对应的 `IdentityFile` 行。即使最后的验证失败，远端也可能已经写入公钥。删除程序或本机配置不会撤销远端授权。

## 数据与权限

- 主程序使用当前用户权限，读取本机 VS Code 和 aTrust 日志、进程、显示状态及最近输入时间。可选点击功能在内存中检查标题栏图像。程序不保存截图、按键内容或密码。
- 程序目录中的 `local-state.json` 保存偏好和检查进度，`local-events.log` 记录时间和状态变化。启用点击时，如果发现本机同名 Codex 定时任务，程序还会检查它是否已暂停，避免重复操作。
- 分享时请使用干净的发布包。提交问题前请移除用户名、地址、账号、令牌、SSH 配置及运行记录中的个人信息。不要上传私钥。

## 从源码构建

在 Windows x64 中使用 PowerShell，从仓库根目录运行以下命令。构建脚本使用 .NET Framework 的 MSBuild 和 C# 编译器。

```powershell
.\build.ps1
```

生成 `LocalWatch.exe` 和 `NwafuSetup.exe`。退出已运行的旧版后再覆盖文件。

```powershell
# 解析 SSH 日志、检查状态转换和提醒去重
.\tests\ssh.ps1

# 使用独立副本测试详情展开、托盘退出和重复启动
.\tests\exit.ps1 -Cases @('layout', 'tray', 'restore', 'direct')

# 构建便携 ZIP
.\packaging\package.ps1
```

界面测试需要交互式 Windows 桌面。上述测试不主动断开远端会话，无法替代真实网络中断后的重连验证。分发说明见[先读我](packaging/先读我.txt)。
