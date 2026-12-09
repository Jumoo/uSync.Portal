# The portal as a Linux container, with Chromium for the home page thumbnails on the Info view.
# Build from this folder:  docker build -t portalsite .
# Run:                     docker run -p 8080:8080 portalsite
#
# The restore reads packages from nuget.org. To build from a nightly or local feed, put a
# NuGet.Config next to this file that points at it: the restore below reads it.

FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY . .
RUN dotnet publish PortalSite.csproj -c Release -o /app/publish

# Alpine, because its chromium is a real package; on Ubuntu (the default .NET image) it's a snap,
# which doesn't run in a container. "extra" adds ICU and time zones.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine-extra
RUN apk add --no-cache chromium font-noto
WORKDIR /app
COPY --from=build /app/publish .

# Chromium's sandbox needs user namespaces, which Docker's default seccomp profile (and App
# Service) don't allow, so it runs without one. It only loads the sites in sites.json, as the
# non-root app user, inside the container.
ENV Thumbnails__BrowserPath=/usr/bin/chromium \
    Thumbnails__NoSandbox=true \
    ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true

EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "PortalSite.dll"]
