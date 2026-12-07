using System.Text.Json.Serialization;

namespace Emcgo.Generation;

public sealed class ApiSettings
{
    public const string DefaultPromptTemplate = """
        Create one hand-crafted Minecraft inventory item sprite of {item_name} on a transparent background.
        Create the artwork directly on an exact {grid_size} by {grid_size} logical-pixel canvas. Do not draw on a finer grid and shrink it afterward.
        Use the largest centered square inside the image as the sprite area.
        The source image is enlarged from this grid using nearest-neighbor scaling. Each logical cell is exactly {cell_size} source pixels wide and tall.
        Every shape, color boundary, and transparency boundary must snap to the same {grid_size} by {grid_size} grid. Never place detail smaller than one logical cell.
        Each logical pixel is one solid, uniform-color square. Do not add internal gradients, texture, antialiasing, or partial-cell edges.
        Use at most {palette_size} opaque colors across the entire sprite; transparency does not count toward this limit.
        Reuse exactly the same colors throughout the sprite. Do not introduce near-duplicate shades or color variation inside a cell.
        {style_rules}
        Center one complete, recognizable item with a small transparent margin and fully opaque or fully transparent cells.
        Use clear stepped edges and a consistent one-logical-pixel dark outline where it improves readability.
        No visible grid lines, text, labels, checkerboard, antialiasing, gradients, dithering, surface texture, speckles, blur, cast shadows, scenery, or extra objects.
        """;

    internal const string PreviousCurrentDefaultPromptTemplate = """
        Create one hand-crafted Minecraft inventory item sprite of {item_name} on a transparent background.
        Design the artwork at exactly {grid_size} by {grid_size} logical pixels, then enlarge it with nearest-neighbor scaling.
        Use the largest centered square inside the image as the sprite area.
        Logical cell side length: {cell_size}. Numeric lengths are measured in source pixels.
        Each logical pixel is one solid, uniform-color square. Align every color and alpha boundary to this grid.
        Use at most {palette_size} opaque colors across the entire sprite; transparency does not count toward this limit.
        Reuse exactly the same colors throughout the sprite. Do not introduce near-duplicate shades or color variation inside a cell.
        {style_rules}
        Center one complete, recognizable item with a small transparent margin and fully opaque or fully transparent cells.
        Use clear stepped edges and a consistent one-logical-pixel dark outline where it improves readability.
        No visible grid lines, text, labels, checkerboard, antialiasing, gradients, dithering, surface texture, speckles, blur, cast shadows, scenery, or extra objects.
        """;

    internal const string PreviousDefaultPromptTemplate = """
        Create one Minecraft inventory item sprite of {item_name} on a transparent background.
        The artwork must use exactly a {grid_size} by {grid_size} pixel grid.
        Use the largest centered square inside the image as the sprite area.
        Logical cell side length: {cell_size}. Numeric lengths are measured in source pixels.
        Each logical pixel is one solid, uniform-color square.
        Align every color and alpha boundary to this grid. Use only fully opaque or fully transparent cells.
        Center one complete item with a clear silhouette and a small transparent margin.
        Use a compact Minecraft-style palette, crisp stepped edges, and simple readable shading.
        Render the grid-aligned sprite as a large nearest-neighbor enlargement.
        No visible grid lines, text, labels, checkerboard, antialiasing, gradients, blur, shadows, scenery, or extra objects.
        """;

    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    [JsonIgnore]
    public string ApiKey { get; set; } = "";

    public string Model { get; set; } = "gpt-image-2.5-sunburst";
    public int TimeoutSeconds { get; set; } = 180;
    public int Count { get; set; } = 1;
    public string Size { get; set; } = "1024x1024";
    public string Quality { get; set; } = "high";
    public string Background { get; set; } = "transparent";
    public string OutputFormat { get; set; } = "png";
    public int OutputCompression { get; set; } = 100;
    public string Moderation { get; set; } = "auto";
    public bool Stream { get; set; }
    public int PartialImages { get; set; }
    public string SafetyIdentifier { get; set; } = "";
    public string PromptTemplate { get; set; } = DefaultPromptTemplate;

    public ApiSettings Clone() => (ApiSettings)MemberwiseClone();
}
