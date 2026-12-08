using System.Text;
using EduCore.Api;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
var jwtKey = builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is required");
if (Encoding.UTF8.GetByteCount(jwtKey) < 32) throw new InvalidOperationException("Jwt:Key must contain at least 32 bytes");
var issuer = builder.Configuration["Jwt:Issuer"] ?? throw new InvalidOperationException("Jwt:Issuer is required");
var audience = builder.Configuration["Jwt:Audience"] ?? throw new InvalidOperationException("Jwt:Audience is required");

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks();
builder.Services.AddSingleton<TenantCatalog>();
builder.Services.AddHostedService<TenantCatalogRefresher>();
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<TenantDbSession>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddDbContext<EduCoreDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("EduCore")
        ?? throw new InvalidOperationException("ConnectionStrings:EduCore is required")));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = issuer,
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30)
    });
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    // Per-tenant token bucket. Capacity is raised ahead of a known exam close (ExamWindowMonitor); QueueLimit 0 means
    // a request without a token is answered 429 + Retry-After immediately instead of waiting until a client timeout.
    options.AddPolicy("submissions", context =>
    {
        var tenantId = context.RequestServices.GetRequiredService<TenantContext>().TenantId;
        var bucket = context.RequestServices.GetRequiredService<ExamWindowMonitor>().Bucket(tenantId);
        return RateLimitPartition.GetTokenBucketLimiter($"{tenantId}:{bucket.Profile}", _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = bucket.TokenLimit, TokensPerPeriod = bucket.TokensPerSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            AutoReplenishment = true, QueueLimit = 0
        });
    });
    options.OnRejected = (rejected, _) =>
    {
        rejected.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        rejected.HttpContext.Response.Headers.RetryAfter = "1";
        return ValueTask.CompletedTask;
    };
});
builder.Services.AddSingleton<RedisExamCache>();
builder.Services.AddSingleton<SubmissionConcurrency>();
builder.Services.AddSingleton<SubmissionMetrics>();
builder.Services.AddSingleton<AutosaveStore>();
if (builder.Configuration.GetValue<bool>("Autosave:Flusher") && builder.Configuration.GetValue("Autosave:WriteBehind", true))
    builder.Services.AddHostedService<AutosaveFlusher>();
builder.Services.AddSingleton<PeakGate>();
builder.Services.AddSingleton<ExamWindowMonitor>();
// The worker also runs the monitor when peak deferral is on, so it knows when an exam-close window is active.
if (!builder.Configuration.GetValue<bool>("WorkerOnly") || builder.Configuration.GetValue<bool>("Peak:Enabled"))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ExamWindowMonitor>());
builder.Services.AddSingleton<SubmitBatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SubmitBatcher>());
builder.Services.AddHostedService<SubmissionMetricsReporter>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<PlagiarismQueue>();
if (builder.Configuration.GetValue<bool>("WorkerOnly") && !string.IsNullOrWhiteSpace(builder.Configuration["Plagiarism:Uri"]))
    builder.Services.AddHostedService<PlagiarismWorker>();
if (!string.IsNullOrWhiteSpace(builder.Configuration["Plugin:Notification:Uri"])) builder.Services.AddHostedService<PluginDispatchWorker>();
if (builder.Configuration.GetValue<bool>("WorkerOnly")) builder.Services.AddHostedService<SubmissionWorker>();
else if (!builder.Configuration.GetValue<bool>("DisablePublisher") && !string.IsNullOrWhiteSpace(builder.Configuration["RabbitMq:Uri"]))
    builder.Services.AddHostedService<OutboxPublisher>();

var app = builder.Build();
// Opaque per-process id (random, not the host name) so a load generator behind a load balancer can count how many
// API instances actually answered. Carries no tenant or infrastructure information.
var instanceId = Guid.NewGuid().ToString("N")[..12];
app.Use((http, next) =>
{
    http.Response.Headers["X-EduCore-Instance"] = instanceId;
    return next(http);
});
// Outermost: measures in-flight submit requests and the final status code (including 429 and 500).
app.Use(async (http, next) =>
{
    if (!HttpMethods.IsPost(http.Request.Method) || http.Request.Path.Value?.EndsWith("/submit", StringComparison.Ordinal) != true)
    {
        await next(http);
        return;
    }
    var metrics = http.RequestServices.GetRequiredService<SubmissionMetrics>();
    var started = metrics.Enter();
    try { await next(http); }
    finally { metrics.Exit(started, http.Response.StatusCode); }
});
app.UseExceptionHandler();
app.UseAuthentication();
app.UseMiddleware<TenantResolutionMiddleware>();
app.UseRateLimiter();
app.UseAuthorization();
app.MapHealthChecks("/health/live");
app.MapGet("/health/ready", async (EduCoreDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503));
app.MapOpenApi();
app.MapGet("/api/version", () => Results.Ok(new { name = "EduCore.Api", version = "0.2.0" }));
app.MapAcademicEndpoints();
app.MapExamEndpoints();
app.MapReceiptLookup();
app.MapGradingEndpoints();
app.MapPluginEndpoints();
app.MapAdminDashboardEndpoints();
app.MapAdminAuditEndpoints();
app.MapLearningEndpoints();
app.MapStudentExams();
app.MapAttendanceEndpoints();
app.MapSsoEndpoints();

app.MapPost("/api/auth/login", async (LoginRequest request, HttpContext http, TenantDbSession session, TenantContext tenant, TokenService tokens, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password)) return Results.BadRequest();
    var user = await session.RunAsync(db => db.Users.AsNoTracking()
        .SingleOrDefaultAsync(x => x.Email == request.Email.ToLowerInvariant() && x.Active, ct), ct);
    if (user is null || !PasswordService.Verify(request.Password, user.PasswordHash)) return Results.Unauthorized();
    if (user.Role != "Student")
    {
        // Staff logins are audited; student logins are high-volume exam traffic and stay out of the admin trail.
        var entry = await session.RunAsync(async db =>
        {
            var item = AdminAudit.Add(db, tenant.TenantId, user.Id, "auth.login", user.Email, new { role = user.Role });
            await db.SaveChangesAsync(ct);
            return item;
        }, ct);
        AdminAudit.Expose(http, entry);
    }
    return Results.Ok(new { access_token = tokens.Create(user), expires_in = 1800, role = user.Role, tenantId = tenant.TenantId, studentId = user.StudentId });
});

var students = app.MapGroup("/api/students").RequireAuthorization(policy => policy.RequireRole("TenantAdmin", "Registrar"));
students.MapGet("/", async (TenantDbSession session, CancellationToken ct) =>
    Results.Ok(await session.RunAsync(db => db.Students.AsNoTracking().OrderBy(x => x.StudentNumber).Take(200).ToListAsync(ct), ct)));
students.MapGet("/{id:guid}", async (Guid id, TenantDbSession session, CancellationToken ct) =>
{
    var entity = await session.RunAsync(db => db.Students.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct), ct);
    return entity is null ? Results.NotFound() : Results.Ok(entity);
});
students.MapPost("/", async (StudentRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.StudentNumber) || request.StudentNumber.Length > 64 ||
        string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Length > 200) return Results.BadRequest();
    if (AdminAudit.UserId(http.User) is not Guid actor) return Results.Forbid();
    var entity = new Student { Id = Guid.NewGuid(), TenantId = tenant.TenantId, StudentNumber = request.StudentNumber.Trim(), FullName = request.FullName.Trim() };
    var entry = await session.RunAsync(async db =>
    {
        db.Students.Add(entity);
        var item = AdminAudit.Add(db, tenant.TenantId, actor, "student.create", $"student:{entity.StudentNumber}",
            new { id = entity.Id, entity.StudentNumber, entity.FullName });
        await db.SaveChangesAsync(ct);
        return item;
    }, ct);
    AdminAudit.Expose(http, entry);
    return Results.Created($"/api/students/{entity.Id}", entity);
});
students.MapPut("/{id:guid}", async (Guid id, StudentRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.StudentNumber) || request.StudentNumber.Length > 64 ||
        string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Length > 200) return Results.BadRequest();
    if (AdminAudit.UserId(http.User) is not Guid actor) return Results.Forbid();
    var entry = await session.RunAsync(async db =>
    {
        var entity = await db.Students.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return null;
        var before = new { entity.StudentNumber, entity.FullName };
        entity.StudentNumber = request.StudentNumber.Trim();
        entity.FullName = request.FullName.Trim();
        var item = AdminAudit.Add(db, tenant.TenantId, actor, "student.update", $"student:{entity.StudentNumber}",
            new { id, before, after = new { entity.StudentNumber, entity.FullName } });
        await db.SaveChangesAsync(ct);
        return item;
    }, ct);
    AdminAudit.Expose(http, entry);
    return entry is not null ? Results.NoContent() : Results.NotFound();
});
students.MapDelete("/{id:guid}", async (Guid id, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
{
    if (AdminAudit.UserId(http.User) is not Guid actor) return Results.Forbid();
    var entry = await session.RunAsync(async db =>
    {
        var entity = await db.Students.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return null;
        db.Students.Remove(entity);
        var item = AdminAudit.Add(db, tenant.TenantId, actor, "student.delete", $"student:{entity.StudentNumber}",
            new { id, entity.StudentNumber, entity.FullName });
        await db.SaveChangesAsync(ct);
        return item;
    }, ct);
    AdminAudit.Expose(http, entry);
    return entry is not null ? Results.NoContent() : Results.NotFound();
});

var courses = app.MapGroup("/api/courses").RequireAuthorization(policy => policy.RequireRole("TenantAdmin", "Registrar"));
courses.MapGet("/", async (TenantDbSession session, CancellationToken ct) =>
    Results.Ok(await session.RunAsync(db => db.Courses.AsNoTracking().OrderBy(x => x.Code).Take(200).ToListAsync(ct), ct)));
courses.MapGet("/{id:guid}", async (Guid id, TenantDbSession session, CancellationToken ct) =>
{
    var entity = await session.RunAsync(db => db.Courses.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct), ct);
    return entity is null ? Results.NotFound() : Results.Ok(entity);
});
courses.MapPost("/", async (CourseRequest request, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 64 ||
        string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200) return Results.BadRequest();
    var entity = new Course { Id = Guid.NewGuid(), TenantId = tenant.TenantId, Code = request.Code.Trim(), Title = request.Title.Trim() };
    await session.RunAsync(async db => { db.Courses.Add(entity); await db.SaveChangesAsync(ct); return true; }, ct);
    return Results.Created($"/api/courses/{entity.Id}", entity);
});
courses.MapPut("/{id:guid}", async (Guid id, CourseRequest request, TenantDbSession session, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 64 ||
        string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200) return Results.BadRequest();
    var updated = await session.RunAsync(async db =>
    {
        var entity = await db.Courses.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return false;
        entity.Code = request.Code.Trim();
        entity.Title = request.Title.Trim();
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);
    return updated ? Results.NoContent() : Results.NotFound();
});
courses.MapDelete("/{id:guid}", async (Guid id, TenantDbSession session, CancellationToken ct) =>
{
    var deleted = await session.RunAsync(async db =>
    {
        var entity = await db.Courses.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return false;
        db.Courses.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);
    return deleted ? Results.NoContent() : Results.NotFound();
});

var seedEmail = builder.Configuration["DemoSeed:AdminEmail"]?.Trim().ToLowerInvariant();
var seedPassword = builder.Configuration["DemoSeed:AdminPassword"];
if (!string.IsNullOrWhiteSpace(seedEmail) && !string.IsNullOrWhiteSpace(seedPassword))
{
    var catalog = app.Services.GetRequiredService<TenantCatalog>();
    foreach (var slug in catalog.Slugs)
    {
        using var scope = app.Services.CreateScope();
        var tenant = scope.ServiceProvider.GetRequiredService<TenantContext>();
        tenant.Set(catalog.Find(slug)!);
        var session = scope.ServiceProvider.GetRequiredService<TenantDbSession>();
        var formula = app.Configuration[$"DemoSeed:Formulas:{slug}"]?.Split(',').Select(x => decimal.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        await session.RunAsync(async db =>
        {
            if (!await db.Users.AnyAsync(x => x.Email == seedEmail))
            {
                db.Users.Add(new AppUser
                {
                    Id = Guid.NewGuid(), TenantId = tenant.TenantId, Email = seedEmail,
                    PasswordHash = PasswordService.Hash(seedPassword), Role = "TenantAdmin"
                });
            }
            // Optional demo default (QA-04 sample: A 20/30/50 -> 8.2, B 10/30/60 -> 8.3); only when the tenant has none.
            if (formula is { Length: 3 } && GradingCalculator.ValidWeights(formula[0], formula[1], formula[2]) &&
                !await db.GradingFormulas.AnyAsync())
                db.GradingFormulas.Add(new GradingFormula { TenantId = tenant.TenantId, Version = 1, Published = true,
                    AttendanceWeight = formula[0], MidtermWeight = formula[1], FinalWeight = formula[2] });
            await db.SaveChangesAsync();
            return true;
        }, CancellationToken.None);
    }
}

app.Run();

public sealed record LoginRequest(string Email, string Password);
public sealed record StudentRequest(string StudentNumber, string FullName);
public sealed record CourseRequest(string Code, string Title);
public partial class Program;
