using AMSResolver.Service;

var builder = WebApplication.CreateBuilder(args);
var features = builder.AddAmsResolverServices();

var app = builder.Build();
app.UseResolverSafety();
app.MapObservabilityEndpoints(features);
app.MapMonitoringEndpoints(features);
app.MapRouteEndpoints(features);
app.MapPackageEndpoints(features);
app.MapGenerationEndpoints(features);
app.MapAnalyticsEndpoints(features);

app.Run();
