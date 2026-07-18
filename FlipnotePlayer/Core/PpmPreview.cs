namespace FlipnotePlayer.Core;

public sealed record PpmPreview(
    byte[] FirstFrameBgra,
    string AuthorName,
    DateTimeOffset LastModified);
