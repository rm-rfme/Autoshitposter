using System.Text.Json.Serialization;

namespace Autoshitposter.Domain;

// Minimal POCOs for incoming Telegram webhook JSON.
// Only fields we actually use are mapped.

public record WebhookUpdate(
    [property: JsonPropertyName("message")]          WebhookMessage?          Message,
    [property: JsonPropertyName("callback_query")]   WebhookCallbackQuery?    CallbackQuery,
    [property: JsonPropertyName("my_chat_member")]   WebhookChatMemberUpdated? MyChatMember);

public record WebhookMessage(
    [property: JsonPropertyName("message_id")]      int                   MessageId,
    [property: JsonPropertyName("from")]            WebhookUser?          From,
    [property: JsonPropertyName("chat")]            WebhookChat           Chat,
    // Media types — exactly one present (or none for plain text)
    [property: JsonPropertyName("photo")]           WebhookPhotoSize[]?   Photo,
    [property: JsonPropertyName("video")]           WebhookFile?          Video,
    [property: JsonPropertyName("animation")]       WebhookFile?          Animation,
    [property: JsonPropertyName("sticker")]         WebhookFile?          Sticker,
    [property: JsonPropertyName("video_note")]      WebhookFile?          VideoNote,
    // Text fields
    [property: JsonPropertyName("caption")]         string?               Caption,
    [property: JsonPropertyName("text")]            string?               Text,
    // Forward info (for reposts tracking)
    [property: JsonPropertyName("forward_origin")]  WebhookForwardOrigin? ForwardOrigin,
    [property: JsonPropertyName("forward_from_chat")] WebhookChat?        ForwardFromChat);

public record WebhookCallbackQuery(
    [property: JsonPropertyName("id")]      string          Id,
    [property: JsonPropertyName("from")]    WebhookUser     From,
    [property: JsonPropertyName("message")] WebhookMessage? Message,
    [property: JsonPropertyName("data")]    string?         Data);

public record WebhookUser(
    [property: JsonPropertyName("id")]         long    Id,
    [property: JsonPropertyName("username")]   string? Username,
    [property: JsonPropertyName("first_name")] string? FirstName);

public record WebhookChat(
    [property: JsonPropertyName("id")]    long    Id,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("username")] string? Username);

public record WebhookPhotoSize(
    [property: JsonPropertyName("file_id")]   string FileId,
    [property: JsonPropertyName("file_size")] int?   FileSize);

/// <summary>Universal container for any media file — we only need file_id.</summary>
public record WebhookFile(
    [property: JsonPropertyName("file_id")] string FileId);

/// <summary>Forward origin — channel or user. We read type + chat for channel reposts.</summary>
public record WebhookForwardOrigin(
    [property: JsonPropertyName("type")] string  Type,  // "channel", "user", "hidden_user", "chat"
    [property: JsonPropertyName("chat")] WebhookChat? Chat,
    [property: JsonPropertyName("date")] long    Date);

/// <summary>Fired when the bot's own status changes in a chat (e.g., added as admin to a channel).</summary>
public record WebhookChatMemberUpdated(
    [property: JsonPropertyName("chat")]        WebhookChat       Chat,
    [property: JsonPropertyName("from")]        WebhookUser       From,
    [property: JsonPropertyName("new_chat_member")] WebhookChatMember NewChatMember);

public record WebhookChatMember(
    [property: JsonPropertyName("status")] string Status,   // "administrator", "member", "kicked", etc.
    [property: JsonPropertyName("user")]   WebhookUser User);
