namespace AskShot.Client.Services;

/// <summary>
/// Maps coordinates from the rendered selector surface to screenshot pixels.
/// Using the actual rendered extent avoids assuming one fixed DPI scale for
/// the entire virtual desktop.
/// </summary>
public static class DpiCoordinateMapper
{
    public static int Map(double renderedCoordinate, double renderedExtent, int pixelExtent)
    {
        if (renderedExtent <= 0)
            throw new ArgumentOutOfRangeException(nameof(renderedExtent));
        if (pixelExtent <= 0)
            throw new ArgumentOutOfRangeException(nameof(pixelExtent));

        return (int)Math.Round(renderedCoordinate * pixelExtent / renderedExtent);
    }
}
