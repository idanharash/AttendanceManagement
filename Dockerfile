# Production image of the API, which also serves the built React UI. Targets:
#   runtime (default)  the API: ASP.NET Core on a chiseled image (non-root, no shell), Production environment
#   init               one-shot setup for the reviewer demo (docker-compose.demo.yml): certificate and migrations
# No secret is part of any image: connection strings, keys and certificates come from the environment and volumes.

# ---------- Web UI ----------
FROM node:20-alpine AS web
WORKDIR /src/src/Attendance.Web
COPY src/Attendance.Web/package.json src/Attendance.Web/package-lock.json ./
RUN npm ci
COPY src/Attendance.Web/ ./
# Type check and build into ../Attendance.Api/wwwroot
RUN npm run build

# ---------- API and migration bundle ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props dotnet-tools.json ./
COPY src/ src/
RUN dotnet publish src/Attendance.Api -c Release -o /app/publish
# The EF Core migration bundle: applies the migrations without the source code or the EF tools.
RUN dotnet tool restore && dotnet ef migrations bundle --project src/Attendance.Infrastructure --configuration Release --output /app/efbundle
COPY --from=web /src/src/Attendance.Api/wwwroot /app/publish/wwwroot

# ---------- Demo setup (one-shot) ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS init
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /init
COPY --from=build /app/efbundle ./efbundle
COPY docker/init.sh ./init.sh
ENTRYPOINT ["sh", "/init/init.sh"]

# ---------- API (default target) ----------
# chiseled-extra: no shell or package manager, runs as the non-root user "app"; "extra" adds the ICU and
# time-zone data the application needs for the tenants' IANA time zones.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /app/publish ./
USER $APP_UID
EXPOSE 8443
ENTRYPOINT ["dotnet", "Attendance.Api.dll"]
