# The ready-made uSync.Portal image, published as ghcr.io/jumoo/usync-portal. Your sites and
# settings go in a /config volume, the sign-in keys in a /data volume: see docs/docker.md.
#
# Build from this folder:
#   docker build --build-arg PORTAL_VERSION=0.1.0-beta -t usync-portal .
# PORTAL_VERSION is the uSync.Portal package version, from packages/ or nuget.org.
# The release workflow builds it for each release tag.

# The build runs on the build machine's own platform: the publish is framework-dependent IL, the
# same for every platform, so only the final stage is built per platform.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
ARG PORTAL_VERSION
WORKDIR /src
COPY . .
RUN test -n "$PORTAL_VERSION" || (echo "Set --build-arg PORTAL_VERSION" && exit 1)
RUN dotnet publish uSync.Portal.Container.csproj -c Release -o /app/publish -p:PortalVersion=$PORTAL_VERSION

# Alpine, because its chromium is a real package; on Ubuntu (the default .NET image) it's a snap,
# which doesn't run in a container. "extra" adds ICU and time zones.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine-extra
ARG PORTAL_VERSION
LABEL org.opencontainers.image.title="uSync.Portal" \
      org.opencontainers.image.description="One dashboard for all your Umbraco sites" \
      org.opencontainers.image.source="https://github.com/Jumoo/uSync.Portal" \
      org.opencontainers.image.url="https://github.com/Jumoo/uSync.Portal" \
      org.opencontainers.image.licenses="MPL-2.0" \
      org.opencontainers.image.version="$PORTAL_VERSION"

RUN apk add --no-cache chromium font-noto \
 && mkdir -p /config /data/keys \
 && chown -R $APP_UID /config /data

WORKDIR /app
COPY --from=build /app/publish .

# Chromium's sandbox needs user namespaces, which Docker's default seccomp profile doesn't allow,
# so it runs without one. It only loads the sites in sites.json, as the non-root app user.
# The polling watcher sees edits to /config/sites.json through any kind of mount.
ENV Thumbnails__BrowserPath=/usr/bin/chromium \
    Thumbnails__NoSandbox=true \
    ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true \
    DOTNET_USE_POLLING_FILE_WATCHER=true \
    Portal__ConfigPath=/config \
    Portal__KeysPath=/data/keys \
    Portal__DataPath=/data

VOLUME ["/data"]
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "uSync.Portal.Container.dll"]
