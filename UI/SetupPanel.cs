using System;
using TMPro;
using TwistyFPS.Config;
using TwistyFPS.Optimizer;
using TwistyFPS.Upscaler;
using UnityEngine;

namespace TwistyFPS.UI;

/// <summary>
/// The in-VR setup screen: shown once per session, a few seconds after spawning, when the upscaler is on but its
/// helper isn't installed. INSTALL downloads it (<see cref="HelperInstaller"/>), NOT NOW hides it until the next
/// start, DON'T ASK turns <see cref="Settings.UpscalerSetupPrompt"/> off.
/// </summary>
/// <remarks>
/// Built like Twisty's UI so the two mods sit together: code-built quads and TextMeshPro, no colliders (buttons are
/// hit-tested against the index fingertips the game's own buttons use), text faces -Z, label <c>fontSize</c> is cm
/// of cap height (local scale 0.14), and the layer is 27 (NoMirror) when the headset camera draws it.
/// </remarks>
internal sealed class SetupPanel : MonoBehaviour
{
    private const float Width = 0.5f;
    private const float Height = 0.3f;
    private const float Distance = 0.6f;
    private const float ShowDelay = 4f;
    private const float RefollowDistance = 2.5f;
    private const float TextScale = 0.14f;
    private const float PressDepth = 0.03f;
    private const float HoverDepth = 0.07f;
    private const float PressCooldown = 0.4f;

    private static readonly Color PanelColor = new(0.09f, 0.09f, 0.11f);
    private static readonly Color ButtonColor = new(0.22f, 0.22f, 0.27f);
    private static readonly Color ButtonHover = new(0.34f, 0.34f, 0.42f);
    private static readonly Color AccentColor = new(0.85f, 0.2f, 0.25f);
    private static readonly Color AccentHover = new(0.97f, 0.35f, 0.4f);

    private enum Mode { Hidden, Ask, Installing, Done, Failed }

    private sealed class Button
    {
        public GameObject Go = null!;
        public Material Material = null!;
        public TextMeshPro Label = null!;
        public Vector2 Size;
        public Action? OnPress;
        public bool Accent;
        public readonly bool[] Outside = { true, true };
    }

    public FpsOptimizer? Owner;

    private Mode _mode;
    private bool _dismissed;
    private float _sinceSpawn;
    private float _closeAt;
    private float _cooldown;
    private GameObject? _root;
    private TextMeshPro? _title;
    private TextMeshPro? _body;
    private readonly Button[] _buttons = new Button[3];

    private void Update()
    {
        try
        {
            Tick(Time.unscaledDeltaTime);
        }
        catch (Exception ex)
        {
            Log.Once("setup.update", ex);
        }
    }

    private void OnDestroy()
    {
        if (_root != null)
            Destroy(_root);
    }

    private void Tick(float dt)
    {
        _sinceSpawn += dt;
        _cooldown -= dt;
        bool vr = GorillaTagger.Instance != null && GorillaTagger.Instance.xrSubsystemIsActive;

        switch (_mode)
        {
            case Mode.Hidden:
                if (ShouldAsk(vr))
                    Show(Mode.Ask);
                return;
            case Mode.Ask:
                if (Owner == null || Owner.Upscaler.Current != TemporalUpscaler.Phase.NotInstalled || !Settings.UpscalerEnabled.Value)
                {
                    Hide(); // installed another way (F8 menu, by hand) or switched off
                    return;
                }
                break;
            case Mode.Installing:
                if (HelperInstaller.Current == HelperInstaller.State.Done)
                    Show(Mode.Done);
                else if (HelperInstaller.Current == HelperInstaller.State.Failed)
                    Show(Mode.Failed);
                break;
            case Mode.Done:
                if (Time.unscaledTime >= _closeAt)
                {
                    Hide();
                    return;
                }
                break;
        }

        if (!vr || _root == null)
        {
            Hide();
            return;
        }
        KeepInView();
        Press();
    }

    private bool ShouldAsk(bool vr) =>
        vr && !_dismissed && _sinceSpawn > ShowDelay && Owner != null
        && Settings.Enabled.Value && Settings.UpscalerEnabled.Value && Settings.UpscalerSetupPrompt.Value
        && Owner.Upscaler.Current == TemporalUpscaler.Phase.NotInstalled;

    private void Show(Mode mode)
    {
        if (_root == null && !Build())
        {
            _dismissed = true; // no font or head yet: never block the game over a missing screen
            return;
        }
        if (_mode == Mode.Hidden)
            PlaceInFront();
        _mode = mode;
        _root!.SetActive(true);

        switch (mode)
        {
            case Mode.Ask:
                _body!.text = "TwistyFPS can upscale in VR: the game draws fewer pixels and a small helper rebuilds the full picture from several frames.\n\n"
                    + (Helper.Outdated ? "The installed helper is out of date. Update it now?" : "The helper isn't installed. Install it now?")
                    + " It downloads " + HelperInstaller.SizeText + " from github.com/hoovi1234/TwistyFPS.";
                SetButton(0, "INSTALL", true, () =>
                {
                    HelperInstaller.Begin(this);
                    Show(Mode.Installing);
                });
                SetButton(1, "NOT NOW", false, () =>
                {
                    _dismissed = true;
                    Hide();
                });
                SetButton(2, "DON'T ASK", false, () =>
                {
                    Settings.UpscalerSetupPrompt.Value = false;
                    _dismissed = true;
                    Hide();
                });
                break;
            case Mode.Installing:
                _body!.text = "Downloading and checking the helper...";
                SetButton(0, null, false, null);
                SetButton(1, null, false, null);
                SetButton(2, null, false, null);
                break;
            case Mode.Done:
                _body!.text = "Installed. Upscaling starts in a moment.\n\nChange its quality in the F8 menu on the desktop, or in the [Upscaler] section of the config.";
                _closeAt = Time.unscaledTime + 6f;
                SetButton(0, "OK", true, Hide);
                SetButton(1, null, false, null);
                SetButton(2, null, false, null);
                break;
            case Mode.Failed:
                _body!.text = "The install failed:\n" + (HelperInstaller.Error ?? "unknown error") + "\n\nYou can also put TwistyUpscaler.dll in BepInEx/TwistyFPS yourself.";
                SetButton(0, "RETRY", true, () =>
                {
                    HelperInstaller.Begin(this);
                    Show(Mode.Installing);
                });
                SetButton(1, "CLOSE", false, () =>
                {
                    _dismissed = true;
                    Hide();
                });
                SetButton(2, null, false, null);
                break;
        }
    }

    private void Hide()
    {
        _mode = Mode.Hidden;
        if (_root != null)
            _root.SetActive(false);
    }

    // ---- Building ------------------------------------------------------------------------------------------------

    private bool Build()
    {
        TMP_FontAsset? font = FindFont();
        Shader? shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Hidden/Internal-Colored");
        if (font == null || shader == null || Head() == null)
            return false;

        int layer = ChooseLayer();
        _root = new GameObject("TwistyFPS Setup");
        DontDestroyOnLoad(_root);
        _root.layer = layer;

        Quad(_root.transform, "Panel", Vector3.zero, new Vector2(Width, Height), NewMaterial(shader, PanelColor), layer);
        Quad(_root.transform, "Accent", new Vector3(0f, Height / 2f - 0.004f, -0.001f), new Vector2(Width, 0.008f), NewMaterial(shader, AccentColor), layer);
        _title = Label(_root.transform, "Title", new Vector3(0f, 0.115f, -0.002f), new Vector2(Width - 0.04f, 0.04f), 1.6f, TextAlignmentOptions.Center, font, layer);
        _title.text = "TWISTYFPS UPSCALER";
        _body = Label(_root.transform, "Body", new Vector3(0f, 0.02f, -0.002f), new Vector2(Width - 0.05f, 0.14f), 0.95f, TextAlignmentOptions.Top, font, layer);
        _body.textWrappingMode = TextWrappingModes.Normal;

        float bw = 0.14f, bh = 0.05f;
        for (int i = 0; i < 3; i++)
        {
            var b = new Button { Size = new Vector2(bw, bh) };
            b.Material = NewMaterial(shader, ButtonColor);
            b.Go = Quad(_root.transform, "Button" + i, new Vector3((i - 1) * (bw + 0.02f), -0.105f, -0.002f), b.Size, b.Material, layer);
            b.Label = Label(b.Go.transform, "Label", new Vector3(0f, 0f, -0.001f), b.Size, 1.1f, TextAlignmentOptions.Center, font, layer);
            _buttons[i] = b;
        }
        return true;
    }

    private void SetButton(int index, string? label, bool accent, Action? onPress)
    {
        Button b = _buttons[index];
        b.Go.SetActive(label != null);
        b.Label.text = label ?? "";
        b.Accent = accent;
        b.OnPress = onPress;
        b.Outside[0] = b.Outside[1] = true;
        SetColor(b.Material, accent ? AccentColor : ButtonColor);
    }

    private static GameObject Quad(Transform parent, string name, Vector3 localPos, Vector2 size, Material material, int layer)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.layer = layer;
        float w = size.x / 2f, h = size.y / 2f;
        var mesh = new Mesh
        {
            vertices = new[] { new Vector3(-w, -h, 0f), new Vector3(-w, h, 0f), new Vector3(w, h, 0f), new Vector3(w, -h, 0f) },
            uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) },
            triangles = new[] { 0, 1, 2, 0, 2, 3 },
            normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back },
        };
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return go;
    }

    private static TextMeshPro Label(Transform parent, string name, Vector3 localPos, Vector2 size, float capCm,
        TextAlignmentOptions align, TMP_FontAsset font, int layer)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        go.layer = layer;
        TextMeshPro tmp = go.AddComponent<TextMeshPro>();
        tmp.font = font;
        tmp.fontSize = capCm;
        tmp.alignment = align;
        tmp.color = Color.white;
        tmp.enableAutoSizing = false;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.overflowMode = TextOverflowModes.Overflow;
        RectTransform rt = tmp.rectTransform;
        rt.localScale = new Vector3(TextScale, TextScale, TextScale);
        rt.sizeDelta = size / TextScale;
        rt.localPosition = localPos;
        return tmp;
    }

    private static Material NewMaterial(Shader shader, Color color)
    {
        var m = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        if (m.HasProperty("_Cull"))
            m.SetFloat("_Cull", 0f);
        SetColor(m, color);
        return m;
    }

    private static void SetColor(Material m, Color c)
    {
        if (m.HasProperty("_BaseColor"))
            m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color"))
            m.SetColor("_Color", c);
    }

    // ---- Placement and pressing --------------------------------------------------------------------------------

    private void PlaceInFront()
    {
        Transform? head = Head();
        if (head == null || _root == null)
            return;
        Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        if (forward.sqrMagnitude < 1e-4f)
            forward = Vector3.forward;
        forward.Normalize();
        float scale = GorillaLocomotion.GTPlayer.Instance != null ? GorillaLocomotion.GTPlayer.Instance.scale : 1f;
        _root.transform.position = head.position + forward * Distance * scale;
        _root.transform.rotation = Quaternion.LookRotation(forward, Vector3.up); // -Z (the text's face) toward the player
        _root.transform.localScale = Vector3.one * scale;
    }

    private void KeepInView()
    {
        Transform? head = Head();
        if (head != null && _root != null && (head.position - _root.transform.position).sqrMagnitude > RefollowDistance * RefollowDistance)
            PlaceInFront();
    }

    private void Press()
    {
        if (_root == null)
            return;
        Transform t = _root.transform;
        for (int hand = 0; hand < 2; hand++)
        {
            Vector3? tip = FingerTip(hand == 0);
            for (int i = 0; i < _buttons.Length; i++)
            {
                Button b = _buttons[i];
                if (b == null || !b.Go.activeSelf)
                    continue;
                bool hover = false, inside = false;
                if (tip.HasValue)
                {
                    Vector3 local = t.InverseTransformPoint(tip.Value) - b.Go.transform.localPosition;
                    bool overFace = Mathf.Abs(local.x) <= b.Size.x / 2f && Mathf.Abs(local.y) <= b.Size.y / 2f;
                    hover = overFace && local.z > -HoverDepth && local.z < PressDepth;
                    inside = overFace && local.z > -PressDepth * 0.5f && local.z < PressDepth;
                }
                if (inside && b.Outside[hand] && _cooldown <= 0f && b.OnPress != null)
                {
                    _cooldown = PressCooldown;
                    b.Outside[hand] = false;
                    b.OnPress();
                    return; // the press may have rebuilt the buttons
                }
                b.Outside[hand] = !inside;
                SetColor(b.Material, hover ? (b.Accent ? AccentHover : ButtonHover) : (b.Accent ? AccentColor : ButtonColor));
            }
        }
    }

    // ---- Game lookups ------------------------------------------------------------------------------------------

    private static Transform? Head()
    {
        var tagger = GorillaTagger.Instance;
        return tagger != null && tagger.mainCamera != null ? tagger.mainCamera.transform : null;
    }

    /// <summary>The index fingertip trigger the game's own buttons react to.</summary>
    private static Vector3? FingerTip(bool left)
    {
        var tagger = GorillaTagger.Instance;
        if (tagger == null)
            return null;
        GameObject tip = left ? tagger.leftHandTriggerCollider : tagger.rightHandTriggerCollider;
        return tip != null ? tip.transform.position : null;
    }

    private static int ChooseLayer()
    {
        var tagger = GorillaTagger.Instance;
        Camera? cam = tagger != null && tagger.mainCamera != null ? tagger.mainCamera.GetComponent<Camera>() : null;
        if (cam == null)
            return 0;
        if ((cam.cullingMask & (1 << 27)) != 0)
            return 27;
        return (cam.cullingMask & (1 << 18)) != 0 ? 18 : 0;
    }

    /// <summary>The game's nametag font, else the computer's screen font, else TMP's default.</summary>
    private static TMP_FontAsset? FindFont()
    {
        VRRig? rig = VRRig.LocalRig;
        if (rig == null && GorillaTagger.Instance != null)
            rig = GorillaTagger.Instance.offlineVRRig;
        if (rig != null && rig.playerText1 != null && rig.playerText1.font != null)
            return rig.playerText1.font;
        if (GorillaNetworking.GorillaComputer.hasInstance)
        {
            var computer = GorillaNetworking.GorillaComputer.instance;
            if (computer != null && computer.monospaceScreenFont != null)
                return computer.monospaceScreenFont;
        }
        return TMP_Settings.defaultFontAsset;
    }
}
