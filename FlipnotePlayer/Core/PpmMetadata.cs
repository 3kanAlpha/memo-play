namespace FlipnotePlayer.Core;

public sealed record PpmAuthor(string Name, string Id, string? Filename);

public sealed record PpmMetadata(
    bool IsLocked,
    bool IsLooped,
    bool IsSpinoff,
    int ThumbnailFrameIndex,
    DateTimeOffset LastModified,
    PpmAuthor RootAuthor,
    PpmAuthor ParentAuthor,
    PpmAuthor CurrentAuthor);
