namespace Autoshitposter.Domain;

public class Post
{
    public Guid      Id          { get; set; } = Guid.NewGuid();
    public string    FileId      { get; set; } = null!;
    public MediaType MediaType   { get; set; } = MediaType.Photo;
    public string?   Caption     { get; set; }
    public PostStatus Status     { get; set; } = PostStatus.Queued;
    public DateTime  ScheduledAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime  CreatedAt   { get; set; } = DateTime.UtcNow;
}

public enum PostStatus { Queued, Published, Failed }

public enum MediaType
{
    Photo     = 0,  // по умолчанию (обратная совместимость)
    Video     = 1,
    Animation = 2,  // GIF
    Sticker   = 3,
    VideoNote = 4,  // кружок
}
