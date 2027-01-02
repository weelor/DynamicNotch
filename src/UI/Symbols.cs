namespace DynamicNotch;

// 24-unit stroke icons used in both the panel and preferences.
internal static class Symbols
{
    static readonly Dictionary<string, string> paths = new()
    {
        ["languages"] = "M2,5 H15 M8.5,2 V5 M13,5 C12,10 8,15 3,17 M5,9 Q7,13 11,15 M12,22 L17,9 L22,22 M14,18 H20",
        ["scan"] = "M3,8 V5 Q3,3 5,3 H8 M16,3 H19 Q21,3 21,5 V8 M21,16 V19 Q21,21 19,21 H16 M8,21 H5 Q3,21 3,19 V16 M7,8 H17 M7,12 H17 M7,16 H13",
        ["shield"] = "M12,2 Q16,5 21,5 V11 Q21,18 12,22 Q3,18 3,11 V5 Q8,5 12,2 Z",
        ["swap"] = "M3,8 H21 L16,3 M21,16 H3 L8,21",
        ["edit"] = "M4,15 L16,3 Q17,2 18,3 L21,6 Q22,7 21,8 L9,20 L3,21 Z M14,5 L19,10",
        ["copy"] = "M10,8 H19 Q21,8 21,10 V19 Q21,21 19,21 H10 Q8,21 8,19 V10 Q8,8 10,8 Z M4,15 Q3,15 3,13 V5 Q3,3 5,3 H13 Q15,3 15,5",
        ["clipboard"] = "M8,5 H6 Q4,5 4,7 V19 Q4,22 7,22 H17 Q20,22 20,19 V7 Q20,5 18,5 H16 M8,6 V4 Q8,2 10,2 H14 Q16,2 16,4 V6 Z M8,11 H16 M8,15 H14",
        ["link"] = "M10,8 L14,4 A4.3,4.3 0 0 1 20,10 L16,14 M8,10 L4,14 A4.3,4.3 0 0 0 10,20 L14,16 M8,16 L16,8",
        ["code"] = "M7,6 L1,12 L7,18 M17,6 L23,12 L17,18 M14,3 L10,21",
        ["image"] = "M5,3 H19 Q22,3 22,6 V18 Q22,21 19,21 H5 Q2,21 2,18 V6 Q2,3 5,3 M2,17 L9,10 L15,16 L18,13 L22,17 M17,8 A1,1 0 1 1 16.9,8",
        ["color"] = "M12,2 Q4,11 4,15 A8,7 0 0 0 20,15 Q20,11 12,2 Z M8,15 Q8,18 11,18",
        ["check"] = "M4,12 L10,18 L21,6",
        ["heart"] = "M12,21 C9,18 2,13.4 2,8.5 C2,2.4 9,1.3 12,6 C15,1.3 22,2.4 22,8.5 C22,13.4 15,18 12,21 Z",
        ["songlist"] = "M3,5 H21 M3,11 H12 M3,17 H9 M18,17 V10 L22,11 M18,17 A3,2.5 0 1 1 12,17 A3,2.5 0 1 1 18,17",
        ["music"] = "M9,17 V5 L21,2.5 V15 M9,8 L21,5.5 M9,17 A3.5,3 0 1 1 8.99,16.9 M21,15 A3.5,3 0 1 1 20.99,14.9",
        ["clock"] = "M22,12 A10,10 0 1 1 21.99,11.9 M12,6 V12 L16,14.5",
        ["alarm"] = "M20.5,13 A8.5,8.5 0 1 1 20.49,12.9 M12,8 V13 L15,15 M2,6 L6,2 M18,2 L22,6 M6,20 L4,22 M18,20 L20,22",
        ["timer"] = "M20.5,13.5 A8.5,8.5 0 1 1 20.49,13.4 M9,1.5 H15 M12,1.5 V4.5 M12,13.5 L15.5,9 M18.5,7 L21,4.5",
        ["stats"] = "M3,20 V14 M9,20 V4 M15,20 V10 M21,20 V6",
        ["folder"] = "M2,8 V6 Q2,4 4,4 H9 L12,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M2,10 H22",
        ["file"] = "M5,4 Q5,2 7,2 H14 L20,8 V20 Q20,22 18,22 H7 Q5,22 5,20 Z M14,2 V8 H20 M9,13 H16 M9,17 H14",
        ["pin"] = "M8,3 H16 M9,3 L8,11 L5,14 V15 H19 V14 L16,11 L15,3 M12,15 V22",
        ["settings"] = "M4,6 H7 M11,6 H20 M4,12 H14 M18,12 H20 M4,18 H8 M12,18 H20 M11,6 A2,2 0 1 1 10.99,5.95 M18,12 A2,2 0 1 1 17.99,11.95 M12,18 A2,2 0 1 1 11.99,17.95",
        ["play"] = "M7,4 Q7,2 9,3 L21,11 Q22.5,12 21,13 L9,21 Q7,22 7,20 Z",
        ["pause"] = "M5,4 Q5,3 6,3 H9 Q10,3 10,4 V20 Q10,21 9,21 H6 Q5,21 5,20 Z M14,4 Q14,3 15,3 H18 Q19,3 19,4 V20 Q19,21 18,21 H15 Q14,21 14,20 Z",
        ["next"] = "M2,5 Q2,3 4,4 L12,10 V5 Q12,3 14,4 L23,11 Q24,12 23,13 L14,20 Q12,21 12,19 V14 L4,20 Q2,21 2,19Z",
        ["prev"] = "M22,5 Q22,3 20,4 L12,10 V5 Q12,3 10,4 L1,11 Q0,12 1,13 L10,20 Q12,21 12,19 V14 L20,20 Q22,21 22,19Z",
        ["volume"] = "M2,9 H6 L11,4 V20 L6,15 H2 Z M15,8.5 Q18,12 15,15.5 M18,5 Q24,12 18,19",
        ["mute"] = "M2,9 H6 L11,4 V20 L6,15 H2 Z M16,9 L22,15 M16,15 L22,9",
        ["mic"] = "M9,5 A3,3 0 0 1 15,5 V11 A3,3 0 0 1 9,11 Z M5,10 V11 A7,7 0 0 0 19,11 V10 M12,18 V22 M8,22 H16",
        ["micoff"] = "M10,3 Q15,0 15,6 V10 M9,7 V11 Q9,14 13,14 M5,10 Q5,20 16,17 M19,10 V14 M12,18 V22 M8,22 H16 M2,2 L22,22",
        ["sun"] = "M17,12 A5,5 0 1 1 16.99,11.9 M12,1 V3 M12,21 V23 M1,12 H3 M21,12 H23 M4,4 L5.5,5.5 M18.5,18.5 L20,20 M4,20 L5.5,18.5 M18.5,5.5 L20,4",
        ["battery"] = "M4,6 H17 Q19,6 19,8 V16 Q19,18 17,18 H4 Q2,18 2,16 V8 Q2,6 4,6 Z M22,10 V14 M6,10 V14 M10,10 V14 M14,10 V14",
        ["bolt"] = "M14,1 L4,14 H11 L10,23 L20,10 H13 Z",
        ["bluetooth"] = "M5,6 L18,17 L12,22 V2 L18,7 L5,18",
        ["usb"] = "M12,21 V2 M9,5 L12,2 L15,5 M5,9 V13 L12,17 M19,8 V11 L12,15 M4,9 H6 M18,7 H20 V9 H18 Z M13,21 A1,1 0 1 1 12.99,20.9",
        ["headphones"] = "M3,15 V11 A9,9 0 0 1 21,11 V15 M3,13 H6 Q8,13 8,15 V19 Q8,21 6,21 H5 Q3,21 3,18 Z M21,13 H18 Q16,13 16,15 V19 Q16,21 18,21 H19 Q21,21 21,18 Z",
        ["bell"] = "M5,10 A7,7 0 0 1 19,10 Q19,15 21,17 V18 H3 V17 Q5,15 5,10 M10,21 Q12,23 14,21",
        ["x"] = "M6,6 L18,18 M18,6 L6,18",
        ["reset"] = "M4,10 A8.5,8.5 0 1 1 5,17 M4,4 V10 H10",
        ["plus"] = "M5,12 H19 M12,5 V19",
        ["minus"] = "M5,12 H19",
        ["display"] = "M4,4 H20 Q22,4 22,6 V16 Q22,18 20,18 H4 Q2,18 2,16 V6 Q2,4 4,4Z M8,21 H16",
        ["island"] = "M7,7 H17 A5,5 0 1 1 17,17 H7 A5,5 0 1 1 7,7Z M9,12 H10",
        ["motion"] = "M2,12 C6,-6 9,30 13,12 S18,18 22,10",
        ["widgets"] = "M3,3 H10 V10 H3Z M14,3 H21 V10 H14Z M3,14 H10 V21 H3Z M14,14 H21 V21 H14Z",
        ["keys"] = "M8.5,8.5 H5.5 A3,3 0 1 1 8.5,5.5 V18.5 A3,3 0 1 1 5.5,15.5 H18.5 A3,3 0 1 1 15.5,18.5 V5.5 A3,3 0 1 1 18.5,8.5 Z",
        ["left"] = "M15,5 L8,12 L15,19",
        ["right"] = "M9,5 L16,12 L9,19",
        ["chevron"] = "M6,9 L12,15 L18,9",
        ["dots"] = "M4,12 H5 M11.5,12 H12.5 M19,12 H20",
    };
    static readonly Dictionary<string, Geometry> cache = [];
    public static Geometry Shape(string key)
    {
        if (!cache.TryGetValue(key, out var g))
        {
            g = Geometry.Parse(paths[key]); g.Freeze(); cache[key] = g;
        }
        return g;
    }
    public static Pen Line(Brush brush, double thickness = 1.85) => new(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
    public static void Draw(DrawingContext dc, string key, double x, double y, double size, Brush ink)
    {
        var scale = size / 24;
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x - size * .5, y - size * .5));
        bool fill = key is "play" or "pause" or "prev" or "next" or "bolt" or "heartFill";
        if (key == "heartFill") key = "heart";
        dc.DrawGeometry(fill ? ink : null, fill ? null : Line(ink, key is "stats" or "dots" ? 2.9 : 1.9), Shape(key));
        dc.Pop();
    }
}

internal sealed class Spring
{
    double speed;
    public double Value;
    public void Reset(double value) { Value = value; speed = 0; }
    public bool Advance(double target, double dt, double bounce)
    {
        // Semi-implicit integration with bounded steps keeps damping stable across refresh rates.
        while (dt > 0)
        {
            double step = Math.Min(dt, 1d / 240);
            speed += ((target - Value) * 560 - speed * (50 - 24 * bounce)) * step;
            Value += speed * step; dt -= step;
        }
        if (Math.Abs(target - Value) > .045 || Math.Abs(speed) > .45) return true;
        Reset(target); return false;
    }
}
