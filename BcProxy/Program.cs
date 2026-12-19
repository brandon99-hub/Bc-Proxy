using BcProxy.Middleware;
using BcProxy.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("ApiKey", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Description = "API Key authentication using X-API-Key header",
        Name = "X-API-Key",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey
    });
    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "ApiKey"
                }
            },
            Array.Empty<string>()
        }
    });
});

// StudentFinancialsService — queries Studentfees + customerbalance + customer ledger entries for any grade
builder.Services.AddHttpClient<StudentFinancialsService>(client =>
{
    var baseUrl = builder.Configuration["BusinessCentral:BaseUrl"]
        ?? throw new InvalidOperationException("BusinessCentral:BaseUrl is not configured in appsettings.json");

    if (!baseUrl.EndsWith("/")) baseUrl += "/";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(60);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    UseDefaultCredentials = true
});

builder.Services.AddHttpClient<StandardFeesService>(client =>
{
    var baseUrl = builder.Configuration["BusinessCentral:BaseUrl"]
        ?? throw new InvalidOperationException("BusinessCentral:BaseUrl is not configured in appsettings.json");

    if (!baseUrl.EndsWith("/")) baseUrl += "/";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(60);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    UseDefaultCredentials = true
});

// LearnersService reads the BC Active Learners Card. It can be slow, so it gets a longer timeout than the
// other endpoints (the service itself filters, selects columns, pages and caches).
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<LearnersService>(client =>
{
    var baseUrl = builder.Configuration["BusinessCentral:BaseUrl"]
        ?? throw new InvalidOperationException("BusinessCentral:BaseUrl is not configured in appsettings.json");

    if (!baseUrl.EndsWith("/")) baseUrl += "/";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(180);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    UseDefaultCredentials = true
});

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

var app = builder.Build();

// Fail closed: outside Development the proxy must have an API key (set the "ApiKey" environment variable
// on the service). Without this check an empty key would turn authentication off.
if (!app.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(app.Configuration["ApiKey"]))
{
    throw new InvalidOperationException(
        "ApiKey is not configured. Set the ApiKey environment variable on the service before starting the proxy.");
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseMiddleware<ApiKeyMiddleware>();

// app.UseHttpsRedirection(); // Commented out to allow plain HTTP access on port 5000
app.UseAuthorization();
app.MapControllers();

app.Run();
