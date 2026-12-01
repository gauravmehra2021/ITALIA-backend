using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using SSeuropa.Api.Middleware;
using SSeuropa.Api.Storage;
using SSeuropa.Application;
using SSeuropa.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Load local .env file if present
var envFile = Path.Combine(Directory.GetCurrentDirectory(), ".env");
if (File.Exists(envFile))
{
    foreach (var line in File.ReadAllLines(envFile))
    {
        var trimmed = line.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;
        var parts = trimmed.Split('=', 2);
        if (parts.Length == 2)
        {
            var key = parts[0].Trim();
            var val = parts[1].Trim().Trim('"', '\'');
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            {
                Environment.SetEnvironmentVariable(key, val);
            }
        }
    }
}

builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables();

builder.Services.AddControllers(options => options.Filters.Add<SSeuropa.Api.Security.TeamAccessFilter>())
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "SS Europa API",
        Version = "v1",
        Description = "Advanced AI-Powered Learning Platform API backed by MongoDB persistence."
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Authorization header using the Bearer scheme.",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});

builder.Services.AddApplication();
// The demo code 123456 is accepted only when Auth:AllowDemoOtp is true (appsettings.Development.json). Never live.
builder.Services.AddSingleton(new SSeuropa.Application.Common.AuthOptions
{
    AllowDemoOtp = builder.Configuration.GetValue<bool>("Auth:AllowDemoOtp")
});
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHealthChecks();

var corsOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>()
                  ?? ["http://localhost:5173", "http://127.0.0.1:5173", "http://localhost:5174", "http://localhost:3000", "http://localhost:4173"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        if (builder.Environment.IsDevelopment())
        {
            policy.SetIsOriginAllowed(origin =>
            {
                if (Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                {
                    return uri.Host == "localhost" || uri.Host == "127.0.0.1";
                }
                return false;
            })
            .AllowAnyHeader()
            .AllowAnyMethod();
        }
        else
        {
            policy.WithOrigins(corsOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod();
        }
    });
});

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

// Lesson videos up to 500 MB: the default form limit (128 MB) would reject them.
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = UploadStorage.MaxUploadBytes);

// Nginx on this same VPS is the only proxy. A visitor cannot spoof the HTTPS scheme or their IP by sending those headers themselves.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    o.KnownProxies.Add(System.Net.IPAddress.Loopback);
    o.KnownProxies.Add(System.Net.IPAddress.IPv6Loopback);
});

builder.Services.AddSingleton<SSeuropa.Api.Storage.ProtectedDocuments>();
builder.Services.AddSingleton<SSeuropa.Api.Storage.UploadFileSigner>();
builder.Services.AddSingleton<SSeuropa.Application.Interfaces.IPlaybackUrlSigner>(sp => sp.GetRequiredService<SSeuropa.Api.Storage.UploadFileSigner>());

// Login, OTP and password recovery, per IP address. A whole class signs in from one Wi-Fi (one IP),
// so the limit must fit a classroom; it still stops password guessing at scale.
// Development stays loose so the test suite can sign in repeatedly.
var authPermit = builder.Environment.IsDevelopment() ? 1000 : 60;
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (ctx, ct) =>
    {
        ctx.HttpContext.Response.ContentType = "application/json";
        await ctx.HttpContext.Response.WriteAsync(
            """{"success":false,"message":"Too many attempts. Please wait a minute and try again."}""", ct);
    };
    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authPermit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

// ── Live notifications (SignalR) ────────────────────────────────────────────
// Notifications are saved first (NotificationService), then pushed to the recipient's open apps here.
builder.Services.AddSignalR(o =>
    {
        o.EnableDetailedErrors = builder.Environment.IsDevelopment();
        o.KeepAliveInterval = TimeSpan.FromSeconds(15);
        o.ClientTimeoutInterval = TimeSpan.FromSeconds(40);
        o.MaximumReceiveMessageSize = 32 * 1024; // clients only send tiny requests
    })
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<SSeuropa.Application.Interfaces.INotificationChannel, SSeuropa.Api.Realtime.SignalRNotificationChannel>();

// Browsers can't send an Authorization header on WebSocket / Server-Sent Events connections, so on the hub
// path only the normal access token may also come as ?access_token=… (same token, same validation).
builder.Services.PostConfigure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>(
    Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.Events ??= new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents();
        var previous = options.Events.OnMessageReceived;
        options.Events.OnMessageReceived = async context =>
        {
            await previous(context);
            if (string.IsNullOrEmpty(context.Token)
                && context.HttpContext.Request.Path.StartsWithSegments(SSeuropa.Api.Realtime.NotificationsHub.Path)
                && context.Request.Query.TryGetValue("access_token", out var token)
                && !string.IsNullOrEmpty(token))
            {
                context.Token = token.ToString();
            }
        };
    });

var app = builder.Build();

if (app.Environment.IsProduction())
{
    var jwtKey = app.Configuration["Jwt:Key"] ?? "";
    var banned = jwtKey.Length < 32
        || jwtKey is "SSEuropa-Demo-Signing-Key-At-Least-32-Chars!"
            or "SSEuropa-Production-Secure-Signing-Key-2026-SuperSecret!";
    if (banned)
        throw new InvalidOperationException(
            "Production refused to start. Set Jwt__Key in the sseuropa-api service to a new random secret of at least 32 characters. Do not reuse a key that was saved in appsettings.");
}

// Start the storage client now, so the log shows at startup whether S3 is connected.
_ = app.Services.GetRequiredService<SSeuropa.Application.Interfaces.IAwsS3Service>();

app.UseForwardedHeaders();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("Frontend");

// Syllabus PDFs can't be downloaded from their plain address: students view them in the app through
// a short-lived link from /api/documents/link (see ProtectedDocuments).
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? string.Empty;
    if (await ctx.RequestServices.GetRequiredService<SSeuropa.Api.Storage.ProtectedDocuments>().IsProtectedAsync(path, ctx.RequestAborted))
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

// Built-in course media (illustrations) from wwwroot/content.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["Access-Control-Allow-Origin"] = "*";
        ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=604800";
    }
});

var uploadsDir = UploadStorage.Root(app.Configuration, app.Environment);
Directory.CreateDirectory(uploadsDir);
// /uploads is not a public folder. Playback uses /api/media/file with a short-lived signature.

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();
app.MapHub<SSeuropa.Api.Realtime.NotificationsHub>(SSeuropa.Api.Realtime.NotificationsHub.Path, o =>
{
    // The connection ends when the access token expires; the apps reconnect with a fresh token.
    o.CloseOnAuthenticationExpiration = true;
    o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets
                   | Microsoft.AspNetCore.Http.Connections.HttpTransportType.ServerSentEvents
                   | Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
});
app.MapHealthChecks("/health");

app.Run();

public partial class Program;
