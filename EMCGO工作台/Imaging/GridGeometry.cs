using System.Text.Json.Serialization;

namespace Emcgo.Imaging;

public sealed class GridGeometry : IEquatable<GridGeometry>
{
    [JsonConstructor]
    public GridGeometry(IReadOnlyList<double> columnEdges, IReadOnlyList<double> rowEdges)
    {
        ColumnEdges = CopyEdges(columnEdges, nameof(columnEdges));
        RowEdges = CopyEdges(rowEdges, nameof(rowEdges));
    }

    public IReadOnlyList<double> ColumnEdges { get; }
    public IReadOnlyList<double> RowEdges { get; }
    [JsonIgnore] public int Columns => ColumnEdges.Count - 1;
    [JsonIgnore] public int Rows => RowEdges.Count - 1;

    private static IReadOnlyList<double> CopyEdges(IReadOnlyList<double> edges, string name)
    {
        ArgumentNullException.ThrowIfNull(edges, name);
        if (edges.Count is < 2 or > 257)
            throw new ArgumentException("A grid axis must contain between 1 and 256 cells.", name);
        var copy = new double[edges.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            double value = edges[i];
            if (!double.IsFinite(value) || value is < -8192 or > 16384 ||
                (i > 0 && value <= copy[i - 1]))
                throw new ArgumentException("Grid edges must be finite, strictly increasing, and between -8192 and 16384.", name);
            copy[i] = value;
        }
        return Array.AsReadOnly(copy);
    }

    public bool Equals(GridGeometry? other) => ReferenceEquals(this, other) || other is not null &&
        ColumnEdges.SequenceEqual(other.ColumnEdges) && RowEdges.SequenceEqual(other.RowEdges);

    public override bool Equals(object? obj) => obj is GridGeometry other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Columns);
        hash.Add(Rows);
        foreach (double value in ColumnEdges) hash.Add(value);
        foreach (double value in RowEdges) hash.Add(value);
        return hash.ToHashCode();
    }
}

public enum TextureFitMode
{
    PreservePixels,
    FitCanvas
}
