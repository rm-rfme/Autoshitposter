using System.Text.Json;
using Autoshitposter.Data;
using Autoshitposter.Domain;
using Autoshitposter.Options;
using Autoshitposter.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

var builder = WebApplication.CreateBuilder(args);

// ── Конфигурация ──────────────────────────────────────────────────────────────
builder.Services.Configure<BotOptions>(builder.Configuration.GetSection("Bot"));
builder.Services.Configure<ScheduleOptions>(builder.Configuration.GetSection("Schedule"));

// ── База данных ───────────────────────────────────────────────────────────────
builder.Services.AddDbContext<AppDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("ConnectionStrings:Default обязателен")));

// ── Telegram-клиент ───────────────────────────────────────────────────────────
var botToken = builder.Configuration["Bot:Token"]
    ?? throw new InvalidOperationException("Bot:Token обязателен");

builder.Services.AddSingleton<ITelegramBotClient>(
    _ => new TelegramBotClient(botToken));

// ── Сервисы приложения ────────────────────────────────────────────────────────
builder.Services.AddSingleton<PublisherState>();
builder.Services.AddSingleton<QueueBatchNotifier>();
builder.Services.AddScoped<ScheduleService>();
builder.Services.AddScoped<BotUpdateHandler>();
builder.Services.AddHostedService<PublisherService>();

// ─────────────────────────────────────────────────────────────────────────────
var app = builder.Build();

// ── Применяем миграции и засеиваем расписание при первом запуске ──────────────
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();

    // При первом старте создаём строку расписания из конфига.
    // В дальнейшем расписание редактируется напрямую в БД.
    if (!await db.ChannelSchedules.AnyAsync())
    {
        var schedOpts = app.Configuration.GetSection("Schedule").Get<ScheduleOptions>() ?? new();
        db.ChannelSchedules.Add(schedOpts.ToEntity());
        await db.SaveChangesAsync();
        app.Logger.LogInformation(
            "Расписание создано из конфига: режим={Mode}, шаг={Value}, TZ={Tz}",
            schedOpts.IntervalMode, schedOpts.IntervalValue, schedOpts.Timezone);
    }
}

// ── Регистрируем webhook и команды бота ───────────────────────────────────────
var botOpts = app.Configuration.GetSection("Bot").Get<BotOptions>()!;
if (!string.IsNullOrWhiteSpace(botOpts.WebhookUrl))
{
    var bot = app.Services.GetRequiredService<ITelegramBotClient>();

    // Регистрируем webhook с секретным токеном — Telegram будет добавлять его
    // в заголовок X-Telegram-Bot-Api-Secret-Token при каждом запросе.
    var webhookUrl = $"{botOpts.WebhookUrl.TrimEnd('/')}/webhook";
    await bot.SetWebhook(webhookUrl,
        secretToken:    botOpts.WebhookSecret,
        allowedUpdates: [UpdateType.Message, UpdateType.CallbackQuery]);

    // Регистрируем команды — Telegram показывает их в интерфейсе как подсказки.
    await bot.SetMyCommands(new BotCommand[]
    {
        new() { Command = "start",  Description = "Приветствие" },
        new() { Command = "admin",  Description = "Управление очередью" },
        new() { Command = "queue",  Description = "Список ближайших постов" },
        new() { Command = "stats",  Description = "Статистика очереди" },
        new() { Command = "pause",  Description = "Приостановить публикацию" },
        new() { Command = "resume", Description = "Возобновить публикацию" },
        new() { Command = "help",   Description = "Справка" },
    });

    app.Logger.LogInformation("Webhook зарегистрирован: {Url}", webhookUrl);
}

// ── Эндпоинты ─────────────────────────────────────────────────────────────────

app.MapGet("/health", () => Results.Ok(new { status = "ok", utc = DateTime.UtcNow }));

app.MapPost("/webhook", async (
    HttpRequest          request,
    BotUpdateHandler     handler,
    IOptions<BotOptions> options,
    ILogger<Program>     logger) =>
{
    // Проверяем секретный токен, который Telegram присылает в заголовке
    var secret = request.Headers["X-Telegram-Bot-Api-Secret-Token"].FirstOrDefault();
    if (secret != options.Value.WebhookSecret)
        return Results.Unauthorized();

    WebhookUpdate? update;
    try
    {
        update = await JsonSerializer.DeserializeAsync<WebhookUpdate>(request.Body);
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Не удалось десериализовать тело webhook");
        return Results.BadRequest();
    }

    if (update is null) return Results.Ok();

    await handler.HandleAsync(update, request.HttpContext.RequestAborted);
    return Results.Ok();
});

app.Run();
