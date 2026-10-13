using Scalar.AspNetCore;
using ScalingAndDeployment;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

string applicationRole = builder.Configuration["ApplicationRole"] ?? "Api";
builder.Services.Configure<DeploymentOptions>(builder.Configuration.GetSection("Deployment"));
builder.Services.PostConfigure<DeploymentOptions>(options =>
  options.Replica = Environment.GetEnvironmentVariable("HOSTNAME") ?? options.Replica);
builder.Services.Configure<ProviderSimulatorOptions>(builder.Configuration.GetSection("ProviderSimulator"));
builder.Services.AddSingleton<ProviderCapacity>();
builder.Services.AddHttpClient<ProviderRouteClient>();
builder.Services.AddOpenApi();

WebApplication app = builder.Build();
app.MapOpenApi();
app.MapScalarApiReference();
app.MapGet("/health/live", () => TypedResults.Ok(new { status = "live", role = applicationRole }));

if (applicationRole.Equals("Provider", StringComparison.OrdinalIgnoreCase))
{
  ProviderEndpoints.Map(app);
}
else
{
  ApiEndpoints.Map(app);
}

app.Run();

namespace ScalingAndDeployment
{
  public partial class Program;
}
