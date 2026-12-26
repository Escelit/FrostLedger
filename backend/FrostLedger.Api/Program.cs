using FrostLedger.Api.Controllers;
using FrostLedger.Api.Middleware;
using FrostLedger.Api.Services;
using FrostLedger.AuditService.Reports;
using FrostLedger.Common.Crypto;
using FrostLedger.Ingestor.Data;
using FrostLedger.Ingestor.Services;
using FrostLedger.AnomalyDetector.Detectors;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// ── Logging ───────────────────────────────────────────────────────────────────

builder.Host.UseSerilog((ctx, cfg) =>
    cfg.ReadFrom.Configuration(ctx.Configuration)
       .WriteTo.Console());

// ── Services ──────────────────────────────────────────────────────────────────

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new()
    {
        Title = "FrostLedger API",
        Version = "v1",
        Description = "On-chain cold chain integrity protocol on Stellar Soroban. " +
                      "Ingest sensor readings, verify condition passports, trigger " +
                      "parametric insurance payouts."
    });
    var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath)) c.IncludeXmlComments(xmlPath);
});

var authAuthority = builder.Configuration["Auth:Authority"];
var hasConfiguredAuthority = !string.IsNullOrWhiteSpace(authAuthority) &&
    !authAuthority.Contains("example.com", StringComparison.OrdinalIgnoreCase);

builder.Services.AddAuthentication("Bearer")
    .AddJwtBearer(opts =>
    {
        if (hasConfiguredAuthority)
        {
            opts.Authority = authAuthority;
            opts.Audience = builder.Configuration["Auth:Audience"];
        }
    });

builder.Services.AddAuthorization();
builder.Services.AddCors(opts =>
{
    opts.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());
});

// FrostLedger services
builder.Services.AddSingleton<BatchCommitOptions>(
    _ => builder.Configuration
        .GetSection("BatchCommit")
        .Get<BatchCommitOptions>() ?? new BatchCommitOptions());

builder.Services.AddSingleton<StellarOptions>(
    _ => builder.Configuration
        .GetSection("Stellar")
        .Get<StellarOptions>() ?? new StellarOptions());

builder.Services.AddSingleton<X402Options>(
    _ => builder.Configuration
        .GetSection("X402")
        .Get<X402Options>() ?? new X402Options());

builder.Services.AddHttpClient<SorobanStellarClient>();

var persistenceProvider = builder.Configuration["Persistence:Provider"] ?? "InMemory";
if (string.Equals(persistenceProvider, "Postgres", StringComparison.OrdinalIgnoreCase))
{
    var connStr = builder.Configuration.GetConnectionString("Postgres")
        ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required when Persistence:Provider is Postgres.");
    builder.Services.AddDbContextFactory<FrostLedgerDbContext>(opts => opts.UseNpgsql(connStr));
    builder.Services.AddSingleton<IFrostLedgerStore, PostgresFrostLedgerStore>();
}
else
{
    builder.Services.AddSingleton<IFrostLedgerStore, InMemoryFrostLedgerStore>();
}

builder.Services.AddSingleton<IReadingRepository>(sp => sp.GetRequiredService<IFrostLedgerStore>());
builder.Services.AddSingleton<IStellarClient>(sp => sp.GetRequiredService<SorobanStellarClient>());
builder.Services.AddSingleton<IDeviceRegistry, StoreDeviceRegistry>();
builder.Services.AddSingleton<IDeviceSignatureVerifier, Ed25519DeviceSignatureVerifier>();
builder.Services.AddSingleton<TemperatureExcursionDetector>();
builder.Services.AddSingleton<IBatchAnomalyEvaluator, AnomalyDetectorEvaluator>();
builder.Services.AddSingleton<BatchCommitService>();
builder.Services.AddSingleton<AuditReportGenerator>();
builder.Services.AddSingleton<IShipmentService, ShipmentService>();

// Background service: flushes the batch buffer on a timer
builder.Services.AddHostedService<BatchFlushWorker>();

// ── Build ─────────────────────────────────────────────────────────────────────

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "FrostLedger API v1");
        c.RoutePrefix = string.Empty;
    });
}

app.UseCors();
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
app.UseMiddleware<X402PaymentMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.Run();

// ── Background worker ─────────────────────────────────────────────────────────

public sealed class BatchFlushWorker : BackgroundService
{
    private readonly BatchCommitService _batcher;
    private readonly BatchCommitOptions _options;
    private readonly ILogger<BatchFlushWorker> _logger;

    public BatchFlushWorker(
        BatchCommitService batcher,
        BatchCommitOptions options,
        ILogger<BatchFlushWorker> logger)
    {
        _batcher = batcher;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "BatchFlushWorker started. Window: {Window}s", _options.WindowSeconds);

        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(_options.WindowSeconds));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await _batcher.FlushAllAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "BatchFlushWorker encountered an error");
            }
        }
    }
}
