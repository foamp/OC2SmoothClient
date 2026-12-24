using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using OC2SmoothClient.Runtime;
using UnityEngine;

namespace OC2SmoothClient
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.oc2smoothclient.mod";
        public const string PluginName = "OC2SmoothClient";
        public const string PluginVersion = "4.2.2";

        internal static Plugin Instance { get; private set; }
        internal static ManualLogSource Log { get; private set; }

        internal static ConfigEntry<bool> ConfigEnabled { get; private set; }
        internal static ConfigEntry<int> ConfigSendRateHz { get; private set; }
        internal static ConfigEntry<bool> ConfigUpgradeHostTickRate { get; private set; }
        internal static ConfigEntry<int> ConfigHostFastSyncHz { get; private set; }
        internal static ConfigEntry<int> ConfigHostEntitySyncHz { get; private set; }
        internal static ConfigEntry<bool> ConfigUrgentActionSync { get; private set; }
        internal static ConfigEntry<bool> ConfigAlignActionPose { get; private set; }
        internal static ConfigEntry<float> ConfigMaxActionGap { get; private set; }
        internal static ConfigEntry<bool> ConfigWallCollisionGuard { get; private set; }
        internal static ConfigEntry<bool> ConfigFastRemoteLerp { get; private set; }
        internal static ConfigEntry<bool> ConfigCarryDebounceGuard { get; private set; }
        internal static ConfigEntry<bool> ConfigLagCompensatedCatch { get; private set; }
        internal static ConfigEntry<bool> ConfigLocalActionPrediction { get; private set; }
        internal static ConfigEntry<bool> ConfigComboInputBuffer { get; private set; }
        internal static ConfigEntry<bool> ConfigShowHud { get; private set; }
        internal static ConfigEntry<float> ConfigHudDurationSeconds { get; private set; }
        internal static ConfigEntry<KeyCode> ConfigToggleKey { get; private set; }
        internal static ConfigEntry<bool> ConfigDebugLogging { get; private set; }
        internal static ConfigEntry<bool> ConfigShowDebugOverlay { get; private set; }
        internal static ConfigEntry<int> ConfigSimulatedLatencyMs { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            BindConfig();

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(Plugin).Assembly);

            GameObject hostGo = new GameObject("OC2SmoothClient_Runtime");
            DontDestroyOnLoad(hostGo);
            hostGo.hideFlags = HideFlags.HideAndDontSave;
            hostGo.AddComponent<SmoothHudBehaviour>();

            Log.LogInfo(string.Format("{0} v{1} loaded (GPLv3 open-source, 50Hz client + smooth host motor + MeshLerper prediction, no DRM).", PluginName, PluginVersion));
        }

        private void OnDestroy()
        {
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
            }
            SmoothSessionManager.ResetAll("Plugin destroyed");
        }

        private void BindConfig()
        {
            ConfigEnabled = Config.Bind(
                "General",
                "Enabled",
                true,
                "总开关：开启后主客机均安装本插件时激活无延迟同步与主机高频广播，关闭则回退原版。");

            ConfigSendRateHz = Config.Bind(
                "Networking",
                "SendRateHz",
                50,
                new ConfigDescription(
                    "客机位置上报频率 (Hz，默认 50Hz 与原版物理帧率一致；冲刺/转向/换平台会额外即时发包)。",
                    new AcceptableValueRange<int>(20, 60)));

            ConfigUpgradeHostTickRate = Config.Bind(
                "Networking",
                "UpgradeHostTickRate",
                true,
                "主机端将原版 10Hz 实体同步调度器升级为高频同步，大幅降低飞盘、队友移动与机关延迟。");

            ConfigHostFastSyncHz = Config.Bind(
                "Networking",
                "HostFastSyncHz",
                50,
                new ConfigDescription(
                    "主机广播所有厨师位置的频率 (原版 10Hz，默认升级到 50Hz)。",
                    new AcceptableValueRange<int>(15, 60)));

            ConfigHostEntitySyncHz = Config.Bind(
                "Networking",
                "HostEntitySyncHz",
                30,
                new ConfigDescription(
                    "主机广播食材、盘子、锅与动态机关的频率 (原版 10Hz，默认升级到 30Hz)。",
                    new AcceptableValueRange<int>(10, 50)));

            ConfigUrgentActionSync = Config.Bind(
                "Networking",
                "UrgentActionSync",
                true,
                "主机执行拾取/放下/投掷后当帧立即标记紧急同步，消除最高 100ms 的调度等待延迟。");

            ConfigAlignActionPose = Config.Bind(
                "Networking",
                "AlignActionPose",
                true,
                "客机执行投掷/放下/拾取时附带实时位姿，主机对齐后再执行动作，消除盘子从身后飞出的滞后感。");

            ConfigMaxActionGap = Config.Bind(
                "Networking",
                "MaxActionAlignmentGap",
                4.5f,
                new ConfigDescription(
                    "主机端允许动作对齐的最大距离 (单位：游戏内米，默认 4.5)。",
                    new AcceptableValueRange<float>(1.0f, 8.0f)));

            ConfigWallCollisionGuard = Config.Bind(
                "Networking",
                "WallCollisionGuard",
                true,
                "主机端移动同步启用静态墙体/台面胶囊防穿模检测，防止高延迟穿墙导致无法投掷。");

            ConfigFastRemoteLerp = Config.Bind(
                "Networking",
                "FastRemoteLerp",
                true,
                "当主机开启高频广播时，将客机端 BasicLerp 额外的 100ms 固定缓冲压缩至 ~25ms，大幅减少看队友/飞盘/平台的视觉滞后。");

            ConfigCarryDebounceGuard = Config.Bind(
                "Networking",
                "CarryDebounceGuard",
                false,
                "【可选，默认关闭】防误连点保护：开启后会在 1 RTT 内拦截重复同向拾取/放下按键。默认关闭以 100% 保留原版按键手感、绝不吞键。");

            ConfigLagCompensatedCatch = Config.Bind(
                "Networking",
                "LagCompensatedCatch",
                false,
                "【可选，默认关闭】主机端空中接菜延迟补偿：按延迟回溯扩大接菜判定。默认关闭以免改变原版漏菜传球/接菜判定习惯。");

            ConfigLocalActionPrediction = Config.Bind(
                "Networking",
                "LocalActionPrediction",
                true,
                "客机本地视觉动作预测（MeshLerper 零闪回引擎）：拿东西、放台面、放地上、飞盘/扔食材 0ms 视觉响应并无缝融合，不改变任何原版按键/移动判定。");

            ConfigComboInputBuffer = Config.Bind(
                "Networking",
                "ComboInputBuffer",
                true,
                "高延迟预输入连招缓冲：等待主机确认期间缓存下一次反向操作（拿→扔 / 拿→放 / 扔放→拿）并在确认当帧 0ms 自动接力发出。");

            ConfigShowHud = Config.Bind(
                "UI",
                "ShowHudNotification",
                true,
                "握手成功或切换开关时在左上角显示简洁提示条。");

            ConfigHudDurationSeconds = Config.Bind(
                "UI",
                "HudDurationSeconds",
                5.0f,
                new ConfigDescription(
                    "左上角提示条显示时长 (秒)。",
                    new AcceptableValueRange<float>(1.0f, 15.0f)));

            ConfigToggleKey = Config.Bind(
                "UI",
                "ToggleKey",
                KeyCode.None,
                "可选：局内一键开关快捷键 (默认 None 避免与其他 Mod 冲突)。");

            ConfigDebugLogging = Config.Bind(
                "Debug",
                "VerboseLogging",
                false,
                "向 BepInEx/LogOutput.log 输出详细调试与每 5 秒遥测汇总。");

            ConfigShowDebugOverlay = Config.Bind(
                "Debug",
                "ShowDebugOverlay",
                false,
                "显示左上角实时诊断浮窗 (SmoothTicks/s、Sent/s、HostAccepted/s、UrgentFlushes、VanillaTeleports 等)。");

            ConfigSimulatedLatencyMs = Config.Bind(
                "Debug",
                "SimulatedLatencyMs",
                0,
                new ConfigDescription(
                    "仅用于自测：人为注入单程发包延迟 (毫秒，0=关闭，100=额外约200ms往返延迟)。",
                    new AcceptableValueRange<int>(0, 250)));
        }

        internal static void LogDebug(string message)
        {
            if (ConfigDebugLogging != null && ConfigDebugLogging.Value && Log != null)
            {
                Log.LogInfo("[Debug] " + message);
            }
        }
    }
}
