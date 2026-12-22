# One image: the API, serving the built web client.

FROM node:22-alpine AS web
WORKDIR /web
COPY src/web/package.json src/web/package-lock.json ./
RUN npm ci
COPY src/web/ ./
RUN npm run build

# The phone version on the web (docs/SPEC.md 4.44): the Android app's code exported for the browser, served at /phone/.
# Node 24, as the app's own build (Expo SDK 58), on Debian rather than Alpine for its native build tools. Metro reads the
# website's shared files (4.41's list) beside it, so the layout keeps src/phone and src/web/src side by side.
FROM node:24-bookworm-slim AS phone
WORKDIR /repo/src/phone
COPY src/phone/package.json src/phone/package-lock.json ./
RUN npm ci
COPY src/web/src/ /repo/src/web/src/
COPY src/phone/ ./
RUN npm run export:web

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# global.json pins the SDK, as it does in CI and on a developer's machine: a base image without that SDK band stops here.
COPY global.json Directory.Build.props ./
COPY src/Engine/Engine.csproj src/Engine/
COPY src/Api/Api.csproj src/Api/
RUN dotnet restore src/Api/Api.csproj
COPY src/Engine/ src/Engine/
COPY src/Api/ src/Api/
COPY --from=web /web/dist/ src/Api/wwwroot/
# The running version (docs/SPEC.md 4.16): the start-up log line shows it and GET /api/version serves it. CI passes
# X.Y.Z for a release tag and X.Y.(Z+1)-dev.<n>+<commit> otherwise (.github/scripts/version.mjs).
ARG APP_VERSION=0.0.0-dev
RUN dotnet publish src/Api/Api.csproj -c Release -o /app --no-restore -p:InformationalVersion=$APP_VERSION

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# curl stays: the health check below uses it, and so does any compose file copied from an older example (AGENTS.md).
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /config && chown "$APP_UID" /config && chmod 700 /config
WORKDIR /app
COPY --from=build /app ./
# Straight into the image, never through dotnet publish: that drops anything under a folder named node_modules, which is where
# the export keeps its fonts (docs/SPEC.md 4.44). phone-served-check.sh fetches every file the page names.
COPY --from=phone /repo/src/phone/dist-web/ ./wwwroot/phone/
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DATA_DIR=/config \
    DOTNET_gcServer=0
USER $APP_UID
VOLUME /config
EXPOSE 8080
HEALTHCHECK --interval=1m --timeout=10s --retries=2 --start-period=30s \
    CMD curl -fsS http://localhost:8080/api/health || exit 1
ENTRYPOINT ["dotnet", "Budgeting.Api.dll"]
