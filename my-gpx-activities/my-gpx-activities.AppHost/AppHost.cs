var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres")
    .WithImageTag("17.6")
    .WithDataVolume("gpxactivities-data")
    .WithPgAdmin()
    .AddDatabase("gpxactivities");

var apiService = builder.AddDotnetProject("apiservice", "../my-gpx-activities.ApiService/my-gpx-activities.ApiService.csproj")
    .WithHttpHealthCheck("/health")
    .WithExternalHttpEndpoints()
    .WithReference(postgres)
    .WaitFor(postgres);

builder.AddDotnetProject("webfrontend", "../webapp/webapp.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(apiService)
    .WaitFor(apiService);

builder.Build().Run();
