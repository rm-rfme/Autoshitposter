using System.Text.Json.Serialization;

namespace Autoshitposter.Domain;

// Минимальные POCO для входящего webhook-JSON Telegram.
// Маппим только те поля, которые реально используем.

public record WebhookUpdate(
    [property: JsonPropertyName("message")]        WebhookMessage?       Message,
    [property: JsonPropertyName("callback_query")] WebhookCallbackQuery? CallbackQuery);

public record WebhookMessage(
    [property: JsonPropertyName("message_id")] int                  MessageId,
    [property: JsonPropertyName("from")]       WebhookUser?          From,
    [property: JsonPropertyName("chat")]       WebhookChat           Chat,
    // Медиа-типы — присутствует ровно один (или ни одного, если просто текст)
    [property: JsonPropertyName("photo")]      WebhookPhotoSize[]?   Photo,
    [property: JsonPropertyName("video")]      WebhookFile?          Video,
    [property: JsonPropertyName("animation")]  WebhookFile?          Animation,   // GIF
    [property: JsonPropertyName("sticker")]    WebhookFile?          Sticker,
    [property: JsonPropertyName("video_note")] WebhookFile?          VideoNote,   // кружок
    // Текстовые поля
    [property: JsonPropertyName("caption")]    string?               Caption,
    [property: JsonPropertyName("text")]       string?               Text);

public record WebhookCallbackQuery(
    [property: JsonPropertyName("id")]      string          Id,
    [property: JsonPropertyName("from")]    WebhookUser     From,
    [property: JsonPropertyName("message")] WebhookMessage? Message,
    [property: JsonPropertyName("data")]    string?         Data);

public record WebhookUser(
    [property: JsonPropertyName("id")] long Id);

public record WebhookChat(
    [property: JsonPropertyName("id")] long Id);

public record WebhookPhotoSize(
    [property: JsonPropertyName("file_id")]   string FileId,
    [property: JsonPropertyName("file_size")] int?   FileSize);

/// <summary>Универсальный контейнер для любого медиа-файла — нам нужен только file_id.</summary>
public record WebhookFile(
    [property: JsonPropertyName("file_id")] string FileId);
