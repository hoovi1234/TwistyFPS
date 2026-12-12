using System;
using System.Globalization;
using System.Text;
using TwistyFPS.Config;
using TwistyFPS.Optimizer;
using UnityEngine;

namespace TwistyFPS.UI;

/// <summary>
/// Frame-time readout in the corner of the desktop window (toggled with <see cref="Settings.StatsKey"/>).
/// Disabled by default, so IMGUI costs nothing until it is shown. The text is rebuilt four times a second.
/// </summary>
internal sealed class StatsOverlay : MonoBehaviour
{
    private const float RefreshInterval = 0.25f;

    private readonly StringBuilder _sb = new(256);
    private string _text = string.Empty;
    private float _refresh;
    private float _smoothedDt = 1f / 90f;
    private GUIStyle? _style;

    public FpsOptimizer? Owner { get; set; }

    private void Update()
    {
        try
        {
            float dt = Time.unscaledDeltaTime;
            _smoothedDt += (dt - _smoothedDt) * 0.1f;
            _refresh -= dt;
            if (_refresh > 0f)
                return;
            _refresh = RefreshInterval;
            _text = Build();
        }
        catch (Exception ex)
        {
            Log.Once("overlay.update", ex);
        }
    }

    private string Build()
    {
        _sb.Clear();
        bool on = Settings.Enabled.Value;
        _sb.Append(Constants.Name).Append(' ').Append(on ? "ON" : "OFF");
        if (on)
            _sb.Append(" · ").Append(Settings.Profile.Value);
        _sb.Append('\n');

        _sb.Append("FPS ").Append(Mathf.RoundToInt(1f / Mathf.Max(_smoothedDt, 0.0001f)))
            .Append("   frame ").Append((_smoothedDt * 1000f).ToString("0.0", CultureInfo.InvariantCulture)).Append(" ms");
        if (Owner != null)
        {
            var a = Owner.Adaptive;
            _sb.Append("   budget ").Append(a.BudgetMs.ToString("0.0", CultureInfo.InvariantCulture)).Append(" ms\n");
            _sb.Append("GPU ").Append(a.GpuMs >= 0f ? a.GpuMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms" : "n/a")
                .Append("   missed ").Append(Mathf.RoundToInt(a.MissFraction * 100f)).Append("%\n");
        }
        else
        {
            _sb.Append('\n');
        }

        _sb.Append("Render scale ").Append(GraphicsTweaks.RenderScale.ToString("0.00", CultureInfo.InvariantCulture));
        if (on && Settings.Adaptive.Value)
            _sb.Append(" (adaptive, max ").Append(GraphicsTweaks.ScaleCeiling.ToString("0.00", CultureInfo.InvariantCulture)).Append(')');
        if (Owner != null && Owner.ShoulderCameraOff)
            _sb.Append("\nThird-person camera off (window shows VR view)");
        return _sb.ToString();
    }

    private void OnGUI()
    {
        try
        {
            _style ??= new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 16,
                padding = new RectOffset(10, 10, 8, 8),
                normal = { textColor = Color.white },
            };
            var size = _style.CalcSize(new GUIContent(_text));
            GUI.Box(new Rect(12f, 12f, size.x, size.y), _text, _style);
        }
        catch (Exception ex)
        {
            Log.Once("overlay.gui", ex);
        }
    }
}
