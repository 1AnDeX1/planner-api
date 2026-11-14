# syntax=docker/dockerfile:1
# Build context is the repository root:  docker build -f docker/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first (cached while only sources change). Project files are copied one by one to keep the layer stable.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Planner.Domain/Planner.Domain.csproj src/Planner.Domain/
COPY src/Planner.Application/Planner.Application.csproj src/Planner.Application/
COPY src/Planner.Infrastructure/Planner.Infrastructure.csproj src/Planner.Infrastructure/
COPY src/Planner.Infrastructure.Trackers.Fake/Planner.Infrastructure.Trackers.Fake.csproj src/Planner.Infrastructure.Trackers.Fake/
COPY src/Planner.Infrastructure.Trackers.Jira/Planner.Infrastructure.Trackers.Jira.csproj src/Planner.Infrastructure.Trackers.Jira/
COPY src/Planner.WebApi/Planner.WebApi.csproj src/Planner.WebApi/
RUN dotnet restore src/Planner.WebApi/Planner.WebApi.csproj

COPY src/ src/
# The OpenAPI contract (openapi/planner.v1.json) is generated on developer builds, not inside the image.
RUN dotnet publish src/Planner.WebApi/Planner.WebApi.csproj \
    --no-restore -c Release -o /app/publish \
    -p:OpenApiGenerateDocuments=false -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# curl is used by the HEALTHCHECK only.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

# Directory for Data Protection keys (mounted as a named volume by docker-compose.yml); owned by the unprivileged user.
RUN mkdir /keys && chown $APP_UID:$APP_UID /keys

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080 \
    DataProtection__KeysPath=/keys
EXPOSE 8080

USER $APP_UID

HEALTHCHECK --interval=15s --timeout=5s --start-period=15s --retries=5 \
    CMD curl --fail --silent http://localhost:8080/health/live || exit 1

ENTRYPOINT ["dotnet", "Planner.WebApi.dll"]
