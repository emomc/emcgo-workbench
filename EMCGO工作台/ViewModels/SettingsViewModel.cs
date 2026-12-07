using Emcgo.Generation;
using Emcgo.Infrastructure;

namespace Emcgo.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly ApiSettings data;
    public event EventHandler? Edited;
    public SettingsViewModel(ApiSettings data) => this.data = data;
    public ApiSettings Snapshot() => data.Clone();

    private void Changed(string name)
    {
        Raise(name);
        Edited?.Invoke(this, EventArgs.Empty);
    }

    public string BaseUrl { get => data.BaseUrl; set { data.BaseUrl = value; Changed(nameof(BaseUrl)); } }
    public string ApiKey { get => data.ApiKey; set { data.ApiKey = value; Changed(nameof(ApiKey)); } }
    public string Model { get => data.Model; set { data.Model = value; Changed(nameof(Model)); } }
    public int TimeoutSeconds { get => data.TimeoutSeconds; set { data.TimeoutSeconds = value; Changed(nameof(TimeoutSeconds)); } }
    public int Count { get => data.Count; set { data.Count = value; Changed(nameof(Count)); } }
    public string Size { get => data.Size; set { data.Size = value; Changed(nameof(Size)); } }
    public string Quality { get => data.Quality; set { data.Quality = value; Changed(nameof(Quality)); } }
    public string Background { get => data.Background; set { data.Background = value; Changed(nameof(Background)); } }
    public string OutputFormat
    {
        get => data.OutputFormat;
        set { data.OutputFormat = value; Changed(nameof(OutputFormat)); Raise(nameof(CanSetCompression)); }
    }
    public int OutputCompression { get => data.OutputCompression; set { data.OutputCompression = value; Changed(nameof(OutputCompression)); } }
    public string Moderation { get => data.Moderation; set { data.Moderation = value; Changed(nameof(Moderation)); } }
    public bool Stream
    {
        get => data.Stream;
        set { data.Stream = value; Changed(nameof(Stream)); }
    }
    public int PartialImages { get => data.PartialImages; set { data.PartialImages = value; Changed(nameof(PartialImages)); } }
    public string SafetyIdentifier { get => data.SafetyIdentifier; set { data.SafetyIdentifier = value; Changed(nameof(SafetyIdentifier)); } }
    public string PromptTemplate { get => data.PromptTemplate; set { data.PromptTemplate = value; Changed(nameof(PromptTemplate)); } }
    public bool CanSetCompression => OutputFormat is "jpeg" or "webp";

    public string[] Sizes { get; } = ["1024x1024", "1536x1024", "1024x1536", "auto"];
    public string[] Qualities { get; } = ["auto", "low", "medium", "high", "xhigh", "max"];
    public string[] Backgrounds { get; } = ["transparent", "opaque", "auto"];
    public string[] Formats { get; } = ["png", "jpeg", "webp"];
    public string[] Moderations { get; } = ["auto", "low"];
    public int[] PreviewCounts { get; } = [0, 1, 2, 3];
}
