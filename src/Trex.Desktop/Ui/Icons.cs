using Avalonia.Controls;
using Avalonia.Media;

namespace Trex.Desktop.Ui;

/// <summary>
/// T-Rex's own line icons, drawn from simple geometry on a 24x24 grid (no
/// third-party icon set). Rendered as outlines through <see cref="Icon"/>.
/// </summary>
public static class Icons
{
    public const string Globe = "M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 M3,12 L21,12 M12,3 C8.5,7 8.5,17 12,21 M12,3 C15.5,7 15.5,17 12,21";
    public const string Terminal = "M3,5 L21,5 L21,19 L3,19 Z M7,9 L10,12 L7,15 M12,15 L16,15";
    public const string Eye = "M2,12 C5,6.5 19,6.5 22,12 C19,17.5 5,17.5 2,12 Z M12,9.5 A2.5,2.5 0 1,0 12,14.5 A2.5,2.5 0 1,0 12,9.5";
    public const string File = "M6,3 L14,3 L19,8 L19,21 L6,21 Z M14,3 L14,8 L19,8";
    public const string Pulse = "M3,12 L7,12 L10,5 L14,19 L17,12 L21,12";
    public const string Diff = "M5,8 L11,8 M8,5 L8,11 M13,16 L19,16 M5,19 L19,5";
    public const string Expand = "M14,4 L20,4 L20,10 M10,20 L4,20 L4,14 M20,4 L13,11 M4,20 L11,13";
    public const string Home = "M4,11 L12,4 L20,11 M6,9.5 L6,20 L18,20 L18,9.5 M10,20 L10,14 L14,14 L14,20";
    public const string Room = "M4,5 L16,5 L16,13 L9,13 L5,16.5 L5,13 L4,13 Z M18,9 L20,9 L20,17 L19,17 L19,20 L15.5,17 L10,17 L10,15";
    public const string Folder = "M3,6 L9,6 L11,8 L21,8 L21,19 L3,19 Z";
    public const string Agent = "M7,8 L17,8 L17,18 L7,18 Z M12,8 L12,5 M12,4.5 L12,4.6 M10,12 L10,12.2 M14,12 L14,12.2 M10,15 L14,15 M4,12 L7,12 M17,12 L20,12";
    public const string Skills = "M4,9 L9,9 L9,7 A2,2 0 1 1 13,7 L13,9 L18,9 L18,13 L20,13 A2,2 0 1 1 20,17 L18,17 L18,20 L4,20 Z";
    public const string History = "M4,12 A8,8 0 1 0 6.5,6.2 M4,4 L4,8 L8,8 M12,8 L12,12 L15,14";
    public const string Settings = "M4,7 L20,7 M4,12 L20,12 M4,17 L20,17 M9,5 L9,9 M15,10 L15,14 M7,15 L7,19";
    public const string Search = "M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.5,15.5 L20,20";
    public const string Send = "M4,12 L20,5 L15,20 L11.5,13 Z M11.5,13 L20,5";
    public const string Stop = "M7,7 L17,7 L17,17 L7,17 Z";
    public const string Pause = "M8,6 L8,18 M16,6 L16,18";
    public const string Play = "M8,5 L19,12 L8,19 Z";
    public const string Star = "M12,3.5 L14.6,9.2 L20.8,9.8 L16.1,14 L17.5,20.1 L12,16.9 L6.5,20.1 L7.9,14 L3.2,9.8 L9.4,9.2 Z";
    public const string Check = "M5,12.5 L10,17 L19,7";
    public const string Close = "M6,6 L18,18 M18,6 L6,18";
    public const string Alert = "M12,4 L21,19 L3,19 Z M12,10 L12,14 M12,16.5 L12,16.6";
    public const string Info = "M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z M12,11 L12,16 M12,8 L12,8.1";
    public const string Plus = "M12,5 L12,19 M5,12 L19,12";
    public const string Copy = "M9,9 L19,9 L19,19 L9,19 Z M5,15 L5,5 L15,5";
    public const string External = "M14,5 L19,5 L19,10 M19,5 L11,13 M17,14 L17,19 L5,19 L5,7 L10,7";
    public const string Refresh = "M19,7 A8,8 0 1 0 20,12 M19,3 L19,7 L15,7";
    public const string Moon = "M19,14.5 A7.5,7.5 0 1 1 9.5,5 A6,6 0 0 0 19,14.5 Z";
    public const string Sun = "M12,8 A4,4 0 1 1 11.99,8 Z M12,2.5 L12,4.5 M12,19.5 L12,21.5 M2.5,12 L4.5,12 M19.5,12 L21.5,12 M5.3,5.3 L6.7,6.7 M17.3,17.3 L18.7,18.7 M5.3,18.7 L6.7,17.3 M17.3,6.7 L18.7,5.3";
    public const string Graph = "M6,6 A2,2 0 1 1 5.99,6 Z M18,6 A2,2 0 1 1 17.99,6 Z M12,18 A2,2 0 1 1 11.99,18 Z M8,6 L16,6 M7,8 L11,16 M17,8 L13,16";
    public const string Chevron = "M9,6 L15,12 L9,18";
    public const string ChevronDown = "M6,9 L12,15 L18,9";
    public const string ChevronUp = "M6,15 L12,9 L18,15";
    public const string Lock = "M7,11 L17,11 L17,20 L7,20 Z M9,11 L9,8 A3,3 0 0 1 15,8 L15,11";
    public const string Cloud = "M7,18 A4,4 0 0 1 7,10 A5,5 0 0 1 16.5,8.5 A4.5,4.5 0 0 1 17,18 Z";
    public const string Computer = "M4,5 L20,5 L20,15 L4,15 Z M9,19 L15,19 M12,15 L12,19";
    public const string Tool = "M14.5,5.5 A4,4 0 0 0 19,11 L11,19 A2,2 0 0 1 8,16 L16,8 A4,4 0 0 0 14.5,5.5 Z";
    public const string Question = "M9.5,9 A2.5,2.5 0 1 1 13,11.3 L12,12.2 L12,14 M12,17 L12,17.1";
    public const string Download = "M12,4 L12,15 M7.5,10.5 L12,15 L16.5,10.5 M5,19 L19,19";
    public const string Trash = "M5,7 L19,7 M10,7 L10,4.5 L14,4.5 L14,7 M7,7 L8,20 L16,20 L17,7";
    public const string Undo = "M9,7 L4,11 L9,15 M4,11 L15,11 A5,5 0 0 1 15,21 L11,21";
    public const string Pencil = "M4,20 L4.8,16 L16,4.8 A1.6,1.6 0 0 1 19.2,8 L8,19.2 Z M14,7 L17,10";
    public const string UndoCircle = "M5,7 A8,8 0 1 1 4,12 M5,3 L5,7 L9,7";
    public const string Keyboard = "M3,7 L21,7 L21,17 L3,17 Z M7,14 L17,14 M7,10 L7,10.1 M11,10 L11,10.1 M15,10 L15,10.1";
    public const string Shield = "M12,3.5 L19,6.5 L19,12 A8,8 0 0 1 12,20.5 A8,8 0 0 1 5,12 L5,6.5 Z";
    public const string Plug = "M9,3 L9,8 M15,3 L15,8 M6,8 L18,8 L18,11 A6,6 0 0 1 6,11 Z M12,17 L12,21";
    public const string SidebarLeft = "M4,5 L20,5 L20,19 L4,19 Z M9.5,5 L9.5,19";
    public const string SidePanel = "M4,5 L20,5 L20,19 L4,19 Z M14.5,5 L14.5,19";
    public const string Team = "M9,5 A3,3 0 1 1 8.99,5 Z M3.5,19 A5.5,5 0 0 1 14.5,19 M16,6 A2.5,2.5 0 1 1 15.99,6 Z M16.5,11.5 A4.5,4.5 0 0 1 21,17";
    public const string Attach = "M16.5,8 L9.5,15 A2,2 0 0 1 6.7,12.2 L14,4.9 A3.5,3.5 0 0 1 19,9.9 L11.2,17.7 A5,5 0 0 1 4.1,10.6 L10.5,4.2";
    public const string Gear = "M10.5,5.0 L10.9,2.5 L13.1,2.5 L13.5,5.0 L15.9,5.9 L17.9,4.5 L19.5,6.1 L18.1,8.1 L19.0,10.5 L21.5,10.9 L21.5,13.1 L19.0,13.5 L18.1,15.9 L19.5,17.9 L17.9,19.5 L15.9,18.1 L13.5,19.0 L13.1,21.5 L10.9,21.5 L10.5,19.0 L8.1,18.1 L6.1,19.5 L4.5,17.9 L5.9,15.9 L5.0,13.5 L2.5,13.1 L2.5,10.9 L5.0,10.5 L5.9,8.1 L4.5,6.1 L6.1,4.5 L8.1,5.9 Z M12,9 A3,3 0 1 1 11.99,9 Z";
    public const string Brain = "M12,5 C12,3.8 10.9,3 9.8,3.3 C8.4,3.1 7.3,4.2 7.4,5.4 C5.8,5.6 5,7.2 5.6,8.6 C4.5,9.4 4.4,11.2 5.5,12 C4.8,13.4 5.6,15 7,15.3 C7,16.8 8.4,17.9 9.8,17.5 C10.5,18.5 12,18.4 12,17.2 L12,5 M9,9 C9.8,9 10.5,9.6 10.5,10.4 M9.5,13 C10.2,12.8 10.8,13.2 11,13.8 M12.0,5 C12.0,3.8 13.1,3 14.2,3.3 C15.6,3.1 16.7,4.2 16.6,5.4 C18.2,5.6 19.0,7.2 18.4,8.6 C19.5,9.4 19.6,11.2 18.5,12 C19.2,13.4 18.4,15 17.0,15.3 C17.0,16.8 15.6,17.9 14.2,17.5 C13.5,18.5 12.0,18.4 12.0,17.2 L12.0,5 M15,9 C14.2,9 13.5,9.6 13.5,10.4 M14.5,13 C13.8,12.8 13.2,13.2 13,13.8 M9,20.5 L15,20.5";
    public const string MemoryChip = "M7,7 L17,7 L17,17 L7,17 Z M10,7 L10,4 M14,7 L14,4 M10,17 L10,20 M14,17 L14,20 M7,10 L4,10 M7,14 L4,14 M17,10 L20,10 M17,14 L20,14 M10.5,10.5 L13.5,13.5 M10.5,13.5 L13.5,10.5";
    /// <summary>Voice chat (Spino).</summary>
    /// <summary>T-Rex's face in the mode switch: code.</summary>
    public const string Code = "M8,7 L3,12 L8,17 M16,7 L21,12 L16,17 M14,5 L10,19";
    /// <summary>Spino's face in the mode switch: a speech bubble with a voice in it.</summary>
    public const string Talk = "M4,5 L20,5 L20,16 L11,16 L6,20 L6,16 L4,16 Z M9,9 L9,12 M12,8 L12,13 M15,9 L15,12";
    public const string Person = "M12,4 A3.5,3.5 0 1,0 12,11 A3.5,3.5 0 1,0 12,4 M5,20 C5,15.5 19,15.5 19,20";
    public const string Calendar = "M4,6 L20,6 L20,20 L4,20 Z M4,10 L20,10 M8,4 L8,8 M16,4 L16,8";
    public const string Repeat = "M4,11 C4,7 7,5 11,5 L18,5 M15,2 L18,5 L15,8 M20,13 C20,17 17,19 13,19 L6,19 M9,16 L6,19 L9,22";
    public const string Wave = "M4,10 L4,14 M8,7 L8,17 M12,4 L12,20 M16,7 L16,17 M20,10 L20,14";
    public const string Mic = "M12,3 L12,3 A3,3 0 0 1 15,6 L15,12 A3,3 0 0 1 9,12 L9,6 A3,3 0 0 1 12,3 Z M6,11 A6,6 0 0 0 18,11 M12,17 L12,21 M9,21 L15,21";
    /// <summary>The microphone with a line through it: muted.</summary>
    public const string MicOff = Mic + " M4,3 L20,21";
    public const string Dot = "M12,9 A3,3 0 1 1 11.99,9 Z";

    /// <summary>An outline icon. Size in device-independent pixels; color follows the element's foreground unless given.</summary>
    public static Control Icon(string data, double size = 18, IBrush? brush = null, double stroke = 1.7)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data),
            StrokeThickness = stroke,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.None,
            Width = 24,
            Height = 24,
        };
        if (brush is not null) path.Stroke = brush;
        else path.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, path.GetResourceObservable("Text2Brush"));
        return new Viewbox { Width = size, Height = size, Child = path, IsHitTestVisible = false };
    }
}
