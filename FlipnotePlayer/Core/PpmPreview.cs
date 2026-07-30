namespace FlipnotePlayer.Core;

public sealed record PpmPreview(
    byte[] ThumbnailBgra,
    string AuthorName,
    DateTimeOffset LastModified);
