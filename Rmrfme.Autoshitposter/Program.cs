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

// ── Config ────────────────────────────────────────────────────────────────────
builder.Services.Configure<BotOptions>(builder.Configuration.GetSection("Bot"));
builder.Services.Configure<ScheduleOptions>(builder.Configuration.GetSection("Schedule"));

// ── Database ──────────────────────────────────────────────────────────────────
builder.Services.AddDbContext<AppDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("ConnectionStrings:Default обязателен")));

// ── Telegram client ───────────────────────────────────────────────────────────
var botToken = builder.Configuration["Bot:Token"]
    ?? throw new InvalidOperationException("Bot:Token обязателен");

builder.Services.AddSingleton<ITelegramBotClient>(_ => new TelegramBotClient(botToken));

// ── Application services ──────────────────────────────────────────────────────
builder.Services.AddSingleton<PublisherState>();
builder.Services.AddSingleton<QueueBatchNotifier>();
builder.Services.AddSingleton<UserSessionService>();

builder.Services.AddScoped<ScheduleService>();
builder.Services.AddScoped<QueueBalancer>();
builder.Services.AddScoped<BotUpdateHandler>();

builder.Services.AddHostedService<PublisherService>();
builder.Services.AddHostedService<QueueNotificationService>();

// ─────────────────────────────────────────────────────────────────────────────
var app = builder.Build();

// ── Migrations + bootstrap ────────────────────────────────────────────────────
using (var scope = app.Services.CreateScope())
{
    var db       = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var botOpts  = app.Configuration.GetSection("Bot").Get<BotOptions>() ?? new();
    var schedOpts = app.Configuration.GetSection("Schedule").Get<ScheduleOptions>() ?? new();

    await db.Database.MigrateAsync();

    // Bootstrap: create first managed channel + schedule from config if none exist
    if (botOpts.BootstrapOwnerId != 0
        && !string.IsNullOrWhiteSpace(botOpts.BootstrapChannelId)
        && !await db.ManagedChannels.AnyAsync())
    {
        // Ensure owner user exists
        if (!await db.BotUsers.AnyAsync(u => u.Id == botOpts.BootstrapOwnerId))
        {
            db.BotUsers.Add(new BotUser { Id = botOpts.BootstrapOwnerId });
            await db.SaveChangesAsync();
        }

        var channel = new ManagedChannel
        {
            TelegramChannelId = botOpts.BootstrapChannelId,
            OwnerUserId       = botOpts.BootstrapOwnerId,
            IsActive          = true,
        };
        db.ManagedChannels.Add(channel);
        await db.SaveChangesAsync();

        db.ChannelSchedules.Add(schedOpts.ToEntity(channel.Id));
        await db.SaveChangesAsync();

        app.Logger.LogInformation(
            "Bootstrap: создан канал {Channel} для пользователя {Owner}",
            botOpts.BootstrapChannelId, botOpts.BootstrapOwnerId);
    }
}

// ── Register webhook + bot commands ───────────────────────────────────────────
var botOpts2 = app.Configuration.GetSection("Bot").Get<BotOptions>()!;
if (!string.IsNullOrWhiteSpace(botOpts2.WebhookUrl))
{
    var bot         = app.Services.GetRequiredService<ITelegramBotClient>();
    var webhookUrl  = $"{botOpts2.WebhookUrl.TrimEnd('/')}/webhook";

    await bot.SetWebhook(webhookUrl,
        secretToken:    botOpts2.WebhookSecret,
        allowedUpdates: [UpdateType.Message, UpdateType.CallbackQuery, UpdateType.MyChatMember]);

    await bot.SetMyCommands(new BotCommand[]
    {
        new() { Command = "start",    Description = "Приветствие" },
        new() { Command = "admin",    Description = "Управление очередью" },
        new() { Command = "channels", Description = "Список ваших каналов" },
        new() { Command = "queue",    Description = "Просмотр очереди" },
        new() { Command = "stats",    Description = "Статистика" },
        new() { Command = "pause",    Description = "Приостановить публикацию" },
        new() { Command = "resume",   Description = "Возобновить публикацию" },
        new() { Command = "connect",  Description = "Подключить канал" },
        new() { Command = "help",     Description = "Справка" },
    });

    app.Logger.LogInformation("Webhook зарегистрирован: {Url}", webhookUrl);
}

// ── Endpoints ─────────────────────────────────────────────────────────────────

app.MapGet("/health", () => Results.Ok(new { status = "ok", utc = DateTime.UtcNow }));

app.MapPost("/webhook", async (
    HttpRequest          request,
    BotUpdateHandler     handler,
    IOptions<BotOptions> options,
    ILogger<Program>     logger) =>
{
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
