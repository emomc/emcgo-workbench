using System;

namespace Emcgo.Controls;

public sealed class PixelHoverEventArgs : EventArgs
{
    public PixelHoverEventArgs(int x, int y, byte r, byte g, byte b, byte a, bool isInside)
    {
        X = x;
        Y = y;
        R = r;
        G = g;
        B = b;
        A = a;
        IsInside = isInside;
    }

    public int X { get; }
    public int Y { get; }
    public byte R { get; }
    public byte G { get; }
    public byte B { get; }
    public byte A { get; }
    public bool IsInside { get; }

    internal static PixelHoverEventArgs Outside { get; } = new(-1, -1, 0, 0, 0, 0, false);
}
