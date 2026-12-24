using OC2SmoothClient.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OC2SmoothClient.Runtime
{
    /// <summary>
    /// Persistent Unity driver for handshake timers, latency simulator flushing, smooth host physics & render updates,
    /// LateUpdate visual prediction proxy updates, hotkey toggle, top-left HUD toast, and optional diagnostic overlay.
    /// </summary>
    internal sealed class SmoothHudBehaviour : MonoBehaviour
    {
        private GUIStyle _boxStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _warnLabelStyle;
        private GUIStyle _debugLabelStyle;

        private void Awake()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            SmoothSessionManager.OnSceneOrLevelReset();
        }

        private void Update()
        {
            LatencySimulator.FlushDuePackets();
            SmoothSessionManager.Tick();
            SmoothSessionManager.UpdateHostSmoothVisuals(Time.deltaTime);
            SmoothTelemetry.Tick();

            if (Plugin.ConfigToggleKey != null && Plugin.ConfigToggleKey.Value != KeyCode.None)
            {
                if (Input.GetKeyDown(Plugin.ConfigToggleKey.Value))
                {
                    SmoothSessionManager.ToggleEnabledByUser();
                }
            }
        }

        private void LateUpdate()
        {
            ClientActionPredictor.LateTick(Time.deltaTime);
        }

        private void FixedUpdate()
        {
            LatencySimulator.FlushDuePackets();
            SmoothSessionManager.FixedTickHost();
        }

        private void OnGUI()
        {
            float nextY = 16f;

            bool showToast = Plugin.ConfigShowHud != null && Plugin.ConfigShowHud.Value
                && !string.IsNullOrEmpty(SmoothSessionManager.HudMessage)
                && Time.realtimeSinceStartup <= SmoothSessionManager.HudExpireTime;

            bool showSimLagWarn = LatencySimulator.IsActive;
            bool showDebug = Plugin.ConfigShowDebugOverlay != null && Plugin.ConfigShowDebugOverlay.Value;

            if (!showToast && !showSimLagWarn && !showDebug)
            {
                return;
            }

            EnsureStyles();

            if (showSimLagWarn)
            {
                string warnText = string.Format("[警告] OC2SmoothClient 模拟延迟 +{0}ms 已开启（会人为增加约 {1}ms 延迟，请在设置中调回 0）",
                    LatencySimulator.CurrentDelayMs, LatencySimulator.CurrentDelayMs * 2);
                GUIContent content = new GUIContent(warnText);
                Vector2 size = _warnLabelStyle.CalcSize(content);
                Rect boxRect = new Rect(16f, nextY, size.x + 24f, size.y + 12f);
                GUI.Box(boxRect, GUIContent.none, _boxStyle);
                GUI.Label(new Rect(boxRect.x + 12f, boxRect.y + 6f, size.x + 4f, size.y), content, _warnLabelStyle);
                nextY = boxRect.yMax + 8f;
            }

            if (showToast)
            {
                GUIContent content = new GUIContent(SmoothSessionManager.HudMessage);
                Vector2 size = _labelStyle.CalcSize(content);
                Rect boxRect = new Rect(16f, nextY, size.x + 24f, size.y + 14f);
                GUI.Box(boxRect, GUIContent.none, _boxStyle);
                GUI.Label(new Rect(boxRect.x + 12f, boxRect.y + 7f, size.x + 4f, size.y), content, _labelStyle);
                nextY = boxRect.yMax + 8f;
            }

            if (showDebug)
            {
                GUIContent debugContent = new GUIContent(SmoothTelemetry.BuildOverlayText());
                Vector2 size = _debugLabelStyle.CalcSize(debugContent);
                Rect boxRect = new Rect(16f, nextY, size.x + 20f, size.y + 14f);
                GUI.Box(boxRect, GUIContent.none, _boxStyle);
                GUI.Label(new Rect(boxRect.x + 10f, boxRect.y + 7f, size.x + 4f, size.y), debugContent, _debugLabelStyle);
            }
        }

        private void EnsureStyles()
        {
            if (_boxStyle == null)
            {
                Texture2D bg = new Texture2D(1, 1);
                bg.SetPixel(0, 0, new Color(0.08f, 0.12f, 0.18f, 0.85f));
                bg.Apply();

                _boxStyle = new GUIStyle(GUI.skin.box);
                _boxStyle.normal.background = bg;
            }

            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(GUI.skin.label);
                _labelStyle.fontSize = 15;
                _labelStyle.fontStyle = FontStyle.Bold;
                _labelStyle.normal.textColor = new Color(0.85f, 0.98f, 0.90f, 1f);
            }

            if (_warnLabelStyle == null)
            {
                _warnLabelStyle = new GUIStyle(GUI.skin.label);
                _warnLabelStyle.fontSize = 14;
                _warnLabelStyle.fontStyle = FontStyle.Bold;
                _warnLabelStyle.normal.textColor = new Color(1.0f, 0.85f, 0.30f, 1f);
            }

            if (_debugLabelStyle == null)
            {
                _debugLabelStyle = new GUIStyle(GUI.skin.label);
                _debugLabelStyle.fontSize = 13;
                _debugLabelStyle.normal.textColor = new Color(0.92f, 0.96f, 1.0f, 1f);
            }
        }
    }
}
