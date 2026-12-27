# HNAUnlocker 命令行参考

简体中文 · [English](command-line.en.md)

供启动器和脚本使用的命令行参考。

## 命令行

所有选项不区分大小写，可写作 `--name value` 或 `--name=value`。命令行只要有一处无效就整体拒绝：窗口模式下由窗口显示原因；机器模式（`--headless`、`--stop`、`--end-game`、`--version`、`--capabilities`）下原因写入 stderr，退出代码为 2。所有值仅对本次运行有效，不会保存。stdout 与 stderr 输出均为 UTF-8；游戏等子进程不会继承这些句柄，因此读取输出的调用方会在 HNAUnlocker 退出时读到结束。

| 选项 | 起始版本 | 作用 |
|---|---|---|
| `--launch` | 0.3.0 | 启动游戏并解锁（游戏已运行时直接连接） |
| `--attach` | 0.3.0 | 连接到正在运行的游戏 |
| `--fps <10–240>` | 0.3.0 | 帧率上限 |
| `--fov <-60–60>` | 0.3.0 | 视野调整（度，接受小数和 `1e-05` 这类指数写法） |
| `--anti-fade on\|off` | 0.3.0 | 反虚化 |
| `--exit-with-game on\|off` | 0.3.0 | 游戏退出时关闭工具 |
| `--game <路径>` | 0.3.0 | 要使用的 `NexusAnima.exe` 完整路径 |
| `--minimized` | 0.3.0 | 启动时最小化到托盘（`--headless` 下无效果） |
| `--help` | 0.3.0 | 在窗口中显示选项说明 |
| `-- <参数>` | 0.3.0 | `--` 之后的内容会在工具启动游戏时传给 `NexusAnima.exe` |
| `--version` | 0.4.0 | 向 stdout 输出版本号（如 `0.4.0`）后退出；须单独使用 |
| `--capabilities` | 0.4.0 | 以 JSON 输出支持的选项、格式与退出代码后退出；须单独使用 |
| `--headless` | 0.4.0 | 不显示窗口和托盘图标；须配合 `--launch` 或 `--attach`；游戏退出时结束 |
| `--status-file <路径>` | 0.4.0 | 与 `--headless` 一起使用：持续更新 JSON 状态文件（完整路径） |
| `--timeout <10–3600>` | 0.4.0 | 与 `--headless` 一起使用：从启动到帧率上限生效的最长秒数（默认 180） |
| `--stop` | 0.4.0 | 停止正在运行的会话、还原游戏并关闭该实例；须单独使用 |
| `--end-game` | 0.6.0 | 停止会话、还原并结束游戏，再关闭该实例；须单独使用 |
| `--window-mode default\|fullscreen\|windowed` | 0.6.0 | 启动时跟随游戏设置、全屏或窗口化 |
| `--resolution default\|screen\|<width>x<height>` | 0.6.0 | 启动时跟随游戏设置、使用主屏幕分辨率或指定固定分辨率 |

`--version` 和 `--capabilities` 不需要管理员权限，不会启动界面，也不会访问游戏或设置。其余用法都需要已提升权限的进程：窗口模式在未提升时会弹出 UAC 提示；机器模式从不弹出提示，而是以退出代码 8 结束。

### 已在运行的实例

每个 Windows 会话只运行一个 HNAUnlocker（互斥体 `HNAUnlocker`）。再次调用时，命令行会通过只允许已提升进程连接的命名管道交给正在运行的实例，等待其答复，并以该实例给出的结果退出：

- **窗口实例：** 值的效果等同于在窗口中修改；`--launch`/`--attach` 会启动会话，若会话已在运行则退出代码为 7；`--stop` 会还原并关闭窗口（成功为 0，还原失败为 5）；`--headless` 会被拒绝（退出代码 7）。
- **无界面实例：** 接受 `--fps`、`--fov`、`--anti-fade`（立即生效，退出代码 0）和 `--stop`（还原后无界面进程退出，调用方得到 0 或 5）。自 0.5.0 起，针对同一游戏（`--game` 相同或未指定）的另一次 `--headless --launch`/`--attach` 不会再开启第二个会话：其值会被应用并以 0 退出；针对其他游戏的则以 7 拒绝。会话处于降级状态时，所有转发的命令都会立即得到退出代码 10。
- `--end-game` 可用于窗口和无界面实例。还原成功后，工具向会话中的游戏进程发送关闭请求，15 秒内未退出时强制结束并记入日志。还原失败时游戏仍可继续运行。
- 没有实例运行时使用 `--stop` 或 `--end-game`，退出代码为 9。

### 无界面模式

`HNAUnlocker.exe --headless --launch --game <路径> --fps 144 --status-file C:\…\status.json --timeout 180 [-- <游戏参数>]`

进程会启动游戏，或使用 `--attach` 连接已在运行的游戏（例如由官方启动器打开的），应用修改并持续运行到游戏退出。`--attach` 使用路径与 `--game` 相符的 `NexusAnima.exe`；有多个符合时选择最新启动的并记录其 PID，一个都没有时立即以 3 退出。仍在加载的游戏会在 `--timeout` 内等待。

所有等待都有上限：若帧率上限未在 `--timeout` 秒内生效，会话会被停止并以退出代码 4 结束。只有帧率上限确实生效后才会报告成功（0）。FOV 与反虚化在状态文件中分别报告；当前游戏版本不支持某项功能时不会中止会话。强行结束进程会跳过还原，请使用 `--stop` 结束会话。

**失去访问（0.5.0）。** 读写游戏失败时会记录原因：游戏已退出、进程句柄失去权限、内存页保护属性改变或已被释放，或地址中的值已不是修改时的内容。若是句柄失去权限，HNAUnlocker 会以相同权限、通过相同的公开 API 再打开一次进程，分别在 1、2、5、10 秒后尝试（共约 18 秒，每个会话仅一次）。成功则检查每项修改，只重新应用缺失的部分并继续；否则会话失败。不会尝试任何其他方式重新获得访问。

**降级（0.5.0）。** 若失败或停止后的还原在游戏运行期间未能完成，会话进入 `degraded`：状态文件保持非最终状态，在 `leftover` 中列出仍留在游戏中的修改，并在 1、2、5、10 秒后、之后每 30 秒重试还原。转发的命令会立即得到退出代码 10。进程只会在还原完成（若曾被要求停止则为 0，否则为 5 且 `"restoreComplete": true`）或游戏退出（5，修改随游戏结束）时退出。

**遗留修改（0.5.0）。** 若游戏中已有同一版本之前会话留下的反虚化包装代码，会逐字节识别并接管，而不是再安装一份，并在 `adopted` 中报告。该入口处的其他任何内容都不会被改动，反虚化会报告为不可用。之前会话留下的帧率上限会被直接覆盖；其原始值随之未知，因此停止时会还原为连接时读到的值。

### 状态文件（格式 2）

每当状态变化时以原子方式写入（先写入同一文件夹中的临时文件，再重命名覆盖旧文件）。`"final": true` 只表示本进程即将退出，且只在最后写入一次。文件不会被删除。格式 2（0.5.0）新增 `degraded` 状态、`leftover`、`adopted`、`restoreComplete` 以及 `error` 的结构化字段；`--capabilities` 以 `statusFormat` 报告格式版本。

```json
{
  "format": 2,
  "app": "HNAUnlocker",
  "version": "0.5.0",
  "pid": 1234,
  "sequence": 7,
  "updated": "2026-11-28T08:00:00.000Z",
  "state": "applied",
  "final": false,
  "exitCode": null,
  "gamePid": 5678,
  "fps": { "requested": 144, "applied": 144 },
  "fov": { "requested": 5, "applied": 5, "status": "active", "error": null },
  "antiFade": { "requested": true, "applied": true, "status": "active", "error": null },
  "leftover": [],
  "adopted": ["antiFade"],
  "restoreComplete": null,
  "error": null,
  "message": "…"
}
```

降级会话的 `error` 示例：

```json
"error": {
  "code": "access-lost",
  "cause": "handle-access-lost",
  "win32": 5,
  "operation": "read",
  "feature": "frameCap",
  "address": "UnityPlayer.dll+0x1A2B3C",
  "message": "…"
}
```

- `state`：`starting`、`waiting-for-game`、`attached`（已打开游戏进程，等待加载）、`applied`、`stopping`、`stopped`、`game-exited`、`error` 或 `degraded`（修改仍在运行中的游戏里，正在重试还原）。
- `leftover`：因还原失败而仍留在游戏中的功能（`frameCap`、`fov`、`antiFade`）。`adopted`：从之前会话接管的功能。`restoreComplete`：失败后全部还原完成时为 `true`，不适用时为 `null`。
- `fov.status` / `antiFade.status`：`off`、`pending`、`active` 或 `unavailable`（此时 `error` 说明原因）。值尚未确认时 `applied` 为 `null`。
- `error`：`null`，或包含以下字段的对象：`code`（退出代码名称，或更细的 `attach-failed`、`restore-incomplete`、`access-lost`）、`cause`（`process-exited`、`handle-access-lost`、`page-protection-changed`、`page-released`、`value-changed` 或 `unknown`；与内存访问无关时为 `null`）、`win32`、`operation`（`read`、`write`、`restore`）、`feature`（`frameCap`、`fov`、`antiFade`）、`address`（模块 + 偏移）以及本地化的 `message`。
- `exitCode` 只在最终快照中给出；`sequence` 每写入一次递增。

### 退出代码

以下数值保持稳定，今后只会新增。

| 代码 | 名称 | 含义 |
|---|---|---|
| 0 | `ok` | 成功（或窗口正常关闭） |
| 1 | `internal-error` | 意外错误 |
| 2 | `bad-arguments` | 命令行无效 |
| 3 | `game-not-found` | 游戏路径缺失或无效、没有可连接的游戏，或无法启动游戏 |
| 4 | `timeout` | 游戏未在限定时间内出现或加载完成 |
| 5 | `patch-failed` | 连接、修改、还原或结束游戏失败 |
| 6 | `unsupported-game` | 无法在当前游戏版本中定位帧率上限 |
| 7 | `refused` | 正在运行的实例拒绝或未答复转发的命令 |
| 8 | `not-elevated` | 需要管理员权限 |
| 9 | `not-running` | 使用 `--stop` 或 `--end-game` 时没有正在运行的实例 |
| 10 | `session-degraded` | 修改等待还原期间对转发命令的答复（0.5.0） |

`--capabilities` 还会在 `features` 中列出各项能力及其起始版本（`attach-running-game`、`adopt-leftover-patches`、`forward-to-attached-session`、`reopen-on-access-lost` 与 `degraded-state` 均自 0.5.0 起）。
