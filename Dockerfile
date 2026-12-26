# The first two stages run on the platform of the build machine, also when the image is for another one. The last stage
# only copies files, so building for arm64 needs no emulation.
FROM --platform=$BUILDPLATFORM node:26-alpine AS web
WORKDIR /src
COPY DeveMediaManager.Web/package.json DeveMediaManager.Web/package-lock.json ./
RUN npm ci
COPY DeveMediaManager.Web/ ./
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS app
ARG TARGETARCH
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY DeveMediaManager/DeveMediaManager.csproj DeveMediaManager/
COPY DeveMediaManager.Data/DeveMediaManager.Data.csproj DeveMediaManager.Data/
COPY DeveMediaManager.ServiceDefaults/DeveMediaManager.ServiceDefaults.csproj DeveMediaManager.ServiceDefaults/
RUN dotnet restore DeveMediaManager/DeveMediaManager.csproj -a $TARGETARCH
COPY DeveMediaManager/ DeveMediaManager/
COPY DeveMediaManager.Data/ DeveMediaManager.Data/
COPY DeveMediaManager.ServiceDefaults/ DeveMediaManager.ServiceDefaults/
ARG BUILD_VERSION=1.0.0
RUN dotnet publish DeveMediaManager/DeveMediaManager.csproj -c Release -a $TARGETARCH --no-restore --no-self-contained -o /app /p:Version=$BUILD_VERSION /p:UseAppHost=false \
    && mkdir /config

FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute
WORKDIR /app
ENV ConfigDirectory=/config
COPY --from=app --chown=$APP_UID:$APP_UID /config /config
COPY --from=app /app ./
COPY --from=web /src/dist ./wwwroot
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "DeveMediaManager.dll"]
