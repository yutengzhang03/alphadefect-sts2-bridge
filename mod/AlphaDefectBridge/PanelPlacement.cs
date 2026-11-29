using Godot;

namespace AlphaDefectBridge;

/// <summary>Move the overlay in viewport coordinates and keep its title bar reachable.</summary>
internal sealed class PanelPlacement : IDisposable
{
    private const string SettingsPath = "user://alphadefect_bridge_ui.cfg";
    private static readonly Vector2 DefaultPosition = new(12, 160);
    private readonly PanelContainer _panel;
    private readonly Godot.Control _handle;
    private readonly Window _window;
    private bool _dragging;
    private Vector2 _offset;
    private Vector2 _preferredPosition;
    private Vector2 _lastViewportSize;
    private Vector2 _lastPanelSize;

    public PanelPlacement(PanelContainer panel, Godot.Control handle, Window window)
    {
        _panel = panel;
        _handle = handle;
        _window = window;
        _preferredPosition = LoadPosition();
        _panel.Position = _preferredPosition;
        _handle.MouseFilter = Godot.Control.MouseFilterEnum.Stop;
        _handle.MouseDefaultCursorShape = Godot.Control.CursorShape.Move;
        _handle.TooltipText = "拖动标题栏移动面板；双击标题栏复位";
        _handle.GuiInput += OnHandleInput;
        _window.WindowInput += OnWindowInput;
        _window.FocusExited += EndDrag;
    }

    private void OnHandleInput(InputEvent input)
    {
        if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } mouse) return;
        if (mouse.DoubleClick)
        {
            _dragging = false;
            _preferredPosition = DefaultPosition;
            _panel.Position = Clamp(_preferredPosition);
            SavePosition();
        }
        else
        {
            _offset = _panel.GetGlobalMousePosition() - _panel.Position;
            _dragging = true;
        }
        _handle.AcceptEvent();
    }

    private void OnWindowInput(InputEvent input)
    {
        if (!_dragging) return;
        if (input is InputEventMouseMotion)
        {
            _preferredPosition = Clamp(_panel.GetGlobalMousePosition() - _offset);
            _panel.Position = _preferredPosition;
            _window.SetInputAsHandled();
        }
        else if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
        {
            EndDrag();
            _window.SetInputAsHandled();
        }
    }

    public void Update()
    {
        if (!GodotObject.IsInstanceValid(_panel)) return;
        if (_dragging && !Input.IsMouseButtonPressed(MouseButton.Left)) EndDrag();
        var viewport = _panel.GetViewportRect().Size;
        if (viewport == _lastViewportSize && _panel.Size == _lastPanelSize) return;
        _lastViewportSize = viewport;
        _lastPanelSize = _panel.Size;
        _panel.Position = Clamp(_preferredPosition);
    }

    private Vector2 Clamp(Vector2 position)
    {
        var rect = _panel.GetViewportRect();
        var min = rect.Position + new Vector2(8, 8);
        var max = rect.End - _panel.Size - new Vector2(8, 8);
        return new Vector2(Math.Clamp(position.X, min.X, Math.Max(min.X, max.X)),
                           Math.Clamp(position.Y, min.Y, Math.Max(min.Y, max.Y)));
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        SavePosition();
    }

    private static Vector2 LoadPosition()
    {
        try
        {
            var file = new ConfigFile();
            if (file.Load(SettingsPath) == Error.Ok && file.HasSectionKey("panel", "position"))
            {
                var value = file.GetValue("panel", "position").AsVector2();
                if (float.IsFinite(value.X) && float.IsFinite(value.Y)) return value;
            }
        }
        catch (Exception ex) { Entry.Log("Could not restore panel position: " + ex.Message); }
        return DefaultPosition;
    }

    private void SavePosition()
    {
        try
        {
            var file = new ConfigFile();
            file.SetValue("panel", "position", _preferredPosition);
            var error = file.Save(SettingsPath);
            if (error != Error.Ok) Entry.Log("Could not save panel position: " + error);
        }
        catch (Exception ex) { Entry.Log("Could not save panel position: " + ex.Message); }
    }

    public void Dispose()
    {
        if (GodotObject.IsInstanceValid(_handle)) _handle.GuiInput -= OnHandleInput;
        if (GodotObject.IsInstanceValid(_window))
        {
            _window.WindowInput -= OnWindowInput;
            _window.FocusExited -= EndDrag;
        }
    }
}
