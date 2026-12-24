# OC2SmoothClient

一个免费的《胡闹厨房 2》联机优化 Mod（BepInEx 5 插件），专门解决高延迟联机时的**客机回拽、操作慢半拍、拿放卡手**等问题。

完全免费开源（GPLv3），无联网验证。

> **使用前提**：需要**主机和客机同时安装**才会生效。如果和没装这个 Mod 的人一起玩，会自动退回游戏原版联机逻辑，不会报错或掉线。

---

## 主要效果

- **走路、冲刺不回拽**：客机移动改为本地响应，高延迟下不再被拉回去或莫名闪现；落水、大炮、传送门、被撞飞等情况仍以主机为准。
- **拿、放、扔更跟手**：拾取、放台面、放地上、扔食材/飞盘时本地立刻给出反馈，减少等待主机确认的卡顿感，同时支持快速连招预输入。
- **降低同步延迟**：把主机默认的 10Hz 同步频率提高到 50Hz（人物）/ 30Hz（物品与机关），并缩短远端插值缓冲，看队友和飞盘都更流畅。
- **主机看客机不卡顿**：平滑处理远程客机的移动和转身，避免一卡一卡的画面。
- **尽量保持原版手感**：不乱改按键习惯，瞄准丢东西时也不会莫名往前走。

---

## 安装方法

1. 确保游戏目录已安装 **BepInEx 5（x64）**。
2. 前往 [Releases](../../releases) 下载最新的 `OC2SmoothClient-v4.2.2.zip`，解压到游戏根目录即可。
   解压后路径应为：
   ```text
   <游戏目录>/BepInEx/plugins/OC2SmoothClient/OC2SmoothClient.dll
   ```
3. **主机和客机都装好**，启动游戏即可。联机握手成功后，左上角会弹出提示。

---

## 常用设置

配置文件位于 `BepInEx/config/com.oc2smoothclient.mod.cfg`，也可以在游戏里通过 Mod 设置面板直接改：

- **Enabled**（默认开）：总开关，关闭后立刻恢复原版同步。
- **LocalActionPrediction**（默认开）：拿/放/扔本地即时视觉反馈。
- **ComboInputBuffer**（默认开）：高延迟下的快速连招预输入。
- **CarryDebounceGuard**（默认关）：防连点误触（默认关闭，不吞按键）。
- **LagCompensatedCatch**（默认关）：高延迟接飞菜补偿（默认关闭，不影响原版漏菜传球）。
- **ShowDebugOverlay**（默认关）：左上角显示同步状态与延迟信息。
- **SimulatedLatencyMs**（默认 `0`）：测试用的模拟延迟，平时联机请保持 `0`。

---

## 从源码编译

需要安装 [.NET 8 SDK](https://dotnet.microsoft.com/)：

```powershell
# 运行单元测试（不需要游戏本体文件）
dotnet test tests/OC2SmoothClient.Tests/OC2SmoothClient.Tests.csproj -c Release

# 编译插件（将路径改成你的游戏安装目录）
dotnet build src/OC2SmoothClient/OC2SmoothClient.csproj -c Release -p:OC2GameDir="C:\Program Files (x86)\Steam\steamapps\common\Overcooked! 2"
```

---

## 许可协议

本项目基于 [GPLv3](LICENSE) 协议开源，与《胡闹厨房 2》官方无关联。
