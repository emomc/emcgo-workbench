namespace Emcgo.Generation;

public sealed record GenerationResult(IReadOnlyList<byte[]> Images, string? UsageJson, string? Warning = null);

public sealed record GenerationProgress(string Message, byte[]? PreviewImage = null);

public sealed class GenerationException(string message) : Exception(message);
