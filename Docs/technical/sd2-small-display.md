# SD2 小屏幕

在「软件设置 → 连接小屏幕」填写设备显示的 IPv4 地址和六位配对码。电脑和 SD2 需在同一局域网，设备需运行支持动画的 SD2 BetterGI 固件。已经配对给其他客户端的设备可通过 USB 恢复配对码。

配对后，BetterGI 主实例在后台发送任务状态。独立任务进入执行阶段才开始显示，调度器和任务计划按实际执行的项目切换。短时实时操作仅在发生后短暂显示，优先级低于正在执行的任务。任务结束时恢复上层任务，空闲时发送待机状态。

## 设备接口

| 方法和路径 | 用途 |
| --- | --- |
| `GET /api/v1/device` | 读取设备标识、协议版本、配对状态及动画支持情况 |
| `POST /api/v1/pair` | 用 JSON 字段 `code` 提交六位配对码，设备返回 `token` |
| `PUT /api/v1/status` | 发送状态，使用配对返回的 Bearer 凭证 |
| `POST /api/v1/unpair` | 撤销配对，使用相同的 Bearer 凭证 |

设备信息需返回 `apiVersion: 1`、以 `sd2-bgi/` 开头的 `firmware`、以 `SD2-` 开头的 `deviceId` 及 `supportsAnimations: true`。连接建立后按任务变化发送，空闲时每五秒同步一次。

状态包含 `state`（`idle` 或 `running`）、`elapsedSeconds`、`unixTime` 和 `utcOffsetMinutes`。运行状态可包含 `actionId` 及 `titleBitmap`。动作标识见 `Service/SmallDisplay/SmallDisplayActions.cs`，标题字模为 216 × 56 的单色图，逐行以最高位在前的顺序打包后再进行 Base64 编码。

`overlayFlags` 从低位到高位依次对应拾取、剧情、邀约、钓鱼、传送。
