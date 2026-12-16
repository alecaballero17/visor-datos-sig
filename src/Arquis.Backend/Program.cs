using Arquis.Backend.Data;
using Arquis.Backend.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<SqlConnectionFactory>();
builder.Services.AddDbContext<ArquisDbContext>(options =>
{
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"),
        x => x.UseNetTopologySuite());
    options.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
});

builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<GeoDataService>();
builder.Services.AddScoped<VectorStudioService>();
builder.Services.AddScoped<ReportesService>();
builder.Services.AddScoped<Arquis.Backend.Services.DijkstraRoutingService>();
builder.Services.AddSingleton<Arquis.Backend.Services.Pdf.PdfReportGeneratorService>();
builder.Services.AddSingleton<Arquis.Backend.Services.TrackingCacheService>();
builder.Services.AddHttpClient<LecturaMedidorOcrService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
});
builder.Services.AddSignalR();

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "Arquis.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(15);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        policy.SetIsOriginAllowed(_ => true)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ArquisDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    for (int retry = 1; retry <= 15; retry++)
    {
        try
        {
            if (db.Database.CanConnect())
            {
                logger.LogInformation("Conexión con SQL Server establecida.");
                break;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Esperando conexión a SQL Server ({Retry}/15): {Message}", retry, ex.Message);
            Thread.Sleep(3000);
        }
    }

    try
    {
        db.Database.Migrate();
    }
    catch (Exception ex)
    {
        logger.LogWarning("Nota durante migración: {Message}", ex.Message);
    }

    // Seed data
    Arquis.Backend.Data.DbSeeder.SeedAsync(db).GetAwaiter().GetResult();
}

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("EnableSwagger", true))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var error = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
        if (error is RutaNoDisponibleException)
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new { error = error.Message });
            return;
        }
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(new
        {
            title = "Ocurrió un error inesperado.",
            status = 500,
            detail = app.Environment.IsDevelopment() ? "Revise el log del backend para más detalles." : null
        });
    });
});

app.UseCors("Frontend");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHub<Arquis.Backend.Hubs.TrackingHub>("/hubs/tracking");
app.MapGet("/health", () => Results.Ok(new { status = "ok", app = "Arquis.Backend" }));
app.Run();
