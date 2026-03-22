namespace Autoshitposter.Domain;

public class Post
{
    public Guid      Id                 { get; set; } = Guid.NewGuid();
    public string    FileId             { get; set; } = null!;
    public MediaType MediaType          { get; set; } = MediaType.Photo;
    public string?   Caption            { get; set; }
    public PostStatus Status            { get; set; } = PostStatus.Queued;
    public DateTime  ScheduledAt        { get; set; }
    public DateTime? PublishedAt        { get; set; }
    public DateTime  CreatedAt          { get; set; } = DateTime.UtcNow;

    /// <summary>Channel this post belongs to. Nullable for legacy posts.</summary>
    public int?      ManagedChannelId   { get; set; }

    /// <summary>Source channel ID when post was forwarded (for reposts tracking).</summary>
    public string?   SourceChannelId    { get; set; }

    /// <summary>Source channel display name.</summary>
    public string?   SourceChannelTitle { get; set; }

    /// <summary>When true, the channel footer is NOT appended to this post.</summary>
    public bool      SkipFooter         { get; set; } = false;

    // Navigation
    public ManagedChannel? Channel { get; set; }
}

public enum PostStatus { Queued, Published, Failed }

public enum MediaType
{
    Photo     = 0,  // default (backward compatibility)
    Video     = 1,
    Animation = 2,  // GIF
    Sticker   = 3,
    VideoNote = 4,  // video circle
}
