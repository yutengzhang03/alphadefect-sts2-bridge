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
        _window.FocusExited += EndDrag;
    }

    private void OnHandleInput(InputEvent input)
    {
        // GuiInput runs after the viewport updates mouse coordinates and retains mouse
        // capture for the pressed title bar, including movement outside its rectangle.
        if (_dragging && input is InputEventMouseMotion motion)
        {
            MoveToEventPosition(motion.Position);
            _handle.AcceptEvent();
            return;
        }
        if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse) return;
        if (!mouse.Pressed)
        {
            if (_dragging) MoveToEventPosition(mouse.Position);
            EndDrag();
            _handle.AcceptEvent();
            return;
        }
        if (mouse.DoubleClick)
        {
            _dragging = false;
            _preferredPosition = DefaultPosition;
            _panel.Position = Clamp(_preferredPosition);
            SavePosition();
        }
        else
        {
            // Use this event's press coordinates. The OS mouse may already be at
            // the release point when fast/batched input reaches the GUI callback.
            _offset = (_handle.GetGlobalTransform() * mouse.Position) - _panel.Position;
            _dragging = true;
            Entry.Log($"Panel drag started: position={_panel.Position}, offset={_offset}");
        }
        _handle.AcceptEvent();
    }

    private void MoveToEventPosition(Vector2 handleLocalPosition)
    {
        _preferredPosition = Clamp((_handle.GetGlobalTransform() * handleLocalPosition) - _offset);
        _panel.Position = _preferredPosition;
    }

    public void Update()
    {
        if (!GodotObject.IsInstanceValid(_panel)) return;
        // Mouse capture ends on the title bar's release event or window focus loss.
        // Polling Input here can observe a batched release before GuiInput has
        // delivered the intervening drag motion, prematurely ending a fast drag.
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
        Entry.Log($"Panel drag finished: position={_panel.Position}");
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
            _window.FocusExited -= EndDrag;
        }
    }
}
