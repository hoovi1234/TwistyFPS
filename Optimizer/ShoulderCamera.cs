using UnityEngine;

namespace TwistyFPS.Optimizer;

/// <summary>
/// On PC the game keeps a third-person "shoulder" camera (<c>GorillaTagger.thirdPersonCamera</c>) that draws
/// the whole scene a second time, for the desktop window only. In VR the window can show the headset's view
/// instead: URP already blits that mirror to the window every frame, and the shoulder camera just draws over it.
/// </summary>
/// <remarks>
/// Only the <see cref="Camera"/> component is disabled, never its GameObject: the game looks the camera up with
/// <c>GetComponentInChildren&lt;Camera&gt;()</c> (LCK monitor output, the KID screens, prop hunt), which would
/// fail on an inactive object. The camera is handed back while the LCK camera tablet is out (it drives the
/// shoulder camera to show its view on the monitor) and while the private UI room (account/age screens) is up.
/// </remarks>
internal sealed class ShoulderCamera
{
    private Camera? _camera;
    private bool _disabledByUs;
    private bool _lckActive;
    private bool _subscribed;

    public bool Suppressed => _disabledByUs;

    public void Tick(bool wantOff)
    {
        if (!_subscribed)
        {
            LckBodyCameraSpawner.OnCameraStateChange += OnLckState;
            _subscribed = true;
        }

        if (_camera == null)
        {
            _disabledByUs = false;
            var tagger = GorillaTagger.Instance;
            if (tagger == null || tagger.thirdPersonCamera == null)
                return;
            _camera = tagger.thirdPersonCamera.GetComponentInChildren<Camera>(includeInactive: true);
            if (_camera == null)
                return;
        }

        bool off = wantOff && !_lckActive && !InPrivateUiRoom() && XrActive();
        if (off)
        {
            if (_camera.enabled)
            {
                _camera.enabled = false;
                _disabledByUs = true;
            }
        }
        else if (_disabledByUs)
        {
            _camera.enabled = true;
            _disabledByUs = false;
        }
    }

    public void Release()
    {
        if (_subscribed)
        {
            LckBodyCameraSpawner.OnCameraStateChange -= OnLckState;
            _subscribed = false;
        }

        if (_disabledByUs && _camera != null)
            _camera.enabled = true;
        _disabledByUs = false;
    }

    private void OnLckState(LckBodyCameraSpawner.CameraState state) =>
        _lckActive = state != LckBodyCameraSpawner.CameraState.CameraDisabled;

    private static bool InPrivateUiRoom()
    {
        var room = PrivateUIRoom.instance;
        return room != null && room.inOverlay;
    }

    private static bool XrActive()
    {
        var tagger = GorillaTagger.Instance;
        return tagger != null && tagger.xrSubsystemIsActive;
    }
}
