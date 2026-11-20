namespace VelcoTranslate.Core.Models;

public record SubtitleRegion(int X, int Y, int Width, int Height, double ScaleFactor = 1.0)
{
    public static SubtitleRegion Default => new(200, 800, 1520, 200, 1.0);
    
    public bool IsValid => Width > 20 && Height > 10;
}
