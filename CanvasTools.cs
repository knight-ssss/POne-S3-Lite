using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    const ushort AdditionalChannelBase = 264, ScrollChannelBase = 328, ChannelCount = ScrollChannelBase + 2;
    readonly Dictionary<string, List<string>> bindingsByKey = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    static readonly Keys[] DefaultDirections = { Keys.W, Keys.S, Keys.A, Keys.D };
    Keys[] directionBindings = (Keys[])DefaultDirections.Clone();
    bool joystickPresent, viewPresent, hoveredView;
    SoftButton addJoystickButton, addViewButton;

    static int DuplicateChannel(string id)
    {
        int marker = id.LastIndexOf('#');
        int channel;
        return marker > 0 && int.TryParse(id.Substring(marker + 1), NumberStyles.None, CultureInfo.InvariantCulture, out channel) &&
            channel >= AdditionalChannelBase && channel < ScrollChannelBase ? channel : -1;
    }

    static string PhysicalKeyName(string id)
    {
        int marker = id.LastIndexOf('#');
        return marker < 0 ? id : id.Substring(0, marker);
    }

    void IndexBindings()
    {
        bindingsByKey.Clear();
        foreach (string id in mapping.Keys)
        {
            string name = PhysicalKeyName(id);
            List<string> ids;
            if (!bindingsByKey.TryGetValue(name, out ids)) bindingsByKey.Add(name, ids = new List<string>());
            ids.Add(id);
        }
    }

    bool HasBinding(string name) { return bindingsByKey.ContainsKey(name); }

    bool TryWheelDirection(Keys key, out Keys direction)
    {
        int index = Array.IndexOf(directionBindings, key);
        direction = index < 0 ? Keys.None : DefaultDirections[index];
        return index >= 0;
    }

    bool DirectionKey(Keys key) { return Array.IndexOf(directionBindings, key) >= 0; }

    bool DirectionKeyAllowed(Keys key, Keys runKey)
    {
        return IsBindableHotkey(key) && key != pointerKey && key != viewKey && key != runKey && !HasBinding(MappingKeyName(key));
    }

    void LoadDirectionBindings(string content, Dictionary<string, Point> imported)
    {
        directionBindings = (Keys[])DefaultDirections.Clone();
        var match = Regex.Match(content, @"(?im)^\[JoystickKeys\][ \t]*\r?\nDirections=([^\r\n]+)");
        if (!match.Success) return;
        var names = match.Groups[1].Value.Split(',');
        var keys = Array.ConvertAll(names, name => ParseKeyboardName(name.Trim()));
        if (keys.Length != directionBindings.Length || new HashSet<Keys>(keys).Count != keys.Length) return;
        foreach (Keys key in keys)
        {
            if (!IsBindableHotkey(key) || key == pointerKey || key == viewKey) return;
            foreach (string id in imported.Keys)
                if (StringComparer.OrdinalIgnoreCase.Equals(PhysicalKeyName(id), MappingKeyName(key))) return;
        }
        directionBindings = keys;
    }

    bool HasBindingConflict(string name, string originalId, bool exclusive)
    {
        List<string> ids;
        if (!bindingsByKey.TryGetValue(name, out ids)) return false;
        foreach (string id in ids)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(id, originalId)) continue;
            if (exclusive || pointerActions.ContainsKey(id)) return true;
        }
        return false;
    }

    string AllocateBindingId(string name)
    {
        if (!mapping.ContainsKey(name)) return name;
        var occupied = new HashSet<int>();
        foreach (string id in mapping.Keys) occupied.Add(DuplicateChannel(id));
        for (int channel = AdditionalChannelBase; channel < ScrollChannelBase; channel++)
            if (!occupied.Contains(channel)) return name + "#" + channel.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    Point NewBindingPosition()
    {
        var area = PreviewBounds();
        var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        if (MarkerAt(center, area) < 0 && !InViewCircle(center, area) && !InJoystick(center, area)) return new Point(16384, 16384);
        for (int radius = 42; radius <= 210; radius += 42)
        {
            for (int direction = 0; direction < 8; direction++)
            {
                double angle = direction * Math.PI / 4;
                var point = new Point(center.X + (int)(radius * Math.Cos(angle)), center.Y + (int)(radius * Math.Sin(angle)));
                if (area.Contains(point) && MarkerAt(point, area) < 0 && !InViewCircle(point, area) && !InJoystick(point, area))
                    return HidPosition(point, area);
            }
        }
        return new Point(16384, 16384);
    }

    static bool ReadCanvasTool(string text, string name, bool legacyDefault)
    {
        var settings = Regex.Match(text, @"(?im)^\[CanvasTools\][ \t]*\r?\n([^\[]*)");
        var value = Regex.Match(settings.Groups[1].Value, @"(?im)^" + name + @"=([01])[ \t]*\r?$");
        return value.Success ? value.Groups[1].Value == "1" : legacyDefault;
    }

    void RefreshCanvasToolButtons()
    {
        if (addJoystickButton == null || addViewButton == null) return;
        addViewButton.Visible = !viewPresent;
        addJoystickButton.Visible = !joystickPresent;
        addJoystickButton.Left = preview.Width - (viewPresent ? AddViewRightOffset : AddJoystickRightOffset);
    }

    void AddJoystick()
    {
        if (Array.Exists(directionBindings, key => !DirectionKeyAllowed(key, Keys.None)))
        {
            status.Text = "轮盘方向键已用于其他功能，请先调整冲突键位。";
            return;
        }
        if (!RequireScreenSize()) return;
        ResetJoystickPreview();
        if (joystickSwitchKey == pointerKey || joystickSwitchKey == viewKey ||
            HasBinding(MappingKeyName(joystickSwitchKey)) || DirectionKey(joystickSwitchKey))
            joystickSwitchKey = Keys.None;
        joystickEnabled = joystickPresent = true;
        UpdateCanvasTools("已添加轮盘。");
    }

    void UpdateCanvasTools(string message)
    {
        HideMarkerEditor();
        RefreshCanvasToolButtons();
        RefreshInputHotkeys();
        SyncViewTransmission();
        PublishTouchCompatibility();
        preview.Invalidate();
        QueueProfileSave();
        status.Text = message;
    }
}
