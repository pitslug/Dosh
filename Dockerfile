# One image: the API, serving the built web client.

FROM node:22-alpine AS web
WORKDIR /web
COPY src/web/package.json src/web/package-lock.json ./
RUN npm ci
COPY src/web/ ./
RUN npm run build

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
RUN mkdir -p /config && chown "$APP_UID" /config && chmod 700 /config
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DATA_DIR=/config \
    DOTNET_gcServer=0
USER $APP_UID
VOLUME /config
EXPOSE 8080
# Asked with bash's own /dev/tcp, so the image needs no HTTP client: healthy only when the first line says 200.
# .github/scripts/readme-docker.sh runs this exact command in the built image.
HEALTHCHECK --interval=1m --timeout=10s --retries=2 --start-period=30s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /api/health HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && IFS= read -r line <&3 && case $line in *' 200 '*) exit 0;; esac; exit 1"]
ENTRYPOINT ["dotnet", "Budgeting.Api.dll"]
